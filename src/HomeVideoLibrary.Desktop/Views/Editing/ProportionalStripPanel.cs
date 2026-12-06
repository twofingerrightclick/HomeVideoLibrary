using Avalonia;
using Avalonia.Controls;

namespace HomeVideoLibrary.Desktop.Views.Editing;

/// <summary>Lays out children in a horizontal strip with widths proportional to <see cref="WeightProperty"/>,
/// keeping a minimum width per child so short clips remain visible and clickable.</summary>
public sealed class ProportionalStripPanel : Panel
{
    public static readonly AttachedProperty<double> WeightProperty =
        AvaloniaProperty.RegisterAttached<ProportionalStripPanel, Control, double>("Weight", 1.0);

    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<ProportionalStripPanel, double>(nameof(Spacing), 4.0, coerce: (_, value) => double.IsFinite(value) && value >= 0 ? value : 0);

    public static readonly StyledProperty<double> MinItemWidthProperty =
        AvaloniaProperty.Register<ProportionalStripPanel, double>(nameof(MinItemWidth), 44.0, coerce: (_, value) => double.IsFinite(value) && value >= 0 ? value : 0);

    static ProportionalStripPanel()
    {
        AffectsParentMeasure<ProportionalStripPanel>(WeightProperty);
        AffectsMeasure<ProportionalStripPanel>(SpacingProperty, MinItemWidthProperty);
    }

    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }
    public double MinItemWidth { get => GetValue(MinItemWidthProperty); set => SetValue(MinItemWidthProperty, value); }

    public static double GetWeight(Control control) => control.GetValue(WeightProperty);
    public static void SetWeight(Control control, double value) => control.SetValue(WeightProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        var visible = Children.Where(child => child.IsVisible).ToList();
        if (visible.Count == 0) return default;

        var totalSpacing = Spacing * Math.Max(0, visible.Count - 1);
        var widths = ComputeWidths(visible, double.IsFinite(availableSize.Width) ? Math.Max(0, availableSize.Width - totalSpacing) : 0);
        var maxHeight = 0.0;
        for (var i = 0; i < visible.Count; i++)
        {
            var childConstraint = new Size(double.IsFinite(availableSize.Width) ? widths[i] : double.PositiveInfinity, availableSize.Height);
            visible[i].Measure(childConstraint);
            maxHeight = Math.Max(maxHeight, visible[i].DesiredSize.Height);
        }

        var desiredWidth = double.IsFinite(availableSize.Width)
            ? availableSize.Width
            : visible.Sum(child => child.DesiredSize.Width) + totalSpacing;
        return new Size(desiredWidth, maxHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var visible = Children.Where(child => child.IsVisible).ToList();
        if (visible.Count == 0) return finalSize;

        var totalSpacing = Spacing * Math.Max(0, visible.Count - 1);
        var widths = ComputeWidths(visible, Math.Max(0, finalSize.Width - totalSpacing));
        var x = 0.0;
        for (var i = 0; i < visible.Count; i++)
        {
            visible[i].Arrange(new Rect(x, 0, widths[i], finalSize.Height));
            x += widths[i] + Spacing;
        }
        return finalSize;
    }

    private double[] ComputeWidths(IReadOnlyList<Control> visible, double usableWidth)
    {
        var count = visible.Count;
        var widths = new double[count];
        if (usableWidth <= 0) return widths;

        var floor = Math.Min(MinItemWidth, usableWidth / count);
        var remaining = Math.Max(0, usableWidth - floor * count);
        var weights = new double[count];
        var totalWeight = 0.0;
        for (var i = 0; i < count; i++)
        {
            var w = GetWeight(visible[i]);
            weights[i] = double.IsFinite(w) && w > 0 ? w : 1.0;
            totalWeight += weights[i];
        }

        for (var i = 0; i < count; i++)
        {
            widths[i] = floor + (totalWeight > 0 ? remaining * (weights[i] / totalWeight) : remaining / count);
        }
        return widths;
    }
}
