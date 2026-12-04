using SpektraLab.Core.Localization;
using Xunit;

namespace SpektraLab.Tests;

[CollectionDefinition("LocalizerShared", DisableParallelization = true)]
public sealed class LocalizerSharedCollection;

[Collection("LocalizerShared")]
public sealed class LocalizerTests
{
    [Fact]
    public void AllFourLanguagesLoadStringTablesAndFormatPositionalArguments()
    {
        var zhHans = Localizer.Shared.TableFor(AppLanguage.Simplified);
        var zhHant = Localizer.Shared.TableFor(AppLanguage.Traditional);
        var ja = Localizer.Shared.TableFor(AppLanguage.Japanese);

        Assert.True(zhHans.Count >= 1900, $"Expected >=1900 zh-Hans strings, got {zhHans.Count}");
        Assert.True(zhHant.Count >= 1900, $"Expected >=1900 zh-Hant strings, got {zhHant.Count}");
        Assert.True(ja.Count >= 1900, $"Expected >=1900 ja strings, got {ja.Count}");

        var prev = Localizer.Shared.Current;
        try
        {
            Localizer.Shared.Current = AppLanguage.Simplified;
            string s = Localizer.L("%@ and %@", "Portra 400", "Endura");
            Assert.Contains("Portra 400", s);
            Assert.Contains("Endura", s);
            Assert.DoesNotContain("%@", s);

            Localizer.Shared.Current = AppLanguage.English;
            Assert.Equal("Develop", Localizer.L("Develop"));
        }
        finally
        {
            Localizer.Shared.Current = prev;
        }
    }

    [Fact]
    public void DerivesLanguageFromBcp47TagsMatchingMac()
    {
        Assert.Equal(AppLanguage.Traditional, AppLanguageExtensions.Derived(["zh-TW"]));
        Assert.Equal(AppLanguage.Traditional, AppLanguageExtensions.Derived(["zh_HK"]));
        Assert.Equal(AppLanguage.Simplified, AppLanguageExtensions.Derived(["zh-CN"]));
        Assert.Equal(AppLanguage.Japanese, AppLanguageExtensions.Derived(["fr-FR", "ja-JP"]));
        Assert.Equal(AppLanguage.English, AppLanguageExtensions.Derived(["de-DE", "es-ES"]));
    }

    [Fact]
    public void ContextDisambiguationAndFourLocaleKeyParity()
    {
        var en = Localizer.Shared.TableFor(AppLanguage.English);
        var zhHans = Localizer.Shared.TableFor(AppLanguage.Simplified);
        var zhHant = Localizer.Shared.TableFor(AppLanguage.Traditional);
        var ja = Localizer.Shared.TableFor(AppLanguage.Japanese);

        Assert.Equal(en.Keys.OrderBy(k => k, StringComparer.Ordinal), zhHans.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(en.Keys.OrderBy(k => k, StringComparer.Ordinal), zhHant.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(en.Keys.OrderBy(k => k, StringComparer.Ordinal), ja.Keys.OrderBy(k => k, StringComparer.Ordinal));

        foreach (var table in new[] { en, zhHans, zhHant, ja })
        {
            Assert.All(table, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"Empty translation for {kv.Key}"));
        }

        var prev = Localizer.Shared.Current;
        try
        {
            foreach (var lang in new[] { AppLanguage.English, AppLanguage.Simplified, AppLanguage.Traditional, AppLanguage.Japanese })
            {
                Localizer.Shared.Current = lang;
                Assert.False(string.IsNullOrWhiteSpace(Localizer.LAs("Letter", "a paper size")));
                Assert.False(string.IsNullOrWhiteSpace(Localizer.LAs("Swirl", "a lens")));
            }
        }
        finally
        {
            Localizer.Shared.Current = prev;
        }
    }
}
