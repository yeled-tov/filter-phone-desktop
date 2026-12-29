using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FilterPhone.App;

/// <summary>The ring around the FilterPhone logo, as in the phone app: how much of the protection was checked and passed.</summary>
public sealed class ProtectionRing : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(ProtectionRing),
        new FrameworkPropertyMetadata(0.0, (d, _) => ((ProtectionRing)d).Fill()));

    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(nameof(Color), typeof(Color), typeof(ProtectionRing),
        new FrameworkPropertyMetadata(Colors.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty ShownProperty = DependencyProperty.Register("Shown", typeof(double), typeof(ProtectionRing),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>0 to 1.</summary>
    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public Color Color
    {
        get => (Color)GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    private void Fill()
    {
        if (!IsLoaded || !SystemParameters.ClientAreaAnimation)
        {
            BeginAnimation(ShownProperty, null);
            SetValue(ShownProperty, Value);
            return;
        }
        BeginAnimation(ShownProperty, new DoubleAnimation(Value, TimeSpan.FromMilliseconds(900)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0)
        {
            return;
        }
        var stroke = size >= 120 ? 11.0 : 9.0;
        var radius = (size - stroke) / 2;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var inside = new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF));
        var track = new SolidColorBrush(Color.FromArgb(0x24, Color.R, Color.G, Color.B));
        drawingContext.DrawEllipse(inside, new Pen(track, stroke), center, radius, radius);

        var part = Math.Clamp((double)GetValue(ShownProperty), 0, 1);
        if (part <= 0)
        {
            return;
        }
        var light = Color.FromRgb(Lighter(Color.R), Lighter(Color.G), Lighter(Color.B));
        var pen = new Pen(new LinearGradientBrush(light, Color, new Point(0, 0), new Point(1, 1)), stroke)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        if (part >= 1)
        {
            drawingContext.DrawEllipse(null, pen, center, radius, radius);
            return;
        }
        var angle = part * 2 * Math.PI;
        var arc = new StreamGeometry();
        using (var g = arc.Open())
        {
            g.BeginFigure(new Point(center.X, center.Y - radius), isFilled: false, isClosed: false);
            g.ArcTo(new Point(center.X + (radius * Math.Sin(angle)), center.Y - (radius * Math.Cos(angle))), new Size(radius, radius), 0,
                isLargeArc: part > 0.5, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }
        arc.Freeze();
        drawingContext.DrawGeometry(null, pen, arc);
    }

    private static byte Lighter(byte c) => (byte)(c + ((255 - c) * 0.38));
}
