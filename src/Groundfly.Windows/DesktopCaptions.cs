using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

internal enum CuePhase { Vocabulary, Candidate, Visible, Retained, Revalidated, HandedOff, Removed, Missed }

public partial class DesktopBar
{
    internal event Action<CuePhase>? CueChanged;
    string? currentCaption;
    CancellationTokenSource? captionHold;
    const int MaxHoldMs = 8000;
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
        SetCaption(null);
        firstSamples = false;
        Seconds.Text = screenCount = "";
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

    void SetCaption(string? text)
    {
        var previous = captionHold;
        captionHold = null;
        previous?.Cancel();
        currentCaption = text;
        if (string.IsNullOrEmpty(text)) { Heard.Text = ""; return; }
        // Keep the newest words visible within the two-line card, including
        // on narrow displays. Never cut through a surrogate pair or accent.
        var width = Math.Min(Heard.MaxWidth, Backing.Width - 60);
        int limit = Math.Max(2, (int)(width / (Heard.FontSize + 1)) * 2 - 2);
        if (text.Length > limit)
        {
            var starts = System.Globalization.StringInfo.ParseCombiningCharacters(text);
            if (starts.Length > limit) text = "…" + text[starts[^(limit - 1)]..];
        }
        Heard.Text = text;
    }

    async Task ExpireCaption(CancellationToken ct)
    {
        using var hold = CancellationTokenSource.CreateLinkedTokenSource(ct);
        captionHold = hold;
        try { await Task.Delay(MaxHoldMs, hold.Token); }
        catch (OperationCanceledException) when (hold.IsCancellationRequested) { }
        if (captionHold != hold) return; // a new turn owns the card
        captionHold = null;
        Heard.Text = "";
    }

    int cueGeneration;

    // A normal live commit may leave the most recent visible words on
    // screen. The text is display-only, even if no control was found.
    // The optional outline has its own, stricter UIA freshness checks.
    internal void HoldCue(CancellationToken ct, bool recheck = false)
    {
        bool active = !ct.IsCancellationRequested && OwnsFocus();
        if (!recheck || !active) SetCaption(null);
        else if (currentCaption != null)
        {
            // A late vocabulary lookup must not act on committed words.
            currentCaption = null;
            _ = ExpireCaption(ct);
        }
        if (!ShowingCue || !active || pending?.Frame != target.Frame)
        {
            RetireCue();
            return;
        }
        CueChanged?.Invoke(CuePhase.Retained);
        _ = ExpireCue(++cueGeneration,pending,recheck,ct);
    }

    static bool SameControl(DesktopMatch old, DesktopMatch current) =>
        old.Id.Length > 0 && old.Id.SequenceEqual(current.Id) &&
        old.Bounds == current.Bounds && old.Frame == current.Frame;

    async Task ExpireCue(int generation,DesktopMatch original,bool recheck,CancellationToken ct)
    {
        // An unchecked hint lives at most 700 ms past speech. A longer
        // wait can bridge the same visible control only after a fresh read.
        // Never let a slow or ambiguous UIA lookup keep a stale marker up.
        try
        {
            using var total = CancellationTokenSource.CreateLinkedTokenSource(ct);
            total.CancelAfter(MaxHoldMs);
            if (!recheck || original.Id.Length == 0) await Task.Delay(700,total.Token);
            else while (generation == cueGeneration)
            {
                using var interval = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
                interval.CancelAfter(700);
                await Task.Delay(430,interval.Token);
                if (generation != cueGeneration || !ReferenceEquals(original,pending) || !OwnsFocus() ||
                    !ShowingCue || target.Frame != original.Frame) break;
                var current = await LocateAsync(original.Command,interval.Token);
                if (interval.IsCancellationRequested || generation != cueGeneration || !current.ReadOnly ||
                    !SameControl(original,current) || !OwnsFocus()) break;
                CueChanged?.Invoke(CuePhase.Revalidated);
            }
        }
        catch (Exception) { /* Losing a hint must not terminate a voice request. */ }
        finally { if (generation == cueGeneration) RetireCue(); }
    }

    bool CanHoldFor(DesktopCommand step) =>
        ShowingCue && earlyPoint != null && earlyPoint.Shape == step.Shape &&
        approval == null && !submitting && pending?.Frame == target.Frame &&
        step.Action is DesktopAction.Fill or DesktopAction.Check or DesktopAction.Uncheck &&
        earlyPoint.Value == (step.Action == DesktopAction.Fill ? step.Target : step.Value);

    // Only the click-through pixels can be reused. The command, target,
    // confirmation and eventual dispatch all come from the new lookup.
    bool HandOffCue(DesktopMatch match)
    {
        if (!CanHoldFor(match.Command) || pending is not { } previous ||
            !SameControl(previous,match) || previous.IsCheckbox != match.IsCheckbox)
            return false;
        ++cueGeneration;
        earlyPoint = null;
        CueChanged?.Invoke(CuePhase.HandedOff);
        return true;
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
        if (text != null && (ct.IsCancellationRequested || !OwnsFocus())) text = null;
        SetCaption(text);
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
