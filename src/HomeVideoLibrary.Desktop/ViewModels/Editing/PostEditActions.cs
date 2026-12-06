using HomeVideoLibrary.Core;
using HomeVideoLibrary.Desktop.Playback;
using HomeVideoLibrary.Desktop.ViewModels.VideoPage;

namespace HomeVideoLibrary.Desktop.ViewModels.Editing;

/// <summary>A resolved library video and its current on-disk path, for inline preview or post-edit actions.</summary>
public sealed record PostEditVideoTarget(LibraryVideo Video, string Path);

/// <summary>Library-level actions available after a trim, split, or merge finishes: renaming any involved video,
/// moving source videos to the Trash, opening a video's full page, and creating inline preview playback.</summary>
public sealed record PostEditActions
{
    /// <summary>Writes <c>Title</c> into the video's MKV and updates the library index.</summary>
    public required Func<Guid, string, CancellationToken, Task> RenameAsync { get; init; }

    /// <summary>Moves the given videos to the Trash through the standard confirmation and safety flow.</summary>
    public required Func<IReadOnlyCollection<Guid>, Task<TrashRequest?>> TrashAsync { get; init; }

    /// <summary>Navigates to the video's full page.</summary>
    public required Func<Guid, Task> OpenVideoAsync { get; init; }

    /// <summary>Looks up a video's current record and on-disk path, or null if it left the library or its file is missing.</summary>
    public required Func<Guid, PostEditVideoTarget?> ResolveVideo { get; init; }

    /// <summary>Creates a playback backend for inline post-merge preview.</summary>
    public required Func<IVideoPlayback> CreatePlayback { get; init; }

    /// <summary>Creates a scrub-bar hover thumbnail previewer for <c>videoId</c>, or null when previews are unavailable.</summary>
    public Func<Guid, ScrubPreviewViewModel?>? CreateScrubPreview { get; init; }

    /// <summary>Marshals an action onto the UI thread.</summary>
    public required Action<Action> Post { get; init; }

    /// <summary>Whether saving metadata to an open video must release playback first (Windows sharing rules).</summary>
    public bool ReleasePlaybackDuringSave { get; init; } = OperatingSystem.IsWindows();

    /// <summary>Clock for inline playback timers.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;
}
