using System.Windows;
using Groundfly.Core;
using NAudio.Wave;

namespace Groundfly.Windows;

public partial class MainWindow
{
    CancellationTokenSource? voiceRequest;
    bool informed;
    Uri? approvedEndpoint;

    internal void ResetVoiceConsent()
    {
        informed = false;
        approvedEndpoint = null;
    }

    void CancelVoice()
    {
        voiceRequest?.Cancel();
        voiceRequest = null;
        Voice.Content = "语音指令";
        Voice.IsEnabled = true;
        Continuous.Content = "连续协作";
    }

    async void ToggleVoice(object sender, RoutedEventArgs e)
    {
        if (voiceRequest != null) { Halt(); return; }
        Halt();
        var profile = CloudProfile.Current(out var problem);
        if (profile == null) { Log(problem); return; }
        // Home can switch providers while this chart remains open.
        if (!informed || approvedEndpoint != profile.RealtimeEndpoint)
        {
            var result = MessageBox.Show(this,
                $"每次使用语音指令，{profile.Recipient}将收到一张示例图表和一句麦克风语音。最长 25 秒，可能产生费用。按 Esc 可随时停止。" +
                (excel != null ? "指令还将同步到新建的 Excel 示例。不会上传 Excel 窗口。" : "") + "是否启用语音？",
                "启用云端语音", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No);
            if (result != MessageBoxResult.Yes) return;
            approvedEndpoint = profile.RealtimeEndpoint;
            informed = true;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        voiceRequest = timeout;
        var ticket = loop.Interrupt();
        running = true;
        Log($"正在连接 {profile.ModelName}，请在连接后说话。");
        Voice.Content = "结束收音";
        bool attempted = false;
        try
        {
            using var session = new ProviderSession(profile);
            await session.ConnectAsync(timeout.Token);
            if (!loop.Current(ticket)) return;
            timeout.Token.ThrowIfCancellationRequested();
            var result = await session.ListenAsync(Record(), CaptureBoard(), text =>
            {
                if (loop.Current(ticket)) Log(text);
            }, async (goal, token) =>
            {
                attempted = true;
                Voice.Content = "结束会话";
                return await Apply(ticket, goal, token);
            }, timeout.Token);
            if (loop.Current(ticket) && result == null)
                Log(attempted ? "本轮被打断，请核对图表中的实际结果" : "未识别到明确图表操作，未执行");
        }
        catch (Exception ex)
        {
            if (loop.Current(ticket))
                Log(ProviderErrors.Explain(ex) ?? (attempted ? "语音回执未完成，操作状态以当前图表为准" :
                    timeout.IsCancellationRequested ? "语音超时，未执行" :
                    $"语音未完成，请检查麦克风、网络和模型权限（{ex.GetType().Name}）"));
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
    internal static IAsyncEnumerable<byte[]> Record(CancellationToken ct = default) => new DeviceInput(ct);

    // Let the Windows wave mapper choose an input that supports the format.
    // Device zero is the first enumerated device, not necessarily the user's
    // preferred microphone. Resolve the input afresh for every new session.
    internal const int WaveMapper = -1;
    internal sealed class DeviceInput(CancellationToken ct, int device = WaveMapper) : MicrophoneInput(ct)
    {
        WaveIn? mic;

        protected override void Start()
        {
            mic = new WaveIn
            {
                DeviceNumber = device,
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 40,
                NumberOfBuffers = 3
            };
            mic.DataAvailable += (_, data) => Capture(data.Buffer.AsSpan(0,data.BytesRecorded));
            mic.RecordingStopped += (_, data) => Stopped(data.Exception);
            mic.StartRecording();
        }

        protected override void Stop()
        {
            if (mic == null) return;
            using (mic) mic.StopRecording();
        }
    }
}
