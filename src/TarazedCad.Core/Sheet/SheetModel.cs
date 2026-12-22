using System.Text.Json;
using System.Text.Json.Serialization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Features;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Util;

namespace TarazedCad.Core.Sheet;

/// <summary>How the plate is opened beside a bend that is narrower than the edge it sits on.</summary>
public enum BendReliefKind
{
    /// <summary>A notch of the rule's relief width, as deep as the rule's relief depth (at least to the bend).</summary>
    Rectangular,
    /// <summary>A slit of the rule's tear width, as deep as the bend.</summary>
    Tear,
}

/// <summary>
/// What is cut from the plate where two bends meet at a corner, so that the corner can be folded without the two
/// bends running into each other. Each bend stops short of the corner and the cut is made through the plate there.
/// </summary>
public enum CornerReliefKind
{
    /// <summary>The bends stop the relief's reach short of the corner point; a round of that radius is cut into the plate there.</summary>
    Round,
    /// <summary>The bends stop the relief's reach short of the corner point; a square of that side is cut into the plate there.</summary>
    Square,
    /// <summary>The bends stop only the rule's tear width short of where the other begins; nothing more is cut (the tightest corner).</summary>
    Tear,
    /// <summary>
    /// The bends stop the relief's reach short of the corner point, as for Round; the cut is a tear-drop: straight
    /// sides along the two bends' starting lines from the corner point to where the bends stop, closed by a round
    /// end that touches both sides there (at a square corner the round's radius is the reach and its centre lies
    /// the reach from each line). The author's ruling of 20 Dec 2026: "Round by default, Square and Tear-drop offered";
    /// v189 built a plain tear for it, this is the tear-drop (v193). Saved as "TearDrop".
    /// </summary>
    [System.ComponentModel.DataAnnotations.Display(Name = "Tear-drop")] TearDrop,
}

/// <summary>How the walls of two flanges meet where their edges meet at a corner of the plate.</summary>
public enum SheetCornerType
{
    /// <summary>
    /// The corner sheet metal had before December 2026, kept for the designs made with it: each wall ends where its
    /// bend ends, and its bend stops the corner gap short of the other's, so at a square corner the two walls stand
    /// the bend radius AND the gap apart.
    /// </summary>
    Open,
    /// <summary>One wall runs to the corner (flush with the other wall's outside face); the other ends the gap short of its inside face.</summary>
    Butt,
    /// <summary>Both walls are cut on the plane halfway between them, with the gap between the two cut faces.</summary>
    Mitre,
}

/// <summary>
/// A sheet metal rule: what a sheet of some material and thickness is like to fold. It is kept in the design
/// (<see cref="Document.SheetMetalRules"/>) and named by the sheet features that use it.
/// </summary>
/// <remarks>
/// <para>
/// Every length is an expression text, as in a dialog ("1.5 mm", "thickness", "thickness + bend_radius", or a user
/// parameter's name). Inside a rule the names <c>thickness</c> and <c>bend_radius</c> stand for the rule's own two
/// values, so the radius and the reliefs can follow the thickness.
/// </para>
/// <para>
/// The K-factor says where in the thickness the metal neither stretches nor squeezes when it is bent: 0 is the
/// inside face, 1 the outside face, and real sheet is somewhere near 0.3 to 0.5. It is what the flat pattern's
/// lengths are worked out from: a bend of angle A (in radians) and inside radius R uses a strip of flat sheet
/// A × (R + K × thickness) wide (the "bend allowance").
/// </para>
/// <para>
/// Designs saved before sheet metal was removed (November 2026) hold rules with more settings than are used now
/// (a bend table, corner relief shapes, a note). Those are kept as they were read and written back
/// (<see cref="More"/>), so opening and saving an old design loses nothing.
/// </para>
/// </remarks>
public sealed class SheetMetalRule
{
    public string Name { get; set; } = "Steel 1.5 mm";
    /// <summary>The appearance a new sheet body is given (a material's name in the library), or empty.</summary>
    public string Material { get; set; } = "";
    public string Thickness { get; set; } = "1.5 mm";
    /// <summary>The inside radius of a bend, unless the feature gives its own.</summary>
    public string BendRadius { get; set; } = "thickness";
    public string KFactor { get; set; } = "0.44";
    public BendReliefKind BendRelief { get; set; } = BendReliefKind.Rectangular;
    public string ReliefWidth { get; set; } = "thickness";
    /// <summary>Measured from the edge the flange sits on, into the plate.</summary>
    public string ReliefDepth { get; set; } = "thickness + bend_radius";
    public string TearWidth { get; set; } = "0.25 mm";
    /// <summary>
    /// What is cut where two bends meet at a corner (see <see cref="CornerReliefKind"/>). Designs from before
    /// sheet metal was removed (November 2026) carry this setting and the size under these same names.
    /// </summary>
    [JsonConverter(typeof(LenientEnum<CornerReliefKind>))] public CornerReliefKind CornerRelief { get; set; } = CornerReliefKind.Round;
    /// <summary>How far a round or square corner relief reaches from the corner point (the round's radius, the square's side).</summary>
    public string CornerReliefSize { get; set; } = "thickness + bend_radius";
    /// <summary>Settings of older designs that are not used now, kept as read.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? More { get; set; }

    /// <summary>The rules a design starts with when its first sheet feature is made.</summary>
    public static List<SheetMetalRule> Defaults() => new()
    {
        new SheetMetalRule { Name = "Steel 1.5 mm", Thickness = "1.5 mm" },
        new SheetMetalRule { Name = "Aluminium 2 mm", Thickness = "2 mm" },
        new SheetMetalRule { Name = "Stainless 1 mm", Thickness = "1 mm" },
    };
}

/// <summary>A rule with its expressions worked out: lengths in mm.</summary>
public sealed record SheetRuleValues(string Name, double Thickness, double BendRadius, double KFactor, BendReliefKind Relief, double ReliefWidth, double ReliefDepth, double TearWidth,
    CornerReliefKind CornerRelief = CornerReliefKind.Round, double CornerReliefSize = 0)
{
    /// <summary>The strip of flat sheet a bend uses: angle (radians) × (inside radius + K × thickness).</summary>
    public double BendAllowance(double angle, double radius) => angle * (radius + KFactor * Thickness);
}

/// <summary>A feature that names the sheet metal rule it is made by (Flange, Contour Flange): it follows a rule's new name, and a rule it uses cannot be removed.</summary>
public interface ISheetRuleUser
{
    /// <summary>The rule's name; empty stands for the design's first rule.</summary>
    string Rule { get; set; }
}

/// <summary>Finding a design's rules and working out their values.</summary>
public static class SheetRules
{
    /// <summary>The features that use the rule at this place in the design's list (a feature that names no rule uses the first).</summary>
    public static List<Features.Feature> Users(Document doc, int at)
    {
        if (at < 0 || at >= doc.SheetMetalRules.Count) return new();
        string name = doc.SheetMetalRules[at].Name;
        return doc.Features.Where(f => f is ISheetRuleUser u && (string.Equals(u.Rule.Trim(), name, StringComparison.OrdinalIgnoreCase) || (at == 0 && u.Rule.Trim().Length == 0))).ToList();
    }

    /// <summary>
    /// Whether a rule may stand in the design as it is written: null, or why not in a sentence. <paramref name="at"/>
    /// is its place in the list (-1 for a new rule); its name must be its own, and its values must work out.
    /// </summary>
    public static string? WhyNot(Document doc, int at, SheetMetalRule rule)
    {
        string name = rule.Name.Trim();
        if (name.Length == 0) return "Give the rule a name.";
        if (doc.SheetMetalRules.Where((r, i) => i != at).Any(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))) return $"There is already a rule named '{name}'.";
        try { Resolve(rule, ParameterTable.Build(doc)); }
        catch (FeatureException e) { return e.Message; }
        return null;
    }

    /// <summary>A name no rule of the design has yet: the stem, or the stem with the first free number.</summary>
    public static string FreeName(Document doc, string stem = "Rule")
    {
        bool Taken(string n) => doc.SheetMetalRules.Any(r => string.Equals(r.Name, n, StringComparison.OrdinalIgnoreCase));
        for (int n = doc.SheetMetalRules.Count + 1; ; n++) if (!Taken($"{stem} {n}")) return $"{stem} {n}";
    }

    /// <summary>
    /// What a tool that asks for a rule does the moment it is started (its dialog opens, or a script makes it): the
    /// design gets the starting rules if it has none, and a tool that names no rule, or one that is not there, names
    /// the design's first. True when that changed anything the tool is worked out from.
    /// </summary>
    public static bool Give(Document doc, ISheetRuleUser user)
    {
        bool had = doc.SheetMetalRules.Count > 0;
        Ensure(doc);
        // (A name that is not there is said by the feature when it is worked out, not swapped for another.)
        if (user.Rule.Trim().Length > 0) return !had;
        user.Rule = doc.SheetMetalRules[0].Name;
        return true;
    }

    /// <summary>
    /// Gives the design the starting rules if it has none (called when a sheet feature is made, so a design with no
    /// sheet metal in it carries no rules).
    /// </summary>
    public static void Ensure(Document doc)
    {
        if (doc.SheetMetalRules.Count == 0) doc.SheetMetalRules.AddRange(SheetMetalRule.Defaults());
    }

    /// <summary>The rule of that name; an empty name is the design's first rule.</summary>
    public static SheetMetalRule Find(Document doc, string name)
    {
        if (doc.SheetMetalRules.Count == 0) throw new FeatureException("The design has no sheet metal rule. Add one with Sheet Metal Rule.");
        if (string.IsNullOrWhiteSpace(name)) return doc.SheetMetalRules[0];
        return doc.SheetMetalRules.FirstOrDefault(r => string.Equals(r.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new FeatureException($"There is no sheet metal rule named '{name}'. The design has: {string.Join(", ", doc.SheetMetalRules.Select(r => r.Name))}.");
    }

    /// <summary>Works a rule's expressions out against the design's parameters.</summary>
    public static SheetRuleValues Resolve(SheetMetalRule rule, ParameterTable parameters)
    {
        double? t = null, r = null;
        Quantity? Lookup(string name)
        {
            if (string.Equals(name, "thickness", StringComparison.OrdinalIgnoreCase) && t is { } tv) return Quantity.OfKind(tv, UnitKind.Length);
            if (string.Equals(name, "bend_radius", StringComparison.OrdinalIgnoreCase) && r is { } rv) return Quantity.OfKind(rv, UnitKind.Length);
            return parameters.Find(name)?.Value;
        }
        double Eval(string text, UnitKind kind, string what)
        {
            try { return new ExpressionEvaluator(Lookup).Evaluate(text, kind); }
            catch (Exception e) { throw new FeatureException($"Sheet metal rule '{rule.Name}': {what} \"{text}\": {e.Message}"); }
        }
        t = Eval(rule.Thickness, UnitKind.Length, "Thickness");
        if (!(t > 0)) throw new FeatureException($"Sheet metal rule '{rule.Name}': the thickness must be more than 0.");
        r = Eval(rule.BendRadius, UnitKind.Length, "Bend Radius");
        if (!(r > 0)) throw new FeatureException($"Sheet metal rule '{rule.Name}': the bend radius must be more than 0 (a bend is a true arc; for a sharp bend give a small radius).");
        double k = Eval(rule.KFactor, UnitKind.None, "K-Factor");
        if (!(k >= 0 && k <= 1)) throw new FeatureException($"Sheet metal rule '{rule.Name}': the K-factor must lie between 0 (the inside face) and 1 (the outside face).");
        double rw = Eval(rule.ReliefWidth, UnitKind.Length, "Relief Width"), rd = Eval(rule.ReliefDepth, UnitKind.Length, "Relief Depth"), tw = Eval(rule.TearWidth, UnitKind.Length, "Tear Width");
        if (!(rw > 0) || !(tw > 0) || !(rd >= 0)) throw new FeatureException($"Sheet metal rule '{rule.Name}': the relief width and tear width must be more than 0, the relief depth 0 or more.");
        double cs = Eval(rule.CornerReliefSize, UnitKind.Length, "Corner Relief Size");
        if (!(cs > 0)) throw new FeatureException($"Sheet metal rule '{rule.Name}': the corner relief size must be more than 0.");
        return new SheetRuleValues(rule.Name, t.Value, r.Value, k, rule.BendRelief, rw, rd, tw, rule.CornerRelief, cs);
    }

    /// <summary>
    /// The design's rules with their values, as one line of text. It goes into the evaluator's cache key, so that a
    /// change to a rule (or to a parameter a rule uses) computes every feature again.
    /// </summary>
    public static string KeyText(Document doc, ParameterTable parameters)
    {
        if (doc.SheetMetalRules.Count == 0) return "";
        var parts = new List<string>();
        foreach (var rule in doc.SheetMetalRules)
        {
            string values;
            try { values = Resolve(rule, parameters).ToString(); } catch (FeatureException e) { values = e.Message; }
            parts.Add(Serialization.Json.Serialize(rule, compact: true) + "=" + values);
        }
        return string.Join(";", parts);
    }
}

/// <summary>
/// One flat piece of a sheet body. Its frame lies on its TOP face (the origin and the two in-plane directions; the
/// frame's Z points up, out of the top face); the metal is under it, from 0 down to minus the thickness. "Top" is
/// carried across bends: a plate's top face runs on, through each bend, as the next plate's top face.
/// </summary>
/// <param name="Outline">The plate as the feature first made it, in the frame's two directions. A face of the finished
/// solid belongs to this plate when it lies inside this outline (later features may have cut it smaller).</param>
public sealed record SheetPlate(int Id, Frame3d Frame, Region2d Outline, string FeatureId, string FeatureName);

/// <summary>
/// Where a straight edge picked for an Edge Flange or a Hem lies on its plate, noted when the edge is picked (v193).
/// A picked edge carries only the point in space where its middle was; when the plate is moved or resized, the edge
/// nearest that point may be another one, and the fold jumped to it. A plate that is moved or resized keeps its sides,
/// so the flange finds its edge again on the same side of the same plate.
/// </summary>
/// <param name="Edge">The picked edge this note is for (one of the feature's edges, as picked).</param>
/// <param name="Plate">The plate's number in the body's record.</param>
/// <param name="PlateFeature">The id of the feature that made the plate.</param>
/// <param name="PlatesOfFeature">How many plates that feature had made: a different count means its plates are not
/// the ones the note was made on (an edge taken off or added there), and the note is not used.</param>
/// <param name="Side">Which side of the plate's outline (its outer loop) the edge runs along, counted from 0.</param>
/// <param name="Sides">How many sides the outline had: a different count means the outline was drawn again, and the
/// note is not used.</param>
/// <param name="Top">The edge is on the plate's top face (else on its bottom face).</param>
/// <param name="Along">How far along that side the picked edge's middle was: 0 at the side's start, 1 at its end.</param>
public sealed record SheetEdgeSide(BodyTopoRef Edge, int Plate, string PlateFeature, int PlatesOfFeature, int Side, int Sides, bool Top, double Along);

/// <summary>
/// A bend between two plates: a piece of a hollow cylinder.
/// </summary>
/// <param name="Center">A point on the cylinder's axis, where the bend begins along it.</param>
/// <param name="Axis">The axis' direction: <paramref name="Out"/> × <paramref name="Side"/>.</param>
/// <param name="Out">In plate A's plane, at right angles to the bend, pointing away from plate A.</param>
/// <param name="Side">Out of plate A's face on the side the bend turns to.</param>
/// <param name="Radius">The inside radius.</param>
/// <param name="Angle">How far plate B is turned out of plate A's plane, in radians.</param>
/// <param name="Length">How far the bend runs along its axis from <paramref name="Center"/>.</param>
/// <param name="Up">True when the bend turns toward plate A's top face.</param>
public sealed record SheetBend(int Id, int PlateA, int PlateB, Vec3d Center, Vec3d Axis, Vec3d Out, Vec3d Side, double Radius, double Angle, double Length, bool Up, string FeatureId, string FeatureName);

/// <summary>
/// What the sheet features know about a sheet body, kept beside the solid while the design is computed
/// (<see cref="EvalState.Sheets"/>): its rule, its plates and its bends. It is never saved: the features build it
/// again each time. The flat pattern is worked out from this and from the finished solid's faces.
/// </summary>
public sealed record SheetRecord(SheetRuleValues Rule, IReadOnlyList<SheetPlate> Plates, IReadOnlyList<SheetBend> Bends)
{
    public double Thickness => Rule.Thickness;

    /// <summary>The record of the same body moved (a rigid move only: turned and shifted, not mirrored or scaled).</summary>
    public SheetRecord? Moved(Mat4d m)
    {
        if (m.IsIdentity) return this;
        if (!m.IsRigid || m.IsMirroring) return null;
        return this with
        {
            Plates = Plates.Select(p => p with { Frame = p.Frame.Transformed(m) }).ToList(),
            Bends = Bends.Select(b => b with { Center = m.TransformPoint(b.Center), Axis = m.TransformVector(b.Axis), Out = m.TransformVector(b.Out), Side = m.TransformVector(b.Side) }).ToList(),
        };
    }
}

/// <summary>Keeps the sheet records with their bodies when other features move or copy the bodies.</summary>
public static class SheetService
{
    public static void OnBodyMoved(EvalState state, string key, Mat4d moved)
    {
        OnFlatBodyMoved(state, key, moved);
        if (!state.Sheets.TryGetValue(key, out var rec)) return;
        // A mirrored or scaled sheet body is no longer the body the record describes: it stops being a sheet body
        // (its flat pattern is refused with that reason) rather than carrying a record that is wrong.
        if (rec.Moved(moved) is { } m) state.Sheets[key] = m; else state.Sheets.Remove(key);
    }

    /// <summary>
    /// A flat pattern's body moved: its bend lines move with it (the 3D view draws them on the body). After a move
    /// that is not rigid (mirrored, scaled) the lines no longer belong on it and are let go.
    /// </summary>
    public static void OnFlatBodyMoved(EvalState state, string key, Mat4d moved)
    {
        if (moved.IsIdentity) return;
        foreach (var (id, flat) in state.FlatPatterns.Where(kv => kv.Value.FlatBodyKey == key).ToList())
            state.FlatPatterns[id] = moved.IsRigid && !moved.IsMirroring ? flat with { Placed = flat.Placed.Transformed(moved) } : flat with { FlatBodyKey = "" };
    }

    public static void OnBodyCopied(EvalState state, string sourceKey, string copyKey, Mat4d moved)
    {
        if (state.Sheets.TryGetValue(sourceKey, out var rec) && rec.Moved(moved) is { } m) state.Sheets[copyKey] = m;
    }
}

/// <summary>
/// A sheet body laid flat by Unfold, as it was before: the folded solid, its plates and bends, and the flat pattern
/// it was laid out as (with the piece of the pattern each plate and each bend became). Refold folds back from this.
/// </summary>
public sealed record UnfoldedSheet(Shape Folded, SheetRecord Record, FlatPattern Flat, string FeatureName);
