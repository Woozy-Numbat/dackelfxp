using System.Globalization;
using Avalonia.Headless.XUnit;
using DackelFxp.App.ViewModels;
using DackelFxp.Ftp;

namespace DackelFxp.App.Tests;

public sealed class LanguageSuggestionTests
{
    [AvaloniaTheory]
    [InlineData("ja-JP", null, "ja", false)]
    [InlineData("en-US", "de", "de", false)]
    [InlineData("fr-CA", null, "de", true)]
    public async Task NewProfilesFollowOsLanguageAndSavedPreferencesTakePriority(
        string locale, string? preference, string expected, bool suggest)
    {
        var oldCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(locale);
            await using var ui = await UiFixture.CreateAsync(language: preference);
            Assert.Equal(preference ?? Lang.SystemDefault, ui.Services.Settings.Current.Language);
            Assert.Equal(expected, Lang.Code);
            Assert.Equal(suggest, new SettingsViewModel(ui.Services).CanSuggestLanguage);
        }
        finally { CultureInfo.CurrentUICulture = oldCulture; }
    }

    [Fact]
    public void OpensAnIssueDraftWithTheRequestedLocale()
    {
        var url = new Uri(SettingsViewModel.LanguageSuggestionUrl(CultureInfo.GetCultureInfo("fr-CA")));
        Assert.Equal("https", url.Scheme);
        Assert.Equal("github.com", url.Host);
        Assert.Equal("/Woozy-Numbat/DaxelFXP/discussions/new", url.AbsolutePath);
        Assert.Contains("title=Language suggestion", Uri.UnescapeDataString(url.Query));
        Assert.Contains("(fr-CA)", Uri.UnescapeDataString(url.Query));
    }
}
