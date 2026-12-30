using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1Remote.Desktop.Audio;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The radio's receive audio: volume, squelch and mute for each side, the output
/// device, and which channel is whose.
public partial class MainWindow
{
    private RigAudio _audio = null!;
    private ChannelAudioView _mainAudioView = null!;
    private ChannelAudioView _subAudioView = null!;
    /// Saves once a slider has rested.
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _listingOutputs;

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

        ListOutputs();
        OutputBox.DropDownOpened += (_, _) => ListOutputs();
        OutputBox.SelectionChanged += (_, _) =>
        {
            if (!_listingOutputs && OutputBox.SelectedItem is AudioDevice device)
            {
                (_settings.OutputDevice, _settings.OutputDeviceName) = (device.Id, device.Name);
                _settings.Save();
                _audio.RestartOutput();
            }
        };

        AudioSwapButton.Click += (_, _) => _session.SwapTracker.Toggle();
        _session.SwapTracker.Changed += _ => ShowAudioSwap();
        ShowAudioSwap();
        ShowAudio();
    }

    /// The system default, the outputs there are, and the chosen one even if it is
    /// unplugged: it is used again once it is back.
    private void ListOutputs()
    {
        var devices = new List<AudioDevice> { new(IAudioOutput.SystemDefault, Loc.S("desktopAudio.systemDefault")) };
        devices.AddRange(_audio.OutputDevices());
        if (devices.All(d => d.Id != _settings.OutputDevice))
        {
            devices.Add(new AudioDevice(_settings.OutputDevice, _settings.OutputDeviceName));
        }
        _listingOutputs = true;
        OutputBox.ItemsSource = devices;
        OutputBox.SelectedItem = devices.First(d => d.Id == _settings.OutputDevice);
        _listingOutputs = false;
    }

    private void AudioSettingChanged()
    {
        _audio.ApplySettings();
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
                _audio.Start(_connection.Host);
                break;
            case RigConnectionState.Disconnected:
                await _audio.StopAsync();
                break;
        }
    }

    private void ShowAudioSwap()
    {
        var swapped = _session.SwapTracker.Swapped;
        AudioSwapButton.IsChecked = swapped;
        ToolTip.SetTip(AudioSwapButton, Loc.S(swapped ? "mainWindow.audioChannelsAreSwapped" : "mainWindow.swapWhichAudioChannel"));
    }

    private void ShowAudio()
    {
        var streaming = _audio.IsStreaming;
        _mainAudioView.ShowSquelch(streaming && _audio.Main.IsSquelchOpen);
        _subAudioView.ShowSquelch(streaming && _audio.Sub.IsSquelchOpen);
        var (text, good) = _audio.Describe();
        AudioStateText.Text = text;
        AudioStateText.Foreground = good ? Brushes.Green : Brushes.OrangeRed;
        AudioLabel.IsVisible = text.Length > 0;
    }
}
