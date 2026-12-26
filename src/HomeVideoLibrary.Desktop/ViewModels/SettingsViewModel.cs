using System.Diagnostics;
using HomeVideoLibrary.Core;
using HomeVideoLibrary.Desktop.Updates;
using HomeVideoLibrary.Infrastructure;
using HomeVideoLibrary.UI.Audio;

namespace HomeVideoLibrary.Desktop.ViewModels;

/// <summary>Library settings: the library folder, refreshing the model from the MKVs (status and per-file errors), media
/// tool health, button sounds (persisted, off by default) and macOS auto-updates.</summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private readonly LibrarySettings _settings;
    private readonly IClickSoundService _sounds;
    private readonly IInteraction _interaction;
    private readonly Func<LibraryModel?> _model;
    private readonly Func<bool> _toolsReady;
    private readonly Func<string, bool, Task<string?>> _openLibrary;
    private readonly Func<bool> _canOpenLibrary;
    private readonly Func<bool> _nothingHoldsAVideo;
    private readonly Action<string> _status;
    private readonly AppUpdater _updater;
    private readonly Action<Action> _post;
    private CancellationTokenSource? _indexCancellation;
    private Task? _indexRun;
    private IReadOnlyList<string> _indexErrors = [];
    private string _libraryRoot = "Choose a library folder to begin", _indexStatus = "", _toolHealth = "";
    private bool _isIndexing, _soundEffects;
    private ShelfLayout _shelfLayout = ShelfLayout.Upright;
    private UpdateSnapshot _updateSnapshot;

    /// <param name="toolsReady">Whether every media tool answered; refreshing needs them.</param>
    /// <param name="openLibrary">Opens the library at a folder, or creates it when the flag is set; returns why that failed, or
    /// null.</param>
    /// <param name="canOpenLibrary">Whether another library may be opened now (no switch, close or background job is
    /// running).</param>
    /// <param name="nothingHoldsAVideo">Whether no page or job holds a video's path, so a refresh may finish renaming
    /// videos whose publication was committed but not completed.</param>
    public SettingsViewModel(LibrarySettings settings, IClickSoundService sounds, IInteraction interaction, Func<LibraryModel?> model,
        Func<bool> toolsReady, Func<string, bool, Task<string?>> openLibrary, Func<bool> canOpenLibrary, Func<bool> nothingHoldsAVideo, Action<string> status,
        AppUpdater updater, Action<Action> post)
    {
        _settings = settings; _sounds = sounds; _interaction = interaction; _model = model; _toolsReady = toolsReady;
        _openLibrary = openLibrary; _canOpenLibrary = canOpenLibrary; _nothingHoldsAVideo = nothingHoldsAVideo; _status = status;
        _updater = updater; _post = post;
        _updateSnapshot = _updater.GetSnapshot();
        ChooseFolderCommand = new AsyncCommand(_ => ChooseFolderAsync(), () => _canOpenLibrary(), context: "Open library");
        CreateLibraryCommand = new AsyncCommand(_ => CreateLibraryAsync(), () => _canOpenLibrary(), context: "Create library");
        RefreshCommand = new AsyncCommand(_ => RefreshIndexAsync(), () => CanRefresh, context: "Refresh library");
        RebuildCommand = new AsyncCommand(_ => RefreshIndexAsync(force: true), () => CanRefresh, context: "Rebuild library");
        CancelIndexCommand = new RelayCommand(CancelIndex, () => IsIndexing);
        CheckForUpdatesCommand = new AsyncCommand(token => _updater.CheckForUpdatesAsync(token), () => _updateSnapshot.CanCheck, context: "Check for updates");
        DownloadAndRestartCommand = new AsyncCommand(token => _updater.DownloadAndRestartAsync(token), () => _updateSnapshot.CanDownloadAndRestart, context: "Download and restart");
        _updater.SnapshotChanged += OnUpdateSnapshotChanged;
    }

    /// <summary>Picks and opens an existing library, asking before creating one in a folder that has none; disabled while one is opening, the app is closing or jobs run.</summary>
    public AsyncCommand ChooseFolderCommand { get; }
    /// <summary>Picks a folder and opens a new <see cref="LibraryFolder.DefaultName"/> library in it (see
    /// <see cref="LibraryFolder.ForNewLibrary"/>), asking first when it already has one; enabled like <see cref="ChooseFolderCommand"/>.</summary>
    public AsyncCommand CreateLibraryCommand { get; }
    public AsyncCommand RefreshCommand { get; }
    /// <summary>Re-reads every MKV, not only changed ones.</summary>
    public AsyncCommand RebuildCommand { get; }
    public RelayCommand CancelIndexCommand { get; }
    public AsyncCommand CheckForUpdatesCommand { get; }
    public AsyncCommand DownloadAndRestartCommand { get; }

    public string LibraryRoot { get => _libraryRoot; internal set => SetProperty(ref _libraryRoot, value); }
    public string IndexStatus { get => _indexStatus; private set => SetProperty(ref _indexStatus, value); }
    /// <summary>Per-file problems from the last library refresh.</summary>
    public IReadOnlyList<string> IndexErrors { get => _indexErrors; private set { if (SetProperty(ref _indexErrors, value)) OnPropertyChanged(nameof(HasIndexErrors)); } }
    public bool HasIndexErrors => IndexErrors.Count > 0;
    public bool IsIndexing { get => _isIndexing; private set { if (SetProperty(ref _isIndexing, value)) UpdateCommands(); } }
    /// <summary>Which media tools are missing and what they disable, or that all are present.</summary>
    public string ToolHealth { get => _toolHealth; internal set => SetProperty(ref _toolHealth, value); }
    public string CurrentVersion => $"Current version: {_updateSnapshot.CurrentVersion}";
    public bool UpdatesSupported => _updateSnapshot.IsSupported;
    public string UpdateStatus => _updateSnapshot.StatusMessage;
    public bool HasAvailableUpdate => _updateSnapshot.AvailableVersion is not null;
    public string DownloadUpdateButtonText => _updateSnapshot.Stage switch
    {
        UpdateStage.Downloading => "DOWNLOADING…",
        UpdateStage.ReadyToRestart => "RESTART TO UPDATE",
        _ => "DOWNLOAD & RESTART",
    };
    private bool CanRefresh => _model() is not null && !IsIndexing;

    /// <summary>Button click sounds. User-edited; applied at once and saved with the settings.</summary>
    public bool SoundEffects
    {
        get => _soundEffects;
        set
        {
            if (!SetProperty(ref _soundEffects, value)) return;
            _sounds.IsEnabled = value;
            _ = SaveSoundEffectsAsync(value);
        }
    }

    /// <summary>How the library shows its tapes. User-edited; applied at once and saved with the settings.</summary>
    public ShelfLayout ShelfLayout
    {
        get => _shelfLayout;
        set
        {
            if (!SetProperty(ref _shelfLayout, value)) return;
            NotifyShelfLayout();
            _ = SaveShelfLayoutAsync(value);
        }
    }

    /// <summary>The two layout keys. Each only turns its layout on; the other key turns it off.</summary>
    public bool IsStackedShelf { get => ShelfLayout == ShelfLayout.Stacked; set { if (value) ShelfLayout = ShelfLayout.Stacked; } }
    public bool IsUprightShelf { get => ShelfLayout == ShelfLayout.Upright; set { if (value) ShelfLayout = ShelfLayout.Upright; } }

    private void NotifyShelfLayout()
    {
        OnPropertyChanged(nameof(IsStackedShelf)); OnPropertyChanged(nameof(IsUprightShelf));
    }

    /// <summary>Applies the saved sound and layout settings; enabling the sound service starts its audio device in the
    /// background.</summary>
    public async Task LoadAsync()
    {
        _soundEffects = await _settings.LoadSoundEffectsAsync();
        _sounds.IsEnabled = _soundEffects;
        OnPropertyChanged(nameof(SoundEffects));
        _shelfLayout = await _settings.LoadShelfLayoutAsync();
        OnPropertyChanged(nameof(ShelfLayout));
        NotifyShelfLayout();
    }

    private async Task SaveShelfLayoutAsync(ShelfLayout layout)
    {
        try { await _settings.SaveShelfLayoutAsync(layout); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _status("The view changed, but the setting could not be saved: " + exception.Message);
        }
    }

    private async Task SaveSoundEffectsAsync(bool enabled)
    {
        try { await _settings.SaveSoundEffectsAsync(enabled); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _status("Button sounds changed, but the setting could not be saved: " + exception.Message);
        }
    }

    private async Task ChooseFolderAsync()
    {
        if (await _interaction.PickFolderAsync("Open a library") is not { } chosen) return;
        if (await Task.Run(() => LibraryFolder.IsLibrary(chosen))) { await OpenAsync(chosen); return; }
        try
        {
            var (owner, inside) = await FindLibrariesAsync(chosen);
            if ((owner ?? (inside.Count == 1 ? inside[0] : null)) is { } existing)
            {
                if (await _interaction.AskExistingLibraryAsync(existing, canCreateAnother: false) == ExistingLibraryChoice.Open)
                    await OpenAsync(existing);
                return;
            }
            if (inside.Count > 1)
            {
                await _interaction.ShowErrorAsync("SEVERAL LIBRARIES",
                    $"“{chosen}” holds {inside.Count} libraries: {Names(inside)}. Choose OPEN again and pick one of them.");
                return;
            }
            var root = await Task.Run(() => LibraryFolder.ForNewLibrary(chosen));
            if (await _interaction.ConfirmAsync(new Confirmation("NO LIBRARY HERE",
                    $"“{chosen}” is not a library. Create a new, empty one at “{root}”?", [], "CREATE LIBRARY", IsDestructive: false)))
                await CreateAsync(root);
        }
        catch (Exception exception) when (IsFolderProblem(exception))
        {
            await ReportAsync("COULD NOT OPEN LIBRARY", exception.Message);
        }
    }

    private async Task CreateLibraryAsync()
    {
        if (await _interaction.PickFolderAsync("Choose where to create your library") is not { } parent) return;
        try
        {
            var (owner, inside) = await FindLibrariesAsync(parent);
            // A library's own folders never hold another library, so there it can only be opened.
            if ((owner ?? (inside.Count == 1 ? inside[0] : null)) is { } existing)
            {
                var choice = await _interaction.AskExistingLibraryAsync(existing, canCreateAnother: owner is null);
                if (choice == ExistingLibraryChoice.Open) await OpenAsync(existing);
                if (choice != ExistingLibraryChoice.CreateAnother) return;
            }
            var root = await Task.Run(() => LibraryFolder.ForNewLibrary(parent));
            if (inside.Count > 1 && !await _interaction.ConfirmAsync(new Confirmation("SEVERAL LIBRARIES",
                    $"“{parent}” already holds {inside.Count} libraries: {Names(inside)}. Create another at “{root}”?", [],
                    "CREATE ANOTHER", IsDestructive: false)))
                return;
            await CreateAsync(root);
        }
        catch (Exception exception) when (IsFolderProblem(exception))
        {
            await ReportAsync("COULD NOT CREATE LIBRARY", exception.Message);
        }
    }

    private static Task<(string? Owner, IReadOnlyList<string> Inside)> FindLibrariesAsync(string folder) => Task.Run(() =>
        LibraryFolder.FindOwner(folder) is { } owner ? (owner, (IReadOnlyList<string>)[]) : ((string?)null, LibraryFolder.FindInside(folder)));

    private static string Names(IReadOnlyList<string> libraries) =>
        string.Join(", ", libraries.Take(5).Select(library => $"“{Path.GetFileName(library)}”")) + (libraries.Count > 5 ? ", …" : "");

    private static bool IsFolderProblem(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or InvalidOperationException;

    private async Task OpenAsync(string root)
    {
        if (await _openLibrary(root, false) is { } failure) await _interaction.ShowErrorAsync("COULD NOT OPEN LIBRARY", failure);
    }

    private async Task CreateAsync(string root)
    {
        if (await _openLibrary(root, true) is { } failure) await _interaction.ShowErrorAsync("COULD NOT CREATE LIBRARY", failure);
    }

    /// <summary>Shows a failure as a dialog too: Settings covers the status line.</summary>
    private Task ReportAsync(string title, string message)
    {
        _status(message);
        return _interaction.ShowErrorAsync(title, message);
    }

    public void UpdateCommands()
    {
        ChooseFolderCommand.RaiseCanExecuteChanged(); CreateLibraryCommand.RaiseCanExecuteChanged();
        RefreshCommand.RaiseCanExecuteChanged(); RebuildCommand.RaiseCanExecuteChanged(); CancelIndexCommand.RaiseCanExecuteChanged();
        CheckForUpdatesCommand.RaiseCanExecuteChanged(); DownloadAndRestartCommand.RaiseCanExecuteChanged();
    }

    private void OnUpdateSnapshotChanged(UpdateSnapshot snapshot) => _post(() =>
    {
        _updateSnapshot = _updater.GetSnapshot();
        OnPropertyChanged(nameof(CurrentVersion));
        OnPropertyChanged(nameof(UpdatesSupported));
        OnPropertyChanged(nameof(UpdateStatus));
        OnPropertyChanged(nameof(HasAvailableUpdate));
        OnPropertyChanged(nameof(DownloadUpdateButtonText));
        CheckForUpdatesCommand.RaiseCanExecuteChanged();
        DownloadAndRestartCommand.RaiseCanExecuteChanged();
    });

    /// <summary>Reconciles the model with the files: reads new or changed MKVs (every MKV when <paramref name="force"/>).
    /// While a refresh is already running this waits for it instead.</summary>
    public Task RefreshIndexAsync(bool force = false)
    {
        if (IsIndexing && _indexRun is { } running) return running;
        return _indexRun = RunIndexAsync(force);
    }

    private async Task RunIndexAsync(bool force)
    {
        if (_model() is not { } model) return;
        if (!_toolsReady()) { IndexStatus = "Library refresh needs the missing media tools."; return; }
        using var cancellation = new CancellationTokenSource(); _indexCancellation = cancellation;
        IsIndexing = true;
        // Renaming a pending video changes its path, so it waits until no page or job holds one.
        if (_nothingHoldsAVideo())
        {
            try { await Task.Run(() => LibraryPublisher.FinishCommittedAsync(model.Catalog)); }
            catch (Exception exception) { Trace.TraceWarning($"Could not finish pending publications: {exception}"); }
        }
        var progress = new Progress<IndexProgress>(update =>
        {
            if (model == _model()) IndexStatus = $"Reading {update.Completed}/{update.Total} · {update.VideoName}";
        });
        try
        {
            var result = await Task.Run(() => model.ReconcileAsync(force, progress, cancellation.Token));
            if (model != _model()) return;
            IndexErrors = result.Errors.Select(error => $"{error.VideoName}: {error.Message}").ToArray();
            IndexStatus = (result.Read == 0 ? "Library is current" : $"Library is current · read {result.Read}")
                + (result.Missing > 0 ? $" · {result.Missing} missing" : "") + (result.Errors.Count > 0 ? $" · {result.Errors.Count} unreadable" : "");
            if (result.Missing > 0 || result.Errors.Count > 0)
                _status((result.Missing > 0 ? $"{result.Missing} video file(s) are missing. " : "") +
                        (result.Errors.Count > 0 ? $"{result.Errors.Count} video(s) could not be read; see Settings." : ""));
        }
        catch (OperationCanceledException) { if (model == _model()) IndexStatus = "Refresh cancelled; completed entries kept. Refresh again to continue."; }
        catch (Exception exception)
        {
            Trace.TraceWarning($"Library refresh failed: {exception}");
            if (model == _model()) IndexStatus = exception.Message;
        }
        finally { if (_indexCancellation == cancellation) { _indexCancellation = null; IsIndexing = false; } }
    }

    public void CancelIndex() => _indexCancellation?.Cancel();

    /// <summary>Cancels a running refresh and waits for it to end.</summary>
    public async Task StopIndexAsync()
    {
        CancelIndex();
        if (_indexRun is { } run) await run;
    }
}
