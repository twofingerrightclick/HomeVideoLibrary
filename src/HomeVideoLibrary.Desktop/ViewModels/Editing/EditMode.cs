namespace HomeVideoLibrary.Desktop.ViewModels.Editing;

/// <summary>What the EDIT tab does to the open video. Trim and remove share the in/out range.</summary>
public enum EditMode
{
    /// <summary>Keep the range; drop everything outside it.</summary>
    Trim,

    /// <summary>Drop the range; join what is before and after it.</summary>
    Remove,

    /// <summary>Make two videos, divided at the playhead.</summary>
    Split,
}
