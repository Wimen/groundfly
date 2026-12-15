using Groundfly.Core;

static class VoiceTests
{
    public static async Task Run(Action<bool,string> check)
    {
        check(QwenTurn.DecodeDesktop("""{"action":"click","value":"Preview"}""") ==
            new DesktopCommand(DesktopAction.Click, "Preview"), "desktop preview decoded");
        foreach (var invalid in new[] { "{}", FakeWire.Ok, """{"action":"run","value":"x"}""",
            """{"action":"type","value":"hi","key":"Enter"}""", """{"action":"click","value":"a","value":"b"}""" })
            check(QwenTurn.DecodeDesktop(invalid) == null, "reject invalid desktop preview");
        check(QwenTurn.Decode(FakeWire.Ok)?.Targets.SequenceEqual([Target.Bar, Target.Right]) == true, "strict Qwen goal decoder");
        check(QwenTurn.Decode("""{"mode":"point","color":"blue"}""")?.Mode == Mode.Point, "voice preview only");
        foreach (string bad in new[] { "{", "[]", """{"mode":"apply"}""", """{"mode":"apply","kind":"other"}""",
            """{"mode":"apply","kind":"bar","key":"enter"}""", """{"mode":"apply","kind":"bar","kind":"line"}""" })
            check(QwenTurn.Decode(bad) == null, "reject invalid tool arguments");
        check(DashScopeWire.Endpoint().AbsoluteUri ==
            "wss://dashscope.aliyuncs.com/api-ws/v1/realtime?model=qwen3.8-omni-flash-realtime", "API key only, Beijing default");
        check(DashScopeWire.Endpoint("sg").AbsoluteUri ==
            "wss://dashscope-intl.aliyuncs.com/api-ws/v1/realtime?model=qwen3.8-omni-flash-realtime", "Singapore endpoint");
        check(DashScopeWire.Endpoint(model: DashScopeWire.EarlierModel).Query == "?model=qwen3.5-omni-flash-realtime",
            "explicit older model on regional endpoint");
        foreach (var value in new[] { "", "x@bad", "a.b", "example/path", "x?model=bad", "x#bad" })
        {
            try { DashScopeWire.Endpoint(value); throw new Exception("Unsafe endpoint"); }
            catch (ArgumentException) { check(true, "reject invalid region"); }
            try { DashScopeWire.Endpoint(model: value); throw new Exception("Unsafe model"); }
            catch (ArgumentException) { check(true, "reject invalid model"); }
        }
        foreach (string invalid in new[] { "", " ", "fixture\r\ninvalid" })
        {
            using var client = new DashScopeWire();
            try { await client.ConnectAsync(invalid, CancellationToken.None); throw new Exception("Unsafe key"); }
            catch (ArgumentException) { check(true, "reject malformed key before connecting"); }
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        foreach (var scenario in new[] { "ok", "stale", "changed", "duplicate", "aborted", "unknown", "cancel", "repeat", "disconnect" })
        {
            var wire = new FakeWire(scenario);
            using var turn = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            int applied = 0;
            try
            {
                var result = await new QwenTurn(wire).ListenAsync(wire.Audio(), [255,216,255,217],
                    _ => { if (scenario == "cancel" && wire.Sent.Count > 1) turn.Cancel(); },
                    (goal, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (!wire.Closed || !goal.Targets.SequenceEqual([Target.Bar, Target.Right]))
                            throw new Exception("Bad goal or mic still open");
                        applied++;
                        return Task.FromResult(Outcome.Done);
                    }, turn.Token);
                check(scenario == "ok" ? result == Outcome.Done && applied == 1 :
                    scenario is not ("cancel" or "repeat" or "disconnect") && result == null && applied == 0, "mock turn: " + scenario);
            }
            catch (InvalidDataException) when (scenario is "repeat" or "disconnect")
            {
                check(applied == 1, "no duplicate effects after " + scenario);
            }
            catch (OperationCanceledException) when (scenario == "cancel" && !timeout.IsCancellationRequested)
            {
                check(true, "cancel while streaming");
            }
            check(wire.Closed, "mic closed: " + scenario);
            if (scenario == "ok")
                check(wire.Sent.SequenceEqual(["session.update", "input_audio_buffer.append", "input_image_buffer.append", "conversation.item.create", "response.create"]),
                    "VAD: PCM before JPEG, only one explicit continuation after tool output");
        }
    }
}
