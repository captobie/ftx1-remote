using Avalonia.Platform.Storage;
using FTX1RemoteWindows.Services;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows;

namespace FTX1Remote.Desktop;

/// A settings page: headers, labelled rows and small print, one below the other.
public class FormPanel : StackPanel
{
    public FormPanel()
    {
        Margin = new Thickness(16);
        Spacing = 8;
    }

    public Control Header(string key) => HeaderText(Loc.S(key));

    public Control HeaderText(string text)
    {
        var header = new TextBlock
        {
            Text = text, FontWeight = FontWeight.SemiBold, FontSize = 16, Margin = new Thickness(0, Children.Count == 0 ? 0 : 14, 0, 0),
        };
        Children.Add(header);
        return header;
    }

    public void Note(string key) => Children.Add(Secondary(Loc.S(key)));

    /// Returns the row, to hide it.
    public Control Row(string labelKey, Control control, object? unit = null) => LabelledRow(Loc.S(labelKey), control, unit);

    public Control LabelledRow(string label, Control control, object? unit = null)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*,Auto"), ColumnSpacing = 12 };
        row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (control is not TextBlock)
        {
            AutomationProperties.SetName(control, label);
        }
        row.Children.Add(control);
        if (unit is not null)
        {
            var after = unit as Control ?? new TextBlock { Text = (string)unit };
            after.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(after, 2);
            row.Children.Add(after);
        }
        Children.Add(row);
        return row;
    }

    public static TextBlock Secondary(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7 };

    public static NumericUpDown Number(int minimum, int maximum, int step) => new()
    {
        Minimum = minimum, Maximum = maximum, Increment = step, FormatString = "0", ParsingNumberStyle = System.Globalization.NumberStyles.Integer,
    };

    public static ComboBox Names() => new() { DisplayMemberBinding = new Avalonia.Data.Binding(nameof(AudioDevice.Name)) };

    /// A WAV file to decode, the recordings first; null: none chosen.
    public static async Task<string?> PickRecordingAsync(Window window)
    {
        Directory.CreateDirectory(Recordings.Directory);
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.S("cwWindow.openAudioFile"),
            SuggestedStartLocation = await window.StorageProvider.TryGetFolderFromPathAsync(Recordings.Directory),
            FileTypeFilter = [new FilePickerFileType("WAV") { Patterns = ["*.wav", "*.WAV"] }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    /// Not larger than the screen, less a title bar: a small one may have 800 x 480.
    public static void FitScreen(Window window) => window.Opened += (_, _) =>
    {
        if ((window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary) is not { } screen)
        {
            return;
        }
        var area = screen.WorkingArea.Size.ToSize(screen.Scaling);
        window.Width = Math.Max(window.MinWidth, Math.Min(window.Width, area.Width));
        window.Height = Math.Max(window.MinHeight, Math.Min(window.Height, area.Height - 32));
    };
}
