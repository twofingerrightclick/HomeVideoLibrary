using System.ComponentModel;
using HomeVideoLibrary.Core;
using HomeVideoLibrary.UI.Logic;

namespace HomeVideoLibrary.Desktop.ViewModels.Editing;

/// <summary>The video page's EDIT tab: trim to an in/out range or split at the playhead, each saved as new videos by a
/// render job. Times are absolute Matroska timestamps, which equal the displayed playback time for imported videos.</summary>
public sealed class TrimPanelViewModel : ViewModelBase, IDisposable
{
    private readonly ClipEdits _edits;
    private readonly IEditHost _host;
    private TimeSpan? _in, _out;
    // Text the user committed that is not a time; kept so it can be corrected, and cleared by any valid input.
    private string? _rejectedIn, _rejectedOut;
    private TimeSpan _splitAt;
    private bool _isPrecise = true;
    private string _outputTitle = "";
    private JobViewModel? _job, _trimJob, _splitJob;
    private bool _isPreviewingRange;
    private bool _startingPreview;
    private bool _disposed;
    private TimeSpan _previewEnd;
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
        SplitPlan = new PlanReadout(time ?? TimeProvider.System);
        SetInCommand = new RelayCommand(SetInAtPlayhead, () => IsEditingControlsShown && !IsHostPreviewingOutput);
        SetOutCommand = new RelayCommand(SetOutAtPlayhead, () => IsEditingControlsShown && !IsHostPreviewingOutput);
        JumpToInCommand = new RelayCommand(() => { if (RangeStart is { } s) _host.Seek(s); }, () => IsEditingControlsShown && !IsHostPreviewingOutput && RangeStart is not null);
        JumpToOutCommand = new RelayCommand(() => { if (RangeEnd is { } e) _host.Seek(e); }, () => IsEditingControlsShown && !IsHostPreviewingOutput && RangeEnd is not null);
        PreviewRangeCommand = new AsyncCommand(_ => TogglePreviewRangeAsync(), () => IsEditingControlsShown && !IsHostPreviewingOutput && (IsPreviewingRange || HasValidRange), context: "Preview selection");
        ApplyDraggedRangeCommand = new RelayCommand<ScrubRange>(ApplyDraggedRange);
        ClearCommand = new RelayCommand(Clear, () => IsEditingControlsShown && (HasRange || _rejectedIn is not null || _rejectedOut is not null));
        TrimCommand = new RelayCommand(Trim, () => CanTrim);
        SplitCommand = new RelayCommand(Split, () => CanSplit);
        DismissPostEditCommand = new AsyncCommand(token => DismissPostEditAsync(token), () => HasPostEditResult, context: "Dismiss result");
        TrimPlan.PropertyChanged += PlanChanged;
        SplitPlan.PropertyChanged += PlanChanged;
        host.PropertyChanged += HostChanged;
        if (host.IsEditShown && host.IsPlayheadResting) _splitAt = host.Playhead;
        RefreshTrimPlan();
        RefreshSplitPlan();
    }

    /// <summary>Where the kept range starts; null keeps from the beginning.</summary>
    public TimeSpan? In
    {
        get => _in;
        private set { if (SetProperty(ref _in, value)) RangeChanged(); }
    }

    /// <summary>Where the kept range ends; null keeps to the end.</summary>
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

    /// <summary>The range the trim keeps, for the scrub bar; null until an in or out point is set.</summary>
    public TimeSpan? RangeStart => HasRange ? In ?? TimeSpan.Zero : null;
    public TimeSpan? RangeEnd => HasRange ? Out ?? _host.Source.Duration : null;

    /// <summary>Why the range cannot be kept (<see cref="ClipRange"/>'s rule), or null.</summary>
    public string? RangeError => RangeStart is { } start && RangeEnd is { } end ? ClipRange.Problem(start, end, _host.Source.Duration) : null;

    /// <summary>Whether a valid in/out range is marked and ready to preview or adjust.</summary>
    public bool HasValidRange => HasRange && RangeError is null;

    /// <summary>Whether the timeline's trim handles can be dragged directly (only while editing on the EDIT tab).</summary>
    public bool IsRangeEditable => IsEditingControlsShown && HasValidRange && _host.IsEditShown;

    /// <summary>How much footage the trim keeps and how much it cuts off, or null until a valid range is set.</summary>
    public string? KeptSummary
    {
        get
        {
            if (!HasValidRange || RangeStart is not { } start || RangeEnd is not { } end) return null;
            var kept = end - start;
            var removed = _host.Source.Duration - kept;
            if (removed <= TimeSpan.FromMilliseconds(50)) return $"Keeps full {ScrubTimeline.FormatTimestamp(kept)}";
            var cutText = removed < TimeSpan.FromSeconds(1) ? "< 1s" : ScrubTimeline.FormatTimestamp(removed);
            return $"Keeps {ScrubTimeline.FormatTimestamp(kept)} · cuts {cutText}";
        }
    }

    /// <summary>True while playing back only the selected trim range from IN to OUT.</summary>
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

    /// <summary>Frame-accurate cuts (re-encoding a fraction of a second at each cut) instead of keyframe-snapped copies.</summary>
    public bool IsPrecise
    {
        get => _isPrecise;
        set
        {
            if (!SetProperty(ref _isPrecise, value)) return;
            OnPropertyChanged(nameof(PreciseLabel));
            RefreshTrimPlan();
        }
    }

    public string PreciseLabel => IsPrecise ? "Frame-accurate" : "Snaps to keyframes";

    /// <summary>The new videos' title; empty lets the editing service name them after the source.</summary>
    public string OutputTitle { get => _outputTitle; set => SetProperty(ref _outputTitle, value); }

    /// <summary>The source's current title, shown while <see cref="OutputTitle"/> is empty.</summary>
    public string TitleWatermark => _host.Source.Title.Length > 0 ? _host.Source.Title : _host.Source.DisplayName;

    /// <summary>Button label that makes clear trimming produces a new copy.</summary>
    public string TrimButtonLabel => TrimPlan.RendersVideo ? "RENDER COPY" : "SAVE COPY";

    /// <summary>Button label that makes clear splitting produces two new copies.</summary>
    public string SplitButtonLabel => SplitPlan.RendersVideo ? "RENDER 2 COPIES" : "SAVE 2 COPIES";

    /// <summary>Where a split would start the second part: the playhead when it last rested with this tab shown.</summary>
    public TimeSpan SplitAt
    {
        get => _splitAt;
        private set { if (SetProperty(ref _splitAt, value)) RefreshSplitPlan(); }
    }

    /// <summary>What the trim will really keep, whether it copies or renders, and why; refreshed after input pauses.</summary>
    public PlanReadout TrimPlan { get; }

    public PlanReadout SplitPlan { get; }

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

    /// <summary>True while a trim or split job is queued or running; only the progress view is shown.</summary>
    public bool IsWorking => Job is { IsFinished: false };

    /// <summary>True when a trim or split job finished and its review/cleanup card is shown exclusively.</summary>
    public bool HasPostEditResult => _postEditOutputs.Count > 0;

    /// <summary>True when the trim/split/title editing controls are shown (idle, or after failure/cancel/dismiss).</summary>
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
    public RelayCommand SplitCommand { get; }

    private bool IsHostPreviewingOutput => _host.PreviewingVideoId is not null;

    // A ready plan describes exactly the current inputs. While this panel's own trim (or split) is active, pressing
    // again would queue the same edit twice; a split can still queue behind a trim on the render lane.
    private bool CanTrim => !HasPostEditResult && !IsHostPreviewingOutput && _host.EditBlocker is null && TrimPlan.IsReady && _trimJob is not { IsFinished: false };
    private bool CanSplit => !HasPostEditResult && !IsHostPreviewingOutput && _host.EditBlocker is null && SplitPlan.IsReady && _splitJob is not { IsFinished: false };
    private ClipCutMode Mode => IsPrecise ? ClipCutMode.Precise : ClipCutMode.Fast;

    public void SetInAtPlayhead() => SetInPoint(_host.Playhead, null);

    public void SetOutAtPlayhead() => SetOutPoint(_host.Playhead, null);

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
        SplitPlan.PropertyChanged -= PlanChanged;
        TrimPlan.Dispose();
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
                OnPropertyChanged(nameof(RangeError));
                OnPropertyChanged(nameof(HasValidRange));
                OnPropertyChanged(nameof(IsRangeEditable));
                OnPropertyChanged(nameof(KeptSummary));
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
        _previewEnd = end;
        _startingPreview = true;
        IsPreviewingRange = true;
        try
        {
            _host.Seek(start);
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

    private void CheckRangePreviewBound()
    {
        if (!IsPreviewingRange || _startingPreview || _host.Playhead < _previewEnd) return;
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
        OnPropertyChanged(nameof(RangeError));
        OnPropertyChanged(nameof(HasValidRange));
        OnPropertyChanged(nameof(IsRangeEditable));
        OnPropertyChanged(nameof(KeptSummary));
        RefreshTrimPlan();
        UpdateCommands();
    }

    private void RefreshTrimPlan()
    {
        if (RangeStart is not { } start || RangeEnd is not { } end) { TrimPlan.Clear("Set an in or out point to keep part of this video."); return; }
        if (RangeError is { } problem) { TrimPlan.Clear(problem); return; }
        var (source, mode) = (_host.Source, Mode);
        TrimPlan.Request(async token => PlanDescription.Trim(await _edits.Service.PlanTrimAsync(source, start, end, mode, token)));
    }

    private void RefreshSplitPlan()
    {
        var (source, position) = (_host.Source, SplitAt);
        if (!IsInside(position)) { SplitPlan.Clear("Pause where the second part should start."); return; }
        if (!_host.IsEditShown) return; // Planned when the tab shows (see TakeSplitPoint).
        SplitPlan.Request(async token => PlanDescription.Split(await _edits.Service.PlanSplitAsync(source, position, token)));
    }

    private void Trim()
    {
        StopRangePreview(pause: true);
        // Captured now, from the library's current record: the job may start later, and runs on the thread pool.
        var (source, start, end, title, mode) = (_host.Source, RangeStart!.Value, RangeEnd!.Value, OutputTitle, Mode);
        IReadOnlyList<LibraryVideo> outputs = [];
        ClearPostEditResult();
        Job = _trimJob = ClipEditJob.Enqueue(_edits, $"Trim {source.Label}", [source.Id],
            async (editing, progress, token) => outputs = await editing.TrimAsync(source, start, end, title, progress, token, mode));
        _ = CompleteEditAsync(_trimJob, isSplit: false, () => outputs);
    }

    private void Split()
    {
        StopRangePreview(pause: true);
        var (source, position, title) = (_host.Source, SplitAt, OutputTitle);
        IReadOnlyList<LibraryVideo> outputs = [];
        ClearPostEditResult();
        Job = _splitJob = ClipEditJob.Enqueue(_edits, $"Split {source.Label}", [source.Id],
            async (editing, progress, token) => outputs = await editing.SplitAsync(source, position, title, progress, token));
        _ = CompleteEditAsync(_splitJob, isSplit: true, () => outputs);
    }

    private async Task CompleteEditAsync(JobViewModel job, bool isSplit, Func<IReadOnlyList<LibraryVideo>> getOutputs)
    {
        UpdateCommands();
        try
        {
            await job.Completion;
            if (_disposed) return;
            if (ReferenceEquals(Job, job) && job.State == JobState.Succeeded && getOutputs() is { Count: > 0 } outputs)
            {
                BuildPostEditResult(job, isSplit, outputs);
            }
        }
        catch (Exception exception)
        {
            AppErrors.Report(exception, isSplit ? "Split completion" : "Trim completion");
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

    private void BuildPostEditResult(JobViewModel job, bool isSplit, IReadOnlyList<LibraryVideo> outputs)
    {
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
            var badge = isSplit ? $"PART {i + 1}" : "TRIMMED COPY";
            var adoptSource = !isSplit ? source.Label : null;
            var adoptLabel = !isSplit ? "Use original title" : null;
            rows.Add(new EditableVideoRowViewModel(output, badge, isOutput: true,
                renameAsync: rename, previewAsync: preview, openAsync: open,
                adoptTitleSource: adoptSource, adoptTitleLabel: adoptLabel));
        }

        PostEditHeading = isSplit ? "SPLIT COPIES READY" : "TRIMMED COPY READY";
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
            OnPropertyChanged(nameof(TrimButtonLabel));
            OnPropertyChanged(nameof(SplitButtonLabel));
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
        SplitCommand.RaiseCanExecuteChanged();
    }

    private static string Format(TimeSpan? time) => time is { } value ? Timecode.Format(value) : "";
}
