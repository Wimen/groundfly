using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    TaskCompletionSource? localRelease;

    // This gesture never opens a provider session. Only a complete, local
    // command can advance. Unrecognized speech stays editable in the bar.
    internal async Task LocalSpeechAsync(Func<Task,CancellationToken,Task<string?>> listen)
    {
        if (!IsVisible || !IsActive || !OwnsFocus() || submitting || sharing || demoRunning ||
            localRelease != null || !DesktopScreen.CanInteract()) return;
        var selected = target;
        var frame = selected.Frame;
        Cancel("本机听写 · 松开 F9 结束",keepReference:true);
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        request = source;
        var hold = localRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Command.IsReadOnly = true;
        Voice.Sending = false;
        Voice.IsChecked = true;
        Voice.ToolTip = "停止本机听写";
        AutomationProperties.SetName(Voice,"停止本机听写");
        string? words;
        try
        {
            words = await listen(hold.Task,source.Token).WaitAsync(source.Token);
            if (request != source || source.IsCancellationRequested || !IsVisible || !IsActive ||
                !OwnsFocus() || selected != target || selected.Frame != frame || !DesktopScreen.CanInteract())
            {
                if (request == source) Cancel("窗口已变化，请重新说一次。");
                return;
            }
        }
        catch (Exception ex)
        {
            if (request == source)
            {
                Cancel(ex is PushSpeechException ? ex.Message : "听写已结束，请重新说一次。");
                if (ex is PushSpeechException failed && IsActive) HelpMicrophone(failed.Issue);
            }
            return;
        }
        finally
        {
            hold.TrySetResult();
            if (request == source) request = null;
            if (localRelease == hold)
            {
                localRelease = null;
                Voice.IsChecked = false;
                Command.IsReadOnly = false;
                ComposerMode();
            }
        }
        if (string.IsNullOrWhiteSpace(words))
        {
            Cancel("没听清，请再说一次。");
            return;
        }
        Command.Text = words;
        Command.CaretIndex = words.Length;
        if (TextSizeRequest.Parse(words) != null || Collaboration.Goal(words) != null || MarkStyle.Parse(words) != null || MarkStyle.Note(words) != null ||
            InstantCommand.Parse(words) != null || BoardPoint.Local(words) != null)
            await PreviewAsync(direct:target.Desktop);
        else
        {
            ForgetReference();
            drawing = null;
            Hint.Text = "请核对听写内容，按 Enter 提交。";
        }
    }
}
