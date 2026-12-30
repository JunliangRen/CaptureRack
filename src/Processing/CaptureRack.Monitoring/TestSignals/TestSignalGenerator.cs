using System.Globalization;
using System.Runtime.InteropServices;
using CaptureRack.DeckLink;

namespace CaptureRack.Monitoring.TestSignals;

/// <summary>Generates one NTSC v210 frame and its interleaved 32-bit monitoring PCM packet by frame index.</summary>
/// <remarks>Use from one thread. The returned spans borrow this generator's buffers until the next render.</remarks>
public sealed class TestSignalGenerator
{
    public const int Width = 720;
    public const int Height = 486;
    public const int RowBytes = ((Width + 47) / 48) * 128;
    public const int SampleRate = 48000;
    public const int FrameDuration = 1001;
    public const int TimeScale = 30000;
    public const uint FieldDominance = 0x6C6F7772; // 'lowr'
    private const int CycleFrames = 120;
    private const int Digits = 6;
    private const int DigitLeft = 39;
    private const int DigitTop = 344;
    private const int DigitWidth = 7; // In v210 groups of six pixels.
    private const int DigitHeight = 84;
    private static readonly int[] Segments = [0x3f, 0x06, 0x5b, 0x4f, 0x66, 0x6d, 0x7d, 0x07, 0x7f, 0x6f];
    private static readonly (uint Y, uint Cb, uint Cr)[] Bars =
    [
        (180, 128, 128), (162, 44, 142), (131, 156, 44), (112, 72, 58),
        (84, 184, 198), (65, 100, 212), (35, 212, 114)
    ];
    private static readonly (int Left, int Right)[] Pair1Tone = CreateTonePair(440, 0.125, 660, 0.089);
    private static readonly (int Left, int Right)[] Pair2Tone = CreateTonePair(880, 0.18, 1100, 0.14);
    private static readonly (int Left, int Right)[] Pair3Tone = CreateTonePair(330, 0.22, 550, 0.16);

    private readonly TestSignalScenario scenario;
    private readonly byte[] chart = new byte[RowBytes * Height];
    private readonly byte[] black = new byte[RowBytes * Height];
    // DeckLink's synchronous GetBytes callbacks return addresses into these reusable buffers.
    private readonly byte[] pixels = GC.AllocateUninitializedArray<byte>(RowBytes * Height, pinned: true);
    private readonly int[] samples;

    public int Channels { get; }
    public long FrameIndex { get; private set; } = -1;
    public TimeSpan Elapsed { get; private set; }
    public bool HasVideo { get; private set; }
    public bool NoInput { get; private set; }
    public long AudioTimestamp { get; private set; }
    public int AudioSampleFrames { get; private set; }
    public ReadOnlySpan<byte> VideoBytes => HasVideo ? pixels : [];
    public ReadOnlySpan<int> AudioSamples => samples.AsSpan(0, AudioSampleFrames * Channels);

    public static int ChannelCount(TestSignalScenario scenario) => scenario == TestSignalScenario.MultiChannel ? 8 : 2;

    public TestSignalGenerator(TestSignalScenario scenario)
    {
        this.scenario = scenario;
        Channels = ChannelCount(scenario);
        const int maxAudioFrames = (FrameDuration * SampleRate + TimeScale - 1) / TimeScale;
        samples = GC.AllocateUninitializedArray<int>(maxAudioFrames * Channels, pinned: true);
        for (var row = 0; row < Height; row++)
        {
            var chartRow = MemoryMarshal.Cast<byte, uint>(chart.AsSpan(row * RowBytes, RowBytes));
            var blackRow = MemoryMarshal.Cast<byte, uint>(black.AsSpan(row * RowBytes, RowBytes));
            for (var group = 0; group < Width / 6; group++)
            {
                var (y, cb, cr) = row < 324
                    ? Bars[group * Bars.Length / (Width / 6)]
                    : row < 442 ? (24u, 128u, 128u) : (16u + (uint)group * 219 / 119, 128u, 128u);
                if (scenario == TestSignalScenario.TimingFaults && group is 0 or 119)
                    (y, cb, cr) = (group == 0 ? 8u : 245u, 128u, 128u);
                FillGroup(chartRow[(group * 4)..], y, cb, cr);
                FillGroup(blackRow[(group * 4)..], 16, 128, 128);
            }
        }
    }

    public void Render(long index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        // Multiply before dividing to preserve the fractional frame cadence without cumulative rounding.
        var videoTime = (Int128)index * FrameDuration;
        Elapsed = TimeSpan.FromTicks(checked((long)(videoTime * TimeSpan.TicksPerSecond / TimeScale)));
        FrameIndex = index;
        var phase = index % CycleFrames;
        bool faults = scenario == TestSignalScenario.TimingFaults;
        HasVideo = !faults || phase != 30;
        NoInput = faults && phase is >= 45 and < 57;
        if (HasVideo)
            RenderVideo();

        var start = (long)(videoTime * SampleRate / TimeScale);
        var next = (long)((videoTime + FrameDuration) * SampleRate / TimeScale);
        AudioSampleFrames = (int)(next - start);
        var reset = faults ? (index / CycleFrames + (phase >= 70 ? 1 : 0)) * 4800 : 0;
        AudioTimestamp = start - reset;
        RenderAudio(start);
    }

    private void RenderVideo()
    {
        (NoInput ? black : chart).CopyTo(pixels, 0);
        if (NoInput)
            return;

        Span<char> number = stackalloc char[Digits];
        (FrameIndex % 1_000_000).TryFormat(number, out _, "D6", CultureInfo.InvariantCulture);
        for (var row = 0; row < DigitHeight; row++)
        {
            var line = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan((DigitTop + row) * RowBytes, RowBytes));
            for (var digit = 0; digit < Digits; digit++)
            {
                var mask = Segments[number[digit] - '0'];
                for (var column = 0; column < DigitWidth - 1; column++)
                {
                    var segment = row switch
                    {
                        < 6 => 0,
                        < 39 => column == 0 ? 5 : column == 5 ? 1 : -1,
                        < 45 => 6,
                        < 78 => column == 0 ? 4 : column == 5 ? 2 : -1,
                        _ => 3
                    };
                    if (segment >= 0 && (mask & (1 << segment)) != 0)
                        FillGroup(line[((DigitLeft + digit * DigitWidth + column) * 4)..], 220, 128, 128);
                }
            }
        }
    }

    private static void FillGroup(Span<uint> words, uint y, uint cb, uint cr)
    {
        y <<= 2;
        cb <<= 2;
        cr <<= 2;
        words[0] = cb | (y << 10) | (cr << 20);
        words[1] = y | (cb << 10) | (y << 20);
        words[2] = cr | (y << 10) | (cb << 20);
        words[3] = y | (cr << 10) | (y << 20);
    }

    private static (int Left, int Right)[] CreateTonePair(int leftHz, double leftAmplitude, int rightHz, double rightAmplitude)
    {
        var pair = new (int, int)[2400];
        for (var i = 0; i < pair.Length; i++)
            pair[i] = (Sample(i, leftHz, leftAmplitude), Sample(i, rightHz, rightAmplitude));
        return pair;
    }

    private static int Sample(int index, int frequency, double amplitude) =>
        (int)(Math.Sin(Math.Tau * index * frequency / SampleRate) * amplitude * int.MaxValue);

    private void RenderAudio(long start)
    {
        var pair2Active = Channels >= 4 && ((FrameIndex / 90) % 3) != 0; // Active 6s, quiet 3s
        var pair3Active = Channels >= 6 && ((FrameIndex / 150) % 2) == 1; // Active 5s, quiet 5s
        for (var i = 0; i < AudioSampleFrames; i++)
        {
            var offset = i * Channels;
            var toneIdx = (int)((start + i) % Pair1Tone.Length);
            var (left, right) = NoInput ? default : Pair1Tone[toneIdx];
            samples[offset] = left;
            samples[offset + 1] = right;
            if (Channels > 2)
            {
                Array.Clear(samples, offset + 2, Channels - 2);
                if (!NoInput && pair2Active)
                {
                    var (l2, r2) = Pair2Tone[toneIdx];
                    samples[offset + 2] = l2;
                    samples[offset + 3] = r2;
                }
                if (!NoInput && pair3Active)
                {
                    var (l3, r3) = Pair3Tone[toneIdx];
                    samples[offset + 4] = l3;
                    samples[offset + 5] = r3;
                }
            }
        }
    }
}
