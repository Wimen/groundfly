using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    // A game is local. The microphone and the provider are closed before
    // entering this state. Only the original foreground browser is eligible.
    internal bool MatchOpen => MatchStrip.Visibility == Visibility.Visible;
    internal event Action<GomokuPhase,string?>? MatchChanged;
    const int LeaveGameKey = 0x474D;
    nint matchHandle;
    bool matchEscape;

    bool MatchForeground()
    {
        var owner=GetForegroundWindow();
        return target.Visible && (owner==target.Handle || owner==matchHandle);
    }

    void LeaveMatch(object sender, RoutedEventArgs e) => Close();

    nint MatchKey(nint hwnd,int message,nint id,nint data,ref bool handled)
    {
        if (message==0x0312 && id==LeaveGameKey && MatchOpen)
        {
            handled = true;
            Close();
        }
        return 0;
    }

    void EndMatchKeys()
    {
        if (matchHandle==0) return;
        if (matchEscape) UnregisterHotKey(matchHandle,LeaveGameKey);
        HwndSource.FromHwnd(matchHandle)?.RemoveHook(MatchKey);
        matchHandle=0;
    }

    void GameStatus(GomokuPhase phase,string title,string detail,string? cell=null)
    {
        MatchTitle.Text=title;
        MatchDetail.Text=detail;
        MatchChanged?.Invoke(phase,cell);
    }

    internal async Task PlayMatchAsync(GomokuSide side)
    {
        Cancel("");
        if (!IsVisible || !target.Desktop || !BrowserWindow.IsBrowser(target,true))
        {
            Hint.Text="请先在 Edge 或 Chrome 打开 playgomokuonline.com 的双人棋盘。";
            return;
        }
        if (dispatch.Busy || RequireFreshReview)
        {
            Hint.Text="请先核对上一项操作，再重新开始。";
            return;
        }
        var browser=target;
        var host=new WindowInteropHelper(this).Handle;
        var game=new GomokuMatch(side);
        var human=game.Opponent=='B' ? "黑" : "白";
        var mine=game.Mine=='B' ? "黑" : "白";
        using var source=new CancellationTokenSource(TimeSpan.FromMinutes(30));
        request=source;
        var ct=source.Token;
        bool Current() => request==source && IsVisible && browser==target && browser.Visible &&
            (GetForegroundWindow()==browser.Handle || GetForegroundWindow()==host);
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (!Current() || !DesktopScreen.CanInteract()) throw new OperationCanceledException();
        }
        void Finish(char winner,string? cell)
        {
            var won=winner==game.Mine;
            string color=winner=='B' ? "黑棋" : "白棋";
            GameStatus(won ? GomokuPhase.Won : GomokuPhase.Lost,won ? "这局我赢了" : "你赢了！",
                cell==null ? $"{color}获胜 · 对局结束" : $"{color}落在 {cell}，连成五子",cell);
        }
        try
        {
            Check();
            Hint.Text="正在看棋盘…";
            var board=await Task.Run(()=>BoardPage.Read(browser,ct,true),ct).WaitAsync(TimeSpan.FromSeconds(6),ct);
            Check();
            var title=WindowCatalog.TitleStamp(browser);
            if (title==null) throw new BoardException("暂时无法核对棋盘标签页。");
            matchHandle=host;
            HwndSource.FromHwnd(host).AddHook(MatchKey);
            matchEscape=RegisterHotKey(host,LeaveGameKey,0x4000,0x1b);
            ComposerCard.Visibility=Visibility.Collapsed;
            MatchStrip.Visibility=Visibility.Visible;
            lastWrite=null;
            providerTick=null;
            FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
            // Keep the strip off the grid, even with a manually moved dock.
            var corner=board.Position(new BoardPoint(0,0));
            var far=board.Position(new BoardPoint(14,14));
            var cellWidth=(far.X-corner.X)/14d;
            var area=new Rect(corner,far);
            area.Inflate(cellWidth,cellWidth);
            guideBounds=[area];
            anchor=new Point(area.X+area.Width/2,WorkArea(browser.Handle).Top+3);
            if (GetForegroundWindow()!=browser.Handle && !SetForegroundWindow(browser.Handle))
                throw new BoardException("请切回棋盘，再开始对局。");
            for (int attempt=0; attempt<12 && GetForegroundWindow()!=browser.Handle; attempt++)
                await Task.Delay(15,ct);
            if (GetForegroundWindow()!=browser.Handle) throw new BoardException("没有切回棋盘。");
            void OnBoard()
            {
                Check();
                if (GetForegroundWindow()!=browser.Handle || title!=WindowCatalog.TitleStamp(browser))
                    throw new BoardException("已离开棋盘，对局结束。");
            }
            var turn=game.Observe(board.Grid);
            string? played=null;
            while (true)
            {
                OnBoard();
                if (turn.Phase is GomokuPhase.Won or GomokuPhase.Lost)
                {
                    Finish(turn.Phase==GomokuPhase.Won ? game.Mine : game.Opponent,turn.Phase==GomokuPhase.Won ? played : null);
                    return;
                }
                if (turn.Phase==GomokuPhase.Draw)
                {
                    GameStatus(GomokuPhase.Draw,"平局","棋盘已满 · 对局结束");
                    return;
                }
                if (turn.Phase==GomokuPhase.Stopped)
                    throw new BoardException("棋盘变化与回合不符，已停止落子。");
                if (turn.Phase==GomokuPhase.Wait)
                {
                    GameStatus(GomokuPhase.Wait,"轮到你了", played!=null
                        ? $"我下在 {played}，你执{human}" : $"你执{human}，我执{mine} · 直接在棋盘落子",played);
                    int misses=0;
                    while (true)
                    {
                        await Task.Delay(300,ct);
                        OnBoard();
                        IntersectionGrid grid;
                        try
                        {
                            grid=await Task.Run(()=>BoardPage.ReadGrid(browser,board.Scope,ct),ct).WaitAsync(TimeSpan.FromSeconds(3),ct);
                            misses=0;
                        }
                        catch (BoardException)
                        {
                            OnBoard();
                            var winner=await Task.Run(()=>board.Result(browser,ct),ct).WaitAsync(TimeSpan.FromSeconds(4),ct);
                            OnBoard();
                            if (winner is { } end) { Finish(end.Winner,end.Move?.Cell); return; }
                            if (++misses>=4) throw;
                            continue;
                        }
                        if (grid==board.Grid) continue;
                        // An animation, a hover or a tab change cannot prove a
                        // move. A second sample must agree with the site's turn.
                        await Task.Delay(85,ct);
                        OnBoard();
                        var fresh=await Task.Run(()=>BoardPage.Read(browser,ct,true),ct).WaitAsync(TimeSpan.FromSeconds(5),ct);
                        OnBoard();
                        if (fresh != board with { Grid=grid })
                            throw new BoardException("棋盘或标签页已变化，已停止落子。");
                        board=fresh;
                        turn=game.Observe(grid);
                        break;
                    }
                    continue;
                }

                var cell=turn.Move!.Value;
                var match=board.Locate(cell,new(DesktopAction.Click,cell.Label));
                GameStatus(GomokuPhase.Reply,$"我下 {cell.Cell}",turn.Blocking ? "挡住你的四连" : $"我执{mine} · 正在落子",cell.Cell);
                DrawOverlay(match.Frame,new DesktopMarker(MarkerShape.Circle,match),[match]);
                var quiet=LastInputTick();
                var started=Environment.TickCount64;
                await Task.Delay(PreviewMs,ct);
                // Let the human move their pointer away. Do not reclaim the
                // foreground, retry an input, or send an old click after Esc.
                while (quiet!=LastInputTick() && Environment.TickCount64-started<2500)
                {
                    OnBoard();
                    quiet=LastInputTick();
                    await Task.Delay(160,ct);
                }
                OnBoard();
                CloseOverlay();
                if (quiet==null || quiet!=LastInputTick()) throw new BoardException("你已接管，对局结束。");
                var evidence=new DesktopDispatch.PreviewInput(quiet.Value,LastInputTick);
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(6));
                var result=await dispatch.RunAsync(ticket=>BoardMove.Play(browser,match,browser.Handle,quiet,ticket,true),
                    deadline.Token,dispatchSession,DispatchStarted is { } startedMove ? ()=>startedMove(match) : null,
                    dispatch.ScreenRevision,evidence);
                OnBoard();
                if (result.Outcome!=Outcome.Done || result.VerifiedBoard is not { } next)
                {
                    var winner=await Task.Run(()=>board.Result(browser,ct),ct).WaitAsync(TimeSpan.FromSeconds(4),ct);
                    OnBoard();
                    if (winner is { } end) { Finish(end.Winner,end.Move?.Cell); return; }
                    throw new BoardException("未能核对刚才的落子，请查看棋谱。");
                }
                // Advance from observed pixels, never from the proposed move.
                turn=game.Acknowledge(next);
                board=board with { Grid=next };
                played=cell.Cell;
            }
        }
        catch (Exception ex)
        {
            if (request!=source || !IsVisible) return;
            StepFailed?.Invoke(ex);
            var reason=ex is BoardException ? ex.Message : ct.IsCancellationRequested ? "本局已结束。" : "棋盘已变化，请查看当前棋局。";
            if (MatchOpen) GameStatus(GomokuPhase.Stopped,"对局已停止",reason);
            else Hint.Text=reason;
        }
        finally
        {
            if (request==source)
            {
                request=null;
                CloseOverlay();
                if (!MatchOpen && PassiveDesktop) { DockNotice=Hint.Text; Close(); }
            }
        }
    }
}
