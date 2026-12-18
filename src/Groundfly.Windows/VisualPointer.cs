using System.Runtime.InteropServices;
using Groundfly.Core;

namespace Groundfly.Windows;

// This is only the transport for an already bound canvas point. Never accept
// raw OS coordinates or mouse flags from a model. No focus or cursor recovery.
internal static class VisualPointer
{
    const uint AbsoluteMove = 0x8000 | 0x4000 | 0x0001; // ABSOLUTE | VIRTUALDESK | MOVE
    const uint Down = 0x0002, Up = 0x0004;
    static readonly int[] ExcludedKeys = [1,2,4,5,6,0x10,0x11,0x12,0x5b,0x5c];

    // The published Windows host is 64 bit. The type field and MOUSEINPUT
    // share the native INPUT layout, including the alignment before dwExtraInfo.
    [StructLayout(LayoutKind.Explicit,Size=40)]
    internal struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public int X;
        [FieldOffset(12)] public int Y;
        [FieldOffset(20)] public uint Flags;
    }

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll",SetLastError=true)] static extern uint SendInput(uint count,Input[] batch,int size);

    // SendInput maps the whole virtual desktop to 65536 bins per axis.
    // Aim at the middle of this physical pixel, including on negative monitors.
    internal static int Absolute(int pixel,int origin,int size)
    {
        long offset=(long)pixel-origin;
        if (size is < 1 or > 16384 || offset<0 || offset>=size)
            throw new ArgumentOutOfRangeException(nameof(pixel));
        return (int)((offset*2+1)*32768/size);
    }

    internal static Applied Send(int x,int y,DesktopDispatch.Ticket ticket,Func<bool> current) =>
        Deliver(x,y,ticket,current,static key=>GetAsyncKeyState(key)<0,
            static batch=>SendInput((uint)batch.Length,batch,Marshal.SizeOf<Input>()));

    // Test seam: the sender is injected per operation, never process-wide.
    internal static Applied Deliver(int x,int y,DesktopDispatch.Ticket ticket,Func<bool> current,
        Func<int,bool> held,Func<Input[],uint> send)
    {
        if (!Environment.Is64BitProcess || x is < 0 or > 65535 || y is < 0 or > 65535)
            throw new InvalidOperationException();
        Input[] batch=[new() { X=x,Y=y,Flags=AbsoluteMove },new() { Flags=Down },new() { Flags=Up }];
        bool Ready() => current() && !ExcludedKeys.Any(held) && ticket.InputCurrent && !ticket.Token.IsCancellationRequested;
        if (!Ready()) throw new DesktopDispatch.InputChanged();
        ticket.Claim();
        // A claim callback may have revoked this ticket or yielded to the user.
        // Do one last native check before the single atomic input batch.
        if (!Ready()) return new(Outcome.Unverified,"输入状态已变化，未点击。");
        static Applied Warning() => new(Outcome.Unverified,"请检查鼠标左键状态，后续操作已停止。");
        uint accepted;
        try { accepted=send(batch); }
        catch (Exception) { return Warning(); }
        if (accepted==3) return new(Outcome.Unverified,"已发送点击，正在核对画面。") { CanReview=true };
        if (accepted>3) return Warning();
        if (accepted==2)
        {
            // Only this prefix includes an unpaired down. Cancellation must
            // not skip cleanup. Never replay the click or move the cursor back.
            try { if (send([new() { Flags=Up }])!=1) return Warning(); }
            catch (Exception) { return Warning(); }
        }
        return new(Outcome.Unverified,accepted<2 ? "未能点击，已停止操作。" : "点击未完整送达，请核对当前画面。");
    }
}
