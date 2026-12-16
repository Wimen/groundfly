using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    CancellationTokenSource? cueLookup;
    DesktopCommand? earlyPoint;
    string[] vocabulary = [];
    CancellationTokenSource? learning;

    async Task LearnControlsAsync(CancellationToken ct)
    {
        learning?.Cancel();
        using var local = CancellationTokenSource.CreateLinkedTokenSource(ct);
        learning = local;
        local.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var token = local.Token;
            var names = await Task.Run(() => target.CueNames(token), token).WaitAsync(token);
            if (!token.IsCancellationRequested && learning == local && IsVisible) vocabulary = names;
        }
        catch (Exception) { /* Named-verb matching is still available. */ }
        finally { if (learning == local) learning = null; }
    }
    internal bool ShowingCue => earlyPoint != null && pending?.ReadOnly == true && Highlighted;

    void HideMedia()
    {
        RetireCue();
        learning?.Cancel();
        learning = null;
        vocabulary = [];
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
        var point = text == null ? null : SpeechCue.Point(text,vocabulary);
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
