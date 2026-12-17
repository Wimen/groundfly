using System.Runtime.InteropServices;
using System.Windows;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// The only mouse-write path. It accepts a verified empty intersection on a
// specific local-play page and never a pixel from model output.
internal static class BoardMove
{
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct MouseInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public int X;
        [FieldOffset(12)] public int Y;
        [FieldOffset(20)] public uint Flags;
    }
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(WindowNavigation.Point point);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, MouseInput[] inputs, int size);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int metric);

    internal static (int X,int Y) Absolute(Point center, int left,int top,int width,int height)
    {
        if (width is < 1 or > 32768 || height is < 1 or > 32768 ||
            center.X < left || center.X >= left+width || center.Y < top || center.Y >= top+height)
            throw new InvalidOperationException("Intersection is outside virtual screen");
        return ((int)Math.Floor((center.X-left+.5)*65536d/width),
                (int)Math.Floor((center.Y-top+.5)*65536d/height));
    }

    static bool Idle() => new[]{1,2,4,5,6,0x10,0x11,0x12,0x5b,0x5c}.All(k => GetAsyncKeyState(k) >= 0);

    internal static Applied Play(DesktopTarget target, DesktopMatch match, nint bar, uint? tick,
        DesktopDispatch.Ticket ticket, bool matchPlay = false)
    {
        if (match.Board is not { } board || match.Method != Mechanism.BoardMove || !Environment.Is64BitProcess ||
            match.Command.Action != DesktopAction.Click || BoardPoint.Parse(match.Command.Value) is not { } cell ||
            cell.Expected(board.Grid) == null || !Idle() || !tick.HasValue || tick != LastInputTick() ||
            GetForegroundWindow() != bar || !InputSurface.Available(target.Handle) ||
            board.Scope != ControlScope.Read(target)) throw new InvalidOperationException("Cannot confirm move");
        var ct = ticket.Token;
        ct.ThrowIfCancellationRequested();
        if (board.Existing && !matchPlay) throw new BoardException("当前棋盘只在本局对弈中可用。");
        BoardPage? Recheck() => board.Existing ? ExistingBoard.Observe(target,ct,true).Board :
            BoardPage.Read(target,ct,matchPlay);
        if (target.Handle != bar && !SetForegroundWindow(target.Handle)) throw new InvalidOperationException("Browser not activated");
        var center = board.Position(cell);
        var pixel = new WindowNavigation.Point { X=(int)center.X, Y=(int)center.Y };
        try
        {
            for (int i = 0; i < 12 && GetForegroundWindow() != target.Handle; i++)
            {
                if (ct.WaitHandle.WaitOne(15)) ct.ThrowIfCancellationRequested();
            }
            // Re-read the tab and every intersection, not just the requested spot.
            if (GetForegroundWindow() != target.Handle || Recheck() != board)
                throw new BoardException("棋局或标签页已变化，没有落子。");
            var (x,y) = Absolute(center,GetSystemMetrics(76),GetSystemMetrics(77),GetSystemMetrics(78),GetSystemMetrics(79));
            const uint move = 1, down = 2, up = 4, absolute = 0x8000, virtualDesk = 0x4000;
            MouseInput[] sequence = [new() { X=x, Y=y, Flags=move|absolute|virtualDesk },
                new() { Flags=down }, new() { Flags=up }];
            if (!Idle() || !InputSurface.Available(target.Handle) || board.Scope != ControlScope.Read(target) ||
                GetAncestor(WindowFromPoint(pixel),2) != target.Handle || GetForegroundWindow() != target.Handle ||
                LastInputTick() != tick) throw new BoardException("检测到接管或遮挡，没有落子。");
            ticket.Claim();
            uint accepted = SendInput(3,sequence,Marshal.SizeOf<MouseInput>());
            if (accepted != 3)
            {
                if (accepted == 2 && SendInput(1,[sequence[2]],Marshal.SizeOf<MouseInput>()) != 1)
                    return new(Outcome.Unverified,"请检查鼠标左键是否松开，操作已停止。");
                return Applied.Unknown;
            }
            tick = LastInputTick();
            for (int attempt=0;attempt<10;attempt++)
            {
                if (ct.WaitHandle.WaitOne(attempt == 0 ? 45 : 75) || GetForegroundWindow() != target.Handle ||
                    tick != LastInputTick()) break;
                try
                {
                    var fresh = BoardPage.ReadGrid(target,board.Scope,ct);
                    if (fresh == board.Grid) continue;
                    if (!cell.Verified(board.Grid,fresh))
                    {
                        // Let animations settle. An inconsistent visible grid
                        // cannot be overruled by a winner label in this sample.
                        if (!matchPlay) break;
                        continue;
                    }
                    if (Recheck() == (board with { Grid = fresh }) &&
                        GetForegroundWindow()==target.Handle && tick==LastInputTick())
                        return new(Outcome.Done, $"已核对 {cell.Cell} 的{(cell.Expected(board.Grid)=='B' ? "黑" : "白")}子")
                            { GestureTick = tick, BoardEvidence = BoardEvidence.Pixels };
                    if (!matchPlay) break;
                }
                catch (BoardException)
                {
                    if (!matchPlay) continue;
                }
                // A modal may obscure the closing stone. Only a matching
                // move list extending the previous position can prove its
                // exact cell in the absence of a readable grid.
                try
                {
                    if (board.Existing)
                    {
                        // A winner banner may hide the last intersection.
                        // Acknowledge the visible result, never an unseen cell.
                        var (page,_)=ExistingBoard.Observe(target,ct,true);
                        if (page.DocumentId!=board.DocumentId || page.Scope!=board.Scope ||
                            page.Viewport!=board.Viewport || GetForegroundWindow()!=target.Handle ||
                            tick!=LastInputTick()) break;
                        if (page.Result==null) continue;
                        if (page.Result!=(cell.Expected(board.Grid)=='W' ? "白方获胜！" : "黑方获胜！")) break;
                        return new(Outcome.Done,"网页已显示对局结果，未核对最后一手的位置。")
                            { GestureTick=tick, BoardEvidence=BoardEvidence.ResultOnly };
                    }
                    if (board.Result(target,ct) is not { Move: { } last } result) continue;
                    if (last.Index!=cell.Index || result.Winner!=cell.Expected(board.Grid) ||
                        GetForegroundWindow()!=target.Handle || tick!=LastInputTick()) break;
                    return new(Outcome.Done,$"已在网页记录中核对 {cell.Cell} 的落子。")
                        { GestureTick=tick, BoardEvidence=BoardEvidence.MoveList };
                }
                catch (BoardException)
                {
                    // The dialog and move list may appear in different frames.
                }
            }
            return new(Outcome.Unverified, "已点击，没能核对新棋子。请查看棋谱，不会重复落子。") { GestureTick = tick };
        }
        finally
        {
            if (target.Handle != bar && !ct.IsCancellationRequested && tick.HasValue && tick == LastInputTick() &&
                GetForegroundWindow() == target.Handle && InputSurface.Available(target.Handle))
                SetForegroundWindow(bar);
        }
    }
}
