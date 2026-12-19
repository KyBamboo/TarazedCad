using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// A solid from a closed triangle mesh (an STL, OBJ or glTF file turned into a body that can be modelled on).
//
// The body's faces are flat: the triangles that lie in one plane and hang together become one face, with the outline
// they have together, and every other triangle is a face of its own. Nothing curved is made up: a cylinder that came
// as sixty strips is a body of sixty flat faces. In steps:
//
//  1. Corners at one place (within a millionth of the mesh's size) are one corner; triangles with no area are left
//     out.
//  2. Every edge has to be shared by exactly two triangles: that is what makes the skin closed. If not, the mesh is
//     refused, with the count of open edges or of edges with more than two triangles.
//  3. Which way round each triangle runs is made to agree across every shared edge (a file may have some of them
//     the wrong way round, or all). The triangles then fall into closed skins. A skin that lies inside an even
//     number of the others is the outside of a solid and is turned to face outwards; one inside an odd number is
//     the wall of a hollow in the skin round it, and is turned to face into the hollow. So two parts in one file
//     become two solids, and a ball with a ball-shaped hollow one solid with both skins.
//  4. Faces. Starting from the largest triangle not yet in a face, its neighbours join it while every corner of
//     theirs lies within a millionth of the mesh's size of its plane, and so on outwards.
//  5. Corners are put on their planes. Files hold coordinates to seven digits, so the corners of what was drawn as
//     one flat face are a little off any one plane, by more than a face of this kernel may be. Each face of several
//     triangles gets the plane that fits its corners best, and each corner is moved the least it can be onto all
//     the planes it belongs to: onto the plane, onto the line where two planes meet, to the point where three do.
//     Where that cannot be done (more planes meet in a corner than can meet in a point, as on a finely curved skin
//     that step 4 gathered into small patches), the faces at that corner are taken apart into their triangles
//     again, which always fit: three corners are in one plane wherever they are. Nothing moves further than a few
//     millionths of the mesh's size.
//  6. The outline of each face is walked, and corners that are no corners are left out of it: one where just two
//     faces meet along one straight line, such as the corners the triangles had along the straight edge of a box.
//
// The result is checked like any other body before it is given out. Refused: a mesh that is not closed or has an
// edge with more than two triangles (with the count), one whose skin cannot be given an outside, one of more than
// 400,000 triangles.

/// <summary>Solids with flat faces from closed triangle meshes.</summary>
internal static class Facets
{
    private static KernelException Refuse(string what) => new($"The mesh cannot be made into a solid: {what}.");

    /// <summary>The largest mesh a solid is made of.</summary>
    public const int MostTriangles = 400_000;

    public static List<Solid> Solids(ShapeMesh mesh)
    {
        if (mesh == null || mesh.Indices.Count < 12) throw Refuse("it needs at least four triangles");
        // (200,000 triangles make a body of 100,000 faces in four seconds and half a gigabyte; much more than that
        // is a scan, and better left the mesh it is.)
        if (mesh.Indices.Count / 3 > MostTriangles) throw Refuse($"it has {mesh.Indices.Count / 3:N0} triangles, and a body of flat faces is made of {MostTriangles:N0} at most");
        int given = mesh.Positions.Count;
        var box = Box3d.Empty;
        foreach (var p in mesh.Positions)
        {
            if (!(double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z))) throw Refuse("one of its points is not a number");
            box.Add(p);
        }
        double size = Math.Max(1, box.Diagonal);
        // Within this corners are one corner, and triangles lie in one plane; and this much a face of the kernel may
        // be off its surface at most (a tenth of it is kept to).
        double near = Math.Max(1e-6, 1e-6 * box.Diagonal), exact = 1e-7 * size;

        // ---- 1. corners and triangles ----
        var pts = new List<Vec3d>();
        var map = new int[given];
        var cells = new Dictionary<(long, long, long), List<int>>();
        long Cell(double v) => (long)Math.Floor(v / near);
        for (int i = 0; i < given; i++)
        {
            var p = mesh.Positions[i];
            long cx = Cell(p.X), cy = Cell(p.Y), cz = Cell(p.Z);
            int found = -1;
            for (long dx = -1; dx <= 1 && found < 0; dx++)
                for (long dy = -1; dy <= 1 && found < 0; dy++)
                    for (long dz = -1; dz <= 1 && found < 0; dz++)
                        if (cells.TryGetValue((cx + dx, cy + dy, cz + dz), out var there))
                            foreach (int u in there)
                                if (Math.Abs(pts[u].X - p.X) <= near && Math.Abs(pts[u].Y - p.Y) <= near && Math.Abs(pts[u].Z - p.Z) <= near) { found = u; break; }
            if (found < 0)
            {
                found = pts.Count;
                pts.Add(p);
                if (!cells.TryGetValue((cx, cy, cz), out var list)) cells[(cx, cy, cz)] = list = new List<int>(1);
                list.Add(found);
            }
            map[i] = found;
        }
        var tv = new List<int>();
        for (int t = 0; t + 2 < mesh.Indices.Count; t += 3)
        {
            int ia = mesh.Indices[t], ib = mesh.Indices[t + 1], ic = mesh.Indices[t + 2];
            if (ia < 0 || ia >= given || ib < 0 || ib >= given || ic < 0 || ic >= given) throw Refuse("a triangle names a point the mesh does not have");
            int a = map[ia], b = map[ib], c = map[ic];
            if (a == b || b == c || a == c) continue;
            if (Vec3d.Cross(pts[b] - pts[a], pts[c] - pts[a]).Length < near * near) continue;
            tv.Add(a); tv.Add(b); tv.Add(c);
        }
        int count = tv.Count / 3;
        if (count < 4) throw Refuse("its triangles have no area");

        // ---- 2. every edge between exactly two triangles ----
        static (int, int) Key(int a, int b) => a < b ? (a, b) : (b, a);
        var across = new Dictionary<(int, int), (int First, int Second, int Uses)>(3 * count / 2);
        for (int t = 0; t < count; t++)
            for (int k = 0; k < 3; k++)
            {
                var key = Key(tv[3 * t + k], tv[3 * t + (k + 1) % 3]);
                across.TryGetValue(key, out var e);
                across[key] = e.Uses == 0 ? (t, -1, 1) : e.Uses == 1 ? (e.First, t, 2) : (e.First, e.Second, e.Uses + 1);
            }
        int open = across.Values.Count(e => e.Uses == 1), crowded = across.Values.Count(e => e.Uses > 2);
        if (open > 0) throw Refuse($"it is not closed ({open} of its edges have a triangle on one side only)");
        if (crowded > 0) throw Refuse($"{crowded} of its edges have more than two triangles meeting in them");
        int Other(int t, int a, int b) { var e = across[Key(a, b)]; return e.First == t ? e.Second : e.First; }
        bool Runs(int t, int a, int b)
        {
            for (int k = 0; k < 3; k++) if (tv[3 * t + k] == a && tv[3 * t + (k + 1) % 3] == b) return true;
            return false;
        }

        // ---- 3. one way round, skin by skin; which skin is inside which ----
        var skin = new int[count];
        Array.Fill(skin, -1);
        var skins = new List<List<int>>();
        var stack = new Stack<int>();
        for (int seed = 0; seed < count; seed++)
        {
            if (skin[seed] >= 0) continue;
            var members = new List<int>();
            skin[seed] = skins.Count; stack.Push(seed);
            while (stack.Count > 0)
            {
                int t = stack.Pop();
                members.Add(t);
                for (int k = 0; k < 3; k++)
                {
                    int a = tv[3 * t + k], b = tv[3 * t + (k + 1) % 3], o = Other(t, a, b);
                    // Two triangles agree when the edge they share runs opposite ways in them.
                    bool same = Runs(o, a, b);
                    if (skin[o] >= 0) { if (same) throw Refuse("its triangles cannot be given one outside (the skin is twisted like a Möbius band)"); continue; }
                    if (same) (tv[3 * o + 1], tv[3 * o + 2]) = (tv[3 * o + 2], tv[3 * o + 1]);
                    skin[o] = skins.Count; stack.Push(o);
                }
            }
            skins.Add(members);
        }
        int n = skins.Count;
        var volume = new double[n]; var boxes = new Box3d[n];
        for (int s = 0; s < n; s++)
        {
            boxes[s] = Box3d.Empty;
            foreach (int t in skins[s])
            {
                Vec3d a = pts[tv[3 * t]], b = pts[tv[3 * t + 1]], c = pts[tv[3 * t + 2]];
                volume[s] += Vec3d.Dot(a - box.Center, Vec3d.Cross(b - box.Center, c - box.Center)) / 6;
                boxes[s].Add(a); boxes[s].Add(b); boxes[s].Add(c);
            }
        }
        // A skin is inside another when a point of it is: a ray from the point crosses the other an odd number of times.
        var depth = new int[n]; var inside = new List<int>[n];
        for (int s = 0; s < n; s++) inside[s] = new List<int>();
        if (n > 1)
            for (int s = 0; s < n; s++)
                for (int o = 0; o < n; o++)
                {
                    if (o == s || !(boxes[o].Min.X <= boxes[s].Min.X && boxes[o].Min.Y <= boxes[s].Min.Y && boxes[o].Min.Z <= boxes[s].Min.Z
                        && boxes[o].Max.X >= boxes[s].Max.X && boxes[o].Max.Y >= boxes[s].Max.Y && boxes[o].Max.Z >= boxes[s].Max.Z)) continue;
                    if (Within(pts[tv[3 * skins[s][0]]], skins[o], tv, pts, size)) { depth[s]++; inside[s].Add(o); }
                }
        for (int s = 0; s < n; s++)
        {
            // Outwards for the outside of a solid, into the hollow for the wall of one.
            if (volume[s] > 0 == (depth[s] % 2 == 0)) continue;
            foreach (int t in skins[s]) (tv[3 * t + 1], tv[3 * t + 2]) = (tv[3 * t + 2], tv[3 * t + 1]);
        }

        // (From here on no triangle is turned round any more: the triangle beyond each edge of each is looked up once.)
        var beyond = new int[3 * count];
        for (int t = 0; t < count; t++)
            for (int k = 0; k < 3; k++) beyond[3 * t + k] = Other(t, tv[3 * t + k], tv[3 * t + (k + 1) % 3]);

        // ---- 4. faces: triangles in one plane that hang together ----
        var normal = new Vec3d[count]; var area = new double[count];
        for (int t = 0; t < count; t++)
        {
            var c = Vec3d.Cross(pts[tv[3 * t + 1]] - pts[tv[3 * t]], pts[tv[3 * t + 2]] - pts[tv[3 * t]]);
            area[t] = c.Length / 2; normal[t] = c / c.Length;
        }
        var region = new int[count];
        Array.Fill(region, -1);
        var regions = new List<List<int>>();
        foreach (int seed in Enumerable.Range(0, count).OrderByDescending(t => area[t]))
        {
            if (region[seed] >= 0) continue;
            var members = new List<int>();
            Vec3d at = pts[tv[3 * seed]], facing = normal[seed];
            region[seed] = regions.Count; stack.Push(seed);
            while (stack.Count > 0)
            {
                int t = stack.Pop();
                members.Add(t);
                for (int k = 0; k < 3; k++)
                {
                    int o = beyond[3 * t + k];
                    if (region[o] >= 0 || Vec3d.Dot(normal[o], facing) < 0.5) continue;
                    bool flat = true;
                    for (int j = 0; j < 3 && flat; j++) flat = Math.Abs(Vec3d.Dot(pts[tv[3 * o + j]] - at, facing)) <= near;
                    if (!flat) continue;
                    region[o] = regions.Count; stack.Push(o);
                }
            }
            regions.Add(members);
        }

        // ---- 5. corners onto their planes ----
        // The plane of a face of several triangles: square to the faces' areas added up as vectors, through the
        // mean of its corners. A face of one triangle has none to hold its corners to.
        var planes = new List<(Vec3d N, double D)?>(regions.Count);
        for (int r = 0; r < regions.Count; r++) planes.Add(null);
        void Fit(int r)
        {
            if (regions[r].Count < 2) { planes[r] = null; return; }
            var sum = Vec3d.Zero;
            foreach (int t in regions[r]) sum += normal[t] * area[t];
            var facing = sum.Normalized();
            double offset = 0; int corners = 0;
            foreach (int t in regions[r]) for (int j = 0; j < 3; j++) { offset += Vec3d.Dot(pts[tv[3 * t + j]], facing); corners++; }
            planes[r] = (facing, offset / corners);
        }
        for (int r = 0; r < regions.Count; r++) Fit(r);
        var around = new List<int>[pts.Count];
        for (int t = 0; t < count; t++)
            for (int j = 0; j < 3; j++) (around[tv[3 * t + j]] ??= new List<int>(6)).Add(t);
        var moved = new Vec3d[pts.Count];
        var held = new List<int>(8); var holding = new List<(Vec3d N, double D)>(8);
        for (int round = 0; ; round++)
        {
            var apart = new HashSet<int>();
            for (int v = 0; v < pts.Count; v++)
            {
                moved[v] = pts[v];
                if (around[v] == null) continue;
                held.Clear(); holding.Clear();
                foreach (int t in around[v]) if (planes[region[t]] is { } plane && !held.Contains(region[t])) { held.Add(region[t]); holding.Add(plane); }
                if (held.Count == 0) continue;
                if (Onto(pts[v], holding, 0.05 * exact, 8 * near) is { } on) moved[v] = on;
                else foreach (int r in held) apart.Add(r);
            }
            if (apart.Count == 0) break;
            if (round > 50) throw Refuse("its corners could not be put on its faces");
            foreach (int r in apart)
            {
                // Taken apart: the first triangle keeps the face's place, each of the others becomes a face of its own.
                var members = regions[r];
                regions[r] = new List<int> { members[0] };
                planes[r] = null;
                for (int i = 1; i < members.Count; i++) { region[members[i]] = regions.Count; regions.Add(new List<int> { members[i] }); planes.Add(null); }
            }
        }
        for (int v = 0; v < pts.Count; v++) pts[v] = moved[v];

        // ---- 6. outlines, without the corners that are none ----
        // An edge of the mesh is an edge of the body when the faces on its two sides differ. A corner where just two
        // such edges meet lies on the outline between the same two faces; where those two edges run on in one straight
        // line it is left out.
        var edgesAt = new List<int>[pts.Count];
        foreach (var (key, e) in across)
        {
            if (region[e.First] == region[e.Second]) continue;
            var (a, b) = key;
            (edgesAt[a] ??= new List<int>(3)).Add(b); (edgesAt[b] ??= new List<int>(3)).Add(a);
        }
        var keep = new bool[pts.Count];
        for (int v = 0; v < pts.Count; v++) keep[v] = edgesAt[v] != null && edgesAt[v].Count != 2;
        double straight = 0.1 * exact;
        bool Straight(List<int> chain, int from, int to)
        {
            Vec3d a = pts[chain[from]], d = pts[chain[to]] - a;
            double l2 = d.LengthSquared;
            for (int i = from + 1; i < to; i++)
            {
                var w = pts[chain[i]] - a;
                double along = l2 > 0 ? Vec3d.Dot(w, d) / l2 : 0;
                // Between the two ends, and on the line.
                if (along <= 0 || along >= 1 || (w - d * along).Length > straight) return false;
            }
            return true;
        }
        var seen = new bool[pts.Count];
        void Thin(List<int> chain, bool ring)
        {
            // From one kept corner as far as the corners between stay on the straight line to the next.
            int anchor = 0;
            for (int i = 2; i < chain.Count; i++)
                if (!Straight(chain, anchor, i)) { keep[chain[i - 1]] = true; anchor = i - 1; }
            if (!ring) return;
            // A ring keeps three corners at least (and the one it was begun at).
            keep[chain[0]] = true;
            if (chain.Take(chain.Count - 1).Count(v => keep[v]) < 3) foreach (int v in chain) keep[v] = true;
        }
        for (int v = 0; v < pts.Count; v++)
        {
            if (edgesAt[v] == null || !keep[v] || edgesAt[v].Count == 2) continue;
            // From a true corner along each of its edges to the next true corner.
            foreach (int first in edgesAt[v])
            {
                if (seen[first] && edgesAt[first].Count == 2) continue;
                var chain = new List<int> { v };
                int before = v, cur = first;
                while (edgesAt[cur].Count == 2 && cur != v)
                {
                    seen[cur] = true; chain.Add(cur);
                    int next = edgesAt[cur][0] == before ? edgesAt[cur][1] : edgesAt[cur][0];
                    before = cur; cur = next;
                }
                chain.Add(cur);
                Thin(chain, ring: cur == v);
            }
        }
        for (int v = 0; v < pts.Count; v++)
        {
            // What is left: rings with no true corner in them (the rim between two faces that meet nowhere else).
            if (edgesAt[v] == null || edgesAt[v].Count != 2 || seen[v]) continue;
            var chain = new List<int> { v };
            int before = v, cur = edgesAt[v][0];
            seen[v] = true;
            while (cur != v)
            {
                seen[cur] = true; chain.Add(cur);
                int next = edgesAt[cur][0] == before ? edgesAt[cur][1] : edgesAt[cur][0];
                before = cur; cur = next;
            }
            chain.Add(v);
            Thin(chain, ring: true);
        }

        // Walking a face's outline: along each triangle edge that has another face beyond it, with the face on the
        // left, and at its end on round that corner through the face's own triangles to the next such edge.
        var walked = new bool[3 * count];
        var outlines = new List<List<int>>[regions.Count];
        for (int r = 0; r < regions.Count; r++)
        {
            outlines[r] = new List<List<int>>();
            foreach (int start in regions[r])
                for (int k0 = 0; k0 < 3; k0++)
                {
                    if (walked[3 * start + k0] || region[beyond[3 * start + k0]] == r) continue;
                    var loop = new List<int>();
                    int t = start, k = k0;
                    do
                    {
                        walked[3 * t + k] = true;
                        loop.Add(tv[3 * t + k]);
                        // The next edge of this triangle starts at the corner just reached; while the triangle beyond
                        // it is the face's own, the walk goes on into that one, to its edge that starts at the corner.
                        k = (k + 1) % 3;
                        for (int guard = 0; ; guard++)
                        {
                            int a = tv[3 * t + k], o = beyond[3 * t + k];
                            if (region[o] != r) break;
                            if (guard > count) throw Refuse("the outline of one of its faces does not close");
                            t = o;
                            k = 0;
                            while (tv[3 * t + k] != a) k++;
                        }
                    } while (t != start || k != k0);
                    outlines[r].Add(loop);
                }
        }
        // An outline left with fewer than three corners keeps all it had (and so does the outline beyond it, which
        // shares them).
        for (bool again = true; again;)
        {
            again = false;
            foreach (var loops in outlines)
                foreach (var loop in loops)
                    if (loop.Count(v => keep[v]) < 3 && loop.Any(v => !keep[v])) { foreach (int v in loop) keep[v] = true; again = true; }
        }

        // ---- the body ----
        var corner = new Vertex?[pts.Count];
        Vertex Corner(int v) => corner[v] ??= new Vertex(pts[v]);
        // One edge for each stretch between two kept corners, named by the mesh edge it starts with at its lower end.
        var edges = new Dictionary<(int, int), Edge>();
        var faces = new List<Face>[n];
        for (int s = 0; s < n; s++) faces[s] = new List<Face>();
        for (int r = 0; r < regions.Count; r++)
        {
            var rings = new List<List<(Edge, bool)>>();
            foreach (var loop in outlines[r])
            {
                int m = loop.Count, first = loop.FindIndex(v => keep[v]);
                var ring = new List<(Edge, bool)>();
                for (int i = 0; i < m;)
                {
                    // From the kept corner at first + i to the next kept one.
                    int a = loop[(first + i) % m], second = loop[(first + i + 1) % m], j = i + 1;
                    while (!keep[loop[(first + j) % m]]) j++;
                    int b = loop[(first + j) % m], last = loop[(first + j - 1 + m) % m];
                    var name = a < b ? Key(a, second) : Key(b, last);
                    if (!edges.TryGetValue(name, out var edge)) edges[name] = edge = a < b ? Make.Line(Corner(a), Corner(b)) : Make.Line(Corner(b), Corner(a));
                    ring.Add((edge, a < b));
                    i = j;
                }
                if (ring.Count < 3) throw Refuse("one of its faces has an outline of fewer than three sides");
                rings.Add(ring);
            }
            // The face's plane: the fitted one, or the plane of the one triangle's three corners.
            int t0 = regions[r][0];
            Vec3d facing, origin = pts[tv[3 * t0]];
            if (planes[r] is { } plane) { facing = plane.N; origin -= facing * (Vec3d.Dot(origin, facing) - plane.D); }
            else
            {
                var c = Vec3d.Cross(pts[tv[3 * t0 + 1]] - origin, pts[tv[3 * t0 + 2]] - origin);
                if (!(c.Length > 0)) throw Refuse("one of its triangles has no area");
                facing = c.Normalized();
            }
            faces[skin[t0]].Add(Make.Planar(Make.Plane(origin, facing, facing.AnyPerpendicular()), true, rings));
        }
        // A solid for each skin that is an outside, with the walls of the hollows that lie directly in it.
        var solids = new List<Solid>();
        for (int s = 0; s < n; s++)
        {
            if (depth[s] % 2 != 0) continue;
            var all = new List<Face>(faces[s]);
            for (int h = 0; h < n; h++)
                if (depth[h] == depth[s] + 1 && inside[h].Contains(s)) all.AddRange(faces[h]);
            solids.Add(new Solid(all));
        }
        return solids;
    }

    /// <summary>
    /// The point nearest to p on all the planes given, or null when there is none within <paramref name="reach"/> of p
    /// that is on every one of them to within <paramref name="exact"/>.
    /// </summary>
    private static Vec3d? Onto(Vec3d p, List<(Vec3d N, double D)> planes, double exact, double reach)
    {
        // The planes that fix the point: the first, the one that stands most squarely to it, and the one that stands
        // most squarely to both. (Planes that are one plane twice over, or three that share a line, add nothing.)
        var a = planes[0];
        Vec3d q;
        int second = -1; double most = 1e-9;
        for (int i = 1; i < planes.Count; i++) { double c = Vec3d.Cross(a.N, planes[i].N).Length; if (c > most) { most = c; second = i; } }
        double ra = a.D - Vec3d.Dot(a.N, p);
        if (second < 0) q = p + a.N * ra;
        else
        {
            var b = planes[second];
            double rb = b.D - Vec3d.Dot(b.N, p);
            int third = -1; most = 1e-9;
            var line = Vec3d.Cross(a.N, b.N);
            for (int i = 1; i < planes.Count; i++) { if (i == second) continue; double c = Math.Abs(Vec3d.Dot(line, planes[i].N)); if (c > most) { most = c; third = i; } }
            // The least move onto both planes is a sum of their two normals.
            double ab = Vec3d.Dot(a.N, b.N), det = 1 - ab * ab;
            q = p + a.N * ((ra - ab * rb) / det) + b.N * ((rb - ab * ra) / det);
            if (third >= 0)
            {
                // And along the line the two planes share, onto the third.
                var c = planes[third];
                q += line * ((c.D - Vec3d.Dot(c.N, q)) / Vec3d.Dot(c.N, line));
            }
        }
        if (Vec3d.Distance(p, q) > reach) return null;
        foreach (var (normal, offset) in planes) if (Math.Abs(Vec3d.Dot(normal, q) - offset) > exact) return null;
        return q;
    }

    /// <summary>Whether a point is inside a closed skin of triangles: a ray from it crosses the skin an odd number of times.</summary>
    private static bool Within(Vec3d p, List<int> skin, List<int> tv, List<Vec3d> pts, double size)
    {
        var directions = new[] { new Vec3d(0.5377, 0.2912, 0.7911), new Vec3d(-0.3127, 0.8344, 0.4539), new Vec3d(0.7216, -0.6101, 0.3271), new Vec3d(-0.2203, -0.4418, 0.8696), new Vec3d(0.1234, 0.9741, -0.1893) };
        foreach (var raw in directions)
        {
            var dir = raw.Normalized();
            int crossings = 0; bool sure = true;
            foreach (int t in skin)
            {
                // Möller and Trumbore's test. A ray that passes within a hair of an edge or runs along the triangle
                // cannot be counted, and another direction is taken.
                Vec3d a = pts[tv[3 * t]], e1 = pts[tv[3 * t + 1]] - a, e2 = pts[tv[3 * t + 2]] - a;
                var h = Vec3d.Cross(dir, e2);
                double det = Vec3d.Dot(e1, h);
                if (Math.Abs(det) < 1e-12 * e1.Length * e2.Length) { if (Math.Abs(Vec3d.Dot(p - a, Vec3d.Cross(e1, e2).Normalized())) < 1e-9 * size) { sure = false; break; } continue; }
                var s = p - a;
                double u = Vec3d.Dot(s, h) / det;
                var q = Vec3d.Cross(s, e1);
                double v = Vec3d.Dot(dir, q) / det, w = Vec3d.Dot(e2, q) / det;
                if (u < -1e-9 || v < -1e-9 || u + v > 1 + 1e-9 || w < -1e-9 * size) continue;
                if (u < 1e-9 || v < 1e-9 || u + v > 1 - 1e-9 || w < 1e-9 * size) { sure = false; break; }
                crossings++;
            }
            if (sure) return crossings % 2 == 1;
        }
        throw Refuse("it could not be told which of its closed skins lies inside which");
    }
}
