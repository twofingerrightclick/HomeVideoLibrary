using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using HomeVideoLibrary.Desktop.ViewModels.Editing;

namespace HomeVideoLibrary.Desktop.Views.Editing;

/// <summary>Inline rename, preview, open and trash row for a video involved in a completed edit.
/// Enter saves the edited title; Escape reverts unsaved text.</summary>
public sealed partial class PostEditVideoRow : UserControl
{
    public PostEditVideoRow()
    {
        InitializeComponent();
        TitleField.AddHandler(KeyDownEvent, HandleTitleKey, RoutingStrategies.Tunnel);
    }

    private EditableVideoRowViewModel? Row => DataContext as EditableVideoRowViewModel;

    private void HandleTitleKey(object? sender, KeyEventArgs args)
    {
        if (Row is not { } row || args.KeyModifiers != KeyModifiers.None) return;
        if (args.Key == Key.Enter)
        {
            if (row.SaveTitleCommand.CanExecute(null)) row.SaveTitleCommand.Execute(null);
            else if (row.CanEditTitle && row.IsDirty && string.IsNullOrWhiteSpace(row.TitleDraft))
                row.ErrorMessage = "Enter a title before renaming.";
            args.Handled = true;
        }
        else if (args.Key == Key.Escape && row.ResetTitleCommand.CanExecute(null))
        {
            row.ResetTitleCommand.Execute(null);
            args.Handled = true;
        }
    }
}
