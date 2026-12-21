using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Text.Json;
using DackelFxp.App.Services;
using DackelFxp.Core.Settings;
using DackelFxp.Ftp;

namespace DackelFxp.App.ViewModels;

public sealed record DownloadAddInOption(DownloadAddInKind Kind, string Id, string Name)
{
    internal static IReadOnlyList<DownloadAddInOption> Catalog { get; } =
        [new(DownloadAddInKind.SevenZip, "7zip", "7-Zip"), new(DownloadAddInKind.Par2, "par2", "PAR2")];

    internal static DownloadAddInOption? ReadPackage(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > 4096) return null;
        using var manifest = JsonDocument.Parse(file);
        var root = manifest.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
            !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var number) || number != 1 ||
            !root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
            return null;
        return Catalog.FirstOrDefault(option => option.Id == id.GetString());
    }
}

public sealed partial class DownloadAddInViewModel : ObservableObject
{
    public DownloadAddInViewModel(DownloadAddIn settings)
    {
        Kind = settings.Kind;
        _toolPath = settings.ToolPath;
        _multiParPath = settings.MultiParPath;
        Backend = settings.Par2Backend;
        Enabled = settings.Enabled;
    }

    public DownloadAddInKind Kind { get; }
    public bool ShowPar2Backend => Kind == DownloadAddInKind.Par2 && OperatingSystem.IsWindows();
    public static IReadOnlyList<Par2Backend> Par2Backends { get; } = [Par2Backend.Par2Cmdline, Par2Backend.MultiPar];
    public string Name => DownloadAddInOption.Catalog.First(option => option.Kind == Kind).Name;
    public string Description => Kind == DownloadAddInKind.SevenZip
        ? Lang.T("Entpackt heruntergeladene Archive nach Abschluss der Warteschlange. Wähle 7z.exe, 7zz oder 7z.",
            "Extracts downloaded archives when the queue finishes. Choose 7z.exe, 7zz, or 7z.")
        : UsesMultiPar
            ? Lang.T("Wähle par2j64.exe oder par2j.exe aus MultiPar.", "Choose par2j64.exe or par2j.exe from MultiPar.")
            : Lang.T("Prüft und repariert heruntergeladene PAR2-Sätze. Wähle par2.exe oder par2.",
                "Verifies and repairs downloaded PAR2 sets. Choose par2.exe or par2.");

    [ObservableProperty] public partial bool Enabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description), nameof(ToolPath), nameof(DownloadUrl),
        nameof(HasRecommendation), nameof(RecommendedDownload), nameof(RecommendedLocation), nameof(BrowseToolLabel))]
    public partial Par2Backend Backend { get; set; }

    partial void OnBackendChanged(Par2Backend value)
    {
        DetectionComplete = false;
        DetectedToolPath = null;
    }

    internal ArchiveTool Tool => Kind == DownloadAddInKind.SevenZip ? ArchiveTool.SevenZip :
        UsesMultiPar ? ArchiveTool.MultiPar : ArchiveTool.Par2Cmdline;
    internal bool BrowseForToolFolder => OperatingSystem.IsWindows() && Tool == ArchiveTool.Par2Cmdline;
    public string BrowseToolLabel => BrowseForToolFolder ? Lang.T("Ordner auswählen…", "Choose folder…") : Lang.T("Durchsuchen…", "Browse…");
    public string DownloadUrl => Tool.DownloadUrl;
    public bool HasRecommendation => Tool.RecommendedPackage is not null;
    public string? RecommendedDownload => Tool.RecommendedPackage is { } package
        ? Lang.Format("Empfohlen für {0}: {1}", "Recommended for {0}: {1}", package.Platform, package.DisplayName)
        : null;
    public string RecommendedLocation => Tool == ArchiveTool.SevenZip && OperatingSystem.IsWindows()
        ? Lang.Format("Installiere 7-Zip in {0} oder einem anderen Ordner. Der Programmpfad wird automatisch eingetragen, wenn du zu den Einstellungen zurückkehrst.",
            "Install 7-Zip in {0} or another folder. The executable path fills in when you return to Settings.", Tool.SuggestedFolder)
        : Lang.Format("Nach deiner Bestätigung wird das Paket in einen Unterordner von {0} entpackt und der Programmpfad eingetragen.",
            "After you confirm, DackelFXP unpacks the package into a subfolder of {0} and fills in the executable path.", Tool.SuggestedFolder);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetectedTool), nameof(DetectionMessage))]
    public partial string? DetectedToolPath { get; private set; }

    [ObservableProperty] public partial bool DetectionComplete { get; private set; }

    public bool HasDetectedTool => DetectedToolPath is not null;
    public string DetectionMessage => DetectedToolPath is { } path
        ? Lang.Format("Gefunden: {0}", "Found: {0}", path)
        : Lang.T("Keine Standardinstallation gefunden. Wähle den Pfad über Durchsuchen.",
            "No standard installation found. Use Browse to select a tool in another folder.");

    internal async Task FillToolPathIfEmptyAsync(Func<string?> findInstalled, bool forMultiPar = false)
    {
        if (Enabled || !string.IsNullOrWhiteSpace(forMultiPar ? _multiParPath : _toolPath)) return;
        var path = await Task.Run(findInstalled);
        if (path is null || Enabled || !string.IsNullOrWhiteSpace(forMultiPar ? _multiParPath : _toolPath)) return;
        if (forMultiPar) SetProperty(ref _multiParPath, path, nameof(ToolPath));
        else SetProperty(ref _toolPath, path, nameof(ToolPath));
    }

    internal async Task<bool> SetPar2ToolFromFolderAsync(string folder)
    {
        var candidate = Path.Combine(folder, "par2.exe");
        if (!await Task.Run(() => DackelFxp.Core.Tools.DownloadPostProcessor.IsToolPath(candidate))) return false;
        SetProperty(ref _toolPath, candidate, nameof(ToolPath));
        return true;
    }

    [RelayCommand]
    private async Task FindInstalledToolAsync()
    {
        var tool = Tool;
        DetectedToolPath = null;
        DetectionComplete = false;
        var path = await Task.Run(tool.FindInstalled);
        if (Tool != tool) return;
        DetectedToolPath = path;
        DetectionComplete = true;
    }

    [RelayCommand]
    private void UseDetectedTool()
    {
        if (DetectedToolPath is { } path) ToolPath = path;
    }

    private string? _toolPath;
    private string? _multiParPath;
    private bool UsesMultiPar => ShowPar2Backend && Backend == Par2Backend.MultiPar;
    public string? ToolPath
    {
        get => UsesMultiPar ? _multiParPath : _toolPath;
        set
        {
            if (UsesMultiPar) SetProperty(ref _multiParPath, value);
            else SetProperty(ref _toolPath, value);
        }
    }

    internal DownloadAddIn ToSettings() => new(Kind, _toolPath?.Trim() ?? "", Enabled, Backend, _multiParPath?.Trim());
}
