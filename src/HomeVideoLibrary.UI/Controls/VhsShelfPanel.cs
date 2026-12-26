using System.Collections.Specialized;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;

namespace HomeVideoLibrary.UI.Controls;

/// <summary>
/// Stands a list's items side by side on shelves: equal cells that fill a row left to right and wrap to the next shelf.
/// Because every cell has the same size, positions come from the index alone, and only the shelves near the viewport have
/// containers. A shelf's worth of tapes is too much work for one frame, so the shelves next to the viewport are filled ahead
/// of scrolling, a few tapes at a time while the UI thread is idle. The shelves themselves are the panel's <c>Background</c>, a brush repeating every <see cref="ItemHeight"/>,
/// so empty shelves continue below the last tape.
/// </summary>
public class VhsShelfPanel : VirtualizingPanel
{
    public static readonly StyledProperty<double> ItemWidthProperty =
        AvaloniaProperty.Register<VhsShelfPanel, double>(nameof(ItemWidth), 70, validate: IsPositive);

    /// <summary>One whole shelf: the space above the tapes, the tapes and the board.</summary>
    public static readonly StyledProperty<double> ItemHeightProperty =
        AvaloniaProperty.Register<VhsShelfPanel, double>(nameof(ItemHeight), 588, validate: IsPositive);

    /// <summary>Set by the panel on the container that begins a shelf, so its item can repeat the date.</summary>
    public static readonly AttachedProperty<bool> StartsShelfProperty =
        AvaloniaProperty.RegisterAttached<VhsShelfPanel, Control, bool>("StartsShelf");

    private static readonly AttachedProperty<object?> RecycleKeyProperty =
        AvaloniaProperty.RegisterAttached<VhsShelfPanel, Control, object?>("RecycleKey");

    private static readonly AttachedProperty<int> IndexProperty =
        AvaloniaProperty.RegisterAttached<VhsShelfPanel, Control, int>("Index", -1);

    /// <summary>How long one layout pass may spend filling shelves that are not in view yet, well within a 60 Hz frame.</summary>
    private static readonly TimeSpan AheadBudget = TimeSpan.FromMilliseconds(4);

    private readonly SortedDictionary<int, Control> _realized = [];
    private readonly Dictionary<object, Stack<Control>> _recycled = [];
    /// <summary>The containers outside the filled shelves as of the last measure, to be reused first.</summary>
    private readonly Queue<int> _leftBehind = [];
    private Rect _viewport;
    private int _columns = 1;
    private double _gutter;
    private bool _scrollsUp;
    private bool _aheadScheduled;
    /// <summary>The item being scrolled to; it keeps its container until the viewport reaches it.</summary>
    private int _scrollTarget = -1;

    static VhsShelfPanel() => AffectsMeasure<VhsShelfPanel>(ItemWidthProperty, ItemHeightProperty);

    public VhsShelfPanel() => EffectiveViewportChanged += OnEffectiveViewportChanged;

    public double ItemWidth
    {
        get => GetValue(ItemWidthProperty);
        set => SetValue(ItemWidthProperty, value);
    }

    public double ItemHeight
    {
        get => GetValue(ItemHeightProperty);
        set => SetValue(ItemHeightProperty, value);
    }

    public static bool GetStartsShelf(Control container) => container.GetValue(StartsShelfProperty);
    public static void SetStartsShelf(Control container, bool value) => container.SetValue(StartsShelfProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : Items.Count * ItemWidth;
        _columns = Math.Max(1, (int)(width / ItemWidth));
        _gutter = Math.Max(0, Math.Floor((width - _columns * ItemWidth) / 2));

        var visible = VisibleShelves();
        var filled = FilledShelves(visible.First);
        var (first, end) = ItemsOn(filled.First, filled.End);
        // Containers left behind are cleared only as they are reused: clearing a whole shelf at once would drop frames.
        _leftBehind.Clear();
        foreach (var (index, container) in _realized)
        {
            MeasureCell(index, container);
            // The focused container stays, so keyboard focus survives scrolling it out of view.
            if ((index < first || index >= end) && index != _scrollTarget && !container.IsKeyboardFocusWithin)
            {
                _leftBehind.Enqueue(index);
            }
        }

        var (firstVisible, endVisible) = ItemsOn(visible.First, visible.End);
        for (var index = firstVisible; index < endVisible; index++)
        {
            MeasureCell(index, Realize(index));
        }

        if (FillAhead(first, firstVisible, endVisible, end))
        {
            while (_leftBehind.TryDequeue(out var index))
            {
                Recycle(index, _realized[index]);
            }
        }
        else
        {
            ScheduleFillAhead();
        }

        var shelves = (Items.Count + _columns - 1) / _columns;
        return new Size(Math.Min(width, _columns * ItemWidth), shelves * ItemHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, container) in _realized)
        {
            container.Arrange(CellOf(index));
        }

        return finalSize;
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        _scrollTarget = -1;
        _leftBehind.Clear();
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                Shift(e.NewStartingIndex, e.NewItems!.Count);
                break;
            case NotifyCollectionChangedAction.Remove:
                RecycleRange(e.OldStartingIndex, e.OldItems!.Count);
                Shift(e.OldStartingIndex + e.OldItems.Count, -e.OldItems.Count);
                break;
            case NotifyCollectionChangedAction.Replace:
                RecycleRange(e.OldStartingIndex, e.OldItems!.Count);
                break;
            case NotifyCollectionChangedAction.Move:
                RecycleRange(e.OldStartingIndex, e.OldItems!.Count);
                Shift(e.OldStartingIndex + e.OldItems.Count, -e.OldItems.Count);
                Shift(e.NewStartingIndex, e.NewItems!.Count);
                break;
            default:
                RecycleRange(0, int.MaxValue);
                break;
        }

        InvalidateMeasure();
    }

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= Items.Count || !IsEffectivelyVisible)
        {
            return null;
        }

        _scrollTarget = index;
        var container = Realize(index);
        container.Measure(new Size(ItemWidth, ItemHeight));
        container.Arrange(CellOf(index));
        container.BringIntoView();
        UpdateLayout();
        _scrollTarget = -1;
        return ContainerFromIndex(index);
    }

    protected override Control? ContainerFromIndex(int index) => _realized.GetValueOrDefault(index);

    protected override int IndexFromContainer(Control container) => container.GetValue(IndexProperty);

    protected override IEnumerable<Control>? GetRealizedContainers() => _realized.Values;

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        var count = Items.Count;
        var current = from is Control control ? IndexFromContainer(control) : -1;
        if (count == 0 || (current < 0 && direction is not (NavigationDirection.First or NavigationDirection.Last)))
        {
            return null;
        }

        var next = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => count - 1,
            NavigationDirection.Next or NavigationDirection.Right => current + 1,
            NavigationDirection.Previous or NavigationDirection.Left => current - 1,
            NavigationDirection.Up or NavigationDirection.PageUp => current - _columns,
            // Down from above a partly filled last shelf lands on its last tape.
            NavigationDirection.Down or NavigationDirection.PageDown =>
                current / _columns < (count - 1) / _columns ? Math.Min(current + _columns, count - 1) : count,
            _ => current,
        };
        if (next < 0 || next >= count)
        {
            if (!wrap)
            {
                return from;
            }

            next = next < 0 ? count - 1 : 0;
        }

        return ScrollIntoView(next);
    }

    private static bool IsPositive(double value) => double.IsFinite(value) && value > 0;

    private Rect CellOf(int index) =>
        new(_gutter + index % _columns * ItemWidth, index / _columns * ItemHeight, ItemWidth, ItemHeight);

    /// <summary>The shelves the viewport shows any of, as a half-open range.</summary>
    private (int First, int End) VisibleShelves() => _viewport.Height <= 0 ? (0, 0)
        : (Math.Max(0, (int)(_viewport.Top / ItemHeight)), Math.Max(0, (int)Math.Ceiling(_viewport.Bottom / ItemHeight)));

    /// <summary>The shelves that have containers: one beyond each side of the viewport. Their number stays the same at the
    /// ends of the list, so once they are filled scrolling only reuses containers, which is far cheaper than making them.</summary>
    private (int First, int End) FilledShelves(int firstVisible)
    {
        // A viewport can show part of one shelf more than fit in it.
        var count = (int)Math.Ceiling(_viewport.Height / ItemHeight) + 3;
        var shelves = (Items.Count + _columns - 1) / _columns;
        var first = Math.Max(0, Math.Min(firstVisible - 1, shelves - count));
        return (first, first + count);
    }

    /// <summary>The items on a half-open range of shelves, which may reach past either end of the list.</summary>
    private (int First, int End) ItemsOn(int firstShelf, int endShelf) =>
        (Math.Clamp(firstShelf * _columns, 0, Items.Count), Math.Clamp(endShelf * _columns, 0, Items.Count));

    private void MeasureCell(int index, Control container)
    {
        SetStartsShelf(container, index % _columns == 0);
        container.Measure(new Size(ItemWidth, ItemHeight));
    }

    /// <summary>Fills the shelves beside the visible ones, nearest first in the scrolling direction, until
    /// <see cref="AheadBudget"/> is spent. Returns whether they are all filled.</summary>
    private bool FillAhead(int first, int firstVisible, int endVisible, int end)
    {
        var above = Enumerable.Range(first, firstVisible - first).Reverse();
        var below = Enumerable.Range(endVisible, end - endVisible);
        var started = Stopwatch.GetTimestamp();
        foreach (var index in _scrollsUp ? above.Concat(below) : below.Concat(above))
        {
            if (_realized.ContainsKey(index))
            {
                continue;
            }

            if (Stopwatch.GetElapsedTime(started) >= AheadBudget)
            {
                return false;
            }

            MeasureCell(index, Realize(index));
        }

        return true;
    }

    /// <summary>Continues filling in another pass, once pending input and rendering are done.</summary>
    private void ScheduleFillAhead()
    {
        if (_aheadScheduled)
        {
            return;
        }

        _aheadScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _aheadScheduled = false;
            InvalidateMeasure();
        }, DispatcherPriority.Background);
    }

    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        var before = VisibleShelves();
        _scrollsUp = e.EffectiveViewport.Top < _viewport.Top;
        _viewport = e.EffectiveViewport;
        if (VisibleShelves() != before)
        {
            InvalidateMeasure();
        }
    }

    private Control Realize(int index)
    {
        if (_realized.TryGetValue(index, out var existing))
        {
            return existing;
        }

        if (_leftBehind.TryDequeue(out var left))
        {
            Recycle(left, _realized[left]);
        }

        var item = Items[index];
        var generator = ItemContainerGenerator!;
        Control container;
        if (!generator.NeedsContainer(item, index, out var recycleKey))
        {
            container = (Control)item!;
            generator.PrepareItemContainer(container, item, index);
            AddInternalChild(container);
        }
        else if (recycleKey is not null && _recycled.TryGetValue(recycleKey, out var pool) && pool.TryPop(out var recycled))
        {
            container = recycled;
            container.SetCurrentValue(IsVisibleProperty, true);
            generator.PrepareItemContainer(container, item, index);
        }
        else
        {
            container = generator.CreateContainer(item, index, recycleKey);
            container.SetValue(RecycleKeyProperty, recycleKey);
            generator.PrepareItemContainer(container, item, index);
            AddInternalChild(container);
        }

        container.SetValue(IndexProperty, index);
        generator.ItemContainerPrepared(container, item, index);
        return _realized[index] = container;
    }

    private void Recycle(int index, Control container)
    {
        _realized.Remove(index);
        container.ClearValue(IndexProperty);
        if (container.GetValue(RecycleKeyProperty) is not { } key)
        {
            RemoveInternalChild(container);
            return;
        }

        ItemContainerGenerator!.ClearItemContainer(container);
        container.SetCurrentValue(IsVisibleProperty, false);
        if (!_recycled.TryGetValue(key, out var pool))
        {
            _recycled[key] = pool = [];
        }

        pool.Push(container);
    }

    private void RecycleRange(int start, int count)
    {
        foreach (var (index, container) in _realized.ToArray())
        {
            if (index >= start && index - start < count)
            {
                Recycle(index, container);
            }
        }
    }

    /// <summary>Renumbers the containers from <paramref name="start"/> on after items were added or removed before them.</summary>
    private void Shift(int start, int offset)
    {
        var moved = _realized.Where(entry => entry.Key >= start).ToArray();
        foreach (var (index, _) in moved)
        {
            _realized.Remove(index);
        }

        foreach (var (index, container) in moved)
        {
            _realized[index + offset] = container;
            container.SetValue(IndexProperty, index + offset);
            ItemContainerGenerator!.ItemContainerIndexChanged(container, index, index + offset);
        }
    }
}
