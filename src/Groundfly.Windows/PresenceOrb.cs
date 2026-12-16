using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Groundfly.Windows;

// The folded wing stays visible across input, listening and approval.
// A resting launcher has no timer or render subscription.
public sealed class PresenceOrb : FrameworkElement
{
    static DependencyProperty VisualValue(string name, double value) =>
        DependencyProperty.Register(name, typeof(double), typeof(PresenceOrb),
            new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly DependencyProperty PulseProperty = VisualValue("Pulse", 1);
    static readonly DependencyProperty LiftProperty = VisualValue("Lift", 0);
    static readonly DependencyProperty SweepProperty = VisualValue("Sweep", -1);

    // Two surfaces of the 23 DIP mark, in its original 40-unit viewbox.
    static readonly Geometry Upper = Geometry.Parse("M2 7 H38 L20 21 2 16 Z");
    static readonly Geometry Lower = Geometry.Parse("M2 20 L20 25 38 11 V21 L20 35 2 30 Z");
    static readonly Brush Sky = new LinearGradientBrush
    {
        StartPoint = new(0, 0), EndPoint = new(.9, 1),
        GradientStops = [new(Color.FromRgb(198, 251, 255), 0), new(Color.FromRgb(212, 228, 255), .76),
            new(Color.FromRgb(237, 247, 255), 1)]
    };
    static readonly Pen Rim = new(new LinearGradientBrush(Color.FromArgb(158, 255, 255, 255),
        Color.FromArgb(0, 255, 255, 255), 90), 1);
    static readonly Brush Wing = new SolidColorBrush(Color.FromRgb(39, 98, 238));
    static readonly Brush Fold = new SolidColorBrush(Color.FromRgb(38, 174, 255));
    static readonly Brush Hover = new SolidColorBrush(Color.FromRgb(19, 55, 222));
    static readonly Geometry Arc = Geometry.Parse("M21 1.5 A19.5 19.5 0 0 1 38 30.5");
    static readonly Pen Highlight = new(new LinearGradientBrush(
        Color.FromArgb(0, 38, 174, 255), Color.FromArgb(230, 39, 98, 238), 45), 1.5)
        { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
    bool working;

    public PresenceOrb()
    {
        // Keep the hit area stationary as the mark responds to press and drag.
        MouseEnter += (_, _) => Lift();
        MouseLeave += (_, _) => Lift();
        IsMouseCapturedChanged += (_, _) => Lift();
        Unloaded += (_, _) => Working(false);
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

    // A single orbit means an outstanding request. It never estimates
    // completion or drives the reactive microphone bars.
    internal void Working(bool active)
    {
        active &= PointerTrail.Animated;
        if (working == active) return;
        working = active;
        BeginAnimation(SweepProperty, active
            ? new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(1250))
            {
                RepeatBehavior = new RepeatBehavior(TimeSpan.FromSeconds(60)),
                FillBehavior = FillBehavior.Stop
            }
            : null);
    }

    protected override void OnRender(DrawingContext c)
    {
        double pulse = (double)GetValue(PulseProperty);
        double lift = (double)GetValue(LiftProperty);
        double sweep = Math.Sin(Math.PI * pulse) * (1 - pulse);
        bool contrast = SystemParameters.HighContrast;
        c.PushTransform(new ScaleTransform(RenderSize.Width / 42, RenderSize.Height / 42));
        c.DrawEllipse(contrast ? SystemColors.WindowTextBrush : Sky, contrast ? null : Rim, new Point(21, 21), 20.5, 20.5);
        var angle = (double)GetValue(SweepProperty);
        if (angle >= 0 && !contrast)
        {
            c.PushTransform(new RotateTransform(angle, 21, 21));
            c.DrawGeometry(null, Highlight, Arc);
            c.Pop();
        }
        c.PushTransform(new TranslateTransform(9.5, 9.5 - .75 * lift - 1.5 * sweep));
        c.PushTransform(new ScaleTransform(23d / 40, 23d / 40));
        c.DrawGeometry(contrast ? SystemColors.WindowBrush : IsMouseOver ? Hover : Wing, null, Upper);
        c.DrawGeometry(contrast ? SystemColors.WindowBrush : Fold, null, Lower);
        c.Pop();
        c.Pop();
        c.Pop();
    }
}

// Each bar represents one of the last 16 measured PCM levels (640 ms).
// No oscillator, synthetic peaks or work on the idle rendering path.
public sealed class InputWaveform : FrameworkElement
{
    const int Bars = 16;
    static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(40, 106, 251));
    readonly double[] samples = new double[Bars];
    int count;

    internal void Level(double? level)
    {
        if (level == null)
        {
            Array.Clear(samples);
            count = 0;
            InvalidateVisual();
            return;
        }
        double next = Math.Clamp(level.Value, 0, 1);
        if (count == Bars && samples.All(v => v == next)) return;
        Array.Copy(samples, 1, samples, 0, Bars - 1);
        samples[^1] = next;
        count = Math.Min(count + 1, Bars);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext c)
    {
        if (count == 0 || RenderSize.Width < 3) return;
        var ink = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Blue;
        var width = RenderSize.Width;
        var height = RenderSize.Height;
        if (!PointerTrail.Animated)
        {
            // Reduced motion keeps a single level readout without scrolling.
            c.DrawRoundedRectangle(ink, null, new Rect(0, height / 2 - 1.5, Math.Max(3, width * samples[^1]), 3), 1.5, 1.5);
            return;
        }
        const double stroke = 2.5;
        var step = (width - stroke) / (Bars - 1);
        for (int i = Bars - count; i < Bars; i++)
        {
            double size = stroke + Math.Sqrt(samples[i]) * (height - stroke);
            c.DrawRoundedRectangle(ink, null, new Rect(i * step, (height - size) / 2, stroke, size), 1.25, 1.25);
        }
    }
}

// A single pass along the entry field acknowledges submission. It never
// signals approval or successful execution.
public sealed class SubmissionTrace : FrameworkElement
{
    static readonly DependencyProperty PhaseProperty = DependencyProperty.Register("Phase",
        typeof(double), typeof(SubmissionTrace), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly Brush Tint = new LinearGradientBrush(
        Color.FromRgb(39,98,238), Color.FromRgb(38,174,255), 0);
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
