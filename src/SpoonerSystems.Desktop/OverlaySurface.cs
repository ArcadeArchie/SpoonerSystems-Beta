using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SpoonerSystems.Desktop;

// One small unowned layered window per visible card. All calls run on the
// Avalonia UI thread. Windows routes pointer input through the whole surface.
internal sealed class OverlaySurface : IDisposable
{
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    private static extern nint CreateWindowEx(uint ex,string name,string text,uint style,int x,int y,int w,int h,
        nint parent,nint menu,nint instance,nint param);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint hwnd,uint mode);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd,int mode);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(nint hwnd,nint dest,ref Point at,ref Size size,
        nint src,ref Point origin,uint key,ref uint blend,uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc,nint bitmap);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);

    private nint handle;
    private Placard? last;
    private long raised;
    internal nint Handle => handle;
    internal void Hide()
    {
        if (last == null) return;
        ShowWindow(handle,0);
        last = null;
    }

    internal bool Present(Placard item)
    {
        if (handle == 0)
        {
            // NOACTIVATE | LAYERED | TRANSPARENT | TOOLWINDOW | TOPMOST, WS_POPUP.
            handle = CreateWindowEx(0x080800A8,"STATIC","",0x80000000,0,0,1,1,0,0,0,0);
            if (handle == 0) return false;
            if (item.Layer != Layer.Inputs && !SetWindowDisplayAffinity(handle,0x11))
            {
                Dispose();
                return false;
            }
        }
        var at = item.Bounds.Location;
        if (last == null || item.Card != last.Card || item.Scale != last.Scale ||
            item.Background != last.Background || item.Opacity != last.Opacity)
        {
            using var image = Render(item);
            var dc = CreateCompatibleDC(0);
            if (dc == 0) return false;
            nint bitmap = 0, old = 0;
            try
            {
                bitmap = image.GetHbitmap(Color.FromArgb(0));
                old = SelectObject(dc,bitmap);
                var origin = new Point();
                var size = image.Size;
                uint blend = 0x01000000u | ((uint)item.Opacity << 16);
                if (!UpdateLayeredWindow(handle,0,ref at,ref size,dc,ref origin,0,ref blend,2)) return false;
            }
            finally
            {
                if (old != 0) SelectObject(dc,old);
                if (bitmap != 0) DeleteObject(bitmap);
                DeleteDC(dc);
            }
        }
        if (last?.Bounds != item.Bounds || Environment.TickCount64-raised > 5000)
        {
            if (!SetWindowPos(handle,-1,at.X,at.Y,0,0,0x0051)) return false; // SHOWWINDOW | NOACTIVATE | NOSIZE
            raised = Environment.TickCount64;
        }
        last = item;
        return true;
    }

    public void Dispose()
    {
        if (handle != 0) DestroyWindow(handle);
        handle = 0;
        last = null;
    }

    internal static Bitmap Render(Placard item)
    {
        var face = new Bitmap(item.Bounds.Width,item.Bounds.Height,PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(face);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(item.Scale,item.Scale);
        float w = face.Width/item.Scale, h = face.Height/item.Scale;
        var card = item.Card;
        var color = Color.FromArgb(255,Color.FromArgb(card.Accent));
        using var accent = new SolidBrush(color);
        using var pen = new Pen(color,2);
        using var dim = new SolidBrush(Color.FromArgb(210,228,237));
        using var bg = new SolidBrush(Color.FromArgb(Math.Clamp(item.Background,0,100)*255/100,4,16,25));
        void Text(string value, float x, float y, float width, float pixels, Brush brush, bool centre = false)
        {
            if (string.IsNullOrEmpty(value)) return;
            using var font = new Font("Bahnschrift",pixels,FontStyle.Bold,GraphicsUnit.Pixel);
            using var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap, Alignment = centre ? StringAlignment.Center : StringAlignment.Near };
            using var path = new GraphicsPath(FillMode.Winding);
            path.AddString(value,font.FontFamily,(int)font.Style,font.Size,new RectangleF(x,y,width,pixels*1.6f),format);
            g.FillPath(brush,path);
        }
        if (item.Layer == Layer.Pin)
        {
            using var red = new Pen(Color.FromArgb(255,89,90),3);
            using var shade = new SolidBrush(Color.FromArgb(212,7,17,26));
            g.FillRectangle(shade,4,0,w-8,25);
            Text(card.Title,4,2,w-8,16,Brushes.White,true);
            PointF[] vertices = [new(56,28),new(69,41),new(56,54),new(43,41)];
            g.FillPolygon(shade,vertices);
            g.DrawPolygon(red,vertices);
            g.DrawLine(red,56,54,56,h);
            return face;
        }
        g.FillPolygon(bg,new PointF[] { new(0,0),new(w-12,0),new(w,12),new(w,h),new(0,h) });
        g.FillRectangle(accent,0,0,4,h);
        g.FillRectangle(accent,4,0,w*.16f,2);
        if (card.Controls is { } ctrl)
        {
            using var rail = new Pen(Color.FromArgb(160,168,204,217),2);
            void Meter(int i,string label,double value)
            {
                float x = 42+i*74;
                Text(label,x-36,10,72,13,dim,true);
                g.DrawLine(rail,x-28,49,x+28,49);
                g.DrawLine(rail,x,43,x,55);
                g.FillRectangle(accent,x-3+(float)value*27,40,6,18);
            }
            Meter(0,"SIDE",ctrl.Side); Meter(1,"FWD",ctrl.Forward); Meter(2,"UP",ctrl.Up);
            Meter(3,"PITCH",ctrl.Pitch); Meter(4,"YAW",ctrl.Yaw); Meter(5,"ROLL",ctrl.Roll);
            if (ctrl.Boost) g.FillRectangle(Brushes.Orange,449,16,65,48);
            Text("BOOST",447,31,69,14,ctrl.Boost ? Brushes.Black : dim,true);
            return face;
        }
        float left = 18;
        if (item.Layer == Layer.Guide)
        {
            left = 100;
            g.DrawEllipse(pen,18,16,62,62);
            var saved = g.Save();
            g.TranslateTransform(49,47);
            g.RotateTransform((float)(card.Angle ?? 0));
            if (card.Angle.HasValue)
                g.FillPolygon(accent,new PointF[] { new(0,-24),new(14,17),new(0,9),new(-14,17) });
            else g.DrawPolygon(pen,new PointF[] { new(0,-15),new(13,0),new(0,15),new(-13,0) });
            g.Restore(saved);
        }
        float width = w-left-14;
        Text(card.Label,left,9,width,14,accent);
        Text(card.Title,left,28,width,26,Brushes.White);
        Text(card.Detail,left,63,width,17,dim);
        if (card.Extra != "") Text(card.Extra,left,91,width,16,accent);
        return face;
    }
}
