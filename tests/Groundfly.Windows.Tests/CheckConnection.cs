using System.Diagnostics;
using System.Text.Json;
using Groundfly.Windows;
using Groundfly.Core;
using static Groundfly.Core.RealtimeResponse;
internal sealed class CheckConnection
{
    internal static async Task<int> RunAsync()
    {
        var clock=Stopwatch.StartNew();
        void Mark(string s) => Console.WriteLine($"check {clock.ElapsedMilliseconds} ms {s}");
        try
        {
            Func<string,string?> env=Environment.GetEnvironmentVariable;
            if (env("GITHUB_REF")!="refs/heads/test/check-transport" || env("GITHUB_REPOSITORY")!="Wimen/groundfly" ||
                env("RUNNER_ENVIRONMENT")!="github-hosted" || env("GROUNDFLY_RTC_WINDOW_LIVE")!="1" || env("GITHUB_RUN_ATTEMPT")!="1") return 3;
            string key=env("DASHSCOPE_API_KEY")??"";
            var opt=DashScopeOptions.FromConsole(env("DASHSCOPE_BASE_URL")??"");
            Environment.SetEnvironmentVariable("DASHSCOPE_API_KEY",null);
            Environment.SetEnvironmentVariable("DASHSCOPE_BASE_URL",null);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(32));
            var ct=timeout.Token;
            await using var peer=await DesktopMedia.ConnectAsync(new CloudProfile(key,opt),ct,false);
            Mark("negotiated");
            string challenge=System.Security.Cryptography.RandomNumberGenerator.GetInt32(10000,100000).ToString();
            string? id=null;
            for(int n=0;n<100;n++)
            {
                using var doc=JsonDocument.Parse(await peer.ReceiveAsync(ct));
                var e=doc.RootElement;
                switch(Str(e,"type"))
                {
                    case "error": throw ProviderErrors.Reject(e);
                    case "session.created":
                        Mark("created");
                        await peer.SendAsync(QwenTurn.Packet("session.update","session",new{
                            modalities=new[]{"text"}, turn_detection=new {type="server_vad"},temperature=0.1,
                            instructions=$"这是一次连接测试。用户要求测试码时，请只回复数字 {challenge}，只输出这五个数字。"
                        }),ct);
                        break;
                    case "session.updated":
                        Mark("configured");
                        var audio=await System.IO.File.ReadAllBytesAsync(System.IO.Path.Combine(AppContext.BaseDirectory,"connection.pcm"),ct);
                        byte[] bytes = new byte[(22+(audio.Length+1279)/1280+55)*1280];
                        audio.CopyTo(bytes,22*1280);
                        var sampleTime=Stopwatch.StartNew();
                        for(int i=0;i<bytes.Length;i+=1280) {
                            await peer.SendAudioAsync(new(bytes.AsMemory(i,1280),i/2),ct);
                            await Task.Delay((int)Math.Max(0,i/32+40-sampleTime.ElapsedMilliseconds),ct);
                        }
                        break;
                    case "input_audio_buffer.speech_stopped": Mark("stopped");break;
                    case "input_audio_buffer.committed": Mark("committed");break;
                    case "input_audio_buffer.speech_started": Mark("started");break;
                    case "response.created":
                        Mark("generating");
                        id=Str(e.GetProperty("response"),"id");
                        break;
                    case "response.text.done": Mark("text-done="+(Str(e,"text")?.Trim()==challenge));break;
                    case "response.done":
                        var r=e.GetProperty("response");
                        bool fin=Str(r,"id")==id && id!=null && Str(r,"status")=="completed";
                        Mark($"complete={fin}");
                        var output=r.GetProperty("output");
                        Mark($"items={output.GetArrayLength()}");
                        var msg=output[0];
                        var part=msg.GetProperty("content")[0];
                        bool exact=Str(part,"text")?.Trim()==challenge;
                        Mark($"message={Str(msg,"type")=="message"} assistant={Str(msg,"role")=="assistant"} completed={Str(msg,"status")=="completed"} text={Str(part,"type")=="text"} exact={exact}");
                        return fin && exact ? 0:1;
                }
            }
        }
        catch(Exception ex)
        {
            Mark("rejected="+(ex.Data[nameof(FailureKind)] is FailureKind k?k.ToString():ex.GetType().Name));
        }
        return 2;
    }
}
