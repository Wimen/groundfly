using System.Runtime.InteropServices;
using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

// One live task can request a search. A row number belongs to exactly
// one observation. Never look up an index on a later results page.
internal sealed class TaskBrowser(string goal)
{
    string? query;
    string? origin;
    ControlScope? searched;
    BrowserSearch.ResultPage? page;
    BrowserSearch.ResultPage? beforeHandback;
    BrowserSearch.Result[] Rows => page?.Rows ?? [];
    int advances;
    bool used;
    bool retry;
    bool handback;
    bool foreground;
    DesktopTarget? pendingLanding;
    string request=goal;

    internal static bool Handles(DesktopCommand? command) =>
        command?.Action is DesktopAction.WebSearch or DesktopAction.OpenResult;

    internal string[]? Titles => page?.Rows.Select(row=>row.Title).ToArray();
    internal string Facts => HasResults ? " 当前还在搜索结果页。可见的标题及临时编号在 search_results。" :
        !foreground ? "" : !used ? " 浏览器已在前台。可按用户要求用 web_search 搜索。" :
        query!=null ? " 本屏没有可核对的标题，可以继续向下查看。" : "";
    internal bool HasResults => Rows.Length>0;
    internal bool BoundPage => page!=null;
    internal BrowserSearch.ResultPage? Next => advances<2 && page?.Scroll is { CanAdvance:true } ? page : null;
    internal bool ReadingResults => query!=null;
    internal string Evidence => !HasResults ?
        "仍在搜索结果页。没有可用编号。向下查看请调用 propose_steps，参数为 {\"steps\":[{\"action\":\"scroll\",\"value\":\"down\"}]}。需要协助时用 await_user。" :
        "搜索结果已显示，尚未打开链接。用户要进入网站时，调用 propose_steps 选择 open_result，value 用本轮 search_results 的 id。"+
        (Next!=null ? "不合适用 scroll 下翻或 await_user 请用户选择。" : "不合适用 await_user 请用户选择。");
    internal bool Allows(string words) => !used && TaskSearch.FromRequest(request,words);

    internal void HandBack(DesktopTarget target)
    {
        Retire();
        pendingLanding=target;
    }

    // A page handback also retires any previous search controls. Only
    // a fresh read of the same desktop window can clear a page check.
    internal bool NeedsLandingCheck(DesktopTarget target) => pendingLanding==target;
    internal void AcceptLanding(DesktopTarget target)
    {
        if (NeedsLandingCheck(target)) pendingLanding=null;
    }
    internal async Task<string?> CheckLandingAsync(CollaborationView current,CancellationToken ct)
    {
        if (pendingLanding==null) return null;
        if (pendingLanding!=current.Target)
        {
            pendingLanding=null;
            return null;
        }
        if (current.Frame?.Scope is not { } scope || current.Tick==null) return BrowserSearch.Pending;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(1800);
        var token=timeout.Token;
        try
        {
            return await Task.Run(()=>BrowserSearch.CheckLanding(current.Target,scope,current.Tick,token),token)
                .WaitAsync(token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return BrowserSearch.Pending; }
    }

    internal void Resume(string? correction)
    {
        // A correction can choose among these results or request a new
        // search. In either case revoke all rows and read the document again.
        if (page!=null) beforeHandback=page;
        page=null;
        foreground=false;
        handback=retry=query!=null;
        if (correction==null) return;
        request=correction;
        used=false;
    }

    internal void Recheck(CollaborationView current)
    {
        if (current.Frame?.Scope is not { } scope || scope!=searched || current.Tick==null ||
            page?.Current(scope,current.Tick)==false) page=null;
    }

    // Only compare identities and order. Never use a COM handle, a
    // coordinate, or a row number from before the pause for dispatch.
    internal bool Reordered()
    {
        if (page==null || beforeHandback==null) return false;
        bool changed=!beforeHandback.SameChoices(page);
        beforeHandback=null;
        if (changed)
        {
            used=true;
            request=string.Empty;
        }
        return changed;
    }

    internal void Retire()
    {
        foreground=false;
        beforeHandback=page=null;
        query=null;
        origin=null;
        searched=null;
        retry=handback=false;
        advances=0;
    }

    internal void Complete(DesktopCommand command,ControlScope scope,string? searchStamp)
    {
        if (command is { Action:DesktopAction.Scroll,Value:"down" } && scope==searched && Next!=null)
        {
            advances++;
            page=null;
            retry=true;
            return;
        }
        Retire();
        used=true;
        if (command.Action!=DesktopAction.WebSearch) return;
        searched=scope;
        query=command.Value;
        origin=searchStamp;
        retry=true;
    }

    internal async Task ReadAsync(CollaborationView current,CancellationToken ct)
    {
        page=null;
        foreground=current.Frame?.Scope!=null && !used && BrowserWindow.IsBrowser(current.Target,chromiumOnly:true);
        if (query==null) return;
        if (current.Frame?.Scope is not { } scope || current.Tick==null || scope!=searched)
        {
            if (handback && current.Target.Handle!=searched?.Handle) Retire();
            return;
        }
        if (origin is not { } stamp) return;
        foreground=true;
        bool first=retry;
        bool resumed=handback;
        handback=false;
        retry=false;
        var words=query;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(3500);
        var token=limit.Token;
        try
        {
            for (int n=0;;n++)
            {
                var sample=await Task.Run(()=>BrowserSearch.Inspect(current.Target,token,words,stamp),token)
                    .WaitAsync(token);
                if (sample.Left)
                {
                    if (resumed) Retire();
                    return;
                }
                if (sample.Found is { } observed && observed.Current(scope,current.Tick))
                {
                    page=observed;
                    if (HasResults || Next!=null && n>=1) return;
                }
                else page=null;
                if (!first || n==5)
                {
                    return;
                }
                await Task.Delay(220,token);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is OperationCanceledException or
            InvalidOperationException or ElementNotAvailableException or COMException) { }
    }

    internal BrowserSearch.Result? Find(DesktopCommand command,ControlScope scope,uint? tick)
    {
        int index=TaskSearch.ResultIndex(command.Value);
        return command.Action==DesktopAction.OpenResult && scope==searched && index>=0 && index<Rows.Length &&
            page?.Current(scope,tick)==true ? Rows[index] : null;
    }

    // Videos, ads and live counters may repaint while the heading links
    // stay identical. This proof applies to opening a row or advancing
    // the same results document only. It never authorizes a general input.
    internal async Task<bool> SameResults(CollaborationView before,CollaborationView after,CancellationToken ct)
    {
        if (query is not { } words || page is not { } expected || before.Target!=after.Target ||
            before.Tick==null || before.Tick!=after.Tick || before.Stamp!=after.Stamp ||
            before.Layout?.SameAs(after.Layout)!=true || before.Frame?.Scope is not { } scope ||
            scope!=searched || after.Frame?.Scope!=scope || !expected.Current(scope,after.Tick))
            return false;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(1400);
        var token=limit.Token;
        try
        {
            var observed=(await Task.Run(()=>BrowserSearch.Inspect(after.Target,token,words,expected.Stamp),
                token).WaitAsync(token)).Found;
            return page==expected && query==words && observed?.Current(scope,after.Tick)==true &&
                expected.Matches(observed);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is OperationCanceledException or
            InvalidOperationException or ElementNotAvailableException or COMException) { return false; }
    }

    internal string? Conflict(DesktopCommand command,CollaborationView view)
    {
        if (view.Frame?.Scope is not { } scope || !view.Target.Desktop || view.Tick==null ||
            !BrowserWindow.IsBrowser(view.Target,chromiumOnly:true))
            return "请先切换到 Edge 或 Chrome，再进行网页搜索。";
        if (command.Action==DesktopAction.WebSearch)
        {
            if (used) return "已经搜索过，请从本轮提供的结果中选择或请用户接手。";
            if (!Allows(command.Value)) return "只从用户最新要求中按原顺序摘录搜索词。不要增加词语或地址。";
            return null;
        }
        return Find(command,scope,view.Tick)==null ? "当前没有这个搜索结果，请根据最新编号选择或请用户接手。" : null;
    }
}
