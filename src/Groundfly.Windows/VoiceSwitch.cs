using System.Windows;
using System.Windows.Controls.Primitives;

namespace Groundfly.Windows;

// A request and permission to capture are different states. This control
// never shows a hot mic until the owner has actually started a session.
// TogglePattern and a pointer use the same handler.
public sealed class VoiceSwitch : ToggleButton
{
    // A review uses the same stop control and the same accessible name.
    public static readonly DependencyProperty ReviewingProperty = DependencyProperty.Register(
        nameof(Reviewing), typeof(bool), typeof(VoiceSwitch), new PropertyMetadata(false));
    public bool Reviewing
    {
        get => (bool)GetValue(ReviewingProperty);
        set => SetValue(ReviewingProperty, value);
    }

    public static readonly DependencyProperty SendingProperty = DependencyProperty.Register(
        nameof(Sending), typeof(bool), typeof(VoiceSwitch), new PropertyMetadata(false));
    public bool Sending
    {
        get => (bool)GetValue(SendingProperty);
        set => SetValue(SendingProperty, value);
    }

    public event EventHandler? Requested;
    protected override void OnToggle() => Requested?.Invoke(this, EventArgs.Empty);
}

// Use the allocated width, not the measured content, so wrapping can never
// feed back into breakpoint selection at a fractional display scale.
public sealed class CompactChrome : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type type, object parameter, System.Globalization.CultureInfo culture) =>
        value is double width && width < 410;
    public object ConvertBack(object value, Type type, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}
