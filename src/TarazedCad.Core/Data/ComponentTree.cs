using TarazedCad.Core.Features;

namespace TarazedCad.Core.Data;

/// <summary>Component bookkeeping: subtrees, which features use a component, and removing components cleanly.</summary>
public static class ComponentTree
{
    /// <summary>The component and every component below it.</summary>
    public static HashSet<string> Subtree(Document doc, string id)
    {
        var set = new HashSet<string> { id };
        // Fixed-point sweep over the flat component list: add any component whose parent is already in the set, and
        // repeat until a pass adds nothing. Needs no child index and terminates even if the parent links form a cycle.
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var c in doc.Components)
                if (c.ParentId != null && set.Contains(c.ParentId) && set.Add(c.Id)) grew = true;
        }
        return set;
    }

    /// <summary>Components a feature fills: the ones it owns and the one it adds its bodies to.</summary>
    public static IEnumerable<string> UsedBy(Feature f) => f.OwnedComponents().Append(f.ComponentId);

    /// <summary>Components the timeline still uses (optionally ignoring some features).</summary>
    public static HashSet<string> Used(Document doc, IEnumerable<Feature>? except = null)
    {
        var skip = except?.ToHashSet() ?? new HashSet<Feature>();
        return doc.Features.Where(f => !skip.Contains(f)).SelectMany(UsedBy).ToHashSet();
    }

    /// <summary>
    /// Removes components from the design. Children that are not removed move up to the nearest kept ancestor (keeping
    /// where they are); explode steps forget the removed ones.
    /// </summary>
    public static void Remove(Document doc, ISet<string> ids)
    {
        ids.Remove(doc.Root.Id);
        if (ids.Count == 0) return;
        // Kept children of removed components: walk up through the removed ancestors, composing their placements
        // (parent * child, column-vector order) so the child keeps its position when re-parented to the first kept
        // ancestor. The guard stops after 256 levels in case the parent links form a cycle.
        foreach (var c in doc.Components.Where(c => c.ParentId != null && !ids.Contains(c.Id) && ids.Contains(c.ParentId!)).ToList())
        {
            var m = c.Transform;
            var p = doc.FindComponent(c.ParentId!);
            int guard = 0;
            while (p != null && ids.Contains(p.Id) && guard++ < 256)
            {
                m = p.Transform * m;
                p = p.ParentId != null ? doc.FindComponent(p.ParentId) : null;
            }
            c.ParentId = p?.Id ?? doc.Root.Id;
            c.Transform = m;
        }
        doc.Components.RemoveAll(c => ids.Contains(c.Id));
        // Explode steps that no longer move anything are dropped too.
        if (doc.Explode is { } ex)
        {
            foreach (var st in ex.Steps) st.Components.RemoveAll(ids.Contains);
            ex.Steps.RemoveAll(st => st.Components.Count == 0);
        }
    }

    /// <summary>After <paramref name="deleted"/> left the timeline: removes the components it owned that nothing else fills.</summary>
    public static void RemoveOwnedBy(Document doc, Feature deleted)
    {
        var used = Used(doc);
        var ids = deleted.OwnedComponents().Where(id => !used.Contains(id)).ToHashSet();
        Remove(doc, ids);
    }

    /// <summary>
    /// Removes imported components that no feature fills any more (designs where an inserted file was deleted before
    /// deleting it took its components along). Components still holding user components below them only lose themselves.
    /// Returns how many were removed.
    /// </summary>
    public static int PruneOrphans(Document doc)
    {
        var used = Used(doc);
        var ids = doc.Components.Where(c => c.IsImported && c.ParentId != null && !used.Contains(c.Id)).Select(c => c.Id).ToHashSet();
        Remove(doc, ids);
        return ids.Count;
    }
}
