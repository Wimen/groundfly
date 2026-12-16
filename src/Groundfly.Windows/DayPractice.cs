using System.Diagnostics;
using Groundfly.Core;

namespace Groundfly.Windows;

// Explicit practice commands are available offline for the specific child
// launched by the home page. The cloud button always follows the normal
// consent and image path and never receives the parsed ingredient list.
public partial class DesktopBar
{
    internal const string DayRequest = "把创意评审移到明天，再把配方里的食材和用量填入采购清单，用顿号分隔。";
    internal const string DayGuide = "指引 圈出 创意评审：核对会议时间；指向 移到明天：勾选后改期；采购清单：在这里填写食材";
    bool dayExample;

    async void GuideClick(object sender, System.Windows.RoutedEventArgs e)
    {
        if (!dayExample || submitting || request != null) return;
        Command.Text = DayGuide;
        await PreviewAsync();
        Command.Focus();
        Command.SelectAll();
    }

    internal void AttachDayExample(Process child)
    {
        if (child.HasExited || child.Id != target.Pid || child.MainWindowHandle != target.Handle ||
            !child.MainWindowTitle.StartsWith("日程与食谱", StringComparison.Ordinal)) throw new InvalidOperationException();
        dayExample = true;
        GuideButton.Visibility = System.Windows.Visibility.Visible;
    }

    bool DayCommand(string text) => dayExample &&
        text.Trim() is DayRequest or "把创意评审移到明天" or "整理采购清单" or "把创意评审移回今天";

    async Task ReviewDaySteps(string text, CancellationTokenSource source)
    {
        var ct = source.Token;
        var steps = new List<DesktopCommand>();
        if (text is DayRequest or "把创意评审移到明天")
            steps.Add(new(DesktopAction.Check, "移到明天"));
        if (text == "把创意评审移回今天")
            steps.Add(new(DesktopAction.Uncheck, "移到明天"));
        if (text is DayRequest or "整理采购清单")
        {
            var contents = await Task.Run(() => ReadExampleIngredients(ct), ct).WaitAsync(ct);
            steps.Add(new(DesktopAction.Fill, contents, "采购清单"));
        }
        ct.ThrowIfCancellationRequested();
        if (request != source || !OwnsFocus()) return;
        source.CancelAfter(TimeSpan.FromMinutes(2));
        var outcome = await ExecutePlanAsync(new(steps), false, ct);
        if (request == source && outcome == Outcome.Done) Hint.Text = "本地练习已完成。可输入「把创意评审移回今天」。";
        if (request == source && ct.IsCancellationRequested) Hint.Text = "确认已超时。请核对已完成的步骤。";
    }
}
