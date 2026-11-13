using SkiaSharp;

namespace RunWise.Services;

// What goes on a share card. Kept separate from RunSession so the card can be drawn and tested anywhere.
public sealed record ShareCardData(
    double DistanceKm,
    TimeSpan Duration,
    string Pace,                 // "5:32", without "/km"
    int Calories,
    int? AvgHeartRate,
    double? ElevationGainMeters,
    DateTime LocalStart,
    IReadOnlyList<(double Lat, double Lon)>? Route);   // null or empty: no map on the card

// Draws a 1080×1350 (4:5, Instagram-friendly) PNG of a run: route, distance and key stats.
public static class RunShareCard
{
    public const int Width = 1080, Height = 1350;
    private const float Margin = 80;

    private static readonly SKColor BrandLight = SKColor.Parse("#5B7CFA");
    private static readonly SKColor BrandDark = SKColor.Parse("#2A3FB8");
    private static readonly SKColor StartGreen = SKColor.Parse("#34D399");

    private static readonly SKRect RouteBox = new(Margin, 175, Width - Margin, 735);

    // With a route: tries to put it on a real map first; offline it falls back to the line on its own
    public static async Task<byte[]> RenderPngAsync(ShareCardData run)
    {
        SKBitmap? map = null;
        if (run.Route is { Count: >= 2 })
        {
            try { map = await RouteMapImage.TryCreateAsync(run.Route, (int)RouteBox.Width, (int)RouteBox.Height); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Share map failed: {ex.Message}"); }
        }
        using (map) return await Task.Run(() => RenderPng(run, map));
    }

    public static byte[] RenderPng(ShareCardData run, SKBitmap? map = null)
    {
        var info = new SKImageInfo(Width, Height);
        using var surface = SKSurface.Create(info);
        var canvas = surface.Canvas;

        DrawBackground(canvas);

        using var bold = SKTypeface.FromFamilyName("sans-serif", SKFontStyle.Bold);
        using var regular = SKTypeface.FromFamilyName("sans-serif", SKFontStyle.Normal);
        using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var soft = new SKPaint { Color = SKColors.White.WithAlpha(185), IsAntialias = true };

        // Header: app name left, date right
        using (var brand = new SKFont(bold, 46))
            canvas.DrawText("RunWise", Margin, 120, SKTextAlign.Left, brand, white);
        using (var date = new SKFont(regular, 32))
        {
            var text = $"{run.LocalStart:MMM d, yyyy} · {run.LocalStart:h:mm tt}";
            canvas.DrawText(text, Width - Margin, 118, SKTextAlign.Right, date, soft);
        }

        // Route (or more room for the numbers when there isn't one)
        var hasRoute = map != null ? DrawMap(canvas, map, RouteBox) : DrawRoute(canvas, run.Route, RouteBox);
        var distanceBaseline = hasRoute ? 985f : 720f;

        // Distance
        using (var label = new SKFont(bold, 30))
            canvas.DrawText("DISTANCE", Margin, distanceBaseline - 190, SKTextAlign.Left, label, soft);
        using (var big = new SKFont(bold, 210))
        using (var unit = new SKFont(bold, 64))
        {
            var km = run.DistanceKm.ToString("0.00");
            canvas.DrawText(km, Margin - 8, distanceBaseline, SKTextAlign.Left, big, white);
            canvas.DrawText("km", Margin + big.MeasureText(km) + 10, distanceBaseline, SKTextAlign.Left, unit, soft);
        }

        // Stats row
        var stats = new List<(string Label, string Value)>
        {
            ("TIME", FormatDuration(run.Duration)),
            ("PACE /KM", run.Pace),
            ("CALORIES", run.Calories.ToString("N0")),
        };
        if (run.AvgHeartRate is int hr) stats.Add(("AVG HR", hr.ToString()));
        else if (run.ElevationGainMeters is double gain && gain >= 1) stats.Add(("ELEV GAIN", $"{gain:0} m"));

        var top = distanceBaseline + 60;
        using (var divider = new SKPaint { Color = SKColors.White.WithAlpha(60), StrokeWidth = 2, IsAntialias = true })
            canvas.DrawLine(Margin, top, Width - Margin, top, divider);

        var colWidth = (Width - 2 * Margin) / stats.Count;
        using (var statLabel = new SKFont(bold, 26))
        using (var statValue = new SKFont(bold, stats.Count > 3 ? 56 : 62))
        {
            for (int i = 0; i < stats.Count; i++)
            {
                var x = Margin + i * colWidth;
                canvas.DrawText(stats[i].Label, x, top + 65, SKTextAlign.Left, statLabel, soft);
                canvas.DrawText(stats[i].Value, x, top + 132, SKTextAlign.Left, statValue, white);
            }
        }

        // Footer
        using (var footer = new SKFont(regular, 28))
        {
            const string text = "Tracked with RunWise";
            canvas.DrawText(text, Width / 2f, Height - 55, SKTextAlign.Center, footer, soft);
        }

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void DrawBackground(SKCanvas canvas)
    {
        using var bg = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(Width, Height),
                new[] { BrandLight, BrandDark }, null, SKShaderTileMode.Clamp)
        };
        canvas.DrawRect(0, 0, Width, Height, bg);

        // Two soft circles for depth
        using var glow = new SKPaint { Color = SKColors.White.WithAlpha(18), IsAntialias = true };
        canvas.DrawCircle(Width - 60, 260, 300, glow);
        canvas.DrawCircle(40, Height - 120, 240, glow);
    }

    // The map picture with rounded corners, a soft shadow and a thin white frame
    private static bool DrawMap(SKCanvas canvas, SKBitmap map, SKRect box)
    {
        const float radius = 36;
        using (var shadow = new SKPaint
        {
            Color = SKColors.Black.WithAlpha(60), IsAntialias = true,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 18)
        })
            canvas.DrawRoundRect(new SKRect(box.Left, box.Top + 10, box.Right, box.Bottom + 10), radius, radius, shadow);

        canvas.Save();
        using (var clip = new SKRoundRect(box, radius))
            canvas.ClipRoundRect(clip, antialias: true);
        using (var image = SKImage.FromBitmap(map))
            canvas.DrawImage(image, box, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        canvas.Restore();

        using var frame = new SKPaint { Color = SKColors.White.WithAlpha(120), Style = SKPaintStyle.Stroke, StrokeWidth = 4, IsAntialias = true };
        canvas.DrawRoundRect(box, radius, radius, frame);
        return true;
    }

    // Fits the route into the box, keeping its real shape. False when there's nothing to draw.
    private static bool DrawRoute(SKCanvas canvas, IReadOnlyList<(double Lat, double Lon)>? route, SKRect box)
    {
        var points = route?.Where(p => !(p.Lat == 0 && p.Lon == 0) && Math.Abs(p.Lat) <= 90 && Math.Abs(p.Lon) <= 180).ToList();
        if (points == null || points.Count < 2) return false;

        // Simple flat projection: fine for the size of a run
        var cosLat = Math.Cos(points.Average(p => p.Lat) * Math.PI / 180);
        var projected = points.Select(p => (X: p.Lon * cosLat, Y: -p.Lat)).ToList();
        double minX = projected.Min(p => p.X), maxX = projected.Max(p => p.X);
        double minY = projected.Min(p => p.Y), maxY = projected.Max(p => p.Y);
        var spanX = maxX - minX; var spanY = maxY - minY;
        if (Math.Max(spanX, spanY) < 1e-6) return false;   // standing still

        using (var panel = new SKPaint { Color = SKColors.White.WithAlpha(22), IsAntialias = true })
            canvas.DrawRoundRect(box, 36, 36, panel);

        const float pad = 70;
        var scale = Math.Min((box.Width - 2 * pad) / Math.Max(spanX, 1e-9), (box.Height - 2 * pad) / Math.Max(spanY, 1e-9));
        var offsetX = box.Left + (box.Width - spanX * scale) / 2;
        var offsetY = box.Top + (box.Height - spanY * scale) / 2;
        SKPoint ToCanvas((double X, double Y) p) => new((float)(offsetX + (p.X - minX) * scale), (float)(offsetY + (p.Y - minY) * scale));

        using var builder = new SKPathBuilder();
        builder.MoveTo(ToCanvas(projected[0]));
        foreach (var p in projected.Skip(1)) builder.LineTo(ToCanvas(p));
        using var path = builder.Detach();

        using (var shadow = new SKPaint
        {
            Color = SKColors.Black.WithAlpha(70), Style = SKPaintStyle.Stroke, StrokeWidth = 16,
            StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 10)
        })
            canvas.DrawPath(path, shadow);
        using (var line = new SKPaint
        {
            Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 10,
            StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true
        })
            canvas.DrawPath(path, line);

        // Start (green) and finish (white with a ring)
        using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var green = new SKPaint { Color = StartGreen, IsAntialias = true };
        using var ring = new SKPaint { Color = BrandDark, Style = SKPaintStyle.Stroke, StrokeWidth = 6, IsAntialias = true };
        var start = ToCanvas(projected[0]);
        var end = ToCanvas(projected[^1]);
        canvas.DrawCircle(end, 18, white);
        canvas.DrawCircle(end, 11, ring);
        canvas.DrawCircle(start, 17, white);
        canvas.DrawCircle(start, 12, green);
        return true;
    }

    // "28:41" under an hour, "1:05:09" above
    public static string FormatDuration(TimeSpan d) =>
        d.TotalHours >= 1 ? $"{(int)d.TotalHours}:{d.Minutes:00}:{d.Seconds:00}" : $"{d.Minutes:00}:{d.Seconds:00}";

    // Short text that goes with the image (and is shared on its own when the user picks text only)
    public static string Caption(ShareCardData run)
    {
        var parts = new List<string> { $"{FormatDuration(run.Duration)}", $"{run.Pace} /km" };
        if (run.AvgHeartRate is int hr) parts.Add($"avg {hr} bpm");
        return $"I ran {run.DistanceKm:0.00} km with RunWise! ({string.Join(" · ", parts)})";
    }
}
