using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.DxCluster;
using FTX1RemoteWindows.Settings;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace FTX1RemoteWindows.Controls;

/// The SDR window's Kiwi waterfall — the Mac's LocalSDRWaterfallView: the
/// KiwiSDR's rows as a flat waterfall (LocalSdrModel.Bitmap), a 3D panadapter
/// (KiwiPanadapterView) or a spectrum scope (KiwiScopeView), alone or above the
/// waterfall with a draggable bar between, a frequency scale, the passband as a
/// translucent band with the dial line, and the mouse — click to tune, drag to
/// pan, scroll wheel to tune in the mode's steps; dragging the passband's
/// edges sets its width, dragging its middle tunes.
///
/// Everything is drawn in the *requested* view's frame while it has the
/// picture's zoom: the picture is offset to where its rows really are, so a
/// drag follows the mouse at once and the edge coming into view is black until
/// the Kiwi's rows (~150 ms later) fill it. During a zoom change the picture's
/// own frame is used until the first row at the new zoom. Per row only the
/// image is redrawn; the scale and passband layers are rebuilt when the
/// position, tuning or size changes.
public sealed class KiwiWaterfallView : UserControl
{
    private const double ScaleHeight = 20;
    private const double DividerHeight = 7;

    private readonly LocalSdrModel _model;
    private readonly CursorGrid _surface = new() { Background = new SolidColorBrush(Colors.Black) };
    private readonly Image _image = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly TranslateTransform _imageShift = new();
    private readonly Canvas _passbandLayer = new() { IsHitTestVisible = false };
    /// The Integrated View's transmit frequency (SetTransmitMarker): a red
    /// line with a "TX" tab, dashed while receiving, solid while transmitting.
    private readonly Canvas _transmitLayer = new() { IsHitTestVisible = false };
    private long? _transmitHz;
    private bool _transmitting;
    private (int Start, int Zoom, double Width, double Height, long Hz, bool Transmitting)? _transmitDrawn;
    /// Set = the marker can be moved: Alt-click puts TX there, dragging the
    /// marker moves it (10 Hz grid). Null = display only.
    public Action<long>? TransmitMoved { get; set; }
    private readonly Canvas _scale = new();
    private readonly KiwiBandBar _bandBar = new();
    // The Kiwi's own DX labels (KiwiDxLabels.cs): a strip above the spots'.
    private readonly RowDefinition _labelRow = new() { Height = new GridLength(0) };
    private readonly Canvas _labelStrip = new() { Background = new SolidColorBrush(Colors.Black) };
    private (double Low, double Span, double Width, int Version)? _labelsDrawn;
    private (double Low, double Span, int Zoom, int Width, int Generation)? _labelsAsked;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _labelTimer;
    // DX spots (AttachSpots): callsign tags between the band bar and the
    // picture, faint dashed lines down the picture.
    private DxSpotStore? _spots;
    private readonly RowDefinition _spotRow = new() { Height = new GridLength(0) };
    private readonly Canvas _spotStrip = new() { Background = new SolidColorBrush(Colors.Black) };
    private readonly Canvas _spotTicks = new() { IsHitTestVisible = false };
    private readonly TextBlock _placeholder = new()
    {
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)),
        Margin = new Thickness(16),
        IsHitTestVisible = false,
    };
    private WriteableBitmap? _writeable;
    // The 3D panadapter above the flat waterfall, and the bar between them.
    private readonly KiwiPanadapterView _panadapter;
    private readonly CursorGrid _panadapterSurface = new() { Background = new SolidColorBrush(Colors.Black) };
    // The spectrum scope, in the 3D view's place, with its own layers.
    private readonly CursorGrid _scopeSurface = new() { Background = new SolidColorBrush(Color.FromArgb(255, 5, 10, 23)) };
    private readonly KiwiScopeView _scope;
    private readonly Canvas _scopeSpotTicks = new() { IsHitTestVisible = false };
    private readonly Canvas _scopePassbandLayer = new() { IsHitTestVisible = false };
    private readonly Canvas _scopeTransmitLayer = new() { IsHitTestVisible = false };
    private readonly TextBlock _scopePlaceholder = new()
    {
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)),
        Margin = new Thickness(16),
        IsHitTestVisible = false,
    };
    private readonly CursorGrid _divider = new() { Background = new SolidColorBrush(Colors.Black) };
    private readonly Grid _pictures = new();
    private readonly RowDefinition _panadapterRow = new();
    private readonly RowDefinition _dividerRow = new();
    private readonly RowDefinition _waterfallRow = new();
    private (double Y, double Fraction)? _dividerOrigin;

    // Mouse state.
    private enum DragTarget { Pan, Edge, Middle, Transmit }
    private DragTarget _pressTarget = DragTarget.Pan;
    private KiwiPassband.Edge _pressEdge;
    private double? _pressX;
    private bool _dragging;
    private int? _panOrigin;
    private int? _tuneOrigin;

    private (int Start, int Zoom, double Width, double Height, int Dial, int Low, int High)? _drawn;

    public KiwiWaterfallView(LocalSdrModel model)
    {
        _model = model;
        _image.RenderTransform = _imageShift;
        _panadapter = new KiwiPanadapterView(model);
        _scope = new KiwiScopeView(model);
        _surface.Children.Add(_image);
        _surface.Children.Add(_spotTicks);
        _surface.Children.Add(_passbandLayer);
        _surface.Children.Add(_transmitLayer);
        _surface.Children.Add(_placeholder);
        BuildPictures();

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(KiwiBandBar.BarHeight) });
        root.RowDefinitions.Add(_labelRow);
        root.RowDefinitions.Add(_spotRow);
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ScaleHeight) });
        root.Children.Add(_bandBar);
        Grid.SetRow(_labelStrip, 1);
        ClipTo(_labelStrip);
        root.Children.Add(_labelStrip);
        Grid.SetRow(_spotStrip, 2);
        ClipTo(_spotStrip);
        root.Children.Add(_spotStrip);
        Grid.SetRow(_pictures, 3);
        root.Children.Add(_pictures);
        Grid.SetRow(_scale, 4);
        ClipTo(_scale);
        root.Children.Add(_scale);
        Content = root;

        _surface.SizeChanged += (_, _) => Redraw();
        _panadapterSurface.SizeChanged += (_, _) => Redraw();
        _scopeSurface.SizeChanged += (_, _) => Redraw();
        AttachPointer(_scopeSurface);
        ToolTipService.SetToolTip(_scopeSurface, Loc.S("localSdr.waterfall.help"));
        AttachPointer(_surface);
        AttachPointer(_panadapterSurface);
        ToolTipService.SetToolTip(_surface, Loc.S("localSdr.waterfall.help"));
        ToolTipService.SetToolTip(_panadapterSurface, Loc.S("localSdr.panadapter.help"));

        _model.PictureChanged += OnPicture;
        _model.DxLabels.Changed += Redraw;
        Unloaded += (_, _) =>
        {
            _model.PictureChanged -= OnPicture;
            _model.DxLabels.Changed -= Redraw;
            _labelTimer?.Stop();
        };
        ApplyDisplaySettings();
    }

    private void BuildPictures()
    {
        _pictures.RowDefinitions.Add(_panadapterRow);
        _pictures.RowDefinitions.Add(_dividerRow);
        _pictures.RowDefinitions.Add(_waterfallRow);
        _panadapterSurface.Children.Add(_panadapter);
        ClipTo(_panadapterSurface);
        _pictures.Children.Add(_panadapterSurface);
        _scopeSurface.Children.Add(_scope);
        _scopeSurface.Children.Add(_scopeSpotTicks);
        _scopeSurface.Children.Add(_scopePassbandLayer);
        _scopeSurface.Children.Add(_scopeTransmitLayer);
        _scopeSurface.Children.Add(_scopePlaceholder);
        ClipTo(_scopeSurface);
        _pictures.Children.Add(_scopeSurface);
        _divider.Children.Add(new Rectangle
        {
            Width = 40,
            Height = 3,
            RadiusX = 1.5,
            RadiusY = 1.5,
            Fill = new SolidColorBrush(Color.FromArgb(155, 128, 128, 128)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        _divider.SetCursor(InputSystemCursorShape.SizeNorthSouth);
        _divider.PointerPressed += OnDividerPressed;
        _divider.PointerMoved += OnDividerMoved;
        _divider.PointerReleased += (_, e) =>
        {
            _divider.ReleasePointerCapture(e.Pointer);
            EndDividerDrag();
        };
        _divider.PointerCanceled += (_, _) => EndDividerDrag();
        _divider.PointerCaptureLost += (_, _) => EndDividerDrag();
        Grid.SetRow(_divider, 1);
        _pictures.Children.Add(_divider);
        ClipTo(_surface);
        Grid.SetRow(_surface, 2);
        _pictures.Children.Add(_surface);
    }

    /// The display mode, the split or the 3D view's shape changed.
    public void ApplyDisplaySettings()
    {
        var settings = AppSettings.LocalSdr;
        var mode = settings.Display;
        var panadapter = mode is KiwiDisplayMode.Panadapter or KiwiDisplayMode.Both;
        var scope = mode is KiwiDisplayMode.Scope or KiwiDisplayMode.ScopeBoth;
        var waterfall = mode is not (KiwiDisplayMode.Panadapter or KiwiDisplayMode.Scope);
        var top = panadapter || scope;
        var both = top && waterfall;
        var share = Math.Clamp(settings.PanadapterFraction, 0.15, 0.85);
        _panadapterRow.Height = top ? new GridLength(both ? share : 1, GridUnitType.Star) : new GridLength(0);
        _dividerRow.Height = new GridLength(both ? DividerHeight : 0);
        _waterfallRow.Height = waterfall ? new GridLength(both ? 1 - share : 1, GridUnitType.Star) : new GridLength(0);
        _panadapterSurface.Visibility = panadapter ? Visibility.Visible : Visibility.Collapsed;
        _scopeSurface.Visibility = scope ? Visibility.Visible : Visibility.Collapsed;
        _divider.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        _surface.Visibility = waterfall ? Visibility.Visible : Visibility.Collapsed;
        _panadapter.Shape = new KiwiPanadapterProjection(
            settings.PanadapterDepth, settings.PanadapterRise, settings.PanadapterHeight, settings.PanadapterBackScale);
        _drawn = null;
        Redraw();
    }

    private void OnDividerPressed(object sender, PointerRoutedEventArgs e)
    {
        _dividerOrigin = (e.GetCurrentPoint(_pictures).Position.Y, AppSettings.LocalSdr.PanadapterFraction);
        _divider.CapturePointer(e.Pointer);
    }

    private void OnDividerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dividerOrigin is not { } origin)
        {
            return;
        }
        var usable = Math.Max(_pictures.ActualHeight - DividerHeight, 1);
        var delta = (e.GetCurrentPoint(_pictures).Position.Y - origin.Y) / usable;
        AppSettings.LocalSdr.PanadapterFraction = Math.Clamp(origin.Fraction + delta, 0.15, 0.85);
        ApplyDisplaySettings();
    }

    private void EndDividerDrag()
    {
        if (_dividerOrigin is not null)
        {
            _dividerOrigin = null;
            AppSettings.SaveLocalSdr();
        }
    }

    /// Both pictures' width: they share the column, and a hidden one has none.
    private double ViewWidth => _pictures.ActualWidth;

    /// WinUI 3 has no ClipToBounds: clip to the element's own size.
    private static void ClipTo(FrameworkElement element) =>
        element.SizeChanged += (_, e) => element.Clip = new RectangleGeometry
        {
            Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height),
        };

    /// The model's state changed (view, tuning, passband, connection).
    public void Refresh() => Redraw();

    /// Shows store's spots while its Spots switch is on.
    public void AttachSpots(DxSpotStore store)
    {
        _spots = store;
        store.Changed += RefreshSpots;
        Unloaded += (_, _) => store.Changed -= RefreshSpots;
        RefreshSpots();
    }

    /// The spots changed, or their ages did (the window calls this now and
    /// then so old tags fade).
    public void RefreshSpots()
    {
        var width = ViewWidth;
        var hasPicture = _model.PicturePosition is not null && _model.Bitmap is not null;
        DrawSpots(hasPicture && width > 0 ? DisplayFrame() : null, width);
    }

    // MARK: Picture

    private void OnPicture()
    {
        if (_model.Bitmap is not { } bitmap)
        {
            _writeable = null;
            _image.Source = null;
            _drawn = null;
            Redraw();
            return;
        }
        if (_writeable is null || _writeable.PixelWidth != bitmap.Width || _writeable.PixelHeight != bitmap.Height)
        {
            _writeable = new WriteableBitmap(bitmap.Width, bitmap.Height);
            _image.Source = _writeable;
        }
        bitmap.Pixels.CopyTo(0, _writeable.PixelBuffer, 0, bitmap.Pixels.Length);
        _writeable.Invalidate();
        PlaceImage();
        DrawPanadapter();
        DrawScope();
        // The newest row's position can differ from the requested view.
        if (_drawn is null || DisplayFrame() is not { } frame || frame.Start != _drawn.Value.Start || frame.Zoom != _drawn.Value.Zoom)
        {
            Redraw();
        }
    }

    private LocalSdrModel.WaterfallView? DisplayFrame()
    {
        if (_model.PicturePosition is not { } picture)
        {
            return _model.View;
        }
        if (_model.View is { } view && view.Zoom == picture.Zoom)
        {
            return view;
        }
        return picture;
    }

    /// Where the picture sits relative to the frame being drawn (a pan in
    /// flight), as a fraction of the width.
    private double PictureOffset()
    {
        if (DisplayFrame() is not { } frame || _model.PicturePosition is not { } picture || picture.Zoom != frame.Zoom)
        {
            return 0;
        }
        var geometry = _model.Geometry;
        return (double)(picture.Start - frame.Start) / geometry.UnitsPerBin(frame.Zoom) / geometry.FftSize;
    }

    private void PlaceImage()
    {
        var width = ViewWidth;
        _imageShift.X = PictureOffset() * width;
        _image.Width = width;
    }

    private void DrawPanadapter()
    {
        if (_panadapterSurface.Visibility == Visibility.Visible)
        {
            _panadapter.Draw(PictureOffset());
        }
    }

    private void DrawScope()
    {
        if (_scopeSurface.Visibility == Visibility.Visible)
        {
            _scope.Draw(DisplayFrame(), _scopeSurface.ActualWidth, _scopeSurface.ActualHeight);
        }
    }

    // MARK: Layers

    private void Redraw()
    {
        var width = ViewWidth;
        var hasPicture = _model.PicturePosition is not null && _model.Bitmap is not null;
        _image.Visibility = hasPicture ? Visibility.Visible : Visibility.Collapsed;
        _placeholder.Visibility = hasPicture ? Visibility.Collapsed : Visibility.Visible;
        _scopePlaceholder.Visibility = _placeholder.Visibility;
        if (!hasPicture)
        {
            _placeholder.Text = PlaceholderText();
            _scopePlaceholder.Text = _placeholder.Text;
        }
        PlaceImage();
        DrawPanadapter();
        DrawScope();
        if (width <= 0 || !hasPicture || DisplayFrame() is not { } frame)
        {
            _panadapter.ShowPlaceholder(PlaceholderText());
            _passbandLayer.Children.Clear();
            _scopePassbandLayer.Children.Clear();
            _transmitLayer.Children.Clear();
            _scopeTransmitLayer.Children.Clear();
            _transmitDrawn = null;
            _scale.Children.Clear();
            _bandBar.Clear();
            DrawDxLabels(null, width);
            DrawSpots(null, width);
            _drawn = null;
            return;
        }
        DrawTransmitMarker(frame, width);
        DrawDxLabels(frame, width);
        DrawSpots(frame, width);
        // Own change check (view, width, license choice).
        _bandBar.Update(_model.Geometry, frame.Start, frame.Zoom, width, KiwiBandBar.ShowsTechnician);
        var band = _model.PassbandHz;
        _panadapter.ShowPlaceholder(null);
        // The 3D view's own passband, whose height can change without ours.
        _panadapter.DrawPassband(Fraction(band.Low, frame), Fraction(band.High, frame), Fraction(_model.FrequencyHz, frame));
        var key = (frame.Start, frame.Zoom, width, _surface.ActualHeight + _scopeSurface.ActualHeight * 10_000, _model.FrequencyHz, _model.Passband.Low, _model.Passband.High);
        var shown = _drawn;
        if (shown is { } previous && previous == key)
        {
            return;
        }
        _drawn = key;
        DrawPassband(_passbandLayer, _surface.ActualHeight, frame, band, width);
        DrawPassband(_scopePassbandLayer, _scopeSurface.ActualHeight, frame, band, width);
        DrawScale(frame, width);
    }

    /// The Kiwi's DX labels. It also asks for the list: on every pan or zoom
    /// once it settles, when the Kiwi says its list changed, and every 5
    /// minutes for the schedules.
    private void DrawDxLabels(LocalSdrModel.WaterfallView? frame, double width)
    {
        var store = _model.DxLabels;
        var on = store.Enabled && !_model.IsRtl && _model.Waterfall == LocalSdrModel.WaterfallState.Running;
        _labelRow.Height = new GridLength(on ? KiwiDxLabelLayout.Height : 0);
        if (!on || frame is not { } f || width <= 0)
        {
            _labelStrip.Children.Clear();
            _labelsDrawn = null;
            _labelsAsked = null;
            _labelTimer?.Stop();
            return;
        }
        var geometry = _model.Geometry;
        var span = geometry.SpanHz(f.Zoom);
        var low = geometry.HzAtColumn(0, f.Start, f.Zoom);
        AskForDxLabels((low, span, f.Zoom, (int)width, store.Generation));
        var key = (low, span, width, store.Version);
        if (_labelsDrawn == key)
        {
            return;
        }
        _labelsDrawn = key;
        _labelStrip.Children.Clear();
        var tags = KiwiDxLabelLayout.Place(store.Labels, hz => (hz - low) / span * width, width);
        SolidColorBrush TagBrush(KiwiDxLabel label, byte alpha)
        {
            var c = store.ColorFor(label);
            return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        }
        foreach (var tag in tags)
        {
            var top = tag.Box is { } b ? b.Y + b.Height : KiwiDxLabelLayout.Height - 5;
            var stem = new Rectangle
            {
                Width = 1,
                Height = Math.Max(KiwiDxLabelLayout.Height - top, 1),
                Fill = TagBrush(tag.Label, 180),
            };
            Canvas.SetLeft(stem, tag.X);
            Canvas.SetTop(stem, top);
            _labelStrip.Children.Add(stem);
        }
        foreach (var tag in tags)
        {
            if (tag.Box is not { } box)
            {
                continue;
            }
            var label = tag.Label;
            var border = new Border
            {
                Width = box.Width,
                Height = box.Height,
                CornerRadius = new CornerRadius(3),
                Background = TagBrush(label, 255),
                Opacity = label.IsOffSchedule ? 0.5 : 1,
                Child = new TextBlock
                {
                    Text = KiwiDxLabelLayout.Title(label),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 10,
                    Foreground = new SolidColorBrush(Colors.Black),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            ToolTipService.SetToolTip(border, KiwiDxLabelLayout.Detail(tag.Covered));
            border.Tapped += (_, e) =>
            {
                e.Handled = true;
                TuneTo(label);
            };
            var menu = new MenuFlyout();
            foreach (var covered in tag.Covered)
            {
                var item = new MenuFlyoutItem { Text = KiwiDxLabelLayout.Detail([covered]) };
                item.Click += (_, _) => TuneTo(covered);
                menu.Items.Add(item);
            }
            border.ContextFlyout = menu;
            Canvas.SetLeft(border, box.X);
            Canvas.SetTop(border, box.Y);
            _labelStrip.Children.Add(border);
        }
    }

    private void AskForDxLabels((double Low, double Span, int Zoom, int Width, int Generation) wanted)
    {
        if (_labelsAsked == wanted)
        {
            return;
        }
        _labelsAsked = wanted;
        if (_labelTimer is null)
        {
            _labelTimer = DispatcherQueue.CreateTimer();
            _labelTimer.Tick += (timer, _) =>
            {
                if (_labelsAsked is { } ask)
                {
                    _model.RequestDxLabels(ask.Low, ask.Low + ask.Span, ask.Zoom, ask.Width);
                }
                // Again every 5 minutes, unless something changes first.
                timer.Stop();
                timer.Interval = TimeSpan.FromMinutes(5);
                timer.Start();
            };
        }
        _labelTimer.Stop();
        _labelTimer.Interval = TimeSpan.FromMilliseconds(350);
        _labelTimer.Start();
    }

    private void TuneTo(KiwiDxLabel label) => _model.TuneToSpot(label.FrequencyHz, label.Mode);

    private void DrawSpots(LocalSdrModel.WaterfallView? frame, double width)
    {
        var on = _spots is { Enabled: true };
        _spotRow.Height = new GridLength(on ? DxSpotLayout.Height : 0);
        _spotStrip.Children.Clear();
        _spotTicks.Children.Clear();
        _scopeSpotTicks.Children.Clear();
        if (!on || frame is not { } f || width <= 0)
        {
            return;
        }
        var geometry = _model.Geometry;
        var span = geometry.SpanHz(f.Zoom);
        var low = geometry.HzAtColumn(0, f.Start, f.Zoom);
        var spots = _spots!.SpotsIn(low, low + span);
        var tags = DxSpotLayout.Place(spots, hz => (hz - low) / span * width, width);
        var cyan = Color.FromArgb(255, 0, 200, 230);
        var stemBrush = new SolidColorBrush(Color.FromArgb(180, 0, 200, 230));
        var tickBrush = new SolidColorBrush(Color.FromArgb(75, 0, 200, 230));
        var height = _surface.ActualHeight;
        var scopeHeight = _scopeSurface.ActualHeight;
        var now = DateTime.UtcNow;
        foreach (var tag in tags)
        {
            // The dashed line down the picture.
            for (var y = 0.0; y < height; y += 7)
            {
                var dash = new Rectangle { Width = 1, Height = 3, Fill = tickBrush };
                Canvas.SetLeft(dash, tag.X);
                Canvas.SetTop(dash, y);
                _spotTicks.Children.Add(dash);
            }
            for (var y = 0.0; y < scopeHeight; y += 7)
            {
                var dash = new Rectangle { Width = 1, Height = 3, Fill = tickBrush };
                Canvas.SetLeft(dash, tag.X);
                Canvas.SetTop(dash, y);
                _scopeSpotTicks.Children.Add(dash);
            }
            var top = tag.Box is { } b ? b.Y + b.Height : DxSpotLayout.Height - 6;
            var stem = new Rectangle { Width = 1, Height = Math.Max(DxSpotLayout.Height - top, 1), Fill = stemBrush };
            Canvas.SetLeft(stem, tag.X);
            Canvas.SetTop(stem, top);
            _spotStrip.Children.Add(stem);
        }
        foreach (var tag in tags)
        {
            if (tag.Box is not { } box)
            {
                continue;
            }
            var spot = tag.Spot;
            var detail = Detail(spot, now);
            var border = new Border
            {
                Width = box.Width,
                Height = box.Height,
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(spot.Count > 1 ? cyan : Color.FromArgb(255, 0, 160, 170)),
                Opacity = DxSpotLayout.Opacity(now - spot.ReceivedAtUtc),
                Child = new TextBlock
                {
                    Text = spot.DxCall,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Colors.Black),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            ToolTipService.SetToolTip(border, detail);
            border.Tapped += (_, e) =>
            {
                e.Handled = true;
                TuneTo(spot);
            };
            var menu = new MenuFlyout();
            var tune = new MenuFlyoutItem { Text = Loc.S("localSdr.spots.tune") };
            tune.Click += (_, _) => TuneTo(spot);
            menu.Items.Add(tune);
            menu.Items.Add(new MenuFlyoutItem { Text = detail, IsEnabled = false });
            border.ContextFlyout = menu;
            Canvas.SetLeft(border, box.X);
            Canvas.SetTop(border, box.Y);
            _spotStrip.Children.Add(border);
        }
        if (tags.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = Loc.S(_spots!.Status == DxSpotStore.State.Connected ? "localSdr.spots.noneInView" : "localSdr.spots.waiting"),
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(115, 255, 255, 255)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(empty, 6);
            Canvas.SetTop(empty, 1);
            _spotStrip.Children.Add(empty);
        }
    }

    private void TuneTo(DxSpot spot) => _model.TuneToSpot((int)spot.TuneFrequencyHz, spot.KiwiMode);

    /// "JA1XYZ 14025.0 kHz · de W3LPL 12:34Z (6 min) · CW 599 · ×2".
    internal static string Detail(DxSpot spot, DateTime nowUtc)
    {
        var minutes = Math.Max((int)(nowUtc - spot.ReceivedAtUtc).TotalMinutes, 0);
        var parts = new List<string>
        {
            $"{spot.DxCall} {(spot.FrequencyHz / 1000.0).ToString("F1", CultureInfo.InvariantCulture)} kHz",
            $"de {spot.Spotter} {spot.TimeUtc.ToString("HH:mm", CultureInfo.InvariantCulture)}Z ({Loc.F("localSdr.spots.age", minutes)})",
        };
        if (spot.Comment.Length > 0)
        {
            parts.Add(spot.Comment);
        }
        if (spot.Count > 1)
        {
            parts.Add($"×{spot.Count}");
        }
        return string.Join(" · ", parts);
    }

    private string PlaceholderText() => _model.Waterfall switch
    {
        LocalSdrModel.WaterfallState.Failed => Loc.F("localSdr.waterfall.failed", LocalSdrPanel.Message(_model.WaterfallError)),
        LocalSdrModel.WaterfallState.Connecting or LocalSdrModel.WaterfallState.Running => Loc.S("localSdr.waterfall.waiting"),
        _ => Loc.S("localSdr.waterfall.idle"),
    };

    private double Fraction(double hz, LocalSdrModel.WaterfallView frame) =>
        _model.Geometry.Column(hz, frame.Start, frame.Zoom) / _model.Geometry.FftSize;

    private double X(double hz, LocalSdrModel.WaterfallView frame, double width) => Fraction(hz, frame) * width;

    private double HzAt(double x, LocalSdrModel.WaterfallView frame, double width) =>
        _model.Geometry.HzAtColumn(x / width * _model.Geometry.FftSize, frame.Start, frame.Zoom);

    private void DrawPassband(Canvas layer, double height, LocalSdrModel.WaterfallView frame,
                              (double Low, double High) band, double width)
    {
        layer.Children.Clear();
        var a = X(band.Low, frame, width);
        var b = X(band.High, frame, width);
        var left = Math.Min(a, b);
        var right = Math.Max(a, b);
        var yellow = Color.FromArgb(255, 255, 214, 10);
        var fill = new Rectangle
        {
            Width = Math.Max(right - left, 2),
            Height = height,
            Fill = new SolidColorBrush(Color.FromArgb(46, 255, 214, 10)),
        };
        Canvas.SetLeft(fill, left);
        layer.Children.Add(fill);
        foreach (var edge in new[] { left, right })
        {
            var line = new Rectangle { Width = 1, Height = height, Fill = new SolidColorBrush(Color.FromArgb(140, 255, 214, 10)) };
            Canvas.SetLeft(line, edge);
            layer.Children.Add(line);
            // A tab at the top to show the edge can be held.
            var tab = new Rectangle { Width = 3, Height = 12, Fill = new SolidColorBrush(Color.FromArgb(230, 255, 214, 10)) };
            Canvas.SetLeft(tab, edge - 1.5);
            layer.Children.Add(tab);
        }
        var dial = X(_model.FrequencyHz, frame, width);
        var dialLine = new Rectangle { Width = 1.5, Height = height, Fill = new SolidColorBrush(yellow) };
        Canvas.SetLeft(dialLine, dial - 0.75);
        layer.Children.Add(dialLine);
    }

    /// The Integrated View's transmit frequency and whether the rig is keyed;
    /// null hides the marker. Redrawn only when it moves.
    public void SetTransmitMarker(long? hz, bool transmitting)
    {
        if (hz == _transmitHz && transmitting == _transmitting)
        {
            return;
        }
        _transmitHz = hz;
        _transmitting = transmitting;
        if (DisplayFrame() is { } frame && ViewWidth > 0 && _model.PicturePosition is not null)
        {
            DrawTransmitMarker(frame, ViewWidth);
        }
    }

    private void DrawTransmitMarker(LocalSdrModel.WaterfallView frame, double width)
    {
        if (_transmitHz is not { } hz || hz <= 0)
        {
            _transmitLayer.Children.Clear();
            _scopeTransmitLayer.Children.Clear();
            _transmitDrawn = null;
            return;
        }
        var key = (frame.Start, frame.Zoom, width, _surface.ActualHeight + _scopeSurface.ActualHeight * 10_000, hz, _transmitting);
        if (_transmitDrawn == key)
        {
            return;
        }
        _transmitDrawn = key;
        var x = X(hz, frame, width);
        DrawTransmitLine(_transmitLayer, _surface.ActualHeight, x, width);
        DrawTransmitLine(_scopeTransmitLayer, _scopeSurface.ActualHeight, x, width);
    }

    private void DrawTransmitLine(Canvas layer, double height, double x, double width)
    {
        layer.Children.Clear();
        if (x < -20 || x > width + 20)
        {
            return;
        }
        var red = new SolidColorBrush(Color.FromArgb(255, 255, 59, 48));
        var line = new Line { X1 = x, X2 = x, Y1 = 0, Y2 = height, Stroke = red, StrokeThickness = 1.5 };
        if (!_transmitting)
        {
            line.StrokeDashArray = [4, 3];
        }
        layer.Children.Add(line);
        var tab = new Border
        {
            Background = red,
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 0, 4, 1),
            Child = new TextBlock { Text = "TX", FontSize = 10, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = new SolidColorBrush(Colors.White) },
        };
        Canvas.SetLeft(tab, x - 10);
        Canvas.SetTop(tab, 14);
        layer.Children.Add(tab);
    }

    private void DrawScale(LocalSdrModel.WaterfallView frame, double width)
    {
        _scale.Children.Clear();
        var geometry = _model.Geometry;
        var span = geometry.SpanHz(frame.Zoom);
        var leftHz = geometry.HzAtColumn(0, frame.Start, frame.Zoom);
        var spacing = TickSpacing(span, width);
        var digits = Math.Max(0, (int)Math.Ceiling(-Math.Log10(spacing / 1_000_000)));
        var first = Math.Ceiling(leftHz / spacing) * spacing;
        var brush = new SolidColorBrush(Color.FromArgb(200, 160, 160, 160));
        for (var hz = first; hz <= leftHz + span; hz += spacing)
        {
            var x = (hz - leftHz) / span * width;
            var mark = new Rectangle { Width = 1, Height = 5, Fill = brush };
            Canvas.SetLeft(mark, x);
            _scale.Children.Add(mark);
            var label = new TextBlock
            {
                Text = (hz / 1_000_000).ToString("F" + digits, CultureInfo.InvariantCulture),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 10,
                Foreground = brush,
            };
            Canvas.SetLeft(label, x - 18);
            Canvas.SetTop(label, 5);
            _scale.Children.Add(label);
        }
    }

    public static double TickSpacing(double spanHz, double width)
    {
        var labels = Math.Max(2, width / 80);
        var raw = spanHz / labels;
        var power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        foreach (var factor in new[] { 1.0, 2, 5, 10 })
        {
            if (factor * power >= raw)
            {
                return factor * power;
            }
        }
        return 10 * power;
    }

    // MARK: Mouse

    private void AttachPointer(CursorGrid surface)
    {
        surface.PointerPressed += OnPressed;
        surface.PointerMoved += OnMoved;
        surface.PointerReleased += OnReleased;
        surface.PointerCanceled += (_, _) => EndPress();
        surface.PointerCaptureLost += (_, _) => EndPress();
        surface.PointerWheelChanged += OnWheel;
    }

    /// The pointer as an x in the front row's frame: as it is on the flat
    /// waterfall, read on the base plane in the 3D view.
    private double FrontX(CursorGrid surface, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(surface).Position;
        return ReferenceEquals(surface, _panadapterSurface)
            ? _panadapter.Shape.FrontX(point.X, point.Y, surface.ActualWidth, surface.ActualHeight)
            : point.X;
    }

    private (DragTarget Target, KiwiPassband.Edge Edge) TargetAt(double x)
    {
        var width = ViewWidth;
        if (_model.PicturePosition is null || DisplayFrame() is not { } frame || width <= 0)
        {
            return (DragTarget.Pan, default);
        }
        // The TX marker wins over the passband's edges (it's drawn on top).
        if (TransmitMoved is not null && _transmitHz is { } txHz && Math.Abs(X(txHz, frame, width) - x) <= 5)
        {
            return (DragTarget.Transmit, default);
        }
        var band = _model.PassbandHz;
        var a = X(band.Low, frame, width);
        var b = X(band.High, frame, width);
        double low = Math.Min(a, b), high = Math.Max(a, b);
        const double outward = 5;
        var inward = Math.Min(5, (high - low) / 3);
        if (x >= low + inward && x <= high - inward)
        {
            return (DragTarget.Middle, default);
        }
        if (x >= low - outward && x < low + inward)
        {
            return (DragTarget.Edge, KiwiPassband.Edge.Low);
        }
        if (x > high - inward && x <= high + outward)
        {
            return (DragTarget.Edge, KiwiPassband.Edge.High);
        }
        return (DragTarget.Pan, default);
    }

    private static void SetCursor(CursorGrid surface, DragTarget target, bool dragging) =>
        surface.SetCursor(target switch
        {
            DragTarget.Edge or DragTarget.Transmit => InputSystemCursorShape.SizeWestEast,
            DragTarget.Middle => dragging ? InputSystemCursorShape.SizeAll : InputSystemCursorShape.Hand,
            _ => dragging ? InputSystemCursorShape.SizeAll : InputSystemCursorShape.Cross,
        });

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        var surface = (CursorGrid)sender;
        var x = FrontX(surface, e);
        // Alt-click: TX to there (the Mac's ⌥-click).
        if (TransmitMoved is { } move
            && e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Menu)
            && DisplayFrame() is { } frame && ViewWidth > 0)
        {
            move(RoundedToGrid(HzAt(x, frame, ViewWidth)));
            e.Handled = true;
            return;
        }
        _pressX = x;
        (_pressTarget, _pressEdge) = TargetAt(x);
        _dragging = false;
        _panOrigin = null;
        _tuneOrigin = null;
        surface.CapturePointer(e.Pointer);
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        var surface = (CursorGrid)sender;
        var x = FrontX(surface, e);
        if (_pressX is not { } pressX)
        {
            SetCursor(surface, TargetAt(x).Target, false);
            return;
        }
        var dx = x - pressX;
        if (!_dragging && Math.Abs(dx) < 3)
        {
            return;
        }
        if (!_dragging)
        {
            SetCursor(surface, _pressTarget, true);
        }
        _dragging = true;
        Drag(dx, x);
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        var surface = (CursorGrid)sender;
        var x = FrontX(surface, e);
        var wasPress = _pressX is not null;
        var wasDrag = _dragging;
        EndPress();
        surface.ReleasePointerCapture(e.Pointer);
        if (wasPress && !wasDrag)
        {
            Click(x);
        }
        SetCursor(surface, TargetAt(x).Target, false);
    }

    private void EndPress()
    {
        _pressX = null;
        _dragging = false;
        _panOrigin = null;
        _tuneOrigin = null;
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint((CursorGrid)sender).Properties.MouseWheelDelta;
        if (delta != 0)
        {
            _model.ScrollStep(delta > 0 ? 1 : -1);
            e.Handled = true;
        }
    }

    private void Click(double x)
    {
        var width = ViewWidth;
        if (DisplayFrame() is not { } frame || width <= 0)
        {
            return;
        }
        _model.TuneToWaterfallHz(HzAt(x, frame, width));
    }

    private void Drag(double dx, double x)
    {
        var width = ViewWidth;
        if (DisplayFrame() is not { } frame || width <= 0)
        {
            return;
        }
        switch (_pressTarget)
        {
            case DragTarget.Pan:
                if (_model.View is { } view)
                {
                    var origin = _panOrigin ??= view.Start;
                    var units = dx / width * _model.Geometry.SpanUnits(view.Zoom);
                    _model.Pan(origin - (int)Math.Round(units, MidpointRounding.AwayFromZero));
                }
                break;
            case DragTarget.Edge:
                _model.DragPassbandEdge(_pressEdge, HzAt(x, frame, width));
                break;
            case DragTarget.Middle:
                var dial = _tuneOrigin ??= _model.FrequencyHz;
                _model.TuneToWaterfallHz(dial + dx / width * _model.Geometry.SpanHz(frame.Zoom));
                break;
            case DragTarget.Transmit:
                TransmitMoved?.Invoke(RoundedToGrid(HzAt(x, frame, width)));
                break;
        }
    }

    /// The TX marker moves on a 10 Hz grid.
    private static long RoundedToGrid(double hz) => (long)Math.Round(hz / 10) * 10;

    /// A grid that can set its own mouse cursor (UIElement.ProtectedCursor is
    /// protected).
    private sealed class CursorGrid : Grid
    {
        public void SetCursor(InputSystemCursorShape shape) => ProtectedCursor = InputSystemCursor.Create(shape);
    }
}
