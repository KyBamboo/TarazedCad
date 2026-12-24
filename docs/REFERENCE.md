# TarazedCad: the reference

Everything about building, running and using TarazedCad, and what each version changed. The short introduction
is the [README](../README.md); how the code is put together is in [ARCHITECTURE.md](ARCHITECTURE.md).

[![CI](https://github.com/KyBamboo/TarazedCad/actions/workflows/ci.yml/badge.svg)](https://github.com/KyBamboo/TarazedCad/actions/workflows/ci.yml)

A parametric 3D CAD application in C# (.NET 8) with **Fusion 360's workflow** built on **Blender's
architecture**: sketches with a constraint solver, a feature timeline with roll-back, user and model
parameters, its own exact B-rep kernel (the Tarazed kernel) and a second, faceted kernel, STEP import/export with
assemblies and colours, a complete persistent modification history, and a Render workspace with a
path-traced photo-box studio.

**Open source, under the MIT licence** (see `LICENSE`): Copyright (c) 2026 Kyle Tucker, Tucker.Kyle@Live.com.


The managed code uses **zero NuGet packages** — its own windowing layer (Win32/WGL, GLFW), OpenGL
bindings, TrueType rasteriser, UI toolkit, STEP reader, path tracer and test runner — so it builds offline.

![TarazedCad design workspace](images/ui_design.png)

| Sketch mode | Render workspace (in-canvas path tracing) |
|---|---|
| ![Sketch](images/ui_sketch.png) | ![Render](images/ui_render.png) |

| STEP assembly import | Photo-box render (`--render`) |
|---|---|
| ![STEP](images/ui_step.png) | ![Render](images/rocket_render.png) |

Exploded view with decals for the labels (`samples/satellite.apxs` with its explode steps played, Graphite Studio, AgX High Contrast; the design itself opens assembled):

![Exploded render](images/exploded_render.png)

## Build & run

Requirements: .NET 8 SDK or newer (the projects target net8.0; the .NET 10 SDK builds them too).

**Visual Studio** (2022 17.8+ or 2026, workload ".NET desktop development"): open `TarazedCad.sln`, pick Debug or Release, F5.
`TarazedCad.App` is the first project in the solution, so it is the startup project. The tests are console programs
(no test framework, no NuGet), so they do not appear in Test Explorer: set a test project as startup project and run it,
with a test name as the command-line argument to run just that one.

```bash
dotnet build TarazedCad.sln -c Release
dotnet run --project src/TarazedCad.App -c Release              # interactive UI
dotnet run --project src/TarazedCad.App -c Release -- --demo     # builds the sample rocket
```

* **Version**: the release number is `TarazedRelease` in `Directory.Build.props` (its tag on GitHub is `v<number>`);
  `python3 tools/release_version.py 195` sets it for a release, before the release build. About shows "Version v195",
  with "build" and the git commit the program was built from where the build had git (a build on GitHub: the public
  repository's commit; the page, built from a copy of the source, shows the version alone).
* **Icon**: `assets/icon` (`tarazedcad.ico`, PNGs, an SVG master) is drawn by `python tools/make_icon.py`; it is the
  `TarazedCad.exe` icon (Explorer, taskbar, title bar), the Linux window icon and the app-bar logo.
* **Log**: started by double-click on Windows, TarazedCad writes `TarazedCad.log` next to `TarazedCad.exe`: the start-up
  lines (kernel, graphics driver), then every finished command as the script line that repeats it
  (`ops.feature.fillet(radius="2 mm", edges=[…])`), every warning and error shown, and every feature that failed
  with its message and settings — also one that failed in its dialog and was then cancelled, and the cancel itself.
  The logs of the five runs before are kept as `TarazedCad.1.log` (the last run) to `TarazedCad.5.log`. When something
  goes wrong, that file says what was asked and what the kernel answered.
* **Linux / macOS**: needs GLFW 3.3 (`apt install libglfw3`, `brew install glfw`) and OpenGL 3.3.
* **Windows**: the UI runs on pure Win32 + WGL (no extra DLLs). On a machine without an OpenGL 3.3 driver
  (VMs, Remote Desktop, the Basic Display Adapter), put Mesa's software `opengl32.dll` and
  `libgallium_wgl.dll` ([mesa-dist-win](https://github.com/pal1000/mesa-dist-win)) next to `TarazedCad.exe`
  and set `GALLIUM_DRIVER=llvmpipe`.
* **Kernel**: TarazedCad runs on its own exact B-rep kernel in C#, the Tarazed kernel (`src/TarazedCad.Kernel.Brep`).
  `--kernel mesh` runs on the second, faceted kernel instead, where every body is made of flat triangles. Where the
  Tarazed kernel cannot make a shape it says so and why, and does not hand back something that only looks right.

### Using it (Fusion 360 muscle memory works)

* **Wall Infill** (Modify, new in v82; round walls, picked aim points and printable roofs in v83; struts in v84, fuller in v87; Show Inside in v87): a pattern of
  small hollow cells inside a wall, for 3D printing. A slicer fills a wall that is not printed solid with a
  pattern of its own and offers only a few; this makes the inside of the wall in the model instead, so the part
  is printed at 100 % infill and the pattern is yours. Pick the face of a wall and choose:
  *Cell*: triangle, diamond, oval, ball or drop. *Form*: Round (each cell is a shape of its own, a cone, two
  cones base to base, an egg, a ball or a teardrop, that points anywhere in space; a thick wall gets several
  layers, each set into the hollows of the one before) or Flat (each cell is an outline cut straight through
  the wall from skin to skin and turned within the wall). *Aim At*: where the cells point, "x, y, z" in mm,
  anywhere in space, not only in the wall; several places separated by ";" share the cells, each pointing at
  the nearest. *Aim Points*: the same, picked: sketch points (draw a point in a sketch on any plane and pick
  it with the face, or in the feature's panel). *Cell Size*, and *Smallest Cell* with *Shrink Within*: how
  small the cells get at the place they point at and how far from it they are back to full size; where they
  shrink they are packed more closely. *Web*: the least solid left between two cells and round the edge of
  the face, which is what holds the wall together (smaller is more compact). *Skin*: the solid left on each
  side.
  **Printable.** Everything but the cells is solid, so the only thing the printer lays over nothing is each
  cell's roof. *Print Up* says which way is up on the printer; the part of a cell's skin that faces up within
  45 degrees of level is its roof (steeper holds itself up), measured the short way across, and a cell whose
  roof is wider than *Longest Bridge* (5 mm unless changed; 0 switches the check off) fails the feature with
  the width. A ball's roof is 0.71 of the ball; a cone's is its base when it points down, nothing when it
  points up, a narrow strip when it leans. The *Drop* cell is a ball with a roof at 45 degrees towards Print
  Up: nothing to bridge, at any size. (Solid shapes hung in an emptied wall on struts were considered and not
  built: every one of them needs a support under it that can never be taken out. Hollow cells in a solid wall
  are the form of the idea that prints.)
  **Struts** (v84 flat walls, v85 round ones): *Cell: Struts* is the other way about, for a wall that should be mostly air.
  The wall's core is emptied and tied from skin to skin by slanted struts, every one rising at 45 degrees or
  steeper towards Print Up, so it prints with no support inside. Seen from the side a column of struts is a
  zigzag from one skin to the other and back; the struts do not touch each other, the skins join them, and
  columns stand a *Cell Size* apart. A strut is a *Web* thick. The core is emptied in bays about five Cell
  Sizes long, with a web left between them. A bay's top slopes at the struts' angle, so it is a roof at
  45 degrees and not a flat one; its bottom slopes the same way, but for the lowest row of bays, whose floor is
  level (v87: a floor needs no holding up, and a sloped one there left a solid wedge the length of the wall).
  Bays are laid in rows across Print Up and fitted square by square to what the wall has room for (v87), so
  towards a slanting or round edge a row is shorter, or is two short runs with the edge between them. In a
  wall that stands a row is three turns of the zigzag high or more; in one that lies it is a single turn, and
  the last row's top is level too, the skin over it being bridged like the rest. In a wall that **stands** (45 degrees off level or steeper) the struts are bars a web square and
  nothing at all has to be bridged. In a wall that **lies** the skin on top is a roof, and a printer cannot
  lay a roof on the points of bars: there the struts run the length of the bay as slanted ribs, the roof is
  bridged from rib to rib, and the ribs are stood steep enough that no bridge is longer than *Longest Bridge*
  (down to a web). A plate 60 by 40 by 6 with 0.8 skins: standing, 90 % of its core is air (62 % of the whole
  wall, skins included), 45 bars in 3 bays; lying, 75 % of its core; a round plate of 60 lying, 59 %. (Up to
  v86: 84, 71 and 40 %. What is left solid in a standing wall is the wedge under each bay's sloped roof, which
  cannot be had back without something to hold a flat roof up.) Judged from the finished body's mesh alone, with no knowledge of the layout:
  standing, no triangle of it faces down flatter than 45 degrees but the underside on the bed; lying, the
  pieces of roof are 0.8 and 4.58 mm wide against a limit of 5. A flat wall leaning between about 37 and
  45 degrees off level the wrong way is refused in words (struts there would be many times longer than the
  wall is thick); struts ignore Aim At, Form and Smallest.
  **Struts in round walls** (v85): an upright post's wall, and a ball's (a dome's). The same zigzag, drawn on
  the flat that stands up through the wall from its middle line and turned about that line: a bay is a piece
  of the core turned through part of a turn, a bar a strut turned through just a web. On a ball the wall
  leans more the higher it goes, so every strut is leant for where it is, as near 45 degrees within the wall
  as still rises at 45 degrees or steeper from level; a little below half way up a dome a strut one way
  cannot do that at any sensible length, and the struts there all go the other way, side by side. A ball is
  cut where its wall is 45 degrees off level, along a line straight through the wall there (v87; a level cut
  left a wedge of solid wall all the way round): below, the wall stands, bars, nothing bridged; above, the skin on top
  is a roof, and the struts are ribs running round with the roof bridged from one to the next within
  *Longest Bridge*. The very top (less than two Cell Sizes across) is left solid. Your igloo, post and dome
  picked: 80 hollows, 178 761 down to 101 093 mm³ (107 472 up to v86: each stretch of wall now starts on a
  level floor), in 5 seconds; judged from its STL alone, nothing inside
  the post or the lower dome looks down flatter than 44.9 degrees (a 45 degree slope drawn in flat triangles
  round a bend comes out a tenth of a degree either side), and the 56 pieces of roof in the upper dome are
  0.84 to 4.87 mm across, measured up the dome, against the limit of 5. A hollowed post 40 high holds the
  volume worked out by hand (Pappus: a turned outline takes up its area times how far its middle travels)
  to a hundred-thousandth of a cubic millimetre. Not done, and said in words: a post lying on its side as
  printed; cones, bent pipes and free-form walls (use a cell there).
  **Seen in a real window** (v86): the hollows are all inside the wall, so nothing of them showed while the
  dialog was open and every setting was changed blind. While Wall Infill's dialog is open the body is now
  drawn see-through. To look at it afterwards (v87): tick **Show Inside** on the feature, in its dialog or, with
  the feature clicked in the timeline, straight in Properties, and the body stays see-through until it is
  unticked. It is saved with the design and changes only how the body is drawn: the body, its volume and what
  is exported are the same, and nothing is built again when it is ticked. (Or Inspect > Section.)
  **A longer pass in a real window** (v87): your igloo opened, its dome rounded, hollowed, filled with struts
  (101 092.983 mm³ in Properties, the headless figure), an Aim Point picked by clicking a sketch corner (with
  Smallest Cell 1.5 mm: 168 258.698 mm³, the figure a script gives for that corner), then a sketch, an extrude
  and a fillet beside it. All of it worked, and it showed what no headless run can: with Extrude set to Join,
  the dialog's preview stopped the window for ten seconds and more, because whether the new block met the
  igloo was settled by a whole union with a body of a thousand hollows (now told from their meshes when the two are
  plainly apart, in a few hundredths of a second, and by the union only when they are near each other or one
  is inside the other); an origin plane inside the dome could not be clicked, the dome's face being
  in front of it ("Face 13 is not planar"; a command that takes planes now looks past a round face), nor in
  the Browser while Create Sketch was waiting for it (it can now); Create Sketch with a round face left
  selected failed where it should have asked, and each failed try used up a sketch number; the sketch points
  to pick as Aim Points were not drawn, nor the one picked marked (they are now, while they can be picked);
  Properties described a picked edge by the wrong edge while a dialog was picking (48 mm read as 18); the
  dialog still said "the flat face of a wall"; and the title said "Untitled" with igloo-dome.apx open (a
  design with no name of its own is now called after its file).
  **Flat walls** are laid out on the face: the wall behind it is measured, and cells go only where the body is
  exactly that thick, so nothing is cut over a rib, a boss or the next wall. **Round walls** (a dome, a post;
  round cells only) are laid out along the wall itself: places all over the face, each set in to the depth of
  a layer, are gone through from the bottom up and round, a cell put wherever it is between the skins, a web
  clear of the cells before it, a skin clear of everything else and the body there as thick as the wall. The author's
  igloo with its dome, hollowed 6 mm, takes 962 balls of 4 mm in the wall of its post and dome (counted again
  from an STL export: each 2.000 in radius, no two centres nearer than 4.800, none nearer the skin than the
  skin asked). In the wall of a round post or of a ball the places are worked out from the face's own middle
  line and radius, not from its display mesh (v84): rings a row apart round a post, every other ring turned
  half a step; on a ball, closely set rings gone through from the top down. In v83 they came from the mesh,
  which is not the same to the last digit on every machine, and the same igloo took 903 balls on Linux and
  904 on Windows. (The first build of v84 still differed by one: 962 on Linux, 961 on Windows. Exporting both
  and comparing ball by ball showed 961 in exactly the same places and one missing, the ball at the very top
  of the dome. The check that the body is as thick as the wall under a cell looked along the cell's middle
  line, which at the top of a dome runs exactly through the corner where all the mesh's triangles meet, and
  whether that counts as a hit is decided by the last digit. It now looks along three lines a fiftieth of
  the cell's size to the side, two of which have to agree.) Other curved walls (a cone, a ring, a free-form face) are still laid out from the mesh. Two faces of one wall fill it once.
  A cell that would break into anything fails the feature. The cells are exact bodies cut by the kernel (the
  Tarazed kernel alone does all of it: 2,500 cells in under a second, by adding each as a hollow of its own
  without cutting anything against anything, `BrepKernel.Hollows`), so Inspect, Section, STEP and STL see
  them. Volumes are checked against the cells' own formulas, and which way cones point by where the body's
  weight ends up. Not yet: flat cells on round walls, waves.
* **What the sketch shows is what is drawn.** While a line, rectangle, circle or polygon is drawn its sizes are
  shown in boxes to two places of a millimetre (four of an inch), and the mouse is never on a round number: a
  circle drawn by hand used to come out 100.99867 across and read 101. A click that is not snapped onto anything
  now gives the shape just the sizes shown (the point lands within 0.005 mm of the mouse); a click snapped onto
  a point, a curve or an axis goes where it snapped. And the radius of a picked edge or face (Properties) is
  written in full where the usual three places would hide some of it: "50.499338 mm", not "50.499 mm".
* **Layout**: the app bar has File, Edit, View and Help (Create and Modify are in the Design toolbar and the right-click
  menu) and, on the right, one button that shows or hides the Properties panel (History, Configurations, Console and Info are tabs
  of the bottom panel; A opens the selected body's Appearance section); the Browser is on the left in Design only (Render and Drawing use the full width), and its Document Settings node
  holds the design's name and units and the Interface and KiCad preferences (units: lengths are shown in the chosen unit
  and a bare number typed for a length means that unit — "2" in an inch design is stored as "2 in"; values already
  entered keep their own units, so switching units never moves geometry; scripts keep bare numbers in mm); the right panel is Properties: a selected body shows its name and display options, the inputs of the
  feature that made it (a box's X/Y/Z position, axis and size, an extrude's distance …, editable there with undo),
  Appearance, Decals and Physical Properties. Appearance is a
  section of the selected body's properties (A or "Appearance…" opens it; it goes away with the selection), and with
  faces selected it paints those faces only (see **Appearance on faces** below); File → Import / Export group every import and export. There is no status bar: messages
  (saved, exported, warnings, errors) and the active tool's prompt appear in a small card at the bottom left of the view
  — info fades after 6 s, warnings and errors after 15 s or when clicked. Clicking an open menu's button again closes it. Dragging left/right on a
  number's label changes it (as in Unity: the step grows with the value, Shift finer, Ctrl coarser; plain numbers only,
  expressions with parameters are left alone). The
  window opens centred on the screen.

* **Navigate**: right-drag (or Shift + middle-drag) orbits about the point under the cursor, middle-drag pans,
  the wheel zooms (Blender-style navigation in Preferences); a right-click without dragging opens the command
  menu. Without a middle button (touchpads), drag the ViewCube or pick Orbit / Pan / Zoom on the navigation bar
  and drag with the left button (Esc to finish). **S** or **F3** opens command search.
* **ViewCube**: click a face, edge or corner to look from there, drag the cube to orbit, drag the ring to turn
  about Z; looking straight at a face, the arrows step to the neighbouring faces and roll the view by 90°.
  The corner shows a small **shape** that turns with the view: a car (the default), a plane, the box (the labelled
  cube alone, as it always was), a bird, a boat, a helicopter, a submarine, a house, a dog, a rocket or Santa's
  **sleigh** (Santa in a red sleigh on gold runners, pulled by two reindeer). Every
  shape is set the same way: its nose (the house's door, the bird's beak, the rocket's porthole, the reindeer)
  points to the FRONT face and its roof or back to the TOP face, so the car seen nose-on is the Front view and seen from above
  is the Top view. At rest the shape is drawn alone. With the pointer over it the labelled, see-through box comes
  up round it (it fades in and fades out again when the pointer leaves): its faces, edges and corners are the same
  26 places as the box's own, the one under the pointer is lit and named in the hint ("Front view", "Top Front
  Right view"), and a click looks from there. Dragging, the ring, the arrows, the home button and the axes work
  on every shape as on the box. Document Settings > **View Cube** has the list of the eleven with a small picture
  each, and the checkbox *Show the box when the pointer is over it* (on at first; "Box under the pointer" where
  the panel is narrow). With it off there is no box: a click on the shape goes by the way the clicked part faces,
  to the nearest of the same 26 places (the car's nose gives Front, its roof Top, a door Left or Right, the
  windscreen Top Front), and the hint names the view before the click. Both are kept in `preferences.json`
  (`ViewCube`, a shape's name; `ViewCubeBoxOnHover`), on the desktop and in the browser version alike. From a
  script: `ops.prefs.view_cube(shape="Plane")`, `ops.prefs.view_cube(box_on_hover=False)`, or both at once; an
  unknown name is refused with the list of shapes. `ops.wm.preferences(section="viewcube")` opens Document
  Settings at that panel.
  **At Christmas** (1 December to 6 January, the day by the computer's own clock) the sleigh stands in for the car
  for anyone who never chose a shape: the corner shows the sleigh, and the View Cube panel says so on a line under
  the list. A shape chosen (from the list or `ops.prefs.view_cube(shape=...)`), the car included, is kept all
  year, Christmas or not; the choice is kept as `ViewCubeChosen` in `preferences.json` (a file from before it reads
  as not chosen when its shape is the car, and as chosen for any other shape). Outside the season nothing changes.
  The season's dates are in one place, `src/TarazedCad.UI/Screen/Season.cs` (`From`, `To`); `AllYear = true` there
  keeps Christmas all year (the sleigh by default and the Welcome garland, below). The sleigh is in the list all
  year either way. For tests and pictures the day can be set: `TARAZEDCAD_DATE=2026-12-20` (yyyy-mm-dd) in the
  environment, or `Season.TodayOverride` from code (the UI tests set it to 1 July, out of season, and the season's
  own tests set their days).
  The shapes are small models made in code and drawn into a picture only when the view
  turns, so a still view costs nothing; while the view is turning the picture is a quick one (the same size on
  every screen, fewer samples) and the fine one is made once the view has stood still for 0.15 s. The box is
  drawn exactly as before.
  While the cube or the ring is dragged the cursor is hidden and held in place, so the view keeps turning however
  far the mouse goes; it comes back where it was when the button is let go. The same holds while a number in a
  dialog is dragged up or down (on its label or in its box). Document Settings > Interface > *Endless drag*
  turns this off.
* **Sketch**: Create Sketch → click a plane or planar face (faces highlight under the cursor); on a face, its edges come
  in as projected reference geometry (linked to the body), so its edges and corners can be snapped and constrained to;
  **P** Project brings other body edges or faces in (pick them, Enter or Esc when done). The face a sketch is on, and each
  projected edge, keep to the same face or edge when the body is moved or resized (v193): besides the point where it
  was picked, each notes which face or edge of the body it is, by its place among the body's faces (a flat face: its
  normal and the level of its plane among the flat faces facing that way, counted from the outermost; an edge: the
  places of the faces either side of it, or the kind and axis of a curved one, and its place among the edges that
  share them). While the body has as many such faces and edges as when the sketch was made, the note decides; once
  faces came or went (an upstream change added a step or a pocket), the pick is found by where it was, as before,
  and refused in words if nothing is near ("A selected face of Body1 can no longer be found. Re-select it."). A pick
  still where it was is taken as it is, whatever its number now. The note also keeps the body's box: where the pick
  would be now is its point with each coordinate kept at its distance from the side of the box it was nearer, and if
  another face or edge of the same sort is much nearer there than the one the note names, the faces changed order
  (a post cut down below the block's top it stood above makes the block's top the uppermost) and the pick is found by
  where it was. Designs saved before v193 carry no notes and behave as before. Before, a
  sketch on a face moved more than a quarter of the part's size lost its face, and a projected edge was taken as
  the edge nearest where it was: on a sheet metal wall 2 mm thick, any move of more than 1 mm toward the inside took
  the inside face's edges and the bend's start line instead, the outline no longer closed and holes drawn on it lost
  their profiles; a block's top holes went without a word when the block grew taller. Tested by
  SheetMetalTests.Faces.cs (a block's top and side, a turned part's end, a sheet plate and a sheet wall, moved and
  resized, saved and opened, a post overtaking the block's top, each against the part built there).
  A body moved as a whole keeps its picks too (v193): each body knows how it has been moved since it was made (its
  Moves and Copies, Aligns, Scales, pattern and mirror copies, moves into another component, and the pieces split off
  it), and a face or edge picked on it is noted in its own frame, as it was made. A Move before the sketch that is
  later turned another way, or put in before it afterwards, then leaves the note fitting: where the pick was is
  carried along with the body by how it moved since, and so is the sketch's plane, the frame it had then turned and
  carried with the body, so what was drawn on the face keeps its place on it and turns with it. A primitive put on a
  face (Box, Cylinder, Sphere, Torus, Cone, Dome, Polyhedron) and a construction plane offset from a face take the
  same note as a sketch. Before, a sketch on a block turned 30° and then 90° was lost, or went to another face without a word
  (holes drawn on the far side came through the block's 20 mm instead, with only a warning), and a primitive on a face
  lost it once the part moved more than a quarter of its size. Joints and component moves never touched this (they
  place the component, not the body). Tested by SheetMetalTests.Turns.cs (a block turned 30°, 90° and 180° about X,
  Y and Z with holes in its top, far side or end, the turn changed again and again; a Move put in before the holes; a
  turned copy; a box or cylinder on a face of a moved, resized, turned or carried block; a plane off a turned block's
  top; saved and opened), each against the part made at the first angle and turned on by a second Move, and where a
  sketch made at the new angle gets the same axes, against the block built there from scratch as well.
  **L** line, **R** rectangle, **C** circle,
  **D** dimension (the line or point under the cursor highlights, picked ones stay highlighted; one line gives its length,
  two lines their angle — or their distance when they are parallel — a point and a line the distance between them, two
  concentric circles the gap between them, other circles their centre distance; with a circle or arc already selected
  D opens its diameter/radius value card at once; once something is picked the dimension follows the cursor until a
  click places it — above/below a slanted line or point pair gives the horizontal distance, beside it the vertical,
  off a corner the true length; type a value or an expression such as `width/2`; drag the value card by its grip when
  it covers something — it keeps that offset for the session), **T** trim, **O** offset, **X** construction.
  Drawing tools snap to points, midpoints of lines and arcs (triangle), curves, the sketch origin and the origin axes, and
  pin what they place there (coincident, midpoint, on the curve or axis); they also snap to the model's edge ends,
  midpoints and circle centres — a click there projects that edge into the sketch (linked) and ties the point to it, so
  a line drawn from the middle of a box edge stays there when the box changes. Drag a dimension's value to move it (the
  dimension line, leader or arc follows; one undo step), double-click it to edit; drag geometry to see what is still
  free; Finish Sketch (Ctrl+Enter). While a sketch is drawn the view is straight on to it and has no perspective, so
  what is drawn is true to shape everywhere; leaving the sketch (Finish, or Cancel) puts the projection back as it
  was (perspective, unless it was off already) and turns the view to an angle the result is seen from: the home
  angle for a sketch facing up, otherwise from the side the sketch faces, a little to one side and from above.
  Settings ▸ Interface ▸ **Sketch view** ▸ Turn only gives the older behaviour (the view only turns to face it).
* **Model**: pick a profile and press **E** (extrude) — the distance box takes the keyboard, type and Enter
  (Enter in any value box is OK, Esc is Cancel, Tab takes the value and goes on to the next value box and Shift+Tab
  back to the one before (v86: until then Tab took the value and left the keyboard nowhere, so the next number typed
  was lost; found the first time the program was driven in a real window by me); the preview follows what you type after a pause, 2.3 s by default —
  Preferences → Interface → "Preview after typing");
  **F** fillet, **H** hole, **Q** press pull, **M** move; double-click a timeline item to edit it, drag the
  marker to roll back; Ctrl+H history, Ctrl+Z/Y undo/redo. While a command asks for edges or faces (Fillet, Chamfer,
  Shell, Draft, Offset Face, …) the view shows the preview of the result, but what you click is the body as it was
  before the command: the picked edges and faces stay marked where they were (an edge buried by its round shows
  through faintly), a second click on one takes it out again, and the preview's own new edges cannot be picked. Box, Cylinder, Sphere, Dome, Oval Dome, Torus and Cone are placed by an
  X/Y/Z position (the centre of the base, or the centre for sphere and torus) and the world axis their height runs
  along. Combine takes one Target Body (picking it moves on to Tool Bodies). When the tools are every copy a pattern or mirror makes, the Combine **follows the pattern** (v165): it takes the copies the pattern makes now, however many, so a count changed later (a parameter, a configuration) cuts or joins all of them; before, the new copies were left lying in the design and a lowered count made the Combine fail. The switch "Follow the pattern" shows in its dialog when there is a pattern to follow, and picking only some of the copies leaves the list as picked. **Split Body** splits with a sketch line
  (Fusion): lines, arcs or splines in one chain are extended straight through the bodies along the sketch's normal, and
  a closed chain (circle, rectangle) cuts out what is inside it; Splitting Tool → Plane splits with a plane instead.
* **A Cut shows what is cutting.** With Operation **Cut** the shape doing the cutting is not in the result, so the
  preview used to show only the hole it left. While the dialog is open with Operation at Cut, the tool is now
  drawn see-through (red) over the preview of the result: the whole of it, also what stands outside the bodies,
  so it can be seen being sized and placed. **Intersect** shows its tool the same way (blue). This is so for every
  feature that has an Operation: Box, Cylinder (a hollow one's walls together as one tool), Sphere, Dome, Oval Dome, Torus,
  Cone, Polyhedron, Coil, Extrude, Revolve, Sweep, Loft, Pipe and Route Pipe. The tool is only drawn: it cannot be
  picked or measured and is no body of the design. With OK or Cancel it is gone; editing the feature again shows
  it again. Join and New Body show none (their shape is in the result). It costs the preview one more display
  mesh, the tool's, made once for each change (0.4 to 40 ms for the shapes measured, what the same shape costs
  as a New Body).
* **A slow preview does not hold the window** (v193). Every feature dialog's preview (a value typed, a pick, a
  handle dragged, Move's handles, a setting changed from the console on the open dialog's feature) is worked out
  apart from the window when it is not quick: the window goes on drawing, turning and answering, and the dialog's
  note says **Working it out…** (blue, with a clock; after a second "Working it out… 4 s"). The view shows the
  last preview until the new one is ready. A newer change drops the older one (on the desktop it stops within a
  few hundredths of a second, also in the middle of a long join). **OK** pressed meanwhile is done when the preview
  is ready (the dialog stays and says "OK when it is ready"); **Cancel** stops the work at once and leaves the
  design as it was. A preview ready within a few hundredths of a second shows at once, as before (in the browser too: an ordinary
  change is shown in the same frame, and the 304 operators take as long as on v192). What is shown is
  always the design as it stands, worked out in the window, the work done apart only making that quick. Found with
  a maker's connector: a Join with its body and washer took 11 to 12 s at every change and the window stood still
  for it ("a full blown dead lock"); now it keeps answering and the join shows when it is done. **In the browser**
  (no threads there) the work is done a feature at a time between frames: the page draws and answers between
  features and a newer change drops the older one at the next feature, but one long feature (that join) still
  holds the page for as long as it takes. Scripts and tests work their previews out at once, as before; a
  screenshot (`--screenshot`) does too, unless `--background-previews` is given.
* **What Join, Cut and Intersect work on when no bodies are chosen** (v192, the author's ruling of 21 Dec 2026).
  With Bodies left empty, the feature takes the bodies its shape meets, less:
  * **an inserted part's**: a STEP, STL or glTF file inserted, a KiCad footprint's model, a linked model, or the
    copy Break Link leaves (an inserted STEP copy). They are changed only when chosen under Bodies: "Step/STL
    parts I insert are changed only when picked, like linked models already are."
  * **those hidden when the feature was made**, the body itself or its component: "If a body is non-visible join or
    cut bypasses the obj." What is hidden is taken once, as the feature goes into the timeline, so showing or
    hiding a body afterwards (to look inside, say) changes nothing that was made; a cut made while the body is shown
    cuts it.
  * **for Join, another component's**: a union takes its bodies into one, which cannot belong to two components, so
    a Join meets only the bodies of its own component, and one that meets none of them makes a new body.

  Cut and Intersect still reach the design's own components, a cut through an assembly cutting each part it passes
  through ("Cut still reached my own components when visible"). A Cut or Intersect that is left nothing says what it
  passed by ("Nothing to cut. The inserted part J01011A2337 is cut only when chosen under Bodies." or "A hidden body
  is left alone."). Extrude starts as Join only when its own component has a solid; Box, Cylinder and the other
  primitives placed on a face start as Join only when that face's body is of their component. Found with a maker's
  connector of three solids (a body with a nut and a washer on it): a profile drawn on it and extruded with Join
  took the body and the washer into one union, 12 s on the desktop at every change in the dialog, and slower still
  in the browser.
* **Move/Copy** (Modify, **M**, or right-click a body; `ops.feature.move(...)`): one free movement. The handles in
  the view are the tool: arrows slide the bodies along X, Y and Z, the squares slide them in a plane, the rings turn
  them, the dot moves them freely. The dialog is small: **Bodies**, **Create Copy**, and under them
  * **Values**: a small button that opens the X/Y/Z Distance and X/Y/Z Angle boxes, to type a number. Dragging a
    handle changes them whether they are shown or not; opened once, they stay open for the session.
  * Dragging is quick also with imported parts of spline faces (v192): a body moved (turned and carried, not
    mirrored or scaled) keeps its drawn mesh, moved with it, instead of being tessellated again at every step of
    the drag. With a maker's connector of three solids each step took about 56 ms on the desktop for the meshes
    alone; it takes 1 to 5 ms in all.
  * **Origin**: the point the handles sit at and the angles turn about. It is the centre of the bodies until you
    move it. With the button down the handles (drawn orange, no rings) move the origin and the bodies stay exactly
    where they are; or click a corner (an edge near its end), the middle of an edge, a hole or a round edge (its
    centre) or a face (its middle), and the origin goes there, also when a handle lies across what you click. The
    small house beside the button puts it back at the centre. The origin is kept with the move, so editing the move
    later shows it where it was. In a script: `origin="x, y, z"` (mm, where the bodies are before the move).
  * **Align**: a list of what lines up with what, added with **Add**. Each row has two picks: the first on a body
    being moved, the second on a body that stays. Click a row's box, then click in the view (the moving body is
    clicked where it is shown).
    * **Face to Face**: a flat face lies against a flat face. **Flip**: flush instead (level, facing the same
      way). **gap**: the distance between the two. Two round faces work as Hole to Hole.
    * **Hole to Hole (axis to axis)**: the axis of a hole, a round face, a round edge or a straight edge lines up
      with another's, the nearer way round; **Flip**: the other way round. The body can still slide along the axis
      and turn about it unless another row stops that.
    * **Point to Point**: a corner, the middle of an edge, a hole's centre or the middle of a face goes on to
      another.

    Rows are taken in order: each takes away the freedom it fixes, and the next works in what is left. Face to
    Face, then Hole to Hole puts the hole on the hole within that plane; a second Hole to Hole can then only turn
    the body about the first. A row that cannot be met with the rows above it says so in its own row, is left
    unmet, and the move shows a warning; the bodies are where the rows above put them. The handles show only what
    can still move: after Face to Face, two arrows and the square in that plane and one ring about its normal; after
    a hole as well, the one ring. Numbers typed in Values are added within what is left.

    The rows are kept with the move and worked out again whenever the model changes: move a hole in the part that
    stays and the moved part goes with it. A pick that can no longer be found marks its row and the move, as any
    lost face or edge does. In a script: `align="face Bracket: -Z to Plate: +Z; hole Bracket: hole near 5,5,0 to
    Plate: hole near 20,5,0"`; rows apart by `;`, each `face A to B [flip] [offset n]`, `hole A to B [flip]` or
    `point A to B`, a pick being `Body: +Z` (the outermost flat face facing that way), `Body: hole near x,y,z`,
    `Body: circle near x,y,z`, `Body: edge near x,y,z [start|end]` or `Body: face near x,y,z`.

    This is not ASSEMBLE > Joint. A joint is between two components and leaves a motion to drive (a hinge turns, a
    slide slides); it is one pair of origins that fixes everything else. Align puts bodies in place inside a
    design, with several pairs that each fix a little, and nothing moves afterwards. Use Align to put a part where
    it belongs; use components and a joint when it has to move there.
  * There is no Move Type any more. A design from before that holds a turn about an axis (the old **Rotate**) opens
    and comes out exactly as it did; its dialog shows its Rotation Axis and Angle and says what it is. A script may
    still ask for one (`type="Rotate"`, `axis=`, `angle=`).
* **Convert to Component**: right-click a body, in the Browser or in the view, ▸ Convert to Component (the same as
  ASSEMBLE ▸ New Component). With several bodies selected the item reads "Convert N Bodies to One Component".
* **Cylinder** (Create): a round post (Diameter, Height). **Hollow** (as on the Dome: the Hollow box, then Wall
  Thickness) makes it a wall instead; the Diameter stays the outside. **Ends** says which ends are closed: **Open
  Both** (a tube; this is what a new hollow cylinder is), **Closed Bottom** (a cup), **Closed Top** (a cover) or
  **Closed Both** (a sealed can, hollow inside). The bottom is the lower end along the Axis and the top the upper one
  (also with a negative Height, which hangs the cylinder below its position). **End Thickness** (shown only with a closed end) is how thick every closed end is, the outer wall's and every
  inner wall's alike. Left empty it follows Wall Thickness: the empty box shows, greyed, what it comes to, and
  changing the wall carries the ends with it. A thickness typed into it stays as typed, also when it is the same
  as the wall, so sweeping Wall Thickness past it changes the walls and nothing else; empty the box and it follows
  again (in a script, `end_thickness=""`). A design saved before hollow cylinders opens as it was: the solid
  cylinder. (A v185 design with inner walls and a closed end: there an inner wall's closed end was as thick as
  that wall unless End Thickness was typed to something other than the wall; now it is End Thickness, so those
  inner ends change on opening, to the outer wall's thickness or to the typed one. The outer wall is as it was.)
  **Inner Walls** (on a hollow Cylinder, Dome and Oval Dome) are more walls inside the wall: a tube in the tube, a
  cup in the cup, a dome in the dome (an igloo's layers). The dialog has a row to a wall, outermost first, with its
  **gap** (the clear space to the wall outside it) and its **thickness**, a cross to take the wall out and **Add
  inner wall** under the rows; none to begin with. *One rule for where a wall sits:* it is the same kind of shape,
  fitted into the space inside the wall outside it with its gap left clear all round. Where the shape is open (a
  tube's ends, a cup's mouth, a cover's or a dome's base) the inner wall ends level with the wall outside it; where
  it is closed (a cup's floor, a cover's top) the gap is left there too. So a cup in a cup has its mouth level with
  the outer cup's and its floor one gap above the outer floor, a cover in a cover stands on the same base with one
  gap over its top, and a can in a can has the gap all round. A dome's inner wall follows the dome at the gap and
  the thickness everywhere (on an Oval Dome they are true offsets, not smaller ovals). **Every wall is a body of
  its own** with Operation New Body: the outer wall has the body's usual name (Body1) and the walls inside are
  *Body1 inner 1*, *Body1 inner 2*, … counted from the outside. **Join** joins every wall to the bodies it meets (a
  wall that meets none is a body of its own), **Cut** cuts every wall from the bodies, Intersect keeps what the
  bodies share with the walls. A gap of 0 is taken as typed: the two walls touch and stay two bodies, and the
  dialog's note says which touch. What does not fit is refused in the dialog with the most that does: Wall
  Thickness below the radius (and, with a closed end, below the height, or half of it with both closed); End
  Thickness below the height (half with both); a wall's gap and thickness together below the radius of the space
  it goes into ("Gap 2 and Thickness 2 leave no room: together they must be less than 24 mm (the radius of the
  space inside inner wall 1). With this gap, Thickness 2 must be less than 22 mm."); in a dome, below what is left
  of the tightest radius of curvature; and with closed ends the wall's own ends and the gap beyond them must fit
  the height inside the wall outside it ("Gap 1 must be less than 11 mm: inner wall 1 has 26 mm of height inside
  the wall outside it, for its two closed ends (2 mm each) and the gap beyond each."). An inner wall's closed end
  is End Thickness thick, as the outer wall's is. In a script the walls are one line of text, a
  gap and a thickness in mm to a wall with ';' between walls:
  `ops.feature.cylinder(diameter="90 mm", height="60 mm", hollow=True, wall_thickness="4 mm", ends="ClosedBottom",
  end_thickness="6 mm", inner_walls="7 3; 5 2.5")`, `ops.feature.dome(diameter="110 mm", hollow=True,
  wall_thickness="4 mm", inner_walls="7 3; 6 2.5; 5 1.5")`. Exact on the Tarazed kernel and (faceted) on the mesh kernel.
* **Box** and **Cone** (Create) may be hollow too (v194), with the Cylinder's rows and names: Hollow, Wall
  Thickness, Ends, End Thickness (following the wall until one is typed) and Inner Walls, each wall a body of its own,
  by the same rule for where a wall sits. A **hollow Box** has a wall the same thickness on all four sides, its
  hollow a smaller box with the outside's square corners; its ends along the Axis are open or closed as a cylinder's
  (a square tube, a tray, a lid, a sealed box), and an inner wall is a box inside the hollow with its gap clear on
  every side. Wall Thickness must be less than half the narrower side; a wall's gap and thickness together less than
  half the narrower side of the space it goes into. A **hollow Cone** (or truncated cone) has every surface its
  slanted side moved in square to itself, so the wall and every gap are the same thickness all along the slant (not
  a smaller radius); a surface that reaches the axis ends in a point of its own. A pointed end is closed by its point
  whatever Ends says, and the walls' points stand one inside another there with their gaps between them; a flat end
  is open or closed as a cylinder's. What does not fit is said with the most that does: Wall Thickness below how far
  the side stands from the axis at the wide end, measured square to the side; at a small open end the same there
  ("Wall Thickness must be less than 14.045 mm for the top to stay open (…), or close the top."); a hollow that would
  come to its point before its closed end ("No room for a hollow: …"); an inner wall's gap and thickness against the
  room at the wide end and at an open end. In a script: `ops.feature.box(length="80 mm", width="60 mm", height="40 mm",
  hollow=True, wall_thickness="3 mm", ends="ClosedBottom", inner_walls="4 2")`, `ops.feature.cone(base_diameter="80 mm",
  height="60 mm", hollow=True, wall_thickness="3 mm", inner_walls="4 2")`. A design saved before opens as it was.
* **See through** (v194): while a hollow is being made or edited (a Cylinder, Box, Cone or Dome with Hollow on, or a
  Shell), the dialog has a See through check box after its inputs. Ticked, every body is drawn see-through, so every
  wall inside shows with its edges. The view only, for the time being: not an input of the feature, not kept in the
  design, not undoable, and off again when the dialog closes. A check box alone (the toolkit has no slider). In a
  script or the command search: `ops.dialog.see_through(on=True)` while such a dialog is open.
* **Dome / Oval Dome** (Create): a hemisphere (Diameter) or a half-ellipsoid on an oval base (Length along X, Width
  along Y, Height), standing on its flat base. **Hollow** makes a shell with an open base, like a radome or a cover:
  the wall is the same Wall Thickness everywhere, measured along the surface normal (the inner surface is the true
  offset, not a smaller ellipsoid), and must stay below the dome's tightest radius of curvature, (shortest
  semi-axis)² / (longest semi-axis) — the radius for a hemisphere. Within a tenth of that limit the Tarazed kernel
  does not move the curved face in; there the inner face is a spline fitted within 0.1 µm of the true offset
  (on the Tarazed kernel by itself as its own spline face since v192, a wall of 13.33 of a 13.333 limit
  included). `ops.feature.dome(diameter="40 mm", hollow=True,
  wall_thickness="2 mm")`, `ops.feature.oval_dome(length="60 mm", width="40 mm", height="20 mm")`. A hollow dome takes
  **Inner Walls** (domes inside the dome, each a body of its own): see Cylinder above.
* **Polyhedron** (Create, after Cone; `ops.feature.polyhedron(...)`): a solid with flat faces, **4 to 30** of them,
  every number: the shapes of dice, and a pyramid, a prism and their kin for the numbers no die has. It is placed
  like Box and Sphere (a plane and a position) and joins, cuts or makes a new body like them. The body has exactly
  the number of faces asked for, and they are true planes.
  **The shape leads.** *Shape* is the first row and lists everything there is, whatever the number of faces:
  **Regular Solid** (the five regular ones as one entry: Tetrahedron 4, Cube 6, Octahedron 8, Dodecahedron 12,
  Icosahedron 20), the five families **Pyramid**, **Prism**, **Bipyramid**, **Trapezohedron**, **Antiprism**, and
  the other named solids. *Faces*, the row under it, goes only through the numbers that shape has: dragged, it
  steps from one of them to the next and skips the rest (a Regular Solid goes 4, 6, 8, 12, 20; a Prism every number
  from 5 to 30; a Bipyramid or Trapezohedron the even numbers from 6; an Antiprism the even numbers from 8; a
  Pyramid every number). Changing Faces never changes Shape. A named solid with one number (a Cuboctahedron: 14)
  shows it, and it cannot be changed. A number typed that the shape has not goes to the nearest it has, and the
  line under the rows says so ("There is no Prism with 4 faces (5 to 30): 5 is the nearest."); picking a Shape
  that has not the present number does the same. That line also says what the shape is and what Faces can be
  ("Pentagonal Trapezohedron: 10 faces. A Trapezohedron has 6, 8, 10 … 30 faces.").
  *In a script* nothing has changed, so what was written before makes the body it made before: `faces=` alone is
  that number's usual shape (the table below), `shape=` with it names another (`faces=14, shape="Cuboctahedron"`;
  a pair there is not is refused: "There is no Prism with 4 faces. With 4 faces there is: Tetrahedron, Pyramid."),
  and `shape="Regular Solid"` with 4, 6, 8, 12 or 20 is the regular solid of that number. A design keeps the
  solid's own name (Cube) and its number, as before.

  | Faces | The usual shape | Also |
  |---|---|---|
  | 4 | Tetrahedron | Triangular Pyramid |
  | 5 | Square Pyramid | Triangular Prism |
  | 6 | Cube | Triangular Trapezohedron, Triangular Bipyramid, Square Prism, Pentagonal Pyramid |
  | 7 | Hexagonal Pyramid | Pentagonal Prism |
  | 8 | Octahedron | Truncated Tetrahedron, Square Trapezohedron, Square Bipyramid, Triangular Antiprism, Hexagonal Prism, 7-Sided Pyramid |
  | 9 | Octagonal Pyramid | 7-Sided Prism |
  | 10 | Pentagonal Trapezohedron | Pentagonal Bipyramid, Square Antiprism, Octagonal Prism, 9-Sided Pyramid |
  | 11 | 10-Sided Pyramid | 9-Sided Prism |
  | 12 | Dodecahedron | Rhombic Dodecahedron, Hexagonal Trapezohedron, Hexagonal Bipyramid, Pentagonal Antiprism, 10-Sided Prism, 11-Sided Pyramid |
  | 13 | 12-Sided Pyramid | 11-Sided Prism |
  | 14 | 7-Sided Trapezohedron | Truncated Octahedron, Cuboctahedron, Truncated Cube, 7-Sided Bipyramid, Hexagonal Antiprism, 12-Sided Prism, 13-Sided Pyramid |
  | 15 | 14-Sided Pyramid | 13-Sided Prism |
  | 16 | Octagonal Trapezohedron | Octagonal Bipyramid, 7-Sided Antiprism, 14-Sided Prism, 15-Sided Pyramid |
  | 17 | 16-Sided Pyramid | 15-Sided Prism |
  | 18 | 9-Sided Trapezohedron | 9-Sided Bipyramid, Octagonal Antiprism, 16-Sided Prism, 17-Sided Pyramid |
  | 19 | 18-Sided Pyramid | 17-Sided Prism |
  | 20 | Icosahedron | 10-Sided Trapezohedron, 10-Sided Bipyramid, 9-Sided Antiprism, 18-Sided Prism, 19-Sided Pyramid |
  | 21 | 20-Sided Pyramid | 19-Sided Prism |
  | 22 | 11-Sided Trapezohedron | 11-Sided Bipyramid, 10-Sided Antiprism, 20-Sided Prism, 21-Sided Pyramid |
  | 23 | 22-Sided Pyramid | 21-Sided Prism |
  | 24 | Deltoidal Icositetrahedron | Tetrakis Cube, 12-Sided Trapezohedron, 12-Sided Bipyramid, 11-Sided Antiprism, 22-Sided Prism, 23-Sided Pyramid |
  | 25 | 24-Sided Pyramid | 23-Sided Prism |
  | 26 | 13-Sided Trapezohedron | Rhombicuboctahedron, 13-Sided Bipyramid, 12-Sided Antiprism, 24-Sided Prism, 25-Sided Pyramid |
  | 27 | 26-Sided Pyramid | 25-Sided Prism |
  | 28 | 14-Sided Trapezohedron | 14-Sided Bipyramid, 13-Sided Antiprism, 26-Sided Prism, 27-Sided Pyramid |
  | 29 | 28-Sided Pyramid | 27-Sided Prism |
  | 30 | Rhombic Triacontahedron | 15-Sided Trapezohedron, 15-Sided Bipyramid, 14-Sided Antiprism, 28-Sided Prism, 29-Sided Pyramid |

  The named solids are the five regular ones (4, 6, 8, 12, 20), and the Truncated Tetrahedron (8), Rhombic
  Dodecahedron (12), Truncated Octahedron, Cuboctahedron and Truncated Cube (14), Deltoidal Icositetrahedron and
  Tetrakis Cube (24), Rhombicuboctahedron (26) and Rhombic Triacontahedron (30). The five families fill in the rest:
  a **Pyramid** (a base and a point; every number), a **Prism** (two ends and square sides; from 5), a **Bipyramid**
  (two pyramids base to base; even numbers from 6), a **Trapezohedron** (the ten-sided die's shape: kite faces
  round two points, every point the same distance from the centre; even numbers from 6) and an **Antiprism** (two
  ends turned against each other with triangles between; even numbers from 8). Where no named solid has the number,
  the usual shape is the trapezohedron for an even number (every face alike, so it is a fair die) and the pyramid
  for an odd one. A family's shape with few sides is sometimes a named solid again (the square bipyramid is the
  octahedron, the triangular trapezohedron a cube stood on a point): the family's one can be stretched.
  *Size* with *Size Is*: **Across Points** (the ball the shape just fits in; every shape has it), **Across Flats**
  (the ball that just fits inside it, offered where every face is the same distance from the centre: a 10 mm cube
  is 10 across the flats) or **Edge Length** (offered where every edge is the same length). Asking for a measure the
  shape does not have fails with a sentence that says so. *Stretch* (the five families only, 0.05 to 20): draws the
  shape out along its axis; 1 is the usual proportion, 2 twice as tall. The usual proportions: a pyramid or
  bipyramid of 3, 4 or 5 sides has all its edges equal, a wider one is as high as its base's corners are from the
  middle; a prism's sides are squares; an antiprism's edges are all equal.
  *Points* says what is done to every point, and *Point Size* how far each point is brought in, measured along the
  line from the point to the centre (for Rounded In: how far along the point's edges the hollow reaches):
  **Sharp**: left as they are. **Flat**: cut off square to that line, Point Size deep (the body gains a face for
  every point; this is arithmetic, exact to the last figure). **Flat In**: cut off the same way, and a hollow with
  flat sides sunk into each cut: its mouth is the cut's outline (a triangle where three faces meet at the point,
  four- or five-sided where more do), its sides are triangles, and its tip is *Depth* below the cut on the line to
  the centre, so the point goes inward in flat triangles (arithmetic too; a Depth of 0 is the flat cut; the cut up
  to 0.95 of Flat's deepest, the depth up to nine tenths of where two hollows would touch or one reach the centre).
  **Rounded**: a ball seated in each point, so the point
  becomes a small dome whose top is Point Size below where the point was; the ball's radius follows from how blunt
  the point is, so a blunt point (a dodecahedron's) takes only a little and a sharp one (a tetrahedron's) a lot.
  **Rounded In**: a ball taken out of each point, leaving a round hollow where the point was. Point Size is how far
  along the point's edges the hollow reaches (up to 0.45 of the shortest edge, so that neighbouring hollows stay
  apart), and *Depth* how far in from where the point was its bottom is. With no Depth of its own the ball is
  about the point itself, radius Point Size, as deep as it is wide. A smaller Depth gives a shallow dish (a larger
  ball whose middle is out beyond the point), a larger one a deep cup (a smaller ball whose middle is inside the
  shape, on the line to the centre); how shallow and how deep a shape takes depends on how blunt its points are
  (a dodecahedron 30 mm across with a 3.2 mm mouth: from 1.2 to 6.2 mm; a tetrahedron far less either way), and
  outside that the dialog says "Depth can be from … to …". **Tumbled**: the whole shape kept
  inside one ball about its centre, Point Size smaller in radius than the ball through its furthest points, as
  dice are rounded; the points furthest out are rounded most, and nearer ones only when the size reaches them.
  *Depth* is a row for Flat In and Rounded In only. Until one is typed it reads as Point Size does and follows it
  (the dialog's note says so): for Rounded In that is the ball about the point, for Flat In the cut-off tip
  mirrored, the point pushed in as far as it stood out. A design saved before there was a Depth opens as the body
  it was. A Depth typed stays when Point Size is changed; typing Point Size's own value makes it follow again.
  *Face Style* (with Sharp or Flat points; with the round and the inward points the faces stay flat): **Flat**; **Domed**: each
  face bulged out as part of a ball through that face's furthest corners, standing *Face Depth* out at its middle
  (the body keeps its number of faces; each ball has to hold the whole shape, so a many-faced or thin shape takes
  only a shallow dome); **Dished**: a round hollow Face Depth deep in each face, its rim 0.8 of the way from the
  face's middle to its nearest edge.
  *Sits*: **On Face** (resting on one of its faces on the placement plane, the position under its centre; the
  usual way) or **Centred** (its centre at the position).
  *Points' Appearance* (optional, None to begin with): a colour or a material for the faces the point and face
  work makes, so that the hollows of Rounded In or Flat In, the flats of Flat, the rounds of Rounded and the
  domes and dishes come out in one paint and the flat faces of the shape keep the body's look. It is a paint
  like any other (Appearance on faces): it shows in the view, the tracer and the exports, the list in the
  Appearance section has it, and painting one of those faces by hand goes over it. Joined to or cut from
  another body, only the faces the polyhedron made are painted.
  `ops.feature.polyhedron(faces=12, points="RoundedIn", point_size="3 mm", points_appearance="Sheet Orange")`.
  Too much of anything is refused in the dialog, in a sentence that gives the most that fits ("Point Size can be
  up to 1.15 mm."); nothing pops up. Everything is made by the Tarazed kernel alone: the flat shape from its faces,
  the round work as exact cuts with balls (a flat face against a ball meets it in a true circle). Every one of
  the 105 shapes is checked for its face count, and for its volume against a figure worked out without the
  program (its points written out again and measured by another library's hull; all but the trapezohedra and the
  deltoidal icositetrahedron also against the textbook formula), and the point and face choices against volumes
  worked out without the kernel (`tests/TarazedCad.Core.Tests/polyhedra_figures.py`). `ops.feature.polyhedron(faces=20, size="24 mm", points="Tumbled", point_size="1 mm")`,
  `ops.feature.polyhedron(faces=12, points="FlatIn", point_size="1.3 mm", depth="3 mm")`,
  `ops.feature.polyhedron(faces=12, points="RoundedIn", point_size="3 mm", depth="4.5 mm")`,
  `ops.feature.polyhedron(faces=10, stretch=1.6, sits="Centred")`,
  `ops.feature.polyhedron(faces=14, shape="Truncated Octahedron", size="20 mm", size_is="Edge Length")`. See
  `samples/polyhedra.apxs` (Polyhedra, on the Welcome dialog's More examples).
* **Construct** lists each kind of plane as its own command: Offset Plane, Plane at Angle, Midplane, **Tangent to Tube**
  (pick the tube's round face or a circular edge; Angle turns it round the tube from the top — from +X for an upright
  tube — and Position slides it from the middle of the face, or from the picked edge) and **Across Tube** (the tube's
  cross-section at Position from its start, tilted by Angle toward the top: a miter); then Construction Axis and Point.
  Starting Construction Plane with a tube face selected makes a tangent plane on it.
* **Components**: right-click ▸ Delete (or Delete with it selected in the browser) removes a component with its bodies
  and the components below it; an inserted file, board or hardware whose components all go leaves the timeline.
* **Shells one inside the other** (Modify → Shell, Direction Inside): **Shells** says how many (1 is the shell it
  always was) and **Gap** the space between one and the next. Each is a body of its own with the same Thickness,
  open where the first is (an igloo in an igloo in an igloo: three bodies, each standing on the ground). Shell
  number k lies between the depths k × (thickness + gap) and that plus a thickness: the body's skin to the
  deeper depth, less its skin to the shallower. The first keeps the body's name and look; the others are new
  bodies. Asked for more than fit, the feature says how many do ("there is room for 3 shells with this wall and
  gap, not 6") and leaves the body alone; where a deeper shell fails because a kernel's hollow came back wrong,
  it says that instead, with how many shells can be made. Each inner shell is held to its volume, which is known exactly (the
  two skins it is cut from lie on each other all over the outside, the hardest thing to ask of a boolean).
  Inspect → Measure between two of the bodies reads the gap. `ops.feature.shell(thickness="4.88 mm", shells=3,
  gap="0.5 mm")`.
  **Each its own wall and gap** (v193; the author: "once there is more than one shell there needs to be separate adjustment
  for each inner shell with spacing"): **Inner Walls**, the same rows as the hollow Cylinder's and the Dome's, a
  row to each shell inside the first with its Gap (the clear space to the shell outside it) and its Thickness,
  added with **Add inner wall** and taken out with the cross. Inner wall n lies from the depth where the shell
  outside it ends plus its gap, its thickness deep. The rows are offered while Shells is 1, and Shells and Gap
  while there are no rows: the shells inside are said one way at a time (a script that gives both is refused in
  those words). A Gap of 0 is taken as typed (the two shells touch). More than fit: "there is room for 2 shells
  with these walls and gaps, not 3 (inner wall 2 would lie 18 to 23 mm in: ...)". Designs saved before have no
  rows and are as they were. `ops.feature.shell(thickness="2 mm", inner_walls="1.5 3; 0.5 1")`: a shell 2 thick,
  one 3 thick 1.5 inside it, one 1 thick 0.5 inside that.
* **Offset Face** (Modify): moves the selected faces of a solid along their normals — a positive
  distance grows the body, a negative one shrinks it — and the faces around them extend or trim to follow, so a tapered
  wall keeps its taper and a hole or shaft changes radius; faces tangent to a selected face (a round and its walls) move
  with it. Press Pull does the same on a curved face (a planar face is still extruded or cut by its outline, on either
  kernel). `ops.feature.offset_face(distance="1.5 mm")` offsets the selected faces.
* **Sweep** twist and end scale turn and scale the section linearly along the path (sharp path corners are mitred, not rounded), and are followed to 2e-8 mm, in proportion to the length of path. From a
  script: select the profile, then the path's sketch as a whole, then sweep
  (`ops.select.item(kind="Profile", key="Sketch1", index=0)`, `ops.select.item(kind="Sketch", key="Sketch2", extend=True)`,
  `ops.feature.sweep(twist="90 deg")`).
* **Appearance on faces** (a tube of a body in another colour): select the faces, press **A** (or right-click →
  Appearance…), and click a colour or a material. The section's first line says what the click will paint:
  "Body1" with a body selected, "3 faces of Body1" with faces, "Body1 and 2 faces of Body2" with both. A body
  selected is painted whole, as before; faces are painted on their own and the rest of the body keeps its look.
  *Colour*: ten swatches by name (Sheet Blue `#9EBDE6` and Sheet Orange `#FAA84D` are the two of the polyhedron
  pictures; White, Light Grey, Dark Grey, Black, Red, Yellow, Green, Blue) and *Other*, a box for any `#RRGGBB`.
  A plain colour is a matte paint of that colour. *Material*: the library, as for bodies. One paint a
  face: painting a painted face replaces what was there.
  *Selecting the faces*: with a face selected the section has **Smooth Run** (adds every face that joins on
  smoothly from the selected ones: a pipe's straights and bends, a round and the faces it runs into without a
  crease) and **Similar Faces** (adds every face of the same body that is the same kind and size: all the dished
  hollows of a polyhedron, all the holes of one diameter). Both are on the face's right-click menu too (Select
  Smooth Run, Select Similar Faces) and work anywhere faces are picked, not only for painting.
  *Taking paint off*: the section lists "Painted faces of Body1" by paint ("#FAA84D: 20 faces") with a button
  beside each that takes that paint off all its faces; right-click a painted face → Clear Face Appearance takes
  it off the selected faces. Painting and clearing undo, and the paint is saved with the design.
  *What happens to the paint when the body changes* (the rule): a paint remembers the surface its face lay on
  and up to twelve points of the face. (1) Every face that is still on that surface and still covers one of
  those points is painted: a hole through the face, a round on its edge, a cut that leaves two parts of it all
  keep the paint, on both parts. (A point is covered by the triangle of the face it stands over, so the paint
  does not run into the next face on the same surface, the other half of a pipe, and the answer is the same
  however finely the body is drawn: the renderer's finer triangles find the same faces.) (2) If no face is there any more (the body was moved, or resized by an earlier
  feature), the face of the same kind at the same place in the body's box takes it, a flat face only if it faces
  the same way. (3) Otherwise the paint is not shown, and nothing pops up: the list says "1 face no longer
  there", with the same button to take it off; it is kept, so it comes back if the face does (a suppressed
  feature turned on again). A body *turned* after it was painted loses its paint by this rule (the surfaces are
  no longer where they were, and its box is another box): paint after turning. Cutting a painted face away
  altogether moves the paint to the face that is now at that place, when there is one of the same kind facing
  the same way (the new top of a block whose painted top was milled off). Copies made by a pattern or a mirror
  are bodies of their own and are painted on their own, as with body materials.
  *Where it shows*: the 3D view (painted faces in their paint; a selected or hovered painted face is tinted
  more lightly than other faces, so that the colour just clicked can be seen on it); the Render workspace, CPU
  and GPU tracer and animations alike (the painted faces are that material: a brass tube through a plastic
  block reflects as brass); the browser version the same. The view's lights and the renderer's studios light a
  matte face to well over its own colour (a pale blue comes out white, an orange goes yellow), so a *plain
  colour* is given to both at 0.45 of its strength: its well-lit faces then come out as the colour picked
  (measured in the renderer, Photo Booth with Filmic: Sheet Orange (250, 168, 77) is traced as about
  (214, 169, 85); at full strength it was (238, 212, 129)). Library materials are not changed, and exports
  carry the colour itself. Drawings are lines and are not
  affected. *Exports*: **STEP** carries a painted face as that face's colour (a material as its base colour),
  over any colour the face was imported with, and STEP import reads it back as a face colour; **3MF** carries
  it as a colour per triangle, so a slicer shows the faces in their colours; **OBJ** carries the body's colour
  only; **STL** has no colours. (There is no glTF export; glTF is read only.) Colours imported with a STEP file
  are kept and exported as before, with the user's paint over them; they are still not drawn face by face in
  the view (a KiCad board has thousands).
  From a script: `ops.body.face_appearance(faces=["Body1:4","Body1:5"], color="#FAA84D")`,
  `ops.body.face_appearance(material="Brass - Polished")` (the selected faces),
  `ops.body.clear_face_appearance(faces=["Body1:4"])`, `ops.body.clear_face_appearance(bodies=["Body1"])` (all
  of a body's; with `paint="#FAA84D"` only that paint, `paint="not found"` the ones whose face is gone),
  `ops.body.color(bodies=["Body1"], color="Sheet Blue")` (a whole body in a plain colour; empty takes it off),
  `ops.select.smooth_faces()`, `ops.select.similar_faces()`. A colour is a name from the swatches or `#RRGGBB`;
  anything else is refused in a sentence. Paint is the same in every configuration: the configurations table
  has no column for it (it did not grow).
* **Render**: switch the workspace (top-left) to RENDER, pick appearances (select bodies or faces, then **A** opens their Appearance section in Properties) and an
  environment, press Render (F12) and save the image. Eight environments: Photo Booth, Soft Box Studio, Graphite Studio
  (dark product-shot studio: key/fill/rim soft boxes over a satin floor, for exploded hardware renders), Dark Studio,
  Warm Tabletop, Grey Room, Outdoor Overcast, and Black Stage (a black void with a dark floor, for models lit by their
  own lamps). Tone mapping is None, Filmic, AgX or AgX High Contrast (Blender's view
  transforms); exposure and tone mapping re-tone a finished render without tracing it again. Imported STEP colours
  (KiCad boards, vendor models) become gold, copper, metal, solder mask, black package or plastic by colour.
  **Floor Gap** floats the model above the studio floor for exploded or "hero" shots.
  * **Styles** (the Style button in the Render toolbar, or Style in Render Settings, which opens with the workspace):
    **Realistic** (the path tracer), **Clay** (path traced, every part in one matte clay; glass can stay glass),
    and four illustrated looks drawn by a ray-traced line-and-shading integrator — **Cartoon** (flat colours in 2–6
    hard light bands, ray-traced shadows on the parts and the ground, hard highlights, ink outlines), **Technical**
    (cool-to-warm shading and black edges on white), **Blueprint** (white lines and a faint fill on blueprint blue,
    drafting grid) and **Sketch** (graphite outlines and cross-hatched shading on paper, or coloured pencil). Lines
    come from probe rays around every sample: outlines against the background, boundaries between parts, steps in
    depth, and B-rep face boundaries sharper than the crease angle (tangent edges optional), anti-aliased at any
    resolution. Each style has a few settings up front (quality, environment and brightness or bands, line width,
    colours); everything else (samples, bounces, tone mapping, denoise, device, transparent background, depth of field,
    crease angle, …) is under **Advanced**. Scripts: `ops.render.setup(style="cartoon", quality="high", line_width=3)`.
  * **Device** (Render Settings → Advanced, Realistic and Clay): **Auto** (default) uses whichever of CPU and GPU is
    faster on this computer: the first render of a scene of its size traces its first passes on both — the same
    samples, the GPU into its own film — times them, and continues on the faster one with that device's film, so the
    image is exactly what that device alone renders. Not timed: context creation, shader compile and scene upload
    (done before), the GPU's first pass (dispatch sizing, driver work deferred to the first dispatch) and CPU passes
    before the process has traced 0.5 s on the CPU (.NET's tiered JIT is still recompiling the tracer). It decides
    once both have 0.25 s of timed passes, which on a first render costs the slower device's time for those passes.
    The status line says what Auto chose and why (`Auto → CPU (2.1× the GPU here)`). The verdict is kept for the
    session and in `render-devices.json` next to the preferences, keyed by GPU renderer and driver version, CPU
    threads and TarazedCad build; scenes with over 4× fewer or more triangles or pixels than any measured one are timed
    again. Renders under 1 M pixel·samples use the CPU without timing. **GPU** asks for the GPU and falls back to the
    CPU, saying why, when no OpenGL 4.3 compute context exists or the scene does not fit; **CPU** always uses the
    processor. The GPU runs the same tracer as the CPU — same scene preparation, BVH, materials, textures, decals,
    lamps, light sampling and sample sequence — on a render thread with its own hidden OpenGL context, so the UI stays
    responsive; each pass is read back and denoised, tone-mapped and saved exactly as a CPU render. The illustrated
    styles always render on the CPU. `TARAZEDCAD_GPU=off` disables the GPU. Scripts: `ops.render.setup(device="gpu")`.
  * **Benchmark**: `ops.render.benchmark(samples=16)` in the console times the path tracer on the CPU and then the
    GPU on the current shot at the render settings' resolution (warm-up and set-up excluded, the same samples on both)
    and prints seconds and Mrays/s per device and what Auto will use; the status line shows the same. The result
    becomes Auto's verdict for this machine and scene size. The window waits while it runs (about 2 × (samples + 1)
    passes).
  * **Light** (Render Settings, every style but Blueprint): drag the lit ball to where the main light should come
    from — on the ball is in front of the model, the ring around it is behind (rim light) — or type **Light Angle**
    (around the model from the camera's side; negative = left, ±180° = behind) and **Light Height** (above the
    horizontal). The ball is shaded like the style (bands for Cartoon), and a showing render redoes itself once the
    light stops moving; the drag is one undo step and the arrow resets it. Realistic and Clay turn and tilt the whole
    studio rig with the key soft box (fill and rim follow); the illustrated styles default to front-left, 45° up and
    keep the light relative to the camera (Advanced → Light Follows Camera off pins it to the world instead); Cartoon's
    **Shadow Tone** sets how light the shadow band is. Scripts:
    `ops.render.setup(light_angle="60 deg", light_height="30 deg")`, `ops.render.setup(reset_light=True)`.
* **Decals** (Insert → Decal, or the Decals panel of a selected body): text or a PNG/JPEG placed on a side of a body —
  chip markings (Laser Mark finish), silkscreen (Ink), engraved lid text (Engrave), printed labels (Gloss), foil logos.
  Placement follows the body's bounding box (side, offsets, rotation), so it survives parametric changes. Decals render
  lit and reflected in the path tracer and show in the viewport. Scripts:
  `ops.body.decal(text="U7\nREV A", side="Top", size="0.9 mm", color="#B4B4B4", finish="LaserMark")`.
* **Insert File**: everything in a STEP, glTF, STL or OBJ file goes under one component named after the file (a file with
  one top product is that component; several top products sit below it). Deleting the insert from the timeline (or
  deleting that component) removes its components too; empty components left that way by older versions are cleaned
  up when the design is opened.
* **glTF / GLB**: Insert → File (or open/drop) reads `.glb` and `.gltf` — node tree as components, meshes with normals,
  two UV sets and vertex colours, metal/roughness materials with base-colour, metal/roughness, normal, emissive and
  ambient-occlusion textures (PNG, JPEG, WebP, KTX2 / Basis Universal; AVIF and HEIC on Windows through its system
  codecs), texture transforms, alpha cut-outs and blending, morph targets and skins. Draco and meshopt compressed
  geometry and quantized attributes decode natively. Turning on "Convert Meshes to Solids" makes the parts editable
  and keeps their textures, also through Move, Scale, Copy and patterns.
  * **Animations**: a bar above the navigation bar plays, pauses and scrubs the file's animations in the 3D view;
    **Set Pose** stores the shown pose in the insert feature (undoable), and renders and exports use it. Scripts:
    `ops.view3d.animation(animation="Walk", time=0.5, play=True)`, `ops.insert.set_pose(animation="Walk", time=0.5)`.
  * **Lights and cameras**: `KHR_lights_punctual` point, spot and directional lamps light renders (Render Settings →
    Scene Lights / Scene Light Scale; Black Stage shows them alone); the file's cameras become named views.
* **Distance between any two things**: select two (Ctrl-click the second) and the shortest distance between them
  is written in the 3D view's bottom right corner, as plain text, with the nearest point of each marked and a
  line between the two. Bodies, faces, edges, sketch points and curves, construction and origin planes and axes,
  in any pairing: for an edge and a face it is the nearest point of the edge to the nearest point of the face,
  wherever on each that is. The angle is added where both have a direction (two flat faces, two straight lines,
  a line and a flat face, a cylinder's axis). The figure is exact (to rounding) where the two nearest points lie on
  flat faces, cylinders, balls, straight edges, circles or sketch curves, on any kernel; where one lies on a
  surface the display mesh has no formula for (a cone, a ring, a spline face) it is as good as the mesh the body
  is drawn with, and is written with "≈". Inspect → Measure (`I`, `ops.inspect.measure()`) reports the same for
  the last two things selected, with how far apart the two points are along each axis.
* **Section analysis** (Inspect → Section Analysis): cuts the view open along an origin plane, a planar face or a
  construction plane, with hatched caps; drag the cut, flip it or turn caps off in the bar at the top of the view.
  Renders show the cut with closed caps (Render Settings → Section Cut) for cutaway shots.
  `ops.inspect.section(plane="XZ", offset="10 mm")`, `ops.inspect.section(enabled=False)`.
* **Autosave**: a design with unsaved changes is autosaved every 2 minutes (Preferences → Interface); saving or quitting
  removes the copy. Every tab autosaves to a slot of its own (`autosave-<process>-<tab>.apx`), and after a crash the
  next start brings every unsaved design back without asking, each in its own tab, marked unsaved (an orange dot);
  closing one with Discard sets its autosave aside in the autosave folder's `declined` subfolder instead of deleting it.
  On the desktop the autosave folder is `<library>/.autosave` once the library's folder is chosen (hidden on Windows);
  before that it is the program's own folder (`%AppData%\TarazedCad\autosave`, `~/.config/TarazedCad/autosave`).
  Recovery reads both places.
* **The last design opens by itself in the browser version** (v197). Kept in the browser's storage for the site: the
  autosave of a page closed with unsaved changes, and a copy of the design last saved or opened from a file; the newer
  of the two is worked out while the loading card is still up (`DesignCheck`: a feature a step, by the session's own
  evaluator, so opening it after costs nothing) and is what is shown first. Nothing is asked unless there is something
  to ask: a feature with an error, more than 20 s, a file that cannot be read, or a last try that never came to an end
  (`autosave/opening.txt`, written before the design is touched, is still there). Then the program starts with the
  sample and asks in its own window (`Workbench.AskInside`, `InnerQuestion`): Save a Copy, Start Without It (set aside
  in `declined`), and Open It Anyway, Keep Waiting or Try Again. A single feature that holds the worker is seen by the
  page: no word from it for 25 s, and the loading card says so with a button that stops it. The "Discard the unsaved
  changes?" question of the browser version is asked in the window too; no box of the browser's own is used any more,
  but for "Leave site?", which only a browser can ask.
* **Tabs** (the desktop; the browser version is one design, without the row): several designs open in one window, as
  a row of tabs under the app bar. Each tab shows the design's name, a dot while it has unsaved changes and a close
  cross under the mouse; **+** starts a new design in a new tab. A click brings a tab to the front, the middle button
  closes it, a drag moves it along the row; Ctrl+Tab / Ctrl+Shift+Tab go to the next / previous tab, Ctrl+W closes
  the one in front, Ctrl+N (or Ctrl+T) opens a new one. With many tabs they shrink together, and past that the row
  scrolls (the wheel over it; the tab in front is always brought into sight).
  * **Opening** (File > Open, a dropped file, Open Sample, the Welcome dialog) goes into a new tab, unless the tab in
    front is a new design nobody has touched, which is used instead; a file that is open already just comes to the
    front. New Design is a new tab. Nothing is ever replaced, so nothing asks "discard?".
  * **Each tab keeps its own** design, timeline and marker, selection, undo and redo, versions, file and unsaved
    mark, autosave slot, view (camera, projection, way of drawing), workspace, Browser folds and timeline scroll.
    Switching is instant: the other designs stay worked out in memory. Shared by the window: preferences, feature
    switches, add-ons, the dock layout, the clipboard, the console's lines. A feature dialog or a tool left open
    when another tab is chosen is cancelled (sketch mode stays with its design).
  * **No pop-up dialogs.** Closing a tab with unsaved changes turns the tab itself into `name [Save] [Discard] [Keep]`;
    Esc or a click anywhere else is Keep. Closing the window with unsaved designs shows one bar under the tabs that
    names them: Save all and quit, Quit without saving, Keep working. Closing the last tab leaves a new, empty design.
  * Commands: `ops.wm.tab_new()`, `ops.wm.tab_close(index=2, unsaved="ask|save|discard|keep")`, `ops.wm.tab_next()`,
    `ops.wm.tab_prev()`, `ops.wm.tab_select(index=1)` or `(name="rocket")`, `ops.wm.tab_move(from=3, to=1)`,
    `ops.wm.tab_list()`. `--script`, `--screenshot` and `--demo` are one design, as before; `--exec` lines go to
    the tab in front when their turn comes, so they can open tabs
    (`--exec 'ops.wm.open_sample(name="rocket")' --exec 'ops.wm.open_sample(name="chair")'`). Where there is one
    design (a script run without a window, the browser page) the tab commands say so and do nothing.
  * In the code: `Core/Session/DocumentSet.cs` (the open designs, the rules, the tab commands; a session knows its
    set, `CadSession.Documents`), `UI/Screen/Workbench.Tabs.cs` (one Workbench that swaps sessions: `Adopt`,
    `SwitchTo`, the row, the inline questions), `Editor.SaveTabState` / `RestoreTabState` for what an editor keeps
    per tab. Each `OpenDocument` knows its path in the library (`LibraryPath`, below).
* **Library** (the desktop; the browser page has none): one folder that holds your designs, in folders of your own,
  so saving needs no file dialog. By default `Documents/TarazedCad Library` (Windows: My Documents; Linux:
  `~/Documents`, or the home folder when there is none).
  * **First start**: a slim line under the tabs, `Your library: <folder>  [Use this]  [Choose another folder…]  ×`.
    Nothing pops up and nothing is made on disk until you answer or save; ignored (×), the first save into the
    library uses the folder shown and keeps it. The choice is kept in the preferences (`LibraryRoot`). Edit >
    Preferences > Library shows the folder with **Change…**; changing it moves no files (designs in the old folder
    stay there and open as designs outside the library). Choose another folder uses the system's folder chooser;
    where there is none, the line becomes a field to type the folder in. Script and screenshot runs never show it.
  * **Save** (Ctrl+S) of a design that was never saved writes `<library>/<current folder>/<name>.apx` at once: the
    current folder is the one chosen in the Library panel (else the library's top); a taken name becomes "Name 2",
    "Name 3"; characters a file name cannot hold become `_`. A design that has a file saves to its file, as before.
    **Save Outside Library…** (File menu, and a button in the panel) is the old Save As, with the system's file
    chooser. **Save a Copy in Library…** (File menu, Ctrl+Shift+S) asks the copy's name in the Library panel (Enter
    saves, Esc cancels); the tab keeps its own file (a design with no file yet becomes the copy).
  * **The Library panel** (the left panel's second tab, beside the Browser; `ops.wm.library_panel()`): the
    library's folders and designs as one tree, each design with the time of its last change and a dot while it is
    open in a tab. Click a folder to make it current, its arrow to open or fold it; double-click a design to open it
    (an open one comes to the front); drag a design or folder onto a folder to move it; right-click for Open,
    Rename, Move to Trash, Show in File Manager, New Folder Here; F2 renames in place; Delete moves to the trash.
    **New Folder** makes one in the current folder with its name ready to type over. The trash button shows what
    is in `<library>/.trash`, each with **Restore** (back to the folder it came from); nothing is ever deleted by the
    program. A design open in a tab cannot go to the trash ("close its tab first"); a renamed or moved design that is
    open follows (its next save goes to the new place). The panel reads the folders again every two seconds while
    shown, so files added by another program appear. Notes and refusals are one line at the top of the panel. No
    thumbnails yet: no `.apx` carries a picture today.
  * **Designs outside the library** open and save as before; their tab carries a small arrow-out mark (the tooltip
    says where the file is), and while one is in front the panel offers **Move into library** (the file moves into
    the current folder; the tab goes on with it there).
  * **Version stamps** (for linked models, below): every save writes two more keys into the `.apx` manifest,
    `versionId` (new for every save) and `contentHash` (SHA-256 of `document.json` and the attachments: the same
    content has the same hash). `Library.Read(relativePath)` gives `(version, hash, exists)` from the manifest alone,
    without loading the design; `Library.Item` adds the saved time. Older files read too (no version id; the hash is
    worked out from their content), and older builds read new files (the format name and archive version are
    unchanged; unknown manifest keys are ignored).
  * Commands: `ops.wm.library_root()` (say it), `(path="D:/CAD")` (choose it), `(ask=True)` (show the first-start
    line); `ops.library.list(folder="Brackets")`, `(trash=True)`; `ops.library.folder(folder="Brackets")`;
    `ops.library.new_folder(name="Brackets", parent="")`; `ops.library.rename(path="Brackets/Hinge.apx",
    name="Door hinge")`; `ops.library.move(path="Hinge.apx", folder="Brackets")`; `ops.library.trash(path=...)`;
    `ops.library.restore(name="Hinge.apx")`; `ops.library.open(path=...)`; `ops.library.save_copy(name="Hinge v2")`;
    `ops.library.save_outside(file_path=...)`; `ops.library.move_into(folder="")`; `ops.library.reveal(path=...)`.
    Paths are relative to the library with `/` between folders on every system. Where there is no library (a
    script run without a window, the browser page) they are not offered and say "The library belongs to the desktop
    window".
  * In the code: `Core/Session/Library.cs` (the folder's rules), `Core/Session/LibraryOps.cs` (the commands),
    `DocumentSet.Library` / `LibraryFolder` / `MoveAutosave` / `RecoverOrphans(dirs)`, `ApxArchive.ReadStamp`,
    `UI/Screen/Workbench.Library.cs` (first-start line, preferences, copy name), `UI/Editors/LibraryEditor.cs` (the
    panel), `NativeDialogs.PickFolder`.
* **Linked models** (the desktop makes them; every host opens and builds them): another design's bodies in this
  design as a reference, with a local copy, so the design knows when the source has a new version.
  * **Making one**: Insert > **Insert Linked Model…** (also File > Import; a file chooser that starts in the library),
    or drag a design from the Library panel into the 3D view (it lands where it is let go, on the ground plane).
    `ops.insert.linked_model(path="parts/Bracket", at="200, 0, 0")` (a path in the library or a file; `at` in mm).
    The bodies come in as **one component named after the source** ("Bracket", "Bracket 2"), with the source's own
    sub-components below it; that component's placement is where the linked model sits, so Move moves it afterwards.
    Refused, with the reason on the status line: linking a design into itself; a loop ("That would make a loop of
    links: Bracket → Shelf → Bracket"); the browser page. A source open in a tab with unsaved changes: the **saved
    file** is linked, and the status line says so.
  * **The local copy**: the source's visible solid bodies, written once (when linked or updated) as a STEP file by the
    session's kernel with the source's component tree, and kept inside this design's `.apx` as an attachment, read back
    as an inserted STEP file is. The link builds from it alone: the source is never opened to build (a design whose
    source was deleted, or opened on another computer, is whole). Flat patterns are left out (a sheet metal Flat
    Pattern's body is the part laid flat for making it, not part of it: "1 flat pattern left out"), and so are
    display-mesh bodies (meshes kept as meshes are not in a STEP file); the link's note says how many. The link also keeps the source's
    library path (and its file), and the stamp of the save it copied (`versionId`, `contentHash`, save time).
  * **Marks, no pop-ups**: where the source is saved again (another content hash), a **blue up-arrow** on the link's
    timeline entry and on its component row in the Browser, tooltip "Bracket was saved again <time>" (saved again with
    no change is no new version). Where the source is gone (deleted, trashed, moved where it cannot be followed), a
    **yellow triangle**, tooltip "Bracket is not in the library any more: the local copy is used": a warning, not an
    error; the design still builds. The marks are looked at when a design is opened, when its tab comes to the front,
    when any tab saves, after a library command (move, rename, trash, restore) and on the Library panel's rescan (every
    2 s); each look reads only the small manifest of each source. One status line per opened design says it
    ("Shelf: 2 linked models have newer versions"), never a dialog.
  * **Its menu** (right-click the timeline entry or the component row in the Browser; the ☰ button in the feature
    dialog's title): **Update to Latest Version** (`ops.link.update(feature="Bracket")`: the source is loaded in a
    scratch session and built, a new copy is taken; the placement stays, later features rebuild, one undo step;
    nothing new = "up to date", no undo step), **Break Link** (`ops.link.break(...)`: the bodies become ordinary
    inserted bodies of this design, same body keys, undoable), **Open Source in a Tab** (`ops.link.open_source(...)`;
    an open one comes to the front), **Replace Source…** (`ops.link.replace(feature=..., path=...)`: another design,
    same placement). `ops.link.status()` lists every link: current, newer version, missing.
  * **Read-only bodies**: a later feature may use a linked body (sketch on it, project it, measure it, joints,
    appearance, Combine with Keep Tools, copies and patterns, whose copies are ordinary bodies) but not change it: a
    cut, join, fillet, shell, move or delete aimed at it fails with "This body is linked from Bracket: break the link
    to change it." A cut that only passes through it (automatic targets) leaves it alone.
  * **Moved sources**: moved or renamed with the library's own commands, the link follows at once. Moved outside the
    app, the library is searched (not its trash or autosaves) for the one design with the same saved version, and the
    link follows it (status line says from where to where). Otherwise the warning, and Replace Source.
  * **The page**: a design with links opens and builds from its copies; the links say "source not available here" and
    carry no mark; making, updating, replacing and opening sources are the desktop's.
  * In the code: `Core/Features/LinkedModelFeature.cs`, `Core/Session/LinkOps.cs` (`LinkStatus`: taking a copy, the
    stamp check, following moves, loops; the commands), `EvalContext` (the read-only rule), `DocumentSet.RefreshLinks`
    / `LinksChanged`, `TimelineBar.LinkMark`, `BrowserEditor` (component row), `View3DEditor.DropPoint`.
* **Flow** (water and airflow; the FlowLab add-on on the desktop, built into the browser version): a workspace of its own (Flow, on the workspace button)
  that works out how air or water moves round a design or through it, with the lattice Boltzmann method on a grid of
  cubic cells. Full description and limits: [addons/FlowLab/README.md](../addons/FlowLab/README.md).
  * **Wind Tunnel** (`ops.feature.flow_wind_tunnel(speed=…, direction="PlusX", fluid="Air"|"Water"|"Custom",
    mirror="None"|"X"|"Y"|"Z", resolution=…)`): the design held still in moving fluid. Gives the drag, lift and side
    force (N), Cd and Cl (on the outline seen from ahead), and the Reynolds number on the design's width across the
    flow. The tunnel has 2.5 sizes of room ahead and beside and 5 behind, its sides slip, and it has no ground.
  * **Pipe Flow** (`ops.feature.flow_pipe(...)`: inlet and outlet picked in the view, or `inlet_side="MinusX",
    outlet_side="PlusX"` in scripts; `given="Speed"|"FlowRate"`, `speed=…` m/s or `flow_rate=…` L/min): fluid through a
    passage, in at one opening and out at another. Gives the pressure drop (Pa, inlet minus outlet), the flow rate
    and the fastest speed. Each opening is picked by its rim or the flat face it is in, and must be on the outside of
    the design's box facing along X, Y or Z. Its cell budget counts fluid cells only: a pipe inside a block keeps
    only the fluid (a list of neighbours per cell), so the bore gets far more cells.
  * **Resolution**: Quick, Coarse, Medium or Fine (about 60 thousand, 250 thousand, 1 million, 2.5 million cells;
    `resolution="Quick"`…). Coarse is the desktop's start, Quick the browser version's.
  * **Run** (`ops.flow.run(study=…, wait=False)`) works a study out in the background (wait=True: to the end, for
    scripts). A thin bar along the study's timeline entry shows how far along it is, the Flow panel gives steps and
    time, and a preview is drawn every few seconds. **Stop** keeps what it has. Closing the tab stops it.
  * The result is kept in the design file (attachment `flow-<study id>`, replaced by each run) with a key of its
    settings and the bodies' triangles. When the design or a setting changes, an orange mark on the timeline entry
    and on its pictures' Browser rows says "out of date — Run again" (no pop-up); the old result stays drawn.
  * What is drawn (VIEW, or the study's Display settings): a section plane coloured by speed or pressure (click its
    blue ball to select the study, then drag its handles, or type Section Offset), streamlines, and pressure on the
    surface, all from the time-averaged field (over the same readings as the numbers), with the colour scale and
    its values down the left of the view. In Pipe Flow the studied bodies are drawn faint, so the flow inside reads at
    full strength; in a Wind Tunnel they are drawn solid (See Through, off), since the flow goes round them. A wind
    tunnel's pictures keep to the design and its wake (Picture Size: Around the Design, a length ahead, three behind,
    the design's own size or half its length above, below and beside; or Whole Tunnel), and its streamlines start in
    a row up the section plane, just off it on the side worked out (Streamlines Start: On the Section; or Across the
    Front, a rake over the design's whole front). A picture coloured by value is not tinted while the pointer is over
    it (the tint would change what its colours say). The Flow panel under the view
    shows the state, the numbers, the colour scale with values, and the notes; the dialog has the notes in full.
  * Each result says how far to trust it: settled or not, still swinging, the share of the design thinner than a cell
    (left out of the flow), and the modelled viscosity the grid needed, with the error that share gave in the tests
    (sphere drag at Reynolds 20–100 within 3–6 %; at 10 thousand–100 thousand 40–70 % high on Coarse, 10–30 % on
    Medium; a straight channel's pressure drop 6–120 % high as that share went from 9 to 160 %; a 12 mm channel with
    four bends at Reynolds 1200 against 22.3 Pa: 12 % high on Coarse, 29 cells across its bore, about 5 % on Medium).
  * Limits: no free surface (no waves, filling or waterline), no heat, air up to Mach 0.3, openings on the box's sides.
    A narrow opening (a few cells wide) slows a run: the solver's step is cut by the square of the inlet's width over
    the narrowest place's, which is right for a nozzle and too strict for several slots side by side (the enclosure
    sample: about eight times the steps).
  * **Samples** (`samples/flow_pipe.apxs`, `flow_car.apxs`, `flow_enclosure.apxs`, on the Welcome dialog's More
    examples): each builds its design and study and hands the study a result shipped beside it
    (`ops.flow.use_stored(study=…, file="flow/<name>.flow")`, made with `ops.flow.save_stored`). It is taken only
    when its key (settings and the design's triangles) is the study's own; otherwise the study opens "not run yet",
    with a warning. They are at Quick, so the three results are 1.4 MB together (the car at Coarse alone would be
    1.7 MB). The build copies `samples/flow/` next to the program with the scripts. A sample may set its own opening
    view: `ops.wm.look(direction="x,y,z", zoom=…)` turns the view to look from that direction (from the design toward
    the eye, Z up) and fits it, `zoom` times closer, toward the design's own solids (the car: from the front left,
    2.4 times closer than fitting its pictures). Without a window it does nothing.
  * **In the browser version** Flow is built in (registered as the add-on would be, so Settings > Features turns it
    off there too). The page has one thread: a run is worked a slice at a time between frames (`SlicedWork`), about
    8.5 million cells a second in headless Chrome on a 2-core machine (wasm SIMD), with a guess at the time left in
    its progress. A study made on the desktop opens there drawn and up to date, and a run made there opens on the
    desktop the same (the result's key does not depend on where it was worked out).
  * A design holding features of an add-on that is not where it is opened opens with
    a one-line note: such a feature is kept aside unchanged, with what it refers to, and written back in its place
    on save; it is not worked out or drawn there.
  * In the code: `addons/FlowLab/FlowLab.Core` (the solver: `LbmSolver` whole box, `SparseLbmSolver` fluid cells only,
    `FlowStudy`, `FlowRun`, `FlowResult`), `addons/FlowLab/FlowLab` (the workspace: `FlowStudies.cs`, `FlowJobs.cs`,
    `FlowPicture.cs`, `FlowAddon.cs`), `IFeatureMark` (marks on timeline and Browser), `IUiHost.Post`,
    `ApxArchive.Contents.LeftOut` and `Document.Kept` (features of an add-on that is not here), `ViewLegend`
    (`AddViewLegends`: an add-on workspace's colour scale in the view), `Feature.SeeThroughOpacity`.
* **Welcome** (Help > Welcome, `ops.wm.welcome()`; the browser version shows it when it starts): what TarazedCad
  is in a sentence, then a panel with two faces. The front: **New Design**, **Open a File...**, two samples (Rocket
  and Airplane: `SampleLibrary.Featured`, one line to change), **More examples**, and **Try our games** (the
  author's games page; the address is the `Games` entry in `Directory.Build.props`, empty = no button). The
  browser version has **Try our desktop version** beside it (under it on a narrow screen), all year: it opens the
  desktop version's download page, the project's latest release on GitHub (the `Desktop` entry in
  `Directory.Build.props`, empty = no button); the desktop version has no such button. At Christmas (the season
  above, `Season.cs`) the browser version's Welcome has a **garland** along its top edge: pine branches with
  needles hung in swags, round bulbs in red, gold, blue and silver, and a red bow at each hook, drawn by the UI
  itself; it has its own strip above the dialog's content, so nothing is covered, on a phone as on a wide screen.
  The desktop version's Welcome has no garland. **More
  examples** turns the panel over: a small **Back**, and every sample in three columns (one column on a narrow
  screen). The dialog is as tall as the face it shows. It always opens on the front
  (`ops.wm.welcome(examples=True)` opens it at the list); Escape on the list goes back to the front, Escape on the
  front closes. At its foot, on both faces: Buy me a coffee, GitHub, Install as an app (where the browser offers
  it), Close.
* **Settings > Features** (Edit > Features..., or Document Settings → Features): a checkbox for each set of tools.
  Everything is on by default. Switching a set off puts its tools away and nothing else:

  | Set | What goes when it is off |
  |---|---|
  | Sheet Metal | the SHEET METAL group and Create > Sheet Metal: the rule, Flange, Contour Flange, Edge Flange, Bend, Hem, Unfold, Refold, Flat Pattern and its DXF |
  | Drawings | the Drawing workspace and every `drawing.*` command |
  | Rendering | the Render workspace and every `render.*` command |
  | Joints and Motion | Joint, As-Built Joint, Drive Joint, Motion, Explode and the other exploded-view commands (New Component, Ground and components themselves stay) |
  | Hardware and Threads | Insert > Hardware, Thread, the thread list, Panel Cutout |
  | Electronics (KiCad) | Insert > KiCad Board and its Update |
  | Route Pipe | Route Pipe |
  | Configurations | the Configurations tab, the switcher in the title bar and in the Browser, every `config.*` command |
  | 3D Print | MAKE > 3D Print |
  | each add-on | one row per add-on DLL, under the name the add-on gives itself (Flow, Spur Gear): everything it brought, its workspace included |

  The core (sketching, Create and Modify, Inspect, components, files, the timeline) is in no set and cannot be
  switched off. What off does: the set's toolbar group, menu entries, workspace and panel are not drawn (a group or
  submenu left empty goes too); if the window is in a workspace that is switched off it goes to Design; a command
  of the set reached another way (the command search, a key, a line in the Console) answers
  `Sheet Metal is turned off: Settings > Features.` and does nothing. What off does not do: it never touches a
  design. A design made with the set opens, builds, saves and exports exactly as before, its samples open from
  File > Open Sample and the Welcome dialog (a script or a sample is the design's own making and is never refused),
  and a feature that is there can still be edited from the timeline (its dialog says `Sheet Metal is off (Settings >
  Features)` in small letters at the foot). Opening such a design says once, in the status bar, `This design uses
  Sheet Metal, which is turned off in Settings > Features.`; nothing is switched on by itself.
  **Add-ons**: off hides the add-on at once, and from the next start its DLL is not loaded at all. It stays in the list by its remembered name; turning it
  on loads it at once. If a design needs a feature type of an add-on that is off, the add-on is loaded then (its
  tools stay hidden), because the design could not be read without it. A DLL that fails to load stays listed with
  its error. The choice is kept in `preferences.json` (`FeaturesOff`, a list of ids: `sheet_metal`, `drawings`,
  `rendering`, `joints`, `hardware`, `electronics`, `route_pipe`, `configurations`, `print3d`, `addon:<dll name>`);
  a file without the key has everything on. From a script: `ops.prefs.feature(id="sheet_metal", on=False)`,
  `ops.prefs.feature(id="all", on=True)`. For one run only, without reading or writing the preferences:
  `TarazedCad --features-off sheet_metal,drawings ...` or `--features-off all`. In the browser version the list is
  the same without the add-ons; a set the page cannot run (3D Print) is greyed with the reason.
* **Graphics card** (Windows, a computer with more than one): Document Settings → Graphics card says which card
  TarazedCad is running on and offers **Any** (the default: Windows decides), **Power saving** and **High
  performance**, each with the name of the card Windows means by it. TarazedCad cannot pick a card itself (OpenGL
  has no way to); the choice is written where Windows keeps it per program (Settings → System → Display →
  Graphics shows the same entry) and is read when a program starts, so it takes effect when TarazedCad is started
  again ("Restart now" does that, asking about unsaved changes first). A copy of TarazedCad in another folder is a
  different program to Windows; it is given the stored choice at its first start and restarts itself once.
  What it covers: a screen wired to one card with another free to draw for it (a laptop with two cards, a
  desktop with the monitor on the motherboard's output and a card beside it). Limits: Windows offers these two
  classes, not a card by name, so of three cards one cannot be chosen; where each card has monitors of its own
  an OpenGL program is drawn by the card whose monitor it is on, whatever is set here; and the drivers have the
  last word, which is why the panel shows the card actually in use. Written against the Windows documentation
  and not yet run on a computer with two cards.
* **DXF**: Insert → Import DXF (or Insert File / Open with a `.dxf`) reads ASCII DXF R12–R2018 into a sketch — lines,
  arcs, circles, ellipses, bulge polylines, NURBS and fit-point splines, points and nested/mirrored/arrayed blocks come
  in exactly; units from the file or overridden, layer filters, construction layers, placement, and curve ends within
  the join tolerance are connected so outlines become extrudable profiles (text, dimensions and hatches are reported
  and skipped). File → Export → Export DXF writes a sketch or the selected planar faces (outline and holes, optionally on separate
  layers) as R2000 or R12, with curves kept as exact arcs, circles and splines.
  `ops.sketch.import_dxf(file_path="panel.dxf", join_tolerance=0.01)`, `ops.export.dxf(file_path="cut.dxf", hole_layer="HOLES")`.
* **3D printing**: File → Export → 3D Print (or MAKE → 3D Print in the toolbar) writes the selected bodies, or every
  visible body, to a 3MF file and opens it in a slicer: the one set under Document Settings → 3D Print, otherwise the
  first installed of OrcaSlicer, Bambu Studio, PrusaSlicer and UltiMaker Cura (Program Files / the per-user Programs
  folder on Windows, Applications on macOS, the PATH on Linux). Without a slicer it says so and keeps the file in the
  temporary `TarazedCad/3D Print` folder. Export… also writes `.3mf`. Each body is one named object in millimetres with
  its appearance colour, and the triangles of its painted faces carry their own colour (Appearance on faces); the CAD triangles are welded into closed meshes (a body that does not close is reported).
  Slicing itself (layers, infill, supports, G-code) is left to the slicer. `ops.export.3d_print(open_in_slicer=False, file_path="part.3mf")`.
* **Threads and holes**: Modify → Thread puts ISO metric (M1.6–M24 coarse/fine), UNC/UNF (#2–1/2"), UNEF or 1/4-36 UNS
  threads on holes or shafts — cosmetic (spec stored, helix drawn) or modeled (ISO 68-1 profile cut). The Hole feature's
  Hole Tap Type drills the tap drill and threads the hole, or sizes a close/normal/loose clearance hole (ISO 273 /
  ASME B18.2.8). `ops.inspect.threads()` lists every thread with its designation ("M3x0.5 - 6H").
* **Hardware library** (Insert → Hardware): socket, button, pan and countersunk screws (ISO/ASME), nuts, washers, lock
  washers, hex standoffs, PEM S/CLS nuts and FH studs, SMA/N/TNC bulkhead connectors — parametric parts in their own
  component, placed on a face, in a hole, at sketch points or at the origin.
  `ops.insert.hardware(part="shcs_iso4762", size="M3", length="12 mm")`.
* **Panel cutouts** (Create → Panel Cutout): SMA (D-hole/round), N (4-hole flange/D-hole), TNC, D-sub shells 1–5
  (front/rear mount) and MIL-DTL-38999 Series III shells 9–25 (jam nut, square flange) with their mounting holes, as
  an editable timeline feature positioned by X/Y on the face. `ops.feature.panel_cutout(type="DSub", shell="E", x="10 mm")`.
* **Sketch text and Emboss**: Create → Text in a sketch places text in a frame you can drag, dimension and rotate
  (height can be a parameter; any installed TrueType family; letters are exact curves with counters kept). Hershey
  Simplex gives single-line text for engraving with a cutter. Create → Emboss raises (Emboss) or cuts (Deboss) text and
  profiles into a planar face or wraps them around a cylinder; Engrave Strokes cuts tool-width grooves along single-line
  text. Decals are pictures for renders; Emboss makes geometry a shop can machine.
  `ops.sketch.text(text="RF OUT", height="3 mm")`, `ops.feature.emboss(mode="Deboss", depth="0.5 mm")`.
* **Assemblies — joints and exploded views**: put bodies into components (New Component), ground the part that stays
  and connect the others with Joint (rigid, revolute, slider, cylindrical, planar) on face centres, round-face axes,
  circle centres, edge points or origin axes; joints are timeline features solved outward from the grounded parts, with
  drive values and limits (drag the joint handle, use the Properties panel, `ops.assembly.drive_joint(joint="Lid Hinge",
  value="-90 deg")`, or Motion in the player bar). As-built Joint connects parts where they are. Exploded views are
  explode steps (the Explode tool, `assembly.explode_step`, or Auto Explode) played from 0 to 100 % in the player bar;
  they never change the model, show trail lines and are what renders use. See `samples/airplane.apxs`, and `samples/vise.apxs` for a slider joint with limits and
  `samples/flashlight.apxs` for an explode along one axis.
* **Drawings** (Drawing workspace): ISO A4–A0 and ANSI A–E sheets with zones and a title block (third angle by
  default), base, projected, isometric, section and detail views by hidden-line removal on either kernel. Sections
  (ASME Y14.3) are full, offset (a stepped cutting line through several features; the changes of plane are not drawn
  in the view, the cutting-plane line shows them), half (a quarter removed, divided from the unsectioned half by a
  centre line) and broken-out (a spline or polygon boundary drawn on a view, material removed to a depth, the cut
  face hatched, a thin break line where the boundary crosses material). Centre marks and lines, ASME dimensions with
  tolerances (symmetric, deviation, limits, basic, reference), hole and thread callouts from Hole, tapped-hole and
  Thread features ("4X Ø4.5 THRU", "2X M3x0.5 - 6H ↧8.0"), notes with leaders, and GD&T per ASME Y14.5-2018:
  feature control frames (all 14 characteristics, Ø zones, MMC/LMC, projected zone, free state, tangent plane, up to
  three datum references with modifiers, composite and two-segment frames, text above/below) placed under a
  dimension, on a leader to an edge or hole, or free; datum feature symbols on an edge (or its extension line), on a
  feature-of-size dimension line or leader shoulder, or free. GD&T symbols are vector geometry, so frames print the
  same in the editor, PDF and DXF, and the symbols (⌖ ⏥ ⟂ Ⓜ …) also work in any note. Views, dimensions and GD&T
  follow model edits and view moves; a dimension whose geometry disappears is flagged and marked LOST REF on the
  sheet. The title block takes the part number, description and configured document properties (material, finish,
  revision) of the active configuration, shows the configuration's name, and expands field codes such as
  `{partnumber}-1`. Export to vector PDF (1:1 paper scale, line weights, dashes, selectable text) and layered DXF.
  `ops.drawing.*`; see `samples/house.apxs` and `samples/pillow_block.apxs` (GD&T, sections).
  * **Units**: a drawing is in the design's unit (Document Settings > Units: in and ft give inches; mm, cm and m give
    millimetres) until the sheet's properties choose one (Units: As the design, Millimeters, Inches). Dimensions,
    the tolerance note, the edge-break note (`{BREAK}`: .008-.020 or 0.2-0.5), the UNITS box, PDF and DXF all
    follow it. Inches and millimetres each keep their own decimals and tolerances, so switching back and forth loses
    nothing. A drawing saved before this keeps millimetres, as it was drawn; Units > As the design brings it to the
    design's unit. `ops.document.units(unit="in")`, `ops.drawing.settings(units="Inches")`.
  * **The front** (a base view's properties: Side Shown, Turn with ↺ and ↻, Front Face > Pick a Face; or right-click
    the view: Pick the Front Face, Turn Left 90°, Turn Right 90°): any of the six sides, or a flat face clicked on
    the view, becomes the front, and Turn turns the picture in quarter turns. The views projected from it follow.
    Its dimensions keep what still lies across the sheet (a horizontal one becomes vertical after a quarter turn);
    one that now measures along the line of sight is marked LOST REF and listed. Refused in words: a click on
    nothing, a curved face. `ops.drawing.edit_view(view=, orientation="right", turn="90", front_face=[x, y])`.
  * **Fold dimensions** (Annotate > Fold Dimensions, or right-click a view of a flat pattern): click an edge of the
    blank, and every fold line running along it is dimensioned from that edge, square across, nearest first, stacked
    outside the blank, with UP or DOWN: the back-gauge setting for each fold, from the edge that goes against the
    gauge, not from the nearest edge. Click another edge for the folds along it; a fold already dimensioned from that
    edge is left as it is. They follow the model (a taller wall moves its fold's figure) and go to PDF and DXF.
    Refused in words: a view with no fold lines, a click that is not on a straight edge, an edge no fold runs along,
    an edge already done. `ops.drawing.fold_dimensions(view=, edge_at=[x, y])` (sheet mm) or `edge_point=[x, y, z]`.
* **Configurations** (Modify → Configurations, or the selector next to the design name): one design, many variants —
  columns are configurations, and each item that varies is one line, in collapsible sections: status, part number and
  description, then user/model parameters, feature suppression, feature options (hole type, connector cutout …), body
  appearance and visibility, document properties.
  Empty cells inherit the base design. Switching is instant and undoable; while a configuration is active, edits to
  configured items are stored in it and other edits change the base design. Failing variants are flagged with the
  feature that fails. File → Export → Export Configurations writes every variant to STEP/STL/OBJ/DXF, a PNG render or its
  drawing (PDF or DXF, each with that configuration's part number, description and geometry) named by a pattern such
  as `{name}_{partnumber}.step`; `ops.drawing.export_pdf(configurations="all")` puts every configuration's sheets in one
  PDF. `ops.config.*`; see `samples/desk.apxs` and `samples/flange.apxs` (the bolt count is a column).
* **Animation export** (Render → Animation panel, `ops.render.animation(...)`, or `--render-animation`): turntables
  orbit the model (360° loops seamlessly; the studio turns with the camera unless fixed), explode plays 0→100 % (with
  hold and return), joint moves between its limits, gltf plays the clip, explode+turntable explodes then orbits.
  Output: `.avi` (Motion-JPEG — plays in VLC and Windows, imports into editors; make MP4 in an editor or with
  `ffmpeg -i in.avi -c:v libx264 -pix_fmt yuv420p out.mp4`), `.gif`, or `frames/%04d.png` (alpha kept). Frames are
  deterministic and the design is left untouched; turntable frames reuse the model's BVH. See `samples/boat.apxs`.
* **KiCad boards** (Insert → KiCad Board, or open a `.kicad_pcb`): a KiCad 6+ board comes in as live reference — the
  board body with outline, cut-outs and drill holes in the stackup's mask colour; a component per footprint with its
  STEP/VRML model placed as KiCad's 3D viewer places it (placeholder boxes for missing models, models embedded in the
  design); and named references for enclosure design: Outline Top/Bottom sketches, Board Top/Bottom planes, an axis and
  sketch per mounting hole (H1…) and per connector (J1…, at the mating face, facing outward), and a Mounting Holes point
  sketch. Holes, standoffs and panel cutouts built on them (Panel Cutout → Align to Axis) follow the board: right-click
  the board → Update from File after editing it in KiCad. Models are found through the board's folder, Document
  Settings → KiCad and `KICADn_3DMODEL_DIR`. See `samples/board_case.apxs`.
* **Sheet metal** (the SHEET METAL group of the toolbar, Create → Sheet Metal; back since December 2026, eight
  tools): a part folded from one sheet, and the flat blank to cut it from. For two folded parts joined by a screw
  they turn on, see "Sheet metal with a screwed pivot: the steps" below.
  * Script helpers these samples use: `ops.select.faces(body=, normal=, near="x, y, z")` keeps only the matching
    face nearest a point (with `normal="cylinder"`: the wall of the hole there); a joint origin may say
    `cylinder near x y z` for the hole nearest a point of the component (`body <name> cylinder near 30 1 30 flip`);
    `ops.body.rename(body=, name=)` and `ops.component.rename(component=, name=)` take the shown name as well as
    the key, and say so when there is no such body or component.
  * **Sheet Metal Rule** (`ops.sheet.rule(name=, thickness=, bend_radius=, k_factor=, relief=, relief_width=,
    relief_depth=, tear_width=, corner_relief=, corner_relief_size=, rename_to=)`): the thickness, the inside radius of a bend and the K-factor (where in
    the thickness the sheet keeps its length when bent: 0 the inside face, 1 the outside) that every sheet feature of
    a body reads, the relief cut beside a narrow flange (a rectangular notch or a tear), and the corner relief cut
    where two bends meet at a closed corner (Round, Square, Tear or Tear-drop; see Edge Flange). Rules are saved with the
    design; each value is an expression, and `thickness` and `bend_radius` are names inside a rule
    (`bend_radius = thickness`). Changing a rule remakes every part that uses it. `ops.sheet.rule_remove(name=)`
    removes one that nothing uses.
    **Changing the rules in the window.** The rules are in the Browser under **Sheet Metal Rules**, and they are
    changed there, in place (nothing pops up). A click on a rule opens its values under its row: Name, Thickness,
    Bend Radius, K-Factor, Bend Relief, Relief Width, Relief Depth, Tear Width, Corner Relief (Round, Square, Tear or
    Tear-drop: what an Edge Flange cuts where two bends meet at a closed corner) and Corner Relief Size (how far a
    round, square or tear-drop relief reaches from the corner point; "thickness + bend_radius" to start), then a line saying what they come to
    and which features use the rule ("1.5 mm thick, bend radius 1.5 mm, K-factor 0.44. Used by Plate."). A value
    typed over is taken at once: the features that use the rule are built again (also the one in an open dialog),
    and each change is one undo step. A new Name is followed by the features that name the rule. **Add rule**, under
    the rows, adds one with the starting values and a name of its own ("Rule 4"); **Remove** removes the open rule.
    What cannot be is said in a red line under the fields and nothing is changed: a value that does not work out
    ("the K-factor must lie between 0 (the inside face) and 1 (the outside face)"), a name another rule has, and
    removing a rule that is in use ("Steel 1.5 mm is used by Plate, so it stays. Give that feature another rule
    first."). Three ways lead there: **SHEET METAL > Sheet Metal Rule...**, the small pencil button beside every
    **Rule** field, and the Browser itself (in the console, `ops.sheet.rule(name="Steel 1.5 mm")` with nothing to
    change shows that rule).
    **A rule is there the moment a tool asks for one.** Starting Flange or Contour Flange (or the rules command) in
    a design that has no rule gives it the three starting rules there and then (Steel 1.5 mm, Aluminium 2 mm,
    Stainless 1 mm), so the dialog previews at once. (Cancel the tool and those rules go again with it, if they
    were not touched: a cancelled dialog leaves the design as it was. A rule changed in the browser while a dialog
    is open stays whatever the dialog ends with.) The tool's **Rule** field is a list of the design's rules and
    is never empty: it shows the first rule until another is picked. (In a script `rule=` may still be left out:
    it then names the design's first rule. No tool here starts from a body that is already there, so there is no
    thickness to read a first rule from; the starting rules are the same three as before.)
  * **Flange** (`ops.feature.sheet_flange(rule=, side=)`): the first plate, one closed sketch outline thickened by
    the rule's thickness. It takes one outline: in its dialog a second outline picked takes the first one's place
    (the first is let go), with no word about one too many. The same goes for Bend's one Bend Line. Tools that take
    several keep adding: Contour Flange's side view (its lines), Edge Flange's and Hem's edges, and the bodies of
    Unfold, Refold and Flat Pattern. Refused: no outline, an open one (it names Contour Flange, the tool for a
    part drawn from the side); in a script, more than one.
  * **Contour Flange** (`ops.feature.sheet_contour_flange(rule=, length=, extent=, flip_direction=, side=,
    rule_radius=, bend_radius=)`): a sheet from its SIDE VIEW, an open chain of straight sketch lines (pick the
    lines, or in a script the whole sketch). Each line is a plate, each corner a bend of the rule's radius, 1 to 179
    degrees. The thickness goes to one side of the chain (Side 1: its left, going from the first line to the last),
    so the lines drawn are one face of the sheet: at a corner that turns toward the metal they are the outside, at
    one that turns away the inside. The length runs to one side of the sketch (Flip Direction: the other) or half
    each way. The longest line is the plate the part lies on when it is laid flat. The plates and bends are
    recorded like Edge Flange's, so Edge Flange, Hem, Bend, Unfold and Flat Pattern work on the result. Refused in
    words: an arc or any curve in the side view (lines only: draw the two lines to their sharp corner), a closed
    outline (that is Flange's), lines that are not one chain (a gap, a branch), a line too short for the bends at
    its ends, a corner that folds right back (that is a Hem), a chain that runs into itself.
  * **Bend** (`ops.feature.sheet_bend(angle=, up=, flip_fixed=, line_position=, rule_radius=, bend_radius=)`): folds
    an existing plate along ONE straight sketch line drawn on it, running right across it from edge to edge (it may
    run past the edges). 1 to 179 degrees, up (toward the plate's top face) or down, the rule's radius or its own.
    Seen from the plate's top, the side to the right of the line stays where it is (Flip Fixed Side: the left); the
    walls on the moving side go along. The line is the bend's middle, or where it begins on the fixed side, or
    where it ends (Line Is: Centre, Start, End). No sheet is added or lost: the strip one bend allowance wide
    becomes the bend, so the flat pattern of the bent part is the plate as it was, holes on both sides included. A
    slot with straight sides square to the line is bent across. Refused in words: a line that stops short of the
    plate's edges, more than one line, a line off any sheet metal plate, a line through an earlier bend or nearer
    to it than the new bend is wide, a round hole or a slanted edge on the line, a line so near an edge that no
    sheet is left on one side, a countersink or another wall in the strip, a fold that runs into the part. Needs
    exact faces (not the mesh kernel).
  * **Hem** (`ops.feature.sheet_hem(type=, gap=, length=, position=, flip=, width_mode=, width=, start_offset=,
    end_offset=, corner_gap=)`): an edge folded right back on itself, 180 degrees, on straight outer edges of a
    plate or wall. Pick the edge on the face the hem is to fold over (Flip Side: the other face). **Closed** lies
    0.1 mm off the plate (inside radius 0.05 mm: a bend is a true arc and needs some radius); **Open** leaves the
    gap given (inside radius half the gap, at least 0.02 mm gap). Length is the flat return past the fold.
    Position: Material Inside cuts the plate back by the fold so the part keeps its size; Bend Outside starts the
    fold at the old edge. The flat pattern grows by pi × (inside radius + K × thickness) + the return, less the
    cut-back. Along the edge and at corners it has Edge Flange's settings. The list also shows **Teardrop (not
    built)** and **Rolled (not built)**: choosing one is refused in those words. Also refused: what Edge Flange
    refuses of an edge, a return of no length.
  * **Unfold** (`ops.feature.sheet_unfold(bodies=)`) and **Refold** (`ops.feature.sheet_refold(bodies=)`): Unfold
    lays a folded body flat IN THE TIMELINE, where its first plate is (that plate does not move), so the features
    after it cut the flat sheet with the ordinary tools; Refold folds it back with those cuts. Between the two the
    body is a sheet body of one plate (its flat pattern is itself). All of a body's bends are laid flat (choosing
    some is not built). What Refold carries back exactly: a cut wholly on plates, of any outline; and a cut across
    a bend whose sides there are straight and square to the bend line or along it (a slot may have round ends if
    they lie on the plates; a cut that ends on a bend folds as far round as it reaches). Refused at Refold, naming
    the bend and what to do: a round hole or a slanted or curved cut on a bend. Also refused: something cut only
    part way through while flat (a pocket, a countersink: make it after Refold), metal added while flat, a body
    moved, mirrored, scaled or folded again while flat, Refold with nothing unfolded, Unfold of a body no sheet
    feature made or of one already unfolded. Countersinks and pockets made BEFORE Unfold are not shown flat (a
    warning says so) and are back after Refold. Both need exact faces. See `samples/sheet_tray.apxs`.
  * **Edge Flange** (`ops.feature.sheet_edge_flange(height=, datum=, angle=, position=, flip=, width_mode=, width=,
    start_offset=, end_offset=, rule_radius=, bend_radius=, corner_gap=, corner=, flip_overlap=,
    rule_corner_relief=, corner_relief=, corner_relief_size=)`): a bend and a flat wall on straight edges
    of a plate or of a wall made before. Pick the edge on the face the wall is to turn toward (Flip Side turns it to
    the other). Height is measured from the outside corner (Outer), the inside corner (Inner) or is the flat wall
    alone (Bend); the angle is 1 to 179 degrees; Position says where the wall stands on the old edge: its outside
    face on it (Material Inside: the plate is cut back and the part does not grow), its inside face on it (Material
    Outside), or the bend beginning at it (Bend Outside). Along the edge it takes the whole edge, a width centred on
    it, or the edge less an offset at each end; beside a flange narrower than its edge the rule's relief is cut.
    Several edges in one feature are flanged together, and where two meet at a corner the **Corner Type** says how
    (v189): **Butt** (a new flange's choice): one wall runs through to the corner and the other ends the **Corner
    Gap** short of its inside face, so the walls stand exactly the gap apart; the wall on the longer edge runs
    through (on edges of one length, the edge picked first), and **Swap Which Overlaps** swaps them. **Mitre**: both
    walls are cut on the plane halfway between them (45 degrees at a square corner), the gap measured square across
    between the two cut faces. Either way the walls run on past the ends of their bends, and each bend stops short
    of the corner, where a **corner relief** is cut from the plate: **Round** (the rule's starting choice; a quarter
    round where the two bends begin), **Square**, **Tear** (no hole: the bends stop the rule's tear width short of
    each other, the tightest corner), or **Tear-drop** (v193; the author's ruling of 20 Dec 2026 offered it, and v189 had
    built a plain tear in its place): straight sides along the two bends' starting lines from the corner point to
    where the bends stop, closed by a round end that touches both there (at a square corner the round's radius is
    the size, its centre the size from each line; the cut is the square of the size and three quarters of the
    circle). Round, Square and Tear-drop reach the **Corner Relief Size** from the corner point (the round's
    radius, the square's side, the tear-drop's straight sides; the rule's is "thickness + bend_radius"). The relief is the rule's (**Rule's
    Corner Relief**) unless the feature sets its own (Corner Relief and Relief Size in the dialog). The dialog says
    what the corners came to ("4 corners: the walls stand exactly 0.25 mm apart (the wall on the longer edge runs
    through); a round corner relief reaching 3 mm is cut into the plate."). A gap of 0 is taken as typed: the walls
    touch face to face and are one solid there (a closed corner, ready to weld); laid flat each wall still unrolls
    with its own bend. The flat pattern lays the longer walls and the reliefs flat, the bend lines where the bends
    are, and Refold gives the folded part back. A mitred wall is cut on a slant through its thickness: laid flat it
    is drawn at its full extent (its outside face's) and the flat pattern's notes say it is bevelled.
    An edge that ends on a bend made before (a second Edge Flange between the first one's walls): the earlier wall
    runs through, and the new one stops the gap short of it (Mitre acts as Butt there: it would have to cut the
    earlier feature's wall). Corners that are not square are closed the same way (Mitre cuts on the plane halfway
    between the two walls); a corner that cannot be closed without the walls running into each other is refused in
    words that say to choose Corner Type Open or a smaller gap. Mitred walls that lean outward (an angle under 90
    degrees) fold, but laid flat their slanted outside faces would lie over each other near the corner: the flat
    pattern says it would overlap itself (choose Butt for such a part). Kept as before (the corner from before, said
    in the dialog when there is one to close): an inside corner of the plate, a flange that stops short of its
    corner, and Hem (its return lies back over the plate).
    **Open** is the corner from before v189: each wall ends with its bend, the bends stopping the Corner Gap short of
    each other, so at a square corner the walls stand the bend radius AND the gap apart (the dialog says the figure:
    "At a square corner the two walls stand 2.25 mm apart (the bend radius 2 mm and the gap 0.25 mm)."). **Designs
    saved before v189 keep their walls exactly as built**: their Edge Flanges open as Corner Type Open. The dialog of
    such a flange says it keeps that corner as built and has a button under its note, **Close the corners (Butt)**:
    one click closes them in the preview, OK keeps it as one undo step, Cancel leaves the corner as it was. A script
    that wants the corner from before says `corner="Open"`.
    Refused in words: a curved edge, an edge across the
    thickness or where a bend begins, a bevelled plate edge, a height the bend alone uses up, a wall that would run
    into the part.
    **The folds keep to their edges when the plate is moved or resized** (v193). A picked edge carries the point
    where its middle was; when the plate moved or changed size, the edge nearest that point could be another one,
    and a fold jumped there with no word (a wall on the far edge and one on the right edge, the plate moved by
    (40, 25) in its sketch: both walls landed on other edges), or was refused once the plate had moved more than a
    quarter of its size. Now Edge Flange and Hem note, when an edge is picked, where it lies on its plate: the plate,
    the side of its outline, the top or bottom face and how far along (saved with the feature as EdgeSides; nothing
    to set), and find the edge there. If the note no longer fits the plates (the features before were changed so
    that the plate is not there, or its outline was drawn again with another number of sides) the edge is found as
    before; if it fits but no edge is left at that place, it is refused in words ("The edge this flange was put on
    is no longer there ... Re-select it."). Designs saved before v193, and edges not along a plate's side (a hole's,
    a cut's), are found as before. Tested by moving and resizing the plate under a tray, two flanges and a hem,
    with holes drawn on the plate before (SheetMetalTests.Jumps.cs), each against the part built there from the
    start. A sketch on a face, and projected edges, keep to their face and edges too (v193; see Sketch above).
  * **Flat Pattern** (`ops.feature.sheet_flat_pattern(bodies=, placement=)`): the body laid flat as a body of its
    own beside the part, clear of every other body and of the blanks laid out before it (two parts of one design
    never get their blanks stacked; the blank can be moved afterwards and its bend lines go with it). In the 3D view
    the bend lines are drawn on the blank: long green dashes fold up, short red dashes fold down, seen from the top
    face. Lengths come from the formula, bend allowance = angle × (radius + K × thickness), and the
    outline of every plate is read from the finished solid, so holes and notches made with the ordinary tools (Hole,
    Extrude cut, a cylinder cut) land where they belong. The pattern is what is cut THROUGH the sheet: a countersunk
    or counterbored hole shows as its through hole, a bevelled or rounded edge at the plate's full extent, a pocket
    that does not go through is left out, and the feature says so in a warning. Refused, naming the face: a body no
    sheet feature made, something joined on or raised above a plate, a pattern that would overlap itself.
    **A cut across a bend** is laid flat when its walls are flat and square to the bend line or along it: a slot
    that runs from one plate over the bend into the next, a notch at a bend's end, a slot along the bend. The bend
    line is then drawn in pieces, either side of the cut, and the report gives its length without the cut. A cut
    that stops inside the bend's thickness is shown at its full extent, with a warning. Refused, with the bend's
    name and what to do: a round hole or any curved cut on a bend, and a cut whose sides cross the bend at a slant.
    No separate Sheet Cut tool is needed for these: use Extrude, Box or a cylinder with operation Cut. On a drawing
    sheet, a view that looks square onto a blank shows its bend lines: a bend up as a chain line, a bend down as a
    dashed line (not in sections, and not in views of the folded part). `ops.sheet.flat_report()` gives the flat size and a line per bend (up or down, angle, inside
    radius, length, allowance); `ops.export.flat_pattern(file_path=, units=, version=)` writes the DXF for the
    cutter: outline and holes on layer OUTLINE, bend lines on BEND_UP and BEND_DOWN, lower left corner at the origin.
    The flat pattern needs exact faces: with the mesh kernel the folded part is made and the flat pattern says what
    it needs. See `samples/bracket.apxs`.
  * **Sheet Cut** is the one tool of older designs that is not a tool any more: such a feature opens as a
    placeholder that says "Sheet Cut is no longer a tool of its own: an ordinary Extrude cut does it."

#### Sheet metal with a screwed pivot: the steps

Three samples teach this, each with every step explained in its comments: `samples/swing_arm.apxs` (an arm on one
screw), `samples/tilt_stand.apxs` (a cradle on two screws, with a row of holes that sets its angle) and
`samples/hinged_box.apxs` (a tray and a lid, a slot across a bend, an exploded view). The steps below follow
`swing_arm.apxs`; the names in brackets are its feature names, which you can search for in the file.

1. **The rule** (`ops.sheet.rule`). Thickness, inside bend radius and K-factor, once for the design. Ask the shop
   that bends your parts for their radius and K-factor. A bend of radius R in sheet T takes R + T of the plate and
   of the wall, and lies flat as angle × (R + K × T).
2. **The fixed part** (*Bracket Base*, *Ears*). Sketch the outline of the first plate and make it a Flange; then
   Edge Flange the edges where the walls stand, picking each edge on the face the wall is to turn toward. With
   Position "Material Inside" the walls' outside faces stay on the plate's old edges, so the plate is drawn to the
   OUTSIDE size of the part. Give the body a name (`ops.body.rename`): later steps refer to it. A feature and a body
   must not share a name.
3. **The holes for the screw, in one cut** (*Pivot Holes*). One cylinder cut that runs through both walls: the two
   holes are then on one line by construction, and that line is the pivot's axis. A clearance hole is a little
   wider than the screw (5.5 for M5, 4.5 for M4, 3.4 for M3).
4. **The moving part** (*Arm Web*, *Arm Walls*, *Arm Pivot Holes*, *Arm Into Place*). Make it where it is easy to
   make, flat at the origin; cut its pivot hole the same way; then Move it so that its hole sits on the fixed part's
   hole. Leave play between the two parts (half a millimetre a side here).
5. **Holes that hold an angle** (*Lock Holes Down*, *Lock Holes Out*, *Arm Lock Holes*). One hole in the moving
   part at a radius r from the pivot, and one in the fixed part for each angle, at pivot + r × (cos angle,
   sin angle). A pin or a clamp screw through both holds the angle.
6. **The flat patterns** (*Bracket Flat Pattern*, *Arm Flat Pattern*). Select a body, Sheet Metal → Flat Pattern.
   Do it while the parts are still plain bodies. `ops.sheet.flat_report()` gives the blank's size and a line for
   each bend; `ops.export.flat_pattern()` writes the DXF for the cutter. In the window the export is in three places: File ▸ Export Flat Pattern (DXF)…,
   SHEET METAL ▸ Export Flat Pattern (DXF)…, and the right-click of the Flat Pattern feature or of its flat body.
7. **The screw, washer and nut** (*Pivot Screw*, *Washer*, *Nut*). Select the WALL of the hole (click inside the
   hole; in a script `ops.select.faces(body=, normal="cylinder", near="x, y, z")` picks the hole nearest a point)
   and Insert → Hardware. The part seats itself on the hole's axis. A hole through a sheet has two ends: if the
   head lands on the wrong one, turn on Flip. `elevation` lifts a part along the axis (the nut here stands on the
   1 mm washer).
8. **Components** (`ops.component.from_bodies`, `ops.component.ground`). A joint is between two components, so each
   part becomes one. Ground the one that does not move.
9. **The joint** (*Pivot*). Assemble → Joint, type Revolute, the moving component first. Take the axis from the
   pivot hole (click it; in a script `origin2="body Bracket cylinder near 30 1 30"`), and choose As Built so both
   parts stay where they are. Two screws on one line are still ONE joint. Set the limits; if plus turns the wrong
   way, add `flip` to the origin.
10. **Try it and measure.** Drag the part, or `ops.assembly.drive_joint(joint="Pivot", value="90 deg")`, to each
    end of the travel and run Inspect → Interference. It lists every pair of bodies that share volume. A nut on its
    screw always shows a few cubic millimetres (the thread, as the library draws it); anything else is a collision
    to design out before metal is cut. Think about what is behind the pivot: it swings the other way.

The samples are also in the app: **File → Open Sample** builds any of them in a new design (files they export land next
to the sample).

### Headless / batch

```bash
TarazedCad --script samples/rocket.apxs --save rocket.apx --export rocket.step
TarazedCad rocket.apx --render shot.png --width 1600 --height 1000 --samples 256 --env "Photo Booth"
TarazedCad --script samples/satellite.apxs --exec "ops.assembly.explode(amount='100%')" --render satellite.png --env "Graphite Studio" --tone agx-contrast --view left-iso
TarazedCad model.glb --exec 'ops.render.setup(floor_gap="10 mm")' --render model.png --env "Soft Box Studio"
TarazedCad --script samples/airplane.apxs --render toon.png --style cartoon   # also clay, technical, blueprint, sketch
TarazedCad rocket.apx --render shot.png --device gpu   # cpu, gpu or auto (default); prints the device it used
TarazedCad --script samples/rocket.apxs --headless --exec 'ops.render.benchmark(samples=16)'   # CPU vs GPU here
TarazedCad --script samples/boat.apxs --render-animation explode+turntable --frames 120 --fps 30 --render spin.avi --env "Graphite Studio"
TarazedCad --script samples/house.apxs                    # writes the drawings as PDF and DXF (so does pillow_block.apxs)
TarazedCad part.step --headless --export part.stl
TarazedCad rocket.apx --exec 'ops.sketch.edit(sketch="Sketch1")' --screenshot sketch.png
TarazedCad --kernel mesh --script samples/fillets.apxs --strict   # exit code 3 if any feature fails
TarazedCad --features-off all --script samples/sheet_tray.apxs --strict   # every feature set put away for this run: the design builds the same
```


`python3 tools/check_shaders.py` checks every shader the browser version compiles against the OpenGL ES 3.00
rules as a phone's compiler reads them (it needs `glslangValidator`: `apt install glslang-tools`), looks for
constructs that are legal but that phones are known to refuse or get wrong, and checks that the page's GL module
asks only for what WebGL2 promises on every device. Run it after any change to a shader or to `web/TarazedCad.Web/gpu.js`.

### Tests

Every subsystem has a console test project (`dotnet run --project tests/<name>`). The GPU render tests skip, with the
reason, where no OpenGL 4.3 compute context exists; `TARAZEDCAD_TEST_DEVICE=gpu` runs the rest of the render suite on the
GPU tracer too, and `dotnet run --project tests/TarazedCad.Render.Tests -c Release -- --gpu-bench [w h spp] [--gpu-only]`
times both devices and Auto's first render. Auto's tests inject device speeds instead of timing this machine.


| Suite | What it covers |
|---|---|
| Foundation | math, curves, profiles, image codecs, compression, DXF, drafting |
| Sketch | the constraint solver, regions, editing tools, text, snapping |
| Step | the STEP reader and writer |
| Render | the path tracer |
| Kernel.Mesh | the faceted kernel |
| Kernel.Brep | the Tarazed kernel |
| Core | operators, the timeline, parameters, undo, files, every feature |
| Platform | image decoders, icons |
| UI | the logic of the interface that needs no window |
| FlowLab | the flow solver and the Flow workspace |

## What's in it

| Area | Highlights |
|---|---|
| Sketching | lines, rectangles (2-point/center/3-point), circles, arcs, ellipses, polygons, slots, splines, points; coincident/point-on-curve/horizontal/vertical/parallel/perpendicular/tangent/equal/concentric/midpoint/collinear/symmetric/fix constraints shown with Fusion-style symbols (Show Constraints in the Sketch Palette hides them except on the selected geometry); constraint commands greyed out unless the selection can take them (the tooltip says what to select); distance/horizontal/vertical/radius/diameter/angle dimensions with expressions, drawn like Fusion's (radius leader to the arc with an arc extension past its ends, diameter through the centre, angle arc through the label) with movable value labels saved in the design; snapping to points, line and arc midpoints, curves, the sketch origin and origin axes, and model edge ends, midpoints and circle centres (projecting the edge), attached with constraints; driven dimensions (automatic when a dimension would over-constrain); DOF analysis (black = fully constrained); conflicting constraints isolated instead of failing the sketch; drag with live solve; Fusion-style value boxes while drawing (type a line's length/angle, a rectangle's width/height, a circle's or polygon's diameter: Tab switches box, Enter locks a value, typed sizes become dimensions, a click places the shape with what is typed); trim, extend, break, fillet, offset, mirror, patterns, project body edges (linked); automatic profile detection with islands |
| Features | Extrude (distance, symmetric, two sides, through all, taper, start offset), Revolve, Sweep (twist, scale), Loft, Pipe, Route Pipe (made as one sweep along its lines and arcs by the Tarazed kernel where it is one size, untwisted and smooth from end to end, and otherwise piece by piece, the pieces joined end to end by the Tarazed kernel; round or many-sided, through a list of points in space: straight, tangent arc or arc by height and angle between them, a twist at a point, every corner rounded with a bend when the girth is kept; add or cut; bodies hidden at OK left alone; its points are rows in the dialog and dots in the view, the picked one with X/Y/Z handles to drag (the lines follow the drag; the pipe is worked out on letting go, and the same for a value dragged or typed in a point's boxes; the dialog says how long the last update took), a ring to turn its arc or twist, Ctrl+click to put it on a body (exactly on a corner, the middle of an edge, the middle of a flat face or an edge when the mouse is within a few pixels of one, with a ring showing where), and arrows to move it earlier or later in the route, the middle line and the section outlines drawn while the dialog is open), Coil, Hole (simple/counterbore/countersink, sketch points), Box/Cylinder/Sphere/Torus/Cone, Dome and Oval Dome (solid, or hollow with a constant wall and an open base), Mirror, Rectangular/Circular Pattern, Press Pull, Offset Face, Fillet & Chamfer, Shell, Draft, Combine, Split Body (sketch line or plane), Move/Copy (one free movement with an on-screen triad — arrows, plane squares, rotation rings that follow the body with a dial while turning, and the centre; the numbers behind a Values button; a movable origin; Align rows: face to face, hole to hole, point to point, taken in order and kept when the model changes), Scale (one factor, or one for each axis), Remove, Construction planes/axes/points, Insert STEP/glTF/STL/OBJ/DXF, Decals, Thread (cosmetic/modeled), tapped and clearance holes, Panel Cutout (SMA/N/TNC/D-sub/38999), Emboss/Deboss/Engrave text (planar and cylindrical), hardware library, assembly joints (rigid/revolute/slider/cylindrical/planar) with drive and limits, exploded views |
| Parameters | user parameters + every feature/sketch value as a named model parameter (`d1`, `d2`, …); unit-aware expressions (`width / 2 + 3 mm`, `sin(30 deg)`, `if(a > b, a, b)`); cycle detection |
| Timeline | roll-back marker, step/play controls, edit any feature (rolls back to it while editing), suppress, reorder (dependency checked), rename, delete; failing features turn red and the rest still computes |
| History | undo/redo + undo history; **persistent history of every state** (including undone branches) inside the `.apx` file, restorable any time; saves create named versions; operator journal in script syntax |
| Data exchange | STEP AP203/AP214/AP242 import (assembly tree, placements, names, per-solid and per-face colours, units); STEP export (the Tarazed kernel: the component tree with placements and names, repeated parts instanced, exact bodies, body and face colours; mesh kernel: faceted bodies with colours); glTF 2.0 / GLB import (hierarchy, two UV sets, PBR materials and textures, Draco/meshopt/KTX2/WebP, morphs, skins, animation player, lights, cameras); STL (binary/ASCII), OBJ+MTL; 3MF export (closed meshes, names, colours) and 3D Print to an installed slicer; DXF R12–R2018 import into sketches and R2000/R12 export of sketches and faces |
| Render | path tracer on the CPU, or on the GPU through an OpenGL 4.3 compute-shader port that matches it (SAH BVH, GGX metal/roughness, glass, clear coat, emission, NEE + MIS, edge-aware denoiser); styles Realistic, Clay, Cartoon, Technical, Blueprint and Sketch (ray-traced outlines and creases, toon bands, Gooch shading, hatching); photo-box studio environments (seamless cyclorama, soft boxes), 57-material library, image textures (base colour, metal/roughness, normal, emission, ambient occlusion), point/spot/directional lamps (hard or soft shadows), projected text/image decals, AgX/Filmic tone mapping, progressive in-canvas render, PNG export |
| Scripting & extension | every action is an operator callable from the console (`ops.feature.extrude(distance="20 mm")`) and `.apxs` scripts; add-on DLLs register new features/operators/menus/shortcuts (see `addons/GearAddon`) |
| Flow simulation (add-on) | a **Flow** workspace: a Wind Tunnel (the design in moving air or water: drag, lift, Cd, Cl) and Pipe Flow (fluid through a passage: pressure drop, flow rate), run in the background with progress, kept in the design with an out-of-date mark when it changes; a section plane, streamlines and surface pressure coloured by speed or pressure. Lattice Boltzmann, checked against known answers. See [addons/FlowLab/README.md](../addons/FlowLab/README.md) |

## Status and known limitations

* **Platforms verified** (CI on every push): Linux (X11/Xvfb, Mesa llvmpipe) and Windows
  (Win32/WGL window on Mesa llvmpipe GL 4.6, all test suites, CLI, UI screenshots). Used hands-on on a Windows 10 PC (Intel UHD 630, OpenGL 3.3 driver,
  1920×1080 at 100 %): sketching, extrude, fillet, timeline edit, undo, ViewCube and navigation tools, native
  save dialog, clipboard, console. Not yet exercised: display scaling above 100 % and pen/touch input on
  Windows; macOS is untested.
* **Mesh kernel** (fallback): curved surfaces are faceted when created (≤ 5° per facet) — inherent to a
  mesh kernel. Fillets and chamfers work on any edge and on tangent chains; they are exact (up to faceting)
  between planes and faces straight across the edge (extrusion walls, holes, bosses, pockets) and approximate
  between two faces curved across it; where separately rounded edges meet, the corner is their intersection,
  not a spherical blend. Booleans intersect the meshes exactly triangle by triangle (floating point with a
  1e-8 relative snap) and fall back to a BSP algorithm for configurations they reject, e.g. two equal
  fillets touching tangentially at a corner. Use the Tarazed kernel for production geometry.
* **STEP export**: with the Tarazed kernel, the Browser's component tree (a product per component, the root named after the
  design, occurrence placements and names; components with the same content, such as the instances of an imported
  assembly, are written once and instanced), exact bodies named on their solids, body colours and face colours. A
  component with both bodies and sub-components becomes an assembly whose bodies sit in a part of the same name, so a
  re-import has that extra level; scaled or mirrored component placements are baked into the bodies. The face
  colours are those of painted faces (Appearance on faces: a plain colour as it is, a material as its base colour)
  and those imported from a STEP file, the paint over the imported colour; a face that a later feature
  changes loses its imported colour, and a painted face keeps its paint by the rule given there. With the mesh kernel, faceted B-rep, one product per body under one assembly
  (no component tree), with colours. The pure C# reader does not support tessellated-geometry
  entities or `.stpz`.
* **Rendering**: Realistic and Clay run on the GPU when the driver offers an OpenGL 4.3 core context with compute
  shaders (Windows: a hidden WGL window; Linux: EGL without a window); everything they draw is ported — textures,
  decals, alpha, vertex colours, lamps, emitters, glass, depth of field, transparent background and shadow catcher —
  while the denoiser, tone mapping and image output stay on the CPU after each pass. The illustrated styles, a scene
  needing a GPU buffer over 2 GB, or a driver that cannot address a buffer beyond the size it reports render on the
  CPU, and the status line says why; a GPU failure or reset mid-render continues on the CPU. Both devices trace the
  same sample sequence; the tests allow 1 % on image means and 2–4 % on region means, and measure at most 0.3 % (most
  regions equal to four digits); single pixels can differ where floating-point rounding sends a path another way.
  On a Windows 11 PC with an AMD Ryzen APU (integrated "AMD Radeon(TM) Graphics", GL 4.6) the first GPU kernel
  rendered the enclosure (1280×800, 128 spp) correctly but in 79.5 s at 8.4–8.8 Mrays/s against the CPU's 38.1 s at
  18.2–18.7 Mrays/s — and Auto then picked the GPU. Auto now times both and keeps the faster. The current kernel
  (vec4 scene data, register-only child ordering, persistent threads with path regeneration) is 1.66× the first on
  Mesa llvmpipe (2 cores: enclosure at 640×400, 2.77 against 1.67 Mrays/s; the CPU tracer does 3.4–3.6 there); it is
  not yet timed on a hardware GPU (`ops.render.benchmark` measures it). On the CPU a 1200×750 photo-box frame takes
  1–5 minutes on two cores. Decals are placed on a side
  of the body's bounding box and projected straight along that side's normal (raise Depth for curved or stepped
  surfaces). Imported lamps light surfaces and cast shadows but are not seen in mirrors or through clear glass (no caustics).
  The viewport sorts partly transparent surfaces back to front per triangle; triangles that cut through each other can
  still blend in the wrong order.
* **glTF**: animation playback is a viewport preview; the document keeps one pose (Set Pose), which renders and exports
  use. Textures on a third or later UV set use the second; material variants are ignored. AVIF/HEIC textures need
  Windows with the AV1 Video Extension (or HEIF + HEVC extensions) from the Microsoft Store; elsewhere the file's
  PNG/JPEG fallback is used when it has one. Textures on solids that later features cut are extended from the nearest
  original surface onto the new faces.
* **Threads, hardware and cutouts**: Dimensions come from the cited standards and vendor drawings,
  except a few marked as estimates in the source tables — notably the N jam-nut D-hole, the MIL-38999 jam-nut flat and
  connector bodies beyond the mounting interface; check those against the vendor drawing before machining.
* **Text**: TrueType outlines only (CFF/OpenType-CFF families are substituted); Emboss works on planar faces and the
  outside of cylinders.
* **Assemblies**: Auto Explode moves along X, Y or Z and checks overlaps with bounding boxes; viewport trail lines draw
  on top of the parts.
* **DXF import** skips text, dimensions and hatches (reported with counts).
* **Sheet metal**: the rule, Flange, Contour Flange, Edge Flange, Bend, Hem, Unfold, Refold and Flat Pattern with
  DXF are built; designs saved with these ids before November 2026 open into them (an input the tool no longer has
  is kept and written back). Sheet Cut stays a placeholder (an ordinary cut does its work): the feature keeps its
  place in the timeline, makes nothing, says why, and its saved inputs are written back on save. Not done: arcs in
  a contour flange's side view, lofted and swept flanges, flanges and hems on curved edges, closed, overlapped or
  welded corners and corner reliefs other than the open corner, mitred flanges, teardrop and rolled hems, jogs,
  unfolding only some bends, a round hole or a slanted cut on a bend (refused by name), formed features (louvres,
  dimples, ribs, punches), converting a solid or an imported part to sheet metal, rips, bend and gauge tables in
  place of a K-factor, a bend table or bend notes on the drawing, and bend lines in drawing views that do not look
  square onto the blank.
* **Drawings**: offset sections step between cutting planes parallel to one direction (horizontal or vertical on the
  parent) with jogs at right angles, half way between the picked points; there are no aligned (revolved) sections.
  Broken-out boundaries must not cross themselves, and several broken-out sections on one view should not overlap.
  Cut-face outlines are not snap targets, so dimensions and GD&T in a section attach to model edges. GD&T is drawn and
  attached, not analysed: frames are not checked against the geometry or each other (only that every datum they
  reference has a datum feature symbol — a warning otherwise), and all-around/between, statistical and
  continuous-feature symbols are not offered. Dimension references are found again by edge index (checked against the
  edge's direction), else near where they were made (absolute, or relative to the part's size); when a feature change
  leaves that ambiguous the dimension is marked LOST REF rather than re-attached by guess. Automatic GD&T placement
  avoids what is on the sheet when it is placed, not items added later. Outlines of cones, tori and B-spline faces are
  fine polylines rather than exact curves; PDF text uses the viewer's Helvetica.
* **KiCad**: silkscreen, tracks and zones are not imported; VRML models are plain geometry (no textures); a footprint
  moved by hand goes back to the board file's position on Update; renaming a connector in KiCad breaks features built on
  the old reference (reported clearly).
* **Animation export**: AVI and GIF have no alpha; glTF animation re-poses only imports kept as meshes; MP4 needs
  re-encoding outside TarazedCad (no H.264 encoder is shipped).
* **Configurations**: PNG batch export renders on the UI thread.
* **Sketch solver**: splines support coincidence, point-on-curve and tangency at shared end points;
  equal/symmetric/midpoint do not apply to splines.
* **Picked faces, edges and profiles** keep to what was picked after a change further back (v194). A profile notes
  the sketch curves around it and is found by them first: something drawn inside it later (a circle in its middle)
  makes a hole in it rather than taking its place, as it did before (the extrude took the new circle and the part
  became that circle). Every face and edge of a body has a name made from how the body came to be: an extrude's
  side after the sketch curve it was swept from, its ends "start" and "end"; a round's or chamfer's faces after the
  edges they replaced; a face carried through a later feature on the same surface keeps its name; several of one
  name are told apart by their order, and among those the one still where the pick was is taken first; an edge is
  named after the two faces it lies between. A pick keeps the name of what was picked, saved with the design, and is
  found by it first, however far the part moved or grew and whatever the faces' and edges' numbers became (a box
  made bigger keeps its corner's bevel; before, a move of more than about a quarter of the part's size lost it).
  Where the name is gone, the pick is found by where it was, as before, and where the one found there is not of the
  same faces the feature says so ("A selected edge of Body1 is not there any more; the edge now where it was is
  used."), so another edge is never taken without a word. Every feature that makes a body
  names its faces (v196; before, only extrudes, rounds and chamfers did, and the faces of the others were told apart
  by their order alone, so hollowing a bevelled box or drilling one more hole moved the bevel to another edge, mostly
  without a word): Box, Cylinder, Cone and Dome by what they are ("base", "far", "side", "x+", and "in:..." for the
  hollow's, "w1:..." for an inner wall's; the outside's are the same solid or hollow); Revolve, Sweep and Loft after the
  profile's curve (a sweep's after the path's curve too), with "start" and "end"; Hole after its sketch point ("bore",
  "head", "step", "bottom"); Shell's new skin after the face it lies under ("in:(<face>)"); a body joined to another or
  combined with it keeps its faces' names, its key in front. (src/TarazedCad.Core/Eval/ToolNames.cs: worked out from
  the feature's tool only when a name is asked for.) A design saved by v194 or v195 is found by the names those gave
  and its picks take today's names when it opens. Still found only by where they were: a thread's cylinder and faces
  as configurations list them; still told apart by order: the faces a Polyhedron, Coil, Pipe, Route Pipe, Offset Face,
  Press Pull or Draft makes. Edge Flange and Hem find their edges on their plate's side
  (v193, see Edge Flange). A sheet metal wall's projected outline was lost after a move of only (8, 4) mm, so holes
  drawn on it lost their profiles (the edges of the wall's other face lie the thickness away; not yet looked into).

## Repository layout

```
src/TarazedCad.Foundation   math (double precision), curves, profiles, tessellated shapes, images/PNG, materials
src/TarazedCad.Kernel       IGeometryKernel contract
src/TarazedCad.Kernel.Mesh  pure C# kernel (CSG booleans, sweeps, fillets on straight edges, shells)
src/TarazedCad.Sketch       sketch model, Levenberg–Marquardt constraint solver, profile finder, sketch tools
src/TarazedCad.Step         pure C# STEP reader/writer
src/TarazedCad.Render       path tracer (CPU, and GPU compute shader port), photo box, material library, denoiser
src/TarazedCad.Core         design data, property system, features, evaluator, operators, sessions, history, file format
src/TarazedCad.Platform     windowing (Win32/GLFW), OpenGL loader, fonts, native dialogs
src/TarazedCad.UI           UI toolkit, GL painter, editors (viewport, browser, timeline, properties, history, console, ...)
src/TarazedCad.App          executable
addons/GearAddon         example add-on (involute spur gear feature)
addons/FlowLab           Flow simulation add-on: FlowLab.Core (the lattice Boltzmann solver, no references) and FlowLab
                         (the Flow workspace: studies, background runs, pictures)
samples/                 console scripts
testdata/step            STEP test files (with expected volumes/topology)
tools/                   small scripts: the shader checker for the browser version, icon and picture makers
docs/ARCHITECTURE.md     design notes (Blender ↔ Fusion ↔ TarazedCad mapping, solver, kernels)
```

See [docs/ARCHITECTURE.md](ARCHITECTURE.md) for the architecture and how to add tools.

### Terms used in the code

TarazedCad borrows its structure from Blender (the open-source 3D program) and its workflow from Fusion 360, and the code
uses some of their vocabulary:

| Term | Meaning in TarazedCad |
|---|---|
| DNA | Blender's name for the plain data that is saved: here the `Document` (features, sketches, components, appearances, settings) written to the `.apx` file. It holds no geometry; geometry is recomputed from it. |
| RNA | Blender's name for its property system: here the `[Prop]` attributes in `src/TarazedCad.Core/Rna`. A property declared once on a feature or operator automatically gets a field in its dialog, an argument in scripts (`ops.feature.box(length="40 mm")`), undo and a place in the saved file. |
| Operator | A named command such as `feature.box` or `export.3d_print`: menus, toolbar buttons, keyboard shortcuts and script lines all run commands through the same operator, which can be undone. |
| Poll / Invoke / Execute | An operator's three steps: may it run now; open its dialog or tool; do the work. |
| Timeline / feature | The ordered list of modelling steps (Fusion's timeline). Each feature is one step; editing one recomputes it and everything after it. |
| Evaluator / depsgraph | The part that replays the timeline into geometry and works out what has to be recomputed after a change (Blender's "dependency graph"). |
| Kernel | The geometry engine behind the features: TarazedCad's own mesh kernel (flat triangles), or TarazedCad's own exact kernel, the Tarazed kernel (the default). |
| B-rep | Boundary representation: a solid described by its faces, edges and vertices with exact surfaces, as in STEP files. |
| Tessellation | Turning exact surfaces into triangles for display, STL/3MF export or the mesh kernel. |
| TopoRef | A saved reference to a face, edge or vertex that still finds the same one after the model is recomputed. |
| Memfile undo | Undo by keeping a compact snapshot of the document after each step (Blender's method). |

## Third-party code

TarazedCad has no package dependencies. Some decoders are ports of open-source reference implementations, kept under their
original licences; the notices are in `docs/notices/`: Draco (Apache-2.0), meshoptimizer (MIT), libwebp (BSD-3-Clause),
Basis Universal (Apache-2.0) and Zstandard (BSD-3-Clause). The single-line engraving font is Hershey Roman Simplex
(public domain; A. V. Hershey, U.S. National Bureau of Standards).
