using DackelFxp.Core.Browsing;
using DackelFxp.Core.Infrastructure;
using DackelFxp.Core.Sites;

namespace DackelFxp.Core.Tests;

public sealed class RemoteSearchTests
{
    [Fact]
    public void ParsesRecursiveSectionsAndFallsBackWhenServerIgnoresTheFlag()
    {
        string[] rows = [
            ".:",
            "drwxr-xr-x 1 owner group 0 Jan 1 2024 archives",
            "./archives:",
            "-rw-r--r-- 1 owner group 100 Jan 1 2024 film.part1.rar",
        ];
        var result = RecursiveListing.ParseRecursiveReply("/site", rows, default, false, TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal("/site/archives/film.part1.rar", result.Entries.Last().Path);
        Assert.Null(RecursiveListing.ParseRecursiveReply("/site", rows[1..2], default, false, TestContext.Current.CancellationToken));
        Assert.Null(RecursiveListing.ParseRecursiveReply("/site", [.. rows[..2], "/other:"], default, false, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReloadsLastCompleteIndexAndReplacesDeletedEntriesOnRefresh()
    {
        var root = Directory.CreateTempSubdirectory("dackel-index-").FullName;
        try
        {
            var paths = new AppPaths(root);
            var store = new SiteStore(paths);
            store.Load();
            var site = new Site { Host = "fixture.example", User = "user" };
            var ct = TestContext.Current.CancellationToken;
            var index = new RemoteSearchIndex(paths, store);
            await index.SaveAsync(site, "/", new([new("/deleted.rar", false, 1, null)], false), ct);
            var reopened = new RemoteSearchIndex(paths, store);
            Assert.Equal("/deleted.rar", Assert.Single((await reopened.LoadAsync(site, ct))!.Listing.Entries).Path);
            Assert.DoesNotContain("deleted.rar", File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(root, "search-index")))));
            await reopened.SaveAsync(site, "/", new([new("/added.zip", false, 2, null)], false), ct);
            await reopened.SaveAsync(site, "/", new([], true), ct);
            Assert.Equal("/added.zip", Assert.Single((await reopened.LoadAsync(site, ct))!.Listing.Entries).Path);
            site.Host = "other.example";
            Assert.Null(await reopened.LoadAsync(site, ct));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
