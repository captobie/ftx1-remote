using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// Settings → License: which privileges the transmit gate goes by, what a preset allows,
/// and the operator's own table. Applies at once. A row that isn't a frequency keeps its
/// last good one, so a half-typed number can't open anything.
public sealed class LicenseForm : StackPanel
{
    private static readonly FilePickerFileType Json = new("JSON") { Patterns = ["*.json", "*.JSON"] };

    private readonly DesktopSettings _settings;
    private readonly Action _changed;
    private readonly Action<TextBox, Action> _whenDone;
    private readonly Func<long?> _transmitterHz;
    private readonly List<(string Id, string Name)> _choices;
    private readonly StackPanel _preset = new() { Spacing = 8 }, _custom = new() { Spacing = 8 };
    private bool _filling;

    internal ComboBox Choice { get; } = new();
    internal TextBlock PresetNote { get; } = FormPanel.Secondary("");
    internal Grid PresetTable { get; } = new() { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 16, RowSpacing = 2 };
    internal Button Copy { get; } = new() { Content = Loc.S("settings.copyToCustom") };
    internal TextBox CustomName { get; } = new() { PlaceholderText = Loc.S("settings.eGUKFull") };
    internal TextBlock Empty { get; } = new() { Text = Loc.S("settings.noSegmentsYetSo"), TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed };
    internal Grid Table { get; } = new() { ColumnDefinitions = new ColumnDefinitions("96,96,Auto,Auto,Auto,Auto"), ColumnSpacing = 6, RowSpacing = 4 };
    internal Button AddSegment { get; } = new() { Content = Loc.S("settings.addSegment") };
    internal Button StartFrom { get; } = new() { Content = Loc.S("settings.startFrom") };
    internal Button Import { get; } = new() { Content = Loc.S("settings.import") };
    internal Button Export { get; } = new() { Content = Loc.S("settings.export") };
    internal TextBlock FileError { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed, IsVisible = false };
    internal Func<Task<string?>> PickImport { get; set; }
    internal Func<string, Task<string?>> PickExport { get; set; }
    /// The open question, if any.
    internal AskWindow? Question { get; private set; }

    /// <paramref name="transmitterHz"/>: where a new segment starts.
    public LicenseForm(DesktopSettings settings, Action changed, Action<TextBox, Action> whenDone, Func<long?> transmitterHz)
    {
        (_settings, _changed, _whenDone, _transmitterHz) = (settings, changed, whenDone, transmitterHz);
        Spacing = 8;
        var presets = PrivilegePresets.All.OrderByDescending(p => p.IsUS).ToList();
        _choices = [(PrivilegeChoice.Off, Loc.S("settings.license.offAmateurBandsOnly")), .. presets.Select(p => (p.RawValue, p.DisplayName)),
            (PrivilegeChoice.Custom, Loc.S("settings.license.custom"))];
        Choice.ItemsSource = _choices.Select(choice => choice.Name).ToArray();
        var head = new FormPanel { Margin = default };
        head.Row("settings.license", Choice);
        head.Note("desktopSettings.licenseHelp");

        Copy.Click += async (_, _) =>
        {
            if (PrivilegePresets.ByRawValue(_settings.License) is { } preset)
            {
                await CopyAsync(preset);
            }
        };
        _preset.Children.AddRange([PresetNote, PresetTable, Copy]);

        var menu = new MenuFlyout { Placement = PlacementMode.Bottom };
        foreach (var preset in presets)
        {
            var item = new MenuItem { Header = preset.DisplayName };
            item.Click += async (_, _) => await CopyAsync(preset);
            menu.Items.Add(item);
        }
        StartFrom.Flyout = menu;
        AddSegment.Click += (_, _) =>
        {
            var band = _transmitterHz() is { } hz ? BandPlan.BandContaining(hz) : null;
            Custom.Segments.Add(new PrivilegeSegment(band?.LowHz ?? 14_000_000, band?.HighHz ?? 14_350_000, [TransmitEmission.Cw]));
            Apply();
            FillCustom();
        };
        PickImport = async () =>
        {
            var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = [Json] });
            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        };
        PickExport = async name => (await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = name, DefaultExtension = "json", FileTypeChoices = [Json],
        }))?.TryGetLocalPath();
        Import.Click += async (_, _) => await ImportAsync();
        Export.Click += async (_, _) => await ExportAsync();
        _whenDone(CustomName, () =>
        {
            var name = (CustomName.Text ?? "").Trim();
            if (name.Length > 0 && name != Custom.Name)
            {
                Custom.Name = name;
                _settings.Save();
            }
            CustomName.Text = Custom.Name;
        });
        var form = new FormPanel { Margin = default };
        form.Row("common.name", CustomName);
        _custom.Children.AddRange([form, Empty, Table,
            new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { AddSegment, StartFrom, Import, Export } }, FileError,
            FormPanel.Secondary(Loc.S("settings.aSignalHasTo"))]);

        Children.AddRange([head, _preset, _custom]);
        Choice.SelectionChanged += (_, _) =>
        {
            if (!_filling)
            {
                _settings.License = _choices[Math.Max(0, Choice.SelectedIndex)].Id;
                Apply();
                Fill();
            }
        };
        Fill();
    }

    private PrivilegeProfile Custom => _settings.CustomLicense;

    private void Apply()
    {
        _settings.Save();
        _changed();
    }

    private void Fill()
    {
        _filling = true;
        Choice.SelectedIndex = Math.Max(0, _choices.FindIndex(choice => choice.Id == _settings.License));
        _filling = false;
        var preset = PrivilegePresets.ByRawValue(_settings.License);
        _preset.IsVisible = preset is not null;
        _custom.IsVisible = _settings.License == PrivilegeChoice.Custom;
        if (preset is not null)
        {
            PresetNote.Text = Loc.S(preset.IsUS ? "settings.license.47CFR97301" : "settings.license.theRegionsAmateurAllocations");
            Clear(PresetTable);
            Row(PresetTable, Header("settings.license.fromMHz"), Header("settings.license.toMHz"), Header("settings.license.modes"));
            foreach (var segment in preset.Segments)
            {
                Row(PresetTable, Cell(PrivilegeText.Mhz(segment.LowerHz)), Cell(PrivilegeText.Mhz(segment.UpperHz)), Cell(PrivilegeText.Modes(segment)));
            }
        }
        FillCustom();
    }

    private void FillCustom()
    {
        CustomName.Text = Custom.Name;
        Clear(Table);
        var any = Custom.Segments.Count > 0;
        (Empty.IsVisible, Table.IsVisible, Export.IsEnabled) = (!any, any, any);
        if (!any)
        {
            return;
        }
        Row(Table, Header("settings.license.fromMHz"), Header("settings.license.toMHz"), new TextBlock { Text = "CW", FontSize = 12, FontWeight = FontWeight.SemiBold },
            Header("common.phone"), Header("common.data"));
        foreach (var segment in Custom.Segments)
        {
            AddRow(segment);
        }
    }

    private void AddRow(PrivilegeSegment segment)
    {
        TextBox Box(long hz, string label)
        {
            var box = new TextBox { Text = PrivilegeText.Mhz(hz) };
            AutomationProperties.SetName(box, Loc.S(label));
            return box;
        }
        var (from, to) = (Box(segment.LowerHz, "settings.license.fromMHz"), Box(segment.UpperHz, "settings.license.toMHz"));
        var note = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        void Take(TextBox box, Func<long> now, Action<long> set)
        {
            if (Custom.Segments.Contains(segment))   // not while it is being removed
            {
                if (PrivilegeText.ParseMhz(box.Text) is { } hz && hz != now())
                {
                    set(hz);
                    Apply();
                }
                Say();
            }
        }
        void Say()
        {
            var said = PrivilegeText.Note(segment, from.Text, to.Text);
            (note.Text, note.IsVisible) = (said?.Text, said is not null);
            note.Foreground = said?.IsProblem == true ? Brushes.OrangeRed : Brushes.Gray;
            ToolTip.SetTip(note, said is { IsProblem: false } ? Loc.S("settings.license.fromThePresetThis") : null);
        }
        _whenDone(from, TakeFrom);
        _whenDone(to, TakeTo);
        void TakeFrom() => Take(from, () => segment.LowerHz, hz => segment.LowerHz = hz);
        void TakeTo() => Take(to, () => segment.UpperHz, hz => segment.UpperHz = hz);

        var checks = TransmitEmissionExtensions.All.Select(emission =>
        {
            var check = new CheckBox { IsChecked = segment.Emissions.Contains(emission), MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetName(check, emission.DisplayName());
            ToolTip.SetTip(check, emission.DisplayName());
            check.IsCheckedChanged += (_, _) =>
            {
                _ = check.IsChecked == true ? segment.Emissions.Add(emission) : segment.Emissions.Remove(emission);
                Apply();
            };
            return check;
        }).ToArray();
        var remove = new Button
        {
            Content = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M 0,0 L 9,9 M 9,0 L 0,9"), StrokeThickness = 1.4,
                [!Avalonia.Controls.Shapes.Shape.StrokeProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ButtonForeground"),
            },
            Padding = new Thickness(8),
        };
        AutomationProperties.SetName(remove, Loc.S("settings.license.removeThisSegment"));
        ToolTip.SetTip(remove, Loc.S("settings.license.removeThisSegment"));
        remove.Click += (_, _) =>
        {
            Custom.Segments.Remove(segment);
            Apply();
            FillCustom();
        };
        Row(Table, from, to, checks[0], checks[1], checks[2], remove);
        Row(Table, note);
        Grid.SetColumnSpan(note, 6);
        Say();
    }

    private async Task CopyAsync(PrivilegePreset preset)
    {
        if (await MayReplaceAsync(Loc.F("settings.license.yourCustomTableX", Custom.Segments.Count, preset.DisplayName)))
        {
            Replace(preset.Profile.Copy(Loc.F("settings.license.customFromX", preset.DisplayName)));
        }
    }

    private void Replace(PrivilegeProfile profile)
    {
        _settings.CustomLicense = profile;
        _settings.License = PrivilegeChoice.Custom;
        Apply();
        Fill();
    }

    private async Task ImportAsync()
    {
        Say(null);
        if (await PickImport() is not { } path)
        {
            return;
        }
        var file = Path.GetFileName(path);
        try
        {
            if (PrivilegeProfile.FromJson(await File.ReadAllTextAsync(path)) is not { } profile)
            {
                Say(Loc.F("settings.license.xIsntAPrivileges", file));
            }
            else if (await MayReplaceAsync(Loc.F("settings.license.yourCustomTableIs", profile.Name, profile.Segments.Count, file)))
            {
                Replace(profile);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say(Loc.F("settings.license.couldntReadXX", file, ex.Message));
        }
    }

    private async Task ExportAsync()
    {
        Say(null);
        if (await PickExport(Custom.Name) is not { } path)
        {
            return;
        }
        try
        {
            await File.WriteAllTextAsync(path, Custom.ToJson());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say(Loc.F("settings.license.couldntWriteXX", Path.GetFileName(path), ex.Message));
        }
    }

    private void Say(string? problem) => (FileError.Text, FileError.IsVisible) = (problem, problem is not null);

    private async Task<bool> MayReplaceAsync(string what)
    {
        if (Custom.Segments.Count == 0)
        {
            return true;
        }
        Question = new AskWindow(Loc.S("settings.license.replaceYourCustomPrivileges"), AskWindow.Paragraph(what), Loc.S("settings.license.replace"), risky: true);
        try
        {
            return await Question.ShowDialog<bool>((Window)TopLevel.GetTopLevel(this)!);
        }
        finally
        {
            Question = null;
        }
    }

    private static TextBlock Header(string key) => new() { Text = Loc.S(key), FontSize = 12, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Cell(string text) => new() { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap };

    private static void Clear(Grid table)
    {
        table.Children.Clear();
        table.RowDefinitions.Clear();
    }

    private static void Row(Grid table, params Control[] cells)
    {
        table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var column = 0; column < cells.Length; column++)
        {
            cells[column].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(cells[column], table.RowDefinitions.Count - 1);
            Grid.SetColumn(cells[column], column);
            table.Children.Add(cells[column]);
        }
    }
}
