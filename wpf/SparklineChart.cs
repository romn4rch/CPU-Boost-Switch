using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace CPUBoostSwitch;

/// <summary>
/// Лёгкий график за последние 60 секунд: одна линия из StreamGeometry и вертикальные отметки событий.
/// Рисуется напрямую в OnRender — без сторонних библиотек и без сотен элементов в дереве WPF.
/// </summary>
internal sealed class SparklineChart : FrameworkElement
{
    private const double TopPadding = 16;
    private const double BottomPadding = 4;

    private IReadOnlyList<(DateTime Time, double? Value)> _points = Array.Empty<(DateTime, double?)>();
    private IReadOnlyList<ChartMarker> _markers = Array.Empty<ChartMarker>();
    private Brush _line = Brushes.DodgerBlue;
    private Brush _grid = Brushes.Gray;
    private Brush _text = Brushes.Gray;

    /// <summary>Минимальный размах оси Y, чтобы шум в пару единиц не выглядел как скачки.</summary>
    public double MinimumRange { get; set; } = 5;

    public Func<double, string> FormatValue { get; set; } = value => value.ToString("0", CultureInfo.CurrentCulture);

    public SparklineChart()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
    }

    public void SetData(IReadOnlyList<(DateTime Time, double? Value)> points, IReadOnlyList<ChartMarker> markers, Brush line, Brush grid, Brush text)
    {
        _points = points;
        _markers = markers;
        _line = line;
        _grid = grid;
        _text = text;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 20 || height < TopPadding + BottomPadding + 10) return;

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));
        var plotHeight = height - TopPadding - BottomPadding;
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var now = DateTime.UtcNow;
        var start = now - TelemetryHistory.Window;
        var total = TelemetryHistory.Window.TotalSeconds;
        double X(DateTime time) => Math.Clamp((time - start).TotalSeconds / total, 0, 1) * width;

        var gridPen = new Pen(_grid, 1) { DashStyle = DashStyles.Dot };
        gridPen.Freeze();
        for (var i = 0; i <= 2; i++)
        {
            var y = Math.Round(TopPadding + plotHeight * i / 2) + 0.5;
            dc.DrawLine(gridPen, new Point(0, y), new Point(width, y));
        }

        var values = new List<double>();
        foreach (var point in _points)
            if (point.Value is double value && double.IsFinite(value)) values.Add(value);

        if (values.Count == 0)
        {
            DrawText(dc, Loc.T("Нет данных"), new Point(4, TopPadding + plotHeight / 2 - 8), 11, _text, pixelsPerDip);
        }
        else
        {
            var dataMin = values.Min();
            var dataMax = values.Max();
            var min = dataMin;
            var max = dataMax;
            if (max - min < MinimumRange)
            {
                var middle = (max + min) / 2;
                min = middle - MinimumRange / 2;
                max = middle + MinimumRange / 2;
            }
            var padding = (max - min) * 0.1;
            min -= padding;
            max += padding;
            double Y(double value) => TopPadding + (1 - (value - min) / (max - min)) * plotHeight;

            var geometry = new StreamGeometry();
            Point? last = null;
            using (var context = geometry.Open())
            {
                var open = false;
                foreach (var point in _points)
                {
                    if (point.Value is not double value || !double.IsFinite(value))
                    {
                        open = false; // разрыв линии там, где датчик не ответил
                        continue;
                    }
                    var position = new Point(X(point.Time), Y(value));
                    if (!open)
                    {
                        context.BeginFigure(position, false, false);
                        open = true;
                    }
                    else
                    {
                        context.LineTo(position, true, true);
                    }
                    last = position;
                }
            }
            geometry.Freeze();
            var linePen = new Pen(_line, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            linePen.Freeze();
            dc.DrawGeometry(null, linePen, geometry);
            if (last is { } end) dc.DrawEllipse(_line, null, end, 3, 3);

            DrawText(dc, FormatValue(dataMax), new Point(4, Y(dataMax) - 15), 10, _text, pixelsPerDip);
            if (dataMax - dataMin >= 0.5)
                DrawText(dc, FormatValue(dataMin), new Point(4, Y(dataMin) + 1), 10, _text, pixelsPerDip);
        }

        foreach (var marker in _markers)
        {
            if (marker.Time < start) continue;
            var x = Math.Round(X(marker.Time)) + 0.5;
            var brush = new SolidColorBrush(marker.Color);
            brush.Freeze();
            var pen = new Pen(brush, 1.5) { DashStyle = DashStyles.Dash };
            pen.Freeze();
            dc.DrawLine(pen, new Point(x, TopPadding - 2), new Point(x, height));

            var label = MakeText(marker.Label, 10, brush, pixelsPerDip);
            var labelX = x + 3;
            if (labelX + label.Width > width) labelX = Math.Max(0, x - label.Width - 3);
            dc.DrawText(label, new Point(labelX, 1));
        }
    }

    private void DrawText(DrawingContext dc, string text, Point origin, double size, Brush brush, double pixelsPerDip)
    {
        var formatted = MakeText(text, size, brush, pixelsPerDip);
        var y = Math.Clamp(origin.Y, 0, Math.Max(0, ActualHeight - formatted.Height));
        dc.DrawText(formatted, new Point(origin.X, y));
    }

    private static FormattedText MakeText(string text, double size, Brush brush, double pixelsPerDip) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), size, brush, pixelsPerDip);
}
