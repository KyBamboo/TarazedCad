// Sweep: a profile carried along a path.
//
// The path is a row of stretches: straight lines, arcs of circles, and flat curves of other kinds (part of an
// ellipse, a spline). The profile is carried along it in one of two ways. Turning with the path: along each flat
// stretch it turns about that stretch's normal as far as the path's direction has turned, which is the least
// turning that keeps it facing the path as it faced it at the start. Or keeping its direction: it is only moved.
// On top of either it can be twisted about the path's direction and made to grow or shrink about the path's point,
// both in proportion to the length of path behind it.
//
// Where one stretch runs smoothly into the next the profile is carried on as it arrived. Where two straight
// stretches meet at a corner the two bars are cut to a mitre: both end on the plane that halves the corner, in the
// same outline (the profile seen along either bar and laid onto that plane), and the profile sets off down the
// second bar turned about the corner's own axis, which is what makes the two outlines one. (A profile that keeps
// its direction needs no mitre: it arrives at the corner as it leaves it.)
//
// A twist or a changing size rests round every corner. A mitre is one flat cut that both bars end on in the same
// outline, and that only holds for bars that are the same all along where the cut passes through them: a bar that
// is still twisting as it is cut ends in one outline on the inside of the bend and its neighbour in another. So for
// as far either side of a corner as the profile's widest point reaches along the bar when laid onto the cut (and
// a twentieth more), the profile is carried on as it is, and the twisting and growing asked for are shared out
// over the rest of the path, in proportion to its length. The whole twist and the whole change of size are there
// by the end of the path, as without corners.
//
// The body is built directly, face by face, with no joining of separate bodies: at every joint of the path there is
// one outline of edges, and each stretch gets one face for each side of the profile, between the outline where the
// stretch starts and the outline where it ends. Where the motion along a stretch has an exact surface, that is the
// face: along a straight stretch a line of the profile leaves a plane, an arc of a circle a cylinder, anything else
// a surface of extrusion, and with a changing size the straight lines from each point to where it arrives; round
// an arc the faces are those of a revolve. Everywhere else (a twist, a path that is a spline, a profile that keeps
// its direction round a bend or stands aslant on one) the face is a surface put through copies of the profile's
// side set down along the stretch, as many as it takes for the surface to lie on the true motion to a hundred
// millionth of the size of the thing. The first and last outlines are closed with flat faces, unless the path
// comes back to where it started, in which case the last stretch ends on the first outline. Faces that carry on in
// one surface from one stretch to the next are then made one face.
//
// A path that comes as a row of chords of one circle (which is how the app hands on a body's round edge: as the
// chords it is drawn with) is swept as the arc the chords were taken from, and a profile that was stood square to
// the first chord is stood square to the arc.
//
// A corner next to a stretch that is not straight has no mitre: a bar that bends up to the cut does not end on it
// in the outline its neighbour ends in. There the bars are cut and joined (Joined, below): each run of the path is
// carried on straight to the plane that halves the corner, cut off on it, and the runs joined, by the kernel's own
// cutting and joining. Profiles of straight sides and round ones, plain, to one side, tilted or twisted; on a path
// that comes back to its start as well, whose pieces begin and end where the path does (cut there too, if the start
// is itself such a corner; flat and joined flat, if it is in the middle of a stretch). A result that does not pass a
// look at it is refused: one body, a closed mesh, nothing left beyond the cut.
//
// A path that comes back to its start with the profile other than it set out (twisted by other than whole turns,
// grown, or turned by the path's own turning) gives a body with a seam: made in pieces like the above, which begin
// and end flat where the path does and are joined there too, the two outlines' difference left as a step.
//
// Not covered, and refused (the combined kernel then hands the sweep to OpenCascade): where the cutting and joining
// decline, and a twist or a changing size where the stretch between two close corners, left to rest as a whole,
// has cuts at its ends that cross, or where every stretch of the path rests. Refused for good, by either kernel: the
// sweeps that have no proper body (see HasNoBody), a closed path that brings the profile back leaning another way
// than it set out among them.

using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

internal static class PathSweeps
{
    private static KernelException NotYet(string what) => new($"The Tarazed kernel cannot sweep {what} yet.");
    // (A corner is mitred up to 179 degrees: a wire bent back to within a degree of itself has its mitre, a spike
    // 57 times the wire's radius long. Past that there is no telling the two bars apart.)
    private const string Folds = "The sweep does not fit: the path bends more tightly than the profile reaches on the inside of the bend. The part of the profile beyond the middle of the bend would go backwards there, and the body would fold over itself. Make the bend wider or the profile narrower, or move the profile onto the path.";
    /// <summary>
    /// How fast a point of the profile goes forwards through the profile's plane at t of a stretch, against the
    /// point on the path: 1 where the profile is only carried along, 0 where the point stands still, less where
    /// it goes back.
    /// </summary>
    private static double Forwards(Func<double, Mat4d> motion, Vec3d start, Vec3d facing, Vec3d point, double t)
    {
        double h = 1e-4, a = Math.Max(0, t - h), b = Math.Min(1, t + h);
        Mat4d before = motion(a), after = motion(b);
        var across = motion(t).TransformVector(facing);
        double path = Vec3d.Dot(after.TransformPoint(start) - before.TransformPoint(start), across);
        return path == 0 ? 1 : Vec3d.Dot(after.TransformPoint(point) - before.TransformPoint(point), across) / path;
    }
    private const string TurnsBack = "Sweep: the path turns straight back on itself at a corner (within a degree), and the profile would be taken back through what it has just swept.";

    private const string NoBody = "TarazedCad.Sweep.NoBody";
    /// <summary>
    /// Whether a refusal says that the sweep asked for has no proper body (a fact about the profile and the path,
    /// whoever is asked), not that this kernel cannot make it yet. The combined kernel does not hand such a sweep
    /// to OpenCascade: what comes back from there is a skin that passes through itself, most often called valid.
    /// The cases, with what OpenCascade 7.6 returned for one of each (the true figure is every place the profile
    /// comes to, counted):
    /// a profile that keeps its direction along a path that turns back through the profile's own plane (a rod
    /// round half a circle: 141.17 mm³, OpenCascade 0);
    /// a path that bends more tightly than the profile reaches on the inside of the bend, so that the points
    /// beyond the middle of the bend go backwards (a rod of radius 3 round half a circle of radius 2: 185.6 mm³,
    /// OpenCascade 177.65, the part that went backwards counted off; with flat sides, a body its own check rejects);
    /// corners so close together, or so near the path's end, that the cuts across the bar there cross inside the
    /// profile (an oblong 6 wide up 10, across 1 and down again: 182 mm³, OpenCascade 344 and invalid);
    /// a corner at which the path turns straight back; a profile that lies along the path (OpenCascade: a body
    /// of no volume); and a body that passes through itself because the path comes back across itself (a rod
    /// round a loop and across its own start: 98.8 mm³, OpenCascade 104.10, the crossing counted twice), or
    /// because a closed path brings a leaning profile back leaning another way (424.4 mm³, OpenCascade 425.40).
    /// </summary>
    public static bool HasNoBody(KernelException refusal) => refusal.Data.Contains(NoBody);
    /// <summary>A refusal that is the answer: see <see cref="HasNoBody"/>.</summary>
    public static KernelException Final(string message)
    {
        var refusal = new KernelException(message);
        refusal.Data[NoBody] = true;
        return refusal;
    }

    /// <summary>One stretch of the path.</summary>
    private sealed class Stretch
    {
        public Vec3d From, To, Heading, Leaving;
        public double Length;
        /// <summary>For an arc: the axis it turns about and by how much.</summary>
        public Axis3d? Axis;
        public double Angle;
        /// <summary>For a flat curve that is neither line nor arc: the curve, the normal of its plane, and tables along it of how far its direction has turned and how long it is so far.</summary>
        public Curve3d? Curve;
        /// <summary>Where that curve is and how fast it goes, by the stretch's own parameter (0 at its start, 1 at its end).</summary>
        public Func<double, Vec3d>? Place, Speed;
        public Vec3d Normal;
        public double[]? Turned, Lengths;
        /// <summary>
        /// The parameters within the stretch at which the curve is less smooth than elsewhere: a spline's knots. The
        /// path's direction keeps on turning smoothly across one, but the rate at which it turns has a bend there.
        /// </summary>
        public List<double> Breaks = new();
        public bool Straight => Axis == null && Curve == null;
        private const int Steps = 1024;

        public static Stretch Of(PlanarCurve3d flat)
        {
            var s = new Stretch { Curve = flat, Place = flat.PointAt, Speed = flat.DerivativeAt, Normal = flat.Frame.ZDir, From = flat.Start, To = flat.End, Turned = new double[Steps + 1], Lengths = new double[Steps + 1] };
            if (flat.Curve is SplineSeg2d drawn)
            {
                // (A sketch's spline gives its direction by differences, good to a millionth: here it is taken from
                // the spline's own formula.)
                var exact = BSpline3.From(drawn, flat.Frame.PointAt);
                double first = exact.First, range = exact.Last - exact.First;
                s.Place = t => exact.At(first + range * t);
                s.Speed = t => exact.Deriv(first + range * t) * range;
            }
            s.Tabled();
            if (flat.Curve is SplineSeg2d spline)
            {
                double first = spline.Knots[spline.Degree], last = spline.Knots[spline.ControlPoints.Count];
                s.Breaks = spline.Knots.Where(k => k > first + 1e-12 * (last - first) && k < last - 1e-12 * (last - first)).Distinct().Select(k => (k - first) / (last - first)).ToList();
            }
            return s;
        }

        /// <summary>Fills in, for a curve whose place and speed are given, the tables along it, its length and the directions it sets out and arrives in.</summary>
        private void Tabled()
        {
            Turned = new double[Steps + 1]; Lengths = new double[Steps + 1];
            for (int i = 1; i <= Steps; i++)
            {
                Vec3d a = Speed!((i - 1.0) / Steps), b = Speed((double)i / Steps), m = Speed((i - 0.5) / Steps);
                Turned[i] = Turned[i - 1] + Math.Atan2(Vec3d.Dot(Vec3d.Cross(a, b), Normal), Vec3d.Dot(a, b));
                Lengths[i] = Lengths[i - 1] + (a.Length + 4 * m.Length + b.Length) / (6 * Steps);
            }
            Length = Lengths[Steps];
            Heading = Speed!(0).Normalized(); Leaving = Speed(1).Normalized();
        }

        /// <summary>Where the path is at parameter t of the stretch (0 at its start, 1 at its end).</summary>
        public Vec3d At(double t) => Axis is { } axis ? Mat4d.RotateAbout(axis.Origin, axis.Direction, Angle * t).TransformPoint(From) : Curve != null ? Place!(t) : From + (To - From) * t;

        /// <summary>How far the path's direction has turned since the stretch's start, as a turn about the stretch's normal.</summary>
        public Mat4d TurnAt(double t)
        {
            if (Axis is { } axis) return Mat4d.Rotate(axis.Direction, Angle * t);
            if (Curve == null) return Mat4d.Identity;
            var (i, a, b) = Step(t);
            return Mat4d.Rotate(Normal, Turned![i] + Math.Atan2(Vec3d.Dot(Vec3d.Cross(a, b), Normal), Vec3d.Dot(a, b)));
        }

        /// <summary>How long the stretch is from its start to parameter t.</summary>
        public double LengthAt(double t)
        {
            if (Curve == null) return Length * t;
            var (i, a, b) = Step(t);
            double from = (double)i / Steps;
            return Lengths![i] + (a.Length + 4 * Speed!(0.5 * (from + t)).Length + b.Length) / 6 * (t - from);
        }

        private (int I, Vec3d A, Vec3d B) Step(double t)
        {
            int i = Math.Clamp((int)(t * Steps), 0, Steps - 1);
            return (i, Speed!((double)i / Steps), Speed(t));
        }

        /// <summary>The stretch as two, one after the other: its first half and its second (by its own parameter).</summary>
        public Stretch[] Halves()
        {
            var halves = new Stretch[2];
            for (int h = 0; h < 2; h++)
            {
                double t0 = 0.5 * h, t1 = 0.5 * (h + 1);
                if (Axis is { } axis)
                {
                    var heading = Mat4d.Rotate(axis.Direction, Angle * t0).TransformVector(Heading);
                    halves[h] = new Stretch
                    {
                        From = At(t0), To = h == 1 ? To : At(t1), Heading = heading, Leaving = Mat4d.Rotate(axis.Direction, Angle / 2).TransformVector(heading),
                        Length = Length / 2, Axis = axis, Angle = Angle / 2,
                    };
                }
                else if (Curve == null)
                    halves[h] = new Stretch { From = At(t0), To = h == 1 ? To : At(t1), Heading = Heading, Leaving = Heading, Length = Length / 2 };
                else
                {
                    Func<double, Vec3d> place = Place!, speed = Speed!;
                    var half = new Stretch
                    {
                        Curve = Curve, Normal = Normal, Place = t => place(t0 + 0.5 * t), Speed = t => speed(t0 + 0.5 * t) * 0.5,
                        Breaks = Breaks.Where(b => b > t0 + 1e-12 && b < t1 - 1e-12).Select(b => (b - t0) * 2).ToList(),
                    };
                    half.From = h == 0 ? From : half.Place(0); half.To = h == 1 ? To : half.Place(1);
                    half.Tabled();
                    halves[h] = half;
                }
            }
            return halves;
        }
    }

    public static List<Solid> Run(BrepKernel kernel, PlanarProfile profile, Path3d path, SweepOptions options) => Run(kernel, profile, path, options, false);

    /// <param name="seamed">
    /// The path comes back to its start and the profile does not come back to it as it set out (it has been twisted
    /// by other than whole turns, or has grown, or the path's own turning out of its plane has turned it): the
    /// body is then no ring without a seam. It is made as an open sweep is, in pieces that begin and end flat (or
    /// cut, at a corner), and where the path's two ends meet, the pieces are joined as they are everywhere else:
    /// what the two outlines there have in common is inside the body, and what one has and the other has not is
    /// left as a step in its skin.
    /// </param>
    /// <param name="open">
    /// The path comes back to its start, and the body is all the same to be made as along a path that does not:
    /// with two ends of its own, which stand clear of each other (see where it is asked for).
    /// </param>
    private static List<Solid> Run(BrepKernel kernel, PlanarProfile profile, Path3d path, SweepOptions options, bool seamed, bool open = false)
    {
        if (profile.Regions.Count == 0) throw new KernelException("Sweep: the profile is empty.");
        bool keeps = options.Orientation == SweepOrientation.Parallel;
        double twist = options.TwistAngle, grows = options.EndScale - 1;
        if (!(options.EndScale > 0)) throw new KernelException("Sweep: the end scale must be positive.");
        if (Math.Abs(grows) <= 1e-12) grows = 0;
        bool plain = twist == 0 && grows == 0;

        // ---- the path as stretches ----
        var stretches = new List<Stretch>();
        void Straight(Vec3d from, Vec3d to)
        {
            double length = Vec3d.Distance(from, to);
            if (length < 1e-9) return;
            var dir = (to - from) / length;
            stretches.Add(new Stretch { From = from, To = to, Heading = dir, Leaving = dir, Length = length });
        }
        // (Where the path sets out along a row of chords that is taken for the arc it was drawn from: how far the
        // arc's direction there is from the first chord's, about the arc's axis.)
        (Vec3d Chord, Axis3d About, double Angle)? setOff = null;
        foreach (var piece in path.Segments)
            switch (piece)
            {
                case Polyline3d bends when ArcOf(bends.Points) is { } round:
                    {
                        // A body's round edge comes as the chords it is drawn with. It is swept as the arc it is.
                        Vec3d from = bends.Points[0], heading = Vec3d.Cross(round.About.Direction, from - round.About.Origin).Normalized();
                        if (stretches.Count == 0) setOff = ((bends.Points[1] - from).Normalized(), round.About, round.First / 2);
                        stretches.Add(new Stretch
                        {
                            From = from, To = bends.Points[^1], Heading = heading, Leaving = Mat4d.Rotate(round.About.Direction, round.Angle).TransformVector(heading),
                            Length = Vec3d.Distance(from, round.About.Origin) * round.Angle, Axis = round.About, Angle = round.Angle,
                        });
                        break;
                    }
                case Polyline3d bends:
                    for (int i = 1; i < bends.Points.Count; i++) Straight(bends.Points[i - 1], bends.Points[i]);
                    break;
                case PlanarCurve3d { Curve: LineSeg2d line } flat:
                    Straight(flat.Frame.PointAt(line.A), flat.Frame.PointAt(line.B));
                    break;
                case PlanarCurve3d { Curve: ArcSeg2d or CircleSeg2d } flat:
                    {
                        Vec2d centre2; double radius, sweep;
                        if (flat.Curve is ArcSeg2d arc) { centre2 = arc.Center; radius = arc.Radius; sweep = arc.Sweep; }
                        else { var circle = (CircleSeg2d)flat.Curve; centre2 = circle.Center; radius = circle.Radius; sweep = circle.Clockwise ? -MathX.TwoPi : MathX.TwoPi; }
                        if (Math.Abs(sweep) < 1e-12 || radius < 1e-9) break;
                        var centre = flat.Frame.PointAt(centre2);
                        var about = sweep >= 0 ? flat.Frame.ZDir : -flat.Frame.ZDir;
                        var heading = Vec3d.Cross(about, flat.Start - centre).Normalized();
                        stretches.Add(new Stretch
                        {
                            From = flat.Start, To = flat.End, Heading = heading, Leaving = Mat4d.Rotate(about, Math.Abs(sweep)).TransformVector(heading),
                            Length = radius * Math.Abs(sweep), Axis = new Axis3d(centre, about), Angle = Math.Abs(sweep),
                        });
                        break;
                    }
                case PlanarCurve3d flat:
                    {
                        var curved = Stretch.Of(flat);
                        if (curved.Length > 1e-9) stretches.Add(curved);
                        break;
                    }
                default: throw NotYet("along a path of this kind of curve");
            }
        if (stretches.Count == 0) throw new KernelException("Sweep: the path has no length.");
        bool closed = !open && Vec3d.Distance(stretches[0].From, stretches[^1].To) <= 1e-6;
        // (Whether the path is one stretch and no more: what goes round an arc backwards is then no fold. See Piece.)
        bool single = stretches.Count == 1;
        // (A path of one stretch that is to be made with a seam, a circle say: as its two halves, to have two pieces.)
        if (seamed && closed && stretches.Count == 1) stretches = stretches[0].Halves().ToList();
        int count = stretches.Count;
        var behind = new double[count + 1];
        for (int j = 0; j < count; j++) behind[j + 1] = behind[j] + stretches[j].Length;
        double total = behind[count];

        // ---- the profile, facing the way the path sets out ----
        var plane = profile.Plane;
        var regions = profile.Regions;
        Vec3d start = stretches[0].From, setsOut = stretches[0].Heading;
        // A profile that was stood square to the first chord of such a row is stood square to the arc.
        if (setOff is { } off && Math.Abs(Vec3d.Dot(plane.ZDir, off.Chord)) > 1 - 1e-9)
            plane = plane.Transformed(Mat4d.RotateAbout(start, off.About.Direction, -off.Angle));
        double facing = Vec3d.Dot(plane.ZDir, setsOut);
        if (Math.Abs(facing) < 1e-3) throw Final("Sweep: the profile lies along the path where the path sets out, so it would be moved edge on and sweep nothing. The profile has to stand across the path.");
        if (facing < 0)
        {
            // (The same outline on the same plane seen from its other side: x counted the other way.)
            plane = new Frame3d(plane.Origin, -plane.XDir, plane.YDir);
            regions = regions.Select(r => r.Transformed(p => new Vec2d(-p.X, p.Y))).ToList();
        }
        if (keeps)
            foreach (var stretch in stretches)
                for (int i = 0; i <= 16; i++)
                {
                    double t = i / 16.0;
                    var heading = stretch.Straight ? stretch.Heading : (stretch.At(Math.Min(1, t + 1e-6)) - stretch.At(Math.Max(0, t - 1e-6))).Normalized();
                    if (Vec3d.Dot(heading, plane.ZDir) < 0.02)
                    {
                        throw Final("Sweep: a profile that keeps its direction cannot be taken along a path that turns back through the profile's own plane, or runs along it: there the profile moves edge on and sweeps nothing, and beyond it comes back through what it has swept. Let the profile turn with the path, or end the path before it turns that far.");
                    }
                }

        // ---- where a twist or a changing size rests: round each corner ----
        // (See the top of the file.) Each straight stretch that ends at a corner is taken as two or three: the
        // part within reach of the corner's cut, along which the profile is only carried, and the rest of it.
        var rests = new bool[count];
        // (The stretches that rest as a whole because the corners at their two ends are too close together.)
        var crowded = new HashSet<int>();
        const string Crowded = "The sweep does not fit: two corners of the path are too close together for a profile this wide to be twisted or change its size between them.";
        // How far the profile reaches from the path, across it and along it, as it stands at the start: turning
        // with the path and twisting about it change neither, and growing changes both by the size.
        double across = 0, ahead = 0;
        foreach (var region in regions)
            foreach (var loop in new[] { region.Outer }.Concat(region.Holes))
                foreach (var p in loop.ToPolygon(0.001))
                {
                    var q = plane.PointAt(p) - start;
                    double along = Vec3d.Dot(q, setsOut);
                    ahead = Math.Max(ahead, Math.Abs(along));
                    across = Math.Max(across, (q - setsOut * along).Length);
                }
        double widest = Math.Max(1, options.EndScale);
        // How far along a bar the profile's widest point reaches when laid onto the cut of a corner, and a twentieth more.
        double Reach(Vec3d arriving, Vec3d leaving) =>
            1.05 * widest * (across * Math.Tan(0.5 * Math.Acos(Math.Clamp(Vec3d.Dot(arriving, leaving), -1, 1))) + ahead);
        if (!plain && !keeps)
        {
            double Rest(Stretch before, Stretch after)
            {
                double cos = Vec3d.Dot(before.Leaving, after.Heading);
                if (cos >= 1 - 1e-9) return 0;
                if (cos < Math.Cos(179 * Math.PI / 180)) throw Final(TurnsBack);
                // (A corner next to a stretch that is not straight is no mitre: nothing rests there. See Joined.)
                if (!before.Straight || !after.Straight) return 0;
                return Reach(before.Leaving, after.Heading);
            }
            var parts = new List<Stretch>(); var resting = new List<bool>();
            for (int j = 0; j < count; j++)
            {
                var whole = stretches[j];
                double atStart = j > 0 || closed ? Rest(stretches[(j - 1 + count) % count], whole) : 0;
                double atEnd = j + 1 < count || closed ? Rest(whole, stretches[(j + 1) % count]) : 0;
                if (atStart == 0 && atEnd == 0) { parts.Add(whole); resting.Add(false); continue; }
                // Between two corners too close together for the profile to be twisted or to change its size on
                // the way from the one to the other, it does neither: the whole stretch rests, like the ends of a
                // longer one, and the twist is made along the rest of the path. (Whether the cuts at its two ends
                // then cross inside the profile is found where its sides are made. Two corners that turn opposite
                // ways, a jog in the path, have parallel cuts that never do.)
                if (atStart + atEnd > whole.Length - 1e-6) { parts.Add(whole); resting.Add(true); crowded.Add(parts.Count - 1); continue; }
                void Part(double from, double to, bool rest)
                {
                    if (to - from < 1e-9) return;
                    parts.Add(new Stretch
                    {
                        From = from == 0 ? whole.From : whole.From + whole.Heading * from, To = to == whole.Length ? whole.To : whole.From + whole.Heading * to,
                        Heading = whole.Heading, Leaving = whole.Heading, Length = to - from,
                    });
                    resting.Add(rest);
                }
                Part(0, atStart, true); Part(atStart, whole.Length - atEnd, false); Part(whole.Length - atEnd, whole.Length, true);
            }
            stretches = parts; rests = resting.ToArray(); count = stretches.Count;
            behind = new double[count + 1];
            for (int j = 0; j < count; j++) behind[j + 1] = behind[j] + stretches[j].Length;
        }
        // How much of the twist and of the change of size has been made by each joint (0 at the start, 1 at the
        // end): in proportion to the length of path behind it, the stretches that rest left out.
        var share = new double[count + 1];
        {
            double moving = 0, so = 0;
            for (int j = 0; j < count; j++) if (!rests[j]) moving += stretches[j].Length;
            // (Nowhere left to twist or grow along: every stretch rests. Not said for good: OpenCascade twists
            // through the corners, and its body is a valid one.)
            if (!plain && !keeps && !(moving > 1e-9)) throw new KernelException(Crowded);
            for (int j = 0; j < count; j++) { share[j] = so / moving; if (!rests[j]) so += stretches[j].Length; }
            share[count] = 1;
        }

        // ---- the joints ----
        // Joint j is where stretch j starts (and stretch j − 1 ends); the last joint is the end of the path, or on
        // a path that comes back to its start the first joint again. At each: how far the profile's directions
        // have turned by the time it sets off down stretch j (along every stretch before, and at every corner),
        // and whether the joint is a corner, with the plane that halves it.
        var turned = new Mat4d[count + 1];
        var corner = new bool[count + 1];
        // A corner next to a stretch that is not straight: no mitre can be cut there (see Joined).
        var cutAndJoined = new List<int>();
        var halving = new (Vec3d P, Vec3d N)[count + 1];
        turned[0] = Mat4d.Identity;
        for (int j = 1; j <= count; j++)
        {
            var arrived = keeps ? Mat4d.Identity : stretches[j - 1].TurnAt(1) * turned[j - 1];
            turned[j] = arrived;
            if (j == count && !closed) break;
            Vec3d a = stretches[j - 1].Leaving, b = stretches[j % count].Heading, at = stretches[j - 1].To;
            double cos = Vec3d.Dot(a, b);
            if (cos >= 1 - 1e-9 || keeps) continue;
            if (cos < Math.Cos(179 * Math.PI / 180)) throw Final(TurnsBack);
            halving[j] = (at, (a + b).Normalized());
            turned[j] = Mat4d.Rotate(Vec3d.Cross(a, b).Normalized(), Math.Acos(Math.Clamp(cos, -1, 1))) * arrived;
            if (!stretches[j - 1].Straight || !stretches[j % count].Straight)
            {
                // (On a path that comes back to its start, the last of them may be the start itself.)
                cutAndJoined.Add(j);
                continue;
            }
            corner[j] = true;
        }
        // What has happened to the profile by parameter t of stretch j: it has been made to grow about the path's
        // start and twisted about the direction the path sets out in, turned as the path has turned, and moved to
        // where the path now is.
        Mat4d MotionAt(int j, double t)
        {
            var stretch = stretches[j];
            double along = share[j] + (share[j + 1] - share[j]) * (stretch.LengthAt(t) / stretch.Length);
            var m = keeps ? Mat4d.Identity : stretch.TurnAt(t) * turned[j];
            if (twist != 0) m = m * Mat4d.Rotate(setsOut, twist * along);
            if (grows != 0) m = m * Mat4d.Scale(1 + grows * along);
            return Mat4d.Translate(stretch.At(t)) * m * Mat4d.Translate(-start);
        }
        var carried = new Mat4d[count + 1];
        for (int j = 0; j < count; j++) carried[j] = MotionAt(j, 0);
        carried[count] = closed && !keeps ? Mat4d.Translate(start) * turned[count] * (twist != 0 ? Mat4d.Rotate(setsOut, twist) : Mat4d.Identity) * Mat4d.Scale(1 + grows) * Mat4d.Translate(-start) : MotionAt(count - 1, 1);
        // (Joints at which the body is made in two pieces that end flat there and are joined flat: see below.)
        var parted = new HashSet<int>();
        if (closed)
        {
            // Back where it set out, is the profile as it set out?
            // (Asked of four points that do not lie in one plane: where they are put, everything is put.)
            bool back = true;
            foreach (var p in new[] { plane.Origin, plane.Origin + plane.XDir, plane.Origin + plane.YDir, plane.Origin + plane.ZDir })
                if (Vec3d.Distance(carried[count].TransformPoint(p), p) > 1e-7) back = false;
            if (!back)
            {
                // It is not: the body has a seam there (see Run's own note), and is made over as one that has.
                if (!seamed) return Run(kernel, profile, path, options, true);
                // The two ends have to lie in one plane to be joined flat: a profile that leans against the path and
                // is twisted about it comes back leaning another way, and the two ends would run through each other.
                // (That is no body of this sweep, and said for good. Every place the profile comes to is a body all
                // the same, the first and last of the bar run into one, with a wedge under a millimetre thick where
                // they overlap and a notch as thin beside it; joining them so takes the curves in which two fitted
                // surfaces cross inside that wedge, which the kernel's joining declines. OpenCascade's answer is the
                // bar with its end through its beginning, called valid: for a rod of radius 1.5 leaning 17 degrees
                // and twisted a quarter turn round a circle of radius 10, 425.40 mm³ where 424.4 are filled.)
                var home = plane.Transformed(carried[count]);
                if (Math.Abs(Vec3d.Dot(home.XDir.Normalized(), plane.ZDir)) > 1e-9 || Math.Abs(Vec3d.Dot(home.YDir.Normalized(), plane.ZDir)) > 1e-9 || Math.Abs(Vec3d.Dot(home.Origin - plane.Origin, plane.ZDir)) > 1e-7)
                {
                    // Unless the two ends stand clear of each other: the end of the bar wholly behind the plane
                    // the bar set out from, and its beginning wholly ahead of the plane the end lies in (a profile
                    // set to one side of the path, which the twist has carried round to another place). Then the
                    // body is a ring that does not close, with two ends of its own, and is made as that.
                    var homeward = home.ZDir.Normalized();
                    double clear = 1e-6 * (1 + total);
                    bool apart = true;
                    foreach (var region in regions)
                        foreach (var q in region.Outer.ToPolygon(0.001))
                        {
                            var sets = plane.PointAt(q);
                            if (Vec3d.Dot(carried[count].TransformPoint(sets) - plane.Origin, plane.ZDir) > -clear || Vec3d.Dot(sets - home.Origin, homeward) < clear) { apart = false; break; }
                        }
                    if (apart) return Run(kernel, profile, path, options, false, open: true);
                    throw Final("Sweep: this closed path brings the profile back leaning another way than it set out (the profile leans against the path and is twisted about it by other than whole turns). Its two ends then lie in two planes that cross inside the profile, and the end of the body would run through its beginning. Stand the profile square to the path, or twist it by whole turns.");
                }
            }
            // The pieces of a path that is cut and joined begin and end where the path does. Where that is in the
            // middle of a straight stretch or of a curve, they end there flat and are joined flat; where it is
            // itself a corner next to a curve, they are cut there like the others. A mitre there, when the body
            // is made in pieces at all, is cut and joined like such a corner: two straight bars cut on the plane
            // that halves their corner have one and the same section there, and joined they are the mitre.
            if ((cutAndJoined.Count > 0 || !back) && corner[count]) { corner[count] = false; cutAndJoined.Add(count); }
            // A body made in pieces has to be two pieces at the least: one piece that began and ended at the same
            // place would be cut there, or joined there, to itself. Where there is no corner but the path's own
            // start to cut it at, or none at all, it is parted once more about half way round: at a mitre like
            // the above, anywhere else flat. (A path of one stretch is first taken as its two halves.)
            if ((cutAndJoined.Count > 0 || !back) && cutAndJoined.All(j => j == count))
            {
                if (count == 1) return Run(kernel, profile, path, options, true);
                int half = count / 2;
                if (corner[half]) corner[half] = false; else parted.Add(half);
                cutAndJoined.Insert(0, half);
            }
            corner[0] = corner[count]; halving[0] = halving[count];
        }
        // What lays a point onto the plane that halves a corner, along the direction of one of its two bars.
        static Mat4d Onto((Vec3d P, Vec3d N) half, Vec3d along)
        {
            double under = Vec3d.Dot(along, half.N), shift = Vec3d.Dot(half.P, half.N) / under;
            Vec3d n = half.N / under;
            return new Mat4d(
                1 - along.X * n.X, -along.X * n.Y, -along.X * n.Z, along.X * shift,
                -along.Y * n.X, 1 - along.Y * n.Y, -along.Y * n.Z, along.Y * shift,
                -along.Z * n.X, -along.Z * n.Y, 1 - along.Z * n.Z, along.Z * shift,
                0, 0, 0, 1);
        }
        // How big the thing is: what "close enough" is measured against.
        double size = total;
        foreach (var region in regions) { var box = region.Bounds(); size = Math.Max(size, Math.Max(box.Max.X - box.Min.X, box.Max.Y - box.Min.Y)); }

        // One piece of the body: the stretches from joint j0 to joint j1 (all of them, but for a path with corners
        // that are cut and joined), carried on straight for some way before and after where asked.
        Solid Piece(Region2d region, int j0, int j1, double before, double after)
        {
            bool whole = j0 == 0 && j1 == count;
            Vec3d headIn = stretches[j0].Heading, headOut = stretches[j1 - 1].Leaving;
            // (At the far end of a piece the profile is as it arrives there, not yet turned round the corner.)
            // (Nor at the end of a path that comes back to its start, where that end is the last piece's own: what
            // is kept for there is the profile turned round the corner the path closes at, back as it set out.)
            var arriving = j1 == count && !(closed && !whole) ? carried[count] : MotionAt(j1 - 1, 1);
            var firstMap = before > 0 ? Mat4d.Translate(-headIn * before) * carried[j0] : carried[j0];
            var lastMap = after > 0 ? Mat4d.Translate(headOut * after) * arriving : arriving;
            var faces = new List<Face>();
            bool backwards = false;
            var firstLoops = new List<List<(Edge, bool)>>(); var lastLoops = new List<List<(Edge, bool)>>();
            foreach (var loop in new[] { region.Outer }.Concat(region.Holes))
            {
                // The outline as drawn (where the path starts): the pattern every joint's outline is a copy of,
                // carried there, and at a corner laid onto the halving plane.
                var pattern = Make.ProfileEdges(plane, loop);
                (List<(Edge Edge, bool Forward, Curve2d Source)> Outline, Dictionary<Vertex, Vertex> Corners) Set(Mat4d map)
                {
                    var vmap = Make.VertexMap();
                    return (pattern.Select(x => (Make.Moved(x.Edge, map, vmap), x.Forward, x.Source)).ToList(), vmap);
                }
                // Which corner of one outline each corner of another arrives at.
                Dictionary<Vertex, Vertex> Arrives(Dictionary<Vertex, Vertex> here, Dictionary<Vertex, Vertex> there)
                {
                    var arrives = Make.VertexMap();
                    foreach (var x in pattern)
                        foreach (var v in new[] { x.Edge.V0, x.Edge.V1 })
                            arrives[here[v]] = there[v];
                    return arrives;
                }
                var outlines = new List<List<(Edge Edge, bool Forward, Curve2d Source)>>();
                var corners = new List<Dictionary<Vertex, Vertex>>();
                for (int j = j0; j <= j1; j++)
                {
                    if (j == count && closed && whole) { outlines.Add(outlines[0]); corners.Add(corners[0]); break; }
                    if (j == 0 && !corner[0])
                    {
                        var asDrawn = Make.VertexMap();
                        foreach (var x in pattern) { asDrawn[x.Edge.V0] = x.Edge.V0; asDrawn[x.Edge.V1] = x.Edge.V1; }
                        outlines.Add(pattern); corners.Add(asDrawn);
                        continue;
                    }
                    var set = Set(j == j1 && !whole ? arriving : corner[j] ? Onto(halving[j], stretches[j % count].Heading) * carried[j] : carried[j]);
                    outlines.Add(set.Outline); corners.Add(set.Corners);
                }
                var lead = before > 0 ? Set(firstMap) : (outlines[0], corners[0]);
                var tail = after > 0 ? Set(lastMap) : (outlines[^1], corners[^1]);
                if (before > 0) faces.AddRange(Sweeps.ExtrudeSides(lead.Item1, headIn, before, Arrives(lead.Item2, corners[0]), outlines[0].Select(x => x.Edge).ToList()));
                for (int p = j0; p < j1; p++)
                {
                    var stretch = stretches[p];
                    var from = outlines[p - j0]; var to = outlines[p - j0 + 1];
                    var arrives = Arrives(corners[p - j0], corners[p - j0 + 1]);
                    var ends = to.Select(x => x.Edge).ToList();
                    bool mitred = corner[p] || corner[p + 1];
                    // (Carried without twisting or growing: all of a plain sweep, and the stretches that rest.)
                    bool still = plain || rests[p];
                    if (stretch.Straight && still)
                    {
                        if (mitred)
                        {
                            // (The cuts at the two ends of a stretch that rests for want of room cross: for a
                            // plain sweep that is no body, and said for good. Twisted, it is only that this way
                            // of making it does not fit: OpenCascade twists through the corners instead.)
                            try { faces.AddRange(BarSides(pattern.Select(x => x.Edge.Curve!.Transformed(carried[p])).ToList(), from, to, stretch.Heading, arrives)); }
                            catch (KernelException crossing) when (HasNoBody(crossing) && crowded.Contains(p)) { throw new KernelException(Crowded); }
                        }
                        else faces.AddRange(Sweeps.ExtrudeSides(from, stretch.Heading, stretch.Length, arrives, ends));
                        continue;
                    }
                    if (stretch.Straight && twist == 0)
                    {
                        // Growing along a straight stretch: every point goes straight to where it arrives.
                        var rails = new Dictionary<Vertex, Edge>(ReferenceEqualityComparer.Instance);
                        Edge Rail(Vertex v) => rails.TryGetValue(v, out var rail) ? rail : rails[v] = Make.Line(v, arrives[v]);
                        for (int i = 0; i < from.Count; i++)
                            faces.Add(Lofts.Ruled(from[i].Edge, from[i].Forward, to[i].Edge, to[i].Forward, Rail(Lofts.Start(from[i])), Rail(Lofts.Start(from[(i + 1) % from.Count])), 1));
                        continue;
                    }
                    if (stretch.Axis is { } axis && plain && !keeps)
                    {
                        Sweeps.Turning? turning = null;
                        // (Only where the profile's plane holds the arc's axis: a profile that stands square to the path.)
                        try { turning = Sweeps.Turning.Of(plane.Transformed(carried[p]), new[] { region }, axis, stretch.Angle); }
                        catch (KernelException) { }
                        if (turning != null)
                        {
                            // A profile wholly beyond the arc's axis goes round it backwards. Where the arc is
                            // all of the path that is a turned body like any other, its two ends facing the other
                            // way; after or before another stretch, it comes back through what was swept there.
                            int here = p;
                            if (Forwards(t => MotionAt(here, t), start, plane.ZDir, pattern[0].Edge.At(pattern[0].Edge.T0), 0.5) < 0)
                            {
                                if (!single) throw Final(Folds);
                                backwards = true;
                            }
                            faces.AddRange(Sweeps.RevolveSides(turning, from, arrives, turning.Full ? null : ends, out _, out _));
                            continue;
                        }
                    }
                    int at = p;
                    faces.AddRange(FittedSides(pattern, from, to, t => MotionAt(at, t), stretch.Breaks, size, start, plane.ZDir, single, out bool reversed));
                    backwards |= reversed;
                }
                if (after > 0) faces.AddRange(Sweeps.ExtrudeSides(outlines[^1], headOut, after, Arrives(corners[^1], tail.Item2), tail.Item1.Select(x => x.Edge).ToList()));
                firstLoops.Add(lead.Item1.Select(x => (x.Edge, x.Forward)).ToList());
                lastLoops.Add(tail.Item1.Select(x => (x.Edge, x.Forward)).ToList());
            }
            if (!(closed && whole))
            {
                Frame3d first = plane.Transformed(firstMap), last = plane.Transformed(lastMap);
                faces.Add(Make.Planar(whole || before == 0 && j0 == 0 ? new PlaneSurface(plane) : new PlaneSurface(first.Origin, first.XDir.Normalized(), first.YDir.Normalized()), backwards, firstLoops));
                faces.Add(Make.Planar(new PlaneSurface(last.Origin, last.XDir.Normalized(), last.YDir.Normalized()), !backwards, lastLoops));
            }
            return new Solid(Booleans.Unify(faces, 1e-7));
        }

        var solids = new List<Solid>();
        foreach (var region in regions.Select(r => r.Normalized()))
        {
            if (cutAndJoined.Count == 0) { solids.Add(Piece(region, 0, count, 0, 0)); continue; }
            solids.AddRange(Joined(region));
        }
        return solids;

        // A path with a corner next to a stretch that is not straight. No mitre can be cut there: a bar that
        // bends up to the cut does not end on it in the outline its neighbour ends in. The body is what the
        // corner of two bars is once both are cut on the plane that halves it all the same: each run of the path
        // between such corners is carried on straight past its ends, as it arrives and as it sets out, far
        // enough to reach the cut everywhere; cut off there (by a block set against the plane, no larger than
        // reaches past what is to come off: the plane itself goes on for ever, and the path may come back through
        // it elsewhere); and the runs joined. On the outside of the bend, where both runs are the straight
        // lengths added, they meet as at a mitre; on the inside each ends in its own outline, and what of the
        // one stands clear of the other is left as a step in the plane of the cut. (A step of the second order:
        // as the profile's reach across the bend, squared, over the radius of the bend.)
        List<Solid> Joined(Region2d region)
        {
            // (Round a path that comes back to its start: whether the start is itself such a corner. If it is, the
            // first piece is cut there before it begins and the last after it ends, on the one plane; if not, the
            // first begins and the last ends flat, in the profile's own place, and those two ends are joined too.)
            bool closing = closed && cutAndJoined.Contains(count);
            var ends = new List<int> { 0 };
            ends.AddRange(cutAndJoined.Where(j => j < count));
            ends.Add(count);
            BrepShape? all = null;
            // (What the pieces hold, by their meshes: the last one cut, and all of them together.)
            double apart = 0, held = 0;
            // (What the cutting and joining decline is this sweep's limit, and is said as that.)
            try
            {
            for (int r = 0; r + 1 < ends.Count; r++)
            {
                int j0 = ends[r], j1 = ends[r + 1];
                bool cutBefore = (j0 > 0 || closing) && !parted.Contains(j0), cutAfter = (j1 < count || closing) && !parted.Contains(j1);
                Vec3d before = cutBefore ? stretches[(j0 - 1 + count) % count].Leaving : default, after = cutAfter ? stretches[j1 % count].Heading : default;
                double lead = cutBefore ? Reach(before, stretches[j0].Heading) : 0, tail = cutAfter ? Reach(stretches[j1 - 1].Leaving, after) : 0;
                var piece = new BrepShape(kernel, new[] { Piece(region, j0, j1, lead, tail) });
                double far = widest * Math.Sqrt(across * across + ahead * ahead);
                // The block: one face on the halving plane, about the corner, on the side that is to come off.
                BrepShape Block((Vec3d P, Vec3d N) half, double reach, bool beyond)
                {
                    double wide = 2.5 * (far + reach), deep = 1.25 * (far + reach);
                    var n = beyond ? half.N : -half.N;
                    var x = Vec3d.Cross(n, Math.Abs(n.X) < 0.9 ? Vec3d.UnitX : Vec3d.UnitY).Normalized();
                    var y = Vec3d.Cross(n, x);
                    return (BrepShape)kernel.Box(new Frame3d(half.P - x * (wide / 2) - y * (wide / 2), x, y), wide, wide, deep);
                }
                // Cut off, and looked at before it is believed: the piece is one body still, its mesh is closed, and
                // nothing of it is left standing where the block was. (Cutting a bent or twisted bar with a plane is
                // the hardest thing asked of the kernel's cutting here; an answer that is not right is given up.)
                BrepShape Trimmed(BrepShape whole, (Vec3d P, Vec3d N) half, double reach, bool beyond)
                {
                    var n = beyond ? half.N : -half.N;
                    // (Cut with the one face of the block that lies on the halving plane: the other five stand
                    // clear of the bar, and are not asked. And looked at here, once, rather than by the kernel's
                    // own check of every boolean, which measures the bar before it is cut as well as after:
                    // measuring a twisted bar costs more than cutting it.)
                    var block = Block(half, reach, beyond);
                    var cutter = block.Solids[0].Faces.First(f => f.Surface is PlaneSurface flat && Math.Abs(Vec3d.Dot(flat.Normal(0, 0), n)) > 0.999 && Math.Abs(Vec3d.Dot(flat.At(0, 0) - half.P, n)) < 1e-6 * size);
                    var cut = kernel.CombineUnchecked(BooleanOp.Subtract, whole, block, onlyCutter: cutter);
                    if (Validity.Check(cut, measure: false) is { } wrong) throw Unsound("a bar cut off there is not a valid solid: " + wrong.TrimEnd('.'));
                    double wide = 2.5 * (far + reach), deep = 1.25 * (far + reach);
                    var mesh = Tessellator.Run(cut, TessellationOptions.Default);
                    bool left = false;
                    foreach (var p in mesh.Positions)
                    {
                        var q = p - half.P;
                        double out_ = Vec3d.Dot(q, n);
                        if (out_ > 1e-6 * size && out_ < deep - 1e-6 * size && (q - n * out_).Length < 0.5 * wide - 1e-6 * size) { left = true; break; }
                    }
                    if (cut.Solids.Count != 1) throw Unsound("a bar cut off there came apart");
                    if (left) throw Unsound("part of a bar was left standing beyond the cut");
                    if (Open(mesh) != 0) throw Unsound("a bar cut off there is not closed");
                    // (Its mesh also says that it is not inside out, and about how much it holds. The exact volume
                    // is not asked for here: measuring a twisted bar costs more than cutting it, and the body is
                    // measured once it is whole.)
                    held = mesh.Volume();
                    if (!(held > 0)) throw Unsound("a bar cut off there is inside out");
                    return cut;
                }
                held = 0;
                if (lead > 0) piece = Trimmed(piece, halving[j0], lead, false);
                if (tail > 0) piece = Trimmed(piece, halving[j1], tail, true);
                apart += held > 0 ? held : Tessellator.Run(piece, TessellationOptions.Default).Volume();
                // (Joined as bodies that touch in the plane of the cut and nowhere else: which is what they are, and
                // spares asking where a ring cuts a cylinder that ends on the same plane.)
                all = all == null ? piece : kernel.CombineUnchecked(BooleanOp.Union, all, piece, touchOnly: true);
            }
            }
            catch (KernelException e) when (!e.Message.Contains("cannot sweep") && !e.Message.StartsWith("The sweep does not fit") && !e.Message.StartsWith("Sweep:"))
            {
                throw NotYet("this profile along a path with a corner next to a stretch that is not straight (its bars could not be cut and joined there: " + e.Message.Split('\n')[0].TrimEnd('.') + ")");
            }
            // Joined: one body, holding what the pieces held between them (they meet in the cuts and nowhere else),
            // under a closed mesh that holds the same.
            if (all!.Solids.Count != 1) throw Unsound("the bars did not join into one body");
            if (Validity.Check(all, measure: false) is { } fault) throw Unsound("joined, they are not a valid solid: " + fault.TrimEnd('.'));
            var skin = Tessellator.Run(all, TessellationOptions.Default);
            if (Open(skin) != 0) throw Unsound("joined, they are not closed");
            if (Math.Abs(skin.Volume() - apart) > 0.03 * apart) throw Unsound("joined, they do not hold what they held apart");
            return all.Solids.ToList();
        }
        KernelException Unsound(string how) => NotYet("this profile along a path with a corner next to a stretch that is not straight (its bars were cut and joined there, but " + how + ")");
    }

    /// <summary>How many edges of a mesh's triangles are not matched by exactly one edge running the other way (none, in a closed mesh).</summary>
    internal static int Open(ShapeMesh mesh)
    {
        var ids = new Dictionary<(long, long, long), int>();
        int Id(Vec3d p)
        {
            var key = ((long)Math.Round(p.X * 1e7), (long)Math.Round(p.Y * 1e7), (long)Math.Round(p.Z * 1e7));
            return ids.TryGetValue(key, out int i) ? i : ids[key] = ids.Count;
        }
        var count = new Dictionary<(int, int), int>();
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            int a = Id(mesh.Positions[mesh.Indices[3 * t]]), b = Id(mesh.Positions[mesh.Indices[3 * t + 1]]), c = Id(mesh.Positions[mesh.Indices[3 * t + 2]]);
            if (a == b || b == c || a == c) continue;
            foreach (var e in new[] { (a, b), (b, c), (c, a) }) count[e] = count.GetValueOrDefault(e) + 1;
        }
        return count.Count(kv => kv.Value != 1 || count.GetValueOrDefault((kv.Key.Item2, kv.Key.Item1)) != 1);
    }

    /// <summary>
    /// The arc a row of points was taken from, if they are the ends of chords of one: five points or more, all on
    /// one circle to within rounding, going round it one way in steps of no more than thirty degrees, and not more
    /// than once round. With the axis the arc turns about and its angle: the angle of its first chord.
    /// </summary>
    private static (Axis3d About, double Angle, double First)? ArcOf(List<Vec3d> points)
    {
        int n = points.Count;
        if (n < 5) return null;
        Vec3d a = points[0], b = points[1], c = points[2];
        var normal = Vec3d.Cross(b - a, c - b);
        if (normal.Length < 1e-12 * (b - a).Length * (c - b).Length) return null;
        normal = normal.Normalized();
        // The centre of the circle through the first three: where the planes that halve the first two chords meet in the points' own plane.
        Vec3d u = b - a, v = c - a;
        double uu = Vec3d.Dot(u, u), vv = Vec3d.Dot(v, v), uv = Vec3d.Dot(u, v), det = 2 * (uu * vv - uv * uv);
        if (Math.Abs(det) < 1e-18) return null;
        var centre = a + (u * (vv * (uu - uv)) + v * (uu * (vv - uv))) / det;
        double radius = Vec3d.Distance(a, centre), tol = 1e-9 * (1 + radius), total = 0, first = 0;
        for (int i = 0; i < n; i++)
        {
            if (Math.Abs(Vec3d.Distance(points[i], centre) - radius) > tol || Math.Abs(Vec3d.Dot(points[i] - centre, normal)) > tol) return null;
            if (i == 0) continue;
            Vec3d from = points[i - 1] - centre, to = points[i] - centre;
            double step = Math.Atan2(Vec3d.Dot(Vec3d.Cross(from, to), normal), Vec3d.Dot(from, to));
            if (!(step > 1e-9) || step > Math.PI / 6 + 1e-9) return null;
            if (i == 1) first = step;
            total += step;
        }
        if (total > MathX.TwoPi + 1e-9) return null;
        return (new Axis3d(centre, normal), Math.Min(total, MathX.TwoPi), first);
    }

    /// <summary>
    /// The side faces of a straight bar between two outlines of which one or both lie aslant across it (on the
    /// plane that halves a corner of the path). <paramref name="square"/> are the profile's curves as they are
    /// carried to where the bar starts: each outline's edge is that curve with every point moved along the bar,
    /// by an amount that changes along the curve where the outline lies aslant.
    /// </summary>
    private static List<Face> BarSides(List<Curve3> square, List<(Edge Edge, bool Forward, Curve2d Source)> from, List<(Edge Edge, bool Forward, Curve2d Source)> to,
        Vec3d along, Dictionary<Vertex, Vertex> arrives)
    {
        var faces = new List<Face>();
        // The edge along the bar from each corner of the first outline to the matching corner of the second, by
        // how far each lies along the bar from the carried profile's own corner.
        var rails = new Dictionary<Vertex, Edge>(ReferenceEqualityComparer.Instance);
        Edge Rail(Vertex v, Vec3d foot)
        {
            if (rails.TryGetValue(v, out var rail)) return rail;
            var end = arrives[v];
            double low = Vec3d.Dot(v.P - foot, along), high = Vec3d.Dot(end.P - foot, along);
            if (!(high - low > 1e-7)) throw Final("The sweep does not fit: the path turns too sharply for a profile this wide. The cut across the bar at a corner would cross the cut at the next corner, or the end of the path, inside the profile. Make the stretch between them longer, the corner less sharp or the profile narrower.");
            return rails[v] = new Edge(new Line3(foot, along), low, high, v, end);
        }
        for (int i = 0; i < from.Count; i++)
        {
            var (e, forward, _) = from[i];
            var top = to[i].Edge;
            var curve = square[i];
            Edge left = Rail(e.V0, curve.At(e.T0)), right = Rail(e.V1, curve.At(e.T1));
            double tm = 0.5 * (e.T0 + e.T1);
            if (curve is Line3 line)
            {
                // The outside: to the right of the way the outline runs, seen with the bar coming towards the eye.
                var outward = Vec3d.Cross(line.D * (forward ? 1 : -1), along);
                var outline = forward ? new[] { (e, true), (right, true), (top, false), (left, false) } : new[] { (e, false), (left, true), (top, true), (right, false) };
                faces.Add(Make.Planar(Make.Plane(line.P, outward, line.D), true, new[] { outline }));
                continue;
            }
            // u is the curve's own parameter, v the distance along the bar from the carried profile. (A cylinder
            // where an ellipse stands square to the bar, a surface of extrusion otherwise.)
            Surface s = curve is Ellipse3 c && Math.Abs(Vec3d.Dot(Vec3d.Cross(c.A, c.B).Normalized(), along)) > 1 - 1e-12 ? new CylinderSurface(c.O, c.A, c.B, along) : new ExtrusionSurface(curve, along);
            Coedge Across(Edge edge, bool way)
            {
                double Height(double t) => Vec3d.Dot(edge.At(t) - curve.At(t), along);
                double mid = Height(tm);
                // (Square to the bar it is a line of constant v; aslant, the curve laid onto the surface.)
                bool level = new[] { edge.T0, 0.5 * (edge.T0 + tm), 0.5 * (tm + edge.T1), edge.T1 }.All(t => Math.Abs(Height(t) - mid) <= 1e-12 * (1 + Math.Abs(mid)));
                return level ? Make.Iso(edge, way, true, mid) : new Coedge(edge, way, new ProjectedCurve2(s, edge.Curve!, edge.T0, edge.T1, new Vec2d(tm, mid)));
            }
            // (Its outline runs anticlockwise in (u, v) as it stands: along the first outline as u grows, up the bar,
            // back along the second, down again. Said outright: working it out from the outline's area, which is
            // what making a face otherwise does, takes a few thousandths of a second where an edge is a curve laid
            // onto the surface, and a coil has hundreds of bars.)
            var loop = new Loop(new[] { Across(e, true), Make.Iso(right, true, false, e.T1), Across(top, false), Make.Iso(left, false, false, e.T0) });
            faces.Add(e.T1 > e.T0 ? new Face(s, forward, new[] { loop }) : Face.Make(s, forward, new[] { loop }));
        }
        return faces;
    }

    /// <summary>
    /// The side faces along a stretch whose motion has no exact surface: for each side of the profile, a surface
    /// put through copies of that side set down at even steps of the stretch (see <see cref="LoftSurface"/>, the
    /// local kind). The copies are doubled in number until the surface lies on the true motion, half way between
    /// each two of them, to within a hundred millionth of the thing's size.
    /// </summary>
    private static List<Face> FittedSides(List<(Edge Edge, bool Forward, Curve2d Source)> pattern, List<(Edge Edge, bool Forward, Curve2d Source)> from,
        List<(Edge Edge, bool Forward, Curve2d Source)> to, Func<double, Mat4d> motion, List<double> breaks, double size, Vec3d start, Vec3d facing, bool alone, out bool reversed)
    {
        reversed = false;
        int sides = pattern.Count;
        double fit = Math.Min(1e-8 * size, 2e-8);
        // Each side's own parameter where the outline runs on to it and where it runs off.
        var starts = pattern.Select(x => x.Forward ? x.Edge.T0 : x.Edge.T1).ToArray();
        var stops = pattern.Select(x => x.Forward ? x.Edge.T1 : x.Edge.T0).ToArray();
        // Every point of the outline has to go forwards through the profile's plane the whole way, as the point on
        // the path does. Where the path bends more tightly than the profile reaches towards the inside of the
        // bend, the points beyond the middle of the bend go backwards for a while: the body would fold over
        // itself there, in a fold that can be far smaller than anything else looks for. Asked of five points of
        // each side at 256 places along the stretch, then followed down to the worst place of the worst point.
        // How fast a point goes forwards is measured against the point on the path: 1 where the profile is only
        // carried along, 0 where the point stands still, less where it goes back.
        {
            var points = new List<Vec3d>();
            for (int i = 0; i < sides; i++)
                for (int k = 0; k < 5; k++) points.Add(pattern[i].Edge.At(starts[i] + 0.25 * k * (stops[i] - starts[i])));
            double Forwards(Vec3d point, double t) => PathSweeps.Forwards(motion, start, facing, point, t);
            double least = double.MaxValue, most = double.MinValue, where = 0; var which = start;
            for (int k = 0; k <= 256; k++)
                foreach (var point in points)
                {
                    double g = Forwards(point, k / 256.0);
                    if (g < least) { least = g; where = k / 256.0; which = point; }
                    most = Math.Max(most, g);
                }
            // (Only where it is in doubt at all: a point that keeps a quarter of the path's own speed everywhere looked is not about to stop between two looks.)
            if (least < 0.25)
            {
                double lo = Math.Max(0, where - 1 / 256.0), hi = Math.Min(1, where + 1 / 256.0);
                for (int k = 0; k < 40; k++)
                {
                    double a = lo + (hi - lo) / 3, b = hi - (hi - lo) / 3;
                    if (Forwards(which, a) < Forwards(which, b)) hi = b; else lo = a;
                }
                least = Math.Min(least, Forwards(which, 0.5 * (lo + hi)));
            }
            // (All of it going backwards the whole way, along a path of this one stretch, is no fold: the profile lies
            // wholly beyond the middle of the bend and goes round it the other way. A proper body: its sides are
            // made as if it went forwards, which has every one of them facing inwards, and are turned round at the
            // end; the two flat ends are the caller's to turn.)
            reversed = least < 1e-3 && most < -1e-3 && alone;
            if (least < 1e-3 && !reversed) throw Final(Folds);
        }
        List<LoftSurface> surfaces;
        for (int steps = 8; ; steps *= 2)
        {
            // Even steps between each two of the stretch's breaks (a spline's knots), with a copy at each break:
            // the surface is told of those (its kinks), since what lies on one side of a break says nothing true
            // about the slope on the other.
            var stations = new List<double> { 0 };
            var kinks = new List<int>();
            var marks = breaks.Where(x => x > 1e-9 && x < 1 - 1e-9).OrderBy(x => x).Append(1.0).ToList();
            foreach (double mark in marks)
            {
                double since = stations[^1];
                int part = Math.Max(4, (int)Math.Ceiling(steps * (mark - since)));
                for (int k = 1; k <= part; k++) stations.Add(k == part ? mark : since + (mark - since) * k / part);
                if (mark < 1) kinks.Add(stations.Count - 1);
            }
            int last = stations.Count - 1;
            if (last > 600) throw NotYet("along this path closely enough (the profile's motion along one stretch could not be followed)");
            var moves = stations.Select(motion).ToArray();
            surfaces = new List<LoftSurface>();
            for (int i = 0; i < sides; i++)
            {
                // (The first and last copies are the two outlines' own edges.)
                var curves = Enumerable.Range(0, last + 1).Select(k => k == 0 ? from[i].Edge.Curve! : k == last ? to[i].Edge.Curve! : pattern[i].Edge.Curve!.Transformed(moves[k])).ToList();
                surfaces.Add(new LoftSurface(curves, Enumerable.Repeat(starts[i], last + 1).ToArray(), Enumerable.Repeat(stops[i], last + 1).ToArray(), stations.ToArray(), 3, local: true, kinks));
            }
            double worst = 0;
            for (int k = 0; k < last && worst <= fit; k++)
            {
                double t = 0.5 * (stations[k] + stations[k + 1]);
                var move = motion(t);
                for (int i = 0; i < sides && worst <= fit; i++)
                    foreach (double u in new[] { 0, 0.25, 0.5, 0.75, 1 })
                        worst = Math.Max(worst, Vec3d.Distance(move.TransformPoint(pattern[i].Edge.At(starts[i] + u * (stops[i] - starts[i]))), surfaces[i].At(u, t)));
            }
            if (worst <= fit) break;
        }
        // The edge up the stretch at each corner of the outline: the line of the surface that starts there, at
        // its u = 0 (which is the line at u = 1 of the surface that ends there).
        var rails = new List<Edge>();
        for (int i = 0; i < sides; i++) rails.Add(new Edge(surfaces[i].LineAlongV(0), 0, 1, Lofts.Start(from[i]), Lofts.Start(to[i])));
        var faces = new List<Face>();
        for (int i = 0; i < sides; i++)
        {
            var loop = new Loop(new[]
            {
                Lofts.OnSection(from[i].Edge, from[i].Forward, 0, true),
                Make.Iso(rails[(i + 1) % sides], true, false, 1),
                Lofts.OnSection(to[i].Edge, to[i].Forward, 1, false),
                Make.Iso(rails[i], false, false, 0),
            });
            faces.Add(Face.Make(surfaces[i], !reversed, new[] { loop }));
        }
        return faces;
    }
}
