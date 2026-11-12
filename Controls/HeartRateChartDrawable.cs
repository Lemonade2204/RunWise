using Microsoft.Maui.Graphics;
using RunWise.ViewModels;

namespace RunWise.Controls
{
    // Range bar chart: each bar spans the lowest to highest bpm in its hour / day,
    // with a line joining the averages (dashed across hours / days with no readings)
    public class HeartRateChartDrawable : IDrawable
    {
        private static readonly Color BarColor = Color.FromArgb("#F5B5B8");
        private static readonly Color LineColor = Color.FromArgb("#E5484D");
        private static readonly Color GridColor = Color.FromArgb("#EEF0F5");
        private static readonly Color LabelColor = Color.FromArgb("#9AA3B5");

        private const float RightAxisWidth = 30;
        private const float BottomAxisHeight = 20;

        public IReadOnlyList<HeartRateBar?> Bars { get; set; } = Array.Empty<HeartRateBar?>();
        // Bar index -> label text
        public IReadOnlyList<(int Index, string Text)> AxisLabels { get; set; } = Array.Empty<(int, string)>();

        public void Draw(ICanvas canvas, RectF rect)
        {
            var plot = new RectF(rect.X, rect.Y + 8, rect.Width - RightAxisWidth, rect.Height - BottomAxisHeight - 8);

            // Y scale in steps of 40 bpm, at least 40-160 like the Fit app
            var values = Bars.Where(b => b != null).Select(b => b!).ToList();
            float yMin = 40, yMax = 160;
            if (values.Count > 0)
            {
                yMin = Math.Min(40, (float)Math.Floor(values.Min(b => b.Min) / 40.0) * 40);
                yMax = Math.Max(160, (float)Math.Ceiling(values.Max(b => b.Max) / 40.0) * 40);
            }
            float Y(float bpm) => plot.Bottom - (bpm - yMin) / (yMax - yMin) * plot.Height;

            canvas.FontSize = 10;
            canvas.FontColor = LabelColor;
            canvas.StrokeColor = GridColor;
            canvas.StrokeSize = 1;
            for (float v = yMin; v <= yMax; v += 40)
            {
                var y = Y(v);
                canvas.DrawLine(plot.Left, y, plot.Right, y);
                canvas.DrawString(v.ToString("0"), plot.Right + 4, y - 7, RightAxisWidth - 4, 14,
                    HorizontalAlignment.Left, VerticalAlignment.Center);
            }

            if (Bars.Count > 0)
            {
                var slot = plot.Width / Bars.Count;
                var barWidth = Math.Clamp(slot * 0.55f, 2f, 10f);
                canvas.StrokeColor = BarColor;
                canvas.StrokeSize = barWidth;
                canvas.StrokeLineCap = LineCap.Round;

                for (int i = 0; i < Bars.Count; i++)
                {
                    var bar = Bars[i];
                    if (bar == null) continue;
                    var x = plot.Left + slot * (i + 0.5f);
                    var top = Y(bar.Max);
                    var bottom = Y(bar.Min);
                    // Keep single readings visible as a short pill
                    if (bottom - top < barWidth) { var mid = (top + bottom) / 2; top = mid - barWidth / 2; bottom = mid + barWidth / 2; }
                    canvas.DrawLine(x, top + barWidth / 2, x, bottom - barWidth / 2);
                }

                // Average line: solid between neighbouring buckets, dashed over gaps
                var points = Bars.Select((b, i) => (Bar: b, Index: i)).Where(p => p.Bar != null)
                    .Select(p => (p.Index, Point: new PointF(plot.Left + slot * (p.Index + 0.5f), Y((float)p.Bar!.Avg))))
                    .ToList();
                canvas.StrokeColor = LineColor;
                canvas.StrokeSize = 2.5f;
                for (int i = 1; i < points.Count; i++)
                {
                    var gap = points[i].Index - points[i - 1].Index > 1;
                    canvas.StrokeDashPattern = gap ? new float[] { 2, 2 } : null;
                    canvas.DrawLine(points[i - 1].Point, points[i].Point);
                }
                canvas.StrokeDashPattern = null;

                canvas.FillColor = LineColor;
                foreach (var (_, point) in points)
                    canvas.FillCircle(point, 3.5f);
            }

            // X labels centred under their bar, kept inside the plot
            if (Bars.Count > 0)
            {
                var slot = plot.Width / Bars.Count;
                const float labelWidth = 40;
                foreach (var (index, text) in AxisLabels)
                {
                    var left = Math.Clamp(plot.Left + slot * (index + 0.5f) - labelWidth / 2, plot.Left, plot.Right - labelWidth);
                    canvas.DrawString(text, left, plot.Bottom + 4, labelWidth, 14,
                        HorizontalAlignment.Center, VerticalAlignment.Top);
                }
            }
        }
    }
}
