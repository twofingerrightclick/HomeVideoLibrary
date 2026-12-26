namespace HomeVideoLibrary.Desktop.ViewModels;

public enum LeaveChoice { Save, Discard, KeepEditing }

/// <summary>What to do about a library found where the user chose a folder.</summary>
public enum ExistingLibraryChoice { Open, CreateAnother, Cancel }

/// <summary>Files chosen in a picker: local paths, and how many picked items had no local path.</summary>
public sealed record PickedFiles(IReadOnlyList<string> Paths, int Unavailable)
{
    public static PickedFiles None { get; } = new([], 0);
}

/// <summary>A yes-or-no question before something the user may not have meant. Declining is the default answer: Enter, Esc and closing
/// the window all decline.</summary>
/// <param name="Details">One line per affected item, listed under the message.</param>
/// <param name="ConfirmLabel">The key that agrees, naming the action ("MOVE TO TRASH").</param>
/// <param name="IsDestructive">Whether agreeing destroys something, so its key is drawn as a warning.</param>
public sealed record Confirmation(string Title, string Message, IReadOnlyList<string> Details, string ConfirmLabel,
    bool IsDestructive = true);

/// <summary>Modal UI a view model awaits: questions, pickers and the settings window. The app shows them as real
/// windows, so they appear above the native video surface; tests answer them directly.</summary>
public interface IInteraction
{
    /// <summary>Asks what to do with unsaved changes to <paramref name="title"/> before leaving it.</summary>
    /// <param name="cannotSave">Why the changes cannot be saved now, or null. When set, the prompt says so and offers no
    /// save.</param>
    Task<LeaveChoice> AskLeaveAsync(string title, string? cannotSave);

    Task ShowErrorAsync(string title, string message);

    /// <summary>Asks <paramref name="confirmation"/>; true only when the user chose its confirm key.</summary>
    Task<bool> ConfirmAsync(Confirmation confirmation);

    /// <summary>Says that <paramref name="library"/> is already a library and asks whether to open it.</summary>
    /// <param name="canCreateAnother">Whether to also offer creating a separate library beside it.</param>
    Task<ExistingLibraryChoice> AskExistingLibraryAsync(string library, bool canCreateAnother);

    /// <summary>Asks for video files to import; <see cref="PickedFiles.None"/> when cancelled.</summary>
    Task<PickedFiles> PickVideosAsync();

    /// <summary>Asks for a folder; null when cancelled or not a local folder.</summary>
    Task<string?> PickFolderAsync(string title);

    /// <summary>Shows the settings window until the user closes it.</summary>
    Task ShowSettingsAsync(SettingsViewModel settings);
}
