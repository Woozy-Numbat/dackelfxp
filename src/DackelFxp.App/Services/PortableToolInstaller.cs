using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using DackelFxp.Core.Browsing;
using DackelFxp.Ftp;

namespace DackelFxp.App.Services;

internal static class PortableToolInstaller
{
    private const long DownloadLimit = 16 * 1024 * 1024;
    private const long ExtractLimit = 64 * 1024 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false });

    internal static async Task<string> InstallAsync(ArchiveTool tool, ArchiveAsset asset, CancellationToken ct)
    {
        if (asset.Sha256 is null) throw new InvalidDataException("The publisher did not supply a SHA-256 checksum.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        using var response = await DownloadAsync(new Uri(asset.Url), token).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        return await InstallArchiveAsync(tool, asset, stream, tool.SuggestedFolder, token).ConfigureAwait(false);
    }

    private static async Task<HttpResponseMessage> DownloadAsync(Uri uri, CancellationToken ct)
    {
        for (var redirect = 0; redirect < 5; redirect++)
        {
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0 ||
                uri.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException("Unexpected download host.");
            var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    uri = new Uri(uri, location);
                    continue;
                }
                response.EnsureSuccessStatusCode();
            }
        }
        throw new HttpRequestException("Too many download redirects.");
    }

    internal static async Task<string> InstallArchiveAsync(ArchiveTool tool, ArchiveAsset asset, Stream download,
        string folder, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(folder) || !EntryName.IsSafeLocal(asset.Version, windows: true))
            throw new InvalidDataException("Invalid installation path.");
        folder = Path.GetFullPath(folder);
        var root = Directory.CreateDirectory(folder);
        if ((root.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The installation folder is a link.");
        var stage = Path.Combine(folder, ".dackelfxp-" + Guid.NewGuid().ToString("N"));
        var content = Directory.CreateDirectory(Path.Combine(stage, "content")).FullName;
        try
        {
            var path = Path.Combine(stage, "download");
            await using (var archive = File.Create(path))
                await CopyLimitedAsync(download, archive, DownloadLimit, ct).ConfigureAwait(false);
            await using (var archive = File.OpenRead(path))
            {
                var checksum = Convert.ToHexString(await SHA256.HashDataAsync(archive, ct).ConfigureAwait(false));
                if (!checksum.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Lang.T("Die SHA-256-Prüfsumme stimmt nicht überein.", "The SHA-256 checksum does not match."));
                archive.Position = 0;
                if (asset.Name.EndsWith(".zip", StringComparison.Ordinal))
                    await ExtractZipAsync(archive, content, ct).ConfigureAwait(false);
                else if (asset.Name.EndsWith(".tar.xz", StringComparison.Ordinal) && tool.WindowsFolder == ArchiveTool.SevenZip.WindowsFolder)
                    await ExtractSevenZipBinaryAsync(path, content, ct).ConfigureAwait(false);
                else throw new InvalidDataException("Unsupported portable archive.");
            }

            var files = Directory.GetFiles(content, "*", SearchOption.AllDirectories);
            var names = OperatingSystem.IsWindows() ? tool.WindowsExecutables : tool.UnixExecutables;
            var executable = names.SelectMany(name => files.Where(file =>
                Path.GetFileName(file).Equals(name, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
                .FirstOrDefault() ?? throw new InvalidDataException("The expected executable was not found.");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            ct.ThrowIfCancellationRequested();
            var destination = Path.Combine(folder, asset.Version);
            for (var copy = 2; Directory.Exists(destination) || File.Exists(destination); copy++)
                destination = Path.Combine(folder, $"{asset.Version}-{copy}");
            Directory.Move(content, destination);
            return Path.Combine(destination, Path.GetRelativePath(content, executable));
        }
        finally
        {
            if (EntryName.IsInside(folder, stage))
            {
                try { Directory.Delete(stage, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static async Task ExtractZipAsync(Stream archive, string folder, CancellationToken ct)
    {
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > 2048) throw new InvalidDataException("Too many files in the archive.");
        var remaining = ExtractLimit;
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var type = (entry.ExternalAttributes >> 16) & 0xf000;
            if (type is not (0 or 0x4000 or 0x8000) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("The archive contains a link or special file.");
            if (type == 0x4000 || entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')) continue;
            if (entry.Length > remaining) throw new InvalidDataException("The archive is too large.");
            await using var input = entry.Open();
            remaining -= await ExtractFileAsync(input, folder, entry.FullName, entry.Length, ct).ConfigureAwait(false);
        }
    }

    private static async Task ExtractSevenZipBinaryAsync(string archive, string folder, CancellationToken ct)
    {
        var tar = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "tar.exe") :
            File.Exists("/usr/bin/tar") ? "/usr/bin/tar" : "/bin/tar";
        if (!File.Exists(tar))
            throw new FileNotFoundException(Lang.T("Das Systemprogramm tar fehlt. Verwende die offizielle Downloadseite.",
                "The system tar tool is unavailable. Use the official download page."));
        // Extract only the named executable to stdout. The archive supplies no destination paths.
        var options = new ProcessStartInfo(tar)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(tar)!,
        };
        options.Environment.Remove("TAR_OPTIONS");
        options.Environment.Remove("XZ_OPT");
        options.Environment.Remove("XZ_DEFAULTS");
        if (!OperatingSystem.IsWindows()) options.Environment["PATH"] = "/usr/bin:/bin";
        options.ArgumentList.Add("-xOf");
        options.ArgumentList.Add(archive);
        options.ArgumentList.Add("7zz");
        using var process = Process.Start(options) ?? throw new IOException("Could not start the system tar tool.");
        var errors = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await using var output = File.Create(Path.Combine(folder, "7zz"));
            var length = await CopyLimitedAsync(process.StandardOutput.BaseStream, output, ExtractLimit, ct).ConfigureAwait(false);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var error = await errors.ConfigureAwait(false);
            if (process.ExitCode != 0 || length == 0) throw new InvalidDataException($"tar: {error.Trim()}");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task<long> ExtractFileAsync(Stream input, string folder, string name, long length, CancellationToken ct)
    {
        name = name.Replace('\\', '/');
        while (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
        var parts = name.Split('/');
        if (!parts.All(part => EntryName.IsSafeLocal(part, windows: true)))
            throw new InvalidDataException("The archive contains an unsafe path.");
        var path = Path.Combine(folder, Path.Combine(parts));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
        return await CopyLimitedAsync(input, output, length, ct).ConfigureAwait(false);
    }

    private static async Task<long> CopyLimitedAsync(Stream source, Stream target, long limit, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        long length = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
        {
            length += read;
            if (length > limit) throw new InvalidDataException("The archive exceeds the size limit.");
            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
        return length;
    }
}
