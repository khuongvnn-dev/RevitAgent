namespace RevitAgent.Tests
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Xml.Linq;
    using RevitAgent.Host.Config;
    using RevitAgent.Host.Services;
    using Xunit;

    public class ThemeTests
    {
        private static readonly string[] PossibleDarkThemePaths = new[]
        {
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "Themes", "DarkTheme.xaml"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "..", "src", "RevitAgent.Host", "Resources", "Themes", "DarkTheme.xaml"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "src", "RevitAgent.Host", "Resources", "Themes", "DarkTheme.xaml"),
            Path.Combine(Directory.GetCurrentDirectory(), "Resources", "Themes", "DarkTheme.xaml"),
            Path.Combine(Directory.GetCurrentDirectory(), "src", "RevitAgent.Host", "Resources", "Themes", "DarkTheme.xaml")
        };

        private static readonly string[] PossibleLightThemePaths = new[]
        {
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "Themes", "LightTheme.xaml"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "..", "src", "RevitAgent.Host", "Resources", "Themes", "LightTheme.xaml"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "src", "RevitAgent.Host", "Resources", "Themes", "LightTheme.xaml"),
            Path.Combine(Directory.GetCurrentDirectory(), "Resources", "Themes", "LightTheme.xaml"),
            Path.Combine(Directory.GetCurrentDirectory(), "src", "RevitAgent.Host", "Resources", "Themes", "LightTheme.xaml")
        };

        private static string ResolvePath(string[] candidates)
        {
            foreach (var path in candidates)
            {
                string full = Path.GetFullPath(path);
                if (File.Exists(full))
                {
                    return full;
                }
            }
            throw new FileNotFoundException($"Cannot locate theme file in candidates: {string.Join(", ", candidates)}");
        }

        private static Dictionary<string, string> ParseDictionaryKeys(string filePath)
        {
            var doc = XDocument.Load(filePath);
            var xNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
            var result = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var element in doc.Root!.Elements())
            {
                var keyAttr = element.Attribute(xNamespace + "Key") ?? element.Attribute("Key");
                if (keyAttr != null)
                {
                    var colorAttr = element.Attribute("Color");
                    result[keyAttr.Value] = colorAttr?.Value ?? element.Value;
                }
            }

            return result;
        }

        [Fact]
        public void ThemeService_InitializesWithSystemMode_AndResolvesActiveTheme()
        {
            // Arrange & Act
            using var service = new ThemeService();

            // Assert
            Assert.Equal(ThemeService.ModeSystem, service.ThemeMode);
            Assert.True(service.ActiveTheme == ThemeService.ThemeDark || service.ActiveTheme == ThemeService.ThemeLight);
            Assert.Equal(3, service.SupportedThemeModes.Count);
        }

        [Fact]
        public void ThemeService_SetThemeMode_DarkAndLight_UpdatesActiveThemeAndFiresEvent()
        {
            // Arrange
            using var service = new ThemeService();
            string? capturedTheme = null;
            service.ThemeChanged += t => capturedTheme = t;

            // Act - Set Dark
            service.SetThemeMode(ThemeService.ModeDark);
            Assert.Equal(ThemeService.ModeDark, service.ThemeMode);
            Assert.Equal(ThemeService.ThemeDark, service.ActiveTheme);
            Assert.Equal(ThemeService.ThemeDark, capturedTheme);

            // Act - Set Light
            service.SetThemeMode(ThemeService.ModeLight);
            Assert.Equal(ThemeService.ModeLight, service.ThemeMode);
            Assert.Equal(ThemeService.ThemeLight, service.ActiveTheme);
            Assert.Equal(ThemeService.ThemeLight, capturedTheme);
        }

        [Fact]
        public void ThemeService_NormalizeThemeMode_HandlesNullAndWhitespaceGracefully()
        {
            Assert.Equal(ThemeService.ModeSystem, ThemeService.NormalizeThemeMode(null));
            Assert.Equal(ThemeService.ModeSystem, ThemeService.NormalizeThemeMode("   "));
            Assert.Equal(ThemeService.ModeSystem, ThemeService.NormalizeThemeMode("invalid_mode"));
            Assert.Equal(ThemeService.ModeDark, ThemeService.NormalizeThemeMode("dark"));
            Assert.Equal(ThemeService.ModeLight, ThemeService.NormalizeThemeMode("LIGHT"));
        }

        [Fact]
        public void ThemeDetection_GetIsSystemInLightTheme_RunsSafelyWithoutThrowing()
        {
            // Act & Assert: Must not throw exceptions regardless of environment
            bool isLight = ThemeService.GetIsSystemInLightTheme();
            Assert.True(isLight || !isLight); // Valid bool returned
        }

        [Fact]
        public void ThemeDictionaries_DarkAndLight_Have100PercentSymmetricColorKeys()
        {
            // Arrange
            string darkPath = ResolvePath(PossibleDarkThemePaths);
            string lightPath = ResolvePath(PossibleLightThemePaths);

            var darkDict = ParseDictionaryKeys(darkPath);
            var lightDict = ParseDictionaryKeys(lightPath);

            // Assert: Catalog size
            Assert.True(darkDict.Count >= 25, $"DarkTheme should have >= 25 keys, found {darkDict.Count}");
            Assert.True(lightDict.Count >= 25, $"LightTheme should have >= 25 keys, found {lightDict.Count}");

            // Act: Symmetry check
            var missingInLight = darkDict.Keys.Except(lightDict.Keys).ToList();
            var missingInDark = lightDict.Keys.Except(darkDict.Keys).ToList();

            // Assert: Exact 100% Symmetry
            Assert.True(missingInLight.Count == 0, $"Keys in DarkTheme missing in LightTheme: {string.Join(", ", missingInLight)}");
            Assert.True(missingInDark.Count == 0, $"Keys in LightTheme missing in DarkTheme: {string.Join(", ", missingInDark)}");
            Assert.Equal(darkDict.Count, lightDict.Count);

            // Assert: Essential semantic color tokens are present
            string[] requiredTokens = { "BrushFilm", "BrushSheet", "BrushInk", "BrushSoft", "BrushAct", "BrushOk", "BrushWait", "BrushStop", "BrushBand", "BrushToast" };

            foreach (var token in requiredTokens)
            {
                Assert.True(darkDict.ContainsKey(token), $"DarkTheme missing essential token '{token}'");
                Assert.True(lightDict.ContainsKey(token), $"LightTheme missing essential token '{token}'");
            }
        }

        [Fact]
        public void AppConfig_ThemeMode_RoundtripPersistence_PreservesValue()
        {
            // Arrange
            string tempFile = Path.Combine(Path.GetTempPath(), "test_theme_config_" + Guid.NewGuid().ToString("N") + ".enc");
            try
            {
                var manager = new EncryptedConfigManager(tempFile);
                var config = new AppConfig
                {
                    ThemeMode = ThemeService.ModeLight,
                    Language = "en-US"
                };

                // Act - Save
                manager.SaveConfig(config);

                // Act - Load
                var loaded = manager.LoadConfig();

                // Assert
                Assert.Equal(ThemeService.ModeLight, loaded.ThemeMode);
                Assert.Equal("en-US", loaded.Language);
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    try { File.Delete(tempFile); } catch { }
                }
            }
        }

        [Fact]
        public void EveryThemeColourUsedByTheDashboard_ExistsInBothThemes_AndNoneIsLeftOver()
        {
            var dark = ParseDictionaryKeys(ResolvePath(PossibleDarkThemePaths));
            var hostDir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(HostXamlResourceTests.HostFile("App.xaml"))!));
            var used = Directory.GetFiles(hostDir, "*.*", SearchOption.AllDirectories)
                .Where(f => (f.EndsWith(".xaml", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal)) && !f.EndsWith("Theme.xaml", StringComparison.Ordinal))
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), @"\bBrush[A-Z]\w+").Select(m => m.Value))
                .ToHashSet(StringComparer.Ordinal);

            var missing = used.Where(k => k.StartsWith("Brush", StringComparison.Ordinal) && !dark.ContainsKey(k) && !Known.Contains(k)).ToList();
            Assert.True(missing.Count == 0, "Colours used but in no theme: " + string.Join(", ", missing));
            var unused = dark.Keys.Where(k => !used.Contains(k)).ToList();
            Assert.True(unused.Count == 0, "Colours nobody uses: " + string.Join(", ", unused));
        }

        /// <summary>WPF type names that start like a colour token.</summary>
        private static readonly string[] Known = { "BrushConverter", "BrushMappingMode" };
    }
}
