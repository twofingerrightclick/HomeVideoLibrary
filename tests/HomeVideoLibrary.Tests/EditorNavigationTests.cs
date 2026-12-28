using HomeVideoLibrary.Core;
using HomeVideoLibrary.Desktop.Playback;
using HomeVideoLibrary.Desktop.ViewModels;
using HomeVideoLibrary.Desktop.ViewModels.Editing;
using HomeVideoLibrary.Desktop.ViewModels.VideoPage;
using HomeVideoLibrary.Infrastructure;
using Xunit;
using static HomeVideoLibrary.Tests.TestLibrary;

namespace HomeVideoLibrary.Tests;

public sealed class EditorNavigationTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hvl-navigation-" + Guid.NewGuid().ToString("N"));
    private readonly FakeMatroska _files = new();
    private readonly Metadata _metadata = new();
    private readonly FakeInteraction _interaction = new();
    private readonly List<MainWindowViewModel> _opened = [];

    private LibraryPaths Library => new(Path.Combine(_root, "library"));

    private MainWindowViewModel NewViewModel()
    {
        var viewModel = new MainWindowViewModel(new MainWindowDependencies
        {
            Interaction = _interaction,
            Settings = new LibrarySettings(Path.Combine(_root, "settings.json")),
            CreateServices = _ => new LibraryServices(_files, _metadata),
            CreateClipEditing = _ => new BlockingClipEditing(),
            FindUnavailableTools = _ => Task.FromResult<IReadOnlyList<string>>([]),
            SweepScratch = (_, _) => Task.CompletedTask,
            CreatePlayback = () => new Playback(),
            Post = action => action(),
        });
        _opened.Add(viewModel);
        return viewModel;
    }

    private async Task<(MainWindowViewModel ViewModel, LibraryVideo Video)> OpenLibraryAsync()
    {
        var catalog = await CreateCatalogAsync(Library.RootDirectory);
        var video = await AddVideoAsync(catalog, "video");
        var viewModel = NewViewModel();
        await viewModel.OpenLibraryAsync(catalog.Paths.RootDirectory);
        Assert.True(viewModel.HasLibrary);
        await viewModel.Settings.RefreshIndexAsync(); // Waits for the refresh the open started.
        return (viewModel, video);
    }

    private async Task<MainWindowViewModel> OpenEditorAsync()
    {
        var (viewModel, video) = await OpenLibraryAsync();
        await viewModel.OpenVideoAsync(viewModel.Model!.Snapshot.Find(video.Id)!);
        Assert.IsType<VideoPageViewModel>(viewModel.Page);
        return viewModel;
    }

    [Fact]
    public async Task ALibraryOpenInAnotherInstanceIsNotOpenedUntilThatOneCloses()
    {
        var (first, _) = await OpenLibraryAsync();
        var second = NewViewModel();

        await second.OpenLibraryAsync(Library.RootDirectory);
        Assert.False(second.HasLibrary);
        Assert.Contains("open in another", second.Status);

        Assert.True(await first.RequestCloseAsync());
        await second.OpenLibraryAsync(Library.RootDirectory);
        Assert.True(second.HasLibrary);
        await second.Settings.RefreshIndexAsync();
    }

    [Fact]
    public async Task RecoverySnapshotsAreReportedWhenTheLibraryOpens()
    {
        Directory.CreateDirectory(Path.Combine(MatroskaMetadataService.RecoveryDirectory(Library), "video-20260101T000000Z"));
        var (viewModel, _) = await OpenLibraryAsync();
        Assert.True(viewModel.HasRecoveryNotice);
        Assert.Contains("1 metadata recovery snapshot", viewModel.RecoveryNotice);
    }

    [Fact]
    public async Task TrimOpensTheEditTabAndClosingTheWindowCancelsItsJobThenReleasesTheLibrary()
    {
        var (viewModel, _) = await OpenLibraryAsync();
        viewModel.Shelf.Tapes.Single().IsSelected = true;
        await viewModel.TrimSelectedCommand.ExecuteAsync();
        var page = Assert.IsType<VideoPageViewModel>(viewModel.Page);
        Assert.Equal((int)InspectorTab.Edit, page.SelectedTab);

        var edit = page.Edit!;
        edit.InText = "1";
        edit.OutText = "5";
        await edit.TrimPlan.Completion;
        edit.TrimCommand.Execute(null);
        var job = Assert.IsType<JobViewModel>(edit.Job);
        Assert.True(await viewModel.NavigateAsync(() => null)); // The trim keeps running in the activity drawer.
        Assert.True(job.IsRunning);

        Assert.False(await viewModel.RequestCloseAsync());
        Assert.True(job.IsRunning);
        job.Cancel();
        await job.Completion;
        Assert.True(await viewModel.RequestCloseAsync());
        Assert.Equal(JobState.Cancelled, job.State);
        Assert.Null(viewModel.Page);
        using var released = LibraryLock.TryAcquire(Library);
        Assert.NotNull(released);
    }

    [Fact]
    public async Task MergeOpensItsPageAndItsJobOutlivesThePageUntilTheWindowCloses()
    {
        var catalog = await CreateCatalogAsync(Library.RootDirectory);
        await AddVideoAsync(catalog, "first");
        await AddVideoAsync(catalog, "second");
        var viewModel = NewViewModel();
        await viewModel.OpenLibraryAsync(catalog.Paths.RootDirectory);
        await viewModel.Settings.RefreshIndexAsync();
        foreach (var tape in viewModel.Shelf.Tapes) tape.IsSelected = true;

        await viewModel.MergeSelectedCommand.ExecuteAsync();
        var merge = Assert.IsType<MergePageViewModel>(viewModel.Page);
        Assert.Equal(2, merge.Sources.Count);
        await merge.Plan.Completion;
        merge.SaveCommand.Execute(null);
        var job = merge.Job!;
        Assert.True(await viewModel.NavigateAsync(() => null)); // The merge keeps running in the activity drawer.
        Assert.Null(viewModel.Page);
        Assert.True(job.IsRunning);

        Assert.False(await viewModel.RequestCloseAsync());
        Assert.Contains("Activity", Assert.Single(_interaction.Errors));
        job.Cancel();
        await job.Completion;
        Assert.True(await viewModel.RequestCloseAsync());
        Assert.Equal(JobState.Cancelled, job.State);
    }

    [Fact]
    public async Task CleanEditorClosesWithoutAsking()
    {
        var viewModel = await OpenEditorAsync();
        Assert.True(await viewModel.NavigateAsync(() => null));
        Assert.Null(viewModel.Page);
        Assert.Equal(0, _interaction.Asked);
    }

    [Fact]
    public async Task KeepEditingLeavesTheEditorOpenAndDiscardCloses()
    {
        var viewModel = await OpenEditorAsync();
        var page = viewModel.Page;
        Page(viewModel).Details.Title = "unsaved";

        _interaction.Answers.Enqueue(LeaveChoice.KeepEditing);
        Assert.False(await viewModel.NavigateAsync(() => null));
        Assert.Same(page, viewModel.Page);

        _interaction.Answers.Enqueue(LeaveChoice.Discard);
        Assert.True(await viewModel.NavigateAsync(() => null));
        Assert.Null(viewModel.Page);
        Assert.Equal(0, _metadata.Saves);
    }

    [Fact]
    public async Task ASecondNavigationWaitsForTheOpenQuestionInsteadOfStackingAnother()
    {
        var viewModel = await OpenEditorAsync();
        Page(viewModel).Details.Title = "unsaved";
        var answer = _interaction.Pending = new TaskCompletionSource<LeaveChoice>();

        var back = viewModel.NavigateAsync(() => null);
        var close = viewModel.RequestCloseAsync();
        Assert.False(back.IsCompleted);
        Assert.Equal(1, _interaction.Asked);

        answer.SetResult(LeaveChoice.Discard);
        Assert.True(await back);
        Assert.True(await close);
        Assert.Equal(1, _interaction.Asked);
    }

    [Fact]
    public async Task SaveAndLeaveSavesThenCloses()
    {
        var viewModel = await OpenEditorAsync();
        Page(viewModel).Details.Title = "saved title";

        _interaction.Answers.Enqueue(LeaveChoice.Save);
        Assert.True(await viewModel.NavigateAsync(() => null));
        Assert.Equal(1, _metadata.Saves);
        Assert.Null(viewModel.Page);
    }

    [Fact]
    public async Task CloseRefusesActiveJobsBeforeLeavingTheDirtyPage()
    {
        var viewModel = await OpenEditorAsync();
        var page = viewModel.Page;
        Page(viewModel).Details.Title = "unsaved";
        var job = viewModel.Jobs.Enqueue("render", JobLane.Render, async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return JobOutcome.Done("never");
        });

        Assert.False(await viewModel.RequestCloseAsync());
        Assert.Single(_interaction.Errors);
        Assert.Equal(0, _interaction.Asked);
        Assert.Same(page, viewModel.Page);
        Assert.Equal("unsaved", Page(viewModel).Details.Title);
        Assert.Equal(0, _metadata.Saves);
        Assert.True(job.IsRunning);

        job.Cancel();
        await job.Completion;
        _interaction.Answers.Enqueue(LeaveChoice.KeepEditing);
        Assert.False(await viewModel.RequestCloseAsync());
        Assert.Same(page, viewModel.Page);
        Assert.Equal(JobState.Cancelled, job.State);

        _interaction.Answers.Enqueue(LeaveChoice.Discard);
        Assert.True(await viewModel.RequestCloseAsync());
        Assert.Equal(JobState.Cancelled, job.State);
        Assert.Equal(0, _metadata.Saves);
    }

    [Fact]
    public async Task CloseRefusesASaveBlockedByAJobUntilTheUserCancelsTheJob()
    {
        var viewModel = await OpenEditorAsync();
        var page = Page(viewModel);
        page.Details.Title = "saved title";
        var job = viewModel.Jobs.Enqueue("Trim", JobLane.Render, async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return JobOutcome.Done("never");
        }, [page.Id]);
        Assert.NotNull(page.SaveBlocker);
        Assert.False(await viewModel.RequestCloseAsync());
        Assert.True(job.IsRunning);
        Assert.Equal(0, _metadata.Saves);
        job.Cancel();
        await job.Completion;
        _interaction.Answers.Enqueue(LeaveChoice.Save);

        Assert.True(await viewModel.RequestCloseAsync());

        Assert.Equal([null], _interaction.CannotSave);
        Assert.Equal(JobState.Cancelled, job.State);
        Assert.Equal(1, _metadata.Saves);
        Assert.Single(_interaction.Errors);
    }

    [Fact]
    public async Task FinishingAJobAfterARefusedCloseDoesNotQuitAutomatically()
    {
        var (viewModel, _) = await OpenLibraryAsync();
        var gate = new TaskCompletionSource<JobOutcome>();
        var job = viewModel.Jobs.Enqueue("render", JobLane.Render, (_, _) => gate.Task);
        Assert.False(await viewModel.RequestCloseAsync());
        Assert.True(job.IsRunning);

        gate.SetResult(JobOutcome.Done("ok"));
        await job.Completion;
        Assert.Equal(JobState.Succeeded, job.State);
        Assert.NotNull(viewModel.Model);
        Assert.Null(LibraryLock.TryAcquire(Library));
        Assert.True(await viewModel.RequestCloseAsync());
    }

    [Fact]
    public async Task CloseAfterFailedSwitchStillCloses()
    {
        var viewModel = await OpenEditorAsync();
        Page(viewModel).Details.Title = "unsaved";
        var other = await CreateCatalogAsync(Path.Combine(_root, "other"));
        var broken = _interaction.Pending = new TaskCompletionSource<LeaveChoice>();
        broken.SetException(new InvalidOperationException("prompt failed"));

        await viewModel.OpenLibraryAsync(other.Paths.RootDirectory);
        Assert.Contains("prompt failed", viewModel.Status);
        Assert.Equal(Library.RootDirectory, viewModel.Settings.LibraryRoot);
        using (var free = LibraryLock.TryAcquire(other.Paths)) Assert.NotNull(free);

        _interaction.Answers.Enqueue(LeaveChoice.Discard);
        Assert.True(await viewModel.RequestCloseAsync());
        using var released = LibraryLock.TryAcquire(Library);
        Assert.NotNull(released);
    }

    [Fact]
    public async Task KeepEditingWhenCreatingALibraryCreatesNothing()
    {
        var viewModel = await OpenEditorAsync();
        Page(viewModel).Details.Title = "unsaved";
        var parent = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;

        _interaction.Folder = parent;
        _interaction.Answers.Enqueue(LeaveChoice.KeepEditing);
        await viewModel.Settings.CreateLibraryCommand.ExecuteAsync();

        Assert.Contains("not switched", viewModel.Status);
        Assert.IsType<VideoPageViewModel>(viewModel.Page);
        Assert.Empty(Directory.EnumerateFileSystemEntries(parent));
        Assert.Equal(Library.RootDirectory, viewModel.Settings.LibraryRoot);
    }

    [Fact]
    public async Task KeepEditingDuringALibrarySwitchReleasesTheNewLibrary()
    {
        var viewModel = await OpenEditorAsync();
        Page(viewModel).Details.Title = "unsaved";
        var other = await CreateCatalogAsync(Path.Combine(_root, "other"));

        _interaction.Answers.Enqueue(LeaveChoice.KeepEditing);
        await viewModel.OpenLibraryAsync(other.Paths.RootDirectory);

        Assert.Contains("not switched", viewModel.Status);
        Assert.Equal(Library.RootDirectory, viewModel.Settings.LibraryRoot);
        Assert.IsType<VideoPageViewModel>(viewModel.Page);
        Assert.Equal(Library.RootDirectory, await new LibrarySettings(Path.Combine(_root, "settings.json")).LoadRootAsync());
        using var free = LibraryLock.TryAcquire(other.Paths);
        Assert.NotNull(free);
    }

    [Fact]
    public async Task NavigateFailureDoesNotPoisonLaterNavigation()
    {
        var viewModel = await OpenEditorAsync();
        var page = viewModel.Page;
        Page(viewModel).Details.Title = "unsaved";
        var broken = _interaction.Pending = new TaskCompletionSource<LeaveChoice>();
        broken.SetException(new InvalidOperationException("prompt failed"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.NavigateAsync(() => null));
        Assert.Same(page, viewModel.Page);

        _interaction.Answers.Enqueue(LeaveChoice.Discard);
        Assert.True(await viewModel.NavigateAsync(() => null));
        Assert.Null(viewModel.Page);
    }

    private static VideoPageViewModel Page(MainWindowViewModel viewModel) => Assert.IsType<VideoPageViewModel>(viewModel.Page);

    private sealed class BlockingClipEditing : IClipEditingService
    {
        private static readonly ClipCutPlan Plan = new(TimeSpan.Zero, TimeSpan.FromSeconds(10), true, "");
        public Task<ClipCutPlan> PlanTrimAsync(LibraryVideo source, TimeSpan start, TimeSpan end, ClipCutMode mode = ClipCutMode.Precise,
            CancellationToken cancellationToken = default) => Task.FromResult(Plan);
        public Task<ClipRemovalPlan> PlanRemovalAsync(LibraryVideo source, TimeSpan start, TimeSpan end, ClipCutMode mode = ClipCutMode.Precise,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LibraryVideo>> RemoveAsync(LibraryVideo source, TimeSpan start, TimeSpan end, string title,
            IProgress<ClipEditProgress>? progress = null, CancellationToken cancellationToken = default, ClipCutMode mode = ClipCutMode.Precise) =>
            throw new NotSupportedException();
        public Task<ClipCutPlan> PlanSplitAsync(LibraryVideo source, TimeSpan position, CancellationToken cancellationToken = default) =>
            Task.FromResult(Plan);
        public Task<ClipMergePlan> PlanMergeAsync(IReadOnlyList<LibraryVideo> sources, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ClipMergePlan(true, 0, ""));
        public async Task<IReadOnlyList<LibraryVideo>> TrimAsync(LibraryVideo source, TimeSpan start, TimeSpan end, string title,
            IProgress<ClipEditProgress>? progress = null, CancellationToken cancellationToken = default, ClipCutMode mode = ClipCutMode.Precise)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return [];
        }
        public Task<IReadOnlyList<LibraryVideo>> SplitAsync(LibraryVideo source, TimeSpan position, string title,
            IProgress<ClipEditProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async Task<IReadOnlyList<LibraryVideo>> MergeAsync(IReadOnlyList<LibraryVideo> sources, string title,
            IProgress<ClipEditProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return [];
        }
    }

    private sealed class Metadata : IVideoMetadataService
    {
        private VideoMetadata _content = VideoMetadata.Empty;
        public int Saves { get; private set; }
        public Task<VideoMetadata> ReadAsync(LibraryVideo video, CancellationToken cancellationToken = default) => Task.FromResult(_content);
        public Task SaveAsync(LibraryVideo video, VideoMetadata metadata, CancellationToken cancellationToken = default)
        {
            Saves++; _content = metadata;
            return Task.CompletedTask;
        }
        public Task<VideoThumbnail> CaptureThumbnailAsync(LibraryVideo video, TimeSpan position, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class Playback : IVideoPlayback
    {
        public event EventHandler<PlaybackUpdate>? Updated { add { } remove { } }
        public long Version => 0;
        public Task<VideoSurface> CreatePlayerAsync() => Task.FromResult(new VideoSurface(null));
        public Task StartAsync(string path, TimeSpan position, bool play, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task CloseAsync() => Task.CompletedTask;
        public Task SetPlayingAsync(bool play) => Task.CompletedTask;
        public Task SeekAsync(TimeSpan position) => Task.CompletedTask;
        public Task SetVolumeAsync(int volume) => Task.CompletedTask;
        public Task SetSpeedAsync(double speed) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var viewModel in _opened) await viewModel.ReleaseLibraryAsync(); // Windows cannot delete a locked library.
        DeleteDirectory(_root);
        DeleteDirectory(_files.OutputDirectory);
    }
}
