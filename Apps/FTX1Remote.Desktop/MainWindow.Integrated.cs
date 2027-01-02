using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The Integrated View: one of the operator's own SDRs receives and the radio transmits. Its
/// button is there only while the settings have such an SDR.
public partial class MainWindow
{
    private IntegratedWindow? _integrated;

    internal IntegratedWindow? Integrated => _integrated;

    private void InitIntegrated()
    {
        IntegratedButton.Click += (_, _) => ShowIntegrated();
        ShowIntegratedButton();
    }

    private void ShowIntegratedButton() => IntegratedButton.IsVisible = _settings.Sdr.HasOwnKiwi || _settings.Sdr.HasOwnRtl;

    private void ShowIntegrated()
    {
        if (_integrated is null)
        {
            var model = new IntegratedModel(_session, MakeSdr("integrated", lockedRigLink: true), _settings.Sdr, _settings.Integrated, SaveSoon);
            _integrated = new IntegratedWindow(model, _session, _settings, _audio, MakeMenuHost(), new IntegratedActions
            {
                Press = PressFromIntegrated,
                Release = () => ReleasePtt(_integrated),
                SetTransmitEnabled = on => TransmitButton.IsChecked = on,
                ShowSettings = ShowSdrSettings,
                ShowRecordings = ShowRecordings,
                PauseChanged = PauseChanged,
            });
            _integrated.Closed += (_, _) =>
            {
                ReleasePtt(_integrated);
                _integrated = null;
                _session.Menu.ReadsTransmitSettings = false;
                ShowScope();
            };
            _session.Menu.ReadsTransmitSettings = true;
            if (_session.Client is { } client)
            {
                _ = _session.Menu.RefreshFromRigAsync(client);
            }
            _integrated.Show(this);
            ShowScope();
        }
        _integrated.Activate();
    }

    /// Never over a transmission that isn't this one: its end would unkey that too, and
    /// the space bar is pressed by mistake easily.
    private void PressFromIntegrated()
    {
        if (_session.State.Ptt && !_voice.IsActive)
        {
            Say(Loc.S("digiLink.alreadyTransmitting"));
        }
        else if (_session.TransmitBlockReason(TransmitAction.PttOn) is { } reason)
        {
            Say(reason);
        }
        else
        {
            _ = PressPttAsync(_integrated!);
        }
    }

    /// The SDR's settings changed.
    private void IntegratedSettingsChanged()
    {
        ShowIntegratedButton();
        if (!IntegratedButton.IsVisible)
        {
            _integrated?.Close();
        }
        else if (_integrated is { } window)
        {
            window.Model.Sdr.ReloadSettings();
            window.Model.OnSettingsChanged();
        }
    }
}
