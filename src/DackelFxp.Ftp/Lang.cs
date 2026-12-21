using System.Globalization;

namespace DackelFxp.Ftp;

/// <summary>
/// Shared UI language selection. English source text is the lookup key for optional translations.
/// </summary>
public static class Lang
{
    public const string SystemDefault = "system";
    private static string _code = "de";
    private static readonly Lazy<IReadOnlyDictionary<string, string[]>> Translations = new(LoadTranslations);

    public static bool German { get => Code == "de"; set => Code = value ? "de" : "en"; }
    public static IReadOnlyList<string> Codes { get; } = Array.AsReadOnly(new[] { "de", "en", "es", "ja", "ru" });

    public static bool Supports(CultureInfo uiCulture) => Codes.Contains(uiCulture.TwoLetterISOLanguageName);

    public static string NormalizePreference(string? preference)
    {
        var code = preference?.Trim().ToLowerInvariant();
        return code is not null && Codes.Contains(code) ? code : SystemDefault;
    }

    public static string ResolvePreference(string? preference, CultureInfo uiCulture)
    {
        var code = NormalizePreference(preference);
        if (code != SystemDefault) return code;
        return Supports(uiCulture) ? uiCulture.TwoLetterISOLanguageName : "de";
    }

    public static string Code
    {
        get => _code;
        set
        {
            var code = string.IsNullOrWhiteSpace(value) ? "de" : value.Trim().ToLowerInvariant();
            if (!Codes.Contains(code)) code = "en";
            if (_code == code) return;
            _code = code;
            Changed?.Invoke();
        }
    }

    public static CultureInfo Culture => CultureInfo.GetCultureInfo(Code switch
    {
        "de" => "de-DE", "es" => "es-ES", "ja" => "ja-JP", "ru" => "ru-RU", _ => "en-GB",
    });

    public static event Action? Changed;

    public static string T(string german, string english)
    {
        var code = Code;
        if (code == "de") return german;
        if (code == "en" || !Translations.Value.TryGetValue(english, out var row)) return english;
        var text = row[code switch { "es" => 1, "ja" => 2, _ => 3 }];
        return text.Length > 0 ? text : english;
    }

    public static string Format(string german, string english, params object?[] args) =>
        string.Format(Culture, T(german, english), args);

    private static IReadOnlyDictionary<string, string[]> LoadTranslations()
    {
        using var reader = new StreamReader(typeof(Lang).Assembly.GetManifestResourceStream("DackelFxp.Ftp.Translations.tsv")!);
        var entries = new Dictionary<string, string[]>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var columns = line.Split('\t');
            if (columns.Length != 4 || !entries.TryAdd(columns[0], columns))
                throw new InvalidDataException("Invalid or duplicate translation: " + line);
        }
        return entries;
    }
}
