using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

internal enum CuePhase { Vocabulary, Candidate, Visible, Retained, Removed, Missed }

public partial class DesktopBar
{
    internal event Action<CuePhase>? CueChanged;
    string? currentCaption;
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
            if (!token.IsCancellationRequested && learning == local && IsVisible)
            {
                vocabulary = names;
                CueChanged?.Invoke(CuePhase.Vocabulary);
                if (currentCaption != null && earlyPoint == null) UpdateCue(currentCaption,ct);
            }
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
        currentCaption = null;
        firstSamples = false;
        Heard.Text = Seconds.Text = screenCount = "";
        LivePanel.Visibility = Visibility.Collapsed;
        Voice.IsChecked = false;
        Voice.ToolTip = $"打开 Voice · 先预览 {app} 的共享范围";
        System.Windows.Automation.AutomationProperties.SetName(Voice, "启用 Voice 语音");
        Capsule.Margin = new Thickness(0);
        Capsule.Padding = new Thickness(6,6,7,6);
        Orb.HorizontalAlignment = HorizontalAlignment.Left;
        Orb.VerticalAlignment = VerticalAlignment.Center;
        Orb.Margin = new Thickness(6,0,0,0);
        Orb.Width = Orb.Height = 40;
        Orb.Level(null);
        EntryPanel.Visibility = Visibility.Visible;
        if (IsVisible && IsActive) Command.Focus();
    }

    int cueGeneration;

    // Keep only the non-interactive outline between normal speech commit
    // and the first proposal. Never turn this match into an approval.
    internal void HoldCue(CancellationToken ct)
    {
        currentCaption = null;
        Heard.Text = "";
        if (!ShowingCue || ct.IsCancellationRequested || !OwnsFocus() || pending?.Frame != target.Frame)
        {
            RetireCue();
            return;
        }
        CueChanged?.Invoke(CuePhase.Retained);
        _ = ExpireCue(++cueGeneration,ct);
    }

    async Task ExpireCue(int generation,CancellationToken ct)
    {
        try { await Task.Delay(700,ct); }
        catch (OperationCanceledException) { }
        if (generation == cueGeneration) RetireCue();
    }

    void RetireCue()
    {
        ++cueGeneration;
        cueLookup?.Cancel();
        cueLookup = null;
        if (earlyPoint != null && pending?.Command == earlyPoint)
        {
            Clear();
            CueChanged?.Invoke(CuePhase.Removed);
        }
        earlyPoint = null;
    }

    internal void UpdateCue(string? text, CancellationToken ct)
    {
        currentCaption = text;
        Heard.Text = text is { Length: > 58 } ? "…" + text[^57..] : text ?? "";
        var point = text == null ? null : SpeechCue.Point(text,vocabulary);
        if (point == earlyPoint) return;
        RetireCue();
        if (point == null || ct.IsCancellationRequested || pending != null || submitting || !OwnsFocus()) return;
        CueChanged?.Invoke(CuePhase.Candidate);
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
            ShowMatch(match, manual: false, showLabel: false);
            CueChanged?.Invoke(CuePhase.Visible);
        }
        catch (Exception)
        {
            if (source == cueLookup && !source.IsCancellationRequested)
            {
                earlyPoint = null;
                CueChanged?.Invoke(CuePhase.Missed);
            }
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
