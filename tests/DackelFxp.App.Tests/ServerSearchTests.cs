using DackelFxp.App.ViewModels;
using DackelFxp.Core.Browsing;
using Avalonia.Headless.XUnit;

namespace DackelFxp.App.Tests;

public sealed class ServerSearchTests
{
    [AvaloniaFact]
    public async Task RecursiveSearchUsesOneListingWhenTheFtpServerSupportsIt()
    {
        await using var ui = await UiFixture.CreateAsync(server => server.RecursiveListReply =
            ".:\r\ndrwxr-xr-x 1 owner group 0 Jan 1 2024 child\r\n./child:\r\n-rw-r--r-- 1 owner group 10 Jan 1 2024 song.mp3\r\n");
        var remote = Assert.IsType<RemoteBrowser>(ui.Vm.Left.Browser);
        var before = ui.Server.ReceivedCommands.Count;
        var listing = await remote.ListRecursivelyAsync("/incoming", TestContext.Current.CancellationToken);
        Assert.Contains(listing.Entries, entry => entry.Path == "/incoming/child/song.mp3");
        Assert.Equal(["LIST -alR"], ui.Server.ReceivedCommands.Skip(before).Where(command =>
            command.StartsWith("LIST", StringComparison.Ordinal) || command.StartsWith("MLSD", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(".rar", "/nested/Archive.RAR")]
    [InlineData("*.zip", "/different/Music.zip")]
    [InlineData("arch .RAR", "/nested/Archive.RAR")]
    [InlineData("usIc", "/different/Music.zip")]
    public void SearchesAllIndexedSubfoldersByNameExtensionOrPattern(string query, string match)
    {
        var model = new RecursiveListingViewModel(new([
            new("/nested/Archive.RAR", false, 1, null), new("/different/Music.zip", false, 8, null),
            new("/different/Archive.rar.old", false, 1, null),
        ], false)) { Search = query };
        Assert.Equal(match, Assert.Single(model.Results).Path);
    }

    [Fact]
    public async Task ShowsSavedResultsWhileRefreshingAndReplacesDeletedMatches()
    {
        var live = new TaskCompletionSource<RecursiveListingResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = new RecursiveListingViewModel("/incoming", true, (root, _) =>
        {
            Assert.Equal("/", root);
            return live.Task;
        }, _ => Task.FromResult<IndexedSearch?>(new("/", new([new("/deleted.rar", false, 1, null)], false))),
            (_, _, _) => Task.CompletedTask);
        var scan = model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("/deleted.rar", Assert.Single(model.Results).Path);
        live.SetResult(new([new("/new.rar", false, 2, null)], false));
        await scan;
        Assert.Equal("/new.rar", Assert.Single(model.Results).Path);
    }
}
