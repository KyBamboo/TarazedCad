namespace TarazedCad.UI.Toolkit;

/// <summary>Colours and metrics of the interface. Two built-in themes: Fusion-style light and Blender-style dark.</summary>
/// <remarks>
/// Colours are sRGB hex strings, "#RRGGBB" or "#RRGGBBAA" with alpha last (e.g. Shadow "#00000040" is black at 25 %).
/// Widgets read their colours from the current theme as they draw, so switching theme takes effect on the next frame
/// without rebuilding anything.
/// </remarks>
public sealed class Theme
{
    public string Name { get; init; } = "Light";

    // window chrome
    public Col AppBar { get; init; }
    public Col AppBarText { get; init; }
    public Col Toolbar { get; init; }
    public Col ToolbarText { get; init; }
    public Col ToolbarGroupLabel { get; init; }
    public Col Panel { get; init; }
    public Col PanelHeader { get; init; }
    public Col PanelBorder { get; init; }
    public Col FloatingPanel { get; init; }
    public Col Separator { get; init; }
    public Col Text { get; init; }
    public Col TextDim { get; init; }
    public Col TextDisabled { get; init; }
    public Col TextOnAccent { get; init; }
    public Col Accent { get; init; }
    public Col AccentHover { get; init; }
    public Col Error { get; init; }
    public Col Warning { get; init; }
    public Col Success { get; init; }

    // widgets
    public Col Button { get; init; }
    public Col ButtonHover { get; init; }
    public Col ButtonPressed { get; init; }
    public Col ButtonBorder { get; init; }
    public Col Field { get; init; }
    public Col FieldHover { get; init; }
    public Col FieldBorder { get; init; }
    public Col FieldFocus { get; init; }
    public Col SelectionBg { get; init; }
    public Col RowHover { get; init; }
    public Col RowSelected { get; init; }
    public Col Tooltip { get; init; }
    public Col TooltipText { get; init; }
    public Col Menu { get; init; }
    public Col MenuHover { get; init; }
    public Col Shadow { get; init; }
    public Col Scrollbar { get; init; }
    public Col IconColor { get; init; }

    // viewport
    public Col ViewTop { get; init; }
    public Col ViewBottom { get; init; }
    public Col Grid { get; init; }
    public Col GridMajor { get; init; }
    public Col BodyEdge { get; init; }
    public Col Selected { get; init; }
    public Col Preselect { get; init; }
    public Col SketchCurve { get; init; }
    public Col SketchFixed { get; init; }
    public Col SketchConstruction { get; init; }
    public Col SketchReference { get; init; }
    public Col SketchPoint { get; init; }
    public Col Profile { get; init; }
    public Col Dimension { get; init; }
    public Col Constraint { get; init; }
    public Col ConstructionPlane { get; init; }
    public Col AxisX { get; init; }
    public Col AxisY { get; init; }
    public Col AxisZ { get; init; }

    // timeline
    // Feature* colours outline a timeline icon by its health; rolled-back and suppressed features use FeatureRolledBack.
    public Col TimelineBg { get; init; }
    public Col FeatureOk { get; init; }
    public Col FeatureWarning { get; init; }
    public Col FeatureError { get; init; }
    public Col FeatureRolledBack { get; init; }
    public Col Marker { get; init; }

    // metrics (logical px)
    // The window is stacked top to bottom: app bar, toolbar, docks and viewport, timeline (Design workspace only).
    public float RowHeight { get; init; } = 24;
    public float Padding { get; init; } = 6;
    public float Rounding { get; init; } = 4;
    public float ToolbarHeight { get; init; } = 74;
    public float AppBarHeight { get; init; } = 34;
    public float TimelineHeight { get; init; } = 52;
    public float StatusHeight { get; init; } = 24;

    public static Theme Light { get; } = new()
    {
        Name = "Light",
        AppBar = Col.Hex("#FFFFFF"), AppBarText = Col.Hex("#3C3C3C"),
        Toolbar = Col.Hex("#F7F7F7"), ToolbarText = Col.Hex("#3C3C3C"), ToolbarGroupLabel = Col.Hex("#5A5A5A"),
        Panel = Col.Hex("#F4F4F4"), PanelHeader = Col.Hex("#E8E8E8"), PanelBorder = Col.Hex("#D3D3D3"), FloatingPanel = Col.Hex("#FAFAFAF2"),
        Separator = Col.Hex("#DADADA"),
        Text = Col.Hex("#2E2E2E"), TextDim = Col.Hex("#6E6E6E"), TextDisabled = Col.Hex("#ABABAB"), TextOnAccent = Col.Hex("#FFFFFF"),
        Accent = Col.Hex("#0696D7"), AccentHover = Col.Hex("#33AAE3"),
        Error = Col.Hex("#D93C3C"), Warning = Col.Hex("#E8A317"), Success = Col.Hex("#4CAF50"),
        Button = Col.Hex("#FFFFFF"), ButtonHover = Col.Hex("#EAF4FB"), ButtonPressed = Col.Hex("#D0E8F7"), ButtonBorder = Col.Hex("#C8C8C8"),
        Field = Col.Hex("#FFFFFF"), FieldHover = Col.Hex("#FBFBFB"), FieldBorder = Col.Hex("#C4C4C4"), FieldFocus = Col.Hex("#0696D7"),
        SelectionBg = Col.Hex("#B5DCF5"), RowHover = Col.Hex("#E6F2FA"), RowSelected = Col.Hex("#CDE7F7"),
        Tooltip = Col.Hex("#FFFFE8"), TooltipText = Col.Hex("#2E2E2E"),
        Menu = Col.Hex("#FFFFFF"), MenuHover = Col.Hex("#E1F0FA"), Shadow = Col.Hex("#00000040"), Scrollbar = Col.Hex("#00000038"),
        IconColor = Col.Hex("#4A4A4A"),
        ViewTop = Col.Hex("#C9D4DF"), ViewBottom = Col.Hex("#F7F8FA"),
        Grid = Col.Hex("#00000016"), GridMajor = Col.Hex("#0000002A"),
        BodyEdge = Col.Hex("#1A1A1A"), Selected = Col.Hex("#1E7FD8"), Preselect = Col.Hex("#5EB1F5"),
        SketchCurve = Col.Hex("#1F5FC9"), SketchFixed = Col.Hex("#111111"), SketchConstruction = Col.Hex("#E8862A"), SketchReference = Col.Hex("#8A2BE2"),
        SketchPoint = Col.Hex("#1F5FC9"), Profile = Col.Hex("#F6B26B66"), Dimension = Col.Hex("#222222"), Constraint = Col.Hex("#2D7D2D"),
        ConstructionPlane = Col.Hex("#E9A15533"),
        AxisX = Col.Hex("#D23C3C"), AxisY = Col.Hex("#3CA03C"), AxisZ = Col.Hex("#3C6ED2"),
        TimelineBg = Col.Hex("#F0F0F0"), FeatureOk = Col.Hex("#5B6B7C"), FeatureWarning = Col.Hex("#E8A317"), FeatureError = Col.Hex("#D93C3C"),
        FeatureRolledBack = Col.Hex("#BDBDBD"), Marker = Col.Hex("#0696D7"),
    };

    public static Theme Dark { get; } = new()
    {
        Name = "Dark",
        AppBar = Col.Hex("#2B2B2B"), AppBarText = Col.Hex("#E0E0E0"),
        Toolbar = Col.Hex("#303030"), ToolbarText = Col.Hex("#DCDCDC"), ToolbarGroupLabel = Col.Hex("#A8A8A8"),
        Panel = Col.Hex("#2E2E2E"), PanelHeader = Col.Hex("#383838"), PanelBorder = Col.Hex("#1E1E1E"), FloatingPanel = Col.Hex("#303030F0"),
        Separator = Col.Hex("#1F1F1F"),
        Text = Col.Hex("#E6E6E6"), TextDim = Col.Hex("#A0A0A0"), TextDisabled = Col.Hex("#666666"), TextOnAccent = Col.Hex("#FFFFFF"),
        Accent = Col.Hex("#4A8FE0"), AccentHover = Col.Hex("#6AA6EA"),
        Error = Col.Hex("#E05252"), Warning = Col.Hex("#E6B422"), Success = Col.Hex("#5DBB63"),
        Button = Col.Hex("#474747"), ButtonHover = Col.Hex("#545454"), ButtonPressed = Col.Hex("#3D6FA8"), ButtonBorder = Col.Hex("#262626"),
        Field = Col.Hex("#1F1F1F"), FieldHover = Col.Hex("#262626"), FieldBorder = Col.Hex("#141414"), FieldFocus = Col.Hex("#4A8FE0"),
        SelectionBg = Col.Hex("#335A8A"), RowHover = Col.Hex("#3A3A3A"), RowSelected = Col.Hex("#33507A"),
        Tooltip = Col.Hex("#191919"), TooltipText = Col.Hex("#E6E6E6"),
        Menu = Col.Hex("#262626"), MenuHover = Col.Hex("#3D6FA8"), Shadow = Col.Hex("#00000070"), Scrollbar = Col.Hex("#FFFFFF30"),
        IconColor = Col.Hex("#D0D0D0"),
        ViewTop = Col.Hex("#3D3D3D"), ViewBottom = Col.Hex("#262626"),
        Grid = Col.Hex("#FFFFFF14"), GridMajor = Col.Hex("#FFFFFF26"),
        BodyEdge = Col.Hex("#0A0A0A"), Selected = Col.Hex("#F0A030"), Preselect = Col.Hex("#7FB8FF"),
        SketchCurve = Col.Hex("#6FA8FF"), SketchFixed = Col.Hex("#F2F2F2"), SketchConstruction = Col.Hex("#F0A050"), SketchReference = Col.Hex("#C080FF"),
        SketchPoint = Col.Hex("#6FA8FF"), Profile = Col.Hex("#F6B26B44"), Dimension = Col.Hex("#F0F0F0"), Constraint = Col.Hex("#7CD07C"),
        ConstructionPlane = Col.Hex("#E9A15533"),
        AxisX = Col.Hex("#E85050"), AxisY = Col.Hex("#60C060"), AxisZ = Col.Hex("#5080F0"),
        TimelineBg = Col.Hex("#2A2A2A"), FeatureOk = Col.Hex("#9AA8B8"), FeatureWarning = Col.Hex("#E6B422"), FeatureError = Col.Hex("#E05252"),
        FeatureRolledBack = Col.Hex("#555555"), Marker = Col.Hex("#4A8FE0"),
    };
}
