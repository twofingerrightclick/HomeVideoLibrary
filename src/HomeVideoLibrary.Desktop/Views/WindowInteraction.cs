using Avalonia.Controls;
using Avalonia.Platform.Storage;
using HomeVideoLibrary.Desktop.ViewModels;
using HomeVideoLibrary.Infrastructure;

namespace HomeVideoLibrary.Desktop.Views;

/// <summary>The app's <see cref="IInteraction"/>: modal windows and platform pickers over the main window.</summary>
public sealed class WindowInteraction(Func<Window?> owner) : IInteraction
{
    private static readonly FilePickerFileType VideoFiles = new("Videos")
    {
        Patterns = VideoCandidates.Extensions.Select(extension => "*" + extension).ToArray(),
        MimeTypes = ["video/*"],
        AppleUniformTypeIdentifiers = ["public.movie"],
    };

    /// <summary>The window to ask over: the innermost open dialog (a question asked from Settings belongs above Settings),
    /// or the main window.</summary>
    private Window? Owner
    {
        get
        {
            var window = owner();
            while (window?.OwnedWindows.LastOrDefault(owned => owned.IsDialog && owned.IsVisible) is { } dialog) window = dialog;
            return window;
        }
    }

    public Task<LeaveChoice> AskLeaveAsync(string title, string? cannotSave)
    {
        if (Owner is not { } window) return Task.FromResult(LeaveChoice.KeepEditing);
        var message = $"“{title}” has changes that are not saved in the video file yet.";
        var keys = new List<PromptWindow<LeaveChoice>.Option>
        {
            new("KEEP EDITING", LeaveChoice.KeepEditing, IsDefault: cannotSave is not null, IsCancel: true),
            new("DISCARD", LeaveChoice.Discard, "destructive"),
        };
        if (cannotSave is null) keys.Add(new("SAVE AND LEAVE", LeaveChoice.Save, "primary", IsDefault: true));
        else message += $" They cannot be saved now. {cannotSave}";
        return new PromptWindow<LeaveChoice>("UNSAVED CHANGES", message, LeaveChoice.KeepEditing, keys).AskAsync(window);
    }

    public Task ShowErrorAsync(string title, string message) => Owner is { } window
        ? new PromptWindow<bool>(title, message, true, [new("OK", true, "primary", IsDefault: true, IsCancel: true)]).AskAsync(window)
        : Task.CompletedTask;

    public Task<bool> ConfirmAsync(Confirmation confirmation) => Owner is { } window
        ? new PromptWindow<bool>(confirmation.Title, confirmation.Message, false,
            [
                new("CANCEL", false, IsDefault: true, IsCancel: true),
                new(confirmation.ConfirmLabel, true, confirmation.IsDestructive ? "destructive" : "primary"),
            ], confirmation.Details).AskAsync(window)
        : Task.FromResult(false);

    public Task<ExistingLibraryChoice> AskExistingLibraryAsync(string library, bool canCreateAnother)
    {
        if (Owner is not { } window) return Task.FromResult(ExistingLibraryChoice.Cancel);
        var keys = new List<PromptWindow<ExistingLibraryChoice>.Option> { new("CANCEL", ExistingLibraryChoice.Cancel, IsCancel: true) };
        if (canCreateAnother) keys.Add(new("CREATE ANOTHER", ExistingLibraryChoice.CreateAnother));
        keys.Add(new("OPEN IT", ExistingLibraryChoice.Open, "primary", IsDefault: true));
        var message = $"There is already a library at “{library}”." +
            (canCreateAnother ? " Open it, or create a separate one beside it?" : " Open it?");
        return new PromptWindow<ExistingLibraryChoice>("LIBRARY FOUND", message, ExistingLibraryChoice.Cancel, keys).AskAsync(window);
    }

    public async Task<PickedFiles> PickVideosAsync()
    {
        if (Owner is not { } window) return PickedFiles.None;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import videos into your library", AllowMultiple = true, FileTypeFilter = [VideoFiles, FilePickerFileTypes.All],
        });
        var paths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
        return new PickedFiles(paths, files.Count - paths.Length);
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        if (Owner is not { } window) return null;
        var folders = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    public Task ShowSettingsAsync(SettingsViewModel settings) => Owner is { } window
        ? new SettingsWindow { DataContext = settings }.ShowDialog(window)
        : Task.CompletedTask;
}
