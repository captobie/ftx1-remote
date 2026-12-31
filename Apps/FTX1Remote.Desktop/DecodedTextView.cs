using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The decoded text of the CW and RTTY/PSK windows, following the newest unless scrolled
/// back. Callsigns are coloured by whether they are worked, and a click on one is
/// <see cref="CallClicked"/>; what this station sent is red.
internal sealed class DecodedTextView : UserControl
{
    private static readonly FontFamily Mono = new("DejaVu Sans Mono, Liberation Mono, monospace");
    private static readonly Cursor Hand = new(StandardCursorType.Hand);
    private static readonly IBrush Sent = new SolidColorBrush(Color.Parse("#E0483E"));

    /// A stretch of text, sent or received, and where in the text it begins.
    private readonly record struct Piece(int Start, string Text, bool IsSent);

    private readonly WorkedStationsStore _worked;
    private readonly Func<string> _ownCall;
    private readonly ScrollViewer _scroller;
    private readonly TextBlock _placeholder;
    private string _shownText = "";
    private string _shownTentative = "";
    /// How much of the text the finished blocks hold.
    private int _finished;

    public DecodedTextView(string placeholder, Func<string> ownCall, WorkedStationsStore worked)
    {
        (_ownCall, _worked) = (ownCall, worked);
        _placeholder = new TextBlock
        {
            Text = placeholder, FontSize = 18, TextWrapping = TextWrapping.Wrap, Opacity = 0.6, IsHitTestVisible = false, Margin = new Thickness(12),
        };
        _scroller = new ScrollViewer { Content = Blocks, Padding = new Thickness(12), AllowAutoHide = false };
        Content = new Panel { Children = { _placeholder, _scroller } };
    }

    /// A callsign was clicked.
    public event Action<string>? CallClicked;

    /// The text in blocks of some lines: laying out hours of it anew for each character
    /// would keep a Raspberry Pi busy, so only the last one changes.
    internal StackPanel Blocks { get; } = new();
    internal const int BlockLength = 600;
    /// What the colours mean, for the window to put somewhere.
    internal WrapPanel Legend { get; } = new() { ItemSpacing = 14, LineSpacing = 2 };

    /// <paramref name="tentative"/> isn't final yet: dim, and replaced by each update.
    public void Show(IReadOnlyList<(string Text, bool IsSent)> runs, string tentative = "")
    {
        var text = string.Concat(runs.Select(r => r.Text));
        if (text == _shownText && tentative == _shownTentative)
        {
            return;
        }
        _shownTentative = tentative;
        // Scrolled back to read: stay there.
        var following = _scroller.Offset.Y >= _scroller.Extent.Height - _scroller.Viewport.Height - 4;
        _placeholder.IsVisible = text.Length == 0 && tentative.Length == 0;
        if (_finished > text.Length || !text.AsSpan(0, _finished).SequenceEqual(_shownText.AsSpan(0, Math.Min(_finished, _shownText.Length))))
        {
            Blocks.Children.Clear();
            _finished = 0;
        }
        _shownText = text;
        while (text.Length - _finished > BlockLength && text.IndexOfAny([' ', '\n'], _finished + BlockLength) is var end and >= 0)
        {
            Fill(LastBlock(), Pieces(runs, _finished, end), "");
            Blocks.Children.Add(Block());
            _finished = end + 1;
        }
        Fill(LastBlock(), Pieces(runs, _finished, text.Length), tentative);
        ShowLegend();
        if (following)
        {
            Dispatcher.UIThread.Post(_scroller.ScrollToEnd, DispatcherPriority.Background);
        }
    }

    /// The log or the band changed: the colours are in the text.
    public void ShowWorked()
    {
        foreach (var block in Blocks.Children.OfType<SelectableTextBlock>())
        {
            Fill(block, block.Tag as List<Piece> ?? [], block == Blocks.Children[^1] ? _shownTentative : "");
        }
        ShowLegend();
    }

    private static List<Piece> Pieces(IReadOnlyList<(string Text, bool IsSent)> runs, int from, int to)
    {
        var pieces = new List<Piece>();
        var at = 0;
        foreach (var (text, isSent) in runs)
        {
            var (start, end) = (Math.Max(from, at), Math.Min(to, at + text.Length));
            if (end > start)
            {
                pieces.Add(new Piece(start - from, text[(start - at)..(end - at)], isSent));
            }
            at += text.Length;
        }
        return pieces;
    }

    /// The callsigns in received text. It may be in small letters (PSK).
    private IEnumerable<(int Start, string Call)> Calls(Piece piece) => piece.IsSent ? []
        : CwCallsigns.Find(piece.Text.ToUpperInvariant(), _ownCall()).Select(c => (c.Start, piece.Text.Substring(c.Start, c.Length)));

    private void Fill(SelectableTextBlock block, List<Piece> pieces, string tentative)
    {
        block.Tag = pieces;
        var inlines = new InlineCollection();
        foreach (var piece in pieces)
        {
            var at = 0;
            foreach (var (start, call) in Calls(piece))
            {
                if (start > at)
                {
                    inlines.Add(new Run(piece.Text[at..start]));
                }
                inlines.Add(new Run(call)
                {
                    Foreground = QsoLogPane.ColorOf(_worked.Worked.StatusOf(call.ToUpperInvariant(), _worked.Band)), TextDecorations = TextDecorations.Underline,
                });
                at = start + call.Length;
            }
            if (at < piece.Text.Length)
            {
                var rest = new Run(piece.Text[at..]);
                if (piece.IsSent)
                {
                    rest.Foreground = Sent;
                }
                inlines.Add(rest);
            }
        }
        if (tentative.Length > 0)
        {
            inlines.Add(new Run(tentative) { Foreground = new SolidColorBrush((Foreground as ISolidColorBrush)?.Color ?? Colors.Gray, 0.5) });
        }
        if (inlines.Count == 0)
        {
            inlines.Add(new Run(""));
        }
        block.Inlines = inlines;
    }

    private SelectableTextBlock Block()
    {
        var block = new SelectableTextBlock { FontFamily = Mono, FontSize = 20, TextWrapping = TextWrapping.Wrap };
        // Selecting text takes the events for itself.
        block.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left && block.SelectedText.Length == 0 && CallAt(block, e.GetPosition(block)) is { } call)
            {
                CallClicked?.Invoke(call);
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        block.PointerMoved += (_, e) =>
        {
            var call = CallAt(block, e.GetPosition(block));
            var tip = call is null ? null : Loc.F("cwWindow.useXAsTheir", call);
            if (tip != ToolTip.GetTip(block) as string)
            {
                block.Cursor = call is null ? null : Hand;
                ToolTip.SetTip(block, tip);
            }
        };
        return block;
    }

    private string? CallAt(SelectableTextBlock block, Point point)
    {
        var hit = block.TextLayout.HitTestPoint(point);
        if (!hit.IsInside || block.Tag is not List<Piece> pieces)
        {
            return null;
        }
        foreach (var piece in pieces)
        {
            foreach (var (start, call) in Calls(piece))
            {
                if (hit.TextPosition >= piece.Start + start && hit.TextPosition < piece.Start + start + call.Length)
                {
                    return call.ToUpperInvariant();
                }
            }
        }
        return null;
    }

    private SelectableTextBlock LastBlock()
    {
        if (Blocks.Children.Count == 0)
        {
            Blocks.Children.Add(Block());
        }
        return (SelectableTextBlock)Blocks.Children[^1];
    }

    /// Whether the colours need explaining: there is text, and a log.
    private void ShowLegend()
    {
        Legend.IsVisible = _shownText.Length > 0 && _worked.Problem is null;
        var titles = new[]
        {
            (WorkedStations.Status.ThisBand, Loc.F("cwWindow.workedOnX", _worked.Band ?? Loc.S("cwWindow.thisBand"))),
            (WorkedStations.Status.OtherBand, Loc.S("cwWindow.workedOtherBand")),
            (WorkedStations.Status.Never, Loc.S("common.new")),
        };
        if (Legend.Children.Count == titles.Length)
        {
            ((TextBlock)((StackPanel)Legend.Children[0]).Children[1]).Text = titles[0].Item2;
            return;
        }
        foreach (var (status, title) in titles)
        {
            Legend.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 5,
                Children =
                {
                    new Ellipse { Width = 8, Height = 8, Fill = QsoLogPane.ColorOf(status), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = title, FontSize = 12 },
                },
            });
        }
    }
}
