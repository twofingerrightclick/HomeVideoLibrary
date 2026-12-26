using HomeVideoLibrary.Infrastructure;
using Xunit;

namespace HomeVideoLibrary.Tests;

public sealed class LibrarySettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hvl-settings-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("")]
    [InlineData("{\"LibraryRoot\":")]
    [InlineData("not json")]
    [InlineData("{\"LibraryRoot\":\"\"}")]
    public async Task EmptyOrCorruptSettingsMeanNoSavedLibrary(string content)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "settings.json");
        await File.WriteAllTextAsync(path, content);
        Assert.Null(await new LibrarySettings(path).LoadRootAsync());
    }

    [Fact]
    public async Task TapesStandUprightUntilAnotherLayoutIsSaved()
    {
        // Settings written before the layout could be chosen.
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "settings.json");
        await File.WriteAllTextAsync(path, "{\"LibraryRoot\":\"/videos\",\"SoundEffects\":true}");
        var settings = new LibrarySettings(path);
        Assert.Equal(ShelfLayout.Upright, await settings.LoadShelfLayoutAsync());

        await settings.SaveShelfLayoutAsync(ShelfLayout.Stacked);
        Assert.Equal(ShelfLayout.Stacked, await new LibrarySettings(path).LoadShelfLayoutAsync());
    }

    [Fact]
    public async Task SavingOneSettingKeepsTheOthers()
    {
        var settings = new LibrarySettings(Path.Combine(_root, "settings.json"));
        await settings.SaveSoundEffectsAsync(true);
        await settings.SaveShelfLayoutAsync(ShelfLayout.Stacked);
        await settings.SaveRootAsync(_root);
        Assert.Equal(ShelfLayout.Stacked, await settings.LoadShelfLayoutAsync());
        Assert.True(await settings.LoadSoundEffectsAsync());
        Assert.Equal(Path.GetFullPath(_root), await settings.LoadRootAsync());

        await settings.SaveSoundEffectsAsync(false);
        Assert.Equal(Path.GetFullPath(_root), await settings.LoadRootAsync());
        Assert.False(await new LibrarySettings(Path.Combine(_root, "settings.json")).LoadSoundEffectsAsync());
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
}
