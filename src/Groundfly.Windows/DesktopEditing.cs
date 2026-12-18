using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

internal sealed class EditorIssue(string message, bool changed = false) : InvalidOperationException(message)
{
    internal bool InvalidatesDraft => changed;
    internal static EditorIssue Changed() => new("编辑区、光标或内容已变化，已停止续写。",changed:true);
}

// Keep only the current verified document and native identity. No previous
// drafts, window titles or UI Automation objects are retained.
internal sealed class EditorDraft(ControlScope scope, Rect bounds, int[] runtimeId, nint handle, Mechanism method,
    string? label, TextDraft draft, int? title = null)
{
    readonly int[] id = [..runtimeId];
    internal TextDraft Draft => draft;
    internal string? Label => label;
    internal bool Matches(DesktopTarget selected, ControlScope current, AutomationElement item, Mechanism kind) =>
        scope == current && method == kind && bounds == item.Current.BoundingRectangle &&
        id.Length > 0 && id.SequenceEqual(item.GetRuntimeId()) && handle == item.Current.NativeWindowHandle &&
        (title == null || title == WindowCatalog.TitleStamp(selected));

    // Only sustained collaboration explicitly asks for a handoff. Normal
    // dictation still requires an exact document match. Run on a worker.
    internal EditorDraft? TryContinue(DesktopTarget selected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (method != Mechanism.StandardEdit || handle == 0 || title == null ||
            selected.Background || selected.Handle != scope.Handle || selected.Pid != scope.Pid) return null;
        try
        {
            if (Native.LastInputTick() is not uint tick || Native.GetForegroundWindow() != selected.Handle ||
                ControlScope.Read(selected) != scope || WindowCatalog.TitleStamp(selected) != title) return null;
            bool Current()
            {
                token.ThrowIfCancellationRequested();
                var item = AutomationElement.FromHandle(handle);
                var info = item.Current;
                return info.ProcessId == scope.Pid && !info.IsOffscreen && !info.IsPassword && info.IsEnabled &&
                    (info.ControlType == ControlType.Edit || info.ControlType == ControlType.Document) &&
                    (label == null || string.Equals(label.Trim(),info.Name.Trim(),StringComparison.OrdinalIgnoreCase)) &&
                    !ResultGate.Search(info.Name) && Matches(selected,ControlScope.Read(selected),item,method) &&
                    Native.GetForegroundWindow() == selected.Handle && Native.LastInputTick() == tick;
            }
            if (!Current()) return null;
            var next = ClassicEdit.ReadContinuation(selected,handle,draft,token);
            token.ThrowIfCancellationRequested();
            if (next == null || !Current()) return null;
            token.ThrowIfCancellationRequested();
            return ReferenceEquals(next,draft) ? this : new(scope,bounds,id,handle,method,label,next,title);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or
            System.ComponentModel.Win32Exception or ElementNotAvailableException or System.Runtime.InteropServices.COMException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
}

internal sealed class EditorChange(EditorDraft? prior, TextDraft next, int start, nint handle, DesktopTarget? source = null)
{
    internal EditorDraft? Prior => prior;
    internal string Before => prior?.Draft.Text ?? string.Empty;
    internal string After => next.Text;
    internal int Start => start;
    internal nint Handle => handle;

    // A first write can add an unsaved marker to an application's title.
    // Capture its local comparison stamp after the verified write.
    internal EditorDraft? Verified(DesktopMatch match) =>
        match.Scope is not { } scope || match.SearchInput || match.Id.Length == 0
            ? null : new(scope, match.Bounds, match.Id, Handle, match.Method, match.Command.Target ?? Prior?.Label, next,
                source != null && match.Method == Mechanism.StandardEdit ? WindowCatalog.TitleStamp(source) : null);
}

internal sealed partial class DesktopTarget
{
    // Determine uniqueness across all eligible editors BEFORE testing whether
    // one happens to be empty. A filled field never redirects a second phrase
    // into a different, blank field.
    (DesktopMatch, AutomationElement) FindEditor(DesktopCommand command, CancellationToken ct,
        AutomationElementCollection candidates, Rect frame, EditorDraft? prior)
    {
        if (!command.ContinuesText) prior = null;
        else if (prior == null)
            throw new EditorIssue("请先在这里输入一段内容，再说「追加」「另起一行」或「上一句改成」。");

        var scope = ControlScope.Read(this);
        var label = command.Target ?? prior?.Label;
        AutomationElement? found = null;
        Mechanism method = default;
        foreach (AutomationElement item in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var info = item.Current;
            if (info.ProcessId != Pid || info.IsOffscreen || info.IsPassword || !info.IsEnabled ||
                label != null && !Named(info, label)) continue;
            var rect = info.BoundingRectangle;
            if (rect.IsEmpty || rect.Width < 3 || rect.Height < 3 || !frame.Contains(rect)) continue;
            var native = info.NativeWindowHandle;
            bool value = item.TryGetCurrentPattern(ValuePattern.Pattern, out var raw);
            if (value && ((ValuePattern)raw).Current.IsReadOnly) continue;
            // A multiline Windows EDIT can expose a writable ValuePattern
            // which resets the caret to the start. Prefer a verified suffix edit.
            var standard = !value || ClassicEdit.NeedsNative(native, info.ClassName);
            if (standard && !ClassicEdit.Supported(this,native)) continue;
            var kind = standard ? Mechanism.StandardEdit : Mechanism.Fill;
            if (prior != null && !prior.Matches(this,scope,item,kind)) continue;
            if (found != null)
                throw new EditorIssue(label == null ? "有多个输入框，请说出要填写的字段名。" :
                    "有多个同名输入框，请先切到需要填写的区域。");
            found = item;
            method = kind;
        }
        if (found == null)
        {
            if (prior != null) throw EditorIssue.Changed();
            throw new InvalidOperationException("Editor unavailable");
        }

        var hwnd = found.Current.NativeWindowHandle;
        var before = prior?.Draft.Text ?? "";
        if (method == Mechanism.StandardEdit
                ? before.Length == 0 ? !ClassicEdit.Empty(this, hwnd) : !ClassicEdit.Matches(this, hwnd, before)
                : !ValueMatches(found, before))
            throw prior != null ? EditorIssue.Changed() :
                new EditorIssue("这里已有内容。刚才由我输入的文字，可用「追加」或「上一句改成」继续。");

        int start = 0;
        var multiline = method == Mechanism.StandardEdit && ClassicEdit.Supported(this, hwnd, multiline:true);
        if (command.Action == DesktopAction.ReplaceLast && prior?.Draft.CanReplaceLast == false)
            throw new EditorIssue("已保留你刚输入的内容。可以追加或另起一行。");
        if (command.Action == DesktopAction.NewLine && !multiline)
            throw new EditorIssue("这里不支持换行，请用「追加」接着写。");
        var after = prior == null ? TextDraft.Start(command.Value) : prior.Draft.Continue(command, multiline, out start);
        if (after == null) throw new EditorIssue("本次内容超出续写范围，已保留原文。");
        var current = found.Current;
        if (frame != Frame || ControlScope.Read(this) != scope ||
            prior != null && !prior.Matches(this,scope, found, method)) throw EditorIssue.Changed();
        var change = new EditorChange(prior, after, start, hwnd, this);
        return (new DesktopMatch(command,frame,current.BoundingRectangle,found.GetRuntimeId(),method)
        {
            SearchInput = ResultGate.Search(current.Name),
            Edit = change
        }, found);
    }

    static bool ValueMatches(AutomationElement element, string expected)
    {
        if (element.Current.IsPassword || !element.TryGetCurrentPattern(ValuePattern.Pattern, out var value)) return false;
        var info = ((ValuePattern)value).Current;
        return !info.IsReadOnly && info.Value == expected;
    }

    Applied WriteEditor(DesktopMatch expected, DesktopMatch current, AutomationElement element,
        Action check, DesktopDispatch.Ticket dispatch)
    {
        var edit = expected.Edit ?? throw EditorIssue.Changed();
        if (current.Edit is not { } fresh || fresh.Handle != edit.Handle || fresh.After != edit.After ||
            fresh.Before != edit.Before || fresh.Start != edit.Start || edit.Before == edit.After)
            throw EditorIssue.Changed();
        var message = expected.Command.Action switch
        {
            DesktopAction.NewLine => "已另起一行",
            DesktopAction.Append => "已追加到末尾",
            DesktopAction.ReplaceLast => "已改好上一句",
            _ => "已核对输入内容"
        };
        bool done;
        if (expected.Method == Mechanism.StandardEdit)
        {
            done = edit.Prior == null
                ? ClassicEdit.Fill(this, element, edit.After, check, dispatch)
                : ClassicEdit.Change(this, element, edit.Before, edit.Start, edit.After[edit.Start..], check, dispatch);
        }
        else
        {
            var pattern = (ValuePattern)element.GetCurrentPattern(ValuePattern.Pattern);
            check();
            if (!ValueMatches(element, edit.Before)) throw EditorIssue.Changed();
            check();
            dispatch.Claim();
            check();
            if (!ValueMatches(element, edit.Before) ||
                edit.Prior != null && !edit.Prior.Matches(this,ControlScope.Read(this),element,Mechanism.Fill))
                throw EditorIssue.Changed();
            check();
            pattern.SetValue(edit.After);
            done = false;
            for (int i = 0; i < 12 && !dispatch.Token.IsCancellationRequested && Frame == expected.Frame; i++)
            {
                if (ValueMatches(element, edit.After)) { done = true; break; }
                dispatch.Token.WaitHandle.WaitOne(35);
            }
        }
        return done ? new(Outcome.Done,message) : new(Outcome.Unverified,"已请求输入，请核对结果");
    }
}
