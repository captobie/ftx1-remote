using System.Globalization;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Ft8;

namespace FTX1Remote.Desktop;

/// What the window shows of the radio.
/// <param name="HasAudio">Its sound is arriving.</param>
/// <param name="SingleReceive">It shows MAIN alone; null while unknown.</param>
public readonly record struct Ft8RigInfo(bool HasAudio, bool? SingleReceive, RigMode? MainMode, RigMode? SubMode);

/// The decoded FT8 or FT4 messages, newest first, with the source and the PSK Reporter
/// switch: the Windows app's Ft8Window. One for each mode; it decodes while it is open,
/// and the session's messages are still there when it is opened again.
public sealed class Ft8Window : Window
{
    /// Rows shown; the store keeps up to 2,000.
    internal const int MaxRows = 1_000;
    private const double RowHeight = 26;
    private static readonly FontFamily Mono = new("DejaVu Sans Mono, Liberation Mono, monospace");
    private static readonly IBrush Blue = new SolidColorBrush(Color.FromRgb(70, 130, 220));
    private static readonly IBrush Orange = new SolidColorBrush(Color.FromRgb(235, 140, 30));

    private readonly Ft8Store _store;
    internal Ft8Store Store => _store;
    private readonly PskReporterUploader _uploader;
    private readonly Func<string> _callsign;
    private readonly Func<Ft8RigInfo> _rig;
    private readonly LocalSdrAudioSource _source;
    private readonly DispatcherTimer _tickTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    /// Set while code, not the user, moves a control.
    private bool _updating;

    internal TextBlock Status { get; } = new() { FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _lastCycle = new() { Opacity = 0.7 };
    internal TextBlock Next { get; } = new() { Opacity = 0.7 };
    internal ToggleButton Main { get; } = new() { Content = "MAIN" };
    internal ToggleButton Sub { get; } = new() { Content = "SUB" };
    internal ToggleButton Sdr { get; } = new() { Content = "SDR" };
    internal TextBlock Note { get; } = new() { Foreground = Brushes.OrangeRed, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    internal CheckBox Upload { get; } = new() { Content = Loc.S("ft8List.uploadToPskReporter"), MinWidth = 0 };
    internal TextBlock UploadStatus { get; } = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    internal HyperlinkButton Map { get; } = new() { Content = Loc.S("ft8List.viewOnPskReporter") };
    internal AvaloniaList<Ft8Spot> Rows { get; } = [];
    private readonly ScrollViewer _scroller;
    private readonly StackPanel _empty = new() { Spacing = 6, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    public Ft8Window(Ft8Store store, PskReporterUploader uploader, Func<string> callsign, Func<Ft8RigInfo> rig, LocalSdrAudioSource source)
    {
        (_store, _uploader, _callsign, _rig, _source) = (store, uploader, callsign, rig, source);
        var mode = store.Mode.Name();
        Title = mode;
        (Width, Height, MinWidth, MinHeight) = (900, 560, 780, 320);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);

        foreach (var (button, channel, help) in new[]
        {
            (Main, CwAudioChannel.Main, "cwWindow.decodeTheRigsMAIN"), (Sub, CwAudioChannel.Sub, "cwWindow.decodeTheRigsSUB"),
            (Sdr, CwAudioChannel.WebSdr, "cwWindow.connectTheWebSDRWindow"),
        })
        {
            ToolTip.SetTip(button, Loc.S(help));
            ToolTip.SetShowOnDisabled(button, true);
            button.Click += (_, _) =>
            {
                _store.Channel = channel;
                Refresh();   // the pressed one stays down
            };
        }
        Upload.IsCheckedChanged += (_, _) =>
        {
            if (!_updating)
            {
                _uploader.IsEnabled = Upload.IsChecked == true;
            }
        };

        _empty.Children.Add(new TextBlock
        {
            Text = Loc.S("ft8List.noDecodesYet"), FontSize = 18, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
        });
        _empty.Children.Add(new TextBlock
        {
            Text = Loc.F("ft8List.decodedMessagesWill", mode, mode), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = 0.7,
        });
        var list = new ItemsControl
        {
            ItemsSource = Rows,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<Ft8Spot>((spot, _) => spot is null ? null : new Row(Cells(spot), header: false)),
        };
        // The scroll bar is always there, so it doesn't lie on the last column.
        _scroller = new ScrollViewer { Content = list, AllowAutoHide = false };
        var header = new Row(
            [Loc.S("ft8List.time"), Loc.S("ft8List.source"), Loc.S("ft8List.freqMHz"), "SNR", "DT", Loc.S("common.message"), Loc.S("aprsListWindow.callsign"), Loc.S("ft8List.grid")],
            header: true);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*"), RowSpacing = 8, Margin = new Thickness(12) };
        foreach (var (row, control) in new Control[]
        {
            Line("Auto,*,Auto", Status, _lastCycle, Next),
            Line("Auto,*", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { Main, Sub, Sdr } }, Note),
            Line("Auto,*,Auto", Upload, UploadStatus, Map),
            header,
            new Panel { Children = { _scroller, _empty } },
        }.Index())
        {
            Grid.SetRow(control, row);
            root.Children.Add(control);
        }
        _lastCycle.HorizontalAlignment = HorizontalAlignment.Right;
        Content = root;

        _store.Changed += Refresh;
        _store.SpotsRecorded += Add;
        _uploader.Changed += Refresh;
        _tickTimer.Tick += (_, _) =>
        {
            _store.RefreshSubAudio();
            Refresh();
        };
        _tickTimer.Start();
        Closed += (_, _) =>
        {
            _tickTimer.Stop();
            _store.Changed -= Refresh;
            _store.SpotsRecorded -= Add;
            _uploader.Changed -= Refresh;
        };
        Rows.AddRange(_store.Spots.Reverse().Take(MaxRows));
        Refresh();
    }

    private static Grid Line(string columns, params Control[] controls)
    {
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), ColumnSpacing = 14 };
        foreach (var (column, control) in controls.Index())
        {
            Grid.SetColumn(control, column);
            line.Children.Add(control);
        }
        return line;
    }

    /// A slot's messages, at the top. Someone reading further down stays there.
    private void Add(IReadOnlyList<Ft8Spot> spots)
    {
        var reading = _scroller.Offset.Y > 0;
        Rows.InsertRange(0, spots);
        if (Rows.Count > MaxRows)
        {
            Rows.RemoveRange(MaxRows, Rows.Count - MaxRows);
        }
        if (reading)
        {
            var offset = _scroller.Offset.Y + spots.Count * RowHeight;
            Dispatcher.UIThread.Post(() => _scroller.Offset = new Vector(0, offset), DispatcherPriority.Background);
        }
    }

    /// Everything but the rows; once a second at least.
    private void Refresh()
    {
        _updating = true;
        try
        {
            ShowStatus();
            ShowSource();
            ShowUpload();
        }
        finally
        {
            _updating = false;
        }
        _empty.IsVisible = Rows.Count == 0 && _store.Spots.Count == 0;
    }

    private void ShowStatus()
    {
        (Status.Text, Status.Foreground) = _store.CycleStatus switch
        {
            Ft8CycleStatus.Accumulating when (_store.Channel == CwAudioChannel.WebSdr ? _source.IsActive : _rig().HasAudio) => (Loc.S("ft8List.receiving"), Blue),
            Ft8CycleStatus.Decoding => (Loc.S("ft8List.decoding"), Orange),
            _ => (Loc.S("ft8List.idle"), Brushes.Gray),
        };
        _lastCycle.Text = _store.LastCycleCompletedAt is { } at ? Loc.F("ft8List.lastCycle", at.ToLocalTime().ToString("T")) : "";
        // Rounded up: FT4's 7.5 s count 8…1.
        var slot = _store.Mode.SlotSeconds();
        Next.Text = Loc.F("ft8List.nextInS", (int)Math.Ceiling(slot - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 % slot));
    }

    private void ShowSource()
    {
        var rig = _rig();
        var sub = _store.Channel == CwAudioChannel.Sub;
        var sdr = _store.Channel == CwAudioChannel.WebSdr;
        var noSub = !_store.IsSubAudioAvailable ? Loc.S("cwWindow.noSUBAudioThe")
            : rig.SingleReceive == true ? Loc.S("cwWindow.sUBIsOffThe") : null;
        (Main.IsChecked, Sub.IsChecked, Sdr.IsChecked) = (!sub && !sdr, sub, sdr);
        Sub.IsEnabled = noSub is null || sub;
        ToolTip.SetTip(Sub, noSub ?? Loc.S("cwWindow.decodeTheRigsSUB"));
        if (sdr)
        {
            Note.Text = SdrTexts.SourceProblem(_source)
                ?? (_source.Mode is { } other and not RigMode.Usb ? Loc.F("ft8List.kiwiNeedsUSB", other.DisplayName(), _store.Mode.Name()) : "");
            return;
        }
        Note.Text = !rig.HasAudio ? Loc.S("desktopFt8.noAudio")
            : sub && noSub is not null ? noSub
            : (sub ? rig.SubMode : rig.MainMode) is { } mode and not (RigMode.Usb or RigMode.DataUsb)
                ? Loc.F("desktopFt8.needsUsb", sub ? "SUB" : "MAIN", mode.DisplayName(), _store.Mode.Name())
            : "";
    }

    private void ShowUpload()
    {
        var station = _uploader.StationIsSet;
        Upload.IsEnabled = Map.IsVisible = station;
        Upload.IsChecked = _uploader.IsEnabled;
        if (station)
        {
            Map.NavigateUri = new Uri("https://pskreporter.info/pskmap.html?callsign=" + Uri.EscapeDataString(_callsign().Trim().ToUpperInvariant()));
        }
        var text = "";
        if (!station)
        {
            text = Loc.S("ft8List.setYourCallsignAnd");
        }
        else if (_uploader.IsEnabled && _uploader.LastError is { } error)
        {
            text = Loc.F("ft8List.uploadFailed", error);
        }
        else if (_uploader.IsEnabled)
        {
            text = Loc.F("ft8List.pskQueuedSent", _uploader.PendingCount, _uploader.SentThisSession);
            if (_uploader.LastUploadAt is { } last)
            {
                text = Loc.F("ft8List.pskWithLastUpload", text, last.ToLocalTime().ToString("t"));
            }
            if (_uploader.NextUploadAt is { } next)
            {
                text = Loc.F("ft8List.pskWithNextUpload", text, next.ToLocalTime().ToString("t"));
            }
        }
        UploadStatus.Text = text;
        var failed = station && _uploader is { IsEnabled: true, LastError: not null };
        UploadStatus.Opacity = failed ? 1 : 0.7;
        if (failed)
        {
            UploadStatus.Foreground = Brushes.OrangeRed;
        }
        else
        {
            UploadStatus.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    internal static string[] Cells(Ft8Spot spot) =>
    [
        spot.UtcTimestamp.ToLocalTime().ToString("T"),
        spot.Channel.Title(),
        (spot.AbsoluteFrequencyHz / 1e6).ToString("0.0000", CultureInfo.InvariantCulture),
        spot.SnrDb > 0 ? $"+{spot.SnrDb}" : spot.SnrDb.ToString(CultureInfo.InvariantCulture),
        spot.DtSeconds.ToString("+0.0;-0.0;+0.0", CultureInfo.InvariantCulture),
        spot.MessageText,
        spot.SpottedCallsign ?? "",
        spot.SpottedGrid ?? "",
    ];

    private sealed class Row : Grid
    {
        public Row(string[] cells, bool header)
        {
            ColumnDefinitions = new ColumnDefinitions("90,66,88,36,38,*,88,78");
            ColumnSpacing = 8;
            Height = RowHeight;
            Margin = new Thickness(0, 0, 20, 0);
            foreach (var (column, cell) in cells.Index())
            {
                var text = new TextBlock
                {
                    Text = cell, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = column is >= 2 and <= 4 ? TextAlignment.Right : TextAlignment.Left,
                };
                if (header)
                {
                    text.FontWeight = FontWeight.SemiBold;
                }
                else if (column is >= 2 and <= 5)
                {
                    (text.FontFamily, text.FontSize) = (Mono, 13);
                }
                if (column == 5)
                {
                    text.Margin = new Thickness(8, 0, 0, 0);
                }
                SetColumn(text, column);
                Children.Add(text);
            }
        }
    }
}
