using System.ComponentModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HomeVideoLibrary.Desktop.ViewModels;
using HomeVideoLibrary.UI.Audio;
using HomeVideoLibrary.UI.Controls;

namespace HomeVideoLibrary.Desktop.Views;

/// <summary>The main window. Code here is limited to what views own: keyboard routing, focus, the sticky month's
/// viewport measurement, and tape drag-and-drop onto albums.</summary>
public sealed partial class MainWindow : Window
{
    private const double DragThreshold = 8;
    private static readonly DataFormat<string> VideoIdsFormat = DataFormat.CreateStringApplicationFormat("HomeVideoLibrary.VideoIds");
    private TapeViewModel? _pressedTape;
    private TapeViewModel? _topTape;
    private Point _pressPoint;
    private bool _dragging;
    private ListBoxItem? _dropTarget;

    public MainWindow()
    {
        InitializeComponent();
        Opened += (_, _) => AppErrors.Run(() => ViewModel.RestoreLibraryAsync(), "Restore library");
        Opened += (_, _) => AppErrors.Run(async () =>
        {
            var reduced = await ReducedMotion.IsRequestedAsync();
            Classes.Set("reduced-motion", reduced);
            // Dialogs have their own visual roots. Publish the preference to every window's theme.
            if (Application.Current is { } app) app.Resources["Vcr.ReducedMotion"] = reduced;
        }, "Reduced motion");
        Activated += (_, _) => AppErrors.Run(() => ViewModel.WindowActivatedAsync(), "Refresh on activation");
        Closing += WindowClosing;
        DataContextChanged += (_, _) => Subscribe(DataContext as MainWindowViewModel);

        var router = new ShortcutRouter(ShortcutRouter.CommandModifierOf(this));
        SearchHint.Text = router.CommandModifier == KeyModifiers.Meta ? "⌘F" : "Ctrl+F";
        MapShortcuts(router);
        router.Attach(this);

        TapeList.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => UpdateTopVisible());
        // The tape in hand selects, drags and shows the menu like those in the list.
        foreach (var tapes in new Control[] { TapeList, PullOut })
        {
            tapes.AddHandler(PointerPressedEvent, TapePressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            tapes.AddHandler(PointerMovedEvent, TapePointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            tapes.AddHandler(PointerReleasedEvent, TapeReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            tapes.AddHandler(PointerCaptureLostEvent, (_, _) => { if (!_dragging) _pressedTape = null; }, RoutingStrategies.Bubble, handledEventsToo: true);
        }
        PullOut.ContextMenu = TapeList.ContextMenu;
        // Beside the tape in hand there is nothing for the menu to act on.
        PullOut.AddHandler(ContextRequestedEvent,
            (_, args) => args.Handled |= (args.Source as Visual)?.FindAncestorOfType<TapeView>(includeSelf: true) is null, RoutingStrategies.Tunnel);
        TapeList.AddHandler(GotFocusEvent, TapeGotFocus, handledEventsToo: true);
        PullOut.Returned += (_, _) => ViewModel.Shelf.FinishPutBack();
        AlbumList.AddHandler(DragDrop.DragOverEvent, AlbumDragOver);
        AlbumList.AddHandler(DragDrop.DragLeaveEvent, (_, _) => SetDropTarget(null));
        AlbumList.AddHandler(DragDrop.DropEvent, AlbumDrop);
    }

    private void RenameLibrary(object? sender, RoutedEventArgs args)
    {
        if (ViewModel.HasLibrary)
            AppErrors.Run(() => new LibraryNameWindow(ViewModel.LibraryName, ViewModel.RenameLibraryAsync).ShowDialog(this), "Name your library");
    }

    public Task ShowAboutAsync() => AboutDialog.ShowAsync(this);

    private MainWindowViewModel ViewModel => (MainWindowViewModel)DataContext!;

    private MainWindowViewModel? _subscribed;

    private void Subscribe(MainWindowViewModel? viewModel)
    {
        if (_subscribed is { } old)
        {
            old.SearchFocusRequested -= FocusSearch;
            old.Shelf.FocusRequested -= FocusTape;
            old.Shelf.PropertyChanged -= ShelfPropertyChanged;
            old.Settings.PropertyChanged -= SettingsPropertyChanged;
        }
        _subscribed = viewModel;
        if (viewModel is null) return;
        viewModel.SearchFocusRequested += FocusSearch;
        viewModel.Shelf.FocusRequested += FocusTape;
        viewModel.Shelf.PropertyChanged += ShelfPropertyChanged;
        viewModel.Settings.PropertyChanged += SettingsPropertyChanged;
    }

    /// <summary>Switching between stack and shelf keeps the tape at the top of the viewport in view.</summary>
    private void SettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(SettingsViewModel.IsUprightShelf) || _topTape is not { } top) return;
        // The list swaps its panel in the layout pass this change causes.
        Dispatcher.UIThread.Post(() =>
        {
            if (ViewModel.Shelf.Tapes.IndexOf(top) is >= 0 and var index) TapeList.ScrollIntoView(index);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Moves the tape the shelf has in hand: only the view knows where its slot is.</summary>
    private void ShelfPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not (nameof(ShelfViewModel.IsTapeOut) or nameof(ShelfViewModel.PulledTape))) return;
        if (ViewModel.Shelf.PulledTape is not { } tape) { PullOut.Reset(); return; }
        if (PullOut.IsOut == ViewModel.Shelf.IsTapeOut) return;
        // The new tape needs its layout before it can take focus and start from its slot.
        PullOut.UpdateLayout();
        // A resize while the tape was out may have moved its slot out of view; it returns to a slot that exists.
        if (!ViewModel.Shelf.IsTapeOut && TapeList.ContainerFromItem(tape) is null) TapeList.ScrollIntoView(tape);
        var container = TapeList.ContainerFromItem(tape);
        PullOut.Slot = container?.FindDescendantOfType<LayoutTransformControl>();
        // Focus follows the tape, so Tab, Enter and Space act on what is in hand. It moves first: without motion the tape is
        // back, and gone from here, as soon as IsOut clears.
        if (ViewModel.Shelf.IsTapeOut) PullOut.FindDescendantOfType<TapeView>()?.Focus(FocusMethodLike(container));
        else if (PullOut.IsKeyboardFocusWithin) container?.Focus(FocusMethodLike(FocusManager?.GetFocusedElement() as Control));
        PullOut.IsOut = ViewModel.Shelf.IsTapeOut;
    }

    /// <summary>Moving focus shows the focus ring, and may scroll, only when <paramref name="previous"/> showed the ring.</summary>
    private static NavigationMethod FocusMethodLike(Control? previous) =>
        previous?.Classes.Contains(":focus-visible") == true ? NavigationMethod.Directional : NavigationMethod.Pointer;

    private void MapShortcuts(ShortcutRouter router)
    {
        Func<System.Windows.Input.ICommand?> OnShelf(Func<System.Windows.Input.ICommand?> command) => () => ViewModel.IsShelfShown ? command() : null;
        router
            .MapCommand(Key.F, () => ViewModel.FocusSearchCommand)
            .MapCommand(Key.I, () => ViewModel.Import.ImportCommand, ClickSoundKind.Plastic)
            .MapCommand(Key.OemComma, () => ViewModel.OpenSettingsCommand, ClickSoundKind.Plastic)
            .Map(Key.Enter, KeyModifiers.None, OnShelf(() => FocusedTape() is { } tape ? EnterCommand(tape) : null))
            .Map(Key.F2, KeyModifiers.None, OnShelf(() => FocusedAlbum()?.RenameCommand))
            .Map(Key.Space, KeyModifiers.None, OnShelf(() => FocusedTape()?.ToggleSelectionCommand))
            .Map(Key.Space, KeyModifiers.Shift, OnShelf(() => FocusedTape()?.SelectRangeCommand))
            .Map(Key.Escape, KeyModifiers.None, OnShelf(() => ViewModel.Shelf.ClearCommand))
            .Map(Key.Escape, KeyModifiers.None, () => ViewModel.ShowsShellBackKey ? ViewModel.BackCommand : null)
            .Map(Key.Delete, KeyModifiers.None, OnShelf(() => ViewModel.DeleteSelectedCommand))
            .Map(Key.Back, KeyModifiers.None, OnShelf(() => ViewModel.DeleteSelectedCommand))
            // Finder's ⌘⌫ and Ctrl+Delete elsewhere always mean the Trash, also in an album. Not command chords: in a text
            // box they edit text.
            .Map(Key.Back, router.CommandModifier, OnShelf(() => ViewModel.Shelf.MoveToTrashCommand))
            .Map(Key.Delete, router.CommandModifier, OnShelf(() => ViewModel.Shelf.MoveToTrashCommand));
        router
            .MapCommand(Key.A, OnShelf(() => ViewModel.Shelf.SelectAllCommand))
            .MapCommand(Key.N, OnShelf(() => ViewModel.Albums.CreateFromSelectionCommand), ClickSoundKind.Plastic)
            .MapCommand(Key.M, OnShelf(() => ViewModel.MergeSelectedCommand), ClickSoundKind.Plastic, extra: KeyModifiers.Shift);
    }

    /// <summary>The album whose row has keyboard focus.</summary>
    private AlbumRowViewModel? FocusedAlbum() =>
        (FocusManager?.GetFocusedElement() as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as AlbumRowViewModel;

    /// <summary>The tape in hand, or the one whose list item has keyboard focus.</summary>
    private TapeViewModel? FocusedTape() => PullOut.IsKeyboardFocusWithin ? ViewModel.Shelf.PulledTape
        : (FocusManager?.GetFocusedElement() as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as TapeViewModel;

    /// <summary>Enter takes a tape off the upright shelf first, and otherwise opens it.</summary>
    private System.Windows.Input.ICommand EnterCommand(TapeViewModel tape) =>
        ViewModel.Settings.IsUprightShelf && !(ViewModel.Shelf.IsTapeOut && ViewModel.Shelf.PulledTape == tape) ? tape.PullCommand
        : tape.HasMatchedChapter ? tape.OpenAtMatchCommand : tape.OpenCommand;

    /// <summary>Focuses a tape the shelf asks for (the next one after a trash), unless the user is typing or has left the shelf.</summary>
    private void FocusTape(TapeViewModel tape)
    {
        if (!ViewModel.IsShelfShown || ShortcutRouter.IsTextEntry(FocusManager?.GetFocusedElement())) return;
        var index = ViewModel.Shelf.Tapes.IndexOf(tape);
        if (index < 0) return;
        TapeList.ScrollIntoView(index);
        TapeList.ContainerFromIndex(index)?.Focus(NavigationMethod.Directional);
    }

    private void FocusSearch()
    {
        SearchBox.Focus(NavigationMethod.Tab);
        SearchBox.SelectAll();
    }

    /// <summary>Every close goes through the view model's awaited close flow (import, unsaved changes, running edits);
    /// once it agrees, this handler steps aside and the window closes for real.</summary>
    private void WindowClosing(object? sender, WindowClosingEventArgs args)
    {
        args.Cancel = true;
        AppErrors.Run(async () =>
        {
            if (!await ViewModel.RequestCloseAsync()) return;
            Closing -= WindowClosing;
            Close();
        }, "Close window");
    }

    /// <summary>OPEN on a finished job runs its command and closes the activity flyout, so the opened page (or the
    /// status line saying why it could not open) is in view.</summary>
    private void CloseActivity(object? sender, RoutedEventArgs args) => ActivityButton.Flyout?.Hide();

    /// <summary>Tells the shelf which tape is at the top of the viewport (for the sticky month pill).</summary>
    private void UpdateTopVisible()
    {
        TapeViewModel? top = null;
        var topIndex = int.MaxValue;
        foreach (var container in TapeList.GetRealizedContainers())
        {
            if (container.TranslatePoint(new Point(0, container.Bounds.Height), TapeList) is not { Y: > 0 }) continue;
            var index = TapeList.IndexFromContainer(container);
            if (index >= 0 && index < topIndex) { topIndex = index; top = container.DataContext as TapeViewModel; }
        }
        _topTape = top;
        ViewModel.Shelf.SetTopVisible(top);
    }

    /// <summary>Any focus but the pointer's scrolls to the tape it focuses. A press must not: the tape would move from under the
    /// pointer before the release, so the click would miss.</summary>
    private void TapeGotFocus(object? sender, GotFocusEventArgs args)
    {
        // Arrow keys in a list focus with no particular method, so only the pointer is excluded.
        if (args.NavigationMethod == NavigationMethod.Pointer || args.Source is not Control tape) return;
        // A stacked tape must also clear the selection bar, which would hide most of it; an upright one is far taller.
        var covered = SelectionBar.IsVisible && ViewModel.Settings.IsStackedShelf ? SelectionBar.Bounds.Height + SelectionBar.Margin.Bottom : 0;
        tape.BringIntoView(new Rect(tape.Bounds.Size).Inflate(new Thickness(0, 0, 0, covered)));
    }

    private static TapeViewModel? TapeAt(object? source)
    {
        var control = source as Control;
        if (control is CheckBox || control?.FindAncestorOfType<CheckBox>() is not null) return null;
        return control?.FindAncestorOfType<VhsSpine>(includeSelf: true)?.DataContext as TapeViewModel;
    }

    // Selection gestures: Shift extends from the anchor, the command key toggles, and a right-click on an unselected
    // tape selects only it so the context menu acts on what was clicked. A plain click opens (the spine's command).
    private void TapePressed(object? sender, PointerPressedEventArgs args)
    {
        _pressedTape = null;
        if (TapeAt(args.Source) is not { } tape) return;
        var point = args.GetCurrentPoint(TapeList);
        if (point.Properties.IsRightButtonPressed)
        {
            if (!tape.IsSelected) { ViewModel.Shelf.ClearSelection(); tape.IsSelected = true; }
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) return;
        _pressedTape = tape;
        _pressPoint = args.GetPosition(TapeList);
    }

    private void TapePointerMoved(object? sender, PointerEventArgs args)
    {
        if (_dragging || _pressedTape is not { } tape || !args.GetCurrentPoint(TapeList).Properties.IsLeftButtonPressed) return;
        var delta = args.GetPosition(TapeList) - _pressPoint;
        if (Math.Abs(delta.X) + Math.Abs(delta.Y) < DragThreshold) return;
        // The drag must start inside this pointer event; the returned task ends when the drop does.
        _ = DragTapesAsync(args, tape);
    }

    private async Task DragTapesAsync(PointerEventArgs args, TapeViewModel tape)
    {
        _dragging = true;
        ViewModel.IsDraggingTapes = true;
        try
        {
            var payload = JsonSerializer.Serialize(new VideoDragPayload(ViewModel.Settings.LibraryRoot, [.. ViewModel.Shelf.DragVideoIds(tape)]));
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(VideoIdsFormat, payload));
            await DragDrop.DoDragDropAsync(args, data, DragDropEffects.Copy);
        }
        catch (Exception exception) { AppErrors.Report(exception, "Drag tapes"); }
        finally
        {
            _dragging = false; _pressedTape = null;
            ViewModel.IsDraggingTapes = false;
            SetDropTarget(null);
        }
    }

    private void TapeReleased(object? sender, PointerReleasedEventArgs args)
    {
        var pressed = _pressedTape;
        _pressedTape = null;
        if (_dragging || pressed is null || args.InitialPressMouseButton != MouseButton.Left || TapeAt(args.Source) != pressed) return;
        var command = ShortcutRouter.CommandModifierOf(this);
        if (args.KeyModifiers.HasFlag(KeyModifiers.Shift)) pressed.SelectRangeCommand.Execute(null);
        else if (args.KeyModifiers.HasFlag(command) || args.KeyModifiers.HasFlag(KeyModifiers.Control)) pressed.ToggleSelectionCommand.Execute(null);
        else return;
        args.Handled = true;
    }

    private void AlbumDragOver(object? sender, DragEventArgs args)
    {
        var target = AlbumItemAt(args.Source);
        var accepted = target is not null && args.DataTransfer.Contains(VideoIdsFormat);
        args.DragEffects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        SetDropTarget(accepted ? target : null);
        args.Handled = true;
    }

    private void AlbumDrop(object? sender, DragEventArgs args)
    {
        SetDropTarget(null);
        args.Handled = true;
        if (AlbumItemAt(args.Source)?.DataContext is not AlbumRowViewModel album || args.DataTransfer.TryGetValue(VideoIdsFormat) is not { } value) return;
        VideoDragPayload? payload;
        try { payload = JsonSerializer.Deserialize<VideoDragPayload>(value); }
        catch (JsonException) { return; }
        if (payload?.Ids is not { Length: > 0 } ids || payload.LibraryRoot != ViewModel.Settings.LibraryRoot) return;
        args.DragEffects = DragDropEffects.Copy;
        AppErrors.Run(() => ViewModel.Albums.AddToAlbumAsync(album.Id, ids), "Add to album");
    }

    private static ListBoxItem? AlbumItemAt(object? source)
    {
        var item = (source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        return item?.DataContext is AlbumRowViewModel ? item : null;
    }

    private void SetDropTarget(ListBoxItem? item)
    {
        if (ReferenceEquals(item, _dropTarget)) return;
        _dropTarget?.Classes.Remove("dropTarget");
        _dropTarget = item;
        _dropTarget?.Classes.Add("dropTarget");
    }

    private sealed record VideoDragPayload(string LibraryRoot, Guid[] Ids);
}
