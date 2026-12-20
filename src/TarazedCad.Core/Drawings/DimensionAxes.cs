using TarazedCad.Drafting;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Drawings;

/// <summary>
/// What a dimension measures when its view turns on the sheet or shows another side of the part.
///
/// A horizontal or vertical dimension (and an ordinate) measures along a model direction: the one that lay across the
/// sheet when it was made. When its view turns a quarter, that direction now lies up the sheet, so the horizontal
/// dimension becomes a vertical one and measures the same thing. When the view shows another side, the direction may
/// still lie across the sheet (it measures on) or may now point into the paper: then there is nothing of it to measure
/// in this view, and the dimension is lost (LOST REF) instead of quietly measuring something else. An aligned dimension
/// stays true while its direction lies in the view's plane; an angle stays true only while the view looks from where it
/// did. Radius, diameter and hole callouts measure the model itself and are unaffected.
/// </summary>
public static class DimensionAxes
{
    // Directions within this of the sheet axis count as lying along it (0.8 degrees).
    private const double Along = 0.9999;

    /// <summary>
    /// Records what <paramref name="dim"/> measures from its view as it was (<paramref name="before"/>), the first time
    /// its view changes, and then gives it the kind that measures that in the view as it is now (<paramref name="after"/>).
    /// </summary>
    public static void Reframe(DrawingDimension dim, ViewFrame before, ViewFrame after)
    {
        if (dim.SeenFrom.LengthSquared < 1e-24) dim.SeenFrom = before.Toward;
        if (dim.Along.LengthSquared < 1e-24)
        {
            switch (dim.Kind)
            {
                case DimensionKind.Horizontal: case DimensionKind.OrdinateX: dim.Along = before.Right; break;
                case DimensionKind.Vertical: case DimensionKind.OrdinateY: dim.Along = before.Up; break;
                case DimensionKind.Aligned when dim.Refs.Count >= 2:
                    {
                        // The direction between the two points where they were made, as the view saw it.
                        var e = before.ProjectVector(dim.Refs[1].Hint - dim.Refs[0].Hint);
                        if (e.Length > 1e-12) { e = e.Normalized(); dim.Along = before.Right * e.X + before.Up * e.Y; }
                        break;
                    }
            }
        }
        if (dim.Along.LengthSquared < 1e-24) return;
        bool acrossNow = Math.Abs(Vec3d.Dot(after.Right, dim.Along)) > Along, upNow = Math.Abs(Vec3d.Dot(after.Up, dim.Along)) > Along;
        dim.Kind = dim.Kind switch
        {
            DimensionKind.Horizontal or DimensionKind.Vertical when acrossNow => DimensionKind.Horizontal,
            DimensionKind.Horizontal or DimensionKind.Vertical when upNow => DimensionKind.Vertical,
            DimensionKind.OrdinateX or DimensionKind.OrdinateY when acrossNow => DimensionKind.OrdinateX,
            DimensionKind.OrdinateX or DimensionKind.OrdinateY when upNow => DimensionKind.OrdinateY,
            _ => dim.Kind,
        };
    }

    /// <summary>Whether <paramref name="dim"/> still measures in a view seen through <paramref name="f"/> what it was
    /// made to measure (always true for a dimension whose view never changed).</summary>
    public static bool StillMeasures(ViewFrame f, DrawingDimension dim)
    {
        bool known = dim.Along.LengthSquared > 1e-24;
        switch (dim.Kind)
        {
            case DimensionKind.Horizontal: case DimensionKind.OrdinateX: return !known || Math.Abs(Vec3d.Dot(f.Right, dim.Along)) > Along;
            case DimensionKind.Vertical: case DimensionKind.OrdinateY: return !known || Math.Abs(Vec3d.Dot(f.Up, dim.Along)) > Along;
            case DimensionKind.Aligned: return !known || Math.Abs(Vec3d.Dot(f.Toward, dim.Along)) < 1 - Along;
            case DimensionKind.Angle: return dim.SeenFrom.LengthSquared < 1e-24 || Vec3d.Dot(f.Toward, dim.SeenFrom.Normalized()) > Along;
            default: return true;
        }
    }
}
