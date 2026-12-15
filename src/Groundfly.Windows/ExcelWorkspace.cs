using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class MainWindow
{
    IExcelSample? excel;
    Chart? lastVerified;
    CancellationTokenSource? writing, opening;
    Rect savedLayout;
    WindowState originalState;

    async void ToggleExcel(object sender, RoutedEventArgs e)
    {
        bool wasLinked = excel != null;
        Halt();
        if (wasLinked)
        {
            DisconnectExcel("已断开。请在 Excel 中自行保存需要保留的工作簿。");
            return;
        }
        if (opening != null) { opening.Cancel(); return; }
        using var timeout = new CancellationTokenSource();
        try
        {
            if (!ExcelSample.Installed)
            {
                Log("未找到桌面版 Microsoft Excel。可继续在本页编辑，完成后点「导出 Excel」。");
                return;
            }
            if (MessageBox.Show(this,
                "将在桌面 Excel 中新建一份未保存的示例月报。此后，在本页执行的图表和人数修改会自动同步到该示例。\n\n" +
                "不会打开已有文件或自动保存。请先结束联动，再到 Excel 中手动修改或另存。切换到其他窗口会停止语音。",
                "开始联动 Excel？", MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel)
                != MessageBoxResult.OK) return;
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            opening = timeout;
            LinkButton.Content = "取消连接";
            Log("正在打开 Excel 示例，请等待桌面版 Excel 启动…");
            var initial = chart;
            var link = await ExcelSample.OpenAsync(initial, timeout.Token);
            if (!IsVisible || initial != chart || timeout.IsCancellationRequested)
            {
                link.Dispose();
                Log("图表已更改或连接中止，请关闭多余示例后重试。");
                return;
            }
            Halt();
            AttachExcel(link);
            Activate();
        }
        catch (OperationCanceledException) { Log("联动已取消或超时。若有新打开的 Excel 示例，可直接关闭。"); }
        catch (Exception)
        {
            DisconnectExcel("未能验证桌面 Excel 示例，已停止联动。可继续在本页编辑后导出。");
        }
        finally
        {
            opening = null;
            if (excel == null) LinkButton.Content = "联动 Excel";
        }
    }

    internal void AttachExcel(IExcelSample link)
    {
        excel = link;
        lastVerified = chart;
        informed = false;
        LinkButton.Content = "结束联动";
        savedLayout = RestoreBounds;
        originalState = WindowState;
        WindowState = WindowState.Normal;
        // Keep the real Excel workbook visible behind a smaller control window.
        Sidebar.Width = Gap.Width = new GridLength(0);
        History.Visibility = WorkspaceTitle.Visibility = ExportButton.Visibility = Visibility.Collapsed;
        Workspace.Margin = new Thickness(12, 4, 12, 12);
        MinWidth = 548;
        MinHeight = 620;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(area.Width, 588);
        Height = Math.Min(area.Height, 704);
        Left = area.Right - Width;
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
        ExcelNotice.Text = "已联动新建的 Excel 示例。指令会同步到该工作簿，结束后可自行另存。";
        ExcelNotice.Visibility = Visibility.Visible;
        Log("试试「把三月改成280」或「图例放右边」。");
    }

    void CancelExcelWrite()
    {
        if (writing != null)
            DisconnectExcel("已中止联动。已交给 Excel 的操作可能完成，请检查工作簿。");
        else if (excel != null && lastVerified != chart)
            DisconnectExcel("本页已有部分更改，已断开联动。请对照 Excel 核对。");
    }

    void DisconnectExcel(string? reason)
    {
        var pending = writing;
        var session = excel;
        writing = null;
        excel = null;
        lastVerified = null;
        opening?.Cancel();
        pending?.Cancel();
        session?.Dispose();
        if (session != null && IsVisible && reason != null)
        {
            informed = false;
            Sidebar.Width = new GridLength(275);
            Gap.Width = new GridLength(12);
            History.Visibility = WorkspaceTitle.Visibility = ExportButton.Visibility = Visibility.Visible;
            Workspace.Margin = new Thickness(26, 18, 26, 22);
            LinkButton.Content = "联动 Excel";
            MinWidth = 916;
            MinHeight = 680;
            if (!savedLayout.IsEmpty && savedLayout.Width >= MinWidth)
            {
                Width = savedLayout.Width;
                Height = savedLayout.Height;
                Left = savedLayout.Left;
                Top = savedLayout.Top;
            }
            else { Width = 1040; Height = 740; }
            WindowState = originalState;
        }
        if (reason != null)
        {
            ExcelNotice.Visibility = Visibility.Collapsed;
            Log(reason);
        }
    }

    async Task<bool> PublishExcel(Chart previous, Chart next, CancellationToken ct)
    {
        var link = excel;
        if (link == null || previous == next) return true;
        if (lastVerified != previous || writing != null || !((IChartSurface)this).IsActive)
        {
            DisconnectExcel("窗口焦点或数据已变化，已停止联动。请核对 Excel。");
            return false;
        }
        using var update = CancellationTokenSource.CreateLinkedTokenSource(ct);
        update.CancelAfter(TimeSpan.FromSeconds(5));
        writing = update;
        try
        {
            await link.UpdateAsync(previous, next, update.Token);
            if (excel != link) return false;
            lastVerified = next;
            ExcelNotice.Text = $"Excel 已核对    /    合计 {next.Series.Total:N0} 人    /    {next.Kind.Label()}    /    图例{next.Legend.Label()}";
            return true;
        }
        catch (Exception)
        {
            if (excel == link) DisconnectExcel("Excel 已更改、忙碌或无法核对。已断开联动，保留本页结果，请检查工作簿。");
            return false;
        }
        finally { if (writing == update) writing = null; }
    }
}
