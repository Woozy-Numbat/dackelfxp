using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DackelFxp.App.Services;
using DackelFxp.Core.Infrastructure;
using DackelFxp.Core.Rules;
using DackelFxp.Core.Settings;
using DackelFxp.Core.Tools;
using DackelFxp.Ftp;

namespace DackelFxp.App.ViewModels;

public sealed partial class ScheduleEntryViewModel(ScheduleEntry entry) : ObservableObject
{
    public ScheduleEntry Entry { get; } = entry;

    public string Name { get => Entry.Name; set { Entry.Name = value; OnPropertyChanged(); OnPropertyChanged(nameof(Summary)); } }
    public bool Enabled { get => Entry.Enabled; set { Entry.Enabled = value; OnPropertyChanged(); } }
    public ScheduleAction Action { get => Entry.Action; set { Entry.Action = value; OnPropertyChanged(); OnPropertyChanged(nameof(Summary)); } }
    public string? QueueFile { get => Entry.QueueFile; set => Entry.QueueFile = value; }

    public string TimeText
    {
        get => Entry.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
        set
        {
            if (TimeOnly.TryParseExact(value, ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            {
                Entry.Time = t;
                OnPropertyChanged(nameof(Summary));
            }
        }
    }

    public string DateText
    {
        get => Entry.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        set => Entry.Date = DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    private bool Day(DayOfWeek d) => Entry.Days.Contains(d);

    private void SetDay(DayOfWeek d, bool on)
    {
        Entry.Days.Remove(d);
        if (on) Entry.Days.Add(d);
        OnPropertyChanged(nameof(Summary));
    }

    public bool Mon { get => Day(DayOfWeek.Monday); set => SetDay(DayOfWeek.Monday, value); }
    public bool Tue { get => Day(DayOfWeek.Tuesday); set => SetDay(DayOfWeek.Tuesday, value); }
    public bool Wed { get => Day(DayOfWeek.Wednesday); set => SetDay(DayOfWeek.Wednesday, value); }
    public bool Thu { get => Day(DayOfWeek.Thursday); set => SetDay(DayOfWeek.Thursday, value); }
    public bool Fri { get => Day(DayOfWeek.Friday); set => SetDay(DayOfWeek.Friday, value); }
    public bool Sat { get => Day(DayOfWeek.Saturday); set => SetDay(DayOfWeek.Saturday, value); }
    public bool Sun { get => Day(DayOfWeek.Sunday); set => SetDay(DayOfWeek.Sunday, value); }

    public string Summary => $"{(Name.Length > 0 ? Name : Action.ToString())} – {TimeText}" +
                             (Entry.Days.Count == 0 ? Lang.T(" (einmalig)", " (once)") : " " + string.Join(",", Entry.Days.Order().Select(d => d.ToString()[..2])));
}

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppServices _services;

    public SettingsViewModel(AppServices services)
    {
        _services = services;
        Settings = services.Settings.Current;
        DownloadAddIns = new(Settings.DownloadAddIns
            .Where(addIn => DownloadAddInOption.Catalog.Any(option => option.Kind == addIn.Kind))
            .DistinctBy(addIn => addIn.Kind).Select(addIn => new DownloadAddInViewModel(addIn)));
        SelectedDownloadAddIn = DownloadAddIns.FirstOrDefault();
        SkipLists = new(Settings.SkipLists);
        SelectedSkipList = SkipLists.FirstOrDefault();
        Commands = new(Settings.CustomCommands.Select(command => new CustomCommand
        {
            Name = command.Name, Commands = command.Commands, SiteId = command.SiteId,
            AskForParameter = command.AskForParameter,
        }));
        SelectedCommand = Commands.FirstOrDefault();
        Schedules = new(Settings.Schedules.Select(s => new ScheduleEntryViewModel(s)));
    }

    public AppSettings Settings { get; }

    public static ExistsAction[] ExistsActions { get; } = Enum.GetValues<ExistsAction>();
    public static CompletionAction[] CompletionActions { get; } = Enum.GetValues<CompletionAction>();
    public static RuleTarget[] RuleTargets { get; } = Enum.GetValues<RuleTarget>();
    public static RuleAction[] RuleActions { get; } = Enum.GetValues<RuleAction>();
    public static ScheduleAction[] ScheduleActions { get; } = Enum.GetValues<ScheduleAction>();
    public static string[] Themes { get; } = ["Dark", "Light", "System", "DarkContrast", "LightContrast"];
    public static IReadOnlyList<string> Languages { get; } = [Lang.SystemDefault, .. Lang.Codes];
    private CultureInfo SystemUiCulture { get; } = CultureInfo.CurrentUICulture;
    public bool CanSuggestLanguage => SystemUiCulture.Name.Length > 0 && !Lang.Supports(SystemUiCulture);
    public string UnsupportedLanguage => Lang.Format(
        "Die Anzeigesprache des Betriebssystems ist nicht verfügbar: {0}.",
        "Your OS display language is unavailable: {0}.", SystemUiCulture.NativeName);

    [RelayCommand]
    private async Task SuggestLanguageAsync()
    {
        if (!CanSuggestLanguage) return;
        await OpenBrowserAsync(Lang.T("Sprache vorschlagen", "Suggest a language"), LanguageSuggestionUrl(SystemUiCulture));
    }

    private async Task OpenBrowserAsync(string title, string url)
    {
        try
        {
            using var browser = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            await _services.Dialogs.ShowMessageAsync(title, url);
        }
    }

    internal static string LanguageSuggestionUrl(CultureInfo culture)
    {
        var title = Uri.EscapeDataString($"Language suggestion: {culture.EnglishName}");
        var body = Uri.EscapeDataString($"I would like DaxelFXP to support {culture.EnglishName} ({culture.Name}).");
        return $"https://github.com/Woozy-Numbat/DaxelFXP/discussions/new?category=ideas&title={title}&body={body}";
    }

    public ObservableCollection<DownloadAddInViewModel> DownloadAddIns { get; }
    public bool HasDownloadAddIns => DownloadAddIns.Count > 0;
    [ObservableProperty] public partial DownloadAddInViewModel? SelectedDownloadAddIn { get; set; }

    [RelayCommand]
    private async Task ImportDownloadAddInAsync()
    {
        var title = Lang.T("Erweiterung importieren", "Import add-in");
        var path = await _services.Dialogs.PickOpenFileAsync(title, "*.dackeladdon");
        if (path is null) return;
        DownloadAddInOption? option;
        try { option = DownloadAddInOption.ReadPackage(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            option = null;
        }
        if (option is null)
        {
            await _services.Dialogs.ShowMessageAsync(title, Lang.T("Diese Erweiterungsdatei wird nicht unterstützt.", "This add-in file is unsupported."));
            return;
        }
        if (DownloadAddIns.FirstOrDefault(addIn => addIn.Kind == option.Kind) is { } existing)
        {
            SelectedDownloadAddIn = existing;
            return;
        }
        var addIn = new DownloadAddInViewModel(new(option.Kind, "", Enabled: false));
        DownloadAddIns.Add(addIn);
        SelectedDownloadAddIn = addIn;
        OnPropertyChanged(nameof(HasDownloadAddIns));
        await addIn.FindInstalledToolCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private void RemoveDownloadAddIn()
    {
        if (SelectedDownloadAddIn is not { } addIn) return;
        DownloadAddIns.Remove(addIn);
        SelectedDownloadAddIn = DownloadAddIns.FirstOrDefault();
        OnPropertyChanged(nameof(HasDownloadAddIns));
    }

    [RelayCommand]
    private async Task PickDownloadToolAsync()
    {
        if (SelectedDownloadAddIn is not { } addIn) return;
        if (addIn.BrowseForToolFolder)
        {
            var title = Lang.T("Ordner mit par2.exe auswählen", "Choose the folder containing par2.exe");
            var folder = await _services.Dialogs.PickFolderAsync(title);
            if (folder is not null && !await addIn.SetPar2ToolFromFolderAsync(folder))
                await _services.Dialogs.ShowMessageAsync(title,
                    Lang.T("In diesem Ordner wurde keine par2.exe gefunden.", "No par2.exe was found in the selected folder."));
            return;
        }
        var path = await _services.Dialogs.PickOpenFileAsync(addIn.Name, OperatingSystem.IsWindows() ? "*.exe" : "*");
        if (path is not null) addIn.ToolPath = path;
    }

    [RelayCommand]
    private async Task DownloadRecommendedToolAsync(CancellationToken ct)
    {
        if (SelectedDownloadAddIn is not { } addIn) return;
        var tool = addIn.Tool;
        var package = tool.RecommendedPackage;
        var downloadTitle = Lang.T("Empfohlenes Paket herunterladen", "Download recommended package");
        if (package is not { IsPortable: true })
        {
            try
            {
                var url = package is null ? tool.DownloadUrl : await tool.GetDownloadUrlAsync(package, ct);
                if (!ct.IsCancellationRequested && SelectedDownloadAddIn == addIn && addIn.Tool == tool)
                    await OpenBrowserAsync(downloadTitle, url);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            return;
        }
        var oldPath = addIn.ToolPath;
        var title = Lang.T("Portables Programm einrichten", "Set up portable tool");
        var message = Lang.Format(
            "Das offizielle Paket für {0} herunterladen und in {1} entpacken? Du kannst die Erweiterung danach selbst aktivieren.",
            "Download the official package for {0} and unpack it into {1}? You can enable the add-in afterward.",
            package.Platform, tool.SuggestedFolder);
        if (!await _services.Dialogs.ConfirmAsync(title, message,
                Lang.T("Herunterladen und entpacken", "Download and unpack"), Lang.T("Abbrechen", "Cancel"))) return;
        try
        {
            var asset = await tool.GetAssetAsync(package, ct);
            if (asset?.Sha256 is null)
            {
                if (SelectedDownloadAddIn == addIn && addIn.Tool == tool &&
                    await _services.Dialogs.ConfirmAsync(title,
                        Lang.T("Kein portables Paket mit SHA-256-Prüfsumme gefunden. Offizielle Downloadseite öffnen?",
                            "A portable package with a SHA-256 checksum was unavailable. Open the official download page?")) &&
                    !ct.IsCancellationRequested)
                    await OpenBrowserAsync(downloadTitle, tool.DownloadUrl);
                return;
            }
            var path = await PortableToolInstaller.InstallAsync(tool, asset, ct);
            if (SelectedDownloadAddIn != addIn || addIn.Tool != tool || addIn.ToolPath != oldPath) return;
            addIn.ToolPath = path;
            addIn.Enabled = false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            HttpRequestException or System.Text.Json.JsonException or OperationCanceledException or NotSupportedException or
            System.ComponentModel.Win32Exception)
        {
            await _services.Dialogs.ShowMessageAsync(title, ex.Message);
        }
    }

    /// <summary>Installed font families for the font selection.</summary>
    public static IReadOnlyList<string> FontNames { get; } =
        [.. Avalonia.Media.FontManager.Current.SystemFonts.Select(f => f.Name).Distinct().Order(StringComparer.OrdinalIgnoreCase)];

    public ObservableCollection<SkipList> SkipLists { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Rules))]
    public partial SkipList? SelectedSkipList { get; set; }

    public ObservableCollection<SkipRule> Rules => SelectedSkipList is null ? [] : _rules ??= new(SelectedSkipList.Rules);
    private ObservableCollection<SkipRule>? _rules;

    partial void OnSelectedSkipListChanging(SkipList? value) => FlushRules();

    private void FlushRules()
    {
        if (SelectedSkipList is not null && _rules is not null) SelectedSkipList.Rules = [.. _rules];
        _rules = null;
    }

    [ObservableProperty] public partial SkipRule? SelectedRule { get; set; }

    public ObservableCollection<CustomCommand> Commands { get; }
    [ObservableProperty] public partial CustomCommand? SelectedCommand { get; set; }

    public IReadOnlyList<FtpCommandInfo> AvailableFtpCommands => FtpCommandReference.Entries;
    [ObservableProperty] public partial FtpCommandInfo? SelectedFtpCommand { get; set; }

    [RelayCommand]
    private void AppendFtpCommand()
    {
        if (SelectedCommand is not { } saved || SelectedFtpCommand is not { } entry) return;
        if (saved.Commands.Length > 0 && !saved.Commands.EndsWith('\n')) saved.Commands += Environment.NewLine;
        saved.Commands += entry.Template;
        if (entry.Template.Contains("%1", StringComparison.Ordinal)) saved.AskForParameter = true;
    }

    public ObservableCollection<ScheduleEntryViewModel> Schedules { get; }
    [ObservableProperty] public partial ScheduleEntryViewModel? SelectedSchedule { get; set; }

    public Action? Close { get; set; }

    // ---------------------------------------------------------------- configuration folder

    public string ConfigFolder => _services.Paths.Root;

    public string ConfigLocationText => _services.Paths.Kind switch
    {
        ConfigLocationKind.CommandLine => Lang.T("festgelegt per --config oder Umgebungsvariable", "set via --config or environment variable"),
        ConfigLocationKind.Portable => Lang.T($"portabel (Ordner \"{AppPaths.PortableFolderName}\" neben dem Programm)", $"portable (folder \"{AppPaths.PortableFolderName}\" next to the program)"),
        ConfigLocationKind.Custom => Lang.T("eigener Ordner", "custom folder"),
        _ => Lang.T("Standardordner", "standard folder"),
    };

    public bool CanChangeConfigFolder => _services.Paths.Kind != ConfigLocationKind.CommandLine;

    [RelayCommand]
    private Task MakePortableAsync() => ChangeConfigFolderAsync(ConfigLocationKind.Portable, null);

    [RelayCommand]
    private async Task ChooseConfigFolderAsync()
    {
        var folder = await _services.Dialogs.PickFolderAsync(Lang.T("Ordner für Einstellungen und Sites", "Folder for settings and sites"));
        if (folder is not null) await ChangeConfigFolderAsync(ConfigLocationKind.Custom, folder);
    }

    [RelayCommand]
    private Task UseDefaultConfigFolderAsync() => ChangeConfigFolderAsync(ConfigLocationKind.Default, null);

    [RelayCommand]
    private void OpenConfigFolder()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ConfigFolder) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    /// <summary>Saves, moves the configuration on exit and restarts the program.</summary>
    private async Task ChangeConfigFolderAsync(ConfigLocationKind kind, string? customRoot)
    {
        var paths = _services.Paths;
        var title = Lang.T("Speicherort", "Storage location");
        var target = paths.TargetRoot(kind, customRoot);
        if (kind == paths.Kind && string.Equals(Path.GetFullPath(target), paths.Root, StringComparison.OrdinalIgnoreCase))
        {
            await _services.Dialogs.ShowMessageAsync(title, Lang.T($"Die Daten liegen bereits in {target}.", $"The data is already stored in {target}."));
            return;
        }
        try { AppPaths.EnsureWritable(target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _services.Dialogs.ShowMessageAsync(title, Lang.T(
                $"In {target} kann nicht geschrieben werden:\n{ex.Message}\n\nFür den portablen Modus das Programm in einen beschreibbaren Ordner legen (z. B. USB-Stick, nicht \"Programme\").",
                $"Cannot write to {target}:\n{ex.Message}\n\nFor portable mode put the program into a writable folder (e.g. a USB stick, not \"Program Files\")."));
            return;
        }

        var data = AppPaths.HasConfiguration(target)
            ? Lang.T("Dort gibt es bereits Einstellungen; diese werden verwendet, die aktuellen werden nicht kopiert.",
                     "There already are settings there; they are used, the current ones are not copied.")
            : Lang.T("Die aktuellen Einstellungen, Sites und die Queue werden dorthin kopiert.",
                     "The current settings, sites and queue are copied there.");
        var message = Lang.T(
            $"Neuer Speicherort:\n{target}\n\n{data}\n\nDaxelFXP speichert die Einstellungen und startet neu; laufende Übertragungen werden abgebrochen.",
            $"New storage location:\n{target}\n\n{data}\n\nDaxelFXP saves the settings and restarts; running transfers are aborted.");
        if (!await _services.Dialogs.ConfirmAsync(title, message, Lang.T("Neu starten", "Restart"), Lang.T("Abbrechen", "Cancel"))) return;

        if (!await TrySaveAsync()) return;
        _services.PendingLocation = (kind, customRoot);
        // Posted: the confirmation dialog is still closing. Closing the main window from within leaves the
        // process running without a window.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _services.Dialogs.Owner?.Close());
    }

    [RelayCommand]
    private async Task AddSkipListAsync()
    {
        var name = await _services.Dialogs.PromptAsync(Lang.T("Skipliste", "Skiplist"), Lang.T("Name der neuen Skipliste:", "Name of the new skiplist:"));
        if (string.IsNullOrWhiteSpace(name)) return;
        var list = new SkipList { Name = name.Trim() };
        SkipLists.Add(list);
        SelectedSkipList = list;
    }

    [RelayCommand]
    private void RemoveSkipList()
    {
        if (SelectedSkipList is null || SkipLists.Count <= 1) return;
        _rules = null;
        SkipLists.Remove(SelectedSkipList);
        SelectedSkipList = SkipLists.FirstOrDefault();
    }

    [RelayCommand]
    private void AddRule()
    {
        if (SelectedSkipList is null) return;
        var rule = new SkipRule { Pattern = "*.tmp" };
        Rules.Add(rule);
        SelectedRule = rule;
    }

    [RelayCommand]
    private void RemoveRule()
    {
        if (SelectedRule is not null) Rules.Remove(SelectedRule);
    }

    [RelayCommand]
    private void AddCommand()
    {
        var command = new CustomCommand { Name = Lang.T("Neuer Befehl", "New command") };
        Commands.Add(command);
        SelectedCommand = command;
    }

    [RelayCommand]
    private void RemoveCommand()
    {
        if (SelectedCommand is not null) Commands.Remove(SelectedCommand);
    }

    [RelayCommand]
    private void AddSchedule()
    {
        var entry = new ScheduleEntryViewModel(new ScheduleEntry { Name = Lang.T("Queue starten", "Start queue"), Days = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday] });
        Schedules.Add(entry);
        SelectedSchedule = entry;
    }

    [RelayCommand]
    private void RemoveSchedule()
    {
        if (SelectedSchedule is not null) Schedules.Remove(SelectedSchedule);
    }

    [RelayCommand]
    private async Task PickScheduleQueueAsync()
    {
        if (SelectedSchedule is null) return;
        var file = await _services.Dialogs.PickOpenFileAsync(Lang.T("Queue-Datei", "Queue file"), "*.json");
        if (file is not null)
        {
            SelectedSchedule.QueueFile = file;
            OnPropertyChanged(nameof(SelectedSchedule));
        }
    }

    /// <summary>Error text for unusable active mode values, null if they are fine.</summary>
    internal string? CheckActiveMode()
    {
        var text = Settings.ActiveExternalIp = (Settings.ActiveExternalIp ?? "").Trim();
        // TryParse also accepts short forms like "1", so count the dots.
        if (text.Length > 0 && !(IPAddress.TryParse(text, out var ip) && (ip.AddressFamily == AddressFamily.InterNetworkV6 || text.Count(c => c == '.') == 3)))
            return Lang.T($"\"{text}\" ist keine gültige IP-Adresse (Active Mode).", $"\"{text}\" is not a valid IP address (active mode).");
        var (min, max) = (Settings.ActivePortMin, Settings.ActivePortMax);
        if ((min, max) != (0, 0) && (min == 0 || max < min))
            return Lang.T("Der Portbereich für Active Mode ist ungültig: entweder beide Felder auf 0 oder von klein nach groß.", "The port range for active mode is invalid: set both fields to 0 or enter the lower port first.");
        return null;
    }

    [RelayCommand]
    private Task SaveAsync() => TrySaveAsync();

    private async Task<bool> TrySaveAsync()
    {
        if (CheckActiveMode() is { } error)
        {
            await _services.Dialogs.ShowMessageAsync(Lang.T("Einstellungen", "Settings"), error);
            return false;
        }
        var addIns = DownloadAddIns.Select(addIn => addIn.ToSettings()).ToList();
        if (addIns.FirstOrDefault(addIn => addIn.Enabled && !DownloadPostProcessor.IsAddInToolPath(addIn)) is { } invalid)
        {
            await _services.Dialogs.ShowMessageAsync(Lang.T("Erweiterungen", "Add-ins"),
                invalid.UsesMultiPar
                    ? Lang.T("Wähle par2j64.exe oder par2j.exe aus MultiPar.", "Choose par2j64.exe or par2j.exe from MultiPar.")
                    : Lang.T("Für jede aktive Erweiterung die Programmdatei auswählen.", "Choose the executable for each enabled add-in."));
            return false;
        }
        Settings.DownloadAddIns = addIns;
        FlushRules();
        Settings.SkipLists = [.. SkipLists];
        Settings.CustomCommands = [.. Commands];
        Settings.Schedules = [.. Schedules.Select(s => s.Entry)];
        if (Settings.FindSkipList(Settings.DefaultSkipList) is { } def) Settings.DefaultSkipList = def.Name;
        _services.Settings.Save();
        _services.Connections.ApplySpeedLimits();
        _services.ApplyIdent();
        App.ApplyTheme(Settings.Theme);
        App.ApplyFont(Settings.FontFamily, Settings.ListFontSize);
        _services.Engine.ApplySlotCount();
        Close?.Invoke();
        return true;
    }

    [RelayCommand]
    private void Cancel()
    {
        DownloadRecommendedToolCommand.Cancel();
        var remoteFolders = _services.Settings.Current.LastRemoteFolders;
        _services.Settings.Load();
        _services.Settings.Current.LastRemoteFolders = remoteFolders;
        Close?.Invoke();
    }
}
