using System.IO;
using System.Runtime.InteropServices;

namespace WeeklyMeter;

// Mix all the balloons crossed in one pointer sample into a single short cue.
// Use a separate output from SoundPlayer so a pop never cuts off the reset chime.
internal static class BalloonPop
{
    private const int Rate = 48000;
    private static readonly double[] Speeds = [1, 1.075, .94, 1.035, .97, 1.105];
    private static readonly Lazy<short[]> Sample = new(() => ReadSample("Pop"));
    private static readonly Lazy<short[]> Merge = new(() => ReadSample("Merge"));
    private static readonly Lazy<short[]> Split = new(() => ReadSample("Split"));
    // Five separately trimmed latex movements, each padded to 340 ms.
    internal const int RubCount = 5;
    private const int RubFrames = Rate * 340 / 1000;
    private static readonly Lazy<short[]> Rub = new(() => ReadSample("Rub", RubCount));
    private static readonly SemaphoreSlim Voices = new(6, 6);
    private static int pitch, lastRub = -1;

    internal static void Play(int hits, int volume)
    {
        if (hits <= 0) return;
        int first = pitch;
        pitch = (pitch + hits) % Speeds.Length;
        Queue(() => Render(hits, first), volume);
    }

    internal static short[] MergeSample => Merge.Value;
    internal static short[] SplitSample => Split.Value;
    internal static void PlayMerge(int volume) => Queue(() => MergeSample, volume);
    internal static void PlaySplit(int volume) => Queue(() => SplitSample, volume);
    internal static void PlayRub(int volume, double speed)
    {
        int take = NextRub(lastRub);
        lastRub = take;
        Queue(() => RenderRub(speed, take), volume);
    }

    internal static int NextRub(int previous) =>
        previous < 0 ? Random.Shared.Next(RubCount) : (previous + Random.Shared.Next(1, RubCount)) % RubCount;

    // Keep the natural timing of each brush and follow the impact with level.
    internal static short[] RenderRub(double speed, int take)
    {
        var source = Rub.Value.AsSpan(take * RubFrames, RubFrames);
        double gain = .49 + .5 * Math.Clamp(speed / 190, 0, 1);
        var result = new short[RubFrames];
        for (int i = 0; i < result.Length; i++)
            result[i] = (short)(gain * source[i]);
        return result;
    }

    // At the default setting existing sounds keep their original level.
    internal static void Scale(Span<short> samples, int volume)
    {
        if (volume == 70) return;
        double gain = Math.Pow(Math.Clamp(volume, 0, 100) / 70d, 1.7);
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)Math.Clamp(samples[i] * gain, short.MinValue, short.MaxValue);
    }

    private static void Queue(Func<short[]> samples, int volume)
    {
        if (volume <= 0 || !Voices.Wait(0)) return;
        _ = Task.Run(() =>
        {
            try
            {
                var pcm = samples();
                if (volume != 70)
                {
                    pcm = (short[])pcm.Clone();
                    Scale(pcm, volume);
                }
                Output(pcm);
            }
            catch (Exception e) when (e is IOException or DllNotFoundException or EntryPointNotFoundException)
            {
                // A missing sound or audio device must not interrupt the overlay.
            }
            finally { Voices.Release(); }
        });
    }

    private static short[] ReadSample(string name, int count = 1)
    {
        using var stream = typeof(BalloonPop).Assembly.GetManifestResourceStream($"WeeklyMeter.{name}.wav")
            ?? throw new FileNotFoundException("Missing balloon sound.");
        // The embedded sample is a canonical 44-byte WAV header and mono PCM16.
        Span<byte> header = stackalloc byte[44];
        stream.ReadExactly(header);
        int bytes = BitConverter.ToInt32(header[40..]);
        if (!header[..4].SequenceEqual("RIFF"u8) || !header[36..40].SequenceEqual("data"u8) ||
            BitConverter.ToInt16(header[20..]) != 1 || BitConverter.ToInt16(header[22..]) != 1 ||
            BitConverter.ToInt32(header[24..]) != Rate || BitConverter.ToInt16(header[34..]) != 16 ||
            bytes < 4 || bytes > Rate * count || bytes % 2 != 0 ||
            (count > 1 && bytes != count * RubFrames * 2)) throw new IOException("Unexpected bubble sound format.");
        var samples = new short[bytes / 2];
        stream.ReadExactly(MemoryMarshal.AsBytes(samples.AsSpan()));
        return samples;
    }

    internal static double Spacing(int hits) => hits < 2 ? 0 : Math.Min(.024, .12 / (hits - 1));

    internal static short[] Render(int hits, int first)
    {
        var source = Sample.Value;
        int spacing = (int)(Rate * Spacing(hits));
        // Keep the first attack distinct when many balloons burst together.
        double following = Math.Sqrt(spacing / (Rate * .024));
        int[] mix = new int[(hits - 1) * spacing + (int)Math.Ceiling(source.Length / Speeds.Min())];
        for (int i = 0; i < hits; i++)
        {
            double speed = Speeds[(first + i) % Speeds.Length];
            double level = i == 0 ? 1 : following;
            int dest = i * spacing;
            for (double t = 0; t < source.Length - 1; t += speed)
            {
                int k = (int)t;
                mix[dest++] += (int)(level * (source[k] + (t - k) * (source[k + 1] - source[k])));
            }
        }
        // Keep a fast sweep close in level to a single pop.
        double gain = Math.Min(1, 9200.0 / Math.Max(1, mix.Max(v => Math.Abs(v))));
        return Array.ConvertAll(mix, v => (short)(gain * v));
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct Format
    {
        internal ushort Encoding, Channels;
        internal uint SampleRate, BytesPerSecond;
        internal ushort BlockAlign, Bits, Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        internal nint Data;
        internal uint Size, Recorded;
        internal nint User;
        internal uint Flags, Loops;
        internal nint Next, Reserved;
    }

    // The driver retains pointers to the header and samples until unprepared.
    // Keep both pinned on this worker and return the device as soon as it finishes.
    internal static bool Output(short[] pcm)
    {
        var format = new Format { Encoding = 1, Channels = 1, SampleRate = Rate,
            BytesPerSecond = Rate * 2, BlockAlign = 2, Bits = 16 };
        using var completed = new AutoResetEvent(false);
        const uint callbackEvent = 0x50000;
        if (waveOutOpen(out nint device, uint.MaxValue, ref format, completed.SafeWaitHandle.DangerousGetHandle(),
                0, callbackEvent) != 0) return false;
        var samples = GCHandle.Alloc(pcm, GCHandleType.Pinned);
        var header = GCHandle.Alloc(new Header { Data = samples.AddrOfPinnedObject(),
            Size = (uint)pcm.Length * 2 }, GCHandleType.Pinned);
        nint ptr = header.AddrOfPinnedObject();
        uint size = (uint)Marshal.SizeOf<Header>();
        try
        {
            if (waveOutPrepareHeader(device, ptr, size) != 0) return false;
            completed.Reset();
            bool queued = waveOutWrite(device, ptr, size) == 0;
            if (queued && !completed.WaitOne(1200)) waveOutReset(device);
            const int stillPlaying = 33;
            int result;
            while ((result = waveOutUnprepareHeader(device, ptr, size)) == stillPlaying)
            {
                if (!completed.WaitOne(300)) waveOutReset(device);
            }
            return queued && result == 0;
        }
        finally
        {
            waveOutClose(device);
            header.Free();
            samples.Free();
        }
    }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out nint device, uint id, ref Format format,
        nint callback, nint instance, uint flags);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(nint device, nint header, uint size);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(nint device, nint header, uint size);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(nint device, nint header, uint size);
    [DllImport("winmm.dll")] private static extern int waveOutReset(nint device);
    [DllImport("winmm.dll")] private static extern int waveOutClose(nint device);
}
