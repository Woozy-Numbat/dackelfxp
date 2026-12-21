using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DackelFxp.Core.Browsing;
using DackelFxp.Ftp;
using DackelFxp.Ftp.Protocol;
using System.IO.Enumeration;

namespace DackelFxp.App.ViewModels;

public sealed partial class RecursiveListingViewModel : ObservableObject
{
    private IReadOnlyList<RecursiveListingEntry> _entries = [];
    private bool _isPartial;
    private bool _usingSaved;
    private bool _restoreScope;
    private string? _loadedRoot;
    private readonly Func<string, CancellationToken, Task<RecursiveListingResult>>? _scan;
    private readonly Func<CancellationToken, Task<IndexedSearch?>>? _loadIndex;
    private readonly Func<string, RecursiveListingResult, CancellationToken, Task>? _saveIndex;

    public RecursiveListingViewModel(RecursiveListingResult output)
    {
        SetListing(output, saved: false);
    }

    public RecursiveListingViewModel(string root, bool restoreScope, Func<string, CancellationToken, Task<RecursiveListingResult>> scan,
        Func<CancellationToken, Task<IndexedSearch?>> loadIndex, Func<string, RecursiveListingResult, CancellationToken, Task> saveIndex)
    {
        Root = root;
        _restoreScope = restoreScope;
        _scan = scan;
        _loadIndex = loadIndex;
        _saveIndex = saveIndex;
    }

    [ObservableProperty] public partial string Root { get; set; } = "/";
    [ObservableProperty] public partial string ScanStatus { get; private set; } = "";
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<RecursiveListingEntry> Results { get; private set; } = [];
    [ObservableProperty] public partial string Summary { get; private set; } = "";

    partial void OnSearchChanged(string value) => ApplySearch();

    [RelayCommand]
    private async Task SearchServerRootAsync()
    {
        if (RefreshCommand.IsRunning) return;
        Root = "/";
        await RefreshCommand.ExecuteAsync(null);
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task RefreshAsync(CancellationToken ct)
    {
        if (_scan is null) return;
        ScanStatus = Lang.T("Server wird durchsucht…", "Searching server…");
        try
        {
            var cached = _loadIndex is null ? null : await _loadIndex(ct);
            if (_restoreScope && cached is not null) Root = cached.Root;
            _restoreScope = false;
            var scope = Root.Trim().TrimEnd('/');
            if (scope.Length == 0) scope = "/";
            if (!scope.StartsWith('/') || scope != "/" && !scope[1..].Split('/').All(EntryName.IsSafeRemote))
            {
                ScanStatus = Lang.T("Gib einen absoluten Serverpfad an, zum Beispiel / oder /incoming.",
                    "Enter an absolute server path, such as / or /incoming.");
                return;
            }
            if (_loadedRoot != scope)
            {
                _loadedRoot = scope;
                if (cached?.Root == scope) SetListing(cached.Listing, saved: true);
                else SetListing(new([], false), saved: false);
            }
            var listing = await _scan(scope, ct);
            ct.ThrowIfCancellationRequested();
            SetListing(listing, saved: false);
            ScanStatus = "";
            if (_saveIndex is not null) await _saveIndex(scope, listing, ct);
        }
        catch (OperationCanceledException)
        {
            ScanStatus = Lang.T("Suche abgebrochen.", "Search canceled.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or FtpException or
            UnauthorizedAccessException or TimeoutException or System.Net.Sockets.SocketException)
        {
            ScanStatus = ex.Message;
        }
    }

    private void SetListing(RecursiveListingResult listing, bool saved)
    {
        _entries = listing.Entries.OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        _isPartial = listing.IsPartial;
        _usingSaved = saved;
        ApplySearch();
    }

    private void ApplySearch()
    {
        var groups = Search.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(group => group.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToArray();
        Results = groups.Length == 0 ? _entries : _entries.Where(entry => groups.Any(terms => Matches(entry, terms))).ToList();
        Summary = Lang.Format("{0:N0} von {1:N0} Pfaden", "{0:N0} of {1:N0} paths", Results.Count, _entries.Count);
        if (_isPartial) Summary += Lang.T(" · Liste unvollständig", " · Listing incomplete");
        if (_usingSaved) Summary += Lang.T(" · Gespeicherter Index", " · Saved index");
    }

    private static bool Matches(RecursiveListingEntry entry, string[] terms)
    {
        var name = entry.Path.AsSpan((entry.Path.LastIndexOf('/') + 1)..);
        foreach (var term in terms)
        {
            if (term.Contains('*') || term.Contains('?'))
            {
                if (!FileSystemName.MatchesSimpleExpression(term, name, ignoreCase: true)) return false;
            }
            else if (term.Length > 1 && term[0] == '.' && !term.Contains('/'))
            {
                if (entry.IsDirectory || !name.EndsWith(term, StringComparison.OrdinalIgnoreCase)) return false;
            }
            else if (!entry.Path.Contains(term, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }
}
