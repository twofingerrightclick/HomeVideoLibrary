using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using HomeVideoLibrary.Desktop.Updates;
using HomeVideoLibrary.Desktop.ViewModels;
using HomeVideoLibrary.Infrastructure;
using HomeVideoLibrary.UI.Audio;
using Xunit;

namespace HomeVideoLibrary.Tests;

public sealed class AppUpdaterTests
{
    private static readonly Func<Task<string?>> NotBusy = () => Task.FromResult<string?>(null);
    private static readonly Action NoShutdown = () => { };

    [Fact]
    public void EachPackagedPlatformReadsOnlyItsOwnReleaseChannel()
    {
        var arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        var x64 = RuntimeInformation.ProcessArchitecture == Architecture.X64;
        Assert.Equal(OperatingSystem.IsMacOS() && arm ? "osx-arm64" : OperatingSystem.IsWindows() && x64 ? "win-x64" : null,
            VelopackUpdateBackend.Channel);
        // A test host is never an installed app, so constructing the real backend must quietly disable updates.
        Assert.False(new VelopackUpdateBackend().IsInstalled);
    }

    [Fact]
    public async Task NonInstalledUpdaterIsSilentlyDisabledAndNeverCallsBackend()
    {
        var shutdownCalls = 0;
        var backend = new FakeUpdateBackend { IsInstalled = false };
        var updater = new AppUpdater(backend, NotBusy, () => shutdownCalls++, "0.2.0");

        var initial = updater.GetSnapshot();
        Assert.False(initial.IsSupported);
        Assert.Equal(UpdateStage.Disabled, initial.Stage);
        Assert.Equal("0.2.0", initial.CurrentVersion);
        Assert.False(initial.CanCheck);
        Assert.False(initial.CanDownloadAndRestart);

        await updater.CheckForUpdatesOnStartupAsync();
        await updater.CheckForUpdatesAsync();
        await updater.DownloadAndRestartAsync();

        Assert.Equal(0, backend.CheckCalls);
        Assert.Equal(0, backend.DownloadCalls);
        Assert.Equal(0, backend.ApplyCalls);
        Assert.Equal(0, shutdownCalls);
    }

    [Fact]
    public async Task StartupCheckRunsOnceAndSwallowsOfflineErrorsSilently()
    {
        var backend = new FakeUpdateBackend
        {
            IsInstalled = true,
            CurrentVersion = "0.2.0",
            OnCheck = _ => Task.FromException<AvailableUpdate?>(new HttpRequestException("Network down")),
        };
        var updater = new AppUpdater(backend, NotBusy, NoShutdown, "0.2.0");

        await updater.CheckForUpdatesOnStartupAsync();
        await updater.CheckForUpdatesOnStartupAsync();

        Assert.Equal(1, backend.CheckCalls);
        var snapshot = updater.GetSnapshot();
        Assert.Equal(UpdateStage.Idle, snapshot.Stage);
        Assert.True(snapshot.CanCheck);
    }

    [Fact]
    public async Task ManualCheckPromotesInFlightSilentStartupCheckAndSurfacesErrors()
    {
        var gate = new TaskCompletionSource<AvailableUpdate?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new FakeUpdateBackend
        {
            IsInstalled = true,
            CurrentVersion = "0.2.0",
            OnCheck = _ => gate.Task,
        };
        var updater = new AppUpdater(backend, NotBusy, NoShutdown, "0.2.0");

        var startup = updater.CheckForUpdatesOnStartupAsync();
        Assert.Equal(UpdateStage.Idle, updater.GetSnapshot().Stage);

        var manual = updater.CheckForUpdatesAsync();
        Assert.Equal(UpdateStage.Checking, updater.GetSnapshot().Stage);
        Assert.Equal(1, backend.CheckCalls);

        gate.SetException(new HttpRequestException("Offline"));
        await Task.WhenAll(startup, manual);

        var failed = updater.GetSnapshot();
        Assert.Equal(UpdateStage.Error, failed.Stage);
        Assert.Contains("internet connection", failed.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ManualCheckSurfacesOfflineRateLimitNotFoundAndTimeoutErrorsWithoutThrowing()
    {
        var backend = new FakeUpdateBackend
        {
            IsInstalled = true,
            CurrentVersion = "0.2.0",
            OnCheck = _ => Task.FromException<AvailableUpdate?>(new HttpRequestException("Rate limited", null, HttpStatusCode.TooManyRequests)),
        };
        var updater = new AppUpdater(backend, NotBusy, NoShutdown, "0.2.0");

        await updater.CheckForUpdatesAsync();
        var rateLimited = updater.GetSnapshot();
        Assert.Equal(UpdateStage.Error, rateLimited.Stage);
        Assert.Contains("rate limit", rateLimited.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.True(rateLimited.CanCheck);

        backend.OnCheck = _ => Task.FromException<AvailableUpdate?>(new HttpRequestException("Offline"));
        await updater.CheckForUpdatesAsync();
        Assert.Contains("internet connection", updater.GetSnapshot().StatusMessage, StringComparison.OrdinalIgnoreCase);

        backend.OnCheck = _ => Task.FromException<AvailableUpdate?>(new HttpRequestException("Not found", null, HttpStatusCode.NotFound));
        await updater.CheckForUpdatesAsync();
        Assert.Contains("no published releases found yet", updater.GetSnapshot().StatusMessage, StringComparison.OrdinalIgnoreCase);

        backend.OnCheck = _ => Task.FromException<AvailableUpdate?>(new TaskCanceledException("Timed out"));
        await updater.CheckForUpdatesAsync();
        Assert.Contains("timed out or was cancelled", updater.GetSnapshot().StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConcurrentChecksAndDownloadsAreIgnoredWhileOperationIsInFlight()
    {
        var checkGate = new TaskCompletionSource<AvailableUpdate?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new FakeUpdateBackend
        {
            IsInstalled = true,
            CurrentVersion = "0.2.0",
            OnCheck = _ => checkGate.Task,
        };
        var updater = new AppUpdater(backend, NotBusy, NoShutdown, "0.2.0");

        var firstCheck = updater.CheckForUpdatesAsync();
        var secondCheck = updater.CheckForUpdatesAsync();

        Assert.Equal(UpdateStage.Checking, updater.GetSnapshot().Stage);
        Assert.False(updater.GetSnapshot().CanCheck);
        await secondCheck;
        Assert.Equal(1, backend.CheckCalls);

        checkGate.SetResult(new AvailableUpdate("0.3.0"));
        await firstCheck;

        var downloadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.OnDownload = (_, _, _) => downloadGate.Task;

        var firstDownload = updater.DownloadAndRestartAsync();
        var secondDownload = updater.DownloadAndRestartAsync();
        var checkDuringDownload = updater.CheckForUpdatesAsync();

        Assert.Equal(UpdateStage.Downloading, updater.GetSnapshot().Stage);
        Assert.False(updater.GetSnapshot().CanDownloadAndRestart);
        await secondDownload;
        await checkDuringDownload;
        Assert.Equal(1, backend.DownloadCalls);
        Assert.Equal(1, backend.CheckCalls);

        downloadGate.SetResult();
        await firstDownload;
        Assert.Equal(1, backend.ApplyCalls);
    }

    [Fact]
    public async Task BusyGuardBecomingActiveMidDownloadBlocksRestartOutsideLockAndPreservesUpdate()
    {
        string? busy = null;
        var downloadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new FakeUpdateBackend
        {
            IsInstalled = true,
            CurrentVersion = "0.2.0",
            OnCheck = _ => Task.FromResult<AvailableUpdate?>(new AvailableUpdate("0.3.0")),
            OnDownload = (_, progress, _) =>
            {
                progress(50);
                return downloadGate.Task;
            },
        };
        AppUpdater? updater = null;
        var snapshotReadableInsidePrepare = false;
        var shutdownCalls = 0;
        updater = new AppUpdater(backend, () =>
        {
            // Reading GetSnapshot() here verifies _prepareForRestart is never invoked while holding _gate.
            snapshotReadableInsidePrepare = updater!.GetSnapshot().AvailableVersion == "0.3.0";
            return Task.FromResult(busy);
        }, () => shutdownCalls++, "0.2.0");

        await updater.CheckForUpdatesAsync();
        var downloadTask = updater.DownloadAndRestartAsync();

        // App becomes busy while the download is already in progress.
        busy = "Wait for active jobs in Activity to finish before restarting to update.";
        downloadGate.SetResult();
        await downloadTask;

        Assert.True(snapshotReadableInsidePrepare);
        var blocked = updater.GetSnapshot();
        Assert.Equal(UpdateStage.ReadyToRestart, blocked.Stage);
        Assert.Equal("0.3.0", blocked.AvailableVersion);
        Assert.Equal(100, blocked.DownloadProgress);
        Assert.Equal(busy, blocked.StatusMessage);
        Assert.True(blocked.CanDownloadAndRestart);
        Assert.Equal(1, backend.DownloadCalls);
        Assert.Equal(0, backend.ApplyCalls);
        Assert.Equal(0, shutdownCalls);

        // Once work finishes, clicking restart again applies immediately without re-downloading.
        busy = null;
        await updater.DownloadAndRestartAsync();

        Assert.Equal(1, backend.DownloadCalls);
        Assert.Equal(1, backend.ApplyCalls);
        Assert.Equal(1, shutdownCalls);
    }

    [Fact]
    public async Task DownloadCancellationRestoresUpdateAvailableAndPreservesVersion()
    {
        using var cancellation = new CancellationTokenSource();
        var backend = new FakeUpdateBackend
        {
            IsInstalled = true,
            CurrentVersion = "0.2.0",
            OnCheck = _ => Task.FromResult<AvailableUpdate?>(new AvailableUpdate("0.3.0")),
            OnDownload = (_, _, token) =>
            {
                cancellation.Cancel();
                return Task.FromCanceled(token);
            },
        };
        var updater = new AppUpdater(backend, NotBusy, NoShutdown, "0.2.0");

        await updater.CheckForUpdatesAsync();
        await updater.DownloadAndRestartAsync(cancellation.Token);

        var snapshot = updater.GetSnapshot();
        Assert.Equal(UpdateStage.UpdateAvailable, snapshot.Stage);
        Assert.Equal("0.3.0", snapshot.AvailableVersion);
        Assert.Null(snapshot.DownloadProgress);
        Assert.True(snapshot.CanDownloadAndRestart);
        Assert.Equal(0, backend.ApplyCalls);
    }

    [Fact]
    public async Task DownloadAndApplyFailuresPreservePendingReleaseForRetry()
    {
        var failDownload = true;
        var failApply = true;
        var backend = new FakeUpdateBackend
        {
            IsInstalled = true,
            CurrentVersion = "0.2.0",
            OnCheck = _ => Task.FromResult<AvailableUpdate?>(new AvailableUpdate("0.3.0")),
            OnDownload = (_, progress, _) =>
            {
                if (failDownload)
                    return Task.FromException(new HttpRequestException("Missing asset", null, HttpStatusCode.NotFound));
                progress(50);
                progress(100);
                return Task.CompletedTask;
            },
            OnApply = _ =>
            {
                if (failApply) throw new InvalidOperationException("Permission prompt cancelled");
            },
        };
        var shutdownCalls = 0;
        var updater = new AppUpdater(backend, NotBusy, () => shutdownCalls++, "0.2.0");

        await updater.CheckForUpdatesAsync();
        await updater.DownloadAndRestartAsync();

        var downloadFailed = updater.GetSnapshot();
        Assert.Equal(UpdateStage.Error, downloadFailed.Stage);
        Assert.Equal("0.3.0", downloadFailed.AvailableVersion);
        Assert.Contains("release file could not be found", downloadFailed.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.True(downloadFailed.CanDownloadAndRestart);
        Assert.Equal(0, shutdownCalls);

        failDownload = false;
        await updater.DownloadAndRestartAsync();

        var applyFailed = updater.GetSnapshot();
        Assert.Equal(UpdateStage.Error, applyFailed.Stage);
        Assert.Equal("0.3.0", applyFailed.AvailableVersion);
        Assert.Equal(100, applyFailed.DownloadProgress);
        Assert.True(applyFailed.CanDownloadAndRestart);
        Assert.Equal(2, backend.DownloadCalls);
        Assert.Equal(1, backend.ApplyCalls);
        Assert.Equal(0, shutdownCalls);

        failApply = false;
        await updater.DownloadAndRestartAsync();

        Assert.Equal(2, backend.DownloadCalls);
        Assert.Equal(2, backend.ApplyCalls);
        Assert.Equal(1, shutdownCalls);
    }

    [Fact]
    public async Task VersionTransitionsInvalidateOldDownloadsAndClearWhenUpToDate()
    {
        string? busy = "Busy";
        var available = new AvailableUpdate("0.3.0");
        var backend = new FakeUpdateBackend
        {
            IsInstalled = true,
            CurrentVersion = "0.2.0",
            OnCheck = _ => Task.FromResult<AvailableUpdate?>(available),
        };
        var updater = new AppUpdater(backend, () => Task.FromResult<string?>(busy), NoShutdown, "0.2.0");

        await updater.CheckForUpdatesAsync();
        await updater.DownloadAndRestartAsync();
        Assert.Equal(UpdateStage.ReadyToRestart, updater.GetSnapshot().Stage);

        // Newer version supersedes the previously downloaded 0.3.0.
        available = new AvailableUpdate("0.4.0");
        await updater.CheckForUpdatesAsync();
        var newer = updater.GetSnapshot();
        Assert.Equal(UpdateStage.UpdateAvailable, newer.Stage);
        Assert.Equal("0.4.0", newer.AvailableVersion);
        Assert.Null(newer.DownloadProgress);

        // UpToDate clears any pending update.
        available = null!;
        await updater.CheckForUpdatesAsync();
        var upToDate = updater.GetSnapshot();
        Assert.Equal(UpdateStage.UpToDate, upToDate.Stage);
        Assert.Null(upToDate.AvailableVersion);
        Assert.False(upToDate.CanDownloadAndRestart);
    }

    [Fact]
    public void PendingRestartFromPriorSessionStartsInReadyToRestart()
    {
        var backend = new FakeUpdateBackend
        {
            IsInstalled = true,
            CurrentVersion = "0.2.0",
            PendingRestartUpdate = new AvailableUpdate("0.3.0"),
        };
        var updater = new AppUpdater(backend, NotBusy, NoShutdown, "0.2.0");

        var snapshot = updater.GetSnapshot();
        Assert.Equal(UpdateStage.ReadyToRestart, snapshot.Stage);
        Assert.Equal("0.3.0", snapshot.AvailableVersion);
        Assert.Equal(100, snapshot.DownloadProgress);
        Assert.True(snapshot.CanDownloadAndRestart);
    }

    [Fact]
    public async Task SettingsViewModelReflectsUpdaterTransitions()
    {
        var backend = new FakeUpdateBackend
        {
            IsInstalled = true,
            CurrentVersion = "0.2.0",
            OnCheck = _ => Task.FromResult<AvailableUpdate?>(new AvailableUpdate("0.3.0")),
        };
        var updater = new AppUpdater(backend, NotBusy, NoShutdown, "0.2.0");
        var settings = new SettingsViewModel(
            new LibrarySettings(Path.Combine(Path.GetTempPath(), $"hvl-updater-{Guid.NewGuid():N}.json")),
            new SilentClickSounds(),
            new NoOpInteraction(),
            () => null,
            () => true,
            (_, _) => Task.FromResult<string?>(null),
            () => true,
            () => true,
            _ => { },
            updater,
            action => action());

        Assert.Equal("Current version: 0.2.0", settings.CurrentVersion);
        Assert.True(settings.UpdatesSupported);
        Assert.False(settings.HasAvailableUpdate);
        Assert.True(settings.CheckForUpdatesCommand.CanExecute(null));
        Assert.False(settings.DownloadAndRestartCommand.CanExecute(null));

        await updater.CheckForUpdatesAsync();

        Assert.True(settings.HasAvailableUpdate);
        Assert.Contains("0.3.0", settings.UpdateStatus);
        Assert.True(settings.DownloadAndRestartCommand.CanExecute(null));
        Assert.Equal("DOWNLOAD & RESTART", settings.DownloadUpdateButtonText);
    }

    private sealed class FakeUpdateBackend : IUpdateBackend
    {
        public bool IsInstalled { get; set; }
        public string? CurrentVersion { get; set; }
        public AvailableUpdate? PendingRestartUpdate { get; set; }
        public int CheckCalls { get; private set; }
        public int DownloadCalls { get; private set; }
        public int ApplyCalls { get; private set; }

        public Func<CancellationToken, Task<AvailableUpdate?>> OnCheck { get; set; } =
            _ => Task.FromResult<AvailableUpdate?>(null);

        public Func<AvailableUpdate, Action<int>, CancellationToken, Task> OnDownload { get; set; } =
            (_, progress, _) =>
            {
                progress(100);
                return Task.CompletedTask;
            };

        public Action<AvailableUpdate> OnApply { get; set; } = _ => { };

        public Task<AvailableUpdate?> CheckForUpdatesAsync(CancellationToken cancellationToken)
        {
            CheckCalls++;
            return OnCheck(cancellationToken);
        }

        public Task DownloadUpdatesAsync(AvailableUpdate update, Action<int> progress, CancellationToken cancellationToken)
        {
            DownloadCalls++;
            return OnDownload(update, progress, cancellationToken);
        }

        public void WaitExitThenApplyUpdates(AvailableUpdate update)
        {
            ApplyCalls++;
            OnApply(update);
        }
    }

    private sealed class SilentClickSounds : IClickSoundService
    {
        public bool IsEnabled { get; set; }
        public float Volume { get; set; }
        public void Play(ClickSoundKind kind) { }
    }

    private sealed class NoOpInteraction : IInteraction
    {
        public Task<LeaveChoice> AskLeaveAsync(string title, string? cannotSave) => Task.FromResult(LeaveChoice.KeepEditing);
        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;
        public Task<bool> ConfirmAsync(Confirmation confirmation) => Task.FromResult(false);
        public Task<PickedFiles> PickVideosAsync() => Task.FromResult(PickedFiles.None);
        public Task<ExistingLibraryChoice> AskExistingLibraryAsync(string library, bool canCreateAnother) => Task.FromResult(ExistingLibraryChoice.Cancel);
        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
        public Task ShowSettingsAsync(SettingsViewModel settings) => Task.CompletedTask;
    }
}
