using System.Globalization;
using System.Windows;
using System.Windows.Media;
using NightLite.Core.Scheduling;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace NightLite.App.Controls;

/// <summary>
/// Lightweight, zero-overhead WPF visual control rendering a futuristic 24-hour Night Light
/// warmth curve with gradient area fill, hour gridlines, and a live "Now" indicator.
/// </summary>
public sealed class ScheduleCurveControl : FrameworkElement
{
    public static readonly DependencyProperty SamplesProperty =
        DependencyProperty.Register(
            nameof(Samples),
            typeof(IReadOnlyList<CurveSamplePoint>),
            typeof(ScheduleCurveControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CurrentHourProperty =
        DependencyProperty.Register(
            nameof(CurrentHour),
            typeof(double?),
            typeof(ScheduleCurveControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowBrightnessCurveProperty =
        DependencyProperty.Register(
            nameof(ShowBrightnessCurve),
            typeof(bool),
            typeof(ScheduleCurveControl),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<CurveSamplePoint>? Samples
    {
        get => (IReadOnlyList<CurveSamplePoint>?)GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public double? CurrentHour
    {
        get => (double?)GetValue(CurrentHourProperty);
        set => SetValue(CurrentHourProperty, value);
    }

    public bool ShowBrightnessCurve
    {
        get => (bool)GetValue(ShowBrightnessCurveProperty);
        set => SetValue(ShowBrightnessCurveProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double width = ActualWidth;
        double height = ActualHeight;
        if (width < 40 || height < 40) return;

        const double padLeft = 10;
        const double padRight = 10;
        const double padTop = 14;
        const double padBottom = 22;

        double chartW = width - padLeft - padRight;
        double chartH = height - padTop - padBottom;

        // Subtle glass backdrop
        var bgBrush = new SolidColorBrush(Color.FromArgb(90, 8, 12, 22));
        dc.DrawRoundedRectangle(bgBrush, new Pen(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 1),
            new Rect(0, 0, width, height), 12, 12);

        // Horizontal reference lines (0%, 50%, 100%)
        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)), 1);
        for (int i = 0; i <= 2; i++)
        {
            double y = padTop + chartH * (i / 2.0);
            dc.DrawLine(gridPen, new Point(padLeft, y), new Point(padLeft + chartW, y));
        }

        // Hour markers: 00, 06, 12, 18, 24
        var labelBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));
        var typeface = new Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        int[] hours = { 0, 6, 12, 18, 24 };
        foreach (int h in hours)
        {
            double x = padLeft + (h / 24.0) * chartW;
            dc.DrawLine(gridPen, new Point(x, padTop), new Point(x, padTop + chartH));

            string text = h switch
            {
                0 => "12a",
                6 => "6a",
                12 => "12p",
                18 => "6p",
                _ => "12a"
            };

            var ft = new FormattedText(text, CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight, typeface, 10, labelBrush, dpi);
            double tx = Math.Clamp(x - ft.Width / 2.0, padLeft, padLeft + chartW - ft.Width);
            dc.DrawText(ft, new Point(tx, padTop + chartH + 4));
        }

        var samples = Samples;
        if (samples is null || samples.Count < 2) return;

        // Build filled area geometry + stroke geometry
        var areaGeo = new StreamGeometry();
        var lineGeo = new StreamGeometry();

        using (var agc = areaGeo.Open())
        using (var lgc = lineGeo.Open())
        {
            Point firstPt = MapPoint(samples[0], padLeft, padTop, chartW, chartH);
            agc.BeginFigure(new Point(firstPt.X, padTop + chartH), true, true);
            agc.LineTo(firstPt, true, false);
            lgc.BeginFigure(firstPt, false, false);

            for (int i = 1; i < samples.Count; i++)
            {
                Point pt = MapPoint(samples[i], padLeft, padTop, chartW, chartH);
                agc.LineTo(pt, true, false);
                lgc.LineTo(pt, true, false);
            }

            Point lastPt = MapPoint(samples[^1], padLeft, padTop, chartW, chartH);
            agc.LineTo(new Point(lastPt.X, padTop + chartH), true, false);
        }

        areaGeo.Freeze();
        lineGeo.Freeze();

        var fillGradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        fillGradient.GradientStops.Add(new GradientStop(Color.FromArgb(145, 255, 146, 56), 0.0));
        fillGradient.GradientStops.Add(new GradientStop(Color.FromArgb(40, 255, 146, 56), 0.65));
        fillGradient.GradientStops.Add(new GradientStop(Color.FromArgb(10, 92, 225, 230), 1.0));

        dc.DrawGeometry(fillGradient, null, areaGeo);

        var lineBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        lineBrush.GradientStops.Add(new GradientStop(Color.FromRgb(255, 179, 92), 0.0));
        lineBrush.GradientStops.Add(new GradientStop(Color.FromRgb(255, 128, 48), 0.55));
        lineBrush.GradientStops.Add(new GradientStop(Color.FromRgb(92, 225, 230), 1.0));

        dc.DrawGeometry(null, new Pen(lineBrush, 2.4) { LineJoin = PenLineJoin.Round }, lineGeo);

        // Optional cyan dashed brightness overlay when laptop brightness control is enabled
        if (ShowBrightnessCurve && samples.Any(s => s.BrightnessPercent.HasValue))
        {
            var brightGeo = new StreamGeometry();
            using (var bgc = brightGeo.Open())
            {
                bool inSegment = false;
                foreach (var s in samples)
                {
                    if (s.BrightnessPercent.HasValue)
                    {
                        Point bPt = MapPercentPoint(s.HourOfDay, s.BrightnessPercent.Value, padLeft, padTop, chartW, chartH);
                        if (!inSegment)
                        {
                            bgc.BeginFigure(bPt, false, false);
                            inSegment = true;
                        }
                        else
                        {
                            bgc.LineTo(bPt, true, false);
                        }
                    }
                    else
                    {
                        inSegment = false;
                    }
                }
            }
            brightGeo.Freeze();

            var brightPen = new Pen(new SolidColorBrush(Color.FromArgb(215, 92, 225, 230)), 2.0)
            {
                DashStyle = new DashStyle(new double[] { 4, 3 }, 0),
                LineJoin = PenLineJoin.Round
            };
            dc.DrawGeometry(null, brightPen, brightGeo);
        }

        // Current time glowing vertical needle
        if (CurrentHour.HasValue)
        {
            double nowH = Math.Clamp(CurrentHour.Value, 0.0, 24.0);
            double nx = padLeft + (nowH / 24.0) * chartW;

            var needlePen = new Pen(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), 1.4)
            {
                DashStyle = DashStyles.Dash
            };
            dc.DrawLine(needlePen, new Point(nx, padTop - 2), new Point(nx, padTop + chartH));

            // Interpolate dot on curve
            var nearest = samples.MinBy(s => Math.Abs(s.HourOfDay - nowH));
            if (nearest is not null)
            {
                Point dotPt = MapPoint(nearest, padLeft, padTop, chartW, chartH);
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(80, 255, 180, 90)), null, dotPt, 8, 8);
                dc.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(Color.FromRgb(255, 146, 56)), 2), dotPt, 4, 4);

                if (ShowBrightnessCurve && nearest.BrightnessPercent.HasValue)
                {
                    Point bDot = MapPercentPoint(nearest.HourOfDay, nearest.BrightnessPercent.Value, padLeft, padTop, chartW, chartH);
                    dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(80, 92, 225, 230)), null, bDot, 7, 7);
                    dc.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(Color.FromRgb(92, 225, 230)), 2), bDot, 3.5, 3.5);
                }
            }
        }
    }

    private static Point MapPoint(CurveSamplePoint pt, double padLeft, double padTop, double chartW, double chartH)
        => MapPercentPoint(pt.HourOfDay, pt.StrengthPercent, padLeft, padTop, chartW, chartH);

    private static Point MapPercentPoint(double hourOfDay, double percent, double padLeft, double padTop, double chartW, double chartH)
    {
        double x = padLeft + (Math.Clamp(hourOfDay, 0.0, 24.0) / 24.0) * chartW;
        double y = padTop + chartH - (Math.Clamp(percent, 0.0, 100.0) / 100.0) * chartH;
        return new Point(x, y);
    }
}
