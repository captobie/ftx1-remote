using Avalonia.Markup.Xaml;
using FTX1RemoteWindows;

namespace FTX1Remote.Desktop;

/// XAML's way to a localized string: Text="{l:Str Key=common.connect}". The
/// same form as the Windows app's, so LocalizationTests checks both.
public sealed class Str : MarkupExtension
{
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.S(Key);
}
