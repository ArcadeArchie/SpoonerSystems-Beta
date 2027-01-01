using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace SpoonerSystems.Desktop;

internal sealed record SavedPanels(Dictionary<string, string> Panels, WindowSettings Bounds);

internal sealed class PanelWindow : Window
{
    internal InstrumentBoard Board { get; } = new() { Margin = new Thickness(8, 0, 8, 8) };
    internal Dictionary<string, string> Panels { get; }
    private WindowSettings? normal;
    private int? originalStyle;
    internal bool ClickThrough(bool on) => DesktopWindows.Pass(this,on,ref originalStyle);

    internal PanelWindow(MainWindow main, Dictionary<string, string> panels, WindowSettings? saved)
    {
        Panels = panels;
        Board.Owner = main;
        Classes.Add("compact");
        Width = 480;
        Height = 396;
        MinWidth = 358;
        MinHeight = 210;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var pin = new ToggleButton { Content = Appearance.Translate("ALWAYS ON TOP"), Classes = { "tool" } };
        pin.Click += (_, _) => Topmost = pin.IsChecked == true;
        var displays = new Button { Content = Appearance.Translate("DISPLAYS"), Classes = { "tool" } };
        var pass = new Button { Content = Appearance.Translate("PASS"), Classes = { "tool" }, IsEnabled = main.TrayReady };
        ToolTip.SetTip(pass,"Click through this window. Unlock in Systems → Display or from the tray.");
        pass.Click += (_,_) => { if (!ClickThrough(true)) main.Feedback("Click-through unavailable."); };
        displays.Click += (_, _) => MainWindow.DisplayMenu(this, displays);
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(8),
            Children = { pin, displays, pass }
        };
        var scroll = new ScrollViewer { Content = Board };
        scroll.SizeChanged += (_, e) => Board.Height = Math.Max(0, e.NewSize.Height - Board.Margin.Bottom);
        Grid.SetRow(scroll, 1);
        Content = new Grid { RowDefinitions = new("Auto,*"), Children = { tools, scroll } };
        Appearance.Apply(this);
        foreach (var (id, panel) in Board.Panels) main.PanelMenu(panel, id, this);
        saved?.Apply(this);
        normal = saved;
        pin.IsChecked = Topmost;
        PositionChanged += (_, _) => Remember();
        SizeChanged += (_, _) => { Remember(); Reflow(); };
        Reflow();
    }

    private void Remember()
    {
        if (IsVisible && WindowState == WindowState.Normal && Bounds.Width >= MinWidth && Bounds.Height >= MinHeight)
            normal = new(Bounds.Width, Bounds.Height, Position.X, Position.Y, Topmost, false);
    }

    internal SavedPanels SaveState() => new(Panels,
        (normal ?? new WindowSettings(Width, Height, Position.X, Position.Y, Topmost, false))
            with { Pinned = Topmost, Maximized = WindowState == WindowState.Maximized });

    internal void Reflow()
    {
        if (Panels.Count == 0) return;
        Title = string.Join("  /  ", Panels.Keys.Select(k => DashboardLayout.Names[k]));
        int columns = Math.Clamp((int)(Bounds.Width / 366), 1, Panels.Count);
        int rows = (Panels.Count + columns - 1) / columns;
        Board.ColumnDefinitions = new ColumnDefinitions(string.Join(',', Enumerable.Repeat("*", columns)));
        Board.RowDefinitions = new RowDefinitions(string.Join(',', Enumerable.Repeat("*", rows)));
        foreach (var panel in Board.Panels.Values) panel.IsVisible = false;
        int i = 0;
        foreach (var (id, accent) in Panels)
        {
            var panel = Board.Panels[id];
            panel.IsVisible = true;
            Board.Tint(id, accent);
            Grid.SetColumn(panel, i % columns);
            Grid.SetRow(panel, i / columns);
            i++;
        }
        Board.MinHeight = rows * (Panels.Count == 1 && Panels.ContainsKey("nav") ? 76 : 254) + (rows - 1) * Board.RowSpacing;
        Board.RefreshInstruments();
    }
}

public sealed partial class MainWindow
{
    internal List<PanelWindow> Floating { get; } = [];
    private string? PanelsPath => settingsPath == null ? null : Path.ChangeExtension(settingsPath, "panels.json");

    private IEnumerable<InstrumentBoard> ActiveBoards()
    {
        yield return Board;
        foreach (var window in Floating) yield return window.Board;
    }

    private void InitializePanels()
    {
        foreach (var (id, panel) in Board.Panels) PanelMenu(panel, id, null);
        bool restored = false;
        Opened += (_, _) =>
        {
            if (restored) return;
            restored = true;
            if (PanelsPath is not string path || !File.Exists(path)) return;
            try
            {
                var saved = JsonSerializer.Deserialize<SavedPanels[]>(File.ReadAllBytes(path));
                foreach (var item in saved ?? [])
                {
                    if (item?.Bounds == null || item.Panels is not { Count: > 0 } ||
                        item.Panels.Any(p => !DashboardLayout.Names.ContainsKey(p.Key) ||
                            p.Value == null || !DashboardLayout.Colors.ContainsKey(p.Value) ||
                            Floating.Any(w => w.Panels.ContainsKey(p.Key)))) continue;
                    ShowPanels(item.Panels, item.Bounds);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { Trace.WriteLine(ex.Message); }
        };
    }

    private void ClosePanels()
    {
        try
        {
            if (PanelsPath is string path) WindowSettings.SaveJson(path, Floating.Select(w => w.SaveState()).ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.WriteLine(ex.Message); }
        foreach (var window in Floating.ToArray()) window.Close();
    }

    private void ShowPanels(Dictionary<string, string> panels, WindowSettings? saved = null)
    {
        var window = new PanelWindow(this, panels, saved) { DataContext = DataContext };
        Floating.Add(window);
        window.Closed += (_, _) => Floating.Remove(window);
        UpdateFloatingBoard(window.Board);
        window.Show();
        if (Shell.Exclude) DesktopWindows.Exclude(window,true);
        if (panelsHidden) window.Hide();
    }

    private void UpdateFloatingBoard(InstrumentBoard board)
    {
        PopulateShortcuts(board);
        board.Shortcuts.IsEnabled = CanSend && draft == null;
    }

    internal void FloatPanel(string id, PanelWindow? target = null)
    {
        var source = Floating.FirstOrDefault(w => w.Panels.ContainsKey(id));
        if (source != null && (source == target || target == null && source.Panels.Count == 1))
        {
            if (source.WindowState == WindowState.Minimized) source.WindowState = WindowState.Normal;
            source.Activate();
            return;
        }
        string accent = source?.Panels[id] ?? layout.Tiles.FirstOrDefault(t => t.Id == id)?.Accent ?? "Default";
        if (source != null) RemoveFromGroup(source, id);
        if (target == null) ShowPanels(new() { [id] = accent });
        else
        {
            target.Panels[id] = accent;
            target.Reflow();
            target.Activate();
        }
    }

    private static void RemoveFromGroup(PanelWindow source, string id)
    {
        source.Panels.Remove(id);
        if (source.Panels.Count == 0) source.Close();
        else source.Reflow();
    }

    internal void PanelMenu(Border panel, string id, PanelWindow? owner)
    {
        var menu = new ContextMenu();
        panel.ContextMenu = menu;
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (owner == null || owner.Panels.Count > 1)
                AddCommand(menu, owner == null ? "Pop out " + DashboardLayout.Names[id] : "Separate window", () => FloatPanel(id));
            foreach (var group in Floating.Where(w => !w.Panels.ContainsKey(id)))
                AddCommand(menu, "Group with " + group.Title, () => FloatPanel(id, group));
            if (owner != null) AddCommand(menu, "Remove from window", () => RemoveFromGroup(owner, id));
            else AddLayoutCommands(menu, id);
        };
    }

    private void AddLayoutCommands(ContextMenu menu, string id)
    {
        var tiles = draft ?? layout.Tiles;
        var tile = tiles.Find(t => t.Id == id);
        if (tile == null) return;

        void Edit(Action change)
        {
            int index = (draft ?? layout.Tiles).FindIndex(t => t.Id == id);
            if (index < 0) return;
            if (draft == null)
            {
                draft = [.. layout.Tiles];
                selected = index;
                ArrangePanels();
            }
            else SelectTile(index);
            change();
        }

        void Option(string text, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.Click += (_, _) => Edit(action);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        if (draft == null) Option("Edit layout", () => { });
        Option("Wider", () => ResizePanel(1, 0), tile.Width < 12);
        Option("Narrower", () => ResizePanel(-1, 0), tile.Width > DashboardLayout.Minimum(id));
        Option("Taller", () => ResizePanel(0, 1), tile.Rows < DashboardLayout.MaxHeight);
        Option("Shorter", () => ResizePanel(0, -1), tile.Rows > DashboardLayout.MinimumRows(id, tile.Width));
        var accent = new MenuItem { Header = "Accent" };
        foreach (var color in DashboardLayout.Colors.Keys)
        {
            var item = new MenuItem { Header = color, IsEnabled = color != tile.Accent };
            item.Click += (_, _) => Edit(() => AccentPicker.SelectedItem = color);
            accent.Items.Add(item);
        }
        menu.Items.Add(accent);
        Option("Hide panel", HideSelectedPanel, tiles.Count > 1);
    }

    private static void AddCommand(ContextMenu menu, string title, Action run)
    {
        var item = new MenuItem { Header = title };
        item.Click += (_, _) => run();
        menu.Items.Add(item);
    }

    private void ChooseDisplay(object? sender, RoutedEventArgs e) => DisplayMenu(this, Displays);

    internal static void DisplayMenu(Window window, Button anchor)
    {
        var menu = new ContextMenu();
        int n = 0;
        foreach (var screen in window.Screens.All)
        {
            var area = screen.WorkingArea;
            var size = screen.Bounds.Size;
            AddCommand(menu, $"Display {++n}  ·  {size.Width} × {size.Height}", () =>
            {
                var state = window.WindowState;
                window.WindowState = WindowState.Normal;
                var location = WindowSettings.CenterOn(area, screen.Scaling, window.Bounds.Size);
                window.Width = location.Width;
                window.Height = location.Height;
                window.Position = new PixelPoint(location.X, location.Y);
                window.WindowState = state;
            });
        }
        menu.Open(anchor);
    }
}
