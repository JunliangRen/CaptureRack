# CaptureRack

CaptureRack is a .NET 11 video capture and preservation tool. The Windows desktop app uses native WinUI 3 and captures directly from the Blackmagic DeckLink API. On Windows x64, the Uno desktop app also uses the native app’s DirectShow and FireWire inspectors, preview and recording sessions. Select **FireWire / i.LINK** for DV or the original 188- or 192-byte MPEG transport stream. Linux and macOS Uno use the same FireWire panel, decoder and recording path with simulated tape inputs. Linux Uno also enumerates AV/C tape subunits through libraw1394 and receives consumer DV or MPEG-TS over IEC 61883. Install the runtime libraries for libraw1394, libavc1394 (including librom1394) and libiec61883, and grant the capture user access to the controller and tape nodes under /dev/fw*. Physical tape capture has been verified on Windows x64. The same inspector shows Linux tape status and time counter when the deck responds. Linux hardware acceptance is pending. On macOS the app offers simulated tape inputs. Apple documents physical FireWire connections for [macOS Sequoia 15 and earlier](https://support.apple.com/en-us/109523). The Uno Desktop prototype shares the test-signal generator, video scopes, RF file measurements and offline QC engine on Windows, Linux X11 and Apple Silicon Macs.

## Builds

| Platform | Build | Features |
| --- | --- | --- |
| Windows x64 | [Native WinUI 3](../../actions/workflows/windows.yml?query=branch%3Amain+is%3Asuccess) | DeckLink, DirectShow, FireWire, Domesday Duplicator and RTL-SDR capture, real-time recording, and offline QC. |
| Windows ARM64 | [Native WinUI 3](../../actions/workflows/windows.yml?query=branch%3Amain+is%3Asuccess) | Offline QC. DeckLink capture is unavailable. |
| Linux x64 (X11) | [Uno Desktop prototype](../../actions/workflows/uno-linux.yml) | Test-signal scopes, raw MOV and software recording, live RTL-SDR I/Q monitoring and recording, RF file playback and offline media, TS and DV checks. Build from source with the .NET 11 SDK. |
| macOS ARM64 | [Uno Desktop prototype](../../actions/workflows/uno-macos.yml?query=branch%3Amain+is%3Asuccess) | Test-signal scopes, raw MOV and software recording, live RTL-SDR I/Q monitoring and recording, RF file playback, offline media, TS and DV checks, QC log viewing and structural JSON export |

On Linux and macOS, select **Blackmagic DeckLink** to select an input connector, video mode and PCM channels from the installed Blackmagic Desktop Video runtime. Uno can preview that input and record successive native or software-encoded clips. With automatic input mode selected, the idle inspector checks the currently routed connector every two seconds and updates the detected format before preview starts. The Unix capture path has been exercised with a simulated SDK device. Physical card capture on Linux and macOS still needs verification. On both native WinUI and Uno, stopping a DeckLink recording publishes the clip and queues its QC in the background. The next clip can start on the same preview while that check runs. On Windows, run `python test/tools/winui_studio_window/verify.py --decklink-device "<card name>" . <new-evidence-directory>` to verify two consecutive clips, then close the window during a third recording and check all three reports. The test uses the card's current video and audio routes. Inspect the reported signal state and the no-input count for each clip. On Linux or macOS, run `python3 test/tools/uno_recording_window/verify.py --decklink-device "<card name>" <Uno executable> <new-evidence-directory>` with Desktop Video installed. This opens the named card on its current connectors, records two clips while the first QC is queued, and reports valid input, mixed signal, or no input using the saved clip reports. If the device cannot start a clip, inspect `card.json` or `error.txt` in the evidence directory. A diagnostic without recordings returns a nonzero exit code.

Open a successful run and download the matching package from **Artifacts**. The Windows artifacts contain the app and managed command-line probe. Run `Probe/CaptureRack.Probe.exe firewire` to access the FireWire commands. The macOS artifact contains the Apple Silicon test app.

## Project structure

```text
CaptureRack/
|-- src/
|   |-- UI/
|   |   |-- CaptureRack.App              # Native WinUI desktop app
|   |   `-- CaptureRack.Uno              # Uno Desktop monitoring, test-signal recording and offline QC
|   |-- Capture/
|   |   |-- CaptureRack.Core             # Shared capture contracts and backend registry
|   |   |-- CaptureCards/
|   |   |   `-- CaptureRack.DeckLink     # Blackmagic DeckLink SDK capture, preview, and MOV recording
|   |   |-- CaptureRack.DirectShow/      # Windows DirectShow capture
|   |   |   `-- Windows/
|   |   |       |-- FireWire/           # IEEE 1394 / i.LINK capture sources
|   |   |       |   `-- MsTape/         # D-VHS device discovery and MPEG-TS capture
|   |   |       `-- Interop/            # Shared COM bindings, media types, and sample delivery
|   |   |-- CaptureRack.SignalCapture    # Sampled-signal capture devices and diagnostics
|   |   `-- CaptureRack.Audio            # WASAPI, PulseAudio and Core Audio speaker output
|   |-- Processing/
|   |   |-- CaptureRack.Monitoring      # Portable preview geometry, RF and PCM meters, and channel routing
|   |   |-- CaptureRack.Recording       # Shared recording, live encoding, and MKV recovery
|   |   `-- CaptureRack.QualityControl  # Capture validation and reports
|   |-- CaptureRack.Probe               # Command-line device probe and QC
|   `-- CaptureRack.DeviceControl       # Independent tape-transport contracts
`-- test/
    |-- CaptureRack.Monitoring.UT    # Portable monitoring and preview geometry tests
    |-- CaptureRack.UT               # Windows capture and settings tests
    `-- CaptureRack.QualityControl.UT # Portable media, TS and DV quality control tests
```

Capture backends that call a capture-card vendor SDK live under `src/Capture/CaptureCards/`. SignalCapture keeps device-specific rules in `Devices/Domesday/` and `Devices/Sdr/RtlSdr/` and Windows USB transport in `Windows/`. DeckLink groups SDK bindings, capture, monitoring, and recording into `Interop/`, `Capture/`, `Monitoring/`, and `Recording/`.

FireWire / i.LINK and general DirectShow devices are separate capture sources. The Windows MSTape implementation lives under `CaptureRack.DirectShow/Windows/FireWire/MsTape/`. Reusable COM bindings and DirectShow media-type structures live in `CaptureRack.DirectShow/Windows/Interop/`. The general DirectShow probe uses the same COM bindings and managed sink.

### macOS camera discovery

Uno remembers the last selected source, test-signal scenario, recording folder and reel label. The camera and RF recording panels share the same destination. RF also restores the receiver, tuning, recording format and preview decoder. Refreshing with a receiver unplugged retains its selection for when it returns. Opening the application restores the controls and waits for you to start preview or recording.

In Uno Desktop, select **AVFoundation camera** to inspect video devices and their formats. On first use, choose **Refresh** to request camera access. After changing camera access in System Settings, refresh to reload the list. The inspector shows the active format and frame duration alongside the available selections. Start preview to monitor UYVY, YUY2, 10-bit v210, Motion JPEG, bi-planar or three-plane 4:2:0, packed 24/32-bit RGB, or 8/16-bit monochrome video. With a selected frame interval, record consecutive clips on the same camera session using the original video or a software encoder. The recording report counts AVFoundation drop notifications per clip. Full-range and video-range 4:2:0 inputs retain their range in native and FFV1 files. For sound, choose **Allow audio input…**, grant microphone access and select an input. Video-only preview and recording work independently of microphone permission. The selected input supplies PCM to the monitor and recording.

### Linux camera discovery

Select the V4L2 camera source in Uno Desktop to inspect capture nodes, resolutions, pixel formats and frame intervals. The inspector shows the current driver format separately from the selected combination. Under camera controls, devices with writable absolute pan, tilt or iris expose their driver range and reset value. Linux Uno can preview YUYV, UYVY, YVYU, MJPEG, NV12, NV12M, planar YUV420/YVU420 (including multi-planar capture), packed 24/32-bit RGB, and 8/16-bit monochrome video. The monochrome preview uses the most significant eight bits. Native and FFV1 recording preserve the low bits of 16-bit samples in both byte orders. With a negotiated frame interval, these formats can be recorded directly or through the shared software encoder. RGB recordings preserve the declared channel order and omit driver row padding. Packed 4:2:2 capture accepts tightly packed rows and driver-aligned rows. Only the visible pixel pairs enter the preview and recorder. For 4:2:0 video the recorder removes padding from each plane and preserves the negotiated chroma order and full or limited range. The decoded native and FFV1 files can be checked against the same Y, U and V samples. Each completed clip is queued for background QC while preview continues. Choose a PulseAudio input to include PCM in the recording and monitor its channels. The initial selection is video only. The live Linux input-sequence counter covers the current preview. Each recording report counts only gaps between frame numbers observed within that clip. Preview skips and writer rejections have separate counters.

### DirectShow camera controls

On Windows, the DirectShow inspector offers a video input selector for devices that expose routable connectors such as Composite or S-Video. For a crossbar with several video outputs, the selector uses the output connected to the selected capture filter when that connection is unambiguous. Stop preview to change the input. CaptureRack reads the selection back from the driver, refreshes the available formats, and checks the route again when preview starts. The recording report identifies the confirmed video connector. Audio uses its own stream selection.

Expand **Camera controls** in the DirectShow inspector to read the selected device's settings. The panel uses the driver's legal values and automatic/manual modes, highlights unapplied modifications, and offers **Default** to restore driver defaults when reported. **Apply** writes the selected setting and reads the device back. With preview running, requests use the active capture filter. Camera changes are unavailable while recording.

```powershell
& $probe directshow list
& $probe directshow controls '<device-id>' --json
& $probe directshow controls '<device-id>' Focus auto
```

The controls report includes the interface, current value and mode, supported modes, and the driver's range, step and default where available. To investigate a new device, query `IAMCameraControl` and `IAMVideoProcAmp`, then call `GetRange` and `Get` for each documented property. Use `IKsControl` for documented KS properties such as auto-exposure priority (low-light compensation). For a vendor UVC Extension Unit, verify the USB device ID, the extension GUID, the control selector, the payload size and value mapping, and get/set support before enabling a setting. CaptureRack uses that path for 65°/78°/90° on Logitech BRIO USB `046d:085e`.

Under **Format details**, **Copy device diagnostics** copies a JSON report with the device model and installed driver version when Windows exposes them, the selected formats, camera controls, and the latest negotiation, sample and preview evidence for the current selection. Failures include the stage and HRESULT when available. Copying reads metadata and controls. Run **Test samples** separately to collect samples. During preview, the report adds the first delivered PCM packet’s byte count, sample-frame count, available timestamps and discontinuity flag. After preview stops, Format details retains the negotiated format and first sample until a manual check starts or the selected input changes. The report retains the last preview separately from manual checks. The report omits the device instance path and does not include captured media.

Capture backends discover devices, negotiate formats, and receive samples. Downstream processing is organized by media format so multiple backends can use the same writer or analyzer. MSTape negotiates its supported packet layout and passes the original bytes to `Processing/CaptureRack.Recording/TransportStream/`. The writer handles buffering, byte-preserving output, and file finalization. It has no dependency on DirectShow or MSTape. `CaptureRack.QualityControl` provides the TS parser for both recording-time validation and offline file checks. Tape transport controls belong to `CaptureRack.DeviceControl`.

The shared recording project writes native TS and DV and provides real-time software encoding for video sources that supply frames or supported compressed video samples. The FireWire TS writer can be reused by future sources that deliver a compatible packet layout. CVBS/RF preview decoding is planned separately.

Capture and recording share the `CaptureSampleHandler` callback in `CaptureRack.Core`. DirectShow delivers bytes in the format negotiated at session start, with an optional stream timestamp and a discontinuity flag. Sample bytes are borrowed for the duration of the callback. A consumer that queues data copies it into its own buffer. The TS writer uses this callback for both MSTape and file replay in tests and retains its bounded queue and byte-preserving output. Other backends can adopt the contract with their own format negotiation.

**Available today.** DeckLink is the registered desktop capture backend. The desktop app supports DeckLink monitoring and MOV recording, plus FireWire MPEG-TS preview and recording on Windows x64. The command-line probe also captures FireWire MPEG-TS. The probe enumerates devices and checks input, and both entry points can run post-recording QC. Existing flat settings load as a DeckLink profile and move to the nested format on the next save.

**Possible future integrations.**

- **Other capture-card SDKs** can register alongside DeckLink using their own stable backend IDs. Each backend handles its own device discovery, format negotiation, and capture options.
- **General DirectShow capture** can support Windows cameras, video capture cards, and audio inputs that expose compatible filters.
- **FireWire** can preview and record MSTape MPEG-TS in the desktop app and capture TS from the command line. Native DV is a separate format.
- **Signal capture** uses WinUSB for Domesday Duplicator on Windows and librtlsdr for RTL-SDR. Native WinUI and Uno share receiver tuning, sample transfer, I/Q measurements and the bounded recording queue.
- **Audio** renders the shared speaker mix through WASAPI shared mode on Windows, PulseAudio on Linux (including PipeWire's PulseAudio server), and Core Audio on macOS. Native Windows capture and RF playback use the same WASAPI renderer as Uno. An unavailable selected output is retried while recording continues.
- **Device control** is independent of the capture source. The transport contract is ready for future AV/C, JVC JLIP, and other RS-232 protocols. It distinguishes command acceptance from observed device state. Recording to the computer and recording to tape are separate operations.

Run the unit tests from the repository root.

```powershell
dotnet test test/CaptureRack.UT/CaptureRack.UT.csproj -c Release
dotnet test test/CaptureRack.Monitoring.UT/CaptureRack.Monitoring.UT.csproj -c Release
dotnet test test/CaptureRack.QualityControl.UT/CaptureRack.QualityControl.UT.csproj -c Release
```

## Windows builds

The default build targets Windows x64 (Intel/AMD). Publish the app and probe for the architecture that will run them.

```powershell
$rid = 'win-arm64' # Or 'win-x64'
dotnet publish src/UI/CaptureRack.App -c Release -r $rid --self-contained
dotnet publish src/CaptureRack.Probe -c Release -r $rid --self-contained
```

On Windows ARM64, CaptureRack can open settings and check existing MOV files. DeckLink capture is currently available on Windows x64 with a compatible Blackmagic Desktop Video installation. Device support for future backends is validated separately.

## Windows RF recording

In **RF / Baseband SignalCapture**, select the receiver, choose the recording format and an output folder, then start recording. The waveform shows a 256-sample ADC trace. Min, max, peak-to-peak and RMS cover all samples between measurement updates. CLIP counts rail hits throughout the recording. RTL-SDR displays I and Q separately.

| Source | RAW output | Capture controls |
| --- | --- | --- |
| Domesday Duplicator | Signed little-endian 16-bit mono. Direct modes preserve the 10-bit ADC codes | Protocol-v1: 40/20 MSPS direct, 10/5 MSPS software-filtered from 20. Legacy: 40 MSPS direct, 20/10/5 from 40 |
| RTL-SDR Hi-Fi RF | Signed little-endian 16-bit mono, interpolated and mixed back to the tuned frequency at 8 MSPS | Selectable I/Q input rate (default 1.024 MSPS), manual tuner gain 0 dB, digital AGC off, live VGA 0–8 (default 8) on supported Blog V4 receivers |
| RTL-SDR I/Q | Native interleaved unsigned 8-bit I/Q pairs (.cu8) | Same gain and VGA controls, adjustable center frequency |

RTL-SDR frequency and input rate each have a preset menu and a custom entry in Hz. The initial tuning is 1.500 MHz (NTSC Hi-Fi). Native I/Q records at the selected input rate. Hi-Fi reconstruction produces 8 MSPS mono and requires the tuned input band to fit within 0–4 MHz. Select I/Q for FM and ADS-B tuning.

RF preview opens the selected receiver and monitors its ADC signal in RF-only mode or with a selected video decoder. The left meter shows positive and negative peaks about zero, one-second peak holds and separately resettable rail-hit indicators (ADC or I/Q). Studio Split puts the time-domain oscilloscope below the canvas; Scopes shows the decoded luma waveform or RGB parade alongside the vectorscope. Spectrum shows the RF FFT, with a PCM spectrum option for decoded audio. The capture inspector shows transport telemetry. Starting a recording from preview attaches a separate writer, and stopping it leaves the receiver and instruments running. DdD reports identify the shared preview session and the zero-based position of the clip's first sample in that session. Writer, clip and FIFO statistics belong to the individual recording; the first FIFO latch is its baseline. Starting a recording directly from idle opens the receiver for that clip. The RF meter follows incoming samples, and stopping the clip releases the receiver before offline ramp verification finishes.

DdD software rates use a streaming low-pass filter before decimation on the writer thread. ADC levels, clips and sequence checks use the hardware input. File naming, storage estimates and RF sample-rate tags use the output rate. The sidecar separates input and written sample counts, hardware and software decimation, and hardware and file rates. SW401 choices show nominal amplifier gain in descending order.

**RF preview audio.** Choose Betamax / Betamax Hi-Fi or LD in the preview toolbar to show the existing broadcast audio meter on the right. The decoder supplies the selected track name, PCM channel count and interleaved samples before speaker volume or mute. The meter waits for audio until the selected track supplies PCM, displays digital silence at −∞ dBFS, and clears peak holds and clip latches on lock loss or track replacement. Pure video and RF-only selections collapse the entire column. The decoder input and WinUI behavior have been verified with simulated mono and stereo PCM.

Domesday Duplicator offers RAW, native FLAC, and LDF FLAC (LD standard). LDF writes mono signed 16-bit RF samples losslessly as FLAC in an Ogg container with the historical `.ldf` extension. Select 40 MSPS for full-rate LaserDisc capture. The selector shows the full device name with Legacy or the identified firmware release.

For live 40 MSPS capture to plain FLAC, CaptureRack uses the Xiph libFLAC runtime when available and buffers encoded frames before writing them to disk. On Ubuntu 24.04 the runtime package is libflac12t64. CaptureRack uses FFmpeg when the library is unavailable. Both encoders preserve the RF samples and source metadata. FFmpeg is also used for file verification.

Each DdD RAW, FLAC or LDF recording includes a `.fifo.json` sidecar. Its `Source` records the Windows USB instance, protocol, identified firmware release, FX3 and FPGA commits, output format, physical file sample rate, decimation, test mode and optional manually declared SW401 setting. Read switches 1 through 4 left to right (1 = ON). Leave the selector undeclared when the board setting is unknown. FLAC also carries the DDD sample-rate, decimation, test-mode and available version and front-end gain tags.

The RF inspector and footer estimate remaining DdD recording time on the selected output volume. RAW uses two bytes per sample and FLAC assumes 2:1 compression. A warning appears below ten estimated minutes. Actual FLAC duration depends on the signal.

FLAC uses FFmpeg and the MISRC-GUI RF rate convention (physical Hz divided by 1,000 in STREAMINFO). The filename and RF_SAMPLE_RATE_HZ tag carry the physical rate. RAW works independently of FFmpeg. Failed captures retain a partial file when data was written. The RTL-SDR DLL setup below applies to both the native app and Probe.

Enable **FPGA test ramp** in the DdD inspector to record a known pattern. CaptureRack checks the ADC codes and firmware sequence markers during capture. After an orderly stop it drains the outstanding WinUSB reads, finishes the writer, and releases the recorder for the next take. QC Center queues each closed file and verifies one at a time in the background, reading the entire RAW file or decoding the entire FLAC. Its session history shows queued, running, passed and failed checks. It checks the first code, every signed PCM sample, and the total against the live ramp before publishing the file. Test captures have `TestData_DdD` in the filename and a `.ramp.json` report. A short bulk read, exhaustion of the in-flight USB reads, a broken sequence, or failed verification ends the run with a partial file.

Protocol-v1 DdD recordings save a `.fifo.json` report beside the media on orderly shutdown or a handled capture error. CaptureRack uses one independent overlapped WinUSB control request to poll the FPGA FIFO every 250 ms. A slow reading stays in flight while bulk reads continue. Two cumulative failed or short USB control reads disable telemetry for the session while bulk capture continues. OverflowEvents and DroppedSamples count valid, distinct intervals after the baseline. ReadFailures, PollingDisabled, UnrecognizedReadings, MissedIntervals and CounterSaturated qualify the totals. Zero observed drops with no valid intervals provides no evidence of FIFO integrity. The RF measurement shows current FIFO words and depth, the largest interval peak after the baseline, and near-full samples accumulated in units of 256. The last reading and its timestamp remain available in the report. On a capture failure the same report includes the detected zero-based sample position (after startup discard), sequence marker context, USB operation and outstanding requests, FIFO snapshot, samples submitted to the writer and maximum pending write blocks and configured capacity. DdD allows 256 queued blocks (up to 64 MiB); the USB pool still holds 16 transfers. UsbCallbackMaxMs and UsbCallbackMeanMs measure wall time inside the bulk consumer, including validation, conversion, copy and enqueue. USB completion waits, telemetry and file I/O are outside this timer. Sequence validation remains active independently and a marker error ends recording. On a transfer failure, outstanding reads are cancelled individually and share a one-second completion deadline. A failed cancellation, unreaped request or failed hardware rollback locks the affected WinUSB interface path for the lifetime of the process. Any unreaped request retains its native handles, event and pinned storage. The error includes the original failure and cleanup diagnostics.

## Windows RF USB probe

```powershell
dotnet build src/CaptureRack.Probe -c Release
$probe = '.\src\CaptureRack.Probe\bin\Release\net11.0-windows\win-x64\CaptureRack.Probe.exe'
& $probe rf list
& $probe rf probe '<instance-id from rf list>' --json
```

For legacy DdD, WinUSB searches the primary and associated interfaces and their alternate settings for the bulk IN endpoint with the largest packet size. Equal sizes keep descriptor order. Capture selects the interface/alternate, configures test mode and clears the selected pipe's halt before posting reads. A changed alternate setting is restored after capture. Probe and the inspector indicate the link class inferred from the bulk packet size and warn about non-SuperSpeed links at 40 MSPS. Legacy marker diagnostics in the RF readout and report start unlocked, lock at the first observed modulo-64 advance, and end the capture on a discontinuity. After lock each marker must cover 65,536 samples. Constant marker bits from startup leave continuity unverified while ADC recording continues.

The probe targets Domesday Duplicator firmware through 3.2 using the legacy USB ID `1D50:603B` or the protocol-v1 runtime ID `1209:2347`. The WinUI RF selector and Probe identify official 3.1.0 and 3.2.0 builds by the FX3 commit in the USB product string. Probe also reports the FPGA commit independently. It identifies the protocol using the device descriptor and verifies the register map and application image for protocol-v1. A USB protocol version does not identify the physical board revision. Use the Windows WinUSB driver for the selected device. The probe reports the active driver and opens only the selected runtime instance.

Probing reads USB descriptors, the stream endpoint, and protocol-v1 firmware identity. It does not start collection, write device registers, rebind drivers, or enter bootloader mode. Device capture and preview are outside this probe. See the [Domesday Duplicator Windows setup guide](https://domesday86.github.io/DomesdayDuplicator/capture-gui/install-msi/) for driver binding.

## Windows RTL-SDR probe

Native WinUI and Uno Desktop use the upstream `VHSDecode.Preview.Realtime` NuGet package, pinned to `3.0.0-preview.ci.45`. Configure the decoder repository owner's GitHub Packages NuGet source with package read access. It includes native libraries for Windows x64/ARM64, Linux x64 (glibc 2.35+) and macOS 15+ on Intel or Apple Silicon.

Preview supports NTSC/PAL VHS, S-VHS, CVBS and standard Betamax at 20 or 40 MSPS. SECAM VHS and MESECAM use 625/50 timing. NTSC Betamax also offers Hi-Fi, SuperBeta, SuperBeta Hi-Fi and ED Beta profiles. LaserDisc offers video alone, analog stereo or 44.1 kHz digital PCM in PAL and NTSC, plus DTS and AC-3 RF in NTSC. Separate VHS Hi-Fi audio accepts 8, 8.192, 10, 20 and 40 MSPS mono RF. Decoder options include the thread budget (1–64) and AC-3 RF presentation delay (128 ms by default). Decoder telemetry shows horizontal, vertical, color and selected audio lock. The RF oscilloscope can show Y (±120 IRE), U or V (±1 normalized unit) from the central scanline of the selected field and crop, before RGB clipping. Paused file playback retains frame/field inspection. ADC and tape head-switch traces use CaptureRack's input samples.

In Uno Desktop, pause a decoded RF file and move the playhead to inspect a field pair. **Previous** and **Next** select individual fields and set the resume position to that field’s source sample. Select the highlighted field label to show the pair again. An unlocked position clears the picture and Y/U/V trace. **Options** selects the preview aspect ratio and decoder thread count. CVBS offers 50 Ω compensation, compatible Betamax profiles offer a Hi-Fi audio switch, and the AC-3 RF track offers a presentation delay. Safe guides and the center cross follow the active picture. The NTSC 480 reference appears for an NTSC frame with valid crop lines. The waveform selector shows the central Y, U or V scanline and its range, or the tape head-switch trigger when available. **Studio split** shows the decoded picture, the selected RF signal trace and the decoded luma waveform or RGB parade. The second instrument can show the vectorscope or spectrum. Double-click the picture or select **Full screen**. With two displays, select **Switch display** in the fullscreen controls to put the picture on the other display. The studio stays available for monitoring and recording. Either window can operate the current session.

In the RF preview toolbar, choose VHS, then the television system and tape format. NTSC and PAL offer VHS, S-VHS and Hi-Fi. Select Hi-Fi to monitor audio from a Hi-Fi RF input. Betamax profiles with audio retain their monitoring toggle in Decoder options. SECAM and MESECAM offer VHS. In the RF oscilloscope source menu, select RF FFT to view the input spectrum with a linear frequency axis and a 0 to −120 dBFS scale. Mono RF spans DC to half the sample rate. Complex I/Q spans negative to positive half-rate relative to the tuned frequency.

Windows builds and publishes of App and Probe include the matching RTL-SDR and libusb DLLs, with Blog V4 VGA support. Bind the receiver to WinUSB. An absolute `CAPTURERACK_RTLSDR_LIBRARY` path can override the bundled library. The accompanying licenses and corresponding source are in `licenses/rtl-sdr/`.

```powershell
& $probe rf sdr rtl-sdr list
& $probe rf sdr rtl-sdr probe 0
& $probe rf sdr rtl-sdr configure 0 --frequency 1500000 --sample-rate 1024000 --gain 0 --agc off --vga 8 --json
```

`probe` shows the tuner and its supported manual gain values. `configure` applies the settings for a diagnostic session and closes the receiver without collecting I/Q. Defaults are 100 MHz, 2.4 MSPS, auto tuner gain, and digital AGC off. Set manual gain in tenths of a dB (for example, 197 means 19.7 dB). Frequency correction is optional (`--ppm`). Manual VGA indices 0–8 are enabled only for the R828D-based RTL-SDR Blog V4 with the patched librtlsdr exports used by [MISRC-GUI](https://github.com/harrypm/MISRC-GUI/blob/main/docs/RTL-SDR.md). The manual VGA default is 8 when supported.

## DirectShow device capabilities

In the Windows app, open the source selector and choose **DirectShow Capture**. Pick a device to inspect its video streams and their formats. Choose an audio pin and format when available. The shared right capture panel shows driver-reported formats, the negotiated formats, and sample counts after a two-second test. Start preview to view the selected stream live. Supported preview formats include YUY2, UYVY, NV12, I420, YV12, RGB24/32, MJPEG, v210, r210, and 8/16-bit infrared. The shared stereo meter and spectrum are available for supported PCM inputs. Decoded video uses the shared waveform, RGB parade, and vectorscope. Speaker monitoring is optional and uses the first two channels. Infrared formats are listed as a separate video stream when advertised by the driver.

With preview or MPEG-2 input running, select **Start recording** to preserve the negotiated DirectShow samples. Native MPEG-2 elementary video uses MP4. MJPEG tries TS, MOV, MP4, then MKV. Raw formats try MOV, MP4, then MKV. MP4 stores 16-, 24- and 32-bit integer PCM at the original bit depth. Capture stages to a recoverable .mkv.partial file, then tries each container at stop using FFmpeg stream copy and verifies stream formats, SHA-256 payload hashes, and the first decoded video frame. The app keeps MKV when FFmpeg/FFprobe are unavailable or no earlier candidate passes verification. Preview continues while the output is finalized. Leave extra space for one additional copy during finalization.

For device-native camera recordings, DirectShow, V4L2 and AVFoundation write a `.recording.json` report beside the output. The report includes the capture backend, negotiated tracks, written sample counts, timestamp anomalies and container decisions. QC uses the recorded backend even on another platform. It still checks older reports without a known backend and labels them as camera recordings. Stopping a recording runs the shared QC workflow. MOV, MP4 and MKV go through full decode in QC Center. QC compares the report with the file when available and generates FrameMD5 and QCTools reports. Transport-stream analysis remains a separate check.

Keep the release package's `App` and `Probe` folders side by side. The app uses the probe as an isolated diagnostic process.

## Windows DirectShow video-device probe

Run these commands from the native probe package. Device names are prefixed with [DirectShow]. Use the device index from list or pass its quoted moniker ID. The media-type indexes come from probe for the selected device.

    CaptureRack.Probe.exe directshow list
    CaptureRack.Probe.exe directshow probe 0 --json
    CaptureRack.Probe.exe directshow negotiate 0 <video-index> [audio-index] --json
    CaptureRack.Probe.exe directshow capture 0 5 <video-index> [audio-index] --json --trace

The probe enumerates video-input filters and their advertised output-pin formats, including audio pins on those filters. MSTape stays in the FireWire command group. The first reference device is Blackmagic WDM Capture on a DeckLink Studio 4K. These commands use DirectShow throughout. They leave hardware input routing as configured.

Negotiate connects the selected pins directly to managed sinks, reads the negotiated media types, and leaves the graph stopped. Capture starts the graph for a bounded interval and reports sample sizes, timestamps, discontinuities, and a driver drop count when available. It diagnoses sample delivery without creating media files. Exit code 2 means at least one requested stream delivered no samples. Exit code 124 means a driver call exceeded the command deadline. Use a matching live input signal for capture. Unknown field order is kept as unknown when the media header does not supply it.

## Real-time software recording output

Under **Output → Recording output**, choose how to save DeckLink, DirectShow or the built-in test signal. **Device original · direct copy** is the default for new installations and older settings without a saved choice. DeckLink saves uncompressed video to MOV, and DirectShow can change the container while preserving the captured video payload. An explicit software choice is remembered. Software output encodes during capture and uses `Encoded_` and the codec in the filename. FireWire uses its native DV or TS writer.

- **FFV1** stores video in FFV1 v3 with slice CRC. It retains the captured video bit depth and scan order on the tested 10-bit 4:2:2 path.
- **H.264, H.265, AV1 and MPEG-2** offer target video bitrate and codec level plus explicit software deinterlacing. They produce 8-bit 4:2:0 video. For interlaced sources, enable software deinterlacing before recording H.265 or AV1.
- **ProRes 422 LT and ProRes 422** encode 10-bit 4:2:2 video at their profile-defined rates.
- For a source with audio, select PCM, FLAC compression level 8, AAC-LC (320 kb/s target), or stereo MP2 (384 kb/s) independently of the video codec. Inputs with more than eight channels use PCM. Video-only sources show only the video codec selector.
- Software output requires a local FFmpeg build with the selected encoder. H.264, H.265 and AV1 use `libx264`, `libx265` and `libsvtav1`, respectively. Encoding and disk writing run independently from preview. Real-time throughput depends on the input, CPU and disk.

On a clean stop, CaptureRack drains the queue, writes the seek index, and tries MOV then MP4 using the same stream-copy and verification routine as DirectShow native recording. If neither candidate passes, it publishes the indexed MKV. The `.encoding.json` report follows the selected file; its cluster offsets describe the Matroska staging stream. If the queue fills or the software encoder exits early, the recording stops and preview can continue. CaptureRack keeps the `.partial.mkv` and records the failure reason in its checkpoint when available.

The encoding report and the live checkpoint record the same capture diagnostics.

| Fields | How to read them |
| --- | --- |
| `captureVideoPackets`, `captureEstimatedMissingVideoFrames`, `captureVideoDiscontinuities` | A gap in source timestamps is evidence of frames missing before encoding. The estimated count is null when no usable consecutive timestamps are available. Missing, repeated and regressing timestamps have separate counters. |
| `queuePeakPackets`, `queuePeakBytes`, `queueRejectedPackets`, `queueRejectedVideoPackets` | Peak queued audio and video packets and their payload bytes, excluding the packet already held by the encoder writer. DirectShow reserves memory for that packet until the write ends. A rejection means the queue could not accept a sample. |
| `videoFramesToEncoder`, `decodedVideoFrames` | Compare complete frames sent to FFmpeg with frames decoded from the published file. DirectShow MPEG-2 uses `videoPacketsToEncoder` because a sample can contain partial or multiple pictures. QC fills the decoded count after a successful full decode, with no second decode. The first completed decode is retained across QC reruns. Until then the count is null and `decodeStatus` records progress or failure. |
| `longestEncoderWriteMilliseconds`, `longestDiskStallMilliseconds` | Compare the longest FFmpeg input write with the longer of the media write and durable flush peaks. A slow disk can also block FFmpeg input. Idle waits for encoded output are excluded. |
| `lastCompleteClusterTimestampMilliseconds`, `completeClusterBytes` | Start timestamp of the last structurally complete Cluster and the byte position just after it, measured at the latest successful media checkpoint. On a handled write failure CaptureRack tries to checkpoint acknowledged writes through the last complete Cluster. Recovery also checks the available CRCs. |

To recover an interrupted CaptureRack software recording, choose a new destination:

```powershell
.\Probe\CaptureRack.Probe.exe recover-mkv '.\capture.mkv.partial.mkv' '.\capture-recovered.mkv'
```

Recovery checks MKV element boundaries and available CRCs, copies the intact prefix up to the first damaged or incomplete cluster, and rebuilds seek entries from the available keyframes. It preserves the original file and does not re-encode the recovered media.

## Windows x64 FireWire / i.LINK

Choose **FireWire / i.LINK** from the source selector, select a device in the right capture panel, and use the shared bottom bar to start preview. Start playback on the deck. FFmpeg decodes the monitoring copy for the common preview, BobWeaver (BWDIF), scopes, meters, and optional speaker monitoring. Choose an output folder and record after data arrives. MSDV devices can supply consumer DV25 (including MiniDV in DV mode), DVCPRO 25, DVCPRO50, or DVCPRO HD when their drivers expose the native format. CaptureRack saves them as raw `.dv` with a format tag before the timestamp. HDV and D-VHS MPEG-TS are saved as `.ts`, with `iLINK188` or `iLINK192` before the timestamp. The writer preserves the driver payload, including all embedded audio, metadata, and any four-byte TS packet prefix. Hardware recording can run with FFmpeg unavailable. Stop recording to run structural QC and open its result from the bottom bar.

On a Linux desktop with a playing i.LINK deck, run `python3 test/tools/uno_recording_window/verify.py <published-Uno-executable> <new-evidence-directory> --firewire-device ieee1394:<16-hex-digit-GUID>` using the ID shown in the device details. The window records two clips on one preview session and saves each clip's inspector status, wire format and QC report alongside its media. FFprobe checks the saved video independently. Tape counters are optional.

The i.LINK inspector shows the tape counter and deck state when the driver returns them. For DV it reads the profile, frame size and rate, embedded timecode, recording date/time, audio sampling rate, quantization and channel count, aspect ratio, and DIF frame statistics. DV audio monitoring uses the first stereo pair. MPEG-TS shows programs, tracks, available broadcast metadata and per-PID statistics. Preview re-probes when playback resumes after a gap or stream content changes. The copy button includes the live diagnostics.

Without a deck, choose a **Simulated** device from the same i.LINK device list. The inputs cover MiniDV, DVCPRO 25, and DVCPRO50 in NTSC/PAL, DVCPRO HD in 1080i50/59.94 and 720p50/59.94, HDV 720p TS188, and HDV 1080i TS188/TS192. FFmpeg generates a short test clip for the selected format, and an in-process DirectShow source loops the original encoded bytes at capture speed. The simulator exercises media negotiation and sample delivery inside CaptureRack. Physical 1394 discovery and AV/C tape commands require hardware.

### Command-line probe

The .NET 11 probe includes a FireWire command group. It uses MSDV/MSTape through DirectShow on Windows x64 and analyzes `.dv` and TS files offline.

```powershell
dotnet build src/CaptureRack.Probe -c Release
$probe = '.\src\CaptureRack.Probe\bin\Release\net11.0-windows\win-x64\CaptureRack.Probe.exe'
& $probe firewire list
& $probe firewire probe --device '<device-id>'
& $probe firewire capture --device '<device-id>' --output 'D:\Captures\iLINK192_tape.ts' --format ts192
& $probe firewire capture --device '<dv-device-id>' --output 'D:\Captures\iLINK_DV_tape.dv' --format dv
& $probe firewire analyze --input 'D:\Captures\iLINK192_tape.ts' --json
```

Copy the device ID from `list`. Use an existing output directory. Once the graph starts, play the tape manually. Ctrl+C stops PC capture, drains queued samples, and finalizes the file. `--duration` limits capture from the first sample. `--no-data-timeout` sets the idle timeout in seconds (default 30).

- Live capture accepts MSDV interleaved `dv`, `dv25` (DVCPRO 25), `dv50`, and `dvh1` (DVCPRO HD), plus MSTape `ts188` and `ts192`. Omitting `--format` chooses the native DV output or prefers TS192 when the driver offers both TS layouts.
- Files contain the bytes delivered by the capture driver, including the four-byte prefix in the 192-byte layout. Capture writes to `<output>.partial` before finalization and retains the partial file on failure. Existing files are protected from overwrites.
- The sidecar `<output>.report.json` records file and queue accounting, transport sync, malformed packets, TEI, continuity, PCR and PTS statistics. It includes zero-based packet indexes for the first error of each reported kind. PCR checks account for wraparound and signaled discontinuities. The report covers transport integrity, and separate playback is needed to verify decoding.
- `analyze` inspects an existing recording and prints a summary or JSON with `--json`. It recognizes raw DV by `.dv`, or auto-detects a TS layout with at least five valid aligned packets at the beginning. Use `--format dv` to analyze raw DV under another extension. `dv25`, `dv50`, and `dvh1` check for the requested profile. A raw NTSC 25 Mb/s file can require the original device subtype or the CaptureRack filename to distinguish DVCPRO 25 from consumer DV. DV reports include frame counts, structural errors, and the first and last frame metadata. TS reports cover sync, TEI, continuity, and backward PCR. Structural errors, profile mismatches and a truncated tail return exit code 4.

The .NET tests use the app's selectable simulations for DirectShow negotiation, FFmpeg A/V preview, live metadata, byte-identical recording and offline QC. A VICTOR HM-DHX2 previously verified live TS192 capture. Physical MiniDV, HDV, and DVCPRO capture remain unverified.

## Native Windows desktop app

Build and launch from the repository root with the .NET 11 SDK. Install Blackmagic Desktop Video on x64 to capture from DeckLink.

```powershell
dotnet build CaptureRack.slnx -c Release
.\src\UI\CaptureRack.App\bin\Release\net11.0-windows10.0.26100.0\win-x64\CaptureRack.App.exe
```

Select a device, video source, audio source, and video format. The source lists come from the DeckLink SDK and the mode list follows the selected video source and format. **Start preview** monitors the input. Before recording, changing the video or audio connector, input mode, analog levels or VANC line mapping automatically reopens preview. A VANC scan releases the preview input, scans and resumes monitoring. For consumer analog audio on a supported route, select **Use HiFi audio levels** under **Analog audio level**. This uses the DeckLink driver’s consumer-level flag for the session and restores its previous value on stop. To record, start preview and choose an existing output folder. With Auto detect, recording is available when the card delivers readable frames in the active preview mode. Without a signal, the app labels that mode as a fallback and allows recording no-input frames. An input mode change during an Auto detect recording ends the clip in its original mode, runs QC, and lets preview follow the new mode. **Start recording** names the MOV with the local start time and selected formats, for example `CaptureRack_20261124_060236_633_10bit-Uncompressed_16bit-PCM.mov`. **Stop recording** finalizes the MOV and runs QC while preview continues. The app applies the selected routing for the session and restores the previous routing on stop.

Open **Settings** from the gear button in the title bar. CaptureRack remembers the active capture backend, DeckLink routing/formats/analog/VANC options, DirectShow device/format, FireWire device, test-signal scenario, output folder, tape label, and UI preferences in `%LOCALAPPDATA%\CaptureRack\settings.json`. Startup restores the selections and waits for you to start preview. The first launch uses the Windows display language, with English as the fallback, and saves the resolved selection. Later launches use the saved app language. Use the fixed back button, the mouse back button, or Alt+Left to return from Settings. Keyboard shortcuts cover `F5` (preview), `F9` (record), `F11` / `Esc` (full screen), `Ctrl+I` (capture panel), `Ctrl+1`–`5` (Focus / Split / Scopes / Spectrum / Events), and `M` (toggle local audio monitor). The bottom bar keeps preview and recording controls together, shows a recording indicator, elapsed time, and inline finalization/container status while writing, and surfaces backend-specific live telemetry (frame/packet counts, bitrate, continuity/sync errors, unreadable frames, and preview skips). Open the compact status button for signal details and the active filename. The storage control shows free space and estimated recording time from the selected mode and PCM format. The estimate excludes MOV and QC report overhead and depends on the free space available when it was checked.

The two MOV video options request uncompressed 10-bit 4:2:2 (`v210`, default) or 8-bit 4:2:2 (UYVY, `2vuy`) directly from the SDK. **Audio format** selects native 48 kHz stereo signed PCM, either 16-bit (default) or 32-bit. Preview requests 32-bit PCM when supported, so its spectrum uses the SDK input sample depth. A 16-bit recording from 32-bit input stores the high signed 16 bits of each sample. Matching input and recording depths are written directly. The MOV carries the selected mode's frame rate and interlaced field order. Readable no-input frames from the card are included in the recording and counted separately from valid video.

DeckLink's **Capture VANC input line** option maps up to three configured source lines into the top rows of the video on supported inputs. For NTSC the frame remains 720 × 486. **Scan and fill** reads available ancillary data and can temporarily rotate the mappings when direct reads find no useful lines. The Windows and Uno inspectors share the scan command. It fills confirmed ANC or CEA-608 line numbers and lists unidentified waveforms separately. Finishing or cancelling a scan restores the previous hardware mappings. Turning on the mapping is a separate control.

The native WinUI preview converts either format to BGRA. The preview information shows the input codec, pixel format, scan and field order, and available audio codec, sample rate, channels, bit depth, and bitrate. For interlaced sources, the preview menu runs FFmpeg’s BobWeaver (bwdif) at frame rate (×1) or field rate (×2). Place ffmpeg.exe beside CaptureRack or on PATH. A latest-frame buffer keeps preview work bounded independently of recording. The preview shows SD as 4:3 and uses BT.601 for SD or BT.709 for HD and larger sources. It retains the last frame and counts after stopping. Double-click the preview or press F11 to toggle full screen. The full-screen button appears after a short hover or when the preview is tapped. Press Esc to leave full screen.

The monitoring tabs show a luma waveform, RGB parade, chroma vectorscope, stereo frequency spectrum, and recent signal and timestamp events. The scopes and spectrum target 60 display updates per second. Progressive video contributes one measurement per input frame, and interlaced video contributes one per field when the capture format provides field order. The luma waveform labels the reference lines at 0, 7.5, and 100 IRE. In **Code** mode it labels the same lines at 16 / 32.4 / 235 for 8-bit and 64 / 129.7 / 940 for 10-bit. The spectrum shows the input sample rate in its header. The frequency axis extends to half that rate, from 0 to 24 kHz at 48 kHz. The left dBFS axis runs from 0 down to the level of one PCM count relative to full scale. Left and right meters report interval peaks in dBFS, cumulative full-scale clip counts, and phase correlation. The 32-bit clip indicator also catches the full-scale endpoint of 24-bit signals carried in a left-aligned 32-bit word. Missing video frames are estimated from SDK timestamp gaps relative to the selected mode. The footer counts no-input frames, suspected input drops, and frames skipped by the preview queue separately. Recording keeps received PCM in arrival order when audio timestamps disagree and reports the offsets and apparent gaps in QC. Video timestamps that reset or repeat are repaired using the mode’s nominal frame duration. QC flags missing tracks, suspected drops, and capture that ended early after saving the writable material. QC results provide links to the MOV and generated reports.

The stage shows video lock state. The Events view shows the number of lock losses and total time unlocked, with timestamps and recovery durations in the event list. The capture JSON keeps all unlocked intervals relative to recording start. Starting a clip with no lock contributes to time unlocked without counting as a loss of an established lock. Scopes show the share of luma pixels outside nominal video range (16–235 for 8-bit, 64–940 for 10-bit) on the latest analyzed frame. The percentage is a digital luma measurement and is unavailable without a readable input signal.

### Test signal without capture hardware

Open the source selector and choose **Test signal**. In the inspector choose **Normal signal**, **Timing faults** or the eight-channel demo, set an output folder, then start preview and recording as usual. The source generates 720 × 486 interlaced NTSC 4:3 color bars with a frame counter and 48 kHz test tones. Uncompressed MOV uses v210 and signed 16-bit PCM. On both desktops a dedicated test-signal writer can buffer 16 additional video and PCM pairs for uncompressed MOV or 64 pairs for software encoding. Test filenames start with `TestSignal_` and the capture log identifies the built-in source.

The faults scenario repeats a skipped video frame, a short loss of signal, and an audio timestamp reset about every four seconds. Record at least eight seconds for a full cycle. Stopping runs the same MOV QC as DeckLink. The Windows CI tests both scenarios with exact frame and sample counts and verifies the generated reports with FFmpeg.

<a id="uno-desktop-qc-prototype"></a>

## Uno Desktop prototype

The standalone project in `src/UI/CaptureRack.Uno/` uses Uno Skia Desktop. Opening and dropping a file use the same format routing, QC stages and result severity as native WinUI. On Linux, use an X11 session with a configured XDG file chooser portal (the desktop test uses GTK). Run from source with the .NET 11 SDK.

```powershell
dotnet run --project src/UI/CaptureRack.Uno/CaptureRack.Uno.csproj -c Release
```

Select **Monitor → Test signal**, choose **Normal**, **Timing faults**, or **Multichannel**, then **Start preview**. **Focus** shows the 4:3 picture and stereo meters. **Studio split** adds the waveform and vectorscope. **Scopes** gives the instruments the full picture area. Choose **Y waveform** or **RGB parade** and switch the vertical scale between code values and IRE. FFmpeg with the `bwdif` filter provides deinterlacing. Switching layouts or visiting **Quality control** keeps the signal running. **Stop preview** ends the session and the next start resets the frame counter.

**Spectrum** shows the PCM spectrum of the selected stereo mix before speaker volume and mute. The normal test signal has 440 Hz and 660 Hz tones. **Events** shows input timestamp gaps, signal losses and recoveries. The summary counts input gaps, frames received without signal and frames skipped by the preview separately. Both views remain available while recording.

For a live RTL-SDR, choose **Monitor → RTL-SDR receiver**, select a device and start preview. I/Q reception defaults to 1.500 MHz, 1.024 MSPS and manual tuner gain 0 dB. The Blog V4 VGA control defaults to 8 when the driver exports manual VGA support. Choose an output folder and **Record I/Q** to save interleaved unsigned I/Q bytes as RAW (`.cu8`) or lossless two-channel FLAC. Select **Hi-Fi RF (8 MSPS)** to reconstruct signed mono RF at the tuned frequency and save RAW or FLAC. Frequency and sample rate each offer presets and a custom value. Hi-Fi recording requires the entire tuned band to fit between DC and 4 MHz. The QC Center shows each Domesday and RTL recording separately. Each I/Q clip has a JSON report with received, enqueued and written sample-pair counts. An interrupted FLAC encoder leaves the written count unknown. A Hi-Fi report distinguishes received and accepted I/Q pairs from converted and written RF samples. Both report host queue overruns. Opening a tagged or named Hi-Fi recording selects the packaged Hi-Fi decoder and stereo meters. Device-side loss is unavailable because the stream has no sample sequence markers. Stop recording to leave the receiver running and start the next clip while the previous writer drains. Windows uses the bundled driver. Linux uses the system librtlsdr and device access permissions. On macOS install librtlsdr with Homebrew. An absolute `CAPTURERACK_RTLSDR_LIBRARY` selects a specific driver.

For decoded RF monitoring, open signed mono RF or start a Domesday Duplicator receiver. Choose the decoder family, standard and profile beside the instrument selector. Supported combinations follow the input sample rate. Decoded preview offers an active or full raster, FFmpeg BobWeaver, safe guides, signed Y/U/V line traces and stereo monitoring on audio tracks. CU8 files and native RTL-SDR I/Q use the RF instruments.

For Domesday Duplicator monitoring, select **Monitor → Domesday Duplicator**. Select the output rate, format and optional SW401 setting before starting the receiver. **FPGA test ramp** enables per-sample checks during capture and a second check of the completed file. Choose a recording folder and **Record RF**. Stopping a clip detaches the writer and keeps the ADC meter, waveform, FFT and receiver running while the file is verified. The FIFO status includes current occupancy, session peak and near-full sample count on firmware that provides telemetry. Windows uses WinUSB. Linux and macOS use libusb-1.0 (on macOS, `brew install libusb`). Linux requires permission to claim the device interface.

For RF measurements from a recording, select **Monitor → RF file playback**. Open or drop a mono S16/RAW, CU8 I/Q, RF FLAC or LDF file. **RF spectrum** shows frequency content. **Oscilloscope** shows up to 256 consecutive samples, with separate I and Q traces for CU8. Pause and move the slider to examine a particular sample window or use **Replay** at the end. Native Windows and Uno share the playback position, level measurements and instrument scales. The displayed sample rate sets the frequency and time scales. FLAC and LDF need FFmpeg and FFprobe. File playback is read-only.

Under **Settings → Audio output**, follow the system default or select a named device. Open **Speakers** to unmute or adjust the listening volume. The eight-channel test signal also offers four stereo pairs and a stereo downmix. The meters show the selected mix before listening volume and mute. Recordings keep every source channel independently of the listening route. A missing speaker output is retried automatically.

To record the test signal, choose an **Output folder** and a **Recording format**. **Raw MOV** (default) writes uncompressed 10-bit v210 and PCM. Choose **Software encoding** to select video and audio separately. The initial software profile uses FFV1 and FLAC 8. An explicitly saved audio codec such as PCM takes precedence. Once the first picture arrives, start recording. For MPEG-2 the app writes MP4 with the selected audio codec. PCM keeps its original bit depth. If MP4 finalization or verification fails, the recoverable MKV is retained. For FFV1 the app tries MOV and MP4 in order and keeps MKV if neither preserves the media signature. The encoding report beside the saved file lists the attempts. FFV1, ProRes 422 LT/422, H.264, H.265, AV1 and MPEG-2 use the same recording profiles as native WinUI. Audio choices include PCM, FLAC 8, AAC-LC at 320 kb/s and stereo MP2 at 384 kb/s. H.265 and AV1 require software deinterlacing for the interlaced test signal. The app checks the installed encoders before opening an encoded clip. **Stop recording** saves that clip and leaves preview running. Start another clip immediately, even while the previous one is being checked. Each clip has its own frame, sample and signal-loss counts. In **Quality control → Recorded clips**, select **View report** beside the clip you want.

The **Timing faults** scenario deliberately resets the input audio clock. For a clip that starts just after the 100 ms reset, raw MOV places the first video frame 100 ms after the first PCM sample. FFV1 + PCM starts both tracks at zero in this case. Uno follows the corresponding Windows writer for each format.

To check an existing file, select **Quality control** and **Open file…**.

- **MOV, MP4 and MKV** run the media decode checks and save the QC log, FrameMD5, and QCTools report beside the source. Use **View QC log** or **Open report folder** to inspect the files. Media checks require FFmpeg with `cropdetect`. The app checks its own directory and PATH, plus the standard Homebrew binary directories on macOS.
- **TS, TS192, and M2T** run the same transport checks as `CaptureRack.Probe firewire analyze`. The app shows the packet layout, transport errors, timestamp counts, and first affected packet indexes. Use **Save JSON report…** to export full per-PID statistics. TS checks require no FFmpeg or capture device. Use a separate decode check to assess audio and video quality.
- **DV** checks DIF framing and reports incomplete frames and trailing bytes. Use **Save JSON report…** for the structural report.

On Linux and macOS the camera inspector remembers the selected camera, video format and audio input. Linux also restores the selected input connector and uses a stable device link when the driver provides one. If the camera is unplugged, refreshing the list after reconnecting it restores the saved selection.

For a local Apple Silicon build, run this command on macOS with the .NET 11 SDK and Xcode installed.

```bash
dotnet publish src/UI/CaptureRack.Uno/CaptureRack.Uno.csproj -c Release -f net11.0-desktop -r osx-arm64 --self-contained -p:PackageFormat=app
```

The [macOS workflow](../../actions/workflows/uno-macos.yml?query=branch%3Amain+is%3Asuccess) publishes **CaptureRack-QC-macos-arm64** with `CaptureRack QC.app` inside. The CI bundle is for testing and has no Developer ID signature or notarization.

## Post-recording QC

After saving the MOV, CaptureRack runs QC in the background. Put `ffmpeg.exe` and `ffprobe.exe` from a recent FFmpeg build with the `cropdetect` filter on PATH or beside the executable. These tools read the saved file. Recording continues to use the DeckLink SDK directly.

For a recording named `tape.mov`, QC writes three files beside it.

- `tape.capture.json` records the input selections, capture counts and warnings, expected settings, and QC results.
- `tape.framemd5` contains MD5 hashes of the decoded video frames and audio blocks.
- `tape.mov.qctools.xml.gz` contains video signal statistics, crop detection, and audio statistics for QCTools.

QC checks that both tracks decode to the end and compares the decoded video frame and PCM sample counts with the recording counts. It also checks field order and PCM depth against the recording selections. The MOV remains available if QC fails or is canceled. Repeated checks use numbered filenames to preserve existing reports.

Use **Check MOV…** in the desktop app to run the same checks on an existing CaptureRack MOV, or use the probe command below. Offline QC works without a DeckLink card or its driver. On ARM64, use ARM64 builds of both FFmpeg tools. If the recording counts are unavailable, the command compares decoded counts against the MOV indexes.

```powershell
.\src\CaptureRack.Probe\bin\Release\net11.0-windows\win-x64\CaptureRack.Probe.exe qc 'D:\Captures\tape.mov'
```

## Command-line probe

Build and run from the repository root on a Windows machine with the .NET 11 SDK and Blackmagic Desktop Video installed.

```powershell
dotnet build src/CaptureRack.Probe -c Release
.\src\CaptureRack.Probe\bin\Release\net11.0-windows\win-x64\CaptureRack.Probe.exe list
.\src\CaptureRack.Probe\bin\Release\net11.0-windows\win-x64\CaptureRack.Probe.exe capture 0 10
```

`list` shows the current input routing and the 10-bit YUV modes available for it. `capture` takes a device index, a duration in seconds, and an optional mode code from `list` (for example, `ntsc` or `"pal "`). Without a mode, the probe uses the driver's detected mode or starts format detection with an available mode. Set video and audio input routing in Blackmagic Desktop Video Setup. The probe uses the existing routing and does not record to disk.

Capture reports valid video frames, no-input frames, PCM packets, audio peak, and frame and packet timestamps. Exit code `0` means the probe read both payloads and observed advancing timestamps without regressions. Exit code `2` means the stream ran but those conditions were not met. Exit code `1` indicates an invalid command or an SDK/setup error. A nonzero PCM peak confirms nonzero samples during the run. Use a known audio source to validate the selected physical input.

With no signal source, `capture 0 3 ntsc` can still exercise video and audio buffer access. The probe reports the first no-input video buffer separately and excludes it from the valid video frame count.

In the RF device list, select **File playback**, open a mono RF (.s16, .raw, .flac, .ldf) or I/Q (.cu8, stereo FLAC) recording, then press Play. Drag the timeline to seek or press Pause to resume later. Check the RF sample rate for headerless files. The recording controls are disabled while this source is selected.

RF display settings include Active video or Full raster, original interlaced frames or FFmpeg BobWeaver (BWDIF) ×1/×2, display aspect, safe areas and NTSC 480-line guides. Changing the decoder while previewing keeps the input session open.

For RTL-SDR Hi-Fi RF playback, open the reconstructed mono FLAC or signed 16-bit RAW file in the RF file player. Recognized Hi-Fi captures select VHS Hi-Fi automatically. Select NTSC or PAL to match the recording. Playback feeds 48 kHz stereo to the audio meter, PCM spectrum and local speaker monitor. The speaker button or M mutes monitoring independently of the meter. Native I/Q files stay in the RF monitor.

## Validation and hardware support

Run from the repository root with Python 3.11+, the repository SDK and FFmpeg/FFprobe on PATH. Use a new output directory per run. Each contains `validation.json` with the candidate version and commit, evidence source, elapsed time, outcome and first failed stage. Compare the same profile across checkouts. Short runs also retain individual test results and capture/queue measurements. The recovery profile kills its own test-signal capture process after the first durable cluster, recovers the file and fully decodes both tracks.

```powershell
python tools/validate.py short bin/check-short
dotnet publish src/CaptureRack.Probe -c Release -r win-x64 -o bin/check-probe
python tools/validate.py recovery bin/check-recovery --probe bin/check-probe/CaptureRack.Probe.exe
python tools/validate.py file bin/check-file --probe bin/check-probe/CaptureRack.Probe.exe --media example.mov
```

With a Domesday Duplicator 3.2 connected, obtain its instance ID with `CaptureRack.Probe rf list`. Run `python tools/validate.py ddd bin/check-ramp --probe bin/check-probe/CaptureRack.Probe.exe --device "<instance-id>"` for the 600-second, 40 MSPS FLAC baseline. Review the live and verified sample counts, FIFO coverage, queue peak and available disk before extending to `--seconds 28800`. The 2:1 disk estimate is 24 GB for ten minutes and 1.152 TB for eight hours. Actual compression varies. For A/V clock drift, feed stable audio and video to a DeckLink input and run `python tools/validate.py av-clock bin/check-clocks --probe bin/check-probe/CaptureRack.Probe.exe --device 0 --seconds 28800`. This profile measures change in A/V timestamp offset in 1/48000-second ticks. It stores clock observations without writing a long capture file.

| Source and mode | Platform | Evidence |
| --- | --- | --- |
| Domesday Duplicator 3.2, 40 MSPS ramp FLAC | Windows x64 | Physical ten-minute capture and per-sample decode, plus consecutive clips in one receiver session |
| Domesday Duplicator Legacy / 3.1 | Windows x64 | Legacy marker and transport fault simulation. Physical validation pending for both revisions |
| RTL-SDR Blog V4, I/Q and mono Hi-Fi | Windows x64 | Physical short RAW/FLAC captures and VGA adjustment. Recorded Hi-Fi files replayed |
| DeckLink and DirectShow | Windows x64 | Physical input and preview tests, simulated file counts and encoder faults. Eight-hour A/V drift baseline pending |
| i.LINK DV and HDV / D-VHS | Windows x64 | HM-DHX2 physical TS192 capture. DV/HDV format coverage from simulated sources |
| Built-in test-signal monitoring | Native Windows x64 and Uno on Windows x64, Linux X11 x64 and macOS ARM64 | Desktop checks cover Focus, Studio split and Scopes, Y waveform, RGB parade, vectorscope, stereo levels, QC navigation, signal loss and recovery, restart and active close. |
| RF file monitoring | Native Windows x64 and Uno Desktop | Known carriers verify the displayed FFT across paused inspection, seek and replay. Portable tests cover mono and I/Q, raw and compressed files, clip counts and exact sample positions. |
| Built-in test-signal recording | Native Windows x64 and Uno Desktop | Raw MOV and selectable software video/audio encoding. Fixtures compare decoded 10-bit frames, per-channel PCM, field order, timestamps and per-clip QC with the native Windows recording path. |
| Offline QC | Windows x64 / ARM64, Linux x64 X11 and macOS ARM64 Uno | Portable tests cover file routing, QC results and report contents. Desktop acceptance exercises the system picker, file drops, cancellation and report export. ARM64 live hardware validation is separate |

[Versioned hardware and engineering evidence through v0.7.0](docs/validation/through-v0.7.0.md)

### Release candidates

Dispatch **Verify release candidate** at the desired ref. Both Windows builds and the macOS bundle come from the same workflow SHA. The final artifact contains three verified ZIPs and `SHA256SUMS.txt`. For downloaded Actions artifacts, run `python tools/release.py NEW_DIRECTORY --artifacts ARTIFACT_DIRECTORY --version VERSION --commit FULL_SHA`. Omit `--artifacts` to verify existing ZIPs. Update the realtime package content hashes from the official NuGet archive when its version changes. Windows CI pins the FFmpeg release asset and digest independently for each architecture.
