using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using System.Globalization;

namespace SpoonerSystems.Desktop;

// Draw from measured telemetry only. No terrain, vehicle dimensions or attitude
// can be inferred from the scalar radar and VSI channels.
internal sealed class InstrumentGraphic : Control
{
    private static readonly IBrush Ice = DashboardTheme.Cyan, Dim = DashboardTheme.Outline,
        Amber = DashboardTheme.Amber, Green = DashboardTheme.Green;
    private readonly Geometry Hull = Geometry.Parse("M0,-25 L6,-10 24,12 24,16 6,11 6,21 -6,21 -6,11 -24,16 -24,12 -6,-10 Z");
    private readonly Pen Guide = new(Dim, 1);
    private string kind = "";
    private Readings? current;

    internal void Show(string screen, Readings readings)
    {
        kind = screen;
        current = readings;
        IsVisible = screen is "drive" or "landing" or "shields";
        if (IsVisible) InvalidateVisual();
    }

    private static Point Polar(double angle, double radius) => new(Math.Sin(angle) * radius, -Math.Cos(angle) * radius);

    private static void Mark(DrawingContext dc, string label, double x, double y)
    {
        var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(DashboardTheme.Mono), 11, Ice);
        dc.DrawText(text, new Point(x - text.Width / 2, y - text.Height / 2));
    }

    public override void Render(DrawingContext dc)
    {
        if (current == null || !IsVisible) return;
        double scale = Math.Min(Bounds.Width / 165, Bounds.Height / 96);
        using var origin = dc.PushTransform(Matrix.CreateScale(scale, scale) *
            Matrix.CreateTranslation(Bounds.Width / 2, Bounds.Height / 2));
        if (kind == "shields")
        {
            dc.DrawGeometry(Dim, new Pen(Ice, 1.4), Hull);
            var faces = current.Faces;
            int n = Math.Max(1, faces.Length);
            for (int i = 0; i < n; i++)
            {
                double span = Math.Tau / n;
                double? value = faces.ElementAtOrDefault(i);
                for (int part = 0; part < 40; part++)
                {
                    double start = i * span - span / 2 + span * (.03 + .94 * part / 40);
                    var pen = new Pen(value == null || part * 2.5 >= value ? Dim : value < 30 ? Amber : Ice, 5);
                    dc.DrawLine(pen, Polar(start, 40), Polar(start + span * .024, 40));
                }
            }
        }
        else if (kind == "drive")
        {
            var center = new Vector(0, 34);
            double limit = Math.Max(200, Math.Ceiling((current.Kph ?? 0) / 100) * 100);
            double indicated = Math.Clamp((current.Kph ?? 0) / limit, 0, 1);
            Mark(dc, "0", -51, 30);
            Mark(dc, (limit / 2).ToString("0"), 0, -13);
            Mark(dc, limit.ToString("0"), 47, 30);
            for (int i = 0; i <= 40; i++)
            {
                double angle = (i / 40d - .5) * Math.PI;
                dc.DrawLine(new Pen(i / 40d <= indicated && current.Kph != null ? Ice : Dim, 2),
                    Polar(angle, i % 5 == 0 ? 59 : 67) + center, Polar(angle, 74) + center);
            }
            if (current.Kph != null)
                dc.DrawLine(new Pen(Ice, 3), new(0, 34), Polar((indicated - .5) * Math.PI, 55) + center);
            dc.DrawEllipse(Ice, null, new(0, 34), 4, 4);
        }
        else
        {
            // Perspective reference grid, independent of terrain and camera orientation.
            for(int i=-3;i<=3;i++) dc.DrawLine(Guide,new(i*9,32),new(i*23,47));
            foreach(int level in new[]{32,34,41,46}) dc.DrawLine(Guide,new(-60,level),new(60,level));
            dc.DrawLine(new Pen(Green, 2), new(-75, 38), new(75, 38));
            for (int i = -70; i <= 70; i += 10) dc.DrawLine(Guide, new(i, 39), new(i - 6, 45));
            for (int i = 0; i <= 10; i++) dc.DrawLine(Guide, new(-61, 31 - i * 6.7), new(-52, 31 - i * 6.7));
            if (current.Clearance is not double altitude) { Mark(dc, "NO RANGE", 0, 0); return; }
            double range = altitude <= 20 ? 20 : altitude <= 100 ? 100 : altitude <= 500 ? 500 :
                Math.Ceiling(altitude / 1000) * 1000;
            string Tick(double metres) => metres < 1000 ? metres.ToString("0") : $"{metres / 1000:0.#}k";
            Mark(dc, Tick(range), -72, -36);
            Mark(dc, Tick(range / 2), -72, -2);
            Mark(dc, "0", -72, 30);
            double HeightAt(double metres) => 31 - Math.Clamp(metres / range, 0, 1) * 67;
            double y = HeightAt(altitude);
            var stroke = new Pen(current.ApproachTone == Tone.Normal ? Ice : DashboardPanel.ColorFor(current.ApproachTone), 2);
            dc.DrawLine(stroke, new(-43, y), new(43, y));
            dc.DrawLine(stroke, new(-18, y + 5), new(-9, y - 6));
            dc.DrawLine(stroke, new(-9, y - 6), new(9, y - 6));
            dc.DrawLine(stroke, new(9, y - 6), new(18, y + 5));
            if(current.Gear is "DOWN" or "DEPLOYED")
                foreach(var side in new[]{-1,1})
                {
                    dc.DrawLine(stroke,new(side*23,y),new(side*27,y+6));
                    dc.DrawLine(stroke,new(side*23,y+6),new(side*31,y+6));
                }
            if(current.ClosingTime is double seconds && seconds<30)
            {
                var warning=current.Gear is "UP" or "RETRACTED" ? "GEAR UP" : $"{seconds:0.0}s";
                Mark(dc,warning,0,y<0?17:-25);
            }
            if (current.ApproachLive && current.Descent is double speed)
            {
                double predicted = HeightAt(altitude + speed * 2);
                dc.DrawLine(stroke, new(49, y), new(49, predicted));
                dc.DrawLine(stroke, new(43, predicted), new(55, predicted));
                Mark(dc, "2s", 68, predicted);
            }
        }
    }
}
