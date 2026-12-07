using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CaptureRack.QualityControl;

namespace CaptureRack.Recording;

internal static class NativeRecordingContainer
{
    internal static string[] Extensions(bool preferTransportStream, bool mpeg2 = false) =>
        RecordingEncoding.ContainerExtensionsFor(preferTransportStream, mpeg2);

    internal static async Task<string> FinalizeAsync(string stagingPath, string mkvPath, bool preferTransportStream,
        (string? FfmpegPath, string? FfprobePath) tools, Action<NativeContainerAttempt>? progress = null, bool mpeg2 = false)
    {
        void Report(string container, NativeContainerStatus status, string? detail = null) =>
            progress?.Invoke(new(container.TrimStart('.').ToUpperInvariant(), status, detail));
        if (tools is { FfmpegPath: { } ffmpeg, FfprobePath: { } ffprobe })
        {
            MediaSignature? source = null;
            foreach (var extension in Extensions(preferTransportStream, mpeg2)[..^1])
            {
                var target = Path.ChangeExtension(mkvPath, extension);
                if (Path.Exists(target) || HasRecordingReport(target))
                {
                    Report(extension, NativeContainerStatus.PathExists);
                    continue;
                }
                Report(extension, NativeContainerStatus.Trying);

                var candidate = target + "." + Guid.NewGuid().ToString("N") + ".partial";
                try
                {
                    source ??= await InspectAsync(ffmpeg, ffprobe, stagingPath, mpeg2).ConfigureAwait(false);
                    if (source is null)
                    {
                        Report(extension, NativeContainerStatus.SourceUnverifiable);
                        break;
                    }
                    string[] colorOptions = extension is ".mov" or ".mp4" && source.HasExplicitRange
                        ? ["-movflags", "+write_colr"] : [];
                    string[] audioTiming = mpeg2 && source.AudioCodec is "aac" or "mp2"
                        ? await Mp4AudioTimingAsync(ffprobe, stagingPath, source.AudioCodec).ConfigureAwait(false) : [];
                    var muxer = extension == ".ts" ? "mpegts" : extension[1..];
                    var result = await RunToolAsync(ffmpeg, ["-nostdin", "-v", "error", "-xerror", "-n",
                        "-copyts", "-i", stagingPath, "-map", "0:v:0", "-map", "0:a:0?", "-c", "copy", .. colorOptions, .. audioTiming,
                        "-fflags", "-autobsf", "-avoid_negative_ts", "disabled", "-f", muxer, candidate], captureDiagnostics: true)
                        .ConfigureAwait(false);
                    if (!result.Success)
                    {
                        Report(extension, NativeContainerStatus.MuxFailed, result.Diagnostics);
                        continue;
                    }

                    Report(extension, NativeContainerStatus.Verifying);
                    var actual = await InspectAsync(ffmpeg, ffprobe, candidate, mpeg2).ConfigureAwait(false);
                    if (actual is null || source != actual)
                    {
                        Report(extension, actual is null ? NativeContainerStatus.CandidateUnverifiable : NativeContainerStatus.SignatureMismatch);
                        continue;
                    }

                    using (var output = new FileStream(candidate, FileMode.Open, FileAccess.Write))
                        output.Flush(flushToDisk: true);
                    if (HasRecordingReport(target))
                    {
                        Report(extension, NativeContainerStatus.PathExists);
                        continue;
                    }
                    RecordingFile.Publish(candidate, target);
                    TryDelete(stagingPath);
                    Report(extension, NativeContainerStatus.Selected);
                    return target;
                }
                catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or JsonException)
                {
                    Report(extension, NativeContainerStatus.IoFailed, error.Message);
                }
                finally { TryDelete(candidate); }
            }
        }

        else
            Report(".mkv", NativeContainerStatus.ToolsUnavailable);

        if (HasRecordingReport(mkvPath))
            throw new IOException($"A recording report already exists for {mkvPath}.");
        RecordingFile.Publish(stagingPath, mkvPath);
        Report(".mkv", NativeContainerStatus.Selected);
        return mkvPath;
    }

    private static bool HasRecordingReport(string path) =>
        Path.Exists(NativeCaptureReport.PathFor(path)) || Path.Exists(path + ".encoding.json");

    private static async Task<string[]> Mp4AudioTimingAsync(string ffprobe, string path, string codec)
    {
        // Matroska timestamps are rounded to milliseconds, but encoder delay is measured in samples.
        // Preserve an explicitly trimmed start at zero without moving a deliberately offset track.
        var json = await RunAsync(ffprobe, "-v", "error", "-select_streams", "a:0", "-read_intervals", "%+#1",
            "-show_entries", "stream=sample_rate:packet=pts_time:packet_side_data=skip_samples", "-of", "json", path).ConfigureAwait(false);
        if (json is null) return [];
        using var info = JsonDocument.Parse(json);
        if (!info.RootElement.TryGetProperty("packets", out var packets) || !info.RootElement.TryGetProperty("streams", out var tracks))
            return [];
        var packet = packets.EnumerateArray().FirstOrDefault();
        var stream = tracks.EnumerateArray().FirstOrDefault();
        if (packet.ValueKind != JsonValueKind.Object || !packet.TryGetProperty("pts_time", out var pts) ||
            !decimal.TryParse(pts.GetString(), CultureInfo.InvariantCulture, out var seconds) ||
            stream.ValueKind != JsonValueKind.Object || !stream.TryGetProperty("sample_rate", out var rate) ||
            !int.TryParse(rate.GetString(), out int hz) || hz <= 0) return [];

        int delay = 0;
        if (packet.TryGetProperty("side_data_list", out var sideData))
            foreach (var side in sideData.EnumerateArray())
                if (side.TryGetProperty("skip_samples", out var skip) && skip.TryGetInt32(out delay)) break;
        if (delay == 0)
        {
            // Without a declared trim the negative audio prefix is playable. Shift both tracks
            // equally so that an MP4 edit list does not discard those samples at time zero.
            return seconds < 0 ? ["-output_ts_offset", (-seconds).ToString(CultureInfo.InvariantCulture)] : [];
        }
        if (Math.Abs(seconds * hz + delay) > hz / 2000m) return [];
        int samplesPerPacket = codec == "aac" ? 1024 : 1152;
        var timing = FormattableString.Invariant($"setts=time_base=1/{hz}:prescale=1:ts=TS-STARTPTS-{delay}:duration={samplesPerPacket}");
        return ["-bsf:a", timing, "-movie_timescale", hz.ToString(CultureInfo.InvariantCulture)];
    }

    private static async Task<MediaSignature?> InspectAsync(string ffmpeg, string ffprobe, string path, bool mpeg2)
    {
        var json = await RunAsync(ffprobe, "-v", "error", "-show_entries",
            "stream=codec_type,codec_name,codec_tag_string,pix_fmt,width,height,sample_rate,channels,bits_per_sample,field_order,sample_aspect_ratio,color_range,color_space,color_transfer,color_primaries,chroma_location",
            "-of", "json", path).ConfigureAwait(false);
        if (json is null)
            return null;

        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("streams", out var tracks)) return null;
        var streams = tracks.EnumerateArray()
            .Select(stream => stream.EnumerateObject().ToDictionary(entry => entry.Name, entry => entry.Value.ToString()))
            .ToArray();
        if (streams.Length is < 1 or > 2 || !streams.Any(s => s.GetValueOrDefault("codec_type") == "video") ||
            streams.Any(s => s.GetValueOrDefault("codec_type") is not ("video" or "audio")
                || !s.ContainsKey("codec_name")))
            return null;

        var video = streams.First(stream => stream["codec_type"] == "video");
        if (mpeg2 && video.GetValueOrDefault("field_order") is "bt" or "bb" or "tb" or "tt")
        {
            // Matroska and MP4 can report different coded/display order for the same MPEG-2
            // payload. Compare the decoded field flags as well as the full compressed video hash.
            var frames = await RunAsync(ffprobe, "-v", "error", "-select_streams", "v:0", "-read_intervals", "%+#16",
                "-show_frames", "-show_entries", "frame=interlaced_frame,top_field_first", "-of", "json", path).ConfigureAwait(false);
            if (frames == null) return null;
            using var sample = JsonDocument.Parse(frames);
            if (!sample.RootElement.TryGetProperty("frames", out var decodedFrames)) return null;
            var first = decodedFrames.EnumerateArray().FirstOrDefault();
            if (first.ValueKind != JsonValueKind.Object || !first.TryGetProperty("interlaced_frame", out var interlaced) ||
                !first.TryGetProperty("top_field_first", out var topFirst)) return null;
            video["field_order"] = $"{interlaced}:{topFirst}";
        }

        var audio = streams.FirstOrDefault(s => s["codec_type"] == "audio");
        if (audio is not null)
        {
            try
            {
                audio["codec_name"] = await QcReports.ResolveAudioCodecAsync(ffprobe, path, audio["codec_name"],
                    audio.GetValueOrDefault("codec_tag_string") ?? "", CancellationToken.None).ConfigureAwait(false);
            }
            catch (InvalidOperationException) { return null; } // FFprobe could not identify the audio packet.
        }
        foreach (var stream in streams) stream.Remove("codec_tag_string");
        // Hash the full encoded payload of each stream, independently of packet boundaries.
        var hash = await RunAsync(ffmpeg, ["-nostdin", "-v", "error", "-xerror", "-i", path, "-map", "0:v:0",
            "-map", "0:a:0?", "-c", "copy", "-f", "streamhash", "-hash", "sha256", "-"]).ConfigureAwait(false);
        var payloadHashes = ParseStreamHashes(hash, streams.Length);
        if (payloadHashes is null)
            return null;
        var layout = string.Join('\n', streams.Select(s => string.Join('|',
            s.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={Normalize(p.Key, p.Value)}"))));
        // Container metadata can change the decoded result without changing the stored bytes,
        // for example the row orientation of Windows RGB bitmaps.
        var decoded = await RunAsync(ffmpeg, "-nostdin", "-v", "error", "-xerror", "-i", path,
            "-map", "0:v:0", "-frames:v", "1", "-c:v", "rawvideo", "-threads:v", "1",
            "-f", "framehash", "-format_version", "1", "-hash", "sha256", "-").ConfigureAwait(false);
        var frame = decoded?.Split('\n').FirstOrDefault(line => line.StartsWith("0,", StringComparison.Ordinal));
        // With lossy audio, remuxers can introduce edit lists or discard padding without changing packet bytes.
        string? decodedAudio = null;
        if (streams.Any(s => s.GetValueOrDefault("codec_name") is "aac" or "mp2"))
        {
            // Use the same Layer II decoder even when the MP4 descriptor is reported as MP3.
            string[] decoderOptions = audio?["codec_name"] == "mp2" ? ["-c:a", "mp2"] : [];
            decodedAudio = await RunAsync(ffmpeg, ["-nostdin", "-v", "error", "-xerror", .. decoderOptions, "-i", path,
                "-map", "0:a:0", "-c:a", "pcm_s32le", "-f", "hash", "-hash", "sha256", "-"]).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(decodedAudio))
                return null;
        }
        return frame is null ? null : new MediaSignature(layout, payloadHashes, frame[(frame.LastIndexOf(',') + 1)..].Trim(), decodedAudio,
            streams.Any(s => s.GetValueOrDefault("color_range") is "tv" or "pc"), audio?.GetValueOrDefault("codec_name"));
    }

    internal static string? ParseStreamHashes(string? output, int streamCount)
    {
        if (output is null || streamCount < 1) return null;
        var hashes = new List<string>(streamCount);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // streamhash v2 adds comment headers, including container-specific time bases and codec data.
            if (line.StartsWith('#')) continue;
            // v2 can append S=... and checksums for packet side data after the payload checksum.
            var fields = line.Split(',', 4, StringSplitOptions.TrimEntries);
            if (fields.Length < 3 || (fields.Length == 4 && !fields[3].StartsWith("S=", StringComparison.Ordinal)) ||
                !int.TryParse(fields[0], out int index) || index != hashes.Count) return null;
            string hash = fields[2];
            if (hash.StartsWith("SHA256=", StringComparison.Ordinal)) hash = hash[7..];
            if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit)) return null;
            hashes.Add(hash);
        }
        return hashes.Count == streamCount ? string.Join('\n', hashes) : null;
    }

    private static string Normalize(string key, string value) =>
        key == "sample_aspect_ratio" && value == "N/A" ? "1:1" : value;

    internal static async Task<string> ReadEncoderListAsync(string executable)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var result = await RunToolAsync(executable, ["-hide_banner", "-encoders"],
                captureDiagnostics: true, timeout.Token).ConfigureAwait(false);
            return result.Success ? result.Output : throw new IOException($"FFmpeg could not list its installed encoders. {result.Diagnostics}");
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new IOException("FFmpeg timed out while listing its installed encoders.");
        }
    }

    private static async Task<string?> RunAsync(string executable, params string[] args)
    {
        var result = await RunToolAsync(executable, args, captureDiagnostics: false).ConfigureAwait(false);
        return result.Success ? result.Output : null;
    }

    private static async Task<ToolResult> RunToolAsync(string executable, string[] args, bool captureDiagnostics, CancellationToken cancellation = default)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException($"Could not start {executable}.");
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = ReadDiagnosticsAsync(process.StandardError, captureDiagnostics ? 2048 : 0);
        try { await process.WaitForExitAsync(cancellation).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            await Task.WhenAll((Task)stdout, stderr).ConfigureAwait(false);
            throw;
        }
        return new(process.ExitCode == 0, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
    }

    private static async Task<string?> ReadDiagnosticsAsync(StreamReader reader, int limit)
    {
        var text = new StringBuilder(limit);
        var buffer = new char[2048];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
            text.Append(buffer, 0, Math.Min(count, limit - text.Length));
        return text.Length == 0 ? null : text.ToString().Trim();
    }

    private sealed record ToolResult(bool Success, string Output, string? Diagnostics);

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private sealed record MediaSignature(string Layout, string Hash, string FirstFrameHash, string? DecodedAudioHash, bool HasExplicitRange, string? AudioCodec);
}
