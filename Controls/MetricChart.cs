using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PulseDesk.Models;

namespace PulseDesk.Controls;

public sealed class MetricChart : FrameworkElement
{
    private static readonly Brush GridBrush = CreateBrush(0x1C, 0x2A, 0x43);
    private static readonly Brush AxisBrush = CreateBrush(0x68, 0x79, 0x94);
    private static readonly Brush EmptyBrush = CreateBrush(0x6F, 0x80, 0x9B);

    private IReadOnlyList<ChartSeries> _series = Array.Empty<ChartSeries>();
    private int _windowSeconds = 60;
    private int _expectedPoints = 60;
    private double _yMaximum = 100;

    public IReadOnlyList<ChartSeries> Series
    {
        get => _series;
        set
        {
            _series = value ?? Array.Empty<ChartSeries>();
            InvalidateVisual();
        }
    }

    public int WindowSeconds
    {
        get => _windowSeconds;
        set
        {
            _windowSeconds = Math.Max(10, value);
            InvalidateVisual();
        }
    }

    public int ExpectedPoints
    {
        get => _expectedPoints;
        set
        {
            _expectedPoints = Math.Max(2, value);
            InvalidateVisual();
        }
    }

    public double YMaximum
    {
        get => _yMaximum;
        set
        {
            _yMaximum = Math.Max(1, value);
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth < 120 || ActualHeight < 80)
            return;

        const double left = 38;
        const double right = 12;
        const double top = 10;
        const double bottom = 26;
        var plot = new Rect(left, top, Math.Max(10, ActualWidth - left - right), Math.Max(10, ActualHeight - top - bottom));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var axisTypeface = new Typeface("Segoe UI");

        var gridPen = new Pen(GridBrush, 1);
        for (var i = 0; i <= 4; i++)
        {
            var y = plot.Top + plot.Height * i / 4d;
            dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var labelValue = _yMaximum * (4 - i) / 4d;
            var label = MakeText(labelValue.ToString("0", CultureInfo.InvariantCulture), 10, AxisBrush, axisTypeface, dpi);
            dc.DrawText(label, new Point(plot.Left - label.Width - 8, y - label.Height / 2));
        }

        const int verticalDivisions = 4;
        for (var i = 0; i <= verticalDivisions; i++)
        {
            var x = plot.Left + plot.Width * i / verticalDivisions;
            dc.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            var secondsAgo = (int)Math.Round(_windowSeconds * (1 - i / (double)verticalDivisions));
            var labelText = i == verticalDivisions ? "现在" : FormatSecondsAgo(secondsAgo);
            var label = MakeText(labelText, 10, AxisBrush, axisTypeface, dpi);
            var labelX = x - label.Width / 2;
            labelX = Math.Clamp(labelX, plot.Left - 10, ActualWidth - label.Width - 2);
            dc.DrawText(label, new Point(labelX, plot.Bottom + 5));
        }

        var maxCount = _series.Count == 0 ? 0 : _series.Max(item => item.Values.Count);
        if (maxCount == 0)
        {
            var empty = MakeText("正在等待采样数据…", 12, EmptyBrush, axisTypeface, dpi);
            dc.DrawText(empty, new Point(plot.Left + (plot.Width - empty.Width) / 2, plot.Top + (plot.Height - empty.Height) / 2));
            return;
        }

        var totalSlots = Math.Max(_expectedPoints, maxCount);
        var baseline = plot.Bottom;

        foreach (var series in _series)
        {
            if (series.Values.Count == 0)
                continue;
            var brush = new SolidColorBrush(series.Color);
            brush.Freeze();
            var pen = new Pen(brush, 2.2)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            pen.Freeze();

            var points = new List<Point>(series.Values.Count);
            var offset = totalSlots - series.Values.Count;
            for (var i = 0; i < series.Values.Count; i++)
            {
                var value = series.Values[i];
                if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
                {
                    FlushSegment(dc, pen, brush, points, plot, baseline, series.Fill);
                    points.Clear();
                    continue;
                }
                var normalized = Math.Clamp(value.Value / _yMaximum, 0, 1);
                var x = plot.Left + plot.Width * (offset + i) / (double)Math.Max(1, totalSlots - 1);
                var y = plot.Bottom - plot.Height * normalized;
                points.Add(new Point(x, y));
            }
            FlushSegment(dc, pen, brush, points, plot, baseline, series.Fill);

            var last = points.Count > 0 ? points[^1] : (Point?)null;
            if (last.HasValue)
            {
                var halo = new SolidColorBrush(Color.FromArgb(65, series.Color.R, series.Color.G, series.Color.B));
                halo.Freeze();
                dc.DrawEllipse(halo, null, last.Value, 7, 7);
                dc.DrawEllipse(brush, null, last.Value, 3, 3);
            }
        }
    }

    private static void FlushSegment(
        DrawingContext dc,
        Pen pen,
        Brush brush,
        List<Point> points,
        Rect plot,
        double baseline,
        bool fill)
    {
        if (points.Count == 0)
            return;

        if (fill && points.Count >= 2)
        {
            var fillGeometry = new StreamGeometry();
            using (var context = fillGeometry.Open())
            {
                context.BeginFigure(new Point(points[0].X, baseline), true, true);
                context.LineTo(points[0], true, false);
                for (var i = 1; i < points.Count; i++)
                    context.LineTo(points[i], true, false);
                context.LineTo(new Point(points[^1].X, baseline), true, false);
            }
            fillGeometry.Freeze();
            var color = brush is SolidColorBrush solid ? solid.Color : Colors.Transparent;
            var fillBrush = new SolidColorBrush(Color.FromArgb(24, color.R, color.G, color.B));
            fillBrush.Freeze();
            dc.DrawGeometry(fillBrush, null, fillGeometry);
        }

        if (points.Count == 1)
        {
            dc.DrawEllipse(brush, null, points[0], 2.2, 2.2);
            return;
        }

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], false, false);
            for (var i = 1; i < points.Count; i++)
                context.LineTo(points[i], true, true);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static string FormatSecondsAgo(int seconds)
    {
        if (seconds >= 3600 && seconds % 3600 == 0)
            return $"-{seconds / 3600}小时";
        if (seconds >= 60)
            return $"-{seconds / 60}分";
        return $"-{seconds}秒";
    }

    private static FormattedText MakeText(string text, double size, Brush brush, Typeface typeface, double dpi) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, brush, dpi);

    private static SolidColorBrush CreateBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
