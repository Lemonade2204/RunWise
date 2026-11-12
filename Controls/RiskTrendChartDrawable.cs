using Microsoft.Maui.Graphics;
using RunWise.Services.InjuryRisk;

namespace RunWise.Controls
{
    // Daily risk score over the last weeks, drawn over LOW / MODERATE / HIGH bands.
    // Days without an assessment are left as gaps in the line.
    public class RiskTrendChartDrawable : IDrawable
    {
        private static readonly Color LabelColor = Color.FromArgb("#5B6275");
        private static readonly Color LineColor = Color.FromArgb("#4A6CF7");

        private const float RightAxisWidth = 30;
        private const float BottomAxisHeight = 20;

        public IReadOnlyList<(DateTime Day, int Score, RiskLevel Level)> Points { get; set; } = Array.Empty<(DateTime, int, RiskLevel)>();
        public DateTime FirstDay { get; set; } = DateTime.Today.AddDays(-27);
        public int Days { get; set; } = 28;
        public int ModerateThreshold { get; set; } = InjuryRiskConfig.Default.ModerateThreshold;
        public int HighThreshold { get; set; } = InjuryRiskConfig.Default.HighThreshold;

        public void Draw(ICanvas canvas, RectF rect)
        {
            var plot = new RectF(rect.X, rect.Y + 6, rect.Width - RightAxisWidth, rect.Height - BottomAxisHeight - 6);
            float Y(double score) => plot.Bottom - (float)(score / 100.0) * plot.Height;
            float X(DateTime day) => plot.Left + (float)((day - FirstDay).TotalDays / Math.Max(1, Days - 1)) * plot.Width;

            // Level bands
            void Band(double from, double to, RiskLevel level)
            {
                canvas.FillColor = Color.FromArgb(RiskPresentation.Colors(level).Soft);
                canvas.FillRectangle(plot.Left, Y(to), plot.Width, Y(from) - Y(to));
            }
            Band(0, ModerateThreshold, RiskLevel.Low);
            Band(ModerateThreshold, HighThreshold, RiskLevel.Moderate);
            Band(HighThreshold, 100, RiskLevel.High);

            canvas.FontSize = 10;
            canvas.FontColor = LabelColor;
            foreach (var v in new[] { 0, ModerateThreshold, HighThreshold, 100 })
                canvas.DrawString(v.ToString(), plot.Right + 4, Y(v) - 7, RightAxisWidth - 4, 14,
                    HorizontalAlignment.Left, VerticalAlignment.Center);

            // Date labels: start, middle, today
            const float labelWidth = 50;
            var y = plot.Bottom + 6;
            canvas.DrawString(FirstDay.ToString("MMM d"), plot.Left, y, labelWidth, 14, HorizontalAlignment.Left, VerticalAlignment.Top);
            canvas.DrawString(FirstDay.AddDays(Days / 2).ToString("MMM d"), plot.Center.X - labelWidth / 2, y, labelWidth, 14, HorizontalAlignment.Center, VerticalAlignment.Top);
            canvas.DrawString("Today", plot.Right - labelWidth, y, labelWidth, 14, HorizontalAlignment.Right, VerticalAlignment.Top);

            var pts = Points.Where(p => p.Day >= FirstDay).OrderBy(p => p.Day).ToList();
            if (pts.Count == 0) return;

            canvas.StrokeColor = LineColor;
            canvas.StrokeSize = 2.5f;
            canvas.StrokeLineCap = LineCap.Round;
            canvas.StrokeLineJoin = LineJoin.Round;
            for (int i = 1; i < pts.Count; i++)
            {
                if ((pts[i].Day - pts[i - 1].Day).TotalDays > 1) continue; // gap
                canvas.DrawLine(X(pts[i - 1].Day), Y(pts[i - 1].Score), X(pts[i].Day), Y(pts[i].Score));
            }

            foreach (var p in pts)
            {
                canvas.FillColor = Color.FromArgb(RiskPresentation.Colors(p.Level).Accent);
                canvas.FillCircle(X(p.Day), Y(p.Score), 3.5f);
            }
        }

        // Spoken summary for screen readers
        public string Describe()
        {
            var pts = Points.Where(p => p.Day >= FirstDay).OrderBy(p => p.Day).ToList();
            if (pts.Count == 0) return "Risk trend: no assessments in the last 4 weeks yet.";
            var peak = pts.MaxBy(p => p.Score);
            return $"Risk trend over the last 4 weeks: {pts.Count} daily assessments, from {pts[0].Score} on {pts[0].Day:MMMM d} " +
                   $"to {pts[^1].Score} today. Highest was {peak.Score} on {peak.Day:MMMM d}.";
        }
    }
}
