using Groundfly.Core;
using NAudio.Wave;

namespace Groundfly.Windows;

internal static class DeviceCapture
{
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
            try { mic.StartRecording(); }
            catch (Exception error)
            {
                throw new MicrophoneStalledException(MicrophoneAccess.OpenFailure(error));
            }
        }

        protected override void Stop()
        {
            if (mic == null) return;
            using (mic) mic.StopRecording();
        }
    }
}
