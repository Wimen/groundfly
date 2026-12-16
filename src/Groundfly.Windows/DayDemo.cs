using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    // This constrained, offline walkthrough only runs for a child that this
    // launcher just started. It never runs for a user-selected desktop target.
    internal async Task RunDayDemoAsync(Process child)
    {
        if (child.HasExited || child.Id != target.Pid || child.MainWindowHandle != target.Handle ||
            !OwnsFocus() || request != null)
        {
            Hint.Text = "演示窗口或焦点已变化，未开始操作。";
            return;
        }
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        request = stop;
        var ct = stop.Token;
        AppName.Foreground = Brushes.LightGreen;
        EntryPanel.Visibility = Confirm.Visibility = Pace.Visibility = GuideButton.Visibility = Visibility.Collapsed;
        bool success = false;
        int stage = 0;
        var frame = target.Frame;
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (request != stop || !OwnsFocus() || frame != target.Frame || child.HasExited)
                throw new InvalidOperationException();
        }
        void Cue(int step, string text)
        {
            Check();
            Orb.Submit();
            stage = step;
            AppName.Text = $"离线演示    {step} / 4     ·     模拟指令    /    未开麦";
            Hint.Text = text;
        }
        async Task RunStep(DesktopCommand step, Outcome expected)
        {
            Check();
            var outcome = await ExecutePlanAsync(new([step]), true, ct);
            Check();
            if (outcome != expected) throw new InvalidOperationException();
        }
        try
        {
            Cue(1, "“帮我标出评审时间、改期选项和采购清单。”");
            await Task.Delay(850, ct);
            if (await ExecutePlanAsync(DesktopPlan.ParseGuide(DayGuide)!, false, ct) != Outcome.Pointed)
                throw new InvalidOperationException();
            Check();
            await Task.Delay(2450, ct);
            Cue(2, "“把创意评审移到明天。”");
            await Task.Delay(1150, ct);
            await RunStep(new(DesktopAction.Check, "移到明天"), Outcome.Done);
            Hint.Text = "已勾选「移到明天」。请看日程中的蓝色卡片。";
            await Task.Delay(1300, ct);

            Cue(3, "“在采购清单里写上买一盒布朗尼。”");
            await Task.Delay(900, ct);
            // Demonstrate a real revoked proposal. The first write is held
            // behind an inaccessible manual gate, even on a slow desktop.
            using (var revise = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var wrong = new DesktopCommand(DesktopAction.Fill, "买一盒布朗尼", "采购清单");
                bool shown = false;
                var old = await ExecutePlanAsync(new([wrong]), false, revise.Token, _ =>
                {
                    shown = true;
                    revise.CancelAfter(1250);
                });
                Check();
                if (!shown || old != Outcome.Stopped) throw new InvalidOperationException();
            }
            Cue(4, "“等等，按配方列出食材和用量。”  ·  上一条已取消");
            var list = await Task.Run(() => ReadExampleIngredients(ct), ct).WaitAsync(ct);
            await Task.Delay(1500, ct);
            await RunStep(new(DesktopAction.Fill, list, "采购清单"), Outcome.Done);
            success = true;
            AppName.Text = "离线演示完成    /    未开麦";
            Hint.Text = "日程已改期，旧指令已撤销，清单已写入。按 Esc 退出，或继续输入指令。";
        }
        catch (Exception)
        {
            if (request == stop) Cancel($"演示在第 {stage} 步暂停。请核对已完成的操作，重新演示会打开新窗口。");
        }
        finally
        {
            if (request == stop) request = null;
            EntryPanel.Visibility = Confirm.Visibility = Pace.Visibility = GuideButton.Visibility = Visibility.Visible;
            EndSharing();
            if (success)
            {
                AppName.Text = "离线演示完成    /    本地";
                Command.Focus();
            }
        }
    }

    // Read just the visible recipe label in the isolated practice process.
    // Ingredient quantities change every time the sample window opens.
    string ReadExampleIngredients(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var root = AutomationElement.FromHandle(target.Handle);
        var item = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "Recipe"));
        if (item == null || item.Current.ProcessId != target.Pid || item.Current.IsOffscreen ||
            item.Current.ControlType != ControlType.Text) throw new InvalidOperationException();
        var matches = Regex.Matches(item.Current.Name, @"(?:鸡蛋|黄油|低筋面粉|可可粉) [0-9]{1,3} [克枚]");
        if (matches.Count != 4) throw new InvalidOperationException();
        return string.Join("、", matches.Select(m => m.Value));
    }
}
