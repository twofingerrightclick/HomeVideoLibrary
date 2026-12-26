using HomeVideoLibrary.Core;

namespace HomeVideoLibrary.Infrastructure;

/// <summary>Recognizes library folders and picks where a new library goes.</summary>
public static class LibraryFolder
{
    public const string DefaultName = "HomeVideoLibrary";

    /// <summary>Files the OS writes into folders a user merely looked at; they do not make a folder non-empty.</summary>
    private static readonly HashSet<string> OsLitter = new(StringComparer.OrdinalIgnoreCase) { ".DS_Store", "Thumbs.db", "desktop.ini" };

    /// <summary>Whether <paramref name="folder"/> holds a library, that is, its catalog database.</summary>
    public static bool IsLibrary(string folder) => File.Exists(new LibraryPaths(folder).DatabasePath);

    /// <summary>The library <paramref name="folder"/> belongs to: itself, or the library whose <c>Videos</c> or
    /// <c>.cache</c> folder it is or is in. Null when there is none.</summary>
    public static string? FindOwner(string folder)
    {
        folder = new LibraryPaths(folder).RootDirectory;
        if (IsLibrary(folder)) return folder;
        for (var inner = folder; Path.GetDirectoryName(inner) is { } parent; inner = parent)
        {
            var paths = new LibraryPaths(parent);
            if ((IsSame(inner, paths.VideosDirectory) || IsSame(inner, paths.CacheDirectory)) && IsLibrary(parent)) return parent;
        }
        return null;
    }

    /// <summary>The libraries directly inside <paramref name="folder"/>, by name.</summary>
    public static IReadOnlyList<string> FindInside(string folder)
    {
        folder = new LibraryPaths(folder).RootDirectory;
        return Directory.Exists(folder)
            ? [.. Directory.EnumerateDirectories(folder, "*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true })
                .Where(IsLibrary).Order(StringComparer.OrdinalIgnoreCase)]
            : [];
    }

    /// <summary>The folder for a new library created in <paramref name="chosen"/>: <paramref name="chosen"/> itself when it is
    /// empty and named <see cref="DefaultName"/>; otherwise the first of <c>HomeVideoLibrary</c>, <c>HomeVideoLibrary 2</c>, …
    /// in it that is empty or absent, so a library never mixes into a folder in use.</summary>
    /// <exception cref="InvalidOperationException"><paramref name="chosen"/> belongs to a library (see
    /// <see cref="FindOwner"/>).</exception>
    public static string ForNewLibrary(string chosen)
    {
        chosen = new LibraryPaths(chosen).RootDirectory;
        if (FindOwner(chosen) is { } library) throw new InvalidOperationException($"“{library}” is already a library.");
        if (string.Equals(Path.GetFileName(chosen), DefaultName, StringComparison.OrdinalIgnoreCase) && IsFree(chosen)) return chosen;
        for (var number = 1; ; number++)
        {
            var candidate = Path.Combine(chosen, number == 1 ? DefaultName : $"{DefaultName} {number}");
            if (IsFree(candidate)) return candidate;
        }
    }

    private static bool IsSame(string first, string second) =>
        string.Equals(first, second, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a new library may use <paramref name="folder"/>: it is absent, or holds nothing but OS litter and what
    /// a failed attempt to create a library leaves behind (a lock file and an empty <c>Videos</c>).</summary>
    public static bool IsFree(string folder)
    {
        if (!Path.Exists(folder)) return true;
        if (!Directory.Exists(folder)) return false;
        var paths = new LibraryPaths(folder);
        return Holds(folder, entry => IsSame(entry, paths.VideosDirectory) && Directory.Exists(entry) && Holds(entry, _ => false)
            || IsSame(entry, paths.CacheDirectory) && Directory.Exists(entry) && Holds(entry, file => Path.GetFileName(file) == LibraryLock.FileName));
    }

    /// <summary>Whether every entry of <paramref name="folder"/> is OS litter or <paramref name="allowed"/>.</summary>
    private static bool Holds(string folder, Func<string, bool> allowed) =>
        Directory.EnumerateFileSystemEntries(new LibraryPaths(folder).RootDirectory).All(entry => OsLitter.Contains(Path.GetFileName(entry)) || allowed(entry));
}
