using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop.Controls;

/// The SCOPE section: the display, which of the two it shows, and its zoom. Closing the
/// section is what Off is in the other apps.
public sealed class ScopeView : UserControl
{
    private const float MinZoom = 0.25f, MaxZoom = 4, ZoomStep = 1.25f;

    private readonly ScopeProcessor _processor;
    internal ScopeDisplay Display { get; } = new();
    internal ToggleButton Waterfall { get; } = new() { Content = Loc.S("mainWindow.waterfall") };
    internal ToggleButton Oscilloscope { get; } = new() { Content = Loc.S("mainWindow.oscilloscope") };
    internal Button ZoomIn { get; } = new() { Content = "+", Width = 36, HorizontalContentAlignment = HorizontalAlignment.Center };
    internal Button ZoomOut { get; } = new() { Content = "−", Width = 36, HorizontalContentAlignment = HorizontalAlignment.Center };
    internal TextBlock Zoom { get; } = new() { Width = 40, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    public ScopeView(ScopeProcessor processor, ScopeDisplayMode mode, Action<ScopeDisplayMode> chosen)
    {
        _processor = processor;
        AutomationProperties.SetName(Display, Loc.S("scopeDisplay.waterfallAndOscilloscopeDisplay"));
        foreach (var (button, its) in new[] { (Waterfall, ScopeDisplayMode.Waterfall), (Oscilloscope, ScopeDisplayMode.Oscilloscope) })
        {
            button.Click += (_, _) =>
            {
                Show(its);
                chosen(its);
            };
        }
        foreach (var (button, help, factor) in new[] { (ZoomOut, "mainWindow.zoomOut", 1 / ZoomStep), (ZoomIn, "mainWindow.zoomIn", ZoomStep) })
        {
            ToolTip.SetTip(button, Loc.S(help));
            AutomationProperties.SetName(button, Loc.S(help));
            button.Click += (_, _) => ZoomBy(factor);
        }
        Content = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Display,
                new WrapPanel
                {
                    ItemSpacing = 6, LineSpacing = 6, HorizontalAlignment = HorizontalAlignment.Center,
                    Children = { Waterfall, Oscilloscope, ZoomOut, Zoom, ZoomIn },
                },
            },
        };
        Show(mode);
        ShowStreaming(false);
    }

    /// Dimmed while there is no audio.
    public void ShowStreaming(bool streaming) => Display.Opacity = streaming ? 1 : 0.4;

    private void Show(ScopeDisplayMode mode)
    {
        Display.Mode = mode;
        Waterfall.IsChecked = mode == ScopeDisplayMode.Waterfall;
        Oscilloscope.IsChecked = mode == ScopeDisplayMode.Oscilloscope;
        ShowZoom();
    }

    /// Each of the two has its own.
    private void ZoomBy(float factor)
    {
        if (Display.Mode == ScopeDisplayMode.Waterfall)
        {
            _processor.WaterfallZoom = Math.Clamp(_processor.WaterfallZoom * factor, MinZoom, MaxZoom);
        }
        else
        {
            _processor.OscilloscopeZoom = Math.Clamp(_processor.OscilloscopeZoom * factor, MinZoom, MaxZoom);
        }
        ShowZoom();
    }

    private void ShowZoom() =>
        Zoom.Text = $"{(Display.Mode == ScopeDisplayMode.Waterfall ? _processor.WaterfallZoom : _processor.OscilloscopeZoom):0.0}x";
}
