using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using HomeVideoLibrary.Desktop.ViewModels.Editing;
using HomeVideoLibrary.Desktop.ViewModels.VideoPage;
using HomeVideoLibrary.UI.Audio;

namespace HomeVideoLibrary.Desktop.Views.Editing;

/// <summary>The merge page. Code here is limited to keyboard shortcuts, focus, and passing list clicks to the view
/// model as the selection.</summary>
public sealed partial class MergePageView : UserControl
{
    private readonly ShortcutRouter _tunnelShortcuts;
    private readonly ShortcutRouter _bubbleShortcuts;
    private IDisposable? _windowTunnelShortcuts;
    private IDisposable? _windowBubbleShortcuts;

    public MergePageView()
    {
        InitializeComponent();
        var commandModifiers = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        // Alt+arrows tunnel because the ListBox would otherwise swallow them as plain arrows.
        _tunnelShortcuts = new ShortcutRouter(commandModifiers)
            .Map(Key.Up, KeyModifiers.Alt, () => Page?.MoveUpCommand, ClickSoundKind.Plastic)
            .Map(Key.Down, KeyModifiers.Alt, () => Page?.MoveDownCommand, ClickSoundKind.Plastic);
        // Playback and back shortcuts bubble so focused CheckBoxes, Buttons, Sliders, and ScrubBar handle their keys first.
        _bubbleShortcuts = new ShortcutRouter(commandModifiers)
            .Map(Key.Space, KeyModifiers.None, () => Page?.PreviewPlayer?.PlayPauseCommand, ClickSoundKind.Plastic)
            .Map(Key.K, KeyModifiers.None, () => Page?.PreviewPlayer?.PlayPauseCommand, ClickSoundKind.Plastic)
            .Map(Key.J, KeyModifiers.None, () => Page?.PreviewPlayer?.SkipCommand, parameter: -PlayerViewModel.LongStep, repeats: true)
            .Map(Key.L, KeyModifiers.None, () => Page?.PreviewPlayer?.SkipCommand, parameter: PlayerViewModel.LongStep, repeats: true)
            .Map(Key.Left, KeyModifiers.None, () => Page?.PreviewPlayer?.SkipCommand, parameter: -PlayerViewModel.ShortStep, repeats: true)
            .Map(Key.Right, KeyModifiers.None, () => Page?.PreviewPlayer?.SkipCommand, parameter: PlayerViewModel.ShortStep, repeats: true)
            .Map(Key.D0, KeyModifiers.None, () => Page?.PreviewPlayer?.ToggleMuteCommand, ClickSoundKind.Plastic)
            .Map(Key.NumPad0, KeyModifiers.None, () => Page?.PreviewPlayer?.ToggleMuteCommand, ClickSoundKind.Plastic)
            .Map(Key.Escape, KeyModifiers.None, () => Page?.BackCommand, ClickSoundKind.Plastic);
        AddHandler(KeyDownEvent, LeaveTextEntryOnEscape, RoutingStrategies.Bubble);
        SourceList.ContainerPrepared += SourceRowPrepared;
        Loaded += (_, _) => Focus();
    }

    private MergePageViewModel? Page => DataContext as MergePageViewModel;

    /// <summary>Takes the shortcuts to the window while the page is shown, so they work whatever has focus (a moved
    /// row's old container is gone, so focus can be nowhere).</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is { } window)
        {
            _windowTunnelShortcuts = _tunnelShortcuts.Attach(window, RoutingStrategies.Tunnel);
            _windowBubbleShortcuts = _bubbleShortcuts.Attach(window, RoutingStrategies.Bubble);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _windowTunnelShortcuts?.Dispose();
        _windowBubbleShortcuts?.Dispose();
        _windowTunnelShortcuts = null;
        _windowBubbleShortcuts = null;
    }

    /// <summary>The list's selection reaches the view model only from the user's clicks and arrows. A reorder replaces
    /// the moved row's container and the list drops that row's selection; that must not clear the view model's choice,
    /// which the list shows again through <see cref="MergePageViewModel.SelectedIndex"/>.</summary>
    private void SourceSelectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (Page is { } page && args.AddedItems is [MergeSource added, ..]) page.SelectedSource = added;
    }

    // The moved row's new container takes focus back when the old one took focus with it, so arrows keep working on it.
    private void SourceRowPrepared(object? sender, ContainerPreparedEventArgs args)
    {
        if (Page is { } page && args.Index == page.SelectedIndex && FocusIsNowhere()) args.Container.Focus(NavigationMethod.Directional);
    }

    private bool FocusIsNowhere() =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Visual focused || focused.GetVisualRoot() is null;

    // Esc in a text field returns focus to the page, so the next Esc (and every shortcut) works again.
    private void LeaveTextEntryOnEscape(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape || args.Handled || !ShortcutRouter.IsTextEntry(args.Source)) return;
        args.Handled = true;
        Focus();
    }
}
