using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace FTX1Remote.Desktop.Controls;

/// A slider for a setting of the radio: reports a value once it is let go (at once for
/// the keyboard), and what is read from the radio leaves it alone meanwhile.
internal sealed class CommitSlider
{
    private readonly Func<int?> _rigValue;
    private readonly Action<int> _onCommit;
    private bool _filling;

    public Slider Slider { get; }
    public bool IsDragging { get; private set; }

    public CommitSlider(int min, int max, int step, double width, string name, Func<int?> rigValue, Action<int> onChanging, Action<int> onCommit)
    {
        (_rigValue, _onCommit) = (rigValue, onCommit);
        Slider = new Slider
        {
            Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true,
            SmallChange = step, LargeChange = step * 10, Width = width, VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(Slider, name);
        Slider.ValueChanged += (_, _) =>
        {
            if (_filling)
            {
                return;
            }
            onChanging(Value);
            if (!IsDragging)
            {
                _onCommit(Value);
            }
        };
        Slider.AddHandler(InputElement.PointerPressedEvent, (_, _) => IsDragging = true, RoutingStrategies.Tunnel);
        Slider.AddHandler(InputElement.PointerReleasedEvent, (_, _) => Done(), RoutingStrategies.Bubble, handledEventsToo: true);
        Slider.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => Done(), handledEventsToo: true);
    }

    private int Value => (int)Math.Round(Slider.Value);

    private void Done()
    {
        if (!IsDragging)
        {
            return;
        }
        IsDragging = false;
        // A click that didn't move it sends nothing.
        if (_rigValue() != Value)
        {
            _onCommit(Value);
        }
    }

    /// <paramref name="idle"/>: where it rests until the radio has been read.
    public void SetFromRig(int? value, int idle)
    {
        if (!IsDragging)
        {
            _filling = true;
            Slider.Value = value ?? idle;
            _filling = false;
        }
    }
}
