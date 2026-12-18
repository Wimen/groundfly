using System.Buffers.Binary;
using Groundfly.Core;

internal static class SpeechOnsetTests
{
    const int Rate = 16000;
    const int Lead = 2 * Rate;

    // An exact number of 150 Hz cycles in a 40 ms block. Repetition is
    // continuous, including when a provider test sends audio in a burst.
    internal static readonly byte[] Background = Signal(40, i => Tone(i, 150, 0.016));

    static double Tone(int i, int hz, double rms) =>
        rms * Math.Sqrt(2) * Math.Sin(2 * Math.PI * hz * i / Rate);

    static byte[] Signal(int ms, Func<int, double> sample)
    {
        var bytes = new byte[ms * 32];
        for (int i = 0; i < bytes.Length / 2; ++i)
        {
            var value = Math.Clamp(Math.Round(32768 * sample(i)), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2 * i), (short)value);
        }
        return bytes;
    }

    static List<int> Starts(byte[] pcm, int blockMs)
    {
        var onset = new SpeechOnset();
        var starts = new List<int>();
        for (int i = 0; i < pcm.Length;)
        {
            int length = Math.Min(blockMs * 32, pcm.Length - i);
            var start = onset.Push(pcm.AsSpan(i, length));
            i += length;
            if (start) starts.Add(i / 2 - onset.VoicedSamples);
        }
        return starts;
    }

    static byte[] Fixture(string file)
    {
        var data = File.ReadAllBytes(file);
        if (!data.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !data.AsSpan(36, 4).SequenceEqual("data"u8) ||
            BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(20)) != 1 ||
            BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(22)) != 1 ||
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(24)) != Rate ||
            BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(34)) != 16 ||
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(40)) != data.Length - 44)
            throw new InvalidDataException("Expected a 16 kHz mono PCM16 fixture");
        return data[44..];
    }

    internal static void Run(Action<bool, string> check)
    {
        // A count alone lets any extra or stale clip hide a missing command.
        string[] required = [
            "blue-bar", "orange-bar", "meeting", "speech-vision", "text-size",
            "launch-browser", "launch-notepad", "initial-title", "revised-title", "final-title",
            "note-title", "note-append", "note-newline", "note-revise",
            "switch-notepad", "task-pause", "task-continue", "task-stop"
        ];
        var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "TestAudio"), "*.wav").Order().ToArray();
        var missing = required.Except(files.Select(Path.GetFileNameWithoutExtension)).ToArray();
        check(missing.Length == 0, missing.Length == 0
            ? $"interrupt tests include all {files.Length} Mandarin voice clips"
            : "missing Mandarin voice fixtures: " + string.Join(", ",missing));
        var fixtures = files.Select(Fixture).ToArray();
        foreach (var action in Enum.GetValues<DesktopAction>())
        {
            bool guide = action is DesktopAction.Point or DesktopAction.Annotation or DesktopAction.ScreenNote or DesktopAction.Explain;
            bool foreground = action is DesktopAction.OpenApp or DesktopAction.Switch;
            int normal = guide ? 0 : foreground ? 650 : 850;
            check(PreviewTiming.For(action) == normal && PreviewTiming.For(action, -1) == normal &&
                PreviewTiming.For(action, PreviewTiming.Fast) == (guide ? 0 : 430) &&
                PreviewTiming.For(action, PreviewTiming.Slow) == (guide ? 0 : 1500),
                $"{action} preview keeps the selected pace with a bounded fallback and immediate visual guidance");
        }
        foreach (int block in new[] { 20, 40, 80 })
        {
            string suffix = $" ({block} ms blocks)";
            // At 40 ms per packet a tap can straddle two packets, and at
            // 80 ms it can fit inside a single one. Neither is 80 ms of speech.
            foreach (int duration in new[] { 12, 40, 60 })
            {
                var quietTaps = Signal(4000, i => i % (453 * 16) < duration * 16 ? Tone(i, 320, 0.06) : 0);
                check(Starts(quietTaps, block).Count == 0, $"{duration} ms repeated taps in quiet do not revoke a preview" + suffix);
                var random = new Random(2);
                var noisyTaps = Signal(4000, i => (random.NextDouble() * 2 - 1) * 0.016 * Math.Sqrt(3) +
                    (i > Rate && i % (453 * 16) < duration * 16 ? Tone(i, 320, 0.06) : 0));
                check(Starts(noisyTaps, block).SequenceEqual([0]),
                    $"{duration} ms repeated taps on broadband noise do not cause a second onset" + suffix);
            }
            var quietRandom = new Random(21);
            var quietWord = Signal(4000, i => (quietRandom.NextDouble() * 2 - 1) * 0.016 * Math.Sqrt(3) +
                (i - Lead is >= 0 and < 4800 ? Tone(i, 380, 0.013) : 0));
            check(Starts(quietWord, block) is [0, >= Lead and < Lead + 1600],
                "a sustained soft voiced rise interrupts over steady broadband sound" + suffix);
            var bed = Signal(4000, i => Tone(i, 150, 0.016));
            check(Starts(bed, block).SequenceEqual([0]) && Starts(Signal(4000, _ => 0.08), block).Count == 0,
                "a steady tone causes at most one start and a DC offset causes none" + suffix);
            var step = Signal(4000, i => Tone(i, 180, i < Lead ? 0.014 : 0.045));
            check(Starts(step, block).SequenceEqual([0]), "a louder sustained low tone does not restart a turn" + suffix);
            var slower = Signal(4000, i => Tone(i, 150, i < Lead ? 0.04 : 0.018));
            check(Starts(slower, block).SequenceEqual([0]), "falling background does not create an onset" + suffix);
            var brief = Signal(4000, i => Tone(i, 150, 0.016) +
                (i - Lead is >= 400 and < 1040 ? Tone(i, 320, 0.08) : 0));
            check(Starts(brief, block).SequenceEqual([0]), "a 40 ms pulse across a packet boundary is ignored after rearming" + suffix);
            var tap = Signal(4000, i => Tone(i, 150, 0.016) +
                (i - Lead is >= 80 and < 1040 ? Tone(i, 320, 0.08) : 0));
            check(Starts(tap, block).SequenceEqual([0]),
                "a 60 ms tap cannot fill an 80 ms attack across packet boundaries" + suffix);
            // Clicks every 100 ms leave no continuous 200 ms quiet interval.
            // A real rise must still revoke work and keep the original offset.
            var typing = Signal(4000, i => Tone(i, 150, 0.016) +
                (i % 1600 is >= 480 and < 640 ? Tone(i, 640, 0.08) : 0) +
                (i - Lead is >= 0 and < 3840 ? Tone(i, 320, 0.07) : 0));
            check(Starts(typing, block).SequenceEqual([0, Lead]),
                "recurring short clicks leave a real onset available over steady noise" + suffix);
            // Starts 20 ms into a packet, with a quiet interval between the
            // two requests. Use sample offsets, independent of callback time.
            var two = Signal(4000, i => Tone(i, 150, 0.016) +
                ((i - Lead - 320) is (>= 0 and < 3840) or (>= 16000 and < 19840) ? Tone(i, 320, 0.07) : 0));
            check(Starts(two, block).SequenceEqual([0, Lead + 320, Lead + Rate + 320]),
                "both renewed starts retain their exact sample offsets on a steady floor" + suffix);
            var silence = Signal(4000, i => i < Rate ? Tone(i, 140, 0.04) :
                i < Lead ? 0 : Tone(i, 140, 0.015));
            check(Starts(silence, block).SequenceEqual([0, Lead]),
                "full silence restores sensitivity to soft speech" + suffix);

            foreach (int db in new[] { -38, -36, -32 })
            {
                var scale = Math.Pow(10, db / 20d) * Math.Sqrt(3);
                int found = 0;
                foreach (var fixture in fixtures)
                {
                    var random = new Random(9);
                    var mixed = Signal(2000 + fixture.Length / 32, i =>
                        (random.NextDouble() * 2 - 1) * scale +
                        (i < Lead ? 0 : BinaryPrimitives.ReadInt16LittleEndian(fixture.AsSpan(2 * (i - Lead))) / 32768d));
                    var onsets = Starts(mixed, block);
                    if (onsets.Count >= 2 && onsets[0] == 0 && onsets[1] >= Lead && onsets[1] < Lead + Rate)
                        ++found;
                }
                check(found == fixtures.Length,
                    $"all {found}/{fixtures.Length} clips rearm within a second over {db} dBFS synthetic noise" + suffix);
            }
        }
    }
}
