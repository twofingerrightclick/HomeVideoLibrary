using System.ComponentModel;
using System.Runtime.CompilerServices;
using HomeVideoLibrary.Core;
using HomeVideoLibrary.Desktop.ViewModels;
using HomeVideoLibrary.Desktop.ViewModels.Editing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace HomeVideoLibrary.Tests;

/// <summary>The EDIT tab and merge page against a scripted editing service; real media is covered by ClipEditingTests.</summary>
public sealed class ClipEditingViewModelTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly ScriptedEditing _editing = new();
    private readonly JobQueue _jobs;
    private readonly FakeHost _host = new();
    private readonly List<LibraryVideo> _published = [];

    public ClipEditingViewModelTests() => _jobs = new JobQueue(_ => Task.CompletedTask, _time);

    [Fact]
    public async Task SettingInAndOutFromThePlayheadPlansOncePerPause()
    {
        var panel = Panel();

        _host.Playhead = TimeSpan.FromSeconds(10);
        panel.SetInCommand.Execute(null);
        _host.Playhead = TimeSpan.FromSeconds(20);
        panel.SetOutCommand.Execute(null);
        await PlannedAsync(panel.TrimPlan);

        Assert.Equal([(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20))], _editing.TrimPlans);
        Assert.Equal((TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20)), (panel.RangeStart, panel.RangeEnd));

        _host.Playhead = TimeSpan.FromSeconds(30);
        panel.SetOutCommand.Execute(null);
        _time.Advance(PlanReadout.Delay - TimeSpan.FromMilliseconds(1));
        Assert.Single(_editing.TrimPlans);
        await PlannedAsync(panel.TrimPlan, TimeSpan.FromMilliseconds(1));
        Assert.Equal(2, _editing.TrimPlans.Count);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1.3, false)]
    [InlineData(60, true)]
    public async Task TheTrimButtonFollowsTheCorePlansRenderRule(double reencodedSeconds, bool rendersVideo)
    {
        _editing.TrimPlan = (start, end) => new ClipCutPlan(start, end, reencodedSeconds == 0, "")
            { ReencodedDuration = TimeSpan.FromSeconds(reencodedSeconds) };
        var panel = Panel();

        panel.InText = "1:00";
        panel.OutText = "2:00";
        await PlannedAsync(panel.TrimPlan);

        var ready = Assert.IsType<PlanState.Ready>(panel.TrimPlan.State);
        Assert.Equal(rendersVideo, ready.Plan.RendersVideo);
        Assert.Equal(rendersVideo ? "RENDER" : "SAVE", panel.TrimPlan.ActionLabel);
        Assert.True(panel.TrimCommand.CanExecute(null));
    }

    [Fact]
    public async Task NothingStartsUntilAPlanIsReadyAndAFailedPlanSaysWhy()
    {
        var panel = Panel();
        Assert.IsType<PlanState.Idle>(panel.TrimPlan.State);
        Assert.False(panel.TrimCommand.CanExecute(null));
        var changes = 0;
        panel.TrimCommand.CanExecuteChanged += (_, _) => changes++;

        _editing.TrimPlan = (_, _) => throw new ClipRangeException("There is no keyframe near that position.");
        panel.OutText = "2:00";
        Assert.IsType<PlanState.Planning>(panel.TrimPlan.State);
        Assert.False(panel.TrimCommand.CanExecute(null));
        await PlannedAsync(panel.TrimPlan);

        Assert.Equal(new PlanState.Failed("There is no keyframe near that position."), panel.TrimPlan.State);
        Assert.Equal("There is no keyframe near that position.", panel.TrimPlan.Summary);
        Assert.Equal("SAVE", panel.TrimPlan.ActionLabel);
        Assert.False(panel.TrimCommand.CanExecute(null));
        Assert.True(changes > 0);
    }

    [Fact]
    public async Task AnOlderPlanNeverReplacesANewerOne()
    {
        var slow = new TaskCompletionSource<ClipCutPlan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var panel = Panel();
        _editing.PlanTrimAsyncOverride = (start, end) => start == TimeSpan.FromSeconds(1) ? slow.Task : Task.FromResult(new ClipCutPlan(start, end, true, "newer"));

        panel.InText = "1";
        _time.Advance(PlanReadout.Delay);
        panel.InText = "2";
        await PlannedAsync(panel.TrimPlan);
        slow.SetResult(new ClipCutPlan(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(10), true, "older"));
        await Task.Delay(50);

        Assert.EndsWith("newer", Assert.IsType<PlanState.Ready>(panel.TrimPlan.State).Plan.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DisposingWhileAProbeRunsShowsNothingLate()
    {
        var probe = new TaskCompletionSource<ClipCutPlan>(TaskCreationOptions.RunContinuationsAsynchronously);
        _editing.PlanTrimAsyncOverride = (_, _) => probe.Task;
        var panel = Panel();
        panel.OutText = "2:00";
        _time.Advance(PlanReadout.Delay);
        await Task.Delay(20);

        panel.Dispose();
        probe.SetResult(new ClipCutPlan(TimeSpan.Zero, TimeSpan.FromMinutes(2), true, ""));
        await panel.TrimPlan.Completion;

        Assert.IsNotType<PlanState.Ready>(panel.TrimPlan.State);
    }

    [Fact]
    public async Task TheMergeButtonFollowsThePlanAndExplainsEachReencodedClip()
    {
        var page = Merge(3);
        var second = page.Sources[1];
        _editing.MergePlan = sources => sources[1] == second.Video
            ? new ClipMergePlan(false, 1, "Re-encodes 1 of 3 clips.")
            {
                Clips =
                [
                    new(false, false, sources[0].Duration, null),
                    new(true, false, sources[1].Duration, "it is 720×480 and the merged video is 1920×1080"),
                    new(false, false, sources[2].Duration, null),
                ],
            }
            : new ClipMergePlan(true, 0, "Lossless.");
        await page.LoadAsync();
        await page.Plan.Completion;

        Assert.Equal("RENDER", page.Plan.ActionLabel);
        Assert.Contains("Clip 2 (Clip 2) is re-encoded because it is 720×480 and the merged video is 1920×1080.", page.Plan.Details,
            StringComparison.Ordinal);

        page.SelectedSource = second;
        page.MoveUpCommand.Execute(null);
        await PlannedAsync(page.Plan);
        Assert.Equal("SAVE", page.Plan.ActionLabel);
    }

    [Fact]
    public async Task AMergeThatOnlyConvertsSoundSaves()
    {
        var page = Merge(2);
        _editing.MergePlan = sources => new ClipMergePlan(false, 1, "Converts sound.")
        {
            Clips = [new(false, false, sources[0].Duration, null), new(false, true, sources[1].Duration, "its sound differs")],
        };
        await page.LoadAsync();
        await page.Plan.Completion;

        Assert.False(Assert.IsType<PlanState.Ready>(page.Plan.State).Plan.RendersVideo);
        Assert.Equal("SAVE", page.Plan.ActionLabel);
    }

    [Fact]
    public async Task PressingSaveMergedTwiceQueuesOneMerge()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _editing.Merge = async (_, _) => { await release.Task; return []; };
        var page = Merge(2);
        Assert.False(page.SaveCommand.CanExecute(null)); // Not planned yet.
        await page.LoadAsync();
        await page.Plan.Completion;

        page.SaveCommand.Execute(null);
        page.SaveCommand.Execute(null);

        Assert.Single(_jobs.Jobs);
        release.SetResult();
        await page.Job!.Completion;
        Assert.False(page.SaveCommand.CanExecute(null));
    }

    [Fact]
    public Task AQueuedMergeTakesTheFormAwayAndAFinishedOneLinksToTheNewVideo() => UiThread.Run(async () =>
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = Video("Summer 1994", TimeSpan.FromMinutes(3));
        _editing.Merge = async (_, _) => { await release.Task; return [output]; };
        var opened = new List<JobViewModel>();
        var page = Merge(2, new JobQueue(job => { opened.Add(job); return Task.CompletedTask; }, _time));
        await page.LoadAsync();
        await page.Plan.Completion;
        page.SelectedSource = page.Sources[0];
        Assert.True(page.IsEditing);

        page.SaveCommand.Execute(null);

        Assert.False(page.IsEditing);
        Assert.False(page.IsMerged);
        Assert.False(page.SaveCommand.CanExecute(null));
        Assert.False(page.MoveDownCommand.CanExecute(null));

        release.SetResult();
        await page.Job!.Completion;
        await UiThread.Settle();

        Assert.False(page.IsEditing);
        Assert.True(page.IsMerged);
        Assert.Equal("Summer 1994", page.MergedTitle);
        Assert.False(page.SaveCommand.CanExecute(null));
        page.Job.OpenCommand.Execute(null);
        await UiThread.Settle();
        Assert.Equal([page.Job], opened);
        Assert.Equal([output.Id], page.Job.Outcome!.Outputs);
    });

    [Theory]
    [InlineData(JobState.Failed)]
    [InlineData(JobState.Cancelled)]
    public Task AMergeThatFailsOrIsCancelledGivesTheFormBackToRetry(JobState ending) => UiThread.Run(async () =>
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _editing.Merge = async (_, token) =>
        {
            started.SetResult();
            if (ending == JobState.Failed) throw new InvalidOperationException("The disk is full.");
            await Task.Delay(Timeout.Infinite, token);
            return [];
        };
        var page = Merge(2);
        await page.LoadAsync();
        await page.Plan.Completion;

        page.SaveCommand.Execute(null);
        var job = page.Job!;
        await started.Task;
        if (ending == JobState.Cancelled) job.Cancel();
        await job.Completion;
        await UiThread.Settle();

        Assert.Equal(ending, job.State);
        Assert.Equal(ending == JobState.Failed ? "The disk is full." : "Cancelled", job.StatusText);
        Assert.True(page.IsEditing);
        Assert.False(page.IsMerged);
        Assert.Null(page.MergedTitle);
        Assert.True(page.SaveCommand.CanExecute(null));
    });

    [Fact]
    public async Task AnOutPointBeforeTheInPointShowsAMessageAndDoesNotPlan()
    {
        var panel = Panel();

        panel.InText = "0:30";
        panel.OutText = "10";
        await PlannedAsync(panel.TrimPlan, TimeSpan.FromSeconds(1));

        Assert.Equal(TimeSpan.FromSeconds(30), panel.In);
        Assert.Equal("The out point must come after the in point.", panel.RangeError);
        Assert.Equal(new PlanState.Idle("The out point must come after the in point."), panel.TrimPlan.State);
        Assert.Empty(_editing.TrimPlans);
        Assert.False(panel.TrimCommand.CanExecute(null));
    }

    [Fact]
    public void AnInPointAtTheEndIsRejectedWithItsReason()
    {
        var panel = Panel();

        panel.InText = "10:00";

        Assert.Equal("The in point is at or past the end of the video (0:10:00.000).", panel.RangeError);
    }

    [Fact]
    public void TextThatIsNotATimeKeepsThePointAndIsShownForCorrection()
    {
        var panel = Panel();
        panel.InText = "1:30";

        panel.InText = "1:3x";

        Assert.Equal(TimeSpan.FromSeconds(90), panel.In);
        Assert.Equal("1:3x", panel.InText);
        Assert.NotNull(panel.InTextError);

        _host.Playhead = TimeSpan.FromSeconds(5);
        panel.SetInCommand.Execute(null);
        Assert.Equal("0:00:05.000", panel.InText);
        Assert.Null(panel.InTextError);
    }

    [Fact]
    public async Task ThePageBlockingEditsDisablesEveryMode()
    {
        _host.IsEditShown = true;
        _host.Playhead = TimeSpan.FromMinutes(1);
        var panel = Panel();
        panel.SetInCommand.Execute(null);
        await PlannedAsync(panel.TrimPlan);
        Assert.True(panel.TrimCommand.CanExecute(null));
        var changes = 0;
        panel.TrimCommand.CanExecuteChanged += (_, _) => changes++;

        _host.EditBlocker = "Save or revert your changes first";
        Assert.False(panel.TrimCommand.CanExecute(null));
        Assert.Equal("Save or revert your changes first", panel.EditBlocker);

        _host.EditBlocker = null;
        Assert.Equal(2, changes);
        Assert.True(panel.TrimCommand.CanExecute(null));

        foreach (var mode in new[] { EditMode.Remove, EditMode.Split })
        {
            panel.Mode = mode;
            await PlannedAsync(panel.Plan);
            Assert.True(panel.CommitCommand.CanExecute(null));
            _host.EditBlocker = "Save or revert your changes first";
            Assert.False(panel.CommitCommand.CanExecute(null));
            _host.EditBlocker = null;
        }
    }

    [Fact]
    public async Task TheSplitPointIsTakenOnlyWhileTheTabShowsAndThePlayheadRests()
    {
        var panel = Panel();
        panel.Mode = EditMode.Split;
        _host.Playhead = TimeSpan.FromMinutes(2);
        Assert.Equal(TimeSpan.Zero, panel.SplitAt); // EDIT is not shown.

        _host.IsEditShown = true;
        Assert.Equal(TimeSpan.FromMinutes(2), panel.SplitAt);
        _host.IsPlayheadResting = false;
        _host.Playhead = TimeSpan.FromMinutes(3);
        Assert.Equal(TimeSpan.FromMinutes(2), panel.SplitAt); // Playing: ticks are ignored.
        _host.IsPlayheadResting = true;
        Assert.Equal(TimeSpan.FromMinutes(3), panel.SplitAt);
        await PlannedAsync(panel.SplitPlan);

        Assert.Equal([TimeSpan.FromMinutes(3)], _editing.SplitPlans);
        Assert.True(panel.SplitCommand.CanExecute(null));
        Assert.Equal("SAVE", panel.SplitPlan.ActionLabel);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(600)]
    public void ThereIsNothingToSplitAtEitherEnd(double seconds)
    {
        _host.IsEditShown = true;
        _host.Playhead = TimeSpan.FromSeconds(seconds);
        var panel = Panel();
        panel.Mode = EditMode.Split;

        Assert.Equal(new PlanState.Idle("Pause where the second part should start."), panel.SplitPlan.State);
        Assert.False(panel.SplitCommand.CanExecute(null));
    }

    [Fact]
    public async Task ATrimTakesItsInputsAndTheCurrentRecordWhenQueued()
    {
        var panel = Panel();
        panel.InText = "1:30";
        panel.OutText = "0:02:00.500";
        panel.IsPrecise = false;
        await PlannedAsync(panel.TrimPlan);
        _host.Source = _host.Source with { Title = "Renamed after saving" };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _editing.Trim = async (_, _) => { await release.Task; return []; };

        panel.TrimCommand.Execute(null);
        panel.OutText = "5:00";
        panel.OutputTitle = "Changed after queueing";
        release.SetResult();
        await panel.Job!.Completion;

        var trim = _editing.LastTrim;
        Assert.Equal((TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(120.5), ClipCutMode.Fast), (trim.Start, trim.End, trim.Mode));
        Assert.Equal(("Renamed after saving", ""), (trim.Source.Title, trim.Title));
        Assert.Equal([_host.Source.Id], panel.Job.Sources);
    }

    [Fact]
    public async Task ATrimReportsWarningsInItsSummary()
    {
        var panel = Panel();
        panel.OutText = "2:00";
        await PlannedAsync(panel.TrimPlan);

        panel.TrimCommand.Execute(null);
        await panel.Job!.Completion;

        Assert.Equal(JobState.Succeeded, panel.Job.State);
        Assert.Contains("Cuts snapped.", panel.Job.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailingTrimShowsItsMessage()
    {
        _editing.Trim = (_, _) => throw new InvalidOperationException("mkvmerge could not write the clip.");
        var panel = Panel();
        panel.OutText = "2:00";
        await PlannedAsync(panel.TrimPlan);

        panel.TrimCommand.Execute(null);
        await panel.Job!.Completion;

        Assert.Equal(JobState.Failed, panel.Job.State);
        Assert.Equal("mkvmerge could not write the clip.", panel.Job.StatusText);
        Assert.True(panel.TrimCommand.CanExecute(null)); // The failed job no longer holds the button.
    }

    [Fact]
    public async Task CancellingARunningTrimPublishesNothing()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _editing.Trim = async (_, token) => { started.SetResult(); await Task.Delay(Timeout.Infinite, token); return []; };
        var panel = Panel();
        panel.InText = "1:00";
        await PlannedAsync(panel.TrimPlan);

        panel.TrimCommand.Execute(null);
        var job = Assert.IsType<JobViewModel>(panel.Job);
        Assert.False(panel.TrimCommand.CanExecute(null)); // The same trim cannot be queued twice.
        await started.Task;
        job.CancelCommand.Execute(null);
        await job.Completion;

        Assert.Equal(JobState.Cancelled, job.State);
        Assert.Empty(_published);
    }

    [Fact]
    public async Task OutputsCommittedBeforeACancelAreStillPublished()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = Video("Trimmed", TimeSpan.FromMinutes(2));
        // The service is past its commit point: it ignores the token and returns the new video.
        _editing.Trim = async (_, _) => { started.SetResult(); await committed.Task; return [output]; };
        var panel = Panel();
        panel.InText = "1:00";
        await PlannedAsync(panel.TrimPlan);

        panel.TrimCommand.Execute(null);
        var job = panel.Job!;
        await started.Task;
        job.Cancel();
        committed.SetResult();
        await job.Completion;

        Assert.Equal([output], _published);
        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal([output.Id], job.Outcome!.Outputs);
        Assert.StartsWith("Saved 1 new video.", job.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASplitWaitsInTheRenderQueueBehindATrim()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _editing.Trim = async (_, _) => { await release.Task; return []; };
        _host.IsEditShown = true;
        var panel = Panel();
        panel.InText = "1:00";
        await PlannedAsync(panel.TrimPlan);

        panel.TrimCommand.Execute(null);
        var first = panel.Job!;
        panel.Mode = EditMode.Split;
        _host.Playhead = TimeSpan.FromMinutes(5);
        await PlannedAsync(panel.SplitPlan);
        panel.SplitCommand.Execute(null);
        var second = panel.Job!;

        Assert.NotSame(first, second);
        Assert.Equal("Queued (#1)", second.StatusText);
        release.SetResult();
        await first.Completion;
        Assert.Equal(JobState.Succeeded, first.State);
    }

    [Fact]
    public async Task ReorderingAMergePlansOnceAfterThePause()
    {
        var page = Merge(3);
        var first = page.Sources[0];
        page.SelectedSource = first;

        page.MoveDownCommand.Execute(null);
        page.MoveDownCommand.Execute(null);
        page.MoveUpCommand.Execute(null);
        _time.Advance(PlanReadout.Delay - TimeSpan.FromMilliseconds(1));
        Assert.Empty(_editing.MergePlans);
        await PlannedAsync(page.Plan, TimeSpan.FromMilliseconds(1));

        var plan = Assert.Single(_editing.MergePlans);
        Assert.Equal(page.Sources.Select(source => source.Video), plan);
        Assert.Same(first, page.Sources[1]);
        Assert.Same(first, page.SelectedSource);
    }

    [Fact]
    public async Task LeavingTheMergePageLeavesItsJobRunning()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = Video("Merged", TimeSpan.FromMinutes(3));
        _editing.Merge = async (_, _) => { await release.Task; return [output]; };
        var page = Merge(2);
        await page.LoadAsync();
        await page.Plan.Completion;

        page.SaveCommand.Execute(null);
        var job = page.Job!;
        Assert.Equal(page.Sources.Select(source => source.Video.Id), job.Sources);
        Assert.True(await page.CanLeaveAsync(new FakeInteraction()));
        await page.DisposeAsync();
        Assert.False(job.IsFinished);

        release.SetResult();
        await job.Completion;
        Assert.Equal([output], _published);
        Assert.True(job.CanOpen);
    }

    private async Task PlannedAsync(PlanReadout readout, TimeSpan? wait = null)
    {
        _time.Advance(wait ?? PlanReadout.Delay);
        await readout.Completion;
    }

    private TrimPanelViewModel Panel() => new(new ClipEdits(_editing, _jobs, Publish), _host, _time);

    private MergePageViewModel Merge(int count, JobQueue? jobs = null) =>
        new(Enumerable.Range(1, count).Select(index => Video($"Clip {index}", TimeSpan.FromMinutes(index))).ToArray(),
            new ClipEdits(_editing, jobs ?? _jobs, Publish), () => Task.CompletedTask, _time);

    private Task Publish(IReadOnlyList<LibraryVideo> outputs)
    {
        _published.AddRange(outputs);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task DraggedRangeUpdatesInOutClearsErrorsAndPlansTrim()
    {
        var panel = Panel();
        panel.InText = "not a time";
        Assert.NotNull(panel.InTextError);

        panel.ApplyDraggedRangeCommand.Execute(new HomeVideoLibrary.UI.Logic.ScrubRange(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(4)));
        await PlannedAsync(panel.TrimPlan);

        Assert.Null(panel.InTextError);
        Assert.Equal(TimeSpan.FromMinutes(1), panel.In);
        Assert.Equal(TimeSpan.FromMinutes(4), panel.Out);
        Assert.False(panel.IsRangeEditable); // Hidden until EDIT tab is shown.
        _host.IsEditShown = true;
        Assert.True(panel.IsRangeEditable);
        Assert.Equal("Keeps 3:00 · cuts 7:00", panel.RangeSummary);
        Assert.Equal("SAVE COPY", panel.CommitLabel);
        Assert.Equal([(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(4))], _editing.TrimPlans);
    }

    [Fact]
    public void AnOutPointPastTheEndIsSummarisedAsTheEnd()
    {
        var panel = Panel();
        panel.InText = "4:00";
        panel.OutText = "99:00";

        Assert.Equal("Keeps 6:00 · cuts 4:00", panel.RangeSummary);
    }

    [Fact]
    public async Task PreviewSelectionPlaysFromInAndPausesAtOut()
    {
        var panel = Panel();
        panel.InText = "1:00";
        panel.OutText = "2:00";

        await panel.PreviewRangeCommand.ExecuteAsync();

        Assert.True(panel.IsPreviewingRange);
        Assert.Equal("STOP", panel.PreviewRangeLabel);
        Assert.Equal(TimeSpan.FromMinutes(1), _host.Playhead);
        Assert.False(_host.IsPlayheadResting);

        _host.Playhead = TimeSpan.FromSeconds(90);
        Assert.True(panel.IsPreviewingRange);

        _host.Playhead = TimeSpan.FromMinutes(2);
        Assert.False(panel.IsPreviewingRange);
        Assert.Equal("PREVIEW", panel.PreviewRangeLabel);
        Assert.True(_host.IsPlayheadResting);
    }

    [Fact]
    public async Task SwitchingModeKeepsTheRangeAndPlansOnlyTheSelectedEdit()
    {
        _host.IsEditShown = true;
        var panel = Panel();
        panel.InText = "1:00";
        panel.OutText = "4:00";
        await PlannedAsync(panel.TrimPlan);

        panel.IsRemoveMode = true;
        await PlannedAsync(panel.RemovePlan);

        Assert.Equal((false, true, false), (panel.IsTrimMode, panel.IsRemoveMode, panel.IsSplitMode));
        Assert.Equal([(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(4))], _editing.RemovalPlans);
        Assert.Equal("Removes 3:00 · keeps 7:00", panel.RangeSummary);
        Assert.False(panel.TrimCommand.CanExecute(null)); // Its plan is gone.
        Assert.Same(panel.RemoveCommand, panel.CommitCommand);
        Assert.True(panel.CommitCommand.CanExecute(null));
        Assert.True(panel.IsRangeEditable);

        panel.IsSplitMode = true;
        Assert.False(panel.IsRangeEditable);
        Assert.Equal("SAVE 2 COPIES", panel.CommitLabel);
        _host.Playhead = TimeSpan.FromMinutes(2);
        panel.SetInAtPlayhead(); // I marks a range, so it leaves the split.
        Assert.Equal((EditMode.Trim, TimeSpan.FromMinutes(2)), (panel.Mode, panel.In));
    }

    [Fact]
    public async Task ARemovalTakesItsInputsAndOffersTheEditedCopy()
    {
        var panel = Panel();
        panel.Mode = EditMode.Remove;
        panel.InText = "1:00";
        panel.OutText = "4:00";
        panel.IsPrecise = false;
        panel.OutputTitle = "Without the bag";
        await PlannedAsync(panel.RemovePlan);

        await UiThread.Run(async () =>
        {
            panel.CommitCommand.Execute(null);
            await panel.Job!.Completion;
            await UiThread.Settle();
        });

        Assert.Equal((TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(4), ClipCutMode.Fast, "Without the bag"), _editing.LastRemoval);
        Assert.Equal("EDITED COPY READY", panel.PostEditHeading);
        Assert.Equal("EDITED COPY", Assert.Single(panel.PostEditOutputs).RoleBadge);
        Assert.Single(_published);
    }

    [Fact]
    public async Task RemovingTheWholeVideoIsRefusedBeforePlanning()
    {
        var panel = Panel();
        _host.IsEditShown = true;
        panel.Mode = EditMode.Remove;
        panel.InText = "0";
        panel.OutText = Timecode.Format(_host.Source.Duration);
        await PlannedAsync(panel.RemovePlan);

        Assert.StartsWith("That would remove the whole video.", panel.RangeError, StringComparison.Ordinal);
        Assert.True(panel.IsRangeEditable); // Its handles can still be dragged back.
        Assert.Empty(_editing.RemovalPlans);
        Assert.False(panel.RemoveCommand.CanExecute(null));
        panel.Mode = EditMode.Trim;
        Assert.Null(panel.RangeError); // Keeping all of it is allowed.
    }

    [Fact]
    public async Task MarkingTheStartOfTheVideoForRemovalAsksForTheOtherPointInsteadOfFailing()
    {
        var panel = Panel();
        panel.Mode = EditMode.Remove;
        panel.InText = "0";
        await PlannedAsync(panel.RemovePlan);

        Assert.Null(panel.RangeError);
        Assert.False(panel.HasValidRange);
        Assert.True(panel.ShowsRangeHint);
        Assert.StartsWith("Now press O", panel.RangeHint, StringComparison.Ordinal);
        Assert.Empty(_editing.RemovalPlans);

        panel.OutText = "1:00";
        await PlannedAsync(panel.RemovePlan);

        Assert.True(panel.HasValidRange);
        Assert.False(panel.ShowsRangeHint);
        Assert.Single(_editing.RemovalPlans);
    }

    [Fact]
    public async Task TextThatIsNotATimeCannotCommitTheFormerRange()
    {
        var panel = Panel();
        panel.InText = "1:00";
        await PlannedAsync(panel.TrimPlan);
        Assert.True(panel.CommitCommand.CanExecute(null));

        panel.OutText = "5:xx";

        Assert.False(panel.CommitCommand.CanExecute(null));
    }

    [Fact]
    public async Task PreviewingARemovalPlaysIntoTheCutAndSkipsTheRemovedPart()
    {
        var panel = Panel();
        panel.Mode = EditMode.Remove;
        panel.InText = "1:00";
        panel.OutText = "4:00";
        _host.Playhead = TimeSpan.FromMinutes(4);

        await panel.PreviewRangeCommand.ExecuteAsync();
        Assert.Equal(TimeSpan.FromSeconds(57), _host.Playhead);

        _host.Playhead = TimeSpan.FromSeconds(60.1);
        Assert.Equal(TimeSpan.FromMinutes(4), _host.Playhead);
        Assert.True(panel.IsPreviewingRange);

        _host.Playhead = TimeSpan.FromSeconds(243);
        Assert.False(panel.IsPreviewingRange);
        Assert.True(_host.IsPlayheadResting);
    }

    [Theory]
    [InlineData("0", "1:00", 60, 63)]
    [InlineData("9:00", "", 537, 540)]
    public async Task PreviewingARemovalAtEitherEndPlaysOnlyTheSideThatIsLeft(string from, string to, double start, double stop)
    {
        var panel = Panel();
        panel.Mode = EditMode.Remove;
        panel.InText = from;
        panel.OutText = to;

        await panel.PreviewRangeCommand.ExecuteAsync();
        Assert.Equal(TimeSpan.FromSeconds(start), _host.Playhead);
        _host.Playhead = TimeSpan.FromSeconds(stop);

        Assert.False(panel.IsPreviewingRange);
        Assert.Equal(TimeSpan.FromSeconds(stop), _host.Playhead);
    }

    [Fact]
    public void JumpToInAndOutMoveThePlayheadToTheRangeBounds()
    {
        var panel = Panel();
        Assert.False(panel.JumpToInCommand.CanExecute(null));
        Assert.False(panel.JumpToOutCommand.CanExecute(null));

        panel.InText = "1:30";
        panel.OutText = "4:15";
        Assert.True(panel.JumpToInCommand.CanExecute(null));
        Assert.True(panel.JumpToOutCommand.CanExecute(null));

        panel.JumpToInCommand.Execute(null);
        Assert.Equal(TimeSpan.FromSeconds(90), _host.Playhead);

        panel.JumpToOutCommand.Execute(null);
        Assert.Equal(TimeSpan.FromSeconds(255), _host.Playhead);
    }

    [Fact]
    public Task CompletedTrimBuildsPostEditRowsForPreviewRenameAndTrash() => UiThread.Run(async () =>
    {
        var output = Video("Source · trim", TimeSpan.FromMinutes(3));
        var renamed = new List<(Guid Id, string Title)>();
        var trashed = new List<Guid>();
        var opened = new List<Guid>();
        var released = new List<Guid>();
        _host.ReleaseHook = id => released.Add(id);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _editing.Trim = async (_, _) => { await release.Task; return [output]; };
        var postEdit = new PostEditActions
        {
            RenameAsync = (id, title, _) => { renamed.Add((id, title)); return Task.CompletedTask; },
            TrashAsync = ids => { trashed.AddRange(ids); return Task.FromResult<TrashRequest?>(null); },
            OpenVideoAsync = id => { opened.Add(id); return Task.CompletedTask; },
            ResolveVideo = id => id == output.Id ? new PostEditVideoTarget(output, "/tmp/trimmed.mkv") : null,
            CreatePlayback = () => throw new NotSupportedException(),
            Post = action => action(),
        };
        var panel = new TrimPanelViewModel(new ClipEdits(_editing, _jobs, videos => { _published.AddRange(videos); return Task.CompletedTask; }) { PostEdit = postEdit }, _host, _time);

        panel.InText = "1:00";
        panel.OutText = "4:00";
        await PlannedAsync(panel.TrimPlan);
        Assert.Equal("Lossless copy", panel.TrimPlan.BriefSummary);
        Assert.True(panel.IsEditingControlsShown);
        Assert.False(panel.IsWorking);
        Assert.False(panel.HasPostEditResult);

        panel.TrimCommand.Execute(null);
        Assert.True(panel.IsWorking);
        Assert.False(panel.IsEditingControlsShown);
        Assert.False(panel.HasPostEditResult);
        Assert.False(panel.SetInCommand.CanExecute(null));

        release.SetResult();
        await panel.Job!.Completion;
        await UiThread.Settle();

        Assert.False(panel.IsEditingControlsShown);
        Assert.False(panel.IsWorking);
        Assert.True(panel.HasPostEditResult);
        Assert.False(panel.ShowJobCard);
        Assert.Equal("TRIMMED COPY READY", panel.PostEditHeading);
        var copyRow = Assert.Single(panel.PostEditOutputs);
        Assert.Equal("TRIMMED COPY", copyRow.RoleBadge);
        Assert.NotNull(panel.PostEditOriginal);
        Assert.Equal("ORIGINAL", panel.PostEditOriginal!.RoleBadge);

        // Adopt original's title and save it on the trimmed copy.
        Assert.NotNull(copyRow.AdoptTitleCommand);
        copyRow.AdoptTitleCommand!.Execute(null);
        await copyRow.SaveTitleCommand.ExecuteAsync();
        Assert.Equal([(output.Id, "Source")], renamed);
        Assert.Contains(output.Id, released);

        // Preview toggles the host into preview mode and disables original-timeline edit commands.
        await copyRow.PreviewCommand!.ExecuteAsync();
        Assert.Equal(output.Id, _host.PreviewingVideoId);
        Assert.True(copyRow.IsPreviewing);
        Assert.False(panel.SetInCommand.CanExecute(null));
        Assert.False(panel.SetOutCommand.CanExecute(null));
        Assert.False(panel.TrimCommand.CanExecute(null));

        // Trash original delegates to PostEdit.TrashAsync.
        await panel.PostEditOriginal.TrashCommand!.ExecuteAsync();
        Assert.Equal([_host.Source.Id], trashed);

        // Open navigates to the new copy.
        await copyRow.OpenCommand!.ExecuteAsync();
        Assert.Equal([output.Id], opened);

        // Dismiss returns to original, clears the post-edit card, and returns to the edit controls.
        await panel.DismissPostEditCommand.ExecuteAsync();
        Assert.Null(_host.PreviewingVideoId);
        Assert.False(panel.HasPostEditResult);
        Assert.False(panel.IsWorking);
        Assert.True(panel.IsEditingControlsShown);
        Assert.False(panel.ShowJobCard);
        Assert.True(panel.SetInCommand.CanExecute(null));
        panel.Dispose();
    });

    [Fact]
    public Task CompletedSplitBuildsTwoPartRowsAndOriginalRow() => UiThread.Run(async () =>
    {
        var part1 = Video("Source · part 1", TimeSpan.FromMinutes(4));
        var part2 = Video("Source · part 2", TimeSpan.FromMinutes(6));
        _editing.Split = (_, _) => Task.FromResult<IReadOnlyList<LibraryVideo>>([part1, part2]);
        _host.IsEditShown = true;
        _host.Playhead = TimeSpan.FromMinutes(4);
        var panel = Panel();
        panel.Mode = EditMode.Split;
        await PlannedAsync(panel.SplitPlan);

        panel.SplitCommand.Execute(null);
        await panel.Job!.Completion;
        await UiThread.Settle();

        Assert.True(panel.HasPostEditResult);
        Assert.Equal("SPLIT COPIES READY", panel.PostEditHeading);
        Assert.Equal(["PART 1", "PART 2"], panel.PostEditOutputs.Select(r => r.RoleBadge).ToArray());
        Assert.NotNull(panel.PostEditOriginal);
        panel.Dispose();
    });

    [Fact]
    public async Task MergePageRemovesClipUpdatesOrderNumbersAndStopsShowingRemovedClip()
    {
        var page = Merge(3);
        await page.LoadAsync();
        await page.Plan.Completion;
        var second = page.Sources[1];
        Assert.Equal([1, 2, 3], page.Sources.Select(s => s.OrderNumber).ToArray());
        Assert.True(page.RemoveSourceCommand.CanExecute(second));
        Assert.True(page.Shows(second.Video.Id));

        page.RemoveSourceCommand.Execute(second);
        await PlannedAsync(page.Plan);

        Assert.Equal(2, page.Sources.Count);
        Assert.Equal([1, 2], page.Sources.Select(s => s.OrderNumber).ToArray());
        Assert.False(page.Shows(second.Video.Id));
        Assert.False(page.RemoveSourceCommand.CanExecute(page.Sources[0]));
        await page.DisposeAsync();
    }

    [Fact]
    public Task CompletedMergeLoadsInlinePreviewAllowsRenamingAnyFileAndBatchTrashingOriginals() => UiThread.Run(async () =>
    {
        var clip1 = Video("Beach Day", TimeSpan.FromMinutes(2));
        var clip2 = Video("Sunset", TimeSpan.FromMinutes(3));
        var merged = Video("Merged home video", TimeSpan.FromMinutes(5));
        _editing.Merge = (_, _) => Task.FromResult<IReadOnlyList<LibraryVideo>>([merged]);

        var renamed = new List<(Guid Id, string Title)>();
        var trashed = new List<IReadOnlyCollection<Guid>>();
        var playback = new FakeMergePlayback();
        var videosById = new Dictionary<Guid, (LibraryVideo Video, string Path)>
        {
            [clip1.Id] = (clip1, "/tmp/clip1.mkv"),
            [clip2.Id] = (clip2, "/tmp/clip2.mkv"),
            [merged.Id] = (merged, "/tmp/merged.mkv"),
        };
        var postEdit = new PostEditActions
        {
            RenameAsync = (id, title, _) => { renamed.Add((id, title)); return Task.CompletedTask; },
            TrashAsync = ids => { trashed.Add(ids); return Task.FromResult<TrashRequest?>(null); },
            OpenVideoAsync = _ => Task.CompletedTask,
            ResolveVideo = id => videosById.TryGetValue(id, out var entry) ? new PostEditVideoTarget(entry.Video, entry.Path) : null,
            CreatePlayback = () => playback,
            Post = action => action(),
            Time = _time,
        };
        var edits = new ClipEdits(_editing, _jobs, _ => Task.CompletedTask) { PostEdit = postEdit };
        var page = new MergePageViewModel([clip1, clip2], edits, () => Task.CompletedTask, _time);

        await page.LoadAsync();
        await page.Plan.Completion;
        page.SaveCommand.Execute(null);
        await page.Job!.Completion;
        await UiThread.Settle();

        Assert.True(page.IsMerged);
        Assert.True(page.HasPreviewPlayer);
        Assert.NotNull(page.MergedOutputRow);
        Assert.Equal(2, page.SourceCleanupRows.Count);
        Assert.Equal(2, page.SelectedForTrashCount);

        // Once merged, Shows() tracks the previewed merged video, NOT the source clips (so trashing sources keeps this page open).
        Assert.True(page.Shows(merged.Id));
        Assert.False(page.Shows(clip1.Id));
        Assert.False(page.Shows(clip2.Id));

        // Rename the merged video using the first clip's title.
        page.MergedOutputRow!.AdoptTitleCommand!.Execute(null);
        await page.MergedOutputRow.SaveTitleCommand.ExecuteAsync();
        Assert.Equal([(merged.Id, "Beach Day")], renamed);
        Assert.Equal("Beach Day", page.MergedTitle);

        // Rename a source clip inline.
        page.SourceCleanupRows[1].TitleDraft = "Sunset Raw";
        await page.SourceCleanupRows[1].SaveTitleCommand.ExecuteAsync();
        Assert.Equal((clip2.Id, "Sunset Raw"), renamed[^1]);

        // Preview clip1, then batch-trash selected sources -> switches preview back to merged before trashing!
        await page.SourceCleanupRows[0].PreviewCommand!.ExecuteAsync();
        Assert.True(page.Shows(clip1.Id));
        await page.TrashSelectedCommand.ExecuteAsync();
        Assert.True(page.Shows(merged.Id));
        Assert.Single(trashed);
        Assert.Equal([clip1.Id, clip2.Id], trashed[0].ToArray());

        await page.DisposeAsync();
        Assert.True(playback.Disposed);
    });

    private static LibraryVideo Video(string name, TimeSpan duration) =>
        new(Guid.NewGuid(), $"Videos/{name}.mkv", name, duration, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    /// <summary>A page around the panel: a 10 minute video, paused, with the EDIT tab hidden until a test shows it.</summary>
    private sealed class FakeHost : IEditHost
    {
        private LibraryVideo _source = Video("Source", TimeSpan.FromMinutes(10));
        private TimeSpan _playhead;
        private bool _isPlayheadResting = true, _isEditShown;
        private string? _editBlocker;
        private Guid? _previewingVideoId;

        public event PropertyChangedEventHandler? PropertyChanged;

        public LibraryVideo Source { get => _source; set => Set(ref _source, value); }
        public TimeSpan Playhead { get => _playhead; set => Set(ref _playhead, value); }
        public bool IsPlayheadResting { get => _isPlayheadResting; set => Set(ref _isPlayheadResting, value); }
        public bool IsEditShown { get => _isEditShown; set => Set(ref _isEditShown, value); }
        public string? EditBlocker { get => _editBlocker; set => Set(ref _editBlocker, value); }
        public Guid? PreviewingVideoId { get => _previewingVideoId; set => Set(ref _previewingVideoId, value); }
        public Action<Guid>? ReleaseHook { get; set; }
        public void Seek(TimeSpan position) => Playhead = position;
        public Task SetPlayingAsync(bool playing) { IsPlayheadResting = !playing; return Task.CompletedTask; }
        public Task PreviewVideoAsync(LibraryVideo video, string path, CancellationToken cancellationToken = default)
        {
            PreviewingVideoId = PreviewingVideoId == video.Id ? null : video.Id;
            return Task.CompletedTask;
        }
        public Task ReturnToOriginalAsync(CancellationToken cancellationToken = default) { PreviewingVideoId = null; return Task.CompletedTask; }
        public Task RunWithFileReleasedAsync(Guid videoId, Func<Task> work)
        {
            ReleaseHook?.Invoke(videoId);
            return work();
        }

        private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    private sealed class ScriptedEditing : IClipEditingService
    {
        public List<(TimeSpan Start, TimeSpan End)> TrimPlans { get; } = [];
        public List<(TimeSpan Start, TimeSpan End)> RemovalPlans { get; } = [];
        public (TimeSpan Start, TimeSpan End, ClipCutMode Mode, string Title) LastRemoval { get; private set; }
        public List<TimeSpan> SplitPlans { get; } = [];
        public List<IReadOnlyList<LibraryVideo>> MergePlans { get; } = [];
        public (TimeSpan Start, TimeSpan End, ClipCutMode Mode, LibraryVideo Source, string Title) LastTrim { get; private set; }

        public Func<TimeSpan, TimeSpan, ClipCutPlan> TrimPlan { get; set; } = (start, end) => new ClipCutPlan(start, end, true, "Copied.");
        public Func<TimeSpan, TimeSpan, Task<ClipCutPlan>>? PlanTrimAsyncOverride { get; set; }
        public Func<IReadOnlyList<LibraryVideo>, ClipMergePlan> MergePlan { get; set; } =
            sources => new ClipMergePlan(true, 0, $"Merge plan for {sources.Count} clips.");
        public Func<IProgress<ClipEditProgress>?, CancellationToken, Task<IReadOnlyList<LibraryVideo>>>? Trim { get; set; }
        public Func<IProgress<ClipEditProgress>?, CancellationToken, Task<IReadOnlyList<LibraryVideo>>>? Split { get; set; }
        public Func<IProgress<ClipEditProgress>?, CancellationToken, Task<IReadOnlyList<LibraryVideo>>>? Merge { get; set; }

        public Task<ClipCutPlan> PlanTrimAsync(LibraryVideo source, TimeSpan start, TimeSpan end, ClipCutMode mode = ClipCutMode.Precise,
            CancellationToken cancellationToken = default)
        {
            lock (TrimPlans) TrimPlans.Add((start, end));
            return PlanTrimAsyncOverride is { } plan ? plan(start, end) : Task.FromResult(TrimPlan(start, end));
        }

        public Task<ClipRemovalPlan> PlanRemovalAsync(LibraryVideo source, TimeSpan start, TimeSpan end, ClipCutMode mode = ClipCutMode.Precise,
            CancellationToken cancellationToken = default)
        {
            lock (RemovalPlans) RemovalPlans.Add((start, end));
            return Task.FromResult(new ClipRemovalPlan(start, end, source.Duration - (end - start), true, "Copied."));
        }

        public Task<IReadOnlyList<LibraryVideo>> RemoveAsync(LibraryVideo source, TimeSpan start, TimeSpan end, string title,
            IProgress<ClipEditProgress>? progress = null, CancellationToken cancellationToken = default, ClipCutMode mode = ClipCutMode.Precise)
        {
            LastRemoval = (start, end, mode, title);
            return Task.FromResult<IReadOnlyList<LibraryVideo>>([source with { Id = Guid.NewGuid() }]);
        }

        public Task<ClipCutPlan> PlanSplitAsync(LibraryVideo source, TimeSpan position, CancellationToken cancellationToken = default)
        {
            lock (SplitPlans) SplitPlans.Add(position);
            return Task.FromResult(new ClipCutPlan(position, source.Duration, true, ""));
        }

        public Task<ClipMergePlan> PlanMergeAsync(IReadOnlyList<LibraryVideo> sources, CancellationToken cancellationToken = default)
        {
            lock (MergePlans) MergePlans.Add(sources);
            return Task.FromResult(MergePlan(sources));
        }

        public Task<IReadOnlyList<LibraryVideo>> TrimAsync(LibraryVideo source, TimeSpan start, TimeSpan end, string title,
            IProgress<ClipEditProgress>? progress = null, CancellationToken cancellationToken = default, ClipCutMode mode = ClipCutMode.Precise)
        {
            LastTrim = (start, end, mode, source, title);
            if (Trim is { } trim) return trim(progress, cancellationToken);
            progress?.Report(new ClipEditProgress("Writing", 0.5, "Cuts snapped."));
            return Task.FromResult<IReadOnlyList<LibraryVideo>>([source]);
        }

        public Task<IReadOnlyList<LibraryVideo>> MergeAsync(IReadOnlyList<LibraryVideo> sources, string title,
            IProgress<ClipEditProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Merge is { } merge ? merge(progress, cancellationToken) : Task.FromResult<IReadOnlyList<LibraryVideo>>([sources[0]]);

        public Task<IReadOnlyList<LibraryVideo>> SplitAsync(LibraryVideo source, TimeSpan position, string title,
            IProgress<ClipEditProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Split is { } split ? split(progress, cancellationToken) : Task.FromResult<IReadOnlyList<LibraryVideo>>([]);
    }

    private sealed class FakeMergePlayback : HomeVideoLibrary.Desktop.Playback.IVideoPlayback
    {
        public long Version { get; private set; }
        public bool Disposed { get; private set; }
        public event EventHandler<HomeVideoLibrary.Desktop.Playback.PlaybackUpdate>? Updated { add { } remove { } }
        public Task<HomeVideoLibrary.Desktop.Playback.VideoSurface> CreatePlayerAsync() => Task.FromResult(new HomeVideoLibrary.Desktop.Playback.VideoSurface(null));
        public Task StartAsync(string path, TimeSpan startAt, bool play, CancellationToken cancellationToken) { Version++; return Task.CompletedTask; }
        public Task SetPlayingAsync(bool play) => Task.CompletedTask;
        public Task SeekAsync(TimeSpan position) => Task.CompletedTask;
        public Task SetVolumeAsync(int volume) => Task.CompletedTask;
        public Task SetSpeedAsync(double speed) => Task.CompletedTask;
        public Task CloseAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
