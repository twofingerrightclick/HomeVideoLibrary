using HomeVideoLibrary.Desktop;
using Xunit;

namespace HomeVideoLibrary.Tests;

public sealed class FileManagerTests
{
    [Fact]
    public void ExplorerIsGivenAPathWithSpacesQuotedOnItsOwn() =>
        Assert.Equal(@"/select,""C:\Users\Ann Lee\Home Videos\tape 1.mkv""",
            FileManager.ExplorerSelection(@"C:\Users\Ann Lee\Home Videos\tape 1.mkv"));
}
