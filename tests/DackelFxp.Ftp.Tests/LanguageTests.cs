using System.Globalization;

namespace DackelFxp.Ftp.Tests;

[CollectionDefinition(nameof(LanguageTests), DisableParallelization = true)]
public sealed class LanguageCollection;

[Collection(nameof(LanguageTests))]
public sealed class LanguageTests
{
    [Theory]
    [InlineData(null, "en-GB", "en")]
    [InlineData("", "de-AT", "de")]
    [InlineData("system", "es-MX", "es")]
    [InlineData("system", "ja-JP", "ja")]
    [InlineData("system", "ru-RU", "ru")]
    [InlineData("system", "fr-CA", "de")]
    [InlineData("system", "", "de")]
    [InlineData("de", "en-US", "de")]
    [InlineData("en", "de-DE", "en")]
    public void ResolvesTheSystemLanguageAndPreservesAnExplicitPreference(string? preference, string osLocale, string expected)
    {
        Assert.Equal(expected, Lang.ResolvePreference(preference, CultureInfo.GetCultureInfo(osLocale)));
    }

    [Theory]
    [InlineData("es", "Configuración", "En espera (intento 2)")]
    [InlineData("ja", "設定", "待機中（2 回目）")]
    [InlineData("ru", "Настройки", "Ожидание (попытка 2)")]
    public void TranslatesPreviewLanguagesAndFallsBackToEnglish(string code, string expected, string formatted)
    {
        var oldCode = Lang.Code;
        try
        {
            Lang.Code = code;
            Assert.Equal(code, Lang.Code);
            Assert.Equal(expected, Lang.T("Einstellungen", "Settings"));
            Assert.Equal(formatted, Lang.Format("Warte (Versuch {0})", "Waiting (attempt {0})", 2));
            Assert.Equal("Untranslated sample", Lang.T("Nicht übersetztes Beispiel", "Untranslated sample"));
        }
        finally { Lang.Code = oldCode; }
    }
}
