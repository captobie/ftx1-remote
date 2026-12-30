using Avalonia.Controls;
using Avalonia.Media;
using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;

namespace FTX1Remote.Desktop;

public enum SettingsChange { Output, SquelchTail, License, Polling, Theme }

/// What isn't needed while operating. Everything applies at once and is saved.
public sealed class SettingsWindow : Window
{
    private readonly DesktopSettings _settings;
    private readonly Action<SettingsChange> _changed;
    private bool _listing;

    internal ComboBox OutputBox { get; } = FormPanel.Names();
    internal ComboBox MicrophoneBox { get; } = FormPanel.Names();
    internal Slider SquelchTail { get; } = new() { Minimum = 0.3, Maximum = 5, SmallChange = 0.1, LargeChange = 0.5, TickFrequency = 0.1, IsSnapToTickEnabled = true };
    internal ComboBox LicenseBox { get; } = new();
    internal ComboBox ThemeBox { get; } = new() { ItemsSource = new[] { Loc.S("themePresets.auto"), Loc.S("desktopSettings.light"), Loc.S("desktopSettings.dark") } };
    internal List<TextBox> HomeBoxes { get; } = [];
    internal TextBlock HomeError { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed, IsVisible = false };
    internal NumericUpDown PollInterval { get; } = FormPanel.Number(DesktopSettings.MinPollMs, DesktopSettings.MaxPollMs, 100);
    internal NumericUpDown SlowPollEvery { get; } = FormPanel.Number(1, DesktopSettings.MaxSlowPollEvery, 1);

    public SettingsWindow(DesktopSettings settings, Func<IReadOnlyList<AudioDevice>> outputs, Func<IReadOnlyList<AudioDevice>> microphones,
        Action<SettingsChange> changed)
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
        form.Header("settings.audio");
        form.Row("settings.outputDevice", OutputBox);
        form.Row("voicePtt.microphone", MicrophoneBox);
        var tail = new TextBlock { Width = 44, TextAlignment = TextAlignment.Right };
        form.Row("settings.squelchTail", SquelchTail, tail);
        form.Note("desktopSettings.squelchTailHelp");
        form.Header("settings.license");
        form.Row("settings.license", LicenseBox);
        form.Note("desktopSettings.licenseHelp");
        form.Header("settings.appearance");
        form.Row("settings.theme", ThemeBox);
        form.Header("settings.homeFreq");
        foreach (var band in HomeBand.All)
        {
            form.LabelledRow(band.Name, HomeBox(band), "MHz");
        }
        form.Children.Add(HomeError);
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

        var choices = new List<(string Id, string Name)> { (PrivilegeChoice.Off, Loc.S("settings.license.offAmateurBandsOnly")) };
        choices.AddRange(PrivilegePresets.All.OrderByDescending(p => p.IsUS).Select(p => (p.RawValue, p.DisplayName)));
        LicenseBox.ItemsSource = choices.Select(choice => choice.Name).ToArray();
        LicenseBox.SelectedIndex = Math.Max(0, choices.FindIndex(choice => choice.Id == settings.License));
        LicenseBox.SelectionChanged += (_, _) =>
        {
            settings.License = choices[Math.Max(0, LicenseBox.SelectedIndex)].Id;
            Apply(SettingsChange.License);
        };

        ThemeBox.SelectedIndex = (int)settings.Theme;
        ThemeBox.SelectionChanged += (_, _) =>
        {
            settings.Theme = (DesktopTheme)Math.Max(0, ThemeBox.SelectedIndex);
            Apply(SettingsChange.Theme);
        };

        OnNumber(PollInterval, settings.PollIntervalMs, value => settings.PollIntervalMs = value);
        OnNumber(SlowPollEvery, settings.SlowPollEvery, value => settings.SlowPollEvery = value);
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
        box.LostFocus += (_, _) => Take();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                Take();
            }
        };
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
    private void List(ComboBox box, Func<IReadOnlyList<AudioDevice>> present, Func<AudioDevice> chosen, Action<AudioDevice> choose)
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
            List<AudioDevice> devices = [new(IAudioOutput.SystemDefault, Loc.S("desktopAudio.systemDefault")), .. present()];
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
