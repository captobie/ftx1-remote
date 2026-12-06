using System.Runtime.InteropServices.WindowsRuntime;
using FTX1RemoteWindows.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace FTX1RemoteWindows.Controls;

/// The 3D panadapter's picture (KiwiPanadapterRenderer into a WriteableBitmap)
/// with the passband and dial on its base plane, and the placeholder text —
/// the Mac's LocalSDRPanadapterSurface + LocalSDRPanadapterPassband. The mouse
/// is KiwiWaterfallView's, as on the flat waterfall.
public sealed class KiwiPanadapterView : Grid
{
    /// The picture is drawn at the screen's pixels, up to this size, and
    /// stretched beyond it.
    private const int MaxPixelWidth = 2048, MaxPixelHeight = 1080;

    private readonly LocalSdrModel _model;
    private readonly KiwiPanadapterRenderer _renderer = new();
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly Canvas _passbandLayer = new();
    private readonly TextBlock _placeholder = new()
    {
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)),
        Margin = new Thickness(16),
    };
    private static readonly uint[] Palette = Enumerable.Range(0, 256).Select(WaterfallPalette.Packed).ToArray();
    private WriteableBitmap? _bitmap;
    private byte[] _pixels = [];
    private (double Low, double High, double Dial)? _passband;
    private (double Low, double High, double Dial, double Width, double Height)? _drawnPassband;
    private KiwiPanadapterProjection _projection = new();

    public KiwiPanadapterView(LocalSdrModel model)
    {
        _model = model;
        IsHitTestVisible = false;
        Children.Add(_image);
        Children.Add(_passbandLayer);
        Children.Add(_placeholder);
    }

    public KiwiPanadapterProjection Shape
    {
        get => _projection;
        set
        {
            _projection = value;
            _drawnPassband = null;
            LayOutPassband();
        }
    }

    /// text: shown instead of the picture; null once there is one.
    public void ShowPlaceholder(string? text)
    {
        _placeholder.Text = text ?? "";
        _placeholder.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        if (text is not null)
        {
            _image.Visibility = Visibility.Collapsed;
            _passband = null;
            _drawnPassband = null;
            _passbandLayer.Children.Clear();
        }
    }

    /// A new row, pan, size or shape. offset: the picture's offset from the
    /// frame being drawn, as a fraction of the width.
    public void Draw(double offset)
    {
        if (_model.Levels is not { } levels || _model.PicturePosition is null)
        {
            _image.Visibility = Visibility.Collapsed;
            return;
        }
        // The parent's size: this grid's own lags a layout pass behind.
        var size = Parent is FrameworkElement parent ? new Size(parent.ActualWidth, parent.ActualHeight) : new Size(ActualWidth, ActualHeight);
        if (size.Width < 2 || size.Height < 2)
        {
            return;
        }
        var scale = XamlRoot?.RasterizationScale ?? 1;
        var width = Math.Clamp((int)Math.Round(size.Width * scale), 2, MaxPixelWidth);
        var height = Math.Clamp((int)Math.Round(size.Height * scale), 2, MaxPixelHeight);
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height);
            _pixels = new byte[width * height * 4];
            _image.Source = _bitmap;
        }
        _renderer.Render(_pixels, width, height, levels, _model.PaletteSteps, Palette, Shape, offset, height / size.Height);
        _pixels.CopyTo(0, _bitmap.PixelBuffer, 0, _pixels.Length);
        _bitmap.Invalidate();
        _image.Visibility = Visibility.Visible;
        LayOutPassband();
    }

    /// Front-row fractions (0…1) of the passband's edges and the dial.
    public void DrawPassband(double low, double high, double dial)
    {
        _passband = (low, high, dial);
        LayOutPassband();
    }

    /// A trapezoid from the front row to the back, in the surface's projection.
    private void LayOutPassband()
    {
        var parent = Parent as FrameworkElement;
        var width = parent?.ActualWidth ?? ActualWidth;
        var height = parent?.ActualHeight ?? ActualHeight;
        if (_passband is not { } band || width <= 0 || height <= 0)
        {
            return;
        }
        var key = (band.Low, band.High, band.Dial, width, height);
        if (_drawnPassband == key)
        {
            return;
        }
        _drawnPassband = key;
        _passbandLayer.Children.Clear();
        var left = Math.Min(band.Low, band.High);
        var right = Math.Max(band.Low, band.High);
        Point At(double fraction, double depth)
        {
            var (x, y) = Shape.Point(fraction, depth, width, height);
            return new Point(x, y);
        }
        _passbandLayer.Children.Add(new Polygon
        {
            Points = [At(left, 0), At(right, 0), At(right, 1), At(left, 1)],
            Fill = new SolidColorBrush(Color.FromArgb(31, 255, 214, 10)),
        });
        foreach (var (fraction, alpha, thickness) in new[] { (left, (byte)115, 1.0), (right, (byte)115, 1.0), (band.Dial, (byte)230, 1.5) })
        {
            Point front = At(fraction, 0), back = At(fraction, 1);
            _passbandLayer.Children.Add(new Line
            {
                X1 = front.X,
                Y1 = front.Y,
                X2 = back.X,
                Y2 = back.Y,
                Stroke = new SolidColorBrush(Color.FromArgb(alpha, 255, 214, 10)),
                StrokeThickness = thickness,
            });
        }
    }
}
