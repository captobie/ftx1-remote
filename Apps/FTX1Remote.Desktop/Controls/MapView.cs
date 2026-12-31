using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace FTX1Remote.Desktop.Controls;

public readonly record struct MapMarker(string Name, double Latitude, double Longitude, bool Sub);

/// A map with named markers, in the usual web projection: drag to move, the wheel or
/// + and - to zoom, a click picks a marker. The pictures come from <see cref="IMapTiles"/>.
public sealed class MapView : Control
{
    internal const int MinZoom = 2, MaxZoom = 19;
    private const int TileSize = 256;
    private const double Radius = 7, Reach = 14;
    /// One station isn't shown closer than this, about 20 km across.
    private const int ClosestFit = 11;
    private const int KeptTiles = 200;
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

    internal static readonly IBrush MainBrush = new SolidColorBrush(Color.FromRgb(0x1e, 0x6f, 0xd9));
    internal static readonly IBrush SubBrush = new SolidColorBrush(Color.FromRgb(0xe8, 0x77, 0x0e));
    private static readonly IBrush Land = new SolidColorBrush(Color.FromRgb(0xd8, 0xdc, 0xd8));
    private static readonly IBrush Plate = new SolidColorBrush(Colors.White, 0.85);
    private static readonly Pen Edge = new(Brushes.White, 2);
    private static readonly Pen Picked = new(Brushes.Black, 3);
    private static readonly Pen Ruler = new(Brushes.Black, 1.5);
    private static readonly Typeface Letters = new(new FontFamily("DejaVu Sans Mono, Liberation Mono, monospace"), weight: FontWeight.SemiBold);

    private readonly IMapTiles _tiles;
    private readonly Dictionary<(int Zoom, int X, int Y), Bitmap> _have = [];
    /// The oldest use first.
    private readonly LinkedList<(int Zoom, int X, int Y)> _used = [];
    private readonly Dictionary<(int Zoom, int X, int Y), CancellationTokenSource> _loading = [];
    private readonly Dictionary<(int Zoom, int X, int Y), DateTime> _failed = [];
    private readonly Dictionary<string, FormattedText> _names = [];
    private IReadOnlyList<MapMarker> _markers = [];
    private Point _center = World(39, -98);
    private int _zoom = 4;
    private string? _selected;
    private bool _fitsLater;
    private bool _gone;
    private (Point At, Point Center, bool Moved)? _press;
    private double _wheel;

    public MapView(IMapTiles tiles)
    {
        _tiles = tiles;
        ClipToBounds = true;
        Focusable = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.MediumQuality);
    }

    /// The picked marker's name, or null; it stays picked while it moves.
    public event Action? SelectionChanged;
    /// Tiles couldn't be had, or can again.
    public event Action? TilesChanged;

    public int Zoom => _zoom;
    public (double Latitude, double Longitude) Center => Degrees(_center);
    /// Nothing at all to show for the last tiles asked for.
    public bool HasNoTiles => _have.Count == 0 && _failed.Count > 0 && _loading.Count == 0;

    public string? Selected
    {
        get => _selected;
        set
        {
            if (value != _selected)
            {
                _selected = value;
                SelectionChanged?.Invoke();
                InvalidateVisual();
            }
        }
    }

    /// The first ones win where names would lie on each other.
    public void Show(IReadOnlyList<MapMarker> markers)
    {
        _markers = markers;
        if (_selected is not null && !markers.Any(m => m.Name == _selected))
        {
            Selected = null;
        }
        InvalidateVisual();
    }

    public void ZoomBy(int steps, Point? around = null)
    {
        var zoom = Math.Clamp(_zoom + steps, MinZoom, MaxZoom);
        // What is under the pointer stays there.
        var offset = (around ?? Middle) - Middle;
        _center += offset / Size(_zoom) - offset / Size(zoom);
        _zoom = zoom;
        Moved();
    }

    /// Every marker in view, with a margin.
    public void Fit()
    {
        if (_markers.Count == 0)
        {
            return;
        }
        if (Bounds.Width < 1)
        {
            _fitsLater = true;
            return;
        }
        var points = _markers.Select(m => World(m.Latitude, m.Longitude)).ToList();
        double left = points.Min(p => p.X), right = points.Max(p => p.X), top = points.Min(p => p.Y), bottom = points.Max(p => p.Y);
        _center = new Point((left + right) / 2, (top + bottom) / 2);
        _zoom = ClosestFit;
        while (_zoom > MinZoom && ((right - left) * 1.4 * Size(_zoom) > Bounds.Width || (bottom - top) * 1.4 * Size(_zoom) > Bounds.Height))
        {
            _zoom--;
        }
        Moved();
    }

    /// The window has closed.
    public void Stop()
    {
        _gone = true;
        foreach (var loading in _loading.Values)
        {
            loading.Cancel();
        }
        foreach (var bitmap in _have.Values)
        {
            bitmap.Dispose();
        }
        _have.Clear();
    }

    /// Asks again for the tiles that couldn't be had.
    public void Retry() => Moved();

    // The projection. The world is 0…1 both ways, from 180° W and about 85° N.

    internal static Point World(double latitude, double longitude)
    {
        var sin = Math.Sin(Math.Clamp(latitude, -85.0511, 85.0511) * Math.PI / 180);
        return new Point((longitude + 180) / 360, 0.5 - Math.Log((1 + sin) / (1 - sin)) / (4 * Math.PI));
    }

    internal static (double Latitude, double Longitude) Degrees(Point world) =>
        (Math.Atan(Math.Sinh(Math.PI * (1 - 2 * world.Y))) * 180 / Math.PI, world.X * 360 - 180);

    private static double Size(int zoom) => TileSize * (double)(1 << zoom);

    private Point Middle => new(Bounds.Width / 2, Bounds.Height / 2);

    /// On screen; round the world, the copy nearest the middle.
    internal Point Place(MapMarker marker)
    {
        var world = World(marker.Latitude, marker.Longitude);
        var x = world.X - Math.Round(world.X - _center.X);
        return Middle + new Vector(x - _center.X, world.Y - _center.Y) * Size(_zoom);
    }

    private void Moved()
    {
        var half = Math.Min(0.5, Bounds.Height / 2 / Size(_zoom));
        _center = new Point(_center.X - Math.Floor(_center.X), Math.Clamp(_center.Y, half, 1 - half));
        Load();
        InvalidateVisual();
    }

    private IEnumerable<(int X, int Y, Rect At)> VisibleTiles()
    {
        var corner = _center * Size(_zoom) - Middle;
        var count = 1 << _zoom;
        for (var y = Math.Max(0, (int)Math.Floor(corner.Y / TileSize)); y < count && y * TileSize < corner.Y + Bounds.Height; y++)
        {
            for (var x = (int)Math.Floor(corner.X / TileSize); x * TileSize < corner.X + Bounds.Width; x++)
            {
                // Whole pixels, or lines show between the tiles.
                yield return ((x % count + count) % count, y,
                    new Rect(Math.Round(x * TileSize - corner.X), Math.Round(y * TileSize - corner.Y), TileSize, TileSize));
            }
        }
    }

    private void Load()
    {
        if (_gone || Bounds.Width < 1)
        {
            return;
        }
        var wanted = VisibleTiles().OrderBy(t => Distance(t.At.Center, Middle)).Select(t => (_zoom, t.X, t.Y)).Distinct().ToList();
        foreach (var (tile, loading) in _loading.Where(l => !wanted.Contains(l.Key)).ToList())
        {
            loading.Cancel();
            _loading.Remove(tile);
        }
        foreach (var tile in wanted)
        {
            if (_have.ContainsKey(tile))
            {
                Use(tile);
            }
            else if (!_loading.ContainsKey(tile) && !(_failed.TryGetValue(tile, out var at) && DateTime.UtcNow - at < RetryAfter))
            {
                _ = LoadAsync(tile, _loading[tile] = new CancellationTokenSource());
            }
        }
    }

    private async Task LoadAsync((int Zoom, int X, int Y) tile, CancellationTokenSource loading)
    {
        Bitmap? bitmap = null;
        try
        {
            if (await _tiles.GetAsync(tile.Zoom, tile.X, tile.Y, loading.Token) is { } png)
            {
                using var stream = new MemoryStream(png);
                bitmap = new Bitmap(stream);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            FTX1RemoteWindows.Services.AppLog.Write($"map: tile {tile}: {ex.Message}");
        }
        if (_gone || loading.IsCancellationRequested)
        {
            bitmap?.Dispose();
            return;
        }
        _loading.Remove(tile);
        if (bitmap is null)
        {
            _failed[tile] = DateTime.UtcNow;
        }
        else
        {
            _failed.Clear();
            _have[tile] = bitmap;
            Use(tile);
            while (_have.Count > KeptTiles)
            {
                var oldest = _used.First!.Value;
                _used.RemoveFirst();
                _have.Remove(oldest, out var old);
                old!.Dispose();
            }
            InvalidateVisual();
        }
        TilesChanged?.Invoke();
    }

    private void Use((int Zoom, int X, int Y) tile)
    {
        _used.Remove(tile);
        _used.AddLast(tile);
    }

    private static double Distance(Point a, Point b) => Point.Distance(a, b);

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Land, new Rect(Bounds.Size));
        foreach (var (x, y, at) in VisibleTiles())
        {
            DrawTile(context, x, y, at);
        }
        var view = new Rect(Bounds.Size).Inflate(60);
        var shown = _markers.Select(m => (Marker: m, At: Place(m))).Where(m => view.Contains(m.At)).ToList();
        for (var i = shown.Count - 1; i >= 0; i--)   // the first on top
        {
            context.DrawEllipse(shown[i].Marker.Sub ? SubBrush : MainBrush, shown[i].Marker.Name == _selected ? Picked : Edge, shown[i].At, Radius, Radius);
        }
        var taken = new List<Rect>();
        foreach (var (marker, at) in shown.OrderByDescending(m => m.Marker.Name == _selected))
        {
            if (!_names.TryGetValue(marker.Name, out var name))
            {
                name = _names[marker.Name] = new FormattedText(marker.Name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Letters, 11, Brushes.Black);
            }
            var plate = new Rect(at.X + Radius + 2, at.Y - name.Height / 2, name.Width + 6, name.Height);
            if (!taken.Any(plate.Intersects))
            {
                taken.Add(plate);
                context.FillRectangle(Plate, plate, 2);
                context.DrawText(name, new Point(plate.X + 3, plate.Y));
            }
        }
        DrawRuler(context);
    }

    private void DrawTile(DrawingContext context, int x, int y, Rect at)
    {
        // Until it is there, the part of a coarser one.
        for (var up = 0; up <= Math.Min(6, _zoom); up++)
        {
            if (_have.TryGetValue((_zoom - up, x >> up, y >> up), out var bitmap))
            {
                var size = bitmap.Size.Width / (1 << up);
                var part = (1 << up) - 1;
                context.DrawImage(bitmap, new Rect((x & part) * size, (y & part) * size, size, size), at);
                return;
            }
        }
    }

    internal static (double Meters, string Text) RulerLength(double metersPerPixel)
    {
        var most = metersPerPixel * 100;
        var power = Math.Pow(10, Math.Floor(Math.Log10(most)));
        var meters = (most / power) switch { >= 5 => 5, >= 2 => 2, _ => 1 } * power;
        return (meters, meters >= 1000 ? $"{meters / 1000:0} km" : $"{meters:0} m");
    }

    private void DrawRuler(DrawingContext context)
    {
        var perPixel = 40_075_016.7 * Math.Cos(Center.Latitude * Math.PI / 180) / Size(_zoom);
        var (meters, label) = RulerLength(perPixel);
        var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.Black);
        var line = new Rect(8, Bounds.Height - 24, meters / perPixel, 16);
        context.FillRectangle(Plate, line);
        context.DrawLine(Ruler, line.BottomLeft, line.BottomRight);
        context.DrawLine(Ruler, line.BottomLeft, line.BottomLeft - new Point(0, 6));
        context.DrawLine(Ruler, line.BottomRight, line.BottomRight - new Point(0, 6));
        context.DrawText(text, new Point(line.X + 4, line.Y));
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_fitsLater)
        {
            _fitsLater = false;
            Fit();
        }
        else
        {
            Moved();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            Focus();
            _press = (e.GetPosition(this), _center, false);
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_press is not { } press)
        {
            return;
        }
        var by = e.GetPosition(this) - press.At;
        if (press.Moved || Math.Abs(by.X) + Math.Abs(by.Y) > 4)
        {
            _press = press with { Moved = true };
            _center = press.Center - by / Size(_zoom);
            Moved();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_press is { Moved: false } press)
        {
            Selected = _markers.Select(m => (m.Name, Away: Distance(Place(m), press.At))).Where(m => m.Away <= Reach)
                .OrderBy(m => m.Away).Select(m => m.Name).FirstOrDefault();
        }
        _press = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _press = null;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        // A touch pad sends small pieces.
        _wheel += e.Delta.Y;
        if (Math.Abs(_wheel) >= 1 && _press is null)
        {
            ZoomBy(Math.Sign(_wheel), e.GetPosition(this));
            _wheel = 0;
        }
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        Vector? by = e.Key switch
        {
            Key.Left => new(-80, 0),
            Key.Right => new(80, 0),
            Key.Up => new(0, -80),
            Key.Down => new(0, 80),
            _ => null,
        };
        if (by is { } step)
        {
            _center += step / Size(_zoom);
            Moved();
        }
        else if (e.Key is Key.Add or Key.OemPlus or Key.Subtract or Key.OemMinus)
        {
            ZoomBy(e.Key is Key.Add or Key.OemPlus ? 1 : -1);
        }
        else
        {
            return;
        }
        e.Handled = true;
    }
}
