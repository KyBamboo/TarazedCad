using System.Diagnostics;
using TarazedCad.Imaging;

namespace TarazedCad.Rendering;

// A render worked in steps, for a host that has one thread and must draw its frames in between (the browser version:
// a page's worker). The desktop does not use this: its renders run on other threads through Render / RenderProgressive.
//
// The same tracer, not a second one: the same passes (Schedule), the same tiles and the same per-pixel code
// (RenderTile), on the calling thread, a row of a tile at a time, for as long as the caller allows; then the caller
// draws a frame and comes back. A pixel's samples depend only on the seed, the pixel and the sample's number, and each
// pass adds its sum to the film once, so the finished picture is the very one Render gives for the same settings.
public sealed partial class PathTracer
{
    /// <summary>Where a render in steps has got to.</summary>
    private sealed class StepState
    {
        public List<int> Schedule = new();
        public int Pass;                 // the pass being traced (index into Schedule)
        public int Tile, Row;            // the next piece of it: this row (counted from the tile's top) of the Tile-th tile in Order
        // The tiles are not taken top to bottom but spread over the picture (each next one about 0.62 of the way
        // round from the last), so that the first second of work is a fair sample of the whole picture, for the
        // caller's estimate, and a preview fills in evenly. The order changes nothing in the result.
        public int[] Order = Array.Empty<int>(), Rank = Array.Empty<int>();
        public int Done;                 // samples per pixel in the film from the passes that are complete
        public long Rays;
        public double TraceSeconds;      // time spent inside Step
        public readonly Stopwatch Clock = Stopwatch.StartNew();   // time since BeginSteps, the waits in between included
        public bool Finishing, Finished;
        public Image? Final;
    }

    private StepState? _steps;

    /// <summary>
    /// Starts a render that is worked by <see cref="Step"/>. It always traces on the processor (a tracer set up for a
    /// graphics card gives the card up here). A render in steps that was under way is forgotten.
    /// </summary>
    public void BeginSteps()
    {
        lock (_runLock)
        {
            if (_disposed || _scene == null || _integrator == null) throw new ObjectDisposedException(nameof(PathTracer));
            if (_gpu != null) { _gpu.Dispose(); _gpu = null; _race = null; _autoTiming = false; Device = "CPU"; }
            int px = _w * _h;
            _acc = new float[px * 4];
            _aov = _st.Denoise ? new float[px * AovStride] : null;
            _lum = _st.Denoise ? new float[px * 2] : null;
            _catch = _integrator.UsesCatcher ? new float[px * 3] : null;
            var s = new StepState { Schedule = Schedule(_st.SamplesPerPixel, _st.MaxSamplesPerPass) };
            int tiles = ((_w + TileSize - 1) / TileSize) * ((_h + TileSize - 1) / TileSize);
            // A stride that shares no factor with the number of tiles visits every tile once.
            int stride = Math.Max(1, (int)(tiles * 0.618));
            while (Gcd(stride, tiles) != 1) stride++;
            s.Order = new int[tiles]; s.Rank = new int[tiles];
            for (int i = 0; i < tiles; i++) { int t = (int)((long)i * stride % tiles); s.Order[i] = t; s.Rank[t] = i; }
            _steps = s;
        }
    }

    private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return a; }

    /// <summary>
    /// Works on the render for about <paramref name="budgetSeconds"/> and returns whether there is more to do. Each
    /// call does at least one row of one tile, however small the budget, so a render always comes to its end. The
    /// last call but one only announces the end (<see cref="StepsFinishing"/>): taking the noise out of the finished
    /// picture is one piece of work that cannot be cut up, and the caller may want to say so before it starts.
    /// </summary>
    public bool Step(double budgetSeconds)
    {
        lock (_runLock)
        {
            var s = _steps ?? throw new InvalidOperationException("BeginSteps first.");
            if (_disposed || _scene == null || _integrator == null) throw new ObjectDisposedException(nameof(PathTracer));
            if (s.Finished) return false;
            var sw = Stopwatch.StartNew();
            if (s.Finishing)
            {
                s.Final = BuildImage(s.Done, _st.Denoise);
                s.Finished = true;
                s.TraceSeconds += sw.Elapsed.TotalSeconds;
                return false;
            }
            int tilesX = (_w + TileSize - 1) / TileSize, tilesY = (_h + TileSize - 1) / TileSize;
            do
            {
                int count = s.Schedule[s.Pass];
                int tile = s.Order[s.Tile];
                int x0 = tile % tilesX * TileSize, y0 = tile / tilesX * TileSize;
                int x1 = Math.Min(x0 + TileSize, _w), y1 = Math.Min(y0 + TileSize, _h);
                int y = y0 + s.Row;
                s.Rays += RenderTile(x0, y, x1, y + 1, s.Done, count, CancellationToken.None);
                if (++s.Row >= y1 - y0) { s.Row = 0; s.Tile++; }
                if (s.Tile >= tilesX * tilesY)
                {
                    // The pass is complete.
                    s.Tile = 0; s.Done += count; s.Pass++;
                    if (s.Pass >= s.Schedule.Count)
                    {
                        if (_st.Denoise) s.Finishing = true;
                        else { s.Final = BuildImage(s.Done, false); s.Finished = true; }
                        break;
                    }
                }
            }
            while (sw.Elapsed.TotalSeconds < budgetSeconds);
            s.TraceSeconds += sw.Elapsed.TotalSeconds;
            return !s.Finished;
        }
    }

    /// <summary>Seconds a render in steps has spent inside <see cref="Step"/> (the waits between the steps not counted).</summary>
    public double StepsSeconds => _steps?.TraceSeconds ?? 0;

    /// <summary>The render in steps has traced every sample and has only the noise left to take out (the next <see cref="Step"/>).</summary>
    public bool StepsFinishing => _steps is { Finishing: true, Finished: false };
    /// <summary>The render in steps is complete: <see cref="StepsImage"/> is the picture.</summary>
    public bool StepsFinished => _steps?.Finished == true;
    /// <summary>The finished picture of a render in steps (what <see cref="Render"/> returns for the same settings); null before the end.</summary>
    public Image? StepsImage => _steps?.Final;

    /// <summary>How far a render in steps has got, 0 to 1, by samples traced.</summary>
    public double StepsFraction
    {
        get
        {
            var s = _steps;
            if (s == null) return 0;
            if (s.Finished || s.Finishing) return 1;
            int tilesX = (_w + TileSize - 1) / TileSize, tilesY = (_h + TileSize - 1) / TileSize;
            double pass = (s.Tile + s.Row / (double)TileSize) / (tilesX * tilesY);
            return Math.Clamp((s.Done + pass * s.Schedule[s.Pass]) / _st.SamplesPerPixel, 0, 1);
        }
    }

    /// <summary>The progress of a render in steps, as a render on threads reports it after a pass (the pass counted is the last complete one).</summary>
    public RenderProgress StepsProgress
    {
        get
        {
            var s = _steps ?? throw new InvalidOperationException("BeginSteps first.");
            return new RenderProgress(s.Pass, s.Schedule.Count, s.Clock.Elapsed.TotalSeconds, s.Rays / Math.Max(s.TraceSeconds, 1e-6))
            { SamplesPerPixel = s.Done, Rays = s.Rays, Device = Device };
        }
    }

    /// <summary>
    /// The picture as it stands in the middle of a render in steps, noise and all: every pixel divided by the samples
    /// it has so far (the tiles the running pass has been over have more than the rest). A pixel without a sample yet
    /// is left see-through, so the first pass fills the picture in tile by tile.
    /// </summary>
    public Image StepsPreview()
    {
        lock (_runLock)
        {
            var s = _steps ?? throw new InvalidOperationException("BeginSteps first.");
            if (_disposed || _acc == null) throw new ObjectDisposedException(nameof(PathTracer));
            if (s.Final != null) return s.Final;
            if (s.Finishing || (s.Tile == 0 && s.Row == 0)) return BuildImage(Math.Max(1, s.Done), false);
            int tilesX = (_w + TileSize - 1) / TileSize, w = _w, at = s.Tile, row = s.Row;
            var rank = s.Rank;
            // Whether the running pass has been over this pixel: its tile is done, or it is the tile in hand and its row is.
            bool Ahead(int i)
            {
                int x = i % w, y = i / w, r = rank[y / TileSize * tilesX + x / TileSize];
                return r < at || (r == at && y % TileSize < row);
            }
            var img = BuildImage(s.Done, false, Ahead, s.Schedule[s.Pass]);
            if (s.Done == 0)
            {
                var px = img.Pixels;
                for (int i = 0; i < w * _h; i++) if (!Ahead(i)) px[4 * i + 3] = 0;
            }
            return img;
        }
    }
}
