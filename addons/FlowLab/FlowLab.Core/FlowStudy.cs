namespace TarazedCad.Flow;

/// <summary>Makes a setup ready to run: sizes the grid, fills it from the meshes, checks it, scales the units.</summary>
public static class FlowStudy
{
    /// <summary>Above this share of the speed of sound the fluid squeezes and this solver no longer applies.</summary>
    public const double MachLimit = 0.3;
    /// <summary>The highest relaxation time allowed (very slow or thick flow lowers the lattice speed to stay under it).</summary>
    private const double TauCap = 1.4;
    /// <summary>
    /// Below this relaxation time the regularized collision is used: TRT's odd parts take ever longer to relax as the
    /// viscosity goes to nothing, and on the sphere at Reynolds 10 000 (0.50017) it broke down within 440 steps.
    /// </summary>
    public const double RegularizedBelow = 0.51;
    /// <summary>
    /// From this relaxation time up the eddy viscosity is Vreman's (nothing in smooth shear or at walls); below it,
    /// Smagorinsky's, which the run needs to stay up. Measured on a straight channel 10 cells across (smooth flow):
    /// Vreman at tau 0.515 (Re 100) is exact to 0.5 % where Smagorinsky is 6 % high, but at tau 0.51 and below (Re 150
    /// and up) it broke down within 1000 steps, even with TRT's odd time held at 1 or 2.
    /// </summary>
    public const double VremanFrom = 0.515;

    /// <summary>
    /// The lowest relaxation time used. Nearer 0.5 the regularized collision leaves a grid-sized speckle in calm
    /// fluid that no eddy viscosity sees (the sphere at Reynolds 100 000, tau 0.500017: dots across the flow beside
    /// the wake); at 0.5005 it is faint, at 0.502 gone but the drag 13 % higher. The fluid is then worked out as if a
    /// little thicker: the notes give the Reynolds number that amounts to.
    /// </summary>
    public const double TauFloor = 0.5005;

    /// <summary>The strongest pull of the absorbing layers toward the oncoming stream, per step (at the tunnel's sides).</summary>
    public static double AbsorbTop { get; set; } = 0.02;

    // ------------------------------------------------------------------ wind tunnel

    public static FlowCase Prepare(WindTunnelSetup setup)
    {
        if (setup.Meshes.Count == 0) throw new FlowRefusal("There is nothing to put in the tunnel.");
        if (!(setup.Speed > 0)) throw new FlowRefusal("The speed must be more than 0.");
        CheckMach(setup.Fluid, setup.Speed);
        int a = setup.Direction.Index(), sign = setup.Direction.Sign();
        int up = setup.Up.Index();
        if (up == a) throw new FlowRefusal("Up must be across the flow, not along it.");
        foreach (var s in setup.Symmetry)
            if (s.Index() == a) throw new FlowRefusal("A mirror plane cannot be across the flow.");

        var (bmin, bmax) = FlowMesh.Bounds(setup.Meshes);
        var ext = new double[3];
        for (int k = 0; k < 3; k++) ext[k] = bmax[k] - bmin[k];
        int b = (a + 1) % 3, c = (a + 2) % 3;
        double across = Math.Max(ext[b], ext[c]);
        if (!(across > 0) || !(ext[a] > 0)) throw new FlowRefusal("The design has no size across the flow.");
        double room = Math.Max(across, ext[a] / 2);

        var lo = new double[3]; var hi = new double[3];
        for (int k = 0; k < 3; k++)
        {
            if (k == a)
            {
                lo[k] = bmin[k] - (sign > 0 ? setup.Ahead : setup.Behind) * room;
                hi[k] = bmax[k] + (sign > 0 ? setup.Behind : setup.Ahead) * room;
            }
            else { lo[k] = bmin[k] - setup.Beside * room; hi[k] = bmax[k] + setup.Beside * room; }
        }
        var mirrored = new bool[6];
        var factor = new double[] { 1, 1, 1 };
        double areaFactor = 1, volumeFactor = 1;
        foreach (var s in setup.Symmetry.Distinct())
        {
            int k = s.Index();
            double mid = (bmin[k] + bmax[k]) / 2;
            if (s.Sign() > 0) hi[k] = mid; else lo[k] = mid;
            mirrored[(int)s.Side()] = true;
            for (int j = 0; j < 3; j++) factor[j] = j == k ? 0 : factor[j] * 2;
            areaFactor *= 2; volumeFactor *= 2;
        }

        int budget = setup.CellBudget ?? FlowAxes.Cells(setup.Resolution);
        double volume = (hi[0] - lo[0]) * (hi[1] - lo[1]) * (hi[2] - lo[2]);
        double dx = Math.Cbrt(volume / budget);
        var dims = new int[3]; var origin = new double[3];
        for (int k = 0; k < 3; k++)
        {
            dims[k] = Math.Max(3, (int)Math.Ceiling((hi[k] - lo[k]) / dx - 1e-9));
            double spare = dims[k] * dx - (hi[k] - lo[k]);
            // A mirror plane stays exactly on the side of the grid; otherwise the spare is shared.
            bool loMirror = mirrored[2 * k], hiMirror = mirrored[2 * k + 1];
            origin[k] = loMirror ? lo[k] : hiMirror ? hi[k] - dims[k] * dx : lo[k] - spare / 2;
        }

        double acrossCells = across / dx;
        if (acrossCells < 6)
            throw new FlowRefusal($"At this resolution the design is only {acrossCells:0.#} cells across; it needs at least 6. Use a finer resolution.");

        var grid = new FlowGrid(dims[0], dims[1], dims[2], origin[0], origin[1], origin[2], dx);
        Voxelizer.Fill(grid, setup.Meshes);
        int solid = grid.SolidCount();
        if (solid == 0) throw new FlowRefusal("No part of the design is thick enough to fill a cell at this resolution.");
        Voxelizer.WallHits(grid, setup.Meshes);

        for (int s = 0; s < 6; s++) grid.SetSide((GridSide)s, FaceKind.Slip);
        var inletSide = (GridSide)(2 * a + (sign > 0 ? 0 : 1));
        var outletSide = (GridSide)(2 * a + (sign > 0 ? 1 : 0));
        grid.SetSide(inletSide, FaceKind.Inlet);
        grid.SetSide(outletSide, FaceKind.Outlet);

        // Units: the lattice speed is chosen; the cell and the speed then fix the step and the lattice viscosity.
        double refLength = setup.ReferenceLength ?? across;
        double u = setup.LatticeSpeed;
        double cellM = dx / 1000;
        double nuLattice = setup.Fluid.KinematicViscosity * u / (setup.Speed * cellM);
        if (3 * nuLattice + 0.5 > TauCap) { u *= (TauCap - 0.5) / (3 * nuLattice); nuLattice = (TauCap - 0.5) / 3; }
        var settings = new SolverSettings
        {
            Tau0 = 3 * nuLattice + 0.5,
            InletX = a == 0 ? sign * u : 0, InletY = a == 1 ? sign * u : 0, InletZ = a == 2 ? sign * u : 0,
        };
        // Thick layers (sponges): over the last 60 % of the room behind, eddies die before the outlet; over the outer
        // half of the room ahead and beside, where the fluid moves evenly, pressure waves from the start wear down.
        var sponges = new float[3][];
        var absorb = new float[3][];
        for (int k = 0; k < 3; k++)
        {
            int len = dims[k];
            int lowBody = (int)Math.Floor((bmin[k] - origin[k]) / dx), highBody = (int)Math.Ceiling((bmax[k] - origin[k]) / dx);
            var sp = new float[len];
            var ab = new float[len];
            void Ramp(float[] into, int from, int to, double top)
            {
                if (from == to) return;
                for (int c = 0; c < len; c++)
                {
                    double t = (c - from) / (double)(to - from);
                    if (t > 0) into[c] = (float)Math.Max(into[c], top * Math.Min(1, t) * Math.Min(1, t));
                }
            }
            if (k == a)
            {
                int start = sign > 0 ? lowBody : highBody, end = sign > 0 ? highBody : lowBody;
                int inletCell = sign > 0 ? 0 : len - 1, outletCell = sign > 0 ? len - 1 : 0;
                Ramp(sp, end + (int)Math.Round(0.4 * (outletCell - end)), outletCell, 0.3);
                Ramp(sp, start + (int)Math.Round(0.5 * (inletCell - start)), inletCell, 0.3);
                Ramp(ab, start + (int)Math.Round(0.5 * (inletCell - start)), inletCell, AbsorbTop);
            }
            else
            {
                if (!mirrored[2 * k]) { Ramp(sp, lowBody / 2, 0, 0.3); Ramp(ab, lowBody / 2, 0, AbsorbTop); }
                if (!mirrored[2 * k + 1]) { int from = highBody + (len - 1 - highBody) / 2; Ramp(sp, from, len - 1, 0.3); Ramp(ab, from, len - 1, AbsorbTop); }
            }
            sponges[k] = sp;
            absorb[k] = ab;
        }
        settings.AbsorbX = absorb[0]; settings.AbsorbY = absorb[1]; settings.AbsorbZ = absorb[2];
        settings.SpongeX = sponges[0]; settings.SpongeY = sponges[1]; settings.SpongeZ = sponges[2];
        // Near-zero viscosity (fast or large flow): the regularized collision, which stays stable there; else TRT.
        double floored = Floor(settings);
        if (settings.Tau0 < RegularizedBelow) settings.Collision = Collision.Regularized;
        if (settings.Tau0 >= VremanFrom) settings.Eddy = EddyModel.Vreman;

        var fc = new FlowCase(StudyKind.WindTunnel, grid, settings, setup.Fluid, setup.Speed, u)
        {
            FlowAxis = a, FlowSign = sign, UpAxis = up, UpSign = setup.Up.Sign(),
            ReferenceLength = refLength,
            ReferenceName = setup.ReferenceLength.HasValue ? "the length given" : "the design's size across the flow",
            ForceFactor = factor,
        };
        fc.Reynolds = setup.Speed * refLength / 1000 / setup.Fluid.KinematicViscosity;
        if (floored > 0) fc.Notes.Add(Thickened(fc.Reynolds, floored));

        // Area seen from ahead: rows along the flow holding any solid.
        int na = dims[a], nb = dims[b], nc = dims[c];
        int[] stride = { 1, dims[0], dims[0] * dims[1] };
        int shadow = 0;
        for (int jc = 0; jc < nc; jc++)
            for (int jb = 0; jb < nb; jb++)
            {
                int start = jb * stride[b] + jc * stride[c];
                for (int ja = 0; ja < na; ja++)
                    if (grid.Solid[start + ja * stride[a]] != 0) { shadow++; break; }
            }
        // The area for the coefficients is the design's own outline seen from ahead (drawn finely from the
        // triangles), not the cells': at 10 cells across, the cells' outline is several per cent off.
        double[] clipLo = { origin[0], origin[1], origin[2] }, clipHi = { origin[0] + dims[0] * dx, origin[1] + dims[1] * dx, origin[2] + dims[2] * dx };
        fc.FrontalArea = OutlineArea(setup.Meshes, a, clipLo, clipHi) / 1e6 * areaFactor;
        fc.Blockage = shadow / (double)(nb * nc);

        double flowThrough = dims[a] / u;
        fc.MinSteps = (long)(1.5 * flowThrough);
        fc.WindowSteps = (long)Math.Max(300, 0.5 * flowThrough);
        fc.MaxSteps = (long)Math.Max(fc.MinSteps + 3 * fc.WindowSteps, setup.MaxFlowThroughs * flowThrough);
        fc.ExpectedSteps = (long)(3 * flowThrough);

        fc.Notes.Add($"Grid {dims[0]} x {dims[1]} x {dims[2]} cells of {dx:0.###} mm; the design is {acrossCells:0.#} cells across.");
        fc.Notes.Add($"The design fills {fc.Blockage:P1} of the tunnel's cross-section" +
                     (fc.Blockage > 0.08 ? " (a lot: the sides crowd the flow and raise the drag)." : "."));
        double meshVolume = setup.Meshes.Sum(m => m.Volume()) / volumeFactor;
        double cellVolume = solid * dx * dx * dx;
        fc.LostShare = meshVolume > 0 ? Math.Max(0, 1 - cellVolume / meshVolume) : 0;
        if (fc.LostShare > 0.10)
            fc.Notes.Add($"About {fc.LostShare:P0} of the design's volume is in parts thinner than a cell (thin walls, wings, fins) and is not in the grid: the flow does not see those parts, and the drag and lift leave them out — if wings are among them, the lift means nothing. A finer resolution{(setup.Symmetry.Count == 0 ? ", or a half model," : "")} keeps more.");
        else if (fc.LostShare > 0.02)
            fc.Notes.Add($"About {fc.LostShare:P0} of the design's volume is in parts thinner than a cell and is not in the grid.");
        else if (meshVolume > 0 && cellVolume > 1.15 * meshVolume)
            fc.Notes.Add($"The cells fill {cellVolume / meshVolume - 1:P0} more than the design: gaps narrower than a cell are closed.");
        if (setup.Fluid.SpeedOfSound > 0 && setup.Speed / setup.Fluid.SpeedOfSound > 0.2)
            fc.Notes.Add($"At Mach {setup.Speed / setup.Fluid.SpeedOfSound:0.00} the air is starting to squeeze; this solver treats it as not squeezing.");
        return fc;
    }

    // ------------------------------------------------------------------ pipe flow

    public static FlowCase Prepare(PipeFlowSetup setup)
    {
        if (setup.Meshes.Count == 0) throw new FlowRefusal("There is no design to put the fluid through.");
        if (setup.Speed is not > 0 && setup.FlowRate is not > 0) throw new FlowRefusal("Give the speed in or the flow rate, more than 0.");
        var (bmin, bmax) = FlowMesh.Bounds(setup.Meshes);
        var ext = new double[3];
        for (int k = 0; k < 3; k++) ext[k] = Math.Max(bmax[k] - bmin[k], 1e-6);
        // The budget counts fluid cells: a pipe inside a block is mostly solid, and only the fluid is kept
        // (SparseLbmSolver). How much of the box is fluid is found on a first, coarse grid; the cell size is then
        // chosen to put the budget's worth of cells in the fluid.
        int budget = setup.CellBudget ?? FlowAxes.Cells(setup.Resolution);
        double boxVolume = ext[0] * ext[1] * ext[2];
        double smallest = Math.Cbrt(boxVolume / BoxCellCap);
        Built built;
        if (setup.CellSize is > 0)
            built = Build(setup, bmin, ext, setup.CellSize.Value);
        else
        {
            double share = 1;
            try
            {
                var trial = Build(setup, bmin, ext, Math.Cbrt(boxVolume / Math.Min(budget, 1_000_000)));
                share = Math.Max(1e-4, trial.RegionCells / (double)trial.Grid.N);
            }
            catch (FlowRefusal) { }       // too coarse to see the passage: the grid below says what is wrong, if anything
            double dx0 = Math.Max(smallest, Math.Cbrt(boxVolume * share / budget));
            built = Build(setup, bmin, ext, dx0);
            // A second look when the first grid misjudged the share by much (narrow parts close on a coarse grid).
            double off = built.RegionCells / (double)budget;
            if ((off > 1.3 || off < 0.75) && dx0 > smallest)
                built = Build(setup, bmin, ext, Math.Max(smallest, dx0 * Math.Cbrt(off)));
        }
        var grid = built.Grid; var inlet = built.Inlet; var outletCells = built.OutletCells;
        int regionCells = built.RegionCells;
        double dx = grid.Dx;
        var dims = new[] { grid.Nx, grid.Ny, grid.Nz };
        var cells = CellIndex.FromMask(grid.Solid, grid.Nx, grid.Ny, grid.Nz);

        for (int s = 0; s < 6; s++) grid.SetSide((GridSide)s, FaceKind.Wall);
        var inSide = setup.Inlet.Side.Side(); var outSide = setup.Outlet.Side.Side();
        foreach (var i in inlet) { var (x, y, z) = grid.Cell(i); grid.Faces[(int)inSide][grid.FaceIndex((int)inSide, x, y, z)] = FaceKind.Inlet; }
        foreach (var i in outletCells) { var (x, y, z) = grid.Cell(i); grid.Faces[(int)outSide][grid.FaceIndex((int)outSide, x, y, z)] = FaceKind.Outlet; }

        // The narrowest part on the way through: no passage under 3 cells across can be worked out.
        var (depth, at) = Narrowest(grid, cells, inlet, outletCells);
        double cellsAcross = 2 * depth - 1;
        double inletDiameterCells = 2 * Math.Sqrt(inlet.Count / Math.PI);
        var atMm = grid.Centre(at.X, at.Y, at.Z);
        if (depth < 2 || inletDiameterCells < 3)
        {
            string where = inletDiameterCells < 3 ? $"the inlet ({inletDiameterCells * dx:0.#} mm across)" : $"near ({atMm.X:0}, {atMm.Y:0}, {atMm.Z:0}) mm";
            throw new FlowRefusal($"The narrowest part of the passage, {where}, is under 3 cells across at this resolution (cells are {dx:0.##} mm). Use a finer resolution.");
        }
        Voxelizer.WallHits(grid, setup.Meshes);

        double cellM = dx / 1000;
        double inletArea = inlet.Count * cellM * cellM;
        double speed = setup.Speed ?? setup.FlowRate!.Value / inletArea;
        CheckMach(setup.Fluid, speed);
        // Where the passage narrows the fluid speeds up; the lattice speed is lowered so it stays well under 0.15 there.
        double squeeze = Math.Max(1, inletDiameterCells / cellsAcross);
        double u = Math.Max(0.005, Math.Min(setup.LatticeSpeed, 0.15 / (squeeze * squeeze)));
        double nuLattice = setup.Fluid.KinematicViscosity * u / (speed * cellM);
        if (3 * nuLattice + 0.5 > TauCap) { u *= (TauCap - 0.5) / (3 * nuLattice); nuLattice = (TauCap - 0.5) / 3; }
        int axis = setup.Inlet.Side.Index(), into = -setup.Inlet.Side.Sign();
        var settings = new SolverSettings
        {
            Tau0 = 3 * nuLattice + 0.5,
            InletX = axis == 0 ? into * u : 0, InletY = axis == 1 ? into * u : 0, InletZ = axis == 2 ? into * u : 0,
        };
        double floored = Floor(settings);
        if (settings.Tau0 < RegularizedBelow) settings.Collision = Collision.Regularized;
        if (settings.Tau0 >= VremanFrom) settings.Eddy = EddyModel.Vreman;
        var fc = new FlowCase(StudyKind.PipeFlow, grid, settings, setup.Fluid, speed, u)
        {
            InletCells = inlet.ToArray(), OutletCells = outletCells, InletSide = inSide, OutletSide = outSide,
            InletArea = inletArea, EquivalentDiameter = inletDiameterCells * dx,
            NarrowestWidth = cellsAcross * dx, NarrowestAt = atMm,
            ReferenceLength = inletDiameterCells * dx, ReferenceName = "the inlet's diameter (of a circle its size)",
        };
        fc.Reynolds = speed * fc.EquivalentDiameter / 1000 / setup.Fluid.KinematicViscosity;
        fc.Layout = setup.Layout ?? (regionCells < SparseBelow * grid.N ? GridLayout.Sparse : GridLayout.Box);
        if (floored > 0) fc.Notes.Add(Thickened(fc.Reynolds, floored));
        double flowThrough = regionCells / (double)inlet.Count / u;
        double viscous = inletDiameterCells * inletDiameterCells / nuLattice;
        fc.RampSteps = (long)Math.Max(100, 0.25 * flowThrough);
        // Slow, thick flow takes the time viscosity needs to spread across the bore; fast flow is through the passage
        // before that matters, so the viscous time counts only up to a few passes.
        double settle = Math.Min(0.4 * viscous, 3 * flowThrough);
        fc.MinSteps = fc.RampSteps + (long)Math.Max(1.5 * flowThrough, settle);
        fc.WindowSteps = (long)Math.Max(300, Math.Max(0.5 * flowThrough, 0.25 * settle));
        fc.MaxSteps = Math.Min(3_000_000, (long)Math.Max(fc.MinSteps + 3 * fc.WindowSteps, Math.Max(setup.MaxFlowThroughs * flowThrough, Math.Min(4 * viscous, 10 * flowThrough))));
        fc.ExpectedSteps = Math.Min(fc.MaxSteps, fc.MinSteps + 2 * fc.WindowSteps);

        fc.Notes.Add($"Grid {dims[0]} x {dims[1]} x {dims[2]} cells of {dx:0.###} mm; the inlet is {inletDiameterCells:0.#} cells across, the narrowest part about {cellsAcross:0} cells.");
        fc.Notes.Add("The fluid comes in evenly across the inlet; a real pipe ahead of it would bring it in faster in the middle, so the first few diameters differ.");
        if (fc.Reynolds > 2000 && fc.Reynolds <= 4000)
            fc.Notes.Add($"At Reynolds {FlowText.Count(fc.Reynolds)} pipe flow is between smooth and turbulent; real pipes may go either way.");
        return fc;
    }

    /// <summary>The most cells a pipe study's box may have (the box is filled cell by cell before the solid is dropped).</summary>
    public const long BoxCellCap = 64_000_000;
    /// <summary>Below this share of fluid in the box, only the fluid cells are kept (<see cref="SparseLbmSolver"/>).</summary>
    public const double SparseBelow = 0.5;

    private sealed record Built(FlowGrid Grid, HashSet<int> Inlet, int[] OutletCells, int RegionCells);

    // The grid at a cell size: filled from the meshes, the openings found, and every cell not joined to the inlet
    // made solid.
    private static Built Build(PipeFlowSetup setup, double[] bmin, double[] ext, double dx)
    {
        var dims = new int[3]; var origin = new double[3];
        for (int k = 0; k < 3; k++)
        {
            dims[k] = Math.Max(3, (int)Math.Ceiling(ext[k] / dx - 1e-9));
            origin[k] = bmin[k] - (dims[k] * dx - ext[k]) / 2;
        }
        if ((long)dims[0] * dims[1] * dims[2] > BoxCellCap * 2)
            throw new FlowRefusal("The design's box is too big for this cell size.");
        var grid = new FlowGrid(dims[0], dims[1], dims[2], origin[0], origin[1], origin[2], dx);
        Voxelizer.Fill(grid, setup.Meshes);

        var inlet = Opening(grid, setup.Inlet);
        var outlet = Opening(grid, setup.Outlet);
        if (inlet.Count == 0) throw new FlowRefusal($"There is no opening on the {setup.Inlet.Side.Name()} side of the design for the inlet.");
        if (outlet.Count == 0) throw new FlowRefusal($"There is no opening on the {setup.Outlet.Side.Name()} side of the design for the outlet.");
        if (inlet.Overlaps(outlet)) throw new FlowRefusal("The inlet and the outlet are the same opening: give a point near each.");

        // The fluid: every open cell joined (face to face) to the inlet. All else is shut off.
        var region = new bool[grid.N];
        var queue = new Queue<int>();
        foreach (var i in inlet) { region[i] = true; queue.Enqueue(i); }
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            var (x, y, z) = grid.Cell(i);
            for (int q = 1; q <= 6; q++)
            {
                int nx = x + D3Q19.Cx[q], ny = y + D3Q19.Cy[q], nz = z + D3Q19.Cz[q];
                if (nx < 0 || ny < 0 || nz < 0 || nx >= grid.Nx || ny >= grid.Ny || nz >= grid.Nz) continue;
                int j = grid.Index(nx, ny, nz);
                if (region[j] || grid.Solid[j] != 0) continue;
                region[j] = true; queue.Enqueue(j);
            }
        }
        var outletCells = outlet.Where(i => region[i]).ToArray();
        if (outletCells.Length == 0) throw new FlowRefusal("There is no way through: the fluid cannot get from the inlet to the outlet.");
        int regionCells = 0;
        for (int i = 0; i < grid.N; i++) { if (region[i]) regionCells++; else grid.Solid[i] = 1; }
        return new Built(grid, inlet, outletCells, regionCells);
    }

    /// <summary>
    /// The area (mm²) of the meshes' outline seen along an axis, within a box: the outline is drawn on a fine raster
    /// (about 1000 points across the larger side) by filling each triangle's shadow.
    /// </summary>
    public static double OutlineArea(IReadOnlyList<FlowMesh> meshes, int axis, double[] clipLo, double[] clipHi)
    {
        int b = (axis + 1) % 3, c = (axis + 2) % 3;
        var (mlo, mhi) = FlowMesh.Bounds(meshes);
        double b0 = Math.Max(mlo[b], clipLo[b]), b1 = Math.Min(mhi[b], clipHi[b]);
        double c0 = Math.Max(mlo[c], clipLo[c]), c1 = Math.Min(mhi[c], clipHi[c]);
        if (!(b1 > b0) || !(c1 > c0)) return 0;
        double h = Math.Max(b1 - b0, c1 - c0) / 1000;
        int nb = Math.Max(1, (int)Math.Ceiling((b1 - b0) / h)), nc = Math.Max(1, (int)Math.Ceiling((c1 - c0) / h));
        var on = new bool[nb * nc];
        foreach (var m in meshes)
        {
            var p = m.Positions; var t = m.Triangles;
            for (int k = 0; k < t.Length; k += 3)
            {
                double pb0 = p[3 * t[k] + b], pc0 = p[3 * t[k] + c];
                double pb1 = p[3 * t[k + 1] + b], pc1 = p[3 * t[k + 1] + c];
                double pb2 = p[3 * t[k + 2] + b], pc2 = p[3 * t[k + 2] + c];
                double area = (pb1 - pb0) * (pc2 - pc0) - (pb2 - pb0) * (pc1 - pc0);
                if (area == 0) continue;
                int ib0 = Math.Max(0, (int)Math.Floor((Math.Min(pb0, Math.Min(pb1, pb2)) - b0) / h));
                int ib1 = Math.Min(nb - 1, (int)Math.Ceiling((Math.Max(pb0, Math.Max(pb1, pb2)) - b0) / h));
                int ic0 = Math.Max(0, (int)Math.Floor((Math.Min(pc0, Math.Min(pc1, pc2)) - c0) / h));
                int ic1 = Math.Min(nc - 1, (int)Math.Ceiling((Math.Max(pc0, Math.Max(pc1, pc2)) - c0) / h));
                for (int jc = ic0; jc <= ic1; jc++)
                {
                    double pc = c0 + (jc + 0.5) * h;
                    for (int jb = ib0; jb <= ib1; jb++)
                    {
                        if (on[jb + nb * jc]) continue;
                        double pb = b0 + (jb + 0.5) * h;
                        double w0 = (pb1 - pb) * (pc2 - pc) - (pb2 - pb) * (pc1 - pc);
                        double w1 = (pb2 - pb) * (pc0 - pc) - (pb0 - pb) * (pc2 - pc);
                        double w2 = (pb0 - pb) * (pc1 - pc) - (pb1 - pb) * (pc0 - pc);
                        if (area > 0 ? w0 >= 0 && w1 >= 0 && w2 >= 0 : w0 <= 0 && w1 <= 0 && w2 <= 0) on[jb + nb * jc] = true;
                    }
                }
            }
        }
        double cellArea = h * h, sum = 0;
        for (int jc = 0; jc < nc; jc++)
        {
            double pc = c0 + (jc + 0.5) * h;
            for (int jb = 0; jb < nb; jb++)
                if (on[jb + nb * jc])
                {
                    // Partial pixels at the clip edge count for the share inside.
                    double pb = b0 + (jb + 0.5) * h;
                    double wb = Math.Clamp((Math.Min(b1, pb + h / 2) - Math.Max(b0, pb - h / 2)) / h, 0, 1);
                    double wc = Math.Clamp((Math.Min(c1, pc + h / 2) - Math.Max(c0, pc - h / 2)) / h, 0, 1);
                    sum += cellArea * wb * wc;
                }
        }
        return sum;
    }

    // Holds the relaxation time at the floor; gives the share of the viscosity that is real (0: not floored).
    private static double Floor(SolverSettings settings)
    {
        if (settings.Tau0 >= TauFloor) return 0;
        double real = (settings.Tau0 - 0.5) / (TauFloor - 0.5);
        settings.Tau0 = TauFloor;
        return Math.Max(real, 1e-12);
    }

    private static string Thickened(double reynolds, double real) =>
        $"This grid cannot carry Reynolds {FlowText.Count(reynolds)}: the fluid is worked out a little thicker than it is, as at Reynolds {FlowText.Count(reynolds * real)} (a finer grid takes it higher).";

    private static void CheckMach(Fluid fluid, double speed)
    {
        if (fluid.SpeedOfSound > 0 && speed / fluid.SpeedOfSound > MachLimit)
            throw new FlowRefusal($"{speed:0.#} m/s is Mach {speed / fluid.SpeedOfSound:0.00} in {char.ToLowerInvariant(fluid.Name[0]) + fluid.Name[1..]}; this solver is for low-speed flow (up to Mach {MachLimit}, {MachLimit * fluid.SpeedOfSound:0} m/s), where the fluid does not squeeze.");
    }

    // The open cells of an opening on one side of the grid: patches of open cells in the side's outer layer, joined
    // edge to edge. Without a point: the patches closed round (not touching the side's edge), or all if none are.
    private static HashSet<int> Opening(FlowGrid g, FlowOpening o)
    {
        int side = (int)o.Side.Side(), axis = side / 2;
        int layer = side % 2 == 0 ? 0 : (axis == 0 ? g.Nx : axis == 1 ? g.Ny : g.Nz) - 1;
        int na = axis == 0 ? g.Ny : g.Nx, nb = axis == 2 ? g.Ny : g.Nz;
        int Cell(int u, int v) => axis == 0 ? g.Index(layer, u, v) : axis == 1 ? g.Index(u, layer, v) : g.Index(u, v, layer);
        var label = new int[na * nb];
        var patches = new List<(List<int> Cells, bool Edge)>();
        for (int v0 = 0; v0 < nb; v0++)
            for (int u0 = 0; u0 < na; u0++)
            {
                if (label[u0 + na * v0] != 0 || g.Solid[Cell(u0, v0)] != 0) continue;
                var cells = new List<int>(); bool edge = false;
                var stack = new Stack<(int, int)>(); stack.Push((u0, v0)); label[u0 + na * v0] = patches.Count + 1;
                while (stack.Count > 0)
                {
                    var (u, v) = stack.Pop();
                    cells.Add(Cell(u, v));
                    if (u == 0 || v == 0 || u == na - 1 || v == nb - 1) edge = true;
                    foreach (var (du, dv) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                    {
                        int uu = u + du, vv = v + dv;
                        if (uu < 0 || vv < 0 || uu >= na || vv >= nb || label[uu + na * vv] != 0 || g.Solid[Cell(uu, vv)] != 0) continue;
                        label[uu + na * vv] = patches.Count + 1; stack.Push((uu, vv));
                    }
                }
                patches.Add((cells, edge));
            }
        if (patches.Count == 0) return new HashSet<int>();
        if (o.NearX.HasValue || o.NearY.HasValue || o.NearZ.HasValue)
        {
            double Dist(int i)
            {
                var (x, y, z) = g.Cell(i); var c = g.Centre(x, y, z);
                double d = 0;
                if (o.NearX.HasValue) d += (c.X - o.NearX.Value) * (c.X - o.NearX.Value);
                if (o.NearY.HasValue) d += (c.Y - o.NearY.Value) * (c.Y - o.NearY.Value);
                if (o.NearZ.HasValue) d += (c.Z - o.NearZ.Value) * (c.Z - o.NearZ.Value);
                return d;
            }
            return patches.OrderBy(p => p.Cells.Min(Dist)).First().Cells.ToHashSet();
        }
        var closed = patches.Where(p => !p.Edge).SelectMany(p => p.Cells).ToHashSet();
        return closed.Count > 0 ? closed : patches.SelectMany(p => p.Cells).ToHashSet();
    }

    // How deep the passage is at its narrowest on the best way from inlet to outlet, in layers of cells from the
    // wall (1 = touching a wall), and a cell there. Cells are let in deepest first until inlet and outlet join.
    // Worked on the fluid cells only (numbered as in CellIndex, with their six face neighbours), so a pipe in a big
    // mostly solid block costs memory for the pipe, not the block.
    private static (int Depth, (int X, int Y, int Z) At) Narrowest(FlowGrid g, CellIndex cells, HashSet<int> inlet, int[] outlet)
    {
        int m = cells.Count;
        var box = cells.BoxIndices();
        var nb = new int[6 * m];
        Parallel.For(0, m, id =>
        {
            int i = box[id];
            int x = i % g.Nx, y = i / g.Nx % g.Ny, z = i / (g.Nx * g.Ny);
            for (int q = 1; q <= 6; q++) nb[6 * id + q - 1] = cells.Find(x + D3Q19.Cx[q], y + D3Q19.Cy[q], z + D3Q19.Cz[q]);
        });
        var inIds = inlet.Select(cells.FindIndex).Where(id => id >= 0).ToArray();
        var outIds = outlet.Select(cells.FindIndex).Where(id => id >= 0).ToArray();
        var opening = new bool[m];
        foreach (var id in inIds) opening[id] = true;
        foreach (var id in outIds) opening[id] = true;
        (int X, int Y, int Z) Place(int id) => g.Cell(box[id]);

        var depth = new int[m];
        var queue = new Queue<int>();
        for (int id = 0; id < m; id++)
        {
            var (x, y, z) = Place(id);
            bool wall = false;
            for (int q = 1; q <= 6 && !wall; q++)
            {
                int nx = x + D3Q19.Cx[q], ny = y + D3Q19.Cy[q], nz = z + D3Q19.Cz[q];
                // The grid's sides are walls, apart from the openings (fluid goes on through those).
                if (nx < 0 || ny < 0 || nz < 0 || nx >= g.Nx || ny >= g.Ny || nz >= g.Nz) wall = !opening[id];
                else if (nb[6 * id + q - 1] < 0) wall = true;
            }
            if (wall) { depth[id] = 1; queue.Enqueue(id); }
        }
        int maxDepth = 1;
        while (queue.Count > 0)
        {
            int id = queue.Dequeue();
            for (int q = 0; q < 6; q++)
            {
                int j = nb[6 * id + q];
                if (j < 0 || depth[j] != 0) continue;
                depth[j] = depth[id] + 1; maxDepth = Math.Max(maxDepth, depth[j]); queue.Enqueue(j);
            }
        }
        for (int id = 0; id < m; id++) if (depth[id] == 0) depth[id] = maxDepth;
        // The widest way through: each cell gets the best "narrowest depth" of any way to it from the inlet (cells
        // taken widest first, a bucket per depth); the way to the best outlet cell is then followed back, and the
        // middle of its narrowest stretch is where the passage is tightest.
        var best = new int[m];
        var buckets = new Stack<int>[maxDepth + 1];
        for (int d = 0; d <= maxDepth; d++) buckets[d] = new Stack<int>();
        foreach (var id in inIds) { best[id] = depth[id]; buckets[depth[id]].Push(id); }
        for (int d = maxDepth; d >= 1; d--)
            while (buckets[d].Count > 0)
            {
                int id = buckets[d].Pop();
                if (best[id] != d) continue;
                for (int q = 0; q < 6; q++)
                {
                    int j = nb[6 * id + q];
                    if (j < 0) continue;
                    int b = Math.Min(d, depth[j]);
                    if (b > best[j]) { best[j] = b; buckets[b].Push(j); }
                }
            }
        if (outIds.Length == 0 || inIds.Length == 0) return (1, (0, 0, 0));
        int end = outIds.OrderByDescending(id => best[id]).First();
        int narrow = best[end];
        if (narrow == 0) return (1, (0, 0, 0));
        // Where: the wider parts on the inlet's side and on the outlet's side (cells deeper than the narrowest,
        // joined to each end) are apart; the tight spot is midway along the shortest way between them.
        int[] Spread(IEnumerable<int> starts)
        {
            var dist = new int[m];
            Array.Fill(dist, -1);
            var q = new Queue<int>();
            foreach (var id in starts) if (dist[id] < 0) { dist[id] = 0; q.Enqueue(id); }
            while (q.Count > 0)
            {
                int id = q.Dequeue();
                for (int k = 0; k < 6; k++)
                {
                    int j = nb[6 * id + k];
                    if (j < 0 || dist[j] >= 0) continue;
                    dist[j] = dist[id] + 1; q.Enqueue(j);
                }
            }
            return dist;
        }
        HashSet<int> Wide(IEnumerable<int> ends)
        {
            var set = new HashSet<int>();
            var q = new Queue<int>(ends.Where(id => depth[id] > narrow));
            foreach (var id in q) set.Add(id);
            while (q.Count > 0)
            {
                int id = q.Dequeue();
                for (int k = 0; k < 6; k++)
                {
                    int j = nb[6 * id + k];
                    if (j >= 0 && depth[j] > narrow && set.Add(j)) q.Enqueue(j);
                }
            }
            return set;
        }
        var wideIn = Wide(inIds); var wideOut = Wide(outIds);
        if (wideIn.Count == 0 && wideOut.Count == 0) return (narrow, Place(inIds[0]));
        var dIn = Spread(wideIn.Count > 0 ? wideIn : inIds);
        var dOut = Spread(wideOut.Count > 0 ? wideOut : outIds);
        int spot = end, total = int.MaxValue, lean = int.MaxValue;
        for (int id = 0; id < m; id++)
        {
            if (dIn[id] < 0 || dOut[id] < 0) continue;
            int t = dIn[id] + dOut[id], l = Math.Abs(dIn[id] - dOut[id]);
            if (t < total || (t == total && l < lean)) { total = t; lean = l; spot = id; }
        }
        return (narrow, Place(spot));
    }
}
