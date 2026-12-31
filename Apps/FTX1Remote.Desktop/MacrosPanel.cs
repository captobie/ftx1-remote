using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using FTX1RemoteWindows;

namespace FTX1Remote.Desktop;

internal sealed class EditedMacro(string label, string text)
{
    public string Label { get; set; } = label;
    public string Text { get; set; } = text;
}

/// The macros of a send pane being edited: label, text, order.
internal sealed class MacrosPanel : Grid
{
    private readonly bool _severalLines;
    private readonly StackPanel _rows = new() { Spacing = 6 };

    public List<EditedMacro> Macros { get; private set; }
    internal Button Add { get; } = new() { Content = Loc.S("cwSendPane.add") };
    internal Button Restore { get; } = new() { Content = Loc.S("cwSendPane.restoreDefaults") };

    public MacrosPanel(IEnumerable<EditedMacro> macros, Func<IEnumerable<EditedMacro>> defaults, string help, string newText = "", bool severalLines = false)
    {
        _severalLines = severalLines;
        Macros = [.. macros];
        RowDefinitions = new RowDefinitions("Auto,*,Auto");
        RowSpacing = 10;
        Add.Click += (_, _) =>
        {
            Macros.Add(new EditedMacro(Loc.S("common.new"), newText));
            Show();
        };
        Restore.Click += (_, _) =>
        {
            Macros = [.. defaults()];
            Show();
        };
        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { Add, Restore } };
        var list = new ScrollViewer { Content = _rows, AllowAutoHide = false, MaxHeight = 330 };
        SetRow(list, 1);
        SetRow(buttons, 2);
        Children.AddRange([FormPanel.Secondary(help), list, buttons]);
        Show();
    }

    private void Show()
    {
        _rows.Children.Clear();
        foreach (var (i, macro) in Macros.Index())
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("90,*,Auto,Auto,Auto"), ColumnSpacing = 4, Margin = new Thickness(0, 0, 14, 0) };
            var label = new TextBox { Text = macro.Label, PlaceholderText = Loc.S("cwSendPane.label") };
            label.TextChanged += (_, _) => macro.Label = label.Text ?? "";
            AutomationProperties.SetName(label, Loc.F("cwSendPane.macroXLabel", i + 1));
            var text = new TextBox { Text = macro.Text, PlaceholderText = Loc.S("cwSendPane.text"), AcceptsReturn = _severalLines, MaxHeight = 110,
                TextWrapping = _severalLines ? Avalonia.Media.TextWrapping.Wrap : Avalonia.Media.TextWrapping.NoWrap };
            text.TextChanged += (_, _) => macro.Text = text.Text ?? "";
            AutomationProperties.SetName(text, Loc.F("cwSendPane.macroXText", i + 1));
            Control[] cells =
            [
                label, text,
                Act("↑", "common.moveUp", i > 0, () => (Macros[i - 1], Macros[i]) = (Macros[i], Macros[i - 1])),
                Act("↓", "common.moveDown", i < Macros.Count - 1, () => (Macros[i + 1], Macros[i]) = (Macros[i], Macros[i + 1])),
                Act("✕", "cwSendPane.remove", true, () => Macros.RemoveAt(i)),
            ];
            foreach (var (column, cell) in cells.Index())
            {
                SetColumn(cell, column);
                row.Children.Add(cell);
            }
            _rows.Children.Add(row);
        }

        Button Act(string mark, string key, bool enabled, Action act)
        {
            var button = new Button { Content = mark, IsEnabled = enabled };
            ToolTip.SetTip(button, Loc.S(key));
            AutomationProperties.SetName(button, Loc.S(key));
            button.Click += (_, _) =>
            {
                act();
                Show();
            };
            return button;
        }
    }
}
