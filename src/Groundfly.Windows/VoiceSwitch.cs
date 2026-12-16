using System.Windows;
using System.Windows.Controls.Primitives;

namespace Groundfly.Windows;

// A request and permission to capture are different states. This control
// never shows a hot mic until the owner has actually started a session.
// TogglePattern and a pointer use the same handler.
public sealed class VoiceSwitch : ToggleButton
{
    public event EventHandler? Requested;
    protected override void OnToggle() => Requested?.Invoke(this, EventArgs.Empty);
}
