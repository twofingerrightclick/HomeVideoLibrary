using System.ComponentModel;
using HomeVideoLibrary.Core;

namespace HomeVideoLibrary.Desktop.ViewModels.Editing;

/// <summary>The page around an EDIT tab, as the tab sees it. Every property raises <see cref="INotifyPropertyChanged.PropertyChanged"/>
/// when it changes, so the tab observes its inputs instead of being told about them.</summary>
public interface IEditHost : INotifyPropertyChanged
{
    /// <summary>The video as the library knows it now (its title changes when the page saves).</summary>
    LibraryVideo Source { get; }

    TimeSpan Playhead { get; }

    /// <summary>Whether the playhead is resting (paused or stopped). Positions taken while playing are already stale.</summary>
    bool IsPlayheadResting { get; }

    /// <summary>Whether the EDIT tab is on screen; split plans run only then.</summary>
    bool IsEditShown { get; }

    /// <summary>Why no edit can start now (for example unsaved details, which new clips would not contain), or null.</summary>
    string? EditBlocker { get; }

    /// <summary>Moves the player's playhead to <paramref name="position"/> (used by Jump to IN/OUT and Preview Selection).</summary>
    void Seek(TimeSpan position) { }

    /// <summary>Starts or pauses playback on the host player (used by Preview Selection).</summary>
    Task SetPlayingAsync(bool playing) => Task.CompletedTask;

    /// <summary>The output video currently previewed in the host player, or null when showing the original.</summary>
    Guid? PreviewingVideoId => null;

    /// <summary>Loads an output video into the host player for in-place preview, or returns to the original if already previewing it.</summary>
    Task PreviewVideoAsync(LibraryVideo video, string path, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>Returns the host player to the original video.</summary>
    Task ReturnToOriginalAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>Runs <paramref name="work"/>, releasing the host player first on platforms where an open reader blocks metadata writes to <paramref name="videoId"/>.</summary>
    Task RunWithFileReleasedAsync(Guid videoId, Func<Task> work) => work();
}
