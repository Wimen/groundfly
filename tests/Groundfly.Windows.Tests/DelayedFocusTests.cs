using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Groundfly.Windows;

internal static partial class DesktopFollowTests
{
    [DllImport("user32.dll", EntryPoint="SendMessageW")]
    static extern nint SendSkipMessage(nint hwnd, uint message, nint id, nint data);

    // The hosted desktop is already focused on an empty Notepad document.
    // Deliver WM_HOTKEY to our own WPF bar, without injecting a global key.
    static async Task SkipDelayedInForeground(DesktopBar bar, DesktopTarget note, DesktopTarget meeting)
    {
        if (Native.GetForegroundWindow()!=note.Handle || bar.CurrentTarget.Handle!=note.Handle ||
            !DesktopScreen.Exclude(bar)) throw new InvalidOperationException("Expected Notepad before delayed speech");
        var frame = await Task.Run(DesktopScreen.Capture);
        var replay = new Replay();
        var wire = new SessionWire(replay, _ => { });
        int previews = 0, writes = 0;
        bool captured = false;
        async IAsyncEnumerable<byte[]> TwoSounds([EnumeratorCancellation] CancellationToken ct = default)
        {
            var quiet = new byte[1280];
            var sound = new byte[1280];
            for (int index=0; index<640; index++)
                BinaryPrimitives.WriteInt16LittleEndian(sound.AsSpan(2*index), (short)(index%2==0 ? 6000 : -6000));
            for (int block=0; block<26; block++)
            {
                yield return block is 5 or 6 or 24 or 25 ? sound : quiet;
                await Task.Delay(40,ct);
            }
            captured = true;
            while (true) { yield return quiet; await Task.Delay(40,ct); }
        }

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var session = bar.RunDesktopSessionAsync(wire,TwoSounds(),frame,true,stop.Token,_ => previews++,_ => writes++);
        try
        {
            while ((!captured || wire.Images==0) && !session.IsCompleted) await Task.Delay(15,stop.Token);
            if (session.IsCompleted || !bar.CanSkip || bar.IsActive || Native.GetForegroundWindow()!=note.Handle)
                throw new InvalidOperationException("No pre-VAD F8 window over Notepad");
            SendSkipMessage(new WindowInteropHelper(bar).Handle,0x0312,0x4754,0x77 << 16);
            if (bar.CanSkip || !bar.Hint.Text.Contains("已停止"))
                throw new InvalidOperationException("The bar did not handle its F8 message");

            replay.DelayedEdit(0,200);
            replay.DelayedEdit(1,960);
            while (wire.Responses<2 && !session.IsCompleted) await Task.Delay(15,stop.Token);
            // Let a wrong proposal outlive the entire automatic preview.
            await Task.Delay(DesktopBar.PreviewMs+250,stop.Token);
            if (session.IsCompleted) await session;
            if (session.IsCompleted || wire.SpeechStarts!=2 || wire.SpeechCommits!=2 ||
                wire.Responses!=2 || previews!=0 || writes!=0 || bar.Highlighted ||
                wire.Outcomes.Count!=0 || replay.Receipts.Count!=0 || bar.IsActive ||
                Native.GetForegroundWindow()!=note.Handle ||
                !await Task.Run(() => Read(note)=="" && Read(meeting)=="测试会议"))
                throw new InvalidOperationException("An F8-cancelled start revived or changed an editor");
            Console.WriteLine("PASS / WPF F8 before two delayed starts, zero previews or receipts, blank Notepad kept focus");
        }
        finally
        {
            stop.Cancel();
            try { await session; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
}
