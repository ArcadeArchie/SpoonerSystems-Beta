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
        uniform shader clouds;
        uniform float2 cloudSize;
        uniform shader heights;
        uniform shader hills;
        uniform float2 tileSize;
        uniform float2 heightSize;
        uniform float lift;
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
            float3 normal = float3(xy,z);
            if (giant == 0.0) {
                float u = atan(p.y, p.x) / 6.28318530718;
                float v = 0.5 - asin(clamp(p.z, -1.0, 1.0)) / 3.14159265359;
                color = surface.eval(float2(u, v) * dimensions).rgb;
                if (lift > 0) {
                    // Central differences along longitude and latitude in body space.
                    float2 uv = float2(u,v) * heightSize;
                    float2 d = float2(1.6, heightSize.x == heightSize.y ? 3.2 : 1.6);
                    float dx = heights.eval(uv+float2(d.x,0)).r - heights.eval(uv-float2(d.x,0)).r;
                    float dy = heights.eval(uv-float2(0,d.y)).r - heights.eval(uv+float2(0,d.y)).r;
                    float latitudeScale = max(length(p.xy), .06);
                    float3 east = float3(-p.y,p.x,0) / latitudeScale;
                    float3 north = cross(p,east);
                    float3 slope = east * (dx * heightSize.x / (12.56637*d.x*latitudeScale))
                                 + north * (dy * heightSize.y / (6.283185*d.y));
                    float detail = smoothstep(180.,850.,radius);
                    float3 gradient = lift * slope * (.7 + .5*detail);
                    if (detail > 0 && tileSize.x > 0) {
                        // Blend the three projections to avoid a seam or a pinched pole.
                        float3 w = pow(abs(p),float3(5));
                        w /= w.x+w.y+w.z;
                        float3 t = 6.3*p;
                        float3 a = hills.eval(t.zy*tileSize).rgb;
                        float3 b = hills.eval(t.xz*tileSize).rgb;
                        float3 c = hills.eval(t.xy*tileSize).rgb;
                        float3 micro = float3(0,a.yx-.5)*w.x + float3(b.x-.5,0,b.y-.5)*w.y
                                     + float3(c.xy-.5,0)*w.z;
                        float strength = detail*smoothstep(0.,.035,heights.eval(uv).r);
                        gradient += (micro-p*dot(p,micro))*strength;
                        color *= 1. + strength*.34*(dot(w,float3(a.z,b.z,c.z))-.45);
                    }
                    float3 n = normalize(p - gradient);
                    normal = float3(dot(n,rightAxis), dot(n,upAxis), dot(n,eyeAxis));
                }
            } else {
                float band = 0.5 + 0.26*sin(62*p.z + sin(14*p.x)) + 0.2*sin(29*p.z);
                color = (giant == 1.0 ? float3(205, 119+62*band, 113+68*band)
                                      : float3(80+65*band, 116+48*band, 169)) / 255.0;
            }
            if (cloudSize.x > 0) {
                // A slightly higher sphere gives the cloud deck parallax near the limb.
                float3 air = normalize(p + eyeAxis*(sqrt(z*z + .04)-z));
                float2 uv = float2(atan(air.y, air.x)/6.28318530718, .5-asin(clamp(air.z,-1.,1.))/3.14159265359);
                float cover = clouds.eval(uv*cloudSize).r;
                float shadow = clouds.eval((uv+float2(.002,-.001))*cloudSize).r;
                color = mix(color*(1.-shadow*.14),float3(.88,.92,.99),smoothstep(.24,.89,cover)*.43);
            }
            float3 sun = float3(-0.62,0.45,0.64);
            float daylight = max(0.0, dot(float3(xy,z), sun));
            float contrast = .28 + .3*smoothstep(180.,850.,radius);
            float relief = clamp(dot(normal,sun) - daylight, -contrast, contrast);
            float light = .28 + .85*max(0.,daylight + relief);
            float rim = (1-z)*(1-z);
            return half4(min(color*light + (rim*float3(32,102,150) + float3(3,7,14))/255.0, 1.0), 1);
        }
        """, out _);

    private string? body;
    private SKShader? surface;
    private SKSize dimensions, heightSize;
    private SKShader? heights, hills, clouds;
    private SKSize cloudSize;
    private SKSize tileSize;

    // Relative terrain relief from the dashboard's map_surf.js.
    private static float Lift(string id) => id switch
    {
        "Nyx1" => .0374f,
        "Pyro1" => .0421f,
        "Pyro2" => .0431f,
        "Pyro3" => .0897f,
        "Pyro4" => .1042f,
        "Pyro5a" => .048f,
        "Pyro5b" => .0855f,
        "Pyro5c" => .0639f,
        "Pyro5d" => .0724f,
        "Pyro5e" => .1179f,
        "Pyro5f" => .0809f,
        "Pyro6" => .0807f,
        "Stanton1" => .0608f,
        "Stanton1a" => .1019f,
        "Stanton1b" => .0969f,
        "Stanton1c" => .1119f,
        "Stanton1d" => .1689f,
        "Stanton2a" => .0631f,
        "Stanton2b" => .0853f,
        "Stanton2c" => .063f,
        "Stanton3" => 0f,
        "Stanton3a" => .1103f,
        "Stanton3b" => .1199f,
        "Stanton4" => .0337f,
        "Stanton4a" => .0535f,
        "Stanton4b" => .0612f,
        "Stanton4c" => .06f,
        _ => 0
    };

    internal SKShader? Create(string id, Camera camera, Point center, double radius,bool atmosphere=false)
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
            using var data = typeof(GlobeShader).Assembly.GetManifestResourceStream("surface." + id.ToLowerInvariant() + "_h");
            using var height = data == null ? null : SKImage.FromEncodedData(data);
            heights?.Dispose();
            heights = height?.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Clamp, new SKSamplingOptions(SKFilterMode.Linear));
            heightSize = height == null ? default : new SKSize(height.Width, height.Height);
            using var sky = typeof(GlobeShader).Assembly.GetManifestResourceStream("cloud." + id.ToLowerInvariant());
            using var cloud = sky == null ? null : SKImage.FromEncodedData(sky);
            clouds?.Dispose();
            clouds = cloud?.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Clamp, new SKSamplingOptions(SKFilterMode.Linear));
            cloudSize = cloud == null ? default : new SKSize(cloud.Width,cloud.Height);
            body = id;
        }

        if (heights != null && radius > 180 && hills == null)
        {
            using var tile = typeof(GlobeShader).Assembly.GetManifestResourceStream("surface.hills");
            using var image = tile == null ? null : SKImage.FromEncodedData(tile);
            hills = image?.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, new SKSamplingOptions(SKFilterMode.Linear));
            if (image != null) tileSize = new SKSize(image.Width, image.Height);
        }

        static SKPoint3 Axis(Km p) => new((float)p.X, (float)p.Y, (float)p.Z);
        using var uniforms = new SKRuntimeEffectUniforms(Effect)
        {
            ["cloudSize"] = atmosphere ? cloudSize : default(SKSize),
            ["dimensions"] = dimensions,
            ["heightSize"] = heightSize,
            ["tileSize"] = hills == null ? default(SKSize) : tileSize,
            ["lift"] = heights == null ? 0f : Lift(id),
            ["center"] = new SKPoint((float)center.X, (float)center.Y),
            ["radius"] = (float)radius,
            ["rightAxis"] = Axis(camera.Right),
            ["upAxis"] = Axis(camera.Up),
            ["eyeAxis"] = Axis(camera.Eye),
            ["giant"] = dimensions.Width > 0 ? 0f : id == "Stanton2" ? 1f : 2f
        };
        using var children = new SKRuntimeEffectChildren(Effect) { ["clouds"] = clouds ?? surface, ["surface"] = surface, ["heights"] = heights ?? surface, ["hills"] = hills ?? surface };
        return Effect.ToShader(uniforms, children);
    }

    public void Dispose()
    {
        surface?.Dispose();
        heights?.Dispose();
        clouds?.Dispose();
        clouds=null;
        hills?.Dispose();
        hills = null;
        heights = null;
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
