using TarazedCad.Core.Features;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Scripting;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Dome and Oval Dome: half-ellipsoids x²/a² + y²/b² + z²/c² ≤ 1, z ≥ 0, solid or hollow with a constant wall along the
/// normal and an open base, on both kernels.
/// </summary>
/// <remarks>
/// Volume tolerances. Exact kernel: the faces are exact, so only the kernel's volume integration errs: to rounding on
/// spheres and surfaces of revolution, about 1e-4 on the B-spline faces of an oval base (measured: 6e-5 for the scaled
/// sphere; the shim integrates with a fixed Gauss rule). Mesh kernel: the facets' corners lie on the surfaces and every
/// facet stays within twice the 0.02 mm chord tolerance of them (a grid cell's middle strays up to twice a chord's
/// sagitta), so each surface's polyhedron loses at most area × 0.04 mm of volume: the relative tolerance is
/// 0.04 mm × (total area) / volume.
/// </remarks>
public static class DomeTests
{
    private const double MeshDeviation = 2 * DomeGeometry.MeshChord;

    private static Dictionary<string, object?> Args(params (string Key, object? Value)[] kv) => kv.ToDictionary(x => x.Key, x => x.Value);

    /// <summary>The last feature's body; the feature must be healthy (a warning only where <paramref name="warning"/> says).</summary>
    private static EvalBodyInfo Last(CadSession s, bool warning = false)
    {
        var f = s.Doc.Features.Last();
        Assert.Equal(warning ? FeatureHealth.Warning : FeatureHealth.Ok, f.Health, $"{f.Name}: {f.HealthMessage}");
        var b = s.State.Bodies.Last(x => x.Shape != null);
        return new EvalBodyInfo(b.Shape!, s.Kernel.MassProperties(b.Shape!).Volume, s.Kernel.Bounds(b.Shape!), s.Kernel.Tessellate(b.Shape!, TessellationOptions.Fine));
    }

    private sealed record EvalBodyInfo(Shape Shape, double Volume, Box3d Bounds, ShapeMesh Mesh);

    private static bool Exact(CadSession s) => (s.Kernel.Capabilities & KernelCaps.ExactBrep) != 0;

    private static void Box(Box3d b, Vec3d min, Vec3d max, double tol, string what)
    {
        Assert.True(b.Min.ApproxEquals(min, tol) && b.Max.ApproxEquals(max, tol), $"{what}: bounds {b.Min} .. {b.Max}, expected {min} .. {max}");
    }

    /// <summary>Area of the half-ellipsoid's curved surface and its integral of mean curvature (midpoint rule).</summary>
    private static (double Area, double MeanCurvature) Integrals(double a, double b, double c)
    {
        const int nt = 400, np = 800;
        double S = 0, M = 0;
        for (int i = 0; i < nt; i++)
        {
            double th = (i + 0.5) / nt * Math.PI / 2, ct = Math.Cos(th), st = Math.Sin(th);
            for (int j = 0; j < np; j++)
            {
                double ph = (j + 0.5) / np * MathX.TwoPi, cp = Math.Cos(ph), sp = Math.Sin(ph);
                double x = a * ct * cp, y = b * ct * sp, z = c * st;
                double dA = ct * Math.Sqrt(b * b * c * c * ct * ct * cp * cp + a * a * c * c * ct * ct * sp * sp + a * a * b * b * st * st);
                double q = x * x / Math.Pow(a, 4) + y * y / Math.Pow(b, 4) + z * z / Math.Pow(c, 4);
                // Mean curvature of an ellipsoid: |x² + y² + z² − a² − b² − c²| / (2 a²b²c² q^1.5).
                double H = Math.Abs(x * x + y * y + z * z - a * a - b * b - c * c) / (2 * a * a * b * b * c * c * Math.Pow(q, 1.5));
                S += dA; M += H * dA;
            }
        }
        double w = Math.PI / 2 / nt * (MathX.TwoPi / np);
        return (S * w, M * w);
    }

    /// <summary>
    /// Volume of a wall of constant thickness t inside the half-ellipsoid: ∫∫∫ (1 − k1 s)(1 − k2 s) ds dA over the surface
    /// = S t − M t² + (∫K dA) t³ / 3, and ∫K dA = 2π over a half (Gauss–Bonnet).
    /// </summary>
    private static double WallVolume(double a, double b, double c, double t)
    {
        var (S, M) = Integrals(a, b, c);
        return S * t - M * t * t + MathX.TwoPi / 3 * t * t * t;
    }

    /// <summary>Distance from a point inside the ellipsoid to its surface (closest point x_i = e_i² q_i / (e_i² + s)).</summary>
    private static double DistanceToEllipsoid(Vec3d p, double a, double b, double c)
    {
        double[] e = { a, b, c };
        // A tiny nudge off the symmetry planes keeps the root inside (−e_min², 0) for points on them.
        double[] q = { Nudge(p.X), Nudge(p.Y), Nudge(p.Z) };
        static double Nudge(double v) => Math.Abs(v) < 1e-9 ? 1e-9 : v;
        double emin = Math.Min(a, Math.Min(b, c));
        double F(double s) { double f = -1; for (int i = 0; i < 3; i++) { var v = e[i] * q[i] / (e[i] * e[i] + s); f += v * v; } return f; }
        double lo = -emin * emin, hi = 0;
        if (F(0) > 0) { lo = 0; hi = 1; while (F(hi) > 0) hi *= 2; }
        for (int i = 0; i < 200; i++) { double m = (lo + hi) / 2; if (F(m) > 0) lo = m; else hi = m; }
        double sr = (lo + hi) / 2, d2 = 0;
        for (int i = 0; i < 3; i++) { var x = e[i] * e[i] * q[i] / (e[i] * e[i] + sr); d2 += (x - q[i]) * (x - q[i]); }
        return Math.Sqrt(d2);
    }

    /// <summary>
    /// Every vertex of the tessellation (body at the origin, axis +Z): on the outer surface (distance 0), on the base
    /// (z = 0, at most t in), or on the inner surface exactly t from the outer one. Returns how many were inner.
    /// </summary>
    private static int CheckWall(ShapeMesh m, double a, double b, double c, double t, double tol, string what)
    {
        int inner = 0;
        for (int f = 0; f < m.Faces.Count; f++)
        {
            var verts = new HashSet<int>();
            for (int i = 0; i < m.TriangleCount; i++) if (m.TriangleFace[i] == f) { verts.Add(m.Indices[3 * i]); verts.Add(m.Indices[3 * i + 1]); verts.Add(m.Indices[3 * i + 2]); }
            if (verts.Count == 0) continue;
            var d = verts.Select(v => (P: m.Positions[v], D: DistanceToEllipsoid(m.Positions[v], a, b, c))).ToList();
            if (d.All(x => Math.Abs(x.P.Z) < 1e-6))
            {
                Assert.True(d.All(x => x.D <= t + tol), $"{what}: base face {f} reaches {d.Max(x => x.D):F5} mm in (wall {t})");
                continue;
            }
            if (d.Max(x => x.D) < tol) continue; // outer
            var bad = d.Where(x => Math.Abs(x.D - t) > tol).ToList();
            Assert.True(bad.Count == 0, $"{what}: face {f} has {bad.Count} of {d.Count} vertices off the wall: {string.Join(", ", bad.Take(3).Select(x => $"{x.P} at {x.D:F5}"))}");
            inner += d.Count;
        }
        return inner;
    }

    /// <summary>Faces of the tessellation lying in the base plane (z = 0, facing down), with their areas.</summary>
    private static List<double> BaseFaces(ShapeMesh m) => Enumerable.Range(0, m.Faces.Count)
        .Where(f => m.TriangleFace.Contains(f) && Vec3d.Dot(m.FaceNormal(f), Vec3d.UnitZ) < -0.999 && Math.Abs(m.FaceCentroid(f).Z) < 1e-6)
        .Select(m.FaceArea).ToList();

    /// <summary>A ray up the axis from below first meets the body at <paramref name="z"/> (the base is open when hollow).</summary>
    private static void FirstHitUpTheAxis(ShapeMesh m, double z, double tol, string what)
    {
        var ray = new Ray3d(new Vec3d(0.013, 0.007, -10), Vec3d.UnitZ);
        Assert.True(m.Raycast(ray, out var dist, out _), $"{what}: the ray up the axis misses the body");
        Assert.Near(z, -10 + dist, tol, $"{what}: first hit up the axis");
    }

    [Test]
    public static void DomeIsAHemisphereOnItsBase() => Kernels.ForEach((s, _) =>
    {
        Kernels.Ok(s.Call("feature.dome", Args(("diameter", "40 mm"))), s);
        var d = Last(s);
        double r = 20, v = 2.0 / 3 * Math.PI * r * r * r;
        Assert.RelNear(v, d.Volume, Exact(s) ? 1e-7 : MeshDeviation * 3 * Math.PI * r * r / v, "solid dome volume");
        Box(d.Bounds, new Vec3d(-r, -r, 0), new Vec3d(r, r, r), 1e-4, "solid dome");
        var bases = BaseFaces(d.Mesh);
        Assert.Equal(1, bases.Count, "one base face");
        Assert.RelNear(Math.PI * r * r, bases[0], 2e-3, "the base is a full disc");
        FirstHitUpTheAxis(d.Mesh, 0, 1e-6, "solid dome");
    });

    [Test]
    public static void HollowDomeHasAConstantWallAndAnOpenBase() => Kernels.ForEach((s, _) =>
    {
        Kernels.Ok(s.Call("feature.dome", Args(("diameter", "40 mm"), ("hollow", true), ("wall_thickness", "2 mm"))), s);
        var d = Last(s);
        double r = 20, t = 2, ri = r - t, v = 2.0 / 3 * Math.PI * (r * r * r - ri * ri * ri);
        double area = 2 * Math.PI * (r * r + ri * ri) + Math.PI * (r * r - ri * ri);
        Assert.RelNear(v, d.Volume, Exact(s) ? 1e-7 : MeshDeviation * area / v, "hollow dome volume");
        Box(d.Bounds, new Vec3d(-r, -r, 0), new Vec3d(r, r, r), 1e-4, "hollow dome");
        // Open base: one planar face on the base, a ring, and nothing across the inside.
        var bases = BaseFaces(d.Mesh);
        Assert.Equal(1, bases.Count, "one base face");
        Assert.RelNear(Math.PI * (r * r - ri * ri), bases[0], 2e-3, "the base is a ring");
        FirstHitUpTheAxis(d.Mesh, ri, Exact(s) ? 0.01 : 0.05, "hollow dome");
        Assert.True(CheckWall(d.Mesh, r, r, r, t, Exact(s) ? 1e-5 : 1e-6, "hollow dome") > 100);
    });

    [Test]
    public static void OvalDomeIsAHalfEllipsoid() => Kernels.ForEach((s, _) =>
    {
        foreach (var (l, w, h) in new[] { (60.0, 40.0, 20.0), (40.0, 40.0, 15.0), (24.0, 30.0, 45.0) })
        {
            Kernels.Ok(s.Call("feature.oval_dome", Args(("length", $"{l} mm"), ("width", $"{w} mm"), ("height", $"{h} mm"), ("x", "100 mm"))), s);
            var d = Last(s);
            double a = l / 2, b = w / 2, c = h, v = 2.0 / 3 * Math.PI * a * b * c;
            var what = $"oval dome {l}×{w}×{h}";
            double tol = Exact(s) ? (a == b ? 1e-7 : 2e-4) : MeshDeviation * (Integrals(a, b, c).Area + Math.PI * a * b) / v;
            Assert.RelNear(v, d.Volume, tol, $"{what} volume");
            Box(d.Bounds, new Vec3d(100 - a, -b, 0), new Vec3d(100 + a, b, c), 1e-4, what);
            Assert.Equal(1, BaseFaces(d.Mesh).Count, $"{what}: one base face");
            // Every vertex on the ellipsoid or on its base.
            foreach (var p in d.Mesh.Positions)
            {
                var q = p - new Vec3d(100, 0, 0);
                if (q.Z < 1e-6) continue;
                Assert.Near(1, q.X * q.X / (a * a) + q.Y * q.Y / (b * b) + q.Z * q.Z / (c * c), 1e-6, $"{what}: vertex {p} off the ellipsoid");
            }
            Kernels.Ok(s.Call("ed.undo"), s);
        }
    });

    /// <summary>
    /// A probe, not a test: which way each hollow dome's wall (and each inner wall) is made on each kernel, the Tarazed
    /// kernel's shell, the cavity handed over as OpenCascade's text, or ruled bands, whether the body is the Tarazed
    /// kernel's own, and how close its volume comes to the formula's; written to the file named by
    /// TARAZEDCAD_DOME_PROBE. Domes of revolution and oval ones, walls from thin to close to the curvature limit.
    /// </summary>
    [Test]
    public static void ProbeWays()
    {
        var file = Environment.GetEnvironmentVariable("TARAZEDCAD_DOME_PROBE");
        if (string.IsNullOrEmpty(file)) throw new SkipException("a probe: set TARAZEDCAD_DOME_PROBE to a file");
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        // (a, b, c) semi-axes and height; d the depth of an inner wall (0: the dome's own wall); t the wall. The limit
        // is s²/p (s the shortest semi-axis, p the longest): the walls go from thin to close to it.
        var cases = new List<(double A, double B, double C, double D, double T)>();
        foreach (var (a, b, c) in new[] { (20.0, 20.0, 10.0), (20.0, 20.0, 40.0), (15.0, 15.0, 5.0), (10.0, 10.0, 30.0),
                                          (30.0, 20.0, 20.0), (30.0, 20.0, 10.0), (15.0, 12.0, 40.0), (50.0, 10.0, 10.0), (40.0, 30.0, 5.0) })
        {
            double lim = DomeGeometry.MinCurvatureRadius(a, b, c);
            foreach (var share in new[] { 0.1, 0.5, 0.9, 0.98 }) cases.Add((a, b, c, 0, Math.Round(share * lim, 4)));
            cases.Add((a, b, c, Math.Round(0.2 * lim, 4), Math.Round(0.3 * lim, 4)));
        }
        // And walls of more than half the dome's height (the inside then ends less than a wall below the base), and
        // inner walls reaching that deep.
        cases.AddRange(new[] { (30.0, 20.0, 20.0, 0.0, 10.5), (30, 20, 20, 0, 11), (30, 20, 20, 0, 11.9), (21, 20, 20, 0, 12), (21, 20, 20, 0, 15),
                               (21, 20, 20, 0, 17), (20, 20, 15, 0, 8), (20, 20, 15, 0, 10), (30, 20, 20, 6, 5), (21, 20, 20, 8, 8), (20, 20, 15, 5, 4.5) });
        var kernels = new List<(string Name, KernelChoice Choice)> { ("tarazed-only", KernelChoice.TarazedOnly) };
        using var w = new StreamWriter(file) { AutoFlush = true };
        w.WriteLine("kernel\ta\tb\tc\td\tt\tway\town\tvolume\tformula\trel\tms\tnote");
        foreach (var (name, choice) in kernels)
        {
            using var k = KernelFactory.Create(choice, out _);
            foreach (var (a, b, c, d, t) in cases)
            {
                var ways = new List<string>();
                DomeGeometry.WayTaken = ways.Add;
                var notes = new List<string>();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Shape? r = null; string err = "";
                try { r = d > 0 ? DomeGeometry.InnerWall(k, Frame3d.XY, a, b, c, d, t) : DomeGeometry.Build(k, Frame3d.XY, a, b, c, t, notes); }
                catch (Exception e) { err = e.Message; }
                finally { DomeGeometry.WayTaken = null; }
                long ms = clock.ElapsedMilliseconds;
                string way = r == null ? "refused" : string.Join("+", ways);
                string own = r == null ? "" : r is TarazedCad.Kernel.Brep.BrepShape || r is TarazedCad.Kernel.Brep.HybridShape { IsNative: true } ? "own" : "other";
                double figure = d > 0 ? WallVolume(a, b, c, d + t) - WallVolume(a, b, c, d) : WallVolume(a, b, c, t);
                double v = r == null ? double.NaN : k.MassProperties(r).Volume;
                w.WriteLine(string.Join("\t", name, a.ToString(inv), b.ToString(inv), c.ToString(inv), d.ToString(inv), t.ToString(inv), way, own,
                    v.ToString("F6", inv), figure.ToString("F6", inv), ((v - figure) / figure).ToString("E2", inv), ms.ToString(inv), (err + " " + string.Join(" ", notes)).Trim()));
            }
        }
    }

    [Test]
    public static void HollowOvalDomeHasAConstantWall() => Kernels.ForEach((s, kernel) =>
    {
        foreach (var (l, w, h, t) in new[] { (60.0, 40.0, 20.0, 2.0), (40.0, 40.0, 15.0, 1.5), (60.0, 40.0, 10.0, 2.0), (30.0, 24.0, 40.0, 1.0) })
        {
            Kernels.Ok(s.Call("feature.oval_dome", Args(("length", $"{l} mm"), ("width", $"{w} mm"), ("height", $"{h} mm"), ("hollow", true), ("wall_thickness", $"{t} mm"))), s);
            double a = l / 2, b = w / 2, c = h;
            var what = $"hollow oval dome {l}×{w}×{h}, wall {t}";
            // On the exact kernel an oval base's inner wall is one smooth face fitted to the true offset (DomeCavity):
            // three faces in all, no warning.
            // The Tarazed kernel hollows the dome itself, an oval one too: the inner face is the offset surface as it
            // is, nothing fitted, and the body is still its own (with OpenCascade behind it or not).
            bool own = kernel is "tarazed" or "tarazed-only";
            bool fitted = Exact(s) && a != b && !own;
            var d = Last(s);
            if (own) Assert.True(d.Shape is TarazedCad.Kernel.Brep.BrepShape or TarazedCad.Kernel.Brep.HybridShape { IsNative: true }, $"{what}: hollowed by the Tarazed kernel itself");
            if (Exact(s)) Assert.Equal(3, d.Mesh.Faces.Count, $"{what}: outer, inner and base face");
            int inner = CheckWall(d.Mesh, a, b, c, t, own ? 1e-6 : fitted ? 2 * DomeCavity.Tolerance : Exact(s) ? 1e-4 : 1e-6, what);
            Assert.True(inner > 100, $"{what}: only {inner} vertices on the inner surface");
            var (S, _) = Integrals(a, b, c);
            double v = WallVolume(a, b, c, t);
            // The exact kernel integrates the oval's outer face (a scaled sphere) coarsely: 2e-4 of the whole dome's volume,
            // as in OvalDomeIsAHalfEllipsoid, which is more of the wall's.
            // (The Tarazed kernel's own: as closely as the formula's two surface integrals are worked out here, a part
            // in a million. Against the same integrals done finely it is right to five parts in a thousand million:
            // see the kernel's own tests.)
            double tol = own ? 2e-6 : fitted ? 2e-4 * (2 * Math.PI / 3 * a * b * c) / v : Exact(s) ? 1e-4 : MeshDeviation * (2 * S + Math.PI * a * b) / v;
            Assert.RelNear(v, d.Volume, tol, $"{what} volume");
            // On the Tarazed kernel the outer half ellipsoid is its own and exact, but the hollow dome is cut out of it
            // by OpenCascade, and the box is then OpenCascade's of a spline face. That looks at 50 by 50 points of
            // the face and only looks closer near the highest of them; the top of a dome lies in the middle between
            // four such points, and is missed by what the face rises between them: a thousandth of its height.
            // (On OpenCascade's own scaled ball the points are fewer and one of them is the top. Neither is to be
            // leaned on: its own half ellipsoid cut askew it boxes 15 mm too deep.)
            Box(d.Bounds, new Vec3d(-a, -b, 0), new Vec3d(a, b, c), kernel == "tarazed" && fitted ? 1.1e-3 * c : 1e-4, what);
            // One planar ring at the base: the outer ellipse less its inward offset by t (area L t − π t², L its perimeter).
            var bases = BaseFaces(d.Mesh);
            Assert.Equal(1, bases.Count, $"{what}: one base face");
            double per = 0;
            for (int i = 0; i < 20000; i++) { double p0 = MathX.TwoPi * i / 20000, p1 = MathX.TwoPi * (i + 1) / 20000; per += Math.Sqrt(Math.Pow(a * (Math.Cos(p1) - Math.Cos(p0)), 2) + Math.Pow(b * (Math.Sin(p1) - Math.Sin(p0)), 2)); }
            Assert.RelNear(per * t - Math.PI * t * t, bases[0], 3e-3, $"{what}: the base is a ring");
            FirstHitUpTheAxis(d.Mesh, c - t, Exact(s) ? 0.01 : 0.05, what);
            Kernels.Ok(s.Call("ed.undo"), s);
        }
    });

    /// <summary>
    /// A wall more than half as thick as the dome is high, on the Tarazed kernel. The inside of such a dome comes to
    /// its lowest point less than a wall below the base, so the base moved out a whole wall (to let the inside out
    /// through it) passed below the inside altogether and the shell was refused; with OpenCascade behind it the
    /// dome went to OpenCascade (a fitted face handed over as its text). The base is moved out by less now, which
    /// does not change the hollow. The Tarazed kernel's own body, the wall the thickness to a millionth of a
    /// millimetre, the volume the formula's to two parts in a million; an inner wall that deep the same. A wall
    /// within a tenth of the tightest radius of curvature, which it does not move a face in for, the Tarazed kernel
    /// by itself makes since v192 with the fitted face (DomeCavity, within 0.1 µm of the true offset) as its own
    /// spline face, where it said it could not before: a wall and an inner wall, the volume the formula's to two parts
    /// in a million, the inner face's points within the fit's 0.1 µm.
    /// </summary>
    [Test]
    public static void ADomesWallMayBeMoreThanHalfItsHeight() => Kernels.ForEach((s, kernel) =>
    {
        if (kernel is not ("tarazed" or "tarazed-only")) return;
        // (Semi-axes 30, 20, 20: the limit is 13.333 and the inside ends 20 − 11 = 9 below the base. Semi-axes 21,
        // 20, 20: the limit is 19.05 and the inside ends 5 below.)
        foreach (var (l, w, h, t) in new[] { (60.0, 40.0, 20.0, 11.0), (42.0, 40.0, 20.0, 15.0) })
        {
            Kernels.Ok(s.Call("feature.oval_dome", Args(("length", $"{l} mm"), ("width", $"{w} mm"), ("height", $"{h} mm"), ("hollow", true), ("wall_thickness", $"{t} mm"))), s);
            double a = l / 2, b = w / 2, c = h;
            var what = $"hollow oval dome {l}×{w}×{h}, wall {t}";
            var d = Last(s);
            Assert.True(d.Shape is TarazedCad.Kernel.Brep.BrepShape or TarazedCad.Kernel.Brep.HybridShape { IsNative: true }, $"{what}: hollowed by the Tarazed kernel itself");
            Assert.Equal(3, d.Mesh.Faces.Count, $"{what}: outer, inner and base face");
            Assert.True(CheckWall(d.Mesh, a, b, c, t, 1e-6, what) > 100, $"{what}: vertices on the inner surface");
            Assert.RelNear(WallVolume(a, b, c, t), d.Volume, 2e-6, $"{what} volume");
            FirstHitUpTheAxis(d.Mesh, c - t, 0.01, what);
            Kernels.Ok(s.Call("ed.undo"), s);
        }
        // An inner wall from 8 to 16 inside the 42 × 40 × 20 (its inside ends 4 below the base).
        int before = s.State.Bodies.Count;
        Kernels.Ok(s.Call("feature.oval_dome", Args(("length", "42 mm"), ("width", "40 mm"), ("height", "20 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("inner_walls", "6 8"))), s);
        var f = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Ok, f.Health, f.HealthMessage ?? "");
        var inner = s.State.Bodies.Where(x => x.CreatedBy == f.Id && x.Shape != null).Last();
        Assert.True(inner.Shape is TarazedCad.Kernel.Brep.BrepShape or TarazedCad.Kernel.Brep.HybridShape { IsNative: true }, "the inner wall: the Tarazed kernel's own");
        Assert.RelNear(WallVolume(21, 20, 20, 16) - WallVolume(21, 20, 20, 8), s.Kernel.MassProperties(inner.Shape!).Volume, 2e-6, "the inner wall from 8 to 16: volume");
        Kernels.Ok(s.Call("ed.undo"), s);
        if (kernel != "tarazed-only") return;
        // 13 of the 13.333, and an inner wall from 8 to 13: the fitted face, the Tarazed kernel's own.
        var ways = new List<string>();
        DomeGeometry.WayTaken = ways.Add;
        try
        {
            Kernels.Ok(s.Call("feature.oval_dome", Args(("length", "60 mm"), ("width", "40 mm"), ("height", "20 mm"), ("hollow", true), ("wall_thickness", "13 mm"))), s);
            var near = Last(s);
            Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage ?? "");
            Assert.True(ways.Contains("the Tarazed kernel's fitted face"), "a wall of 13 of the 13.333: " + string.Join(", ", ways));
            Assert.True(near.Shape is TarazedCad.Kernel.Brep.BrepShape, "a wall of 13 of the 13.333: the Tarazed kernel's own body");
            Assert.Equal(3, near.Mesh.Faces.Count, "a wall of 13 of the 13.333: outer, inner and base face");
            Assert.True(CheckWall(near.Mesh, 30, 20, 20, 13, DomeCavity.Tolerance, "a wall of 13 of the 13.333") > 100, "a wall of 13: vertices on the inner surface");
            Assert.RelNear(WallVolume(30, 20, 20, 13), near.Volume, 2e-6, "a wall of 13 of the 13.333: volume");
            Kernels.Ok(s.Call("ed.undo"), s);
            ways.Clear();
            Kernels.Ok(s.Call("feature.oval_dome", Args(("length", "60 mm"), ("width", "40 mm"), ("height", "20 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("inner_walls", "6 5"))), s);
            var g = s.Doc.Features.Last();
            Assert.Equal(FeatureHealth.Ok, g.Health, g.HealthMessage ?? "");
            Assert.True(ways.Contains("the Tarazed kernel's fitted face"), "an inner wall from 8 to 13: " + string.Join(", ", ways));
            var deep = s.State.Bodies.Where(x => x.CreatedBy == g.Id && x.Shape != null).Last();
            Assert.True(deep.Shape is TarazedCad.Kernel.Brep.BrepShape, "an inner wall from 8 to 13: the Tarazed kernel's own");
            Assert.RelNear(WallVolume(30, 20, 20, 13) - WallVolume(30, 20, 20, 8), s.Kernel.MassProperties(deep.Shape!).Volume, 2e-6, "an inner wall from 8 to 13: volume");
            Kernels.Ok(s.Call("ed.undo"), s);
        }
        finally { DomeGeometry.WayTaken = null; }
    });

    [Test]
    public static void OvalDomeInnerWallsLieBetweenOffsetSurfaces() => Kernels.ForEach((s, _) =>
    {
        // 60 × 40 × 20 (semi-axes 30, 20, 20; no surface may lie deeper than 20² / 30 = 13.333): a wall of 2, then
        // "3 2" (from 5 to 7 inside the dome's surface) and "2 1" (from 9 to 10). Each wall is what the Steiner
        // formula gives between its two depths; each is a body of its own on the same base plane.
        int before = s.State.Bodies.Count;
        Kernels.Ok(s.Call("feature.oval_dome", Args(("length", "60 mm"), ("width", "40 mm"), ("height", "20 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("inner_walls", "3 2; 2 1"))), s);
        var f = s.Doc.Features.Last();
        Assert.NotEqual(FeatureHealth.Error, f.Health, f.HealthMessage ?? "");
        var walls = s.State.Bodies.Where(b => b.CreatedBy == f.Id && b.Shape != null).ToList();
        Assert.Equal(3, walls.Count, "the dome and two inside it");
        (double From, double To)[] depths = { (0, 2), (5, 7), (9, 10) };
        for (int i = 0; i < 3; i++)
        {
            double figure = WallVolume(30, 20, 20, depths[i].To) - (depths[i].From > 0 ? WallVolume(30, 20, 20, depths[i].From) : 0);
            double v = s.Kernel.MassProperties(walls[i].Shape!).Volume;
            Assert.RelNear(figure, v, Exact(s) ? 5e-4 : 2e-2, $"wall {i} between {depths[i].From} and {depths[i].To} inside the surface");
            Assert.True(s.Kernel.IsValid(walls[i].Shape!, out var problem), $"wall {i}: {problem}");
            Assert.Equal(1, s.Kernel.Solids(walls[i].Shape!).Count, $"wall {i}: one solid");
            var box = s.Kernel.Bounds(walls[i].Shape!);
            double d = depths[i].From, tol = Exact(s) ? 1e-3 : 0.05;
            Assert.True(Math.Abs(box.Min.Z) < tol && Math.Abs(box.Max.Z - (20 - d)) < tol && Math.Abs(box.Max.X - (30 - d)) < tol && Math.Abs(box.Max.Y - (20 - d)) < tol,
                $"wall {i}: on the base plane, its top and sides {d} inside the dome's: {box.Min} .. {box.Max}");
        }
        Assert.Equal($"{walls[0].DefaultName} inner 2", walls[2].DefaultName);
        // Too deep is refused with what is left.
        s.Call("feature.oval_dome", Args(("length", "60 mm"), ("width", "40 mm"), ("height", "20 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("inner_walls", "3 2; 5 2")));
        var deep = s.Doc.Features.Last();
        Assert.Equal(FeatureHealth.Error, deep.Health);
        Assert.True((deep.HealthMessage ?? "").Contains("Gap 2 and Thickness 2 leave no room: together they must be less than 6.333 mm (what is left of the 13.333 mm"), deep.HealthMessage ?? "");
    });

    [Test]
    public static void DomesJoinAndCut() => Kernels.ForEach((s, _) =>
    {
        // A plate 60 × 60 × 10 with a Ø40 dome cut into its top from the base plane z = 0: the dome's lowest 10 mm go.
        Kernels.Ok(s.Call("feature.box", Args(("length", "60 mm"), ("width", "60 mm"), ("height", "10 mm"))), s);
        Kernels.Ok(s.Call("feature.dome", Args(("diameter", "40 mm"), ("operation", "Cut"))), s);
        double r = 20, h = 10, cap = Math.PI * (r * r * h - h * h * h / 3);
        Assert.RelNear(36000 - cap, Kernels.Volume(s), Exact(s) ? 1e-7 : 1e-2, "plate less the dome");
        Assert.Equal(1, s.State.Bodies.Count(b => b.Shape != null));
        // A hollow oval dome joined on top of it: one body, the wall added.
        Kernels.Ok(s.Call("feature.oval_dome", Args(("z", "10 mm"), ("length", "50 mm"), ("width", "40 mm"), ("height", "20 mm"), ("hollow", true), ("wall_thickness", "2 mm"), ("operation", "Join"))), s);
        Assert.NotEqual(FeatureHealth.Error, s.Doc.Features.Last().Health);
        Assert.Equal(1, s.State.Bodies.Count(b => b.Shape != null), "joined into the plate");
        // Joined on the cut hole, the wall's base ring only partly rests on the plate; the wall volume is added in full.
        Assert.RelNear(36000 - cap + WallVolume(25, 20, 20, 2), Kernels.Volume(s), Exact(s) ? 2e-3 : 1e-2, "plate plus the wall");
        Assert.True(s.Kernel.IsValid(s.State.Bodies.Single(b => b.Shape != null).Shape!, out var problem), problem);
    });

    [Test]
    public static void DomeFromAScriptAndAlongAnAxis() => Kernels.ForEach((s, _) =>
    {
        var output = new ConsoleInterpreter(s).ExecuteScript("ops.feature.dome(diameter=\"40 mm\", hollow=True, wall_thickness=\"2 mm\")\n");
        Assert.False(output.Contains("Error"), output);
        var dome = s.Doc.Features.OfType<DomeFeature>().Single();
        Assert.True(dome.Hollow);
        Assert.Equal("2 mm", dome.WallThickness.Text);
        Assert.RelNear(2.0 / 3 * Math.PI * (8000 - 18 * 18 * 18), Kernels.Volume(s), Exact(s) ? 1e-7 : 1e-2, "scripted hollow dome");
        // Axis Y: the base on the XZ plane, the dome rising along +Y; Length then runs along the frame's X (world Z).
        Kernels.Ok(s.Call("feature.oval_dome", Args(("axis", "Y"), ("length", "30 mm"), ("width", "20 mm"), ("height", "8 mm"))), s);
        Box(Last(s).Bounds, new Vec3d(-10, 0, -15), new Vec3d(10, 8, 15), 1e-4, "oval dome along Y");
    });

    [Test]
    public static void WallThicknessIsCheckedAndShownOnlyWhenHollow()
    {
        var rna = RnaStruct.For<OvalDomeFeature>();
        var f = new OvalDomeFeature();
        Assert.False(rna.Get("wall_thickness").IsVisible(f), "wall thickness hidden on a solid dome");
        f.Hollow = true;
        Assert.True(rna.Get("wall_thickness").IsVisible(f), "wall thickness shown when hollow");
        var ids = RnaStruct.For<DomeFeature>().Properties.Select(p => p.Identifier).ToList();
        Assert.True(ids.IndexOf("diameter") < ids.IndexOf("hollow") && ids.IndexOf("hollow") < ids.IndexOf("wall_thickness") && ids.IndexOf("wall_thickness") < ids.IndexOf("operation"),
            "dialog order: size, Hollow, Wall Thickness, Operation: " + string.Join(", ", ids));

        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        void Fails(string op, string expected, params (string, object?)[] args)
        {
            s.Call(op, Args(args));
            var feat = s.Doc.Features.Last();
            Assert.Equal(FeatureHealth.Error, feat.Health, $"{op} {string.Join(", ", args)} should fail");
            Assert.True(feat.HealthMessage?.Contains(expected) == true, $"{op}: \"{feat.HealthMessage}\" should say \"{expected}\"");
            s.Call("ed.undo");
        }
        Fails("feature.dome", "less than 20 mm (the radius)", ("diameter", "40 mm"), ("hollow", true), ("wall_thickness", "20 mm"));
        Fails("feature.dome", "must be positive", ("diameter", "40 mm"), ("hollow", true), ("wall_thickness", "0 mm"));
        // 60 × 40 × 20: the tightest curvature is 20² / 30 = 13.333 mm at the ends of the length, below the smallest
        // semi-axis (20 mm): a 15 mm wall would fold.
        Fails("feature.oval_dome", "less than 13.333 mm", ("hollow", true), ("wall_thickness", "15 mm"));
        Fails("feature.oval_dome", "must be positive", ("height", "0 mm"));
        // A solid dome ignores the wall thickness.
        Kernels.Ok(s.Call("feature.oval_dome", Args(("wall_thickness", "50 mm"))), s);
        Assert.Equal(FeatureHealth.Ok, s.Doc.Features.Last().Health, s.Doc.Features.Last().HealthMessage);
    }
}

/// <summary>The fitted inner wall of a hollow oval dome on the exact kernel (<see cref="DomeCavity"/>).</summary>
public static class DomeCavityTests
{
    [Test]
    public static void InnerWallIsOnTheOffsetAndSmooth()
    {
        var rnd = new Random(7);
        foreach (var (a, b, c, t) in new[] { (30.0, 20.0, 20.0, 2.0), (30.0, 20.0, 10.0, 2.0), (15.0, 12.0, 40.0, 1.0), (30.0, 20.0, 20.0, 13.0) })
        {
            var what = $"{2 * a}×{2 * b}×{c}, wall {t}";
            var s = DomeCavity.Fit(a, b, c, t);
            Assert.NotNull(s, what);
            Assert.True(s!.Error <= DomeCavity.Tolerance, $"{what}: fit error {s.Error}");
            // Anywhere on the surface (not only between grid points) within twice the tolerance of the true offset.
            for (int k = 0; k < 2000; k++)
            {
                double lon = MathX.TwoPi * rnd.NextDouble(), lat = Math.PI / 2 * rnd.NextDouble();
                double miss = (DomeCavity.Eval(s, lon, lat) - DomeGeometry.Offset(a, b, c, t, lat, lon)).Length;
                Assert.True(miss <= 2 * DomeCavity.Tolerance, $"{what}: {miss:E2} mm off at longitude {lon:F4}, latitude {lat:F4}");
            }
            int mu = s.Poles.GetLength(0), mv = s.Poles.GetLength(1);
            for (int i = 0; i < mu; i++)
            {
                Assert.Equal(0.0, s.Poles[i, 0].Z, $"{what}: base row on the base plane");
                Assert.Equal(new Vec3d(0, 0, c - t), s.Poles[i, mv - 1], $"{what}: top row is the top point");
            }
            for (int j = 0; j < mv; j++) Assert.Equal(s.Poles[0, j], s.Poles[mu - 1, j], $"{what}: seam");
            // Smooth across the seam: the slope along u just before 2π matches the one just after 0 (C2: the slope
            // changes by about h² there, as anywhere else).
            const double h = 1e-4;
            foreach (var lat in new[] { 0.1, 0.7, 1.3 })
            {
                var before = (DomeCavity.Eval(s, MathX.TwoPi, lat) - DomeCavity.Eval(s, MathX.TwoPi - h, lat)) / h;
                var after = (DomeCavity.Eval(s, h, lat) - DomeCavity.Eval(s, 0, lat)) / h;
                Assert.True((before - after).Length < 1e-2 * after.Length, $"{what}: slope across the seam at latitude {lat}: {before} against {after}");
            }
            // Square to the base (vertical there) and level at the top.
            var up = DomeCavity.Eval(s, 1.0, 1e-4) - DomeCavity.Eval(s, 1.0, 0);
            Assert.True(Math.Abs(up.X) + Math.Abs(up.Y) < 1e-3 * up.Length, $"{what}: wall vertical at the base");
            var level = DomeCavity.Eval(s, 1.0, Math.PI / 2) - DomeCavity.Eval(s, 1.0, Math.PI / 2 - 1e-4);
            Assert.True(Math.Abs(level.Z) < 1e-3 * level.Length, $"{what}: wall level at the top");
        }
    }

    [Test]
    public static void SplineHelpersInterpolate()
    {
        // The clamped interpolant passes through its points with the given end slopes; the periodic one through its
        // points and back to the first.
        var q = Enumerable.Range(0, 9).Select(i => new Vec3d(Math.Cos(i * 0.3), Math.Sin(i * 0.5), i * i * 0.01)).ToArray();
        double h = 0.25;
        var p = DomeCavity.ClampedThrough(q, new Vec3d(1, 2, 3), new Vec3d(-1, 0, 2), h);
        var knots = DomeCavity.Knots(q.Length - 1, h);
        var curve = new DomeCavity.Surface(To2(p), knots, DomeCavity.Knots(1, 1), 0);
        for (int i = 0; i < q.Length; i++) Assert.True((DomeCavity.Eval(curve, h * i, 0) - q[i]).Length < 1e-12, $"clamped point {i}");
        Assert.True(((DomeCavity.Eval(curve, 1e-7, 0) - DomeCavity.Eval(curve, 0, 0)) / 1e-7 - new Vec3d(1, 2, 3)).Length < 1e-5, "start slope");
        var r = Enumerable.Range(0, 12).Select(i => new Vec3d(3 * Math.Cos(i * Math.PI / 6), 2 * Math.Sin(i * Math.PI / 6), 0)).ToArray();
        var e = DomeCavity.PeriodicThrough(r);
        var closed = new DomeCavity.Surface(To2(e), DomeCavity.Knots(12, 1), DomeCavity.Knots(1, 1), 0);
        for (int i = 0; i <= 12; i++) Assert.True((DomeCavity.Eval(closed, i, 0) - r[i % 12]).Length < 1e-12, $"periodic point {i}");

        // A curve as a surface with a constant second direction (4 equal rows), so Eval can be reused.
        static Vec3d[,] To2(Vec3d[] c)
        {
            var g = new Vec3d[c.Length, 4];
            for (int i = 0; i < c.Length; i++) for (int j = 0; j < 4; j++) g[i, j] = c[i];
            return g;
        }
    }
}
