using TarazedCad.Core.Features;
using TarazedCad.Core.Rna;

namespace TarazedCad.Core.Ops;

[Operator("insert.set_pose", "Set Pose", Description = "Store the pose of an imported glTF animation (animation name or number and time in seconds) in its import feature.", Icon = "play")]
public sealed class SetPoseOp : Operator
{
    [Prop("Feature", Description = "Import feature (id or name); empty = the only animated import.")] public string Feature { get; set; } = "";
    [Prop("Animation", Description = "Animation name or number; empty = rest pose.")] public string Animation { get; set; } = "";
    [Prop("Time", Min = 0, Max = 1e6, Description = "Seconds into the animation.")] public double Time { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        ImportFeature? f;
        if (!string.IsNullOrEmpty(Feature)) f = SetFeaturePropertyOp.FindByIdOrName(ctx.Doc, Feature) as ImportFeature;
        else
        {
            // No feature named: the glTF imports that produced at least one body with animation data. Exactly one
            // is used; several is ambiguous.
            var animated = ctx.Doc.Features.OfType<ImportFeature>().Where(x => x.Format == ImportFormat.Gltf
                && ctx.Session.State.Bodies.Any(b => b.CreatedBy == x.Id && b.PoseSource is { Animations.Count: > 0 })).ToList();
            f = animated.Count == 1 ? animated[0] : null;
            if (animated.Count > 1) return Fail(ctx, "Several imports have animations; name the feature.");
        }
        if (f == null || f.Format != ImportFormat.Gltf) return Fail(ctx, "No glTF import feature to pose.");
        var source = ctx.Session.State.Bodies.FirstOrDefault(b => b.CreatedBy == f.Id && b.PoseSource != null)?.PoseSource;
        if (!string.IsNullOrEmpty(Animation) && source != null)
        {
            // An animation is named by its name in the file, or by its 0-based index (glTF animations may be unnamed).
            var names = source.Animations;
            bool known = names.Any(a => a.Name == Animation)
                || (int.TryParse(Animation, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var i) && i >= 0 && i < names.Count);
            if (!known) return Fail(ctx, $"No animation '{Animation}'. Available: {string.Join(", ", names.Select((a, k) => a.Name.Length > 0 ? a.Name : k.ToString(System.Globalization.CultureInfo.InvariantCulture)))}.");
        }
        // Stored on the import feature, so the pose is part of the timeline and re-evaluated on recompute.
        f.Animation = Animation;
        f.AnimationTime = Math.Max(0, Time);
        ctx.Session.Recompute();
        return OpStatus.Finished;
    }

    public override string UndoLabel => "Set Pose";
}
