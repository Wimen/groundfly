using System.Runtime.CompilerServices;
using System.Threading.Channels;
using System.Windows;
using Groundfly.Core;
using NAudio.Wave;

namespace Groundfly.Windows;

public partial class MainWindow
{
    CancellationTokenSource? voiceRequest;
    bool informed;

    void CancelVoice()
    {
        voiceRequest?.Cancel();
        voiceRequest = null;
        Voice.Content = "语音指令";
    }

    async void ToggleVoice(object sender, RoutedEventArgs e)
    {
        if (voiceRequest != null) { Halt(); return; }
        Halt();
        var key = Environment.GetEnvironmentVariable("DASHSCOPE_API_KEY");
        var model = Environment.GetEnvironmentVariable("GROUNDFLY_MODEL") ?? DashScopeWire.DefaultModel;
        if (string.IsNullOrWhiteSpace(key))
        {
            Log("语音需要百炼 API Key，请按 README 配置。");
            return;
        }
        string region = Environment.GetEnvironmentVariable("GROUNDFLY_REGION") ?? "cn";
        if (region is not ("cn" or "sg")) { Log("区域请使用 cn 或 sg"); return; }
        if (model is not (DashScopeWire.DefaultModel or DashScopeWire.EarlierModel))
        { Log("不支持该模型，请检查 GROUNDFLY_MODEL"); return; }
        if (!informed)
        {
            var location = region == "cn" ? "北京" : "新加坡";
            var result = MessageBox.Show(this,
                $"每次点击语音指令，将向阿里云百炼（{location}，{model}）发送麦克风音频及一张示例图表。仅收取一句，最长 25 秒。可能产生 API 费用，Esc 可终止。是否启用本次运行的语音功能？",
                "启用云端语音", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No);
            if (result != MessageBoxResult.Yes) return;
            informed = true;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        voiceRequest = timeout;
        var ticket = loop.Interrupt();
        running = true;
        Log("正在连接 Qwen · 连接后再说话");
        Voice.Content = "结束收音";
        bool attempted = false;
        try
        {
            using var wire = new DashScopeWire();
            await wire.ConnectAsync(key, timeout.Token, region, model);
            if (!loop.Current(ticket)) return;
            var turn = new QwenTurn(wire);
            var result = await turn.ListenAsync(Record(), CaptureBoard(), text =>
            {
                if (loop.Current(ticket)) Log(text);
            }, async (goal, token) =>
            {
                attempted = true;
                Voice.Content = "结束会话";
                return await Apply(ticket, goal, token);
            }, timeout.Token);
            if (loop.Current(ticket) && result == null) Log("未识别到明确图表操作，未执行");
        }
        catch (Exception ex)
        {
            if (loop.Current(ticket))
                Log(attempted ? "语音回执未完成，操作状态以当前图表为准" :
                    timeout.IsCancellationRequested ? "语音超时，未执行" :
                    $"语音未完成，请检查麦克风、网络和模型权限（{ex.GetType().Name}）");
            return;
        }
        finally
        {
            if (ReferenceEquals(voiceRequest, timeout))
            {
                voiceRequest = null;
                Voice.Content = "语音指令";
                running = false;
            }
        }
    }

    // The audio callback must never wait for the network. Abort instead of
    // silently losing the start or a negation when the sender falls behind.
    internal static async IAsyncEnumerable<byte[]> Record([EnumeratorCancellation] CancellationToken ct = default)
    {
        var queue = Channel.CreateBounded<byte[]>(50);
        using var mic = new WaveInEvent
        {
            WaveFormat = new WaveFormat(16000, 16, 1),
            BufferMilliseconds = 40,
            NumberOfBuffers = 3
        };
        mic.DataAvailable += (_, data) =>
        {
            if (data.BytesRecorded > 0 && !queue.Writer.TryWrite(data.Buffer[..data.BytesRecorded]))
                queue.Writer.TryComplete(new InvalidOperationException("Audio queue full"));
        };
        mic.RecordingStopped += (_, data) => queue.Writer.TryComplete(data.Exception);
        ct.ThrowIfCancellationRequested();
        mic.StartRecording();
        try
        {
            await foreach (var block in queue.Reader.ReadAllAsync(ct)) yield return block;
        }
        finally { mic.StopRecording(); }
    }
}
