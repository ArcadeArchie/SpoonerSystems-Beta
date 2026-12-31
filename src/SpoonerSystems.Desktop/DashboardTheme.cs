using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace SpoonerSystems.Desktop;

// The default dashboard palette in app/style.css, shared by XAML and drawn instruments.
public static class DashboardTheme
{
    private static IBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
    private static readonly Appearance Style = Appearance.Active;
    private static IBrush Surface(int r, int g, int b)
    {
        var c = Color.Parse(Style.Background);
        static byte Add(byte value, int amount) => (byte)Math.Min(255,value + amount);
        return new ImmutableSolidColorBrush(Color.FromRgb(Add(c.R,r),Add(c.G,g),Add(c.B,b)));
    }
    public static readonly IBrush Background = Brush(Style.Background);
    public static readonly IBrush Panel = Surface(4,9,13);
    public static readonly IBrush Deck = Surface(8,16,21);
    public static readonly IBrush Plate = Surface(15,27,34);
    public static readonly IBrush Line = Brush("#29"+Style.Accent[1..]);
    public static readonly IBrush Outline = Brush("#57"+Style.Accent[1..]);
    public static readonly IBrush Highlight = Brush("#9E"+Style.Accent[1..]);
    public static readonly IBrush Cyan = Brush(Style.Accent);
    public static readonly IBrush Teal = Brush("#33D1B9");
    public static readonly IBrush Text = Brush("#EAF6FB");
    public static readonly IBrush Secondary = Brush("#B9CDD8");
    public static readonly IBrush Dim = Brush("#8FA8B6");
    public static readonly IBrush Green = Brush("#45E29B");
    public static readonly IBrush Amber = Brush("#FFB63F");
    public static readonly IBrush Red = Brush("#FF4C5F");

    private const string Fonts = "avares://SpoonerSystems.Desktop/Fonts#";
    public static readonly FontFamily Body = new(Style.Font == "Barlow" ? Fonts + "Barlow" : Style.Font);
    public static readonly FontFamily Condensed = new(Style.Font == "Barlow" ? Fonts + "Barlow Semi Condensed" : Style.Font);
    public static readonly FontFamily Mono = new(Fonts + "JetBrains Mono");
    public static readonly FuncValueConverter<object, string?> Uppercase = new(value => value?.ToString()?.ToUpperInvariant());

    // The angled corner of .pc in app/style.css. Recompute only when a panel is resized.
    public static readonly FuncValueConverter<Rect, Geometry> PanelClip = new(bounds =>
    {
        double w = bounds.Width, h = bounds.Height, cut = Math.Min(13, Math.Min(w, h));
        var clip = new StreamGeometry();
        using var path = clip.Open();
        path.BeginFigure(default, true);
        path.LineTo(new Point(w - cut, 0));
        path.LineTo(new Point(w, cut));
        path.LineTo(new Point(w, h));
        path.LineTo(new Point(0, h));
        path.EndFigure(true);
        return clip;
    });
}
