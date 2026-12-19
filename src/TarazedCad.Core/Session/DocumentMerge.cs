using System.Text.Json.Nodes;
using TarazedCad.Core.Data;
using TarazedCad.Core.Serialization;

namespace TarazedCad.Core.Session;

/// <summary>
/// Takes one change out of a document that has been changed further since, or puts one in: what undo and redo need
/// when each workspace undoes its own steps (see <see cref="UndoStack"/>).
///
/// A change is two states of the document, before and after. <see cref="Rebase"/> makes the same change to a third
/// state: wherever the change altered something, that thing is set to what the change made of it; everything the
/// change left alone stays as the third state has it. "Thing" is as fine as the document's JSON allows: a property of
/// an object, an entry of a dictionary (a body's appearance, by its key), an item of a list whose items have an Id
/// (a feature, a component), and so on down, so a change to one property of a feature leaves alone a different
/// property that the other workspace changed since.
///
/// Where the change and the third state have both altered the very same thing in different ways, the third state's
/// is kept: what was done since is not undone by taking an older step out.
/// </summary>
public static class DocumentMerge
{
    /// <summary>
    /// The document <paramref name="current"/> with the change from <paramref name="from"/> to <paramref name="to"/>
    /// made to it, as the session's compact JSON. To undo a step: from = the state after it, to = the state before.
    /// </summary>
    public static string Rebase(string current, string from, string to)
    {
        if (current == from) return to;          // nothing has happened since: the other state, to the letter
        if (from == to) return current;
        var merged = Merge(Some(JsonNode.Parse(current)), Some(JsonNode.Parse(from)), Some(JsonNode.Parse(to)));
        var doc = Json.Deserialize<Document>(merged.Node!.ToJsonString());
        // The counters that hand out names (d17, Box3) never go back here: a name freed by taking a step out could
        // be given to something new and then meet its old owner again when the step is put back.
        var now = Json.Deserialize<Document>(current);
        doc.NextModelParam = Math.Max(doc.NextModelParam, now.NextModelParam);
        foreach (var (name, n) in now.NameCounters)
            if (!doc.NameCounters.TryGetValue(name, out var have) || have < n) doc.NameCounters[name] = n;
        // A feature put back goes into its own lane of the timeline.
        doc.SortLanes();
        return Json.Serialize(doc, compact: true);
    }

    /// <summary>A value that may be absent (a property an object does not have), which is not the same as null.</summary>
    private readonly record struct Slot(bool Has, JsonNode? Node);
    private static Slot Some(JsonNode? n) => new(true, n);
    private static readonly Slot None = new(false, null);
    private static bool Same(Slot x, Slot y) => x.Has == y.Has && (!x.Has || JsonNode.DeepEquals(x.Node, y.Node));
    private static Slot Copy(Slot x) => x.Has ? Some(x.Node?.DeepClone()) : None;

    private static Slot Merge(Slot d, Slot a, Slot b)
    {
        if (Same(a, b)) return Copy(d);          // the change left this alone
        if (Same(d, a)) return Copy(b);          // untouched since: what the change made of it
        if (d.Node is JsonObject od && a.Node is JsonObject oa && b.Node is JsonObject ob)
        {
            var o = new JsonObject();
            foreach (var key in od.Select(p => p.Key).Concat(ob.Select(p => p.Key)).Concat(oa.Select(p => p.Key)).Distinct().ToList())
            {
                var m = Merge(Get(od, key), Get(oa, key), Get(ob, key));
                if (m.Has) o[key] = m.Node;
            }
            return Some(o);
        }
        if (d.Node is JsonArray ld && a.Node is JsonArray la && b.Node is JsonArray lb && Keyed(ld) && Keyed(la) && Keyed(lb))
            return Some(MergeList(ld, la, lb));
        return Copy(d);                          // both altered it: what was done since stays
    }

    private static Slot Get(JsonObject o, string key) => o.TryGetPropertyValue(key, out var v) ? Some(v) : None;

    /// <summary>A list whose items are told apart by an Id: features, components.</summary>
    private static bool Keyed(JsonArray list) => list.All(i => i is JsonObject o && o.TryGetPropertyValue("Id", out var id) && id is JsonValue v && v.TryGetValue<string>(out _));
    private static string Id(JsonNode? item) => item!["Id"]!.GetValue<string>();

    private static JsonArray MergeList(JsonArray d, JsonArray a, JsonArray b)
    {
        List<string> dIds = d.Select(Id).ToList(), aIds = a.Select(Id).ToList(), bIds = b.Select(Id).ToList();
        Slot Of(JsonArray list, List<string> ids, string id) { int i = ids.IndexOf(id); return i < 0 ? None : Some(list[i]); }
        var items = new Dictionary<string, JsonNode?>();
        foreach (var id in dIds.Concat(bIds).Distinct())
        {
            var m = Merge(Of(d, dIds, id), Of(a, aIds, id), Of(b, bIds, id));
            if (m.Has) items[id] = m.Node;
        }
        // The order. If the change moved items about and nothing has moved them since, the order the change gave;
        // otherwise the order as it stands. Items the other list has that this one lacks (taken out since, or put
        // back by the change) go in after the item they followed there.
        List<string> Common(List<string> ids, List<string> x, List<string> y) => ids.Where(i => x.Contains(i) && y.Contains(i)).ToList();
        bool moved = !Common(aIds, aIds, bIds).SequenceEqual(Common(bIds, aIds, bIds));
        bool untouched = Common(dIds, aIds, bIds).SequenceEqual(Common(aIds, dIds, bIds));
        var (order, other) = moved && untouched ? (bIds.ToList(), dIds) : (dIds.ToList(), bIds);
        for (int i = 0; i < other.Count; i++)
        {
            if (order.Contains(other[i])) continue;
            int after = -1;
            for (int k = i - 1; k >= 0 && after < 0; k--) after = order.IndexOf(other[k]);
            order.Insert(after + 1, other[i]);
        }
        var list = new JsonArray();
        foreach (var id in order) if (items.TryGetValue(id, out var item)) list.Add(item);
        return list;
    }
}
