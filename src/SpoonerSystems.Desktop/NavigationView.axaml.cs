using System.Net.Http.Json;
using System.Text.Json;
using Avalonia.Controls;

namespace SpoonerSystems.Desktop;

public sealed partial class NavigationView : UserControl
{
    private MainWindow owner = null!;
    private Site? selected, start;
    private readonly List<Site> stops = [];
    private Site[] markers = [], missions = [];
    private MarkerList? saved;
    private bool updating, syncing, trackedStart;
    private long retryAt;
    private string? missionKey;
    private int mode => Mode.SelectedIndex;
    private static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d;
    private string? SelectedMarker => selected?.Kind == "marker" ? selected.Id[5..] : null;
    private Drive Drive => (Drive)Drives.SelectedItem!;

    public NavigationView()
    {
        InitializeComponent();
        ModelHost.Content=SiteCanvas;
        ResetSite.Click+=(_,_)=>SiteCanvas.Reset(false);
        CloseSite.Click+=(_,_)=>HideModel();
        InspectSite.Click+=async (_,_)=>await ShowModel();
        DetachedFromVisualTree+=(_,_)=>HideModel();
        CloudLayer.IsCheckedChanged+=(_,_)=>{ Scene.AtmosphereEnabled=CloudLayer.IsChecked==true; Scene.InvalidateVisual(); };
        ModelLayer.IsCheckedChanged+=(_,_)=>{ Scene.ModelsEnabled=ModelLayer.IsChecked==true; Scene.InvalidateVisual(); };
        Systems.ItemsSource = StarAtlas.Systems.Select(StarAtlas.Title).Prepend(Appearance.Translate("All systems")).ToArray();
        Mode.ItemsSource = new[] { "Locations", "Course", "Saved markers", "Save / edit", "Mission pins", "Danger", "Party" }.Select(Appearance.Translate).ToArray();
        Filter.ItemsSource = new[] { "All locations", "Planets & moons", "Stations", "Landing zones", "Outposts", "Jump gates", "Orbital markers" }
            .Concat(StarAtlas.ServiceNames).Select(Appearance.Translate).ToArray();
        Drives.ItemsSource = StarAtlas.Drives;
        Systems.SelectedIndex = Mode.SelectedIndex = Filter.SelectedIndex = Drives.SelectedIndex = 0;
        Systems.SelectionChanged += (_, _) =>
        {
            if (updating || Systems.SelectedIndex < 0) return;
            Follow.IsChecked = false;
            ShowSystem(Systems.SelectedIndex == 0 ? MapScene.AllSystems : StarAtlas.Systems[Systems.SelectedIndex - 1]);
            Mode.SelectedIndex = 0;
            Query.Text = "";
            Select(null);
            Refresh();
        };
        Query.TextChanged += (_, _) => { if (!string.IsNullOrEmpty(Query.Text)) Mode.SelectedIndex = 0; Refresh(); };
        Filter.SelectionChanged += (_, _) => { Mode.SelectedIndex = 0; Refresh(); };
        Mode.SelectionChanged += (_, _) =>
        {
            Refresh();
            if (mode == 3) { Follow.IsChecked = false; PrepareMarker(); }
        };
        Drives.SelectionChanged += (_, _) =>
        {
            if (Drives.SelectedItem == null) return;
            owner.Keep("drive", new[] { Drive.Name });
            Recalculate();
        };
        List.SelectionChanged += (_, _) =>
        {
            if (updating || List.SelectedItem is not MapRow row) return;
            Follow.IsChecked = false;
            Select(row.Site);
            if (mode == 1 || row.Site.Local || row.Site.SystemId != Scene.SystemId) Center(row.Site);
        };
        Scene.SystemPicked += id => Systems.SelectedIndex = Array.IndexOf(StarAtlas.Systems, id) + 1;
        Scene.Picked += place => { Follow.IsChecked = false; Select(place); };
        Scene.Opened += place => { Follow.IsChecked = false; Select(place); Center(place); };
        Minor.IsCheckedChanged += (_, _) => { Scene.ShowMinor = Minor.IsChecked == true; Scene.InvalidateVisual(); };
        Overview.Click += (_, _) => { Follow.IsChecked = false; ShowSystem(Scene.Body == null ? MapScene.AllSystems : Scene.SystemId); Refresh(); };
        FocusSite.Click += (_, _) => { if (selected != null) Center(selected); };
        Minus.Click += (_, _) => Scene.Magnify(1 / 1.5);
        Plus.Click += (_, _) => Scene.Magnify(1.5);
        Start.Click += (_, _) =>
        {
            if (selected == null) return;
            start = selected;
            trackedStart = false;
            stops.Clear();
            Recalculate();
        };
        Plot.Click += (_, _) => PlotSelected(false);
        Append.Click += (_, _) => PlotSelected(true);
        Optimize.Click+=async (_,_)=>await OptimizeStops();
        SetupReporting();
        CheckPosition.Click+=async (_,_)=>{ CheckPosition.IsEnabled=false; try { Status.Text=await owner.LocationCheck(); } finally { CheckPosition.IsEnabled=true; } };
        Clear.Click += (_, _) => { stops.Clear(); Recalculate(); Mode.SelectedIndex = 0; };
        Back.Click += (_, _) => { if (stops.Count > 0) stops.RemoveAt(stops.Count - 1); Recalculate(); };
        Locate.Click += (_, _) => LocatePilot();
        Follow.IsCheckedChanged += (_, _) => { if (Follow.IsChecked == true) LocatePilot(); };
        Quantum.Click += (_, _) =>
        {
            if (Scene.Target == null) return;
            Follow.IsChecked = false;
            Select(Scene.Target);
            Center(Scene.Target);
        };
        Mark.Click += (_, _) => SaveMarker();
        Delete.Click += async (_, _) =>
        {
            if (SelectedMarker is { } id && await Sync(new { k = saved?.K, del = new[] { id } }))
            { Select(null); Mode.SelectedIndex = 2; }
        };
        Guide.Click += async (_, _) =>
        {
            if (SelectedMarker is not { } id) return;
            var go = saved?.Go == id ? "" : id;
            if (await Sync(new { k = saved?.K, go }) && go != "")
            {
                if (Scene.Pilot != null) { start = Scene.Pilot; trackedStart = true; }
                if (start != null) PlotSelected(false);
                else Status.Text = Appearance.Translate("Marker selected for guidance. Set a start or wait for a game position.");
            }
        };
    }

    internal void Attach(MainWindow window)
    {
        owner = window;
        AttachReports();
        var drive = window.ReadDesk<List<string>>("drive").FirstOrDefault();
        var index = Array.FindIndex(StarAtlas.Drives, d => d.Name == drive);
        if (index >= 0) Drives.SelectedIndex = index;
        Select(null);
        Status.Text = Appearance.Translate("Select a location to set your start or use My position.");
    }

    private void LocatePilot()
    {
        if (Scene.Pilot is not { } pilot) { Status.Text = Appearance.Translate("Waiting for a known game location."); return; }
        start = pilot;
        trackedStart = true;
        Select(pilot);
        Center(pilot);
        Recalculate();
    }

    internal Site? GuideTarget => saved?.Go is { Length: > 0 } id ? markers.FirstOrDefault(m => m.Id == "mark:" + id) : null;

    internal void SyncGuide(Snapshot snapshot, bool force = false)
    {
        if (!syncing && owner.Feeds.BaseAddress != null && (force || (saved == null || snapshot.MksT > saved.V) && Environment.TickCount64 > retryAt))
            _ = Sync();
    }

    internal void Update(Snapshot snapshot, bool force = false)
    {
        SyncGuide(snapshot,force);
        var pilot = StarAtlas.Locate(snapshot, Now);
        var target = StarAtlas.Resolve(snapshot.Live?.Vehicle?.Qt?.Dest, pilot?.SystemId) ??
            StarAtlas.Resolve(snapshot.Nav?.To, pilot?.SystemId);
        bool changed = pilot != Scene.Pilot || target != Scene.Target;
        Scene.Pilot = pilot;
        Scene.Target = target;
        Locate.IsEnabled = pilot != null;
        Quantum.IsEnabled = target != null;
        var jobs = snapshot.Helper?.Missions ?? [];
        var key = JsonSerializer.Serialize(jobs.Select(j => new { j.Mid, j.Title, j.Pins, j.Objectives })) + pilot?.SystemId;
        if (key != missionKey)
        {
            missionKey = key;
            missions = jobs.SelectMany(j => MapDestinations.ForMission(j, pilot?.SystemId))
                .Select(p => p.Place).OfType<Site>().DistinctBy(s => s.Id).ToArray();
            Scene.Pins = [..markers, ..missions, ..partySites];
            changed = true;
        }
        if (!force && !changed) return;
        if (pilot != null && (trackedStart || start == null))
        {
            trackedStart = true;
            start = pilot;
            Recalculate();
        }
        if (Follow.IsChecked == true && pilot != null) { Select(pilot); Center(pilot); }
        if (pilot == null && trackedStart)
        {
            trackedStart = false;
            Status.Text = Appearance.Translate("Position unavailable. Course retains the last known start.");
        }
        Refresh();
        Scene.InvalidateVisual();
    }

    private void ShowSystem(string system)
    {
        updating = true;
        Systems.SelectedIndex = Array.IndexOf(StarAtlas.Systems, system) + 1;
        HideModel();
        Scene.SystemView(system);
        updating = false;
    }

    private void Center(Site site)
    {
        ShowSystem(site.SystemId);
        Scene.FocusSite(site);
        if (mode == 0 && string.IsNullOrWhiteSpace(Query.Text)) Refresh();
    }

    private void Select(Site? site)
    {
        bool newSelection = selected?.Id != site?.Id;
        if(newSelection) HideModel();
        InspectSite.IsVisible=site!=null && (site.Id=="Nyx1" || MapModels.Paths.ContainsKey(site.Id));
        Scene.Selection = selected = site;
        Title.Text = site?.Name ?? Appearance.Translate("Navigation");
        Info.Text = site == null ? Appearance.Translate("Choose a location or search across systems.") :
            $"{site.Label}   ·   {site.Context}" + (site.Local ? $"   ·   {StarAtlas.Title(site.SystemId)}" : "");
        var services = site == null ? [] : StarAtlas.ServiceNames.Where((_, i) => Has(site, StarAtlas.Services[i])).ToArray();
        string distance = start != null && site != null && start.SystemId == site.SystemId && start.Id != site.Id ?
            Km.Distance(start.DistanceTo(site, Now)) + " direct" : "";
        Details.Text = site == null ? Appearance.Translate("Double-click a body for a closer view.") :
            string.Join("   ·   ", new[] { distance, start?.CourseTo(site) ?? "", site.Coordinates,
                MarkerCode.Sun(site,Now),site.Note, string.Join(", ", services) }.Where(s => s != ""));
        Details.IsVisible = Details.Text != "";
        ToolTip.SetTip(Details, Details.Text);
        Start.IsEnabled = FocusSite.IsEnabled = site != null;
        Plot.IsEnabled = site != null && start != null && start.Id != site.Id;
        Append.IsEnabled = site != null && start != null && (stops.LastOrDefault() ?? start).Id != site.Id;
        if (mode == 3 && newSelection) PrepareMarker();
        Scene.InvalidateVisual();
    }

    private static bool Has(Site site, string key) => site.Services.Split(' ').Contains(key);
    private IEnumerable<MapRow> Browse()
    {
        string query = StarAtlas.Key(Query.Text ?? "");
        int filter = Filter.SelectedIndex;
        var system = Scene.SystemId;
        var sites = StarAtlas.Places.Where(s => (query.Length > 0 ?
            s.Search.Contains(query) || StarAtlas.Key(s.Context + s.Name).Contains(query) :
            (system == MapScene.AllSystems || s.SystemId == system) && (filter > 0 || Scene.Body == null || s.Frame == Scene.Body.Id))
            && filter switch
            {
                1 => s.IsBody, 2 => s.Kind == "station", 3 => s.Kind == "lz", 4 => s.Kind == "outpost",
                5 => s.Kind == "gate", 6 => s.Kind == "orbital", >= 7 => Has(s, StarAtlas.Services[filter - 7]),
                _ => query.Length > 0 || Scene.Body != null || !s.Minor && s.Kind != "orbital"
            });
        var now = Now;
        return sites.OrderBy(s => query.Length > 0 && StarAtlas.Key(s.Name) == query ? 0 : 1)
            .ThenBy(s => filter >= 7 && start != null ? start.DistanceTo(s, now) : 0)
            .ThenBy(s => s.Kind switch { "planet" => 0, "lz" => 1, "gate" => 2, "moon" => 3, _ => 4 })
            .ThenBy(s => s.Name).Select(s => new MapRow(s, s.Name, $"{s.Label}   ·   {s.Context}" +
                (filter >= 7 && start?.SystemId == s.SystemId ? "   ·   " + Km.Distance(start.DistanceTo(s, now)) : "")));
    }

    private void Refresh()
    {
        if (updating) return;
        updating = true;
        CourseBar.IsVisible = mode == 1;
        MarkerEditor.IsVisible = mode == 3;
        List.IsVisible = mode is not (3 or 5);
        Hazards.IsVisible = mode == 5;
        var rows = mode switch
        {
            0 => Browse().ToArray(),
            1 => Scene.Route?.Legs.Select((l,i) => new MapRow(l.To, $"{i+1:00}   {l.Title}", l.Detail)).ToArray() ?? [],
            2 => markers.Select(s => new MapRow(s, (s.Id == "mark:" + saved?.Go ? "▶  " : "") + s.Name, s.Context + "   " + s.Note)).ToArray(),
            4 => missions.Select(s => new MapRow(s, s.Name, s.Context + "   " + s.Note)).ToArray(),
            6 => partySites.Select(s => new MapRow(s,s.Name,s.Note)).ToArray(),
            _ => []
        };
        var index = List.SelectedIndex;
        List.ItemsSource = rows;
        if (mode != 1) List.SelectedItem = rows.FirstOrDefault(r => r.Site.Id == selected?.Id);
        else if (index >= 0 && index < rows.Length && rows[index].Site.Id == selected?.Id) List.SelectedIndex = index;
        Empty.IsVisible = rows.Length == 0 && mode is not (3 or 5);
        Empty.Text = mode switch
        {
            1 => Appearance.Translate("Choose a start and a destination to plot a route."),
            2 => Appearance.Translate("Select a point and choose Save / edit to keep a marker."),
            4 => Appearance.Translate("No mapped mission objectives."),
            6 => Appearance.Translate("No party members sharing known locations."),
            _ => Appearance.Translate("No matches. Try another location or filter.")
        };
        updating = false;
    }

    private void PlotSelected(bool append)
    {
        if (selected == null || start == null) return;
        if (!append) stops.Clear();
        stops.Add(selected);
        Recalculate();
        Mode.SelectedIndex = 1;
        if (start.Body != "" && stops.All(s => s.Body == start.Body)) Center(start);
        else ShowSystem(start.SystemId);
    }

    private void Recalculate()
    {
        Scene.Origin = start;
        var route = Scene.Route = start == null || stops.Count == 0 ? null : NavigationRoute.Plot(start, stops, Drive, Now);
        Totals.Text = route == null ? "" : $"{Km.Distance(route.Distance)}   ·   {NavigationRoute.Duration(route.Seconds)}";
        Optimize.IsEnabled = !optimizing && start!=null && stops.Count is >=2 and <=24;
        Back.IsEnabled = Clear.IsEnabled = stops.Count > 0;
        if (start != null)
            Status.Text = $"{(trackedStart ? start.Kind == "fix" ? Appearance.Translate("Coordinate fix") : Appearance.Translate("Reported area") : Appearance.Translate("Start"))}   ·   {start.Name}" +
                (stops.Count == 0 ? Appearance.Translate("   /   Select a destination") : route == null ? Appearance.Translate("   /   No clear path found") :
                 $"   →   {stops.Last().Name}   ·   {Totals.Text} {Appearance.Translate("estimated")}");
        Select(selected);
        Refresh();
    }

    internal void OpenRun(IEnumerable<Waypoint> waypoints)
    {
        var input = waypoints.ToArray();
        var sites = input.Select(w => w.Place).OfType<Site>().ToList();
        if (sites.Count == 0) { owner.Feedback("No mapped stops found. Check the station or objective names."); return; }
        owner.MapPage.IsSelected = true;
        Follow.IsChecked = false;
        stops.Clear();
        if (Scene.Pilot != null) { start = Scene.Pilot; trackedStart = true; }
        if (start == null) { start = sites[0]; trackedStart = false; }
        foreach (var site in sites)
            if ((stops.LastOrDefault() ?? start).Id != site.Id) stops.Add(site);
        Select(sites.Last());
        Recalculate();
        Mode.SelectedIndex = stops.Count == 0 ? 0 : 1;
        if (stops.Count == 0) Center(start);
        else ShowSystem(start.SystemId);
        var missing = input.Where(w => w.Place == null).Select(w => w.Name).Distinct().ToArray();
        if (missing.Length != 0) Status.Text += Appearance.Translate("   ·   Unmapped   ") + string.Join(", ", missing);
        ToolTip.SetTip(Status, Status.Text);
    }

    private void PrepareMarker(bool keepDraft = false)
    {
        if (!keepDraft && owner?.Preferences != null)
        {
            ShareCode.Text="";
            Recipient.ItemsSource=owner.Preferences.Contacts;
            OrgRecipient.IsVisible = OrgWarning.IsVisible = SendOrgPoint.IsVisible = false;
        }
        if (!keepDraft)
        {
            MarkerName.Text = selected?.Name;
            Note.Text = selected?.Kind == "marker" ? selected.Note : "";
        }
        Mark.Content = Appearance.Translate(SelectedMarker == null ? "Save marker" : "Update");
        Guide.IsVisible = Delete.IsVisible = SelectedMarker != null;
        Guide.Content = Appearance.Translate(SelectedMarker == saved?.Go ? "Stop guide" : "Guide");
        MarkStatus.Text = saved == null ? Appearance.Translate("Marker service unavailable.") :
            selected == null || selected.IsBody ? Appearance.Translate("Select a surface site, orbital marker or coordinate fix first.") :
            Appearance.Translate("Shared with the local web dashboard. Click bare ground on a globe to pick a point.");
        EnableMarkerActions();
    }

    private void EnableMarkerActions()
    {
        Mark.IsEnabled = Guide.IsEnabled = Delete.IsEnabled = saved != null && !syncing && selected is { IsBody: false };
    }

    private async void SaveMarker()
    {
        if (selected == null || saved == null) return;
        if (string.IsNullOrWhiteSpace(MarkerName.Text)) { MarkStatus.Text = Appearance.Translate("Enter a marker name."); return; }
        var name = MarkerName.Text.Trim();
        var note = Note.Text?.Trim() ?? "";
        var id = SelectedMarker;
        bool success;
        if (id == null)
        {
            var point = SavedPoint.Create(selected, Now, name, note);
            id = point.Id;
            success = await Sync(new { k = saved.K, put = new[] { point } });
        }
        else success = await Sync(new { k = saved.K, set = new[] { new { id, name, note } } });
        if (!success) return;
        Select(markers.FirstOrDefault(s => s.Id == "mark:" + id));
        Mode.SelectedIndex = 2;
    }

    private async Task<bool> Sync(object? edit = null)
    {
        if (syncing || owner.Feeds.BaseAddress == null || owner.Stop.IsCancellationRequested) return false;
        syncing = true;
        EnableMarkerActions();
        try
        {
            MarkerList? doc;
            if (edit == null) doc = await owner.Feeds.GetFromJsonAsync<MarkerList>("api/marks", owner.Stop);
            else
            {
                using var response = await owner.Feeds.PostAsJsonAsync("api/marks", edit, owner.Stop);
                response.EnsureSuccessStatusCode();
                doc = await response.Content.ReadFromJsonAsync<MarkerList>(owner.Stop);
            }
            if (doc is not { Ok: true, Marks: not null }) throw new JsonException();
            saved = doc;
            markers = doc.Marks.Select(m => m.Convert()).OfType<Site>().ToArray();
            if (SelectedMarker != null) Select(markers.FirstOrDefault(s => s.Id == selected?.Id));
            Scene.Pins = [..markers, ..missions, ..partySites];
            Scene.InvalidateVisual();
            if (mode == 3) PrepareMarker(keepDraft: true);
            if (mode == 2) Refresh();
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            retryAt = Environment.TickCount64 + 5000;
            MarkStatus.Text = Appearance.Translate("Could not sync markers. Reopen the map to retry.");
            return false;
        }
        finally { syncing = false; EnableMarkerActions(); }
    }
}
