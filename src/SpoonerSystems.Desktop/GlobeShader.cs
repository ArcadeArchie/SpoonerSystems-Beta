using Avalonia;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace SpoonerSystems.Desktop;

// Skia runs this effect on the window's GPU backend or its software rasterizer.
// Draw directly into the scene so only visible fragments need to be shaded.
internal sealed class GlobeShader : IDisposable
{
    private static readonly SKRuntimeEffect? Effect = SKRuntimeEffect.CreateShader("""
        uniform shader surface;
        uniform float2 dimensions;
        uniform float2 center;
        uniform float radius;
        uniform float3 rightAxis;
        uniform float3 upAxis;
        uniform float3 eyeAxis;
        uniform float giant;

        half4 main(float2 pos) {
            float2 xy = (pos - center) * float2(1, -1) / radius;
            float z = sqrt(max(0.0, 1.0 - dot(xy, xy)));
            float3 p = rightAxis * xy.x + upAxis * xy.y + eyeAxis * z;
            float3 color;
            if (giant == 0.0) {
                float u = atan(p.y, p.x) / 6.28318530718;
                float v = 0.5 - asin(clamp(p.z, -1.0, 1.0)) / 3.14159265359;
                color = surface.eval(float2(u, v) * dimensions).rgb;
            } else {
                float band = 0.5 + 0.26*sin(62*p.z + sin(14*p.x)) + 0.2*sin(29*p.z);
                color = (giant == 1.0 ? float3(205, 119+62*band, 113+68*band)
                                      : float3(80+65*band, 116+48*band, 169)) / 255.0;
            }
            float light = 0.28 + 0.85*max(0.0, dot(float3(xy,z), float3(-0.62,0.45,0.64)));
            float rim = (1-z)*(1-z);
            return half4(min(color*light + (rim*float3(32,102,150) + float3(3,7,14))/255.0, 1.0), 1);
        }
        """, out _);

    private string? body;
    private SKShader? surface;
    private SKSize dimensions;

    internal SKShader? Create(string id, Camera camera, Point center, double radius)
    {
        if (Effect == null) return null;
        if (body != id)
        {
            using var stream = typeof(GlobeShader).Assembly.GetManifestResourceStream("surface." + id.ToLowerInvariant());
            using var image = stream == null ? null : SKImage.FromEncodedData(stream);
            surface?.Dispose();
            surface = image == null ? SKShader.CreateColor(SKColors.Black) :
                image.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Clamp, new SKSamplingOptions(SKFilterMode.Linear));
            dimensions = image == null ? default : new SKSize(image.Width, image.Height);
            body = id;
        }

        static SKPoint3 Axis(Km p) => new((float)p.X, (float)p.Y, (float)p.Z);
        using var uniforms = new SKRuntimeEffectUniforms(Effect)
        {
            ["dimensions"] = dimensions,
            ["center"] = new SKPoint((float)center.X, (float)center.Y),
            ["radius"] = (float)radius,
            ["rightAxis"] = Axis(camera.Right),
            ["upAxis"] = Axis(camera.Up),
            ["eyeAxis"] = Axis(camera.Eye),
            ["giant"] = dimensions.Width > 0 ? 0f : id == "Stanton2" ? 1f : 2f
        };
        using var children = new SKRuntimeEffectChildren(Effect) { ["surface"] = surface };
        return Effect.ToShader(uniforms, children);
    }

    public void Dispose()
    {
        surface?.Dispose();
        surface = null;
        body = null;
    }
}

// Each queued frame owns its shader, including a reference to the shared texture.
internal sealed class GlobeDraw(Rect bounds, SKShader shader) : ICustomDrawOperation
{
    public Rect Bounds => bounds;
    public bool HitTest(Point p) => false;
    public bool Equals(ICustomDrawOperation? other) => false;
    public void Dispose() => shader.Dispose();

    public void Render(ImmediateDrawingContext context)
    {
        var feature = context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) as ISkiaSharpApiLeaseFeature;
        if (feature == null) return;
        using var lease = feature.Lease();
        using var paint = new SKPaint
        {
            Shader = shader, IsAntialias = true,
            Color = SKColors.White.WithAlpha((byte)(255 * lease.CurrentOpacity))
        };
        lease.SkCanvas.DrawCircle((float)bounds.Center.X, (float)bounds.Center.Y, (float)bounds.Width / 2, paint);
    }
}
