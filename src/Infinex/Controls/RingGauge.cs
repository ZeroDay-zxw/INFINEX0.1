using System.Windows;
using System.Windows.Media;

namespace Infinex.Controls;

/// <summary>
/// Ultra-lightweight macOS-inspired circular ring (donut) chart.
/// Uses direct WPF DrawingContext vector rendering with rounded stroke caps — never a solid pie.
/// </summary>
public class RingGauge : FrameworkElement
{
    public static readonly DependencyProperty PercentageProperty = DependencyProperty.Register(
        nameof(Percentage), typeof(double), typeof(RingGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(RingGauge),
        new FrameworkPropertyMetadata(5.5, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(System.Windows.Media.Brush), typeof(RingGauge),
        new FrameworkPropertyMetadata(System.Windows.Media.Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(System.Windows.Media.Brush), typeof(RingGauge),
        new FrameworkPropertyMetadata(System.Windows.Media.Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WarnBrushProperty = DependencyProperty.Register(
        nameof(WarnBrush), typeof(System.Windows.Media.Brush), typeof(RingGauge),
        new FrameworkPropertyMetadata(System.Windows.Media.Brushes.Orange, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DangerBrushProperty = DependencyProperty.Register(
        nameof(DangerBrush), typeof(System.Windows.Media.Brush), typeof(RingGauge),
        new FrameworkPropertyMetadata(System.Windows.Media.Brushes.OrangeRed, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SeverityLevelProperty = DependencyProperty.Register(
        nameof(SeverityLevel), typeof(int), typeof(RingGauge),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Percentage
    {
        get => (double)GetValue(PercentageProperty);
        set => SetValue(PercentageProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public System.Windows.Media.Brush TrackBrush
    {
        get => (System.Windows.Media.Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public System.Windows.Media.Brush AccentBrush
    {
        get => (System.Windows.Media.Brush)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public System.Windows.Media.Brush WarnBrush
    {
        get => (System.Windows.Media.Brush)GetValue(WarnBrushProperty);
        set => SetValue(WarnBrushProperty, value);
    }

    public System.Windows.Media.Brush DangerBrush
    {
        get => (System.Windows.Media.Brush)GetValue(DangerBrushProperty);
        set => SetValue(DangerBrushProperty, value);
    }

    public int SeverityLevel
    {
        get => (int)GetValue(SeverityLevelProperty);
        set => SetValue(SeverityLevelProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 4) return;

        double thickness = Math.Max(2.0, StrokeThickness);
        double radius = (size - thickness) / 2.0;
        if (radius <= 1) return;

        var center = new System.Windows.Point(ActualWidth / 2.0, ActualHeight / 2.0);

        // Background track ring
        var trackPen = new System.Windows.Media.Pen(TrackBrush, thickness);
        trackPen.Freeze();
        dc.DrawEllipse(null, trackPen, center, radius, radius);

        // Foreground arc
        double pct = Math.Clamp(Percentage, 0.0, 100.0);
        if (pct <= 0.1) return;

        var activeBrush = SeverityLevel switch
        {
            2 => DangerBrush,
            1 => WarnBrush,
            _ => AccentBrush
        };

        var arcPen = new System.Windows.Media.Pen(activeBrush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        arcPen.Freeze();

        if (pct >= 99.6)
        {
            dc.DrawEllipse(null, arcPen, center, radius, radius);
            return;
        }

        double startAngleRad = -Math.PI / 2.0; // 12 o'clock
        double sweepAngleRad = (pct / 100.0) * 2.0 * Math.PI;
        double endAngleRad = startAngleRad + sweepAngleRad;

        var startPoint = new System.Windows.Point(
            center.X + radius * Math.Cos(startAngleRad),
            center.Y + radius * Math.Sin(startAngleRad));

        var endPoint = new System.Windows.Point(
            center.X + radius * Math.Cos(endAngleRad),
            center.Y + radius * Math.Sin(endAngleRad));

        bool isLargeArc = pct > 50.0;

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(startPoint, isFilled: false, isClosed: false);
            ctx.ArcTo(
                endPoint,
                new System.Windows.Size(radius, radius),
                rotationAngle: 0,
                isLargeArc: isLargeArc,
                sweepDirection: SweepDirection.Clockwise,
                isStroked: true,
                isSmoothJoin: true);
        }

        geometry.Freeze();
        dc.DrawGeometry(null, arcPen, geometry);
    }
}
