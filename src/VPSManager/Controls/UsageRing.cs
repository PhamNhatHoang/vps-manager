using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace VPSManager.Controls;

/// <summary>Vòng tròn mức sử dụng 0-100%. Chuyển sang màu đỏ khi <see cref="IsHigh"/>.</summary>
public class UsageRing : Control
{
    private const double Thickness = 7;

    private static readonly IPen TrackPen = CreatePen("#E6ECF7");
    private static readonly IPen NormalPen = CreatePen("#0B57E3");
    private static readonly IPen HighPen = CreatePen("#C62828");

    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<UsageRing, double>(nameof(Value));
    public static readonly StyledProperty<bool> IsHighProperty = AvaloniaProperty.Register<UsageRing, bool>(nameof(IsHigh));

    static UsageRing()
    {
        AffectsRender<UsageRing>(ValueProperty, IsHighProperty);
    }

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public bool IsHigh
    {
        get => GetValue(IsHighProperty);
        set => SetValue(IsHighProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        double radius = (Math.Min(Bounds.Width, Bounds.Height) - Thickness) / 2;
        if (radius <= 0) return;

        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        context.DrawEllipse(null, TrackPen, center, radius, radius);

        double fraction = Math.Clamp(Value, 0, 100) / 100;
        if (fraction <= 0) return;

        var pen = IsHigh ? HighPen : NormalPen;
        if (fraction >= 0.999)
        {
            context.DrawEllipse(null, pen, center, radius, radius);
            return;
        }

        double angle = fraction * 2 * Math.PI;
        var arc = new StreamGeometry();
        using (var g = arc.Open())
        {
            g.BeginFigure(new Point(center.X, center.Y - radius), false);
            g.ArcTo(new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle)),
                new Size(radius, radius), 0, fraction > 0.5, SweepDirection.Clockwise);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, arc);
    }

    private static IPen CreatePen(string color)
        => new Pen(new SolidColorBrush(Color.Parse(color)), Thickness, lineCap: PenLineCap.Round).ToImmutable();
}
