using RunWise.Models;
using SkiaSharp;

namespace RunWise.Services;

// One run, as plain data for the PDF
public sealed class RunReport
{
    public string Title { get; init; } = "";            // "Morning run"
    public string DateText { get; init; } = "";         // "Friday, November 13, 2026 · 6:12 AM – 6:41 AM"
    public DateTime GeneratedAt { get; init; }
    public string DistanceText { get; init; } = "";     // "5.02"
    public List<ReportStat> Tiles { get; init; } = new();
    public byte[]? MapPng { get; init; }                 // route on a map; null offline or without a route
    public bool HasRoute { get; init; }
    public List<(double Km, double Metres)> Elevation { get; init; } = new();
    public List<ReportStat> HeartTiles { get; init; } = new();
    public List<(double Seconds, double Bpm)> HeartRate { get; init; } = new();
    public double DurationSeconds { get; init; }
    public List<ReportRow> Splits { get; init; } = new();

    // Gathers everything for the report; the map is downloaded here, so call it before writing
    public static async Task<RunReport> BuildAsync(RunSession run, IReadOnlyList<(double Seconds, double Bpm)> heartRate)
    {
        var start = run.LocalStartTime;
        var end = run.EndTime is DateTime e && e > run.StartTime
            ? (e.Kind == DateTimeKind.Local ? e : DateTime.SpecifyKind(e, DateTimeKind.Utc).ToLocalTime())
            : start + run.Duration;

        var points = run.RoutePoints
            .Where(p => Math.Abs(p.Latitude) <= 90 && Math.Abs(p.Longitude) <= 180 && !(p.Latitude == 0 && p.Longitude == 0))
            .ToList();

        byte[]? map = null;
        if (points.Count >= 2)
        {
            try
            {
                using var bitmap = await RouteMapImage.TryCreateAsync(points.Select(p => (p.Latitude, p.Longitude)).ToList(), 1030, 520);
                if (bitmap != null)
                {
                    using var image = SKImage.FromBitmap(bitmap);
                    using var data = image.Encode(SKEncodedImageFormat.Jpeg, 88);
                    map = data.ToArray();
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"PDF map failed: {ex.Message}"); }
        }

        var tiles = new List<ReportStat>
        {
            new("Time", RunShareCard.FormatDuration(run.Duration)),
            new("Avg pace", run.AveragePaceMinPerKmFormatted),
            new("Avg speed", run.AveragePaceFormatted),
            new("Max speed", run.MaxSpeedKmh is double s ? $"{s:0.#} km/h" : "--"),
            new("Calories", $"{run.Calories:N0} kcal"),
            new("Steps", run.Steps > 0 ? run.Steps.ToString("N0") : "--"),
        };
        if (run.ElevationGainMeters is double gain)
        {
            tiles.Add(new("Elevation gain", $"{gain:0} m"));
            tiles.Add(new("Elevation loss", run.ElevationLossMeters is double loss ? $"{loss:0} m" : "--"));
        }

        var heartTiles = run.AvgHeartRate is int avg
            ? new List<ReportStat>
            {
                new("Average", $"{avg} bpm"),
                new("Maximum", run.MaxHeartRate is int max ? $"{max} bpm" : "--"),
                new("Minimum", run.MinHeartRate is int min ? $"{min} bpm" : "--"),
            }
            : new List<ReportStat>();

        return new RunReport
        {
            Title = $"{PartOfDay(start)} run",
            DateText = $"{start:dddd, MMMM d, yyyy} · {start:h:mm tt} – {end:h:mm tt}",
            GeneratedAt = DateTime.Now,
            DistanceText = run.DistanceKm.ToString("0.00"),
            Tiles = tiles,
            MapPng = map,
            HasRoute = points.Count >= 2,
            Elevation = ElevationProfile(points),
            HeartTiles = heartTiles,
            HeartRate = heartRate.ToList(),
            DurationSeconds = run.Duration.TotalSeconds,
            Splits = EstimateSplits(run, points),
        };
    }

    private static string PartOfDay(DateTime t) => t.Hour switch
    {
        < 5 => "Night",
        < 12 => "Morning",
        < 17 => "Afternoon",
        < 21 => "Evening",
        _ => "Night",
    };

    private static double Metres(RunSession.RoutePoint a, RunSession.RoutePoint b)
    {
        const double r = 6371000;
        double dLat = (b.Latitude - a.Latitude) * Math.PI / 180, dLon = (b.Longitude - a.Longitude) * Math.PI / 180;
        double h = Math.Pow(Math.Sin(dLat / 2), 2) +
                   Math.Cos(a.Latitude * Math.PI / 180) * Math.Cos(b.Latitude * Math.PI / 180) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 2 * r * Math.Asin(Math.Sqrt(h));
    }

    // Altitude against distance along the route, lightly smoothed (GPS altitude is noisy)
    private static List<(double Km, double Metres)> ElevationProfile(List<RunSession.RoutePoint> points)
    {
        var result = new List<(double, double)>();
        double km = 0;
        for (int i = 0; i < points.Count; i++)
        {
            if (i > 0) km += Metres(points[i - 1], points[i]) / 1000;
            if (points[i].Altitude is double alt) result.Add((km, alt));
        }
        if (result.Count < 5) return new();
        return result.Select((p, i) =>
        {
            var window = result.Skip(Math.Max(0, i - 2)).Take(5).Select(q => q.Item2);
            return (p.Item1, window.Average());
        }).ToList();
    }

    // The route has no timestamps, so per-km splits are estimated from the speed at each point,
    // scaled so they add up to the real moving time. Only when most points have a speed.
    private static List<ReportRow> EstimateSplits(RunSession run, List<RunSession.RoutePoint> points)
    {
        var rows = new List<ReportRow>();
        if (run.DistanceKm < 1 || points.Count < 10 || points.Count(p => p.Speed is > 0.5) < points.Count * 0.7) return rows;

        var segments = new List<(double Metres, double Seconds)>();
        for (int i = 1; i < points.Count; i++)
        {
            var m = Metres(points[i - 1], points[i]);
            var speed = (points[i].Speed is > 0.5 ? points[i].Speed : points[i - 1].Speed) ?? 0;
            segments.Add((m, speed > 0.5 ? m / (speed / 3.6) : 0));
        }
        double totalSeconds = segments.Sum(s => s.Seconds), totalMetres = segments.Sum(s => s.Metres);
        if (totalSeconds <= 0 || totalMetres < 1000) return rows;
        var factor = run.Duration.TotalSeconds / totalSeconds;

        double metres = 0, seconds = 0;
        int km = 1;
        foreach (var (m, s) in segments)
        {
            metres += m;
            seconds += s * factor;
            if (metres >= 1000)
            {
                rows.Add(new($"Km {km}", "", $"{RunShareCard.FormatDuration(TimeSpan.FromSeconds(seconds))} /km"));
                km++;
                metres -= 1000;
                seconds = 0;
            }
        }
        if (metres >= 200)
            rows.Add(new($"Last {metres / 1000:0.00} km", "",
                $"{RunShareCard.FormatDuration(TimeSpan.FromSeconds(seconds / (metres / 1000)))} /km"));
        return rows;
    }
}

public static partial class AnalyticsPdfReport
{
    private static readonly SKColor HeartColor = SKColor.Parse("#E5484D");
    private static readonly SKColor ElevationColor = SKColor.Parse("#22B07D");

    public static void WriteRun(RunReport r, string path)
    {
        using var file = File.Create(path);
        using var w = new Writer(file, $"RunWise – {r.Title}", $"RunWise · {r.Title} · {r.DateText}");

        Header(w, r.Title, r.DateText, r.GeneratedAt);

        // Distance + stats
        w.Ensure(70);
        w.Text("DISTANCE", Margin, w.Y + 10, 9, Muted, bold: true);
        w.Text(r.DistanceText, Margin, w.Y + 52, 44, TextDark, bold: true);
        w.Text("km", Margin + w.Measure(r.DistanceText, 44, bold: true) + 6, w.Y + 52, 16, Muted, bold: true);
        w.Y += 68;
        Tiles(w, r.Tiles, 4);

        // Route
        if (r.HasRoute)
        {
            Section(w, "Route");
            if (r.MapPng != null)
            {
                var height = ContentW * 520f / 1030f;
                w.Ensure(height + 26);
                var box = new SKRect(Margin, w.Y, PageW - Margin, w.Y + height);
                w.C.Save();
                using (var clip = new SKRoundRect(box, 10)) w.C.ClipRoundRect(clip, antialias: true);
                using (var image = SKImage.FromEncodedData(r.MapPng))
                    w.C.DrawImage(image, box, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
                w.C.Restore();
                w.Y += height + 8;
                Legend(w, ("Start", SKColor.Parse("#22B07D")), ("Finish", HeartColor));
            }
            else Note(w, "The map couldn't be downloaded (no internet connection), so it isn't included.");
        }

        // Elevation
        if (r.Elevation.Count > 0)
        {
            Section(w, "Elevation");
            SubTitle(w, "Altitude (m) by distance (km)", 150);
            LineChart(w, r.Elevation, ElevationColor, x => $"{x:0.#} km", fillArea: true);
        }

        // Splits
        if (r.Splits.Count > 0)
        {
            Section(w, "Splits");
            Note(w, "Estimated from the GPS speed along the route.");
            Rows(w, r.Splits);
        }

        // Heart rate
        Section(w, "Heart rate");
        if (r.HeartTiles.Count > 0) Tiles(w, r.HeartTiles, 3);
        if (r.HeartRate.Count >= 2)
        {
            SubTitle(w, "Heart rate (bpm) during the run", 150);
            LineChart(w, r.HeartRate, HeartColor, x => RunShareCard.FormatDuration(TimeSpan.FromSeconds(x)), fillArea: false,
                xMax: r.DurationSeconds > 0 ? r.DurationSeconds : null);
        }
        else if (r.HeartTiles.Count == 0)
            Note(w, "No heart rate was recorded for this run. Wear a watch connected through Health Connect to include it.");

        w.Y += 14;
        foreach (var line in w.Wrap("This report shows your own recorded data. It is for information only and is not medical advice.", 8, ContentW))
        {
            w.Ensure(12);
            w.Text(line, Margin, w.Y + 9, 8, Muted);
            w.Y += 11;
        }
    }

    private static void Legend(Writer w, params (string Name, SKColor Color)[] items)
    {
        var x = Margin;
        foreach (var (name, color) in items)
        {
            using (var paint = new SKPaint { Color = color, IsAntialias = true })
                w.C.DrawCircle(x + 4, w.Y + 7, 4, paint);
            w.Text(name, x + 12, w.Y + 10, 9, Muted);
            x += 12 + w.Measure(name, 9) + 16;
        }
        w.Y += 18;
    }

    // Simple line chart: y gridlines with values, a few x labels, optional soft fill under the line
    private static void LineChart(Writer w, List<(double X, double Y)> points, SKColor color, Func<double, string> xLabel,
        bool fillArea, double? xMax = null)
    {
        const float height = 140;
        w.Ensure(height + 10);
        var top = w.Y;
        var plot = new SKRect(Margin + 34, top + 6, PageW - Margin, top + height - 20);

        double minX = 0, maxX = xMax ?? points.Max(p => p.X);
        double minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);
        // Some headroom, and never a flat zero-height range
        var span = Math.Max(maxY - minY, 10);
        double lo = Math.Floor((minY - span * 0.1) / 5) * 5, hi = Math.Ceiling((maxY + span * 0.1) / 5) * 5;
        if (maxX <= minX) maxX = minX + 1;

        for (int i = 0; i <= 4; i++)
        {
            var y = plot.Bottom - plot.Height * i / 4;
            w.Line(plot.Left, y, plot.Right, i == 0 ? Muted.WithAlpha(120) : LineColor);
            w.Text((lo + (hi - lo) * i / 4).ToString("0"), plot.Left - 6, y + 3, 8, Muted, align: SKTextAlign.Right);
        }
        for (int i = 0; i <= 4; i++)
        {
            var x = plot.Left + plot.Width * i / 4;
            var align = i == 0 ? SKTextAlign.Left : i == 4 ? SKTextAlign.Right : SKTextAlign.Center;
            w.Text(xLabel(minX + (maxX - minX) * i / 4), x, plot.Bottom + 13, 8, Muted, align: align);
        }

        SKPoint P((double X, double Y) p) => new(
            plot.Left + (float)((p.X - minX) / (maxX - minX)) * plot.Width,
            plot.Bottom - (float)((p.Y - lo) / (hi - lo)) * plot.Height);

        using var builder = new SKPathBuilder();
        builder.MoveTo(P(points[0]));
        foreach (var p in points.Skip(1)) builder.LineTo(P(p));
        using var line = builder.Detach();

        if (fillArea)
        {
            using var areaBuilder = new SKPathBuilder();
            areaBuilder.MoveTo(new SKPoint(P(points[0]).X, plot.Bottom));
            foreach (var p in points) areaBuilder.LineTo(P(p));
            areaBuilder.LineTo(new SKPoint(P(points[^1]).X, plot.Bottom));
            areaBuilder.Close();
            using var area = areaBuilder.Detach();
            using var fill = new SKPaint { Color = color.WithAlpha(40), IsAntialias = true };
            w.C.DrawPath(area, fill);
        }
        using (var stroke = new SKPaint
        {
            Color = color, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f,
            StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round, IsAntialias = true
        })
            w.C.DrawPath(line, stroke);

        w.Y = top + height + 4;
    }
}
