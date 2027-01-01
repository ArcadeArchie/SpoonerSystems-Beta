using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SpoonerSystems.Desktop;

public sealed partial class MainWindow
{
    private readonly List<Border> handles = [];
    private Dictionary<string, BoardLayout> profilesByShape = [];
    private string layoutKey = "";
    private BoardLayout layout = new([]);
    private List<Tile>? draft;
    private bool fill, resetAll;
    private int selected;
    private double regularHeight;
    private string? LayoutPath => settingsPath == null ? null : Path.ChangeExtension(settingsPath, "layout.json");

    private void InitializeLayout()
    {
        Board.Owner = this;
        LoadScreens();
        profilesByShape = DashboardLayout.Load(LayoutPath);
        UpdatePagePicker("Custom");
        AccentPicker.ItemsSource = DashboardLayout.Colors.Keys.ToArray();
        BoardScroll.SizeChanged += (_, e) =>
        {
            Board.Height = e.NewSize.Height;
            if ((regularHeight > e.NewSize.Height) != Classes.Contains("compact")) ArrangePanels();
        };
        SizeChanged += (_, _) => LoadBoard();
        LoadBoard();
    }

    private void LoadBoard(bool force = false)
    {
        if (draft != null) return;
        var custom = CustomPage.IsSelected;
        var shape = DashboardLayout.Shape(Bounds.Width > 0 ? Bounds.Width : Width, Bounds.Height > 0 ? Bounds.Height : Height);
        string key = ActiveDashboard + "." + shape;
        if (!force && layoutKey == key) return;
        layoutKey = key;
        BoardScroll.Offset = default;
        var slot = custom ? CustomSlot : FootPage.IsSelected ? FootSlot : GroundPage.IsSelected ? GroundSlot :
            MfdPage.IsSelected ? MfdSlot : FlightSlot;
        if (Workspace.Parent is Grid previousSlot && previousSlot != slot)
        {
            previousSlot.Children.Remove(Workspace);
            slot.Children.Add(Workspace);
        }
        VesselName.IsVisible = !custom;
        CustomTitle.IsVisible = custom && !PageTools.IsVisible;
        layout = profilesByShape.GetValueOrDefault(key) ?? new(DashboardLayout.Default(key));
        fill = layout.Fill;
        ArrangePanels();
    }

    private void SetRows(Cell[] cells)
    {
        int count = cells.Max(c => c.Row + c.Tile.Rows);
        if (!fill && draft != null) count += 3;
        var rows = Enumerable.Range(0, count).Select(i =>
        {
            var active = cells.Where(c => i >= c.Row && i < c.Row + c.Tile.Rows).ToArray();
            if (active.Length > 0 && active.All(c => c.Tile.Id is "nav" or "strip")) return (68d, 68d, true);
            if (active.Length > 0 && active.All(c => c.Tile.Id == "keys" && c.Tile.Width == 12)) return (63d, 51d, true);
            return (73.5d, 52d, false);
        }).ToArray();
        double gaps = (count - 1) * Board.RowSpacing;
        regularHeight = gaps + rows.Sum(r => r.Item1);
        bool compact = BoardScroll.Bounds.Height < regularHeight;
        Classes.Set("compact", compact);
        Board.RowDefinitions.Clear();
        double height = gaps;
        foreach (var (normal, small, fixedSize) in rows)
        {
            double min = compact ? small : normal;
            Board.RowDefinitions.Add(new RowDefinition(fixedSize ? new GridLength(min) : GridLength.Star) { MinHeight = min });
            height += min;
        }
        Board.MinHeight = height;
    }

    private void ArrangePanels(int priority = -1)
    {
        foreach (var handle in handles) Board.Children.Remove(handle);
        handles.Clear();
        foreach (var panel in Board.Panels.Values) panel.IsVisible = false;
        var cells = DashboardLayout.Pack(draft ?? layout.Tiles, fill, priority);
        SetRows(cells);
        foreach (var cell in cells)
        {
            var tile = cell.Tile;
            var panel = Board.Panels[tile.Id];
            if (tile.Id == "keys")
            {
                Board.Shortcuts.Rows = tile.Width == 12 ? 1 : 2;
                Board.SizeShortcuts();
            }
            PositionTile(panel, cell);
            panel.IsVisible = true;
            Board.Tint(tile.Id, tile.Accent);
            if (draft == null) continue;
            if (!fill) draft[handles.Count] = tile with { X = cell.Column, Y = cell.Row };
            AddHandle(cell);
        }
        LayoutTools.IsVisible = draft != null;
        FlightHeader.IsVisible = draft == null;
        Board.RefreshInstruments();
        foreach (var tab in Pages.Items.OfType<TabItem>()) tab.IsEnabled = draft == null || tab.IsSelected;
        RefreshEnabled();
        if (draft == null) return;
        FillGaps.IsChecked = fill;
        var missing = DashboardLayout.Names.Where(pair => draft.All(t => t.Id != pair.Key)).ToArray();
        Available.ItemsSource = missing.Select(m => m.Value).ToArray();
        Available.SelectedIndex = missing.Length > 0 ? 0 : -1;
        Available.IsVisible = AddPanel.IsVisible = missing.Length > 0;
        SelectTile(selected);
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (selected < handles.Count) handles[selected].BringIntoView();
        });
    }

    private static void PositionTile(Control control, Cell cell)
    {
        Grid.SetRow(control, cell.Row);
        Grid.SetColumn(control, cell.Column);
        Grid.SetColumnSpan(control, cell.Tile.Width);
        Grid.SetRowSpan(control, cell.Tile.Rows);
    }

    private void SelectTile(int index)
    {
        if (draft == null) return;
        selected = index;
        var tile = draft[index];
        for (int i = 0; i < handles.Count; i++)
            handles[i].BorderBrush = i == index ? DashboardTheme.Cyan : DashboardTheme.Outline;
        LayoutHint.Text = PageLabel(DashboardLayout.Page(layoutKey)) + " · " + DashboardLayout.ShapeOf(layoutKey) +
            "   /   " + DashboardLayout.Names[tile.Id] +
            (resetAll ? Appearance.Translate("  ·  All layouts will reset on save") : fill ? Appearance.Translate("  ·  Drop on a panel to reorder or in a gap to place") : Appearance.Translate("  ·  Drag to position"));
        WidthLabel.Text = tile.Width.ToString();
        HeightLabel.Text = tile.Rows.ToString();
        AccentPicker.SelectedItem = tile.Accent;
        Earlier.IsVisible = Later.IsVisible = fill;
        StretchPanels.IsVisible = !fill;
        Earlier.IsEnabled = index > 0;
        Later.IsEnabled = index < draft.Count - 1;
        Narrow.IsEnabled = tile.Width > DashboardLayout.Minimum(tile.Id);
        Wide.IsEnabled = tile.Width < 12;
        Shorter.IsEnabled = tile.Rows > DashboardLayout.MinimumRows(tile.Id, tile.Width);
        Taller.IsEnabled = tile.Rows < DashboardLayout.MaxHeight;
        HidePanel.IsEnabled = draft.Count > 1;
    }

    private void ChangeAccent(object? sender, SelectionChangedEventArgs e)
    {
        if (draft == null || AccentPicker.SelectedItem is not string accent) return;
        var tile = draft[selected];
        draft[selected] = tile with { Accent = accent };
        Board.Tint(tile.Id, accent);
    }

    private void BeginLayout(object? sender, RoutedEventArgs e)
    {
        draft = [.. layout.Tiles];
        selected = 0;
        ArrangePanels();
    }

    private void ToggleFill(object? sender, RoutedEventArgs e)
    {
        if (draft == null) return;
        SetAutoArrange(FillGaps.IsChecked == true);
        ArrangePanels();
    }

    private void SetAutoArrange(bool enabled)
    {
        fill = enabled;
        draft = draft!.Select((tile, i) => tile with
        {
            X = fill ? 0 : Grid.GetColumn(handles[i]), Y = fill ? 0 : Grid.GetRow(handles[i])
        }).ToList();
    }

    private void ResetAllPanels(object? sender, RoutedEventArgs e)
    {
        resetAll = true;
        ResetPanels(sender, e);
    }

    private void ExpandPanels(object? sender, RoutedEventArgs e)
    {
        if (draft == null || fill) return;
        draft = DashboardLayout.FillSpace(draft);
        ArrangePanels();
    }

    private void ResetPanels(object? sender, RoutedEventArgs e)
    {
        draft = DashboardLayout.Default(layoutKey);
        fill = true;
        selected = 0;
        ArrangePanels();
    }

    private void CancelPanels(object? sender, RoutedEventArgs e)
    {
        draft = null;
        resetAll = false;
        LoadBoard(true);
    }

    private void SavePanels(object? sender, RoutedEventArgs e)
    {
        if (draft == null) return;
        try
        {
            Dictionary<string, BoardLayout> saved = resetAll ? [] : new(profilesByShape);
            if (resetAll)
                foreach (var page in NamedPages()) saved[page + ".Screen"] = new(DashboardLayout.Default(page + ".Screen"));
            saved[layoutKey] = new(draft, fill);
            if (LayoutPath is string path) WindowSettings.SaveJson(path, saved);
            profilesByShape = saved;
            CancelPanels(sender, e);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { LayoutHint.Text = Appearance.Translate("Unable to save. Check the data folder permissions."); }
    }

    private void MoveTo(int target)
    {
        if (draft == null || target < 0 || target >= draft.Count) return;
        var tile = draft[selected];
        draft.RemoveAt(selected);
        draft.Insert(target, tile);
        selected = target;
        ArrangePanels();
    }

    private static Tile Resize(Tile tile, int width, int height)
    {
        width = Math.Clamp(width, DashboardLayout.Minimum(tile.Id), 12);
        return tile with
        {
            Width = width, X = Math.Min(tile.X, 12 - width),
            Height = height <= DashboardLayout.MinimumRows(tile.Id, width) ? 0 : Math.Min(height, DashboardLayout.MaxHeight)
        };
    }

    private void ResizePanel(int dx, int dy)
    {
        if (draft == null) return;
        var tile = draft[selected];
        draft[selected] = Resize(tile, tile.Width + dx, dy == 0 ? tile.Height : tile.Rows + dy);
        ArrangePanels(selected);
    }

    private void MoveEarlier(object? sender, RoutedEventArgs e) => MoveTo(selected - 1);
    private void MoveLater(object? sender, RoutedEventArgs e) => MoveTo(selected + 1);
    private void GrowPanel(object? sender, RoutedEventArgs e) => ResizePanel(1, 0);
    private void ShrinkPanel(object? sender, RoutedEventArgs e) => ResizePanel(-1, 0);
    private void IncreaseHeight(object? sender, RoutedEventArgs e) => ResizePanel(0, 1);
    private void ReduceHeight(object? sender, RoutedEventArgs e) => ResizePanel(0, -1);

    private void RemovePanel(object? sender, RoutedEventArgs e) => HideSelectedPanel();

    private void HideSelectedPanel()
    {
        if (draft is not { Count: > 1 }) return;
        draft.RemoveAt(selected);
        selected = Math.Min(selected, draft.Count - 1);
        ArrangePanels();
    }

    private void AddToBoard(object? sender, RoutedEventArgs e)
    {
        if (draft == null || Available.SelectedItem is not string title) return;
        string id = DashboardLayout.Names.Single(x => x.Value == title).Key;
        int nav = draft.FindIndex(t => t.Id == "nav");
        selected = fill && id == "keys" && nav >= 0 ? nav + 1 : draft.Count;
        draft.Insert(selected, new(id, id is "nav" or "keys" or "strip" ? 12 : 4));
        ArrangePanels();
    }
}
