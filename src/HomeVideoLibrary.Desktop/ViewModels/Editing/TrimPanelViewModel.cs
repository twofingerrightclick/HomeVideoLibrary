using System.ComponentModel;
using HomeVideoLibrary.Core;
using HomeVideoLibrary.UI.Logic;

namespace HomeVideoLibrary.Desktop.ViewModels.Editing;

/// <summary>The video page's EDIT tab: keep an in/out range (trim), remove one, or split at the playhead, each saved as new
/// videos by a render job. <see cref="Mode"/> picks one; only its plan is kept up to date. Times are absolute Matroska
/// timestamps, which equal the displayed playback time for imported videos.</summary>
public sealed class TrimPanelViewModel : ViewModelBase, IDisposable
{
    /// <summary>How much a removal's preview plays on each side of the cut.</summary>
    private static readonly TimeSpan PreviewMargin = TimeSpan.FromSeconds(3);

    private readonly ClipEdits _edits;
    private readonly IEditHost _host;
    private EditMode _mode;
    private TimeSpan? _in, _out;
    // Text the user committed that is not a time; kept so it can be corrected, and cleared by any valid input.
    private string? _rejectedIn, _rejectedOut;
    private TimeSpan _splitAt;
    private bool _isPrecise = true;
    private string _outputTitle = "";
    private JobViewModel? _job, _trimJob, _removeJob, _splitJob;
    private bool _isPreviewingRange;
    private bool _startingPreview;
    private bool _disposed;
    private TimeSpan _previewEnd;
    // The removed range a preview still has to jump over; null when it plays straight through.
    private ScrubRange? _previewSkip;
    private string _postEditHeading = "";
    private string _postEditStatusText = "";
    private string _postEditHint = "";
    private IReadOnlyList<EditableVideoRowViewModel> _postEditOutputs = [];
    private EditableVideoRowViewModel? _postEditOriginal;

    /// <param name="edits">Plans the edits and runs them as render jobs, which keep running if the page closes.</param>
    /// <param name="host">The page: the video, the playhead, whether this tab shows and what blocks an edit.</param>
    /// <param name="time">Clock for the plan delay; tests pass a fake.</param>
    public TrimPanelViewModel(ClipEdits edits, IEditHost host, TimeProvider? time = null)
    {
        _edits = edits; _host = host;
        TrimPlan = new PlanReadout(time ?? TimeProvider.System);
        RemovePlan = new PlanReadout(time ?? TimeProvider.System);
        SplitPlan = new PlanReadout(time ?? TimeProvider.System);
        SetInCommand = new RelayCommand(SetInAtPlayhead, () => IsEditingControlsShown && !IsHostPreviewingOutput);
        SetOutCommand = new RelayCommand(SetOutAtPlayhead, () => IsEditingControlsShown && !IsHostPreviewingOutput);
        JumpToInCommand = new RelayCommand(() => { if (RangeStart is { } s) _host.Seek(s); }, () => IsEditingControlsShown && !IsHostPreviewingOutput && RangeStart is not null);
        JumpToOutCommand = new RelayCommand(() => { if (RangeEnd is { } e) _host.Seek(e); }, () => IsEditingControlsShown && !IsHostPreviewingOutput && RangeEnd is not null);
        PreviewRangeCommand = new AsyncCommand(_ => TogglePreviewRangeAsync(), () => IsEditingControlsShown && !IsHostPreviewingOutput && (IsPreviewingRange || (HasValidRange && !HasRejectedText)), context: "Preview selection");
        ApplyDraggedRangeCommand = new RelayCommand<ScrubRange>(ApplyDraggedRange);
        ClearCommand = new RelayCommand(Clear, () => IsEditingControlsShown && (HasRange || HasRejectedText));
        TrimCommand = new RelayCommand(Trim, () => CanTrim);
        RemoveCommand = new RelayCommand(Remove, () => CanRemove);
        SplitCommand = new RelayCommand(Split, () => CanSplit);
        DismissPostEditCommand = new AsyncCommand(token => DismissPostEditAsync(token), () => HasPostEditResult, context: "Dismiss result");
        TrimPlan.PropertyChanged += PlanChanged;
        RemovePlan.PropertyChanged += PlanChanged;
        SplitPlan.PropertyChanged += PlanChanged;
        host.PropertyChanged += HostChanged;
        if (host.IsEditShown && host.IsPlayheadResting) _splitAt = host.Playhead;
        RefreshPlan();
    }

    /// <summary>The selected edit. The in and out points stay when it changes, so a marked range can be kept or removed.</summary>
    public EditMode Mode
    {
        get => _mode;
        set
        {
            if (!SetProperty(ref _mode, value)) return;
            StopRangePreview(pause: true);
            foreach (var name in new[] { nameof(IsTrimMode), nameof(IsRemoveMode), nameof(IsSplitMode), nameof(IsRangeMode),
                         nameof(PreviewRangeTip), nameof(Plan), nameof(CommitCommand), nameof(CommitLabel), nameof(CommitTip) })
                OnPropertyChanged(name);
            NotifyRangeState();
            RefreshPlan();
            UpdateCommands();
        }
    }

    /// <summary>The three mode cards. Each only turns its mode on; another card turns it off.</summary>
    public bool IsTrimMode { get => Mode == EditMode.Trim; set { if (value) Mode = EditMode.Trim; } }
    public bool IsRemoveMode { get => Mode == EditMode.Remove; set { if (value) Mode = EditMode.Remove; } }
    public bool IsSplitMode { get => Mode == EditMode.Split; set { if (value) Mode = EditMode.Split; } }

    /// <summary>Whether the edit works on the in/out range, which the timeline then shows.</summary>
    public bool IsRangeMode => Mode is EditMode.Trim or EditMode.Remove;

    /// <summary>Where the range starts; null means the beginning of the video.</summary>
    public TimeSpan? In
    {
        get => _in;
        private set { if (SetProperty(ref _in, value)) RangeChanged(); }
    }

    /// <summary>Where the range ends; null means the end of the video.</summary>
    public TimeSpan? Out
    {
        get => _out;
        private set { if (SetProperty(ref _out, value)) RangeChanged(); }
    }

    /// <summary>The in point as text. Setting it commits: a time sets <see cref="In"/>, empty text clears it, and
    /// anything else is kept with <see cref="InTextError"/>. Bind it so the view writes only when editing ends.</summary>
    public string InText
    {
        get => _rejectedIn ?? Format(In);
        set { var (time, rejected) = Parse(value); SetInPoint(time, rejected); }
    }

    public string OutText
    {
        get => _rejectedOut ?? Format(Out);
        set { var (time, rejected) = Parse(value); SetOutPoint(time, rejected); }
    }

    public string? InTextError => _rejectedIn is null ? null : "Enter the in point as h:mm:ss.fff, m:ss or seconds.";
    public string? OutTextError => _rejectedOut is null ? null : "Enter the out point as h:mm:ss.fff, m:ss or seconds.";

    public bool HasRange => In is not null || Out is not null;

    /// <summary>The range to keep or remove, for the scrub bar; null until an in or out point is set.</summary>
    public TimeSpan? RangeStart => HasRange ? In ?? TimeSpan.Zero : null;
    public TimeSpan? RangeEnd => HasRange ? Out ?? _host.Source.Duration : null;

    /// <summary>Why the range cannot be kept or removed (<see cref="ClipRange"/>'s rules), or null.</summary>
    public string? RangeError => RangeStart is not { } start || RangeEnd is not { } end || NeedsOtherPoint ? null
        : IsRemoveMode ? ClipRange.RemovalProblem(start, end, TimeSpan.Zero, _host.Source.Duration) : ClipRange.Problem(start, end, _host.Source.Duration);

    /// <summary>Whether a removal has one point so far, at the start or end of the video, so that the range is still all of it.</summary>
    private bool NeedsOtherPoint => IsRemoveMode && (In is null) != (Out is null) && RangeStart is { } start && RangeEnd is { } end &&
        ClipRange.Problem(start, end, _host.Source.Duration) is null &&
        ClipRange.RemovalProblem(start, end, TimeSpan.Zero, _host.Source.Duration) is not null;

    /// <summary>Whether <see cref="RangeHint"/> still applies.</summary>
    public bool ShowsRangeHint => !HasRange || NeedsOtherPoint;

    /// <summary>What to do next, shown until the range is marked.</summary>
    public string RangeHint
    {
        get
        {
            if (NeedsOtherPoint) return Out is null ? "Now press O where the unwanted part ends." : "Now press I where the unwanted part starts.";
            return IsRemoveMode
                ? "Press I where the unwanted part starts and O where it ends. Drag the handles on the timeline to adjust it."
                : "Press I / O to mark IN and OUT, then drag the yellow handles on the timeline.";
        }
    }

    /// <summary>Whether a valid in/out range is marked and ready to preview or adjust.</summary>
    public bool HasValidRange => HasRange && !NeedsOtherPoint && RangeError is null;

    /// <summary>Whether the timeline's trim handles can be dragged directly (only while editing a range on the EDIT tab). A
    /// removal dragged over the whole video keeps them, so it can be dragged back.</summary>
    public bool IsRangeEditable => IsRangeMode && IsEditingControlsShown && _host.IsEditShown &&
        RangeStart is { } start && RangeEnd is { } end && ClipRange.Problem(start, end, _host.Source.Duration) is null;

    /// <summary>How much footage the edit keeps and how much it cuts, or null until a valid range is set.</summary>
    public string? RangeSummary
    {
        get
        {
            if (!HasValidRange || RangeStart is not { } start || RangeEnd is not { } end) return null;
            if (IsRemoveMode)
            {
                var length = (end < _host.Source.Duration ? end : _host.Source.Duration) - start;
                return $"Removes {ShortLength(length)} · keeps {ShortLength(_host.Source.Duration - length)}";
            }
            var kept = end - start;
            var removed = _host.Source.Duration - kept;
            if (removed <= TimeSpan.FromMilliseconds(50)) return $"Keeps full {ScrubTimeline.FormatTimestamp(kept)}";
            return $"Keeps {ScrubTimeline.FormatTimestamp(kept)} · cuts {ShortLength(removed)}";
        }
    }

    private static string ShortLength(TimeSpan length) =>
        length < TimeSpan.FromSeconds(1) ? "< 1s" : ScrubTimeline.FormatTimestamp(length);

    /// <summary>True while previewing the edit: the kept range from IN to OUT, or playback across a removed one.</summary>
    public bool IsPreviewingRange
    {
        get => _isPreviewingRange;
        private set
        {
            if (!SetProperty(ref _isPreviewingRange, value)) return;
            OnPropertyChanged(nameof(PreviewRangeLabel));
            PreviewRangeCommand.RaiseCanExecuteChanged();
        }
    }

    public string PreviewRangeLabel => IsPreviewingRange ? "STOP" : "PREVIEW";

    public string PreviewRangeTip => IsRemoveMode
        ? "Play across the cut: a few seconds before it, then straight on to what follows"
        : "Play only the kept range from IN to OUT";

    /// <summary>Frame-accurate cuts (re-encoding a fraction of a second at each cut) instead of keyframe-snapped copies.</summary>
    public bool IsPrecise
    {
        get => _isPrecise;
        set
        {
            if (!SetProperty(ref _isPrecise, value)) return;
            OnPropertyChanged(nameof(PreciseLabel));
            RefreshPlan();
        }
    }

    public string PreciseLabel => IsPrecise ? "Frame-accurate" : "Snaps to keyframes";

    /// <summary>The new videos' title; empty lets the editing service name them after the source.</summary>
    public string OutputTitle { get => _outputTitle; set => SetProperty(ref _outputTitle, value); }

    /// <summary>The source's current title, shown while <see cref="OutputTitle"/> is empty.</summary>
    public string TitleWatermark => _host.Source.Title.Length > 0 ? _host.Source.Title : _host.Source.DisplayName;

    /// <summary>Where a split would start the second part: the playhead when it last rested with this tab shown.</summary>
    public TimeSpan SplitAt
    {
        get => _splitAt;
        private set { if (SetProperty(ref _splitAt, value)) RefreshSplitPlan(); }
    }

    /// <summary>What the trim will really keep, whether it copies or renders, and why; refreshed after input pauses.</summary>
    public PlanReadout TrimPlan { get; }

    public PlanReadout RemovePlan { get; }
    public PlanReadout SplitPlan { get; }

    /// <summary>The selected mode's plan, save key and wording.</summary>
    public PlanReadout Plan => Mode switch { EditMode.Trim => TrimPlan, EditMode.Remove => RemovePlan, _ => SplitPlan };
    public RelayCommand CommitCommand => Mode switch { EditMode.Trim => TrimCommand, EditMode.Remove => RemoveCommand, _ => SplitCommand };
    public string CommitLabel => $"{Plan.ActionLabel} {(IsSplitMode ? "2 COPIES" : "COPY")}";
    public string CommitTip => Mode switch
    {
        EditMode.Trim => "Create a new trimmed copy — the original stays untouched",
        EditMode.Remove => "Create a new copy without the marked part — the original stays untouched",
        _ => "Create two new video copies — the original stays untouched",
    };

    /// <summary>The latest edit started here, shown with its progress, CANCEL and OPEN; null until one starts.</summary>
    public JobViewModel? Job
    {
        get => _job;
        private set
        {
            if (!SetProperty(ref _job, value)) return;
            NotifyStageState();
        }
    }

    /// <summary>True while an edit job is queued or running; only the progress view is shown.</summary>
    public bool IsWorking => Job is { IsFinished: false };

    /// <summary>True when an edit job finished and its review/cleanup card is shown exclusively.</summary>
    public bool HasPostEditResult => _postEditOutputs.Count > 0;

    /// <summary>True when the mode cards and editing controls are shown (idle, or after failure/cancel/dismiss).</summary>
    public bool IsEditingControlsShown => !IsWorking && !HasPostEditResult;

    /// <summary>Shows the raw job card for finished jobs without a post-edit card (failed, cancelled, or zero-output).</summary>
    public bool ShowJobCard => Job is { IsFinished: true } && !HasPostEditResult;

    public string PostEditHeading { get => _postEditHeading; private set => SetProperty(ref _postEditHeading, value); }
    public string PostEditStatusText { get => _postEditStatusText; private set => SetProperty(ref _postEditStatusText, value); }
    public string PostEditHint { get => _postEditHint; private set => SetProperty(ref _postEditHint, value); }
    public IReadOnlyList<EditableVideoRowViewModel> PostEditOutputs { get => _postEditOutputs; private set => SetProperty(ref _postEditOutputs, value); }
    public EditableVideoRowViewModel? PostEditOriginal { get => _postEditOriginal; private set => SetProperty(ref _postEditOriginal, value); }
    public AsyncCommand DismissPostEditCommand { get; }

    /// <summary>Why edits are blocked by the page (for example unsaved details), or null.</summary>
    public string? EditBlocker => _host.EditBlocker;

    public RelayCommand SetInCommand { get; }
    public RelayCommand SetOutCommand { get; }
    public RelayCommand JumpToInCommand { get; }
    public RelayCommand JumpToOutCommand { get; }
    public AsyncCommand PreviewRangeCommand { get; }
    public RelayCommand<ScrubRange> ApplyDraggedRangeCommand { get; }
    public RelayCommand ClearCommand { get; }

    /// <summary>Queues a render job for the planned range; edits from other pages may already be queued.</summary>
    public RelayCommand TrimCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand SplitCommand { get; }

    private bool IsHostPreviewingOutput => _host.PreviewingVideoId is not null;

    // A ready plan describes exactly the current inputs. While this panel's own trim (or split) is active, pressing
    // again would queue the same edit twice; a split can still queue behind a trim on the render lane.
    private bool CanTrim => !HasRejectedText && CanStart(TrimPlan, _trimJob);
    private bool CanRemove => !HasRejectedText && CanStart(RemovePlan, _removeJob);
    private bool CanSplit => CanStart(SplitPlan, _splitJob);
    private bool HasRejectedText => _rejectedIn is not null || _rejectedOut is not null;
    private bool CanStart(PlanReadout plan, JobViewModel? job) =>
        !HasPostEditResult && !IsHostPreviewingOutput && _host.EditBlocker is null && plan.IsReady && job is not { IsFinished: false };
    private ClipCutMode CutMode => IsPrecise ? ClipCutMode.Precise : ClipCutMode.Fast;

    public void SetInAtPlayhead()
    {
        LeaveSplitMode();
        SetInPoint(_host.Playhead, null);
    }

    public void SetOutAtPlayhead()
    {
        LeaveSplitMode();
        SetOutPoint(_host.Playhead, null);
    }

    // The I and O keys work in every mode; a split has no range to show them in.
    private void LeaveSplitMode()
    {
        if (IsSplitMode) Mode = EditMode.Trim;
    }

    /// <summary>Applies a range dragged directly on the timeline, clearing any invalid text drafts.</summary>
    public void ApplyDraggedRange(ScrubRange range)
    {
        StopRangePreview(pause: true);
        _rejectedIn = null;
        _rejectedOut = null;
        var changed = SetProperty(ref _in, range.Start, nameof(In));
        changed |= SetProperty(ref _out, range.End, nameof(Out));
        OnPropertyChanged(nameof(InText));
        OnPropertyChanged(nameof(OutText));
        OnPropertyChanged(nameof(InTextError));
        OnPropertyChanged(nameof(OutTextError));
        if (changed) RangeChanged();
        else UpdateCommands();
    }

    public void Dispose()
    {
        _disposed = true;
        IsPreviewingRange = false;
        _host.PropertyChanged -= HostChanged;
        TrimPlan.PropertyChanged -= PlanChanged;
        RemovePlan.PropertyChanged -= PlanChanged;
        SplitPlan.PropertyChanged -= PlanChanged;
        TrimPlan.Dispose();
        RemovePlan.Dispose();
        SplitPlan.Dispose();
    }

    /// <summary>Keeps post-edit output and original rows synced with the latest library snapshot (renames, trash).</summary>
    public void SyncFromLibrary(Func<Guid, LibraryVideo?> findVideo)
    {
        if (!HasPostEditResult) return;
        foreach (var row in _postEditOutputs) row.SyncFromLibrary(findVideo(row.Id));
        _postEditOriginal?.SyncFromLibrary(findVideo(_postEditOriginal.Id));
    }

    /// <summary>Waits for any in-flight post-edit title writes before leaving the page or closing the app.</summary>
    public Task SettlePendingRenamesAsync()
    {
        var pending = _postEditOutputs.Select(row => row.SaveTitleCommand.Completion).ToList();
        if (_postEditOriginal is { } original) pending.Add(original.SaveTitleCommand.Completion);
        return pending.Count == 0 ? Task.CompletedTask : Task.WhenAll(pending);
    }

    private void HostChanged(object? sender, PropertyChangedEventArgs args)
    {
        switch (args.PropertyName)
        {
            // Playhead changes arrive on every playback tick; only a resting playhead is a split point.
            case nameof(IEditHost.Playhead):
                TakeSplitPoint();
                CheckRangePreviewBound();
                break;
            case nameof(IEditHost.IsPlayheadResting):
                TakeSplitPoint();
                if (IsPreviewingRange && !_startingPreview && _host.IsPlayheadResting) IsPreviewingRange = false;
                break;
            case nameof(IEditHost.IsEditShown):
                TakeSplitPoint();
                OnPropertyChanged(nameof(IsRangeEditable));
                break;
            case nameof(IEditHost.EditBlocker):
                OnPropertyChanged(nameof(EditBlocker));
                UpdateCommands();
                break;
            case nameof(IEditHost.PreviewingVideoId):
                if (IsHostPreviewingOutput) StopRangePreview(pause: false);
                SyncPreviewIndicators();
                TakeSplitPoint();
                UpdateCommands();
                break;
            case nameof(IEditHost.Source):
                OnPropertyChanged(nameof(TitleWatermark));
                OnPropertyChanged(nameof(RangeEnd));
                NotifyRangeState();
                UpdateCommands();
                break;
        }
    }

    private async Task TogglePreviewRangeAsync()
    {
        if (IsPreviewingRange)
        {
            IsPreviewingRange = false;
            await _host.SetPlayingAsync(false);
            return;
        }

        if (!HasValidRange || RangeStart is not { } start || RangeEnd is not { } end) return;
        TimeSpan from;
        (from, _previewEnd, _previewSkip) = PreviewRoute(start, end);
        _startingPreview = true;
        IsPreviewingRange = true;
        try
        {
            _host.Seek(from);
            await _host.SetPlayingAsync(true);
            if (_host.IsPlayheadResting) IsPreviewingRange = false;
        }
        catch
        {
            IsPreviewingRange = false;
            throw;
        }
        finally
        {
            _startingPreview = false;
        }
    }

    /// <summary>Where a preview starts and stops, and what it jumps over: a trim plays its range; a removal plays from just
    /// before the cut to just after it, or only the side that is left when the range touches the start or end.</summary>
    private (TimeSpan From, TimeSpan Until, ScrubRange? Skip) PreviewRoute(TimeSpan start, TimeSpan end)
    {
        if (!IsRemoveMode) return (start, end, null);
        var duration = _host.Source.Duration;
        var before = start > PreviewMargin ? start - PreviewMargin : TimeSpan.Zero;
        var after = end + PreviewMargin < duration ? end + PreviewMargin : duration;
        if (start < ClipRange.MinimumLength) return (end, after, null);
        if (duration - end < ClipRange.MinimumLength) return (before, start, null);
        return (before, after, new ScrubRange(start, end));
    }

    private void CheckRangePreviewBound()
    {
        if (!IsPreviewingRange || _startingPreview) return;
        if (_previewSkip is { } skip)
        {
            if (_host.Playhead < skip.Start) return;
            _previewSkip = null; // Before the seek, which moves the playhead and comes back here.
            if (_host.Playhead < skip.End) _host.Seek(skip.End);
            return;
        }
        if (_host.Playhead < _previewEnd) return;
        StopRangePreview(pause: true);
    }

    private void StopRangePreview(bool pause)
    {
        if (!IsPreviewingRange) return;
        IsPreviewingRange = false;
        if (pause) _ = PauseSafelyAsync();
    }

    private async Task PauseSafelyAsync()
    {
        try { await _host.SetPlayingAsync(false); }
        catch (Exception exception) { AppErrors.Report(exception, "Pause preview"); }
    }

    private void TakeSplitPoint()
    {
        if (!IsHostPreviewingOutput && _host.IsEditShown && _host.IsPlayheadResting) SplitAt = _host.Playhead;
    }

    private void Clear()
    {
        SetInPoint(null, null);
        SetOutPoint(null, null);
    }

    /// <summary>Sets the in point, or keeps it and shows <paramref name="rejected"/> text that is not a time.</summary>
    private void SetInPoint(TimeSpan? time, string? rejected)
    {
        _rejectedIn = rejected;
        if (rejected is null) In = time;
        OnPropertyChanged(nameof(InText));
        OnPropertyChanged(nameof(InTextError));
        UpdateCommands();
    }

    private void SetOutPoint(TimeSpan? time, string? rejected)
    {
        _rejectedOut = rejected;
        if (rejected is null) Out = time;
        OnPropertyChanged(nameof(OutText));
        OnPropertyChanged(nameof(OutTextError));
        UpdateCommands();
    }

    private static (TimeSpan? Time, string? Rejected) Parse(string? text) =>
        string.IsNullOrWhiteSpace(text) ? (null, null) : Timecode.TryParse(text, out var time) ? (time, null) : (null, text);

    private void RangeChanged()
    {
        StopRangePreview(pause: false);
        OnPropertyChanged(nameof(HasRange)); OnPropertyChanged(nameof(RangeStart)); OnPropertyChanged(nameof(RangeEnd));
        NotifyRangeState();
        RefreshPlan();
        UpdateCommands();
    }

    private void NotifyRangeState()
    {
        OnPropertyChanged(nameof(RangeError));
        OnPropertyChanged(nameof(RangeHint));
        OnPropertyChanged(nameof(ShowsRangeHint));
        OnPropertyChanged(nameof(HasValidRange));
        OnPropertyChanged(nameof(IsRangeEditable));
        OnPropertyChanged(nameof(RangeSummary));
    }

    /// <summary>Plans the selected edit and drops the other plans: planning reads the file, and only one edit is on screen.</summary>
    private void RefreshPlan()
    {
        foreach (var plan in new[] { TrimPlan, RemovePlan, SplitPlan })
            if (plan != Plan) plan.Clear("");
        switch (Mode)
        {
            case EditMode.Trim: RefreshTrimPlan(); break;
            case EditMode.Remove: RefreshRemovePlan(); break;
            default: RefreshSplitPlan(); break;
        }
    }

    private void RefreshRemovePlan()
    {
        if (RangeStart is not { } start || RangeEnd is not { } end) { RemovePlan.Clear("Set in and out points around the part to remove."); return; }
        if (RangeError is { } problem) { RemovePlan.Clear(problem); return; }
        if (NeedsOtherPoint) { RemovePlan.Clear(RangeHint); return; }
        var (source, mode) = (_host.Source, CutMode);
        RemovePlan.Request(async token => PlanDescription.Removal(await _edits.Service.PlanRemovalAsync(source, start, end, mode, token)));
    }

    private void RefreshTrimPlan()
    {
        if (RangeStart is not { } start || RangeEnd is not { } end) { TrimPlan.Clear("Set an in or out point to keep part of this video."); return; }
        if (RangeError is { } problem) { TrimPlan.Clear(problem); return; }
        var (source, mode) = (_host.Source, CutMode);
        TrimPlan.Request(async token => PlanDescription.Trim(await _edits.Service.PlanTrimAsync(source, start, end, mode, token)));
    }

    private void RefreshSplitPlan()
    {
        if (!IsSplitMode) return;
        var (source, position) = (_host.Source, SplitAt);
        if (!IsInside(position)) { SplitPlan.Clear("Pause where the second part should start."); return; }
        if (!_host.IsEditShown) return; // Planned when the tab shows (see TakeSplitPoint).
        SplitPlan.Request(async token => PlanDescription.Split(await _edits.Service.PlanSplitAsync(source, position, token)));
    }

    private void Trim()
    {
        StopRangePreview(pause: true);
        // Captured now, from the library's current record: the job may start later, and runs on the thread pool.
        var (source, start, end, title, mode) = (_host.Source, RangeStart!.Value, RangeEnd!.Value, OutputTitle, CutMode);
        IReadOnlyList<LibraryVideo> outputs = [];
        ClearPostEditResult();
        Job = _trimJob = ClipEditJob.Enqueue(_edits, $"Trim {source.Label}", [source.Id],
            async (editing, progress, token) => outputs = await editing.TrimAsync(source, start, end, title, progress, token, mode));
        _ = CompleteEditAsync(_trimJob, EditMode.Trim, () => outputs);
    }

    private void Remove()
    {
        StopRangePreview(pause: true);
        var (source, start, end, title, mode) = (_host.Source, RangeStart!.Value, RangeEnd!.Value, OutputTitle, CutMode);
        IReadOnlyList<LibraryVideo> outputs = [];
        ClearPostEditResult();
        Job = _removeJob = ClipEditJob.Enqueue(_edits, $"Remove part of {source.Label}", [source.Id],
            async (editing, progress, token) => outputs = await editing.RemoveAsync(source, start, end, title, progress, token, mode));
        _ = CompleteEditAsync(_removeJob, EditMode.Remove, () => outputs);
    }

    private void Split()
    {
        StopRangePreview(pause: true);
        var (source, position, title) = (_host.Source, SplitAt, OutputTitle);
        IReadOnlyList<LibraryVideo> outputs = [];
        ClearPostEditResult();
        Job = _splitJob = ClipEditJob.Enqueue(_edits, $"Split {source.Label}", [source.Id],
            async (editing, progress, token) => outputs = await editing.SplitAsync(source, position, title, progress, token));
        _ = CompleteEditAsync(_splitJob, EditMode.Split, () => outputs);
    }

    private async Task CompleteEditAsync(JobViewModel job, EditMode edit, Func<IReadOnlyList<LibraryVideo>> getOutputs)
    {
        UpdateCommands();
        try
        {
            await job.Completion;
            if (_disposed) return;
            if (ReferenceEquals(Job, job) && job.State == JobState.Succeeded && getOutputs() is { Count: > 0 } outputs)
            {
                BuildPostEditResult(job, edit, outputs);
            }
        }
        catch (Exception exception)
        {
            AppErrors.Report(exception, $"{edit} completion");
        }
        finally
        {
            if (!_disposed)
            {
                NotifyStageState();
                UpdateCommands();
            }
        }
    }

    private void BuildPostEditResult(JobViewModel job, EditMode edit, IReadOnlyList<LibraryVideo> outputs)
    {
        var isSplit = edit == EditMode.Split;
        var copy = edit == EditMode.Remove ? "EDITED COPY" : "TRIMMED COPY";
        var postEdit = _edits.PostEdit;
        var source = _host.Source;
        Func<Guid, string, CancellationToken, Task>? rename = postEdit is null
            ? null
            : (id, title, token) => _host.RunWithFileReleasedAsync(id, () => postEdit.RenameAsync(id, title, token));
        Func<EditableVideoRowViewModel, Task>? preview = postEdit is null
            ? null
            : row => PreviewOutputRowAsync(row, postEdit);
        Func<Guid, Task>? open = postEdit?.OpenVideoAsync;
        Func<EditableVideoRowViewModel, Task>? trash = postEdit is null
            ? null
            : async row => { await postEdit.TrashAsync([row.Id]); };

        var rows = new List<EditableVideoRowViewModel>(outputs.Count);
        for (var i = 0; i < outputs.Count; i++)
        {
            var output = outputs[i];
            var badge = isSplit ? $"PART {i + 1}" : copy;
            var adoptSource = !isSplit ? source.Label : null;
            var adoptLabel = !isSplit ? "Use original title" : null;
            rows.Add(new EditableVideoRowViewModel(output, badge, isOutput: true,
                renameAsync: rename, previewAsync: preview, openAsync: open,
                adoptTitleSource: adoptSource, adoptTitleLabel: adoptLabel));
        }

        PostEditHeading = isSplit ? "SPLIT COPIES READY" : copy + " READY";
        PostEditStatusText = job.StatusText;
        PostEditHint = isSplit
            ? $"Preview either copy, rename any video, or move the original {PlatformText.ToTrash}."
            : $"Preview your new copy, rename either video, or move the original {PlatformText.ToTrash}.";
        PostEditOutputs = rows;
        PostEditOriginal = new EditableVideoRowViewModel(source, "ORIGINAL", isOutput: false,
            renameAsync: rename, trashAsync: trash);
        SyncPreviewIndicators();
        NotifyStageState();
        DismissPostEditCommand.RaiseCanExecuteChanged();
    }

    private async Task PreviewOutputRowAsync(EditableVideoRowViewModel row, PostEditActions postEdit)
    {
        var resolved = postEdit.ResolveVideo(row.Id);
        if (resolved is null)
        {
            row.ErrorMessage = "This video is no longer available to preview.";
            return;
        }
        await _host.PreviewVideoAsync(resolved.Video, resolved.Path);
    }

    private async Task DismissPostEditAsync(CancellationToken cancellationToken = default)
    {
        if (_host.PreviewingVideoId is not null) await _host.ReturnToOriginalAsync(cancellationToken);
        if (_disposed) return;
        ClearPostEditResult();
        if (Job is { IsFinished: true }) Job = null;
    }

    private void ClearPostEditResult()
    {
        if (!HasPostEditResult) return;
        PostEditHeading = "";
        PostEditStatusText = "";
        PostEditHint = "";
        PostEditOutputs = [];
        PostEditOriginal = null;
        NotifyStageState();
        DismissPostEditCommand.RaiseCanExecuteChanged();
    }

    private void NotifyStageState()
    {
        OnPropertyChanged(nameof(IsWorking));
        OnPropertyChanged(nameof(HasPostEditResult));
        OnPropertyChanged(nameof(IsEditingControlsShown));
        OnPropertyChanged(nameof(ShowJobCard));
        OnPropertyChanged(nameof(IsRangeEditable));
        UpdateCommands();
    }

    private void SyncPreviewIndicators()
    {
        var active = _host.PreviewingVideoId;
        foreach (var row in _postEditOutputs) row.SetPreviewing(active == row.Id);
    }

    private bool IsInside(TimeSpan position) => position > TimeSpan.Zero && position < _host.Source.Duration;

    private void PlanChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PlanReadout.State))
        {
            OnPropertyChanged(nameof(CommitLabel));
            UpdateCommands();
        }
    }

    private void UpdateCommands()
    {
        SetInCommand.RaiseCanExecuteChanged();
        SetOutCommand.RaiseCanExecuteChanged();
        ClearCommand.RaiseCanExecuteChanged();
        JumpToInCommand.RaiseCanExecuteChanged();
        JumpToOutCommand.RaiseCanExecuteChanged();
        PreviewRangeCommand.RaiseCanExecuteChanged();
        TrimCommand.RaiseCanExecuteChanged();
        RemoveCommand.RaiseCanExecuteChanged();
        SplitCommand.RaiseCanExecuteChanged();
    }

    private static string Format(TimeSpan? time) => time is { } value ? Timecode.Format(value) : "";
}
