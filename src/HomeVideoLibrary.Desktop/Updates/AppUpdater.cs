using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using Velopack;
using Velopack.Sources;

namespace HomeVideoLibrary.Desktop.Updates;

public enum UpdateStage
{
    Disabled,
    Idle,
    Checking,
    UpToDate,
    UpdateAvailable,
    Downloading,
    ReadyToRestart,
    Error,
}

/// <summary>Atomic, immutable view of the updater state for the UI thread.</summary>
public sealed record UpdateSnapshot(
    bool IsSupported,
    UpdateStage Stage,
    string CurrentVersion,
    string? AvailableVersion,
    int? DownloadProgress,
    string StatusMessage)
{
    public bool CanCheck => IsSupported && Stage is not (UpdateStage.Checking or UpdateStage.Downloading);
    public bool CanDownloadAndRestart => IsSupported && AvailableVersion is not null
        && Stage is UpdateStage.UpdateAvailable or UpdateStage.ReadyToRestart or UpdateStage.Error;
}

internal sealed record AvailableUpdate(string Version, object? Token = null);

internal interface IUpdateBackend
{
    bool IsInstalled { get; }
    string? CurrentVersion { get; }
    AvailableUpdate? PendingRestartUpdate => null;
    Task<AvailableUpdate?> CheckForUpdatesAsync(CancellationToken cancellationToken);
    Task DownloadUpdatesAsync(AvailableUpdate update, Action<int> progress, CancellationToken cancellationToken);
    void WaitExitThenApplyUpdates(AvailableUpdate update);
}

internal sealed class VelopackUpdateBackend : IUpdateBackend
{
    public const string RepositoryUrl = "https://github.com/twofingerrightclick/HomeVideoLibrary";

    /// <summary>The Velopack channel packaged for this platform and architecture, or null when no package is published for it.
    /// An explicit channel keeps each platform on its own feed within the shared GitHub release.</summary>
    internal static string? Channel => (OperatingSystem.IsMacOS(), OperatingSystem.IsWindows(), RuntimeInformation.ProcessArchitecture) switch
    {
        (true, _, Architecture.Arm64) => "osx-arm64",
        (_, true, Architecture.X64) => "win-x64",
        _ => null,
    };

    private readonly UpdateManager? _manager;

    public VelopackUpdateBackend()
    {
        if (Channel is not { } channel) return;

        try
        {
            var prerelease = AppInfo.Version.Contains('-', StringComparison.Ordinal);
            var source = new GithubSource(RepositoryUrl, accessToken: null, prerelease: prerelease);
            var options = new UpdateOptions { ExplicitChannel = channel };
            var manager = new UpdateManager(source, options);
            if (manager.IsInstalled)
                _manager = manager;
        }
        catch (Exception exception)
        {
            Trace.TraceWarning($"Updater unavailable: {exception.Message}");
        }
    }

    public bool IsInstalled => _manager?.IsInstalled == true;

    public string? CurrentVersion => _manager?.CurrentVersion?.ToString();

    public AvailableUpdate? PendingRestartUpdate =>
        _manager?.UpdatePendingRestart is { } asset
            ? new AvailableUpdate(asset.Version.ToString(), asset)
            : null;

    public async Task<AvailableUpdate?> CheckForUpdatesAsync(CancellationToken cancellationToken)
    {
        if (_manager is null) return null;
        cancellationToken.ThrowIfCancellationRequested();
        var info = await _manager.CheckForUpdatesAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return info is null ? null : new AvailableUpdate(info.TargetFullRelease.Version.ToString(), info);
    }

    public async Task DownloadUpdatesAsync(AvailableUpdate update, Action<int> progress, CancellationToken cancellationToken)
    {
        if (_manager is null || update.Token is not UpdateInfo info)
            throw new InvalidOperationException("No Velopack update is available to download.");

        await _manager.DownloadUpdatesAsync(info, progress, cancellationToken).ConfigureAwait(false);
    }

    public void WaitExitThenApplyUpdates(AvailableUpdate update)
    {
        if (_manager is null)
            throw new InvalidOperationException("No Velopack update manager is available.");

        // Use WaitExitThenApplyUpdates instead of ApplyUpdatesAndRestart so Avalonia's desktop lifetime
        // can shut down gracefully on the UI thread rather than calling Environment.Exit(0) abruptly.
        switch (update.Token)
        {
            case UpdateInfo info:
                _manager.WaitExitThenApplyUpdates(info, silent: false, restart: true);
                break;
            case VelopackAsset asset:
                _manager.WaitExitThenApplyUpdates(asset, silent: false, restart: true);
                break;
            default:
                throw new InvalidOperationException("No Velopack update is ready to apply.");
        }
    }
}

/// <summary>Thread-safe auto-updater for packaged macOS (Apple Silicon) and Windows (x64) builds. Silently disables itself for source builds
/// and unsupported platforms, prevents concurrent network operations, prepares graceful app shutdown before restarting,
/// and preserves pending releases across transient errors.</summary>
public sealed class AppUpdater
{
    private const string DisabledMessage = "Automatic updates are available in the packaged app for macOS (Apple Silicon) and Windows (x64).";
    private readonly IUpdateBackend _backend;
    private readonly Func<Task<string?>> _prepareForRestart;
    private readonly Action _requestShutdown;
    private readonly Lock _gate = new();
    private UpdateSnapshot _snapshot;
    private AvailableUpdate? _pendingUpdate;
    private string? _downloadedVersion;
    private bool _operationInFlight;
    private bool _startupCheckStarted;
    private bool _interactiveCheckRequested;
    private Task? _activeCheckTask;

    /// <param name="prepareForRestart">Runs on the UI thread before applying an update. Returns a non-null reason if
    /// the app is busy and cannot restart now; otherwise closes open pages/libraries cleanly and returns null.</param>
    /// <param name="requestShutdown">Initiates graceful Avalonia desktop shutdown on the UI thread after Velopack's
    /// <c>WaitExitThenApplyUpdates</c> has been armed.</param>
    internal AppUpdater(IUpdateBackend backend, Func<Task<string?>> prepareForRestart, Action requestShutdown, string fallbackVersion)
    {
        _backend = backend;
        _prepareForRestart = prepareForRestart;
        _requestShutdown = requestShutdown;
        var version = string.IsNullOrWhiteSpace(backend.CurrentVersion) ? fallbackVersion : backend.CurrentVersion;
        var supported = backend.IsInstalled;
        var pendingRestart = supported ? backend.PendingRestartUpdate : null;
        if (pendingRestart is not null)
        {
            _pendingUpdate = pendingRestart;
            _downloadedVersion = pendingRestart.Version;
            _snapshot = new UpdateSnapshot(
                IsSupported: true,
                Stage: UpdateStage.ReadyToRestart,
                CurrentVersion: version,
                AvailableVersion: pendingRestart.Version,
                DownloadProgress: 100,
                StatusMessage: $"Version {pendingRestart.Version} is downloaded and ready to install.");
        }
        else
        {
            _snapshot = new UpdateSnapshot(
                IsSupported: supported,
                Stage: supported ? UpdateStage.Idle : UpdateStage.Disabled,
                CurrentVersion: version,
                AvailableVersion: null,
                DownloadProgress: null,
                StatusMessage: supported ? "Not checked yet." : DisabledMessage);
        }
    }

    public static AppUpdater CreateDefault(Func<Task<string?>> prepareForRestart, Action requestShutdown) =>
        new(new VelopackUpdateBackend(), prepareForRestart, requestShutdown, AppInfo.Version);

    public event Action<UpdateSnapshot>? SnapshotChanged;

    public UpdateSnapshot GetSnapshot()
    {
        lock (_gate) return _snapshot;
    }

    /// <summary>Performs a single silent background check on startup when installed. Offline or rate-limit failures are
    /// logged and do not surface an error state unless promoted by a manual check.</summary>
    public Task CheckForUpdatesOnStartupAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_snapshot.IsSupported || _startupCheckStarted) return Task.CompletedTask;
            _startupCheckStarted = true;
        }
        return CheckCoreAsync(silent: true, cancellationToken);
    }

    /// <summary>Checks GitHub Releases for a newer version. If a silent startup check is already in flight, promotes it
    /// to an interactive check and awaits it; concurrent downloads or interactive checks are ignored.</summary>
    public Task CheckForUpdatesAsync(CancellationToken cancellationToken = default) =>
        CheckCoreAsync(silent: false, cancellationToken);

    /// <summary>Downloads the pending release if needed, prepares graceful shutdown via the UI thread, and restarts to
    /// apply the update. Preserves the pending release if download, busy check, or restart fails.</summary>
    public async Task DownloadAndRestartAsync(CancellationToken cancellationToken = default)
    {
        AvailableUpdate update;
        bool alreadyDownloaded;
        UpdateSnapshot? started = null;

        lock (_gate)
        {
            if (!_snapshot.IsSupported || _operationInFlight || _pendingUpdate is null)
                return;

            update = _pendingUpdate;
            alreadyDownloaded = string.Equals(_downloadedVersion, update.Version, StringComparison.Ordinal);
            _operationInFlight = true;
            if (!alreadyDownloaded)
            {
                started = _snapshot with
                {
                    Stage = UpdateStage.Downloading,
                    DownloadProgress = 0,
                    StatusMessage = $"Downloading version {update.Version}…",
                };
                _snapshot = started;
            }
        }

        if (started is not null) Publish(started);

        try
        {
            if (!alreadyDownloaded)
            {
                await _backend.DownloadUpdatesAsync(update, percent =>
                {
                    var clamped = Math.Clamp(percent, 0, 100);
                    UpdateSnapshot? progressSnapshot = null;
                    lock (_gate)
                    {
                        if (_snapshot.Stage == UpdateStage.Downloading && _snapshot.DownloadProgress != clamped)
                        {
                            progressSnapshot = _snapshot with
                            {
                                DownloadProgress = clamped,
                                StatusMessage = $"Downloading version {update.Version} ({clamped}%)…",
                            };
                            _snapshot = progressSnapshot;
                        }
                    }
                    if (progressSnapshot is not null) Publish(progressSnapshot);
                }, cancellationToken).ConfigureAwait(false);

                lock (_gate)
                {
                    _downloadedVersion = update.Version;
                }
            }

            // Prepare graceful shutdown (and check busy state) outside the lock on the UI thread.
            if (await _prepareForRestart().ConfigureAwait(false) is { } busyMessage)
            {
                UpdateSnapshot blocked;
                lock (_gate)
                {
                    blocked = _snapshot with
                    {
                        Stage = UpdateStage.ReadyToRestart,
                        AvailableVersion = update.Version,
                        DownloadProgress = 100,
                        StatusMessage = busyMessage,
                    };
                    _snapshot = blocked;
                }
                Publish(blocked);
                return;
            }

            _backend.WaitExitThenApplyUpdates(update);
            _requestShutdown();
        }
        catch (OperationCanceledException)
        {
            UpdateSnapshot cancelled;
            lock (_gate)
            {
                var ready = string.Equals(_downloadedVersion, update.Version, StringComparison.Ordinal);
                cancelled = _snapshot with
                {
                    Stage = ready ? UpdateStage.ReadyToRestart : UpdateStage.UpdateAvailable,
                    AvailableVersion = update.Version,
                    DownloadProgress = ready ? 100 : null,
                    StatusMessage = ready
                        ? $"Version {update.Version} is ready to install."
                        : $"Download cancelled. Version {update.Version} is still available.",
                };
                _snapshot = cancelled;
            }
            Publish(cancelled);
        }
        catch (Exception exception)
        {
            Trace.TraceWarning($"Update download/apply failed: {exception}");
            UpdateSnapshot failed;
            lock (_gate)
            {
                var ready = string.Equals(_downloadedVersion, update.Version, StringComparison.Ordinal);
                failed = _snapshot with
                {
                    Stage = UpdateStage.Error,
                    AvailableVersion = update.Version,
                    DownloadProgress = ready ? 100 : null,
                    StatusMessage = FormatFailure(
                        ready ? "Could not apply update" : "Could not download update",
                        exception,
                        isCheck: false),
                };
                _snapshot = failed;
            }
            Publish(failed);
        }
        finally
        {
            lock (_gate) _operationInFlight = false;
        }
    }

    private Task CheckCoreAsync(bool silent, CancellationToken cancellationToken)
    {
        UpdateSnapshot? started = null;
        Task? existingTask = null;

        lock (_gate)
        {
            if (!_snapshot.IsSupported) return Task.CompletedTask;
            if (_operationInFlight)
            {
                // If a manual check arrives while the silent startup check is running, promote it to interactive.
                if (!silent && _activeCheckTask is { } running && !_interactiveCheckRequested)
                {
                    _interactiveCheckRequested = true;
                    started = _snapshot with
                    {
                        Stage = UpdateStage.Checking,
                        DownloadProgress = null,
                        StatusMessage = "Checking for updates…",
                    };
                    _snapshot = started;
                    existingTask = running;
                }
                else
                {
                    return Task.CompletedTask;
                }
            }
            else
            {
                _operationInFlight = true;
                _interactiveCheckRequested = !silent;
                if (!silent)
                {
                    started = _snapshot with
                    {
                        Stage = UpdateStage.Checking,
                        DownloadProgress = null,
                        StatusMessage = "Checking for updates…",
                    };
                    _snapshot = started;
                }
                existingTask = _activeCheckTask = RunCheckAsync(cancellationToken);
            }
        }

        if (started is not null) Publish(started);
        return existingTask;
    }

    private async Task RunCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            var available = await _backend.CheckForUpdatesAsync(cancellationToken).ConfigureAwait(false);
            UpdateSnapshot finished;
            lock (_gate)
            {
                if (available is null)
                {
                    _pendingUpdate = null;
                    _downloadedVersion = null;
                    finished = _snapshot with
                    {
                        Stage = UpdateStage.UpToDate,
                        AvailableVersion = null,
                        DownloadProgress = null,
                        StatusMessage = "You're up to date.",
                    };
                }
                else
                {
                    _pendingUpdate = available;
                    var alreadyDownloaded = string.Equals(_downloadedVersion, available.Version, StringComparison.Ordinal);
                    if (!alreadyDownloaded) _downloadedVersion = null;
                    finished = _snapshot with
                    {
                        Stage = alreadyDownloaded ? UpdateStage.ReadyToRestart : UpdateStage.UpdateAvailable,
                        AvailableVersion = available.Version,
                        DownloadProgress = alreadyDownloaded ? 100 : null,
                        StatusMessage = alreadyDownloaded
                            ? $"Version {available.Version} is downloaded and ready to install."
                            : $"Version {available.Version} is available.",
                    };
                }
                _snapshot = finished;
            }
            Publish(finished);
        }
        catch (Exception exception)
        {
            Trace.TraceWarning($"Update check failed: {exception}");
            UpdateSnapshot? failed = null;
            lock (_gate)
            {
                if (!_interactiveCheckRequested)
                {
                    if (_snapshot.Stage == UpdateStage.Checking)
                    {
                        failed = _snapshot with
                        {
                            Stage = _pendingUpdate is null ? UpdateStage.Idle : UpdateStage.UpdateAvailable,
                            StatusMessage = _pendingUpdate is null
                                ? "Not checked yet."
                                : $"Version {_pendingUpdate.Version} is available.",
                        };
                        _snapshot = failed;
                    }
                }
                else
                {
                    failed = _snapshot with
                    {
                        Stage = UpdateStage.Error,
                        AvailableVersion = _pendingUpdate?.Version,
                        DownloadProgress = _pendingUpdate is not null && string.Equals(_downloadedVersion, _pendingUpdate.Version, StringComparison.Ordinal) ? 100 : null,
                        StatusMessage = FormatFailure("Could not check for updates", exception, isCheck: true),
                    };
                    _snapshot = failed;
                }
            }
            if (failed is not null) Publish(failed);
        }
        finally
        {
            lock (_gate)
            {
                _operationInFlight = false;
                _interactiveCheckRequested = false;
                _activeCheckTask = null;
            }
        }
    }

    private void Publish(UpdateSnapshot snapshot) => SnapshotChanged?.Invoke(snapshot);

    private static string FormatFailure(string prefix, Exception exception, bool isCheck) => exception switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden } =>
            $"{prefix}: GitHub rate limit reached. Try again later.",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } =>
            isCheck
                ? $"{prefix}: no published releases found yet."
                : $"{prefix}: the release file could not be found on GitHub.",
        HttpRequestException =>
            $"{prefix}: unable to reach GitHub. Check your internet connection.",
        TaskCanceledException or OperationCanceledException =>
            $"{prefix}: the request timed out or was cancelled.",
        _ => $"{prefix}: {exception.Message}",
    };
}
