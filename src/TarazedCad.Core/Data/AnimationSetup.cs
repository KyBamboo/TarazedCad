using TarazedCad.Core.Rna;

namespace TarazedCad.Core.Data;

/// <summary>What an animation export shows.</summary>
public enum AnimationKind
{
    /// <summary>The camera orbits the model (360° loop or an arc).</summary>
    Turntable,
    /// <summary>The exploded view plays from assembled to fully exploded.</summary>
    Explode,
    /// <summary>A joint moves between its limits.</summary>
    Joint,
    /// <summary>An imported glTF animation plays over its length.</summary>
    Gltf,
    /// <summary>The exploded view plays, then the camera orbits the exploded model.</summary>
    ExplodeTurntable,
}

/// <summary>How the animation camera is placed.</summary>
public enum AnimationCamera
{
    /// <summary>The 3D view's camera (its framing), orbited about the model's vertical axis; framed automatically without a view.</summary>
    View,
    /// <summary>Framed automatically around everything the animation shows, at <see cref="AnimationSetup.Elevation"/>.</summary>
    Fit,
}

/// <summary>File type the Render Animation button writes.</summary>
public enum AnimationFormat
{
    /// <summary>Motion-JPEG AVI: plays everywhere, imports into editors (re-encode there for MP4).</summary>
    Avi,
    /// <summary>Animated GIF for quick previews.</summary>
    Gif,
    /// <summary>Numbered PNG files (lossless, transparency kept).</summary>
    PngSequence,
    /// <summary>Numbered JPEG files.</summary>
    JpegSequence,
}

/// <summary>Animation export settings of a design (the Render workspace's Animation panel; defaults of render.animation).</summary>
public sealed class AnimationSetup
{
    [Prop("Kind", Description = "Turntable: the camera orbits the model. Explode: the exploded view plays. Joint: a joint moves between its limits. Gltf: an imported animation plays. Explode Turntable: explode, then orbit.")]
    public AnimationKind Kind { get; set; } = AnimationKind.Turntable;
    [Prop("Frames", Min = 0, Max = 100000, Subtype = PropSubtype.Count, Description = "Number of frames; 0 = automatic (glTF: the clip's length, otherwise 4 s).")]
    public int Frames { get; set; } = 120;
    [Prop("Frame Rate", Min = 1, Max = 240, Step = 1, Precision = 3, Description = "Frames per second (29.97 and 23.976 are written as exact NTSC rates).")]
    public double Fps { get; set; } = 30;
    [Prop("Turn", Subtype = PropSubtype.Angle, Min = -36 * Math.PI, Max = 36 * Math.PI, ShowIf = "Kind=Turntable|ExplodeTurntable",
        Description = "How far the model turns; ±360° loops seamlessly. Positive turns it counter-clockwise seen from above.")]
    public double Turn { get; set; } = 2 * Math.PI;
    [Prop("Camera", Description = "View: start from the 3D view's camera. Fit: frame everything automatically at the elevation below.")]
    public AnimationCamera Camera { get; set; } = AnimationCamera.View;
    [Prop("Elevation", Subtype = PropSubtype.Angle, Min = -Math.PI / 2, Max = Math.PI / 2, ShowIf = "Camera=Fit", Description = "Camera height above the horizon.")]
    public double Elevation { get; set; } = 25 * Math.PI / 180;
    [Prop("Studio Turns with Camera", ShowIf = "Kind=Turntable|ExplodeTurntable", Description = "On: backdrop and lights stay put in the picture and the model spins (product turntable). Off: the camera walks around a fixed studio.")]
    public bool StudioFollowsCamera { get; set; } = true;
    [Prop("Source", ShowIf = "Kind=Joint|Gltf", Description = "Joint name, or glTF animation (name, number or 'import:animation'); empty = the first one.")]
    public string Source { get; set; } = "";
    [Prop("Ease", ShowIf = "Kind=Explode|Joint|ExplodeTurntable", Description = "Start and stop the motion smoothly.")]
    public bool Ease { get; set; } = true;
    [Prop("Hold Frames", Min = 0, Max = 100000, Subtype = PropSubtype.Count, ShowIf = "Kind=Explode|Joint", Description = "Frames held at the end of the motion.")]
    public int Hold { get; set; } = 15;
    [Prop("Play Back", ShowIf = "Kind=Explode|Joint|ExplodeTurntable", Description = "Return to the start at the end (collapse again, close the joint) so the video loops.")]
    public bool Return { get; set; }
    [Prop("Format", Description = "AVI (Motion-JPEG) plays everywhere and imports into editors; re-encode there for MP4.")]
    public AnimationFormat Format { get; set; } = AnimationFormat.Avi;
    [Prop("Width", Min = 16, Max = 8192, Subtype = PropSubtype.Pixel)] public int Width { get; set; } = 1280;
    [Prop("Height", Min = 16, Max = 8192, Subtype = PropSubtype.Pixel)] public int Height { get; set; } = 720;
    [Prop("Samples", Min = 1, Max = 100000, Description = "Samples per pixel of every frame (the render settings' bounces, denoiser, exposure and tone mapping apply).")]
    public int Samples { get; set; } = 64;
    [Prop("Quality", Min = 1, Max = 100, ShowIf = "Format=Avi|JpegSequence", Description = "JPEG quality of the frames (90 is visually lossless for renders).")]
    public int Quality { get; set; } = 90;
    [Prop("Full Colour (4:4:4)", ShowIf = "Format=Avi|JpegSequence", Description = "Keep full-resolution colour in the JPEG frames (larger; 4:2:0 is what players and editors expect).")]
    public bool FullChroma { get; set; }

    // Angles above (Turn, Elevation) are radians like every angle property; Turn's ±36π limit is ±18 full turns.
    public AnimationSetup Clone() => (AnimationSetup)MemberwiseClone();

    /// <summary>File extension for <see cref="Format"/>.</summary>
    public static string Extension(AnimationFormat f) => f switch
    {
        AnimationFormat.Gif => ".gif",
        AnimationFormat.PngSequence => ".png",
        AnimationFormat.JpegSequence => ".jpg",
        _ => ".avi",
    };
}
