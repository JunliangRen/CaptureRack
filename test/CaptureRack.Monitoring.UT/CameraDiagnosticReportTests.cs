using System.Text.Json;
using CaptureRack.Core;
using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraDiagnosticReportTests
{
    [Theory]
    [InlineData(false, 0, false)]
    [InlineData(true, 0, true)]
    [InlineData(true, 17, false)]
    public void ActiveAndStoppedPreviewExportTheSameOptionalVideoPacket(bool delivered, int bytes, bool timed)
    {
        var first = new CapturePacketInfo(bytes, timed ? TimeSpan.Zero : null, null, true);
        var report = new CameraPreviewDiagnostic<object, object, string>("active", null, null, 0, 0, 0, null)
        { FirstVideoPacket = delivered ? first : null };
        foreach (var snapshot in new[] { report, report with { State = "cancelled" } })
        {
            var json = JsonSerializer.SerializeToElement(snapshot);
            Assert.False(json.TryGetProperty("FirstAudioSample", out _));
            Assert.Equal(delivered, json.TryGetProperty("FirstVideoPacket", out var packet));
            if (delivered) Assert.Equal(first, packet.Deserialize<CapturePacketInfo>());
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void NativeReportRetainsTheV1Json(bool hasDeviceInfo, bool hasAudio, bool controlError)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(3600);
        var device = new { Name = "Camera", HardwareId = hasDeviceInfo ? "video" : null, DriverVersion = hasDeviceInfo ? "1" : null };
        var failure = new { Stage = "Inspect", HResult = "0x80004005", Message = "Unreadable" };
        var video = new { Width = 720, Height = 480 };
        var audio = hasAudio ? new { Channels = 2 } : null;
        var pick = new { Video = video, Audio = audio };
        var route = hasDeviceInfo ? new { Index = 1 } : null;
        int? formatCount = hasDeviceInfo ? 2 : null;
        var controls = hasDeviceInfo && !controlError ? new[] { new { Id = "Focus", Value = 4 } } : null;
        var tested = hasDeviceInfo ? new { NegotiatedVideo = video } : null;
        var preview = hasDeviceInfo ? new { State = "active", DecodedFrames = 3200000000L } : null;
        var old = new
        {
            ReportVersion = 1,
            Backend = "DirectShow",
            CapturedAt = now,
            ApplicationVersion = "1",
            WindowsVersion = "10",
            Device = device,
            DeviceQueryFailure = hasDeviceInfo ? null : failure,
            FormatDiscovery = new { AdvertisedFormatCount = formatCount, Failure = hasDeviceInfo ? null : failure },
            InputRoute = route,
            SelectedFormats = pick,
            CameraControls = controls,
            CameraControlFailure = controlError ? failure : null,
            Negotiation = tested,
            Sample = tested,
            Preview = preview
        };
        var current = new CameraDiagnosticReport
        {
            Backend = old.Backend,
            CapturedAt = now,
            ApplicationVersion = "1",
            WindowsVersion = "10",
            Device = device,
            DeviceQueryFailure = old.DeviceQueryFailure,
            FormatDiscovery = new(formatCount, old.FormatDiscovery.Failure),
            InputRoute = route,
            SelectedFormats = new(video, audio),
            CameraControls = controls,
            CameraControlFailure = old.CameraControlFailure,
            Negotiation = tested,
            Sample = tested,
            Preview = preview
        };
        Assert.Equal(JsonSerializer.Serialize(old), JsonSerializer.Serialize(current));
    }

    [Fact]
    public void MissingWindowsVersionIsOmittedAndAnEmptyCatalogRemainsMeasurable()
    {
        var report = new CameraDiagnosticReport
        {
            Backend = "V4L2",
            Device = "Camera",
            FormatDiscovery = new(0, null),
            SelectedFormats = new(null, null),
            CameraControls = Array.Empty<object>()
        };
        var data = JsonSerializer.SerializeToElement(report);
        Assert.False(data.TryGetProperty("WindowsVersion", out _));
        Assert.Equal(0, data.GetProperty("FormatDiscovery").GetProperty("AdvertisedFormatCount").GetInt32());
        Assert.Equal(0, data.GetProperty("CameraControls").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("SelectedFormats").GetProperty("Audio").ValueKind);
    }

    [Theory]
    [InlineData(null, "abc", StringComparison.Ordinal, null)]
    [InlineData("other", "", StringComparison.Ordinal, "other")]
    [InlineData("AbC/ABC", "abc", StringComparison.OrdinalIgnoreCase, "[device]/[device]")]
    [InlineData("abc/ABC", "abc", StringComparison.Ordinal, "[device]/ABC")]
    public void RedactsWithNativeIdentifierSemantics(string? text, string device, StringComparison comparison, string? expected)
        => Assert.Equal(expected, CameraDiagnosticReport.RedactDevice(text, device, comparison));
}
