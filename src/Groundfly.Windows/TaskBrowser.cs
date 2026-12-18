using System.Runtime.InteropServices;
using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

// One live task can request a search. A row number belongs to exactly
// one observation. Never look up an index on a later results page.
internal sealed partial class TaskBrowser(string goal)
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
    bool revisedSelection;
    bool changedDocument;
    bool foreground;
    // A foreground change creates a new DesktopTarget. Keep pending
    // browser checks across Alt+Tab and resize, without matching a new
    // process that later inherits the handle. Lifetime is one bounded task.
    readonly HashSet<(nint Handle,int Pid,long Start)> pendingLandings=[];
    string request=goal;

    internal static bool Handles(DesktopCommand? command) =>
        command?.Action is DesktopAction.WebSearch or DesktopAction.OpenResult || IsPageChoice(command);

    internal string[]? Titles => page?.Rows.Select(row=>row.Title).ToArray();
    internal string Facts => HasResults ? " 当前还在搜索结果页。可见的标题及临时编号在 search_results。" :
        catalog is { Rows.Length:>0 } ? " 当前页的可见链接和选项在 page_controls，需经用户确认。仅有当前值时，请用户手动选择。" :
        !foreground ? "" : !used ? " 浏览器已在前台。可按用户要求用 web_search 搜索。" :
        query!=null ? " 本屏没有可核对的标题，可以继续向下查看。" : "";
    internal bool HasResults => Rows.Length>0;
    internal bool BoundPage => page!=null;
    internal string? Interruption { get; private set; }
    internal BrowserSearch.ResultPage? Next => advances<2 && page?.Scroll is { CanAdvance:true } ? page : null;
    internal bool ReadingResults => query!=null;
    internal string Evidence => !HasResults ?
        "仍在搜索结果页。没有可用编号。用户自己选或打开时用 await_user。交给你找时用 scroll down 查找标题。" :
        "搜索结果已显示，尚未打开链接。用户自己选或打开时用 await_user 等他。交给你选择或已指明结果时，用 open_result 和本轮 search_results 的 id。"+
        (Next!=null ? "不合适用 scroll 下翻或 await_user 请用户选择。" : "不合适用 await_user 请用户选择。");
    internal bool Allows(string words) => !used && TaskSearch.FromRequest(request,words);

    internal void HandBack(ControlScope scope)
    {
        Retire();
        pendingLandings.Add((scope.Handle,scope.Pid,scope.ProcessStart));
    }

    // A page handback also retires any previous search controls. Only
    // a fresh read of the same desktop window can clear a page check.
    internal bool NeedsLandingCheck(ControlScope? scope) => scope is { } s &&
        pendingLandings.Contains((s.Handle,s.Pid,s.ProcessStart));
    internal void AcceptLanding(ControlScope scope) =>
        pendingLandings.Remove((scope.Handle,scope.Pid,scope.ProcessStart));
    internal async Task<string?> CheckLandingAsync(CollaborationView current,CancellationToken ct)
    {
        if (current.Frame?.Scope is not { } scope || !NeedsLandingCheck(scope) ||
            current.Tick==null) return BrowserSearch.Pending;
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
        if (correction!=null) beforeChoices??=catalog;
        beforeHandback??=page;
        revisedSelection=beforeHandback!=null && correction!=null;
        page=null;
        DiscardChoices();
        foreground=false;
        handback=retry=query!=null;
        if (correction==null) return;
        request=correction;
        used=false;
    }

    internal void Recheck(CollaborationView current)
    {
        if (catalog!=null && (current.Frame?.Scope is not { } owner || !catalog.Current(owner,current.Tick)))
            DiscardChoices();
        if (current.Frame?.Scope is not { } scope || scope!=searched || current.Tick==null ||
            page?.Current(scope,current.Tick)==false) page=null;
    }

    // Only compare identities and order. Never use a COM handle, a
    // coordinate, or a row number from before the pause for dispatch.
    internal bool Reordered()
    {
        // A resample can happen after the first matching read but before
        // the spoken proposal is dispatched. Keep the same ordered set
        // bound until a verified scroll, selection or explicit re-choice.
        if (beforeChoices!=null && (catalog==null || !beforeChoices.SameChoices(catalog)))
        {
            beforeChoices=null;
            used=true;
            request=string.Empty;
            return true;
        }
        if (!changedDocument && (page==null || beforeHandback==null || beforeHandback.SameChoices(page))) return false;
        changedDocument=false;
        beforeHandback=null;
        used=true;
        request=string.Empty;
        return true;
    }

    internal void Retire()
    {
        foreground=false;
        Interruption=null;
        beforeHandback=page=null;
        DiscardChoices();
        landing=null;
        beforeChoices=null;
        query=null;
        origin=null;
        searched=null;
        retry=handback=revisedSelection=changedDocument=false;
        advances=0;
    }

    // A plain handback can follow manual navigation. A spoken choice
    // ("open the first one") must never cross into a different document.
    void LeftResults()
    {
        bool pending=revisedSelection;
        Retire();
        changedDocument=pending;
    }

    internal void Complete(DesktopCommand command,ControlScope scope,string? searchStamp,string? landingStamp=null)
    {
        if (command is { Action:DesktopAction.Scroll,Value:"down" } && scope==searched && Next!=null)
        {
            advances++;
            beforeHandback=page=null;
            retry=true;
            return;
        }
        Retire();
        used=true;
        if (command.Action!=DesktopAction.WebSearch)
        {
            if ((command.Action==DesktopAction.OpenResult || IsPageChoice(command)) &&
                !string.IsNullOrEmpty(landingStamp)) landing=(scope,landingStamp);
            return;
        }
        searched=scope;
        query=command.Value;
        origin=searchStamp;
        retry=true;
    }

    internal async Task ReadAsync(CollaborationView current,CancellationToken ct)
    {
        page=null;
        Interruption=null;
        foreground=current.Frame?.Scope!=null && !used && BrowserWindow.IsBrowser(current.Target,chromiumOnly:true);
        DiscardChoices();
        if (query==null)
        {
            await ReadPageAsync(current,ct);
            return;
        }
        if (handback && current.Target.Handle!=searched?.Handle)
        {
            LeftResults();
            return;
        }
        if (current.Frame?.Scope is not { } scope || current.Tick==null || searched is not { } initial)
            return;
        // The same browser can move between monitors during an explicit
        // pause. Only a verified read of the original tab and document may
        // establish new geometry. Never carry over result coordinates.
        if (scope!=initial && (!handback || scope.Handle!=initial.Handle || scope.Pid!=initial.Pid ||
            scope.ProcessStart!=initial.ProcessStart || scope.Desktop!=initial.Desktop)) return;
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
                if (sample.Interruption!=null)
                {
                    page=null;
                    Interruption=sample.Interruption;
                    return;
                }
                if (sample.Left)
                {
                    if (resumed) LeftResults();
                    return;
                }
                if (sample.Found is { } observed && observed.Current(scope,current.Tick))
                {
                    searched=scope;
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
        if (IsPageChoice(command))
            return Pick(command,scope,view.Tick)==null ? "当前没有这个可执行的选项或链接，请重新查看或请用户接手。" : null;
        return Find(command,scope,view.Tick)==null ? "当前没有这个搜索结果，请根据最新编号选择或请用户接手。" : null;
    }
}
