# TarazedCad

*CAD should be as easy to reach as finding a star without a telescope in the night sky.*

**Free and easy 3D CAD, in your browser. By Kyle Tucker.**

Tarazed is a star in the Eagle, beside Altair, bright enough to see with the naked eye.

## [Open TarazedCad: tarazedcad.com](https://tarazedcad.com/)

Nothing to install and no account: the whole program runs in the page, and your designs stay on your computer.

**Free for any use, commercial too.** What you design is yours: sell it, make it, share it.

This repository is the compiled site. The source code is at
[github.com/KyBamboo/TarazedCad](https://github.com/KyBamboo/TarazedCad).

![TarazedCad in a browser, with the sample rocket](pictures/page.png)

## What you can do

- **Sketch and pull.** Draw a flat shape, pull it into a solid, then cut, round, pattern and mirror it.
- **Change your mind.** Every step stays in a timeline; change a size or an earlier step and the rest follows.
- **Put parts together.** Components, joints that turn and slide, and exploded views.
- **Make drawings.** Views, sections and dimensions on a sheet, saved as PDF or DXF.
- **Make a picture.** A photo-like render of your design, made in the page and saved as a PNG.
- **Bring files in and out.** Bring in STEP, STL, OBJ, glTF and DXF; save STEP, STL, OBJ and 3MF, and TarazedCad's own .apx designs.
- **Keep your work yours.** Files are read and written on your own computer; nothing is uploaded.

## Samples

They are all under **File > Open Sample**, and on the Welcome dialog.

| | | |
|---|---|---|
| ![Rocket](pictures/rocket.png)<br>**Rocket** | ![Chair](pictures/chair.png)<br>**Chair** | ![Desk](pictures/desk.png)<br>**Desk**, in three sizes |
| ![House](pictures/house.png)<br>**House** | ![Airplane](pictures/airplane.png)<br>**Airplane**, taken apart | ![Satellite](pictures/satellite.png)<br>**Satellite** |
| ![Boat](pictures/boat.png)<br>**Boat** | ![Flashlight](pictures/flashlight.png)<br>**Flashlight**, taken apart | ![Vise](pictures/vise.png)<br>**Vise**, with a jaw that slides |
| ![Pillow block](pictures/pillow_block.png)<br>**Pillow block**, a bearing housing | ![Flange](pictures/flange.png)<br>**Flange**, in three sizes | ![Board case](pictures/board_case.png)<br>**Board case**, built round a circuit board |

Sheet metal: parts folded from one sheet, each with the flat blank to cut it from and its bend lines. Three of the
samples are lessons in one thing, two folded parts that turn on screws; the tool tray shows the other tools (a sheet
from its side view, a bend along a line, hems, and cuts made while the part lies unfolded). Every step is explained
in the sample's script.

| | | |
|---|---|---|
| ![Bracket](pictures/bracket.png)<br>**Bracket**, and its flat pattern | ![Swing arm](pictures/swing_arm.png)<br>**Swing arm**, on one screw | ![Tilting stand](pictures/tilt_stand.png)<br>**Tilting stand**, on two screws |
| ![The stand leaned back](pictures/tilt_stand_back.png)<br>The stand, leaned back to its limit | ![Hinged box](pictures/hinged_box.png)<br>**Hinged box**, a tray and a lid | ![The box taken apart](pictures/hinged_box_apart.png)<br>The box, taken apart |
| ![Tool tray](pictures/sheet_tray.png)<br>**Tool tray**, drawn from its side view, hemmed, its slots cut flat | | |

The Welcome dialog starts you from one: the rocket and the airplane on its front, all of them behind **More examples**:

![The Welcome dialog](pictures/welcome.png)

The house and the pillow block come with their drawings. The house's: a plan, the elevations and a section.

![A drawing sheet of the sample house](pictures/house_drawing.png)

## A rendered picture

Open the Render workspace and press Render. A page has one processor thread to work with, so a picture takes a
while (this one about a minute; a large, fine one several minutes, and the page asks before it starts one of
those). You can carry on working while it renders, and stop it at any time.

![The sample rocket, rendered in the page](pictures/render.png)

## Install it as an app

In Chrome or Edge, TarazedCad can be installed as an app of its own: **Help > Install TarazedCad...**, or the
**Install as an app** button on the Welcome dialog. It then has its own window and icon, and a double click on a
design file (.apx) opens it. On an iPhone or iPad: Share, then Add to Home Screen. It is still the same page: it
needs the internet to start.

## Not in the browser yet

- **Rendered animations** (turntables and the like): the desktop version makes them; in a page one picture already takes minutes.
- **Add-ons.**

## Desktop version and source code

TarazedCad also runs as a desktop program on Windows and Linux, built from its source code. The Windows program is
on the [Releases page](https://github.com/KyBamboo/TarazedCad/releases) ([Code signing policy](https://github.com/KyBamboo/TarazedCad/blob/main/CODE_SIGNING.md)).

**This repository is the compiled site**: the files a browser loads from tarazedcad.com, with nothing in it to
build. **The source code is at [github.com/KyBamboo/TarazedCad](https://github.com/KyBamboo/TarazedCad).**

## Licence

MIT. Copyright (c) 2026 Kyle Tucker. Contact: Tucker.Kyle@Live.com

**Your designs are yours.** Everything you design with TarazedCad (parts, assemblies, drawings, renders, exported
files) belongs to you, to use for anything, commercial work included: no licence, fee or credit is needed. The
MIT licence of the program also allows commercial use. Files you bring in from others (a maker's STEP model, say)
keep their own terms.
