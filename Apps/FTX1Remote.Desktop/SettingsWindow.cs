using Avalonia.Controls;
using Avalonia.Media;
using FTX1Remote.Desktop.Appearance;
using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.DxCluster;

namespace FTX1Remote.Desktop;

public enum SettingsChange { Connection, Output, SquelchTail, License, Polling, Theme, Hotspot, Station, Aprs, Sdr, DxCluster }

/// What isn't needed while operating. Everything applies at once and is saved.
public sealed class SettingsWindow : Window
{
    private readonly DesktopSettings _settings;
    private readonly Action<SettingsChange> _changed;
    private readonly Control _hotspotHeader;
    private readonly Control _aprsHeader;
    private readonly Control _sdrHeader;
    private bool _listing;

    internal ComboBox ConnectionBox { get; } = new() { ItemsSource = new[] { Loc.S("desktopSettings.connectionRemote"), Loc.S("desktopSettings.connectionLocal"), Loc.S("desktopSettings.connectionHub") } };
    internal ComboBox RadioPortBox { get; } = FormPanel.Names();
    internal ComboBox BaudRateBox { get; } = new() { ItemsSource = DesktopSettings.BaudRates };
    internal ComboBox OutputBox { get; } = FormPanel.Names();
    internal ComboBox MicrophoneBox { get; } = FormPanel.Names();
    internal Slider SquelchTail { get; } = new() { Minimum = 0.3, Maximum = 5, SmallChange = 0.1, LargeChange = 0.5, TickFrequency = 0.1, IsSnapToTickEnabled = true };
    internal LicenseForm License { get; }
    internal ComboBox ThemeBox { get; } = new();
    internal ComboBox DigitFontBox { get; } = new();
    internal ComboBox DigitColorBox { get; } = new();
    internal ComboBox MeterStyleBox { get; } = new();
    internal CheckBox PauseWaterfall { get; } = new() { Content = new TextBlock { Text = Loc.S("localSdr.pauseWaterfallOnTx"), TextWrapping = TextWrapping.Wrap } };
    internal TextBox Callsign { get; } = new() { PlaceholderText = Loc.S("settings.eGW1AW"), MaxLength = 12 };
    internal TextBox GridSquare { get; } = new() { PlaceholderText = Loc.S("settings.eGFN31pr"), MaxLength = 8 };
    internal TextBlock StationError { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed, IsVisible = false };
    internal LogbookForm LogbookForm { get; }
    internal AprsForm AprsForm { get; }
    internal List<TextBox> HomeBoxes { get; } = [];
    internal TextBlock HomeError { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed, IsVisible = false };
    internal TextBox HotspotHost { get; } = new() { PlaceholderText = "wpsd" };
    internal CheckBox HotspotCaller { get; } = new() { Content = new TextBlock { Text = Loc.S("settings.showReceivedCallsignVia"), TextWrapping = TextWrapping.Wrap } };
    internal TextBox HotspotUser { get; } = new() { PlaceholderText = DesktopSettings.DefaultHotspotUser };
    internal TextBox HotspotPassword { get; } = new() { PasswordChar = '•', RevealPassword = false };
    internal TextBlock HotspotError { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed, IsVisible = false };
    internal TextBox KiwiHost { get; } = new() { PlaceholderText = "kiwisdr.local:8073" };
    internal TextBox KiwiPassword { get; } = new() { PasswordChar = '•', RevealPassword = false };
    internal TextBlock KiwiError { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed, IsVisible = false };
    internal TextBox RtlHost { get; } = new() { PlaceholderText = "raspberrypi:1234" };
    internal TextBlock RtlError { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed, IsVisible = false };
    internal NumericUpDown RtlPpm { get; } = FormPanel.Number(LocalSdrModel.RtlPpmRange.Min, LocalSdrModel.RtlPpmRange.Max, 1);
    internal TextBox DxCluster { get; } = new() { PlaceholderText = DxSpotStore.DefaultHost };
    internal TextBlock DxClusterError { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed, IsVisible = false };
    internal NumericUpDown PollInterval { get; } = FormPanel.Number(DesktopSettings.MinPollMs, DesktopSettings.MaxPollMs, 100);
    internal NumericUpDown SlowPollEvery { get; } = FormPanel.Number(1, DesktopSettings.MaxSlowPollEvery, 1);

    public SettingsWindow(DesktopSettings settings, Func<IReadOnlyList<AudioDevice>> outputs, Func<IReadOnlyList<AudioDevice>> microphones,
        Action<SettingsChange> changed, Logbook logbook, Func<Task> clearAprsHistory, Func<long?> transmitterHz)
    {
        _settings = settings;
        _changed = changed;
        Title = Loc.S("settings.settings");
        Width = 560;
        Height = 680;
        MinWidth = 420;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);

        var form = new FormPanel();
        form.Header("settings.connection");
        form.Row("settings.connection", ConnectionBox);
        Control[] local = [form.Row("desktopSettings.radioPort", RadioPortBox), form.Row("settings.baudRate", BaudRateBox)];
        form.Note("desktopSettings.connectionHelp");
        InitConnection(local);
        form.Header("settings.audio");
        form.Row("settings.outputDevice", OutputBox);
        form.Row("voicePtt.microphone", MicrophoneBox);
        var tail = new TextBlock { Width = 44, TextAlignment = TextAlignment.Right };
        form.Row("settings.squelchTail", SquelchTail, tail);
        form.Note("desktopSettings.squelchTailHelp");
        form.Header("settings.station");
        form.Row("settings.callsign", Callsign);
        form.Row("settings.gridSquare", GridSquare);
        form.Children.Add(StationError);
        form.Note("desktopSettings.stationHelp");
        InitStation();
        form.Header("settings.logbook");
        form.Children.Add(LogbookForm = new LogbookForm(settings, logbook, WhenDone));
        _aprsHeader = form.HeaderText("APRS");
        form.Children.Add(AprsForm = new AprsForm(settings, () => changed(SettingsChange.Aprs), clearAprsHistory, WhenDone));
        form.Header("settings.license");
        form.Children.Add(License = new LicenseForm(settings, () => changed(SettingsChange.License), WhenDone, transmitterHz));
        form.Header("settings.appearance");
        form.Row("settings.theme", ThemeBox);
        form.Row("settings.vFODigits", DigitFontBox);
        form.Row("settings.vFODigitColor", DigitColorBox);
        form.Row("settings.sMeter", MeterStyleBox);
        form.Children.Add(PauseWaterfall);
        PauseWaterfall.IsChecked = settings.PausesWaterfallOnTransmit;
        PauseWaterfall.IsCheckedChanged += (_, _) =>
        {
            if (settings.PausesWaterfallOnTransmit != (PauseWaterfall.IsChecked == true))
            {
                settings.PausesWaterfallOnTransmit = PauseWaterfall.IsChecked == true;
                Apply(SettingsChange.Sdr);
            }
        };
        form.Header("settings.homeFreq");
        foreach (var band in HomeBand.All)
        {
            form.LabelledRow(band.Name, HomeBox(band), "MHz");
        }
        form.Children.Add(HomeError);
        _hotspotHeader = form.Header("settings.wPSDHotspot");
        form.Row("settings.hotspotAddress", HotspotHost);
        form.Children.Add(HotspotError);
        form.Children.Add(HotspotCaller);
        form.Note("settings.whileAVFOIs");
        form.Row("settings.devices.wpsdAdminUser", HotspotUser);
        form.Row("settings.devices.wpsdAdminPassword", HotspotPassword);
        form.Note("desktopSettings.hotspotAdminHelp");
        InitHotspot();
        _sdrHeader = form.HeaderText("SDR");
        form.Row("settings.myKiwiSDRAddress", KiwiHost);
        form.Row("settings.myKiwiSDRPassword", KiwiPassword);
        form.Children.Add(KiwiError);
        form.Note("desktopSettings.kiwiHelp");
        form.Row("settings.devices.rtlAddress", RtlHost);
        form.Children.Add(RtlError);
        form.Row("settings.devices.rtlPPM", RtlPpm);
        form.Note("desktopSettings.rtlHelp");
        form.Row("settings.dxCluster", DxCluster);
        form.Children.Add(DxClusterError);
        form.Note("settings.dxClusterHelp");
        InitKiwi();
        InitRtlAndCluster();
        form.Header("settings.polling");
        form.Row("settings.vFOMetersIntervalMs", PollInterval);
        form.Row("settings.menuSettingsReadEvery", SlowPollEvery);
        form.Note("settings.aShorterIntervalUpdates");
        Content = new ScrollViewer { Content = form };

        List(OutputBox, outputs, () => new(settings.OutputDevice, settings.OutputDeviceName), device =>
        {
            (settings.OutputDevice, settings.OutputDeviceName) = (device.Id, device.Name);
            Apply(SettingsChange.Output);
        });
        // The microphone is read at the next press of PTT.
        List(MicrophoneBox, microphones, () => new(settings.MicrophoneDevice, settings.MicrophoneDeviceName), device =>
        {
            (settings.MicrophoneDevice, settings.MicrophoneDeviceName) = (device.Id, device.Name);
            settings.Save();
        });

        SquelchTail.Value = settings.SquelchTailSeconds;
        ShowTail();
        SquelchTail.ValueChanged += (_, e) =>
        {
            settings.SquelchTailSeconds = Math.Round(e.NewValue, 1);
            ShowTail();
            Apply(SettingsChange.SquelchTail);
        };
        void ShowTail() => tail.Text = $"{settings.SquelchTailSeconds:0.0} s";

        Names(ThemeBox, ThemePresets.Names, ThemePresets.DisplayName, settings.ThemeName, name => settings.ThemeName = name);
        Names(DigitFontBox, [null, .. Enum.GetValues<DigitFont>()], font => font?.DisplayName() ?? Loc.S("settings.themeDefault"),
            settings.DigitFont, font => settings.DigitFont = font);
        Names(DigitColorBox, [null, .. Enum.GetValues<ButtonValueColor>()], color => color?.DisplayName() ?? Loc.S("settings.themeDefault"),
            settings.DigitColor, color => settings.DigitColor = color);
        Names(MeterStyleBox, Enum.GetValues<SMeterStyle>(), style => style.DisplayName(), settings.MeterStyle, style => settings.MeterStyle = style);

        OnNumber(PollInterval, settings.PollIntervalMs, value => settings.PollIntervalMs = value);
        OnNumber(SlowPollEvery, settings.SlowPollEvery, value => settings.SlowPollEvery = value);
    }

    private void Names<T>(ComboBox box, IReadOnlyList<T> choices, Func<T, string> name, T chosen, Action<T> choose)
    {
        box.ItemsSource = choices.Select(name).ToArray();
        box.SelectedIndex = Math.Max(0, choices.ToList().IndexOf(chosen));
        box.SelectionChanged += (_, _) =>
        {
            choose(choices[Math.Max(0, box.SelectedIndex)]);
            Apply(SettingsChange.Theme);
        };
    }

    private void InitConnection(Control[] local)
    {
        ConnectionBox.SelectedIndex = (int)_settings.Connection;
        ShowLocal();
        ConnectionBox.SelectionChanged += (_, _) =>
        {
            _settings.Connection = (RadioConnection)Math.Max(0, ConnectionBox.SelectedIndex);
            ShowLocal();
            Apply(SettingsChange.Connection);
        };
        List(RadioPortBox, () => [.. RadioPorts.Cat().Select(port => new AudioDevice(port, Path.GetFileName(port)))],
            () => new(_settings.RadioPort, Path.GetFileName(_settings.RadioPort)), port =>
            {
                _settings.RadioPort = port.Id;
                Apply(SettingsChange.Connection);
            }, "desktopSettings.automatic");
        BaudRateBox.SelectedItem = _settings.BaudRate;
        BaudRateBox.SelectionChanged += (_, _) =>
        {
            _settings.BaudRate = BaudRateBox.SelectedItem as int? ?? DesktopSettings.DefaultBaudRate;
            Apply(SettingsChange.Connection);
        };

        void ShowLocal()
        {
            foreach (var row in local)
            {
                row.IsVisible = _settings.Connection == RadioConnection.Local;
            }
        }
    }

    private void InitStation()
    {
        Callsign.Text = _settings.Callsign;
        GridSquare.Text = _settings.GridSquare;
        WhenDone(Callsign, () =>
        {
            var call = Callsign.Text = (Callsign.Text ?? "").Trim().ToUpperInvariant();
            if (call != _settings.Callsign)
            {
                _settings.Callsign = call;
                Apply(SettingsChange.Station);
            }
        });
        WhenDone(GridSquare, () =>
        {
            var grid = (GridSquare.Text ?? "").Trim();
            var usable = grid.Length == 0 || Maidenhead.Coordinates(grid) is not null;
            StationError.Text = usable ? null : Loc.F("settings.xIsntAMaidenheadGrid", grid);
            StationError.IsVisible = !usable;
            if (usable && grid != _settings.GridSquare)
            {
                _settings.GridSquare = grid;
                Apply(SettingsChange.Station);
            }
            GridSquare.Text = _settings.GridSquare;
        });
    }

    /// For the control panel's "Settings…".
    public void ShowHotspot() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        // To the section's end first, so its head ends up at the top.
        PollInterval.BringIntoView();
        _hotspotHeader.BringIntoView();
        (HotspotHost.Text?.Length > 0 ? HotspotPassword : HotspotHost).Focus();
    }, Avalonia.Threading.DispatcherPriority.Background);

    /// For the APRS windows' "Settings…".
    public void ShowAprs() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        PollInterval.BringIntoView();
        _aprsHeader.BringIntoView();
        AprsForm.Decode.Focus();
    }, Avalonia.Threading.DispatcherPriority.Background);

    private void InitHotspot()
    {
        HotspotHost.Text = _settings.HotspotHost;
        HotspotUser.Text = _settings.HotspotUser;
        HotspotCaller.IsChecked = _settings.ShowsHotspotCaller;
        HotspotCaller.IsCheckedChanged += (_, _) =>
        {
            _settings.ShowsHotspotCaller = HotspotCaller.IsChecked == true;
            Apply(SettingsChange.Hotspot);
        };
        WhenDone(HotspotHost, () =>
        {
            var text = HotspotHost.Text ?? "";
            var host = WpsdControlClient.NormalizeHost(text);
            var usable = host.Length == 0 || (host.IndexOfAny(['/', '@', '?', '#', ' ']) < 0 && Uri.TryCreate($"http://{host}/", UriKind.Absolute, out _));
            ShowHotspotError(usable ? null : Loc.F("settings.xIsntAHostName", text.Trim()));
            if (usable && host != _settings.HotspotHost)
            {
                _settings.HotspotHost = host;
                Apply(SettingsChange.Hotspot);
            }
            HotspotHost.Text = _settings.HotspotHost;
        });
        WhenDone(HotspotUser, () =>
        {
            var user = HotspotUser.Text = (HotspotUser.Text ?? "").Trim();
            if (user != _settings.HotspotUser)
            {
                _settings.HotspotUser = user;
                Apply(SettingsChange.Hotspot);
            }
        });
        PasswordField(HotspotPassword, _settings.HotspotPassword, ShowHotspotError, SettingsChange.Hotspot);

        void ShowHotspotError(string? text) => (HotspotError.Text, HotspotError.IsVisible) = (text, text is not null);
    }

    /// For the SDR window's "Settings…".
    public void ShowSdr() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        PollInterval.BringIntoView();
        _sdrHeader.BringIntoView();
        (KiwiHost.Text?.Length > 0 ? KiwiPassword : KiwiHost).Focus();
    }, Avalonia.Threading.DispatcherPriority.Background);

    private void InitKiwi()
    {
        KiwiHost.Text = _settings.Sdr.Host;
        WhenDone(KiwiHost, () =>
        {
            var text = KiwiHost.Text ?? "";
            var host = WpsdControlClient.NormalizeHost(text);
            var usable = host.Length == 0 || (!LocalSdrModel.IsRtlHost(host) && LocalSdrModel.IsValidHost(host));
            ShowKiwiError(usable ? null : Loc.F("settings.xIsntAHostName", text.Trim()));
            if (usable && host != _settings.Sdr.Host)
            {
                _settings.Sdr.Host = host;
                Apply(SettingsChange.Sdr);
            }
            KiwiHost.Text = _settings.Sdr.Host;
        });
        PasswordField(KiwiPassword, _settings.KiwiPassword, ShowKiwiError, SettingsChange.Sdr);

        void ShowKiwiError(string? text) => (KiwiError.Text, KiwiError.IsVisible) = (text, text is not null);
    }

    private void InitRtlAndCluster()
    {
        var sdr = _settings.Sdr;
        RtlHost.Text = sdr.RtlHost;
        WhenDone(RtlHost, () =>
        {
            var host = (RtlHost.Text ?? "").Trim();
            var usable = host.Length == 0 || LocalSdrModel.IsValidHost(LocalSdrModel.IsRtlHost(host) ? host : RtlTcpProtocol.Scheme + host);
            (RtlError.Text, RtlError.IsVisible) = (usable ? "" : Loc.F("settings.xIsntAHostName", host), !usable);
            if (usable && host != sdr.RtlHost)
            {
                sdr.RtlHost = host;
                Apply(SettingsChange.Sdr);
            }
            RtlHost.Text = sdr.RtlHost;
        });
        RtlPpm.Value = sdr.RtlPpm;
        RtlPpm.ValueChanged += (_, e) =>
        {
            if (e.NewValue is { } ppm && ppm != sdr.RtlPpm)
            {
                sdr.RtlPpm = (int)ppm;
                Apply(SettingsChange.Sdr);
            }
        };
        DxCluster.Text = sdr.DxClusterHost;
        WhenDone(DxCluster, () =>
        {
            var host = (DxCluster.Text ?? "").Trim();
            var usable = host.Length == 0 || DxSpotStore.ParseHost(host) is not null;
            (DxClusterError.Text, DxClusterError.IsVisible) = (usable ? "" : Loc.F("localSdr.spots.badHost", host), !usable);
            if (usable && host != sdr.DxClusterHost)
            {
                sdr.DxClusterHost = host;
                Apply(SettingsChange.DxCluster);
            }
            DxCluster.Text = sdr.DxClusterHost;
        });
    }

    /// It was changed in the SDR window.
    public void ShowPause() => PauseWaterfall.IsChecked = _settings.PausesWaterfallOnTransmit;

    private void PasswordField(TextBox box, PrivateFile file, Action<string?> showError, SettingsChange change)
    {
        box.Text = file.Read();
        WhenDone(box, () =>
        {
            var password = box.Text ?? "";
            if (password == file.Read())
            {
                return;
            }
            try
            {
                file.Write(password);
                showError(null);
                _changed(change);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                showError(ex.Message);
            }
        });
    }

    /// On Enter, on leaving the field and on closing the window.
    private void WhenDone(TextBox box, Action take)
    {
        box.LostFocus += (_, _) => take();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                take();
            }
        };
        Closing += (_, _) => take();
    }

    private void Apply(SettingsChange change)
    {
        _settings.Save();
        _changed(change);
    }

    /// Taken when the field is left or on Enter; one that can't be used is said and kept
    /// out. Empty goes back to the radio's own.
    private TextBox HomeBox(HomeBand band)
    {
        var box = new TextBox { Text = MHz(_settings.HomeFrequencyHz(band)), PlaceholderText = MHz(band.FrequencyHz) };
        ToolTip.SetTip(box, Loc.F("settings.xXMHzFactory", MHz(band.LowHz), MHz(band.HighHz), MHz(band.FrequencyHz)));
        HomeBoxes.Add(box);
        WhenDone(box, Take);
        return box;

        void Take()
        {
            var text = (box.Text ?? "").Trim();
            var hz = text.Length == 0 ? band.FrequencyHz : FrequencyText.Parse(text);
            var problem = hz switch
            {
                null => Loc.F("settings.homeXIsntAFrequency", band.Name, text),
                { } value when value < band.LowHz || value > band.HighHz =>
                    Loc.F("settings.homeXOutsideBandGroup", band.Name, MHz(value), MHz(band.LowHz), MHz(band.HighHz)),
                _ => null,
            };
            HomeError.Text = problem;
            HomeError.IsVisible = problem is not null;
            if (problem is null && hz != _settings.HomeFrequencyHz(band))
            {
                _settings.SetHomeFrequencyHz(band, hz!.Value);
                _settings.Save();
            }
            box.Text = MHz(_settings.HomeFrequencyHz(band));
        }

        static string MHz(long hz) => FrequencyText.MHz(hz);
    }

    private void OnNumber(NumericUpDown box, int value, Action<int> set)
    {
        box.Value = value;
        box.ValueChanged += (_, e) =>
        {
            if (e.NewValue is { } number)   // null while it is being typed
            {
                set((int)number);
                Apply(SettingsChange.Polling);
            }
        };
    }

    /// The system default, the devices there are, and the chosen one even if it is
    /// unplugged: it is used again once it is back. Listed anew at each opening.
    private void List(ComboBox box, Func<IReadOnlyList<AudioDevice>> present, Func<AudioDevice> chosen, Action<AudioDevice> choose,
        string defaultKey = "desktopAudio.systemDefault")
    {
        Fill();
        box.DropDownOpened += (_, _) => Fill();
        box.SelectionChanged += (_, _) =>
        {
            if (!_listing && box.SelectedItem is AudioDevice device)
            {
                choose(device);
            }
        };

        void Fill()
        {
            List<AudioDevice> devices = [new(IAudioOutput.SystemDefault, Loc.S(defaultKey)), .. present()];
            var saved = chosen();
            if (devices.All(d => d.Id != saved.Id))
            {
                devices.Add(saved);
            }
            _listing = true;
            box.ItemsSource = devices;
            box.SelectedItem = devices.First(d => d.Id == saved.Id);
            _listing = false;
        }
    }
}
