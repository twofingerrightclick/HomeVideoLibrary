using System.ComponentModel;
using Avalonia.Media;
using HomeVideoLibrary.Desktop.Playback;
using HomeVideoLibrary.Desktop.ViewModels.VideoPage;

namespace HomeVideoLibrary.Desktop.ViewModels.Editing;

/// <summary>Reusable inline video preview controller combining <see cref="PlayerViewModel"/> with optional
/// <see cref="ScrubPreviewViewModel"/> hover-frame thumbnails and status/label chrome.</summary>
public sealed class VideoPreviewDeckViewModel : ViewModelBase, IAsyncDisposable
{
    private ScrubPreviewViewModel? _scrubPreview;
    private string _label;
    private string _status = "";
    private bool _disposed;

    public VideoPreviewDeckViewModel(
        IVideoPlayback playback,
        string path,
        TimeSpan duration,
        Action<Action> post,
        string label,
        ScrubPreviewViewModel? scrubPreview = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(playback);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(post);
        _label = label ?? "";
        Player = new PlayerViewModel(playback, path, duration, post, message => { if (!_disposed) Status = message; }, time: time);
        AttachScrubPreview(scrubPreview);
    }

    public PlayerViewModel Player { get; }

    public string Label { get => _label; set => SetProperty(ref _label, value); }

    public string Status { get => _status; set => SetProperty(ref _status, value); }

    public TimeSpan? HoverTime
    {
        get => _scrubPreview?.HoverTime;
        set
        {
            if (_scrubPreview is { } preview) preview.HoverTime = value;
        }
    }

    public IImage? HoverPreview => _scrubPreview?.Image;

    public Task OpenAsync(TimeSpan startAt, bool play, CancellationToken cancellationToken) =>
        Player.OpenAsync(startAt, play, cancellationToken);

    public Task SwitchSourceAsync(string path, TimeSpan duration, TimeSpan startAt, bool play,
        ScrubPreviewViewModel? scrubPreview, string label, CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            scrubPreview?.Dispose();
            return Task.CompletedTask;
        }
        Label = label ?? "";
        Status = "";
        AttachScrubPreview(scrubPreview);
        return Player.SwitchSourceAsync(path, duration, startAt, play, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        DetachScrubPreview();
        await Player.DisposeAsync();
    }

    private void AttachScrubPreview(ScrubPreviewViewModel? next)
    {
        DetachScrubPreview();
        if (_disposed)
        {
            next?.Dispose();
            return;
        }
        _scrubPreview = next;
        if (_scrubPreview is not null) _scrubPreview.PropertyChanged += ScrubPreviewChanged;
        OnPropertyChanged(nameof(HoverTime));
        OnPropertyChanged(nameof(HoverPreview));
    }

    private void DetachScrubPreview()
    {
        if (_scrubPreview is null) return;
        _scrubPreview.PropertyChanged -= ScrubPreviewChanged;
        _scrubPreview.Dispose();
        _scrubPreview = null;
    }

    private void ScrubPreviewChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ScrubPreviewViewModel.Image)) OnPropertyChanged(nameof(HoverPreview));
    }
}
