# CaptureRack agent memory

This is the repository handoff for coding agents. Start with the current Git status, the owning source, and [README.md](README.md). This file records architecture decisions and the last verified state. Update the relevant section when a change ships or its verification status changes.

## Working conventions

- Target .NET 11. The production Windows app uses native WinUI 3 and XAML. Uno Desktop is a separate QC prototype with its own build entry point.
- When adding features or fixing bugs, consider reuse across native WinUI 3 on Windows and future Uno Desktop clients on Linux and macOS. Where behavior is common, prefer one implementation in the appropriate portable .NET project, with unit tests that can run without a UI or device. Keep UI framework calls, OS APIs and hardware access in the relevant frontend or platform backend.
- Save text files with CRLF in the working tree. Preserve existing package names, namespaces, CLI commands, and settings compatibility through directory moves. Tests live under `test/`.
- For commits, follow the user's Git identity using the repository-local author name and locally configured email. Keep GitHub usernames, machine-specific paths, private sample data, and credentials out of tracked files. Push or publish when the user requests it.

## Project map

| Project | Source directory | Responsibility |
| --- | --- | --- |
| CaptureRack.App | `src/UI/CaptureRack.App` | Native Windows UI, capture settings, DeckLink monitoring and recording, MOV QC |
| CaptureRack.Uno | `src/UI/CaptureRack.Uno` | Uno Skia Desktop for offline media, TS and DV QC, report viewing and export |
| CaptureRack.Probe | `src/CaptureRack.Probe` | Windows command-line entry for DeckLink, FireWire, signal diagnostics, and QC |
| CaptureRack.Core | `src/Capture/CaptureRack.Core` | Portable capture contracts, backend registry and desktop preferences |
| CaptureRack.DeckLink | `src/Capture/CaptureCards/CaptureRack.DeckLink` | Blackmagic COM interop, capture, monitoring, and current MOV writer |
| CaptureRack.DirectShow | `src/Capture/CaptureRack.DirectShow` | Windows generic DirectShow diagnostics and FireWire / MSTape source |
| CaptureRack.SignalCapture | `src/Capture/CaptureRack.SignalCapture` | Sampled signal sources and diagnostics for Domesday Duplicator and RTL-SDR |
| CaptureRack.Audio | `src/Capture/CaptureRack.Audio` | Shared-mode WASAPI speaker output and device selection |
| CaptureRack.Monitoring | `src/Processing/CaptureRack.Monitoring` | Portable preview buffers, scopes, PCM meters, channel routing, live session and workspace commands |
| CaptureRack.Recording | `src/Processing/CaptureRack.Recording` | Windows TS writer and file finalization |
| CaptureRack.QualityControl | `src/Processing/CaptureRack.QualityControl` | Portable MOV QC orchestration, TS parsing, offline analysis and QC history |
| CaptureRack.DeviceControl | `src/CaptureRack.DeviceControl` | Independent tape transport contracts |

`CaptureRack.slnx` is the main Windows solution. Build Uno directly from its project file. Put future vendor-SDK capture providers under `Capture/CaptureCards/`. Keep device-specific code near its provider and organize shared processing by the media it receives.

## Platform boundaries and sample flow

- Windows x64 is the currently supported live path for DeckLink and MSTape. The native App and Probe also build for Windows ARM64 and can run offline QC there. Check every hardware/backend combination separately before claiming ARM64 support.
- Uno uses OfflineFileQc and QcOutcome for the offline workflow on Windows, Linux X11 and macOS ARM64. Keep framework-specific dialog and dispatcher behavior in the Uno frontend. The Linux desktop test uses Xvfb and the GTK portal. The macOS packaging workflow extracts the distribution ZIP into a new directory, checks the CoreLib link and requires a visible window from the archived Apple Silicon executable. A macOS live source needs a native capture backend and device validation. MSTape, DirectShow COM, and WinUSB are Windows implementations.
- `ICaptureBackend` and `CaptureBackendRegistry` provide backend identity and lookup. The generic backend contract has typed requests, progress, and results. The native app currently resolves DeckLink directly and the FireWire CLI calls its MSTape implementation directly.
- `CaptureSampleHandler` delivers a `CaptureSample` synchronously. Its span borrows bytes from the source for the duration of that callback. Copy into owned storage before queueing or returning. The current contract carries optional stream-relative start and end timestamps and a discontinuity flag. The stream format is negotiated separately. False rejects delivery.
- `DirectShowSink` uses this contract. `TsRecording` copies accepted samples into pooled storage under a 64 MiB queue budget. Keep recording byte-preserving and report overrun explicitly. For future monitoring, bound its queue independently and signal sample gaps to a stateful decoder.
- Portable presentation consumers can reference `CaptureRack.Monitoring` for `ILiveMediaSource`, preview frames, RF FFT, scopes and meter ballistics. Keep capture-device I/O and speaker output in platform backends. The moved public types retain their namespaces and are forwarded by their original assemblies. An unchanged binary compiled against v0.9.3 resolved all six moved meter types and reproduced the same meter readings after the App and Monitoring DLLs were replaced.
- `ITransportController` in `TransportControl.cs` models supported commands and observed state separately from host capture. An accepted command and an observed state change are distinct outcomes. Device control providers for AV/C, JLIP, and other RS-232 protocols are planned.

## Development and verification

The Windows solution maps its Any CPU configuration to x64 for App and Probe. The libraries and tests use Any CPU. MSBuild verified the Debug and Release mappings and built the Release solution. The shared CaptureRack.App launch profile starts the WinUI project.

The native WinUI app enables unsafe compilation for generated WinRT and LibraryImport code. CaptureRack.Core owns desktop preferences, language selection and atomic settings-file I/O. The Windows host supplies its existing settings path, device profile reader and byte-compatible JSON writer. Windows disk-space queries live in CaptureRack.Recording and retain the UTF-16 Win32 entry point and Unicode-directory test.

When editing code, review compiler diagnostics for obsolete APIs and run both Roslyn and ReSharper inspections. For the Windows solution, run `dotnet format CaptureRack.slnx --verify-no-changes --severity info` and `jb inspectcode CaptureRack.slnx --swea --severity=SUGGESTION --output=<temporary-sarif-path>`. Use an existing JetBrains ReSharper Command Line Tools installation, or install `JetBrains.ReSharper.GlobalTools` with `dotnet tool install --tool-path` in a temporary directory and invoke `jb` from there. Keep reports outside tracked files. If either tool is unavailable or cannot load the solution, run the available checks and report the missing coverage.

Review findings from both tools together. Merge duplicates and assess each relevant recommendation against actual callers, supported platforms, public contracts, implicit uses such as reflection or XAML, and interop or resource lifetime requirements. Apply and retain targeted changes when source review and verification show that they preserve behavior and compatibility. Recheck affected diagnostics and run relevant builds or tests. Leave risky or uncertain recommendations for separate work and explain why in the handoff.

DeckLink COM and the Win32 window callbacks use runtime marshalling. Keep their declarations compatible with the current activation, casting, callback and release paths.

The main window enables raw wheel fallback over scrollable views only until native wheel messages are observed, avoiding continuous raw mouse input overhead on normal setups. The RF file picker and selectable playback path appear under the device selector in file mode. The transport bar accepts file drops. RF file progress and fullscreen clock updates are throttled independently of transport control refreshes, and seeking commits immediately on click or thumb release with a 65 ms drag debounce. RF FFT and audio PCM spectrum analysis run on coalesced background workers, paused RF inspection renders off the UI thread, RF decoder switches defer one UI turn so dropdowns close without stalling, output folder checks and settings saves run off the UI thread, and button/panel state transitions use solid window surfaces and instant feedback without hover/reveal fade lag. Window-move probes on Windows x64 previously showed higher latency than an equally sized empty WinUI window; these message timings do not measure compositor frame delivery.

Software recording selects video and audio codecs independently. After a clean stop it uses the shared MOV, MP4, MKV finalizer. Keep interrupted Matroska prefixes recoverable and bind QC and the encoding report to the actual published path. Use the selected or negotiated audio track for selector visibility and preserve more than eight channels as PCM. Windows x64 synthetic recording and QC verified interlaced ProRes 422 LT with AAC-LC (320 kb/s target) and ProRes 422 with stereo MP2 (384 kb/s). The lossy audio QC counts include encoder priming and tail padding when present.

The WinUI file picker and QC center use OfflineFileQc to route MOV, MP4, MKV, TS, TS192, M2T and DV to the existing analyzers. Windows x64 before-and-after checks of all seven formats matched displayed severity, warnings, decode counts and stream reports. QcOutcome supplies severity and localizable messages. QcHistory replaces entries by ID and keeps the newest 30 by default. QcReportFiles resolves paths on demand so reports created after a recording become available.

CaptureRack.Monitoring resolves the source's available picture and audio tracks, offered layouts, split instruments and meter visibility. The host supplies the selected source, negotiated tracks, RF monitoring state and window width. Keep the operator's requested layout when a source temporarily needs a fallback.

CaptureRack.Core owns the recording profile, codec limits, bitrate validation, capacity estimates and low-space presentation. The Windows host supplies the selected or negotiated media format, available disk space and native device rates. Preserve the preferred audio codec across track changes, including while the active recording falls back to PCM. Keep the existing recording type names and assembly forwards for binary clients.

WorkspaceCommandState translates a snapshot of the source and session into command availability and disabled-reason keys. The WinUI toolbar, fullscreen controls and keyboard command handlers share those decisions. Foreground QC and queued RF file verification have separate state. Windows x64 testing with a Domesday Duplicator 3.2 confirmed two 40 MSPS ramp FLAC recordings on one receiver session, with the second started during file verification of the first and meters advancing after stop.

Keep WinUI preview, speaker playback and recording queues independent. Preserve capture buffers before returning from borrowed sample callbacks. Treat preview skips, recording loss and unavailable telemetry as distinct observations. Report software recording failures and preserve interrupted media for QC.

DirectShowLiveSession owns the preview graph and clip lifetime on one command context. WinUI supplies the Windows JPEG decoder and presents the final media and report paths before stop or close completes. A Windows x64 WinUI comparison against v0.9.3 used synthetic YUY2 and MJPEG inputs and two consecutive seven-frame clips per format. All decoded frame hashes, timestamps and recording counts matched, and preview continued after each clip.

For supported raw DirectShow frame layouts with a legacy VIDEOINFOHEADER, use the progressive rendering default after checking matching extended media types and the Blackmagic AVStream exception. Keep conflicting flags and compressed streams unresolved when no stronger evidence exists. The original interlace flags remain available separately from fallback flags.

Windows App and Probe builds require the RID-specific RTL-SDR and libusb DLLs from `third_party/rtl-sdr`. Both build and publish include the corresponding source and notices. The x64 bundle enumerated and probed a physical RTL-SDR Blog V4 (R828D, manual VGA available) without an environment override. ARM64 device operation is unverified.

Domesday protocol-v1 identity reads retry short responses up to three total attempts. A complete mismatched identity fails immediately. Keep this handshake independent of FIFO telemetry polling. Ten consecutive WinUI refreshes on the local 3.2.0 device returned its version with no diagnostic banner.

Use MISRC-GUI upstream main when comparing RF capture behavior. Bind RF decode options to the public win-x64 Realtime package capabilities. The Windows WinUI replay with package 2.36.0-preview.ci.34 showed the PAL VHS vertical interval without the previous wide false-color band in sampled 768 x 625 Full Raster frames. Four known field gaps produced 76 to 93 ms between preview bitmap updates. A separate continuous 41-minute sample completed without a sustained stall. Release verification checks its managed and native DLLs against the official NuGet artifact. Use its post-block lock snapshot for receiver status and its signed signal planes for RF line measurements. Legacy Domesday Duplicator and protocol-v1 devices require separate endpoint and firmware checks. Gateware identity and a successful full-file verification are both required for a hardware ramp baseline.

The shared interlaced preview feed uses the FFmpeg BobWeaver (bwdif) filter with one frame of lookahead. Both field orders are checked against reference RGB frame hashes. On a Windows x64 Domesday Duplicator 3.2 PAL VHS preview at 20 MSPS, the live FFmpeg send_field process was observed and the WinUI frame counter advanced by 338 in 6.83 seconds. Software recording uses the same filter definition at frame rate.

For odd-height RF rasters, weave the longer field into even rows and derive displayed field dominance from the first temporal field and the retained crop origin. A 20 MSPS PAL VHS fixture measured 1.12 versus 0.05 lines of median absolute vertical displacement on paired BWDIF outputs.

The WinUI monitor and fullscreen window use CaptureRack.Monitoring.Video.PreviewGeometry for aspect ratio, fitting and guide placement. RF preview safe guides and the center cross use the displayed field pair's active-video rectangle. The NTSC 480 crop option requires an explicitly identified NTSC picture mode. Its label and bands use the same source-row counts. NTSC full-raster replay at 640 x 525 verified 40 top and 5 bottom lines.

Windows x64 RF replay verified double-click entry from the picture and its pillarbox, advancing fullscreen frames, and continued playback after double-click exit. WinUI can recognize a mouse double-click on the second press. Switch windows after that button release has finished routing.

RF meter fills average the per-polarity peaks of consecutive 1024-sample windows weighted by sample count. RMS remains in the measurement details. A Windows x64 replay of 57,278,464 captured DdD samples gave median short-window peak readings of 33.7% positive and 34.2% negative, with zero positive and eight negative rail hits. Separate two-DIP hold lines use true extrema across reports between paints. ADC rail-hit counts remain cumulative, while the status warning uses new hits since its last update. RF meters draw on the 60 Hz composition clock. RF sources publish shorter measurement windows, and peak meters include extrema from every report between draws. A Windows x64 file replay measured 59.8 to 60.1 fresh ADC paints per second in focus and spectrum layouts.

The RF oscilloscope offers an input FFT in both file and receiver sessions, including RF-only mode. Both RF FFT panels use the same frequency grid and peak-per-column trace. A 40 MSPS file replay on Windows x64 measured the 5 MHz half-scale carrier at -6.02 dBFS in both panels. The bipolar ADC meter colors follow absolute distance from zero toward each clipping rail. Level windows retain up to 4096 consecutive ADC or I/Q samples per measurement. WinUI file replay at 40 MSPS verified a 5 MHz half-scale tone and switching the VHS toolbar between NTSC, PAL, SECAM and MESECAM. The latter two offer the packaged VHS decoder only.

In WinUI, compare the open popup border width with the arranged selector width. The RF mode, standard and profile selectors retain their toolbar positions across mode changes. The shared NTSC/PAL selector stayed 96 DIPs wide in CVBS, Betamax and LaserDisc. WinUI checks verified stable RF toolbar positions when opening, selecting and closing all five Betamax profiles, five NTSC LaserDisc tracks and three NTSC VHS decode modes. RF audio meter visibility changes the monitor area below the toolbar. Keep saved VHS profile values compatible (0 video, 1 independent Hi-Fi audio, 2 S-VHS).

Windows x64 WinUI replay has been checked with 40 MSPS PAL S-VHS, NTSC S-VHS-ET, SuperBeta, SuperBeta Hi-Fi and ED Beta captures. Picture and Y/U/V traces advanced in each mode. Both Hi-Fi modes cleared and reacquired the stereo meter across an inserted RF interruption. SuperBeta video-only used the Hi-Fi capture with audio disabled. Conventional NTSC S-VHS still lacks a real fixture. For the host regression, set `CAPTURERACK_TAPE_FIXTURES` to a directory containing `svhs-pal.s16`, `svhs-ntsc-et.s16`, `superbeta.s16` and `edbeta.s16`, and run `RfPackagedPreviewTests` with `-r win-x64 -p:TestRealtimeRf=true`.

The Windows, portable monitoring and portable QC test projects use xUnit.net v3 through the `xunit.v3.mtp-off` package to keep VSTest working on .NET 11. The Windows solution builds with xUnit1051 treated as an error. The candidate workflow runs the same portable monitoring and QC suites on Windows, Linux and macOS with FFmpeg available. Pass the xUnit test cancellation token to cancellable calls and link it to existing operation timeouts. Keep bounded waits for resource cleanup independent of test cancellation. The RF CI filter discovered the packaged preview tests. Fixture-backed cases were skipped without local fixture paths.

Run the Windows, portable monitoring and portable QC suites for changes affecting capture. Portable CI compares the complete test case lists and outcomes across Windows, Linux and macOS. Enable FFmpeg integration with CAPTURERACK_TEST_SIGNAL_QC=1. Keep operator-triggered hardware runs out of CI. Keep the App, Probe and Uno display versions in sync and exclude PDBs from all release packages. Run the candidate workflow at the intended commit before publishing the three verified archives.

See the [validation entry points and support matrix](README.md#validation-and-hardware-support) and the [versioned engineering and hardware evidence](docs/validation/through-v0.7.0.md).
