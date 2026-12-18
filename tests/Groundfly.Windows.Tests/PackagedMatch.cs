using System.IO;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

static partial class FloatingTests
{
    // Only the typed test host can click the board. The independent
    // site observer checks every stage, including before approval.
    internal static async Task TypedMatch(DesktopTarget edge, BoardPage empty, CancellationToken ct)
    {
        if (!DayRecorder.Allowed || !Environment.Is64BitProcess || !BrowserWindow.IsBrowser(edge,true) ||
            !File.Exists(TypedFixture) || empty.Grid.Cells.Any(c=>c!='.'))
            throw new BoardException("expected isolated typed fixture");
        using var home=await Launch(TypedFixture);
        void Send(string message) { Console.WriteLine("GF:"+message); Console.Out.Flush(); }
        async Task Checkpoint(string report, string next)
        {
            Send(report);
            if (await Task.Run(Console.ReadLine,ct).WaitAsync(TimeSpan.FromSeconds(20),ct)!=next)
                throw new BoardException("unexpected typed test instruction");
        }
        async Task<BoardPage> Read() => await Task.Run(()=>BoardPage.Read(edge,ct,true),ct).WaitAsync(ct);
        async Task Escape()
        {
            await Press(home.Id,0x1b);
            await Wait(home.Id,"OpenBar");
            if (home.HasExited || Find(home.Id,"Command")!=null || Find(home.Id,"Confirm")!=null)
                throw new BoardException("Escape did not restore the idle wing");
        }
        try
        {
            await RequireTypedDock(home.Id);
            await Front(edge.Handle);
            await OpenBar(home.Id,edge.Handle);
            await Enter(home.Id,"陪我下五子棋");
            await Wait(home.Id,"Hint","按 Esc 回到悬浮条，点「配置」完成语音设置。");
            await Task.Delay(1800,ct); // Let even the slowest automatic preview expire.
            if (Find(home.Id,"Confirm")!=null || Find(home.Id,"ShareOnce")!=null || Find(home.Id,"Key")!=null)
                throw new BoardException("unexpected action or dialog without credentials");
            await Checkpoint("FIXTURE EMPTY","PREVIEW H8");
            await Escape();
            await Hover(home.Id,configured:false);
            await Click(home.Id,"ConfigDock");
            if (!(await Wait(home.Id,"Key")).Current.IsPassword)
                throw new BoardException("configuration did not open a protected key field");
            await Click(home.Id,"CancelSetup");
            await Wait(home.Id,"OpenBar");
            await Front(edge.Handle);
            if (await Read()!=empty) throw new BoardException("the invitation changed the board without a key");
            Console.WriteLine("PASS / unauthenticated invitation left the board empty and led to configuration");

            await OpenBar(home.Id,edge.Handle);
            await Enter(home.Id,"在棋盘正中央落一颗黑子",manual:true);
            await Wait(home.Id,"ActionLabel","落子 H8 黑子");
            await Wait(home.Id,"Confirm","确认执行");
            await Task.Delay(1800,ct); // A manual preview must still be waiting for a click.
            await Checkpoint("PREVIEW H8","CONFIRM H8");
            await Click(home.Id,"Confirm");
            await Wait(home.Id,"Placeholder","已核对 H8 的黑子");
            await Escape();
            var opening=await Read();
            if (empty with { Grid=opening.Grid }!=opening || !new BoardPoint(7,7).Verified(empty.Grid,opening.Grid))
                throw new BoardException("expected exactly the requested black stone at H8");
            await Checkpoint("PLAYED H8","QUIT");
            await Task.Delay(2600,ct);
            if (await Read()!=opening) throw new BoardException("fixture moved after Escape");
            await Hover(home.Id,configured:false);
            await Click(home.Id,"ExitDock");
            await home.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(5),ct);
            if (home.ExitCode!=0) throw new BoardException("fixture did not exit cleanly");
            Console.WriteLine("PASS / explicit H8 preview and approval, one black stone, Escape, clean exit");
            Send("DONE");
        }
        finally { if (!home.HasExited) home.Kill(); }
    }
}
