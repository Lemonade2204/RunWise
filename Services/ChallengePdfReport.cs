using RunWise.Models;
using SkiaSharp;

namespace RunWise.Services;

// A finished Run Together challenge, as plain data for the printable PDF
public sealed class ChallengeReport
{
    public string Headline { get; init; } = "";          // "You won by 2.2 km"
    public string DateText { get; init; } = "";          // "20–27 Nov 2026"
    public string DetailText { get; init; } = "";        // "7-day challenge · 3 runners"
    public DateTime GeneratedAt { get; init; }
    public List<ReportStat> Totals { get; init; } = new();
    public List<Standing> Standings { get; init; } = new();
    // table columns, in order (you first)
    public List<(string Name, string Color)> Runners { get; init; } = new();
    public List<ChallengeStatRow> Compare { get; init; } = new();
    public List<DayLine> Days { get; init; } = new();
    public List<DayMap> Maps { get; init; } = new();
    public string MapsNote { get; init; } = "";

    public sealed record Standing(string Place, string Name, string Detail, string Km, double Bar, string Color, bool IsMe, bool IsWinner);
    public sealed record DayLine(string Day, string Date, List<string> Km, string Winner, string WinnerColor);
    public sealed record DayMap(string Title, string Subtitle, byte[] Jpeg, List<(string Name, string Color)> Legend);

    // Each day's routes on one map, in each runner's colour. Downloads map tiles, so call it
    // off the UI thread. Days without shared routes are skipped.
    public static async Task<List<DayMap>> BuildMapsAsync(IReadOnlyList<ChallengeRunner> runners, IReadOnlyList<ChallengeDay> days)
    {
        var maps = new List<DayMap>();
        foreach (var day in days)
        {
            var lines = new List<(IReadOnlyList<(double Lat, double Lon)> Points, SKColor Color)>();
            var legend = new List<(string, string)>();
            foreach (var r in runners)
            {
                var routes = day.RunsOf(r.UserId).Select(x => x.RoutePoints).Where(p => p.Count >= 2).ToList();
                if (routes.Count == 0) continue;
                lines.AddRange(routes.Select(p => (p, SKColor.Parse(r.Color))));
                legend.Add((r.Name, r.Color));
            }
            if (lines.Count == 0) continue;

            try
            {
                using var bitmap = await RouteMapImage.TryCreateAsync(lines, 1030, 560, endMarkers: false);
                if (bitmap == null) continue;
                using var image = SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Jpeg, 86);
                var km = string.Join("  ·  ", runners
                    .Where(r => day.RunsOf(r.UserId).Count > 0)
                    .Select(r => $"{r.Name} {ChallengeScore.Km(day.KmOf(r.UserId))} km"));
                maps.Add(new DayMap($"Day {day.Number}", $"{day.Start.LocalDateTime:dddd d MMMM}  ·  {km}", data.ToArray(), legend));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Challenge PDF map failed: {ex.Message}");
            }
        }
        return maps;
    }
}

public static partial class AnalyticsPdfReport
{
    public static void WriteChallenge(ChallengeReport r, string path)
    {
        using var file = File.Create(path);
        using var w = new Writer(file, "RunWise – Run Together results", $"RunWise · Run Together · {r.DateText}");

        Header(w, "Run Together results", $"{r.DateText} · {r.DetailText}", r.GeneratedAt);

        // ---- Result ----
        w.Ensure(64);
        w.Text("RESULT", Margin, w.Y + 10, 9, Muted, bold: true);
        foreach (var line in w.Wrap(r.Headline, 24, ContentW))
        {
            w.Text(line, Margin, w.Y + 40, 24, TextDark, bold: true);
            w.Y += 30;
        }
        w.Y += 24;
        Tiles(w, r.Totals, 4);

        // ---- Final standings ----
        Section(w, "Final standings");
        foreach (var s in r.Standings)
        {
            const float rowH = 44;
            w.Ensure(rowH);
            var color = SKColor.Parse(s.Color);
            if (s.IsMe) w.Fill(new SKRect(Margin - 6, w.Y, PageW - Margin + 6, w.Y + rowH - 4), TileBg, 8);

            // place, coloured dot, name + detail, km
            w.Text(s.Place, Margin + 4, w.Y + 18, 11, Muted, bold: true);
            using (var dot = new SKPaint { Color = color, IsAntialias = true })
                w.C.DrawCircle(Margin + 44, w.Y + 14, 5, dot);
            var kmWidth = w.Measure(s.Km, 13, bold: true);
            var name = w.Fit(s.Name, 12, ContentW - 260, bold: true);
            w.Text(name, Margin + 56, w.Y + 18, 12, TextDark, bold: true);
            if (s.IsWinner)
            {
                // small "WINNER" tag in the runner's colour
                var x = Margin + 56 + w.Measure(name, 12, bold: true) + 8;
                var tagW = w.Measure("WINNER", 7.5f, bold: true) + 10;
                w.Fill(new SKRect(x, w.Y + 8, x + tagW, w.Y + 20), color.WithAlpha(40), 6);
                w.Text("WINNER", x + 5, w.Y + 17, 7.5f, color, bold: true);
            }
            w.Text(s.Detail, Margin + 56, w.Y + 31, 9, Muted);
            w.Text(s.Km, PageW - Margin, w.Y + 19, 13, TextDark, bold: true, align: SKTextAlign.Right);

            // share of the winner's distance
            var track = new SKRect(PageW - Margin - 140, w.Y + 27, PageW - Margin, w.Y + 31);
            w.Fill(track, LineColor, 2);
            if (s.Bar > 0) w.Fill(new SKRect(track.Left, track.Top, track.Left + track.Width * (float)Math.Clamp(s.Bar, 0, 1), track.Bottom), color, 2);
            w.Y += rowH;
        }

        // ---- Comparison table ----
        Section(w, "Head to head");
        CompareTable(w, r.Runners, r.Compare);

        // ---- Day by day ----
        Section(w, "Day by day");
        DayTable(w, r.Runners, r.Days);

        // ---- Route maps ----
        if (r.Maps.Count > 0)
        {
            Section(w, "Routes");
            if (r.MapsNote.Length > 0) Note(w, r.MapsNote);
            foreach (var map in r.Maps)
            {
                var height = ContentW * 560f / 1030f;
                w.Ensure(height + 54);
                w.Text(map.Title, Margin, w.Y + 12, 12, TextDark, bold: true);
                w.Text(w.Fit(map.Subtitle, 9, ContentW - 60), Margin + 50, w.Y + 12, 9, Muted);
                w.Y += 20;
                var box = new SKRect(Margin, w.Y, PageW - Margin, w.Y + height);
                w.C.Save();
                using (var clip = new SKRoundRect(box, 10)) w.C.ClipRoundRect(clip, antialias: true);
                using (var image = SKImage.FromEncodedData(map.Jpeg))
                    w.C.DrawImage(image, box, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
                w.C.Restore();
                w.Y += height + 6;
                Legend(w, map.Legend.Select(l => (l.Name, SKColor.Parse(l.Color))).ToArray());
                w.Y += 6;
            }
        }
        else if (r.MapsNote.Length > 0)
        {
            Section(w, "Routes");
            Note(w, r.MapsNote);
        }

        w.Y += 14;
        foreach (var line in w.Wrap("Distances are the runs each runner saved during the challenge. Routes are only shown for runners who chose to share them.", 8, ContentW))
        {
            w.Ensure(12);
            w.Text(line, Margin, w.Y + 9, 8, Muted);
            w.Y += 11;
        }
    }

    // Stat names down the left, one column per runner; the best value(s) in each row highlighted
    private static void CompareTable(Writer w, List<(string Name, string Color)> runners, List<ChallengeStatRow> rows)
    {
        const float labelW = 130, rowH = 26;
        var colW = (ContentW - labelW) / Math.Max(1, runners.Count);

        // header: dot + name per runner
        w.Ensure(rowH * 2);
        for (int i = 0; i < runners.Count; i++)
        {
            var center = Margin + labelW + colW * i + colW / 2;
            var name = w.Fit(runners[i].Name, 9, colW - 16, bold: true);
            var width = w.Measure(name, 9, bold: true) + 12;
            using (var dot = new SKPaint { Color = SKColor.Parse(runners[i].Color), IsAntialias = true })
                w.C.DrawCircle(center - width / 2 + 4, w.Y + 11, 4, dot);
            w.Text(name, center - width / 2 + 12, w.Y + 14, 9, SKColor.Parse(runners[i].Color), bold: true);
        }
        w.Y += 22;
        w.Line(Margin, w.Y, PageW - Margin, LineColor);

        var stripe = false;
        foreach (var row in rows)
        {
            w.Ensure(rowH);
            if (stripe) w.Fill(new SKRect(Margin, w.Y, PageW - Margin, w.Y + rowH), TileBg, 4);
            stripe = !stripe;
            w.Text(w.Fit(row.Label, 10, labelW - 8), Margin + 6, w.Y + 17, 10, Muted);
            for (int i = 0; i < runners.Count && i < row.Values.Count; i++)
            {
                var center = Margin + labelW + colW * i + colW / 2;
                var best = row.Best[i];
                var color = SKColor.Parse(runners[i].Color);
                var text = w.Fit(row.Values[i], 10, colW - 10, bold: best);
                if (best)
                {
                    var width = w.Measure(text, 10, bold: true) + 12;
                    w.Fill(new SKRect(center - width / 2, w.Y + 5, center + width / 2, w.Y + rowH - 5), color.WithAlpha(38), 6);
                }
                w.Text(text, center, w.Y + 17, 10, best ? color : TextDark, bold: best, align: SKTextAlign.Center);
            }
            w.Y += rowH;
        }
        w.Y += 6;
    }

    // One line per day: each runner's km and who won it
    private static void DayTable(Writer w, List<(string Name, string Color)> runners, List<ChallengeReport.DayLine> days)
    {
        const float dayW = 92, winnerW = 110, rowH = 24;
        var colW = (ContentW - dayW - winnerW) / Math.Max(1, runners.Count);

        w.Ensure(rowH * 2);
        w.Text("Day", Margin + 6, w.Y + 14, 9, Muted, bold: true);
        for (int i = 0; i < runners.Count; i++)
            w.Text(w.Fit(runners[i].Name, 9, colW - 8, bold: true), Margin + dayW + colW * i + colW / 2, w.Y + 14, 9,
                SKColor.Parse(runners[i].Color), bold: true, align: SKTextAlign.Center);
        w.Text("Day winner", PageW - Margin - 6, w.Y + 14, 9, Muted, bold: true, align: SKTextAlign.Right);
        w.Y += 20;
        w.Line(Margin, w.Y, PageW - Margin, LineColor);

        var stripe = false;
        foreach (var d in days)
        {
            w.Ensure(rowH);
            if (stripe) w.Fill(new SKRect(Margin, w.Y, PageW - Margin, w.Y + rowH), TileBg, 4);
            stripe = !stripe;
            w.Text(d.Day, Margin + 6, w.Y + 11, 9, TextDark, bold: true);
            w.Text(d.Date, Margin + 6, w.Y + 21, 7.5f, Muted);
            for (int i = 0; i < runners.Count && i < d.Km.Count; i++)
                w.Text(d.Km[i], Margin + dayW + colW * i + colW / 2, w.Y + 16, 10, TextDark, align: SKTextAlign.Center);
            w.Text(w.Fit(d.Winner, 9, winnerW - 8, bold: true), PageW - Margin - 6, w.Y + 16, 9,
                SKColor.Parse(d.WinnerColor), bold: true, align: SKTextAlign.Right);
            w.Y += rowH;
        }
        w.Y += 6;
    }
}
