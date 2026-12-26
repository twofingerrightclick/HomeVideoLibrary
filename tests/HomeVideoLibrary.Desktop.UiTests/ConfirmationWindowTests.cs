using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HomeVideoLibrary.Desktop.ViewModels;
using HomeVideoLibrary.Desktop.Views;
using Xunit;

namespace HomeVideoLibrary.Desktop.UiTests;

public sealed class ConfirmationWindowTests
{
    private static readonly Confirmation Question = new("MOVE TO TRASH", "Move 2 videos to Trash?", ["first · 1 GB · in Holidays", "second · 2 GB"],
        "MOVE TO TRASH");

    [AvaloniaTheory]
    [InlineData(Key.Escape)]
    [InlineData(Key.Enter)]
    public void EnterAndEscapeBothKeepTheVideos(Key key)
    {
        var (answer, prompt) = Ask();

        // The dialog is not a headless input root, so the key is raised on it directly.
        prompt.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = prompt });
        Dispatcher.UIThread.RunJobs();

        Assert.True(answer.IsCompleted);
        Assert.False(answer.Result);
    }

    [AvaloniaFact]
    public void TheDialogListsTheVideosAndOnlyItsNamedKeyAgrees()
    {
        var (answer, prompt) = Ask();

        var lines = prompt.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToArray();
        Assert.Contains("Move 2 videos to Trash?", lines);
        Assert.Contains("first · 1 GB · in Holidays", lines);
        var keys = prompt.GetVisualDescendants().OfType<Button>().ToArray();
        Assert.True(Assert.Single(keys, key => key.IsDefault).IsCancel);
        Assert.Equal("CANCEL", keys.Single(key => key.IsDefault).Content);

        keys.Single(key => Equals(key.Content, "MOVE TO TRASH")).Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.True(answer.Result);
    }

    [AvaloniaFact]
    public void AQuestionAskedFromADialogBelongsToThatDialog()
    {
        var main = new Window();
        main.Show();
        var settings = new Window();
        _ = settings.ShowDialog(main);
        var interaction = new WindowInteraction(() => main);

        // The second question must not attach to the first one's closed window.
        for (var round = 0; round < 2; round++)
        {
            var answer = interaction.ConfirmAsync(Question);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(settings.OwnedWindows).Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(answer.Result);
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFoundLibraryCanBeOpenedAndCreatingAnotherIsOfferedOnlyWhenAllowed(bool canCreateAnother)
    {
        var owner = new Window();
        owner.Show();
        var answer = new WindowInteraction(() => owner).AskExistingLibraryAsync("/Movies/HomeVideoLibrary", canCreateAnother);
        Dispatcher.UIThread.RunJobs();
        var prompt = Assert.Single(owner.OwnedWindows);
        var keys = prompt.GetVisualDescendants().OfType<Button>().ToArray();

        Assert.Equal(canCreateAnother, keys.Any(key => Equals(key.Content, "CREATE ANOTHER")));
        keys.Single(key => Equals(key.Content, canCreateAnother ? "CREATE ANOTHER" : "OPEN IT")).Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(canCreateAnother ? ExistingLibraryChoice.CreateAnother : ExistingLibraryChoice.Open, answer.Result);
    }

    private static (Task<bool> Answer, Window Prompt) Ask()
    {
        var owner = new Window();
        owner.Show();
        var answer = new WindowInteraction(() => owner).ConfirmAsync(Question);
        Dispatcher.UIThread.RunJobs();
        return (answer, Assert.Single(owner.OwnedWindows));
    }
}
