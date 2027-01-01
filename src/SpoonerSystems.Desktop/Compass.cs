using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using System.Globalization;

namespace SpoonerSystems.Desktop;

public sealed class Compass : Control
{
    public static readonly StyledProperty<double?> HeadingProperty =
        AvaloniaProperty.Register<Compass, double?>(nameof(Heading));

    public double? Heading
    {
        get => GetValue(HeadingProperty);
        set => SetValue(HeadingProperty, value);
    }

    public static readonly StyledProperty<bool> GroundProperty = AvaloniaProperty.Register<Compass, bool>(nameof(Ground));
    public bool Ground
    {
        get => GetValue(GroundProperty);
        set => SetValue(GroundProperty, value);
    }

    static Compass() => AffectsRender<Compass>(HeadingProperty, GroundProperty);

    private static readonly IBrush Ice = DashboardTheme.Cyan;
    private static readonly IBrush Dim = DashboardTheme.Dim;
    private readonly Pen Minor = new(DashboardTheme.Outline, 1.2);
    private readonly Pen Major = new(Dim, 1.7);
    private readonly Pen Accent = new(Ice, 2);
    private readonly Pen Faint = new(DashboardTheme.Line);
    private readonly Geometry Airframe = Geometry.Parse(
        "M0,-75 L12,-44 16,-17 54,25 54,43 20,30 16,49 7,46 0,38 -7,46 -16,49 -20,30 -54,43 -54,25 -16,-17 -12,-44 Z");
    private readonly Geometry Details = Geometry.Parse(
        "M0,-75 L0,-43 M-12,-44 L-8,-10 -15,12 -16,49 M12,-44 L8,-10 15,12 16,49 " +
        "M-16,-17 L-15,12 -54,43 M16,-17 L15,12 54,43 M-20,30 L-15,12 0,2 15,12 20,30 " +
        "M0,2 L0,38 M-8,-10 L0,-43 8,-10 0,2 Z");
    private readonly Geometry Index = Geometry.Parse("M-6,-162 L0,-151 6,-162 Z");

    private readonly Geometry Rover = Geometry.Parse(
        "M-26,-40 L-15,-51 15,-51 26,-40 26,46 -26,46 Z M-26,-20 L26,-20 M-26,15 L26,15 " +
        "M-40,-37 H-30 V-10 H-40 Z M30,-37 H40 V-10 H30 Z M-40,11 H-30 V38 H-40 Z M30,11 H40 V38 H30 Z");

    private static Point Polar(double angle, double radius)
    {
        double radians = Math.PI * angle / 180;
        return new Point(Math.Sin(radians) * radius, -Math.Cos(radians) * radius);
    }

    internal double?[]? ShieldFaces { get; private set; }

    internal void ClearRings()
    {
        if (ShieldFaces == null) return;
        ShieldFaces = null;
        InvalidateVisual();
    }

    internal void ShowRings(double?[] faces)
    {
        if (ShieldFaces != null && ShieldFaces.SequenceEqual(faces)) return;
        ShieldFaces = faces;
        InvalidateVisual();
    }

    private void DrawRings(DrawingContext dc, double?[] faces)
    {
        double radius = Math.Min(Bounds.Width, Bounds.Height) / 2;
        if (radius < 12) return;
        using var origin = dc.PushTransform(Matrix.CreateTranslation(Bounds.Width / 2, Bounds.Height / 2));
        double outer = radius - 3;
        double inner = radius * .72;
        for (int i = 0; i < 360; i += radius < 90 ? 5 : 3)
        {
            double angle = i - (Heading ?? 0);
            bool major = i % 15 == 0;
            dc.DrawLine(major ? Major : Minor, Polar(angle, outer), Polar(angle, outer - (major ? 5 : 2)));
            if (Heading == null || i % 90 != 0 && (radius < 110 || i % 45 != 0)) continue;
            var label = new FormattedText(i switch { 0 => "N", 90 => "E", 180 => "S", 270 => "W", _ => i.ToString("000") },
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(DashboardTheme.Mono),
                Math.Clamp(radius * .15, 8, 14), Ice);
            dc.DrawText(label, Polar(angle, radius * .83) - new Point(label.Width / 2, label.Height / 2));
        }
        dc.DrawLine(Accent, new Point(0,-radius), new Point(0,-outer + 5));

        // Face zero stays at twelve o'clock, independent of heading and camera rotation.
        if (faces.Length == 0) return;
        double span = 360d / faces.Length;
        double thickness = Math.Clamp(radius * .045, 2, 6);
        var track = new Pen(DashboardTheme.Outline, thickness);
        for (int i = 0; i < faces.Length; i++)
        {
            double start = i * span - span * .46;
            Arc(track, start, span * .92);
            if (faces[i] is not double level) continue;
            var brush = level <= 0 ? DashboardTheme.Red : level < 30 ? DashboardTheme.Amber : DashboardTheme.Green;
            Arc(new Pen(brush, thickness), start, span * .92 * Math.Clamp(level / 100, 0, 1));
            if (level <= 0) dc.DrawLine(new Pen(brush, 2), Polar(i * span, inner - 3), Polar(i * span, inner + 3));
        }

        void Arc(Pen pen, double start, double sweep)
        {
            if (sweep <= 0) return;
            var geometry = new StreamGeometry();
            using (var path = geometry.Open())
            {
                path.BeginFigure(Polar(start, inner), false);
                path.ArcTo(Polar(start + sweep, inner), new Size(inner, inner), 0, sweep > 180, SweepDirection.Clockwise);
                path.EndFigure(false);
            }
            dc.DrawGeometry(null, pen, geometry);
        }
    }

    public override void Render(DrawingContext dc)
    {
        base.Render(dc);
        if (ShieldFaces != null) { DrawRings(dc, ShieldFaces); return; }
        var scale = Math.Min(Bounds.Width, Bounds.Height) / 336;
        using var origin = dc.PushTransform(Matrix.CreateScale(scale, scale) *
            Matrix.CreateTranslation(Bounds.Width / 2, Bounds.Height / 2));
        dc.DrawEllipse(null, Faint, default, 157, 157);
        dc.DrawEllipse(null, Faint, default, 110, 110);
        dc.DrawEllipse(Brush.Parse("#30133B50"), Faint, default, 90, 90);
        for (int i = 0; i < 360; i += 3)
        {
            var a = i - (Heading ?? 0);
            bool major = i % 15 == 0;
            dc.DrawLine(major ? Major : Minor, Polar(a, 149), Polar(a, major ? 136 : 143));
            if (i % 45 != 0 || Heading == null) continue;
            var text = i switch { 0 => "N", 90 => "E", 180 => "S", 270 => "W", _ => i.ToString("000") };
            var label = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(DashboardTheme.Mono), i % 90 == 0 ? 18 : 14, i % 90 == 0 ? Ice : Dim);
            dc.DrawText(label, Polar(a, 122) - new Point(label.Width / 2, label.Height / 2));
        }
        foreach (int i in new[] { 0, 90, 180, 270 })
            dc.DrawLine(Accent, Polar(i, 83), Polar(i, 98));

        dc.DrawGeometry(Ice, null, Index);
        dc.DrawGeometry(Brush.Parse("#12384D"), Accent, Ground ? Rover : Airframe);
        if (!Ground) dc.DrawGeometry(null, new Pen(Brush.Parse("#4998B4")), Details);
        for (int i = 0; i < 3; i++)
        {
            double length = 7 - i * 2;
            dc.DrawLine(Accent, new Point(-length, 56 + i * 6), new Point(length, 56 + i * 6));
        }
    }
}
