using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using WPF_OpenStreetmap_Editor.Services;

namespace WPF_OpenStreetmap_Editor.Tests.Services;

public sealed class LocalizationServiceTests {
    private static readonly string[] CompleteLanguageIds = ["en", "zh-Hans", "zh-Hant", "ja", "de"];
    private static readonly string[] AddedLanguageIds = ["uk", "be", "ce", "sr"];

    [Theory]
    [InlineData(null, LocalizationService.SystemLanguageId)]
    [InlineData("", LocalizationService.SystemLanguageId)]
    [InlineData("system", LocalizationService.SystemLanguageId)]
    [InlineData("SYSTEM", LocalizationService.SystemLanguageId)]
    [InlineData("en-US", "en")]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("ja-JP", "ja")]
    [InlineData("de-DE", "de")]
    [InlineData("uk-UA", "uk")]
    [InlineData("be-BY", "be")]
    [InlineData("ce-RU", "ce")]
    [InlineData("sr-RS", "sr")]
    [InlineData("sr-Cyrl-RS", "sr")]
    [InlineData("sr-Latn-RS", "sr")]
    [InlineData("fr-FR", LocalizationService.SystemLanguageId)]
    public void NormalizeLanguageId_MapsSupportedAliases(string? languageId, string expected) {
        Assert.Equal(expected, LocalizationService.NormalizeLanguageId(languageId));
    }

    [Fact]
    public void Languages_ContainsNewLocaleOptions() {
        var languageIds = LocalizationService.Instance.Languages.Select(static language => language.Id).ToArray();

        Assert.All(AddedLanguageIds, languageId => Assert.Contains(languageId, languageIds));
    }

    [Theory]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh-SG", "zh-Hans")]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("zh-HK", "zh-Hant")]
    [InlineData("ja-JP", "ja")]
    [InlineData("de-DE", "de")]
    [InlineData("uk-UA", "uk")]
    [InlineData("be-BY", "be")]
    [InlineData("ce-RU", "ce")]
    [InlineData("sr-RS", "sr")]
    [InlineData("sr-Latn-RS", "sr")]
    [InlineData("fr-FR", "en")]
    public void ResolveSystemLanguageId_MapsSupportedCultures(string cultureName, string expected) {
        Assert.Equal(expected, LocalizationService.ResolveSystemLanguageId(CultureInfo.GetCultureInfo(cultureName)));
    }

    [Fact]
    public void AppSettingsClone_PreservesLanguageSelection() {
        var settings = new AppSettings { LanguageId = "ja" };

        var clone = settings.Clone();

        Assert.Equal("ja", clone.LanguageId);
    }

    [Fact]
    public void EnsureDefaults_NormalizesInvalidLanguageToSystem() {
        var settings = new AppSettings { LanguageId = "fr-FR" };

        AppSettingsService.EnsureDefaults(settings);

        Assert.Equal(LocalizationService.SystemLanguageId, settings.LanguageId);
    }

    [Fact]
    public void ResourceDictionaries_HaveSameKeysAndNoDuplicates() {
        var english = ReadResourceStrings("en");
        Assert.NotEmpty(english);

        foreach (var languageId in CompleteLanguageIds) {
            var strings = ReadResourceStrings(languageId);

            Assert.Equal(english.Keys.Order(), strings.Keys.Order());
            Assert.All(strings.Values, value => Assert.False(string.IsNullOrWhiteSpace(value)));
        }
    }

    [Fact]
    public void ResourceDictionaries_PreserveFormatPlaceholders() {
        var english = ReadResourceStrings("en");

        foreach (var languageId in CompleteLanguageIds.Where(static id => id != "en")) {
            var strings = ReadResourceStrings(languageId);
            foreach (var (key, value) in english) {
                Assert.Equal(GetFormatPlaceholders(value), GetFormatPlaceholders(strings[key]));
            }
        }
    }

    [Theory]
    [MemberData(nameof(AddedLanguageIdsData))]
    public void AddedLanguageResources_ContainLocalizedCoreStrings(string languageId) {
        var strings = ReadResourceStrings(languageId);
        var languageNameKey = languageId switch {
            "uk" => "Language.Ukrainian",
            "be" => "Language.Belarusian",
            "ce" => "Language.Chechen",
            "sr" => "Language.Serbian",
            _ => throw new ArgumentOutOfRangeException(nameof(languageId))
        };
        var english = ReadResourceStrings("en");

        Assert.NotEmpty(strings);
        Assert.False(string.IsNullOrWhiteSpace(strings["Language.System"]));
        Assert.False(string.IsNullOrWhiteSpace(strings[languageNameKey]));
        Assert.NotEqual(english["Main.Menu.File"], strings["Main.Menu.File"]);
        foreach (var (key, value) in strings) {
            if (english.ContainsKey(key)) {
                Assert.Equal(GetFormatPlaceholders(english[key]), GetFormatPlaceholders(value));
            }
        }

        var themeUiKeys = new[] {
            "Settings.Title",
            "Settings.Appearance",
            "Settings.AuthorLabel",
            "Settings.BuiltInThemeMetadata",
            "Settings.ThemeMetadata",
            "Settings.InvalidThemeFiles",
            "Settings.ImportThemeDialogTitle",
            "Settings.ImportThemeFilter",
            "Settings.ImportTheme",
            "Settings.RemoveTheme",
            "Settings.DeleteThemeTitle",
            "Settings.DeleteThemeConfirm",
            "Settings.ImportThemeErrorTitle",
            "Settings.DeleteThemeErrorTitle",
            "Settings.NewTheme",
            "Settings.EditTheme",
            "Settings.NewThemeName",
            "Settings.ThemeEditorTitle",
            "Settings.ThemeName",
            "Settings.ThemeAuthor",
            "Settings.ThemeBase",
            "Settings.ThemeBaseLight",
            "Settings.ThemeBaseDark",
            "Settings.ThemeFontFamily",
            "Settings.ThemeColors",
            "Settings.ThemeColorFormat",
            "Settings.ThemeSave",
            "Settings.ThemeCancel",
            "Settings.ThemeSaveErrorTitle",
            "Settings.ThemeCopyName",
            "Settings.Back",
            "Settings.ThemeColorWindow",
            "Settings.ThemeColorSurface",
            "Settings.ThemeColorSurfaceAlt",
            "Settings.ThemeColorText",
            "Settings.ThemeColorMutedText",
            "Settings.ThemeColorBorder",
            "Settings.ThemeColorAccent",
            "Settings.ThemeColorAccentText",
            "Settings.ThemeColorSelection",
            "Settings.ThemeColorSelectionText",
            "Settings.ThemeColorMapBackground",
            "Settings.ThemeColorError",
            "Settings.PreviewPrimaryAction",
            "Settings.PreviewSecondaryAction"
        };
        foreach (var key in themeUiKeys) {
            Assert.True(strings.TryGetValue(key, out var value), $"Missing localized theme UI string '{key}' for {languageId}.");
            Assert.NotEqual(english[key], value);
        }
    }

    [Fact]
    public void SettingsBackLabel_IsLocalizedAcrossSupportedLanguages() {
        var englishLabel = ReadResourceStrings("en")["Settings.Back"];
        var languageIds = new[] { "en", "zh-Hans", "zh-Hant", "ja", "de", "ru", "uk", "be", "ce", "sr" };

        foreach (var languageId in languageIds) {
            var strings = ReadResourceStrings(languageId);
            Assert.True(strings.TryGetValue("Settings.Back", out var label), $"Missing localized settings back label for {languageId}.");
            if (languageId != "en") Assert.NotEqual(englishLabel, label);
        }
    }

    [Fact]
    public void AddImageLabel_IsLocalizedAcrossSupportedLanguages() {
        var englishLabel = ReadResourceStrings("en")["Main.Layers.AddImage"];
        var languageIds = new[] { "en", "zh-Hans", "zh-Hant", "ja", "de", "ru", "uk", "be", "ce", "sr" };

        foreach (var languageId in languageIds) {
            var strings = ReadResourceStrings(languageId);
            Assert.True(strings.TryGetValue("Main.Layers.AddImage", out var label), $"Missing localized add-image label for {languageId}.");
            Assert.False(string.IsNullOrWhiteSpace(label));
            if (languageId != "en") Assert.NotEqual(englishLabel, label);
        }

        Assert.Equal("添加图片", ReadResourceStrings("zh-Hans")["Main.Layers.AddImage"]);
    }

    public static IEnumerable<object[]> AddedLanguageIdsData => AddedLanguageIds.Select(static id => new object[] { id });

    private static Dictionary<string, string> ReadResourceStrings(string languageId) {
        var path = Path.Combine(GetRepositoryRoot(), "src", "WPF-OpenStreetmap-Editor", "Localization", $"Strings.{languageId}.xaml");
        var document = XDocument.Load(path);
        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        foreach (var element in document.Root?.Elements() ?? []) {
            var key = (string?)element.Attribute(x + "Key");
            if (key is null) continue;

            Assert.True(strings.TryAdd(key, element.Value), $"Duplicate localization key '{key}' in {path}.");
        }

        return strings;
    }

    private static string[] GetFormatPlaceholders(string value) {
        return Regex.Matches(value, @"\{\d+(?::[^}]*)?\}")
            .Select(static match => match.Value)
            .Order()
            .ToArray();
    }

    private static string GetRepositoryRoot() {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null) {
            if (File.Exists(Path.Combine(directory.FullName, "WPF-OpenStreetmap-Editor.slnx"))) {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not find the repository root from the test output directory.");
    }
}
