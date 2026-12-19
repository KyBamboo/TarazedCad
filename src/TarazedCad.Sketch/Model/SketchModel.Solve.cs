using System.Diagnostics;
using TarazedCad.Mathematics;

namespace TarazedCad.Sketching;

public sealed partial class SketchModel
{
    // Last successful status, valid while the model version and the geometry hash are unchanged (moving points with
    // MoveTo or by solving does not call Touch, so the version alone would miss it, hence the hash).
    private sealed record AnalysisCache(int Version, long Hash, SolveResult Result);
    private AnalysisCache? _analysisCache;

    /// <summary>
    /// Solves the sketch in place. <paramref name="evaluate"/> returns the value of a driving dimension in base units
    /// (mm, radians; Diameter → diameter); when null, simple "number [unit]" expressions are parsed and anything else
    /// keeps its stored value. Conflicting constraints are isolated (the newest one of each conflicting set is ignored)
    /// so the rest of the sketch still solves; see <see cref="SolveResult"/>.
    /// </summary>
    public SolveResult Solve(Func<SkConstraint, double>? evaluate = null) => SolveCore(evaluate, null, null);

    /// <summary>
    /// Drags an entity from <paramref name="from"/> to <paramref name="to"/> (sketch coordinates) and re-solves, moving other
    /// geometry as little as possible. Points follow the cursor delta; lines, ellipses and splines translate; circle and arc
    /// edges change the radius (dragging near the centre moves the circle). Fixed geometry does not move. If the solve
    /// fails the sketch is left unchanged.
    /// </summary>
    public SolveResult Drag(int id, Vec2d from, Vec2d to, Func<SkConstraint, double>? evaluate = null)
    {
        // The dragged geometry is first moved to where the cursor wants it, then the solve is run with those
        // parameters marked as dragged (small column scale), so the solver bends everything else before them.
        var delta = to - from;
        var pts = new HashSet<int>(); var rads = new HashSet<int>();
        var snapshot = Snapshot();
        void Move(int pid, Vec2d d)
        {
            var p = Point(pid);
            if (p.Fixed || p.IsReference) return;
            if (pts.Add(pid)) p.MoveTo(p.Position + d);
        }
        if (TryPoint(id) is { } pt) Move(pt.Id, delta);
        else if (TryCurve(id) is { } cv)
        {
            if (cv.IsReference) return AnalyzeStatus();
            switch (cv.Type)
            {
                // Grabbed within 35 % of the radius from the centre: move the whole circle; otherwise the edge follows
                // the cursor (new radius = cursor distance from the centre).
                case SkCurveType.Circle:
                    {
                        var c = Pos(cv.PointIds[0]);
                        if (Vec2d.Distance(from, c) < 0.35 * cv.Radius) Move(cv.PointIds[0], delta);
                        else { var r = Vec2d.Distance(to, c); if (r > 1e-9) { cv.Radius = r; rads.Add(cv.Id); } }
                        break;
                    }
                case SkCurveType.Arc:
                    {
                        var c = Pos(cv.PointIds[0]);
                        var r0 = CurveRadius(cv);
                        if (Vec2d.Distance(from, c) < 0.35 * r0) { foreach (var p in cv.PointIds) Move(p, delta); break; }
                        // An arc has no radius parameter: push its start and end points radially to the new radius.
                        var r = Vec2d.Distance(to, c);
                        if (r <= 1e-9) break;
                        foreach (var p in cv.PointIds.Skip(1))
                        {
                            var q = Point(p);
                            if (q.Fixed || q.IsReference) continue;
                            var dir = (q.Position - c).Normalized();
                            pts.Add(p); q.MoveTo(c + dir * r);
                        }
                        break;
                    }
                default:
                    foreach (var p in cv.PointIds.Distinct()) Move(p, delta);
                    break;
            }
        }
        else return AnalyzeStatus();

        var res = SolveCore(evaluate, pts, rads);
        if (res.Status == SolveStatus.Failed) Restore(snapshot);
        return res;
    }

    private (Dictionary<int, Vec2d> Points, Dictionary<int, (double R, double Minor)> Curves) Snapshot() =>
        (Points.ToDictionary(p => p.Id, p => p.Position), Curves.ToDictionary(c => c.Id, c => (c.Radius, c.MinorRadius)));

    private void Restore((Dictionary<int, Vec2d> Points, Dictionary<int, (double R, double Minor)> Curves) s)
    {
        foreach (var p in Points) if (s.Points.TryGetValue(p.Id, out var v)) p.MoveTo(v);
        foreach (var c in Curves) if (s.Curves.TryGetValue(c.Id, out var v)) { c.Radius = v.R; c.MinorRadius = v.Minor; }
    }

    /// <summary>
    /// Degrees of freedom and fully constrained entities at the current geometry without moving anything (cached until the
    /// sketch or its geometry changes).
    /// </summary>
    public SolveResult AnalyzeStatus()
    {
        var hash = GeometryHash();
        if (_analysisCache is { } c && c.Version == _version && c.Hash == hash) return c.Result;
        var sw = Stopwatch.StartNew();
        var sys = SolverSystem.Build(this, new BuildOptions());
        var res = new SolveResult();
        res.InvalidDimensions.AddRange(sys.InvalidDimensions);
        var comps = DenseSolver.Components(sys, sys.Eqs, out var constEqs);
        double maxRes = 0;
        var grad = new double[Math.Max(1, DenseSolver.MaxSlots(sys.Eqs))];
        foreach (var e in sys.Eqs) maxRes = Math.Max(maxRes, Math.Abs(e.Eval(sys.Val, sys.Free, grad)));
        Analyze(sys, comps, res);
        res.Residual = maxRes;
        // No solve happens here, so the geometry is accepted as satisfied up to 1000 × the solve tolerance.
        res.Status = maxRes > sys.Tol * 1e3 ? SolveStatus.Failed : res.DegreesOfFreedom == 0 ? SolveStatus.Solved : SolveStatus.UnderConstrained;
        res.ElapsedMs = sw.Elapsed.TotalMilliseconds;
        _analysisCache = new AnalysisCache(_version, hash, res);
        return res;
    }

    /// <summary>
    /// True when adding the constraint would over-constrain the sketch: its equations are (numerically) implied by the
    /// existing constraints at the current geometry. Use it to add a dimension as a driven (reference) dimension instead,
    /// as Fusion does. Invalid reference combinations return false (AddConstraint reports those).
    /// </summary>
    public bool WouldOverConstrain(SkConstraintType type, params int[] refs)
    {
        List<int> norm;
        try { norm = ConstraintRules.Normalize(this, type, refs); }
        catch (ArgumentException) { return false; }
        if (type == SkConstraintType.Fix) return false;
        var extra = new SkConstraint { Id = int.MaxValue, Type = type, Refs = norm };
        extra.Sense = ConstraintRules.InitialSense(this, extra);
        if (extra.IsDimension)
        {
            extra.Value = MeasureDimension(extra);
            if (!(extra.Value > 0) && type != SkConstraintType.Angle) return false;
        }
        // The candidate is built into the system under the id int.MaxValue. It over-constrains when one of its
        // equations touches no free parameter at all, or when, placed after all existing rows, one of its rows is a
        // linear combination of the rows before it (no new information at the current geometry).
        var sys = SolverSystem.Build(this, new BuildOptions { Extra = extra });
        var extraEqs = sys.Eqs.Where(e => e.Cons == int.MaxValue).ToList();
        if (extraEqs.Count == 0) return false;
        var comps = DenseSolver.Components(sys, sys.Eqs, out var constEqs);
        if (extraEqs.Any(constEqs.Contains)) return true;
        foreach (var comp in comps)
        {
            var mine = comp.Eqs.Where(e => e.Cons == int.MaxValue).ToList();
            if (mine.Count == 0) continue;
            var ordered = comp.Eqs.Where(e => e.Cons != int.MaxValue).Concat(mine).ToList();
            int firstExtra = ordered.Count - mine.Count;
            foreach (var d in DenseSolver.Dependencies(sys, ordered, comp.Vars))
                if (d.Row >= firstExtra) return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ core

    /// <summary>
    /// The full solve with conflict isolation. Per independent component:
    /// <list type="number">
    /// <item>Levenberg–Marquardt on all equations; done if it converges.</item>
    /// <item>Otherwise look for structurally redundant rows (rows linearly implied
    /// by older rows); ignore the constraint owning each such newest row and solve
    /// again. Ignored constraints still violated afterwards are conflicts.</item>
    /// <item>Otherwise the conflict is between independent equations (e.g. a triangle 1, 1, 10): ignore constraints
    /// newest first, one at a time (at most 40), until the rest solves; then try to put back each of them except the
    /// last, oldest first, keeping it if the solve still converges. What remains ignored is the conflict set.</item>
    /// <item>If nothing helps, take the least-squares compromise over all equations and report Failed.</item>
    /// </list>
    /// Equations with no free parameter are only checked. Afterwards the geometry is written back to the model and the
    /// degrees of freedom are counted over the equations still enforced.
    /// </summary>
    internal SolveResult SolveCore(Func<SkConstraint, double>? eval, HashSet<int>? draggedPoints, HashSet<int>? draggedRadii)
    {
        var sw = Stopwatch.StartNew();
        var res = new SolveResult();
        var sys = SolverSystem.Build(this, new BuildOptions { Eval = eval, DraggedPoints = draggedPoints, DraggedRadii = draggedRadii });
        res.InvalidDimensions.AddRange(sys.InvalidDimensions);
        var conflicts = new HashSet<int>();
        var dropped = new HashSet<int>();
        bool redundant = false, inconsistent = false, failed = false;
        var grad = new double[Math.Max(1, DenseSolver.MaxSlots(sys.Eqs))];

        // Constraints entirely between constant geometry cannot be satisfied by moving anything: a violated one (beyond
        // 10 × tolerance) is a conflict.
        var comps = DenseSolver.Components(sys, sys.Eqs, out var constEqs);
        foreach (var e in constEqs)
        {
            if (e.Cons < 0) continue;
            if (Math.Abs(e.Eval(sys.Val, sys.Free, grad)) > sys.Tol * 10) { conflicts.Add(e.Cons); dropped.Add(e.Cons); redundant = true; }
        }

        foreach (var comp in comps)
        {
            // Every retry starts again from the geometry as it was before this component was touched.
            var x0 = comp.Vars.Select(v => sys.Val[v]).ToArray();
            void Reset() { for (int j = 0; j < comp.Vars.Length; j++) sys.Val[comp.Vars[j]] = x0[j]; }
            List<SolverEq> Without(HashSet<int> drop) => comp.Eqs.Where(e => e.Cons < 0 || !drop.Contains(e.Cons)).ToList();

            var r = DenseSolver.Solve(sys, comp.Eqs, comp.Vars);
            res.Iterations += r.Iterations;
            if (r.Converged) continue;

            // 1. Structurally redundant constraints (rows implied by earlier rows): ignore the newest of each set.
            Reset();
            // Implicit curve equations first, then constraints by id (oldest first): Dependencies flags the later row
            // of a dependent set, so the newest constraint is the one ignored. depSets[c] collects the constraints
            // whose rows it depends on, reported together with it as one conflicting set.
            var ordered = comp.Eqs.OrderBy(e => e.Cons < 0 ? -1 : e.Cons).ToList();
            var deps = DenseSolver.Dependencies(sys, ordered, comp.Vars);
            var depCons = new HashSet<int>();
            var depSets = new Dictionary<int, HashSet<int>>();
            foreach (var d in deps)
            {
                var cons = ordered[d.Row].Cons;
                if (cons < 0) continue;
                depCons.Add(cons);
                if (!depSets.TryGetValue(cons, out var set)) depSets[cons] = set = new HashSet<int>();
                foreach (var row in d.Contributors) if (ordered[row].Cons >= 0) set.Add(ordered[row].Cons);
            }
            if (depCons.Count > 0)
            {
                var eqs = Without(depCons);
                r = DenseSolver.Solve(sys, eqs, comp.Vars);
                res.Iterations += r.Iterations;
                if (r.Converged)
                {
                    foreach (var c in depCons)
                    {
                        double worst = 0;
                        foreach (var e in comp.Eqs) if (e.Cons == c) worst = Math.Max(worst, Math.Abs(e.Eval(sys.Val, sys.Free, grad)));
                        if (worst <= sys.Tol * 10) continue; // redundant but consistent: harmless
                        redundant = true;
                        dropped.Add(c);
                        conflicts.Add(c);
                        foreach (var o in depSets[c]) conflicts.Add(o);
                    }
                    continue;
                }
            }

            // 2. Independent but unsatisfiable: ignore the newest constraints until the rest solves, then put back
            //    every one that is not needed.
            var drop = new HashSet<int>(depCons);
            var candidates = comp.Eqs.Where(e => e.Cons >= 0 && !depCons.Contains(e.Cons)).Select(e => e.Cons).Distinct().OrderByDescending(c => c).ToList();
            var tried = new List<int>();
            bool ok = false;
            foreach (var c in candidates.Take(40))
            {
                drop.Add(c); tried.Add(c);
                Reset();
                r = DenseSolver.Solve(sys, Without(drop), comp.Vars);
                res.Iterations += r.Iterations;
                if (r.Converged) { ok = true; break; }
            }
            if (ok)
            {
                // Minimise: try re-adding all but the last dropped constraint, oldest first.
                foreach (var c in tried.Take(tried.Count - 1).OrderBy(c => c))
                {
                    drop.Remove(c);
                    Reset();
                    r = DenseSolver.Solve(sys, Without(drop), comp.Vars);
                    res.Iterations += r.Iterations;
                    if (!r.Converged) drop.Add(c);
                }
                Reset();
                r = DenseSolver.Solve(sys, Without(drop), comp.Vars);
                // Redundant-but-consistent constraints are not conflicts.
                foreach (var c in drop)
                {
                    double worst = 0;
                    foreach (var e in comp.Eqs) if (e.Cons == c) worst = Math.Max(worst, Math.Abs(e.Eval(sys.Val, sys.Free, grad)));
                    if (worst <= sys.Tol * 10) continue;
                    dropped.Add(c); conflicts.Add(c);
                    if (depCons.Contains(c)) { redundant = true; foreach (var o in depSets[c]) conflicts.Add(o); }
                    else inconsistent = true;
                }
            }
            else
            {
                // Give up: least-squares compromise over everything.
                failed = true;
                Reset();
                r = DenseSolver.Solve(sys, comp.Eqs, comp.Vars);
            }
        }

        // Copy solved values into the model, then refresh dimension values (driving: evaluated; driven: re-measured).
        WriteBack(sys);
        UpdateDimensionValues(sys);

        // Residual and DOF over the enforced equations.
        var enforced = sys.Eqs.Where(e => e.Cons < 0 || !dropped.Contains(e.Cons)).ToList();
        double maxRes = 0;
        foreach (var e in enforced) maxRes = Math.Max(maxRes, Math.Abs(e.Eval(sys.Val, sys.Free, grad)));
        res.Residual = maxRes;
        var enforcedComps = DenseSolver.Components(sys, enforced, out _);
        Analyze(sys, enforcedComps, res);
        res.ConflictingConstraints = conflicts.OrderBy(c => c).ToList();
        if (failed) res.Status = SolveStatus.Failed;
        else if (conflicts.Count > 0) res.Status = redundant ? SolveStatus.OverConstrained : SolveStatus.Inconsistent;
        else res.Status = res.DegreesOfFreedom == 0 ? SolveStatus.Solved : SolveStatus.UnderConstrained;
        _ = inconsistent;
        res.ElapsedMs = sw.Elapsed.TotalMilliseconds;
        if (conflicts.Count == 0 && !failed) _analysisCache = new AnalysisCache(_version, GeometryHash(), res);
        else _analysisCache = null;
        return res;
    }

    /// <summary>DOF and fully constrained entities from the rank of each component's Jacobian.</summary>
    /// <remarks>
    /// Degrees of freedom = Σ over components (unknowns − Jacobian rank), plus every free parameter that no equation
    /// touches (an unconstrained point adds 2, a free circle 3). This is a local, first-order count at the current
    /// geometry. An entity is fully constrained when all its point coordinates and its radius parameter are determined.
    /// </remarks>
    private void Analyze(SolverSystem sys, List<SolverComponent> comps, SolveResult res)
    {
        var determined = new bool[sys.ParamCount];
        int dof = 0;
        var inComp = new bool[sys.ParamCount];
        foreach (var comp in comps)
        {
            var (rank, det) = DenseSolver.Rank(sys, comp.Eqs, comp.Vars);
            dof += comp.Vars.Length - rank;
            for (int j = 0; j < comp.Vars.Length; j++) { determined[comp.Vars[j]] = det[j]; inComp[comp.Vars[j]] = true; }
        }
        for (int p = 0; p < sys.ParamCount; p++)
        {
            if (!sys.Free[p]) { determined[p] = true; continue; }
            if (!inComp[p]) dof++;
        }
        res.DegreesOfFreedom = dof;
        var full = new HashSet<int>();
        bool PointDone(int pid) => sys.PointParams.TryGetValue(pid, out var pp) && determined[pp.X] && determined[pp.Y];
        foreach (var p in Points) if (PointDone(p.Id)) full.Add(p.Id);
        foreach (var c in Curves)
        {
            bool ok = c.PointIds.All(PointDone);
            if (ok && sys.RadiusParams.TryGetValue(c.Id, out var rp)) ok = determined[rp];
            if (ok) full.Add(c.Id);
        }
        res.FullyConstrainedEntities = full;
    }

    private void WriteBack(SolverSystem sys)
    {
        foreach (var p in Points)
        {
            if (!sys.PointParams.TryGetValue(p.Id, out var pp) || !sys.Free[pp.X]) continue;
            p.X = sys.Val[pp.X]; p.Y = sys.Val[pp.Y];
        }
        foreach (var c in Curves)
        {
            if (sys.RadiusParams.TryGetValue(c.Id, out var rp))
            {
                if (c.Type == SkCurveType.Circle) c.Radius = sys.Val[rp];
                else if (c.Type == SkCurveType.Ellipse) c.MinorRadius = sys.Val[rp];
            }
            try
            {
                if (c.Type == SkCurveType.Arc) c.Radius = CurveRadius(c);
                else if (c.Type == SkCurveType.Ellipse) c.Radius = EllipseMajorRadius(c);
            }
            catch (KeyNotFoundException) { }
        }
    }

    private void UpdateDimensionValues(SolverSystem sys)
    {
        foreach (var c in Constraints)
        {
            if (!c.IsDimension) continue;
            if (c.Driving && sys.DrivingValues.TryGetValue(c.Id, out var v)) { c.Value = v; continue; }
            try { c.Value = MeasureDimension(c); }
            catch (Exception e) when (e is KeyNotFoundException or ArgumentException or InvalidOperationException) { }
        }
    }

    /// <summary>
    /// Hash of everything the status depends on: point positions (exact bit patterns) and fixed flags, radii, and the
    /// constraints' ids, driving flags, expressions and reference counts.
    /// </summary>
    private long GeometryHash()
    {
        unchecked
        {
            long h = 17;
            foreach (var p in Points) { h = h * 31 + p.Id; h = h * 31 + BitConverter.DoubleToInt64Bits(p.X); h = h * 31 + BitConverter.DoubleToInt64Bits(p.Y); h = h * 31 + (p.Fixed ? 1 : 0); }
            foreach (var c in Curves) { h = h * 31 + c.Id; h = h * 31 + BitConverter.DoubleToInt64Bits(c.Radius); h = h * 31 + BitConverter.DoubleToInt64Bits(c.MinorRadius); }
            foreach (var c in Constraints) { h = h * 31 + c.Id; h = h * 31 + (c.Driving ? 1 : 0); h = h * 31 + (c.Expression?.GetHashCode() ?? 0); h = h * 31 + c.Refs.Count; }
            return h;
        }
    }
}
