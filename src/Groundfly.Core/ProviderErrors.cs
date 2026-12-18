using System.Text.Json;

namespace Groundfly.Core;

public enum FailureKind { BillingOrLimit, Permission, Image, Audio, Tool, Parameters, Service, Unknown }

internal enum MediaStage { Capture, AudioUpload, ScreenUpload }

public static class ProviderErrors
{
    // An interrupted media write and a server rejection have different remedies.
    // Keep the original exception and always prefer a more specific diagnosis.
    internal static void AtStage(Exception error, MediaStage stage, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || error is OperationCanceledException or TimeoutException
            or MicrophoneStalledException or AudioDelayException || error.Data.IsReadOnly ||
            error.Data[nameof(FailureKind)] is FailureKind) return;
        error.Data[typeof(MediaStage)] = stage;
    }

    static (string Brief, string Detail)? MediaMessage(Exception error) => error.Data[typeof(MediaStage)] switch
    {
        MediaStage.Capture => ("画面获取失败\n请检查显示设置", "无法获取或处理当前画面，已停止共享。请检查共享区域和显示设置后重试。"),
        MediaStage.AudioUpload => ("语音发送中断\n请检查网络", "麦克风声音未能发送，已停止共享。请检查网络后重新开启语音。"),
        MediaStage.ScreenUpload => ("画面发送中断\n请检查网络", "屏幕画面未能发送，已停止共享。请检查网络后重新开启语音。"),
        _ => null
    };

    // Classify locally. Messages and identifiers from an untrusted server are
    // never put into exceptions or shown verbatim in the application or CI.
    public static FailureKind Classify(JsonElement packet)
    {
        if (RealtimeResponse.Str(packet, "type") == "input_image_buffer.rejected") return FailureKind.Image;
        if (packet.ValueKind != JsonValueKind.Object || !packet.TryGetProperty("error", out var error))
            return FailureKind.Unknown;
        var detail = (error.ValueKind == JsonValueKind.Object
            ? string.Join(" ", error.EnumerateObject().Where(p => p.Name is "type" or "code" or "message" or "param" or "status" or "reason" or "detail")
                .Select(p => p.Value.ToString()))
            : error.ToString()).ToLowerInvariant();
        bool Has(params string[] words) => words.Any(s => detail.Contains(s, StringComparison.Ordinal));
        if (Has("quota", "billing", "arrear", "insufficient", "balance", "overdue", "payment",
            "throttl", "rate_limit", "ratelimit", "rate limit", "too many requests", "429", "402", "欠费",
            "余额", "额度", "限流", "计费", "欠款", "credit", "concurrency_limit", "account_limit")) return FailureKind.BillingOrLimit;
        if (Has("auth", "api_key", "apikey", "accessdenied", "access_denied", "permission", "forbidden",
            "workspace", "unauthorized", "401", "403", "权限", "密钥")) return FailureKind.Permission;
        if (Has("image", "jpeg", "video", "picture", "图片", "图像")) return FailureKind.Image;
        if (Has("audio", "vad", "pcm", "音频")) return FailureKind.Audio;
        if (Has("frame") && Has("length") && Has("exceed", "too large", "max ")) return FailureKind.Image;
        if (Has("unknown_call_id", "tool_task", "function_call", "tool_call", "function call", "tool call", "tools", "工具")) return FailureKind.Tool;
        if (Has("invalid", "parameter", "badrequest", "bad_request", "unsupported", "参数")) return FailureKind.Parameters;
        if (Has("server", "internal", "unavailable", "timeout", "service", "503", "超时")) return FailureKind.Service;
        return FailureKind.Unknown;
    }

    public static InvalidDataException Reject(JsonElement packet) => Reject(Classify(packet));

    public static InvalidDataException Reject(FailureKind cause)
    {
        var error = new InvalidDataException($"Provider rejected request ({cause})");
        error.Data[nameof(FailureKind)] = cause;
        return error;
    }

    public static string Brief(Exception error) => error switch
    {
        MicrophoneStalledException => "没收到麦克风数据\n请检查输入设备",
        AudioDelayException => "语音传输延迟\n点麦克风重试",
        _ => error.Data[nameof(FailureKind)] switch
        {
            FailureKind.BillingOrLimit => "模型暂不可用\n请检查额度",
            FailureKind.Permission => "连接未授权\n请检查模型设置",
            FailureKind.Image => "画面传输中断\n点麦克风重试",
            FailureKind.Audio => "音频传输失败\n请检查麦克风",
            FailureKind.Tool => "操作请求被拒\n请检查模型设置",
            FailureKind.Parameters => "请求格式有误\n请检查模型设置",
            FailureKind.Service => "模型服务异常\n请稍后重试",
            _ => MediaMessage(error)?.Brief ?? "会话已停止\n请检查连接"
        }
    };

    public static string? Explain(Exception exception)
    {
        if (exception is MicrophoneStalledException)
            return "未收到麦克风音频，已停止会话。请检查输入设备和麦克风权限后重试。";
        if (exception is AudioDelayException)
            return "语音传输延迟过大，已停止共享。请检查电脑负载和网络后重新开启语音。";
        if (exception.Data[nameof(FailureKind)] is not FailureKind cause) return MediaMessage(exception)?.Detail;
        if (exception.Data["Provider"] is "MOSS")
            return cause switch
            {
                FailureKind.BillingOrLimit => "MOSS 提示用量或计费限制。已停止，请查看账户额度。",
                FailureKind.Permission => "MOSS 拒绝连接。请在模型设置中检查 MOSS API Key 和服务权限。",
                FailureKind.Image => "MOSS 无法接收窗口画面。已结束共享，请检查所选窗口。",
                FailureKind.Audio => "MOSS 无法接收音频。请检查麦克风。",
                FailureKind.Tool => "MOSS 未接受操作工具。已停止本次请求。",
                FailureKind.Parameters => "MOSS 未接受请求格式。已停止本次共享。",
                _ => "MOSS 连接异常。已停止共享，请检查网络和账户。"
            };
        return cause switch
        {
            FailureKind.BillingOrLimit => "百炼提示配额、计费或限流问题。已停止，请先在控制台检查用量与账户。",
            FailureKind.Permission => "百炼拒绝了访问。请检查 API Key、地域、Base URL 和模型权限。",
            FailureKind.Image => "画面传输中断，已停止共享。请先核对刚才的操作，再点麦克风重新连接。",
            FailureKind.Audio => "百炼未接受音频。请检查麦克风和输入设备。",
            FailureKind.Tool => "百炼未接受工具调用。已停止，请核对当前窗口。",
            FailureKind.Parameters => "百炼未接受本次请求格式。请检查模型和接入地址。",
            FailureKind.Service => "百炼暂时无法响应。本次会话已结束。",
            _ => "百炼返回错误，已停止共享。请核对当前窗口，没有自动重试。"
        };
    }
}
