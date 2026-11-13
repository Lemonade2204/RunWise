using SkiaSharp;

namespace RunWise.Services;

public sealed record ReportStat(string Label, string Value);
public sealed record ReportRow(string Title, string Subtitle, string Value);
public sealed record ReportBar(string Label, string Value, double Fill, Color Color);
public sealed record ReportZone(string Name, string Range, double Share, Color Color);

// Everything the Health Analytics page shows, as plain data for the PDF
public sealed class AnalyticsReport
{
    public string RangeTitle { get; init; } = "";
    public string PeriodText { get; init; } = "";
    public DateTime GeneratedAt { get; init; }

    public List<ReportStat> ActivityTiles { get; init; } = new();
    public List<ReportStat> ActivityStats { get; init; } = new();
    public List<(int Index, string Text)> AxisLabels { get; init; } = new();
    public List<double> DistancePerDay { get; init; } = new();
    public List<ReportRow> Runs { get; init; } = new();

    public List<ReportBar> WeeklyBars { get; init; } = new();
    public string PaceChange { get; init; } = "";

    public string? RiskTitle { get; init; }
    public string RiskText { get; init; } = "";
    public Color RiskColor { get; init; } = Colors.Black;
    public Color RiskSoft { get; init; } = Colors.White;

    public List<ReportStat> NutritionTiles { get; init; } = new();
    public List<double> EatenPerDay { get; init; } = new();
    public List<double> BurnedPerDay { get; init; } = new();
    public List<ReportStat> CaloriesStats { get; init; } = new();
    public List<ReportRow> CaloriesDays { get; init; } = new();

    public List<ReportStat> HeartTiles { get; init; } = new();
    public List<ReportZone> Zones { get; init; } = new();
    public string ZonesNote { get; init; } = "";
    public List<ReportRow> HeartRuns { get; init; } = new();

    public List<ReportStat> BodyTiles { get; init; } = new();
    public string BmiCategory { get; init; } = "";
    public Color BmiColor { get; init; } = Colors.Gray;
    public List<ReportStat> BodyStats { get; init; } = new();
}

// Everything the Statistics page shows for the selected period
public sealed class StatisticsReport
{
    public string RangeTitle { get; init; } = "";
    public string PeriodText { get; init; } = "";
    public DateTime GeneratedAt { get; init; }
    public string TotalDistance { get; init; } = "";
    public string SummaryDetails { get; init; } = "";
    public string ChartTitle { get; init; } = "";
    public List<(int Index, string Text)> AxisLabels { get; init; } = new();
    public List<double> ChartValues { get; init; } = new();
    public List<ReportStat> Tiles { get; init; } = new();
    public List<ReportRow> Runs { get; init; } = new();
}

// Draws the analytics and statistics reports as vector A4 PDFs (text stays sharp and selectable)
public static partial class AnalyticsPdfReport
{
    private const float PageW = 595, PageH = 842, Margin = 40, ContentW = PageW - 2 * Margin, Bottom = PageH - 56;

    private static readonly SKColor Brand = SKColor.Parse("#4A6CF7");
    private static readonly SKColor BrandLight = SKColor.Parse("#7B93FF");
    private static readonly SKColor TextDark = SKColor.Parse("#1B2237");
    private static readonly SKColor Muted = SKColor.Parse("#7A8399");
    private static readonly SKColor TileBg = SKColor.Parse("#F3F5FB");
    private static readonly SKColor LineColor = SKColor.Parse("#E6EAF3");
    private static readonly SKColor DistanceColor = SKColor.Parse("#4A6CF7");
    private static readonly SKColor EatenColor = SKColor.Parse("#22B07D");
    private static readonly SKColor BurnedColor = SKColor.Parse("#F59E0B");

    public static void Write(AnalyticsReport r, string path)
    {
        using var file = File.Create(path);
        using (var w = new Writer(file, $"RunWise Health Analytics – {r.RangeTitle}", $"RunWise · Health Analytics · {r.PeriodText}"))
        {
            Header(w, "Health Analytics", $"{r.RangeTitle} · {r.PeriodText}", r.GeneratedAt);

            // Activity
            Section(w, "Activity");
            Tiles(w, r.ActivityTiles, 4);
            KeyValues(w, r.ActivityStats);
            w.Y += 8;
            SubTitle(w, "Distance per day (km)", 160);
            Chart(w, r.AxisLabels, new[] { (DistanceColor, r.DistancePerDay) });

            // Training trends
            if (r.WeeklyBars.Count > 0)
            {
                Section(w, "This week vs. your last 6 weeks");
                if (r.PaceChange.Length > 0) Note(w, $"Pace over 6 weeks: {r.PaceChange}");
                foreach (var bar in r.WeeklyBars) Bar(w, bar);
            }

            // Injury risk
            if (r.RiskTitle != null)
            {
                Section(w, "Injury risk");
                Callout(w, r.RiskTitle, r.RiskText, ToSk(r.RiskColor), ToSk(r.RiskSoft));
            }

            // Nutrition
            Section(w, "Calories");
            Tiles(w, r.NutritionTiles, 4);
            KeyValues(w, r.CaloriesStats);
            w.Y += 8;
            SubTitle(w, "Eaten vs. burned per day (kcal)", 160, ("Eaten", EatenColor), ("Burned", BurnedColor));
            Chart(w, r.AxisLabels, new[] { (EatenColor, r.EatenPerDay), (BurnedColor, r.BurnedPerDay) });
            if (r.CaloriesDays.Count > 0)
            {
                SubTitle(w, "By day");
                Rows(w, r.CaloriesDays);
            }

            // Heart rate
            Section(w, "Heart rate");
            Tiles(w, r.HeartTiles, 3);
            SubTitle(w, "Heart rate zones", r.Zones.Count > 0 ? 75 : 20);
            if (r.Zones.Count > 0) Zones(w, r.Zones);
            if (r.ZonesNote.Length > 0) Note(w, r.ZonesNote);
            if (r.HeartRuns.Count > 0)
            {
                SubTitle(w, "Runs with heart rate");
                Rows(w, r.HeartRuns);
            }

            // Body
            Section(w, "Body");
            Tiles(w, r.BodyTiles, 3);
            w.Ensure(18);
            w.Text(r.BmiCategory, Margin, w.Y + 11, 11, ToSk(r.BmiColor), bold: true);
            w.Y += 20;
            KeyValues(w, r.BodyStats);

            // Runs
            Section(w, $"Runs ({r.Runs.Count})");
            if (r.Runs.Count > 0) Rows(w, r.Runs);
            else Note(w, "No runs in this period.");

            w.Y += 14;
            foreach (var line in w.Wrap("This report summarises your own logged data. It is for information only and is not medical advice.", 8, ContentW))
            {
                w.Ensure(12);
                w.Text(line, Margin, w.Y + 9, 8, Muted);
                w.Y += 11;
            }
        }
    }

    // ---------- Blocks ----------

    private static void Header(Writer w, string title, string subtitle, DateTime generatedAt)
    {
        using (var shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(PageW, 120),
                   new[] { Brand, BrandLight }, SKShaderTileMode.Clamp))
        using (var paint = new SKPaint { Shader = shader, IsAntialias = true })
            w.C.DrawRect(new SKRect(0, 0, PageW, 118), paint);

        w.Text("RUNWISE", Margin, 38, 10, SKColors.White.WithAlpha(200), bold: true);
        w.Text(title, Margin, 68, 26, SKColors.White, bold: true);
        w.Text(subtitle, Margin, 92, 12, SKColors.White.WithAlpha(230));
        w.Text($"Generated {generatedAt:MMM d, yyyy · HH:mm}", PageW - Margin, 38, 9,
            SKColors.White.WithAlpha(200), align: SKTextAlign.Right);
        w.Y = 140;
    }

    // ---------- Statistics report ----------

    public static void WriteStatistics(StatisticsReport r, string path)
    {
        using var file = File.Create(path);
        using (var w = new Writer(file, $"RunWise Statistics – {r.RangeTitle}", $"RunWise · Statistics · {r.RangeTitle} · {r.PeriodText}"))
        {
            Header(w, "Statistics", $"{r.RangeTitle} · {r.PeriodText}", r.GeneratedAt);

            Section(w, "Summary");
            w.Ensure(60);
            w.Text("Total distance", Margin, w.Y + 10, 10, Muted);
            w.Text(r.TotalDistance, Margin, w.Y + 42, 30, TextDark, bold: true);
            w.Text(r.SummaryDetails, Margin, w.Y + 60, 10.5f, Muted);
            w.Y += 74;
            SubTitle(w, r.ChartTitle, 160);
            Chart(w, r.AxisLabels, new[] { (DistanceColor, r.ChartValues) });

            Section(w, "Details");
            Tiles(w, r.Tiles, 3);

            Section(w, $"Runs ({r.Runs.Count})");
            if (r.Runs.Count > 0) Rows(w, r.Runs);
            else Note(w, "No runs in this period.");
        }
    }

    private static void Section(Writer w, string title)
    {
        // Keep a heading together with the start of its content
        w.Ensure(110);
        w.Y += 10;
        w.Fill(new SKRect(Margin, w.Y + 2, Margin + 4, w.Y + 18), Brand, 2);
        w.Text(title, Margin + 12, w.Y + 15, 15, TextDark, bold: true);
        w.Y += 28;
    }

    // keepWith: room the following block needs, so the subtitle doesn't sit alone at the bottom of a page
    private static void SubTitle(Writer w, string title, params (string Name, SKColor Color)[] legend) =>
        SubTitle(w, title, 40, legend);

    private static void SubTitle(Writer w, string title, float keepWith, params (string Name, SKColor Color)[] legend)
    {
        w.Ensure(18 + keepWith);
        w.Text(title, Margin, w.Y + 11, 10, Muted, bold: true);
        var x = PageW - Margin;
        foreach (var (name, color) in legend.Reverse())
        {
            var width = w.Measure(name, 9);
            w.Text(name, x, w.Y + 11, 9, Muted, align: SKTextAlign.Right);
            x -= width + 6;
            w.Fill(new SKRect(x - 7, w.Y + 4, x, w.Y + 11), color, 2);
            x -= 18;
        }
        w.Y += 18;
    }

    private static void Note(Writer w, string text)
    {
        foreach (var line in w.Wrap(text, 9.5f, ContentW))
        {
            w.Ensure(14);
            w.Text(line, Margin, w.Y + 10, 9.5f, Muted);
            w.Y += 14;
        }
        w.Y += 4;
    }

    private static void Tiles(Writer w, List<ReportStat> stats, int columns)
    {
        const float height = 50, gap = 8;
        var width = (ContentW - gap * (columns - 1)) / columns;
        for (int i = 0; i < stats.Count; i += columns)
        {
            w.Ensure(height + gap);
            for (int c = 0; c < columns && i + c < stats.Count; c++)
            {
                var x = Margin + c * (width + gap);
                w.Fill(new SKRect(x, w.Y, x + width, w.Y + height), TileBg, 8);
                w.Text(w.Fit(stats[i + c].Value, 15, width - 20, bold: true), x + 10, w.Y + 23, 15, TextDark, bold: true);
                w.Text(stats[i + c].Label, x + 10, w.Y + 39, 9, Muted);
            }
            w.Y += height + gap;
        }
    }

    private static void KeyValues(Writer w, List<ReportStat> stats)
    {
        foreach (var s in stats)
        {
            w.Ensure(20);
            w.Text(s.Label, Margin, w.Y + 13, 10, Muted);
            w.Text(s.Value, PageW - Margin, w.Y + 13, 10, TextDark, bold: true, align: SKTextAlign.Right);
            w.Line(Margin, w.Y + 19, PageW - Margin, LineColor);
            w.Y += 20;
        }
    }

    private static void Rows(Writer w, List<ReportRow> rows)
    {
        foreach (var row in rows)
        {
            w.Ensure(32);
            var valueWidth = w.Measure(row.Value, 11, bold: true);
            w.Text(w.Fit(row.Title, 10, ContentW - valueWidth - 16, bold: true), Margin, w.Y + 13, 10, TextDark, bold: true);
            if (row.Subtitle.Length > 0)
                w.Text(w.Fit(row.Subtitle, 9, ContentW - valueWidth - 16), Margin, w.Y + 26, 9, Muted);
            w.Text(row.Value, PageW - Margin, w.Y + 19, 11, TextDark, bold: true, align: SKTextAlign.Right);
            w.Line(Margin, w.Y + 31, PageW - Margin, LineColor);
            w.Y += 32;
        }
        w.Y += 6;
    }

    private static void Bar(Writer w, ReportBar bar)
    {
        w.Ensure(32);
        w.Text(bar.Label, Margin, w.Y + 11, 10, TextDark);
        w.Text(bar.Value, PageW - Margin, w.Y + 11, 10, TextDark, bold: true, align: SKTextAlign.Right);
        var track = new SKRect(Margin, w.Y + 17, PageW - Margin, w.Y + 23);
        w.Fill(track, TileBg, 3);
        var fill = (float)Math.Clamp(bar.Fill, 0, 1);
        if (fill > 0) w.Fill(new SKRect(track.Left, track.Top, track.Left + track.Width * fill, track.Bottom), ToSk(bar.Color), 3);
        w.Y += 32;
    }

    private static void Callout(Writer w, string title, string text, SKColor accent, SKColor soft)
    {
        var lines = w.Wrap(text, 10, ContentW - 28);
        var height = 34 + lines.Count * 14;
        w.Ensure(height + 8);
        w.Fill(new SKRect(Margin, w.Y, PageW - Margin, w.Y + height), soft, 10);
        w.Fill(new SKRect(Margin, w.Y, Margin + 4, w.Y + height), accent, 2);
        w.Text(title, Margin + 14, w.Y + 20, 12, accent, bold: true);
        var y = w.Y + 36;
        foreach (var line in lines)
        {
            w.Text(line, Margin + 14, y, 10, TextDark);
            y += 14;
        }
        w.Y += height + 8;
    }

    private static void Zones(Writer w, List<ReportZone> zones)
    {
        w.Ensure(70);
        // One stacked bar, then a legend column per zone
        var x = Margin;
        var bar = new SKRect(Margin, w.Y, PageW - Margin, w.Y + 14);
        w.Fill(bar, TileBg, 7);
        w.C.Save();
        using (var clip = new SKRoundRect(bar, 7)) w.C.ClipRoundRect(clip, antialias: true);
        foreach (var z in zones)
        {
            var width = bar.Width * (float)Math.Clamp(z.Share, 0, 1);
            if (width > 0) w.Fill(new SKRect(x, bar.Top, x + width, bar.Bottom), ToSk(z.Color));
            x += width;
        }
        w.C.Restore();
        w.Y += 24;

        var col = ContentW / zones.Count;
        for (int i = 0; i < zones.Count; i++)
        {
            var z = zones[i];
            var cx = Margin + i * col;
            w.Fill(new SKRect(cx, w.Y + 3, cx + 8, w.Y + 11), ToSk(z.Color), 2);
            w.Text($"{z.Share:P0}", cx + 13, w.Y + 11, 12, TextDark, bold: true);
            w.Text(z.Name, cx, w.Y + 26, 9.5f, TextDark);
            w.Text($"{z.Range} bpm", cx, w.Y + 38, 8.5f, Muted);
        }
        w.Y += 46;
    }

    // Grouped bar chart over the days of the range, with a few gridlines
    private static void Chart(Writer w, List<(int Index, string Text)> labels, (SKColor Color, List<double> Values)[] series)
    {
        const float height = 150;
        w.Ensure(height + 10);
        var top = w.Y;
        var plot = new SKRect(Margin + 34, top + 6, PageW - Margin, top + height - 20);

        var count = series.Max(s => s.Values.Count);
        var max = series.SelectMany(s => s.Values).DefaultIfEmpty(0).Max();
        if (count == 0 || max <= 0)
        {
            w.Fill(new SKRect(Margin, top, PageW - Margin, top + 60), TileBg, 8);
            w.Text("No data for this period", PageW / 2, top + 34, 10, Muted, align: SKTextAlign.Center);
            w.Y = top + 70;
            return;
        }

        var niceMax = NiceCeiling(max);
        for (int i = 0; i <= 4; i++)
        {
            var y = plot.Bottom - plot.Height * i / 4;
            w.Line(plot.Left, y, plot.Right, i == 0 ? Muted.WithAlpha(120) : LineColor);
            w.Text((niceMax * i / 4).ToString(niceMax >= 20 ? "N0" : "0.#"), plot.Left - 6, y + 3, 8, Muted, align: SKTextAlign.Right);
        }

        var slot = plot.Width / count;
        var group = slot * (series.Length > 1 ? 0.8f : 0.6f);
        var barWidth = group / series.Length;
        for (int d = 0; d < count; d++)
        {
            for (int s = 0; s < series.Length; s++)
            {
                if (d >= series[s].Values.Count) continue;
                var v = (float)(series[s].Values[d] / niceMax);
                if (v <= 0) continue;
                var x = plot.Left + d * slot + (slot - group) / 2 + s * barWidth;
                var radius = Math.Min(3, barWidth / 3);
                w.Fill(new SKRect(x, plot.Bottom - plot.Height * v, x + barWidth - (series.Length > 1 ? 1 : 0), plot.Bottom), series[s].Color, radius);
            }
        }

        foreach (var (index, text) in labels)
        {
            // Keep the end labels inside the margins
            var half = w.Measure(text, 8) / 2;
            var x = Math.Clamp(plot.Left + (index + 0.5f) * slot, Margin + half, PageW - Margin - half);
            w.Text(text, x, plot.Bottom + 13, 8, Muted, align: SKTextAlign.Center);
        }

        w.Y = top + height + 4;
    }

    // ---------- Helpers ----------

    private static double NiceCeiling(double value)
    {
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (var step in new[] { 1, 2, 2.5, 5, 10 })
            if (value <= step * magnitude) return step * magnitude;
        return 10 * magnitude;
    }

    private static SKColor ToSk(Color c) =>
        new((byte)(c.Red * 255), (byte)(c.Green * 255), (byte)(c.Blue * 255), (byte)(c.Alpha * 255));

    // Page/cursor bookkeeping: starts new pages as content runs past the bottom margin
    private sealed class Writer : IDisposable
    {
        private readonly SKDocument _doc;
        private readonly string _footer;
        private readonly SKTypeface _regular = Typeface(SKFontStyle.Normal);
        private readonly SKTypeface _bold = Typeface(SKFontStyle.Bold);

        // "sans-serif" is the system font on Android; elsewhere fall back to the default family in the same weight
        private static SKTypeface Typeface(SKFontStyle style) =>
            SKFontManager.Default.MatchFamily("sans-serif", style)
            ?? SKFontManager.Default.MatchFamily(null, style)
            ?? SKTypeface.Default;
        private SKCanvas? _canvas;
        private int _page;

        public float Y;
        public SKCanvas C => _canvas!;

        public Writer(Stream stream, string title, string footer)
        {
            _footer = footer;
            _doc = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata
            {
                Title = title,
                Creator = "RunWise",
                Producer = "RunWise",
                Creation = DateTime.Now,
                Modified = DateTime.Now,
            });
            NewPage();
        }

        public void NewPage()
        {
            EndPage();
            _page++;
            _canvas = _doc.BeginPage(PageW, PageH);
            Y = Margin;
        }

        public void Ensure(float height)
        {
            if (Y + height > Bottom) NewPage();
        }

        private void EndPage()
        {
            if (_canvas == null) return;
            Line(Margin, PageH - 38, PageW - Margin, LineColor);
            Text(_footer, Margin, PageH - 24, 8, Muted);
            Text($"Page {_page}", PageW - Margin, PageH - 24, 8, Muted, align: SKTextAlign.Right);
            _doc.EndPage();
            _canvas = null;
        }

        private SKFont Font(float size, bool bold) => new(bold ? _bold : _regular, size);

        public void Text(string text, float x, float y, float size, SKColor color, bool bold = false, SKTextAlign align = SKTextAlign.Left)
        {
            using var font = Font(size, bold);
            using var paint = new SKPaint { Color = color, IsAntialias = true };
            C.DrawText(Clean(text), x, y, align, font, paint);
        }

        public float Measure(string text, float size, bool bold = false)
        {
            using var font = Font(size, bold);
            return font.MeasureText(Clean(text));
        }

        // Shortens text with "…" so it fits the width
        public string Fit(string text, float size, float width, bool bold = false)
        {
            if (Measure(text, size, bold) <= width) return text;
            while (text.Length > 1 && Measure(text + "…", size, bold) > width) text = text[..^1];
            return text.TrimEnd() + "…";
        }

        public List<string> Wrap(string text, float size, float width)
        {
            var lines = new List<string>();
            foreach (var paragraph in text.Split('\n'))
            {
                var line = "";
                foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var candidate = line.Length == 0 ? word : $"{line} {word}";
                    if (line.Length > 0 && Measure(candidate, size) > width)
                    {
                        lines.Add(line);
                        line = word;
                    }
                    else line = candidate;
                }
                lines.Add(line);
            }
            return lines;
        }

        public void Fill(SKRect rect, SKColor color, float radius = 0)
        {
            using var paint = new SKPaint { Color = color, IsAntialias = true };
            if (radius > 0) C.DrawRoundRect(rect, radius, radius, paint);
            else C.DrawRect(rect, paint);
        }

        public void Line(float x1, float y, float x2, SKColor color)
        {
            using var paint = new SKPaint { Color = color, StrokeWidth = 0.75f, IsAntialias = true };
            C.DrawLine(x1, y, x2, y, paint);
        }

        // The PDF fonts have no glyphs for the arrows used on screen
        private static string Clean(string text) => text
            .Replace("▲ ", "+").Replace("▼ ", "-")
            .Replace("↓ ", "").Replace("↑ ", "")
            .Replace("▲", "+").Replace("▼", "-");

        public void Dispose()
        {
            EndPage();
            _doc.Close();
            _doc.Dispose();
        }
    }
}
