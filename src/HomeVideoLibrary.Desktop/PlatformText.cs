namespace HomeVideoLibrary.Desktop;

/// <summary>Words that differ by platform: what holds deleted files, and how the command key is written.</summary>
public static class PlatformText
{
    private static readonly bool Windows = OperatingSystem.IsWindows();
    private static readonly string CommandKey = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";

    /// <summary>"the Trash" or "the Recycle Bin", for use in a sentence.</summary>
    public static string TheTrash { get; } = Windows ? "the Recycle Bin" : "the Trash";
    /// <summary>"to Trash" or "to the Recycle Bin", for titles and commands.</summary>
    public static string ToTrash { get; } = Windows ? "to the Recycle Bin" : "to Trash";
    public static string MoveToTrash { get; } = "Move " + ToTrash;
    /// <summary>The key caption as a verb: "TRASH" or "RECYCLE".</summary>
    public static string TrashKey { get; } = Windows ? "RECYCLE" : "TRASH";
    public static string MoveToTrashKey { get; } = Windows ? "MOVE TO RECYCLE BIN" : "MOVE TO TRASH";
    public static string InTrashLegend { get; } = Windows ? "IN RECYCLE BIN" : "IN TRASH";

    public static string MoveSelectedTip { get; } =
        $"Move the selected videos to {TheTrash} ({(OperatingSystem.IsMacOS() ? "⌘⌫" : "Ctrl+Delete")})";
    public static string MoveVideoTip { get; } = $"Move this video to {TheTrash}";
    public static string MoveOriginalsTip { get; } = $"Move the checked original clips to {TheTrash} (asks to confirm)";
    public static string SaveTip { get; } = $"Save changes into the video file ({CommandKey}S)";
    public static string DetailsTip { get; } = $"Show or hide details ({CommandKey}\\)";
    public static string StackedShelfHint { get; } = $"Click to play · check, {SelectClick} or Shift-click to select";
    public static string UprightShelfHint { get; } = $"Click to take a tape out, again to play · check, {SelectClick} or Shift-click to select";

    private static string SelectClick => OperatingSystem.IsMacOS() ? "⌘-" : "Ctrl-";
}
