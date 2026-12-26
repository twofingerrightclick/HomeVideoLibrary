using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HomeVideoLibrary.Core;
using HomeVideoLibrary.Desktop.ViewModels.VideoPage;
using HomeVideoLibrary.Desktop.Views.VideoPage;
using HomeVideoLibrary.UI.Controls;
using Xunit;
using static HomeVideoLibrary.Desktop.UiTests.VideoPageFixture;

namespace HomeVideoLibrary.Desktop.UiTests;

public sealed class VideoPageViewTests
{
    [AvaloniaFact]
    public void TimingEditorUsesReadOnlyTimesAndPlayheadAndNeighborButtons()
    {
        var (_, host) = Window();
        var page = Page(VideoMetadata.Empty with { Chapters = [
            new VideoChapter(1, TimeSpan.Zero, "Before", "", []) { End = TimeSpan.FromSeconds(10) },
            new VideoChapter(2, TimeSpan.FromSeconds(15), "Selected", "", []) { End = TimeSpan.FromSeconds(35) },
            new VideoChapter(3, TimeSpan.FromSeconds(20), "Ignored moment", "", []),
            new VideoChapter(4, TimeSpan.FromSeconds(40), "After", "", []) { End = TimeSpan.FromSeconds(50) }] });
        Show(host, page);
        page.SelectedTab = (int)InspectorTab.Chapters;
        var row = page.Details.Chapters.Chapters.Single(c => c.Uid == 2);
        page.Details.Chapters.ExpandedChapter = row;
        Dispatcher.UIThread.RunJobs();
        var editor = Assert.Single(host.GetVisualDescendants().OfType<ChapterDetailsView>());
        Assert.DoesNotContain(editor.GetVisualDescendants().OfType<TextBox>(), box =>
            Avalonia.Automation.AutomationProperties.GetName(box) is "Chapter start" or "End time");
        Button Key(string text) => Assert.Single(editor.GetVisualDescendants().OfType<Button>(), key => Equals(key.Content, text));
        Key("SET START TIME TO PREVIOUS CHAPTER END").Command!.Execute(null);
        Assert.Equal(TimeSpan.FromSeconds(10), row.Start);
        Key("SET END TIME TO NEXT CHAPTER START").Command!.Execute(null);
        Assert.Equal(TimeSpan.FromSeconds(40), row.End);
        page.Player.Seek(TimeSpan.FromSeconds(12));
        Key("SET START TIME").Command!.Execute(null);
        Assert.Equal(TimeSpan.FromSeconds(12), row.Start);
        Assert.Same(row, page.Details.Chapters.ExpandedChapter);
        page.Player.Seek(TimeSpan.FromSeconds(30));
        Key("SET END TIME").Command!.Execute(null);
        Assert.Equal(TimeSpan.FromSeconds(30), row.End);
    }

    [AvaloniaFact]
    public void MomentEditorShowsOnlyOneTimeActionAndMovingKeepsItAMoment()
    {
        var (_, host) = Window();
        var page = Page(VideoMetadata.Empty with { Chapters = [
            new VideoChapter(1, TimeSpan.FromSeconds(10), "A moment", "", [])] });
        Show(host, page);
        page.SelectedTab = (int)InspectorTab.Chapters;
        var row = page.Details.Chapters.Chapters.Single();
        page.Details.Chapters.ExpandedChapter = row;
        Dispatcher.UIThread.RunJobs();
        var editor = Assert.Single(host.GetVisualDescendants().OfType<ChapterDetailsView>());
        var actions = editor.GetVisualDescendants().OfType<PlasticButton>().Where(button => button.IsEffectivelyVisible).ToArray();
        Assert.Equal(2, actions.Length);
        var setTime = Assert.Single(actions, button => Equals(button.Content, "SET TIME"));
        Assert.Equal("SET TIME", setTime.Content);
        Assert.DoesNotContain(editor.GetVisualDescendants().OfType<TextBlock>(), text =>
            text.IsEffectivelyVisible && text.Text is "START" or "END");
        page.Player.Seek(TimeSpan.FromSeconds(25));
        setTime.Command!.Execute(null);
        Assert.Equal(TimeSpan.FromSeconds(25), row.Start);
        Assert.True(row.IsMoment);
        Assert.Same(row, page.Details.Chapters.ExpandedChapter);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnterCommitsTitleButCollapsesOnlyMoments(bool moment)
    {
        var (window, host) = Window();
        var entry = new VideoChapter(1, TimeSpan.FromSeconds(10), "", "", [])
            { End = TimeSpan.FromSeconds(moment ? 10 : 30) };
        var page = Page(VideoMetadata.Empty with { Chapters = [entry] });
        Show(host, page);
        page.SelectedTab = (int)InspectorTab.Chapters;
        var row = page.Details.Chapters.Chapters.Single();
        page.Details.Chapters.ExpandedChapter = row;
        Dispatcher.UIThread.RunJobs();
        var title = TitleEditor(host);
        title.Focus();
        window.KeyTextInput("Family trip");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Family trip", row.Title);
        Assert.Equal(moment, row.IsMoment);
        if (moment)
        {
            Assert.Null(page.Details.Chapters.ExpandedChapter);
        }
        else
        {
            Assert.Same(row, page.Details.Chapters.ExpandedChapter);
        }
        Assert.Same(PageView(host), window.FocusManager!.GetFocusedElement());
    }

    [AvaloniaFact]
    public void HoveringChapterRowHighlightsTimelineWithoutSeekingOrOpeningPreview()
    {
        var (window, host) = Window();
        var page = Page(VideoMetadata.Empty with { Chapters = [
            new VideoChapter(1, TimeSpan.Zero, "Chapter", "", []) { End = TimeSpan.FromSeconds(30) },
            new VideoChapter(2, TimeSpan.FromSeconds(10), "Moment", "", [])] });
        Show(host, page);
        page.SelectedTab = (int)InspectorTab.Chapters;
        Dispatcher.UIThread.RunJobs();
        var bar = host.GetVisualDescendants().OfType<ScrubBar>().Single();
        void HoverTitle(int index)
        {
            var title = Row(host, index).GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_TitleText");
            window.MouseMove(title.TranslatePoint(new Point(4, title.Bounds.Height / 2), window)!.Value);
            Dispatcher.UIThread.RunJobs();
        }
        HoverTitle(0);
        Assert.Equal(TimeSpan.Zero, bar.HighlightedChapterStart);
        Assert.Null(bar.HoverTime);
        Assert.Equal(TimeSpan.Zero, page.Player.Position);
        HoverTitle(1);
        Assert.Null(bar.HighlightedChapterStart);
        HoverTitle(0);
        page.SelectedTab = (int)InspectorTab.Info;
        Dispatcher.UIThread.RunJobs();
        Assert.Null(bar.HighlightedChapterStart);
    }

    private static readonly VideoMetadata TwoChapters = VideoMetadata.Empty with
    {
        Chapters = [new VideoChapter(1, TimeSpan.Zero, "Opening presents", "Wrapping paper everywhere", []),
            new VideoChapter(2, TimeSpan.FromSeconds(30), "Sledding", "", [])],
    };

    [AvaloniaFact]
    public void DesktopTimelineShowsChapterTitleAndMomentOnlyInsideItsMarkerWindow()
    {
        var (window, host) = Window();
        var page = Page(VideoMetadata.Empty with { Chapters = [
            new VideoChapter(1, TimeSpan.Zero, "Chapter title", "", []) { End = TimeSpan.FromSeconds(40) },
            new VideoChapter(2, TimeSpan.FromSeconds(20), "Moment title", "", [])] });
        Show(host, page);
        var bar = host.GetVisualDescendants().OfType<ScrubBar>().Single();
        void Hover(double seconds)
        {
            var x = 2 + (bar.Bounds.Width - 4) * seconds / 60;
            var point = bar.TranslatePoint(new Point(x, bar.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            Dispatcher.UIThread.RunJobs();
        }
        Hover(10);
        Assert.Equal("Chapter title", bar.HoverChapterTitle);
        var popup = bar.GetVisualDescendants().OfType<Popup>().Single();
        var hoverTitle = popup.Child!.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_HoverTitle");
        Assert.Equal("Chapter title", hoverTitle.Text);
        Assert.True(hoverTitle.IsVisible);
        Hover(20);
        Assert.Equal("Moment title", bar.HoverChapterTitle);
        Assert.Equal("Moment title", hoverTitle.Text);
        Hover(20 + 5 * 60 / (bar.Bounds.Width - 4));
        Assert.Equal("Chapter title", bar.HoverChapterTitle);
        Hover(50);
        Assert.Null(bar.HoverChapterTitle);

        page.Player.Seek(TimeSpan.FromSeconds(45));
        page.AddChapterCommand.Execute(null);
        var added = page.Details.Chapters.ExpandedChapter!;
        added.TitleText = "New C chapter";
        added.CommitDraftTitleCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("New C chapter", bar.HoverChapterTitle);
        Assert.Equal("New C chapter", hoverTitle.Text);
    }

    [AvaloniaFact]
    public void FullscreenOverlayCreatesBothTypesAndLeavesPUnbound()
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        page.Player.Seek(TimeSpan.FromSeconds(12));
        page.Fullscreen.ToggleCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var overlay = Assert.Single(window.OwnedWindows.OfType<VideoOverlayWindow>());
        Press(overlay, PhysicalKey.M);
        Press(overlay, PhysicalKey.C);
        Press(overlay, PhysicalKey.P);
        Assert.Equal(2, page.Details.Chapters.Chapters.Count);
        Assert.Single(page.Details.Chapters.Chapters, c => c.IsMoment);
        Assert.Single(page.Details.Chapters.Chapters, c => !c.IsMoment);
        Assert.Null(page.Details.Chapters.ExpandedChapter);
    }

    [AvaloniaFact]
    public void Undo_in_another_videos_title_cannot_bring_back_the_first_videos_text()
    {
        var (window, host) = Window();
        var first = Page();
        Show(host, first);
        var firstView = PageView(host);
        var title = TitleField(host);
        title.Focus();
        window.KeyTextInput("Christmas");
        Assert.Equal("Christmas", first.Details.Title);

        var second = Page();
        Show(host, second);
        Assert.NotSame(firstView, PageView(host));
        var secondTitle = TitleField(host);
        Assert.NotSame(title, secondTitle);
        secondTitle.Focus();
        secondTitle.Undo();

        Assert.Equal("", second.Details.Title);
        Assert.Equal("Christmas", first.Details.Title);
    }

    [AvaloniaFact]
    public void Expanding_a_chapter_builds_a_fresh_editor_in_its_row_with_the_title_focused()
    {
        var (window, host) = Window();
        var page = Page(TwoChapters);
        page.SelectedTab = (int)InspectorTab.Chapters;
        Show(host, page);
        var chapters = page.Details.Chapters;
        Assert.Empty(host.GetVisualDescendants().OfType<ChapterDetailsView>());

        Edit(window, Row(host, 0));
        var firstEditor = Assert.Single(host.GetVisualDescendants().OfType<ChapterDetailsView>());
        Assert.Same(Row(host, 0), firstEditor.FindAncestorOfType<ChapterListItem>());
        Assert.Same(TitleEditor(host), window.FocusManager!.GetFocusedElement());
        Assert.Equal("Wrapping paper everywhere", firstEditor.GetVisualDescendants().OfType<TextBox>().Single(box => box.Classes.Contains("area")).Text);
        Edit(window, Row(host, 1));
        var secondEditor = Assert.Single(host.GetVisualDescendants().OfType<ChapterDetailsView>());

        Assert.NotSame(firstEditor, secondEditor);
        Assert.Same(chapters.Chapters[1], chapters.ExpandedChapter);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(chapters.ExpandedChapter);
        Assert.Empty(host.GetVisualDescendants().OfType<ChapterDetailsView>());
        Assert.Same(PageView(host), window.FocusManager!.GetFocusedElement());
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RowTogglesDetailsAndOnlyPlaySeeks(bool moment, bool playing)
    {
        var (window, host) = Window();
        var entry = new VideoChapter(1, TimeSpan.FromSeconds(15), "A memory", "", [])
            { End = TimeSpan.FromSeconds(moment ? 15 : 35) };
        var page = Page(VideoMetadata.Empty with { Chapters = [entry] });
        page.SelectedTab = (int)InspectorTab.Chapters;
        Show(host, page);
        if (page.Player.IsPlaying != playing) page.Player.PlayPauseCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var item = Row(host, 0);
        var time = item.GetVisualDescendants().OfType<Control>().Single(control => control.Name == ChapterListItem.StartPartName);
        var play = Assert.IsType<PlasticButton>(item.Content);
        window.MouseMove(new Point(1, 1));
        Dispatcher.UIThread.RunJobs();
        Assert.False(time.IsVisible);
        Assert.False(item.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "PART_ContentPresenter").IsVisible);
        var title = item.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_TitleText");
        var titleBounds = title.Bounds;
        var titlePosition = title.TranslatePoint(new Point(), window);
        var point = title.TranslatePoint(new Point(4, title.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        Dispatcher.UIThread.RunJobs();
        Assert.False(time.IsVisible);
        Assert.True(play.IsEffectivelyVisible);
        Assert.Equal(titleBounds, title.Bounds);
        Assert.Equal(titlePosition, title.TranslatePoint(new Point(), window));
        point = title.TranslatePoint(new Point(4, title.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(TimeSpan.Zero, page.Player.Position);
        Assert.Equal(playing, page.Player.IsPlaying);
        Assert.True(item.IsExpanded);
        Assert.Single(item.GetVisualDescendants().OfType<ChapterDetailsView>());
        // Another header click collapses details without seeking.
        point = title.TranslatePoint(new Point(title.Bounds.Width / 2, title.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.False(item.IsExpanded);
        Assert.Equal(TimeSpan.Zero, page.Player.Position);
        point = play.TranslatePoint(new Point(play.Bounds.Width / 2, play.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(TimeSpan.FromSeconds(15), page.Player.Position);
        Assert.Equal(playing, page.Player.IsPlaying);
        Assert.False(item.IsExpanded);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_annotation_added_from_another_tab_opens_expanded_and_takes_its_typed_title(bool moment)
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        page.Player.Seek(TimeSpan.FromSeconds(12));
        PageView(host).Focus();

        window.KeyPressQwerty(moment ? PhysicalKey.M : PhysicalKey.C, RawInputModifiers.None);
        window.KeyReleaseQwerty(moment ? PhysicalKey.M : PhysicalKey.C, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((int)InspectorTab.Chapters, page.SelectedTab);
        Assert.Same(TitleEditor(host), window.FocusManager!.GetFocusedElement());
        window.KeyTextInput("Snowball fight");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        var added = Assert.Single(page.Details.Chapters.Chapters);
        Assert.Equal("Snowball fight", added.Title);
        Assert.Equal("Snowball fight", Row(host, 0).Title);
        Assert.Equal(moment, added.IsMoment);
        Assert.True(page.Details.IsDirty);
        Assert.True(page.Details.SaveCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public void The_chapters_hint_shows_only_without_chapters()
    {
        var (_, host) = Window();
        var page = Page();
        page.SelectedTab = (int)InspectorTab.Chapters;
        Show(host, page);
        var hint = host.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text?.StartsWith("Press C") == true);
        Assert.True(hint.IsVisible);

        page.AddChapterCommand.Execute(null);

        Assert.False(hint.IsVisible);
    }

    [AvaloniaFact]
    public void M_types_into_a_text_field_and_adds_a_moment_from_the_page()
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        page.Player.Seek(TimeSpan.FromSeconds(12));
        var description = host.GetVisualDescendants().OfType<TextBox>().First(box => box.Name == "DescriptionField");

        description.Focus();
        window.KeyPressQwerty(PhysicalKey.M, RawInputModifiers.None);
        window.KeyTextInput("m");
        window.KeyReleaseQwerty(PhysicalKey.M, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.None);
        window.KeyTextInput("c");
        window.KeyReleaseQwerty(PhysicalKey.C, RawInputModifiers.None);
        Assert.Equal("mc", page.Details.Description);
        Assert.Empty(page.Details.Chapters.Chapters);

        PageView(host).Focus();
        window.KeyPressQwerty(PhysicalKey.M, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.M, RawInputModifiers.None);
        var added = Assert.Single(page.Details.Chapters.Chapters);
        Assert.Equal(TimeSpan.FromSeconds(12), added.Start);
        Assert.True(added.IsExpanded);
    }

    [AvaloniaFact]
    public void Inactive_tabs_keep_their_drafts()
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        TitleField(host).Focus();
        window.KeyTextInput("Lake day");

        page.SelectedTab = (int)InspectorTab.Tags;
        Dispatcher.UIThread.RunJobs();
        var tags = host.GetVisualDescendants().OfType<TagChipInput>().Single();
        tags.Text = "sunset";
        page.SelectedTab = (int)InspectorTab.Info;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Lake day", TitleField(host).Text);
        page.SelectedTab = (int)InspectorTab.Tags;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("sunset", host.GetVisualDescendants().OfType<TagChipInput>().Single().Text);
        Assert.Equal("sunset", page.Details.Tags.Draft);
    }

    [AvaloniaFact]
    public void Hovering_the_scrub_bar_reports_the_time_to_the_preview()
    {
        var (window, host) = Window();
        var page = Page(duration: TimeSpan.FromMinutes(10));
        Show(host, page);
        var bar = host.GetVisualDescendants().OfType<ScrubBar>().First(scrub => scrub.IsEffectivelyVisible);
        var middle = bar.TranslatePoint(new Point(bar.Bounds.Width / 2, bar.Bounds.Height / 2), window)!.Value;

        window.MouseMove(middle);
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(page.Preview.HoverTime);
        Assert.InRange(page.Preview.HoverTime!.Value.TotalMinutes, 4.5, 5.5);
        window.MouseMove(new Point(2, 2));
        Assert.Null(page.Preview.HoverTime);
    }

    [AvaloniaFact]
    public void Fullscreen_is_applied_to_the_window_and_leaving_the_page_restores_it()
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);

        page.Fullscreen.ToggleCommand.Execute(null);
        Assert.Equal(WindowState.FullScreen, window.WindowState);
        Assert.False(host.GetVisualDescendants().OfType<TabControl>().Single().IsEffectivelyVisible);
        window.WindowState = WindowState.Normal;
        Assert.False(page.Fullscreen.IsFullscreen);

        page.Fullscreen.ToggleCommand.Execute(null);
        host.Content = null;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(WindowState.Normal, window.WindowState);
    }

    [AvaloniaFact]
    public void Page_shortcuts_drive_playback_and_save_but_not_while_typing()
    {
        var (window, host) = Window();
        var backs = 0;
        var page = Page(back: () => { backs++; return Task.CompletedTask; });
        Show(host, page);
        var command = Command(window);
        PageView(host).Focus();
        var playing = page.Player.IsPlaying;

        Press(window, PhysicalKey.Space);
        Assert.NotEqual(playing, page.Player.IsPlaying);
        Press(window, PhysicalKey.ArrowRight);
        Press(window, PhysicalKey.ArrowRight);
        Assert.Equal(TimeSpan.FromSeconds(10), page.Player.Position);
        Press(window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Assert.Equal(TimeSpan.FromSeconds(9), page.Player.Position);

        TitleField(host).Focus();
        window.KeyTextInput("Lake day");
        Press(window, PhysicalKey.ArrowRight);
        Press(window, PhysicalKey.Space);
        Assert.Equal(TimeSpan.FromSeconds(9), page.Player.Position);
        Press(window, PhysicalKey.S, command);
        Dispatcher.UIThread.RunJobs();
        Assert.False(page.Details.IsDirty);

        Press(window, PhysicalKey.Escape); // Leaves the field...
        Assert.Equal(0, backs);
        Press(window, PhysicalKey.Escape); // ...then leaves the page.
        Assert.Equal(1, backs);
    }

    [AvaloniaFact]
    public void Arrows_still_seek_after_clicking_an_inspector_tab()
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        var tags = host.GetVisualDescendants().OfType<TabItem>().Single(tab => (string?)tab.Header == "TAGS");
        var point = tags.TranslatePoint(new Point(tags.Bounds.Width / 2, tags.Bounds.Height / 2), window)!.Value;

        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((int)InspectorTab.Tags, page.SelectedTab);
        Press(window, PhysicalKey.ArrowRight);

        Assert.Equal((int)InspectorTab.Tags, page.SelectedTab);
        Assert.Equal(TimeSpan.FromSeconds(5), page.Player.Position);
    }

    [AvaloniaFact]
    public void Keys_pressed_over_the_video_reach_the_page_and_the_window()
    {
        var (window, host) = Window();
        var windowKeys = new List<Key>();
        window.AddHandler(InputElement.KeyDownEvent, (_, args) => windowKeys.Add(args.Key), Avalonia.Interactivity.RoutingStrategies.Bubble,
            handledEventsToo: true);
        var page = Page();
        Show(host, page);
        var overlayWindow = Assert.Single(window.OwnedWindows.OfType<VideoOverlayWindow>());

        Press(overlayWindow, PhysicalKey.ArrowRight);
        Press(overlayWindow, PhysicalKey.Q);

        Assert.Equal(TimeSpan.FromSeconds(5), page.Player.Position);
        Assert.Equal([Key.Right, Key.Q], windowKeys);
    }

    [AvaloniaTheory]
    [InlineData(PhysicalKey.M, "Enter")]
    [InlineData(PhysicalKey.M, "Escape")]
    [InlineData(PhysicalKey.M, "SET TIME")]
    [InlineData(PhysicalKey.M, "SAVE")]
    [InlineData(PhysicalKey.M, "video")]
    [InlineData(PhysicalKey.C, "Enter")]
    [InlineData(PhysicalKey.C, "Escape")]
    [InlineData(PhysicalKey.C, "SET START TIME")]
    [InlineData(PhysicalKey.C, "video")]
    public void Space_plays_or_pauses_after_an_annotation_is_typed_and_finished(PhysicalKey add, string finish)
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        Press(window, add);
        window.KeyTextInput("Family trip");

        if (finish == "Enter") Press(window, PhysicalKey.Enter);
        else if (finish == "Escape") Press(window, PhysicalKey.Escape);
        else if (finish == "video") Click(Assert.Single(window.OwnedWindows.OfType<VideoOverlayWindow>()), new Point(100, 100));
        else
        {
            var button = host.GetVisualDescendants().OfType<PlasticButton>().First(key => key.IsEffectivelyVisible && Equals(key.Content, finish));
            Click(window, button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value);
        }
        var expanded = page.Details.Chapters.ExpandedChapter;
        var playing = page.Player.IsPlaying;
        Press(window, PhysicalKey.Space);

        Assert.Equal(!playing, page.Player.IsPlaying);
        Assert.Equal("Family trip", page.Details.Chapters.Chapters.Single().TitleText);
        Assert.Same(expanded, page.Details.Chapters.ExpandedChapter);
        Assert.Empty(Outlined(window));
    }

    /// <summary>"macOS": the click makes the overlay the key window first, so the page's window loses focus and the overlay is
    /// activated before the press arrives. Elsewhere the activation can follow the click, or not happen.</summary>
    [AvaloniaTheory]
    [InlineData(PhysicalKey.M, "typing", false, "macOS")]
    [InlineData(PhysicalKey.M, "Enter", false, "macOS")]
    [InlineData(PhysicalKey.M, "Enter", true, "macOS")]
    [InlineData(PhysicalKey.C, "typing", true, "after the click")]
    [InlineData(PhysicalKey.C, "Enter", false, "never")]
    [InlineData(PhysicalKey.C, "description", false, "macOS")]
    public void Clicking_the_video_after_annotating_gives_the_keys_back_to_the_player(PhysicalKey add, string finish, bool fullscreen, string activated)
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        page.Player.Seek(TimeSpan.FromSeconds(20));
        Press(window, add);
        window.KeyTextInput("Family trip");
        if (finish == "Enter") Press(window, PhysicalKey.Enter);
        if (finish == "description")
            host.GetVisualDescendants().OfType<TextBox>().Last(box => box.IsEffectivelyVisible && box.Name != "TitleField").Focus(NavigationMethod.Pointer);
        if (fullscreen) page.Fullscreen.ToggleCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var overlay = Assert.Single(window.OwnedWindows.OfType<VideoOverlayWindow>());
        var title = page.Details.Chapters.Chapters.Single().TitleText;

        // Twice: the second click finds the overlay with focus of its own to restore.
        for (var click = 0; click < 2; click++)
        {
            if (activated == "macOS")
            {
                LoseFocus(window);
                Activate(overlay);
            }
            Click(overlay, new Point(100, 100));
            if (activated == "after the click") Activate(overlay);

            foreach (var surface in new Window[] { overlay, window })
            {
                var playing = page.Player.IsPlaying;
                Press(surface, PhysicalKey.Space);
                Assert.Equal(!playing, page.Player.IsPlaying);
                var position = page.Player.Position;
                Press(surface, PhysicalKey.ArrowRight);
                Assert.Equal(position + TimeSpan.FromSeconds(5), page.Player.Position);
                Press(surface, PhysicalKey.ArrowLeft);
                Assert.Equal(position, page.Player.Position);
            }
            Activate(window);
        }

        Assert.Equal(title, page.Details.Chapters.Chapters.Single().TitleText);
        Assert.Empty(Outlined(window));
        Assert.Empty(Outlined(overlay));
    }

    // What the platform reports when a window stops being the key window; the headless one never does.
    private static void LoseFocus(Window window)
    {
        var platform = typeof(TopLevel).GetProperty("PlatformImpl")!.GetValue(window)!;
        var lostFocus = platform.GetType().GetInterfaces().Select(type => type.GetProperty("LostFocus")).First(property => property is not null)!;
        ((Action?)lostFocus.GetValue(platform))!.Invoke();
        Assert.Null(window.FocusManager!.GetFocusedElement());
    }

    private static void Activate(Window window)
    {
        window.Activate();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Space_after_clicking_a_button_only_plays_or_pauses_and_never_presses_it_again(bool fullscreen)
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        if (fullscreen) page.Fullscreen.ToggleCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Window surface = fullscreen ? Assert.Single(window.OwnedWindows.OfType<VideoOverlayWindow>()) : window;
        var deck = surface.GetVisualDescendants().OfType<TransportDeck>().Single(control => control.IsEffectivelyVisible);
        var buttons = deck.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled
            && button.Flyout is null && button.Command != page.Fullscreen.ToggleCommand
            && button.Command != page.AddChapterCommand && button.Command != page.AddMomentCommand).ToArray();
        Assert.Contains(buttons, button => button.Command == page.Player.PlayPauseCommand);

        foreach (var button in buttons)
        {
            Click(surface, button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), surface)!.Value);
            var clicks = 0;
            button.Click += (_, _) => clicks++;
            // Twice, quickly: the second press must not count as key repeat of a release that never arrived.
            for (var press = 0; press < 2; press++)
            {
                var playing = page.Player.IsPlaying;
                Press(surface, PhysicalKey.Space);
                Assert.Equal(!playing, page.Player.IsPlaying);
            }
            Assert.Equal(0, clicks);
        }
    }

    [AvaloniaFact]
    public void A_dialog_opened_from_a_menu_keeps_the_keys()
    {
        var (window, host) = Window();
        Show(host, Page());
        var more = host.GetVisualDescendants().OfType<Button>().First(button => button.Flyout is MenuFlyout && button.IsEffectivelyVisible);
        var confirm = new Button { Content = "OK" };
        var dialog = new Window { Content = confirm, Width = 200, Height = 100 };
        dialog.Opened += (_, _) => confirm.Focus();
        var item = new MenuItem { Header = "Ask" };
        item.Click += (_, _) => _ = dialog.ShowDialog(window);
        ((MenuFlyout)more.Flyout!).Items.Add(item);
        Click(window, more.TranslatePoint(new Rect(more.Bounds.Size).Center, window)!.Value);
        item.Focus();

        Press(window, PhysicalKey.Enter);

        Assert.True(dialog.IsVisible);
        Assert.False(more.Flyout.IsOpen);
        Assert.Same(confirm, dialog.FocusManager!.GetFocusedElement());
    }

    [AvaloniaFact]
    public void An_open_menu_keeps_the_keys_until_it_closes()
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        page.Player.Seek(TimeSpan.FromSeconds(20));
        var buttons = host.GetVisualDescendants().OfType<Button>().Where(button => button.Flyout is not null && button.IsEffectivelyVisible && button.IsEffectivelyEnabled).ToArray();
        Assert.True(buttons.Length >= 2);

        foreach (var button in buttons)
        {
            var volume = page.Player.Volume;
            Click(window, button.TranslatePoint(new Rect(button.Bounds.Size).Center, window)!.Value);
            Assert.True(button.Flyout!.IsOpen);
            Assert.NotSame(PageView(host), window.FocusManager!.GetFocusedElement());

            Press(window, PhysicalKey.ArrowDown);
            Assert.Equal(volume, page.Player.Volume);
            Press(window, PhysicalKey.Escape);
            Assert.False(button.Flyout.IsOpen);

            var position = page.Player.Position;
            Press(window, PhysicalKey.ArrowRight);
            Assert.Equal(position + TimeSpan.FromSeconds(5), page.Player.Position);
            var playing = page.Player.IsPlaying;
            Press(window, PhysicalKey.Space);
            Assert.Equal(!playing, page.Player.IsPlaying);
            Assert.False(button.Flyout.IsOpen);
        }
    }

    [AvaloniaFact]
    public void Releasing_Space_after_SET_TIME_does_not_move_the_moment_again()
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        Press(window, PhysicalKey.M);
        page.Player.Seek(TimeSpan.FromSeconds(20));
        var button = host.GetVisualDescendants().OfType<PlasticButton>().First(key => key.IsEffectivelyVisible && Equals(key.Content, "SET TIME"));
        Click(window, button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value);

        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        page.Player.Seek(TimeSpan.FromSeconds(25));
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(TimeSpan.FromSeconds(20), page.Details.Chapters.Chapters.Single().Start);
    }

    [AvaloniaTheory]
    [InlineData("Enter", PhysicalKey.ArrowRight, 5)]
    [InlineData("Enter SAVE", PhysicalKey.ArrowRight, 5)]
    [InlineData("Enter SAVE", PhysicalKey.ArrowLeft, -5)]
    [InlineData("SAVE", PhysicalKey.ArrowRight, 5)]
    [InlineData("Enter Command+S", PhysicalKey.ArrowRight, 5)]
    public void The_first_arrow_key_after_saving_an_annotation_seeks(string finish, PhysicalKey arrow, int seconds)
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        page.Player.Seek(TimeSpan.FromSeconds(20));
        Press(window, PhysicalKey.M);
        window.KeyTextInput("Family trip");
        if (finish.StartsWith("Enter")) Press(window, PhysicalKey.Enter);
        if (finish.EndsWith("Command+S")) Press(window, PhysicalKey.S, Command(window));
        if (finish.EndsWith("SAVE"))
        {
            var save = host.GetVisualDescendants().OfType<PlasticButton>().First(key => Equals(key.Content, "SAVE"));
            Click(window, save.TranslatePoint(new Point(save.Bounds.Width / 2, save.Bounds.Height / 2), window)!.Value);
        }

        Press(window, arrow);

        Assert.Equal(TimeSpan.FromSeconds(20 + seconds), page.Player.Position);
        Assert.Empty(Outlined(window));
    }

    [AvaloniaFact]
    public void In_fullscreen_the_first_arrow_key_after_the_controls_hide_seeks()
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        page.Fullscreen.ToggleCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var overlay = Assert.Single(window.OwnedWindows.OfType<VideoOverlayWindow>());
        page.Player.Seek(TimeSpan.FromSeconds(20));
        var play = overlay.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible && button.Command == page.Player.PlayPauseCommand);
        Click(overlay, play.TranslatePoint(new Rect(play.Bounds.Size).Center, overlay)!.Value);
        overlay.FindControl<Border>("FullscreenControls")!.IsVisible = false;
        Dispatcher.UIThread.RunJobs();

        Press(overlay, PhysicalKey.ArrowRight);

        Assert.Equal(TimeSpan.FromSeconds(25), page.Player.Position);
    }

    [AvaloniaTheory]
    [InlineData(PhysicalKey.M)]
    [InlineData(PhysicalKey.C)]
    public void Backspace_after_finishing_a_title_does_not_delete_but_does_on_a_focused_row(PhysicalKey add)
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        Press(window, add);
        window.KeyTextInput("Family trip");
        Press(window, PhysicalKey.Enter);

        Press(window, PhysicalKey.Backspace);
        Assert.Single(page.Details.Chapters.Chapters);

        Row(host, 0).Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Backspace);
        Assert.Empty(page.Details.Chapters.Chapters);
    }

    [AvaloniaFact]
    public void Tabbing_through_the_page_comes_around_and_never_outlines_the_whole_page()
    {
        var (window, host) = Window();
        Show(host, Page());
        Press(window, PhysicalKey.M);
        var visited = new HashSet<IInputElement?>();

        for (var press = 0; press < 60; press++)
        {
            Press(window, PhysicalKey.Tab);
            visited.Add(window.FocusManager!.GetFocusedElement());
            Assert.DoesNotContain(PageView(host), Outlined(window));
        }

        Assert.Contains(PageView(host), visited);
    }

    [AvaloniaFact]
    public void Space_still_presses_a_button_reached_with_the_keyboard()
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        var library = host.GetVisualDescendants().OfType<PlasticButton>().First(key => Equals(key.Content, "LIBRARY"));
        var pressed = false;
        library.Click += (_, _) => pressed = true;
        library.Focus(NavigationMethod.Tab);
        var playing = page.Player.IsPlaying;

        Press(window, PhysicalKey.Space);

        Assert.True(pressed);
        Assert.Equal(playing, page.Player.IsPlaying);
    }

    /// <summary>The controls that show a default focus ring.</summary>
    private static IEnumerable<Visual?> Outlined(Window window) => window.GetVisualDescendants().OfType<AdornerLayer>()
        .SelectMany(layer => layer.Children).Where(child => child.IsVisible).Select(AdornerLayer.GetAdornedElement);

    private static void Click(Window window, Point point)
    {
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void The_overlay_covers_the_video_and_follows_it_into_fullscreen()
    {
        var (window, host) = Window();
        var page = Page();
        Show(host, page);
        var video = PageView(host).FindControl<LibVLCSharp.Avalonia.VideoView>("Video")!;
        var overlay = Assert.Single(window.OwnedWindows.OfType<VideoOverlayWindow>());
        Assert.True(overlay.IsVisible);
        Assert.Equal(video.PointToScreen(default), overlay.Position);
        Assert.Equal(video.Bounds.Size, overlay.ClientSize);

        page.Fullscreen.ToggleCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(video.Bounds.Size, overlay.ClientSize);
        Assert.Equal(window.ClientSize.Height, overlay.ClientSize.Height); // The status row and deck below the video are gone.

        host.Content = null;
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(window.OwnedWindows.OfType<VideoOverlayWindow>());
    }

    [AvaloniaFact]
    public void A_window_already_fullscreen_is_left_alone()
    {
        var (window, host) = Window();
        window.WindowState = WindowState.FullScreen;
        var page = Page();
        Show(host, page);
        Assert.False(page.Fullscreen.IsFullscreen);

        page.Fullscreen.ToggleCommand.Execute(null);
        page.Fullscreen.ExitCommand.Execute(null);
        Assert.Equal(WindowState.FullScreen, window.WindowState);

        page.Fullscreen.ToggleCommand.Execute(null);
        host.Content = null;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(WindowState.FullScreen, window.WindowState);
    }

    private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static RawInputModifiers Command(Window window) =>
        ShortcutRouterCommand(window) == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static KeyModifiers ShortcutRouterCommand(Window window) =>
        Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

    private static ChapterListItem Row(ContentControl host, int index) =>
        host.GetVisualDescendants().OfType<ChapterListItem>().ElementAt(index);

    private static TextBox TitleEditor(ContentControl host) =>
        host.GetVisualDescendants().OfType<ChapterDetailsView>().Single().GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "TitleField");

    private static void Edit(Window window, ChapterListItem row)
    {
        row.Focus();
        window.KeyPressQwerty(PhysicalKey.F2, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static VideoPageView PageView(ContentControl host) => host.GetVisualDescendants().OfType<VideoPageView>().Single();

    private static TextBox TitleField(ContentControl host) => host.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "TitleField");

}
