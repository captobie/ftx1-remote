using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows;

namespace FTX1Remote.Desktop.Controls;

/// One receiver's Mute, SQL and VOL, under its meter. SQL is tighter to the right;
/// the dot lights while the squelch is open.
public sealed class ChannelAudioView : Grid
{
    private readonly Ellipse _open = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };

    internal ToggleButton Mute { get; }
    internal Slider Squelch { get; }
    internal Slider Volume { get; }

    public ChannelAudioView(bool sub, ChannelAudio audio, Action changed)
    {
        ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto,*");
        ColumnSpacing = 8;
        Mute = new ToggleButton
        {
            Content = Loc.S("mainWindow.mute"),
            IsChecked = audio.Muted,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Squelch = NewSlider(RigAudio.SquelchRange, 0.001, RigAudio.SquelchRange - audio.SquelchThreshold);
        Volume = NewSlider(1, 0.01, audio.Volume);
        AutomationProperties.SetName(Mute, Loc.S(sub ? "mainWindow.muteSUB" : "mainWindow.muteMAIN"));
        AutomationProperties.SetName(Squelch, Loc.S(sub ? "mainWindow.sUBSquelch" : "mainWindow.mAINSquelch"));
        AutomationProperties.SetName(Volume, Loc.S(sub ? "mainWindow.sUBVolume" : "mainWindow.mAINVolume"));
        ToolTip.SetTip(_open, Loc.S("mainWindow.squelchOpen"));
        Control[] parts = [Mute, Label("SQL"), Squelch, _open, Label("VOL"), Volume];
        for (var i = 0; i < parts.Length; i++)
        {
            SetColumn(parts[i], i);
            Children.Add(parts[i]);
        }

        Mute.IsCheckedChanged += (_, _) =>
        {
            audio.Muted = Mute.IsChecked == true;
            changed();
        };
        Squelch.ValueChanged += (_, _) =>
        {
            audio.SquelchThreshold = RigAudio.SquelchRange - Squelch.Value;
            changed();
        };
        Volume.ValueChanged += (_, _) =>
        {
            audio.Volume = Volume.Value;
            changed();
        };
        ShowSquelch(false);
    }

    public void ShowSquelch(bool open) => _open.Fill = open ? Brushes.LimeGreen : Brushes.Gray;

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

    private static Slider NewSlider(double maximum, double step, double value) => new()
    {
        Minimum = 0,
        Maximum = maximum,
        SmallChange = step,
        LargeChange = step * 5,
        Value = value,
        MinWidth = 60,
        VerticalAlignment = VerticalAlignment.Center,
    };
}
