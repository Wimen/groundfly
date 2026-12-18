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
    int? earlyRank;
    bool earlyPopup, toolCue;
    string[] vocabulary = [];
    CancellationTokenSource? learning;

    async Task LearnControlsAsync(CancellationToken ct)
    {
        learning?.Cancel();
        using var local = CancellationTokenSource.CreateLinkedTokenSource(ct);
        learning = local;
        var selected = target;
        using var watch = new ControlWatch(selected);
        try
        {
            while (!local.IsCancellationRequested && IsVisible && selected == target && !selected.Background)
            {
                var before = watch.Version;
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(local.Token);
                budget.CancelAfter(TimeSpan.FromSeconds(2));
                var token = budget.Token;
                var names = await Task.Run(() => selected.CueNames(token), token).WaitAsync(token);
                if (token.IsCancellationRequested || learning != local || !IsVisible || selected != target) return;
                if (!vocabulary.SequenceEqual(names))
                {
                    vocabulary = names;
                    CueChanged?.Invoke(CuePhase.Vocabulary);
                    if (currentCaption != null && earlyPoint == null) UpdateCue(currentCaption,ct);
                }
                // Coalesce bursts. Refresh even with a provider that never emits events.
                if (await watch.WaitAsync(before, 3200, local.Token))
                    await Task.Delay(200, local.Token);
            }
        }
        catch (Exception) { /* Named-verb matching is still available. */ }
        finally { if (learning == local) learning = null; }
    }
    internal bool ShowingCue => earlyPoint != null && pending?.ReadOnly == true && Highlighted;

    void HideMedia()
    {
        RetireDraft();
        RetireCue();
        learning?.Cancel();
        learning = null;
        vocabulary = [];
        SetCaption(null);
        firstSamples = false;
        ShareStatus.Text = "共享中";
        LivePanel.Visibility = Visibility.Collapsed;
        Voice.IsChecked = false;
        ComposerMode();
        Orb.Working(false);
        Waveform.Level(null);
        if (voiceEntry) return;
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
        var width = Math.Min(Heard.MaxWidth, Math.Max(42, Backing.Width - 238));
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
            using var watch = new ControlWatch(target);
            while (recheck && original.Id.Length != 0 && generation == cueGeneration)
            {
                using var interval = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
                if (await watch.WaitAsync(watch.Version,430,interval.Token))
                    await Task.Delay(45,interval.Token);
                // Waiting for UIA events must not consume the read budget.
                interval.CancelAfter(original.Origin == null ? 700 : 1650);
                if (generation != cueGeneration || !ReferenceEquals(original,pending) || !OwnsFocus() ||
                    !ShowingCue || target.Frame != original.Frame) break;
                if (original.Origin is { } origin)
                {
                    var selected = target;
                    var token = interval.Token;
                    if (!await Task.Run(() => selected.Revalidate(original,origin.Popup != null,token),token)
                        .WaitAsync(token) || target != selected || generation != cueGeneration || !OwnsFocus()) break;
                    CueChanged?.Invoke(CuePhase.Revalidated);
                    continue;
                }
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
        toolCue = false;
        CueChanged?.Invoke(CuePhase.HandedOff);
        return true;
    }

    void RetireCue()
    {
        ++cueGeneration;
        toolCue = false;
        cueLookup?.Cancel();
        cueLookup = null;
        if (earlyPoint != null && pending?.Command == earlyPoint)
        {
            // A speculative label during a follow-up is separate from
            // the last completed scene. It cannot consume that reference.
            var remembered = drawing is { HiddenAt:not null } ? drawing : null;
            Clear();
            drawing = remembered;
            CueChanged?.Invoke(CuePhase.Removed);
        }
        earlyPoint = null;
    }

    // The transcript can settle after audio commit. Update text without
    // starting a fresh lookup or replacing a streamed tool marker.
    void CorrectCaption(string? text, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !OwnsFocus()) text = null;
        if (!toolCue && earlyPoint != null && CaptionTarget(text) != (earlyPoint,earlyRank,earlyPopup))
            RetireCue();
        SetCaption(text);
        currentCaption = null;
        if (text != null) _ = ExpireCaption(ct);
    }

    internal void UpdateCue(string? text, CancellationToken ct)
    {
        if (text != null && (ct.IsCancellationRequested || !OwnsFocus())) text = null;
        SetCaption(text);
        var (point,rank,popup) = CaptionTarget(text);
        StartCue(point,rank,popup,ct);
    }

    (DesktopCommand? Point,int? Rank,bool Popup) CaptionTarget(string? text)
    {
        // A partial caption may ask for the second of two identical controls.
        // Only geometry is speculative. Do not echo unfinished notes or act.
        if (text != null && (MarkStyle.Parse(text) != null || MarkStyle.NoteRequest(text)))
            return (null,null,false);
        var intent = InstantCommand.Parse(text);
        var explicitMark = intent is { Requested.Action:DesktopAction.Point, Adjacent:null };
        var point = explicitMark ? intent!.Requested with { Note = null } :
            text == null ? null : SpeechCue.Point(text,vocabulary);
        var rank = explicitMark ? intent!.Ordinal : null;
        bool popup = explicitMark && intent!.PopupOnly;
        return (point,rank,popup);
    }

    internal void UpdateToolCue(TargetHint? hint, CancellationToken ct)
    {
        if (hint == null)
        {
            if (toolCue) RetireCue();
            return;
        }
        // A spoken hint may already be on screen. Don't move it or touch
        // the transcript when the model starts emitting tool arguments.
        if (earlyPoint != null || dispatch.Busy || ct.IsCancellationRequested) return;
        StartCue(new(DesktopAction.Point,hint.Label,Shape:hint.Shape),null,false,ct,fromTool:true);
    }

    void StartCue(DesktopCommand? point, int? rank, bool popup, CancellationToken ct, bool fromTool = false)
    {
        if (point == earlyPoint && rank == earlyRank && popup == earlyPopup) return;
        RetireCue();
        if (point == null || ct.IsCancellationRequested || pending != null || VisibleDrawing is ScreenNote ||
            submitting || !OwnsFocus()) return;
        CueChanged?.Invoke(CuePhase.Candidate);
        toolCue = fromTool;
        earlyPoint = point;
        earlyRank = rank;
        earlyPopup = popup;
        cueLookup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _ = PointWhileSpeakingAsync(point,rank,popup,cueLookup,ct,fromTool);
    }

    async Task PointWhileSpeakingAsync(DesktopCommand point, int? rank, bool popup,
        CancellationTokenSource source, CancellationToken lifetime, bool fromTool)
    {
        var ticket = version;
        var selected = target;
        var frame = selected.Frame;
        try
        {
            // Skip an extra accessibility query if the final response is
            // already queued. Captions need a little longer to settle.
            await Task.Delay(fromTool ? 32 : 95, source.Token);
            var token = source.Token;
            DesktopMatch match;
            if (rank is { } ordinal)
            {
                // A speculative hint cannot perform an action. Read one complete
                // table with an event fence, then recheck it while visible. The
                // actual proposal still goes through a separate fresh lookup.
                using var watch = new ControlWatch(selected);
                var before = watch.Version;
                match = await Task.Run(() =>
                {
                    if (!watch.Registered) return selected.Ordinal(point.Value,ordinal,popup,point.Shape,null,token);
                    var controls = selected.Controls(token,point.Value,popup);
                    // A slow provider can exhaust the first lookup without
                    // returning a single node. Retry only that empty read,
                    // under the original cancellation and event fence.
                    if (!controls.Complete && controls.Visited==0 && watch.Version==before &&
                        controls.Elapsed.TotalMilliseconds < 2400 && controls.IsCurrent(selected))
                    {
                        token.ThrowIfCancellationRequested();
                        controls = selected.Controls(token,point.Value,popup);
                    }
                    return controls.Ordinal(point,ordinal,popup);
                },token).WaitAsync(token);
                if (watch.Version != before)
                    match = await Task.Run(() => selected.Ordinal(point.Value,ordinal,popup,point.Shape,null,token),token)
                        .WaitAsync(token);
            }
            else match = await LocateAsync(point,token);
            if (popup && match.Origin?.Popup == null) throw new InvalidOperationException();
            if (target != selected || source != cueLookup || source.IsCancellationRequested || ticket != version ||
                !OwnsFocus() || pending != null || submitting || frame != match.Frame ||
                target.Frame != frame || !match.ReadOnly) return;
            ShowMatch(match, manual: false, showLabel: false);
            if (fromTool || match.Origin != null) _ = ExpireCue(++cueGeneration,match,true,lifetime);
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
