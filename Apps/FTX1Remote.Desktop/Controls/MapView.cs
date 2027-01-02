using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace FTX1Remote.Desktop.Controls;

/// <param name="Name">What it is known by; shown beside it unless there is a label.</param>
/// <param name="Color">Instead of MAIN's or SUB's.</param>
public readonly record struct MapMarker(string Name, double Latitude, double Longitude, bool Sub, string? Label = null, IBrush? Color = null, bool Starred = false);

/// A map with named markers, in the usual web projection: drag to move, the wheel or
/// + and - to zoom, a click picks a marker. With Groups on, near ones are one circle with
/// their number, and a click on it zooms to them. The pictures come from <see cref="IMapTiles"/>.
public sealed class MapView : Control
{
    internal const int MinZoom = 2, MaxZoom = 19;
    private const int TileSize = 256;
    private const double Radius = 7, Reach = 14;
    /// One station isn't shown closer than this, about 20 km across.
    private const int ClosestFit = 11;
    private const int KeptTiles = 200;
    private const double GroupCell = 56;
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

    internal static readonly IBrush MainBrush = new SolidColorBrush(Color.FromRgb(0x1e, 0x6f, 0xd9));
    internal static readonly IBrush SubBrush = new SolidColorBrush(Color.FromRgb(0xe8, 0x77, 0x0e));
    private static readonly IBrush Land = new SolidColorBrush(Color.FromRgb(0xd8, 0xdc, 0xd8));
    private static readonly IBrush Plate = new SolidColorBrush(Colors.White, 0.85);
    private static readonly IBrush GroupBrush = new SolidColorBrush(Color.FromArgb(0xe0, 0x3b, 0x4a, 0x5a));
    private static readonly IBrush HomeBrush = new SolidColorBrush(Color.FromRgb(0xc2, 0x18, 0x5b));
    private static readonly Geometry Star = Geometry.Parse("M0,-5 L1.5,-1.6 L5,-1.5 L2.2,0.8 L3.1,4.3 L0,2.3 L-3.1,4.3 L-2.2,0.8 L-5,-1.5 L-1.5,-1.6 Z");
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
    private (int Zoom, List<MarkerGroup> Of)? _groups;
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

    /// On a map with many.
    public bool Groups { get; init; }
    /// The operator's own place.
    public (double Latitude, double Longitude)? Home { get; set; }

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
        _groups = null;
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
    public void Fit() => Fit(_markers, ClosestFit);

    private void Fit(IReadOnlyList<MapMarker> markers, int closest)
    {
        if (markers.Count == 0)
        {
            return;
        }
        if (Bounds.Width < 1)
        {
            _fitsLater = true;
            return;
        }
        var points = markers.Select(m => World(m.Latitude, m.Longitude)).ToList();
        double left = points.Min(p => p.X), right = points.Max(p => p.X), top = points.Min(p => p.Y), bottom = points.Max(p => p.Y);
        _center = new Point((left + right) / 2, (top + bottom) / 2);
        _zoom = closest;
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
    internal Point Place(MapMarker marker) => Place(World(marker.Latitude, marker.Longitude));

    private Point Place(Point world)
    {
        var x = world.X - Math.Round(world.X - _center.X);
        return Middle + new Vector(x - _center.X, world.Y - _center.Y) * Size(_zoom);
    }

    internal sealed record MarkerGroup(Point World, IReadOnlyList<MapMarker> Of);

    /// The first ones first. They stay the same while the map is moved.
    internal IReadOnlyList<MarkerGroup> Grouped()
    {
        if (_groups is not { } have || have.Zoom != _zoom)
        {
            var cells = _markers.Select(m => (Marker: m, World: World(m.Latitude, m.Longitude)));
            _groups = have = (_zoom, [.. Groups
                ? cells.GroupBy(m => (Math.Floor(m.World.X * Size(_zoom) / GroupCell), Math.Floor(m.World.Y * Size(_zoom) / GroupCell)))
                    .Select(g => new MarkerGroup(new Point(g.Average(m => m.World.X), g.Average(m => m.World.Y)), [.. g.Select(m => m.Marker)]))
                : cells.Select(m => new MarkerGroup(m.World, [m.Marker]))]);
        }
        return have.Of;
    }

    private static double RadiusOf(MarkerGroup group) => group.Of.Count == 1 ? Radius : Math.Min(22, 10 + 2 * Math.Log2(group.Of.Count));

    private void Pick(Point at)
    {
        var hit = Grouped().Select(g => (Group: g, Away: Distance(Place(g.World), at))).Where(g => g.Away <= Math.Max(Reach, RadiusOf(g.Group)))
            .OrderBy(g => g.Away).Select(g => g.Group).FirstOrDefault();
        if (hit is { Of.Count: > 1 })
        {
            var zoom = _zoom;
            Fit(hit.Of, MaxZoom);
            if (_zoom > zoom)
            {
                return;
            }
            // All in one place: one after the other.
            _zoom = zoom;
            Moved();
            var next = (hit.Of.ToList().FindIndex(m => m.Name == _selected) + 1) % hit.Of.Count;
            Selected = hit.Of[next].Name;
            return;
        }
        Selected = hit?.Of[0].Name;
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
        var shown = Grouped().Select(g => (Group: g, At: Place(g.World), Selected: g.Of.Any(m => m.Name == _selected))).Where(g => view.Contains(g.At)).ToList();
        for (var i = shown.Count - 1; i >= 0; i--)   // the first on top
        {
            var (group, at, selected) = shown[i];
            var (first, radius) = (group.Of[0], RadiusOf(group));
            context.DrawEllipse(group.Of.Count > 1 ? GroupBrush : first.Color ?? (first.Sub ? SubBrush : MainBrush), selected ? Picked : Edge, at, radius, radius);
            if (group.Of.Count > 1)
            {
                var number = new FormattedText($"{group.Of.Count}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Letters, 11, Brushes.White);
                context.DrawText(number, at - new Point(number.Width / 2, number.Height / 2));
            }
            else if (first.Starred)
            {
                using (context.PushTransform(Matrix.CreateTranslation(at.X, at.Y)))
                {
                    context.DrawGeometry(Brushes.White, null, Star);
                }
            }
        }
        var taken = new List<Rect>();
        if (Home is { } home)
        {
            var at = Place(World(home.Latitude, home.Longitude));
            context.DrawRectangle(HomeBrush, Edge, new Rect(at.X - 6, at.Y - 6, 12, 12));
            Label(FTX1RemoteWindows.Loc.S("webSdrStationsWindow.mapHome"), at, Radius);
        }
        foreach (var (group, at, _) in shown.Where(g => g.Group.Of.Count == 1 || g.Selected).OrderByDescending(g => g.Selected))
        {
            var named = group.Of.Count == 1 ? group.Of[0] : group.Of.First(m => m.Name == _selected);
            Label(named.Label ?? named.Name, at, RadiusOf(group));
        }

        void Label(string text, Point at, double radius)
        {
            if (!_names.TryGetValue(text, out var name))
            {
                name = _names[text] = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Letters, 11, Brushes.Black);
            }
            var plate = new Rect(at.X + radius + 2, at.Y - name.Height / 2, name.Width + 6, name.Height);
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
            Pick(press.At);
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
