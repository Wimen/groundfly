using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Groundfly.Windows;

// All motion is finite. A resting launcher never subscribes to rendering,
// and only actual microphone samples reveal the level meter.
public sealed class PresenceOrb : FrameworkElement
{
    static DependencyProperty VisualValue(string name, double value) =>
        DependencyProperty.Register(name, typeof(double), typeof(PresenceOrb),
            new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly DependencyProperty PulseProperty = VisualValue("Pulse", 1);
    static readonly DependencyProperty LiftProperty = VisualValue("Lift", 0);
    static readonly DependencyProperty EnergyProperty = VisualValue("Energy", 0);
    static readonly DependencyProperty MeterProperty = VisualValue("Meter", 0);

    // The two folded surfaces are the same mark used in the Windows icon.
    static readonly Geometry Upper = Geometry.Parse("M8.1 10.4 H24 L16 16.3 8.1 14.1 Z");
    static readonly Geometry Lower = Geometry.Parse("M8.1 16.3 L16.2 18.4 24 12.6 V16.9 L16.5 22.7 8.1 20.6 Z");
    static readonly Geometry Body = Geometry.Parse(
        "M16 2.6 C24.7 2.6 29.7 8.1 29.5 16 C29.3 24.4 23.9 29.2 16 29.4 C8.5 29.6 2.5 24.3 2.5 16 C2.5 7.7 8.3 2.6 16 2.6 Z");
    static readonly Brush Fill = new RadialGradientBrush
    {
        GradientOrigin = new(.28,.02), Center = new(.36,.32), RadiusX = .76, RadiusY = .79,
        GradientStops = [new(Color.FromRgb(105,239,229),0), new(Color.FromRgb(28,162,221),.34),
            new(Color.FromRgb(15,100,213),.65), new(Color.FromRgb(36,62,177),1)]
    };
    static readonly Pen Rim = new(new LinearGradientBrush(Color.FromArgb(184,234,255,255),
        Color.FromArgb(66,171,209,255), 74),.65);
    static readonly Brush Fold = new SolidColorBrush(Color.FromRgb(203,237,255));
    static readonly Brush Surface = new SolidColorBrush(Color.FromArgb(1,255,255,255));
    bool listening;
    double previousLevel;

    public PresenceOrb()
    {
        // Keep the hit area stationary as the mark responds to press and drag.
        MouseEnter += (_, _) => Lift();
        MouseLeave += (_, _) => Lift();
        IsMouseCapturedChanged += (_, _) => Lift();
    }

    void Lift() => Transition(LiftProperty, !PointerTrail.Animated ? 0 : IsMouseCaptured ? -1 : IsMouseOver ? 1 : 0, 125);

    void Transition(DependencyProperty property, double value, int milliseconds)
    {
        var from = (double)GetValue(property);
        SetValue(property, value);
        BeginAnimation(property, PointerTrail.Animated && from != value
            ? new DoubleAnimation(from, value, TimeSpan.FromMilliseconds(milliseconds))
                { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop }
            : null);
    }

    internal void Submit()
    {
        if (PointerTrail.Animated)
            BeginAnimation(PulseProperty, new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(390))
                { FillBehavior = FillBehavior.Stop });
    }

    internal void Level(double? level)
    {
        if (listening != level.HasValue)
        {
            listening = level.HasValue;
            Transition(MeterProperty, listening ? 1 : 0, 120);
        }
        double value = PointerTrail.Animated && level.HasValue ? Math.Clamp(level.Value, 0, 1) : 0;
        if (value == previousLevel || (value > 0 && Math.Abs(value - previousLevel) < .02)) return;
        Transition(EnergyProperty, value, value > previousLevel ? 65 : 145);
        previousLevel = value;
    }

    protected override void OnRender(DrawingContext c)
    {
        double pulse = (double)GetValue(PulseProperty);
        double meter = (double)GetValue(MeterProperty);
        double energy = (double)GetValue(EnergyProperty) * meter;
        double lift = (double)GetValue(LiftProperty);
        double sweep = Math.Sin(Math.PI * pulse) * (1 - pulse);
        double scale = 1 + .045 * lift + .035 * meter + .045 * energy;
        bool contrast = SystemParameters.HighContrast;
        var foreground = contrast ? SystemColors.WindowBrush : Brushes.White;
        c.PushTransform(new ScaleTransform(RenderSize.Width / 32, RenderSize.Height / 32));
        c.DrawEllipse(Surface, null, new Point(16,16), 16, 16);
        c.PushTransform(new ScaleTransform(scale + .09 * sweep, scale - .06 * sweep + .035 * energy,16,16));
        c.DrawGeometry(contrast ? SystemColors.WindowTextBrush : Fill, contrast ? null : Rim, Body);

        if (meter < 1)
        {
            c.PushOpacity(1 - meter);
            c.PushTransform(new TranslateTransform(0, -.5 * lift - 2 * sweep));
            c.DrawGeometry(foreground, null, Upper);
            c.Pop();
            c.DrawGeometry(contrast ? foreground : Fold, null, Lower);
            c.Pop();
        }
        if (meter > 0)
        {
            c.PushOpacity(meter);
            for (int i = -2; i <= 2; i++)
            {
                double height = 1 + (1 - Math.Abs(i) * .38) * (3.2 + 4.4 * energy);
                c.DrawRoundedRectangle(foreground, null, new Rect(15 + i * 3.3,16 - height,2,height * 2),1,1);
            }
            c.Pop();
        }
        c.Pop();
        c.Pop();
    }
}

// A single pass along the entry field acknowledges submission. It never
// signals approval or successful execution.
public sealed class SubmissionTrace : FrameworkElement
{
    static readonly DependencyProperty PhaseProperty = DependencyProperty.Register("Phase",
        typeof(double), typeof(SubmissionTrace), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly Brush Tint = new LinearGradientBrush(
        Color.FromRgb(34,112,213), Color.FromRgb(29,190,181), 0);
    internal void Play()
    {
        if (!PointerTrail.Animated) return;
        BeginAnimation(PhaseProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(450))
            { FillBehavior=FillBehavior.Stop });
    }
    protected override void OnRender(DrawingContext dc)
    {
        double phase = (double)GetValue(PhaseProperty);
        if (phase >= 1) return;
        var extent = ActualWidth * (1-Math.Pow(1-phase,3));
        var tail = extent * phase * phase;
        dc.PushOpacity(Math.Sin(phase*Math.PI)*.8);
        dc.DrawRoundedRectangle(Tint,null,new Rect(tail,0,Math.Max(1,extent-tail),2),1,1);
        dc.Pop();
    }
}
