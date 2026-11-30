using System.Globalization;
using System.Text.Json;
using CaptureRack.Audio;
using CaptureRack.Monitoring.Session;
using CaptureRack.DeckLink;

// The independent verifier records the OS endpoint. Commands operate one continuous receiver.
var backend = SpeakerBackends.Create();
Console.WriteLine(JsonSerializer.Serialize(backend.ListDevices()));
using var speaker = new SpeakerMonitor(backend) { Volume = 1 };
await using var receiver = TestSignalMonitorSession.Start(TestSignalScenario.MultiChannel, speaker, AudioMonitorRoute.Default);
while (Console.ReadLine() is { } line)
{
    var parts = line.Split(' ', 2);
    switch (parts[0])
    {
        case "default": speaker.DeviceId = ""; break;
        case "device": speaker.DeviceId = parts[1]; break;
        case "start": speaker.Enabled = true; break;
        case "stop": speaker.Enabled = false; break;
        case "volume": speaker.Volume = double.Parse(parts[1], CultureInfo.InvariantCulture); break;
        case "pair": receiver.MonitorRoute = AudioMonitorRoute.Pair(int.Parse(parts[1], CultureInfo.InvariantCulture)); break;
        case "status": break;
        case "exit": return;
        default: throw new ArgumentException(line);
    }
    Console.WriteLine(speaker.State);
}
