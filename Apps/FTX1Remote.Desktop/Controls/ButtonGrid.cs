using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace FTX1Remote.Desktop.Controls;

/// Equal buttons in rows, the current one filled.
public sealed class ButtonGrid : UniformGrid
{
    private readonly double _width;

    public ButtonGrid(int columns, double width)
    {
        Columns = columns;
        _width = width;
        ColumnSpacing = RowSpacing = 8;
    }

    public Button Add(string text, bool current, Action clicked)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = _width,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        button.Classes.Set("accent", current);
        button.Click += (_, _) => clicked();
        Children.Add(button);
        return button;
    }

    public void Mark(Button current)
    {
        foreach (var button in Children)
        {
            button.Classes.Set("accent", button == current);
        }
    }
}
