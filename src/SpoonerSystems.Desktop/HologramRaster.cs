using System.Numerics;

namespace SpoonerSystems.Desktop;

// Depth-buffered orthographic projection. Keeping the surface in system memory
// also supports the software compositor, headless tests and remote desktops.
internal sealed class HologramRaster
{
    private float[] depth = [];
    private int[] color = [];
    private Vector3[] projected = [];
    private int width, height;
    internal Matrix4x4 Projection { get; private set; }
    internal bool FitDial { get; set; }

    internal int[] Draw(HologramModel model, int w, int h, float yaw, float elevation,
        float bank, float pitch, float zoom, float panX, float panY)
    {
        width = w;
        height = h;
        if (depth.Length != w*h) { depth = new float[w*h]; color = new int[w*h]; }
        Array.Fill(depth, float.NegativeInfinity);
        Array.Clear(color);
        var hull = model.Parts[0].Finish == Surface.Hull;
        var points = model.Parts[0].Mesh.Points;
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        if (hull)
        {
            foreach (var point in points) { min = Vector3.Min(min, point); max = Vector3.Max(max, point); }
        }
        else { min = new(-.46f,0,-.4f); max = new(.46f,1.94f,.4f); }
        var center = (min + max) / 2;
        // A positive heading change lowers the starboard (+X) wing.
        var rotation = Matrix4x4.CreateRotationZ(-bank) * Matrix4x4.CreateRotationX(pitch) *
            Matrix4x4.CreateRotationY(MathF.PI + yaw) * Matrix4x4.CreateRotationX(elevation);
        var size = max - min;
        float scale = hull
            ? Math.Min(w / Math.Max(size.X, size.Z * .79f), h / Math.Max(size.Y * 1.4f, size.Z * .66f)) * .88f
            : Math.Min(w / 1.05f, h / size.Y) * .96f;
        if (hull)
        {
            // Keep the pivot fixed while allowing long hulls to turn end-on.
            Vector3 extent = default;
            float radiusSquared = 0;
            foreach (var point in points)
            {
                var p = Vector3.Transform(point - center, rotation);
                if (FitDial) radiusSquared = Math.Max(radiusSquared, p.X * p.X + p.Y * p.Y);
                else extent = Vector3.Max(extent, Vector3.Abs(p));
            }
            scale = FitDial && radiusSquared > 0
                ? .33f * Math.Min(w, h) / MathF.Sqrt(radiusSquared)
                : Math.Min(scale, .46f * Math.Min(w / extent.X, h / extent.Y));
        }
        scale *= zoom;
        var view = Matrix4x4.CreateTranslation(-center) * rotation * Matrix4x4.CreateScale(scale,-scale,scale)
            * Matrix4x4.CreateTranslation(w*(.5f + panX),h*(.5f + panY),0);
        Projection=view;
        foreach (var part in model.Parts)
        {
            var mesh = part.Mesh;
            var matrix = part.Pose * view;
            if (projected.Length < mesh.Points.Length) projected = new Vector3[mesh.Points.Length];
            for (int i = 0; i < mesh.Points.Length; i++) projected[i] = Vector3.Transform(mesh.Points[i], matrix);
            var indices = mesh.Indices;
            for (int i = 0; i < indices.Length; i += 3)
                Triangle(projected[indices[i]], projected[indices[i+1]], projected[indices[i+2]], part.Finish);
        }
        // Silhouette and depth discontinuities catch more light than flat faces.
        float edge = Math.Max(2, Math.Max(w,h) * .018f);
        for (int y = 1; y < h-1; y++)
        for (int i = y*w+1; i < (y+1)*w-1; i++)
        {
            if (color[i] == 0) continue;
            float z = depth[i] - edge;
            if (depth[i-1] < z || depth[i+1] < z || depth[i-w] < z || depth[i+w] < z)
                color[i] = (color[i] & 255) < 110 && ((color[i] >> 16) & 255) > 160 ?
                    unchecked((int)0xffffca8a) : unchecked((int)0xff9af5ff);
            else if (y % 5 == 0) color[i] -= (color[i] & 0x00f8f8f8) >> 3;
        }
        return color;
    }

    private void Triangle(Vector3 a, Vector3 b, Vector3 c, Surface finish)
    {
        var ab = b - a;
        var ac = c - a;
        var n = Vector3.Cross(ab,ac);
        if (Math.Abs(n.Z) < .001f) return;
        int x0 = Math.Max(0, (int)MathF.Ceiling(Math.Min(a.X, Math.Min(b.X,c.X))));
        int y0 = Math.Max(0, (int)MathF.Ceiling(Math.Min(a.Y, Math.Min(b.Y,c.Y))));
        int x1 = Math.Min(width-1, (int)Math.Max(a.X, Math.Max(b.X,c.X)));
        int y1 = Math.Min(height-1, (int)Math.Max(a.Y, Math.Max(b.Y,c.Y)));
        if (x1 < x0 || y1 < y0) return;
        float inverse = 1 / n.Z;
        var normal = Vector3.Normalize(n) * Math.Sign(n.Z);
        float light = Math.Max(0, -.54f*normal.X - .74f*normal.Y + .4f*normal.Z);
        float rim = 1 - normal.Z;
        float intensity = Math.Min(1, .17f + .66f*light + .55f*rim*rim);
        int pixel = finish switch
        {
            Surface.Injury => Rgb(255,60+80*intensity,45),
            Surface.Tool => Rgb(155+95*intensity,80+115*intensity,34+46*intensity),
            Surface.Suit => Rgb(15,46+77*intensity,74+85*intensity),
            Surface.Body => Rgb(55*intensity,90+116*intensity,130+119*intensity),
            Surface.Bones => Rgb(190*intensity,125+120*intensity,140+114*intensity),
            _ => Rgb(12+142*intensity*intensity,30+201*intensity,62+192*intensity)
        };
        float dx = ac.Y*inverse, dy = -ab.Y*inverse;
        for (int y = y0; y <= y1; y++)
        {
            float u = ((x0-a.X)*ac.Y - (y-a.Y)*ac.X) * inverse;
            float v = ((y-a.Y)*ab.X - (x0-a.X)*ab.Y) * inverse;
            for (int x = x0; x <= x1; x++, u += dx, v += dy)
            {
                if (u < -.0001f || v < -.0001f || u+v > 1.0001f) continue;
                float z = a.Z + ab.Z*u + ac.Z*v;
                int index = y*width+x;
                if (z <= depth[index]) continue;
                depth[index] = z;
                color[index] = pixel;
            }
        }
    }

    private static int Rgb(float r,float g,float b) => unchecked((int)0xff000000) | (int)r << 16 | (int)g << 8 | (int)b;
}
