using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Groundfly.Windows;

// A small vector surface. Only live microphone levels drive the waveform.
// Idle surfaces have no rendering subscription or timer.
public sealed class PresenceOrb : FrameworkElement
{
    static readonly DependencyProperty PulseProperty = DependencyProperty.Register("Pulse",
        typeof(double), typeof(PresenceOrb), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly DependencyProperty EnergyProperty = DependencyProperty.Register("Energy",
        typeof(double), typeof(PresenceOrb), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly Brush Fill = new RadialGradientBrush
    {
        GradientOrigin = new(.25,.15), Center = new(.38,.37), RadiusX = .7, RadiusY = .75,
        GradientStops = [new(Color.FromRgb(145,244,243),0), new(Color.FromRgb(42,151,245),.53),
            new(Color.FromRgb(66,76,217),1)]
    };
    static readonly Geometry Wing = Geometry.Parse("M 7,14 L 25,8 19,25 15.8,18.2 22,11.5 13.9,16.7 Z");
    static readonly Pen Shine = new(new SolidColorBrush(Color.FromArgb(130,216,242,255)),1);
    bool listening;

    internal void Submit()
    {
        if (SystemParameters.ClientAreaAnimation)
            BeginAnimation(PulseProperty, new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(560)));
    }

    internal void Level(double? level)
    {
        listening = level.HasValue;
        var value = Math.Clamp(level ?? 0, 0, 1);
        if (listening && SystemParameters.ClientAreaAnimation)
            BeginAnimation(EnergyProperty, new DoubleAnimation(value,TimeSpan.FromMilliseconds(90)));
        else
        {
            BeginAnimation(EnergyProperty, null);
            SetValue(EnergyProperty,value);
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext c)
    {
        var pulse = (double)GetValue(PulseProperty);
        var energy = (double)GetValue(EnergyProperty);
        c.PushTransform(new ScaleTransform(RenderSize.Width / 32, RenderSize.Height / 32));
        Point center = new(16,16);
        if (pulse < 1)
        {
            c.PushOpacity(1 - pulse);
            c.DrawEllipse(null,new Pen(Brushes.Aqua,1.5),center,12 + 4 * pulse,12 + 4 * pulse);
            c.Pop();
        }
        var rx = 12.4 + energy * 1.6 + Math.Sin(pulse * Math.PI);
        var ry = 12.4 + energy * 2.8 - Math.Sin(pulse * Math.PI);
        c.DrawEllipse(Fill, Shine, center, rx, ry);
        if (!listening) c.DrawGeometry(Brushes.White, null, Wing);
        else
        {
            for (int i = -2; i <= 2; i++)
            {
                var h = 1.3 + (1 - Math.Abs(i) * .33) * (1.8 + 5.4 * energy);
                c.DrawRoundedRectangle(Brushes.White, null, new Rect(15 + i * 3.2,16 - h,2,h * 2),1,1);
            }
        }
        c.Pop();
    }
}
