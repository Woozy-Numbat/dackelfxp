using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DackelFxp.App.ViewModels;
using DackelFxp.App.Services;
using DackelFxp.App.Views.Dialogs;
using DackelFxp.Core.Settings;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace DackelFxp.App.Tests;

public sealed class DownloadAddInTests
{
    [AvaloniaFact]
    public async Task EachAddInHasOneDownloadActionAndKeepsManualToolSelection()
    {
        await using var ui = await UiFixture.CreateAsync(configure: services =>
            services.Settings.Current.DownloadAddIns = [new(DownloadAddInKind.SevenZip, ""), new(DownloadAddInKind.Par2, "")]);
        var vm = new SettingsViewModel(ui.Services);
        var window = new SettingsWindow { DataContext = vm };
        window.Show();
        try
        {
            var tabs = window.GetVisualDescendants().OfType<TabControl>().First();
            tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(tab => Equals(tab.Header, "Erweiterungen"));
            foreach (var addIn in vm.DownloadAddIns)
            {
                vm.SelectedDownloadAddIn = addIn;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var buttons = window.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToList();
                Assert.Single(buttons, button => ReferenceEquals(button.Command, vm.DownloadRecommendedToolCommand));
                Assert.Single(buttons, button => ReferenceEquals(button.Command, addIn.FindInstalledToolCommand));
                Assert.Single(buttons, button => ReferenceEquals(button.Command, vm.PickDownloadToolCommand));
                Assert.DoesNotContain(buttons, button => button.Content is "Software herunterladen" or "Herunterladen und entpacken");
            }
        }
        finally { window.Close(); }
    }

    [Theory]
    [InlineData("7zip", (int)ArchivePlatform.Windows, Architecture.X64, "26.06", "7z2606-x64.exe")]
    [InlineData("7zip", (int)ArchivePlatform.Windows, Architecture.Arm64, "26.06", "7z2606-arm64.exe")]
    [InlineData("7zip", (int)ArchivePlatform.MacOS, Architecture.X64, "26.06", "7z2606-mac-x64.tar.xz")]
    [InlineData("7zip", (int)ArchivePlatform.MacOS, Architecture.Arm64, "26.06", "7z2606-mac.tar.xz")]
    [InlineData("par2", (int)ArchivePlatform.Windows, Architecture.X64, "v2.0.0", "par2cmdline-2.0.0-win-x64.zip")]
    [InlineData("par2", (int)ArchivePlatform.Linux, Architecture.Arm64, "v2.0.0", "par2cmdline-2.0.0-linux-arm64.zip")]
    [InlineData("par2", (int)ArchivePlatform.MacOS, Architecture.X64, "v2.0.0", "par2cmdline-2.0.0-macos-amd64.zip")]
    [InlineData("multipar", (int)ArchivePlatform.Windows, Architecture.X64, "v1.3.3.6", "MultiPar1336.zip")]
    public void RecommendsThePublishedAsset(string id, int platform, Architecture cpu, string tag, string expected)
    {
        var tool = id == "7zip" ? ArchiveTool.SevenZip : id == "par2" ? ArchiveTool.Par2Cmdline : ArchiveTool.MultiPar;
        var package = tool.Recommend((ArchivePlatform)platform, cpu);
        Assert.Equal(expected, package!.AssetName(tag));
    }

    [Fact]
    public void DirectDownloadUsesTheUpstreamRepositoryAndRequiresAnExactAsset()
    {
        var tool = ArchiveTool.Par2Cmdline;
        var package = tool.Recommend(ArchivePlatform.Windows, Architecture.X64)!;
        using var release = JsonDocument.Parse("""
            {"tag_name":"v2.0.0","assets":[{"name":"par2cmdline-2.0.0-win-x64.zip","browser_download_url":"https://example.com/other.zip"}]}
            """);
        Assert.Equal("https://github.com/Parchive/par2cmdline/releases/download/v2.0.0/par2cmdline-2.0.0-win-x64.zip",
            tool.GetDownloadUrl(package, release.RootElement));
        var arm64 = tool.Recommend(ArchivePlatform.Windows, Architecture.Arm64)!;
        Assert.Equal(tool.DownloadUrl, tool.GetDownloadUrl(arm64, release.RootElement));
        Assert.Null(package.AssetName("v2.0.0/elsewhere"));
        Assert.Null(ArchiveTool.MultiPar.Recommend(ArchivePlatform.Linux, Architecture.X64));
    }

    [Fact]
    public void Par2CmdlineIsDefaultAndBackendPathsStaySeparate()
    {
        var addIn = new DownloadAddInViewModel(new(DownloadAddInKind.Par2, "par2.exe", MultiParPath: "par2j64.exe"));
        Assert.Equal(Par2Backend.Par2Cmdline, addIn.Backend);
        Assert.Equal("par2.exe", addIn.ToolPath);
        Assert.Equal(ArchiveTool.Par2Cmdline.DownloadUrl, addIn.DownloadUrl);
        Assert.Equal(OperatingSystem.IsWindows(), addIn.ShowPar2Backend);

        addIn.Backend = Par2Backend.MultiPar;
        Assert.Equal(OperatingSystem.IsWindows() ? "par2j64.exe" : "par2.exe", addIn.ToolPath);
        Assert.Equal((OperatingSystem.IsWindows() ? ArchiveTool.MultiPar : ArchiveTool.Par2Cmdline).DownloadUrl, addIn.DownloadUrl);
        Assert.Equal("par2.exe", addIn.ToSettings().ToolPath);
        Assert.Equal("par2j64.exe", addIn.ToSettings().MultiParPath);
        addIn.Backend = Par2Backend.Par2Cmdline;
        Assert.Equal("par2.exe", addIn.ToolPath);
    }

    [Fact]
    public void DetectionChecksOnlyKnownAbsoluteToolPaths()
    {
        var root = Path.GetTempPath();
        var expected = Path.Combine(root, "MultiPar", "par2j.exe");
        var checkedPaths = new List<string>();
        var found = ArchiveTool.MultiPar.FindInstalled(windows: true, ["relative", root], path =>
        {
            checkedPaths.Add(path);
            return path == expected;
        });
        Assert.Equal([Path.Combine(root, "MultiPar", "par2j64.exe"), expected], checkedPaths);
        Assert.Equal(expected, found);
        Assert.Null(ArchiveTool.MultiPar.FindInstalled(windows: false, [root], _ => true));
    }

    [Fact]
    public void RegisteredSevenZipCanBeFoundInACustomFolder()
    {
        var customFolder = Path.Combine(Path.GetTempPath(), "Utilities", "Archive tools");
        var staleFolder = Path.Combine(Path.GetTempPath(), "Removed 7-Zip");
        var executable = Path.Combine(customFolder, "7z.exe");
        var checkedPaths = new List<string>();
        var found = ArchiveTool.SevenZip.FindInWindowsFolders(
            [null, "relative", @"\\server\share", "//server/share", staleFolder, customFolder],
            path =>
            {
                checkedPaths.Add(path);
                return path == executable;
            });

        Assert.Equal(executable, found);
        Assert.Equal([Path.Combine(staleFolder, "7z.exe"), executable], checkedPaths);
    }

    [Fact]
    public async Task ChoosingAnUnpackedPar2FolderFillsThePathWithoutEnablingTheAddIn()
    {
        var folder = Directory.CreateTempSubdirectory("dackel-par2-").FullName;
        var executable = Path.Combine(folder, "par2.exe");
        try
        {
            var addIn = new DownloadAddInViewModel(new(DownloadAddInKind.Par2, "", Enabled: false));
            Assert.False(await addIn.SetPar2ToolFromFolderAsync(folder));
            Assert.Empty(addIn.ToolPath!);

            File.WriteAllBytes(executable, []);
            Assert.True(await addIn.SetPar2ToolFromFolderAsync(folder));
            Assert.Equal(executable, addIn.ToSettings().ToolPath);
            Assert.False(addIn.Enabled);
        }
        finally
        {
            File.Delete(executable);
            Directory.Delete(folder);
        }
    }

    [Fact]
    public async Task Par2DetectionKeepsTheBackendChoiceAndFillsEachPathSeparately()
    {
        var par2Folder = Path.Combine(Path.GetTempPath(), "Custom PAR2 folder");
        var multiParFolder = Path.Combine(Path.GetTempPath(), "Custom MultiPar folder");
        var par2 = Path.Combine(par2Folder, "par2.exe");
        var multiPar = Path.Combine(multiParFolder, "par2j.exe");
        var addIn = new DownloadAddInViewModel(new(DownloadAddInKind.Par2, "", Enabled: false));

        await Task.WhenAll(
            addIn.FillToolPathIfEmptyAsync(() => ArchiveTool.Par2Cmdline.FindInWindowsFolders([par2Folder], path => path == par2)),
            addIn.FillToolPathIfEmptyAsync(() => ArchiveTool.MultiPar.FindInWindowsFolders([multiParFolder], path => path == multiPar),
                forMultiPar: true));

        Assert.Equal(Par2Backend.Par2Cmdline, addIn.Backend);
        Assert.Equal(par2, addIn.ToolPath);
        Assert.Equal(multiPar, addIn.ToSettings().MultiParPath);
        Assert.False(addIn.Enabled);
    }

    [Fact]
    public async Task AutomaticDetectionFillsAnEmptyPathAndKeepsTheAddInDisabled()
    {
        var addIn = new DownloadAddInViewModel(new(DownloadAddInKind.SevenZip, "", Enabled: false));
        await addIn.FillToolPathIfEmptyAsync(() => null);
        Assert.Equal("", addIn.ToolPath);

        var installed = Path.Combine(Path.GetTempPath(), "7-Zip", "7z.exe");
        await addIn.FillToolPathIfEmptyAsync(() => installed);
        Assert.Equal(installed, addIn.ToolPath);
        Assert.False(addIn.Enabled);

        addIn.ToolPath = "manually-selected";
        await addIn.FillToolPathIfEmptyAsync(() => installed);
        Assert.Equal("manually-selected", addIn.ToolPath);
        Assert.False(addIn.Enabled);
    }

    [Fact]
    public async Task DetectionLeavesTheConfiguredPathAndEnabledStateAlone()
    {
        var addIn = new DownloadAddInViewModel(new(DownloadAddInKind.SevenZip, "previous", Enabled: false));
        await addIn.FindInstalledToolCommand.ExecuteAsync(null);
        Assert.True(addIn.DetectionComplete);
        Assert.Equal("previous", addIn.ToolPath);
        Assert.False(addIn.Enabled);
        if (addIn.DetectedToolPath is { } candidate)
        {
            Assert.True(Path.IsPathFullyQualified(candidate));
            addIn.UseDetectedToolCommand.Execute(null);
            Assert.Equal(candidate, addIn.ToolPath);
            Assert.False(addIn.Enabled);
        }
    }

    [Theory]
    [InlineData("""{"version":1,"id":"7zip"}""", DownloadAddInKind.SevenZip)]
    [InlineData("""{"version":1,"id":"par2"}""", DownloadAddInKind.Par2)]
    [InlineData("""{"version":1,"id":"unknown"}""", null)]
    [InlineData("""{"version":2,"id":"7zip"}""", null)]
    [InlineData("""{"version":1,"id":"7zip","toolPath":"different.exe"}""", null)]
    public void PackageCanSelectOnlyAKnownAdapter(string manifest, DownloadAddInKind? expected)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, manifest);
            Assert.Equal(expected, DownloadAddInOption.ReadPackage(file)?.Kind);
        }
        finally { File.Delete(file); }
    }
}
