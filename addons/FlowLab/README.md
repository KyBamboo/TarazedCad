# FlowLab — the Flow workspace (water and airflow) for TarazedCad

FlowLab works out how air or water moves round a design, or through it. It has two kinds of study:

* **Wind Tunnel**: the design held still in moving air or water. It gives the drag and lift in newtons, their
  coefficients, and the flow round the design.
* **Pipe Flow**: fluid through a passage of the design, in at one opening and out at another. It gives the pressure
  drop, the flow rate and the speeds along the way.

On the desktop it is an add-on (`FlowLab.dll` in `<TarazedCad>\addons\`). The browser version has it built in: the
same workspace, studies and pictures, with the solver run a slice at a time between frames (the page has one
thread), so a new study there starts at Quick. Results are the same files either way: a study worked out on the
desktop opens on the page drawn and up to date, and one run on the page opens on the desktop the same.

## Samples

Three samples (File > Open Sample, or the Welcome dialog's More examples) each build a design and its study and
bring the study's result with them (`samples/flow/*.flow`, worked out by the same lines at Quick and refused if the
script no longer makes that design), so they open showing the flow:

| Sample | What | At Quick |
|---|---|---|
| `flow_pipe` Pipe flow | water at 0.04 m/s through a 12 mm passage with six bends in a manifold block (Reynolds 480, smooth) | 7.26 Pa, 0.262 L/min; 16 cells across the bore |
| `flow_car` Car in a wind tunnel | a 1:10 model car in air at 25 m/s, half of it worked out (mirror across Y) | drag 9.56 N, Cd 0.833: blocky (the car is 6.7 cells across), rough |
| `flow_enclosure` Enclosure airflow | air from a 50 mm fan opening through a box with a board and parts, out of five 10 mm vent slots | 2.67 Pa, 106 L/min; where the air hardly moves is where heat would stay (no heat in it) |

They are at Quick so their stored results stay small (about half a megabyte each; the car at Coarse would be 1.7 MB)
and a Run is short. Pick Coarse or Medium and Run for a closer answer. The car opens looking at it from the front
left, its section cut to the car and its wake, streamlines over the roof (`ops.wm.look` in the script).

## The workspace

Pick **Flow** on the workspace button at the left of the toolbar (where Design, Render and Drawing are). Flow
studies live in the Flow workspace's own timeline. The design they look at is modelled in Design. To turn the whole
thing off, untick **Flow Simulation** in Settings > Features.

| Toolbar | What |
|---|---|
| STUDY | **Wind Tunnel**, **Pipe Flow**: add a study (its dialog sets it up). |
| RUN | **Run**: work the selected study out in the background. **Stop**: end it early; it keeps what it has. |
| VIEW | **Section Plane**, **Streamlines**, **Surface Pressure**: show or hide each. **Speed / Pressure**: what the colours show. |

Under the 3D view, the **Flow** panel shows:

* the study's state (not run yet, running and how far, settled, stopped, out of date)
* its numbers
* the colour scale as swatches with their values
* its notes

The study's dialog shows the numbers and the notes in full.

### Wind Tunnel

| Setting | |
|---|---|
| Fluid | Air or water at 20 °C, or Custom (density in kg/m³, viscosity in mm²/s). |
| Speed (m/s) | How fast the fluid comes at the design. |
| Flow Direction | ±X, ±Y or ±Z. Lift is measured upward: +Z, or +Y when the flow is along Z. |
| Mirror | For a design that is the same on both sides of its middle across an axis: only one half is worked out, so the same cells are finer. |
| Resolution | Quick, Coarse, Medium or Fine (about 60 thousand, 250 thousand, 1 million or 2.5 million cells). Quick is a first look (and the page's start); Cell Budget sets a number of its own. |
| Bodies | The bodies the fluid meets. With none picked, every visible solid body. |

The tunnel is a box round the design:

* 2.5 sizes of room ahead and beside, 5 behind (a size is the design's width across the flow, or half its length
  if that is more);
* sides the fluid slides along, the fluid coming in evenly at one end and leaving at the other.

There is no ground: the design is held in open air. A design standing on the ground (a car, a building) is worked
out as if lifted clear of it.

### Pipe Flow

| Setting | |
|---|---|
| Fluid | As above (water by default). |
| Inlet, Outlet | Pick in the view the rim of each opening, or the flat face the opening is in. In a script, use Inlet Side / Outlet Side instead. |
| Given | The mean speed in (m/s), or the flow rate (L/min). |
| Resolution | As above, but counting only the fluid cells. A pipe inside a block is mostly solid, and only the fluid is kept, so the bore gets many more cells. |

Each opening must be on the outside of the design's box, facing along X, Y or Z, as a pipe's ends are. One that is
not is refused in a plain sentence. The fluid fills the space joined to the inlet; everything else is solid.

### Running a study

**Run** works the study out in the background. While it runs:

* a thin bar along its timeline entry fills;
* the Flow panel says how far along it is (steps and time);
* every few seconds the pictures are drawn again from what it has so far.

When it ends, the result is kept in the design file (the design then needs saving) and the status line gives the
numbers. A run ends when its numbers settle; flow that keeps swinging (eddies behind a bluff body, the separation
behind a pipe's bends) ends when its averages settle, and says how much it swings. A run that reaches its step limit
is still called settled if the average over the last quarter of the run agrees with the quarter before within 0.5 %. **Stop** ends it early and keeps what it has, marked as stopped before settling. Closing the design's tab
stops its runs.

The result is kept with a key of everything it was worked out from: the study's settings and the shape of the
bodies. When either changes, the study carries an orange mark on its timeline entry and on its pictures' rows in the
Browser, with the tooltip "out of date — Run again". There is no pop-up, and the old result stays drawn until it is
run again. Display settings (the section, streamlines, colours) are not part of the key.

In a script, `ops.flow.run(study="…", wait=True)` runs to the end before going on.

### What is drawn

| Picture | What it shows |
|---|---|
| Section plane | A plane through the fluid, coloured by speed or pressure. Section Across sets its axis (Auto: a tunnel's side view, the thinnest way through a pipe's box). Section Offset sets how far it is from the design's middle; or drag its handle (the blue ball) in the view. |
| Streamlines | Paths the fluid takes, from across the inlet (pipe) or from a rake ahead of the design (tunnel), coloured by speed or pressure. |
| Surface Pressure | The design's own surface, coloured by what the fluid does just off it. |

The pictures are time averages: the speed and pressure in every cell averaged over the same stretch of flow the
numbers are averaged over (the last pass of the fluid through the grid, or the last two when the flow swings), so
they show what the numbers say. The colour scale, with its values in m/s or Pa, stands down the left of the 3D view
while any picture of the study is shown.

Colours run from dark blue (low) through green to dark red (high):

* speed: from 0 to the 99.5th percentile of the fluid's speeds;
* pressure: from the 0.5th to the 99.5th percentile.

Pressures are measured from the outlet's pressure.

## What the numbers are

| Number | Meaning |
|---|---|
| Drag, Lift, Side force | The force of the fluid on the bodies (N), along the flow, up, and across. |
| Cd, Cl | Drag and lift over (½ × density × speed² × frontal area). The frontal area is the design's outline seen from ahead. |
| Pressure drop | Inlet pressure minus outlet pressure (Pa). |
| Flow rate | What leaves at the outlet (L/min). In and out are checked to agree. |
| Reynolds number | Speed × size / viscosity. The size is the design's width across the flow (tunnel) or the inlet's diameter (pipe). Below about 2300 in a pipe the flow is smooth (laminar); far above it, turbulent. |
| Fastest | The highest speed anywhere in the fluid. |

## Limits

These are said in each result's notes, with numbers:

* **No free surface.** There are no waves, no filling and no boat at the waterline. The fluid fills its space. A
  body fully under water is fine.
* **No heat.** Speeds and pressures only.
* **Low speed only.** Air above Mach 0.3 (103 m/s) is refused: the solver treats the fluid as not squeezing.
* **Parts thinner than a cell are not seen.** Wings, fins and thin walls disappear on a coarse grid. The notes say
  how much of the design's volume that is. Above 10 % they say plainly that drag and lift leave those parts out.
* **Coarse grids are rough.** Measured against known answers:
  * Smooth flow, well resolved: flow between plates within 0.2 %; a round pipe against Hagen–Poiseuille within 1 %;
    sphere drag at Reynolds 20 and 100 within 3–6 %.
  * Sphere drag at Reynolds 10 thousand to 100 thousand: 40–70 % high on Coarse (9 cells across), 10–30 % high on
    Medium (15 cells).
  * Smooth flow on a coarse grid needs a modelled viscosity to stay stable. Its share of the fluid's own viscosity
    beside the walls is given in each result's notes, and it raises a pipe's pressure drop by a third to all of that
    share. A straight channel 10 cells across read 6 % to 120 % high as the share went from 9 % to 160 %.
  * A 12 mm channel with four bends (Route Pipe cut through a block), water at 0.1 m/s, Reynolds 1200, against
    22.3 Pa, the value four grids point to (their error falls as the cell size squared):

    | Fluid cells | Cells across the bore | Share | Pressure drop | High by |
    |---|---|---|---|---|
    | 25 thousand | 13 | 111 % | 35.3 Pa | 58 % |
    | 50 thousand | 17 | 76 % | 30.0 Pa | 35 % |
    | 100 thousand | 22 | 56 % | 27.0 Pa | 21 % |
    | 250 thousand (Coarse) | 29 | 37 % | 24.9 Pa | 12 % |
    | 1 million (Medium) | about 46 | | about 23.4 Pa | about 5 % (from the trend, not run) |

    So at Reynolds 1200 Coarse reads about 12 % high and Medium about 5 %. The flow behind the bends keeps swinging
    (6–13 %) at that speed, so such runs end at their step limit with steady averages.
  * Turbulent pipe flow (Reynolds above about 2300) is not yet checked against measured pipe friction.
* **Openings** must be on the outside of the design's box, facing along X, Y or Z.
* **Speed of a run** (this solver on the processor; a graphics-card version is the next stage): about 10–20 million
  fluid cells a second on a 2-core machine, roughly in step with the number of cores on a bigger one. Coarse runs
  take minutes there; Medium and Fine can take an hour or more. In the browser, about 8.5 million a second (one
  thread, measured in headless Chrome on the same machine): a tunnel at Quick in under a minute and a half, the pipe
  sample at Quick about five minutes.
* **Narrow openings make a run slow.** Where a passage narrows the fluid speeds up, so the solver slows its own step
  by the square of how much narrower the narrowest place is than the inlet, measured across its width. That is right
  for a nozzle but too strict for several slots side by side whose area together is no smaller than the inlet's: the
  enclosure sample's 10 mm slots against its 50 mm opening make each pass about eight times as many steps (35
  minutes at Quick on a 2-core machine, so far longer in the browser).

## How it works

The fluid is worked out with the lattice Boltzmann method (D3Q19) on a grid of cubic cells:

* the solid cells are filled from the bodies' triangles;
* walls sit where each surface really crosses between cells (interpolated bounce-back);
* TRT collision, regularized at very low viscosity;
* Vreman or Smagorinsky modelled viscosity where the grid is too coarse for the flow.

Pipe studies keep only the fluid cells, each with a list of its neighbours, so a pipe inside a big block costs
memory for the pipe and not for the block.

The solver is `addons/FlowLab/FlowLab.Core` (no references); `addons/FlowLab/FlowLab` is the workspace. Tests:
`tests/TarazedCad.FlowLab.Tests`.
