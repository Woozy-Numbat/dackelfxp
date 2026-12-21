using System.Xml;
using DackelFxp.Core.Infrastructure;
using DackelFxp.Core.Sites;
using DackelFxp.Ftp;

namespace DackelFxp.Core.Tests;

public sealed class FlashFxpImportTests
{
    [Fact]
    public void Xml_Export_Decodes_Utf8_And_Imports_Only_Selected_New_Sites()
    {
        var preview = FlashFxpImport.Read(Fixture("Sites-export.ftp"));
        Assert.False(preview.IsSiteFile);
        Assert.Equal(23, preview.Sites.Count);
        Assert.Equal(0, preview.Invalid);
        var unicode = preview.Sites.Single(site => site.Name == "München-Umlaute");
        Assert.Equal("Grüße ／ Slash", unicode.Group);
        Assert.Equal("Jörg", unicode.User);
        Assert.Equal("pässwörd€", unicode.Password);
        Assert.Equal("/pub/übung", unicode.RemotePath);
        Assert.Equal("Zeile 1\nZeile 2 mit = und [Klammern]", unicode.Notes.ReplaceLineEndings("\n"));
        Assert.Equal(SiteLoginType.Anonymous, preview.Sites.Single(site => site.Name == "anonymous").LoginType);

        var root = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new AppPaths(root.FullName);
            var store = new SiteStore(paths);
            store.Load();
            var existing = new Site { Name = "SFTP", Group = "Test/sftp", Password = "existing password" };
            store.AddOrUpdate(existing);
            var sftp = preview.Sites.Single(site => site.Name == "SFTP");
            var implicitTls = preview.Sites.Single(site => site.Name == "testsite2-Implicit");
            Assert.Equal(SiteProtocol.Sftp, sftp.Protocol);
            Assert.Equal((2, 1), store.ImportFlashFxp([sftp, unicode, implicitTls]));
            Assert.DoesNotContain("pässwörd€", File.ReadAllText(paths.SitesFile));
            store.Load();
            Assert.Equal("existing password", store.Find(existing.Id)!.Password);
            Assert.Equal("pässwörd€", store.Sites.Single(site => site.Name == unicode.Name).Password);
            Assert.Equal(FtpTlsMode.Implicit, store.Sites.Single(site => site.Name == implicitTls.Name).TlsMode);
            Assert.Contains("Test", store.Groups);
            Assert.Contains("Test/test2", store.Groups);
            Assert.DoesNotContain("Options", store.Groups);
            Assert.Equal((0, 2), store.ImportFlashFxp([unicode, implicitTls]));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void Native_Sites_Map_Connection_Settings_And_Prompt_For_Passwords()
    {
        var preview = FlashFxpImport.Read(Fixture("Sites.dat"));
        Assert.True(preview.IsSiteFile);
        Assert.Equal(23, preview.Sites.Count);
        Assert.Equal(0, preview.Invalid);
        Site Find(string name) => preview.Sites.Single(site => site.Name == name);

        var retry = Find("opt-retry");
        Assert.Equal(7, retry.RetryCount);
        Assert.Equal(15, retry.RetryDelaySeconds);
        Assert.Equal("SITE IDLE 600\nCWD /pub", retry.LoginCommands);
        Assert.Equal(SiteLoginType.AskPassword, retry.LoginType);
        Assert.Empty(retry.Password);
        var speed = Find("opt-speed-limits");
        Assert.Equal((200, 100), (speed.DownloadLimitKb, speed.UploadLimitKb));
        Assert.True(Find("opt-indirect-fxp").DisableFxp);
        Assert.Equal("windows-1250", Find("opt-encoding-windows-1250").Encoding);
        Assert.Equal("utf-8", Find("opt-encoding-utf8").Encoding);
        Assert.Equal("Grüße ／ Slash", Find("München-Umlaute").Group);
        Assert.Equal(SiteProtocol.Sftp, Find("SFTP").Protocol);
        Assert.Empty(Find("testsite3-explicit-customport-cert").ClientCertificatePath);

        var root = Directory.CreateTempSubdirectory();
        try
        {
            var store = new SiteStore(new AppPaths(root.FullName));
            store.Load();
            store.ImportFlashFxp([retry]);
            Assert.Empty(Assert.Single(store.Sites).LoginCommands);
            retry.Name += " opt in";
            store.ImportFlashFxp([retry], includeLoginCommands: true);
            Assert.Equal(retry.LoginCommands, store.Sites.Single(site => site.Name == retry.Name).LoginCommands);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void Bookmarks_Match_Existing_Sites_By_Name_And_Group_And_Survive_Reload()
    {
        var bookmarks = FlashFxpImport.ReadBookmarks(Fixture("Bookmarks.dat"));
        var entry = Assert.Single(bookmarks.Bookmarks);
        Assert.Equal(0, bookmarks.Invalid);
        Assert.Equal("Grüße ／ Slash", entry.Group);
        Assert.Equal("München-Umlaute", entry.SiteName);
        Assert.Equal("Lesezeichen Ü1", entry.Name);
        Assert.Equal("/pub/incoming", entry.RemotePath);
        Assert.Equal(@"C:\Temp\Bookmarks", entry.LocalPath);

        var root = Directory.CreateTempSubdirectory();
        try
        {
            var store = new SiteStore(new AppPaths(root.FullName));
            store.Load();
            var importedSites = FlashFxpImport.Read(Fixture("Sites-export.ftp")).Sites;
            var imported = importedSites.Single(site => site.Name == entry.SiteName);
            store.ImportFlashFxp([imported]);
            var matched = Assert.Single(store.Sites);
            var other = new Site { Name = entry.SiteName, Group = "Different group" };
            store.AddOrUpdate(other);
            var ambiguous = new Site { Name = "Duplicate", Group = entry.Group };
            store.AddOrUpdate(ambiguous);
            store.AddOrUpdate(new Site { Name = ambiguous.Name, Group = ambiguous.Group });
            var before = matched.Password;
            var selection = new[] { entry, entry with { Name = entry.Name.ToUpperInvariant(), RemotePath = "/unchanged" },
                entry with { SiteName = "Missing" }, entry with { SiteName = ambiguous.Name } };

            Assert.Equal((1, 1, 1, 1), store.ImportFlashFxpBookmarks(selection));
            Assert.Single(matched.Bookmarks);
            store.Load();
            Assert.Equal(before, store.Find(matched.Id)!.Password);
            var bookmark = Assert.Single(store.Find(matched.Id)!.Bookmarks);
            Assert.Equal(entry.RemotePath, bookmark.RemotePath);
            Assert.Equal(entry.LocalPath, bookmark.LocalPath);
            Assert.Empty(store.Find(other.Id)!.Bookmarks);
            Assert.Empty(store.Find(ambiguous.Id)!.Bookmarks);
            Assert.Equal((0, 1, 0, 0), store.ImportFlashFxpBookmarks(bookmarks.Bookmarks));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void Bookmarks_Read_Remote_Only_And_Local_Only_Paths_And_Skip_Invalid_Rows()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "[UTF8/MIXED]\n[Site]\nRemote=/folder=a\nLocal=\u0001C:\\Files\nInvalid=\u0001\nControl=/bad\0path\u0001\n");
            var preview = FlashFxpImport.ReadBookmarks(path);
            Assert.Equal(2, preview.Invalid);
            Assert.Collection(preview.Bookmarks,
                bookmark => Assert.Equal(new FlashFxpBookmark("", "Site", "Remote", "/folder=a", null), bookmark),
                bookmark => Assert.Equal(new FlashFxpBookmark("", "Site", "Local", "", @"C:\Files"), bookmark));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Rejects_Protected_Site_File_And_External_Xml_Entities()
    {
        Assert.Throws<XmlException>(() => FlashFxpImport.Read(Fixture("Sites-password-protected.dat")));
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "sites.ftp");
            File.WriteAllText(path, """
                <!DOCTYPE SITES [<!ENTITY external SYSTEM "file:///should-never-be-read">]>
                <SITES><SITE NAME="Broken"><ADDRESS>&external;</ADDRESS></SITE></SITES>
                """);
            Assert.Throws<XmlException>(() => FlashFxpImport.Read(path));
        }
        finally { root.Delete(recursive: true); }
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", "FlashFXP", name);
}
