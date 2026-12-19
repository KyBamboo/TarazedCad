using TarazedCad.Core.Ops;
using TarazedCad.Rendering;

namespace TarazedCad.UI.Screen;

/// <summary>Background animation rendering for render.animation (see <see cref="Editors.RenderViewEditor.StartAnimation"/>).</summary>
public sealed partial class Workbench : IAnimationRenderHost
{
    // The core's render.animation and render benchmark operators reach the UI only through IAnimationRenderHost;
    // these members answer them. The string results are null on success or a message for the user.

    /// <summary>Camera of the 3D viewport for a frame of the given width/height ratio (null without a viewport).</summary>
    public RenderCamera? AnimationViewCamera(double aspect) => View3D?.RenderCamera(aspect);

    /// <summary>
    /// Stops the in-canvas still render (the benchmark wants the machine to itself); refused while an animation renders.
    /// </summary>
    public string? StopPreviewRender()
    {
        if (RenderView.IsAnimating) return "An animation is rendering; cancel it first.";
        if (!RenderView.IsRendering) return null;
        RenderView.Stop();
        RenderView.MarkDirty();   // the stopped image is incomplete: offer Render again
        return null;
    }

    public string? StartAnimation(AnimationJob job)
    {
        Workspace = Workspace.Render;
        return RenderView.StartAnimation(job);
    }
}
