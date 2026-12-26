using HomeVideoLibrary.Core;
using HomeVideoLibrary.Desktop.ViewModels;
using HomeVideoLibrary.Infrastructure;
using Xunit;
using static HomeVideoLibrary.Tests.TestLibrary;

namespace HomeVideoLibrary.Tests;

public sealed class FirstRunTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hvl-firstrun-" + Guid.NewGuid().ToString("N"));
    private readonly FakeMatroska _files = new();
    private readonly FakeInteraction _interaction = new();
    private readonly List<MainWindowViewModel> _opened = [];
    private LibrarySettings Settings => new(Path.Combine(_root, "settings.json"));

    private string Folder(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private MainWindowViewModel NewViewModel()
    {
        var viewModel = new MainWindowViewModel(new MainWindowDependencies
        {
            Interaction = _interaction,
            Settings = Settings,
            CreateServices = _ => new LibraryServices(_files, new UnusedMetadata()),
            FindUnavailableTools = _ => Task.FromResult<IReadOnlyList<string>>([]),
            SweepScratch = (_, _) => Task.CompletedTask,
            Post = action => action(),
        });
        _opened.Add(viewModel);
        return viewModel;
    }

    private async Task<MainWindowViewModel> LaunchAsync(string? savedRoot = null)
    {
        if (savedRoot is not null) await Settings.SaveRootAsync(savedRoot);
        var viewModel = NewViewModel();
        await viewModel.RestoreLibraryAsync();
        await viewModel.Settings.RefreshIndexAsync(); // Waits for the refresh an open started.
        return viewModel;
    }

    /// <summary>Picks <paramref name="folder"/> in CREATE LIBRARY and returns the opened library's folder.</summary>
    private async Task<string> CreateAsync(MainWindowViewModel viewModel, string folder)
    {
        _interaction.Folder = folder;
        await viewModel.Settings.CreateLibraryCommand.ExecuteAsync();
        await viewModel.Settings.RefreshIndexAsync();
        Assert.True(viewModel.HasLibrary, viewModel.Status);
        Assert.Equal("Choose where to create your library", _interaction.FolderTitles[^1]);
        return viewModel.Settings.LibraryRoot;
    }

    /// <summary>Picks <paramref name="folder"/> in OPEN LIBRARY.</summary>
    private async Task<MainWindowViewModel> OpenAsync(string folder)
    {
        var viewModel = await LaunchAsync();
        _interaction.Folder = folder;
        await viewModel.Settings.ChooseFolderCommand.ExecuteAsync();
        await viewModel.Settings.RefreshIndexAsync();
        return viewModel;
    }

    private static void AssertNoLibraryOpen(MainWindowViewModel viewModel)
    {
        Assert.False(viewModel.HasLibrary);
        Assert.True(viewModel.Shelf.IsEmpty);
        Assert.True(viewModel.Settings.CreateLibraryCommand.CanExecute(null));
        Assert.True(viewModel.Settings.ChooseFolderCommand.CanExecute(null));
        Assert.False(viewModel.Import.ImportCommand.CanExecute(null));
        Assert.False(viewModel.Albums.CreateCommand.CanExecute(null));
        Assert.False(viewModel.Settings.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public async Task WithoutASavedLibraryTheShelfOffersToCreateOrOpenOne()
    {
        var viewModel = await LaunchAsync();

        AssertNoLibraryOpen(viewModel);
        Assert.Equal("A home for your home videos", viewModel.EmptyTitle);
        Assert.Contains("Create a library folder", viewModel.EmptyMessage);
    }

    [Fact]
    public async Task AnUnavailableSavedLibraryIsNamedAndNotRecreated()
    {
        var missing = Path.Combine(_root, "Unplugged", "HomeVideoLibrary");

        var viewModel = await LaunchAsync(missing);

        AssertNoLibraryOpen(viewModel);
        Assert.Equal("Library not found", viewModel.EmptyTitle);
        Assert.Contains($"“{missing}” could not be found", viewModel.EmptyMessage);
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public async Task ASavedLibraryThatFailsToOpenIsNamedAndTheStatusSaysWhy()
    {
        var root = Path.Combine(_root, "Held");
        await CreateCatalogAsync(root);
        using var held = LibraryLock.TryAcquire(new LibraryPaths(root));

        var viewModel = await LaunchAsync(root);

        AssertNoLibraryOpen(viewModel);
        Assert.Equal("Library could not be opened", viewModel.EmptyTitle);
        Assert.Contains($"“{root}” could not be opened", viewModel.EmptyMessage);
        Assert.Contains("open in another", viewModel.Status);
    }

    [Fact]
    public async Task CreateMakesAHomeVideoLibraryFolderInTheChosenOneAndOpensIt()
    {
        var parent = Folder("Movies");
        var viewModel = await LaunchAsync();

        var opened = await CreateAsync(viewModel, parent);

        var expected = Path.Combine(parent, "HomeVideoLibrary");
        Assert.Equal(expected, opened);
        Assert.True(LibraryFolder.IsLibrary(expected));
        Assert.Equal(expected, await Settings.LoadRootAsync());
        Assert.True(viewModel.Import.ImportCommand.CanExecute(null));
        Assert.Equal("Your collection starts here", viewModel.EmptyTitle);
    }

    [Fact]
    public async Task CreateOpensAnExistingHomeVideoLibraryInTheChosenFolder()
    {
        var parent = Folder("Movies");
        var catalog = await CreateCatalogAsync(Path.Combine(parent, "HomeVideoLibrary"));
        await AddVideoAsync(catalog, "birthday");
        var viewModel = await LaunchAsync();
        _interaction.ExistingChoice = ExistingLibraryChoice.Open;

        Assert.Equal(catalog.Paths.RootDirectory, await CreateAsync(viewModel, parent));
        Assert.Equal(1, viewModel.TotalCount);
    }

    [Fact]
    public async Task CreateNeverMixesIntoAnUnrelatedHomeVideoLibraryFolder()
    {
        var parent = Folder("Movies");
        var unrelated = Folder(Path.Combine("Movies", "HomeVideoLibrary"));
        await File.WriteAllTextAsync(Path.Combine(unrelated, "notes.txt"), "not a library");
        var viewModel = await LaunchAsync();

        Assert.Equal(Path.Combine(parent, "HomeVideoLibrary 2"), await CreateAsync(viewModel, parent));
        Assert.False(LibraryFolder.IsLibrary(unrelated));
        Assert.Equal(["notes.txt"], Directory.EnumerateFileSystemEntries(unrelated).Select(Path.GetFileName));
    }

    [Fact]
    public async Task CreateUsesAChosenFolderNamedHomeVideoLibraryInsteadOfNestingOne()
    {
        var chosen = Folder("HomeVideoLibrary");
        var viewModel = await LaunchAsync();

        Assert.Equal(chosen, await CreateAsync(viewModel, chosen));
        Assert.False(Directory.Exists(Path.Combine(chosen, "HomeVideoLibrary")));
    }

    [Fact]
    public async Task CreateInALibraryOffersOnlyToOpenIt()
    {
        var chosen = Folder("Existing library");
        await CreateCatalogAsync(chosen);
        var viewModel = await LaunchAsync();
        _interaction.ExistingChoice = ExistingLibraryChoice.Open;

        Assert.Equal(chosen, await CreateAsync(viewModel, chosen));
        Assert.Equal((chosen, false), Assert.Single(_interaction.ExistingAsked));
    }

    [Fact]
    public async Task CreateAnotherLeavesTheOpenLibraryAndMakesASecondOne()
    {
        var parent = Folder("Movies");
        var viewModel = await LaunchAsync();
        var first = await CreateAsync(viewModel, parent);
        _interaction.ExistingChoice = ExistingLibraryChoice.CreateAnother;

        var second = await CreateAsync(viewModel, parent);

        Assert.Equal(Path.Combine(parent, "HomeVideoLibrary 2"), second);
        Assert.Equal((first, true), Assert.Single(_interaction.ExistingAsked));
        Assert.True(LibraryFolder.IsLibrary(first));
    }

    [Fact]
    public async Task CancellingWhenALibraryIsFoundChangesNothing()
    {
        var parent = Folder("Movies");
        await CreateCatalogAsync(Path.Combine(parent, "HomeVideoLibrary"));
        var viewModel = await LaunchAsync();
        _interaction.Folder = parent;

        await viewModel.Settings.CreateLibraryCommand.ExecuteAsync();
        await viewModel.Settings.ChooseFolderCommand.ExecuteAsync();

        AssertNoLibraryOpen(viewModel);
        Assert.Equal([true, false], _interaction.ExistingAsked.Select(asked => asked.CanCreateAnother));
        Assert.Equal("HomeVideoLibrary", Path.GetFileName(Assert.Single(Directory.GetDirectories(parent))));
    }

    [Fact]
    public async Task OpenOpensAChosenLibraryWithoutAsking()
    {
        var chosen = Folder("Family videos");
        await CreateCatalogAsync(chosen);

        var viewModel = await OpenAsync(chosen);

        Assert.True(viewModel.HasLibrary, viewModel.Status);
        Assert.Equal(chosen, viewModel.Settings.LibraryRoot);
        Assert.Empty(_interaction.Confirmations);
        Assert.Empty(_interaction.ExistingAsked);
    }

    [Fact]
    public async Task OpenFindsTheLibraryInsideTheChosenFolder()
    {
        var parent = Folder("Movies");
        var catalog = await CreateCatalogAsync(Path.Combine(parent, "HomeVideoLibrary"));
        _interaction.ExistingChoice = ExistingLibraryChoice.Open;

        var viewModel = await OpenAsync(parent);

        Assert.Equal(catalog.Paths.RootDirectory, viewModel.Settings.LibraryRoot);
        Assert.Equal((catalog.Paths.RootDirectory, false), Assert.Single(_interaction.ExistingAsked));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenAsksBeforeCreatingALibraryWhereThereIsNone(bool agree)
    {
        var chosen = Folder("Documents");
        await File.WriteAllTextAsync(Path.Combine(chosen, "notes.txt"), "not a library");
        _interaction.ConfirmAnswers.Enqueue(agree);

        var viewModel = await OpenAsync(chosen);

        var root = Path.Combine(chosen, "HomeVideoLibrary");
        var question = Assert.Single(_interaction.Confirmations);
        Assert.Contains(root, question.Message);
        Assert.False(question.IsDestructive);
        Assert.Equal(agree, viewModel.HasLibrary);
        Assert.Equal(agree, LibraryFolder.IsLibrary(root));
        Assert.False(LibraryFolder.IsLibrary(chosen));
        if (!agree) Assert.Equal(["notes.txt"], Directory.EnumerateFileSystemEntries(chosen).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("notes.txt", false)]
    [InlineData("HomeVideoLibrary/library.sqlite3", true)]
    public async Task CreateNeverUsesAFolderInUseEvenWhenItIsNamedHomeVideoLibrary(string content, bool isLibrary)
    {
        var chosen = Folder("HomeVideoLibrary");
        if (isLibrary) await CreateCatalogAsync(Path.Combine(chosen, "HomeVideoLibrary"));
        else await File.WriteAllTextAsync(Path.Combine(chosen, content), "not a library");
        var viewModel = await LaunchAsync();
        _interaction.ExistingChoice = ExistingLibraryChoice.CreateAnother;

        Assert.Equal(Path.Combine(chosen, isLibrary ? "HomeVideoLibrary 2" : "HomeVideoLibrary"), await CreateAsync(viewModel, chosen));
        Assert.False(LibraryFolder.IsLibrary(chosen));
    }

    [Fact]
    public async Task AFolderInsideALibraryOnlyOffersThatLibrary()
    {
        var library = await CreateCatalogAsync(Folder("Family videos"));
        var viewModel = await LaunchAsync();
        _interaction.Folder = library.Paths.VideosDirectory;

        await viewModel.Settings.ChooseFolderCommand.ExecuteAsync();
        await viewModel.Settings.CreateLibraryCommand.ExecuteAsync();

        var asked = (library.Paths.RootDirectory, false);
        Assert.Equal([asked, asked], _interaction.ExistingAsked);
        AssertNoLibraryOpen(viewModel);
        Assert.Empty(Directory.EnumerateFileSystemEntries(library.Paths.VideosDirectory));
    }

    [Fact]
    public async Task SeveralLibrariesInsideAreNamedInsteadOfGuessing()
    {
        var parent = Folder("Movies");
        await CreateCatalogAsync(Path.Combine(parent, "Family videos"));
        await CreateCatalogAsync(Path.Combine(parent, "HomeVideoLibrary 2"));

        var viewModel = await OpenAsync(parent);

        Assert.Contains("“Family videos”, “HomeVideoLibrary 2”", Assert.Single(_interaction.Errors));
        AssertNoLibraryOpen(viewModel);

        await viewModel.Settings.CreateLibraryCommand.ExecuteAsync();
        Assert.Contains("“Family videos”", Assert.Single(_interaction.Confirmations).Message);
        AssertNoLibraryOpen(viewModel);
    }

    [Fact]
    public async Task ReopeningTheOpenLibraryWithATrailingSeparatorIsNotAConflict()
    {
        var root = Folder("Family videos");
        await CreateCatalogAsync(root);
        var viewModel = await OpenAsync(root);

        _interaction.Folder = root + Path.DirectorySeparatorChar;
        await viewModel.Settings.ChooseFolderCommand.ExecuteAsync();

        Assert.Empty(_interaction.Errors);
        Assert.Equal(root, viewModel.Settings.LibraryRoot);
    }

    [Fact]
    public async Task ALibraryThatCannotBeOpenedIsReportedInADialog()
    {
        var root = Folder("Held");
        await CreateCatalogAsync(root);
        using var held = LibraryLock.TryAcquire(new LibraryPaths(root));

        var viewModel = await OpenAsync(root);

        Assert.Contains("open in another", Assert.Single(_interaction.Errors));
        AssertNoLibraryOpen(viewModel);
    }

    [Fact]
    public async Task OpeningALibraryThatIsGoneDoesNotRecreateIt()
    {
        var root = Path.Combine(_root, "Gone");
        var viewModel = await LaunchAsync();

        await viewModel.OpenLibraryAsync(root);

        Assert.Contains("There is no library", viewModel.Status);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task ASavedFolderWithoutItsCatalogIsNotTurnedIntoANewLibrary()
    {
        var root = Folder("Mount point");

        var viewModel = await LaunchAsync(root);

        AssertNoLibraryOpen(viewModel);
        Assert.Equal("Library not found", viewModel.EmptyTitle);
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    [Fact]
    public async Task CancellingThePickerKeepsTheEmptyState()
    {
        var viewModel = await LaunchAsync();
        _interaction.Folder = null;

        await viewModel.Settings.CreateLibraryCommand.ExecuteAsync();

        AssertNoLibraryOpen(viewModel);
    }

    [Fact]
    public void AFolderOnlyTheOsWroteIntoCountsAsEmpty()
    {
        var parent = Folder("Movies");
        File.WriteAllText(Path.Combine(Folder(Path.Combine("Movies", "HomeVideoLibrary")), ".DS_Store"), "");

        Assert.Equal(Path.Combine(parent, "HomeVideoLibrary"), LibraryFolder.ForNewLibrary(parent));
    }

    [Fact]
    public void WhatAFailedCreateLeavesBehindIsReusedButVideosAreNot()
    {
        var root = Folder("HomeVideoLibrary");
        var paths = new LibraryPaths(root);
        LibraryLock.TryAcquire(paths)!.Dispose();
        Directory.CreateDirectory(paths.VideosDirectory);
        Assert.Equal(root, LibraryFolder.ForNewLibrary(root));

        File.WriteAllText(Path.Combine(paths.VideosDirectory, "birthday.mkv"), "a video");
        Assert.Equal(Path.Combine(root, "HomeVideoLibrary"), LibraryFolder.ForNewLibrary(root));
    }

    [Fact]
    public async Task CreateStopsWhenTheFolderFillsUpWhileAsking()
    {
        var chosen = Folder("Documents");
        var root = Path.Combine(chosen, "HomeVideoLibrary");
        var viewModel = await LaunchAsync();
        _interaction.Folder = chosen;
        _interaction.ConfirmAnswers.Enqueue(true);
        _interaction.OnConfirm = () => File.WriteAllText(Path.Combine(Directory.CreateDirectory(root).FullName, "notes.txt"), "mine");

        await viewModel.Settings.ChooseFolderCommand.ExecuteAsync();

        Assert.Contains("in use now", Assert.Single(_interaction.Errors));
        AssertNoLibraryOpen(viewModel);
        Assert.Single(Directory.EnumerateFileSystemEntries(root));
    }

    private sealed class UnusedMetadata : IVideoMetadataService
    {
        public Task<VideoMetadata> ReadAsync(LibraryVideo video, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SaveAsync(LibraryVideo video, VideoMetadata metadata, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<VideoThumbnail> CaptureThumbnailAsync(LibraryVideo video, TimeSpan position, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    public void Dispose()
    {
        foreach (var viewModel in _opened) viewModel.RequestCloseAsync().GetAwaiter().GetResult();
        DeleteDirectory(_root);
        DeleteDirectory(_files.OutputDirectory);
    }
}
