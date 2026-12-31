using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;
using Microsoft.UI.Xaml.Controls;

namespace FTX1RemoteWindows;

/// Settings → APRS → Transmit: what beacons and messages carry and how they
/// go out (the Mac's APRSTransmitSettingsSection). Applies on Save like every
/// other tab here.
public sealed partial class SettingsDialog
{
    private bool _aprsTxLoading;

    private void InitAprsTx()
    {
        _aprsTxLoading = true;
        var data = AppSettings.AprsTx;
        AprsTxEnabledCheckBox.IsChecked = data.Enabled;

        AprsTxSsidComboBox.Items.Clear();
        for (var ssid = 0; ssid <= 15; ssid++)
        {
            AprsTxSsidComboBox.Items.Add(ssid == 0 ? Loc.S("settings.aprsTransmit.ssidNone") : $"-{ssid}");
        }
        AprsTxSsidComboBox.SelectedIndex = AprsTransmitSettings.Ssid;

        AprsTxLatitudeBox.Text = AprsTexts.Coordinate(data.Latitude);
        AprsTxLongitudeBox.Text = AprsTexts.Coordinate(data.Longitude);

        AprsTxAmbiguityComboBox.Items.Clear();
        foreach (var key in AprsTexts.AmbiguityKeys)
        {
            AprsTxAmbiguityComboBox.Items.Add(Loc.S(key));
        }
        AprsTxAmbiguityComboBox.SelectedIndex = AprsTransmitSettings.Ambiguity;

        AprsTxSymbolBox.Text = AprsTransmitSettings.Symbol;
        AprsTxSymbolPresetComboBox.Items.Clear();
        foreach (var (code, nameKey) in AprsTexts.Symbols)
        {
            AprsTxSymbolPresetComboBox.Items.Add($"{Loc.S(nameKey)}  {code}");
        }
        AprsTxSymbolPresetComboBox.SelectedIndex = -1;

        AprsTxCommentBox.Text = AprsTransmitSettings.Comment;
        AprsTxPathBox.Text = AprsTransmitSettings.Path;

        AprsTxBeaconComboBox.Items.Clear();
        foreach (var minutes in AprsTransmitSettings.BeaconChoices)
        {
            AprsTxBeaconComboBox.Items.Add(minutes == 0
                ? Loc.S("settings.aprsTransmit.beaconOff")
                : Loc.P("settings.aprsTransmit.minutes", minutes));
        }
        var beaconIndex = Array.IndexOf(AprsTransmitSettings.BeaconChoices, AprsTransmitSettings.BeaconMinutes);
        AprsTxBeaconComboBox.SelectedIndex = Math.Max(0, beaconIndex);

        AprsTxAutoAckCheckBox.IsChecked = AprsTransmitSettings.AutoAck;
        AprsTxLevelSlider.Value = AprsTransmitSettings.LevelDb;
        UpdateAprsTxLevelHeader();
        AprsTxDelayBox.Value = AprsTransmitSettings.TxDelayMs;
        _aprsTxLoading = false;
        UpdateAprsTxSentAs();
    }

    private void AprsTxSsidComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_aprsTxLoading)
        {
            UpdateAprsTxSentAs();
        }
    }

    private void AprsTxSymbolPresetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_aprsTxLoading && AprsTxSymbolPresetComboBox.SelectedIndex is >= 0 and var index)
        {
            AprsTxSymbolBox.Text = AprsTexts.Symbols[index].Code;
        }
    }

    private void AprsTxLevelSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        UpdateAprsTxLevelHeader();
    }

    private void UpdateAprsTxLevelHeader() =>
        AprsTxLevelSlider.Header = Loc.F("settings.aprsTransmit.levelDb", (int)AprsTxLevelSlider.Value);

    /// "N0CALL-5" from the Station tab's callsign and the SSID chosen here,
    /// or the reminder to set a callsign.
    private void UpdateAprsTxSentAs()
    {
        var call = AprsTransmitSettings.SourceCallFor(CallsignBox.Text, Math.Max(0, AprsTxSsidComboBox.SelectedIndex));
        AprsTxSentAsText.Text = call ?? Loc.S("settings.aprsTransmit.needCallsign");
    }

    /// Why the Transmit section can't be saved, null when it can.
    private string? AprsTxProblem()
    {
        if (AprsTexts.ParseCoordinate(AprsTxLatitudeBox.Text, 90, out _) is false)
        {
            return Loc.S("settings.aprsTransmit.badCoordinate");
        }
        if (AprsTexts.ParseCoordinate(AprsTxLongitudeBox.Text, 180, out _) is false)
        {
            return Loc.S("settings.aprsTransmit.badCoordinate");
        }
        if (!AprsTexts.IsSymbol(AprsTxSymbolBox.Text))
        {
            return Loc.S("aprsMessaging.badSymbol");
        }
        if (Ax25Encoder.ParsePath(AprsTxPathBox.Text) is null)
        {
            return Loc.S("aprsTransmit.badPath");
        }
        return null;
    }

    private void SaveAprsTx()
    {
        var data = AppSettings.AprsTx;
        data.Enabled = AprsTxEnabledCheckBox.IsChecked == true;
        data.Ssid = Math.Max(0, AprsTxSsidComboBox.SelectedIndex);
        AprsTexts.ParseCoordinate(AprsTxLatitudeBox.Text, 90, out var latitude);
        AprsTexts.ParseCoordinate(AprsTxLongitudeBox.Text, 180, out var longitude);
        data.Latitude = latitude;
        data.Longitude = longitude;
        data.Ambiguity = Math.Max(0, AprsTxAmbiguityComboBox.SelectedIndex);
        data.Symbol = AprsTxSymbolBox.Text;
        data.Comment = AprsOutgoing.Sanitized(AprsTxCommentBox.Text);
        data.Path = AprsTxPathBox.Text.Trim();
        data.BeaconMinutes = AprsTransmitSettings.BeaconChoices[Math.Max(0, AprsTxBeaconComboBox.SelectedIndex)];
        data.AutoAck = AprsTxAutoAckCheckBox.IsChecked == true;
        data.LevelDb = AprsTxLevelSlider.Value;
        data.TxDelayMs = double.IsNaN(AprsTxDelayBox.Value)
            ? AprsTransmitSettings.DefaultTxDelayMs
            : (int)Math.Clamp(Math.Round(AprsTxDelayBox.Value), AprsTransmitSettings.MinTxDelayMs, AprsTransmitSettings.MaxTxDelayMs);
        AppSettings.SaveAprsTx();
    }
}
