using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;

namespace SpoonerSystems.Desktop;

internal sealed partial class DesktopSettings
{
    private void FindSettings()
    {
        var query = main.FindSetting.Text?.Trim();
        var results = main.SettingMatches;
        results.Children.Clear();
        results.IsVisible = !string.IsNullOrEmpty(query);
        if (!results.IsVisible) return;
        foreach (var (name, page) in pages)
        {
            var view = name == "Connection" ? main.ConnectionSettings : page.View;
            foreach (var item in view.GetLogicalDescendants().OfType<Control>())
            {
                string? title = item switch
                {
                    ContentControl { Content: string label } => label,
                    TextBox input => input.PlaceholderText,
                    TextBlock text when text.Classes.Contains("section") => text.Text,
                    ComboBox picker => Avalonia.Automation.AutomationProperties.GetName(picker),
                    _ => null
                };
                if (string.IsNullOrWhiteSpace(title) || !title.Matches(query)) continue;
                results.Children.Add(Command($"{page.Button.Content} · {title}", () =>
                {
                    main.FindSetting.Text = "";
                    Select(name);
                    Dispatcher.UIThread.Post(() => item.BringIntoView(), DispatcherPriority.Loaded);
                }));
                if (results.Children.Count == 6) return;
            }
        }
        if (results.Children.Count == 0) results.Children.Add(Label(Appearance.Translate("No matches")));
    }
}

public sealed partial class MainWindow
{
    internal Control DisplayPicker()
    {
        var map = new Canvas();
        var view = new Viewbox
        {
            Child = map,
            Height = 110,
            MaxWidth = 540,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left
        };
        void Draw(object? sender, EventArgs e)
        {
            map.Children.Clear();
            var screens = Screens.All.Where(s => s.Bounds.Width > 0 && s.Bounds.Height > 0).ToArray();
            if (screens.Length == 0) return;
            int left = screens.Min(s => s.Bounds.X), top = screens.Min(s => s.Bounds.Y);
            int width = screens.Max(s => s.Bounds.Right) - left, height = screens.Max(s => s.Bounds.Bottom) - top;
            double scale = Math.Min(540d / width, 110d / height);
            map.Width = width * scale;
            map.Height = height * scale;
            int number = 0;
            foreach (var screen in screens)
            {
                var rect = screen.Bounds;
                var button = new Button
                {
                    Width = Math.Max(1, rect.Width * scale - 3),
                    Height = Math.Max(1, rect.Height * scale - 3),
                    Padding = new Thickness(0),
                    Content = (++number).ToString(),
                    FontSize = 20,
                    HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    Background = DashboardTheme.Plate,
                    BorderBrush = screen == Screens.ScreenFromWindow(this) ? DashboardTheme.Cyan : DashboardTheme.Outline
                };
                ToolTip.SetTip(button, $"{rect.Width} × {rect.Height}");
                button.Click += (_, _) => MoveTo(screen, Bounds.Size);
                Canvas.SetLeft(button, (rect.X - left) * scale);
                Canvas.SetTop(button, (rect.Y - top) * scale);
                map.Children.Add(button);
            }
        }
        view.AttachedToVisualTree += (_, _) =>
        {
            Draw(null, EventArgs.Empty);
            Screens.Changed += Draw;
            PositionChanged += Draw;
        };
        view.DetachedFromVisualTree += (_, _) =>
        {
            Screens.Changed -= Draw;
            PositionChanged -= Draw;
        };
        return view;
    }

    internal void IdentifyScreens()
    {
        int n = 0;
        foreach (var screen in Screens.All)
        {
            var area = screen.WorkingArea;
            var id = new Window
            {
                Width = 220,
                Height = 130,
                ShowActivated = false,
                ShowInTaskbar = false,
                Topmost = true,
                WindowDecorations = WindowDecorations.None,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Position = new PixelPoint(area.X + (area.Width - (int)(220 * screen.Scaling)) / 2, area.Y + (area.Height - (int)(130 * screen.Scaling)) / 2),
                Content = new TextBlock
                {
                    Text = (++n).ToString(),
                    FontSize = 74,
                    Foreground = DashboardTheme.Cyan,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                }
            };
            id.Show(this);
            DispatcherTimer.RunOnce(id.Close, TimeSpan.FromSeconds(3));
        }
    }
}
