using FTX1RemoteWindows.Models;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace FTX1RemoteWindows.Settings;

/// Port of Sources/FTX1Core/Appearance/AppTheme.swift: Auto follows
/// Windows' app mode. Stored by number in settings.json, so new cases go
/// at the end.
public enum AppTheme
{
    System,
    Light,
    Dark,
}

public static class AppearanceExtensions
{
    public static string DisplayName(this AppTheme theme) => theme switch
    {
        AppTheme.Light => "Light",
        AppTheme.Dark => "Dark",
        _ => "Auto",
    };

    public static ElementTheme ElementTheme(this AppTheme theme) => theme switch
    {
        AppTheme.Light => Microsoft.UI.Xaml.ElementTheme.Light,
        AppTheme.Dark => Microsoft.UI.Xaml.ElementTheme.Dark,
        _ => Microsoft.UI.Xaml.ElementTheme.Default,
    };

    public static string DisplayName(this VfoDigitFont font) => font switch
    {
        VfoDigitFont.CascadiaMono => "Cascadia Mono",
        VfoDigitFont.SevenSegment => Loc.S("vfoDigitFont.sevenSegment"),
        _ => "Consolas",
    };

    public static Color Color(this ButtonValueColor color) => ThemeEngine.ToColor(color.Hex());
}
