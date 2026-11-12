using Microsoft.Maui.Graphics;

namespace RunWise.Controls
{
    // Average pace per week (min/km). Lower is faster, so a falling line means getting faster.
    // Weeks without (believable) runs have no dot; the line bridges them with a dashed segment.
    public class PaceTrendChartDrawable : IDrawable
    {
        private static readonly Color LineColor = Color.FromArgb("#4A6CF7");
        private static readonly Color GridColor = Color.FromArgb("#EEF1F7");
        private static readonly Color LabelColor = Color.FromArgb("#5B6275");

        private const float LeftAxisWidth = 40;
        private const float BottomAxisHeight = 20;
        private const float TopPad = 22;   // room for the value label above a point

        public IReadOnlyList<(string Label, double? Pace)> Points { get; set; } = Array.Empty<(string, double?)>();

        public void Draw(ICanvas canvas, RectF rect)
        {
            var plot = new RectF(rect.X + LeftAxisWidth + 8, rect.Y + TopPad, rect.Width - LeftAxisWidth - 22, rect.Height - TopPad - BottomAxisHeight);
            var n = Points.Count;
            if (n == 0) return;

            float X(int i) => n == 1 ? plot.Center.X : plot.Left + i * plot.Width / (n - 1);

            canvas.FontSize = 11;
            canvas.FontColor = LabelColor;
            for (int i = 0; i < n; i++)
                canvas.DrawString(Points[i].Label, X(i) - 24, plot.Bottom + 4, 48, 14, HorizontalAlignment.Center, VerticalAlignment.Top);

            var paced = Enumerable.Range(0, n).Where(i => Points[i].Pace != null).ToList();
            if (paced.Count == 0)
            {
                canvas.DrawString("No runs with a usable pace yet", plot, HorizontalAlignment.Center, VerticalAlignment.Center);
                return;
            }

            // Scale with some headroom; at least a 1 min/km range so small changes don't look dramatic
            var values = paced.Select(i => Points[i].Pace!.Value).ToList();
            var min = values.Min(); var max = values.Max();
            var span = Math.Max(max - min, 1.0);
            var low = (min + max) / 2 - span * 0.65;
            var high = low + span * 1.3;
            float Y(double pace) => plot.Bottom - (float)((pace - low) / (high - low)) * plot.Height;

            // Gridlines with pace labels at the fastest and slowest week
            canvas.StrokeSize = 1;
            canvas.StrokeColor = GridColor;
            canvas.FontColor = LabelColor;
            canvas.FontSize = 10;
            foreach (var v in new[] { min, max }.Distinct())
            {
                canvas.DrawLine(plot.Left, Y(v), plot.Right, Y(v));
                canvas.DrawString(FormatPace(v), rect.X, Y(v) - 7, LeftAxisWidth, 14, HorizontalAlignment.Right, VerticalAlignment.Center);
            }
            canvas.DrawString("Faster ↓", rect.X, plot.Bottom - 14, LeftAxisWidth + 4, 14, HorizontalAlignment.Right, VerticalAlignment.Center);

            // Line: solid between neighbouring weeks, dashed across weeks without runs
            canvas.StrokeColor = LineColor;
            canvas.StrokeSize = 2.5f;
            canvas.StrokeLineCap = LineCap.Round;
            for (int k = 1; k < paced.Count; k++)
            {
                int a = paced[k - 1], b = paced[k];
                canvas.StrokeDashPattern = b - a > 1 ? new float[] { 2, 3 } : null;
                canvas.DrawLine(X(a), Y(Points[a].Pace!.Value), X(b), Y(Points[b].Pace!.Value));
            }
            canvas.StrokeDashPattern = null;

            foreach (var i in paced)
            {
                var p = Points[i].Pace!.Value;
                canvas.FillColor = Colors.White;
                canvas.FillCircle(X(i), Y(p), 5f);
                canvas.FillColor = LineColor;
                canvas.FillCircle(X(i), Y(p), 3.5f);
            }

            // Label the latest week's pace
            var last = paced[^1];
            canvas.FontSize = 11;
            canvas.FontColor = LineColor;
            canvas.DrawString(FormatPace(Points[last].Pace!.Value), X(last) - 30, Y(Points[last].Pace!.Value) - 22, 60, 16,
                HorizontalAlignment.Center, VerticalAlignment.Bottom);
        }

        private static string FormatPace(double minPerKm)
        {
            var t = TimeSpan.FromSeconds(Math.Round(minPerKm * 60));
            return $"{(int)t.TotalMinutes}:{t.Seconds:00}";
        }
    }
}
