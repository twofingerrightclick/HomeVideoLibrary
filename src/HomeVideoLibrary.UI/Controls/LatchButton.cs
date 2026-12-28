using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace HomeVideoLibrary.UI.Controls;

/// <summary>
/// Latching key for on/off modes (loop, mute, panel visibility) that stays partly depressed and lights
/// its LED while checked. Stock <c>ToggleButton</c> gets the same look. Style classes: <c>red</c> LED
/// for record/armed states (default green), sizes <c>toolbar</c> and <c>icon</c>,
/// and <c>card</c> for a mode key with a caption.
/// </summary>
public class LatchButton : ToggleButton
{
    public static readonly StyledProperty<Geometry?> IconProperty = Vcr.IconProperty.AddOwner<LatchButton>();

    /// <summary>Whether pressing the checked key leaves it checked, for keys that each choose one of several modes: only
    /// choosing another mode releases it.</summary>
    public static readonly StyledProperty<bool> StaysLatchedProperty =
        AvaloniaProperty.Register<LatchButton, bool>(nameof(StaysLatched));

    public Geometry? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public bool StaysLatched
    {
        get => GetValue(StaysLatchedProperty);
        set => SetValue(StaysLatchedProperty, value);
    }

    protected override void Toggle()
    {
        if (!StaysLatched || IsChecked != true)
        {
            base.Toggle();
        }
    }
}
