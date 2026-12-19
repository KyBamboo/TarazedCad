"""Writes panel.dxf for the DXF operator tests (needs ezdxf; test data only). Run from this folder.

A 120 x 80 mm panel the way real exports often look:
- outline as separate LINE and ARC entities (corner radius 6), two joints with 0.002 mm gaps, one corner arc written
  with a -Z extrusion (mirrored OCS);
- a 30 x 10 slot as a closed LWPOLYLINE with bulges;
- four 6 mm holes from a MINSERT (2 x 2 array) of a block holding one circle;
- a closed periodic SPLINE cut-out;
- centre lines on layer CENTER (meant to be imported as construction), a TEXT and a DIMENSION (skipped);
- a line on the switched-off layer NOTES (not imported by default).
"""
import ezdxf

doc = ezdxf.new("R2000", setup=True)
doc.units = ezdxf.units.MM
doc.layers.add("OUTLINE", color=7)
doc.layers.add("HOLES", color=3)
doc.layers.add("CENTER", color=4, linetype="CENTER")
doc.layers.add("NOTES", color=2).off()
msp = doc.modelspace()
o = {"layer": "OUTLINE"}
g = 0.002
r = 6
msp.add_line((r, 0), (120 - r - g, 0), dxfattribs=o)
msp.add_arc((120 - r, r), r, 270, 360, dxfattribs=o)
msp.add_line((120, r), (120, 80 - r), dxfattribs=o)
msp.add_arc((120 - r, 80 - r), r, 0, 90, dxfattribs=o)
msp.add_line((120 - r, 80), (r + g, 80), dxfattribs=o)
# Top-left corner arc (centre (6, 74), 90..180 deg) written in a mirrored OCS: centre x and angles mirrored.
msp.add_arc((-r, 80 - r), r, 0, 90, dxfattribs={"layer": "OUTLINE", "extrusion": (0, 0, -1)})
msp.add_line((0, 80 - r), (0, r), dxfattribs=o)
msp.add_arc((r, r), r, 180, 270, dxfattribs=o)
msp.add_lwpolyline([(30, 35, 0), (60, 35, 1), (60, 45, 0), (30, 45, 1)], format="xyb", close=True, dxfattribs={"layer": "HOLES"})
hole = doc.blocks.new("HOLE")
hole.add_circle((0, 0), 3)
msp.add_blockref("HOLE", (90, 20), dxfattribs={"layer": "HOLES"}).grid(size=(2, 2), spacing=(40, 15))
s = msp.add_spline(dxfattribs={"layer": "OUTLINE"})
s.set_closed([(35, 10, 0), (45, 10, 0), (48, 17, 0), (40, 22, 0), (32, 17, 0)], degree=3)
msp.add_line((25, 40), (65, 40), dxfattribs={"layer": "CENTER"})
msp.add_line((90, 14), (90, 26), dxfattribs={"layer": "CENTER"})
msp.add_text("PANEL A", height=3).set_placement((70, 70))
msp.add_linear_dim(base=(60, -10), p1=(0, 0), p2=(120, 0)).render()
msp.add_line((0, 0), (120, 80), dxfattribs={"layer": "NOTES"})
doc.saveas("panel.dxf")
