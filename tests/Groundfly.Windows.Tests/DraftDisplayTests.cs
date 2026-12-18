using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Input;
using Groundfly.Core;
using Groundfly.Windows;

// Replay real argument event shapes while the only observed window is the
// isolated editor fixture. Do not supply a final response or request a write.
static class DraftDisplayTests
{
    sealed class Wire : IRealtimeWire
    {
        readonly Channel<string> events = Channel.CreateUnbounded<string>();
        internal void Emit(object data) => events.Writer.TryWrite(JsonSerializer.Serialize(data));
        internal bool Image;
        internal int Receipts;

        public Task SendAsync(string json,CancellationToken ct)
        {
            using var packet=JsonDocument.Parse(json);
            switch (packet.RootElement.GetProperty("type").GetString())
            {
                case "session.update": Emit(new { type="session.updated" }); break;
                case "input_image_buffer.append": Image=true; break;
                case "conversation.item.create": Receipts++; break;
            }
            return Task.CompletedTask;
        }

        public Task<string> ReceiveAsync(CancellationToken ct) => events.Reader.ReadAsync(ct).AsTask();
    }

    internal static async Task Run(DesktopTarget target,CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct=stop.Token;
        var wire=new Wire();
        var bar=new DesktopBar(target);
        var claims=0;
        bar.DispatchStarted+=_=>claims++;
        Task run=Task.CompletedTask;
        async Task Until(Func<bool> ready)
        {
            while (!ready() && !run.IsCompleted) await Task.Delay(20,ct);
            if (run.IsCompleted) { await run; throw new InvalidOperationException("Draft replay ended early"); }
        }
        void Fragment(string delta) => wire.Emit(new { type="response.function_call_arguments.delta",
            response_id="r",call_id="c",item_id="i",output_index=0,delta });
        try
        {
            bar.Show();
            await FixtureFocus.AcquireAsync(bar,ct);
            // A window-scoped session requires the bar to retain foreground
            // and the editor to match the exact post-activation client area.
            var frame=await Task.Run(()=>WindowFrame.Capture(target),ct);
            if (!frame.IsClientCurrent(target) || !bar.IsActive || bar.FocusOwner()!="bar")
                throw new InvalidOperationException("Draft fixture changed before starting the session");
            stop.CancelAfter(TimeSpan.FromSeconds(10));
            wire.Emit(new { type="session.created" });
            run=bar.RunDesktopSessionAsync(wire,new FakeWire("desktop").Audio(),frame,true,ct,
                subtitles:true,scopedSource:_=>Task.FromResult(frame.Jpeg));
            await Until(()=>wire.Image);
            wire.Emit(new { type="input_audio_buffer.speech_started",item_id="u" });
            wire.Emit(new { type="conversation.item.input_audio_transcription.delta",item_id="u",text="原话",stash="" });
            wire.Emit(new { type="input_audio_buffer.speech_stopped",item_id="u" });
            wire.Emit(new { type="input_audio_buffer.committed",item_id="u" });
            wire.Emit(new { type="response.created",response=new { id="r" } });
            await Until(()=>bar.Heard.Text=="原话" && bar.CanSkip);
            var focus=Keyboard.FocusedElement;
            Fragment("""{"steps":[{"action":"type","target":"会议记录","value":"项目""");
            await Until(()=>bar.ShowingDraft && bar.LiveState.Text.Contains("项目"));
            Fragment("计划");
            await Until(()=>bar.LiveState.Text.Contains("项目计划"));
            if (bar.Heard.Text!="原话" || Keyboard.FocusedElement!=focus || !bar.IsActive || bar.FocusOwner()!="bar" ||
                bar.CurrentMatch!=null || bar.Ready || claims!=0 || wire.Receipts!=0)
                throw new InvalidOperationException("The draft displaced a caption, focus or actual review");
            bar.CancelLivePlan();
            Fragment("不应重现\"}]}");
            await Task.Delay(150,ct);
            if (run.IsCompleted || !bar.IsActive || bar.FocusOwner()!="bar" ||
                bar.ShowingDraft || bar.LiveState.Text.Contains("项目") || claims!=0 || wire.Receipts!=0)
                throw new InvalidOperationException("A cancelled draft was retained or dispatched");
            Console.WriteLine("PASS / WPF draft follows Qwen fragments, keeps focus and caption, F8 clears without a write");
        }
        finally
        {
            stop.Cancel();
            try { await run; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally { if (bar.IsVisible) bar.Close(); }
        }
    }
}
