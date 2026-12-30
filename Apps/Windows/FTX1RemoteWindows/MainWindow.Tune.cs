using FTX1RemoteWindows.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FTX1RemoteWindows;

/// The TUNE button; the tuning itself is RigSession's (Core, RigSession.Tune.cs).
public sealed partial class MainWindow
{
    private async void TuneButton_Click(object sender, RoutedEventArgs e) => await _session.ToggleTuneAsync();

    /// Caption, colour and enabled state; runs after every poll via
    /// UpdateTransmitControls too, since the block reason depends on rig state.
    private void UpdateTuneButton()
    {
        if (TuneButton is null)
        {
            return;
        }
        var reason = _session.TuneBlockReason();
        TuneButton.Content = _session.IsTuning ? $"TUNE {_session.TuneSecondsLeft}" : "TUNE";
        if (_session.IsTuning)
        {
            TuneButton.Background = new SolidColorBrush(Colors.Red);
            TuneButton.Foreground = new SolidColorBrush(Colors.White);
        }
        else
        {
            TuneButton.ClearValue(Control.BackgroundProperty);
            TuneButton.ClearValue(Control.ForegroundProperty);
        }
        TuneButton.IsEnabled = _session.IsTuning || reason is null;
        ToolTipService.SetToolTip(TuneButton, _session.IsTuning
            ? Loc.S("tune.helpStop")
            : reason ?? _session.TuneMessage ?? Loc.F("tune.help", RigSession.TuneTimeoutSeconds));
    }
}
