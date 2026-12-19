using System.Runtime.CompilerServices;

namespace TarazedCad.Sketching;

/// <summary>Fixed-width gradient storage for <see cref="Ad"/>.</summary>
[InlineArray(Ad.Max)]
internal struct AdGrad
{
    private double _e0;
}

/// <summary>
/// Forward-mode dual number with a gradient over at most <see cref="Max"/> local inputs. Constraint equations are
/// written once in terms of <see cref="Ad"/> and yield exact (analytic) Jacobian rows — no finite differences.
/// </summary>
/// <remarks>
/// Automatic differentiation: every value carries, next to itself, its partial derivatives with respect to each of
/// the equation's inputs. Each operator applies the ordinary calculus rule (sum, product, quotient, chain rule) to
/// those derivatives, so evaluating a residual also produces its gradient, accurate to rounding. The gradient is a
/// fixed 16-wide inline array, so values live on the stack and no allocation happens per evaluation.
/// </remarks>
internal struct Ad
{
    /// <summary>Most inputs one equation may have (the gradient width).</summary>
    public const int Max = 16;
    /// <summary>Value.</summary>
    public double V;
    /// <summary>Partial derivatives ∂V/∂input[i].</summary>
    public AdGrad G;

    /// <summary>Constant: zero gradient.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Ad C(double v) { Ad r = default; r.V = v; return r; }

    /// <summary>Input variable number <paramref name="i"/>: derivative
    /// 1 with respect to itself, 0 to the others.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Ad Var(double v, int i) { Ad r = default; r.V = v; r.G[i] = 1; return r; }

    public static Ad operator +(in Ad a, in Ad b) { Ad r = default; r.V = a.V + b.V; for (int i = 0; i < Max; i++) r.G[i] = a.G[i] + b.G[i]; return r; }
    public static Ad operator -(in Ad a, in Ad b) { Ad r = default; r.V = a.V - b.V; for (int i = 0; i < Max; i++) r.G[i] = a.G[i] - b.G[i]; return r; }
    public static Ad operator -(in Ad a) { Ad r = default; r.V = -a.V; for (int i = 0; i < Max; i++) r.G[i] = -a.G[i]; return r; }
    public static Ad operator *(in Ad a, in Ad b) { Ad r = default; r.V = a.V * b.V; for (int i = 0; i < Max; i++) r.G[i] = a.G[i] * b.V + b.G[i] * a.V; return r; }
    public static Ad operator *(in Ad a, double s) { Ad r = default; r.V = a.V * s; for (int i = 0; i < Max; i++) r.G[i] = a.G[i] * s; return r; }
    public static Ad operator *(double s, in Ad a) => a * s;
    public static Ad operator /(in Ad a, double s) => a * (1.0 / s);
    public static Ad operator +(in Ad a, double s) { var r = a; r.V += s; return r; }
    public static Ad operator -(in Ad a, double s) { var r = a; r.V -= s; return r; }
    public static Ad operator -(double s, in Ad a) { var r = -a; r.V += s; return r; }
    // Quotient rule written as (a' − (a/b)·b') / b, reusing the already computed value a/b.
    public static Ad operator /(in Ad a, in Ad b)
    {
        Ad r = default; r.V = a.V / b.V;
        var inv = 1.0 / b.V;
        for (int i = 0; i < Max; i++) r.G[i] = (a.G[i] - r.V * b.G[i]) * inv;
        return r;
    }

    /// <summary>r = f(a) with derivative d.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Ad Chain(in Ad a, double v, double d) { Ad r = default; r.V = v; for (int i = 0; i < Max; i++) r.G[i] = a.G[i] * d; return r; }

    // d√a = da / (2√a). At a = 0 the derivative is infinite (e.g. the length of a zero-length vector); it is set to 0
    // instead so the Jacobian stays finite. Negative inputs from rounding are treated as 0.
    public static Ad Sqrt(in Ad a)
    {
        var v = Math.Sqrt(Math.Max(a.V, 0));
        return Chain(a, v, v > 1e-300 ? 0.5 / v : 0);
    }
    public static Ad Sin(in Ad a) => Chain(a, Math.Sin(a.V), Math.Cos(a.V));
    public static Ad Cos(in Ad a) => Chain(a, Math.Cos(a.V), -Math.Sin(a.V));
    public static Ad Sq(in Ad a) => Chain(a, a.V * a.V, 2 * a.V);

    // d atan2(y, x) = (x dy − y dx) / (x² + y²). At the origin the angle is undefined; the gradient is left zero.
    public static Ad Atan2(in Ad y, in Ad x)
    {
        Ad r = default; r.V = Math.Atan2(y.V, x.V);
        var d = x.V * x.V + y.V * y.V;
        if (d < 1e-300) return r;
        var ix = x.V / d; var iy = y.V / d;
        for (int i = 0; i < Max; i++) r.G[i] = ix * y.G[i] - iy * x.G[i];
        return r;
    }

    /// <summary>Shifts the value by a multiple of 2π into (−π, π] (derivative unchanged).</summary>
    public static Ad WrapSigned(in Ad a)
    {
        var r = a;
        r.V = Mathematics.MathX.WrapAngleSigned(a.V);
        return r;
    }
}

/// <summary>2D vector of <see cref="Ad"/> values.</summary>
internal struct AdVec
{
    public Ad X, Y;
    public AdVec(in Ad x, in Ad y) { X = x; Y = y; }
    public static AdVec C(double x, double y) => new(Ad.C(x), Ad.C(y));
    public static AdVec operator +(in AdVec a, in AdVec b) => new(a.X + b.X, a.Y + b.Y);
    public static AdVec operator -(in AdVec a, in AdVec b) => new(a.X - b.X, a.Y - b.Y);
    public static AdVec operator -(in AdVec a) => new(-a.X, -a.Y);
    public static AdVec operator *(in AdVec a, in Ad s) => new(a.X * s, a.Y * s);
    public static AdVec operator *(in AdVec a, double s) => new(a.X * s, a.Y * s);
    public static AdVec operator /(in AdVec a, in Ad s) => new(a.X / s, a.Y / s);
    public static Ad Dot(in AdVec a, in AdVec b) => a.X * b.X + a.Y * b.Y;
    /// <summary>
    /// 2D cross product (z of the 3D cross): |a||b| sin θ, positive when b is counter-clockwise from a.
    /// </summary>
    public static Ad Cross(in AdVec a, in AdVec b) => a.X * b.Y - a.Y * b.X;
    /// <summary>Counter-clockwise perpendicular.</summary>
    public AdVec Perp() => new(-Y, X);
    public Ad Length() => Ad.Sqrt(Dot(this, this));
    public Ad LengthSq() => Dot(this, this);
    public AdVec Normalized() { var l = Length(); return l.V > 1e-300 ? this / l : this; }
}
