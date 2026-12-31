using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// Which receiver's packets a window shows.
internal sealed class AprsSourceBar : StackPanel
{
    private readonly List<(ToggleButton Button, AprsSource? Source)> _choices = [];
    private AprsSource? _source;

    public event Action? Changed;

    public AprsSourceBar()
    {
        (Orientation, Spacing) = (Orientation.Horizontal, 4);
        foreach (var source in new AprsSource?[] { null, AprsSource.Main, AprsSource.Sub })
        {
            var button = new ToggleButton { Content = source is { } side ? AprsTexts.Source(side) : Loc.S("common.all"), IsChecked = source is null };
            button.Click += (_, _) =>
            {
                _source = source;
                foreach (var choice in _choices)
                {
                    choice.Button.IsChecked = choice.Source == source;
                }
                Changed?.Invoke();
            };
            _choices.Add((button, source));
            Children.Add(button);
        }
    }

    public bool Shows(AprsSource source) => _source is null || _source == source;

    internal ToggleButton Button(AprsSource? source) => _choices.Single(c => c.Source == source).Button;
}

/// The decoded stations (S.LIST) or messages (M.LIST), newest first, with what is being
/// sent below: the Windows app's AprsListWindow. One for each.
public sealed class AprsListWindow : Window
{
    private const double RowHeight = 28;
    private static readonly FontFamily Mono = new("DejaVu Sans Mono, Liberation Mono, monospace");
    private const string StationColumns = "96,48,160,64,*,104", MessageColumns = "92,92,48,*,170,104";

    private readonly AprsListKind _kind;
    private readonly AprsStore _store;
    private readonly AprsMessaging _messaging;
    private readonly AprsTransmitter _transmitter;
    private readonly AprsSettings _settings;
    /// The lists are a hub's, and nothing is sent.
    private readonly Func<bool> _throughHub;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly ScrollViewer _scroller;
    private readonly ItemsControl _list;
    private readonly StackPanel _empty = new() { Spacing = 6, MaxWidth = 440, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    internal AprsSourceBar Source { get; } = new();
    internal TextBlock Count { get; } = new() { Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
    internal Button NewMessage { get; } = new() { Content = Loc.S("aprsMessageList.newMessage") };
    internal TextBlock EmptyHint { get; } = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = 0.7 };
    internal Button Beacon { get; } = new() { Content = Loc.S("aprsTransmit.beaconNow") };
    internal TextBlock Sending { get; } = new() { Text = Loc.S("aprsTransmit.sending"), Foreground = Brushes.Red, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    internal TextBlock Status { get; } = new() { Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    internal TextBlock Next { get; } = new() { Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
    internal Button Settings { get; } = new() { Content = Loc.S("aprsTransmit.openSettings") };
    internal ComposeWindow? Compose { get; private set; }

    /// Settings → APRS is wanted.
    public event Action? SettingsRequested;

    public AprsListWindow(AprsListKind kind, AprsStore store, AprsMessaging messaging, AprsTransmitter transmitter, AprsSettings settings, Func<bool> throughHub)
    {
        (_kind, _store, _messaging, _transmitter, _settings, _throughHub) = (kind, store, messaging, transmitter, settings, throughHub);
        var stations = kind == AprsListKind.Stations;
        Title = Loc.S(stations ? "aprsListWindow.aPRSStations" : "aprsListWindow.aPRSMessages");
        (Width, Height, MinWidth, MinHeight) = (920, 480, 740, 300);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);

        NewMessage.IsVisible = !stations;
        ToolTip.SetTip(NewMessage, Loc.S("aprsMessageList.newMessageHelp"));
        NewMessage.Click += (_, _) => Write("");
        ToolTip.SetTip(Beacon, Loc.S("aprsTransmit.beaconNowHelp"));
        ToolTip.SetShowOnDisabled(Beacon, true);
        Beacon.Click += (_, _) => _messaging.BeaconNow();
        Settings.Click += (_, _) => SettingsRequested?.Invoke();
        Source.Changed += Refresh;

        _empty.Children.Add(new TextBlock
        {
            Text = Loc.S(stations ? "aprsListWindow.noStationsHeard" : "aprsListWindow.noMessages"),
            FontSize = 18, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
        });
        _empty.Children.Add(EmptyHint);
        _list = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<object>((item, _) => item switch
            {
                AprsStation station => new StationRow(station, this),
                AprsMessage message => new MessageRow(message, this),
                _ => null,
            }),
        };
        // The scroll bar is always there, so it doesn't lie on the last column.
        _scroller = new ScrollViewer { Content = _list, AllowAutoHide = false, VerticalScrollBarVisibility = ScrollBarVisibility.Visible };
        var header = stations
            ? new Row(StationColumns, "aprsListWindow.callsign", "aprsListWindow.source", "aprsListWindow.position", "aprsListWindow.symbol", "common.comment", "aprsListWindow.lastHeard")
            : new Row(MessageColumns, "aprsListWindow.from", "aprsListWindow.to", "aprsListWindow.source", "aprsListWindow.message", "aprsMessageList.status", "aprsListWindow.received");

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(12) };
        foreach (var (row, control) in new Control[]
        {
            Line("Auto,*,Auto", Source, Count, NewMessage),
            header,
            new Panel { Children = { _scroller, _empty } },
            Line("Auto,Auto,*,Auto,Auto", Beacon, Sending, Status, Next, Settings),
        }.Index())
        {
            Grid.SetRow(control, row);
            root.Children.Add(control);
        }
        Count.HorizontalAlignment = HorizontalAlignment.Right;
        Content = root;

        _store.Changed += Refresh;
        _messaging.Changed += ShowTransmit;
        _transmitter.Changed += ShowTransmit;
        _timer.Tick += (_, _) =>
        {
            foreach (var row in _list.GetVisualDescendants().OfType<Row>())
            {
                row.ShowAge();
            }
        };
        _timer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _store.Changed -= Refresh;
            _messaging.Changed -= ShowTransmit;
            _transmitter.Changed -= ShowTransmit;
        };
        Refresh();
    }

    /// For the tests: what the list holds.
    internal IReadOnlyList<object> Items { get; private set; } = [];

    public void Refresh()
    {
        var stations = _kind == AprsListKind.Stations;
        var first = (int)(_scroller.Offset.Y / RowHeight);
        var reading = _scroller.Offset.Y > 0 && first < Items.Count ? Key(Items[first]) : null;
        Items = stations
            ? [.. _store.Stations.Where(s => Source.Shows(s.Source)).OrderByDescending(s => s.LastHeardAt)]
            : [.. _store.Messages.Where(m => Source.Shows(m.Source)).OrderByDescending(m => m.ReceivedAt)];
        _list.ItemsSource = Items;
        // Someone reading further down stays there.
        if (reading is not null && Items.ToList().FindIndex(i => Key(i) == reading) is >= 0 and var now && now != first)
        {
            var offset = _scroller.Offset.Y + (now - first) * RowHeight;
            Dispatcher.UIThread.Post(() => _scroller.Offset = new Vector(0, offset), DispatcherPriority.Background);
        }

        var total = stations ? _store.Stations.Count : _store.Messages.Count;
        Count.Text = Items.Count == total
            ? Loc.P(stations ? "aprsListWindow.stationCount" : "aprsListWindow.messageCount", total)
            : Loc.P(stations ? "aprsListWindow.stationsShown" : "aprsListWindow.messagesShown", total, Items.Count);
        _empty.IsVisible = Items.Count == 0;
        EmptyHint.Text = _throughHub() && total == 0 ? Loc.S("hubClient.aprsFromHub")
            : !_throughHub() && !_settings.Decodes ? Loc.S("common.aPRSDecodingIsOff")
            : total > 0 ? Loc.S("aprsListWindow.nothingFromThisReceiver")
            : Loc.F(stations ? "aprsListWindow.decodedStationsAppearHere" : "aprsListWindow.decodedMessagesAppearHere", _settings.FrequencyHz / 1_000_000.0);
        ShowTransmit();

        static string Key(object item) => item is AprsStation station ? station.Callsign : ((AprsMessage)item).Id;
    }

    private void ShowTransmit()
    {
        var hub = _throughHub();
        var on = AprsTransmitSettings.Enabled && !hub;
        Beacon.IsEnabled = on;
        NewMessage.IsEnabled = !hub;
        Sending.IsVisible = _transmitter.IsTransmitting;
        Status.Text = hub ? Loc.S("hubClient.aprsReceiveOnly") : on ? _messaging.BeaconStatus : Loc.S("aprsTransmit.offHint");
        ToolTip.SetTip(Status, Status.Text);   // it may be cut off
        Next.Text = on && _messaging.NextBeaconAt is { } next ? Loc.F("aprsTransmit.nextBeacon", next.ToLocalTime().ToString("t")) : "";
        Settings.IsVisible = !on && !hub;
    }

    private void Write(string to)
    {
        Compose = new ComposeWindow(_messaging, to);
        _ = Compose.ShowDialog<bool>(this);
    }

    internal MenuFlyout Menu(object item)
    {
        var menu = new MenuFlyout();
        if (item is AprsMessage { Delivery: { } delivery } own)
        {
            var pending = delivery.State == AprsDeliveryState.Pending;
            Add(Loc.S(pending ? "aprsMessageList.cancelSending" : "aprsMessageList.sendAgain"), () =>
            {
                if (pending)
                {
                    _messaging.Cancel(own.Id);
                }
                else
                {
                    _messaging.Resend(own.Id);
                }
            });
            Add(Loc.F("aprsCompose.messageTo", own.To), () => Write(own.To));
        }
        else if (item is AprsMessage received)
        {
            Add(Loc.F("aprsMessageList.reply", received.From), () => Write(received.From));
        }
        else if (item is AprsStation station)
        {
            Add(Loc.F("aprsCompose.messageTo", station.Callsign), () => Write(station.Callsign));
        }
        return menu;

        void Add(string text, Action action)
        {
            var entry = new MenuItem { Header = text };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
    }

    private static Grid Line(string columns, params Control[] controls)
    {
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), ColumnSpacing = 12 };
        foreach (var (column, control) in controls.Index())
        {
            Grid.SetColumn(control, column);
            line.Children.Add(control);
        }
        return line;
    }

    private class Row : Grid
    {
        private DateTimeOffset _at;

        protected Row(string columns)
        {
            ColumnDefinitions = new ColumnDefinitions(columns);
            ColumnSpacing = 10;
            Height = RowHeight;
            Margin = new Thickness(0, 0, 20, 0);
            Background = Brushes.Transparent;   // a right click anywhere on it
        }

        /// The header.
        public Row(string columns, params string[] keys) : this(columns)
        {
            Margin = new Thickness(0, 0, 36, 0);   // the scroll bar's 16 too
            foreach (var key in keys)
            {
                Cell(Loc.S(key)).FontWeight = FontWeight.SemiBold;
            }
        }

        protected TextBlock Cell(string text, bool mono = false)
        {
            var cell = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            if (mono)
            {
                (cell.FontFamily, cell.FontSize) = (Mono, 13);
            }
            if (text.Length > 0)
            {
                ToolTip.SetTip(cell, text);   // it may be cut off
            }
            SetColumn(cell, Children.Count);
            Children.Add(cell);
            return cell;
        }

        protected void Age(DateTimeOffset at)
        {
            _at = at;
            ToolTip.SetTip(Cell(AprsTexts.Ago(DateTimeOffset.Now, at)), at.ToLocalTime().ToString("G", CultureInfo.CurrentCulture));
        }

        public void ShowAge() => ((TextBlock)Children[^1]).Text = AprsTexts.Ago(DateTimeOffset.Now, _at);
    }

    private sealed class StationRow : Row
    {
        public StationRow(AprsStation station, AprsListWindow window) : base(StationColumns)
        {
            Cell(station.Callsign, mono: true);
            Cell(AprsTexts.Source(station.Source));
            Cell(AprsTexts.Position(station), mono: true);
            Cell(station.SymbolTable + station.SymbolCode, mono: true);
            Cell(station.Comment ?? "");
            Age(station.LastHeardAt);
            ContextFlyout = window._throughHub() ? null : window.Menu(station);
        }
    }

    private sealed class MessageRow : Row
    {
        public MessageRow(AprsMessage message, AprsListWindow window) : base(MessageColumns)
        {
            Cell(message.From, mono: true);
            Cell(message.To, mono: true);
            Cell(message.Delivery is null ? AprsTexts.Source(message.Source) : "");
            Cell(message.Text);
            var status = Cell(message.Delivery is { } delivery ? AprsTexts.Delivery(delivery) : "");
            if (message.Delivery is { } own)
            {
                status.Foreground = own.State switch
                {
                    AprsDeliveryState.Pending => Brushes.Orange,
                    AprsDeliveryState.Acked => Brushes.Green,
                    AprsDeliveryState.Rejected or AprsDeliveryState.Failed => Brushes.OrangeRed,
                    _ => Brushes.Gray,
                };
            }
            Age(message.ReceivedAt);
            ContextFlyout = window._throughHub() ? null : window.Menu(message);
        }
    }
}

/// A new message: to whom, and up to 67 characters.
internal sealed class ComposeWindow : AskWindow
{
    public TextBox To { get; }
    public TextBox Text { get; } = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxLength = AprsOutgoing.MaxMessageLength };
    public TextBlock Problem { get; } = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed, IsVisible = false };

    public ComposeWindow(AprsMessaging messaging, string to) : base(Loc.S("aprsCompose.title"), new StackPanel { Spacing = 8 }, Loc.S("aprsCompose.send"))
    {
        To = new TextBox { Text = to, PlaceholderText = "N0CALL-9", MaxLength = 9 };
        AutomationProperties.SetName(To, Loc.S("common.to"));
        AutomationProperties.SetName(Text, Loc.S("common.message"));
        var count = FormPanel.Secondary("");
        Text.TextChanged += (_, _) => ShowCount();
        ShowCount();
        ((StackPanel)Asked).Children.AddRange(
        [
            new TextBlock { Text = Loc.S("common.to") }, To, new TextBlock { Text = Loc.S("common.message") }, Text, count, Problem, FormPanel.Secondary(Loc.S("aprsCompose.retryNote")),
        ]);
        Opened += (_, _) => (to.Length > 0 ? Text : To).Focus();
        Accept = () =>
        {
            var failure = messaging.Send(Text.Text ?? "", To.Text ?? "");
            (Problem.Text, Problem.IsVisible) = (failure?.Message(), failure is not null);
            return failure is null;
        };

        void ShowCount() => count.Text = Loc.F("aprsCompose.count", Text.Text?.Length ?? 0, AprsOutgoing.MaxMessageLength);
    }
}
