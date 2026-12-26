using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using HomeVideoLibrary.Desktop.ViewModels.VideoPage;
using HomeVideoLibrary.UI.Controls;

namespace HomeVideoLibrary.Desktop.Views.VideoPage;

/// <summary>An expanded chapter row's editor.</summary>
public sealed partial class ChapterDetailsView : UserControl
{
    public ChapterDetailsView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, CollapseOnEscape, RoutingStrategies.Bubble);
    }

    /// <summary>Builds a new editor every time a row expands, and none for a collapsed row. A XAML DataTemplate would
    /// recycle one editor, and with it its fields' undo history, which could write one chapter's text into another.</summary>
    public static IDataTemplate ViewTemplate { get; } =
        new FuncDataTemplate<ChapterRowViewModel?>((row, _) => row is null ? null : new ChapterDetailsView(), supportsRecycling: false);

    private void OnTitleKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || args.Handled || DataContext is not ChapterRowViewModel row) return;
        args.Handled = true;
        row.CommitDraftTitleCommand.Execute(null);
        FocusPage();
        if (row.IsMoment) row.CollapseCommand.Execute(null);
    }

    // Escape collapses the row, keeping what was typed.
    private void CollapseOnEscape(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape || args.Handled || DataContext is not ChapterRowViewModel row) return;
        args.Handled = true;
        FocusPage();
        row.CollapseCommand.Execute(null);
    }

    // Done typing: the page takes the keys again, for playback.
    private void FocusPage() => this.FindAncestorOfType<VideoPageView>()?.Focus();
}
