using Xunit;
using Xunit.Abstractions;

[assembly: TestCollectionOrderer("HomeVideoLibrary.Tests.LongestFirstCollectionOrderer", "HomeVideoLibrary.Tests")]

namespace HomeVideoLibrary.Tests;

/// <summary>Schedules media- and catalog-heavy test collections first so long classes never start late in the tail.</summary>
public sealed class LongestFirstCollectionOrderer : ITestCollectionOrderer
{
    public IEnumerable<ITestCollection> OrderTestCollections(IEnumerable<ITestCollection> testCollections) =>
        testCollections.OrderBy(Priority).ThenBy(collection => collection.DisplayName, StringComparer.Ordinal);

    private static int Priority(ITestCollection collection)
    {
        var name = collection.DisplayName;
        if (name.Contains("ClipEditing", StringComparison.Ordinal) && !name.Contains("ViewModel", StringComparison.Ordinal)) return 0;
        if (name.Contains("MediaRegression", StringComparison.Ordinal)) return 1;
        if (name.Contains("Import", StringComparison.Ordinal) && !name.Contains("FolderImport", StringComparison.Ordinal)) return 2;
        if (name.Contains("Metadata", StringComparison.Ordinal)) return 3;
        if (name.Contains("HoverStripStore", StringComparison.Ordinal) || name.Contains("MediaValidator", StringComparison.Ordinal)) return 4;
        if (name.Contains("LibraryModel", StringComparison.Ordinal) || name.Contains("LibrarySelection", StringComparison.Ordinal)) return 5;
        if (name.Contains("Trash", StringComparison.Ordinal) || name.Contains("VideoRemover", StringComparison.Ordinal)
            || name.Contains("CatalogMigration", StringComparison.Ordinal) || name.Contains("EditorNavigation", StringComparison.Ordinal)) return 6;
        return 7;
    }
}
