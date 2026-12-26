using System.Windows.Input;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using HomeVideoLibrary.UI.Logic;

namespace HomeVideoLibrary.UI.Controls;

/// <summary>
/// Lies over a shelf of upright tapes and holds the one taken off it. Setting <see cref="IsOut"/> rocks the tape forward
/// out of its <see cref="Slot"/> and turns it horizontal in the middle, up to <see cref="MaxTapeWidth"/> wide, over a
/// dimmed shelf; clearing it plays the same way back and raises <see cref="Returned"/>. The motion can turn around midway,
/// and a host sets <see cref="MotionDuration"/> to zero for reduced motion. The content is the horizontal spine; it takes
/// the pointer once <c>:held</c>.
/// </summary>
[TemplatePart("PART_Scrim", typeof(Control))]
[TemplatePart("PART_Tape", typeof(Control))]
[TemplatePart("PART_End", typeof(Control))]
[PseudoClasses(":held")]
public class VhsPullOut : ContentControl
{
    public static readonly StyledProperty<bool> IsOutProperty =
        AvaloniaProperty.Register<VhsPullOut, bool>(nameof(IsOut));

    /// <summary>0 with the tape in its slot, 1 with it held. Follows <see cref="IsOut"/>.</summary>
    public static readonly StyledProperty<double> ProgressProperty =
        AvaloniaProperty.Register<VhsPullOut, double>(nameof(Progress));

    public static readonly StyledProperty<double> MaxTapeWidthProperty =
        AvaloniaProperty.Register<VhsPullOut, double>(nameof(MaxTapeWidth), 900);

    /// <summary>How long the whole way between slot and hand takes; zero moves the tape at once.</summary>
    public static readonly StyledProperty<TimeSpan> MotionDurationProperty =
        AvaloniaProperty.Register<VhsPullOut, TimeSpan>(nameof(MotionDuration), validate: duration => duration >= TimeSpan.Zero);

    /// <summary>Runs when the user presses beside the held tape.</summary>
    public static readonly StyledProperty<ICommand?> DismissCommandProperty =
        AvaloniaProperty.Register<VhsPullOut, ICommand?>(nameof(DismissCommand));

    public static readonly RoutedEvent<RoutedEventArgs> ReturnedEvent =
        RoutedEvent.Register<VhsPullOut, RoutedEventArgs>(nameof(Returned), RoutingStrategies.Direct);

    private readonly MatrixTransform _tapePose = new();
    private readonly MatrixTransform _endPose = new();
    private Control? _scrim;
    private Control? _tape;
    private Control? _end;
    private Visual? _slot;
    private Size _tapeSize;
    private Rect _slotBounds;
    private CancellationTokenSource? _motion;

    static VhsPullOut() => AffectsMeasure<VhsPullOut>(MaxTapeWidthProperty);

    /// <summary>The tape is back in its slot.</summary>
    public event EventHandler<RoutedEventArgs>? Returned
    {
        add => AddHandler(ReturnedEvent, value);
        remove => RemoveHandler(ReturnedEvent, value);
    }

    public bool IsOut
    {
        get => GetValue(IsOutProperty);
        set => SetValue(IsOutProperty, value);
    }

    public double Progress
    {
        get => GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public TimeSpan MotionDuration
    {
        get => GetValue(MotionDurationProperty);
        set => SetValue(MotionDurationProperty, value);
    }

    public double MaxTapeWidth
    {
        get => GetValue(MaxTapeWidthProperty);
        set => SetValue(MaxTapeWidthProperty, value);
    }

    public ICommand? DismissCommand
    {
        get => GetValue(DismissCommandProperty);
        set => SetValue(DismissCommandProperty, value);
    }

    /// <summary>The upright spine's place on the shelf, followed while the tape moves. When it goes away the tape returns
    /// to where the slot last was.</summary>
    public Visual? Slot
    {
        get => _slot;
        set
        {
            _slot = value;
            // A motion's first frame may come before its first step; it must not show the tape where the last one was.
            UpdatePose(Bounds.Size);
        }
    }

    /// <summary>Puts the tape back at once, without playing its return or raising <see cref="Returned"/>.</summary>
    public void Reset()
    {
        SetCurrentValue(IsOutProperty, false);
        StopMotion();
        Progress = 0;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _scrim = e.NameScope.Find<Control>("PART_Scrim");
        _tape = e.NameScope.Find<Control>("PART_Tape");
        _end = e.NameScope.Find<Control>("PART_End");
        if (_scrim is not null)
        {
            _scrim.PointerPressed += (_, args) =>
            {
                args.Handled = true;
                // The second press of a double-click on a shelved tape lands here, before the tape has come under it.
                if (args.ClickCount == 1 && DismissCommand is { } dismiss && dismiss.CanExecute(null))
                {
                    dismiss.Execute(null);
                }
            };
        }

        if (_tape is not null)
        {
            _tape.RenderTransform = _tapePose;
        }

        if (_end is not null)
        {
            _end.RenderTransform = _endPose;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = Math.Min(MaxTapeWidth, Math.Max(0, availableSize.Width - Padding.Left - Padding.Right));
        _tapeSize = VhsSpine.FitSize(new Size(width, double.PositiveInfinity));
        SetSize(_tape, _tapeSize);
        SetSize(_end, TapePullPose.EndSize(_tapeSize));
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);
        UpdatePose(finalSize);
        return arranged;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsOutProperty)
        {
            _ = MoveAsync(IsOut ? 1 : 0);
        }
        else if (change.Property == ProgressProperty)
        {
            PseudoClasses.Set(":held", Progress >= 1);
            UpdatePose(Bounds.Size);
        }
    }

    /// <summary>Plays the way from where the tape is to <paramref name="target"/>, replacing a motion under way.</summary>
    private async Task MoveAsync(double target)
    {
        StopMotion();
        var from = Progress;
        var duration = MotionDuration * Math.Abs(target - from);
        if (duration > TimeSpan.Zero)
        {
            var motion = _motion = new CancellationTokenSource();
            await new Animation
            {
                Duration = duration,
                FillMode = FillMode.Forward,
                Children =
                {
                    new KeyFrame { Cue = new Cue(0), Setters = { new Setter(ProgressProperty, from) } },
                    new KeyFrame { Cue = new Cue(1), Setters = { new Setter(ProgressProperty, target) } },
                },
            }.RunAsync(this, motion.Token);
            if (motion.IsCancellationRequested)
            {
                return;
            }
        }

        Progress = target;
        if (target <= 0)
        {
            RaiseEvent(new RoutedEventArgs(ReturnedEvent));
        }
    }

    /// <summary>Ends a running motion, leaving the tape where it is.</summary>
    private void StopMotion()
    {
        var progress = Progress;
        _motion?.Cancel();
        _motion = null;
        Progress = progress;
    }

    private static void SetSize(Control? part, Size size)
    {
        if (part is not null)
        {
            part.Width = size.Width;
            part.Height = size.Height;
        }
    }

    private void UpdatePose(Size size)
    {
        if (_tapeSize.Width <= 0)
        {
            return;
        }

        if (Slot is { } slot && slot.TransformToVisual(this) is { } toThis)
        {
            _slotBounds = new Rect(slot.Bounds.Size).TransformToAABB(toThis);
        }

        if (_slotBounds.Height <= 0)
        {
            return;
        }

        var center = new Rect(size).Center;
        var pose = TapePullPose.At(Progress, _slotBounds.Translate(new Vector(-center.X, -center.Y)), _tapeSize);
        _tapePose.Matrix = pose.Spine;
        _endPose.Matrix = pose.End;
        if (_end is not null)
        {
            _end.Opacity = pose.ShowsEnd ? 1 : 0;
        }

        if (_scrim is not null)
        {
            _scrim.Opacity = pose.Dim;
        }
    }
}
