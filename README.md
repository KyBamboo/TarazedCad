<img src="assets/icon/tarazedcad-128.png" width="96" align="right" alt="TarazedCad icon">

# TarazedCad

*CAD should be as easy to reach as finding a star without a telescope in the night sky.*

**Free and easy 3D CAD. By Kyle Tucker.**

### Try it now in your browser: **[tarazedcad.com](https://tarazedcad.com/)**

Nothing to install, no account, nothing uploaded: the whole program runs in the page. Like it? [Download it for
Windows](https://github.com/KyBamboo/TarazedCad/releases/latest).

**Free for any use, commercial too.** What you design with TarazedCad is yours: sell it, make it, share it. No
licence to buy, no subscription, no limit on commercial work.

A parametric 3D CAD program in C#, with the workflow of the mainstream mechanical CAD programs: sketches held by
constraints, a timeline of features you can roll back and edit, named parameters, assemblies, drawings, and
STEP in and out. It runs as a desktop program on Windows and Linux, and **in a web browser with nothing to
install**: the same code, compiled to WebAssembly.

It is built on its own exact geometry kernel, the **Tarazed kernel**, written from scratch in C#. No packages:
the windowing layer, the user interface, the STEP reader and writer, the renderer and the test runner are all
in this repository, and the desktop program builds offline with the .NET 8 SDK alone.

![TarazedCad, the Design workspace](docs/images/ui_design.png)

## Try it

**[tarazedcad.com](https://tarazedcad.com/)**: the whole program loads as a web page and works on files on your
own computer. Nothing is uploaded anywhere, and there is no account.

![TarazedCad in a browser](docs/images/web_browser.png)

## Download for Windows

The Windows program is on the [Releases page](https://github.com/KyBamboo/TarazedCad/releases): unzip `TarazedCad-<version>-win-x64.zip` anywhere
and run `TarazedCad.exe`. Nothing is installed, and nothing else is needed. On Linux, build it (below).

[Code signing policy](CODE_SIGNING.md): the Windows releases are to be signed through SignPath Foundation's free
open-source programme. The application is pending; until it is approved, Windows may warn before it opens the
program.

## What it does

- **Sketching** with a constraint solver: lines, arcs, circles, ellipses, slots, splines, polygons; coincident,
  tangent, parallel, perpendicular, equal, symmetric and the rest; dimensions that drive the sketch.
- **Features on a timeline:** extrude, revolve, sweep, loft, pipe, shell, draft, rounds and chamfers, holes,
  threads, patterns, mirror, combine, split. Roll back, edit any step, reorder, suppress; a step that fails
  turns red and the rest still builds.
- **Ready-made solids:** box, cylinder (solid or hollow), sphere, cone, torus, domes, and a polyhedron with any
  number of flat faces from 4 to 30, its points sharp, cut flat, rounded or going inward.
- **Sheet metal:** parts folded from one sheet, each with the flat blank to cut it from and its bend lines.
- **Parameters:** every value is a named parameter; expressions with units (`width / 2 + 3 mm`).
- **Assembly joints, drawings and configurations**, and exploded views.
- **Files:** its own design file (`.apx`, with the whole history inside) and scripts (`.apxs`); STEP AP203, AP214
  and AP242 in and out with the assembly tree, names and colours; STL, OBJ and 3MF out; STL, OBJ, glTF and DXF in; drawings as PDF and DXF.
- **Appearance:** a material or a plain colour on a whole body or on selected faces only.
- **Rendering:** a path tracer with a photo-box studio, on the processor or the graphics card.
- **Water and airflow:** the Flow workspace puts a design in a wind tunnel or pushes fluid through a passage of
  it, and shows where the fluid goes, how fast, and what it costs. Every result says how far to trust it.
- **Scripting and add-ons:** everything the interface does is an operator you can call from the console or a
  script, and add-ons register features, commands and whole workspaces of their own.

![The sample rocket, rendered](docs/images/rocket_render.png)

Water through a bent passage in a manifold block, and air round a model car at 90 km/h (two of the samples):

![Pipe flow: water through a bent passage](docs/images/flow_pipe.png)

![Wind tunnel: air round a model car](docs/images/flow_car.png)

The full account of every feature and command-line option is in [docs/REFERENCE.md](docs/REFERENCE.md).

## Where it stands

TarazedCad is young, and honest about what it cannot do yet: where the kernel cannot make a shape it says so
and why, and does not hand back something that only looks right. Every body the kernel newly learns to make
is checked against a figure worked out without the kernel before it is allowed out.

The browser version has the whole interface and opens and saves files. It has been proven in Chrome; other
browsers and touch screens are still to be tried on real devices. A still picture renders in the page; rendered
animations are desktop only.

## Build it

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download) (or newer). Nothing else.

```bash
dotnet build TarazedCad.sln -c Release
dotnet run --project src/TarazedCad.App -c Release                # the program
dotnet run --project src/TarazedCad.App -c Release -- --demo      # with the sample rocket built
```

A script builds a design without the window, and can save it or take a picture of it:

```bash
dotnet src/TarazedCad.App/bin/Release/net8.0/TarazedCad.dll --script samples/rocket.apxs --save rocket.apx --export rocket.step
```

### The browser version

It is built separately and needs the .NET `wasm-tools` workload, which is downloaded once:

```bash
dotnet workload install wasm-tools
cd web/TarazedCad.Web
dotnet publish -c Release -p:RunAOTCompilation=true
```

What to do with the result, and how to try it on your own computer: [web/README.md](web/README.md).

## Tests

The tests are plain console programs, one per project under `tests/`. Each prints what passed and what failed,
and returns 0 when all passed. Give a test's name as an argument to run just that one.

```bash
dotnet tests/TarazedCad.Core.Tests/bin/Release/net8.0/TarazedCad.Core.Tests.dll
dotnet tests/TarazedCad.Kernel.Brep.Tests/bin/Release/net8.0/TarazedCad.Kernel.Brep.Tests.dll
```

Every push is built and tested by the workflow in `.github/workflows/ci.yml`.

## What is where

```
src/TarazedCad.Kernel.Brep   the Tarazed kernel: exact solids, joins and cuts, rounds, sweeps, STEP
src/TarazedCad.Kernel.Mesh   a second, faceted kernel
src/TarazedCad.Kernel        what a kernel is asked to do
src/TarazedCad.Geometry      vectors, curves, surfaces
src/TarazedCad.Sketch        sketches and the constraint solver
src/TarazedCad.Core          designs, features, the timeline, operators, files
src/TarazedCad.Step          the STEP reader and writer
src/TarazedCad.Render        the path tracer
src/TarazedCad.Foundation    text, images, compression
src/TarazedCad.Platform      windows, input, OpenGL, fonts
src/TarazedCad.UI            the interface: toolkit, viewport, panels
src/TarazedCad.App           the desktop program
web/TarazedCad.Web           the browser version
addons/                      add-ons: the Flow workspace, and a small example
samples/                     scripts that build sample designs
tests/                       the tests, and the small test runner they use
testdata/                    STEP files the tests read
tools/                       small scripts used while building and checking
docs/                        the reference and the architecture
```

How the code is put together: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

The site at tarazedcad.com is this source compiled. Its files are kept in a repository of their own,
[KyBamboo/TarazedCad-Web](https://github.com/KyBamboo/TarazedCad-Web).

## Contributing and reporting faults

Found something wrong, or a shape the program refuses that it should make? Open an
[issue](https://github.com/KyBamboo/TarazedCad/issues). The most useful report has the design file or the
script, what you did, what you expected, and what happened instead. The words in the status bar or the red
step's message help a great deal.

Changes are welcome as pull requests. Please keep to the way the code is written: plain C# with no packages,
comments in plain English that say why, and a test with every change (the tests must still pass). For
anything large, open an issue first so the work is not wasted.

## Support

If TarazedCad is useful to you, you can [buy me a coffee](https://buymeacoffee.com/kybamboo).

## Licence

MIT. Copyright (c) 2026 Kyle Tucker, Tucker.Kyle@Live.com. See [LICENSE](LICENSE).

**Your designs are yours.** Everything you design with TarazedCad (parts, assemblies, drawings, renders, exported
files) belongs to you, to use for anything, commercial work included: no licence, fee or credit is needed. The
program itself is under the MIT licence, which also allows commercial use. The samples are part of the source,
under the same licence: start from them freely. Files you bring in from others (a maker's STEP model, say) keep
their own terms.

A few file decoders are ports of open-source reference code and keep their own licences, and the browser
version ships two DejaVu fonts under their own free licence: see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
