using Groundfly.Core;
using static Groundfly.Windows.BrowserSearch;

namespace Groundfly.Windows;

// Landing identity comes from the dispatch receipt, never the goal,
// displayed text, a model-generated URL or an application window alone.
internal sealed partial class TaskBrowser
{
    (ControlScope Scope,string Stamp)? landing;
    Catalog? catalog,beforeChoices;
    internal bool ReadingPage => landing!=null;
    internal static bool IsPageChoice(DesktopCommand? command) =>
        command?.Action is DesktopAction.OpenLink or DesktopAction.ChooseOption;
    internal void DiscardChoices() => catalog=null;

    internal Collaboration.PageControl[]? PageControls => catalog?.Rows is { Length:>0 } rows ?
        rows.Select(r=>new Collaboration.PageControl(r.Kind==PageKind.Link ? "link" : "option",
            r.Label,r.Parent,r.Selected)).ToArray() : null;

    static async Task<Catalog?> ReadForAsync(CollaborationView view,string stamp,CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(2400);
        var token=limit.Token;
        try
        {
            return await Task.Run(()=>ReadCatalog(view.Target,token,stamp),token).WaitAsync(token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    async Task ReadPageAsync(CollaborationView view,CancellationToken ct)
    {
        if (landing is not { } receipt) return;
        if (view.Frame?.Scope==receipt.Scope && view.Tick!=null &&
            await ReadForAsync(view,receipt.Stamp,ct) is { } result && landing==receipt &&
            result.Current(receipt.Scope,view.Tick))
        {
            // Empty and unverifiable pages remain available to the visual
            // planner. Do not poll an empty control tree on every canvas turn.
            if (result.Rows.Length!=0) { catalog=result; return; }
        }
        landing=null;
    }

    internal PageProposal? Pick(DesktopCommand command,ControlScope scope,uint? tick) =>
        catalog==null ? null : PageProposal.From(catalog,command,scope,tick);

    // A mouse click on our own approval strip advances the input tick.
    // It must not also change which document, row or option is approved.
    internal sealed class PageProposal
    {
        readonly Catalog source;
        readonly int index;
        readonly ControlScope scope;
        int retired;
        internal Entry Row { get; }
        internal string Domain => source.Domain;
        internal bool Active => source.Fresh && Volatile.Read(ref retired)==0;
        internal string Title => Row.Kind==PageKind.Link ? $"打开「{Row.Label}」" :
            $"将「{Row.Parent}」改为「{Row.Label}」";

        PageProposal(Catalog page,int number,ControlScope owner)
        {
            source=page;
            index=number;
            Row=page.Rows[number];
            scope=owner;
        }

        internal static PageProposal? From(Catalog page,DesktopCommand command,ControlScope owner,uint? input)
        {
            var index=TaskSearch.PageIndex(command.Value);
            if (!IsPageChoice(command) || !page.Current(owner,input) || index<0 || index>=page.Rows.Length) return null;
            var row=page.Rows[index];
            if (row.Selected || (command.Action==DesktopAction.OpenLink)!=(row.Kind==PageKind.Link)) return null;
            return new(page,index,owner);
        }

        internal sealed record Confirmation(Catalog Current,Entry Choice);
        internal Confirmation? Confirm(Catalog? original,Catalog? updated,ControlScope surface,uint? approval)
        {
            if (Interlocked.Exchange(ref retired,1)!=0 || original!=source || !source.Fresh ||
                updated==null || ReferenceEquals(updated,source) || scope!=surface ||
                !updated.Current(surface,approval) || !source.Matches(updated)) return null;
            return new(updated,updated.Rows[index]);
        }
    }

    internal async Task<PageProposal.Confirmation?> ConfirmAsync(PageProposal proposal,
        CollaborationView before,CollaborationView after,uint tick,CancellationToken ct)
    {
        if (landing is not { } receipt || !proposal.Active || !before.Equivalent(after) ||
            after.Frame?.Scope!=receipt.Scope || after.Tick!=tick) return null;
        var updated=await ReadForAsync(after,receipt.Stamp,ct);
        return proposal.Confirm(catalog,updated,receipt.Scope,tick);
    }
}
