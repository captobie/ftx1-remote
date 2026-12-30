using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using FTX1RemoteWindows.Models;

namespace FTX1Remote.Desktop.Controls;

/// A frequency as "14.074.000". The wheel over a digit tunes by that digit, a
/// click asks for the entry flyout. Each character has a cell of its own, so
/// nothing moves while digits change, whatever the font.
public sealed class FrequencyDisplay : Control
{
    /// Room for 470.000.000.
    private const int Cells = 11;
    private const double DigitWidth = 0.64, DotWidth = 0.32;

    private readonly double _size;
    private long? _hz;
    private bool _canTune;
    private int? _hoveredStep;
    private double _wheel;

    public FrequencyDisplay(double size)
    {
        _size = size;
        Focusable = true;
        Show(null, false);
    }

    /// A step in Hz, up or down.
    public event Action<long>? Stepped;
    public event Action? Clicked;

    public void Show(long? hz, bool canTune)
    {
        if (canTune != _canTune)
        {
            _canTune = canTune;
            _hoveredStep = canTune ? _hoveredStep : null;
            InvalidateVisual();
        }
        if (hz != _hz || _hz is null)
        {
            _hz = hz;
            AutomationProperties.SetItemStatus(this, Text);
            InvalidateVisual();
        }
    }

    public string Text => _hz is { } hz ? FrequencyText.Grouped(hz) : "—";

    /// What the wheel changes at this point: 1 Hz at the last digit, 10 at the
    /// one before. Null on a dot or beside the digits.
    internal int? StepAt(double x)
    {
        var right = Bounds.Width;
        for (var cell = 0; cell < Cells; cell++)
        {
            var dot = cell % 4 == 3;
            var left = right - (dot ? DotWidth : DigitWidth) * _size;
            if (x >= left && x < right)
            {
                return dot ? null : (int)Math.Pow(10, cell - cell / 4);
            }
            right = left;
        }
        return null;
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new((9 * DigitWidth + 2 * DotWidth) * _size, _size * 1.25);

    public override void Render(DrawingContext context)
    {
        // Something to hit between the digits.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var face = new Typeface(TextElement.GetFontFamily(this), FontStyle.Normal, FontWeight.Medium);
        var brush = _hz is null ? Brushes.Gray : Brushes.White;
        var text = Text;
        var right = Bounds.Width;
        for (var cell = 0; cell < Cells; cell++)
        {
            var dot = cell % 4 == 3;
            var width = (dot ? DotWidth : DigitWidth) * _size;
            var left = right - width;
            if (!dot && _hoveredStep == (int)Math.Pow(10, cell - cell / 4))
            {
                context.DrawRectangle(new SolidColorBrush(Colors.White, 0.18), null, new Rect(left, 0, width, Bounds.Height), 4, 4);
            }
            if (cell < text.Length)
            {
                var glyph = new FormattedText(text[text.Length - 1 - cell].ToString(), CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, face, _size, brush);
                context.DrawText(glyph, new Point(left + (width - glyph.Width) / 2, (Bounds.Height - glyph.Height) / 2));
            }
            right = left;
        }
        if (IsKeyboardFocusWithin && _keyboardFocus)
        {
            context.DrawRectangle(null, new Pen(Brushes.Gray), new Rect(Bounds.Size).Deflate(0.5), 4, 4);
        }
    }

    private bool _keyboardFocus;

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _keyboardFocus = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Hover(_canTune ? StepAt(e.GetPosition(this).X) : null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Hover(null);
    }

    private void Hover(int? step)
    {
        if (step != _hoveredStep)
        {
            _hoveredStep = step;
            _wheel = 0;
            InvalidateVisual();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!_canTune || StepAt(e.GetPosition(this).X) is not { } step)
        {
            return;
        }
        e.Handled = true;
        // Touchpads send fractions of a notch.
        _wheel += e.Delta.Y;
        var notches = (int)_wheel;
        _wheel -= notches;
        if (notches != 0)
        {
            Stepped?.Invoke((long)notches * step);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton == MouseButton.Left && new Rect(Bounds.Size).Contains(e.GetPosition(this)))
        {
            e.Handled = true;
            Clicked?.Invoke();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            Clicked?.Invoke();
        }
    }
}
