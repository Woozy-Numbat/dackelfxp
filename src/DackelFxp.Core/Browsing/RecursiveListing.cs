using DackelFxp.Ftp;
using DackelFxp.Ftp.Listing;
using DackelFxp.Ftp.Protocol;
using DackelFxp.Sftp;

namespace DackelFxp.Core.Browsing;

public sealed record RecursiveListingEntry(string Path, bool IsDirectory, long Size, DateTime? Modified)
{
    public bool HasSafePath => Path.StartsWith('/') && Path.Length > 1 && Path[1..].Split('/').All(EntryName.IsSafeRemote);
}

public sealed record RecursiveListingResult(IReadOnlyList<RecursiveListingEntry> Entries, bool IsPartial);

internal static class RecursiveListing
{
    private const int MaxEntries = 100_000;
    private const int MaxDirectories = 10_000;

    public static bool IsSafePath(string path) => path == "/" || path.StartsWith('/') &&
        path[1..].Split('/').All(EntryName.IsSafeRemote);

    public static async Task<RecursiveListingResult> ScanAsync(IRemoteClient client, string path, CancellationToken ct)
    {
        await client.ChangeDirectoryAsync(path, ct).ConfigureAwait(false);
        var root = client.WorkingDirectory.TrimEnd('/');
        if (root.Length == 0) root = "/";
        if (!IsSafePath(root)) throw new UnsafeEntryNameException(root);

        if (client is FtpClient ftp)
        {
            try
            {
                var (lines, truncated) = await ftp.ListRecursiveRawAsync(ct).ConfigureAwait(false);
                if (ParseRecursiveReply(root, lines, ftp.Options.TimeZoneOffset, truncated, ct) is { } fast)
                    return fast;
            }
            catch (Exception ex) when (ex is FtpCommandException { Reply.IsPermanentError: true } or
                FtpCommandException { Reply.Code: 450 } or OverflowException or ArgumentOutOfRangeException)
            {
                // A server can reject LIST options or return a listing we cannot interpret.
            }
        }

        var results = new List<RecursiveListingEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { root };
        var pending = new Stack<string>();
        pending.Push(root);
        var partial = false;
        var directories = 0;
        while (pending.TryPop(out var directory))
        {
            ct.ThrowIfCancellationRequested();
            if (directories++ == MaxDirectories) return new(results, true);

            List<FtpListItem> entries;
            try
            {
                // Same list method as the pane: LIST has coarser time stamps than MLSD, and downloads take them over.
                entries = await client.ListAsync(directory, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (directory != root && ex is (UnauthorizedAccessException or FileNotFoundException
                                               or FtpCommandException { Reply.Code: 450 or 550 }
                                               or SftpErrorException { IsPermanent: true, IsLoginFailure: false }))
            {
                partial = true;
                continue;
            }

            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Name is "." or ".." || entry.Type == FtpItemType.Link) continue;
                if (!EntryName.IsSafeRemote(entry.Name)) { partial = true; continue; }
                var child = FtpPath.Combine(directory, entry.Name);
                if (!seen.Add(child)) continue;
                if (results.Count == MaxEntries) return new(results, true);
                results.Add(new(child, entry.IsDirectory, entry.Size, entry.Modified));
                if (entry.IsDirectory) pending.Push(child);
            }
        }
        return new(results, partial);
    }

    internal static RecursiveListingResult? ParseRecursiveReply(string root, IEnumerable<string> lines,
        TimeSpan offset, bool partial, CancellationToken ct)
    {
        var results = new List<RecursiveListingEntry>();
        var directories = new HashSet<string>(StringComparer.Ordinal) { root };
        var sections = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var directory = root;
        var now = DateTime.Now;
        foreach (var line in lines)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("total ", StringComparison.OrdinalIgnoreCase)) continue;
            if (FtpListParser.ParseLine(line, now) is { } item)
            {
                if (item.Name is "." or ".." || item.Type == FtpItemType.Link) continue;
                if (!EntryName.IsSafeRemote(item.Name)) return null;
                var path = FtpPath.Combine(directory, item.Name);
                if (!seen.Add(path)) continue;
                if (results.Count == MaxEntries) return new(results, true);
                results.Add(new(path, item.IsDirectory, item.Size, item.Modified is { } modified ? modified + offset : null));
                if (item.IsDirectory) directories.Add(path);
                continue;
            }
            if (!line.EndsWith(':')) return null;
            var section = line[..^1];
            var next = section == "." ? root : section.StartsWith("./", StringComparison.Ordinal)
                ? FtpPath.Combine(root, section[2..]) : section;
            if (!directories.Contains(next) || !sections.Add(next)) return null;
            directory = next;
        }
        // A normal, nonrecursive LIST reply may be returned when the options are silently ignored.
        if (sections.Count == 0 || !partial && directories.Any(path => path != root && !sections.Contains(path)))
            return null;
        return new(results, partial);
    }
}
