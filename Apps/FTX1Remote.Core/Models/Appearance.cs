namespace FTX1RemoteWindows.Models;

/// Port of ButtonValueColor.swift: the color of a MENU grid button's
/// value line (the current setting), orange by default like the rig's own
/// MENU display, and the choices for the VFO digits. The Windows app stores
/// it by number, so new cases go at the end.
public enum ButtonValueColor
{
    Orange,
    Red,
    Yellow,
    Green,
    Cyan,
    Blue,
    Pink,
    White,
}

/// Port of SMeterStyle (SMeterView.swift): how the S-meters are drawn — the
/// backlit analog face, the same face unlit, or a two-line segmented bar
/// with a numeric readout. Stored by number, so new cases go at the end.
public enum SMeterStyle
{
    Lighted,
    Unlighted,
    Digital,
}

public static class AppearanceNames
{
    public static string DisplayName(this SMeterStyle style) => style switch
    {
        SMeterStyle.Unlighted => Loc.S("sMeterStyle.unlighted"),
        SMeterStyle.Digital => Loc.S("sMeterStyle.digital"),
        _ => Loc.S("sMeterStyle.lighted"),
    };

    public static string DisplayName(this ButtonValueColor color) => color switch
    {
        ButtonValueColor.Orange => Loc.S("buttonValueColor.orange"),
        ButtonValueColor.Red => Loc.S("buttonValueColor.red"),
        ButtonValueColor.Yellow => Loc.S("buttonValueColor.yellow"),
        ButtonValueColor.Green => Loc.S("buttonValueColor.green"),
        ButtonValueColor.Cyan => Loc.S("buttonValueColor.cyan"),
        ButtonValueColor.Blue => Loc.S("buttonValueColor.blue"),
        ButtonValueColor.Pink => Loc.S("buttonValueColor.pink"),
        ButtonValueColor.White => Loc.S("buttonValueColor.white"),
        _ => color.ToString(),
    };

    /// The color as theme JSON writes it ("#AARRGGBB"). Picked to read on
    /// both the light and dark button backgrounds (White, like on the Mac,
    /// is for dark mode only).
    public static string Hex(this ButtonValueColor color) => color switch
    {
        ButtonValueColor.Red => "#FFFF0000",
        ButtonValueColor.Yellow => "#FFFFD700",
        ButtonValueColor.Green => "#FF32CD32",
        ButtonValueColor.Cyan => "#FF00CED1",
        ButtonValueColor.Blue => "#FF1E90FF",
        ButtonValueColor.Pink => "#FFFF69B4",
        ButtonValueColor.White => "#FFFFFFFF",
        _ => "#FFFFA500",
    };

    /// Settings' digit color over the theme's. The unlit 7-segment cells
    /// follow it at the theme's own faintness.
    public static VfoTheme WithDigits(this VfoTheme vfo, ButtonValueColor? color)
    {
        if (color?.Hex() is not { } hex)
        {
            return vfo;
        }
        return vfo with
        {
            Digits = hex,
            UnlitSegments = vfo.UnlitSegments is { } unlit ? $"#{ThemeColor.Parse(unlit).A:X2}{hex[3..]}" : null,
        };
    }
}
