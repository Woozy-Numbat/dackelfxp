using DackelFxp.Core.Tools;
using Microsoft.Win32;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DackelFxp.App.Services;

internal enum ArchivePlatform { Windows, Linux, MacOS, Other }

internal sealed record ArchiveAsset(string Name, string Version, string Url, string? Sha256);

internal sealed record ArchivePackage(string Platform, string FilePattern)
{
    internal bool IsPortable => FilePattern.EndsWith(".zip", StringComparison.Ordinal) ||
        FilePattern.EndsWith(".tar.xz", StringComparison.Ordinal);
    internal string DisplayName => FilePattern.Replace("{version}", "<version>").Replace("{digits}", "<version>");

    internal string? AssetName(string tag)
    {
        var version = tag.TrimStart('v');
        if (!Regex.IsMatch(version, @"\A[0-9]{1,3}(\.[0-9]{1,3}){1,3}\z")) return null;
        return FilePattern.Replace("{version}", version).Replace("{digits}", version.Replace(".", ""));
    }
}

internal sealed record ArchiveTool(string DownloadUrl, string Repository, string WindowsFolder, string[] WindowsExecutables, string[] UnixExecutables)
{
    private const string WindowsUninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    internal static readonly ArchiveTool SevenZip = new("https://www.7-zip.org/download.html", "ip7z/7zip", "7-Zip", ["7z.exe"], ["7zz", "7z"]);
    internal static readonly ArchiveTool Par2Cmdline = new("https://github.com/Parchive/par2cmdline/releases/latest",
        "Parchive/par2cmdline", "par2cmdline", ["par2.exe"], ["par2"]);
    internal static readonly ArchiveTool MultiPar = new("https://github.com/Yutaka-Sawada/MultiPar/releases/latest",
        "Yutaka-Sawada/MultiPar", "MultiPar", ["par2j64.exe", "par2j.exe"], []);

    private static readonly HttpClient ReleaseClient = CreateReleaseClient();
    private static HttpClient CreateReleaseClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DackelFXP-AddIns/1.0");
        return client;
    }

    internal static ArchivePlatform CurrentPlatform => OperatingSystem.IsWindows() ? ArchivePlatform.Windows :
        OperatingSystem.IsLinux() ? ArchivePlatform.Linux : OperatingSystem.IsMacOS() ? ArchivePlatform.MacOS : ArchivePlatform.Other;

    internal ArchivePackage? RecommendedPackage => Recommend(CurrentPlatform, RuntimeInformation.OSArchitecture);

    internal ArchivePackage? Recommend(ArchivePlatform os, Architecture arch)
    {
        var cpu = arch switch { Architecture.X64 => "x64", Architecture.Arm64 => "arm64", _ => null };
        if (cpu is null || os == ArchivePlatform.Other) return null;
        var platform = os switch { ArchivePlatform.Windows => "Windows", ArchivePlatform.Linux => "Linux", _ => "macOS" };
        var label = $"{platform} {cpu}";
        if (this == MultiPar)
            return os == ArchivePlatform.Windows && arch == Architecture.X64 ? new(label, "MultiPar{digits}.zip") : null;
        if (this == Par2Cmdline)
        {
            var assetOs = os switch { ArchivePlatform.Windows => "win", ArchivePlatform.Linux => "linux", _ => "macos" };
            var assetCpu = os != ArchivePlatform.Windows && arch == Architecture.X64 ? "amd64" : cpu;
            return new(label, $"par2cmdline-{{version}}-{assetOs}-{assetCpu}.zip");
        }
        return new(label, os switch
        {
            ArchivePlatform.Windows => $"7z{{digits}}-{cpu}.exe",
            ArchivePlatform.Linux => $"7z{{digits}}-linux-{cpu}.tar.xz",
            _ => arch == Architecture.X64 ? "7z{digits}-mac-x64.tar.xz" : "7z{digits}-mac.tar.xz",
        });
    }

    internal async Task<string> GetDownloadUrlAsync(ArchivePackage package, CancellationToken ct)
    {
        try
        {
            return (await GetAssetAsync(package, ct).ConfigureAwait(false))?.Url ?? DownloadUrl;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            return DownloadUrl;
        }
    }

    internal async Task<ArchiveAsset?> GetAssetAsync(ArchivePackage package, CancellationToken ct)
    {
        using var release = await ReleaseClient.GetFromJsonAsync<JsonDocument>(
            $"https://api.github.com/repos/{Repository}/releases/latest", ct).ConfigureAwait(false);
        return release is null ? null : GetAsset(package, release.RootElement);
    }

    internal string GetDownloadUrl(ArchivePackage package, JsonElement release) => GetAsset(package, release)?.Url ?? DownloadUrl;

    internal ArchiveAsset? GetAsset(ArchivePackage package, JsonElement release)
    {
        if (release.ValueKind == JsonValueKind.Object &&
            release.TryGetProperty("tag_name", out var tagValue) && tagValue.ValueKind == JsonValueKind.String &&
            tagValue.GetString() is { } tag && package.AssetName(tag) is { } name &&
            release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object || !asset.TryGetProperty("name", out var assetName) ||
                    assetName.ValueKind != JsonValueKind.String || assetName.GetString() != name) continue;
                var digest = asset.TryGetProperty("digest", out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() : null;
                var sha256 = digest is { Length: 71 } && digest.StartsWith("sha256:", StringComparison.Ordinal) &&
                    digest[7..].All(Uri.IsHexDigit) ? digest[7..] : null;
                return new(name, tag.TrimStart('v'), $"https://github.com/{Repository}/releases/download/{tag}/{name}", sha256);
            }
        }
        return null;
    }

    internal string SuggestedFolder => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(this == SevenZip ? Environment.SpecialFolder.ProgramFiles :
            Environment.SpecialFolder.LocalApplicationData), this == SevenZip ? WindowsFolder : Path.Combine("Programs", WindowsFolder))
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "opt", WindowsFolder);

    internal static string? FindWindowsSevenZip()
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var view in Environment.Is64BitOperatingSystem
                     ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
                     : [RegistryView.Registry32])
        {
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var uninstall = machine.OpenSubKey(WindowsUninstallKey + @"\7-Zip");
                using var settings = machine.OpenSubKey(@"SOFTWARE\7-Zip");
                var installed = SevenZip.FindInWindowsFolders([
                    uninstall?.GetValue("InstallLocation") as string,
                    settings?.GetValue("Path64") as string,
                    settings?.GetValue("Path") as string
                ], IsInstalledExecutable);
                if (installed is not null) return installed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // An inaccessible registry entry still allows detection from the other view or default folders.
            }
        }

        return SevenZip.FindInstalled(true, [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)], IsInstalledExecutable);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private string? FindWindowsPar2()
    {
        if (this == Par2Cmdline)
        {
            try
            {
                var machine = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine);
                var user = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User);
                return FindInWindowsFolders((machine + ";" + user).Split(';')
                    .Select(folder => Environment.ExpandEnvironmentVariables(folder.Trim().Trim('"'))), IsInstalledExecutable);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
            {
                return null;
            }
        }

        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in Environment.Is64BitOperatingSystem
                     ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
                     : [RegistryView.Registry32])
        {
            try
            {
                using var registry = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = registry.OpenSubKey(WindowsUninstallKey);
                if (uninstall is null) continue;
                foreach (var name in uninstall.GetSubKeyNames().Where(name => name.EndsWith("_is1", StringComparison.OrdinalIgnoreCase)))
                {
                    using var entry = uninstall.OpenSubKey(name);
                    var title = entry?.GetValue("DisplayName") as string;
                    if (title is null || (!title.Equals("MultiPar", StringComparison.OrdinalIgnoreCase) &&
                        !title.StartsWith("MultiPar ", StringComparison.OrdinalIgnoreCase)) ||
                        !string.Equals(entry?.GetValue("Publisher") as string, "Yutaka Sawada", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var installed = FindInWindowsFolders([entry?.GetValue("InstallLocation") as string,
                        entry?.GetValue("Inno Setup: App Path") as string], IsInstalledExecutable);
                    if (installed is not null) return installed;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Continue with the other registry views or the standard install folders.
            }
        }
        return null;
    }

    internal string? FindInWindowsFolders(IEnumerable<string?> folders, Func<string, bool> exists)
    {
        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) ||
                folder.StartsWith(@"\\", StringComparison.Ordinal) || folder.StartsWith("//", StringComparison.Ordinal))
                continue;
            foreach (var executable in WindowsExecutables)
            {
                var candidate = Path.Combine(folder, executable);
                if (exists(candidate)) return candidate;
            }
        }
        return null;
    }

    internal string? FindInstalled()
    {
        var windows = OperatingSystem.IsWindows();
        if (OperatingSystem.IsWindows())
        {
            var installed = this == SevenZip ? FindWindowsSevenZip() : FindWindowsPar2();
            if (installed is not null) return installed;
        }
        string[] roots = windows
            ? [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
               Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
               Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")]
            : OperatingSystem.IsMacOS() ? ["/opt/homebrew/bin", "/usr/local/bin", "/opt/local/bin", "/usr/bin", SuggestedFolder]
            : ["/usr/local/bin", "/usr/bin", "/bin", SuggestedFolder];
        return FindInstalled(windows, roots, IsInstalledExecutable);
    }

    private static bool IsInstalledExecutable(string path)
    {
        if (!DownloadPostProcessor.IsToolPath(path)) return false;
        if (OperatingSystem.IsWindows()) return true;
        try
        {
            const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            return (File.GetUnixFileMode(path) & execute) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal string? FindInstalled(bool windows, IEnumerable<string> roots, Func<string, bool> exists)
    {
        // Inspection never starts a candidate or checks the working directory.
        foreach (var root in roots.Where(Path.IsPathFullyQualified).Distinct(
                     windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
        {
            if (windows && root.StartsWith(@"\\", StringComparison.Ordinal)) continue;
            var folder = windows ? Path.Combine(root, WindowsFolder) : root;
            foreach (var executable in windows ? WindowsExecutables : UnixExecutables)
            {
                var candidate = Path.Combine(folder, executable);
                if (exists(candidate)) return candidate;
            }
        }
        return null;
    }
}
