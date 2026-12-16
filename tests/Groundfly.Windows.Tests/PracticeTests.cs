using Groundfly.Core;
using Groundfly.Windows;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Automation;

static partial class Program
{
    const string MeetingHash = "6035F43F838F0A6830538CED9878B15133734A8E634C5E34A504A2DDF3D72923";

    static int Practice(bool live, bool redirect = false, bool stopStep = false, bool dual = false, bool moss = false, bool repeat = false, bool direct = false, bool pause = false, bool ambient = false)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                var packaged = live ? null : Environment.GetEnvironmentVariable("GROUNDFLY_PACKAGED_TEST");
                var start = new ProcessStartInfo(packaged ?? Path.Combine(AppContext.BaseDirectory, "Groundfly.exe"))
                {
                    UseShellExecute = false, ArgumentList = { "--practice" }
                };
                start.Environment.Remove("GROUNDFLY_PROVIDER");
                start.Environment.Remove("MOSS_API_KEY");
                start.Environment.Remove("DASHSCOPE_API_KEY");
                start.Environment.Remove("DASHSCOPE_BASE_URL");
                using var child = Process.Start(start)!;
                try
                {
                    for (int i = 0; i < 150 && child.MainWindowHandle == 0; i++)
                    {
                        await Task.Delay(100);
                        child.Refresh();
                    }
                    var target = new DesktopTarget(child.MainWindowHandle);
                    if (target.Pid != child.Id || child.HasExited || !child.MainWindowTitle.Contains("会议便笺"))
                        throw new PracticeFailure("Practice window");
                    await Task.Delay(350);
                    await Meeting(child, target, live, redirect, stopStep, dual, moss, repeat, direct, pause, ambient);
                }
                finally { if (!child.HasExited) child.Kill(); }
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                if (!live) Console.Error.WriteLine(ex);
                else
                {
                    var reason = ex is PracticeFailure issue ? issue.Message : MossTrial.Category(ex);
                    Console.Error.WriteLine($"FAIL / {(moss ? "MOSS" : "Qwen")} practice, {reason}, last stage {phase}");
                }
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static async Task Meeting(Process child, DesktopTarget target, bool live, bool redirect, bool stopStep, bool dual, bool moss, bool repeat, bool direct, bool pause, bool ambient)
    {
        if ((ambient && !(redirect && direct)) ||
            (redirect && direct && (repeat || stopStep || dual || moss || pause || MeetingFilm.Requested)))
            throw new PracticeFailure("hands-free correction requires an unrecorded Qwen session");
        byte[][] phrases = redirect ?
            [LoadFixture("initial-title.wav", "0AE9A1ED5CFF21E1E748C540765C775BDDD8C27DA978F6BBF76349C2176E39C3"),
             LoadFixture("revised-title.wav", "DB40AFAEFC90B9E2C7F3E0FA0FE7D2FE812DED9374589652B488089520D3F536")] :
            [LoadFixture("meeting.wav", MeetingHash)];
        // Third synthetic request says “不对，在会议主题里输入产品设计。”
        if (repeat)
            phrases = [.. phrases, LoadFixture("final-title.wav", "5A9FFB91B91356D3E4A9A9E719E98BB73CF883796C8C04AEA72D89A5696350C2")];
        if (pause)
        {
            if (!direct || moss || redirect || repeat || dual || stopStep || MeetingFilm.Requested)
                throw new PracticeFailure("pause requires an unrecorded Qwen direct session");
            // Extend the quiet 1.98–2.14 s between the title and the second
            // clause of the hashed fixture. Preserve every original sample.
            const int split = 2040 * 32;
            var pcm = phrases[0];
            phrases[0] = [..pcm[..split], ..new byte[7*FrameSize], ..pcm[split..]];
        }
        var record = live && MeetingFilm.Requested;
        if (record) PointerTrail.MotionPreference = true;
        var bar = new DesktopBar(target, record ? MeetingFilm.Anchor(target) : null);
        bar.StepFailed += error =>
        {
            if (live) Mark($"practice step failed ({MossTrial.Category(error)})");
            else Console.Error.WriteLine(error);
        };
        bar.Show();
        bar.Activate();
        await Task.Delay(350);
        var frame = await Task.Run(() => WindowFrame.Capture(target));
        if (!bar.IsActive || frame.Jpeg.Length < 2500 || child.HasExited || target.Pid != child.Id)
            throw new PracticeFailure("No selected practice window");
        if (!redirect)
        {
            using var lookup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var names = await Task.Run(() => target.CueNames(lookup.Token)).WaitAsync(lookup.Token);
            if (!names.Contains("会议主题") || !names.Contains("显示议程"))
                throw new PracticeFailure("Selected window did not expose the expected control labels.");
        }
        if (dual && live)
        {
            Mark("checking dedicated decision configuration");
            if (!DashScopeOptions.FromEnvironment().Dedicated ||
                !DashScopeOptions.UsableKey(Environment.GetEnvironmentVariable("DASHSCOPE_API_KEY")))
                throw new PracticeFailure("dedicated decision configuration unavailable");
        }
        var decisions = dual ? new FixtureDecider(live, Mark) : null;
        // Release the realtime connection before the separate, bounded review
        // of the practice app's Preview button. All four reviews share a budget.
        Clock.Restart();
        await using var film = record ? new MeetingFilm(target,bar,child,Clock,moss) : null;
        await ExerciseMeeting(child, target, bar, frame, phrases, live, moss, redirect, stopStep, decisions, film, direct, pause, ambient);
        // Prove the actual application consumed both values via its normal preview command.
        if (decisions != null)
        {
            if (decisions.Count != 2) throw new PracticeFailure("expected one review per practice edit");
            using var reviewLimit = new CancellationTokenSource(TimeSpan.FromSeconds(13));
            try { await decisions.VerifyPreview(bar, reviewLimit.Token); }
            catch (InvalidDataException ex) when (ProviderErrors.Explain(ex) == null)
            {
                throw new PracticeFailure("decision review did not verify the rendered preview");
            }
        }
        else
        {
            bar.Command.Text = "点击 预览";
            await bar.PreviewAsync();
            if (!bar.Ready) throw new PracticeFailure("Preview button missing");
            if (record)
            {
                await Task.Delay(DesktopBar.PreviewMs);
                if (!bar.Ready || !bar.Confirm.IsVisible) throw new PracticeFailure("Missing visible button review");
            }
            await bar.ConfirmAsync();
        }
        await Task.Delay(400);
        bool actual = await Task.Run(() =>
        {
            if (child.HasExited || !target.Visible) return false;
            var root = AutomationElement.FromHandle(target.Handle);
            if (root.Current.ProcessId != child.Id) return false;
            var title = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "TitleLine"));
            var details = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "Details"));
            return redirect ? title?.Current.Name == (repeat ? "产品设计" : "测试会议") && details?.Current.IsOffscreen != false :
                title?.Current.Name == "项目复盘" && details?.Current.IsOffscreen == false;
        });
        if (!actual) throw new PracticeFailure("Practice rendering mismatch");
        if (!live)
        {
            var result = await Task.Run(() => WindowFrame.Capture(target));
            Directory.CreateDirectory("artifacts/smoke");
            var proof = pause ? "paused-meeting" : repeat ? "final-title" : redirect ? "revised" : "practice";
            File.WriteAllBytes($"artifacts/smoke/{proof}.jpg", result.Jpeg);
        }
        if (film != null) await film.Complete();
        if (bar.IsVisible) bar.Close();
        Mark(redirect ? "PASS / only the revised title appeared in the external editor" :
            "PASS / meeting title and agenda verified in the separate practice application");
    }

    // Six complete cycles in each 40 ms block. The same bed continues
    // through both utterances, the wait for a proposal and the final receipt.
    static byte[] CorrectionBackground()
    {
        var block = new byte[FrameSize];
        for (int i = 0; i < block.Length / 2; i++)
        {
            double tone = .016 * Math.Sqrt(2) * Math.Sin(2 * Math.PI * 150 * i / 16000);
            BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(2 * i), (short)Math.Round(tone * 32768));
        }
        return block;
    }

    static void MixBackground(Span<byte> part, ReadOnlySpan<byte> bed)
    {
        for (int i = 0; i < part.Length; i += 2)
        {
            int mix = BinaryPrimitives.ReadInt16LittleEndian(part[i..]) + BinaryPrimitives.ReadInt16LittleEndian(bed[i..]);
            BinaryPrimitives.WriteInt16LittleEndian(part[i..], (short)Math.Clamp(mix, short.MinValue, short.MaxValue));
        }
    }

    static async Task ExerciseMeeting(Process child, DesktopTarget target, DesktopBar bar, WindowFrame frame,
        byte[][] phrases, bool live, bool moss, bool redirect, bool stopStep, FixtureDecider? decisions, MeetingFilm? film, bool direct, bool pause, bool ambient)
    {
        Mark(!live ? "offline fixture" : moss ? "MOSS synthetic voice" : "Qwen synthetic voice");
        using var trial = moss ? new MossTrial(Mark) : null;
        using var client = live && !moss ? new DashScopeWire() : null;
        var repeat = phrases.Length == 3;
        bool handsFreeCorrection = redirect && direct;
        if (handsFreeCorrection)
            Mark(ambient ? "hands-free correction, continuous 150 Hz background at -35.9 dBFS RMS" :
                "hands-free correction, quiet control");
        using var deadline = moss ? null : new CancellationTokenSource(
            TimeSpan.FromSeconds(!live || repeat ? 25 : decisions != null ? 20 : 14));
        var limit = trial?.Token ?? deadline!.Token;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit);
        using var hardStop = limit.Register(() => client?.Dispose());
        if (trial != null) await trial.Open(correction: redirect, dual: decisions != null, repeat: repeat);
        if (client != null)
        {
            Mark("checking Qwen connection configuration");
            await ConnectForTest(client, limit);
        }

        var mock = live ? null : new MeetingWire();
        var qwen = moss ? null : new SessionWire(client == null ? mock! : client, Mark);
        var trace = new PracticeTrace(qwen, Mark);
        if (pause) Mark("meeting pause, 280 ms of inserted silence after 2040 ms");
        var study = moss ? Environment.GetEnvironmentVariable("GROUNDFLY_FIXTURE_STUDY") switch
        {
            null or "" or "shipping" => default(MossStudy),
            "concise" => new(Concise:true),
            "normal" => new(Concise:true, Normal:true),
            "sync" => new(Concise:true, Sync:true),
            _ => throw new PracticeFailure("unknown MOSS test profile")
        } : default;
        if (moss) Mark($"MOSS study concise={study.Concise} normal={study.Normal} sync={study.Sync}");
        IRealtimeWire wire = trial != null ? trial.Socket : qwen!;
        int started = 0, seen = 0, verified = 0, confirmations = 0, revoked = 0;
        bool early = false;
        long revisedAt = 0, stoppedAt = 0, speechEnd = 0, previewAt = 0;
        long cueEnd = -1, cueStart = -1;
        long revokedAt = -1, firstSignalAt = -1;
        if (redirect) bar.PreviewRevoked += () =>
        {
            if (revisedAt > 0 && seen == revoked + 1 && revokedAt < 0)
            {
                revokedAt = Clock.ElapsedMilliseconds;
                if (handsFreeCorrection) Mark($"server speech starts seen by revocation {qwen!.SpeechStarts}");
            }
        };
        if (live && !redirect) bar.CueChanged += state =>
        {
            if (state is CuePhase.Removed or CuePhase.HandedOff)
            {
                cueEnd = Clock.ElapsedMilliseconds;
                if (state == CuePhase.HandedOff) Mark("same marker retained across fresh UIA lookup");
                if (cueStart >= 0) Mark($"title cue lifetime {cueEnd-cueStart} ms");
                cueStart = -1;
            }
            if (state == CuePhase.Visible)
            {
                if (bar.CurrentCommand?.Value == "会议主题") cueStart = Clock.ElapsedMilliseconds;
                Mark($"cue {state}, title target {bar.CurrentCommand?.Value == "会议主题"}");
            }
            else Mark($"cue {state}");
        };
        async IAsyncEnumerable<byte[]> Mic([EnumeratorCancellation] CancellationToken token = default)
        {
            var blank = ambient ? CorrectionBackground() : new byte[FrameSize];
            // Both live providers consume exactly the same 40 ms PCM blocks
            // against one clock. Dispatcher jitter must not stretch the clip.
            long next = Clock.ElapsedMilliseconds;
            async Task Pace()
            {
                if (!live) { await Task.Delay(8, token); return; }
                next += 40;
                long remaining = next - Clock.ElapsedMilliseconds;
                if (remaining > 0) await Task.Delay((int)remaining, token);
                token.ThrowIfCancellationRequested();
            }
            for (int i = 0; i < (handsFreeCorrection ? 25 : 5); i++) { yield return blank; await Pace(); }
            for (int index = 0; index < phrases.Length; index++)
            {
                var pcm = phrases[index];
                bool correction = index > 0;
                if (correction)
                {
                    // Each correction must interrupt a different visible proposal.
                    while (seen < index || revoked < index - 1 || (repeat && !bar.Ready) ||
                        (stopStep && trace.Receipts.Count == 0))
                    {
                        yield return blank;
                        await Pace();
                    }
                    if (!stopStep)
                    {
                        stoppedAt = 0;
                        firstSignalAt = revokedAt = -1;
                        revisedAt = Clock.ElapsedMilliseconds;
                    }
                }
                next = Clock.ElapsedMilliseconds;
                speechEnd = next + (pcm.Length + 31) / 32; // unpadded 16 kHz mono duration
                started++;
                film?.Speech();
                Mark(correction ? "begin revised spoken title" : "begin synthetic meeting request");
                for (int offset = 0; offset < pcm.Length; offset += FrameSize)
                {
                    var part = new byte[FrameSize];
                    Array.Copy(pcm, offset, part, 0, Math.Min(FrameSize, pcm.Length - offset));
                    // Measure the leading quiet part separately. The full-clip
                    // metric is still recorded unconditionally for comparison.
                    if (correction && !stopStep && firstSignalAt < 0)
                    {
                        double energy = 0;
                        for (int j = 0; j < part.Length; j += 2)
                        {
                            double sample = BitConverter.ToInt16(part, j) / 32768d;
                            energy += sample * sample;
                        }
                        if (energy >= .012 * .012 * (part.Length / 2))
                            firstSignalAt = Clock.ElapsedMilliseconds;
                    }
                    // Timestamp the clean source before mixing so the background
                    // never counts as the beginning of a spoken correction.
                    if (ambient) MixBackground(part, blank);
                    yield return part;
                    if (mock != null && offset == FrameSize * 4)
                    {
                        // Withhold the fake server event until the local detector
                        // has had the chance to revoke this exact pending edit.
                        if (handsFreeCorrection && correction)
                        {
                            for (int i = 0; i < 20 && revokedAt < 0; i++) await Task.Delay(5, token);
                            if (firstSignalAt < revisedAt || revokedAt < firstSignalAt)
                                throw new PracticeFailure("local correction did not preempt the server event");
                            Mark("local correction verified before mock speech start");
                        }
                        mock.Start(index, !redirect);
                    }
                    if (bar.ShowingCue && !early && (!live ||
                        cueStart >= 0 && Clock.ElapsedMilliseconds - cueStart >= 150 && Clock.ElapsedMilliseconds < speechEnd))
                    {
                        if (bar.EntryPanel.IsVisible || !bar.LivePanel.IsVisible || !bar.HasVirtualPointer ||
                            bar.Confirm.IsVisible || bar.Voice.IsChecked != true || bar.LiveState.Text != "正在听" ||
                            seen != 0 || bar.Ready || bar.CurrentCommand?.Action != DesktopAction.Point)
                            throw new PracticeFailure("unexpected early cue state");
                        if (bar.CurrentCommand.Value == "会议主题")
                        {
                            early = true;
                            Mark(live ? $"read-only title cue {speechEnd - cueStart} ms before speech end (held 150 ms)" :
                                "read-only title cue during offline replay");
                        }
                    }
                    await Pace();
                }
                Mark("finished synthetic meeting request");
                for (int i = 0; i < 4; i++) { yield return blank; await Pace(); }
                mock?.Finish(redirect, index);
            }
            while (true) { yield return blank; await Pace(); }
        }

        // Each validated preview belongs to its original utterance, even
        // when the replacement clip has already moved the audio clock on.
        var observed = new ConcurrentDictionary<DesktopMatch,(int Step, long End)>(ReferenceEqualityComparer.Instance);
        int ready = 0, claimsSeen = 0;
        var frames = new ConcurrentQueue<FrameTiming>();
        var dispatchTimes = new ConcurrentDictionary<int,long>();
        void ReportFrame(string stage, int step, long at)
        {
            // Latest successful local send at this instant. Neither provider
            // exposes which image was actually used for this model response.
            var f = frames.LastOrDefault(x => x.SendCompleted <= at);
            if (f.Sequence == 0) { Mark($"no completed frame reported at {stage} {step}"); return; }
            var age = Stopwatch.GetElapsedTime(f.CaptureStarted,at).TotalMilliseconds;
            Mark(FormattableString.Invariant($"latest sent frame {f.Sequence} at {stage} {step}, local age {age:F1} ms, capture {f.CaptureDuration.TotalMilliseconds:F1} ms, encode {f.EncodeDuration.TotalMilliseconds:F1} ms, queued {f.QueueDuration.TotalMilliseconds:F1} ms, send {f.UploadDuration.TotalMilliseconds:F1} ms"));
        }
        void Available(DesktopMatch match)
        {
            long at = Clock.ElapsedMilliseconds;
            if (!observed.TryGetValue(match, out var preview)) return;
            ready++;
            Mark($"confirmation available {preview.Step}, speech end to ready {at - preview.End} ms");
        }
        void Claimed(DesktopMatch match)
        {
            if (!observed.TryGetValue(match, out var preview)) return;
            dispatchTimes[preview.Step] = Stopwatch.GetTimestamp();
            RecordClaim(preview.Step, preview.End);
            Interlocked.Increment(ref claimsSeen);
        }

        PracticeFailure? wrong = null;
        void Observe(DesktopMatch match)
        {
            if (pause && live && (Clock.ElapsedMilliseconds < speechEnd ||
                qwen is not { SpeechStarts:1, SpeechCommits:1 }))
                throw wrong = new PracticeFailure("premature or split meeting request");
            if (child.HasExited || !target.Visible || target.Pid != child.Id || match.Frame != frame.Bounds ||
                (redirect && started != seen + 1) ||
                !(seen == 0 && match.Method == Mechanism.Fill && match.Command.Value == "项目复盘" ||
                  redirect && seen == revoked && seen < phrases.Length && verified == 0 && match.Method == Mechanism.Fill &&
                    (seen == 1 && match.Command.Value == "测试会议" || seen == 2 && match.Command.Value == "产品设计") ||
                  seen == 1 && !redirect && match.Method == Mechanism.Toggle && match.Command.Value == "显示议程" &&
                  match.Checked == ToggleState.Off))
                throw wrong = new PracticeFailure("unexpected practice proposal or target");
            long observedAt = Stopwatch.GetTimestamp();
            previewAt = Clock.ElapsedMilliseconds;
            if (live && seen == 0 && cueEnd >= 0) Mark($"cue transition to first preview {previewAt - cueEnd} ms");
            seen++;
            if (live)
            {
                observed[match] = (seen, speechEnd);
                Mark($"preview {seen}, speech end to preview {previewAt - speechEnd} ms");
            }
            else Mark($"visible preview {seen}, foreground {bar.FocusOwner()}");
            ReportFrame("preview", seen, observedAt);
        }
        void Verify(Applied result)
        {
            if (redirect && (seen != phrases.Length || revoked != seen - 1))
                throw wrong = new PracticeFailure("superseded edit was dispatched");
            if (result.Outcome != Outcome.Done) throw wrong = new PracticeFailure("edit readback failed");
            verified++;
            if (live)
            {
                long at = Clock.ElapsedMilliseconds;
                Mark($"edit readback {verified}, preview to edit {at - previewAt} ms, speech end to edit {at - speechEnd} ms");
            }
            else Mark($"verified practice edit {verified}, foreground {bar.FocusOwner()}");
            if (dispatchTimes.TryGetValue(seen, out long sentAt)) ReportFrame("dispatch", seen, sentAt);
        }
        // Compare both providers with the same Ask policy and fixed dwell.
        // The standalone Qwen regression continues to exercise Preview mode.
        const int comparisonDwellMs = 850; // Keep historical provider comparisons reproducible.
        bool paired = live && !direct && Environment.GetEnvironmentVariable("GITHUB_WORKFLOW") == "Groundfly model comparison";
        if (direct) Mark($"direct meeting, {DesktopBar.PreviewMs} ms preview, no decision review");
        if (paired) Mark($"per-step confirmation, minimum preview {comparisonDwellMs} ms");
        if (live)
        {
            bar.ConfirmationAvailable += Available;
            bar.DispatchStarted += Claimed;
        }
        QwenVad? detection = client == null ? null :
            Environment.GetEnvironmentVariable("GROUNDFLY_FIXTURE_VAD") switch
            {
                null or "" or "shipping" => null,
                "semantic" => QwenVad.Semantic,
                "semantic_ec" when client.QwenModel == DashScopeWire.DefaultModel => QwenVad.SemanticEc,
                "server" => QwenVad.Server,
                _ => throw new PracticeFailure("unsupported detection profile")
            };
        var session = bar.RunDesktopSessionAsync(wire, Mic(), frame, !stopStep && !paired && !repeat, stop.Token, Observe, Verify,
            subtitles: !redirect, decider: decisions, trace: moss ? trace.Moss : null,
            mossFactory: (transport,log) => new MossTurn(transport,log) { Study=study }, frameSent:frames.Enqueue,
            replyCompleted:trace.Reply, detection:detection);
        try
        {
            while (!session.IsCompleted && !limit.IsCancellationRequested && wrong == null)
            {
                if (stopStep && seen == 1 && revisedAt == 0 && bar.Ready && bar.CanSkip)
                {
                    revisedAt = Clock.ElapsedMilliseconds;
                    bar.CancelLivePlan();
                    if (bar.Ready || bar.Highlighted || !bar.LivePanel.IsVisible || !bar.IsActive)
                        throw new PracticeFailure("cancel step failed to preserve the session");
                    Mark("user cancelled the pending plan with the microphone still on");
                }
                if (redirect && stoppedAt == 0 && revisedAt > 0 && !bar.Highlighted)
                {
                    stoppedAt = Clock.ElapsedMilliseconds;
                    Mark($"old field preview revoked after {stoppedAt - revisedAt} ms");
                    if (revokedAt < revisedAt || revokedAt > stoppedAt) throw new PracticeFailure("missing local revocation");
                    Mark($"dispatch revoked {revokedAt-revisedAt} ms from correction start");
                    if (firstSignalAt >= revisedAt)
                        Mark($"dispatch revoked {revokedAt-firstSignalAt} ms from first audible PCM block");
                    if (verified != 0 || !await Task.Run(() => TitleStillBlank(target)).WaitAsync(limit))
                        throw new PracticeFailure("superseded title changed the field");
                    if (!stopStep && stoppedAt <= revisedAt) throw new PracticeFailure("invalid interruption timing");
                    revoked++;
                    Mark("blank field verified after interruption");
                }
                if (trace.Finished(phrases.Length)) break;
                if (bar.Ready && seen > 0 && verified < seen && (!redirect || seen == phrases.Length && revoked == seen - 1) &&
                    (!paired || Clock.ElapsedMilliseconds - previewAt >= comparisonDwellMs))
                {
                    if (handsFreeCorrection || (!paired && !redirect && !moss && decisions == null))
                        throw new PracticeFailure("unexpected manual step in a direct meeting");
                    if (!bar.Confirm.IsVisible || bar.Heard.Text.Length != 0)
                        throw new PracticeFailure("A visible confirmation must replace any live caption");
                    Mark($"test approved the reviewed practice control {++confirmations}");
                    await bar.ConfirmAsync();
                }
                await Task.Delay(20);
            }
            if (wrong != null) throw wrong;
            if (session.IsCompleted && !limit.IsCancellationRequested) await session;
        }
        finally
        {
            stop.Cancel();
            try { await session; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally
            {
                // The separate Preview-button exercise has no speech origin.
                bar.ConfirmationAvailable -= Available;
                bar.DispatchStarted -= Claimed;
                Mark($"verified edits {verified}, approvals {confirmations}, frames {trace.Frames}, receipts {trace.Receipts.Count}");
            }
        }
        if (limit.IsCancellationRequested) Mark("session time limit reached");
        // Two server commits may yield only one response. Surface the split
        // even when the client correctly refused to bind it to either turn.
        if (pause && qwen is ({ SpeechStarts: > 1 } or { SpeechCommits: > 1 }))
            throw new PracticeFailure("premature or split meeting request");
        trace.Check(phrases.Length - 1);
        if (pause)
        {
            if (qwen is not { SpeechStarts:1, SpeechCommits:1 } || trace.Receipts.Count != 1)
                throw new PracticeFailure("missing complete meeting request");
            Mark("meeting pause verified, one speech start, one commit, one receipt");
        }
        limit.ThrowIfCancellationRequested();
        if (bar.LivePanel.IsVisible || !bar.EntryPanel.IsVisible || bar.Voice.IsChecked != false)
            throw new PracticeFailure("session did not restore text entry");
        if ((paired || repeat) && confirmations != (redirect ? 1 : 2)) throw new PracticeFailure("unexpected confirmation count");
        if (direct && (confirmations != 0 || ready != 0 || live && claimsSeen != verified))
            throw new PracticeFailure("expected only direct edits without confirmation");
        if (handsFreeCorrection)
        {
            if (qwen is not { SpeechStarts:2, SpeechCommits:2 } || firstSignalAt < revisedAt || revokedAt < firstSignalAt)
                throw new PracticeFailure("missing or split hands-free correction");
            Mark("two spoken requests, one revoked preview, one automatic edit");
        }
        if (paired && (ready < confirmations || claimsSeen != verified))
            throw new PracticeFailure("missing confirmation or dispatch timing");
        if (!redirect && !live && !early) throw new PracticeFailure("missing early hint");
        if (!redirect) Mark($"captions observed {trace.Caption}, early read-only title cue {early}");
        if (seen != (redirect ? phrases.Length : 2) || verified != (redirect ? 1 : 2))
            throw new PracticeFailure("unexpected preview or verified edit count");
        if (revoked != phrases.Length - 1) throw new PracticeFailure("not all superseded previews were revoked");
        if (repeat) Mark("two separate previews revoked before the only approved edit");
    }

    static bool TitleStillBlank(DesktopTarget target)
    {
        if (!target.Visible) return false;
        var root = AutomationElement.FromHandle(target.Handle);
        if (root.Current.ProcessId != target.Pid) return false;
        var edit = root.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
        return edit != null && edit.Current.ProcessId == target.Pid && !edit.Current.IsPassword &&
            edit.Current.Name == "会议主题" && edit.TryGetCurrentPattern(ValuePattern.Pattern, out var value) &&
            ((ValuePattern)value).Current.Value.Length == 0;
    }
}

sealed class MeetingWire : IRealtimeWire
{
    readonly Channel<string> queue = Channel.CreateUnbounded<string>();
    public MeetingWire() => Emit(new { type = "session.created" });
    void Emit(object value) => queue.Writer.TryWrite(JsonSerializer.Serialize(value));
    static string Turn(int index) => $"turn-{index}";
    public void Start(int index, bool captions)
    {
        Emit(new { type = "input_audio_buffer.speech_started", item_id = Turn(index) });
        if (captions) Emit(new { type = "conversation.item.input_audio_transcription.delta",
            item_id = Turn(index), text = "请在会议主题，", stash = "" });
    }
    public void Finish(bool redirect, int index)
    {
        var turn = Turn(index);
        var id = "plan-" + turn;
        var call = "call-" + turn;
        Emit(new { type = "input_audio_buffer.speech_stopped", item_id = turn });
        Emit(new { type = "input_audio_buffer.committed", item_id = turn });
        if (!redirect) Emit(new { type = "conversation.item.input_audio_transcription.completed",
            item_id = turn, transcript = "在会议主题里输入项目复盘，然后勾选显示议程。" });
        Emit(new { type = "response.created", response = new { id } });
        var title = index switch { 0 => "项目复盘", 1 => "测试会议", _ => "产品设计" };
        string args = !redirect ? """{"steps":[{"action":"type","value":"项目复盘","target":"会议主题","x":900,"y":960},{"action":"check","value":"显示议程","x":110,"y":320}]}"""
            : JsonSerializer.Serialize(new { steps = new[] { new { action = "type", value = title, target = "会议主题" } } });
        Emit(new { type = "response.function_call_arguments.done", response_id = id, call_id = call, name = "propose_steps", arguments = args });
        var output = new { type = "function_call", status = "completed", name = "propose_steps", arguments = args, call_id = call };
        Emit(new { type = "response.done", response = new { id, status = "completed", output = new[] { output } } });
    }

    public Task SendAsync(string json, CancellationToken token)
    {
        using var doc = JsonDocument.Parse(json);
        switch (doc.RootElement.GetProperty("type").GetString())
        {
            case "session.update": Emit(new { type = "session.updated" }); break;
            case "response.create":
                Emit(new { type = "response.created", response = new { id = "summary" } });
                Emit(new { type = "response.done", response = new { id = "summary", status = "completed", output = Array.Empty<object>() } });
                break;
        }
        return Task.CompletedTask;
    }

    public Task<string> ReceiveAsync(CancellationToken token) => queue.Reader.ReadAsync(token).AsTask();
}
