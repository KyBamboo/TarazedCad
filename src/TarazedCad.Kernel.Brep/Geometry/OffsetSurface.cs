using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// The surface that lies a fixed distance off another one: each point of the basis moved by D along the basis's
/// natural normal there, P(u, v) = S(u, v) + D·n(u, v), with the same (u, v).
/// </summary>
/// <remarks>
/// <para>
/// This is what the inside of a hollowed body is where its outside is free-form (a spline side, a lofted or turned
/// wall, an oval dome), and what such a face is after Offset Face. A plane, a round cylinder, cone, ball or ring
/// moved out is again one of its own kind and needs none of this; nothing else is, and there is no formula of
/// another kind for it either: the offset of an ellipse is not an ellipse, of a spline not a spline. So it is kept
/// as what it is, the basis and the distance, and is exact: the wall between a face and its offset is D thick
/// everywhere, to the last digit.
/// </para>
/// <para>
/// Its directions need how the basis bends (the basis's second derivatives, <see cref="Surface.Eval2"/>): the
/// normal turns as the point moves, and the offset point moves with both. Where the basis comes to a point (the pole
/// of an oval dome) all of its u lie at one place and so do the offset's; the normal there is the limit from beside
/// it.
/// </para>
/// <para>
/// The (u, v) of a point is that of the foot of the perpendicular from it onto the basis: a point of the offset
/// lies on the basis's normal through its own (u, v). That holds as long as the offset is not further in than the
/// basis bends (D less than the radius of curvature on the hollow side); beyond that the offset surface folds over
/// itself, and <see cref="Folds"/> says so before one is used.
/// </para>
/// <para>
/// It counts as a free-form surface (<see cref="FreeSurface"/>) for everything that asks: cut by following, meshed
/// by measuring, measured in panels. For the exchange formats and for a map that is not a move, turn, mirror or
/// equal scale (after which it is no longer the offset of anything simple) it is replaced by a spline surface that
/// follows it (<see cref="ToSpline"/>).
/// </para>
/// </remarks>
public sealed class OffsetSurface : FreeSurface
{
    public Surface Basis { get; }
    /// <summary>How far along the basis's natural normal (∂u × ∂v): negative for the other side.</summary>
    public double D { get; }
    private double _u0, _u1, _v0, _v1;
    private readonly bool _closed;

    /// <param name="u0">The range of (u, v) the surface is used over: the basis's own where it has one (a lofted or
    /// spline surface), else the face's, with something to spare. A basis that goes round in u gets one whole turn
    /// from <paramref name="u0"/>.</param>
    public OffsetSurface(Surface basis, double d, double u0, double u1, double v0, double v1)
    {
        // (The offset of an offset is an offset of the first basis: the normals are the same lines.)
        if (basis is OffsetSurface inner) { basis = inner.Basis; d += inner.D; }
        Basis = basis; D = d;
        if (basis is FreeSurface free)
        {
            // The basis's own range, and a tenth more each way where it neither goes round nor comes to a point:
            // a face on this surface often reaches a little past where the basis's face ended (the inside of a
            // hollowed body runs on to the plane the body is open at), and a free-form surface is good that far
            // beyond its last line.
            _u0 = free.UFirst; _u1 = free.ULast; _v0 = free.VFirst; _v1 = free.VLast; _closed = free.UClosed;
            double mu = _closed ? 0 : 0.1 * (_u1 - _u0), mv = 0.1 * (_v1 - _v0);
            bool low = PoleAt(false), high = PoleAt(true);
            _poleLow = low; _poleHigh = high;
            _u0 -= mu; _u1 += mu;
            if (!low) _v0 -= mv;
            if (!high) _v1 += mv;
        }
        else
        {
            _closed = basis.UPeriod > 0;
            _u0 = u0; _u1 = _closed ? u0 + basis.UPeriod : u1; _v0 = v0; _v1 = v1;
        }
    }

    /// <summary>
    /// Sets the stretch of v the surface is used over, for a basis that has no ends of its own that way (a curve
    /// pushed along a line) and a user that learns the stretch only after making the surface: a file's reader,
    /// before anything is asked of the surface.
    /// </summary>
    internal void Reach(double v0, double v1) { _v0 = v0; _v1 = v1; _poleLow = _poleHigh = null; }

    public override double UFirst => _u0;
    public override double ULast => _u1;
    public override double VFirst => _v0;
    public override double VLast => _v1;
    public override bool UClosed => _closed;
    public override double VPeriod => Basis.VPeriod;

    public override void Eval(double u, double v, bool second, out Vec3d p, out Vec3d su, out Vec3d sv, out Vec3d suu, out Vec3d suv, out Vec3d svv)
    {
        First(u, v, out p, out su, out sv);
        suu = suv = svv = Vec3d.Zero;
        if (!second) return;
        // How the offset itself bends would take the basis's third derivatives, which no surface gives: the first
        // derivatives are differenced. (Only a search for the nearest point asks, to know how far to step, and this
        // surface has its own: see Inverse.)
        double hu = 1e-5 * Math.Max(_u1 - _u0, 1e-9), hv = 1e-5 * Math.Max(_v1 - _v0, 1e-9);
        First(u + hu, v, out _, out var a1, out var b1); First(u - hu, v, out _, out var a0, out var b0);
        First(u, v + hv, out _, out var c1, out var d1); First(u, v - hv, out _, out var c0, out var d0);
        suu = (a1 - a0) / (2 * hu); svv = (d1 - d0) / (2 * hv);
        suv = ((b1 - b0) / (2 * hu) + (c1 - c0) / (2 * hv)) * 0.5;
    }

    /// <summary>
    /// The unit natural normal: the basis's own at the same (u, v), which both surfaces share (the offset point
    /// lies on it), turned round where this surface has changed sides against its basis (the offset further in
    /// than the basis bends, which <see cref="Folds"/> guards against) and beyond a pole. Exact at a pole, where
    /// this surface's own two directions give none.
    /// </summary>
    public override Vec3d Normal(double u, double v, double vToward = double.NaN)
    {
        First(u, v, out _, out var pu, out var pv);
        var own = Vec3d.Cross(pu, pv);
        var basis = Basis.Normal(u, v, double.IsNaN(vToward) ? 0.5 * (_v0 + _v1) : vToward);
        // (Where this surface's own directions say which way, they are asked; at a pole they say nothing, and the
        // basis's normal is kept as it comes from inside the range.)
        if (own.Length > 1e-7 * pu.Length * pv.Length && pu.Length > 1e-7 * pv.Length) return Vec3d.Dot(own, basis) < 0 ? -basis : basis;
        double inside = Math.Clamp(v, _v0, _v1);
        inside += (0.5 * (_v0 + _v1) >= inside ? 1 : -1) * 1e-3 * (_v1 - _v0);
        First(u, inside, out _, out pu, out pv);
        return Vec3d.Dot(Vec3d.Cross(pu, pv), basis) < 0 ? -basis : basis;
    }

    private bool? _poleLow, _poleHigh;
    /// <summary>Whether the basis comes to a point at the low or the high end of this surface's range of v (all its u at one place there).</summary>
    private bool PoleAt(bool high)
    {
        ref bool? known = ref (high ? ref _poleHigh : ref _poleLow);
        if (known is { } have) return have;
        Basis.Eval(_u0 + 0.37 * (_u1 - _u0), high ? _v1 : _v0, out _, out var su, out var sv);
        known = su.Length <= 1e-9 * sv.Length;
        return known.Value;
    }

    /// <summary>The point and its two directions.</summary>
    private void First(double u, double v, out Vec3d p, out Vec3d pu, out Vec3d pv)
    {
        Basis.Eval2(u, v, out var s, out var su, out var sv, out var suu, out var suv, out var svv);
        var normal = Vec3d.Cross(su, sv);
        double length = normal.Length, scale = su.Length * sv.Length;
        // (Not at a pole itself, or as good as: what is left of the direction round it there is rounding, a part
        // in a thousand million million of the other, and points anywhere. See below.)
        if (length > 1e-200 && scale > 0 && (Basis is not FreeSurface || su.Length > 1e-9 * sv.Length))
        {
            // Beyond a point of the basis (the pole of a ball or of a turned oval, where all its u come together)
            // the basis's formula carries on with its natural normal turned round: the same surface, the other
            // side of it. This surface carries on smoothly instead, the normal kept as it comes from inside the
            // range. Next to the pole that is told from a place just inside (rounding puts a point "at" the pole a
            // hair to either side of it); further out, from the pole being there.
            double sign = 1;
            if ((v > _v1 && PoleAt(true)) || (v < _v0 && PoleAt(false)) || length <= 1e-6 * scale)
            {
                double inside = Math.Clamp(v, _v0, _v1);
                inside += (0.5 * (_v0 + _v1) >= inside ? 1 : -1) * 1e-3 * (_v1 - _v0);
                Basis.Eval(u, inside, out _, out var ru, out var rv);
                if (Vec3d.Dot(normal, Vec3d.Cross(ru, rv)) < 0) sign = -1;
            }
            // n = N / |N| with N = Su × Sv. As (u, v) moves, N changes by Nu and Nv, and n by the part of that
            // which is square to n, over |N|. (Right up to a pole: there N is a product with a factor that goes to
            // nothing, and its direction is as good as anywhere.)
            var n = normal * (sign / length);
            Vec3d nu = (Vec3d.Cross(suu, sv) + Vec3d.Cross(su, suv)) * sign, nv = (Vec3d.Cross(suv, sv) + Vec3d.Cross(su, svv)) * sign;
            nu = (nu - n * Vec3d.Dot(n, nu)) / length; nv = (nv - n * Vec3d.Dot(n, nv)) / length;
            p = s + n * D; pu = su + nu * D; pv = sv + nv * D;
            return;
        }
        // Where the basis's two directions give no normal at all: the limit from inside the range, and the
        // directions told from the points beside (towards the inside in v).
        double mid = 0.5 * (_v0 + _v1), hv = (mid >= v ? 1 : -1) * 1e-4 * Math.Max(Math.Abs(_v1 - _v0), 1e-9), hu = 1e-4 * Math.Max(_u1 - _u0, 1e-9);
        Vec3d Point(double a, double b)
        {
            Basis.Eval2(a, b, out var q, out var qu, out var qv, out _, out var quv, out _);
            var n = Basis.Normal(a, b, mid);
            // At a pole the direction round it is nothing, but how fast it grows on leaving the pole is something:
            // a hair inside, ∂u is that rate (∂²/∂u∂v) times the hair, and the normal is square to it and to ∂v.
            // That is the normal at the pole itself, exactly; the one asked for above is the normal a little way
            // inside, which is only near it. (It still says which of the two ways.)
            var exact = Vec3d.Cross(quv, qv);
            if (qu.Length <= 1e-9 * qv.Length && exact.Length > 1e-9 * quv.Length * qv.Length)
                n = exact.Normalized() * (Vec3d.Dot(exact, n) < 0 ? -1 : 1);
            return q + n * D;
        }
        p = Point(u, v);
        pu = (Point(u + hu, v) - Point(u - hu, v)) / (2 * hu);
        pv = (Point(u, v + hv) * 4 - Point(u, v + 2 * hv) - p * 3) / (2 * hv);
    }

    /// <summary>
    /// The (u, v) of a point: where the perpendicular from it meets the basis, on the side the offset is on. Looked
    /// for from the caller's idea of the place first (Newton's method on the distance to the basis, with the
    /// basis's own bend); where that does not come to a point of this surface next to the point asked about, from
    /// the basis's own answer as well, and the nearer of the two counts.
    /// </summary>
    /// <remarks>
    /// The basis's answer alone will not do. A squashed cylinder, ball, cone or ring answers by its formula, which
    /// is not the nearest point for a point off it. And a surface turned from a whole ellipse has every point
    /// twice, at (u, v) and at (u + half a turn, half a turn − v), with the natural normal pointing the opposite
    /// way: either is right for the basis, and only one of them has this surface's point on the right side.
    /// </remarks>
    public override Vec2d Inverse(Vec3d p, Vec2d near)
    {
        double best = double.MaxValue;
        Vec2d found = near;
        void From(Vec2d start)
        {
            if (double.IsNaN(start.X) || double.IsNaN(start.Y)) return;
            var uv = Foot(p, start);
            // An answer beyond a pole is the same place as one inside the range, half a turn round and as far
            // short of the pole as this is past it, and no use to a caller who knows the face by its range: it is
            // looked for again from there, and counts as it is only if there is nothing else.
            double hair = 1e-9 * (_v1 - _v0);
            bool Beyond(Vec2d x) => (x.Y > _v1 + hair && PoleAt(true)) || (x.Y < _v0 - hair && PoleAt(false));
            if (Beyond(uv) && _closed) uv = Foot(p, new Vec2d(uv.X + 0.5 * (_u1 - _u0), 2 * (uv.Y > _v1 ? _v1 : _v0) - uv.Y));
            // (A hair past a pole is the pole: rounding put it there, and the surface's own two directions change
            // sides beyond it.)
            if (uv.Y > _v1 && uv.Y <= _v1 + hair && PoleAt(true)) uv = new Vec2d(uv.X, _v1);
            if (uv.Y < _v0 && uv.Y >= _v0 - hair && PoleAt(false)) uv = new Vec2d(uv.X, _v0);
            double off = Vec3d.Distance(At(uv.X, uv.Y), p);
            if (Beyond(uv)) off += 1e3 * (Math.Abs(D) + Size);
            if (off < best) { best = off; found = uv; }
        }
        // How far the surface's point at (u, v) lies from the point asked about along the surface (not off it):
        // nothing, at the place asked for, whether the point is on the surface or beside it.
        double Aside(Vec2d uv)
        {
            First(uv.X, uv.Y, out var at, out var pu, out var pv);
            var r = at - p;
            double lu = pu.Length, lv = pv.Length;
            return Math.Max(lu > 0 ? Math.Abs(Vec3d.Dot(r, pu)) / lu : 0, lv > 0 ? Math.Abs(Vec3d.Dot(r, pv)) / lv : 0);
        }
        double scale = Math.Abs(D) + Size;
        From(near);
        // A search that stopped short of the place (on an offset that has passed its basis's centres of curvature
        // the steps towards the foot get shorter and shorter, and forty of them may leave a millionth of a
        // millimetre to go) is finished on this surface itself, whose own directions close in at once.
        if (best <= 1e-7 * scale && best > 1e-12 * scale && Aside(found) > 1e-11 * scale)
        {
            var uv = Polish(p, found);
            double off = Vec3d.Distance(At(uv.X, uv.Y), p);
            if (off < best) { best = off; found = uv; }
        }
        // A point beside the surface (an edge kept where a file has it, a few thousandths of a millimetre off
        // its face) has its place too: where it lies on the normal. Found, and near by the measure of the offset
        // itself, that is the answer; nothing is gained by looking again from elsewhere, which costs a net of
        // the whole surface at every point of the edge.
        if (best > 1e-7 * scale && best <= 0.02 * Math.Abs(D) && Aside(found) <= 1e-11 * scale) best = 0;
        if (best > 1e-7 * (Math.Abs(D) + Size)) From(Basis.Inverse(p, near));
        // Still not at the point: the foot of the perpendicular is the nearest point of the basis only while the
        // offset is nearer than the basis's centres of curvature. On an offset that has passed through them (see
        // Creases) the point's own place on the basis is the furthest point from it, not the nearest, and is not
        // found that way. Then this surface is searched as any free-form surface is: from a coarse net of its own
        // points, with its own directions.
        if (best > 1e-7 * (Math.Abs(D) + Size))
        {
            void Own(Vec2d start)
            {
                var uv = Polish(p, start);
                double off = Vec3d.Distance(At(uv.X, uv.Y), p);
                if (off < best) { best = off; found = uv; }
            }
            if (!double.IsNaN(near.X) && !double.IsNaN(near.Y)) Own(near);
            if (best > 1e-7 * (Math.Abs(D) + Size)) Own(base.Inverse(p, near));
        }
        if (_closed && !double.IsNaN(near.X))
        {
            double period = _u1 - _u0;
            found = new Vec2d(found.X + Math.Round((near.X - found.X) / period) * period, found.Y);
        }
        return found;
    }

    /// <summary>
    /// The nearest point of this surface itself to a point, from a starting (u, v) near it: stepped towards the foot
    /// on the tangent plane with this surface's own exact directions, which closes in on a point of the surface as
    /// fast as Newton's method does (and on a point a little off it nearly so). Kept inside the range.
    /// </summary>
    private Vec2d Polish(Vec3d p, Vec2d start)
    {
        double u = _closed ? start.X : Math.Clamp(start.X, _u0, _u1), v = Math.Clamp(start.Y, _v0, _v1);
        double most = 0.25 * Math.Max(_u1 - _u0, 1e-9), mostV = 0.25 * Math.Max(_v1 - _v0, 1e-9);
        First(u, v, out var at, out var pu, out var pv);
        double reach = (at - p).LengthSquared;
        for (int it = 0; it < 30; it++)
        {
            var r = at - p;
            double aa = Vec3d.Dot(pu, pu), ab = Vec3d.Dot(pu, pv), bb = Vec3d.Dot(pv, pv), gu = Vec3d.Dot(r, pu), gv = Vec3d.Dot(r, pv);
            double det = aa * bb - ab * ab, du, dv;
            if (det > 1e-14 * aa * bb) { du = -(gu * bb - gv * ab) / det; dv = -(gv * aa - gu * ab) / det; }
            else { du = aa > 0 ? -gu / aa : 0; dv = bb > 0 ? -gv / bb : 0; }
            if (!double.IsFinite(du) || !double.IsFinite(dv)) break;
            du = Math.Clamp(du, -most, most); dv = Math.Clamp(dv, -mostV, mostV);
            // Halved while it does not bring the point nearer (a step this small is taken as it is: the distance no
            // longer tells one such step from the next).
            bool closing = Math.Abs(du) <= 1e-6 * (_u1 - _u0) && Math.Abs(dv) <= 1e-6 * (_v1 - _v0), moved = false;
            for (int half = 0; half < 10; half++)
            {
                double un = _closed ? u + du : Math.Clamp(u + du, _u0, _u1), vn = Math.Clamp(v + dv, _v0, _v1);
                First(un, vn, out var q, out var qu, out var qv);
                double now = (q - p).LengthSquared;
                if (now <= reach || closing)
                {
                    moved = un != u || vn != v;
                    du = un - u; dv = vn - v;
                    u = un; v = vn; at = q; pu = qu; pv = qv; reach = now;
                    break;
                }
                du *= 0.5; dv *= 0.5;
            }
            if (!moved || (Math.Abs(du) <= 1e-15 * (1 + Math.Abs(u)) && Math.Abs(dv) <= 1e-15 * (1 + Math.Abs(v)))) break;
        }
        return new Vec2d(u, v);
    }

    /// <summary>The foot of the perpendicular from a point onto the basis, by Newton's method from a starting (u, v).</summary>
    private Vec2d Foot(Vec3d p, Vec2d start)
    {
        // (A basis with a formula is good as far as it is asked; one that ends, a spline or a lofted surface, only
        // over its own range and a little beyond.)
        bool ends = Basis is FreeSurface;
        double u = _closed || !ends ? start.X : Math.Clamp(start.X, _u0, _u1), v = start.Y;
        if (ends && v < _v0 && !PoleAt(false)) v = _v0;
        if (ends && v > _v1 && !PoleAt(true)) v = _v1;
        // (No further at once than a quarter of the range: a first step from a poor start is a guess.)
        double most = 0.25 * Math.Max(_u1 - _u0, 1e-9), mostV = 0.25 * Math.Max(_v1 - _v0, 1e-9);
        for (int it = 0; it < 40; it++)
        {
            Basis.Eval2(u, v, out var s, out var su, out var sv, out var suu, out var suv, out var svv);
            var r = s - p;
            double gu = Vec3d.Dot(r, su), gv = Vec3d.Dot(r, sv);
            double aa = Vec3d.Dot(su, su), ab = Vec3d.Dot(su, sv), bb = Vec3d.Dot(sv, sv);
            // Nothing to gain: the point lies on the normal there, as nearly as can be told.
            double reach = r.Length;
            if (Math.Abs(gu) <= 1e-14 * reach * Math.Sqrt(aa) + 1e-300 && Math.Abs(gv) <= 1e-14 * reach * Math.Sqrt(bb) + 1e-300) break;
            double huu = aa + Vec3d.Dot(r, suu), huv = ab + Vec3d.Dot(r, suv), hvv = bb + Vec3d.Dot(r, svv);
            if (!(huu > 0 && hvv > 0 && huu * hvv - huv * huv > 1e-12 * huu * hvv)) { huu = aa; huv = ab; hvv = bb; }
            double det = huu * hvv - huv * huv, du, dv;
            // (At a point of the basis going round moves nothing: only v is stepped.)
            if (!(aa > 1e-18 * bb)) { du = 0; dv = hvv > 0 ? -gv / hvv : 0; }
            else if (det > 1e-14 * huu * hvv) { du = -(gu * hvv - gv * huv) / det; dv = -(gv * huu - gu * huv) / det; }
            else { du = huu > 0 ? -gu / huu : 0; dv = hvv > 0 ? -gv / hvv : 0; }
            if (!double.IsFinite(du) || !double.IsFinite(dv)) break;
            du = Math.Clamp(du, -most, most); dv = Math.Clamp(dv, -mostV, mostV);
            // Kept inside the range the surface is good for (right round, in a closed direction; and on past a
            // pole, which Inverse sorts out). Beyond it a spline basis is its last piece's formula carried on, which
            // soon has nothing to do with the surface, and a search that strays there does not come back.
            double un = _closed || !ends ? u + du : Math.Clamp(u + du, _u0, _u1), vn = v + dv;
            if (ends && vn < _v0 && !PoleAt(false)) vn = _v0;
            if (ends && vn > _v1 && !PoleAt(true)) vn = _v1;
            du = un - u; dv = vn - v;
            u += du; v += dv;
            if (Math.Abs(du) <= 1e-15 * (1 + Math.Abs(u)) && Math.Abs(dv) <= 1e-15 * (1 + Math.Abs(v))) break;
        }
        return new Vec2d(u, v);
    }

    /// <summary>
    /// Whether the surface folds over itself, or comes within a tenth of doing so, anywhere on the patch: the
    /// distance is as large as the basis's radius of curvature on that side. (There the offset's own two directions
    /// fall into one line; past it they have changed sides.)
    /// </summary>
    public bool Folds(double u0, double u1, double v0, double v1)
    {
        bool folds = false;
        Bends(u0, u1, v0, v1, (low, _) => folds |= low < 0.1);
        return folds;
    }

    /// <summary>
    /// Whether the surface has a crease on the patch: a line along which it folds back over itself, the distance
    /// being exactly the basis's radius of curvature there (or within a tenth of it).
    /// </summary>
    /// <remarks>
    /// Less strict than <see cref="Folds"/>. An offset that is further in than the basis bends everywhere on the
    /// patch, the same way throughout, has no crease: it has come out the other side of the centres of curvature
    /// and is a smooth surface again, facing the other way (a round of radius 1 moved 1.5 towards its middle is a
    /// round of radius 0.5 turned inside out). Files from other programs have such faces, at the small rounds of
    /// a hollowed body; this kernel does not make them itself.
    /// </remarks>
    public bool Creases(double u0, double u1, double v0, double v1)
    {
        bool crease = false;
        int lowSide = 0, highSide = 0;
        Bends(u0, u1, v0, v1, (low, high) =>
        {
            if (Math.Abs(low) < 0.1 || Math.Abs(high) < 0.1) crease = true;
            int a = Math.Sign(low), b = Math.Sign(high);
            if (lowSide == 0) { lowSide = a; highSide = b; }
            else if (a != lowSide || b != highSide) crease = true;
        });
        return crease;
    }

    /// <summary>
    /// At each point of a 25 by 25 net over the patch, 1 − D·k for the basis's two principal curvatures k (the
    /// smaller of the two values first): how much of the basis's spacing is left in the offset, each way. Nought is
    /// a crease; below nought the offset has passed through the centre of curvature.
    /// </summary>
    private void Bends(double u0, double u1, double v0, double v1, Action<double, double> at)
    {
        const int n = 24;
        for (int i = 0; i <= n; i++)
            for (int j = 0; j <= n; j++)
            {
                double u = u0 + (u1 - u0) * i / n, v = v0 + (v1 - v0) * j / n;
                Basis.Eval2(u, v, out _, out var su, out var sv, out var suu, out var suv, out var svv);
                var normal = Vec3d.Cross(su, sv);
                double length = normal.Length;
                if (!(length > 1e-9 * su.Length * sv.Length)) continue;
                // (Nor at a pole, where what is left of one direction is rounding and says nothing of the bend.)
                if (Math.Min(su.Length, sv.Length) <= 1e-9 * Math.Max(su.Length, sv.Length)) continue;
                var nn = normal / length;
                // The offset's directions against the basis's, both measured in the basis's own (u, v): the
                // determinant of (I − D·shape), which is (1 − D·k1)(1 − D·k2) for the two principal curvatures.
                double e = Vec3d.Dot(su, su), f = Vec3d.Dot(su, sv), g = Vec3d.Dot(sv, sv);
                double l = Vec3d.Dot(suu, nn), m = Vec3d.Dot(suv, nn), q = Vec3d.Dot(svv, nn), area = e * g - f * f;
                // (n moves by −shape; the offset's first form is that of S + D·n.)
                double mean = (e * q - 2 * f * m + g * l) / (2 * area), gauss = (l * q - m * m) / area;
                double root = Math.Sqrt(Math.Max(0, mean * mean - gauss)), k1 = mean + root, k2 = mean - root;
                // With n = N/|N| and curvature measured as S'' · n, the offset point S + D·n keeps its side while
                // 1 − D·k stays positive for both.
                double a = 1 - D * k1, b = 1 - D * k2;
                at(Math.Min(a, b), Math.Max(a, b));
            }
    }

    public override Surface Transformed(Mat4d m)
    {
        // A move, turn, mirror or equal scale: the offset of the basis so mapped, the distance scaled with it. (A
        // mirror turns the natural normal round against the mapped one.)
        if (StepBrepWriter.IsSimilarity(m))
        {
            double scale = m.TransformVector(Vec3d.UnitX).Length;
            return new OffsetSurface(Basis.Transformed(m), D * scale * (m.Determinant3x3 < 0 ? -1 : 1), _u0, _u1, _v0, _v1);
        }
        // Any other map: no longer the offset of the mapped basis. The spline surface that follows this one, mapped.
        return ToSpline(1e-9 * Math.Max(Size, 1e-3)).Transformed(m);
    }

    public override void Describe(MeshFace f, bool sense) { f.Kind = SurfaceKind.BSpline; }

    protected override (double[] U, double[] V) NetSteps()
    {
        const int n = 12;
        return (Enumerable.Range(0, n + 1).Select(i => _u0 + (_u1 - _u0) * i / n).ToArray(), Enumerable.Range(0, n + 1).Select(j => _v0 + (_v1 - _v0) * j / n).ToArray());
    }

    /// <summary>
    /// No stretch of this surface is a polynomial, whatever the basis is: a panel to every 22° where u is an angle,
    /// and four to every piece of the basis otherwise (to an eighth of the range where it has no pieces).
    /// </summary>
    public override double UPanel
    {
        get
        {
            if (Basis.UPeriod > 0 && Basis is not FreeSurface) return Math.PI / 8;
            double panel = (_u1 - _u0) / 8, last = _u0;
            foreach (double knot in Basis.UBreaks(_u0, _u1).Append(_u1)) { if (knot > last) panel = Math.Min(panel, (knot - last) / 4); last = knot; }
            return Math.Min(panel, double.IsInfinity(Basis.UPanel) ? panel : Basis.UPanel / 2);
        }
    }
    public override IEnumerable<double> UBreaks(double a, double b) => Basis.UBreaks(a, b);
    /// <summary>(A turned surface has its curve's knots along v: there this surface's own bend jumps, though the basis's does not.)</summary>
    public override IEnumerable<double> VBreaks(double a, double b) => Basis is RevolutionSurface turned ? turned.Gen.Breaks(a, b) : Basis.VBreaks(a, b);

    /// <summary>
    /// A spline surface with the same (u, v) that stays within the tolerance of this one over a face: through
    /// splines fitted to its lines along u at a number of v, smoothly from each to the next; more lines until the
    /// surface between them is near enough. Over the stretch of (u, v) the face's outline lies in and a little
    /// more (a whole turn of u, where the surface goes round).
    /// </summary>
    public BSplineSurface ToSpline(double tolerance, Face face)
    {
        var chords = face.Loops.SelectMany(PlaneSplit.Chords).ToList();
        double u0 = chords.Min(x => x.A.X), u1 = chords.Max(x => x.A.X), v0 = chords.Min(x => x.A.Y), v1 = chords.Max(x => x.A.Y);
        double mu = _closed ? 0 : 0.01 * (u1 - u0), mv = 0.01 * (v1 - v0);
        if (_closed) { u0 = _u0; u1 = _u1; }
        // (Not past a pole: beyond it the surface is the same places again.)
        return ToSpline(tolerance, u0 - mu, u1 + mu, v0 <= _v0 && PoleAt(false) ? v0 : v0 - mv, v1 >= _v1 && PoleAt(true) ? v1 : v1 + mv);
    }

    /// <summary>The same over the surface's own range.</summary>
    public BSplineSurface ToSpline(double tolerance) => ToSpline(tolerance, _u0, _u1, _v0, _v1);

    private BSplineSurface ToSpline(double tolerance, double u0, double u1, double v0, double v1)
    {
        double span = u1 - u0, rise = v1 - v0;
        var breaks = UBreaks(u0, u1).Select(k => (k - u0) / span).ToList();
        BSpline3 Row(double v) => Followed.Spline(
            t => At(u0 + t * span, v),
            t => { First(u0 + t * span, v, out _, out var pu, out _); return pu * span; },
            null, 0, 1, breaks, 0.25 * tolerance,
            () => new KernelException("The Tarazed kernel could not follow an offset face closely enough to write it as a spline surface."));
        var cuts = new List<double> { v0 };
        foreach (double k in VBreaks(v0, v1)) cuts.Add(k);
        cuts.Add(v1);
        for (int count = 5; count <= 1025; count = 2 * count - 1)
        {
            // Stations: evenly within each stretch between the basis's own breaks in v.
            // (At such a break this surface's bend along v changes at a stroke: the lines either side of it are
            // joined without being smoothed across it, which is what the loft's kinks are for.)
            var stations = new List<double>();
            var kinks = new List<int>();
            for (int c = 0; c + 1 < cuts.Count; c++)
            {
                int n = Math.Max(2, (int)Math.Ceiling((count - 1) * (cuts[c + 1] - cuts[c]) / rise));
                for (int i = c == 0 ? 0 : 1; i <= n; i++) stations.Add(i == n ? cuts[c + 1] : cuts[c] + (cuts[c + 1] - cuts[c]) * i / n);
                if (c + 2 < cuts.Count) kinks.Add(stations.Count - 1);
            }
            var rows = stations.Select(v => (Curve3)Row(v)).ToList();
            // (A loft surface runs over 0 … 1 both ways; this surface over its own range.)
            var loft = new LoftSurface(rows, rows.Select(_ => 0.0).ToArray(), rows.Select(_ => 1.0).ToArray(), stations.Select(v => (v - v0) / rise).ToArray(), 3, local: kinks.Count > 0, kinks);
            double worst = 0;
            for (int j = 0; j + 1 < stations.Count; j++)
                for (int i = 0; i <= 16; i++)
                {
                    double t = i / 16.0, v = 0.5 * (stations[j] + stations[j + 1]);
                    worst = Math.Max(worst, Vec3d.Distance(loft.At(t, (v - v0) / rise), At(u0 + t * span, v)));
                }
            if (worst > 0.5 * tolerance && count < 1025) continue;
            var spline = loft.ToSpline(0.25 * tolerance, false, out _);
            return new BSplineSurface(spline.UDegree, spline.VDegree, spline.UKnots.Select(k => u0 + k * span).ToArray(), spline.VKnots.Select(k => v0 + k * rise).ToArray(), spline.Poles, spline.Weights);
        }
        throw new InvalidOperationException();
    }
}
