using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CaptureRack.Audio;

[SupportedOSPlatform("windows")]
internal sealed class WasapiSpeakerBackend : ISpeakerBackend
{
    public IReadOnlyList<PlaybackDevice> ListDevices() => PlaybackDevices.List();

    public void Render(SpeakerPlaybackSession session, string deviceId, int sampleRate, CancellationToken cancellation)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = PlaybackDevices.Open(enumerator, deviceId);
        Render(enumerator, device, deviceId, session, sampleRate, cancellation);
    }

    private static void Render(MMDeviceEnumerator enumerator, MMDevice device, string id, SpeakerPlaybackSession session, int rate, CancellationToken cancellation)
    {
        using var ready = new AutoResetEvent(false);
        using var client = device.CreateAudioClient();
        client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.EventCallback |
            AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
            TimeSpan.FromMilliseconds(40).Ticks, 0, new WaveFormat(rate, 16, 2), Guid.Empty);
        client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle());
        var render = client.AudioRenderClient;
        var clock = client.AudioClockClient;
        ulong frequency = clock.Frequency;
        if (frequency == 0) throw new InvalidOperationException("Invalid WASAPI audio clock frequency.");
        int capacity = client.BufferSize;
        var timeline = new WasapiPlayback.MediaTimeline(rate);
        long nextDeviceCheck = Environment.TickCount64 + 1000;
        string endpoint = device.ID;
        WaitHandle[] signals = [ready, cancellation.WaitHandle];
        client.Start();
        session.MarkPlaying();
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                if (id.Length == 0 && Environment.TickCount64 >= nextDeviceCheck)
                {
                    using var current = PlaybackDevices.Open(enumerator, id);
                    if (current.ID != endpoint) break;
                    nextDeviceCheck = Environment.TickCount64 + 1000;
                }

                int padding = client.CurrentPadding;
                bool clockValid = clock.GetPosition(out ulong position, out _);
                long played = (long)((UInt128)position * (uint)rate / frequency);
                Volatile.Write(ref session.PlayedTicks, timeline.Read(clockValid, played));

                int available = capacity - padding;
                int copied = 0;
                while (!cancellation.IsCancellationRequested && session.Take(available - copied, out var bytes, out var mediaEnd, out int trailing))
                {
                    int frames = bytes.Count / 4;
                    var pointer = render.GetBuffer(frames);
                    Marshal.Copy(bytes.Array!, bytes.Offset, pointer, bytes.Count);
                    render.ReleaseBuffer(frames, AudioClientBufferFlags.None);
                    if (clockValid && mediaEnd is { } end)
                    {
                        long start = played + padding + copied;
                        timeline.Add(start, frames, end.Ticks, trailing);
                    }
                    copied += frames;
                }
                WaitHandle.WaitAny(signals, 100);
            }
        }
        finally { client.Stop(); }
    }
}
