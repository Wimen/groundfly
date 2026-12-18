using System.Windows;
using System.Windows.Media;

namespace Groundfly.Windows;

// Keep the launcher, the listening strip and every modal on the same palette.
// In a contrast theme use Windows brush pairs, including for selected controls.
// Each new surface reads the current desktop preference without a static event
// subscription that could keep closed dialogs or their inputs alive.
public sealed class WingPalette : ResourceDictionary
{
    public WingPalette() : this(SystemParameters.HighContrast) { }

    internal WingPalette(bool highContrast)
    {
        Brush Paint(uint rgb, Brush accessible)
        {
            if (highContrast) return accessible;
            var result = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            result.Freeze();
            return result;
        }

        this["Panel"] = Paint(0xFFFFFF, SystemColors.WindowBrush);
        this["Ink"] = Paint(0x192334, SystemColors.WindowTextBrush);
        this["Muted"] = Paint(0x536175, SystemColors.WindowTextBrush);
        this["Line"] = Paint(0xD9E0E9, SystemColors.WindowTextBrush);
        this["FieldLine"] = Paint(0xA4B2C4, SystemColors.WindowTextBrush);
        this["Tint"] = Paint(0xF3F6FA, SystemColors.WindowBrush);
        this["Blue"] = Paint(0x1856C1, SystemColors.HotTrackBrush);
        this["Mist"] = Paint(0xECF3FF, SystemColors.WindowBrush);
        this["SoftHover"] = Paint(0xE0EAFB, SystemColors.WindowBrush);
        this["Primary"] = Paint(0x215FD8, SystemColors.HighlightBrush);
        this["PrimaryHover"] = Paint(0x154FBF, SystemColors.HighlightBrush);
        this["PrimaryPressed"] = Paint(0x113F99, SystemColors.HighlightBrush);
        this["OnPrimary"] = Paint(0xFFFFFF, SystemColors.HighlightTextBrush);
        this["Danger"] = Paint(0xB42D3D, SystemColors.WindowTextBrush);
        this["DangerSurface"] = Paint(0xFCECEE, SystemColors.WindowBrush);
        this["DangerHover"] = Paint(0xF9D6DA, SystemColors.WindowBrush);
        this["Positive"] = Paint(0x087356, SystemColors.WindowTextBrush);
    }
}
