using System.IO.Compression;
using System.Security.Cryptography;
using DackelFxp.App.Services;

namespace DackelFxp.App.Tests;

public sealed class PortableToolInstallerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("dackel-portable-tool-").FullName;
    private readonly string _executable = OperatingSystem.IsWindows() ? "par2.exe" : "par2";
    private static readonly string? SevenZipFixture = Environment.GetEnvironmentVariable("DACKELFXP_TEST_7ZIP_ARCHIVE");
    public static bool HasSevenZipFixture => File.Exists(SevenZipFixture);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task InstallsCheckedArchiveWithoutOverwritingAnExistingVersion()
    {
        await using var archive = MakeZip(_executable);
        var original = Directory.CreateDirectory(Path.Combine(_root, "2.0.0")).FullName;
        File.WriteAllText(Path.Combine(original, _executable), "existing");
        var installed = await PortableToolInstaller.InstallArchiveAsync(ArchiveTool.Par2Cmdline, Asset(archive), archive, _root, Ct);
        Assert.Equal(Path.Combine(_root, "2.0.0-2", _executable), installed);
        Assert.Equal("mock executable", File.ReadAllText(installed));
        Assert.Equal("existing", File.ReadAllText(Path.Combine(original, _executable)));
        Assert.Empty(Directory.GetDirectories(_root, ".dackelfxp-*"));
    }

    [Fact]
    public async Task RejectsWrongChecksumAndCleansUp()
    {
        await using var archive = MakeZip(_executable);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PortableToolInstaller.InstallArchiveAsync(ArchiveTool.Par2Cmdline, Asset(archive) with { Sha256 = new string('0', 64) },
                archive, _root, Ct));
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task RejectsArchivePathOutsideStaging()
    {
        await using var archive = MakeZip(_executable, "../outside.txt");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PortableToolInstaller.InstallArchiveAsync(ArchiveTool.Par2Cmdline, Asset(archive), archive, _root, Ct));
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact(SkipUnless = nameof(HasSevenZipFixture), Skip = "Set DACKELFXP_TEST_7ZIP_ARCHIVE to the official 26.06 Linux x64 tarball.")]
    public async Task UnpacksOfficialSevenZipTarball()
    {
        await using var archive = File.OpenRead(SevenZipFixture!);
        var tool = ArchiveTool.SevenZip with { WindowsExecutables = ["7zz"] };
        var asset = new ArchiveAsset("7z2606-linux-x64.tar.xz", "26.06", "",
            "2b539cf067b2ad48e1baa5093dbaa8818b73542d1222a0ffde9dc5f2922ea62e");
        var executable = await PortableToolInstaller.InstallArchiveAsync(tool, asset, archive, _root, Ct);
        Assert.Equal("7zz", Path.GetFileName(executable));
        Assert.True(new FileInfo(executable).Length > 0);
    }

    private static ArchiveAsset Asset(MemoryStream archive) =>
        new("fixture.zip", "2.0.0", "", Convert.ToHexString(SHA256.HashData(archive.ToArray())));

    private static MemoryStream MakeZip(params string[] paths)
    {
        var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var path in paths)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write("mock executable");
            }
        }
        output.Position = 0;
        return output;
    }
}
