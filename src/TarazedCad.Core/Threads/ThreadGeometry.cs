using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Threads;

/// <summary>A cylindrical face measured from a tessellation (component coordinates).</summary>
/// <param name="TMin">Axial extent of the face: positions along <paramref name="AxisDir"/> from <paramref name="AxisOrigin"/>.</param>
/// <param name="Internal">Material outside the cylinder (a hole) rather than inside (a shaft).</param>
/// <param name="OpenAtMin">The face ends at <paramref name="TMin"/> where the space it bounds continues (hole entry, shaft end),
/// rather than at a bottom or shoulder.</param>
public sealed record CylinderFace(int Face, Vec3d AxisOrigin, Vec3d AxisDir, double Radius, double TMin, double TMax, bool Internal, bool OpenAtMin, bool OpenAtMax)
{
    public Vec3d PointAt(double t) => AxisOrigin + AxisDir * t;
    public double Length => TMax - TMin;
}

/// <summary>What to put on a cylindrical face (shared by the Thread feature, tapped holes and hardware).</summary>
public sealed record ThreadRequest
{
    public required ThreadSize Size { get; init; }
    public string? ThreadClass { get; init; }
    /// <summary>Null = detect from the face (hole = internal).</summary>
    public bool? Internal { get; init; }
    public bool Modeled { get; init; }
    public bool LeftHanded { get; init; }
    public bool FullLength { get; init; } = true;
    public double Length { get; init; }
    /// <summary>Start the thread at the face end nearest this point (component coordinates), e.g. a hole's entry.</summary>
    public Vec3d? StartNear { get; init; }
    /// <summary>Start from the other end than the automatic choice.</summary>
    public bool Flip { get; init; }
}

/// <summary>Cylindrical face analysis and ISO 68-1 thread geometry.</summary>
public static class ThreadGeometry
{
    /// <summary>Measures a cylindrical face, or null when the face is not a cylinder.</summary>
    public static CylinderFace? Analyze(ShapeMesh mesh, int face)
    {
        if (face < 0 || face >= mesh.Faces.Count) return null;
        var mf = mesh.Faces[face];
        if (mf.Kind != SurfaceKind.Cylinder) return null;
        var d = mf.Direction.Normalized();
        if (d.IsZero()) return null;
        var o = mf.Origin;
        // One pass over the face's triangles: the axial range of its vertices (t along d from o), their mean distance
        // from the axis (radius fallback), and an area-weighted vote of triangle normal · outward radial direction —
        // negative when the normals point at the axis, i.e. the material is outside: a hole.
        double tmin = double.MaxValue, tmax = double.MinValue, radial = 0, rsum = 0;
        int nv = 0;
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            if (mesh.TriangleFace[t] != face) continue;
            var (a, b, c) = mesh.Triangle(t);
            foreach (var p in new[] { a, b, c })
            {
                var z = Vec3d.Dot(p - o, d);
                tmin = Math.Min(tmin, z); tmax = Math.Max(tmax, z);
                rsum += (p - o - d * z).Length; nv++;
            }
            var g = (a + b + c) / 3;
            var rv = g - o - d * Vec3d.Dot(g - o, d);
            radial += Vec3d.Dot(Vec3d.Cross(b - a, c - a), rv.Normalized());
        }
        if (nv == 0 || !(tmax > tmin)) return null;
        var radius = mf.Radius > 0 ? mf.Radius : rsum / nv;
        bool isInternal = radial < 0;
        var scale = Math.Max(1, mesh.Bounds().Diagonal);
        double tol = Math.Max(1e-6, 1e-6 * scale);
        // Is the end at tEnd open? Look at the neighbouring faces' triangles that touch the face's boundary there. If
        // their normals, summed, point outward along the axis (a hole's entry face, a shaft's end cap), the bounded
        // space continues past the end; if they point back (a blind hole's bottom, a shaft's shoulder) it is closed. No
        // neighbour found counts as open.
        bool Open(double tEnd, Vec3d outward)
        {
            // Boundary vertices of this face at the end, then the normals of neighbouring triangles that touch them.
            // The vertices go into a hash grid of cubic cells (cell size from the model scale) so each neighbour vertex
            // is checked against the 27 surrounding cells only, not every boundary vertex.
            var grid = new Dictionary<(long, long, long), List<Vec3d>>();
            double cell = Math.Max(tol * 20, 1e-5 * scale);
            (long, long, long) Key(Vec3d p) => ((long)Math.Floor(p.X / cell), (long)Math.Floor(p.Y / cell), (long)Math.Floor(p.Z / cell));
            for (int t = 0; t < mesh.TriangleCount; t++)
            {
                if (mesh.TriangleFace[t] != face) continue;
                var (a, b, c) = mesh.Triangle(t);
                foreach (var p in new[] { a, b, c })
                    if (Math.Abs(Vec3d.Dot(p - o, d) - tEnd) <= Math.Max(tol * 10, 1e-6 * radius))
                    {
                        var k = Key(p);
                        if (!grid.TryGetValue(k, out var l)) grid[k] = l = new List<Vec3d>();
                        l.Add(p);
                    }
            }
            bool Near(Vec3d p)
            {
                var (x, y, z) = Key(p);
                for (long i = -1; i <= 1; i++)
                    for (long j = -1; j <= 1; j++)
                        for (long k = -1; k <= 1; k++)
                            if (grid.TryGetValue((x + i, y + j, z + k), out var l))
                                foreach (var q in l) if (Vec3d.DistanceSquared(p, q) <= cell * cell * 0.25) return true;
                return false;
            }
            double axial = 0;
            bool any = false;
            for (int t = 0; t < mesh.TriangleCount; t++)
            {
                var f = mesh.TriangleFace[t];
                if (f == face) continue;
                var (a, b, c) = mesh.Triangle(t);
                if (!Near(a) && !Near(b) && !Near(c)) continue;
                var n = Vec3d.Cross(b - a, c - a);
                axial += Vec3d.Dot(n, outward);
                any = true;
            }
            return !any || axial > 0;
        }
        return new CylinderFace(face, o, d, radius, tmin, tmax, isInternal, Open(tmin, -d), Open(tmax, d));
    }

    /// <summary>
    /// A cylindrical face for a picked reference: the resolved face when it is a cylinder, else the coaxial cylinder
    /// face nearest the reference's hint (topology renumbering can land a reference on a neighbouring coaxial face).
    /// </summary>
    public static int ResolveCylinder(ShapeMesh mesh, TopoRef r)
    {
        var idx = TopoResolver.Resolve(mesh, r);
        if (idx >= 0 && idx < mesh.Faces.Count && mesh.Faces[idx].Kind == SurfaceKind.Cylinder) return idx;
        int best = -1; double bd = double.MaxValue;
        for (int f = 0; f < mesh.Faces.Count; f++)
        {
            if (mesh.Faces[f].Kind != SurfaceKind.Cylinder) continue;
            var dd = Vec3d.Distance(mesh.FaceCentroid(f), r.Hint);
            if (dd < bd) { bd = dd; best = f; }
        }
        var scale = Math.Max(1, mesh.Bounds().Diagonal);
        return bd < 0.25 * scale ? best : -1;
    }

    /// <summary>
    /// Applies a thread to a cylindrical face of a solid body: records the spec (always) and, when modelled, cuts the
    /// ISO 68-1 basic profile. Returns the record (also added to the state) or null with a warning on the context.
    /// </summary>
    public static ThreadRecord? Apply(EvalContext ctx, EvalBody body, int face, ThreadRequest req)
    {
        var cyl = Analyze(ctx.MeshOf(body), face) ?? throw new FeatureException($"Face {face} of {ctx.BodyName(body)} is not cylindrical.");
        return Apply(ctx, body.Key, cyl, req);
    }

    /// <summary>
    /// <see cref="Apply(EvalContext, EvalBody, int, ThreadRequest)"/> with the face measured beforehand — use this when
    /// several faces of one body are threaded, since a modelled thread renumbers the body's faces.
    /// </summary>
    public static ThreadRecord? Apply(EvalContext ctx, string bodyKey, CylinderFace cyl, ThreadRequest req)
    {
        var body = ctx.Body(bodyKey);
        if (body.Shape == null) throw new FeatureException("Threads need a solid body (this one is reference geometry).");
        bool isInternal = req.Internal ?? cyl.Internal;
        // Start end: nearest the hint point, else the only open end, else the end higher in the world (+Z, +Y, +X).
        bool startAtMin;
        if (req.StartNear is { } near)
        {
            var tn = Vec3d.Dot(near - cyl.AxisOrigin, cyl.AxisDir);
            startAtMin = Math.Abs(tn - cyl.TMin) <= Math.Abs(tn - cyl.TMax);
        }
        else if (cyl.OpenAtMin != cyl.OpenAtMax) startAtMin = cyl.OpenAtMin;
        else
        {
            var d = cyl.AxisDir;
            var key = Math.Abs(d.Z) > 1e-6 ? d.Z : Math.Abs(d.Y) > 1e-6 ? d.Y : d.X;
            startAtMin = key < 0; // the max end is higher when the axis points up
        }
        if (req.Flip) startAtMin = !startAtMin;
        var dir = startAtMin ? cyl.AxisDir : -cyl.AxisDir;
        var start = cyl.PointAt(startAtMin ? cyl.TMin : cyl.TMax);
        bool startOpen = startAtMin ? cyl.OpenAtMin : cyl.OpenAtMax;
        var length = req.FullLength ? cyl.Length : req.Length;
        if (!(length > 1e-9)) throw new FeatureException("Thread length must be positive.");
        if (length > cyl.Length + 1e-6)
        {
            ctx.Warning($"The thread ({length:0.###} mm) is longer than the face ({cyl.Length:0.###} mm); it was shortened.");
            length = cyl.Length;
        }
        bool endOpen = length >= cyl.Length - 1e-6 && (startAtMin ? cyl.OpenAtMax : cyl.OpenAtMin);
        var size = req.Size;
        var cls = string.IsNullOrWhiteSpace(req.ThreadClass) ? ThreadTables.DefaultClass(size.Standard, isInternal) : req.ThreadClass!;
        // Sanity checks against the face diameter (a 6 mm thread on a 2 mm hole is a selection mistake).
        var dia = 2 * cyl.Radius;
        if (isInternal && (dia > size.MajorDiameter * 1.02 || dia < size.BasicMinorDiameter * 0.8))
            ctx.Warning($"{ThreadTables.Designation(size, cls, true)} does not fit the Ø{dia:0.###} mm hole (tap drill {size.TapDrillLabel}).");
        if (!isInternal && (dia > size.MajorDiameter * 1.15 || dia < size.BasicMinorDiameter))
            ctx.Warning($"{ThreadTables.Designation(size, cls, false)} does not fit the Ø{dia:0.###} mm shaft.");

        bool modeled = req.Modeled;
        if (modeled)
        {
            var tools = ModeledTools(ctx.Kernel, cyl, start, dir, length, startOpen, endOpen, size, isInternal, req.LeftHanded, out var problem);
            if (tools == null)
            {
                ctx.Warning((problem ?? "The modelled thread could not be built") + " — the thread is kept as a cosmetic thread.");
                modeled = false;
            }
            else
            {
                var result = ctx.Kernel.Boolean(BooleanOp.Subtract, body.Shape, tools);
                ctx.StoreResult(body, result);
            }
        }
        var rec = new ThreadRecord
        {
            BodyKey = body.Key, FeatureId = ctx.Feature.Id, Size = size, ThreadClass = cls, Internal = isInternal, Modeled = modeled,
            LeftHanded = req.LeftHanded, Origin = start, Direction = dir, Length = length, FaceRadius = cyl.Radius,
        };
        ctx.State.Threads.Add(rec);
        return rec;
    }

    /// <summary>Half-width (along the axis) of the groove profiles below, as a fraction of the pitch.</summary>
    private const double ExtHalf = 0.875 / 2 + 0.05 * 0.5773502691896258, IntHalf = 0.75 / 2 + 0.05 * 0.5773502691896258;

    /// <summary>
    /// Tools that turn a plain cylinder into the ISO 68-1 basic thread form (component coordinates): an optional
    /// turn-down (oversize shaft) or bore-out (undersize hole) and the helical groove. The groove section is the
    /// basic profile's space — flanks at ±30°, flats P/8 at the major and P/4 at the minor diameter — with its flanks
    /// continued 0.05·P past the crest diameter and then run straight out of the material, so every surface crosses
    /// the face transversally (no coincident faces for the booleans). Returns null with a reason when the face
    /// diameter cannot carry the thread.
    /// </summary>
    public static List<Shape>? ModeledTools(IGeometryKernel k, CylinderFace cyl, Vec3d start, Vec3d dir, double length, bool startOpen, bool endOpen,
        ThreadSize size, bool isInternal, bool leftHanded, out string? problem)
    {
        problem = null;
        double P = size.Pitch, H = size.H, R = cyl.Radius;
        double rMaj = size.MajorDiameter / 2, rMin = size.BasicMinorDiameter / 2;
        double flank = 0.5773502691896258; // tan 30°
        double ext = 0.05 * P;
        // Start the helix away from 0°/90° so its edge junctions do not land on the seams of the face (slow booleans).
        var radial = Vec3d.RotateAround(dir.AnyPerpendicular().Normalized(), dir, 0.3711).Normalized();
        var frame = new Frame3d(start, radial, dir); // X = radius, Y = position along the thread
        var tools = new List<Shape>();
        // OpenCascade cannot build the crest that remains of the face when the groove runs out of both ends: it is a
        // cylindrical band winding the whole length with no seam, and the boolean stalls. On exact B-rep kernels a
        // through thread therefore runs out a little before the far end, leaving an intact ring (the thread record
        // keeps the full length; the mesh kernel cuts the full length).
        double z0 = startOpen ? -P : 0, z1 = endOpen ? length + P : length; // extent of a turn-down / bore-out
        double ring = 0;
        if (startOpen && endOpen && (k.Capabilities & KernelCaps.ExactBrep) != 0) { endOpen = false; ring = 0.3 * P; }
        // c0..c1 = travel of the groove section's centre along the thread (0 = start end). At an open end it starts or
        // finishes one pitch outside the face so the groove runs out; at a closed end it stops half a groove width
        // (plus 2 % of P) short so it does not cut past the bottom or shoulder.
        double half = isInternal ? IntHalf * P : ExtHalf * P;
        double c0 = startOpen ? -P : half + 0.02 * P, c1 = endOpen ? length + P : length - half - 0.02 * P - ring;
        double turns = (c1 - c0) / P;
        if (turns < 0.25) { problem = "The thread is too short to model"; return null; }
        List<Vec2d> poly;
        if (!isInternal)
        {
            if (R <= rMin + 0.05 * P) { problem = $"The Ø{2 * R:0.###} mm shaft is smaller than the minor diameter"; return null; }
            // An oversize shaft is first turned down to the major diameter (a ring from rMaj out past R).
            if (R > rMaj + 1e-4)
                tools.Add(k.Revolve(new PlanarProfile(frame, Rect(rMaj, z0, R + 0.5 * P + 0.1, z1)), new Axis3d(start, dir), MathX.TwoPi));
            double rOut = Math.Max(R, rMaj) + 0.25 * P + 0.05;
            double wMin = P / 8, wMaj = 7 * P / 16 + ext * flank; // half widths at the minor diameter and at rMaj + ext
            // Groove section in (radius, axial) coordinates: root flat at rMin, 30° flanks out to rMaj + ext, then
            // straight out to rOut, beyond the material.
            poly = new List<Vec2d> { new(rMin, c0 - wMin), new(rMaj + ext, c0 - wMaj), new(rOut, c0 - wMaj), new(rOut, c0 + wMaj), new(rMaj + ext, c0 + wMaj), new(rMin, c0 + wMin) };
        }
        else
        {
            if (R >= rMaj - 0.05 * P) { problem = $"The Ø{2 * R:0.###} mm hole is not smaller than the major diameter"; return null; }
            // An undersize hole is first bored out to the minor diameter. The internal groove mirrors the external one:
            // flat at rMaj, flanks in to rMin − ext, then straight in to rIn, inside the hole's empty space.
            if (R < rMin - 1e-4)
                tools.Add(k.Revolve(new PlanarProfile(frame, Rect(0, z0, rMin, z1)), new Axis3d(start, dir), MathX.TwoPi));
            double rIn = Math.Max(0.2 * rMin, Math.Min(R, rMin) - 0.25 * P - 0.05);
            double wMaj = P / 16, wMin = 3 * P / 8 + ext * flank; // half widths at the major diameter and at rMin − ext
            poly = new List<Vec2d> { new(rMaj, c0 + wMaj), new(rMin - ext, c0 + wMin), new(rIn, c0 + wMin), new(rIn, c0 - wMin), new(rMin - ext, c0 - wMin), new(rMaj, c0 - wMaj) };
        }
        var segs = new List<Curve2d>();
        for (int i = 0; i < poly.Count; i++) segs.Add(new LineSeg2d(poly[i], poly[(i + 1) % poly.Count]));
        var region = new Region2d(new Loop2d(segs)).Normalized();
        tools.Add(k.HelicalSweep(new PlanarProfile(frame, region), new Axis3d(start, dir), P, turns, leftHanded));
        return tools;
    }

    private static Region2d Rect(double x0, double y0, double x1, double y1) =>
        new Region2d(Loop2d.Rectangle(new Vec2d(Math.Min(x0, x1), Math.Min(y0, y1)), new Vec2d(Math.Max(x0, x1), Math.Max(y0, y1)))).Normalized();
}
