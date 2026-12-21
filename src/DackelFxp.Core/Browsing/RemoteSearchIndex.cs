using System.Security.Cryptography;
using System.Text.Json;
using DackelFxp.Core.Infrastructure;
using DackelFxp.Core.Sites;

namespace DackelFxp.Core.Browsing;

public sealed record IndexedSearch(string Root, RecursiveListingResult Listing);

/// <summary>Stores the last complete search scope per site using the active profile's encryption key.</summary>
public sealed class RemoteSearchIndex(AppPaths paths, SiteStore sites)
{
    private sealed record SavedSearch(string Host, int Port, string User, SiteProtocol Protocol, IndexedSearch Search);
    private string DirectoryPath => Path.Combine(paths.Root, "search-index");
    private string FilePath(Guid id) => Path.Combine(DirectoryPath, id.ToString("N") + ".index");

    public Task<IndexedSearch?> LoadAsync(Site site, CancellationToken ct) => Task.Run(async () =>
    {
        try
        {
            if (sites.ProfileProtector is not { } protector) return null;
            var file = new FileInfo(FilePath(site.Id));
            if (!file.Exists || file.Length > 64 * 1024 * 1024) return null;
            var text = await File.ReadAllTextAsync(file.FullName, ct).ConfigureAwait(false);
            var saved = JsonSerializer.Deserialize<SavedSearch>(protector.Unprotect(text), Json.Options);
            if (saved is null || saved.Host != site.Host || saved.Port != site.Port || saved.User != site.LoginUser ||
                saved.Protocol != site.Protocol || !RecursiveListing.IsSafePath(saved.Search.Root) ||
                saved.Search.Listing.Entries.Any(entry => !entry.HasSafePath)) return null;
            return saved.Search;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
            or ArgumentException or FormatException or JsonException) { return null; }
    }, ct);

    public Task SaveAsync(Site site, string root, RecursiveListingResult listing, CancellationToken ct) => Task.Run(async () =>
    {
        if (listing.IsPartial || sites.ProfileProtector is not { } protector) return;
        var temp = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var saved = new SavedSearch(site.Host, site.Port, site.LoginUser, site.Protocol, new(root, listing));
            var text = protector.Protect(JsonSerializer.Serialize(saved, Json.Options));
            ct.ThrowIfCancellationRequested();
            await File.WriteAllTextAsync(temp, text, ct).ConfigureAwait(false);
            AppPaths.RestrictToUser(temp);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, FilePath(site.Id), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }, ct);
}
