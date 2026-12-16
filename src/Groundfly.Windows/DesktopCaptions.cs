using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    CancellationTokenSource? cueLookup;
    DesktopCommand? earlyPoint;
    internal bool ShowingCue => earlyPoint != null && pending?.ReadOnly == true && Highlighted;

    void HideMedia()
    {
        RetireCue();
        Heard.Text = ScreenCount.Text = "";
        LivePanel.Visibility = Visibility.Collapsed;
        MicLevel.Value = 0;
        Orb.Level(null);
    }

    void RetireCue()
    {
        cueLookup?.Cancel();
        cueLookup = null;
        if (earlyPoint != null && pending?.Command == earlyPoint) Clear();
        earlyPoint = null;
    }

    internal void UpdateCue(string? text, CancellationToken ct)
    {
        Heard.Text = text == null ? "正在听" : "听到  " + text;
        var point = text == null ? null : SpeechCue.Point(text);
        if (point == earlyPoint) return;
        RetireCue();
        if (point == null || ct.IsCancellationRequested || pending != null || submitting || !OwnsFocus()) return;
        earlyPoint = point;
        cueLookup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _ = PointWhileSpeakingAsync(point, cueLookup);
    }

    async Task PointWhileSpeakingAsync(DesktopCommand point, CancellationTokenSource source)
    {
        var ticket = version;
        var frame = target.Frame;
        try
        {
            // Coalesce rapid transcript revisions before crossing process boundaries.
            await Task.Delay(95, source.Token);
            var match = await LocateAsync(point, source.Token);
            if (source != cueLookup || source.IsCancellationRequested || ticket != version ||
                !OwnsFocus() || pending != null || submitting || frame != match.Frame ||
                target.Frame != frame || !match.ReadOnly) return;
            ShowMatch(match, "正在听   ·   仅定位    ", manual: false);
        }
        catch (Exception)
        {
            // Partial speech frequently does not yet name a unique control.
            // Do not cancel full audio understanding when a hint cannot be placed.
        }
        finally
        {
            if (cueLookup == source) cueLookup = null;
            source.Dispose();
        }
    }
}
