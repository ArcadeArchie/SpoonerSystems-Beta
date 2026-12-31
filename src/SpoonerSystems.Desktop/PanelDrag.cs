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
        Point origin = default;
        bool resizing = false;
        var ghost = new Border
        {
            Classes = { "handle" }, BorderBrush = DashboardTheme.Cyan, Background = Brush.Parse("#385FD8F5"),
            BorderThickness = new Thickness(2), ZIndex = 2,
            IsHitTestVisible = false
        };

        Cell Target(Point point)
        {
            var tile = draft![index];
            if (fill && !resizing)
            {
                var hit = handles.FirstOrDefault(h => h.Bounds.Contains(point)) ?? handle;
                return new(draft![handles.IndexOf(hit)], Grid.GetRow(hit), Grid.GetColumn(hit));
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
            return new(tile, Math.Min(row, DashboardLayout.MaxRow), Math.Clamp(cell.Column + dx, 0, 12 - tile.Width));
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
        handle.PointerMoved += (_, e) =>
        {
            if (e.Pointer.Captured != handle || draft == null) return;
            var point = e.GetPosition(Board);
            if (((Vector)(point - origin)).Length < 4) return;
            var viewportY = e.GetPosition(BoardScroll).Y;
            if (viewportY < 24 || viewportY > BoardScroll.Bounds.Height - 24)
                BoardScroll.Offset += new Vector(0, viewportY < 24 ? -18 : 18);
            PositionTile(ghost, Target(point));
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
            var target = Target(point);
            if (fill && !resizing) MoveTo(draft.IndexOf(target.Tile));
            else
            {
                draft[index] = target.Tile with { X = fill ? 0 : target.Column, Y = fill ? 0 : target.Row };
                ArrangePanels(index);
            }
        };
        handles.Add(handle);
        Board.Children.Add(handle);
    }
}
