using System.Collections.ObjectModel;
using HomeVideoLibrary.Core;
using HomeVideoLibrary.Desktop.ViewModels.VideoPage;
using HomeVideoLibrary.Infrastructure;
using HomeVideoLibrary.UI.Logic;

namespace HomeVideoLibrary.Desktop.ViewModels.Editing;

/// <summary>One clip in the merge order.</summary>
public sealed class MergeSource(LibraryVideo video) : ViewModelBase
{
    private int _orderNumber;
    private bool _isSelected;

    public LibraryVideo Video { get; } = video;
    public string Label => Video.Label;
    public string DurationText => ScrubTimeline.FormatTimestamp(Video.Duration);
    public double DurationWeight => Math.Max(1.0, Video.Duration.TotalSeconds);

    /// <summary>The resource key of the clip's spine accent, so the row matches its tape on the shelf.</summary>
    public string AccentKey => SpineStyle.For(Video.Id).AccentKey;

    /// <summary>1-based position in the merge order, shown on the timeline strip and clip list.</summary>
    public int OrderNumber
    {
        get => _orderNumber;
        internal set
        {
            if (!SetProperty(ref _orderNumber, value)) return;
            OnPropertyChanged(nameof(TimelineToolTip));
            OnPropertyChanged(nameof(TimelineAccessibleName));
        }
    }

    public string TimelineToolTip => $"#{OrderNumber} · {Label} · {DurationText}";
    public string TimelineAccessibleName => $"Clip {OrderNumber}: {Label}, {DurationText}";
    public string MoveUpAccessibleName => $"Move {Label} earlier";
    public string MoveDownAccessibleName => $"Move {Label} later";
    public string RemoveAccessibleName => $"Remove {Label} from merge";

    public bool IsSelected { get => _isSelected; internal set => SetProperty(ref _isSelected, value); }
}

/// <summary>Joins two or more videos, in an order the user arranges, into one new video made by a render job.
/// Once merged, embeds an inline preview player and offers easy renaming and Trash cleanup for all involved videos.</summary>
public sealed class MergePageViewModel : PageViewModel
{
    private const string MergePreviewTooltip = "Play or pause this video in the preview above";

    /// <summary>Immutable background-readable snapshot for thread-safe <see cref="Shows"/> checks.</summary>
    private sealed record ShownState(bool IsMerged, Guid? PreviewingId, IReadOnlySet<Guid> SourceIds);

    private readonly ClipEdits _edits;
    private readonly CancellationTokenSource _lifetime = new();
    private ShownState _shown;
    private Guid? _previewingVideoId;
    private Guid? _mergedVideoId;
    private int _previewGeneration;
    private MergeSource? _selectedSource;
    private string _outputTitle = "";
    private JobViewModel? _job;
    private string? _mergedTitle;
    private VideoPreviewDeckViewModel? _previewDeck;
    private string _fallbackPreviewStatus = "";
    private Task _closingDeck = Task.CompletedTask;
    private EditableVideoRowViewModel? _mergedOutputRow;
    private IReadOnlyList<EditableVideoRowViewModel> _sourceCleanupRows = [];
    private IReadOnlyList<LibraryVideo> _mergedOrder = [];

    /// <param name="edits">Plans the merge and runs it as a render job, which keeps running if the page closes.</param>
    /// <param name="back">Returns to the library.</param>
    /// <param name="time">Clock for the plan delay; tests pass a fake.</param>
    public MergePageViewModel(IReadOnlyList<LibraryVideo> sources, ClipEdits edits, Func<Task> back, TimeProvider? time = null)
    {
        if (sources.Count < 2) throw new ArgumentException("Select at least two videos to merge.", nameof(sources));
        _edits = edits;
        Sources = new ObservableCollection<MergeSource>(sources.Select(video => new MergeSource(video)));
        _shown = new ShownState(false, null, sources.Select(video => video.Id).ToHashSet());
        RenumberSources();
        Plan = new PlanReadout(time ?? TimeProvider.System);
        MoveUpCommand = new RelayCommand(() => MoveSelected(-1), () => CanMove(-1));
        MoveDownCommand = new RelayCommand(() => MoveSelected(1), () => CanMove(1));
        MoveItemUpCommand = new RelayCommand<MergeSource>(source => MoveItem(source, -1), source => CanMoveItem(source, -1));
        MoveItemDownCommand = new RelayCommand<MergeSource>(source => MoveItem(source, 1), source => CanMoveItem(source, 1));
        RemoveSourceCommand = new RelayCommand<MergeSource>(RemoveSource, source => IsEditing && source is not null && Sources.Count > 2);
        SelectSourceCommand = new RelayCommand<MergeSource>(source => { if (source is not null) SelectedSource = source; });
        SaveCommand = new RelayCommand(Save, () => Plan.IsReady && IsEditing);
        Plan.PropertyChanged += PlanPropertyChanged;
        BackCommand = new AsyncCommand(_ => back(), context: "Back to library");
        SelectAllSourcesCommand = new RelayCommand(() => SetAllTrashSelection(true), () => HasUnselectedTrashableSources);
        ClearSourceSelectionCommand = new RelayCommand(() => SetAllTrashSelection(false), () => SelectedForTrashCount > 0);
        TrashSelectedCommand = new AsyncCommand(_ => TrashSelectedSourcesAsync(), () => SelectedForTrashCount > 0,
            onError: exception => SetPreviewStatus(exception.Message), context: $"Move originals {PlatformText.ToTrash}");
        OpenMergedCommand = new AsyncCommand(_ => OpenMergedVideoAsync(),
            () => IsMerged && _mergedVideoId is not null && _edits.PostEdit is not null && MergedOutputRow is not { IsTrashed: true },
            onError: exception => SetPreviewStatus(exception.Message), context: "Open merged video");
    }

    /// <summary>The clips in output order. Reordering moves items, so rows and the selection survive it.</summary>
    public ObservableCollection<MergeSource> Sources { get; }

    public MergeSource? SelectedSource
    {
        get => _selectedSource;
        set
        {
            var previous = _selectedSource;
            if (!SetProperty(ref _selectedSource, value)) return;
            if (previous is not null) previous.IsSelected = false;
            if (value is not null) value.IsSelected = true;
            OnPropertyChanged(nameof(SelectedIndex));
            MoveUpCommand.RaiseCanExecuteChanged();
            MoveDownCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Where <see cref="SelectedSource"/> is in the order, or -1; a list shows the selection by it, so a
    /// reorder moves the highlight with the clip.</summary>
    public int SelectedIndex => SelectedSource is { } source ? Sources.IndexOf(source) : -1;

    public TimeSpan TotalDuration => Sources.Aggregate(TimeSpan.Zero, (total, source) => total + source.Video.Duration);
    public string TotalDurationText => ScrubTimeline.FormatTimestamp(TotalDuration);

    /// <summary>The new video's title; empty lets the service name it.</summary>
    public string OutputTitle { get => _outputTitle; set => SetProperty(ref _outputTitle, value); }

    /// <summary>Whether the merge is lossless or which clips it re-encodes, refreshed after reordering pauses.</summary>
    public PlanReadout Plan { get; }

    public string SaveButtonLabel => Plan.ActionLabel == "RENDER" ? "RENDER MERGED COPY" : "SAVE MERGED COPY";

    /// <summary>The latest merge started here, shown with its progress and CANCEL; null until one starts.</summary>
    public JobViewModel? Job { get => _job; private set => SetProperty(ref _job, value); }

    /// <summary>Whether the order, title and SAVE are offered: before a merge is queued, and again after it fails or is
    /// cancelled so it can be retried. A queued, running or finished merge takes the form away, so it cannot be saved
    /// twice.</summary>
    public bool IsEditing => Job is null or { State: JobState.Failed or JobState.Cancelled };

    public bool IsMerged => Job is { State: JobState.Succeeded };

    /// <summary>The new video's title once merged; its link opens it through <see cref="JobViewModel.OpenCommand"/>.</summary>
    public string? MergedTitle { get => _mergedTitle; private set => SetProperty(ref _mergedTitle, value); }

    /// <summary>Reusable inline preview deck for the finished merged video and any source clip the user wants to compare.</summary>
    public VideoPreviewDeckViewModel? PreviewDeck
    {
        get => _previewDeck;
        private set
        {
            if (!SetProperty(ref _previewDeck, value)) return;
            OnPropertyChanged(nameof(PreviewPlayer));
            OnPropertyChanged(nameof(HasPreviewPlayer));
        }
    }

    public PlayerViewModel? PreviewPlayer => PreviewDeck?.Player;
    public bool HasPreviewPlayer => PreviewDeck is not null;

    /// <summary>Status or error message shown when no inline preview deck is currently mounted.</summary>
    public string FallbackPreviewStatus { get => _fallbackPreviewStatus; private set => SetProperty(ref _fallbackPreviewStatus, value); }

    /// <summary>Inline rename/preview/open row for the newly created merged video.</summary>
    public EditableVideoRowViewModel? MergedOutputRow { get => _mergedOutputRow; private set => SetProperty(ref _mergedOutputRow, value); }

    /// <summary>Inline rename/preview/trash rows for every original clip involved in the merge.</summary>
    public IReadOnlyList<EditableVideoRowViewModel> SourceCleanupRows { get => _sourceCleanupRows; private set => SetProperty(ref _sourceCleanupRows, value); }

    public int SelectedForTrashCount => _sourceCleanupRows.Count(row => row.IsSelectedForTrash && !row.IsTrashed);
    public bool HasTrashableSources => _sourceCleanupRows.Any(row => !row.IsTrashed);
    public bool HasUnselectedTrashableSources => _sourceCleanupRows.Any(row => !row.IsTrashed && !row.IsSelectedForTrash);
    public string TrashSelectedLabel => SelectedForTrashCount switch
    {
        0 => $"{PlatformText.TrashKey} SELECTED",
        1 => $"{PlatformText.TrashKey} 1 ORIGINAL",
        var n => $"{PlatformText.TrashKey} {n} ORIGINALS",
    };
    public string OriginalsHelperText => HasTrashableSources
        ? $"Check the merged preview above, rename any video, or move the original clips you no longer need {PlatformText.ToTrash}."
        : $"All original clips have been moved {PlatformText.ToTrash}.";

    /// <summary>The page's toolbar has its own LIBRARY key (and Esc).</summary>
    public override bool HasBackKey => true;

    public override bool Shows(Guid videoId)
    {
        var shown = Volatile.Read(ref _shown);
        return shown.IsMerged ? shown.PreviewingId == videoId : shown.SourceIds.Contains(videoId);
    }

    public RelayCommand MoveUpCommand { get; }
    public RelayCommand MoveDownCommand { get; }
    public RelayCommand<MergeSource> MoveItemUpCommand { get; }
    public RelayCommand<MergeSource> MoveItemDownCommand { get; }
    public RelayCommand<MergeSource> RemoveSourceCommand { get; }
    public RelayCommand<MergeSource> SelectSourceCommand { get; }

    /// <summary>Queues a render job for the planned order. Disabled while the plan is not ready and while the form is not
    /// offered (see <see cref="IsEditing"/>).</summary>
    public RelayCommand SaveCommand { get; }
    public AsyncCommand BackCommand { get; }
    public RelayCommand SelectAllSourcesCommand { get; }
    public RelayCommand ClearSourceSelectionCommand { get; }
    public AsyncCommand TrashSelectedCommand { get; }
    public AsyncCommand OpenMergedCommand { get; }

    public override Task LoadAsync()
    {
        Plan.RequestNow(PlanAsync(Sources.Select(source => source.Video).ToArray()));
        return Task.CompletedTask;
    }

    public override void OnLibraryChanged(LibrarySnapshot snapshot)
    {
        if (!IsMerged) return;
        LibraryVideo? Find(Guid id) => snapshot.Find(id) is { IsMissing: false } record ? record.ToLibraryVideo() : null;
        MergedOutputRow?.SyncFromLibrary(Find(MergedOutputRow.Id));
        if (MergedOutputRow is { IsTrashed: false }) MergedTitle = MergedOutputRow.SavedTitle;
        foreach (var row in _sourceCleanupRows) row.SyncFromLibrary(Find(row.Id));
        if (_previewingVideoId is { } activeId)
        {
            if (Find(activeId) is { } current)
            {
                if (PreviewDeck is { } deck)
                    deck.Label = activeId == _mergedVideoId ? $"MERGED VIDEO · {current.Label}" : $"ORIGINAL CLIP · {current.Label}";
            }
            else if (_mergedVideoId is { } mergedId && activeId != mergedId && MergedOutputRow is { IsTrashed: false })
            {
                _ = SwitchPreviewToRowAsync(MergedOutputRow, autoPlay: false);
            }
            else
            {
                _ = ClearPreviewDeckAsync("The previewed video is no longer in the library.");
            }
        }
        UpdateCleanupCommands();
    }

    public override async Task<bool> CanLeaveAsync(IInteraction interaction, Func<Task>? cancelJobs = null)
    {
        await SettlePendingRenamesAsync();
        return true;
    }

    public override Task SettleForCloseAsync() => SettlePendingRenamesAsync();

    public override async ValueTask DisposeAsync()
    {
        if (_lifetime.IsCancellationRequested) return;
        _lifetime.Cancel();
        Plan.PropertyChanged -= PlanPropertyChanged;
        Plan.Dispose();
        if (PreviewDeck is { } deck)
        {
            PreviewDeck = null;
            await deck.DisposeAsync();
        }
        await _closingDeck;
        _lifetime.Dispose();
    }

    private Task SettlePendingRenamesAsync()
    {
        var pending = _sourceCleanupRows.Select(row => row.SaveTitleCommand.Completion).ToList();
        if (_mergedOutputRow is { } merged) pending.Add(merged.SaveTitleCommand.Completion);
        return pending.Count == 0 ? Task.CompletedTask : Task.WhenAll(pending);
    }

    private void PlanPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(PlanReadout.State)) return;
        OnPropertyChanged(nameof(SaveButtonLabel));
        SaveCommand.RaiseCanExecuteChanged();
    }

    private bool CanMove(int direction) =>
        IsEditing && SelectedSource is { } source && CanMoveItem(source, direction);

    private bool CanMoveItem(MergeSource? source, int direction) =>
        IsEditing && source is not null && Sources.IndexOf(source) is >= 0 and var current && current + direction is var target && target >= 0 && target < Sources.Count;

    private void MoveSelected(int direction) => MoveItem(SelectedSource, direction);

    private void MoveItem(MergeSource? source, int direction)
    {
        if (!CanMoveItem(source, direction)) return;
        var current = Sources.IndexOf(source!);
        Sources.Move(current, current + direction);
        RenumberSources();
        OnPropertyChanged(nameof(SelectedIndex));
        UpdateOrderCommands();
        Plan.Request(PlanAsync(Sources.Select(item => item.Video).ToArray()));
    }

    private void RemoveSource(MergeSource? source)
    {
        if (!IsEditing || source is null || Sources.Count <= 2) return;
        var index = Sources.IndexOf(source);
        if (index < 0) return;
        Sources.RemoveAt(index);
        if (ReferenceEquals(SelectedSource, source))
            SelectedSource = Sources[Math.Min(index, Sources.Count - 1)];
        Volatile.Write(ref _shown, new ShownState(false, null, Sources.Select(item => item.Video.Id).ToHashSet()));
        RenumberSources();
        OnPropertyChanged(nameof(SelectedIndex));
        OnPropertyChanged(nameof(TotalDuration));
        OnPropertyChanged(nameof(TotalDurationText));
        UpdateOrderCommands();
        Plan.Request(PlanAsync(Sources.Select(item => item.Video).ToArray()));
    }

    private void RenumberSources()
    {
        for (var i = 0; i < Sources.Count; i++) Sources[i].OrderNumber = i + 1;
    }

    private Func<CancellationToken, Task<PlanDescription>> PlanAsync(IReadOnlyList<LibraryVideo> order) =>
        async token => PlanDescription.Merge(await _edits.Service.PlanMergeAsync(order, token), order);

    private void Save()
    {
        // Captured now: the job may start later, and runs on the thread pool.
        var (order, title) = (Sources.Select(source => source.Video).ToArray(), OutputTitle);
        _mergedOrder = order;
        IReadOnlyList<LibraryVideo> outputs = [];
        var job = ClipEditJob.Enqueue(_edits, $"Merge {order.Length} videos", order.Select(video => video.Id).ToArray(),
            async (editing, progress, token) => outputs = await editing.MergeAsync(order, title, progress, token));
        Job = job;
        _ = ShowResultWhenDoneAsync(job, () => outputs);
    }

    /// <param name="outputs">Read only after the job completes, which orders it after the thread-pool write.</param>
    private async Task ShowResultWhenDoneAsync(JobViewModel job, Func<IReadOnlyList<LibraryVideo>> outputs)
    {
        EditingChanged();
        try
        {
            await job.Completion;
            if (_lifetime.IsCancellationRequested) return;
            if (job.State == JobState.Succeeded && outputs().FirstOrDefault() is { } merged)
            {
                _mergedVideoId = merged.Id;
                MergedTitle = merged.Label;
                BuildPostMergeWorkspace(merged);
            }
        }
        catch (Exception exception)
        {
            AppErrors.Report(exception, "Merge completion");
        }
        finally
        {
            if (!_lifetime.IsCancellationRequested) EditingChanged();
        }
    }

    private void BuildPostMergeWorkspace(LibraryVideo merged)
    {
        var postEdit = _edits.PostEdit;
        Func<Guid, string, CancellationToken, Task>? rename = postEdit is null
            ? null
            : (id, title, token) => RenameInWorkspaceAsync(id, title, postEdit, token);
        Func<EditableVideoRowViewModel, Task>? preview = postEdit is null
            ? null
            : row => SwitchPreviewToRowAsync(row, autoPlay: true);
        Func<Guid, Task>? open = postEdit?.OpenVideoAsync;
        Func<EditableVideoRowViewModel, Task>? trashSingle = postEdit is null
            ? null
            : row => TrashVideosAsync([row.Id]);

        var firstClipLabel = _mergedOrder.FirstOrDefault()?.Label;
        MergedOutputRow = new EditableVideoRowViewModel(merged, "MERGED VIDEO", isOutput: true,
            renameAsync: rename, previewAsync: preview, openAsync: open,
            adoptTitleSource: firstClipLabel, adoptTitleLabel: "Use first clip's title",
            activePreviewTooltip: MergePreviewTooltip);

        SourceCleanupRows = _mergedOrder.Select((clip, index) => new EditableVideoRowViewModel(
            clip, $"CLIP {index + 1}", isOutput: false,
            renameAsync: rename, previewAsync: preview, openAsync: open, trashAsync: trashSingle,
            showTrashCheckBox: true, initiallySelectedForTrash: true, selectionChanged: UpdateCleanupCommands,
            activePreviewTooltip: MergePreviewTooltip)).ToArray();

        // Atomically transition Shows() to post-merge state (showing only the merged video, not source clips).
        SetPreviewingVideo(postEdit is not null ? merged.Id : null, postEdit is not null ? $"MERGED VIDEO · {merged.Label}" : "");
        UpdateCleanupCommands();
        if (postEdit is not null) _ = OpenInitialPreviewAsync(merged, postEdit);
    }

    private async Task OpenInitialPreviewAsync(LibraryVideo merged, PostEditActions postEdit)
    {
        if (_lifetime.IsCancellationRequested) return;
        var generation = ++_previewGeneration;
        try
        {
            var resolved = postEdit.ResolveVideo(merged.Id);
            if (resolved is null)
            {
                if (generation == _previewGeneration && !_lifetime.IsCancellationRequested) SetPreviewingVideo(null, "");
                return;
            }
            var deck = await CreatePreviewDeckAsync(postEdit, merged.Id, resolved.Path, resolved.Video.Duration, $"MERGED VIDEO · {merged.Label}");
            PreviewDeck = deck;
            FallbackPreviewStatus = "";
            await deck.OpenAsync(TimeSpan.Zero, play: false, _lifetime.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (generation == _previewGeneration && !_lifetime.IsCancellationRequested)
                SetPreviewStatus("Could not load preview: " + exception.Message);
        }
    }

    private async Task SwitchPreviewToRowAsync(EditableVideoRowViewModel row, bool autoPlay)
    {
        if (_lifetime.IsCancellationRequested || _edits.PostEdit is not { } postEdit) return;
        var generation = ++_previewGeneration;
        try
        {
            if (_previewingVideoId == row.Id && PreviewDeck is { } activeDeck)
            {
                if (autoPlay && activeDeck.Player.PlayPauseCommand.CanExecute(null))
                    await activeDeck.Player.PlayPauseCommand.ExecuteAsync();
                return;
            }
            var resolved = postEdit.ResolveVideo(row.Id);
            if (resolved is null)
            {
                row.ErrorMessage = "This video is no longer available to preview.";
                return;
            }
            var label = row.Id == _mergedVideoId ? $"MERGED VIDEO · {resolved.Video.Label}" : $"ORIGINAL CLIP · {resolved.Video.Label}";
            SetPreviewingVideo(row.Id, label);
            if (PreviewDeck is null)
            {
                var deck = await CreatePreviewDeckAsync(postEdit, row.Id, resolved.Path, resolved.Video.Duration, label);
                PreviewDeck = deck;
                FallbackPreviewStatus = "";
                await deck.OpenAsync(TimeSpan.Zero, play: autoPlay, _lifetime.Token);
            }
            else
            {
                var scrubPreview = postEdit.CreateScrubPreview?.Invoke(row.Id);
                await PreviewDeck.SwitchSourceAsync(resolved.Path, resolved.Video.Duration, TimeSpan.Zero, play: autoPlay,
                    scrubPreview, label, _lifetime.Token);
            }
            if (generation == _previewGeneration && !_lifetime.IsCancellationRequested) SetPreviewStatus("");
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (generation == _previewGeneration && !_lifetime.IsCancellationRequested)
                SetPreviewStatus("Could not load preview: " + exception.Message);
        }
    }

    private static async Task<VideoPreviewDeckViewModel> CreatePreviewDeckAsync(PostEditActions postEdit, Guid videoId,
        string path, TimeSpan duration, string label)
    {
        var playback = postEdit.CreatePlayback();
        ScrubPreviewViewModel? scrubPreview = null;
        try
        {
            scrubPreview = postEdit.CreateScrubPreview?.Invoke(videoId);
            return new VideoPreviewDeckViewModel(playback, path, duration, postEdit.Post, label, scrubPreview, postEdit.Time);
        }
        catch
        {
            scrubPreview?.Dispose();
            await playback.DisposeAsync();
            throw;
        }
    }

    private async Task ClearPreviewDeckAsync(string reason)
    {
        ++_previewGeneration;
        SetPreviewingVideo(null, "");
        if (PreviewDeck is { } deck)
        {
            PreviewDeck = null;
            var closing = DisposeDeckSafelyAsync(deck);
            _closingDeck = closing;
            await closing;
        }
        SetPreviewStatus(reason);
    }

    private static async Task DisposeDeckSafelyAsync(VideoPreviewDeckViewModel deck)
    {
        try { await deck.DisposeAsync(); }
        catch (Exception exception) { AppErrors.Report(exception, "Close preview"); }
    }

    private void SetPreviewingVideo(Guid? videoId, string label)
    {
        _previewingVideoId = videoId;
        Volatile.Write(ref _shown, new ShownState(true, videoId, _shown.SourceIds));
        if (PreviewDeck is { } deck) deck.Label = label;
        MergedOutputRow?.SetPreviewing(videoId == MergedOutputRow.Id);
        foreach (var row in _sourceCleanupRows) row.SetPreviewing(videoId == row.Id);
    }

    private void SetPreviewStatus(string message)
    {
        if (PreviewDeck is { } deck)
        {
            deck.Status = message;
            FallbackPreviewStatus = "";
        }
        else
        {
            FallbackPreviewStatus = message;
        }
    }

    private async Task RenameInWorkspaceAsync(Guid videoId, string title, PostEditActions postEdit, CancellationToken cancellationToken)
    {
        if (postEdit.ReleasePlaybackDuringSave && PreviewPlayer is { } player && _previewingVideoId == videoId)
            await player.WhileReleasedAsync(() => postEdit.RenameAsync(videoId, title, cancellationToken));
        else
            await postEdit.RenameAsync(videoId, title, cancellationToken);

        if (videoId == _mergedVideoId) MergedTitle = title;
        if (videoId == _previewingVideoId && PreviewDeck is { } deck)
            deck.Label = videoId == _mergedVideoId ? $"MERGED VIDEO · {title}" : $"ORIGINAL CLIP · {title}";
    }

    private Task TrashSelectedSourcesAsync()
    {
        var ids = _sourceCleanupRows.Where(row => row.IsSelectedForTrash && !row.IsTrashed).Select(row => row.Id).ToArray();
        return ids.Length == 0 ? Task.CompletedTask : TrashVideosAsync(ids);
    }

    private async Task TrashVideosAsync(IReadOnlyCollection<Guid> ids)
    {
        if (_edits.PostEdit is not { } postEdit || _lifetime.IsCancellationRequested) return;
        await SettlePendingRenamesAsync();
        if (_lifetime.IsCancellationRequested) return;
        // If one of the clips about to be trashed is currently loaded in the inline preview player,
        // switch preview back to the merged video (paused) first so this page stays open and releases the file handle.
        if (_previewingVideoId is { } activeId && ids.Contains(activeId) && MergedOutputRow is { IsTrashed: false })
            await SwitchPreviewToRowAsync(MergedOutputRow, autoPlay: false);
        if (_lifetime.IsCancellationRequested) return;

        await postEdit.TrashAsync(ids);
    }

    private Task OpenMergedVideoAsync() =>
        _mergedVideoId is { } id && _edits.PostEdit is { } postEdit ? postEdit.OpenVideoAsync(id) : Task.CompletedTask;

    private void SetAllTrashSelection(bool selected)
    {
        foreach (var row in _sourceCleanupRows)
        {
            if (!row.IsTrashed) row.IsSelectedForTrash = selected;
        }
        UpdateCleanupCommands();
    }

    private void UpdateCleanupCommands()
    {
        OnPropertyChanged(nameof(SelectedForTrashCount));
        OnPropertyChanged(nameof(HasTrashableSources));
        OnPropertyChanged(nameof(HasUnselectedTrashableSources));
        OnPropertyChanged(nameof(TrashSelectedLabel));
        OnPropertyChanged(nameof(OriginalsHelperText));
        SelectAllSourcesCommand.RaiseCanExecuteChanged();
        ClearSourceSelectionCommand.RaiseCanExecuteChanged();
        TrashSelectedCommand.RaiseCanExecuteChanged();
        OpenMergedCommand.RaiseCanExecuteChanged();
    }

    private void UpdateOrderCommands()
    {
        MoveUpCommand.RaiseCanExecuteChanged();
        MoveDownCommand.RaiseCanExecuteChanged();
        MoveItemUpCommand.RaiseCanExecuteChanged();
        MoveItemDownCommand.RaiseCanExecuteChanged();
        RemoveSourceCommand.RaiseCanExecuteChanged();
    }

    private void EditingChanged()
    {
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(IsMerged));
        SaveCommand.RaiseCanExecuteChanged();
        UpdateOrderCommands();
        OpenMergedCommand.RaiseCanExecuteChanged();
    }
}
