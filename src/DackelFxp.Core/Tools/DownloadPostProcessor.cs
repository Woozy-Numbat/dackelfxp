using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using DackelFxp.Core.Browsing;
using DackelFxp.Core.Settings;
using DackelFxp.Ftp;

namespace DackelFxp.Core.Tools;

/// <summary>Runs local, explicitly configured archive tools after the transfer workers have drained.</summary>
public static partial class DownloadPostProcessor
{
    internal static StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    [GeneratedRegex(@"^(?<set>.+?)\.part(?<part>[0-9]+)\.rar$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RarPart();
    [GeneratedRegex(@"^(?<set>.+\.(?:7z|zip))\.(?<part>[0-9]{3,})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SplitPart();
    [GeneratedRegex(@"^(?<set>.+)\.(?<kind>[rz])[0-9]{2,}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegacyPart();
    [GeneratedRegex(@"\.vol[0-9]+[+-][0-9]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ParityVolume();

    private static (string Set, bool First)? ArchivePart(string name)
    {
        if (RarPart().Match(name) is { Success: true } rar)
            return (rar.Groups["set"].Value + ".rar", int.TryParse(rar.Groups["part"].Value, out var number) && number == 1);
        if (SplitPart().Match(name) is { Success: true } split)
            return (split.Groups["set"].Value, int.TryParse(split.Groups["part"].Value, out var number) && number == 1);
        if (LegacyPart().Match(name) is { Success: true } old)
            return (old.Groups["set"].Value + (old.Groups["kind"].Value.Equals("r", StringComparison.OrdinalIgnoreCase) ? ".rar" : ".zip"), false);
        return Path.GetExtension(name).ToLowerInvariant() is ".rar" or ".zip" or ".7z" ? (name, true) : null;
    }

    private static bool IsParity(string path) => Path.GetExtension(path).Equals(".par2", StringComparison.OrdinalIgnoreCase);
    private static string ParitySet(string path) => ParityVolume().Replace(Path.GetFileNameWithoutExtension(path), "");
    private static bool IsRegular(string path) => File.Exists(path) &&
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) == 0;

    public static bool IsToolPath(string? path) => path is { Length: > 0 } && Path.IsPathFullyQualified(path) &&
        (!OperatingSystem.IsWindows() || Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)) &&
        File.Exists(path);

    public static bool IsAddInToolPath(DownloadAddIn addIn) => IsToolPath(addIn.ExecutablePath) &&
        (!addIn.UsesMultiPar || Path.GetFileName(addIn.ExecutablePath).ToLowerInvariant() is "par2j64.exe" or "par2j.exe");

    internal static async Task RunAsync(string folder, IReadOnlyCollection<string> downloads, AppSettings settings,
        Action<string, bool> log, CancellationToken ct)
    {
        try
        {
            var sevenZip = settings.ActiveDownloadAddIn(DownloadAddInKind.SevenZip)?.ExecutablePath;
            var par2 = settings.ActiveDownloadAddIn(DownloadAddInKind.Par2);
            var archives = downloads.Select(p => ArchivePart(Path.GetFileName(p))?.Set).OfType<string>().ToHashSet(PathComparer);
            var parity = downloads.Where(IsParity).Select(ParitySet).ToHashSet(PathComparer);
            // Recovery files can already exist (for example, when resuming a previously saved queue).
            if (par2 is not null && archives.Count > 0)
                foreach (var set in archives) parity.Add(Path.GetFileNameWithoutExtension(set));
            if ((par2 is null || parity.Count == 0) && (sevenZip is null || archives.Count == 0)) return;

            var files = Directory.EnumerateFiles(folder).Where(IsRegular).ToArray();
            if (par2 is not null)
            {
                foreach (var group in files.Where(IsParity).Where(p => parity.Contains(ParitySet(p))).GroupBy(ParitySet, PathComparer))
                {
                    ct.ThrowIfCancellationRequested();
                    // On error don't extract a batch whose recovery metadata couldn't be verified.
                    await RepairAsync(folder, group.Key, group.ToArray(), par2, sevenZip, archives, log, ct).ConfigureAwait(false);
                }
            }
            if (sevenZip is not null)
                await ExtractSetsAsync(folder, files, archives, sevenZip, log, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsToolFailure(ex))
        {
            log(Lang.T("Nachbearbeitung fehlgeschlagen", "Post-download processing failed") + $" [{folder}]: {ex.Message}", true);
        }
    }

    private static bool IsToolFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or
            Win32Exception or ArgumentException or NotSupportedException;

    private static async Task RepairAsync(string folder, string set, string[] volumes, DownloadAddIn par2, string? sevenZip,
        HashSet<string> archives, Action<string, bool> log, CancellationToken ct)
    {
        if (par2.UsesMultiPar && !IsAddInToolPath(par2))
            throw new FileNotFoundException(Lang.T("Wähle par2j64.exe oder par2j.exe aus MultiPar.", "Choose par2j64.exe or par2j.exe from MultiPar."));
        var toolName = par2.UsesMultiPar ? "MultiPar" : "par2cmdline";
        log(Lang.T("PAR2 wird geprüft", "Verifying PAR2") + $": {set} [{toolName}]", false);
        var work = CreateWorkFolder(folder);
        try
        {
            foreach (var p in volumes) await CopyAsync(p, work, ct).ConfigureAwait(false);
            var stagedVolumes = volumes.Select(p => Path.Combine(work, Path.GetFileName(p))).ToArray();
            var members = ReadParityMembers(stagedVolumes, ct, par2.UsesMultiPar);
            if (members.Count == 0) throw new InvalidDataException($"PAR2: {set}");
            var archiveSets = members.Select(p => ArchivePart(p)?.Set).OfType<string>().ToHashSet(PathComparer);
            foreach (var name in members)
            {
                var input = Path.Combine(folder, name);
                if (IsRegular(input)) await CopyAsync(input, work, ct).ConfigureAwait(false);
            }
            var index = stagedVolumes.FirstOrDefault(p => Path.GetFileNameWithoutExtension(p).Equals(set, StringComparison.OrdinalIgnoreCase))
                ?? stagedVolumes.OrderBy(p => p, PathComparer).First();
            string[] args = par2.UsesMultiPar ?
                ["/uo", "/vs0", "/m1", "/lc2", "/d" + work, index] :
                ["-q", "-m256", "-t2", "-T1", "-B" + work, index];
            var tool = par2.ExecutablePath;
            var check = await RunToolAsync(tool, ["v", .. args], ct).ConfigureAwait(false);
            if (check.ExitCode == 0 || par2.UsesMultiPar && check.ExitCode == MultiParRecoveryFilesIncomplete)
            {
                // Also extract verified sets when only the PAR2 files were downloaded in this batch.
                archives.UnionWith(archiveSets);
                return;
            }
            if (!(par2.UsesMultiPar ? MultiParCanRepair(check.ExitCode) : check.ExitCode == 1))
                check.RequireSuccess(toolName);

            log(Lang.T("PAR2 wird repariert", "Repairing PAR2") + $": {set} [{toolName}]", false);
            var repair = await RunToolAsync(tool, ["r", .. args], ct).ConfigureAwait(false);
            if (par2.UsesMultiPar)
            {
                // MultiPar reports repairs as a nonzero success flag. Verify independently before publishing.
                if ((repair.ExitCode & ~(MultiParRepaired | MultiParRecoveryFilesIncomplete)) != 0)
                    repair.RequireSuccess(toolName);
                var verified = await RunToolAsync(tool, ["v", .. args], ct).ConfigureAwait(false);
                if (verified.ExitCode != MultiParRecoveryFilesIncomplete) verified.RequireSuccess(toolName);
            }
            else repair.RequireSuccess(toolName);
            ct.ThrowIfCancellationRequested();
            var verifiedFiles = members.Select(name => Path.Combine(work, name)).ToArray();
            if (!verifiedFiles.All(IsRegular)) throw new InvalidDataException($"PAR2: {set}");
            var output = CommitDirectory(folder, set + ".repaired", verifiedFiles);
            log(Lang.T("Reparierte Dateien gespeichert", "Repaired files saved") + $": {output}", false);
            archives.ExceptWith(archiveSets);
            if (sevenZip is not null)
                await ExtractSetsAsync(folder, Directory.GetFiles(output), archiveSets, sevenZip, log, ct).ConfigureAwait(false);
        }
        finally { DeleteWorkFolder(work); }
    }

    private const int MultiParRepaired = 16;
    private const int MultiParRecoveryFilesIncomplete = 256;

    private static bool MultiParCanRepair(int status)
    {
        const int sourceFilesIncomplete = 4;
        const int moreBlocksRequired = 8;
        const int possibleRecovery = 32 | 64 | 128;
        return (status & sourceFilesIncomplete) != 0 && (status & possibleRecovery) != 0 &&
            (status & ~(sourceFilesIncomplete | moreBlocksRequired | possibleRecovery | MultiParRecoveryFilesIncomplete)) == 0;
    }

    // MultiPar also interprets optional Unicode name packets. Require those names to agree with
    // the file descriptions so all names the tool can use were checked against the staging rules.
    internal static IReadOnlyCollection<string> ReadParityMembers(IEnumerable<string> paths, CancellationToken ct,
        bool checkUnicodeNames = false)
    {
        var names = new HashSet<string>(PathComparer);
        var descriptions = new Dictionary<(string Set, string File), string>();
        var unicodeNames = new Dictionary<(string Set, string File), string>();
        foreach (var path in paths)
        {
            using var input = File.OpenRead(path);
            ReadParityPackets(input, names, descriptions, unicodeNames, checkUnicodeNames, ct);
        }
        foreach (var (id, name) in unicodeNames)
            if (!descriptions.TryGetValue(id, out var original) || original != name)
                throw new InvalidDataException("Conflicting PAR2 file names.");
        return names;
    }

    private static void ReadParityPackets(Stream input, HashSet<string> names,
        Dictionary<(string Set, string File), string> descriptions, Dictionary<(string Set, string File), string> unicodeNames,
        bool checkUnicodeNames, CancellationToken ct)
    {
        Span<byte> header = stackalloc byte[64];
        Span<byte> fileId = stackalloc byte[16];
        var utf8 = new UTF8Encoding(false, true);
        var utf16 = new UnicodeEncoding(false, false, true);
        while (input.Position < input.Length)
        {
            ct.ThrowIfCancellationRequested();
            input.ReadExactly(header);
            var size = BinaryPrimitives.ReadInt64LittleEndian(header[8..]);
            if (!header[..8].SequenceEqual("PAR2\0PKT"u8) || size < 64 || size % 4 != 0 ||
                size - 64 > input.Length - input.Position)
                throw new InvalidDataException("Invalid PAR2 packet.");
            var end = input.Position + size - 64;
            var description = header[48..].SequenceEqual("PAR 2.0\0FileDesc"u8);
            var unicodeName = checkUnicodeNames && header[48..].SequenceEqual("PAR 2.0\0UniFileN"u8);
            if (description || unicodeName)
            {
                var nameOffset = description ? 120 : 80;
                if (size <= nameOffset || size - nameOffset > 1024) throw new InvalidDataException("Invalid PAR2 file description.");
                input.ReadExactly(fileId);
                input.Position += nameOffset - 80;
                var nameBytes = new byte[(int)(size - nameOffset)];
                input.ReadExactly(nameBytes);
                var name = description ? utf8.GetString(nameBytes.AsSpan().TrimEnd((byte)0)) :
                    utf16.GetString(nameBytes).TrimEnd('\0');
                if (!SafeComponent(name) || IsParity(name)) throw new InvalidDataException("Unsafe PAR2 file name.");
                if (description) names.Add(name);
                if (checkUnicodeNames)
                {
                    var id = (Convert.ToHexString(header[32..48]), Convert.ToHexString(fileId));
                    var packets = description ? descriptions : unicodeNames;
                    if (!packets.TryAdd(id, name) && packets[id] != name)
                        throw new InvalidDataException("Conflicting PAR2 file names.");
                }
            }
            input.Position = end;
        }
    }

    private static async Task ExtractSetsAsync(string destination, string[] files, HashSet<string> sets,
        string tool, Action<string, bool> log, CancellationToken ct)
    {
        var groups = files.Select(p => (Path: p, Part: ArchivePart(Path.GetFileName(p))))
            .Where(e => e.Part is { } part && sets.Contains(part.Set))
            .GroupBy(e => e.Part!.Value.Set, PathComparer);
        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            var starts = group.Where(p => p.Part!.Value.First).Select(p => p.Path).ToArray();
            var target = Path.Combine(destination, group.Key + ".extracted");
            if (Directory.Exists(target) || File.Exists(target))
            {
                log(Lang.T("Entpackordner existiert bereits", "Extraction folder already exists") + $": {target}", false);
                continue;
            }
            if (starts.Length != 1)
            {
                log(Lang.T("Erster Archivteil fehlt oder ist mehrdeutig", "First archive volume is missing or ambiguous") + $": {group.Key}", true);
                continue;
            }
            try { await ExtractAsync(starts[0], target, tool, log, ct).ConfigureAwait(false); }
            catch (Exception ex) when (IsToolFailure(ex))
            {
                log(Lang.T("Entpacken fehlgeschlagen", "Extraction failed") + $" [{group.Key}]: {ex.Message}", true);
            }
        }
    }

    private static async Task ExtractAsync(string archive, string target, string tool,
        Action<string, bool> log, CancellationToken ct)
    {
        log(Lang.T("Archiv wird geprüft", "Testing archive") + $": {Path.GetFileName(archive)}", false);
        string[] options = ["-bd", "-sccUTF-8", "-spd", "-sns-", "-mmt2"];
        var list = await RunToolAsync(tool, ["l", "-slt", "-ba", .. options, "--", archive], ct, 8 * 1024 * 1024)
            .ConfigureAwait(false);
        list.RequireSuccess("7-Zip");
        if (list.Truncated || !SafeArchiveListing(list.Output))
            throw new InvalidDataException(Lang.T("Unsichere oder nicht lesbare Archivliste.", "Unsafe or unreadable archive listing."));
        (await RunToolAsync(tool, ["t", .. options, "--", archive], ct).ConfigureAwait(false)).RequireSuccess("7-Zip");

        var work = CreateWorkFolder(Path.GetDirectoryName(target)!);
        try
        {
            log(Lang.T("Archiv wird entpackt", "Extracting archive") + $": {Path.GetFileName(archive)}", false);
            (await RunToolAsync(tool, ["x", "-y", "-aos", "-o" + work, .. options, "--", archive], ct)
                .ConfigureAwait(false)).RequireSuccess("7-Zip");
            ct.ThrowIfCancellationRequested();
            EnsureNoLinks(work);
            Directory.Move(work, target);
            log(Lang.T("Entpackt", "Extracted") + $": {target}", false);
        }
        finally { DeleteWorkFolder(work); }
    }

    internal static bool SafeArchiveListing(string output)
    {
        var entries = output.Replace("\r\n", "\n").TrimEnd('\n').Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var lines = entry.Split('\n');
            if (!lines[0].StartsWith("Path = ", StringComparison.Ordinal)) return false;
            var name = lines[0][7..].Replace('\\', '/').TrimEnd('/');
            if (!name.Split('/').All(SafeComponent) || !names.Add(name)) return false;
            var keys = new HashSet<string>(StringComparer.Ordinal) { "Path" };
            foreach (var line in lines.Skip(1))
            {
                var separator = line.IndexOf(" = ", StringComparison.Ordinal);
                if (separator < 1 || !keys.Add(line[..separator])) return false;
                var key = line[..separator];
                var value = line[(separator + 3)..];
                if (key is "Symbolic Link" or "Hard Link" or "Alternate Stream" && value is not ("" or "-")) return false;
                if (key is "Mode" or "Attributes" &&
                    value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(p => p.Length >= 10 && p[0] is 'l' or 'b' or 'c' or 'p' or 's'))
                    return false;
            }
            if (!keys.Contains("Size")) return false;
        }
        return entries.Length > 0;
    }

    private static bool SafeComponent(string name) => name.Length > 0 && name == name.Trim() &&
        !name.EndsWith('.') && EntryName.IsSafeLocal(name) &&
        !name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) &&
        !IsReservedWindowsName(name);

    private static bool IsReservedWindowsName(string name)
    {
        var stem = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
            "0123456789¹²³".Contains(stem[3]);
    }

    private static void EnsureNoLinks(string folder)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw new InvalidDataException("Archive contains a link or special file.");
            if ((attributes & FileAttributes.Directory) != 0) EnsureNoLinks(entry);
        }
    }

    private static async Task CopyAsync(string path, string destination, CancellationToken ct)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, useAsync: true);
        await using var output = new FileStream(Path.Combine(destination, Path.GetFileName(path)), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true);
        await input.CopyToAsync(output, ct).ConfigureAwait(false);
    }

    private static string CreateWorkFolder(string folder) =>
        Directory.CreateDirectory(Path.Combine(folder, ".dackelfxp-" + Guid.NewGuid().ToString("N"))).FullName;

    private static void DeleteWorkFolder(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string CommitDirectory(string folder, string name, string[] files)
    {
        var work = CreateWorkFolder(folder);
        try
        {
            foreach (var file in files) File.Move(file, Path.Combine(work, Path.GetFileName(file)));
            var target = Path.Combine(folder, name);
            for (var i = 2; Directory.Exists(target) || File.Exists(target); i++)
                target = Path.Combine(folder, $"{name} ({i})");
            Directory.Move(work, target);
            return target;
        }
        finally { DeleteWorkFolder(work); }
    }

    private sealed record ToolResult(int ExitCode, string Output, string Error, bool Truncated)
    {
        public void RequireSuccess(string tool)
        {
            if (ExitCode != 0)
            {
                var detail = (string.IsNullOrWhiteSpace(Error) ? Output : Error).Trim();
                throw new InvalidDataException($"{tool} ({ExitCode}): {detail[..Math.Min(detail.Length, 700)]}");
            }
        }
    }

    private static async Task<ToolResult> RunToolAsync(string tool, string[] args, CancellationToken ct,
        int limit = 4096)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsToolPath(tool))
            throw new FileNotFoundException(Lang.T("Pfad zum Archivprogramm in den Einstellungen auswählen.",
                "Choose the archive tool executable in Settings."));
        var options = new ProcessStartInfo(tool)
        {
            // Avoid placing server-controlled downloads in a child process's DLL search path.
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(tool)!,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args) options.ArgumentList.Add(arg);
        using var process = Process.Start(options) ?? throw new InvalidOperationException(tool);
        process.StandardInput.Close();
        var stdout = ReadBoundedAsync(process.StandardOutput, limit);
        var stderr = ReadBoundedAsync(process.StandardError, 4096);
        try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            throw;
        }
        var output = await stdout.ConfigureAwait(false);
        return new(process.ExitCode, output.Text, (await stderr.ConfigureAwait(false)).Text, output.Truncated);
    }

    private static async Task<(string Text, bool Truncated)> ReadBoundedAsync(StreamReader reader, int limit)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        var truncated = false;
        int count;
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            var keep = Math.Min(count, limit - text.Length);
            text.Append(buffer, 0, keep);
            truncated |= keep < count;
        }
        return (text.ToString(), truncated);
    }
}
