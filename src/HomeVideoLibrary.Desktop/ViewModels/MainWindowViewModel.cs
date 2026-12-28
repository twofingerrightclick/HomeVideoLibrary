using System.Diagnostics;
using Avalonia.Threading;
using HomeVideoLibrary.Core;
using HomeVideoLibrary.Desktop.Playback;
using HomeVideoLibrary.Desktop.Updates;
using HomeVideoLibrary.Desktop.ViewModels.Editing;
using HomeVideoLibrary.Desktop.ViewModels.VideoPage;
using HomeVideoLibrary.Infrastructure;
using HomeVideoLibrary.UI.Audio;
using HomeVideoLibrary.UI.Logic;

namespace HomeVideoLibrary.Desktop.ViewModels;

/// <summary>The per-library MKV services. All are the same <see cref="MatroskaMetadataService"/> in the app.</summary>
/// <param name="Identity">Writes missing titles and dates into older videos (the one-time <see cref="IdentityBackfill"/>);
/// null skips the backfill.</param>
public sealed record LibraryServices(IMatroskaFileEditor Files, IVideoMetadataService Metadata, IIdentityWriter? Identity = null);

/// <summary>External services of <see cref="MainWindowViewModel"/>; the defaults are the real ones.</summary>
public sealed record MainWindowDependencies
{
    /// <summary>Modal UI (questions, pickers, settings). Required: every caller decides how they are answered.</summary>
    public required IInteraction Interaction { get; init; }
    public LibrarySettings Settings { get; init; } = new();
    public IClickSoundService Sounds { get; init; } = ClickSounds.Service;
    public Func<LibraryCatalog, LibraryServices> CreateServices { get; init; } = catalog =>
    {
        var service = new MatroskaMetadataService(catalog, MediaTools.Discover());
        return new LibraryServices(service, service, service);
    };
    public Func<LibraryCatalog, IVideoImporter> CreateImporter { get; init; } = catalog => new VideoImporter(catalog, MediaTools.Discover());
    public Func<LibraryCatalog, IClipEditingService> CreateClipEditing { get; init; } = catalog => new ClipEditingService(catalog, MediaTools.Discover());
    public Func<CancellationToken, Task<IReadOnlyList<string>>> FindUnavailableTools { get; init; } =
        cancellationToken => MediaTools.Discover().FindUnavailableAsync(cancellationToken);
    public Func<LibraryLock, CancellationToken, Task> SweepScratch { get; init; } = ScratchSweeper.SweepAsync;
    public Func<IVideoPlayback> CreatePlayback { get; init; } = () => new LibVlcPlayback();
    public IFileTrash Trash { get; init; } = FileTrash.ForCurrentPlatform();
    /// <summary>Runs an action on the UI thread later. Tests run it inline.</summary>
    public Action<Action> Post { get; init; } = action => Dispatcher.UIThread.Post(action);
    /// <summary>The clock for toasts and job estimates.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;
    /// <summary>Creates the app auto-updater. Tests can inject a fake backend.</summary>
    public Func<Func<Task<string?>>, Action, AppUpdater> CreateUpdater { get; init; } = AppUpdater.CreateDefault;
    /// <summary>Initiates graceful Avalonia desktop shutdown on the UI thread (for example after arming a Velopack
    /// <c>WaitExitThenApplyUpdates</c> restart). Tests leave this as a no-op.</summary>
    public Action ShutdownApplication { get; init; } = () => { };
}

/// <summary>The window shell and the only adapter from <see cref="LibraryModel"/> to the UI: it opens and releases the
/// library, marshals model changes onto the UI thread once, and composes the shelf, albums, import and settings view
/// models plus the current page.</summary>
public sealed class MainWindowViewModel : ViewModelBase
{
    private static readonly TimeSpan ActivationStatInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ToastDuration = TimeSpan.FromSeconds(3);
    private readonly MainWindowDependencies _dependencies;
    private LibraryLock? _lock;
    private LibraryModel? _model;
    private LibraryServices? _services;
    private IdentityBackfill? _backfill;
    private PreviewCache? _previews;
    /// <summary>Builds the open library's hover strips; null without a library or without the media tools.</summary>
    private HoverStripScheduler? _strips;
    private LibrarySnapshot _shown = LibrarySnapshot.Empty;
    private readonly SemaphoreSlim _navigation = new(1, 1);
    private Task<bool>? _closing;
    private Task? _opening;
    private object? _shownToast;
    private DateTime _lastActivationStat;
    private IReadOnlyList<string> _unavailableTools = [];
    private string _status = "Your original files stay untouched.";
    private string _toolWarning = "", _recoveryNotice = "", _toast = "";
    private bool _isDrawerOpen = true, _isDraggingTapes;
    /// <summary>The saved library that did not reopen at launch, and whether its folder was missing.</summary>
    private (string Root, bool Missing)? _unopened;
    private PageViewModel? _page;
    private readonly VideoPageSession _videoPageSession = new();
    private readonly AppUpdater _updater;

    public MainWindowViewModel(MainWindowDependencies dependencies)
    {
        _dependencies = dependencies;
        _updater = dependencies.CreateUpdater(PrepareForUpdateRestartAsync, dependencies.ShutdownApplication);
        Jobs = new JobQueue(OpenJobOutputAsync, dependencies.Time);
        Jobs.Finished += JobFinished;
        Jobs.Drained += LaneDrained;
        Jobs.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(JobQueue.ActiveCount)) return;
            UpdateCommands();
            _strips?.BusyChanged();
        };
        Shelf = new ShelfViewModel(CreatePreviewSession, (record, at) => OpenVideoAsync(record, at));
        Albums = new AlbumsViewModel(() => _model, Shelf, ShowToast, message => Status = message, RefreshView);
        Import = new ImportViewModel(() => _model, dependencies.CreateImporter, dependencies.Interaction, Jobs, () => ToolsReady && IsSettled,
            message => Status = message);
        var holders = new ShellVideoHolders(() => _strips, () => _previews, dependencies.Post);
        Trash = new TrashViewModel(() => _model, model => new VideoRemover(model, dependencies.Trash, holders), Shelf, Jobs, dependencies.Interaction,
            LeavePagesShowingAsync, () => IsSettled && _lock is not null, message => Status = message, RefreshView);
        Shelf.MoveToTrashCommand = Trash.MoveSelectedToTrashCommand;
        Settings = new SettingsViewModel(dependencies.Settings, dependencies.Sounds, dependencies.Interaction, () => _model, () => ToolsReady,
            OpenOrCreateLibraryAsync, () => IsSettled && !Jobs.HasActive, () => Page is null && !Jobs.HasActive, message => Status = message,
            _updater, dependencies.Post);
        Settings.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(SettingsViewModel.IsIndexing)) _strips?.BusyChanged(); };
        Settings.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(SettingsViewModel.ShelfLayout)) Shelf.FinishPutBack(); };
        Shelf.SelectionChanged += UpdateCommands;
        Shelf.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(ShelfViewModel.IsEmpty)) NotifyViewState(); };
        Albums.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(AlbumsViewModel.Current) or nameof(AlbumsViewModel.IsAddingVideos)) UpdateCommands();
        };

        OpenSettingsCommand = new AsyncCommand(_ => dependencies.Interaction.ShowSettingsAsync(Settings), context: "Settings");
        PlaySelectedCommand = new AsyncCommand(_ => FirstSelected() is { } record ? OpenVideoAsync(record) : Task.CompletedTask,
            () => Shelf.HasSelection, context: "Open video");
        TrimSelectedCommand = new AsyncCommand(_ => FirstSelected() is { } record ? OpenVideoAsync(record, tab: InspectorTab.Edit) : Task.CompletedTask,
            () => Shelf.SelectedCount == 1 && CanEditClips, context: "Trim or split");
        MergeSelectedCommand = new AsyncCommand(_ => OpenMergeAsync(), () => Shelf.SelectedCount >= 2 && CanEditClips, context: "Merge");
        DeleteSelectedCommand = new RelayCommand(() => DeleteTarget?.Execute(null), () => DeleteTarget?.CanExecute(null) == true);
        BackCommand = new AsyncCommand(_ => NavigateAsync(() => null), () => Page is not null, context: "Back to library");
        FocusSearchCommand = new AsyncCommand(_ => FocusSearchAsync(), context: "Search");
    }

    public string Title => "Home Video Library";

    /// <summary>The open library's model; null until a library is open.</summary>
    private string _libraryName = LibraryCatalog.DefaultName;
    public string LibraryName { get => _libraryName; private set => SetProperty(ref _libraryName, value); }

    public async Task RenameLibraryAsync(string name)
    {
        var model = _model ?? throw new InvalidOperationException("Open a library first.");
        await model.Catalog.SaveNameAsync(name);
        if (ReferenceEquals(model, _model)) LibraryName = name.Trim();
    }

    public LibraryModel? Model => _model;
    public TagIndex Tags => _model?.Snapshot.Tags ?? TagIndex.Empty;

    /// <summary>Tag autocomplete over the current snapshot's index: a pure read on the UI thread, so a tag saved on one
    /// video is suggested on the next as soon as its delta lands.</summary>
    public TagSuggestionProvider SuggestTags => (query, exclude, max) =>
        Tags.Suggest(query, max, exclude).Select(suggestion => new TagFrequency(suggestion.Tag, suggestion.Uses)).ToArray();

    public ShelfViewModel Shelf { get; }
    public AlbumsViewModel Albums { get; }
    public ImportViewModel Import { get; }
    public SettingsViewModel Settings { get; }
    public TrashViewModel Trash { get; }
    /// <summary>Background imports and edits, shown in the activity drawer.</summary>
    public JobQueue Jobs { get; }

    public AsyncCommand OpenSettingsCommand { get; }
    public AsyncCommand PlaySelectedCommand { get; }
    public AsyncCommand TrimSelectedCommand { get; }
    public AsyncCommand MergeSelectedCommand { get; }
    /// <summary>Delete: removes the selection from the shown album, or moves it to the trash when a trash is available.</summary>
    public RelayCommand DeleteSelectedCommand { get; }
    public AsyncCommand BackCommand { get; }
    /// <summary>Returns to the shelf (through the leave prompt) and asks the view to focus the search field.</summary>
    public AsyncCommand FocusSearchCommand { get; }

    /// <summary>Raised when the view should move keyboard focus to the search field.</summary>
    public event Action? SearchFocusRequested;

    public bool IsDrawerOpen { get => _isDrawerOpen; set => SetProperty(ref _isDrawerOpen, value); }
    public bool IsDraggingTapes { get => _isDraggingTapes; set => SetProperty(ref _isDraggingTapes, value); }
    public bool HasLibrary => _model is not null;
    public string EmptyTitle => !HasLibrary ? NoLibraryTitle : Shelf.SearchText.Trim().Length > 0 ? "No matching videos"
        : !Albums.IsAllVideos ? "No videos in this view" : "Your collection starts here";
    public string EmptyMessage => !HasLibrary ? NoLibraryMessage
        : Shelf.SearchText.Trim().Length > 0 ? "Try another description, tag or chapter, or clear your search to see the collection."
        : !Albums.IsAllVideos ? "Use Add videos to find videos outside this album, or return to All videos."
        : "Import your first videos to start your chronological collection. Your originals stay untouched.";
    private string NoLibraryTitle => _unopened switch
    {
        null => "A home for your home videos",
        { Missing: true } => "Library not found",
        _ => "Library could not be opened",
    };
    private string NoLibraryMessage => _unopened switch
    {
        null => "Create a library folder for your videos, or open one you already have. Your originals stay untouched.",
        (var root, true) => $"“{root}” could not be found. Reconnect its drive, or create or open another library.",
        (var root, false) => $"“{root}” could not be opened; the status line below says why.",
    };
    public int TotalCount => _shown.Videos.Count;

    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    /// <summary>Names the missing media tools and what they disable; empty when every tool answered.</summary>
    public string ToolWarning { get => _toolWarning; private set { if (SetProperty(ref _toolWarning, value)) OnPropertyChanged(nameof(HasToolWarning)); } }
    public bool HasToolWarning => ToolWarning.Length > 0;
    private bool ToolsReady => _unavailableTools.Count == 0;
    private bool CanEditClips => _model is not null && ToolsReady && IsSettled;
    private System.Windows.Input.ICommand? DeleteTarget => Albums.IsAllVideos ? Shelf.MoveToTrashCommand : Albums.RemoveSelectedCommand;

    /// <summary>Why new work must wait (the library is being switched or the window is closing), or null when it need not.</summary>
    private string? WaitReason => _closing is { IsCompleted: false } ? "The app is closing." : _opening is { IsCompleted: false } ? "A library is still opening." : null;
    private bool IsSettled => WaitReason is null;
    /// <summary>Set when <c>.cache/recovery</c> holds snapshots from a save that could not be rolled back; they are
    /// never deleted automatically.</summary>
    public string RecoveryNotice { get => _recoveryNotice; private set { if (SetProperty(ref _recoveryNotice, value)) OnPropertyChanged(nameof(HasRecoveryNotice)); } }
    public bool HasRecoveryNotice => RecoveryNotice.Length > 0;
    /// <summary>A short confirmation, such as an album drop; clears itself.</summary>
    public string Toast { get => _toast; private set { if (SetProperty(ref _toast, value)) OnPropertyChanged(nameof(HasToast)); } }
    public bool HasToast => Toast.Length > 0;

    /// <summary>The page shown instead of the shelf, or null for the shelf. Change it with <see cref="NavigateAsync"/>.</summary>
    public PageViewModel? Page
    {
        get => _page;
        private set
        {
            var previous = _page;
            if (!SetProperty(ref _page, value)) return;
            if (previous is not null) previous.PropertyChanged -= PagePropertyChanged;
            if (value is not null) value.PropertyChanged += PagePropertyChanged;
            Shelf.FinishPutBack();
            OnPropertyChanged(nameof(HasPage)); OnPropertyChanged(nameof(IsShelfShown)); OnPropertyChanged(nameof(IsChromeShown));
            OnPropertyChanged(nameof(ShowsShellBackKey));
            UpdateCommands();
        }
    }

    /// <summary>Whether the shell's own status bar shows; hidden while a page is immersive (fullscreen video).</summary>
    public bool IsChromeShown => Page is not { IsImmersive: true };

    /// <summary>Whether the shell shows its own ◀ LIBRARY key: for pages without one.</summary>
    public bool ShowsShellBackKey => Page is { HasBackKey: false };

    private void PagePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PageViewModel.IsImmersive)) OnPropertyChanged(nameof(IsChromeShown));
    }
    public bool HasPage => Page is not null;
    public bool IsShelfShown => Page is null;

    private VideoRecord? FirstSelected() => Shelf.SelectedRecords.FirstOrDefault();

    private TapePreviewSession? CreatePreviewSession(TapeViewModel tape) =>
        _strips is { } strips && !tape.IsMissing ? new TapePreviewSession(tape.Record, strips) : null;

    /// <summary>Opens a video's page, optionally starting at <paramref name="at"/> (a matched chapter) or on inspector
    /// <paramref name="tab"/> (EDIT for TRIM/SPLIT). When it cannot (the app is busy switching or closing, or the video or
    /// its file is gone) the status line says why.</summary>
    public Task OpenVideoAsync(VideoRecord video, TimeSpan? at = null, InspectorTab? tab = null)
    {
        if (_model is not { } model || _services is not { } services) return Refuse($"“{video.Label}” is no longer in the library.");
        if (CannotOpen(model, video) is { } reason) return Refuse(reason);
        return NavigateAsync(() =>
        {
            // Checked again: while this waited for another navigation, the video may have gone to a trash or left the library.
            if (CannotOpen(model, video) is { } refusal)
            {
                Status = refusal;
                return null;
            }
            var record = model.Snapshot.Find(video.Id)!;
            var indexed = new IndexedMetadataService(services.Metadata, model, _backfill);
            indexed.IndexingFailed += warning => Status = warning;
            return new VideoPageViewModel(new VideoPageDependencies
            {
                Record = record, Path = model.GetVideoPath(record), Metadata = indexed, Playback = _dependencies.CreatePlayback(),
                Snapshot = model.Snapshot, SuggestTags = SuggestTags, Session = _videoPageSession, Post = _dependencies.Post,
                StartAt = at ?? TimeSpan.Zero,
                StartTab = tab,
                Edits = ToolsReady ? ClipEditsFor(model) : null,
                Jobs = Jobs,
                Previews = ToolsReady ? _previews : null,
                Back = () => NavigateAsync(() => null),
                ShowAlbum = async album =>
                {
                    if (await NavigateAsync(() => null)) Albums.Current = Albums.Rows.FirstOrDefault(row => row.Id == album.Id);
                },
                AddToAlbum = album => Albums.AddToAlbumAsync(album.Id, [record.Id]),
                MoveToTrash = () => Trash.MoveToTrashAsync([record.Id]),
            });
        });
    }

    /// <summary>Why <paramref name="video"/> of <paramref name="model"/> cannot open now, or null when it can.</summary>
    private string? CannotOpen(LibraryModel model, VideoRecord video) =>
        WaitReason is { } reason ? $"“{video.Label}” cannot open yet. {reason}"
        : !ReferenceEquals(_model, model) || model.Snapshot.Find(video.Id) is not { } record ? $"“{video.Label}” is no longer in the library."
        : record.IsMissing ? $"The file for “{record.Label}” is missing, so it cannot open."
        : Trash.Holds(record.Id) ? $"“{record.Label}” is being moved to {PlatformText.TheTrash}."
        : null;

    private Task<bool> LeavePagesShowingAsync(IReadOnlyCollection<Guid> videoIds) =>
        Page is { } page && videoIds.Any(page.Shows) ? NavigateAsync(() => null) : Task.FromResult(true);

    private Task Refuse(string reason)
    {
        Status = reason;
        return Task.CompletedTask;
    }

    /// <summary>Opens the merge page for the selected videos, in shelf order. Refused, like <see cref="OpenVideoAsync"/>,
    /// while one of them cannot open.</summary>
    public Task OpenMergeAsync()
    {
        if (!CanEditClips || _model is not { } model || Shelf.SelectedCount < 2) return Task.CompletedTask;
        var selected = Shelf.SelectedRecords.ToArray();
        if (CannotOpen(model, selected) is { } reason) return Refuse(reason);
        return NavigateAsync(() =>
        {
            if (CannotOpen(model, selected) is { } refusal)
            {
                Status = refusal;
                return null;
            }
            var sources = selected.Select(record => model.Snapshot.Find(record.Id)!.ToLibraryVideo()).ToArray();
            return new MergePageViewModel(sources, ClipEditsFor(model), () => NavigateAsync(() => null), _dependencies.Time);
        });
    }

    private string? CannotOpen(LibraryModel model, IEnumerable<VideoRecord> videos) =>
        videos.Select(video => CannotOpen(model, video)).FirstOrDefault(reason => reason is not null);

    private ClipEdits ClipEditsFor(LibraryModel model) =>
        new(_dependencies.CreateClipEditing(model.Catalog), Jobs, outputs => PublishOutputsAsync(model, outputs))
        {
            PostEdit = new PostEditActions
            {
                RenameAsync = (videoId, title, token) => RenameVideoTitleAsync(model, videoId, title, token),
                TrashAsync = ids => ReferenceEquals(_model, model) ? Trash.MoveToTrashAsync(ids) : Task.FromResult<TrashRequest?>(null),
                OpenVideoAsync = videoId => OpenVideoByIdAsync(model, videoId),
                ResolveVideo = videoId => ResolveVideo(model, videoId),
                CreatePlayback = _dependencies.CreatePlayback,
                CreateScrubPreview = videoId => CreateScrubPreview(model, videoId),
                Post = _dependencies.Post,
                Time = _dependencies.Time,
            },
        };

    private ScrubPreviewViewModel? CreateScrubPreview(LibraryModel model, Guid videoId)
    {
        if (!ReferenceEquals(_model, model) || !ToolsReady || _previews is not { } previews) return null;
        if (model.Snapshot.Find(videoId) is not { IsMissing: false } record) return null;
        return new ScrubPreviewViewModel(record, model.GetVideoPath(record), previews, _dependencies.Time);
    }

    private PostEditVideoTarget? ResolveVideo(LibraryModel model, Guid videoId)
    {
        if (!ReferenceEquals(_model, model) || model.Snapshot.Find(videoId) is not { IsMissing: false } record) return null;
        return new PostEditVideoTarget(record.ToLibraryVideo(), model.GetVideoPath(record));
    }

    private Task OpenVideoByIdAsync(LibraryModel model, Guid videoId)
    {
        if (!ReferenceEquals(_model, model) || model.Snapshot.Find(videoId) is not { } record)
            return Refuse("That video is no longer in the library.");
        return OpenVideoAsync(record);
    }

    /// <summary>Writes a new title into a library video's MKV and refreshes the library index. Refuses while the app is
    /// switching/closing or while a job or trash request holds the file.</summary>
    private async Task RenameVideoTitleAsync(LibraryModel model, Guid videoId, string newTitle, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(newTitle))
            throw new ArgumentException("Enter a title before renaming.", nameof(newTitle));

        var record = EnsureRenameAllowed(model, videoId);
        var services = _services!;
        var video = record.ToLibraryVideo();
        var indexed = new IndexedMetadataService(services.Metadata, model, _backfill);
        indexed.IndexingFailed += warning => Status = warning;
        var metadata = await indexed.ReadAsync(video, cancellationToken);
        // Re-check after the async read in case a job, trash request, or library switch started meanwhile.
        EnsureRenameAllowed(model, videoId);
        await indexed.SaveAsync(video, metadata with { Title = newTitle.Trim() }, cancellationToken);
    }

    private VideoRecord EnsureRenameAllowed(LibraryModel model, Guid videoId)
    {
        if (WaitReason is { } reason)
            throw new InvalidOperationException($"Cannot rename right now. {reason}");
        if (!ReferenceEquals(_model, model) || _services is null)
            throw new InvalidOperationException("The library is no longer open.");
        if (Jobs.Holds(videoId))
            throw new InvalidOperationException("Wait for the running edit on this video to finish before renaming.");
        if (Trash.Holds(videoId))
            throw new InvalidOperationException($"This video is being moved to {PlatformText.TheTrash}.");
        if (model.Snapshot.Find(videoId) is not { } record)
            throw new InvalidOperationException("That video is no longer in the library.");
        if (record.IsMissing)
            throw new InvalidOperationException("The video file is missing, so it cannot be renamed.");
        return record;
    }

    private static async Task PublishOutputsAsync(LibraryModel model, IReadOnlyList<LibraryVideo> videos)
    {
        var errors = new List<string>();
        foreach (var video in videos)
        {
            var record = await model.UpsertFromFileAsync(video, CancellationToken.None);
            if (record.State != VideoRecordState.Ok) errors.Add($"{record.Label}: {record.Error}");
        }
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(" ", errors));
    }

    private async Task FocusSearchAsync()
    {
        if (!await NavigateAsync(() => null)) return;
        IsDrawerOpen = true;
        SearchFocusRequested?.Invoke();
    }

    /// <summary>Leaves the current page (asking about unsaved changes) and shows <paramref name="next"/>'s page, or the
    /// shelf when it returns null. Returns false when the current page stays. Navigations run one at a time, so two
    /// prompts never stack; a page must not navigate from its own <see cref="PageViewModel.LoadAsync"/>.</summary>
    public Task<bool> NavigateAsync(Func<PageViewModel?> next) => NavigateAsync(next, cancelJobs: null);

    /// <param name="cancelJobs">See <see cref="PageViewModel.CanLeaveAsync"/>.</param>
    private async Task<bool> NavigateAsync(Func<PageViewModel?> next, Func<Task>? cancelJobs)
    {
        await _navigation.WaitAsync();
        try
        {
            if (Page is { } current)
            {
                if (!await current.CanLeaveAsync(_dependencies.Interaction, cancelJobs)) return false;
                Page = null;
                await current.DisposeAsync();
            }
            if (next() is not { } page) return true;
            Page = page;
            try { await page.LoadAsync(); }
            catch
            {
                Page = null;
                await page.DisposeAsync();
                throw;
            }
            return true;
        }
        finally { _navigation.Release(); }
    }

    /// <summary>Refuses to close while work is queued or running. Otherwise settles and leaves the page (asking about
    /// unsaved changes), then releases the library. Repeated requests share the current close operation; a refused
    /// close never schedules a later quit or cancels work.</summary>
    public Task<bool> RequestCloseAsync()
    {
        if (_closing is not { IsCompleted: false })
        {
            _closing = CloseAsync();
            UpdateCommands();
        }
        return UpdateCommandsAfterAsync(_closing);
    }

    private async Task<bool> CloseAsync()
    {
        var status = Status;
        try
        {
            if (_opening is { } opening) await opening;
            if (await RefuseCloseWhileWorkingAsync()) return false;
            if (Page is { } page)
            {
                Status = "Finishing the current operation, then closing…";
                await page.SettleForCloseAsync();
            }
            if (!await NavigateAsync(() => null)) return false;
            if (await RefuseCloseWhileWorkingAsync()) return false;
            status = Status;
            await ReleaseLibraryAsync();
            return true;
        }
        finally { Status = status; }
    }

    private async Task<bool> RefuseCloseWhileWorkingAsync()
    {
        if (!Jobs.HasActive) return false;
        await _dependencies.Interaction.ShowErrorAsync("CAN’T QUIT YET",
            "Work is still running. Wait for it to finish, or cancel it in Activity, before quitting.");
        return true;
    }

    private Task<string?> PrepareForUpdateRestartAsync()
    {
        var ready = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dependencies.Post(() => _ = PrepareForUpdateRestartOnUiThreadAsync(ready));
        return ready.Task;
    }

    private async Task PrepareForUpdateRestartOnUiThreadAsync(TaskCompletionSource<string?> ready)
    {
        try
        {
            if (BusyForUpdateReason() is { } busy)
            {
                ready.TrySetResult(busy);
                return;
            }
            if (!await RequestCloseAsync())
            {
                ready.TrySetResult("Finish active work before restarting to update.");
                return;
            }
            ready.TrySetResult(null);
        }
        catch (Exception exception)
        {
            ready.TrySetException(exception);
        }
    }

    internal string? BusyForUpdateReason()
    {
        if (!IsSettled) return "Wait for the library to finish opening or closing before restarting to update.";
        if (Jobs.HasActive) return "Wait for active jobs in Activity to finish before restarting to update.";
        if (Settings.IsIndexing) return "Wait for the library refresh to finish before restarting to update.";
        if (Page?.HasUnsavedWork == true) return "Save or discard your unsaved changes before restarting to update.";
        return null;
    }

    /// <summary>Awaits a library switch or close and then re-checks the commands it held off: only once it has
    /// completed does <see cref="IsSettled"/> read true.</summary>
    private async Task<T> UpdateCommandsAfterAsync<T>(Task<T> flow)
    {
        try { return await flow; }
        finally { UpdateCommands(); }
    }

    private async Task UpdateCommandsAfterAsync(Task flow)
    {
        try { await flow; }
        finally { UpdateCommands(); }
    }

    /// <summary>Stops work on the open library and gives up its lock. The lock is released even if stopping fails.</summary>
    internal async Task ReleaseLibraryAsync()
    {
        try { await Settings.StopIndexAsync(); }
        finally
        {
            if (_model is { } model) model.Changed -= OnModelChanged;
            // Strip builds write into the library, so they stop before its lock is released.
            if (_strips is { } strips)
            {
                _strips = null;
                await strips.DisposeAsync();
            }
            _lock?.Dispose(); _lock = null;
        }
    }

    /// <summary>Applies the saved settings and reopens the saved library. When it does not reopen, the empty shelf says
    /// which folder was missing or could not be opened.</summary>
    public async Task RestoreLibraryAsync()
    {
        _ = _updater.CheckForUpdatesOnStartupAsync();
        try
        {
            await Settings.LoadAsync();
            if (await _dependencies.Settings.LoadRootAsync() is not { } root) return;
            // Opening never creates, so a folder that lost its catalog counts as missing too.
            var missing = !await Task.Run(() => LibraryFolder.IsLibrary(root));
            if (!missing) await OpenLibraryAsync(root);
            if (HasLibrary) return;
            _unopened = (root, missing);
            NotifyViewState();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { Status = exception.Message; }
    }

    /// <summary>Opens (and if needed migrates) an existing library; see <see cref="OpenOrCreateLibraryAsync"/>.</summary>
    public Task OpenLibraryAsync(string root) => OpenOrCreateLibraryAsync(root, create: false);

    /// <summary>Opens (and if needed migrates) a library. The new library is locked (refused if another instance has
    /// it), initialized and loaded first; a failure there leaves the current library as it was. Then the open page is
    /// left through the leave prompt (keeping it releases the new lock), and only then is the old library released and
    /// the background refresh started. Reopening the open library just refreshes it. Background jobs must have
    /// finished, and new work waits until the switch completes. The returned task never faults: it gives the reason of a
    /// failure, which is also on the status line, or null when the library opened or the user kept the open page.</summary>
    /// <param name="create">Whether to create the library if there is none at <paramref name="root"/>; otherwise that is a
    /// failure and nothing is written. Creating leaves the open page first.</param>
    private Task<string?> OpenOrCreateLibraryAsync(string root, bool create)
    {
        if (WaitReason is { } reason) return Task.FromResult<string?>(reason);
        if (Jobs.HasActive)
        {
            Status = "Wait for the running imports and edits to finish (see Activity), then switch libraries.";
            return Task.FromResult<string?>(Status);
        }
        var opening = SwitchLibraryAsync(root, create);
        _opening = opening;
        UpdateCommands();
        return UpdateCommandsAfterAsync(opening);
    }

    private const string NotSwitched = "The library was not switched; the open page has work to finish or save first.";

    private async Task<string?> SwitchLibraryAsync(string root, bool create)
    {
        string? failure;
        try { failure = await SwitchLibraryCoreAsync(root, create); }
        catch (Exception exception)
        {
            failure = "The library could not be opened: " + exception.Message;
            AppErrors.Report(exception, "Open library");
        }
        if (failure is not null) Status = failure;
        return failure;
    }

    private async Task<string?> SwitchLibraryCoreAsync(string root, bool create)
    {
        var paths = new LibraryPaths(root);
        if (_lock is { } held && string.Equals(held.Paths.RootDirectory, paths.RootDirectory,
                OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
        {
            await Settings.RefreshIndexAsync();
            return null;
        }
        if (!create && !await Task.Run(() => LibraryFolder.IsLibrary(paths.RootDirectory)))
            return $"There is no library at “{paths.RootDirectory}”.";
        // Settled before anything is written, so declining leaves no empty library behind.
        if (create && !await NavigateAsync(() => null)) { Status = NotSwitched; return null; }
        // The folder was chosen before the prompts, which may have been open for a while.
        if (create && !await Task.Run(() => LibraryFolder.IsFree(paths.RootDirectory)))
            return $"“{paths.RootDirectory}” is in use now. Choose where to create the library again.";
        LibraryLock? owner = null;
        LibraryModel model;
        LibraryServices services;
        LibraryLoadResult load;
        string libraryName;
        IReadOnlyList<string> unavailable;
        int recoverySnapshots;
        var publications = PublishRecovery.None;
        try
        {
            owner = await Task.Run(() => LibraryLock.TryAcquire(paths));
            if (owner is null)
                return "This library is open in another Home Video Library window. Close it there, then open it here.";
            var catalog = new LibraryCatalog(paths);
            await Task.Run(() => catalog.InitializeAsync());
            libraryName = await catalog.ReadNameAsync();
            var tools = FindUnavailableToolsAsync();
            // Recovery may move committed videos out of scratch, so scratch is swept only after it succeeded.
            var recovered = false;
            try { publications = await LibraryPublisher.RecoverAsync(catalog, owner); recovered = true; }
            catch (Exception exception) { Trace.TraceWarning($"Could not finish interrupted publications: {exception}"); }
            if (recovered)
            {
                try { await _dependencies.SweepScratch(owner, CancellationToken.None); }
                catch (Exception exception) { Trace.TraceWarning($"Could not sweep temporary files: {exception}"); }
            }
            services = _dependencies.CreateServices(catalog);
            model = new LibraryModel(catalog, services.Files);
            load = await Task.Run(() => model.LoadAsync());
            recoverySnapshots = CountRecoverySnapshots(paths);
            unavailable = await tools;
        }
        catch (Exception exception)
        {
            owner?.Dispose();
            return exception.Message;
        }

        try
        {
            if (!await NavigateAsync(() => null))
            {
                owner.Dispose();
                Status = NotSwitched;
                return null;
            }
            await _dependencies.Settings.SaveRootAsync(paths.RootDirectory);
            await ReleaseLibraryAsync();
        }
        catch
        {
            owner.Dispose();
            throw;
        }
        _lock = owner; _model = model; _services = services; _previews = new PreviewCache(paths, services.Files);
        LibraryName = libraryName;
        _backfill = services.Identity is { } identity ? new IdentityBackfill(model, identity) : null;
        if (unavailable.Count == 0)
        {
            var store = new HoverStripStore(paths, services.Files);
            _ = store.LoadAsync(model.Snapshot.Videos.Keys.ToHashSet());
            _strips = new HoverStripScheduler(store, model.GetVideoPath, () => Jobs.HasActive || Settings.IsIndexing);
        }
        _unavailableTools = unavailable;
        ToolWarning = DescribeUnavailable(unavailable);
        Settings.ToolHealth = unavailable.Count == 0 ? "FFmpeg and MKVToolNix are installed." : ToolWarning;
        RecoveryNotice = recoverySnapshots == 0 ? "" :
            $"{recoverySnapshots} metadata recovery snapshot(s) are in {MatroskaMetadataService.RecoveryDirectory(paths)}. " +
            "A save could not restore its video's previous metadata; the README explains how to restore it by hand.";
        if (publications.Quarantined > 0)
            RecoveryNotice += $" {publications.Quarantined} video(s) from an interrupted import or edit are in " +
                $"{LibraryPublisher.OrphanedDirectory(paths)}; import them again to add them to the library.";
        if (publications.Stuck > 0)
            RecoveryNotice += $" {publications.Stuck} video(s) in {paths.VideosDirectory} still have temporary names; see the log.";
        if (publications.Unregistered.Count > 0)
            RecoveryNotice += $" {publications.Unregistered.Count} video file(s) in {paths.VideosDirectory} are not in the library " +
                $"({string.Join(", ", publications.Unregistered.Take(3))}{(publications.Unregistered.Count > 3 ? ", …" : "")}); import them to add them.";
        RecoveryNotice = RecoveryNotice.Trim();
        Settings.LibraryRoot = paths.RootDirectory;
        _shown = LibrarySnapshot.Empty;
        Shelf.ClearSelection();
        Shelf.SearchText = "";
        Albums.Current = null;
        OnPropertyChanged(nameof(HasLibrary)); OnPropertyChanged(nameof(Model));
        model.Changed += OnModelChanged;
        RefreshView();
        _strips?.Enqueue(model.Snapshot.Chronological);
        Status = $"{load.Videos} videos in your library" + (load.Pending > 0 ? $" · reading {load.Pending} for the first time…" : "")
            + string.Concat(load.Issues.Select(issue => Environment.NewLine + issue));
        _ = Settings.RefreshIndexAsync();
        if (_backfill is { } backfill && ToolsReady)
            _ = BackfillJob.RunAsync(Jobs, backfill, id => Volatile.Read(ref _page)?.Shows(id) == true,
                () => ReferenceEquals(_model, model) && IsSettled);
        return null;
    }

    private static int CountRecoverySnapshots(LibraryPaths paths)
    {
        var directory = MatroskaMetadataService.RecoveryDirectory(paths);
        try { return Directory.Exists(directory) ? Directory.EnumerateFileSystemEntries(directory).Count() : 0; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return 0; }
    }

    private async Task<IReadOnlyList<string>> FindUnavailableToolsAsync()
    {
        try { return await _dependencies.FindUnavailableTools(CancellationToken.None); }
        catch (Exception exception)
        {
            Trace.TraceWarning($"Could not check media tools: {exception}");
            return [];
        }
    }

    private static string DescribeUnavailable(IReadOnlyList<string> tools) => tools.Count == 0 ? "" :
        $"Missing or too old: {string.Join(", ", tools)}. Install FFmpeg and MKVToolNix (see README), then reopen the library. " +
        "Until then importing, clip editing, library refresh and hover previews are off.";

    /// <summary>Checks file stamps when the window regains focus (at most every 10 s) and reads what changed.</summary>
    public async Task WindowActivatedAsync()
    {
        if (_model is not { } model || Settings.IsIndexing || !IsSettled || !ToolsReady
            || DateTime.UtcNow - _lastActivationStat < ActivationStatInterval) return;
        _lastActivationStat = DateTime.UtcNow;
        try
        {
            if (await Task.Run(() => model.StatPassAsync()) > 0 && model == _model) await Settings.RefreshIndexAsync();
        }
        catch (Exception exception) { Trace.TraceWarning($"Activation refresh failed: {exception}"); }
    }

    /// <summary>Shows an unexpected error reported by <see cref="AppErrors"/>.</summary>
    public void ShowError(string message) => _dependencies.Post(() => Status = message);

    // The model publishes snapshots on its writer thread; this is the single hop onto the UI thread.
    private void OnModelChanged(LibraryDelta delta) => _dependencies.Post(() =>
    {
        if (_model is not { } model) return;
        // Deltas queue up while the UI is busy; the first posted refresh shows the latest snapshot and the rest find
        // nothing new.
        if (!ReferenceEquals(model.Snapshot, _shown)) RefreshView();
        // A delta from a library that has since been closed names no video of this one.
        _strips?.Enqueue(delta.Added.Concat(delta.Updated).Select(model.Snapshot.Find).OfType<VideoRecord>());
    });

    /// <summary>Shows the model's current snapshot in every part of the window.</summary>
    private void RefreshView()
    {
        var snapshot = _model?.Snapshot ?? LibrarySnapshot.Empty;
        _shown = snapshot;
        Albums.Apply(snapshot);
        Shelf.Apply(snapshot, Albums.Filter);
        Trash.UpdateCommands();
        Page?.OnLibraryChanged(snapshot);
        OnPropertyChanged(nameof(Tags)); OnPropertyChanged(nameof(TotalCount));
    }

    private void NotifyViewState()
    {
        foreach (var name in new[] { nameof(EmptyTitle), nameof(EmptyMessage) })
            OnPropertyChanged(name);
    }

    private void UpdateCommands()
    {
        Import.UpdateCommands();
        Settings.UpdateCommands();
        Trash.UpdateCommands();
        foreach (var command in new[] { PlaySelectedCommand, TrimSelectedCommand, MergeSelectedCommand, BackCommand })
            command.RaiseCanExecuteChanged();
        DeleteSelectedCommand.RaiseCanExecuteChanged();
    }

    private async Task OpenJobOutputAsync(JobViewModel job)
    {
        if (job.Outcome?.Outputs.FirstOrDefault() is not { } id) return;
        if (_model?.Snapshot.Find(id) is { } record) await OpenVideoAsync(record);
        else Status = $"The video from “{job.Title}” is no longer in the library.";
    }

    /// <summary>A failure is announced at once; successes wait for the lane's summary. An imported video glows on the shelf
    /// from now on.</summary>
    private void JobFinished(JobViewModel job)
    {
        if (job is { Lane: JobLane.Import, Outcome: { IsSkipped: false, Outputs: { Count: > 0 } imported } })
        {
            // The model has the video already, but its change may still be on its way here.
            if (_model is { } model && !ReferenceEquals(model.Snapshot, _shown)) RefreshView();
            Shelf.MarkNew(imported);
        }
        if (!job.HasFailed) return;
        ShowToast($"{job.Title}: {job.StatusText}");
        Play(ClickSoundKind.Rubber);
    }

    /// <summary>One toast and one chime per batch of jobs, for example "Imported 48 · 2 failed". The render lane also
    /// runs trash and metadata jobs, so its batches are counted as finished jobs, not renders.</summary>
    private void LaneDrained(JobBatch batch)
    {
        if (batch.Succeeded + batch.Failed + batch.Skipped == 0) return;
        var done = (batch.Lane == JobLane.Import ? "Imported " : "Finished ") + batch.Succeeded;
        ShowToast(done + (batch.Skipped > 0 ? $" · {batch.Skipped} skipped" : "") +
            (batch.Failed > 0 ? $" · {batch.Failed} failed" : ""));
        if (batch.Succeeded > 0) Play(ClickSoundKind.Chime);
    }

    private void Play(ClickSoundKind sound)
    {
        if (_dependencies.Sounds.IsEnabled) _dependencies.Sounds.Play(sound);
    }

    /// <summary>Shows <paramref name="message"/> as a toast (and on the status line) for a few seconds; a newer toast
    /// replaces it and restarts the time.</summary>
    private void ShowToast(string message)
    {
        var shown = _shownToast = new object();
        Toast = message; Status = message;
        _ = HideToastAsync(shown);
    }

    private async Task HideToastAsync(object shown)
    {
        await Task.Delay(ToastDuration, _dependencies.Time);
        // An older toast's delay can end after a newer toast is shown; only the newest one's clears it.
        if (ReferenceEquals(_shownToast, shown)) Toast = "";
    }
}
