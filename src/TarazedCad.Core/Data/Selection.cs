using TarazedCad.Geometry;

namespace TarazedCad.Core.Data;

/// <summary>
/// What a selected item is. Face and Edge are parts of a body's B-rep (boundary representation: the solid
/// described by its faces, edges and vertices); Profile is a closed region of a sketch; the Sketch* kinds are
/// entities inside one sketch.
/// </summary>
public enum SelKind { Body, Face, Edge, Profile, SketchCurve, SketchPoint, SketchConstraint, Sketch, Feature, ConstructionPlane, ConstructionAxis, OriginPlane, OriginAxis, Component }

/// <summary>
/// One selected thing. <see cref="Key"/> is the owning body key, feature id, sketch id, component id or
/// origin name ("XY", "XZ", "YZ", "X", "Y", "Z"); <see cref="Index"/> is the face/edge/curve/point/region index.
/// </summary>
public sealed record SelItem(SelKind Kind, string Key, int Index = -1, TopoRef? Topo = null, ProfileRef? Profile = null)
{
    public override string ToString() => Index >= 0 ? $"{Kind} {Key}[{Index}]" : $"{Kind} {Key}";
    /// <summary>
    /// Same kind, key and index. Unlike record equality it ignores the <see cref="Topo"/>/<see cref="Profile"/>
    /// references, whose position hints can differ between two picks of the same face, edge or profile.
    /// </summary>
    public bool SameTarget(SelItem o) => Kind == o.Kind && Key == o.Key && Index == o.Index;
}

/// <summary>Session selection set (not part of the document, not undone — like Fusion).</summary>
public sealed class Selection
{
    // In pick order; operators that take "the last two" items (measure) or "the last face" rely on that order.
    private readonly List<SelItem> _items = new();
    public IReadOnlyList<SelItem> Items => _items;
    /// <summary>The most recently added item (null when empty); shown in the Properties panel.</summary>
    public SelItem? Active { get; private set; }
    public int Count => _items.Count;
    public bool IsEmpty => _items.Count == 0;
    public event Action? Changed;

    public IEnumerable<SelItem> OfKind(params SelKind[] kinds) => _items.Where(i => kinds.Contains(i.Kind));
    public bool Contains(SelItem item) => _items.Any(i => i.SameTarget(item));

    // Set replaces the selection (always raising Changed); Add ignores an item already selected (by SameTarget).
    public void Set(params SelItem[] items) { _items.Clear(); _items.AddRange(items.Select(Name)); Active = _items.LastOrDefault(); Changed?.Invoke(); }
    public void Add(SelItem item) { if (Contains(item)) return; item = Name(item); _items.Add(item); Active = item; Changed?.Invoke(); }

    /// <summary>
    /// Gives a face or edge picked the name it has on its body (v194; set by the session, see Eval.TopoNames), so the
    /// features made from the selection find it again by name after a change further back. Null: items as given.
    /// </summary>
    public Func<SelItem, SelItem>? Namer { get; set; }
    private SelItem Name(SelItem item) => Namer?.Invoke(item) ?? item;
    public void Remove(SelItem item) { _items.RemoveAll(i => i.SameTarget(item)); if (Active != null && Active.SameTarget(item)) Active = _items.LastOrDefault(); Changed?.Invoke(); }
    public void Toggle(SelItem item) { if (Contains(item)) Remove(item); else Add(item); }
    public void Clear() { if (_items.Count == 0) return; _items.Clear(); Active = null; Changed?.Invoke(); }

    /// <summary>Drops items whose owners no longer exist (after undo or delete).</summary>
    public void Prune(Func<SelItem, bool> exists)
    {
        var n = _items.RemoveAll(i => !exists(i));
        if (Active != null && !exists(Active)) Active = _items.LastOrDefault();
        if (n > 0) Changed?.Invoke();
    }
}
