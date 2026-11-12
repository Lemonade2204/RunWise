using Microsoft.Maui.Graphics;

namespace RunWise.Controls
{
    // Smoothed bpm line over the run with a soft fill underneath, x axis = elapsed time
    public class RunHeartRateChartDrawable : IDrawable
    {
        private static readonly Color LineColor = Color.FromArgb("#D93A45");
        private static readonly Color FillColor = Color.FromArgb("#FBE3E5");
        private static readonly Color LabelColor = Color.FromArgb("#9AA3B5");

        private const float BottomAxisHeight = 20;

        // (seconds since run start, bpm), in time order
        public IReadOnlyList<(double Seconds, int Bpm)> Points { get; set; } = Array.Empty<(double, int)>();
        public double DurationSeconds { get; set; }

        public void Draw(ICanvas canvas, RectF rect)
        {
            var plot = new RectF(rect.X, rect.Y + 6, rect.Width, rect.Height - BottomAxisHeight - 6);
            if (Points.Count == 0 || DurationSeconds <= 0) return;

            // Pad the bpm range so the line never touches the edges
            float min = Points.Min(p => p.Bpm), max = Points.Max(p => p.Bpm);
            var pad = Math.Max(10, (max - min) * 0.25f);
            float yMin = min - pad, yMax = max + pad;
            float X(double s) => plot.Left + (float)(Math.Clamp(s / DurationSeconds, 0, 1)) * plot.Width;
            float Y(float bpm) => plot.Bottom - (bpm - yMin) / (yMax - yMin) * plot.Height;

            var pts = Points.Select(p => new PointF(X(p.Seconds), Y(p.Bpm))).ToList();
            // A single reading is drawn as a flat line across the run
            if (pts.Count == 1) pts = new List<PointF> { new PointF(plot.Left, pts[0].Y), new PointF(plot.Right, pts[0].Y) };

            var line = new PathF();
            line.MoveTo(pts[0]);
            for (int i = 1; i < pts.Count; i++)
            {
                // Midpoint curves keep the line smooth without overshooting
                var prev = pts[i - 1];
                var mid = new PointF((prev.X + pts[i].X) / 2, (prev.Y + pts[i].Y) / 2);
                line.QuadTo(prev, mid);
            }
            line.LineTo(pts[^1]);

            var fill = new PathF(line);
            fill.LineTo(pts[^1].X, plot.Bottom);
            fill.LineTo(pts[0].X, plot.Bottom);
            fill.Close();

            canvas.FillColor = FillColor;
            canvas.FillPath(fill);

            canvas.StrokeColor = LineColor;
            canvas.StrokeSize = 2.5f;
            canvas.StrokeLineCap = LineCap.Round;
            canvas.StrokeLineJoin = LineJoin.Round;
            canvas.DrawPath(line);

            // Start, middle and end time labels
            canvas.FontSize = 10;
            canvas.FontColor = LabelColor;
            const float labelWidth = 50;
            var y = plot.Bottom + 6;
            canvas.DrawString(FormatTime(0), plot.Left, y, labelWidth, 14, HorizontalAlignment.Left, VerticalAlignment.Top);
            canvas.DrawString(FormatTime(DurationSeconds / 2), plot.Center.X - labelWidth / 2, y, labelWidth, 14, HorizontalAlignment.Center, VerticalAlignment.Top);
            canvas.DrawString(FormatTime(DurationSeconds), plot.Right - labelWidth, y, labelWidth, 14, HorizontalAlignment.Right, VerticalAlignment.Top);
        }

        private static string FormatTime(double seconds)
        {
            var t = TimeSpan.FromSeconds(seconds);
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }
    }
}
