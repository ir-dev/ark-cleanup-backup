using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ArkCleanup.App.Controls;

/// <summary>The ring on the Clean page: how full the Windows drive is. Turns ochre past 80% and red past 90%.</summary>
public sealed class RingGauge : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<RingGauge, double>(nameof(Value));
    public static readonly StyledProperty<double> ThicknessProperty = AvaloniaProperty.Register<RingGauge, double>(nameof(Thickness), 13);
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<RingGauge, IBrush?>(nameof(Track));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<RingGauge, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> FullProperty = AvaloniaProperty.Register<RingGauge, IBrush?>(nameof(Full));
    public static readonly StyledProperty<IBrush?> WarnProperty = AvaloniaProperty.Register<RingGauge, IBrush?>(nameof(Warn));

    static RingGauge()
    {
        AffectsRender<RingGauge>(ValueProperty, ThicknessProperty, TrackProperty, FillProperty, FullProperty, WarnProperty);
    }

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Thickness { get => GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public IBrush? Full { get => GetValue(FullProperty); set => SetValue(FullProperty, value); }
    public IBrush? Warn { get => GetValue(WarnProperty); set => SetValue(WarnProperty, value); }

    public override void Render(DrawingContext context)
    {
        double size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;
        double t = Thickness;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        double r = (size - t) / 2;
        if (Track is not null) context.DrawEllipse(null, new Pen(Track, t), center, r, r);
        double v = Math.Clamp(Value, 0, 1);
        if (v <= 0) return;
        var brush = v >= 0.9 ? Full ?? Fill : v >= 0.8 ? Warn ?? Fill : Fill;
        if (brush is null) return;
        var pen = new Pen(brush, t, lineCap: PenLineCap.Round);
        if (v >= 0.999)
        {
            context.DrawEllipse(null, pen, center, r, r);
            return;
        }
        double angle = v * 2 * Math.PI;
        var start = new Point(center.X, center.Y - r);
        var end = new Point(center.X + r * Math.Sin(angle), center.Y - r * Math.Cos(angle));
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(start, false);
            g.ArcTo(end, new Size(r, r), 0, angle > Math.PI, SweepDirection.Clockwise);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
    }
}
