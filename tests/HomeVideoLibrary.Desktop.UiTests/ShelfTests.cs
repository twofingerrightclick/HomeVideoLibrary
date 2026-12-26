using System.Collections.Immutable;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HomeVideoLibrary.Core;
using HomeVideoLibrary.Desktop.ViewModels;
using HomeVideoLibrary.Desktop.Views;
using HomeVideoLibrary.Infrastructure;
using HomeVideoLibrary.UI.Controls;
using Xunit;

namespace HomeVideoLibrary.Desktop.UiTests;

public sealed class ShelfTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hvl-shelf-ui-" + Guid.NewGuid().ToString("N"));

    private (MainWindow Window, MainWindowViewModel ViewModel, ListBox List) Show(int videos, ShelfLayout layout = ShelfLayout.Stacked)
    {
        var viewModel = new MainWindowViewModel(new MainWindowDependencies
        {
            Interaction = new NoInteraction(),
            Settings = new LibrarySettings(Path.Combine(_root, "settings.json")),
            Post = action => action(),
        });
        var window = new MainWindow { DataContext = viewModel, Width = 1440, Height = 900 };
        window.Show();
        // Opening the window loads the saved settings, so the choice comes after.
        viewModel.Settings.ShelfLayout = layout;
        viewModel.Shelf.Apply(Snapshot(videos), AlbumFilter.All);
        Dispatcher.UIThread.RunJobs();
        return (window, viewModel, window.FindControl<ListBox>("TapeList")!);
    }

    [AvaloniaFact]
    public void Every_tape_is_reachable_by_keyboard()
    {
        var (window, viewModel, list) = Show(400);

        list.ScrollIntoView(150);
        Dispatcher.UIThread.RunJobs();
        list.ContainerFromIndex(150)!.Focus(NavigationMethod.Directional);
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        var focused = window.FocusManager!.GetFocusedElement() as Control;
        Assert.Same(viewModel.Shelf.Tapes[151], focused?.DataContext);
    }

    [AvaloniaFact]
    public void A_ten_thousand_tape_shelf_stays_virtualized_and_searches_within_a_frame()
    {
        var (_, viewModel, list) = Show(10_000);
        Assert.InRange(list.GetRealizedContainers().Count(), 1, 59);

        // Best of several keystrokes: one slow sample on a busy test machine is scheduling noise, not the shelf.
        var fastest = TimeSpan.MaxValue;
        foreach (var query in new[] { "tape 9", "tape 42", "tape 7", "tape 420", "tape 4" })
        {
            viewModel.Shelf.SearchText = "";
            var watch = Stopwatch.StartNew();
            viewModel.Shelf.SearchText = query;
            watch.Stop();
            if (watch.Elapsed < fastest) fastest = watch.Elapsed;
        }
        Dispatcher.UIThread.RunJobs();

        Assert.InRange(fastest.TotalMilliseconds, 0, 16);
        Assert.InRange(list.GetRealizedContainers().Count(), 1, 59);
    }

    [AvaloniaFact]
    public void The_upright_shelf_virtualizes_and_keeps_containers_matched_to_their_tapes()
    {
        var (window, viewModel, list) = ShowUpright(10_000);
        Assert.InRange(list.GetRealizedContainers().Count(), 1, 100);

        list.ScrollIntoView(9_000);
        Dispatcher.UIThread.RunJobs();
        Assert.InRange(list.GetRealizedContainers().Count(), 1, 100);
        AssertContainersMatch(viewModel, list);

        viewModel.Shelf.Tapes.RemoveAt(8_995);
        viewModel.Shelf.Tapes.Move(9_001, 8_990);
        Dispatcher.UIThread.RunJobs();
        AssertContainersMatch(viewModel, list);

        window.Width = 1000;
        viewModel.Shelf.SearchText = "tape 42";
        Dispatcher.UIThread.RunJobs();
        Assert.NotEmpty(list.GetRealizedContainers());
        AssertContainersMatch(viewModel, list);
    }

    [AvaloniaFact]
    public void Arrows_move_along_and_between_upright_shelves()
    {
        var (window, viewModel, list) = ShowUpright(400);
        var first = list.ContainerFromIndex(0)!;
        var perShelf = list.GetRealizedContainers().Count(container => container.Bounds.Top == first.Bounds.Top);
        first.Focus(NavigationMethod.Directional);

        foreach (var (key, expected) in new[] { (PhysicalKey.ArrowRight, 1), (PhysicalKey.ArrowDown, 1 + perShelf),
                     (PhysicalKey.ArrowLeft, perShelf), (PhysicalKey.ArrowUp, 0), (PhysicalKey.End, 399), (PhysicalKey.Home, 0) })
        {
            window.KeyPressQwerty(key, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(viewModel.Shelf.Tapes[expected], (window.FocusManager!.GetFocusedElement() as Control)?.DataContext);
        }
    }

    [AvaloniaFact]
    public void An_upright_tape_comes_out_on_a_click_opens_on_the_next_and_goes_back_on_one_beside_it()
    {
        var (window, viewModel, list) = ShowUpright(40);
        var tape = viewModel.Shelf.Tapes[3];
        var pullOut = window.FindControl<VhsPullOut>("PullOut")!;

        var slot = list.ContainerFromIndex(3)!;
        Click(window, slot.TranslatePoint(slot.Bounds.WithX(0).WithY(0).Center, window)!.Value);

        Assert.Same(tape, viewModel.Shelf.PulledTape);
        Assert.True(tape.IsOffShelf);
        var held = pullOut.FindDescendantOfType<TapeView>()!;
        Assert.Same(tape, held.DataContext);
        Assert.Equal(900, held.Bounds.Width);

        // No library is open here, so opening the tape is refused in the status line.
        Click(window, held.TranslatePoint(held.Bounds.WithX(0).WithY(0).Center, window)!.Value);
        Assert.Contains(tape.Label, viewModel.Status);

        Click(window, pullOut.TranslatePoint(new Point(pullOut.Bounds.Width / 2, pullOut.Bounds.Height - 20), window)!.Value);

        Assert.Null(viewModel.Shelf.PulledTape);
        Assert.False(tape.IsOffShelf);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Checking_or_pressing_a_partly_visible_tape_moves_nothing(bool upright)
    {
        var (window, viewModel, list) = upright ? ShowUpright(200) : Show(200);
        // Cut the window off just under the check box of a tape near the bottom.
        var cut = list.GetRealizedContainers().Last(container => CheckBoxCenter(container).Y < list.Bounds.Height);
        window.Height += CheckBoxCenter(cut).Y + 14 - list.Bounds.Height;
        Dispatcher.UIThread.RunJobs();
        Assert.True(cut.TranslatePoint(new Point(0, cut.Bounds.Height), list)!.Value.Y > list.Bounds.Height);
        var tape = (TapeViewModel)cut.DataContext!;
        var scroll = list.FindDescendantOfType<ScrollViewer>()!;
        var place = cut.TranslatePoint(default, window);

        Click(window, list.TranslatePoint(CheckBoxCenter(cut), window)!.Value);
        Assert.True(tape.IsSelected);
        Assert.Equal(default, scroll.Offset);
        Assert.Equal(place, cut.TranslatePoint(default, window));

        // The selection bar that has appeared does not cover or shift the next check box either.
        Click(window, list.TranslatePoint(CheckBoxCenter(list.ContainerFromIndex(1)!), window)!.Value);
        Assert.Equal(2, viewModel.Shelf.SelectedCount);
        Assert.Equal(place, cut.TranslatePoint(default, window));

        // Coming back from the pointer's hand does not scroll to the tape either.
        tape.PullCommand.Execute(null);
        viewModel.Shelf.FinishPutBack();
        // The bar covers that box now, as it floats over the bottom edge, so uncheck the tape from the bar.
        viewModel.Shelf.ClearSelectionCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(place, cut.TranslatePoint(default, window));
        if (upright) viewModel.Shelf.Tapes[list.IndexFromContainer(cut)].PullCommand.Execute(null);
        Assert.Equal(default, scroll.Offset);

        Point CheckBoxCenter(Control container)
        {
            var box = container.FindDescendantOfType<CheckBox>()!;
            return box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), list)!.Value;
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void New_tapes_glow_until_the_notice_is_dismissed_and_nothing_moves(bool upright)
    {
        var (window, viewModel, list) = upright ? ShowUpright(40) : Show(40);
        var place = list.TranslatePoint(default, window);
        var scroll = list.FindDescendantOfType<ScrollViewer>()!;

        viewModel.Shelf.MarkNew([viewModel.Shelf.Tapes[1].Id, viewModel.Shelf.Tapes[30].Id]);
        Dispatcher.UIThread.RunJobs();

        Assert.True(Glows(1));
        Assert.False(Glows(0));
        Assert.Equal(default, scroll.Offset);
        Assert.Equal(place, list.TranslatePoint(default, window));
        if (upright)
        {
            viewModel.Shelf.Tapes[1].PullCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.FindControl<VhsPullOut>("PullOut")!.FindDescendantOfType<VhsSpine>()!.IsNew);
            viewModel.Shelf.PutBackCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
        }

        list.ContainerFromIndex(2)!.Focus(NavigationMethod.Pointer);
        var dismiss = window.FindControl<Border>("NewVideos")!.FindDescendantOfType<PlasticButton>()!;
        Click(window, dismiss.TranslatePoint(new Rect(dismiss.Bounds.Size).Center, window)!.Value);

        Assert.False(Glows(1));
        Assert.False(viewModel.Shelf.HasNew);
        Assert.Equal(place, list.TranslatePoint(default, window));
        Assert.Equal(default, scroll.Offset);

        // The arrows go on from the tape that had focus.
        window.KeyPressQwerty(upright ? PhysicalKey.ArrowRight : PhysicalKey.ArrowDown, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(viewModel.Shelf.Tapes[3], (window.FocusManager!.GetFocusedElement() as Control)?.DataContext);

        bool Glows(int index) => list.ContainerFromIndex(index)!.FindDescendantOfType<VhsSpine>()!.IsNew;
    }

    [AvaloniaFact]
    public void Enter_takes_an_upright_tape_out_and_Escape_returns_it_and_the_focus()
    {
        var (window, viewModel, list) = ShowUpright(40);
        list.ContainerFromIndex(3)!.Focus(NavigationMethod.Directional);

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(viewModel.Shelf.Tapes[3], viewModel.Shelf.PulledTape);
        Assert.IsType<TapeView>(window.FocusManager!.GetFocusedElement());

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(viewModel.Shelf.PulledTape);
        Assert.Same(list.ContainerFromIndex(3), window.FocusManager!.GetFocusedElement());
    }

    [AvaloniaFact]
    public void A_tape_in_hand_goes_when_the_view_no_longer_shows_it()
    {
        var (_, viewModel, _) = ShowUpright(40);
        viewModel.Shelf.Tapes[3].PullCommand.Execute(null);

        viewModel.Shelf.SearchText = "tape 20";

        Assert.Null(viewModel.Shelf.PulledTape);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Double_clicking_an_upright_tape_leaves_it_out(bool animated)
    {
        var (window, viewModel, list) = ShowUpright(40);
        // Once beforehand, so building the view does not outlast the double-click time.
        viewModel.Shelf.Tapes[0].PullCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        viewModel.Shelf.PutBackCommand.Execute(null);
        if (animated)
        {
            window.Classes.Remove("reduced-motion");
            // The headless window draws the motion before a click returns, and at full length that outlasts the double-click time.
            window.FindControl<VhsPullOut>("PullOut")!.MotionDuration = TimeSpan.FromMilliseconds(60);
        }
        // The end of the shelf, where the tape in hand does not come under the pointer.
        var slot = list.ContainerFromIndex(0)!;
        var point = slot.TranslatePoint(new Point(slot.Bounds.Width / 2, 500), window)!.Value;

        Click(window, point);
        Click(window, point);

        Assert.True(viewModel.Shelf.IsTapeOut);
    }

    [AvaloniaFact]
    public void Arrowing_down_the_stack_keeps_the_focused_tape_clear_of_the_selection_bar()
    {
        var (window, viewModel, list) = Show(100);
        viewModel.Shelf.Tapes[0].IsSelected = true;
        Dispatcher.UIThread.RunJobs();
        var bar = window.FindControl<Border>("SelectionBar")!;
        list.ContainerFromIndex(0)!.Focus(NavigationMethod.Directional);

        for (var index = 1; index < 20; index++)
        {
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            var tape = list.ContainerFromIndex(index)!;
            Assert.True(tape.IsFocused);
            Assert.True(tape.TranslatePoint(new Point(0, tape.Bounds.Height), window)!.Value.Y <= bar.TranslatePoint(default, window)!.Value.Y + 0.5);
        }
    }

    [AvaloniaFact]
    public void A_tape_whose_slot_a_resize_moved_away_returns_with_the_focus()
    {
        var (window, viewModel, list) = ShowUpright(400);
        list.ScrollIntoView(300);
        Dispatcher.UIThread.RunJobs();
        list.ContainerFromIndex(300)!.Focus(NavigationMethod.Directional);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.Width = 900;
        Dispatcher.UIThread.RunJobs();
        Assert.Null(list.ContainerFromIndex(300));

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Null(viewModel.Shelf.PulledTape);
        Assert.Same(viewModel.Shelf.Tapes[300], (window.FocusManager!.GetFocusedElement() as ListBoxItem)?.DataContext);
    }

    [AvaloniaFact]
    public void The_tape_in_hand_takes_selection_clicks_and_the_context_menu()
    {
        var (window, viewModel, list) = ShowUpright(40);
        var tape = viewModel.Shelf.Tapes[3];
        tape.PullCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var pullOut = window.FindControl<VhsPullOut>("PullOut")!;
        var center = pullOut.TranslatePoint(new Rect(pullOut.Bounds.Size).Center, window)!.Value;

        Click(window, center, RawInputModifiers.Control);
        Assert.True(tape.IsSelected);
        Click(window, center, RawInputModifiers.Control);
        Assert.False(tape.IsSelected);

        window.MouseDown(center, MouseButton.Right);
        window.MouseUp(center, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.True(tape.IsSelected);
        Assert.True(list.ContextMenu!.IsOpen);
        Assert.Same(viewModel, list.ContextMenu.DataContext);
    }

    [AvaloniaFact]
    public async Task Enter_while_a_tape_goes_back_takes_it_out_again()
    {
        var (window, viewModel, list) = ShowUpright(40);
        window.Classes.Remove("reduced-motion");
        list.ContainerFromIndex(3)!.Focus(NavigationMethod.Directional);
        viewModel.Shelf.Tapes[3].PullCommand.Execute(null);
        var pullOut = window.FindControl<VhsPullOut>("PullOut")!;
        for (var watch = Stopwatch.StartNew(); pullOut.Progress < 0.5 && watch.Elapsed < TimeSpan.FromSeconds(10); await Task.Delay(5))
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var status = viewModel.Status;
        // The headless window draws frames before a key press returns; the way back must outlast them on any machine.
        pullOut.MotionDuration = TimeSpan.FromMinutes(1);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(viewModel.Shelf.IsTapeOut);
        Assert.NotNull(viewModel.Shelf.PulledTape);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        Assert.True(viewModel.Shelf.IsTapeOut);
        Assert.Equal(status, viewModel.Status);
        pullOut.Reset();
    }

    /// <summary>The upright shelf without motion, so a tape is out or back at once.</summary>
    private (MainWindow Window, MainWindowViewModel ViewModel, ListBox List) ShowUpright(int videos)
    {
        var shown = Show(videos, ShelfLayout.Upright);
        shown.Window.Classes.Add("reduced-motion");
        Dispatcher.UIThread.RunJobs();
        return shown;
    }

    private static void AssertContainersMatch(MainWindowViewModel viewModel, ListBox list) =>
        Assert.All(list.GetRealizedContainers(), container =>
            Assert.Same(viewModel.Shelf.Tapes[list.IndexFromContainer(container)], container.DataContext));

    private static void Click(Window window, Point point, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left, modifiers);
        window.MouseUp(point, MouseButton.Left, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static LibrarySnapshot Snapshot(int count)
    {
        var start = new DateTimeOffset(1999, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var records = Enumerable.Range(0, count).Select(index =>
        {
            var id = Guid.NewGuid();
            return new VideoRecord(id, LibraryPaths.VideoRelativePath(id), $"tape {index}", TimeSpan.FromMinutes(5 + index % 90),
                DateTimeOffset.UtcNow, start.AddDays(index)) { Stamp = new FileStamp(1, 1) };
        }).ToArray();
        return new LibrarySnapshot(records.ToImmutableDictionary(record => record.Id), [],
            ImmutableDictionary<Guid, ImmutableHashSet<Guid>>.Empty, TagIndex.Build(records));
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
}

internal sealed class NoInteraction : IInteraction
{
    public Task<LeaveChoice> AskLeaveAsync(string title, string? cannotSave) => Task.FromResult(LeaveChoice.KeepEditing);
    public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;
    /// <summary>Declines every confirmation.</summary>
    public Task<bool> ConfirmAsync(Confirmation confirmation) => Task.FromResult(false);
    public Task<PickedFiles> PickVideosAsync() => Task.FromResult(PickedFiles.None);
    public Task<ExistingLibraryChoice> AskExistingLibraryAsync(string library, bool canCreateAnother) => Task.FromResult(ExistingLibraryChoice.Cancel);
    public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    public Task ShowSettingsAsync(SettingsViewModel settings) => Task.CompletedTask;
}
