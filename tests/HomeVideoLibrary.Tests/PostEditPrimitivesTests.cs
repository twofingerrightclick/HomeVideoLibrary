using HomeVideoLibrary.Core;
using HomeVideoLibrary.Desktop.Playback;
using HomeVideoLibrary.Desktop.ViewModels.Editing;
using HomeVideoLibrary.Desktop.ViewModels.VideoPage;
using Xunit;

namespace HomeVideoLibrary.Tests;

public sealed class PostEditPrimitivesTests
{
    private static LibraryVideo Video(string name, TimeSpan? duration = null) =>
        new(Guid.NewGuid(), $"Videos/{name}.mkv", name, duration ?? TimeSpan.FromMinutes(2), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
        {
            Title = name,
        };

    [Fact]
    public async Task RenameTrimsPersistsAndMarksSaved()
    {
        var video = Video("Birthday · trim");
        var renamed = new List<(Guid Id, string Title)>();
        var row = new EditableVideoRowViewModel(video, "NEW COPY", isOutput: true,
            renameAsync: (id, title, _) => { renamed.Add((id, title)); return Task.CompletedTask; });

        Assert.False(row.IsDirty);
        Assert.False(row.SaveTitleCommand.CanExecute(null));

        row.TitleDraft = "  Birthday Cake  ";
        Assert.True(row.IsDirty);
        Assert.True(row.SaveTitleCommand.CanExecute(null));

        await row.SaveTitleCommand.ExecuteAsync();

        Assert.Equal([(video.Id, "Birthday Cake")], renamed);
        Assert.Equal("Birthday Cake", row.SavedTitle);
        Assert.Equal("Birthday Cake", row.TitleDraft);
        Assert.False(row.IsDirty);
        Assert.True(row.IsSaved);
        Assert.Null(row.ErrorMessage);
    }

    [Fact]
    public async Task RenameFailureKeepsDraftAndResetRestoresSavedTitle()
    {
        var video = Video("Lake Tahoe");
        var row = new EditableVideoRowViewModel(video, "ORIGINAL", isOutput: false,
            renameAsync: (_, _, _) => throw new IOException("File is busy."));

        row.TitleDraft = "Lake Tahoe Raw";
        await row.SaveTitleCommand.ExecuteAsync();

        Assert.Equal("File is busy.", row.ErrorMessage);
        Assert.Equal("Lake Tahoe Raw", row.TitleDraft);
        Assert.Equal("Lake Tahoe", row.SavedTitle);
        Assert.True(row.IsDirty);
        Assert.False(row.IsSaved);

        row.ResetTitleCommand.Execute(null);
        Assert.Equal("Lake Tahoe", row.TitleDraft);
        Assert.Null(row.ErrorMessage);
        Assert.False(row.IsDirty);
    }

    [Fact]
    public void AdoptTitleFillsDraftWithoutSavingImmediately()
    {
        var video = Video("Vacation · trim");
        var row = new EditableVideoRowViewModel(video, "NEW COPY", isOutput: true,
            renameAsync: (_, _, _) => Task.CompletedTask,
            adoptTitleSource: "Vacation", adoptTitleLabel: "Use original title");

        Assert.NotNull(row.AdoptTitleCommand);
        Assert.True(row.AdoptTitleCommand!.CanExecute(null));

        row.AdoptTitleCommand.Execute(null);
        Assert.Equal("Vacation", row.TitleDraft);
        Assert.True(row.IsDirty);
        Assert.False(row.AdoptTitleCommand.CanExecute(null));
    }

    [Fact]
    public void SyncFromLibraryMarksTrashedAndPreservesDirtyDrafts()
    {
        var video = Video("Clip 1");
        var selectionNotifications = 0;
        var row = new EditableVideoRowViewModel(video, "CLIP 1", isOutput: false,
            renameAsync: (_, _, _) => Task.CompletedTask,
            previewAsync: _ => Task.CompletedTask,
            openAsync: _ => Task.CompletedTask,
            trashAsync: _ => Task.CompletedTask,
            showTrashCheckBox: true,
            initiallySelectedForTrash: true,
            selectionChanged: () => selectionNotifications++);

        row.SetPreviewing(true);
        Assert.True(row.IsSelectedForTrash);
        Assert.True(row.IsPreviewing);

        // External rename updates SavedTitle and clean draft.
        row.SyncFromLibrary(video with { Title = "Clip One" });
        Assert.Equal("Clip One", row.SavedTitle);
        Assert.Equal("Clip One", row.TitleDraft);

        // Dirty draft is preserved on external rename.
        row.TitleDraft = "My Custom Name";
        row.SyncFromLibrary(video with { Title = "Clip 1B" });
        Assert.Equal("Clip 1B", row.SavedTitle);
        Assert.Equal("My Custom Name", row.TitleDraft);

        // Removed from library marks trashed and disables actions.
        row.SyncFromLibrary(null);
        Assert.True(row.IsTrashed);
        Assert.False(row.IsAvailable);
        Assert.False(row.IsSelectedForTrash);
        Assert.False(row.IsPreviewing);
        Assert.False(row.SaveTitleCommand.CanExecute(null));
        Assert.False(row.PreviewCommand!.CanExecute(null));
        Assert.False(row.OpenCommand!.CanExecute(null));
        Assert.False(row.TrashCommand!.CanExecute(null));
        Assert.True(selectionNotifications > 0);
    }

    [Fact]
    public async Task SwitchSourceClosesCurrentAndOpensNewMediaWithUpdatedDuration()
    {
        var playback = new FakePlayback();
        await using var player = new PlayerViewModel(playback, "/tmp/original.mkv", TimeSpan.FromMinutes(10), action => action(), _ => { });
        await player.OpenAsync(TimeSpan.FromSeconds(15), play: true, CancellationToken.None);
        Assert.Equal(TimeSpan.FromMinutes(10), player.Duration);
        Assert.Equal(PlaybackState.Open, player.State);

        await player.SwitchSourceAsync("/tmp/trimmed.mkv", TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(5), play: false, CancellationToken.None);

        Assert.Equal(PlaybackState.Open, player.State);
        Assert.Equal(TimeSpan.FromMinutes(3), player.Duration);
        Assert.Equal(TimeSpan.FromSeconds(5), player.Position);
        Assert.False(player.IsPlaying);
        Assert.Equal(["/tmp/original.mkv", "/tmp/trimmed.mkv"], playback.StartedPaths);
        Assert.Equal(1, playback.Closes);
    }

    private sealed class FakePlayback : IVideoPlayback
    {
        public long Version { get; private set; }
        public List<string> StartedPaths { get; } = [];
        public int Closes { get; private set; }
        public event EventHandler<PlaybackUpdate>? Updated { add { } remove { } }

        public Task<VideoSurface> CreatePlayerAsync() => Task.FromResult(new VideoSurface(null));

        public Task StartAsync(string path, TimeSpan startAt, bool play, CancellationToken cancellationToken)
        {
            Version++;
            StartedPaths.Add(path);
            return Task.CompletedTask;
        }

        public Task SetPlayingAsync(bool play) => Task.CompletedTask;
        public Task SeekAsync(TimeSpan position) => Task.CompletedTask;
        public Task SetVolumeAsync(int volume) => Task.CompletedTask;
        public Task SetSpeedAsync(double speed) => Task.CompletedTask;

        public Task CloseAsync()
        {
            Closes++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
