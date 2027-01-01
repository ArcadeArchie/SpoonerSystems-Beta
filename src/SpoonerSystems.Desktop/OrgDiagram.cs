using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace SpoonerSystems.Desktop;

internal sealed partial class DesktopSettings
{
    // Traverse before positioning, so a malformed cycle or a missing leader
    // produces another root instead of hiding members or recursing forever.
    internal static Dictionary<string, Point> ChartLayout(IEnumerable<string> ids, Dictionary<string, string> parents)
    {
        var all = ids.Distinct().ToArray();
        var known = all.ToHashSet();
        var roots = all.Where(id => !known.Contains(parents.GetValueOrDefault(id) ?? ""));
        var children = all.ToLookup(id => parents.GetValueOrDefault(id) ?? "");
        var positions = new Dictionary<string, Point>();
        var visited = new HashSet<string>();
        var pending = new Stack<(string id, int depth, bool finish)>();
        int leaf = 0;
        foreach (var root in roots.Concat(all))
        {
            pending.Push((root, 0, false));
            while (pending.TryPop(out var item))
            {
                var (id, depth, finish) = item;
                if (!finish)
                {
                    if (!visited.Add(id)) continue;
                    pending.Push((id, depth, true));
                    foreach (var child in children[id].Reverse()) pending.Push((child, depth + 1, false));
                    continue;
                }
                var below = children[id].Where(positions.ContainsKey).Select(c => positions[c].X).ToArray();
                var x = below.Length == 0 ? 12 + 194 * leaf++ : (below[0] + below[^1]) / 2;
                positions[id] = new Point(x, 12 + depth * 92);
            }
        }
        return positions;
    }

    private sealed class OrgDiagram : StackPanel
    {
        private readonly Canvas canvas = new();
        private readonly Dictionary<string, Button> buttons = new();
        internal OrgDiagram()
        {
            var zoom = new Slider { Minimum = .4, Maximum = 1.5, Value = 1, Width = 160 };
            var diagram = new LayoutTransformControl { Child = canvas };
            zoom.ValueChanged += (_, _) => diagram.LayoutTransform = new ScaleTransform(zoom.Value, zoom.Value);
            Children.Add(Row(Label(Appearance.Translate("Zoom")), zoom, Command("Reset", () => zoom.Value = 1)));
            Children.Add(new ScrollViewer
            {
                MaxHeight = 420,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = diagram
            });
        }

        internal void Select(string? id)
        {
            foreach (var (key, button) in buttons)
                button.Classes.Set("primary", key == id);
        }

        internal void Draw(Contact[] nodes, Dictionary<string, string> parents, HashSet<string> off,
            Action<Contact> select)
        {
            canvas.Children.Clear();
            buttons.Clear();
            var pos = ChartLayout(nodes.Select(n => n.Id), parents);
            canvas.Width = pos.Values.Select(p => p.X).DefaultIfEmpty().Max() + 194;
            canvas.Height = pos.Values.Select(p => p.Y).DefaultIfEmpty().Max() + 68;
            void Edge(Point a, Point b) => canvas.Children.Add(new Line
            {
                StartPoint = a,
                EndPoint = b,
                StrokeThickness = 2,
                Stroke = DashboardTheme.Cyan,
                IsHitTestVisible = false
            });
            foreach (var (id, p) in pos)
            {
                if (!parents.TryGetValue(id, out var boss) || !pos.TryGetValue(boss, out var top) || top.Y >= p.Y) continue;
                var a = new Point(top.X + 88, top.Y + 52);
                var b = new Point(p.X + 88, p.Y);
                var mid = (a.Y + b.Y) / 2;
                Edge(a, new(a.X, mid));
                Edge(new(a.X, mid), new(b.X, mid));
                Edge(new(b.X, mid), b);
            }
            foreach (var node in nodes)
            {
                var p = pos[node.Id];
                var button = new Button
                {
                    Width = 176,
                    Height = 52,
                    Opacity = off.Contains(node.Id) ? .55 : 1,
                    Content = new TextBlock { Text = node.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 148 }
                };
                ToolTip.SetTip(button, node.Name);
                button.Click += (_, _) => select(node);
                Canvas.SetLeft(button, p.X);
                Canvas.SetTop(button, p.Y);
                canvas.Children.Add(button);
                buttons[node.Id] = button;
            }
        }
    }
}
