using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.DxCluster;

namespace FTX1Remote.Desktop.Controls;

/// The SDR's pictures (waterfall, scope, 3D view) with what goes over them: the bands, the Kiwi's own station labels and
/// the DX cluster's spots. A strip is laid out again only when its view or contents change,
/// not with every row of the picture.
public sealed class SdrView : Grid
{
    private static readonly Color Seen = Color.FromRgb(0, 160, 170), SeenAgain = Color.FromRgb(0, 200, 230);

    private const double DividerHeight = 7;

    private readonly LocalSdrModel _model;
    private readonly LocalSdrData _settings;
    private readonly Action _save;
    private readonly DxSpotStore _spots;
    private readonly Func<bool> _technician;
    private readonly DispatcherTimer _ask = new();
    private (double Low, double Span, int Zoom, int Width, int Generation)? _asked;
    private (double Low, double Span, double Width, int Version)? _labelsShown;
    private (double Low, double Span, double Width)? _spotsShown;
    private (KiwiWaterfallGeometry, LocalSdrModel.WaterfallView?, double)? _scaleShown;

    internal SdrBandBar BandBar { get; } = new();
    internal SdrTagStrip Labels { get; } = new(KiwiDxLabelLayout.Height, 5, Loc.S("localSdr.dxLabels.toggle"));
    internal SdrTagStrip Spots { get; } = new(DxSpotLayout.Height, 6, Loc.S("localSdr.spots.toggle"));
    internal KiwiWaterfall Waterfall { get; }
    internal SdrScope Scope { get; }
    internal SdrPanadapter Panadapter { get; }
    /// Between the waterfall and the picture over it: dragged to share the room.
    internal GridSplitter Divider { get; } = new() { Height = DividerHeight, MinHeight = 0, ResizeDirection = GridResizeDirection.Rows, Background = new SolidColorBrush(Color.FromRgb(60, 60, 60)) };
    internal Grid Pictures { get; } = new();
    internal SdrScale Scale { get; }

    /// What the strips take, for the window's smallest size.
    public double StripsHeight => new Control[] { BandBar, Labels, Spots, Scale }.Where(strip => strip.IsVisible).Sum(strip => strip.Height);

    /// <paramref name="save"/>: the divider was moved.
    public SdrView(LocalSdrModel model, LocalSdrData settings, Action save, DxSpotStore spots, Func<string> placeholder, Func<bool> technician)
    {
        (_model, _settings, _save, _spots, _technician) = (model, settings, save, spots, technician);
        Waterfall = new KiwiWaterfall(model, placeholder);
        Scope = new SdrScope(model, placeholder);
        Panadapter = new SdrPanadapter(model, placeholder);
        Scale = new SdrScale(model);
        Pictures.RowDefinitions = new RowDefinitions("*,Auto,*");
        Pictures.Children.AddRange([Panadapter, Scope, Divider, Waterfall]);
        SetRow(Divider, 1);
        SetRow(Waterfall, 2);
        Divider.DragCompleted += (_, _) =>
        {
            var (upper, lower) = (Pictures.RowDefinitions[0].ActualHeight, Pictures.RowDefinitions[2].ActualHeight);
            _settings.PanadapterFraction = Math.Clamp(upper / Math.Max(1, upper + lower), 0.15, 0.85);
            _save();
            ShowPictures();
        };
        ShowPictures();
        RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto");
        foreach (var (row, control) in new Control[] { BandBar, Labels, Spots, Pictures, Scale }.Index())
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

    /// Which pictures there are and how they share the height, from the settings.
    public void ShowPictures()
    {
        var mode = _settings.Display;
        Panadapter.IsVisible = mode is KiwiDisplayMode.Panadapter or KiwiDisplayMode.Both;
        Scope.IsVisible = mode is KiwiDisplayMode.Scope or KiwiDisplayMode.ScopeBoth;
        Waterfall.IsVisible = mode is KiwiDisplayMode.Waterfall or KiwiDisplayMode.Both or KiwiDisplayMode.ScopeBoth;
        var both = Divider.IsVisible = Waterfall.IsVisible && (Panadapter.IsVisible || Scope.IsVisible);
        var share = Math.Clamp(_settings.PanadapterFraction, 0.15, 0.85);
        GridLength Row(bool visible, double part) => visible ? new(both ? part : 1, GridUnitType.Star) : new(0);
        Pictures.RowDefinitions[0].Height = Row(Panadapter.IsVisible || Scope.IsVisible, share);
        Pictures.RowDefinitions[2].Height = Row(Waterfall.IsVisible, 1 - share);
        Panadapter.Shape = new KiwiPanadapterProjection(_settings.PanadapterDepth, _settings.PanadapterRise, _settings.PanadapterHeight, _settings.PanadapterBackScale);
        Redraw();
    }

    /// The dial, the passband or the view moved.
    public void Redraw()
    {
        foreach (var picture in All)
        {
            picture.Redraw();
        }
    }

    private SdrPicture[] All => [Panadapter, Scope, Waterfall];

    /// The Integrated View's TX line; <paramref name="moved"/> null = it can't be moved.
    public void ShowTransmit((long Hz, bool Keyed)? transmit, Action<long>? moved)
    {
        foreach (var picture in All)
        {
            (picture.Transmit, picture.TransmitMoved) = (transmit, moved);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _model.PictureChanged += Refresh;
        _model.DxLabels.Changed += Refresh;
        _spots.Changed += RefreshSpots;
        Pictures.SizeChanged += PicturesResized;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _model.PictureChanged -= Refresh;
        _model.DxLabels.Changed -= Refresh;
        _spots.Changed -= RefreshSpots;
        Pictures.SizeChanged -= PicturesResized;
        _ask.Stop();
    }

    private void PicturesResized(object? sender, SizeChangedEventArgs e) => Refresh();

    /// Lays the spots out again, also because they fade.
    public void RefreshSpots()
    {
        _spotsShown = null;
        Refresh();
    }

    /// The view, the session or a strip's contents may have changed.
    public void Refresh()
    {
        var view = SdrPicture.FrameOf(_model);
        var width = Pictures.Bounds.Width;
        if (_scaleShown != (_model.Geometry, view, width))
        {
            _scaleShown = (_model.Geometry, view, width);
            Scale.InvalidateVisual();
        }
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
            Waterfall.Marks = Scope.Marks = [];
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
        Waterfall.Marks = Scope.Marks = [.. tags.Select(tag => (double)tag.Spot.FrequencyHz)];
    }
}
