using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// What the SDR itself is set to: a KiwiSDR's gain, noise blanker and noise filter, or an
/// RTL-SDR's gain, frequency correction and squelch. Everything applies at once.
internal sealed class SdrReceiverPanel : StackPanel
{
    private const int UsualRtlGain = 297;

    private readonly LocalSdrModel _model;
    private readonly List<Action> _refreshers = [];
    private bool _updating;

    internal StackPanel Kiwi { get; } = new() { Spacing = 8 };
    internal StackPanel Rtl { get; } = new() { Spacing = 8 };
    internal CheckBox Agc { get; } = new() { Content = "AGC" };
    internal Slider Threshold { get; }
    internal Slider Decay { get; }
    internal Slider Gain { get; }
    internal ComboBox Blanker { get; } = Choice("localSdr.receiver.noiseBlanker", "localSdr.receiver.noiseBlankerHelp",
        Loc.S("localSdr.receiver.off"), Loc.S("localSdr.receiver.standard"), "Wild");
    internal Slider Gate { get; }
    internal Slider BlankerThreshold { get; }
    internal Slider WildThreshold { get; }
    internal ComboBox Filter { get; } = Choice("localSdr.receiver.noiseFilter", "localSdr.receiver.noiseFilterHelp",
        Loc.S("localSdr.receiver.off"), "WDSP", "LMS", "Spectral");
    internal CheckBox Denoise { get; } = new() { Content = Loc.S("localSdr.receiver.denoise") };
    internal CheckBox Autonotch { get; } = new() { Content = Loc.S("localSdr.receiver.autonotch") };
    internal CheckBox AutoGain { get; } = new() { Content = Loc.S("localSdr.receiver.rtlAutoGain") };
    internal Slider RtlGain { get; }
    internal NumericUpDown Ppm { get; } = FormPanel.Number(LocalSdrModel.RtlPpmRange.Min, LocalSdrModel.RtlPpmRange.Max, 1);
    internal Slider Squelch { get; }

    public SdrReceiverPanel(LocalSdrModel model)
    {
        _model = model;
        Width = 400;
        Children.Add(Kiwi);
        Children.Add(Rtl);

        ToolTip.SetTip(Agc, Loc.S("localSdr.receiver.agcHelp"));
        Kiwi.Children.Add(Agc);
        Agc.IsCheckedChanged += (_, _) => Take(r => r with { Agc = Agc.IsChecked == true });
        Threshold = Knob("localSdr.receiver.threshold", KiwiReceiverSettings.ThresholdMin, KiwiReceiverSettings.ThresholdMax, 1, "dB",
            r => r.Threshold, (r, v) => r with { Threshold = (int)v }, r => r.Agc);
        Decay = Knob("localSdr.receiver.decay", KiwiReceiverSettings.DecayMin, KiwiReceiverSettings.DecayMax, KiwiReceiverSettings.DecayStep, "ms",
            r => r.Decay, (r, v) => r with { Decay = (int)v }, r => r.Agc);
        Gain = Knob("localSdr.receiver.manualGain", KiwiReceiverSettings.ManualGainMin, KiwiReceiverSettings.ManualGainMax, 1, "dB",
            r => r.ManualGain, (r, v) => r with { ManualGain = (int)v }, r => !r.Agc);

        Kiwi.Children.Add(Row(Loc.S("localSdr.receiver.noiseBlanker"), Blanker));
        Blanker.SelectionChanged += (_, _) => Take(r => r with { NoiseBlanker = (KiwiNoiseBlanker)Math.Max(0, Blanker.SelectedIndex) });
        Gate = Knob("localSdr.receiver.gate", KiwiReceiverSettings.GateMin, KiwiReceiverSettings.GateMax, KiwiReceiverSettings.GateStep, "",
            r => r.Gate, (r, v) => r with { Gate = (int)v }, r => r.NoiseBlanker == KiwiNoiseBlanker.Standard);
        BlankerThreshold = Knob("localSdr.receiver.threshold", KiwiReceiverSettings.BlankerThresholdMin, KiwiReceiverSettings.BlankerThresholdMax, 1, "",
            r => r.BlankerThreshold, (r, v) => r with { BlankerThreshold = (int)v }, r => r.NoiseBlanker == KiwiNoiseBlanker.Standard);
        WildThreshold = Knob("localSdr.receiver.threshold", KiwiReceiverSettings.WildThresholdMin, KiwiReceiverSettings.WildThresholdMax, KiwiReceiverSettings.WildThresholdStep, "",
            r => r.WildThreshold, (r, v) => r with { WildThreshold = v }, r => r.NoiseBlanker == KiwiNoiseBlanker.Wild);

        Kiwi.Children.Add(Row(Loc.S("localSdr.receiver.noiseFilter"), Filter));
        Filter.SelectionChanged += (_, _) => Take(r => r.WithNoiseFilter((KiwiNoiseFilter)Math.Max(0, Filter.SelectedIndex)));
        var switches = new WrapPanel { ItemSpacing = 12, Children = { Denoise, Autonotch } };
        Kiwi.Children.Add(switches);
        Denoise.IsCheckedChanged += (_, _) => Take(r => r with { Denoise = Denoise.IsChecked == true });
        Autonotch.IsCheckedChanged += (_, _) => Take(r => r with { Autonotch = Autonotch.IsChecked == true });
        _refreshers.Add(() =>
        {
            var receiver = _model.Receiver;
            Agc.IsChecked = receiver.Agc;
            Blanker.SelectedIndex = (int)receiver.NoiseBlanker;
            Filter.SelectedIndex = (int)receiver.NoiseFilter;
            switches.IsVisible = receiver.NoiseFilter is KiwiNoiseFilter.Wdsp or KiwiNoiseFilter.Lms;
            (Denoise.IsChecked, Autonotch.IsChecked) = (receiver.Denoise, receiver.Autonotch);
        });

        ToolTip.SetTip(AutoGain, Loc.S("localSdr.receiver.rtlAutoGainHelp"));
        Rtl.Children.Add(AutoGain);
        // Until a gain is picked again, the one before automatic isn't known.
        AutoGain.IsCheckedChanged += (_, _) => ByHand(() => _model.SetRtlGain(AutoGain.IsChecked == true ? null : UsualRtlGain));
        var gains = RtlTcpProtocol.R820tGains;
        RtlGain = Slider("localSdr.receiver.rtlGain", 0, gains.Length - 1, 1);
        var gainRow = Row(Loc.S("localSdr.receiver.rtlGain"), RtlGain, i => (gains[(int)i] / 10.0).ToString("0.0", CultureInfo.InvariantCulture) + " dB");
        Rtl.Children.Add(gainRow);
        RtlGain.ValueChanged += (_, e) => ByHand(() => _model.SetRtlGain(gains[(int)Math.Round(e.NewValue)]));
        ToolTip.SetTip(Ppm, Loc.S("localSdr.receiver.rtlPPMHelp"));
        AutomationProperties.SetName(Ppm, Loc.S("localSdr.receiver.rtlPPM"));
        Rtl.Children.Add(Row(Loc.S("localSdr.receiver.rtlPPM") + " (ppm)", Ppm));
        Ppm.ValueChanged += (_, e) => ByHand(() => _model.RtlPpm = (int)(e.NewValue ?? 0));
        Squelch = Slider("localSdr.receiver.fmSquelch", 0, 1, 0.01);
        ToolTip.SetTip(Squelch, Loc.S("localSdr.receiver.fmSquelchHelp"));
        Rtl.Children.Add(Row(Loc.S("localSdr.receiver.fmSquelch"), Squelch, v => v <= 0 ? Loc.S("localSdr.receiver.squelchOff") : $"{v * 100:0}%"));
        Squelch.ValueChanged += (_, e) => ByHand(() => _model.FmSquelch = Math.Round(e.NewValue, 2));
        _refreshers.Add(() =>
        {
            AutoGain.IsChecked = _model.RtlGainTenthsDb is null;
            gainRow.IsVisible = _model.RtlGainTenthsDb is not null;
            if (_model.RtlGainTenthsDb is { } tenths)
            {
                RtlGain.Value = Array.IndexOf(gains, gains.MinBy(gain => Math.Abs(gain - tenths)));
            }
            Ppm.Value = _model.RtlPpm;
            Squelch.Value = _model.FmSquelch;
        });
    }

    /// <paramref name="rtl"/>: the receiver that is picked is an RTL-SDR.
    public void Refresh(bool rtl)
    {
        _updating = true;
        (Kiwi.IsVisible, Rtl.IsVisible) = (!rtl, rtl);
        _refreshers.ForEach(refresh => refresh());
        _updating = false;
    }

    private void ByHand(Action take)
    {
        if (!_updating)
        {
            take();
        }
    }

    private void Take(Func<KiwiReceiverSettings, KiwiReceiverSettings> change) => ByHand(() => _model.UpdateReceiver(change));

    private Slider Knob(string key, double min, double max, double step, string unit, Func<KiwiReceiverSettings, double> get,
        Func<KiwiReceiverSettings, double, KiwiReceiverSettings> with, Func<KiwiReceiverSettings, bool> applies)
    {
        var slider = Slider(key, min, max, step);
        var row = Row(Loc.S(key), slider, v => $"{v.ToString(step < 1 ? "0.00" : "0", CultureInfo.InvariantCulture)} {unit}".TrimEnd());
        Kiwi.Children.Add(row);
        slider.ValueChanged += (_, e) => Take(r => with(r, Math.Round(e.NewValue, 2)));
        _refreshers.Add(() =>
        {
            slider.Value = get(_model.Receiver);
            row.IsVisible = applies(_model.Receiver);
        });
        return slider;
    }

    private static Slider Slider(string key, double min, double max, double step)
    {
        var slider = new Slider { Minimum = min, Maximum = max, SmallChange = step, LargeChange = step * 10, TickFrequency = step, IsSnapToTickEnabled = true };
        AutomationProperties.SetName(slider, Loc.S(key));
        return slider;
    }

    private static ComboBox Choice(string key, string help, params string[] choices)
    {
        var box = new ComboBox { ItemsSource = choices, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(box, Loc.S(key));
        ToolTip.SetTip(box, Loc.S(help));
        return box;
    }

    private static Grid Row(string label, Control control, Func<double, string>? format = null)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*,64"), ColumnSpacing = 10 };
        row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1);
        control.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(control);
        if (format is null || control is not Slider slider)
        {
            Grid.SetColumnSpan(control, 2);
            return row;
        }
        var reading = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Text = format(slider.Value) };
        slider.ValueChanged += (_, e) => reading.Text = format(e.NewValue);
        Grid.SetColumn(reading, 2);
        row.Children.Add(reading);
        return row;
    }
}
