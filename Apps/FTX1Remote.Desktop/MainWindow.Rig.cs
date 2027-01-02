using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The boxes, meters and controls for receiving. Draws what the session says
/// and calls it; the rules are Core's.
public partial class MainWindow
{
    private static readonly int[] QuickSplitOffsetsKHz = [1, 2, 3, 5, 10, -1, -5];

    private VfoBoxView _mainBox = null!;
    private VfoBoxView _subBox = null!;
    private SMeter _mainMeter = null!;
    private SMeter _subMeter = null!;
    /// Sends the power once the slider has rested, not at every pixel.
    private readonly DispatcherTimer _powerTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool _powerPressed;
    /// Set while a control is filled in from the radio, so it isn't sent back.
    private bool _showing;

    private void InitRig()
    {
        _mainBox = new VfoBoxView(_session, _settings, sub: false, Say);
        _subBox = new VfoBoxView(_session, _settings, sub: true, Say);
        MainBoxHost.Children.Add(_mainBox);
        SubBoxHost.Children.Add(_subBox);
        _mainMeter = new SMeter(sub: false, _settings.MainMeter, selection =>
        {
            _settings.MainMeter = selection;
            _settings.Save();
        });
        _subMeter = new SMeter(sub: true, _settings.SubMeter, selection =>
        {
            _settings.SubMeter = selection;
            _settings.Save();
        });
        MainMeterHost.Children.Add(_mainMeter);
        SubMeterHost.Children.Add(_subMeter);

        BandBox.ItemsSource = BandPlan.All.Select(band => band.Name).ToArray();
        BandBox.SelectionChanged += async (_, _) =>
        {
            if (!_showing && BandBox.SelectedItem is string name && BandPlan.BandNamed(name) is { } band)
            {
                await _session.SetBandAsync(band);
            }
        };

        VfoMemoryButton.Click += (_, _) =>
        {
            // The click flipped it; what it shows is the radio's.
            ShowControls();
            VfoMemoryMenu().ShowAt(VfoMemoryButton);
        };
        TxSideButton.Click += async (_, _) => await _session.SetTxSideAsync(_session.TxSideSub != true);
        SplitButton.Click += async (_, _) =>
        {
            var on = _session.SplitOn != true;
            ShowControls();
            await _session.SetSplitAsync(on);
        };
        var quickSplit = new MenuFlyout { Placement = PlacementMode.Bottom };
        foreach (var kHz in QuickSplitOffsetsKHz)
        {
            var item = new MenuItem
            {
                Header = kHz > 0 ? Loc.F("mainWindow.quickSplitUp", kHz) : Loc.F("mainWindow.quickSplitDown", -kHz),
            };
            item.Click += async (_, _) => await _session.QuickSplitAsync(kHz * 1000);
            quickSplit.Items.Add(item);
        }
        QuickSplitButton.Flyout = quickSplit;
        SwapButton.Click += async (_, _) => await _session.SwapVfoAsync();

        InitPower();
        _session.Changed += OnRigChanged;
        _session.Message += Say;
        _session.SwapTracker.Changed += _ =>
        {
            _settings.AudioChannelsSwapped = _session.SwapTracker.Swapped;
            _settings.Save();
        };
        ShowRig();
        ShowPower();
    }

    private void Say(string message)
    {
        MessageText.Text = message;
        MessageText.IsVisible = message.Length > 0;
        _integrated?.Say(message);
    }

    private void OnRigChanged(RigChange change)
    {
        switch (change)
        {
            case RigChange.MainFrequency:
                _mainBox.Refresh();
                ShowBand();
                break;
            case RigChange.SubFrequency:
                _subBox.Refresh();
                break;
            case RigChange.Power:
                ShowPower();
                break;
            case RigChange.Meters:
                ShowMeters();
                break;
            case RigChange.PollDone:
                ShowStatus();   // the TUNE and message lamps are read with the meters
                _filter?.Refresh();
                break;
            case RigChange.PowerMeter or RigChange.Filter:
                break;
            case RigChange.Session:
                ShowRig();
                ShowPower();
                ShowMeters();
                break;
            default:
                // Modes, memory, scan, split, sides, clarifier, link: each changes
                // more than one thing on screen. Values that stay the same
                // aren't drawn again.
                ShowRig();
                break;
        }
    }

    private void ShowRig()
    {
        _mainBox.Refresh();
        _subBox.Refresh();
        ShowBand();
        ShowControls();
        ShowMemory();
        _deepSettings?.Refresh();
        ShowTransmit();
        ShowStatus();
        _filter?.Refresh();   // made after the first drawing
    }

    private void ShowControls()
    {
        var state = _session.State;
        var usable = _session.IsConnected && !_session.LinkLost && !_session.RigSilent;
        VfoMemoryButton.IsEnabled = TxSideButton.IsEnabled = SwapButton.IsEnabled = usable;
        VfoMemoryButton.IsChecked = state.VfoMemoryRaw is not (null or 0) || state.SubVfoMemoryRaw is not (null or 0);
        TxSideButton.Content = _session.TxSideSub == true ? "TX:SUB" : "TX:MAIN";
        SplitButton.IsChecked = _session.SplitOn == true;
        SplitButton.IsEnabled = usable && _session.CanChangeSplit;
        QuickSplitButton.IsEnabled = usable && _session.CanQuickSplit;
        BandBox.IsEnabled = VfoBox.CanTune(_session, sub: false);
        PowerSlider.IsEnabled = PowerDownButton.IsEnabled = PowerUpButton.IsEnabled = usable && state.PowerLevel is not null;
    }

    /// The menu items' names are radio terms, the same in every language.
    internal MenuFlyout VfoMemoryMenu()
    {
        var state = _session.State;
        var menu = new MenuFlyout { Placement = PlacementMode.Bottom };
        var subInVfo = state.SubVfoMemoryRaw == 0;
        var mainInVfo = state.InVfoMode;
        var sub = new MenuItem { Header = $"SUB → {(subInVfo ? "MEM" : "VFO")}", IsEnabled = _session.CanChangeSubVfoMemoryMode };
        sub.Click += async (_, _) => await _session.SetSubVfoMemoryModeAsync(subInVfo);
        var main = new MenuItem { Header = $"MAIN → {(mainInVfo ? "MEM" : "VFO")}", IsEnabled = state.VfoMemoryRaw is not null };
        main.Click += async (_, _) => await _session.SetVfoMemoryModeAsync(mainInVfo);
        menu.Items.Add(sub);
        menu.Items.Add(main);
        return menu;
    }

    private void ShowBand()
    {
        _showing = true;
        BandBox.SelectedItem = _session.ShownFrequencyHz(sub: false) is { } hz ? BandPlan.BandContaining(hz)?.Name : null;
        _showing = false;
    }

    private void ShowMeters()
    {
        var state = _session.State;
        var live = _session.IsConnected;
        _mainMeter.Update(live ? state.SmeterDb : null, _session.MeterReadings,
            live && state.Ptt && VfoBox.For(_session, sub: false).Transmits);
        _subMeter.Update(live ? state.SubSmeterDb : null, _session.MeterReadings,
            live && state.Ptt && VfoBox.For(_session, sub: true).Transmits);
    }

    // RF power

    /// The operator has the slider: what the poll reads must not move it.
    private bool EditingPower => _powerPressed || _powerTimer.IsEnabled;

    private void InitPower()
    {
        _session.Options.HoldsPower = () => EditingPower;
        _powerTimer.Tick += async (_, _) =>
        {
            if (_powerPressed)
            {
                return;   // sent once it is let go
            }
            _powerTimer.Stop();
            await _session.SetPowerLevelAsync(PowerSlider.Value / 100);
        };
        PowerSlider.ValueChanged += (_, _) =>
        {
            if (_showing)
            {
                return;
            }
            PowerText.Text = $"{PowerSlider.Value:0} W";
            _powerTimer.Stop();
            _powerTimer.Start();
        };
        PowerSlider.AddHandler(PointerPressedEvent, (_, _) => _powerPressed = true, RoutingStrategies.Tunnel);
        PowerSlider.AddHandler(PointerReleasedEvent, (_, _) => _powerPressed = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        PowerSlider.AddHandler(PointerCaptureLostEvent, (_, _) => _powerPressed = false, handledEventsToo: true);
        PowerDownButton.Click += (_, _) => PowerSlider.Value--;
        PowerUpButton.Click += (_, _) => PowerSlider.Value++;
    }

    private void ShowPower()
    {
        if (!_session.IsConnected)
        {
            _powerTimer.Stop();
        }
        if (EditingPower)
        {
            return;
        }
        var level = _session.IsConnected ? _session.State.PowerLevel : null;
        _showing = true;
        PowerSlider.Value = (level ?? 0) * 100;
        _showing = false;
        PowerText.Text = level is { } known ? $"{known * 100:0} W" : "—";
        ShowControls();
    }
}
