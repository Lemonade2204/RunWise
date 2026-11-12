using Microsoft.Maui.Graphics;

namespace RunWise.Controls
{
    public record BarSeries(Color Color, IReadOnlyList<double> Values);

    // Grouped bar chart: one slot per day, one bar per series side by side
    public class BarChartDrawable : IDrawable
    {
        private static readonly Color GridColor = Color.FromArgb("#EEF0F5");
        private static readonly Color LabelColor = Color.FromArgb("#9AA3B5");

        private const float RightAxisWidth = 34;
        private const float BottomAxisHeight = 20;

        public IReadOnlyList<BarSeries> Series { get; set; } = Array.Empty<BarSeries>();
        // Slot index -> label text
        public IReadOnlyList<(int Index, string Text)> AxisLabels { get; set; } = Array.Empty<(int, string)>();
        // Formats the y axis values, e.g. "0.0" for km
        public string ValueFormat { get; set; } = "0";

        public void Draw(ICanvas canvas, RectF rect)
        {
            var plot = new RectF(rect.X, rect.Y + 8, rect.Width - RightAxisWidth, rect.Height - BottomAxisHeight - 8);
            var slots = Series.Count > 0 ? Series.Max(s => s.Values.Count) : 0;

            var max = Series.SelectMany(s => s.Values).DefaultIfEmpty(0).Max();
            var step = NiceStep(max / 3);
            var yMax = Math.Max(step * 3, step * Math.Ceiling(max / step));
            float Y(double v) => plot.Bottom - (float)(v / yMax) * plot.Height;

            canvas.FontSize = 10;
            canvas.FontColor = LabelColor;
            canvas.StrokeColor = GridColor;
            canvas.StrokeSize = 1;
            for (double v = 0; v <= yMax + step / 2; v += step)
            {
                var y = Y(v);
                canvas.DrawLine(plot.Left, y, plot.Right, y);
                canvas.DrawString(v.ToString(ValueFormat), plot.Right + 4, y - 7, RightAxisWidth - 4, 14,
                    HorizontalAlignment.Left, VerticalAlignment.Center);
            }

            if (slots == 0) return;

            var slot = plot.Width / slots;
            var groupWidth = Math.Clamp(slot * 0.6f, 3f, 28f);
            var barWidth = groupWidth / Series.Count;

            for (int s = 0; s < Series.Count; s++)
            {
                canvas.FillColor = Series[s].Color;
                var values = Series[s].Values;
                for (int i = 0; i < values.Count; i++)
                {
                    if (values[i] <= 0) continue;
                    var left = plot.Left + slot * (i + 0.5f) - groupWidth / 2 + barWidth * s;
                    var top = Y(values[i]);
                    var height = Math.Max(2f, plot.Bottom - top);
                    canvas.FillRoundedRectangle(left, plot.Bottom - height, barWidth, height, Math.Min(4f, barWidth / 2));
                }
            }

            // X labels centred under their slot, kept inside the plot
            const float labelWidth = 40;
            foreach (var (index, text) in AxisLabels)
            {
                var left = Math.Clamp(plot.Left + slot * (index + 0.5f) - labelWidth / 2, plot.Left, plot.Right - labelWidth);
                canvas.DrawString(text, left, plot.Bottom + 4, labelWidth, 14,
                    HorizontalAlignment.Center, VerticalAlignment.Top);
            }
        }

        // 1, 2 or 5 times a power of ten, so the gridlines land on round numbers
        private static double NiceStep(double rough)
        {
            if (rough <= 0) return 1;
            var magnitude = Math.Pow(10, Math.Floor(Math.Log10(rough)));
            var fraction = rough / magnitude;
            var nice = fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10;
            return nice * magnitude;
        }
    }
}
