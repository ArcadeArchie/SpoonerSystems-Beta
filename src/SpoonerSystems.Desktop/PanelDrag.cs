using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace SpoonerSystems.Desktop;

public sealed partial class MainWindow
{
    private void AddHandle(Cell cell)
    {
        int index = handles.Count;
        var grip = new TextBlock
        {
            Text = "◢", FontSize = 21, Foreground = DashboardTheme.Cyan, Padding = new Thickness(7),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = new Cursor(StandardCursorType.BottomRightCorner)
        };
        ToolTip.SetTip(grip, "Drag to resize");
        var handle = new Border
        {
            Classes = { "handle" }, Background = Brush.Parse("#7904080D"), BorderThickness = new Thickness(2),
            ZIndex = 1, Cursor = new Cursor(StandardCursorType.SizeAll),
            Child = new Grid
            {
                Children =
                {
                    new Border
                    {
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Background = DashboardTheme.Deck, BorderBrush = DashboardTheme.Outline,
                        BorderThickness = new Thickness(1), Padding = new Thickness(12, 8),
                        Child = new TextBlock { Text = DashboardLayout.Names[cell.Tile.Id].ToUpperInvariant(), Classes = { "label" } }
                    },
                    grip
                }
            }
        };
        PositionTile(handle, cell);
        PanelMenu(handle, cell.Tile.Id, null);
        Point origin = default;
        bool resizing = false;
        var ghost = new Border
        {
            Classes = { "handle" }, BorderBrush = DashboardTheme.Cyan, Background = Brush.Parse("#385FD8F5"),
            BorderThickness = new Thickness(2), ZIndex = 2,
            IsHitTestVisible = false
        };

        Cell Target(Point point, out int reorder)
        {
            reorder = -1;
            var tile = draft![index];
            if (fill && !resizing)
            {
                var hit = handles.FirstOrDefault(h => h.Bounds.Contains(point));
                if (hit != null)
                {
                    reorder = handles.IndexOf(hit);
                    return new(draft[reorder], Grid.GetRow(hit), Grid.GetColumn(hit));
                }
            }
            var delta = point - origin;
            int dx = (int)Math.Round(delta.X * 12 / (Board.Bounds.Width + Board.ColumnSpacing));
            int row = cell.Row + (resizing ? tile.Rows : 0);
            double distance = delta.Y;
            while (distance > 0 && row < Board.RowDefinitions.Count)
            {
                var step = Board.RowDefinitions[row].ActualHeight + Board.RowSpacing;
                if (distance < step / 2) break;
                distance -= step;
                row++;
            }
            if (resizing && row == Board.RowDefinitions.Count && distance > 0)
                row += (int)Math.Round(distance / (Board.RowDefinitions[^1].ActualHeight + Board.RowSpacing));
            while (distance < 0 && row > 0)
            {
                var step = Board.RowDefinitions[row - 1].ActualHeight + Board.RowSpacing;
                if (-distance < step / 2) break;
                distance += step;
                row--;
            }
            if (resizing)
            {
                tile = Resize(tile, tile.Width + dx, row - cell.Row);
                return new(tile, cell.Row, Math.Min(cell.Column, 12 - tile.Width));
            }
            var target = new Cell(tile, Math.Min(row, DashboardLayout.MaxRow), Math.Clamp(cell.Column + dx, 0, 12 - tile.Width));
            if (!fill) return target;

            // Snap an off-centre grab to the nearest free rectangle under the pointer.
            var pitch = (Board.Bounds.Width + Board.ColumnSpacing) / 12;
            int col = (int)Math.Floor((point.X + Board.ColumnSpacing / 2) / pitch);
            int line = 0;
            double bottom = -Board.RowSpacing / 2;
            foreach (var def in Board.RowDefinitions)
            {
                bottom += def.ActualHeight + Board.RowSpacing;
                if (point.Y < bottom) break;
                line++;
            }
            var occupied = handles.Select((h, i) => new Cell(draft[i], Grid.GetRow(h), Grid.GetColumn(h))).ToArray();
            Cell? best = null;
            int distanceSquared = int.MaxValue;
            for (int y = Math.Max(0, line - tile.Rows + 1); y <= Math.Min(line, Board.RowDefinitions.Count - tile.Rows); y++)
            for (int x = Math.Max(0, col - tile.Width + 1); x <= Math.Min(col, 12 - tile.Width); x++)
            {
                var candidate = new Cell(tile, y, x);
                if (occupied.Any(candidate.Overlaps)) continue;
                int score = (x - target.Column) * (x - target.Column) + (y - target.Row) * (y - target.Row);
                if (score >= distanceSquared) continue;
                distanceSquared = score;
                best = candidate;
            }
            if (best != null) return best;
            reorder = index;
            return cell;
        }

        handle.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
            SelectTile(index);
            origin = e.GetPosition(Board);
            var p = e.GetPosition(handle);
            resizing = p.X > handle.Bounds.Width - 36 && p.Y > handle.Bounds.Height - 36;
            e.Pointer.Capture(handle);
            e.Handled = true;
        };
        handle.PointerMoved += (sender, e) =>
        {
            if (e.Pointer.Captured != handle || draft == null) return;
            var point = e.GetPosition(Board);
            if (((Vector)(point - origin)).Length < 4) return;
            var viewportY = e.GetPosition(BoardScroll).Y;
            if (viewportY < 24 || viewportY > BoardScroll.Bounds.Height - 24)
                BoardScroll.Offset += new Vector(0, viewportY < 24 ? -18 : 18);
            PositionTile(ghost, Target(point, out _));
            if (ghost.Parent == null) Board.Children.Add(ghost);
        };
        handle.PointerCaptureLost += (_, _) => Board.Children.Remove(ghost);
        handle.PointerReleased += (_, e) =>
        {
            if (e.Pointer.Captured != handle || draft == null) return;
            var point = e.GetPosition(Board);
            e.Pointer.Capture(null);
            e.Handled = true;
            if (((Vector)(point - origin)).Length < 4) return;
            var target = Target(point, out int reorder);
            if (reorder >= 0) MoveTo(reorder);
            else
            {
                if (fill && !resizing) SetAutoArrange(false);
                draft[index] = target.Tile with { X = fill ? 0 : target.Column, Y = fill ? 0 : target.Row };
                ArrangePanels(index);
            }
        };
        handles.Add(handle);
        Board.Children.Add(handle);
    }
}
