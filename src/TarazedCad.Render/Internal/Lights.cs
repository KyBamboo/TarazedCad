using System.Numerics;
using System.Runtime.CompilerServices;

namespace TarazedCad.Rendering;

/// <summary>One-sided emitting rectangle (front side = <see cref="N"/>), in render (re-centred, float) space.</summary>
internal readonly struct RectLight
{
    // Corner is one corner of the rectangle, Ex and Ey its full edge vectors from there; Radiance is linear RGB.
    public readonly Vector3 Corner, Ex, Ey, N, Center, Radiance;
    public readonly float Area, ExLen, EyLen;
    public readonly bool Visible;

    public RectLight(Vector3 center, Vector3 halfU, Vector3 halfV, Vector3 n, Vector3 radiance, bool visible)
    {
        Center = center; Corner = center - halfU - halfV; Ex = 2 * halfU; Ey = 2 * halfV;
        ExLen = Ex.Length(); EyLen = Ey.Length();
        var nn = Vector3.Cross(Ex, Ey);
        Area = nn.Length();
        // Keep the user's facing while making the frame right handed.
        N = Vector3.Normalize(n);
        if (Vector3.Dot(nn, N) < 0) { Corner = center + halfU - halfV; Ex = -Ex; }
        Radiance = radiance; Visible = visible;
    }

    /// <summary>Front-face ray intersection on (0, tMax).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Intersect(Vector3 o, Vector3 d, ref float tMax)
    {
        float dn = Vector3.Dot(d, N);
        // Rays parallel to the light or arriving from behind it miss (the light only emits from its front).
        if (dn >= -1e-7f) return false;
        // Distance along the ray to the rectangle's plane.
        float t = Vector3.Dot(Center - o, N) / dn;
        if (!(t > 0) || t >= tMax) return false;
        var q = o + d * t - Corner;
        // Projections onto the (unnormalised) edges: inside when 0 <= u <= |Ex|² and 0 <= v <= |Ey|², with no
        // division.
        float u = Vector3.Dot(q, Ex), v = Vector3.Dot(q, Ey);
        if (u < 0 || v < 0 || u > ExLen * ExLen || v > EyLen * EyLen) return false;
        tMax = t;
        return true;
    }
}

/// <summary>
/// Solid-angle sampling of a spherical rectangle (Ureña, Fajardo &amp; King 2013, "An Area-Preserving Parametrization
/// for Spherical Rectangles"). Computed in double precision for robustness.
/// </summary>
internal struct SphericalRect
{
    private Vector3 _o;
    private double _x0, _y0, _x1, _y1, _z0, _b0, _b1, _k;
    private Vector3 _x, _y, _z;
    /// <summary>Solid angle subtended by the rectangle (0 when the point is in its plane).</summary>
    public double SolidAngle;

    /// <summary>Below this solid angle (or above this distance ratio) area sampling is used instead.</summary>
    public const double MinSolidAngle = 1e-4;

    public SphericalRect(in RectLight l, Vector3 o)
    {
        _o = o;
        // Local frame of the rectangle: x and y along its edges, z its normal, flipped if needed so the rectangle's
        // plane lies at z0 < 0 seen from the shading point o.
        _x = l.Ex / l.ExLen; _y = l.Ey / l.EyLen; _z = Vector3.Cross(_x, _y);
        var d = l.Corner - o;
        _z0 = Vector3.Dot(d, _z);
        if (_z0 > 0) { _z = -_z; _z0 = -_z0; }
        // The rectangle spans [x0, x1] x [y0, y1] in that frame.
        _x0 = Vector3.Dot(d, _x); _y0 = Vector3.Dot(d, _y);
        _x1 = _x0 + l.ExLen; _y1 = _y0 + l.EyLen;
        _b0 = _b1 = _k = 0; SolidAngle = 0;
        // A point in the plane of the rectangle sees it edge-on: zero solid angle, nothing to sample.
        if (Math.Abs(_z0) < 1e-7 * (l.ExLen + l.EyLen)) return;
        var v00 = new Vec(_x0, _y0, _z0); var v01 = new Vec(_x0, _y1, _z0);
        var v10 = new Vec(_x1, _y0, _z0); var v11 = new Vec(_x1, _y1, _z0);
        // n0..n3 are the normals of the planes through o and each edge; the angles g0..g3 between them are the corner
        // angles of the spherical rectangle, and its solid angle is their sum minus 2π (spherical excess).
        var n0 = Vec.Cross(v00, v10).Normalized(); var n1 = Vec.Cross(v10, v11).Normalized();
        var n2 = Vec.Cross(v11, v01).Normalized(); var n3 = Vec.Cross(v01, v00).Normalized();
        double g0 = Math.Acos(Math.Clamp(-Vec.Dot(n0, n1), -1, 1));
        double g1 = Math.Acos(Math.Clamp(-Vec.Dot(n1, n2), -1, 1));
        double g2 = Math.Acos(Math.Clamp(-Vec.Dot(n2, n3), -1, 1));
        double g3 = Math.Acos(Math.Clamp(-Vec.Dot(n3, n0), -1, 1));
        // Constants of the parametrisation that Sample inverts.
        _b0 = n0.Z; _b1 = n2.Z;
        _k = 2 * Math.PI - g2 - g3;
        SolidAngle = Math.Max(0, g0 + g1 - _k);
    }

    /// <summary>Maps (u, v) ∈ [0,1)² to a point on the rectangle, uniformly in solid angle.</summary>
    public readonly Vector3 Sample(Vector2 uv)
    {
        double u = uv.X, v = uv.Y;
        // u picks the x coordinate: invert the solid angle swept from the x0 edge (au is that partial angle plus k).
        double au = u * SolidAngle + _k;
        double sinAu = Math.Sin(au);
        double fu = (Math.Cos(au) * _b0 - _b1) / (Math.Abs(sinAu) < 1e-12 ? 1e-12 : sinAu);
        double cu = Math.CopySign(1.0, fu) / Math.Sqrt(fu * fu + _b0 * _b0);
        cu = Math.Clamp(cu, -0.9999999999, 0.9999999999);
        double xu = -(cu * _z0) / Math.Sqrt(1 - cu * cu);
        xu = Math.Clamp(xu, _x0, _x1);
        // v picks y so that the points are uniform in solid angle along the vertical strip at xu (uniform in h = sin
        // of the elevation angle within the strip).
        double dd = Math.Sqrt(xu * xu + _z0 * _z0);
        double h0 = _y0 / Math.Sqrt(dd * dd + _y0 * _y0);
        double h1 = _y1 / Math.Sqrt(dd * dd + _y1 * _y1);
        double hv = h0 + v * (h1 - h0), hv2 = hv * hv;
        double yv = hv2 < 1 - 1e-12 ? hv * dd / Math.Sqrt(1 - hv2) : _y1;
        yv = Math.Clamp(yv, _y0, _y1);
        return _o + (float)xu * _x + (float)yv * _y + (float)_z0 * _z;
    }

    private readonly record struct Vec(double X, double Y, double Z)
    {
        public static Vec Cross(Vec a, Vec b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        public static double Dot(Vec a, Vec b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        public Vec Normalized() { var l = Math.Sqrt(X * X + Y * Y + Z * Z); return l > 0 ? new Vec(X / l, Y / l, Z / l) : this; }
    }
}

/// <summary>Procedural studio sky: vertical gradient plus an optional soft glow lobe, importance-sampled from a table.</summary>
internal sealed class EnvLight
{
    private const int Nu = 128, Nv = 64;
    private readonly Vector3 _top, _horizon, _bottom, _glowColor, _glowDir;
    private readonly float _glowPower;
    private readonly bool _hasGlow;
    private readonly Distribution2D _dist;

    /// <summary>Mean luminance over the upper hemisphere (used for light-selection weights).</summary>
    public float UpperMeanLuminance { get; }

    /// <summary>The sky's parameters and sampling table as the CPU evaluates them, for the GPU tracer's copy.</summary>
    internal (Vector3 Top, Vector3 Horizon, Vector3 Bottom, Vector3 GlowColor, Vector3 GlowDir, float GlowPower, bool HasGlow, Distribution2D Distribution) Parts =>
        (_top, _horizon, _bottom, _glowColor, _glowDir, _glowPower, _hasGlow, _dist);
    public bool IsBlack { get; }

    public EnvLight(PhotoBoxEnvironment env, StudioFrame frame)
    {
        float k = (float)Math.Max(0, env.EnvironmentIntensity);
        static Vector3 C(TarazedCad.Imaging.ColorRgba c) => new(MathF.Max(0, c.R), MathF.Max(0, c.G), MathF.Max(0, c.B));
        _top = C(env.SkyTop) * k; _horizon = C(env.SkyHorizon) * k; _bottom = C(env.SkyBottom) * k;
        _hasGlow = env.SkyGlowIntensity > 0;
        if (_hasGlow)
        {
            var g = env.PlaceRigDirection(env.SkyGlowDirection);
            var gw = frame.DirToWorld(g).Normalized();
            _glowDir = new Vector3((float)gw.X, (float)gw.Y, (float)gw.Z);
            _glowColor = C(env.SkyGlowColor) * (float)env.SkyGlowIntensity * k;
            _glowPower = (float)Math.Max(1, env.SkyGlowSharpness);
        }
        // Sampling table over the equal-area parametrisation (u → φ, v → z = 1 - 2v). The lower hemisphere is
        // excluded when a floor hides it (BSDF sampling still covers it with full MIS weight).
        bool floor = env.Backdrop != BackdropShape.None;
        var func = new float[Nu * Nv];
        double upper = 0; int upperCount = 0;
        for (int iv = 0; iv < Nv; iv++)
        {
            // z uniform in [-1, 1] with φ uniform is an equal-area map of the sphere (Archimedes), so every table
            // cell covers the same solid angle, 4π / (Nu · Nv).
            float z = 1 - 2 * (iv + 0.5f) / Nv;
            for (int iu = 0; iu < Nu; iu++)
            {
                float phi = 2 * MathF.PI * (iu + 0.5f) / Nu;
                float s = MathF.Sqrt(MathF.Max(0, 1 - z * z));
                var d = new Vector3(s * MathF.Cos(phi), s * MathF.Sin(phi), z);
                float lum = Bsdf.Luminance(Radiance(d));
                if (z >= 0) { upper += lum; upperCount++; }
                // The floor hides the sky from slightly below the horizon down; the small 1e-4 keeps every other cell
                // sampleable.
                func[iv * Nu + iu] = floor && z < -0.02f ? 0f : lum + 1e-4f;
            }
        }
        UpperMeanLuminance = upperCount > 0 ? (float)(upper / upperCount) : 0f;
        IsBlack = UpperMeanLuminance <= 0 && Bsdf.Luminance(_bottom) <= 0;
        _dist = new Distribution2D(func, Nu, Nv);
    }

    /// <summary>Radiance arriving from direction <paramref name="d"/> (unit, world orientation).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3 Radiance(Vector3 d)
    {
        float z = Math.Clamp(d.Z, -1f, 1f);
        // Smoothstep of √|z|: blends horizon colour into the top (z > 0) or bottom (z < 0) colour.
        float t = MathF.Sqrt(MathF.Abs(z));
        t = t * t * (3 - 2 * t);
        var c = z >= 0 ? Vector3.Lerp(_horizon, _top, t) : Vector3.Lerp(_horizon, _bottom, t);
        if (_hasGlow)
        {
            // Glow lobe: cos^power falloff around the glow direction.
            float g = Vector3.Dot(d, _glowDir);
            if (g > 0) c += _glowColor * MathF.Pow(g, _glowPower);
        }
        return c;
    }

    /// <summary>Importance-samples a direction; returns its solid-angle pdf.</summary>
    public Vector3 Sample(Vector2 u, out float pdf)
    {
        var uv = _dist.Sample(u, out var pdfUv);
        float z = 1 - 2 * uv.Y, phi = 2 * MathF.PI * uv.X;
        float s = MathF.Sqrt(MathF.Max(0, 1 - z * z));
        // The (u, v) square maps to the sphere with a constant Jacobian of 4π (equal area), so dividing by 4π turns
        // the table's area pdf into a solid-angle pdf.
        pdf = pdfUv / (4 * MathF.PI);
        return new Vector3(s * MathF.Cos(phi), s * MathF.Sin(phi), z);
    }

    /// <summary>Solid-angle pdf of <see cref="Sample"/> for direction <paramref name="d"/>.</summary>
    public float Pdf(Vector3 d)
    {
        // Inverse of the mapping in Sample: φ in [0, 2π) to u, z to v = (1 - z) / 2.
        float phi = MathF.Atan2(d.Y, d.X);
        if (phi < 0) phi += 2 * MathF.PI;
        var uv = new Vector2(phi / (2 * MathF.PI), (1 - Math.Clamp(d.Z, -1f, 1f)) * 0.5f);
        return _dist.Pdf(uv) / (4 * MathF.PI);
    }
}
