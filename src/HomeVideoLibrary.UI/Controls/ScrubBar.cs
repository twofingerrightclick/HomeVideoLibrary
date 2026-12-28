using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using HomeVideoLibrary.UI.Logic;

namespace HomeVideoLibrary.UI.Controls;

public sealed class SeekRequestedEventArgs(TimeSpan time) : RoutedEventArgs(ScrubBar.SeekRequestedEvent)
{
    public TimeSpan Time { get; } = time;
}

public sealed class RangeChangedEventArgs(TimeSpan start, TimeSpan end) : RoutedEventArgs(ScrubBar.RangeChangedEvent)
{
    public TimeSpan Start { get; } = start;
    public TimeSpan End { get; } = end;
}

/// <summary>
/// Chaptered playback timeline. <see cref="Position"/> is display-only, fed by the player; the bar never
/// writes it. A seek is requested once per gesture, on release of a click or drag and on each Left/Right
/// (5 s, or 1 s with Shift), Home or End, through <see cref="SeekCommand"/> and the
/// <see cref="SeekRequested"/> notification (handle one of them). While dragging, the thumb follows
/// <see cref="ScrubPosition"/>; after a seek it holds the requested time until the player reports a new
/// <see cref="Position"/>. Escape or losing pointer capture cancels a drag without seeking.
/// <see cref="ChapterSegments"/> is a snapshot: assign a new list when chapters change.
/// The hover tooltip is a native popup window above the bar, so it draws over native child surfaces
/// such as a video view. The host may feed it a frame for <see cref="HoverTime"/> through
/// <see cref="HoverPreview"/>.
/// </summary>
[TemplatePart("PART_Popup", typeof(Popup))]
[TemplatePart("PART_HoverTime", typeof(TextBlock))]
[TemplatePart("PART_HoverTimeGhost", typeof(TextBlock))]
[PseudoClasses(":scrubbing", ":range-handle", ":range-removed")]
public class ScrubBar : TemplatedControl
{
    private enum RangeHandle { None, Start, End }

    private const double SegmentGap = 3;
    private const double MomentRadius = 4;
    private const double MinSegmentWidth = 2;
    private const double GrooveInset = 2;
    private const double GrooveHeight = 10;
    private const double GrooveGrowth = 4;
    private const double HoveredSegmentGrowth = 3;
    private const double ThumbWidth = 12;
    private const double ThumbHeight = 18;
    private const double ThumbGrowth = 4;
    private const double MarkerReach = 13;
    private const double MarkerCapWidth = 11;
    private const double MarkerCapHeight = 6;
    private const double RangeBracketReach = 11;
    private const double RangeBracketFoot = 4;
    private const double RangeHandleHitRadius = 9;
    private const double RangeHandleTabWidth = 6;
    private static readonly TimeSpan MinDragRange = TimeSpan.FromMilliseconds(100);

    private static readonly TimeSpan LargeStep = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SmallStep = TimeSpan.FromSeconds(1);

    public static readonly StyledProperty<TimeSpan?> HighlightedChapterStartProperty =
        AvaloniaProperty.Register<ScrubBar, TimeSpan?>(nameof(HighlightedChapterStart));

    /// <summary>The chapter hovered in an external list; highlights its segment without opening a preview.</summary>
    public TimeSpan? HighlightedChapterStart
    {
        get => GetValue(HighlightedChapterStartProperty);
        set => SetValue(HighlightedChapterStartProperty, value);
    }

    public static readonly StyledProperty<IBrush?> MomentBrushProperty =
        AvaloniaProperty.Register<ScrubBar, IBrush?>(nameof(MomentBrush));
    public IBrush? MomentBrush { get => GetValue(MomentBrushProperty); set => SetValue(MomentBrushProperty, value); }

    public static readonly StyledProperty<IReadOnlyList<IChapterMark>?> ChapterSegmentsProperty =
        AvaloniaProperty.Register<ScrubBar, IReadOnlyList<IChapterMark>?>(nameof(ChapterSegments));

    public static readonly StyledProperty<TimeSpan> PositionProperty =
        AvaloniaProperty.Register<ScrubBar, TimeSpan>(nameof(Position));

    /// <summary>Executed with the requested <see cref="TimeSpan"/> for every seek gesture.</summary>
    public static readonly StyledProperty<ICommand?> SeekCommandProperty =
        AvaloniaProperty.Register<ScrubBar, ICommand?>(nameof(SeekCommand));

    public static readonly StyledProperty<TimeSpan> DurationProperty =
        AvaloniaProperty.Register<ScrubBar, TimeSpan>(nameof(Duration));

    public static readonly StyledProperty<TimeSpan> BufferedPositionProperty =
        AvaloniaProperty.Register<ScrubBar, TimeSpan>(nameof(BufferedPosition));

    /// <summary>Where a new chapter would be inserted, drawn as a yellow slice marker; null hides it.</summary>
    public static readonly StyledProperty<TimeSpan?> PreviewMarkerPositionProperty =
        AvaloniaProperty.Register<ScrubBar, TimeSpan?>(nameof(PreviewMarkerPosition));

    /// <summary>Start of a selected range (for example trim in/out), drawn as a shaded span with brackets; null hides it.</summary>
    public static readonly StyledProperty<TimeSpan?> RangeStartProperty =
        AvaloniaProperty.Register<ScrubBar, TimeSpan?>(nameof(RangeStart));

    /// <summary>End of the selected range; the range shows only when it is after <see cref="RangeStart"/>.</summary>
    public static readonly StyledProperty<TimeSpan?> RangeEndProperty =
        AvaloniaProperty.Register<ScrubBar, TimeSpan?>(nameof(RangeEnd));

    /// <summary>When true and a range is shown, its start and end brackets can be dragged directly on the timeline.</summary>
    public static readonly StyledProperty<bool> IsRangeEditableProperty =
        AvaloniaProperty.Register<ScrubBar, bool>(nameof(IsRangeEditable));

    /// <summary>Whether the range is footage to take out rather than keep. The theme then strikes out the range itself
    /// instead of dimming what is outside it.</summary>
    public static readonly StyledProperty<bool> IsRangeRemovedProperty =
        AvaloniaProperty.Register<ScrubBar, bool>(nameof(IsRangeRemoved));

    /// <summary>Executed with a <see cref="ScrubRange"/> when a range handle drag is released.</summary>
    public static readonly StyledProperty<ICommand?> RangeChangedCommandProperty =
        AvaloniaProperty.Register<ScrubBar, ICommand?>(nameof(RangeChangedCommand));

    /// <summary>Dimming wash drawn outside the selected range when <see cref="IsRangeEditable"/> is true.</summary>
    public static readonly StyledProperty<IBrush?> RangeOutsideBrushProperty =
        AvaloniaProperty.Register<ScrubBar, IBrush?>(nameof(RangeOutsideBrush));

    /// <summary>A frame for <see cref="HoverTime"/>, shown in the tooltip above the chapter title; null shows none.</summary>
    public static readonly StyledProperty<IImage?> HoverPreviewProperty =
        AvaloniaProperty.Register<ScrubBar, IImage?>(nameof(HoverPreview));

    /// <summary>Time under the dragged thumb while <see cref="IsScrubbing"/>; null otherwise. Use it for live previews.</summary>
    public static readonly DirectProperty<ScrubBar, TimeSpan?> ScrubPositionProperty =
        AvaloniaProperty.RegisterDirect<ScrubBar, TimeSpan?>(nameof(ScrubPosition), o => o.ScrubPosition);

    public static readonly DirectProperty<ScrubBar, bool> IsScrubbingProperty =
        AvaloniaProperty.RegisterDirect<ScrubBar, bool>(nameof(IsScrubbing), o => o.IsScrubbing);

    /// <summary>Time under the pointer while it is over the bar or dragging; null otherwise.</summary>
    public static readonly DirectProperty<ScrubBar, TimeSpan?> HoverTimeProperty =
        AvaloniaProperty.RegisterDirect<ScrubBar, TimeSpan?>(nameof(HoverTime), o => o.HoverTime);

    /// <summary>Title of the chapter under the pointer; null when not hovering or over untitled footage.</summary>
    public static readonly DirectProperty<ScrubBar, string?> HoverChapterTitleProperty =
        AvaloniaProperty.RegisterDirect<ScrubBar, string?>(nameof(HoverChapterTitle), o => o.HoverChapterTitle);

    public static readonly StyledProperty<IBrush?> TrackBrushProperty =
        AvaloniaProperty.Register<ScrubBar, IBrush?>(nameof(TrackBrush));

    public static readonly StyledProperty<IBrush?> BufferedBrushProperty =
        AvaloniaProperty.Register<ScrubBar, IBrush?>(nameof(BufferedBrush));

    public static readonly StyledProperty<IBrush?> PlayedBrushProperty =
        AvaloniaProperty.Register<ScrubBar, IBrush?>(nameof(PlayedBrush));

    public static readonly StyledProperty<IBrush?> SegmentSheenBrushProperty =
        AvaloniaProperty.Register<ScrubBar, IBrush?>(nameof(SegmentSheenBrush));

    public static readonly StyledProperty<IBrush?> MarkerBrushProperty =
        AvaloniaProperty.Register<ScrubBar, IBrush?>(nameof(MarkerBrush));

    public static readonly StyledProperty<IBrush?> RangeBrushProperty =
        AvaloniaProperty.Register<ScrubBar, IBrush?>(nameof(RangeBrush));

    public static readonly StyledProperty<IBrush?> RangeFillBrushProperty =
        AvaloniaProperty.Register<ScrubBar, IBrush?>(nameof(RangeFillBrush));

    public static readonly StyledProperty<IBrush?> ThumbBrushProperty =
        AvaloniaProperty.Register<ScrubBar, IBrush?>(nameof(ThumbBrush));

    public static readonly StyledProperty<IBrush?> ThumbIndexBrushProperty =
        AvaloniaProperty.Register<ScrubBar, IBrush?>(nameof(ThumbIndexBrush));

    /// <summary>Ring drawn around the groove; themes set it only for keyboard focus.</summary>
    public static readonly StyledProperty<IBrush?> FocusRingBrushProperty =
        AvaloniaProperty.Register<ScrubBar, IBrush?>(nameof(FocusRingBrush));

    public static readonly StyledProperty<BoxShadows> GrooveShadowProperty =
        AvaloniaProperty.Register<ScrubBar, BoxShadows>(nameof(GrooveShadow));

    public static readonly StyledProperty<BoxShadows> PlayedGlowProperty =
        AvaloniaProperty.Register<ScrubBar, BoxShadows>(nameof(PlayedGlow));

    public static readonly StyledProperty<BoxShadows> ThumbShadowProperty =
        AvaloniaProperty.Register<ScrubBar, BoxShadows>(nameof(ThumbShadow));

    /// <summary>0 at rest, 1 fully grown for hover and drag; themes animate it with a transition.</summary>
    public static readonly StyledProperty<double> HoverExpansionProperty =
        AvaloniaProperty.Register<ScrubBar, double>(nameof(HoverExpansion));

    public static readonly RoutedEvent<RoutedEventArgs> ScrubStartedEvent =
        RoutedEvent.Register<ScrubBar, RoutedEventArgs>(nameof(ScrubStarted), RoutingStrategies.Bubble);

    public static readonly RoutedEvent<RoutedEventArgs> ScrubCompletedEvent =
        RoutedEvent.Register<ScrubBar, RoutedEventArgs>(nameof(ScrubCompleted), RoutingStrategies.Bubble);

    /// <summary>Raised when a drag or click is released and on every keyboard seek.</summary>
    public static readonly RoutedEvent<SeekRequestedEventArgs> SeekRequestedEvent =
        RoutedEvent.Register<ScrubBar, SeekRequestedEventArgs>(nameof(SeekRequested), RoutingStrategies.Bubble);

    /// <summary>Raised when a range handle drag is released.</summary>
    public static readonly RoutedEvent<RangeChangedEventArgs> RangeChangedEvent =
        RoutedEvent.Register<ScrubBar, RangeChangedEventArgs>(nameof(RangeChanged), RoutingStrategies.Bubble);

    private IReadOnlyList<ChapterSpan> _spans = [];
    private IReadOnlyList<ChapterSpan> _trackSpans = [];
    private Point? _hoverPoint;
    private bool _isScrubbing;
    private TimeSpan? _scrubPosition;
    private TimeSpan? _pendingSeek;
    private TimeSpan? _hoverTime;
    private string? _hoverChapterTitle;
    private RangeHandle _hoveredHandle;
    private RangeHandle _draggingHandle;
    private TimeSpan? _dragRangeStart;
    private TimeSpan? _dragRangeEnd;
    private IPointer? _capturedPointer;
    private Popup? _popup;
    private TextBlock? _hoverTimeText;
    private TextBlock? _hoverTimeGhost;

    static ScrubBar()
    {
        FocusableProperty.OverrideDefaultValue<ScrubBar>(true);
        AffectsRender<ScrubBar>(
            PositionProperty, BufferedPositionProperty, PreviewMarkerPositionProperty, RangeStartProperty,
            RangeEndProperty, IsRangeEditableProperty, RangeBrushProperty, RangeFillBrushProperty, RangeOutsideBrushProperty,
            TrackBrushProperty, BufferedBrushProperty, PlayedBrushProperty, SegmentSheenBrushProperty, MarkerBrushProperty,
            ThumbBrushProperty, ThumbIndexBrushProperty, FocusRingBrushProperty, GrooveShadowProperty, PlayedGlowProperty,
            ThumbShadowProperty, HoverExpansionProperty, BackgroundProperty, BorderBrushProperty, HighlightedChapterStartProperty);
    }

    public IReadOnlyList<IChapterMark>? ChapterSegments
    {
        get => GetValue(ChapterSegmentsProperty);
        set => SetValue(ChapterSegmentsProperty, value);
    }

    public TimeSpan Position
    {
        get => GetValue(PositionProperty);
        set => SetValue(PositionProperty, value);
    }

    public ICommand? SeekCommand
    {
        get => GetValue(SeekCommandProperty);
        set => SetValue(SeekCommandProperty, value);
    }

    public TimeSpan Duration
    {
        get => GetValue(DurationProperty);
        set => SetValue(DurationProperty, value);
    }

    public TimeSpan BufferedPosition
    {
        get => GetValue(BufferedPositionProperty);
        set => SetValue(BufferedPositionProperty, value);
    }

    public TimeSpan? PreviewMarkerPosition
    {
        get => GetValue(PreviewMarkerPositionProperty);
        set => SetValue(PreviewMarkerPositionProperty, value);
    }

    public TimeSpan? RangeStart
    {
        get => GetValue(RangeStartProperty);
        set => SetValue(RangeStartProperty, value);
    }

    public TimeSpan? RangeEnd
    {
        get => GetValue(RangeEndProperty);
        set => SetValue(RangeEndProperty, value);
    }

    public bool IsRangeEditable
    {
        get => GetValue(IsRangeEditableProperty);
        set => SetValue(IsRangeEditableProperty, value);
    }

    public bool IsRangeRemoved
    {
        get => GetValue(IsRangeRemovedProperty);
        set => SetValue(IsRangeRemovedProperty, value);
    }

    public ICommand? RangeChangedCommand
    {
        get => GetValue(RangeChangedCommandProperty);
        set => SetValue(RangeChangedCommandProperty, value);
    }

    public IBrush? RangeOutsideBrush
    {
        get => GetValue(RangeOutsideBrushProperty);
        set => SetValue(RangeOutsideBrushProperty, value);
    }

    public IImage? HoverPreview
    {
        get => GetValue(HoverPreviewProperty);
        set => SetValue(HoverPreviewProperty, value);
    }

    public bool IsScrubbing
    {
        get => _isScrubbing;
        private set
        {
            if (SetAndRaise(IsScrubbingProperty, ref _isScrubbing, value))
            {
                PseudoClasses.Set(":scrubbing", value);
            }
        }
    }

    public TimeSpan? ScrubPosition
    {
        get => _scrubPosition;
        private set
        {
            if (SetAndRaise(ScrubPositionProperty, ref _scrubPosition, value))
            {
                InvalidateVisual();
            }
        }
    }

    public TimeSpan? HoverTime
    {
        get => _hoverTime;
        private set => SetAndRaise(HoverTimeProperty, ref _hoverTime, value);
    }

    public string? HoverChapterTitle
    {
        get => _hoverChapterTitle;
        private set => SetAndRaise(HoverChapterTitleProperty, ref _hoverChapterTitle, value);
    }

    public IBrush? TrackBrush
    {
        get => GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public IBrush? BufferedBrush
    {
        get => GetValue(BufferedBrushProperty);
        set => SetValue(BufferedBrushProperty, value);
    }

    public IBrush? PlayedBrush
    {
        get => GetValue(PlayedBrushProperty);
        set => SetValue(PlayedBrushProperty, value);
    }

    /// <summary>Overlay painted on every segment after its fill, for a molded highlight.</summary>
    public IBrush? SegmentSheenBrush
    {
        get => GetValue(SegmentSheenBrushProperty);
        set => SetValue(SegmentSheenBrushProperty, value);
    }

    public IBrush? MarkerBrush
    {
        get => GetValue(MarkerBrushProperty);
        set => SetValue(MarkerBrushProperty, value);
    }

    public IBrush? RangeBrush
    {
        get => GetValue(RangeBrushProperty);
        set => SetValue(RangeBrushProperty, value);
    }

    /// <summary>Wash over the groove between the range brackets.</summary>
    public IBrush? RangeFillBrush
    {
        get => GetValue(RangeFillBrushProperty);
        set => SetValue(RangeFillBrushProperty, value);
    }

    public IBrush? ThumbBrush
    {
        get => GetValue(ThumbBrushProperty);
        set => SetValue(ThumbBrushProperty, value);
    }

    public IBrush? ThumbIndexBrush
    {
        get => GetValue(ThumbIndexBrushProperty);
        set => SetValue(ThumbIndexBrushProperty, value);
    }

    public IBrush? FocusRingBrush
    {
        get => GetValue(FocusRingBrushProperty);
        set => SetValue(FocusRingBrushProperty, value);
    }

    public BoxShadows GrooveShadow
    {
        get => GetValue(GrooveShadowProperty);
        set => SetValue(GrooveShadowProperty, value);
    }

    public BoxShadows PlayedGlow
    {
        get => GetValue(PlayedGlowProperty);
        set => SetValue(PlayedGlowProperty, value);
    }

    public BoxShadows ThumbShadow
    {
        get => GetValue(ThumbShadowProperty);
        set => SetValue(ThumbShadowProperty, value);
    }

    public double HoverExpansion
    {
        get => GetValue(HoverExpansionProperty);
        set => SetValue(HoverExpansionProperty, value);
    }

    public event EventHandler<RoutedEventArgs>? ScrubStarted
    {
        add => AddHandler(ScrubStartedEvent, value);
        remove => RemoveHandler(ScrubStartedEvent, value);
    }

    public event EventHandler<RoutedEventArgs>? ScrubCompleted
    {
        add => AddHandler(ScrubCompletedEvent, value);
        remove => RemoveHandler(ScrubCompletedEvent, value);
    }

    public event EventHandler<SeekRequestedEventArgs>? SeekRequested
    {
        add => AddHandler(SeekRequestedEvent, value);
        remove => RemoveHandler(SeekRequestedEvent, value);
    }

    public event EventHandler<RangeChangedEventArgs>? RangeChanged
    {
        add => AddHandler(RangeChangedEvent, value);
        remove => RemoveHandler(RangeChangedEvent, value);
    }

    private double TrackLeft => GrooveInset;

    private double TrackWidth => Math.Max(0, Bounds.Width - 2 * GrooveInset);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_popup is not null)
        {
            _popup.IsOpen = false;
        }

        _popup = e.NameScope.Find<Popup>("PART_Popup");
        _hoverTimeText = e.NameScope.Find<TextBlock>("PART_HoverTime");
        _hoverTimeGhost = e.NameScope.Find<TextBlock>("PART_HoverTimeGhost");
        if (_popup is not null)
        {
            _popup.PlacementTarget = this;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        CancelScrub();
        CancelRangeDrag();
        SetHoveredHandle(RangeHandle.None);
        ClearHover();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ChapterSegmentsProperty || change.Property == DurationProperty)
        {
            if (change.Property == DurationProperty && Duration <= TimeSpan.Zero)
            {
                CancelScrub();
                CancelRangeDrag();
                SetHoveredHandle(RangeHandle.None);
                ClearHover();
            }

            RebuildSpans();
        }
        else if (change.Property == IsRangeRemovedProperty)
        {
            PseudoClasses.Set(":range-removed", IsRangeRemoved);
        }
        else if (change.Property == PositionProperty)
        {
            _pendingSeek = null;
        }
        else if (change.Property == RangeStartProperty || change.Property == RangeEndProperty)
        {
            if (_draggingHandle == RangeHandle.None)
            {
                SetHoveredHandle(_hoverPoint is { } point ? HitTestRangeHandle(point.X) : RangeHandle.None);
            }
        }
        else if (change.Property == IsRangeEditableProperty && !IsRangeEditable)
        {
            CancelRangeDrag();
            SetHoveredHandle(RangeHandle.None);
        }
        else if ((change.Property == IsEffectivelyEnabledProperty && !IsEffectivelyEnabled)
            || (change.Property == IsVisibleProperty && !IsVisible))
        {
            CancelScrub();
            CancelRangeDrag();
            SetHoveredHandle(RangeHandle.None);
            ClearHover();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);
        if (_draggingHandle != RangeHandle.None)
        {
            UpdateRangeDrag(point.X);
            return;
        }

        if (IsScrubbing)
        {
            ScrubPosition = TimeAt(point.X);
        }
        else
        {
            SetHoveredHandle(HitTestRangeHandle(point.X));
        }

        UpdateHover(point);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!IsScrubbing && _draggingHandle == RangeHandle.None)
        {
            SetHoveredHandle(RangeHandle.None);
            ClearHover();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled
            || IsScrubbing
            || _draggingHandle != RangeHandle.None
            || e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
            || Duration <= TimeSpan.Zero)
        {
            return;
        }

        var point = e.GetPosition(this);
        var handle = HitTestRangeHandle(point.X);
        if (handle != RangeHandle.None && RangeStart is { } start && RangeEnd is { } end && end > start)
        {
            e.Handled = true;
            Focus(NavigationMethod.Pointer);
            _capturedPointer = e.Pointer;
            e.Pointer.Capture(this);
            _draggingHandle = handle;
            _dragRangeStart = start < TimeSpan.Zero ? TimeSpan.Zero : start > Duration ? Duration : start;
            _dragRangeEnd = end < TimeSpan.Zero ? TimeSpan.Zero : end > Duration ? Duration : end;
            SetHoveredHandle(handle);
            UpdateRangeDrag(point.X);
            return;
        }

        e.Handled = true;
        Focus(NavigationMethod.Pointer);
        _capturedPointer = e.Pointer;
        e.Pointer.Capture(this);
        ScrubPosition = TimeAt(point.X);
        IsScrubbing = true;
        RaiseEvent(new RoutedEventArgs(ScrubStartedEvent));
        UpdateHover(point);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        if (_draggingHandle != RangeHandle.None)
        {
            e.Handled = true;
            var point = e.GetPosition(this);
            UpdateRangeDrag(point.X);
            EndRangeDrag(commit: true);
            if (!new Rect(Bounds.Size).Contains(point))
            {
                SetHoveredHandle(RangeHandle.None);
                ClearHover();
            }
            else
            {
                SetHoveredHandle(HitTestRangeHandle(point.X));
            }

            return;
        }

        if (!IsScrubbing)
        {
            return;
        }

        e.Handled = true;
        ScrubPosition = TimeAt(e.GetPosition(this).X);
        EndScrub(commit: true);
        if (!new Rect(Bounds.Size).Contains(e.GetPosition(this)))
        {
            ClearHover();
        }
    }

    // Capture is lost without a release when the window deactivates or a popup grabs the pointer; the
    // user never let go on a target, so that ends the drag without seeking.
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _capturedPointer = null;
        CancelScrub();
        CancelRangeDrag();
        ClearHover();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
        {
            return;
        }

        if (IsScrubbing || _draggingHandle != RangeHandle.None)
        {
            if (e.Key == Key.Escape)
            {
                CancelScrub();
                CancelRangeDrag();
                e.Handled = true;
            }

            return;
        }

        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? SmallStep : LargeStep;

        // Steps accumulate from an outstanding request so repeated presses are not lost to player latency.
        var from = _pendingSeek ?? Position;
        TimeSpan? target = e.Key switch
        {
            Key.Left => from - step,
            Key.Right => from + step,
            Key.Home => TimeSpan.Zero,
            Key.End => Duration,
            _ => null,
        };
        if (target is not { } time || Duration <= TimeSpan.Zero)
        {
            return;
        }

        e.Handled = true;
        RequestSeek(time < TimeSpan.Zero ? TimeSpan.Zero : time > Duration ? Duration : time);
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        // Without a fill the bar is only hit-testable where segments are drawn.
        context.FillRectangle(Brushes.Transparent, new Rect(size));

        var expansion = Math.Clamp(HoverExpansion, 0, 1);
        var centerY = Snap(size.Height / 2);
        var grooveHeight = Snap(GrooveHeight + GrooveGrowth * expansion);
        var groove = new Rect(0, centerY - Snap(grooveHeight / 2), size.Width, grooveHeight);
        context.DrawRectangle(Background, null, new RoundedRect(groove, 3), GrooveShadow);
        if (FocusRingBrush is { } ring)
        {
            context.DrawRectangle(null, new Pen(ring, 2), new RoundedRect(groove.Inflate(4), 6));
        }

        var inner = groove.Deflate(GrooveInset);
        var trackWidth = TrackWidth;
        var playX = Snap(TrackLeft + ScrubTimeline.TimeToX(ScrubPosition ?? _pendingSeek ?? Position, Duration, trackWidth));
        var bufferedX = Snap(TrackLeft + ScrubTimeline.TimeToX(BufferedPosition, Duration, trackWidth));
        var hoverIndex = HoverTime is { } hover && _trackSpans.Count > 1 && ScrubTimeline.SpanIndexAt(_spans, hover) >= 0
            ? ScrubTimeline.SpanIndexAt(_trackSpans, hover) : -1;

        var listHoverIndex = -1;
        if (HighlightedChapterStart is { } start && _spans.Any(span => span.Start == start))
            for (var i = 0; i < _trackSpans.Count; i++)
                if (_trackSpans[i].Start == start) { listHoverIndex = i; break; }

        var extents = ScrubTimeline.LayoutSegments(_trackSpans, Duration, trackWidth, SegmentGap, MinSegmentWidth);
        for (var i = 0; i < extents.Count; i++)
        {
            var left = Snap(TrackLeft + extents[i].Left);
            var right = Math.Max(left + 1, Snap(TrackLeft + extents[i].Right));
            var grow = i == listHoverIndex ? Snap(HoveredSegmentGrowth)
                : i == hoverIndex ? Snap(HoveredSegmentGrowth * expansion) : 0;
            var segment = new Rect(left, inner.Top - grow, right - left, inner.Height + 2 * grow);
            DrawSegment(context, segment, playX, bufferedX);
        }

        foreach (var moment in (ChapterSegments ?? []).Where(mark => mark.Start == mark.End && mark.Start >= TimeSpan.Zero && mark.Start < Duration))
        {
            var x = Snap(TrackLeft + ScrubTimeline.TimeToX(moment.Start, Duration, trackWidth));
            context.DrawEllipse(MomentBrush, null, new Point(x, centerY), MomentRadius, MomentRadius);
        }

        var shownRangeStart = _draggingHandle != RangeHandle.None ? _dragRangeStart : RangeStart;
        var shownRangeEnd = _draggingHandle != RangeHandle.None ? _dragRangeEnd : RangeEnd;
        if (ScrubTimeline.LayoutRange(shownRangeStart, shownRangeEnd, Duration, trackWidth) is { } range)
        {
            DrawRange(context, Snap(TrackLeft + range.Left), Snap(TrackLeft + range.Right), groove, trackWidth);
        }

        if (Duration > TimeSpan.Zero)
        {
            DrawThumb(context, playX, centerY, expansion);
            if (PreviewMarkerPosition is { } marker)
            {
                var markerX = Snap(TrackLeft + ScrubTimeline.TimeToX(marker, Duration, trackWidth));
                DrawMarker(context, markerX, centerY);
            }
        }
    }

    private void DrawSegment(DrawingContext context, Rect segment, double playX, double bufferedX)
    {
        var shape = new RoundedRect(segment, 1.5);
        context.DrawRectangle(TrackBrush, null, shape);
        var tall = new Rect(segment.Left, segment.Top - 8, segment.Width, segment.Height + 16);

        if (bufferedX > playX && bufferedX > segment.Left && playX < segment.Right)
        {
            using (context.PushClip(new Rect(Math.Max(playX, segment.Left), tall.Top, bufferedX - Math.Max(playX, segment.Left), tall.Height)))
            {
                context.DrawRectangle(BufferedBrush, null, shape);
            }
        }

        if (playX > segment.Left)
        {
            using (context.PushClip(new Rect(tall.Left - 8, tall.Top, Math.Min(playX, segment.Right) - tall.Left + 8, tall.Height)))
            {
                context.DrawRectangle(PlayedBrush, null, shape, PlayedGlow);
            }
        }

        context.DrawRectangle(SegmentSheenBrush, null, shape);
    }

    private void DrawThumb(DrawingContext context, double x, double centerY, double expansion)
    {
        var width = Snap(ThumbWidth + ThumbGrowth / 2 * expansion);
        var height = Snap(ThumbHeight + ThumbGrowth * expansion);
        var body = new Rect(x - Snap(width / 2), centerY - Snap(height / 2), width, height);
        context.DrawRectangle(ThumbBrush, null, new RoundedRect(body, 3), ThumbShadow);
        if (BorderBrush is { } rim)
        {
            context.DrawRectangle(null, new Pen(rim, 1), new RoundedRect(body.Deflate(0.5), 2.5));
        }

        var index = new Rect(x - 1, body.Top + 4, 2, body.Height - 8);
        context.FillRectangle(ThumbIndexBrush ?? Brushes.Transparent, index);
    }

    // A wash over the groove between two square brackets that reach past it, like a deck's A-B repeat marks.
    // When editable, the trimmed-away wings are dimmed and each bracket gains a tactile trim handle.
    private void DrawRange(DrawingContext context, double left, double right, Rect groove, double trackWidth)
    {
        if (IsRangeEditable && RangeOutsideBrush is { } outside)
        {
            var trackRight = TrackLeft + trackWidth;
            if (left > TrackLeft)
            {
                context.FillRectangle(outside, new Rect(TrackLeft, groove.Top, left - TrackLeft, groove.Height));
            }

            if (right < trackRight)
            {
                context.FillRectangle(outside, new Rect(right, groove.Top, trackRight - right, groove.Height));
            }
        }

        context.FillRectangle(RangeFillBrush ?? Brushes.Transparent, new Rect(left, groove.Top, right - left, groove.Height));
        if (RangeBrush is not { } brush)
        {
            return;
        }

        var top = groove.Center.Y - RangeBracketReach;
        var bottom = groove.Center.Y + RangeBracketReach;
        if (IsRangeEditable)
        {
            var height = bottom - top;
            var leftActive = _draggingHandle == RangeHandle.Start || _hoveredHandle == RangeHandle.Start;
            var rightActive = _draggingHandle == RangeHandle.End || _hoveredHandle == RangeHandle.End;
            var leftWidth = leftActive ? RangeHandleTabWidth + 2 : RangeHandleTabWidth;
            var rightWidth = rightActive ? RangeHandleTabWidth + 2 : RangeHandleTabWidth;

            var leftTab = new Rect(left - leftWidth / 2, top, leftWidth, height);
            var rightTab = new Rect(right - rightWidth / 2, top, rightWidth, height);
            context.DrawRectangle(brush, null, new RoundedRect(leftTab, 2));
            context.DrawRectangle(brush, null, new RoundedRect(rightTab, 2));

            // Top and bottom rails connecting the two handles so the selection reads as a single frame.
            var railPen = new Pen(brush, 1.5);
            context.DrawLine(railPen, new Point(left, top + 0.75), new Point(right, top + 0.75));
            context.DrawLine(railPen, new Point(left, bottom - 0.75), new Point(right, bottom - 0.75));

            if (Background is { } grip)
            {
                var gripPen = new Pen(grip, 1.2);
                context.DrawLine(gripPen, new Point(Snap(left), top + 5), new Point(Snap(left), bottom - 5));
                context.DrawLine(gripPen, new Point(Snap(right), top + 5), new Point(Snap(right), bottom - 5));
            }

            return;
        }

        var pen = new Pen(brush, 2, lineCap: PenLineCap.Flat, lineJoin: PenLineJoin.Miter);
        foreach (var (x, foot) in new[] { (left, RangeBracketFoot), (right, -RangeBracketFoot) })
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(new Point(x + foot, top), false);
                g.LineTo(new Point(x, top));
                g.LineTo(new Point(x, bottom));
                g.LineTo(new Point(x + foot, bottom));
                g.EndFigure(false);
            }

            context.DrawGeometry(null, pen, geometry);
        }
    }

    // A slice line through the track with a downward cap, outlined so it reads over red and gray alike.
    private void DrawMarker(DrawingContext context, double x, double centerY)
    {
        var top = centerY - MarkerReach;
        var bottom = centerY + MarkerReach - 2;
        var halfCap = MarkerCapWidth / 2;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(x - halfCap, top), true);
            g.LineTo(new Point(x + halfCap, top));
            g.LineTo(new Point(x + 1, top + MarkerCapHeight));
            g.LineTo(new Point(x + 1, bottom));
            g.LineTo(new Point(x - 1, bottom));
            g.LineTo(new Point(x - 1, top + MarkerCapHeight));
            g.EndFigure(true);
        }

        if (BorderBrush is { } outline)
        {
            context.DrawGeometry(null, new Pen(outline, 2, lineJoin: PenLineJoin.Miter), geometry);
        }

        context.DrawGeometry(MarkerBrush, null, geometry);
    }

    private TimeSpan TimeAt(double x) => ScrubTimeline.XToTime(x - TrackLeft, Duration, TrackWidth);

    private bool IsInsideMoment(Point point, double centerX)
    {
        var dy = point.Y - Snap(Bounds.Height / 2);
        var dx = point.X - centerX;
        return dx * dx + dy * dy <= MomentRadius * MomentRadius;
    }

    private void UpdateHover(Point point, bool allowMomentSnap = true, TimeSpan? explicitTime = null, string? titleOverride = null)
    {
        if (Duration <= TimeSpan.Zero || !IsEffectivelyEnabled)
        {
            ClearHover();
            return;
        }

        _hoverPoint = point;
        var x = point.X;
        var time = explicitTime ?? TimeAt(x);
        var moment = allowMomentSnap
            ? (ChapterSegments ?? []).Where(mark => mark.Start == mark.End && mark.Start >= TimeSpan.Zero && mark.Start < Duration)
                .OrderBy(mark => Math.Abs(Snap(TrackLeft + ScrubTimeline.TimeToX(mark.Start, Duration, TrackWidth)) - x))
                .FirstOrDefault(mark => IsInsideMoment(point, Snap(TrackLeft + ScrubTimeline.TimeToX(mark.Start, Duration, TrackWidth))))
            : null;
        if (moment is not null) time = moment.Start;
        var index = ScrubTimeline.SpanIndexAt(_spans, time);
        HoverTime = time;
        HoverChapterTitle = titleOverride is not null ? titleOverride
            : moment is not null ? (string.IsNullOrEmpty(moment.Title) ? "Moment" : moment.Title)
            : index >= 0 && !string.IsNullOrEmpty(_spans[index].Title) ? _spans[index].Title : null;
        var text = moment is null ? ScrubTimeline.FormatTimestamp(time) : ScrubTimeline.FormatMomentTimestamp(time);
        if (_hoverTimeText is not null)
        {
            _hoverTimeText.Text = text;
        }

        if (_hoverTimeGhost is not null)
        {
            _hoverTimeGhost.Text = new string(text.Select(c => char.IsDigit(c) ? '8' : c).ToArray());
        }

        PlaceTooltip(Math.Clamp(x, TrackLeft, TrackLeft + TrackWidth));
        InvalidateVisual();
    }

    private void PlaceTooltip(double x)
    {
        if (_popup?.Child is not { } tip)
        {
            return;
        }

        tip.Measure(Size.Infinity);
        var width = Bounds.Width;
        var half = tip.DesiredSize.Width / 2;
        var center = half * 2 >= width ? width / 2 : Math.Clamp(x, half, width - half);
        _popup.HorizontalOffset = Math.Round(center - width / 2);
        if (!_popup.IsOpen)
        {
            _popup.IsOpen = true;
        }
    }

    private void ClearHover()
    {
        _hoverPoint = null;
        HoverTime = null;
        HoverChapterTitle = null;
        if (_popup is not null)
        {
            _popup.IsOpen = false;
        }

        InvalidateVisual();
    }

    private void EndScrub(bool commit)
    {
        if (!IsScrubbing)
        {
            return;
        }

        var target = ScrubPosition;
        IsScrubbing = false;
        ScrubPosition = null;
        ReleaseCapture();
        if (commit && target is { } time)
        {
            RequestSeek(time);
        }

        RaiseEvent(new RoutedEventArgs(ScrubCompletedEvent));
    }

    private void CancelScrub()
    {
        EndScrub(commit: false);
    }

    private void ReleaseCapture()
    {
        if (_capturedPointer is { } pointer)
        {
            _capturedPointer = null;
            pointer.Capture(null);
        }
    }

    private RangeHandle HitTestRangeHandle(double x)
    {
        if (!IsRangeEditable || !IsEffectivelyEnabled || Duration <= TimeSpan.Zero)
        {
            return RangeHandle.None;
        }

        var start = _draggingHandle != RangeHandle.None ? _dragRangeStart : RangeStart;
        var end = _draggingHandle != RangeHandle.None ? _dragRangeEnd : RangeEnd;
        if (ScrubTimeline.LayoutRange(start, end, Duration, TrackWidth) is not { } range)
        {
            return RangeHandle.None;
        }

        var leftX = TrackLeft + range.Left;
        var rightX = TrackLeft + range.Right;
        var distLeft = Math.Abs(x - leftX);
        var distRight = Math.Abs(x - rightX);
        if (distLeft > RangeHandleHitRadius && distRight > RangeHandleHitRadius)
        {
            return RangeHandle.None;
        }

        if (Math.Abs(distLeft - distRight) < 1e-6)
        {
            return x >= rightX ? RangeHandle.End : RangeHandle.Start;
        }

        return distLeft < distRight ? RangeHandle.Start : RangeHandle.End;
    }

    private void SetHoveredHandle(RangeHandle handle)
    {
        if (_hoveredHandle == handle)
        {
            return;
        }

        _hoveredHandle = handle;
        PseudoClasses.Set(":range-handle", handle != RangeHandle.None || _draggingHandle != RangeHandle.None);
        InvalidateVisual();
    }

    private void UpdateRangeDrag(double x)
    {
        if (_draggingHandle == RangeHandle.None || _dragRangeStart is not { } start || _dragRangeEnd is not { } end || Duration <= TimeSpan.Zero)
        {
            return;
        }

        var minSpan = TimeSpan.FromTicks(Math.Min(MinDragRange.Ticks, Math.Max(1, Duration.Ticks / 10)));
        var time = TimeAt(x);
        if (_draggingHandle == RangeHandle.Start)
        {
            var maxStart = end - minSpan;
            if (maxStart < TimeSpan.Zero) maxStart = TimeSpan.Zero;
            _dragRangeStart = time < TimeSpan.Zero ? TimeSpan.Zero : time > maxStart ? maxStart : time;
            time = _dragRangeStart.Value;
        }
        else
        {
            var minEnd = start + minSpan;
            if (minEnd > Duration) minEnd = Duration;
            _dragRangeEnd = time < minEnd ? minEnd : time > Duration ? Duration : time;
            time = _dragRangeEnd.Value;
        }

        var handleX = TrackLeft + ScrubTimeline.TimeToX(time, Duration, TrackWidth);
        var label = _draggingHandle == RangeHandle.Start ? "IN" : "OUT";
        UpdateHover(new Point(handleX, Bounds.Height / 2), allowMomentSnap: false, explicitTime: time, titleOverride: label);
        InvalidateVisual();
    }

    private void EndRangeDrag(bool commit)
    {
        if (_draggingHandle == RangeHandle.None)
        {
            return;
        }

        var start = _dragRangeStart;
        var end = _dragRangeEnd;
        _draggingHandle = RangeHandle.None;
        _dragRangeStart = null;
        _dragRangeEnd = null;
        ReleaseCapture();
        if (!commit)
        {
            _hoveredHandle = RangeHandle.None;
            PseudoClasses.Set(":range-handle", false);
            ClearHover();
        }
        else
        {
            PseudoClasses.Set(":range-handle", _hoveredHandle != RangeHandle.None);
            InvalidateVisual();
        }

        if (commit && start is { } s && end is { } e && e > s)
        {
            var range = new ScrubRange(s, e);
            if (RangeChangedCommand is { } command && command.CanExecute(range))
            {
                command.Execute(range);
            }

            RaiseEvent(new RangeChangedEventArgs(s, e));
        }
    }

    private void CancelRangeDrag()
    {
        EndRangeDrag(commit: false);
    }

    private void RequestSeek(TimeSpan time)
    {
        _pendingSeek = time;
        InvalidateVisual();
        if (SeekCommand is { } command && command.CanExecute(time))
        {
            command.Execute(time);
        }

        RaiseEvent(new SeekRequestedEventArgs(time));
    }

    private void RebuildSpans()
    {
        _spans = ScrubTimeline.BuildSpans(ChapterSegments ?? [], Duration);
        _trackSpans = ScrubTimeline.TrackSpans(_spans, Duration);
        if (_hoverPoint is { } point) UpdateHover(point);
        InvalidateVisual();
    }

    private double Snap(double value)
    {
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        return Math.Floor(value * scale + 0.5) / scale;
    }
}
