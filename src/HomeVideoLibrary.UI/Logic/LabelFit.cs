namespace HomeVideoLibrary.UI.Logic;

/// <summary>The size and line count a label is set at; text that still overflows is trimmed with an ellipsis.</summary>
public readonly record struct LabelFit(double FontSize, int MaxLines);

/// <summary>Text laid out at a font size and wrapped at the slot width: its line count, widest line and total height.</summary>
public readonly record struct TextMeasure(int Lines, double Width, double Height);

public static class LabelFitting
{
    /// <summary>The most lines a label wraps to.</summary>
    public const int MaxLines = 3;

    /// <summary>
    /// Fits a label into a slot, preferring in order: one line at the largest size from <paramref name="maxSize"/> down to
    /// <paramref name="minLineSize"/>; up to <see cref="MaxLines"/> lines at the largest size down to
    /// <paramref name="minWrappedSize"/>; that smallest size on as many of those lines as the slot height holds, trimmed.
    /// The second step keeps one line when that is still the largest, in a slot too short for two.
    /// Sizes go down in <paramref name="step"/> decrements and include both floors. <paramref name="measure"/> lays the text
    /// out at a size, wrapped at <paramref name="slotWidth"/>.
    /// </summary>
    public static LabelFit Fit(double slotWidth, double slotHeight, double maxSize, double minLineSize, double minWrappedSize, double step,
        Func<double, TextMeasure> measure)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(step);
        minLineSize = Math.Min(minLineSize, maxSize);
        minWrappedSize = Math.Min(minWrappedSize, minLineSize);
        var measures = new Dictionary<double, TextMeasure>();
        foreach (var size in Sizes(minLineSize))
        {
            if (Fits(size, 1))
            {
                return new LabelFit(size, 1);
            }
        }

        foreach (var size in Sizes(minWrappedSize))
        {
            if (Fits(size, MaxLines))
            {
                return new LabelFit(size, Measure(size).Lines);
            }
        }

        var floor = Measure(minWrappedSize);
        var lineHeight = floor.Height / Math.Max(1, floor.Lines);
        // The tolerance keeps rounding from dropping a line that exactly fits.
        return new LabelFit(minWrappedSize, Math.Clamp((int)(slotHeight / lineHeight + 0.001), 1, MaxLines));

        IEnumerable<double> Sizes(double min)
        {
            for (var size = maxSize; size - min > step / 1000; size -= step)
            {
                yield return size;
            }

            yield return min;
        }

        TextMeasure Measure(double size) => measures.TryGetValue(size, out var known) ? known : measures[size] = measure(size);

        bool Fits(double size, int lines) => Measure(size) is var m && m.Lines <= lines && m.Width <= slotWidth && m.Height <= slotHeight;
    }
}
