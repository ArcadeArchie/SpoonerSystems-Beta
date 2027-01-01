using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using SpoonerSystems.Server;

namespace SpoonerSystems.Desktop;

internal sealed class Playtime
{
    public long Milliseconds { get; set; }
    private long? last;
    internal void Tick(bool live, long now)
    {
        if (live && last is long then && now - then is > 0 and < 10000) Milliseconds += now - then;
        last = live ? now : null;
    }
}

public sealed partial class MainWindow
{
    private Playtime playtime = new();
    private long savedTime, landedAt;
    private bool landingOpen, automaticDrawer;
    private bool? gearDown;
    private readonly TranslateTransform slide = new(-365, 0);
    private DashboardPanel landing = null!;

    private void InitializeCockpit()
    {
        Shell.LandingPages ??= ["FlightPage"];
        playtime = ReadDesk<Playtime>("playtime");
        savedTime = playtime.Milliseconds;
        LandingContent.Content = landing = new DashboardPanel("landing", Board, 166);
        LandingDrawer.RenderTransform = slide;
        slide.Transitions = [new DoubleTransition { Property = TranslateTransform.XProperty, Duration = TimeSpan.FromMilliseconds(210) }];
        WheelLayer.PointerPressed += (_, e) => { if (e.Source == WheelLayer) WheelLayer.IsVisible = false; };
        LayoutTools.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && LayoutTools.IsVisible) CloseCockpitTools();
        };
    }

    private void SavePlaytime()
    {
        if (savedTime == playtime.Milliseconds) return;
        if (Keep("playtime", playtime)) savedTime = playtime.Milliseconds;
    }

    private void RefreshCockpit(Readings readings)
    {
        var now = Environment.TickCount64;
        playtime.Tick(latest.Live != null, now);
        if (playtime.Milliseconds - savedTime >= 20000) SavePlaytime();
        var minutes = playtime.Milliseconds / 60000;
        PlayClock.Text = $"{minutes / 60} h {minutes % 60:00} m";
        OpenWheel.IsVisible = Pages.SelectedItem == null || Pages.SelectedItem == FlightPage || GroundPage.IsSelected || FootPage.IsSelected;
        OpenWheel.Content = Appearance.Translate(FootPage.IsSelected ? "EMOTES" : "SHIP WHEEL");
        bool enabled = draft == null && Pages.SelectedItem is TabItem tab && Shell.LandingPages.Contains(tab.Name!);
        if (!enabled)
        {
            if (landingOpen) ShowLanding(false);
            gearDown = null;
        }
        else
        {
            var flight = latest.Live?.Vehicle?.Flight;
            bool? down = readings.Ground || flight?.Gear == null ? null : flight.Gear is "deployed" or "deploying" or "down";
            if (Shell.AutoLanding && down.HasValue && gearDown.HasValue && gearDown != down && !WheelLayer.IsVisible)
                ShowLanding(down.Value, true);
            gearDown = down;
            if (automaticDrawer && flight?.Landed == true)
            {
                if (landedAt == 0) landedAt = now;
                if (now - landedAt >= 5000) ShowLanding(false);
            }
            else landedAt = 0;
            if (automaticDrawer && down == null) ShowLanding(false);
            if (landingOpen) landing.Update(readings, this);
        }
        LandingTab.IsVisible = enabled && !landingOpen;
    }

    private void ShowLanding(bool open, bool automatic = false)
    {
        landingOpen = open;
        automaticDrawer = open && automatic;
        landedAt = 0;
        slide.X = open ? 0 : -365;
        LandingDrawer.IsEnabled = LandingDrawer.IsHitTestVisible = open;
        LandingTab.IsVisible = !open && draft == null && Pages.SelectedItem is TabItem tab && Shell.LandingPages.Contains(tab.Name!);
        if (!open) return;
        AddLanding.IsEnabled = Workspace.IsEffectivelyVisible && layout.Tiles.All(t => t.Id != "landing");
        landing.Update(new Readings(latest), this);
    }

    private void CloseCockpitTools()
    {
        WheelLayer.IsVisible = false;
        ShowLanding(false);
        gearDown = null;
    }

    private void FloatLanding(object? sender, RoutedEventArgs e) { ShowLanding(false); FloatPanel("landing"); }
    private void PinLanding(object? sender, RoutedEventArgs e)
    {
        if (!Workspace.IsEffectivelyVisible || layout.Tiles.Any(t => t.Id == "landing")) return;
        ShowLanding(false);
        BeginLayout(sender, e);
        Available.SelectedItem = DashboardLayout.Names["landing"];
        AddPanel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private void ToggleLanding(object? sender, RoutedEventArgs e) => ShowLanding(!landingOpen);

    private void ToggleWheel(object? sender, RoutedEventArgs e)
    {
        if (WheelLayer.IsVisible) { WheelLayer.IsVisible = false; return; }
        ShowLanding(false);
        WheelLayer.IsVisible = true;
        DrawWheel(FootPage.IsSelected ? "Emotes" : "Ship", 0);
    }

    private void DrawWheel(string group, int index)
    {
        Radial.Children.Clear();
        pins ??= ReadDesk<HashSet<string>>("deck");
        bool Pinned(string id) => pins.Contains(id) || favorites.Contains(id);
        var foot = FootPage.IsSelected;
        string[] groups = foot ? ["Emotes", "Greet", "Happy", "Upset", "Rest", "On foot", "Favorites"] :
            ["Ship", "Flight", "Weapons", "Power", "Mining", "Salvage", "Favorites"];
        var ids = DashboardServer.DeckActions.Where(id => group == "Favorites" ? Pinned(id) && InDeck(id, groups[0]) : InDeck(id, group))
            .OrderByDescending(Pinned).ToArray();
        int count = Math.Max(1, (ids.Length + 7) / 8);
        var status = LabText(ids.Length == 0 ? Appearance.Translate("Pin controls in Deck") : $"{index + 1} / {count}");
        status.TextAlignment = TextAlignment.Center;
        status.MaxLines = 3;
        void Place(Control control, double x, double y)
        {
            Canvas.SetLeft(control, x); Canvas.SetTop(control, y);
            Radial.Children.Add(control);
        }
        Button Tool(string name, Action action)
        {
            var b = new Button { Content = Appearance.Translate(name), HorizontalContentAlignment = HorizontalAlignment.Center };
            b.Click += (_, _) => action();
            return b;
        }
        Place(new Avalonia.Controls.Shapes.Ellipse
        {
            Width = 488,
            Height = 390,
            Stroke = DashboardTheme.Outline,
            StrokeThickness = 2,
            Fill = DashboardTheme.Background
        }, 86, 55);
        var picker = new ComboBox { ItemsSource = groups, SelectedItem = group, Width = 174, ItemTemplate = Appearance.LocalizedChoice };
        picker.SelectionChanged += (_, _) => { if (picker.SelectedItem is string value && value != group) DrawWheel(value, 0); };
        var nav = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 6,
            Children ={Tool("‹",()=>DrawWheel(group,(index+count-1)%count)), Tool("Close",()=>WheelLayer.IsVisible=false),
                Tool("›",()=>DrawWheel(group,(index+1)%count))}
        };
        Place(new StackPanel { Width = 184, Spacing = 10, Children = { picker, nav, status } }, 238, 185);
        int i = 0;
        foreach (var id in ids.Skip(index * 8).Take(8))
        {
            var action = InstrumentBinding(id);
            string label = ControlLabel(id, action?.Label);
            var text = LabText(Appearance.Translate(label) + "\n" + (action == null ? "Game API" : ActionRow.Format(action.Keys)));
            text.TextAlignment = TextAlignment.Center;
            text.MaxLines = 4;
            var button = new Button
            {
                Content = text,
                Width = 164,
                Height = 88,
                CornerRadius = new CornerRadius(18),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(6),
                Background = DashboardTheme.Plate,
                BorderBrush = Pinned(id) ? DashboardTheme.Amber : DashboardTheme.Highlight
            };
            WireAction(button, status, id, label);
            double angle = Math.Tau * i++ / 8;
            Place(button, 248 + 244 * Math.Sin(angle), 206 - 195 * Math.Cos(angle));
        }
    }
}
