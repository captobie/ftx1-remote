using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1Remote.Desktop.Audio;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1Remote.Desktop;

/// The radio's receive audio: volume, squelch and mute for each side, and
/// which channel is whose.
public partial class MainWindow
{
    private RigAudio _audio = null!;
    private ChannelAudioView _mainAudioView = null!;
    private ChannelAudioView _subAudioView = null!;
    /// Saves once a slider or the SDR's tuning has rested.
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    internal RigAudio Audio => _audio;

    private void InitAudio(IAudioOutput output, int port)
    {
        _audio = new RigAudio(_settings, _session.SwapTracker, output, port);
        _audio.Changed += ShowAudio;
        _saveTimer.Tick += (_, _) => SaveAudio();
        _mainAudioView = new ChannelAudioView(sub: false, _settings.MainAudio, AudioSettingChanged);
        _subAudioView = new ChannelAudioView(sub: true, _settings.SubAudio, AudioSettingChanged);
        MainAudioHost.Children.Add(_mainAudioView);
        SubAudioHost.Children.Add(_subAudioView);

        AudioSwapButton.Click += (_, _) =>
        {
            _session.ToggleAudioSwap();
            ShowAudioSwap();   // the click flipped the button
        };
        _session.SwapTracker.Changed += _ => ShowAudioSwap();
        ShowAudioSwap();
        ShowAudio();
        _session.Changed += change =>
        {
            if (change is RigChange.Modes or RigChange.Session)
            {
                ApplySquelchModes();
            }
            if (change is RigChange.AudioSwap or RigChange.Session)
            {
                ShowAudioSwap();
            }
        };
    }

    /// In the other modes the squelch is open and its slider greyed.
    private void ApplySquelchModes()
    {
        _mainAudioView.Squelch.IsEnabled = _audio.Main.SquelchApplies = _session.State.SquelchApplies(sub: false);
        _subAudioView.Squelch.IsEnabled = _audio.Sub.SquelchApplies = _session.State.SquelchApplies(sub: true);
    }

    private void AudioSettingChanged()
    {
        _audio.ApplySettings();
        SaveSoon();
    }

    private void SaveSoon()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveAudio()
    {
        if (_saveTimer.IsEnabled)
        {
            _saveTimer.Stop();
            _settings.Save();
        }
    }

    /// The audio runs from the first connection until Disconnect; while the radio's
    /// link is being restored it goes on, on a connection of its own.
    private async void FollowConnection()
    {
        switch (_connection.State)
        {
            case RigConnectionState.Connected:
                if (_isLocal)
                {
                    _audio.Start(_local.OpenReceiveAudio);
                }
                else if (_session.Hub is { } hub)
                {
                    // It has the channels the right way round already.
                    _audio.Start(samples => new HubAudioSource(hub, samples), swaps: false);
                }
                else
                {
                    _audio.Start(_connection.Host);
                }
                break;
            case RigConnectionState.Disconnected:
                StopRecording();
                await _audio.StopAsync();
                _freeDv.AudioStopped();
                ShowScope();
                break;
        }
    }

    private void ShowAudioSwap()
    {
        var swapped = _session.AudioSwapped == true;
        AudioSwapButton.IsChecked = swapped;
        AudioSwapButton.IsEnabled = _session.AudioSwapped is not null;
        ToolTip.SetTip(AudioSwapButton, Loc.S(swapped ? "mainWindow.audioChannelsAreSwapped" : "mainWindow.swapWhichAudioChannel"));
    }

    private void ShowAudio()
    {
        var streaming = _audio.IsStreaming;
        _scope?.ShowStreaming(streaming);
        _mainAudioView.ShowSquelch(streaming && _audio.Main.IsSquelchOpen);
        _subAudioView.ShowSquelch(streaming && _audio.Sub.IsSquelchOpen);
        var (text, good) = _audio.Describe();
        AudioStateText.Text = text;
        AudioStateText.Foreground = good ? Brushes.Green : Brushes.OrangeRed;
        AudioLabel.IsVisible = text.Length > 0;
    }
}
