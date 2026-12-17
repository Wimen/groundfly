using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using Groundfly.Core;

namespace Groundfly.Windows;

internal sealed class PushSpeechException(string message, MicrophoneIssue issue = MicrophoneIssue.None) : Exception(message)
{
    internal MicrophoneIssue Issue { get; } = issue;
}

// This path uses a private in-process SAPI recognizer. The input is a finite
// mono PCM stream. No shared recognizer, system settings or cloud profile.
internal static class PushSpeech
{
    const int BytesPerSecond = 16_000 * 2;
    const int Limit = 8 * BytesPerSecond;
    const string Missing = "本机无可用的简体中文语音识别器。可键入指令或使用 Voice。";
    const string Device = "麦克风不可用。请检查权限或键入指令。";
    const string Failed = "本地识别未完成。可键入指令或使用 Voice。";

    internal static Task<string?> ListenAsync(Task release,CancellationToken ct)
    {
        var issue = MicrophoneAccess.Check();
        return issue == MicrophoneIssue.None ? ListenAsync(release,ct,Open,DeviceCapture.Record)
            : Task.FromException<string?>(new PushSpeechException(Device, issue));
    }

    internal interface IDictation : IDisposable
    {
        Task<bool> ReadAsync(Stream pcm,Transcript result,CancellationToken ct);
    }

    // Do not return the first good phrase if a correction, failed phrase or
    // another sentence follows it. The command parser still owns the meaning.
    internal sealed class Transcript
    {
        string? value;
        bool invalid;

        internal void Reject() => invalid = true;

        internal void Add(string? text,float confidence)
        {
            if (value != null || text == null || !DesktopCommand.Literal(text,128) ||
                confidence is not (>= .80f and <= 1f))
            {
                Reject();
                return;
            }
            value = text.Trim();
            if (MarkStyle.Parse(value) != null || MarkStyle.Note(value) != null) return;
            var compact = string.Concat(value.Where(c => !char.IsWhiteSpace(c)));
            if (compact[^1] is '。' or '！' or '!' or '.') compact = compact[..^1];
            if (compact.Length == 0 || compact.IndexOfAny(['。','！','!','.','?','？',';','；','…']) >= 0 ||
                new[]{"不","别","先停","停止","打住","等等","等一下","算了","取消","撤销","还是","然后","接着"}.Any(compact.Contains) ||
                new[]{"再","改成","换成","改为"}.Any(s => compact.LastIndexOf(s,StringComparison.Ordinal) > 0) ||
                compact.IndexOfAny(['，',',']) >= 0 && InstantCommand.Parse(value) == null)
                Reject();
        }

        internal string? Final(bool complete) => complete && !invalid ? value : null;
    }

    // A test can substitute the microphone and the recognizer independently.
    // Keep SAPI creation, events and cleanup off the WPF dispatcher.
    internal static Task<string?> ListenAsync(Task release,CancellationToken ct,
        Func<IDictation?> open,Func<CancellationToken,IAsyncEnumerable<byte[]>> record,
        int holdMilliseconds = 8000) => Task.Run(async () =>
    {
        string problem = Missing;
        // Append silence for endpoint detection without extending capture.
        var samples = new byte[Limit + BytesPerSecond / 2];
        try
        {
            if (release.IsCompleted) return null;
            using var decoder = open() ?? throw new InvalidOperationException();
            ct.ThrowIfCancellationRequested();
            if (release.IsCompleted) return null;

            problem = Device;
            int length = 0;
            using (var mic = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                mic.CancelAfter(Math.Clamp(holdMilliseconds,1,8000));
                async Task Collect()
                {
                    await foreach (var block in record(mic.Token))
                    {
                        mic.Token.ThrowIfCancellationRequested();
                        if (block.Length == 0 || block.Length % 2 != 0) throw new InvalidDataException();
                        if (block.Length >= Limit - length) return;
                        block.CopyTo(samples,length);
                        length += block.Length;
                    }
                }
                var audio = Collect();
                await Task.WhenAny(audio,release);
                bool released = release.IsCompletedSuccessfully && !audio.IsCompleted && !mic.IsCancellationRequested;
                mic.Cancel();
                try { await audio; }
                catch (OperationCanceledException) when (mic.IsCancellationRequested) { }
                ct.ThrowIfCancellationRequested();
                // A timeout, truncated phrase or unexpected end is never a command.
                if (!released || length < BytesPerSecond / 4) return null;
            }

            problem = Failed;
            using var stream = new MemoryStream(samples,0,length + BytesPerSecond / 2,writable:false);
            var result = new Transcript();
            var complete = await decoder.ReadAsync(stream,result,ct);
            ct.ThrowIfCancellationRequested();
            return result.Final(complete);
        }
        catch (Exception error)
        {
            ct.ThrowIfCancellationRequested();
            // Provider and device exceptions can contain private text or names.
            throw new PushSpeechException(problem, MicrophoneAccess.Failure(error));
        }
        finally { Array.Clear(samples); }
    },ct);

    internal static bool Compatible(string culture,string id) =>
        string.Equals(culture,"zh-CN",StringComparison.OrdinalIgnoreCase) &&
        id.StartsWith("MS-2052-",StringComparison.OrdinalIgnoreCase);

    static IDictation? Open()
    {
        var installed = SpeechRecognitionEngine.InstalledRecognizers();
        try
        {
            foreach (var info in installed)
            {
                if (!Compatible(info.Culture.Name,info.Id)) continue;
                SpeechRecognitionEngine? engine = null;
                try
                {
                    engine = new SpeechRecognitionEngine(info);
                    engine.LoadGrammar(new DictationGrammar());
                    return new Local(engine);
                }
                catch (Exception) { engine?.Dispose(); }
            }
            return null;
        }
        finally { foreach (var info in installed) info.Dispose(); }
    }

    sealed class Local(SpeechRecognitionEngine engine) : IDictation
    {
        public void Dispose() => engine.Dispose();

        public async Task<bool> ReadAsync(Stream pcm,Transcript result,CancellationToken ct)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            engine.SpeechRecognized += (_,e) =>
            {
                try { result.Add(e.Result.Text,e.Result.Confidence); }
                catch (Exception) { result.Reject(); }
            };
            engine.SpeechRecognitionRejected += (_,_) => result.Reject();
            engine.RecognizeCompleted += (_,e) =>
            {
                if (e.Error != null) done.TrySetException(new InvalidOperationException());
                else done.TrySetResult(!e.Cancelled && e.InputStreamEnded && !e.InitialSilenceTimeout && !e.BabbleTimeout);
            };
            engine.SetInputToAudioStream(pcm,new SpeechAudioFormatInfo(16_000,AudioBitsPerSample.Sixteen,AudioChannel.Mono));
            ct.ThrowIfCancellationRequested();
            engine.RecognizeAsync(RecognizeMode.Multiple);
            try { return await done.Task.WaitAsync(TimeSpan.FromSeconds(8),ct); }
            finally { if (!done.Task.IsCompleted) engine.RecognizeAsyncCancel(); }
        }
    }
}
