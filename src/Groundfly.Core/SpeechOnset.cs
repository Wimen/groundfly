using System.Buffers.Binary;

namespace Groundfly.Core;

// This detector can revoke work and take a focus snapshot. A provider
// still has to identify an utterance and propose an action.
internal sealed class SpeechOnset
{
    const int SamplesPerMs = 16;
    internal const int Attack = 80 * SamplesPerMs;
    const int Release = 200 * SamplesPerMs;
    const int StableWindow = 480 * SamplesPerMs;
    const int MaxSpike = 60 * SamplesPerMs;
    const int SpikeBudget = 180 * SamplesPerMs;
    const double MinimumRms = 0.012;
    int voicedSamples, quietSamples;
    bool high;
    double floor = 0.0015;

    int stableSamples, belowSamples, totalSpikeSamples, spikeSamples;
    double stableMin, stableMax, background, backgroundSlope;
    bool sameTone;

    public double Level { get; private set; }
    internal int VoicedSamples => voicedSamples;

    public bool Push(ReadOnlySpan<byte> pcm)
    {
        var rms = Measure(pcm, out var slope);
        Level = Math.Clamp(rms * 9, 0, 1);

        // Preserve the quiet-room meter and packet timing. A loud packet
        // may contain a short click. Use 10 ms slices for learning the
        // background and for subsequent rises over that background.
        bool usePacket = background == 0;
        if (usePacket)
        {
            if (!high) stableSamples = 0;
            if (Observe(rms, pcm.Length / 2, slope)) return true;
            if (!high) return false;
        }

        const int bytesPerSlice = 2 * 10 * SamplesPerMs;
        while (!pcm.IsEmpty)
        {
            var slice = pcm[..Math.Min(pcm.Length, bytesPerSlice)];
            pcm = pcm[slice.Length..];
            var level = Measure(slice, out var partSlope);
            FollowBackground(level, slice.Length / 2, partSlope);
            if (usePacket || !Observe(level, slice.Length / 2, partSlope)) continue;
            // LiveCapture counts the entire packet before asking for the
            // onset offset. Include the tail after a mid-packet detection.
            voicedSamples += pcm.Length / 2;
            return true;
        }
        return false;
    }

    bool Observe(double rms, int count, double slope)
    {
        // A new rise must stand clear of the background. Once heard,
        // tolerate quieter syllables without repeatedly declaring a start.
        var threshold = background == 0 ? 3.5 * floor : (high ? 1.2 : 1.6) * background;
        if (rms < Math.Max(MinimumRms, threshold))
        {
            voicedSamples = 0;
            quietSamples += count;
            if (quietSamples >= Release)
            {
                high = false;
                if (background == 0) floor = 0.95 * floor + 0.05 * Math.Min(rms, 0.015);
            }
            return false;
        }

        // A steady low tone getting louder can mimic a second onset.
        // Suppress the rise only if every slice keeps the same low slope.
        if (!high)
            sameTone = background > 0 && (voicedSamples == 0 || sameTone) &&
                backgroundSlope is > 0 and < 0.28 && Math.Abs(backgroundSlope - slope) < 0.012;
        voicedSamples += count;
        quietSamples = 0;
        if (high || voicedSamples < Attack) return false;
        high = true;
        return !sameTone;
    }

    void FollowBackground(double rms, int count, double slope)
    {
        if (background > 0)
        {
            // A fan slowing down must not be interpreted as a new rise.
            belowSamples = rms < 0.65 * background ? belowSamples + count : 0;
            if (belowSamples >= Release)
            {
                background = rms < MinimumRms ? 0 : rms;
                backgroundSlope = slope;
                belowSamples = stableSamples = 0;
            }
        }
        // A steady signal just over MinimumRms would otherwise latch high
        // forever. Count only stable samples. Ignore short spikes (e.g. key
        // taps) but bound both their length and their total per window.
        if (high && stableSamples > 0 && rms > 1.25 * stableMin)
        {
            totalSpikeSamples += count;
            spikeSamples += count;
            if (spikeSamples <= MaxSpike && totalSpikeSamples <= SpikeBudget) return;
            stableSamples = 0;
        }
        spikeSamples = 0;
        if (!high || rms is < 0.009 or > 0.05)
        {
            stableSamples = 0;
            return;
        }
        if (stableSamples == 0 || rms * 1.25 < stableMax)
        {
            stableMin = stableMax = rms;
            stableSamples = totalSpikeSamples = 0;
        }
        stableMin = Math.Min(stableMin, rms);
        stableMax = Math.Max(stableMax, rms);
        stableSamples += count;
        if (stableSamples < StableWindow) return;
        background = (stableMin + stableMax) * 0.5;
        backgroundSlope = slope;
        stableSamples = belowSamples = totalSpikeSamples = 0;
        high = false;
        quietSamples = Release;
        voicedSamples = 0;
    }

    static double Measure(ReadOnlySpan<byte> pcm, out double slope)
    {
        double sum = 0, squares = 0, change = 0, previous = 0;
        var count = pcm.Length / 2;
        for (int i = 0; i < pcm.Length; i += 2)
        {
            var sample = BinaryPrimitives.ReadInt16LittleEndian(pcm[i..]) / 32768d;
            if (i > 0) change += (sample - previous) * (sample - previous);
            previous = sample;
            sum += sample;
            squares += sample * sample;
        }
        // Remove driver DC. The RMS of the first difference divided by
        // the signal RMS is insensitive to a pure gain change.
        var rms = Math.Sqrt(Math.Max(0, squares / count - Math.Pow(sum / count, 2)));
        slope = rms > 0 ? Math.Sqrt(change / count) / rms : 0;
        return rms;
    }
}
