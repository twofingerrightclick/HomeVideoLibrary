using Avalonia.Media;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HomeVideoLibrary.Core;
using HomeVideoLibrary.Desktop.ViewModels;
using HomeVideoLibrary.Desktop.ViewModels.Editing;
using HomeVideoLibrary.Desktop.ViewModels.VideoPage;
using HomeVideoLibrary.Desktop.Views.Editing;
using HomeVideoLibrary.Desktop.Views.VideoPage;
using HomeVideoLibrary.UI.Controls;
using Xunit;

namespace HomeVideoLibrary.Desktop.UiTests;

public sealed class EditingViewTests
{
    [AvaloniaFact]
    public void Alt_arrows_keep_moving_the_selected_clip_and_the_list_keeps_showing_it()
    {
        var page = Merge();
        var (window, list) = Show(page);
        var first = page.Sources[0];
        list.SelectedIndex = 0;
        list.ContainerFromIndex(0)!.Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.Same(first, page.SelectedSource);

        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Dispatcher.UIThread.RunJobs();
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(first, page.Sources[2]);
        Assert.Same(first, page.SelectedSource);
        Assert.Same(first, list.SelectedItem);
        Assert.Same(list.ContainerFromIndex(2), window.FocusManager!.GetFocusedElement());
    }

    [AvaloniaFact]
    public void Esc_on_a_fresh_merge_page_goes_back()
    {
        var backs = 0;
        var page = Merge(() => { backs++; return Task.CompletedTask; });
        var (window, _) = Show(page);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, backs);
    }

    [AvaloniaFact]
    public void Enter_commits_a_typed_in_point()
    {
        var panel = VideoPageFixture.Page(duration: TimeSpan.FromMinutes(10)).Edit!;
        var window = new Window { Content = new EditTab { DataContext = panel }, Width = 340, Height = 900 };
        window.Show();
        var field = window.GetVisualDescendants().OfType<TextBox>().First(box => box.Name == "InField");

        field.Focus();
        window.KeyTextInput("1:30");
        Assert.Null(panel.In);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(TimeSpan.FromSeconds(90), panel.In);
        Assert.Equal("0:01:30.000", field.Text);
    }

    [AvaloniaFact]
    public void The_I_and_O_keys_mark_the_range_on_the_scrub_bar_and_open_the_edit_tab()
    {
        var (window, host) = VideoPageFixture.Window();
        var page = VideoPageFixture.Page();
        VideoPageFixture.Show(host, page);
        var view = host.GetVisualDescendants().OfType<VideoPageView>().Single();

        page.Player.Seek(TimeSpan.FromSeconds(12));
        view.Focus();
        window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.I, RawInputModifiers.None);
        page.Player.Seek(TimeSpan.FromSeconds(40));
        window.KeyPressQwerty(PhysicalKey.O, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal((int)InspectorTab.Edit, page.SelectedTab);
        var bar = host.GetVisualDescendants().OfType<ScrubBar>().Single();
        Assert.Equal((TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(40)), (bar.RangeStart, bar.RangeEnd));
        var tab = host.GetVisualDescendants().OfType<EditTab>().Single();
        Assert.Same(page.Edit, tab.DataContext);
    }

    [AvaloniaFact]
    public void Mode_cards_switch_the_edit_and_a_removed_range_is_struck_out_on_the_scrub_bar()
    {
        var (window, host) = VideoPageFixture.Window();
        var page = VideoPageFixture.Page();
        VideoPageFixture.Show(host, page);
        page.ShowTab(InspectorTab.Edit);
        page.Edit!.InText = "12";
        page.Edit.OutText = "40";
        Dispatcher.UIThread.RunJobs();
        var bar = host.GetVisualDescendants().OfType<ScrubBar>().Single();
        var cards = host.GetVisualDescendants().OfType<LatchButton>().Where(key => key.Classes.Contains("card")).ToArray();
        Assert.Equal([true, false, false], cards.Select(card => card.IsChecked == true));
        var captions = cards.Select(card => card.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("caption"))).ToArray();
        Assert.All(captions, caption => Assert.Equal(TextWrapping.Wrap, caption.TextWrapping));
        Assert.NotEqual(captions[0].Foreground, captions[1].Foreground);

        var center = cards[1].TranslatePoint(new Point(cards[1].Bounds.Width / 2, cards[1].Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([false, true, false], cards.Select(card => card.IsChecked == true));
        Assert.True(bar.IsRangeRemoved);
        Assert.Contains(":range-removed", bar.Classes);
        Assert.Equal((TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(40)), (bar.RangeStart, bar.RangeEnd));

        page.Edit.IsSplitMode = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Null(bar.RangeStart);
        Assert.False(host.GetVisualDescendants().OfType<TextBox>().First(box => box.Name == "InField").IsEffectivelyVisible);
    }

    private static (Window Window, ListBox List) Show(MergePageViewModel page)
    {
        var window = new Window { Content = new MergePageView { DataContext = page }, Width = 1000, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, window.GetVisualDescendants().OfType<ListBox>().Single());
    }

    private static MergePageViewModel Merge(Func<Task>? back = null) =>
        new([Video("Christmas '91", TimeSpan.FromMinutes(42)), Video("Lake Tahoe", TimeSpan.FromMinutes(12)), Video("Little league", TimeSpan.FromMinutes(7))],
            NoClipEditing.Edits(), back ?? (() => Task.CompletedTask));

    private static LibraryVideo Video(string name, TimeSpan duration) =>
        new(Guid.NewGuid(), $"Videos/{name}.mkv", name, duration, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
}
