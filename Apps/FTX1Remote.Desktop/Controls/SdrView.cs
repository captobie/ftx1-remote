using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.DxCluster;

namespace FTX1Remote.Desktop.Controls;

/// The SDR's waterfall with what goes over it: the bands, the Kiwi's own station labels and
/// the DX cluster's spots. A strip is laid out again only when its view or contents change,
/// not with every row of the picture.
public sealed class SdrView : Grid
{
    private static readonly Color Seen = Color.FromRgb(0, 160, 170), SeenAgain = Color.FromRgb(0, 200, 230);

    private readonly LocalSdrModel _model;
    private readonly DxSpotStore _spots;
    private readonly Func<bool> _technician;
    private readonly DispatcherTimer _ask = new();
    private (double Low, double Span, int Zoom, int Width, int Generation)? _asked;
    private (double Low, double Span, double Width, int Version)? _labelsShown;
    private (double Low, double Span, double Width)? _spotsShown;

    internal SdrBandBar BandBar { get; } = new();
    internal SdrTagStrip Labels { get; } = new(KiwiDxLabelLayout.Height, 5, Loc.S("localSdr.dxLabels.toggle"));
    internal SdrTagStrip Spots { get; } = new(DxSpotLayout.Height, 6, Loc.S("localSdr.spots.toggle"));
    internal KiwiWaterfall Waterfall { get; }

    /// What the strips take, for the window's smallest size.
    public double StripsHeight => new Control[] { BandBar, Labels, Spots }.Where(strip => strip.IsVisible).Sum(strip => strip.Height);

    public SdrView(LocalSdrModel model, DxSpotStore spots, Func<string> placeholder, Func<bool> technician)
    {
        (_model, _spots, _technician) = (model, spots, technician);
        Waterfall = new KiwiWaterfall(model, placeholder);
        RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*");
        foreach (var (row, control) in new Control[] { BandBar, Labels, Spots, Waterfall }.Index())
        {
            SetRow(control, row);
            Children.Add(control);
        }
        _ask.Tick += (_, _) =>
        {
            if (_asked is { } wanted)
            {
                _model.RequestDxLabels(wanted.Low, wanted.Low + wanted.Span, wanted.Zoom, wanted.Width);
            }
            // The schedules, unless something changes first.
            _ask.Interval = TimeSpan.FromMinutes(5);
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _model.PictureChanged += Refresh;
        _model.DxLabels.Changed += Refresh;
        _spots.Changed += RefreshSpots;
        Waterfall.SizeChanged += WaterfallResized;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _model.PictureChanged -= Refresh;
        _model.DxLabels.Changed -= Refresh;
        _spots.Changed -= RefreshSpots;
        Waterfall.SizeChanged -= WaterfallResized;
        _ask.Stop();
    }

    private void WaterfallResized(object? sender, SizeChangedEventArgs e) => Refresh();

    /// Lays the spots out again, also because they fade.
    public void RefreshSpots()
    {
        _spotsShown = null;
        Refresh();
    }

    /// The view, the session or a strip's contents may have changed.
    public void Refresh()
    {
        var view = Waterfall.Frame;
        var width = Waterfall.Bounds.Width;
        BandBar.IsVisible = view is not null;
        BandBar.Show(_model.Geometry, view, width, _technician());
        ShowLabels(view, width);
        ShowSpots(view, width);
    }

    private (double Low, double Span) Range(LocalSdrModel.WaterfallView view) =>
        (_model.Geometry.HzAtColumn(0, view.Start, view.Zoom), _model.Geometry.SpanHz(view.Zoom));

    /// It also asks for the labels: once a pan or zoom has settled, when the Kiwi's list
    /// changed, and every five minutes.
    private void ShowLabels(LocalSdrModel.WaterfallView? view, double width)
    {
        var store = _model.DxLabels;
        var on = store.Enabled && !_model.IsRtl && _model.Waterfall == LocalSdrModel.WaterfallState.Running && view is not null;
        Labels.IsVisible = on;
        if (!on || width <= 0)
        {
            (_asked, _labelsShown) = (null, null);
            _ask.Stop();
            return;
        }
        var (low, span) = Range(view!.Value);
        var wanted = (low, span, view.Value.Zoom, (int)width, store.Generation);
        if (_asked != wanted)
        {
            _asked = wanted;
            _ask.Stop();
            _ask.Interval = TimeSpan.FromMilliseconds(350);
            _ask.Start();
        }
        if (_labelsShown == (low, span, width, store.Version))
        {
            return;
        }
        _labelsShown = (low, span, width, store.Version);
        Labels.Show([.. KiwiDxLabelLayout.Place(store.Labels, hz => (hz - low) / span * width, width, SdrTagStrip.LetterWidth).Select(tag =>
        {
            var color = store.ColorFor(tag.Label);
            return new SdrTag(tag.X, tag.Box, KiwiDxLabelLayout.Title(tag.Label), Color.FromRgb(color.R, color.G, color.B),
                tag.Label.IsOffSchedule ? 0.5 : 1, KiwiDxLabelLayout.Detail(tag.Covered), () => TuneTo(tag.Label),
                [.. tag.Covered.Select(label => (KiwiDxLabelLayout.Detail([label]), (Action)(() => TuneTo(label))))]);
        })]);

        void TuneTo(KiwiDxLabel label) => _model.TuneToSpot(label.FrequencyHz, label.Mode);
    }

    private void ShowSpots(LocalSdrModel.WaterfallView? view, double width)
    {
        var on = _spots.Enabled && view is not null;
        Spots.IsVisible = on;
        if (!on || width <= 0)
        {
            _spotsShown = null;
            Waterfall.Marks = [];
            return;
        }
        var (low, span) = Range(view!.Value);
        if (_spotsShown == (low, span, width))
        {
            return;
        }
        _spotsShown = (low, span, width);
        var now = DateTime.UtcNow;
        var tags = DxSpotLayout.Place(_spots.SpotsIn(low, low + span), hz => (hz - low) / span * width, width, SdrTagStrip.LetterWidth);
        Spots.Show([.. tags.Select(tag =>
        {
            var spot = tag.Spot;
            void Tune() => _model.TuneToSpot((int)spot.TuneFrequencyHz, spot.KiwiMode);
            return new SdrTag(tag.X, tag.Box, spot.DxCall, spot.Count > 1 ? SeenAgain : Seen, DxSpotLayout.Opacity(now - spot.ReceivedAtUtc),
                SdrTexts.Detail(spot, now), Tune, [(Loc.S("localSdr.spots.tune"), Tune)]);
        })], _spots.Status == DxSpotStore.State.Connected ? Loc.S("localSdr.spots.noneInView") : "");
        Waterfall.Marks = [.. tags.Select(tag => (double)tag.Spot.FrequencyHz)];
    }
}
