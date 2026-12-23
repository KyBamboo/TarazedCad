using System.Reflection;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;

namespace TarazedCad.Core.Session;

/// <summary>
/// Writes into the design the old picks an evaluation found exactly as they were made (<see cref="PickUpgrade"/>): a
/// profile with the sketch curves around it, a face or edge with its name. A design started before v194 then keeps its
/// picks through changes further back as one started now does. Done on the window's own thread, where the result is
/// taken (an evaluation in the background works on a copy of the design); not an undo step and not an unsaved change
/// of its own (the picks are found the same either way until something further back changes, and the next save keeps
/// them). The features changed are worked out once more at the next recompute, to the same result.
/// </summary>
public static class PickUpgrades
{
    /// <summary>Applies the upgrades of <paramref name="result"/> to <paramref name="doc"/>'s features; returns how many picks were filled in.</summary>
    public static int Apply(Document doc, EvalResult result)
    {
        int n = 0;
        foreach (var status in result.Statuses)
        {
            if (status.Upgrades is not { Count: > 0 } ups || doc.FindFeature(status.FeatureId) is not { } f) continue;
            foreach (var p in f.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                switch (p.GetValue(f))
                {
                    case List<ProfileRef> profiles: n += Replace(profiles, ups); break;
                    case List<BodyTopoRef> picks: n += Replace(picks, ups); break;
                    case ProfileRef or BodyTopoRef when p.CanWrite:
                        var one = p.GetValue(f)!;
                        if (ups.FirstOrDefault(u => u.Old.Equals(one)) is { } up) { p.SetValue(f, up.New); n++; }
                        break;
                }
            }
        }
        return n;
    }

    private static int Replace<T>(List<T> list, IReadOnlyList<PickUpgrade> ups) where T : class
    {
        int n = 0;
        for (int i = 0; i < list.Count; i++)
            if (ups.FirstOrDefault(u => u.Old is T old && old.Equals(list[i])) is { New: T upgraded }) { list[i] = upgraded; n++; }
        return n;
    }
}
