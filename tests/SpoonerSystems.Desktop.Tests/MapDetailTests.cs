using System.Text.Json;
using Avalonia.Headless;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    [Fact]
    public async Task Map_displays_a_selected_station_and_nyx_terraformers()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        await session.Dispatch<bool>(async () =>
        {
            var window = new MainWindow(null);
            window.Show();
            try
            {
                window.MapPage.IsSelected = true;
                var scene = window.Navigation.Scene;
                var map = window.Navigation;
                map.Query.Text = "Endless Odyssey";
                await Until(() => map.List.ItemCount == 1);
                map.List.SelectedIndex = 0;
                Click(map.FocusSite);
                Assert.True(map.InspectSite.IsVisible);
                Render(window, "station-loading");
                await Until(() => scene.LoadedModels > 0);
                Render(window, "station");
                Click(map.InspectSite);
                await Until(() => map.SiteCanvas.Ready);
                Render(window, "station-detail");
                Click(map.CloseSite);
                Assert.Null(map.SiteCanvas.Model);
                scene.Selection = null;
                scene.FocusSite(StarAtlas.Index["Nyx1"]);
                int loaded = scene.LoadedModels;
                Render(window, "nyx-loading");
                await Until(() => scene.LoadedModels > loaded);
                Render(window, "nyx-detail");
            }
            finally { window.Close(); }
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public void Map_landmarks_decode_all_referenced_models_and_nyx_axes()
    {
        Assert.Equal(62, MapModels.Genesis.Length);
        Assert.All(MapModels.Genesis, p => Assert.Equal(1, p.Length, 8));
        Assert.True(StarAtlas.Places.Count(p => MapModels.Paths.ContainsKey(p.Id)) > 500);
        foreach (var name in MapModels.Paths.Values.Append("terraformer").Distinct())
        {
            var model = MapModels.Load(name, false);
            Assert.NotEmpty(model.Parts[0].Mesh.Indices);
        }
    }

    [Fact]
    public void Map_party_recipients_exclude_self_missing_and_duplicate_ids()
    {
        var doc = JsonSerializer.Deserialize<JsonElement>("""
            {"members":[{"id":"me","fid":"one"},{"id":"a","fid":"two"},{"id":"b"},{"id":"c","fid":"two"},{"id":"d","fid":"one"}]}
            """);
        Assert.Equal(["two"], NavigationView.Recipients(doc, "one", "me"));
    }
}
