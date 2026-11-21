using SkiaSharp;

namespace RunWise.Services;

// A picture of the route on real map tiles (the same MapTiler / OpenStreetMap map as in the app),
// for the share card. Null when there's no route or the tiles can't be downloaded (offline).
public static class RouteMapImage
{
    private const int TileSize = 256;
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RunWise/1.0");   // OpenStreetMap requires one
        return http;
    }

    private static readonly SKColor RouteBlue = SKColor.Parse("#4A6CF7");

    // One route in brand blue with green start / red finish markers
    public static Task<SKBitmap?> TryCreateAsync(IReadOnlyList<(double Lat, double Lon)>? route, int width, int height) =>
        route == null
            ? Task.FromResult<SKBitmap?>(null)
            : TryCreateAsync(new[] { (route, RouteBlue) }, width, height, endMarkers: true);

    // Several routes, each in its own colour (Run Together: you blue, your friend yellow).
    // endMarkers=false for routes whose ends were trimmed for privacy.
    public static async Task<SKBitmap?> TryCreateAsync(
        IReadOnlyList<(IReadOnlyList<(double Lat, double Lon)> Points, SKColor Color)> routes,
        int width, int height, bool endMarkers)
    {
        static bool Valid((double Lat, double Lon) p) => !(p.Lat == 0 && p.Lon == 0) && Math.Abs(p.Lat) <= 85 && Math.Abs(p.Lon) <= 180;
        var lines = routes
            .Select(r => (Points: r.Points.Where(Valid).ToList(), r.Color))
            .Where(r => r.Points.Count >= 2)
            .ToList();
        if (lines.Count == 0) return null;
        var points = lines.SelectMany(l => l.Points).ToList();

        // MapTiler has sharp @2x tiles: lay out the map at half size and draw it twice as big
        int scale = MapTiles.UsingMapTiler ? 2 : 1;
        double viewW = width / (double)scale, viewH = height / (double)scale;
        const double pad = 36;

        // Closest zoom (up to 17) at which the whole route fits
        int zoom = 17;
        for (; zoom > 2; zoom--)
        {
            var px = points.Select(p => Project(p.Lat, p.Lon, zoom)).ToList();
            if (px.Max(p => p.X) - px.Min(p => p.X) <= viewW - 2 * pad && px.Max(p => p.Y) - px.Min(p => p.Y) <= viewH - 2 * pad) break;
        }
        var pts = points.Select(p => Project(p.Lat, p.Lon, zoom)).ToList();
        double cx = (pts.Min(p => p.X) + pts.Max(p => p.X)) / 2, cy = (pts.Min(p => p.Y) + pts.Max(p => p.Y)) / 2;
        double originX = cx - viewW / 2, originY = cy - viewH / 2;

        // Download the tiles that cover the view
        int n = 1 << zoom;
        var jobs = new List<Task<(int X, int Y, SKBitmap? Bitmap)>>();
        for (int ty = (int)Math.Floor(originY / TileSize); ty <= (int)Math.Floor((originY + viewH) / TileSize); ty++)
            for (int tx = (int)Math.Floor(originX / TileSize); tx <= (int)Math.Floor((originX + viewW) / TileSize); tx++)
                if (ty >= 0 && ty < n) jobs.Add(DownloadAsync(zoom, tx, ty, n));
        var tiles = await Task.WhenAll(jobs);
        if (tiles.All(t => t.Bitmap == null)) return null;

        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColor.Parse("#EEF1F6"));

        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
        foreach (var (x, y, tile) in tiles)
        {
            if (tile == null) continue;
            using (tile)
            using (var image = SKImage.FromBitmap(tile))
            {
                var dest = SKRect.Create((float)((x * TileSize - originX) * scale), (float)((y * TileSize - originY) * scale),
                    TileSize * scale, TileSize * scale);
                canvas.DrawImage(image, dest, sampling);
            }
        }

        // Routes: white outline under a coloured line (like the in-app maps)
        SKPoint ToCanvas((double X, double Y) p) => new((float)((p.X - originX) * scale), (float)((p.Y - originY) * scale));
        foreach (var (linePoints, color) in lines)
        {
            var projected = linePoints.Select(p => Project(p.Lat, p.Lon, zoom)).ToList();
            using var builder = new SKPathBuilder();
            builder.MoveTo(ToCanvas(projected[0]));
            foreach (var p in projected.Skip(1)) builder.LineTo(ToCanvas(p));
            using var path = builder.Detach();

            using (var outline = Stroke(SKColors.White, 16)) canvas.DrawPath(path, outline);
            using (var line = Stroke(color, 9)) canvas.DrawPath(path, line);
        }

        // Green start and red finish (only on full routes: trimmed ones don't end where the run did)
        if (endMarkers)
        {
            var first = lines[0].Points;
            using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
            using var red = new SKPaint { Color = SKColor.Parse("#E5484D"), IsAntialias = true };
            using var green = new SKPaint { Color = SKColor.Parse("#22B07D"), IsAntialias = true };
            var start = ToCanvas(Project(first[0].Lat, first[0].Lon, zoom));
            var end = ToCanvas(Project(first[^1].Lat, first[^1].Lon, zoom));
            canvas.DrawCircle(end, 17, white);
            canvas.DrawCircle(end, 11, red);
            canvas.DrawCircle(start, 17, white);
            canvas.DrawCircle(start, 11, green);
        }

        // Attribution (required by the map providers)
        using (var regular = SKTypeface.FromFamilyName("sans-serif", SKFontStyle.Normal))
        using (var font = new SKFont(regular, 18))
        using (var text = new SKPaint { Color = SKColor.Parse("#5B6275"), IsAntialias = true })
        using (var bg = new SKPaint { Color = SKColors.White.WithAlpha(190), IsAntialias = true })
        {
            var credit = MapTiles.UsingMapTiler ? "© MapTiler © OpenStreetMap contributors" : "© OpenStreetMap contributors";
            var w = font.MeasureText(credit);
            canvas.DrawRect(width - w - 16, height - 30, w + 16, 30, bg);
            canvas.DrawText(credit, width - 8, height - 9, SKTextAlign.Right, font, text);
        }
        return bitmap;
    }

    private static SKPaint Stroke(SKColor color, float width) => new()
    {
        Color = color, Style = SKPaintStyle.Stroke, StrokeWidth = width,
        StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true,
    };

    // Web Mercator pixel position at a zoom level (256 px tiles)
    private static (double X, double Y) Project(double lat, double lon, int zoom)
    {
        double size = TileSize * (double)(1 << zoom);
        double sin = Math.Sin(lat * Math.PI / 180);
        return ((lon + 180) / 360 * size, (0.5 - Math.Log((1 + sin) / (1 - sin)) / (4 * Math.PI)) * size);
    }

    private static async Task<(int X, int Y, SKBitmap? Bitmap)> DownloadAsync(int zoom, int x, int y, int n)
    {
        try
        {
            var wrappedX = ((x % n) + n) % n;
            var bytes = await Http.GetByteArrayAsync(MapTiles.TileUrl(zoom, wrappedX, y));
            return (x, y, SKBitmap.Decode(bytes));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Map tile {zoom}/{x}/{y} failed: {ex.Message}");
            return (x, y, null);
        }
    }
}
