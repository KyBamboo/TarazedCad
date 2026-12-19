"""Writes the DXF reader test files and ezdxf's own interpretation of them (reference JSON).

Needs ezdxf (pip install ezdxf); only used to make the test data, nothing ships with it. Run from this folder:
    python3 make_dxf_tests.py

For every <name>.dxf, <name>.ref.json holds the model-space geometry as ezdxf sees it: block references decomposed
recursively, entity coordinate systems applied, polylines exploded into lines and arcs, and every curve flattened to WCS
vertices that lie exactly on it (chords within 0.0005 drawing units), with the source entity type and layer. nurbs.ref.json also holds exact B-spline evaluations at uniform parameters
of each SPLINE's domain (nurbs.eval.json).
"""
import json
import math

import ezdxf
from ezdxf import disassemble
from ezdxf.math import Vec3

SUPPORTED = {"LINE", "ARC", "CIRCLE", "ELLIPSE", "LWPOLYLINE", "POLYLINE", "SPLINE", "POINT"}
FLATTEN = 0.0005


def exact_vertices(e):
    """Vertices exactly on the entity (WCS): polylines are exploded into LINE/ARC first."""
    t = e.dxftype()
    if t == "LINE":
        return [[e.dxf.start, e.dxf.end]]
    if t == "POINT":
        return [[e.dxf.location]]
    if t == "SPLINE":
        # BSpline.flattening() walks the whole knot range, which is wrong for unclamped (periodic) splines;
        # params() covers the valid domain [U[p], U[n]].
        bs = e.construction_tool()
        return [list(bs.points(bs.params(400)))]
    if t in ("ARC", "CIRCLE", "ELLIPSE"):
        return [list(e.flattening(FLATTEN))]
    if t == "POLYLINE" and e.dxf.flags & 4:
        # Spline-fit polyline: AutoCAD shows only the fitted vertices (flag 8), not the frame (flag 16), but ezdxf's
        # virtual_entities() would include the frame, so take the fitted vertices directly.
        fitted = [v.dxf.location for v in e.vertices if v.dxf.flags & 8]
        return [[fitted[i], fitted[i + 1]] for i in range(len(fitted) - 1)]
    if t in ("LWPOLYLINE", "POLYLINE"):
        out = []
        for v in e.virtual_entities():
            out.extend(exact_vertices(v))
        return out
    return []


def reference(doc, name, skip_layers=()):
    msp = doc.modelspace()
    items = []
    top = [e for e in msp if e.dxftype() in SUPPORTED | {"INSERT"} and e.dxf.layer not in skip_layers]
    for e in disassemble.recursive_decompose(top):
        if e.dxftype() not in SUPPORTED:
            continue
        for part in exact_vertices(e):
            pts = [(v.x, v.y) for v in part]
            if pts:
                items.append({"type": e.dxftype(), "layer": e.dxf.layer, "points": pts})
    with open(name + ".ref.json", "w") as f:
        json.dump({"items": items}, f)


def entities():
    doc = ezdxf.new("R2000")
    doc.units = ezdxf.units.MM
    doc.layers.add("OUTLINE", color=1)
    doc.layers.add("HOLES", color=3, linetype="DASHED")
    doc.layers.add("FROZEN").freeze()
    doc.layers.add("OFF").off()
    msp = doc.modelspace()
    msp.add_line((0, 0), (100, 0), dxfattribs={"layer": "OUTLINE"})
    msp.add_arc((50, 50), 10, 0, 90, dxfattribs={"layer": "OUTLINE"})
    msp.add_circle((20, 20), 5, dxfattribs={"layer": "HOLES"})
    msp.add_ellipse((70, 20), major_axis=(10, 5), ratio=0.4)
    msp.add_ellipse((70, 50), major_axis=(0, 8), ratio=0.5, start_param=0.5, end_param=4.0)
    msp.add_lwpolyline([(0, 60, 0), (20, 60, 1), (20, 70, 0), (0, 70, 1)], format="xyb", close=True, dxfattribs={"layer": "OUTLINE"})
    msp.add_polyline2d([(30, 60, 0, 0, -0.5), (40, 60, 0, 0, 0), (45, 70, 0, 0, 0)], format="xyseb")
    msp.add_open_spline([(0, 80), (10, 90), (20, 80), (30, 90), (40, 80)], degree=3)
    msp.add_spline(fit_points=[(50, 80), (60, 85), (70, 80), (80, 88)])
    tangent = msp.add_spline(fit_points=[(85, 80), (90, 86), (98, 82)])
    tangent.dxf.start_tangent = (0, 1, 0)
    tangent.dxf.end_tangent = (1, -1, 0)
    msp.add_point((5, 5))
    msp.add_point((95, 5), dxfattribs={"layer": "HOLES"})
    msp.add_text("Hello", height=2.5).set_placement((10, -10))
    msp.add_mtext("Line one\\PLine two", dxfattribs={"insert": (10, -20), "char_height": 2})
    msp.add_line((0, 0), (0, 50), dxfattribs={"layer": "FROZEN"})
    msp.add_line((0, 0), (50, 50), dxfattribs={"layer": "OFF"})
    h = msp.add_hatch()
    h.paths.add_polyline_path([(0, 0), (1, 0), (1, 1)], is_closed=True)
    msp.add_linear_dim(base=(50, -5), p1=(0, 0), p2=(100, 0)).render()
    doc.layouts.get("Layout1").add_line((0, 0), (10, 10))
    doc.saveas("entities.dxf")
    reference(doc, "entities", skip_layers=("FROZEN", "OFF"))


def ocs():
    doc = ezdxf.new("R2000")
    doc.units = ezdxf.units.MM
    msp = doc.modelspace()
    nz = {"extrusion": (0, 0, -1)}
    msp.add_arc((10, 5), 4, 30, 120, dxfattribs=nz)               # OCS centre: WCS (-10, 5)
    msp.add_circle((-20, 3), 2, dxfattribs=nz)
    msp.add_lwpolyline([(0, 0, 0.4), (10, 0, 0), (10, 10, -1)], format="xyb", close=True, dxfattribs=nz)
    msp.add_ellipse((5, -20), major_axis=(6, 2), ratio=0.5, start_param=0.3, end_param=2.5, dxfattribs=nz)
    p = msp.add_polyline2d([(0, -30, 0, 0, 0.7), (8, -30, 0, 0, 0)], format="xyseb", dxfattribs=nz)
    # A tilted arc (projected onto XY by the reader).
    msp.add_arc((0, 0), 3, 0, 180, dxfattribs={"extrusion": (0, 0.6, 0.8)})
    doc.saveas("ocs.dxf")
    reference(doc, "ocs")


def blocks():
    doc = ezdxf.new("R2000")
    doc.units = ezdxf.units.MM
    doc.layers.add("PARTS", color=5)
    a = doc.blocks.new("A", base_point=(1, 1))
    a.add_circle((3, 1), 1.5)                                     # layer 0: takes the insert's layer
    a.add_line((1, 1), (6, 2), dxfattribs={"layer": "PARTS"})
    a.add_arc((1, 4), 2, 200, 340)
    b = doc.blocks.new("B", base_point=(0, 0))
    b.add_blockref("A", (10, 0), dxfattribs={"xscale": 2, "yscale": 2, "rotation": 30})
    b.add_blockref("A", (0, 10), dxfattribs={"xscale": -1, "yscale": 1})   # mirrored
    b.add_lwpolyline([(0, 0, 0.5), (5, 0)], format="xyb")
    msp = doc.modelspace()
    msp.add_blockref("B", (100, 50), dxfattribs={"rotation": 15, "layer": "PARTS"})
    msp.add_blockref("A", (0, 0), dxfattribs={"xscale": 3, "yscale": 1.5})  # non-uniform: circle -> ellipse
    msp.add_blockref("A", (50, 0)).grid(size=(2, 3), spacing=(12, 9))       # MINSERT 2 rows x 3 columns
    msp.add_blockref("A", (0, 80), dxfattribs={"extrusion": (0, 0, -1), "rotation": 40})
    nested = doc.blocks.new("C")
    nested.add_blockref("B", (0, 0), dxfattribs={"xscale": 0.5, "yscale": -0.5})
    msp.add_blockref("C", (-60, -40), dxfattribs={"rotation": -20})
    doc.saveas("blocks.dxf")
    reference(doc, "blocks")


def nurbs():
    doc = ezdxf.new("R2000")
    doc.units = ezdxf.units.MM
    msp = doc.modelspace()
    splines = []
    splines.append(msp.add_open_spline([(0, 0), (10, 20), (30, -5), (40, 15), (55, 0), (60, 10)], degree=3))
    splines.append(msp.add_open_spline([(0, 30), (5, 40), (15, 35), (20, 45), (30, 30), (35, 42), (45, 36), (50, 30)], degree=5))
    # Quarter circle as a rational quadratic.
    w = math.sqrt(0.5)
    splines.append(msp.add_rational_spline([(80, 0), (80, 10), (70, 10)], [1, w, 1], degree=2, knots=[0, 0, 0, 1, 1, 1]))
    # Non-uniform knots, rational cubic.
    splines.append(msp.add_rational_spline([(0, 60), (10, 75), (25, 55), (35, 70), (50, 60)], [1, 2.5, 0.5, 1.5, 1], degree=3,
                                           knots=[0, 0, 0, 0, 0.3, 2.0, 2.0, 2.0, 2.0]))
    # Closed periodic (unclamped) cubic: control points wrap, uniform knots.
    s = msp.add_spline()
    s.set_closed([(100, 0, 0), (120, 10, 0), (110, 30, 0), (90, 25, 0), (85, 10, 0)], degree=3)
    splines.append(s)
    # Unclamped open spline with a shifted domain.
    s = msp.add_spline()
    s.dxf.degree = 2
    s.control_points = [(0, 100), (10, 110), (20, 100), (30, 112), (40, 100)]
    s.knots = [1, 2, 3, 4, 5, 6, 7, 8]
    splines.append(s)
    # Kinked: interior knot of full multiplicity (C0 corner).
    splines.append(msp.add_open_spline([(60, 60), (65, 75), (70, 60), (70, 60), (75, 75), (80, 60)], degree=2,
                                       knots=[0, 0, 0, 1, 2, 2, 3, 3, 3]))
    doc.saveas("nurbs.dxf")
    ref = []
    for sp in splines:
        bs = sp.construction_tool()
        knots = bs.knots()
        p = bs.degree
        n = bs.count
        a, b = knots[p], knots[n]
        pts = [tuple(bs.point(a + (b - a) * i / 50))[:2] for i in range(51)]
        ref.append({"degree": p, "points": pts})
    with open("nurbs.eval.json", "w") as f:
        json.dump({"splines": ref}, f)
    reference(doc, "nurbs")


def units():
    doc = ezdxf.new("R2000")
    doc.units = ezdxf.units.IN
    msp = doc.modelspace()
    msp.add_lwpolyline([(0, 0), (2, 0), (2, 1), (0, 1)], close=True)
    msp.add_circle((1, 0.5), 0.25)
    doc.saveas("units_inch.dxf")
    doc = ezdxf.new("R12")
    msp = doc.modelspace()
    msp.add_line((0, 0), (10, 0))
    msp.add_circle((5, 5), 2)
    doc.saveas("units_r12.dxf")
    doc = ezdxf.new("R2000")
    doc.header["$INSUNITS"] = 0
    doc.header["$MEASUREMENT"] = 0
    doc.modelspace().add_line((0, 0), (1, 0))
    doc.saveas("units_measurement.dxf")


def r12_polylines():
    doc = ezdxf.new("R12")
    msp = doc.modelspace()
    msp.add_polyline2d([(0, 0, 0, 0, 0.5), (10, 0, 0, 0, 0), (10, 10, 0, 0, -0.3), (0, 10, 0, 0, 0)], format="xyseb", close=True)
    msp.add_polyline3d([(20, 0, 1), (30, 0, 5), (30, 10, 2)])
    # Spline-fit polyline: frame control points (flag 16) and fitted vertices (flag 8).
    pl = msp.add_polyline2d([], dxfattribs={"flags": 4})
    frame = [(40, 0), (45, 10), (55, 10), (60, 0)]
    for x, y in frame:
        pl.append_vertex((x, y), dxfattribs={"flags": 16})
    fitted = ezdxf.math.BSpline([Vec3(x, y) for x, y in frame], order=4)
    for v in fitted.approximate(12):
        pl.append_vertex((v.x, v.y), dxfattribs={"flags": 8})
    doc.saveas("r12_polylines.dxf")
    reference(doc, "r12_polylines")


def binary():
    doc = ezdxf.new("R2000")
    doc.modelspace().add_line((0, 0), (1, 1))
    doc.saveas("binary.dxf", fmt="bin")


if __name__ == "__main__":
    entities()
    ocs()
    blocks()
    nurbs()
    units()
    r12_polylines()
    binary()
