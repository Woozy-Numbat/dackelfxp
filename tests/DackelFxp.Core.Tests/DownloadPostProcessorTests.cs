using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DackelFxp.Core.Connections;
using DackelFxp.Core.Infrastructure;
using DackelFxp.Core.Queue;
using DackelFxp.Core.Settings;
using DackelFxp.Core.Sites;
using DackelFxp.Core.Tools;
using DackelFxp.Ftp;
using DackelFxp.Ftp.Tests;

namespace DackelFxp.Core.Tests;

public sealed class DownloadPostProcessorTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("dackel-post-download-").FullName;
    private static readonly string? SevenZip = Environment.GetEnvironmentVariable("DACKELFXP_TEST_7ZIP");
    private static readonly string? Par2 = Environment.GetEnvironmentVariable("DACKELFXP_TEST_PAR2");
    private static readonly string? MultiPar = Environment.GetEnvironmentVariable("DACKELFXP_TEST_MULTIPAR");
    public static bool HasSevenZip => DownloadPostProcessor.IsToolPath(SevenZip);
    public static bool HasArchiveTools => HasSevenZip && DownloadPostProcessor.IsToolPath(Par2);
    public static bool HasMultiParAndSevenZip => OperatingSystem.IsWindows() && HasSevenZip && DownloadPostProcessor.IsToolPath(MultiPar);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void PreservesEnabledStateAndToolPathsWhenUpgradingPreview12()
    {
        var paths = new AppPaths(_root);
        var store = new SettingsStore(paths);
        store.Load();
        Assert.Empty(store.Current.DownloadAddIns);

        var zip = Path.Combine(_root, "7z.exe");
        var par2 = Path.Combine(_root, "par2.exe");
        Json.Save(paths.SettingsFile, new { ExtractAfterDownload = true, SevenZipPath = zip, RepairAfterDownload = false, Par2Path = par2, TransferSlots = 7 });
        store.Load();
        Assert.Equal(7, store.Current.TransferSlots);
        Assert.Equal([new(DownloadAddInKind.SevenZip, zip), new(DownloadAddInKind.Par2, par2, Enabled: false)], store.Current.DownloadAddIns);
        Assert.Equal(Par2Backend.Par2Cmdline, store.Current.DownloadAddIns[1].Par2Backend);
        store.Save();
        Assert.DoesNotContain("sevenZipPath", File.ReadAllText(paths.SettingsFile));

        store.Current.DownloadAddIns.Clear();
        store.Save();
        store.Load();
        Assert.Empty(store.Current.DownloadAddIns);
    }

    [Fact]
    public async Task DisabledAddInDoesNotInvokeItsTool()
    {
        var path = Path.Combine(_root, "archive.zip");
        File.WriteAllText(path, "test");
        var settings = new AppSettings { DownloadAddIns = [new(DownloadAddInKind.SevenZip, "missing", Enabled: false)] };
        await DownloadPostProcessor.RunAsync(_root, [path], settings, (_, _) => Assert.Fail("Disabled add-in ran"), Ct);
    }

    [Theory]
    [InlineData("subfolder/data.txt", "")]
    [InlineData("日本語.txt", "")]
    public void AcceptsRegularArchiveMembers(string path, string extra)
    {
        Assert.True(DownloadPostProcessor.SafeArchiveListing($"Path = {path}\r\nSize = 42\r\n{extra}"));
    }

    [Theory]
    [InlineData("../outside.txt", "")]
    [InlineData("subfolder/../../outside.txt", "")]
    [InlineData("C:/outside.txt", "")]
    [InlineData("aux.txt", "")]
    [InlineData("file.txt:stream", "")]
    [InlineData("unsafe-link", "\r\nSymbolic Link = target")]
    [InlineData("unsafe-link", "\r\nAttributes = A lrwxrwxrwx")]
    [InlineData("unsafe-link", "\r\nHard Link = target")]
    public void RejectsUnsafeArchiveMembers(string path, string extra)
    {
        Assert.False(DownloadPostProcessor.SafeArchiveListing($"Path = {path}\r\nSize = 42{extra}\r\n"));
    }

    [Theory]
    [InlineData("payload.7z.001", true)]
    [InlineData("../outside.zip", false)]
    [InlineData("unsafe\\name.txt", false)]
    public void ChecksParityMemberNamesBeforeRunningTheTool(string name, bool safe)
    {
        var path = Path.Combine(_root, "set.par2");
        File.WriteAllBytes(path, ParityNamePacket(name, unicode: false));
        if (safe) Assert.Equal([name], DownloadPostProcessor.ReadParityMembers([path], Ct));
        else Assert.Throws<InvalidDataException>(() => DownloadPostProcessor.ReadParityMembers([path], Ct));
    }

    [Theory]
    [InlineData("日本語.txt", true)]
    [InlineData("different.txt", false)]
    [InlineData("../outside.txt", false)]
    public void MultiParRequiresUnicodeNamesToMatchValidatedDescriptions(string name, bool safe)
    {
        var path = Path.Combine(_root, "set.par2");
        File.WriteAllBytes(path, [.. ParityNamePacket("日本語.txt", unicode: false), .. ParityNamePacket(name, unicode: true)]);
        if (safe) Assert.Equal([name], DownloadPostProcessor.ReadParityMembers([path], Ct, checkUnicodeNames: true));
        else Assert.Throws<InvalidDataException>(() => DownloadPostProcessor.ReadParityMembers([path], Ct, checkUnicodeNames: true));
    }

    private static byte[] ParityNamePacket(string name, bool unicode)
    {
        var filename = (unicode ? Encoding.Unicode : Encoding.UTF8).GetBytes(name);
        var offset = unicode ? 80 : 120;
        var packet = new byte[offset + (filename.Length + 3) / 4 * 4];
        "PAR2\0PKT"u8.CopyTo(packet);
        BinaryPrimitives.WriteInt64LittleEndian(packet.AsSpan(8), packet.Length);
        (unicode ? "PAR 2.0\0UniFileN"u8 : "PAR 2.0\0FileDesc"u8).CopyTo(packet.AsSpan(48));
        filename.CopyTo(packet, offset);
        return packet;
    }

    [Fact(SkipUnless = nameof(HasSevenZip), Skip = "Set DACKELFXP_TEST_7ZIP to the installed 7-Zip executable.")]
    public async Task IncompleteSplitArchiveIsNotPublished()
    {
        var (volumes, _) = await CreateSplitArchiveAsync(_root);
        var lastVolume = volumes[^1];
        File.Delete(lastVolume);
        var errors = new List<string>();
        await DownloadPostProcessor.RunAsync(_root, volumes[..^1],
            new AppSettings { DownloadAddIns = [new(DownloadAddInKind.SevenZip, SevenZip!)] },
            (message, error) => { if (error) errors.Add(message); }, Ct);
        Assert.NotEmpty(errors);
        Assert.False(Directory.Exists(Path.Combine(_root, "test.7z.extracted")));
        Assert.Empty(Directory.GetDirectories(_root, ".dackelfxp-*"));
    }

    [Fact(SkipUnless = nameof(HasArchiveTools), Skip = "Set DACKELFXP_TEST_7ZIP and DACKELFXP_TEST_PAR2 to the installed executables.")]
    public Task QueueRepairsAndExtractsAfterAllSplitPartsFinish() =>
        VerifyQueueRepairAsync(new(DownloadAddInKind.Par2, Par2!));

    [Fact(SkipUnless = nameof(HasMultiParAndSevenZip), Skip = "On Windows set DACKELFXP_TEST_7ZIP and DACKELFXP_TEST_MULTIPAR.")]
    public Task QueueRepairsAndExtractsThroughMultiPar() =>
        VerifyQueueRepairAsync(new(DownloadAddInKind.Par2, "", Par2Backend: Par2Backend.MultiPar, MultiParPath: MultiPar));

    private async Task VerifyQueueRepairAsync(DownloadAddIn par2)
    {
        var fixture = Directory.CreateDirectory(Path.Combine(_root, "fixture")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(_root, "my downloads")).FullName;
        var (volumes, expected) = await CreateSplitArchiveAsync(fixture);
        var index = Path.Combine(fixture, "test.par2");
        await RunToolAsync(par2.ExecutablePath, fixture, par2.UsesMultiPar ?
            ["c", "/uo", "/ss4096", "/rn12", "/d" + fixture, index, .. volumes] :
            ["c", "-s4096", "-c12", index, .. volumes]);
        var first = Path.GetFileName(volumes[0]);
        var damaged = File.ReadAllBytes(volumes[0]);
        damaged[128] ^= 1;

        await using var server = new FakeFtpServer();
        var paths = new AppPaths(Path.Combine(_root, "config"));
        var sites = new SiteStore(paths);
        sites.Load();
        var site = new Site
        {
            Name = "src", Host = "127.0.0.1", Port = server.Port, User = "u", Password = "p",
            MaxConnections = 3, TlsMode = FtpTlsMode.None,
        };
        sites.AddOrUpdate(site);
        var settings = new SettingsStore(paths);
        settings.Current.TransferSlots = 3;
        settings.Current.RemoveFinishedItems = true;
        settings.Current.DownloadAddIns = [new(DownloadAddInKind.SevenZip, SevenZip!), par2];

        await using var connections = new ConnectionManager(sites, settings, new RejectCertificates());
        var queue = new TransferQueue();
        await using var engine = new TransferEngine(queue, connections, sites, settings);
        var messages = new ConcurrentQueue<(string Message, bool Error)>();
        engine.PostDownloadMessage += (message, error) => messages.Enqueue((message, error));
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.QueueCompleted += () => done.TrySetResult();
        foreach (var path in volumes.Concat(Directory.GetFiles(fixture, "*.par2")).Reverse())
        {
            var name = Path.GetFileName(path);
            var bytes = name == first ? damaged : File.ReadAllBytes(path);
            server.Files["/" + name] = bytes;
            queue.Add([new QueueItem
            {
                Kind = TransferKind.Download, Size = bytes.Length,
                Source = new(site.Id, "/" + name, site.Name),
                Target = new(null, Path.Combine(target, name)),
            }]);
        }
        engine.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Empty(queue.Snapshot());
        Assert.True(messages.All(entry => !entry.Error), string.Join(Environment.NewLine, messages.Select(entry => entry.Message)));
        Assert.Contains(messages, entry => entry.Message.Contains(par2.UsesMultiPar ? "[MultiPar]" : "[par2cmdline]"));
        Assert.Equal(damaged, File.ReadAllBytes(Path.Combine(target, first)));
        Assert.Equal(File.ReadAllBytes(volumes[0]), File.ReadAllBytes(Path.Combine(target, "test.repaired", first)));
        Assert.Equal(expected, File.ReadAllBytes(Path.Combine(target, "test.7z.extracted", "payload.bin")));
    }

    private static async Task<(string[] Volumes, byte[] Payload)> CreateSplitArchiveAsync(string folder)
    {
        var path = Path.Combine(folder, "payload.bin");
        var payload = new byte[200_000];
        new Random(42).NextBytes(payload);
        File.WriteAllBytes(path, payload);
        await RunToolAsync(SevenZip!, folder, ["a", "-t7z", "-mx0", "-v64k", Path.Combine(folder, "test.7z"), path]);
        var volumes = Directory.GetFiles(folder, "test.7z.*").Order(StringComparer.Ordinal).ToArray();
        Assert.True(volumes.Length >= 3);
        return (volumes, payload);
    }

    private static async Task RunToolAsync(string tool, string folder, string[] arguments)
    {
        var start = new ProcessStartInfo(tool)
        {
            WorkingDirectory = folder, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(Ct);
        var errors = process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        Assert.True(process.ExitCode == 0, (await output) + (await errors));
    }

    private sealed class RejectCertificates : ICertificatePrompt
    {
        public Task<CertificateDecision> AskAsync(Site site, X509Certificate2 certificate, SslPolicyErrors errors) =>
            Task.FromResult(CertificateDecision.Reject);
    }
}
