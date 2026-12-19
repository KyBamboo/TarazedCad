# TarazedCad architecture

TarazedCad is a parametric solid modeller with Fusion 360's workflow (sketch → feature timeline → bodies,
browser, timeline with roll-back, command dialogs, ViewCube, render workspace) built on Blender's software
architecture (DNA/RNA, operators, depsgraph, memfile undo, editors in areas, add-ons).

## Blender concept → TarazedCad

| Blender | TarazedCad | Where |
|---|---|---|
| DNA (plain data structs, `.blend` serialisation) | `Document`, `Feature` subclasses, `UserParameter`, `ComponentData`, `BodyMeta`, `RenderSetup` — plain C# data, JSON-serialised | `Core/Data`, `Core/Features` |
| RNA (reflection: properties, ranges, subtypes, UI names) | `[Prop]` attribute + `RnaStruct`/`RnaProperty` (get/set with unit-aware conversion, `ShowIf`, subtypes; enum labels from `[Display(Name = …)]`, else split words) | `Core/Rna` |
| `bpy.ops` operators (`poll`/`invoke`/`execute`/`modal`, REGISTER/UNDO flags) | `Operator` + `[Operator("cat.name")]`, `OperatorRegistry`, `CadSession.Call` | `Core/Ops` |
| Depsgraph + copy-on-write evaluation | `Evaluator`: timeline evaluated feature by feature, state after each feature cached under a hash chain; `EvalState` is the evaluated (never saved) data | `Core/Eval` |
| Memfile (global) undo | `UndoStack` of compact document snapshots; evaluation cache makes undo/redo instant | `Core/Session/History.cs` |
| Info editor / reports | `Journal` (every registered operator call, in console syntax) | `Core/Session/History.cs` |
| Python console | `ConsoleInterpreter` (`ops.x.y(...)`, `param a = expr`, `= expr`) and `.apxs` scripts | `Core/Scripting` |
| Add-ons | `IAddon` DLLs in `addons/` registering operators, features, menus, toolbar buttons, keymaps; and whole workspaces (below) | `Core/Registry`, `addons/GearAddon`, `addons/FlowLab` |
| Add-on workspaces | A workspace an add-on brings (`WorkspaceDef`: Flow): its own toolbar groups, its own **lane** of the timeline, its own panels, its own balls in the 3D view. All of it is data in `Core` (no add-on references the UI): a panel is a `FlowChart` or a `Sheet` built from the session each frame, and what the user does in one goes back as operator calls. `UI` draws them generically (`ChartPanel`, `SheetPanel`, the view's markers) | `Core/Registry/UiRegistry.cs`, `Core/Charts`, `UI/Editors/ChartPanel.cs`, `SheetPanel.cs` |
| `wmWindowManager`, screens, areas, regions, editors (space types) | `Workbench`, docks with switchable editors (`SpaceType`), `Editor` base class | `UI/Screen`, `UI/Editors` |
| Interface toolkit (`uiLayout.prop`, panels, menus, popups) | Immediate-mode `Ui` + `Layout` + `PropDrawer` (RNA-driven widgets) | `UI/Toolkit` |
| GPU module / draw manager | `IGpu`/`GlGpu`, `ViewportRenderer` (offscreen colour + ID buffers) | `UI/Viewport` |
| GHOST (OS abstraction) | `TarazedCad.Platform`: Win32/WGL and GLFW backends, GL loader, TrueType rasteriser, 2D renderer | `Platform` |
| Preferences → System → Cycles render devices (choice of GPU) | `Platform/Win32/GraphicsCards.cs`: OpenGL cannot choose a card, so the choice (Any, Power saving, High performance) is written as Windows' own per-program preference (`HKCU\Software\Microsoft\DirectX\UserGpuPreferences`, read by Windows when a program starts) and TarazedCad starts itself again; the names behind the two classes come from DXGI (`IDXGIFactory6.EnumAdapterByGpuPreference`) asked in a child process (`TarazedCad.exe --gpu-names`), so that a faulty driver cannot take the application down | `Platform`, `App/Program.cs`, `UI/Editors/PropertiesEditor.cs` |
| Keymaps | `UiRegistry.KeyMap` built from operator/feature attributes, contexts (global, sketch) | `Core/Registry` |
| Cycles (CPU and GPU devices) | `PathTracer` (CPU, or `GpuTracer`: the same integrator as an OpenGL 4.3 compute shader — persistent threads, one path vertex per loop iteration, vec4 triangles and BVH nodes — on a render thread with a hidden context; `AutoDevice` times both on a render's first passes and keeps the faster, `RenderBenchmark` times them on request) + `PhotoBoxEnvironment` + `MaterialLibrary` | `Render` |

## Fusion concept → TarazedCad

| Fusion | TarazedCad |
|---|---|
| Timeline, roll-back marker, suppress, edit feature, reorder | `Document.Features` + `Document.Marker`, `timeline.*` operators, `TimelineBar` |
| Feature health (yellow/red) | `FeatureHealth` per feature; failing features contribute nothing and the rest still computes |
| Change Parameters (user + model parameters, expressions with units) | `ParameterTable`, `Expr` (every dimension/feature value is a named model parameter `dN`) |
| Command dialog with selection inputs and live preview | `FeatureEditSession` + `FeatureDialog` (RNA-generated) |
| Picking a command's edges and faces while its preview is shown | `CadSession.InputState` (the design just before the feature, from `EvalResult.Before`); the viewport draws `State` but picks from and marks the selection on the input bodies (`BodyDraw.InputMesh`) |
| A record of what was done and what failed | `ActivityLog` → `TarazedCad.log` (commands as script lines, messages, failed features with their settings; earlier runs kept as `TarazedCad.1.log` … `.5.log`) |
| Sketch with constraints & dimensions, profile detection | `TarazedCad.Sketch` (`SketchModel`, LM solver, DOF analysis, region finder, trim/extend/fillet/offset) |
| Operation drop-down (New Body / Join / Cut / Intersect) | `EvalContext.ApplyOperation`. Join with no bodies named takes those the tool really meets: `PlainlyApart` first (mesh against mesh, v87; a whole union only to learn that a block is nowhere near a body of a thousand hollows froze the window), then `Meets` (the union has fewer pieces than the two apart) |
| Browser (origin, bodies, sketches, construction, components) | `BrowserEditor` |
| Insert / Open STEP with assembly structure | `ImportFeature` (file embedded in the design) + kernel or pure C# STEP reader |
| Version history | Every save marks a version; `HistoryStore` keeps *every* committed state (including undone branches) inside the `.apx` file |
| Render workspace, appearance library, in-canvas render | `RenderViewEditor`, `AppearanceEditor`, `PathTracer` |

## Evaluation model

```
Document (DNA) ──ParameterTable.Build──► parameter values
     │
     ▼  for each active feature (timeline order)
 hash = H(previous hash, feature JSON, evaluated expression values)
     ├─ cache hit  → reuse EvalState snapshot
     └─ cache miss → Feature.Evaluate(EvalContext) on a copy of the previous state
                     (kernel calls; errors become FeatureHealth.Error, evaluation continues)
     ▼
 EvalState (bodies with kernel shapes + lazy tessellation, solved sketches, construction geometry)
```

Shapes are immutable, so snapshots are shallow copies. Because the cache key is content based, undo, redo,
history restore and timeline roll-back usually recompute nothing.

## Modification history (three levels)

1. **Undo stack** (session): Ctrl+Z/Ctrl+Y over full document snapshots; "Undo History" jumps to any step.
2. **Parametric timeline**: drag the marker to roll the design back to any feature; edit any feature and
   everything after it recomputes; suppress, reorder or delete features.
3. **Persistent history** (`HistoryStore`): every committed state is appended (states undone and then
   superseded remain as branches), stored compressed inside the `.apx` archive, browsable in the History
   editor, and restorable non-destructively (restoring records a new state). Saves mark named versions.
   The **journal** records every operator call with its arguments in console syntax, so sessions are
   auditable and replayable.

## Timeline lanes and add-on workspaces (v93)

A feature type belongs to a **lane** of the timeline (`[Feature(..., Lane = "rf")]`; `""` is the design itself).
The document keeps one list of features, evaluated in order as before, with one rule added: a lane's features
stand together, the design's first (`Document.InsertFeature` puts a new feature into its own lane wherever the
marker is; `timeline.reorder` keeps a feature within its lane; `Document.SortLanes` sorts apart a design saved
before lanes existed, on open). So an add-on's features are always worked out on the finished design, and no
design feature can come to depend on one.

A workspace shows one lane: the timeline bar draws the stretch `Document.LaneRange(lane)` and turns its own
marker positions into the document's single marker. Rolling the design back rolls every later lane back with
it; rolling an add-on's lane back leaves the design whole (its start is the design's end).

What an add-on's features draw is display-only bodies like any other, each knowing the feature that made it.
`Document.ShownLane` says which lane is on show beside the design (`null` = all, for scripts and tests; set by
the window through `CadSession.ShownLane` as the workspace changes), and `ExportOp.BodyIsVisible`, the one
test every view, render and export already used, honours it. Every lane is evaluated whatever is on show.

The window's part is generic. `Workbench.Addon` is the open add-on workspace; the toolbar draws the groups
registered under its key, the left and bottom docks draw its `PanelDef`s as tabs (with the Browser, Console and
Info), and the 3D view draws its `ViewMarker`s over the scene and sends a click on one back as its operator.
A modal operator that implements `IModalPointOperator` (Place Reading) gets every click in the view as the ray
under the cursor.

### Undo for each workspace (v95)

Undo is still one stack of whole-document snapshots with one position in it (`UndoStack`), and each step now
carries the lane of the workspace it was taken in. Ctrl+Z takes back the open workspace's last step. When that
is also the last step of all, nothing is different from before. When the other workspace has done things
since, the step is first carried to the end of the done steps: every step after it is worked out again without
its change (`DocumentMerge.Rebase`), and it becomes the last step, ending in the state the document is in. Then
it is undone the ordinary way. Redo mirrors that. So the stack stays a plain line of steps, and with a single
workspace (or no window: scripts, tests) the code path is the old one.

`DocumentMerge.Rebase(state, from, to)` makes the change from → to to a third state, on the document's JSON:
property by property, dictionary entry by entry, and item by item for lists whose items have an Id (features,
components). Where both the change and the third state altered the same thing, the third state's is kept: what
was done since is not undone by taking an older step out. The counters that hand out names never go back in a
rebase, so a name freed by one step cannot meet its old owner when that step is redone.

### What an add-on's features may ask of the document (v95)

- `Feature.Shown(doc)`: whether what the feature draws is on show. Asked in `ExportOp.BodyIsVisible`, with the lane on show.
- `Feature.PreferredIndex(doc)`: where a new feature of the kind goes when nothing says otherwise (a coupler
  goes above the transmitter that reads it).
- `ViewMarker.DragOp`: a ball in the 3D view that can be dragged; let go, its operator gets the line of sight
  under the cursor and decides where on it the ball goes.

### What v96 added for add-on workspaces

- `ViewMarker.MoveOp`: the selected ball carries X/Y/Z handles (`View3DMarkerHandles.cs`, the same arrows and
  squares as the Move/Copy gizmo, hit-tested the same way). A handle moves the ball along one axis or in one
  plane, snapped to whole millimetres; let go, the operator gets the point the ball was moved to (`tx`, `ty`,
  `tz`). The ball's label is drawn with the handles, in the first of four places no handle crosses.
- `Sheet.Field`: a value of the whole sheet typed in a box above the rows; typed
  over, its operator gets `value`. `Sheet.Column.Field` names a column to the edit operator (so columns can be
  added without renumbering scripts), and `Sheet.Column.Aside` takes a column out of the Tab order.
- `PanelDef.Size`: the width (left) or height (bottom) a panel asks its dock to start with.
- A feature dialog taller than the 3D view scrolls its inputs between the title bar and the OK/Cancel strip
  (`FeatureDialog.Draw`): before, a long dialog in a short window lost its buttons below the view.

### The endless mouse (v96)

A drag that must not stop at the edge of the screen (the ViewCube, a number dragged up or down) asks for it each
frame with `Ui.HoldMouseEndless()`; after the frame the host passes `Ui.EndlessMouseWanted` to
`IPlatformWindow.SetEndlessMouse`. While it is on the cursor is hidden and held, `MousePosition` stands still,
and mouse-move events carry only the travel (`DeltaX`, `DeltaY`). So such a drag goes by `UiInput.MouseDelta`
and never by the difference of two positions (`Ui.NumberField` adds its travel up for this reason). It turns on
only while a button is held in the focused window and ends with the last button or the focus.

- GLFW: `GLFW_CURSOR_DISABLED`. GLFW hides the cursor, reports an unbounded position, and puts the cursor back
  where it was; `GlfwWindow` passes on the difference between two reports.
- Win32: the cursor's screen position is remembered, the cursor hidden (`SetCursor(null)`: no `WM_SETCURSOR`
  comes while a button holds the capture) and parked at the middle of the client area. Each `WM_MOUSEMOVE` asks
  `GetCursorPos` (not the message's own coordinates, which may predate the last parking), reports the offset from
  the parking point as travel, and parks the cursor again; the move that parking causes has no offset and is
  dropped. Turning it off puts the cursor back where it was hidden.


## Adding a modelling tool

```csharp
[Feature("boss", "Boss", Category = "Create", Icon = "cylinder", Shortcut = "B")]
public sealed class BossFeature : Feature
{
    [Prop("Face", Subtype = PropSubtype.PlaneSelection)] public PlaneRef Plane { get; set; } = PlaneRef.XY;
    [Prop("Diameter", Subtype = PropSubtype.Distance)] public Expr Diameter { get; set; } = "10 mm";
    [Prop("Height", Subtype = PropSubtype.Distance)] public Expr Height { get; set; } = "5 mm";

    public override void Evaluate(EvalContext ctx)
    {
        var frame = ctx.ResolvePlane(Plane);
        var tool = ctx.Kernel.Cylinder(frame, ctx.Length(Diameter) / 2, ctx.Length(Height));
        ctx.ApplyOperation(tool, FeatureOperation.Join);
    }
}
```

That class alone produces: operator `feature.boss` (scriptable as `ops.feature.boss(diameter="12 mm")`),
a toolbar/menu entry, keyboard shortcut, an auto-generated command dialog with live preview and selection
input, two model parameters, a timeline entry, undo steps, journal entries and JSON persistence. Ship it in
the core or as an add-on DLL (see `addons/GearAddon`).

Removing a tool: saved designs name each feature by its id (`"$type": "boss"`), so keep the id with a
`RetiredFeature` subclass that only gives the reason, marked `[Feature("boss", "Boss (removed)", Retired = true)]` (see
`Features/RetiredFeatures.cs`, which does this for the sheet metal tools that are not back yet). Old designs then open
with the feature as a placeholder that keeps its saved inputs, makes nothing and shows why on the timeline; it gets no
operator or menu entry. Bringing a tool back is the reverse: a real feature class under the old id reads the old saved
inputs (keep the old property names; unknown ones are carried in a `[JsonExtensionData]` bag and written back).

Sheet metal (`Core/Sheet`, `Features/SheetFeatures.cs`, `Ops/SheetOps.cs`): a sheet body is an ordinary exact solid
plus a record of how it was folded (`SheetRecord` in `EvalState.Sheets`: the rule's values, the plates with a frame
on their top face, the bends with axis, radius and angle). The record is never saved; the features rebuild it when
they are evaluated, and it follows the body through moves and copies. Edge Flange makes the bend and its wall as one
cross-section swept along the edge and joined on. `SheetUnfold` lays the body flat from the record by the bend
allowance formula, reads each plate's outline from the solid's own faces (`IGeometryKernel.FaceProfile`) and joins
plates and bend strips with `ExactRegionBoolean`; every face of the solid must be accounted for or the body is refused.

## Kernels

`IGeometryKernel` is the only geometry API features use.

* **The Tarazed kernel** (`TarazedCad.Kernel.Brep`): TarazedCad's own exact B-rep kernel, in C#. A body is a set of
  faces on exact surfaces (planes, cylinders, cones, spheres, tori, splines) bounded by exact curves. It makes solids
  from sketches, joins and cuts them, shells, drafts, sweeps and lofts them, rounds and chamfers their edges, and
  reads and writes STEP. Where it cannot make a shape it declines with its reason: it does not hand back a body that
  only looks right.
* **The mesh kernel** (`TarazedCad.Kernel.Mesh`): a second, faceted kernel in C#, where every body is a closed mesh
  of flat triangles. `--kernel mesh` runs on it.

## Sketch solver

`SketchModel` stores points, curves (line, circle, arc, ellipse/elliptical arc, fit-point spline) and
constraints in one id space. `Solve` builds a `SolverSystem`:

* **Parameters**: point coordinates, circle radii, ellipse minor radii, plus auxiliary curve parameters
  (contact angle on an ellipse, the parameter of a point on a spline). Fixed points, projected geometry
  and `Fix` constraints become constants.
* **Equations** are written once with forward-mode dual numbers (`Ad`), giving exact Jacobian rows.
  Spline equations depend on every fit point; they use "composite" equations whose fit-point partials are
  central differences of the whole residual, so the moving interpolation basis is captured too.
  Tangency at a shared (or coincident) end point is written as parallel directions — the distance form
  has a zero gradient at the solution there.
* **Sense** (`SkConstraint.Sense`) records the configuration at creation (side of a line, internal vs
  external tangency, sign of an angle) so a solve never flips geometry to the mirror solution.
* **Solving** splits the system into connected components and runs Levenberg–Marquardt with
  minimum-norm steps (`Jᵀ(JJᵀ+μI)⁻¹f`), so under-constrained geometry moves as little as possible.
  Dragged entities get a small column scale, so the solver prefers to move everything else.
* **To the last digits**: a component counts as solved when its largest residual is within `Tol` (1e-9 of the
  sketch's size), but the run does not stop there. Bodies are made from a sketch's numbers, and a sketch left at
  its tolerance has lines 1e-7 mm out of level and corners that far off the circles they are on; the kernels
  then have faces a thousand-millionth of a turn off square (see *Tools that touch* below for what that costs).
  So the solver goes on (`DenseSolver.Solve`, "polish"): up to six more steps, each of which must at least halve
  the largest residual, down to rounding. A polishing step longer than 1000 × `Tol` is not taken: where the
  equations nearly depend on each other the step would run off along the direction they leave free, to another
  sketch that also fits, and polishing must never move a sketch. The profile finder (`FindRegions`) then gives
  each corner one place (the end of a curved piece if one ends there, else a point within a line running through,
  else the first seen) and redraws the straight pieces to it, so that the profiles on either side of a line
  agree to rounding about where its ends are; and it sorts the pieces that leave a corner with a direction a
  hair short of a full turn beside those at 0, which is where a circle touching a level line leaves the touch.
* **Conflicts**: if a component does not converge, rows implied by earlier rows (incremental
  Gram–Schmidt) are dropped first (`OverConstrained`, reported with the rows they depend on); if it still
  fails, the newest constraints are dropped until it converges and then put back one at a time
  (`Inconsistent`). Everything else still solves.
* **DOF / fully constrained**: Gauss–Jordan elimination of the Jacobian at the solution; a parameter is
  determined when its null-space row is zero. Fully constrained entities are drawn black, as in Fusion.
* `WouldOverConstrain` checks whether a new constraint's rows are implied by the existing ones — dimension
  tools use it to create a driven (reference) dimension instead, like Fusion.

`FindRegions` builds the planar arrangement of the non-construction curves (all intersections and
T-junctions split, overlaps merged, dangling edges pruned), traces faces with the half-edge "next
clockwise" rule, and nests separate curve groups as holes of the smallest enclosing face.
