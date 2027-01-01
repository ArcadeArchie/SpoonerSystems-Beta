using System.Text.Json;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    [Fact]
    public void Desktop_messages_cover_every_language_and_preserve_commands()
    {
        using var stream = typeof(Appearance).Assembly.GetManifestResourceStream("desktop.json")!;
        using var document = JsonDocument.Parse(stream);
        var locales = document.RootElement;
        var keys = locales.GetProperty("de").EnumerateObject().Select(e => e.Name).Order().ToArray();
        Assert.Equal(keys.Length, keys.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var language in Appearance.Languages.Skip(1))
        {
            var messages = locales.GetProperty(language);
            Assert.Equal(keys, messages.EnumerateObject().Select(e => e.Name).Order().ToArray());
            var words = Appearance.Words(DashboardServer.DistributionDirectory, language);
            foreach (var entry in messages.EnumerateObject())
            {
                Assert.False(string.IsNullOrWhiteSpace(entry.Value.GetString()), language + " / " + entry.Name);
                foreach (var token in new[] { "SPOONER_ALLOW_GAME_WRITES=1", "/showlocation", "actionmaps.xml", "USER.cfg", "Update-Spooner.ps1", "yyyy-MM-dd HH:mm", "shoulderl+a" })
                    if (entry.Name.Contains(token)) Assert.Contains(token, words[entry.Name]);
            }
            Assert.NotEqual("No active party", words["No active party"]);
            Assert.NotEqual("No matches for these filters.", words["No matches for these filters."]);
            Assert.EndsWith("   ", words["Party code   "]);
            foreach (var template in new[] { "Press {0} again within {1} seconds to confirm.", "Send {0} diagnostics to {1}?" })
            {
                string formatted = string.Format(words[template], "Alpha {0}", "42");
                Assert.Contains("Alpha {0}", formatted);
                Assert.Contains("42", formatted);
            }
        }
    }
}
