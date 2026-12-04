// Substitute only the vendor factories. Discovery, input routing, callbacks and the writer are production code.
#include "Packets.cpp"
#include <chrono>
#include <cmath>
#include <vector>
#include <thread>

namespace {
#ifdef __APPLE__
using Text = CFStringRef;
Text text(const char* value) { return CFStringCreateWithCString(nullptr, value, kCFStringEncodingUTF8); }
#else
using Text = const char*;
Text text(const char* value) { return strdup(value); }
#endif

// SDK interface objects are owned by the iterator or by a single capture session.
template<class Interface>
class Object : public Interface {
    std::atomic<ULONG> refs{1};
public:
    HRESULT QueryInterface(REFIID, LPVOID* out) override { *out = nullptr; return E_NOINTERFACE; }
    ULONG AddRef() override { return ++refs; }
    ULONG Release() override { auto left = --refs; if (!left) delete this; return left; }
protected:
    virtual ~Object() = default;
};

#include "WindowVanc.h"

class Mode final : public Object<IDeckLinkDisplayMode> {
    BMDDisplayMode id;
public:
    explicit Mode(BMDDisplayMode id) : id(id) {}
    HRESULT GetName(Text* value) override { *value = text(id == bmdModeNTSC ? "Fixture NTSC" : "Fixture 25p"); return S_OK; }
    BMDDisplayMode GetDisplayMode() override { return id; }
    long GetWidth() override { return id == bmdModeNTSC ? 720 : 32; }
    long GetHeight() override { return id == bmdModeNTSC ? 486 : 8; }
    HRESULT GetFrameRate(BMDTimeValue* d, BMDTimeScale* s) override { *d = id == bmdModeNTSC ? 1001 : 1; *s = id == bmdModeNTSC ? 30000 : 25; return S_OK; }
    BMDFieldDominance GetFieldDominance() override { return id == bmdModeNTSC ? bmdLowerFieldFirst : bmdProgressiveFrame; }
    BMDDisplayModeFlags GetFlags() override { return 0; }
};

class Modes final : public Object<IDeckLinkDisplayModeIterator> {
    int position = 0;
public:
    HRESULT Next(IDeckLinkDisplayMode** out) override {
        static constexpr BMDDisplayMode modes[] = {bmdModePALp, bmdModeHD1080p25, bmdModeNTSC};
        *out = position < 3 ? new Mode(modes[position]) : nullptr;
        ++position;
        return *out ? S_OK : S_FALSE;
    }
};

std::atomic<int> sessions{0}, deliveredPairs{0}, videoRoute{1}, signalPresent{1};
std::atomic<int> audioRoute{bmdAudioConnectionEmbedded}, analogFlags{8}, consumerLevel{1};
std::atomic<double> leftGain{2.5}, rightGain{-1.5};
std::atomic<bool> switchMode{false}, failRead{false}, failVideoOpen{false};

class Attributes final : public Object<IDeckLinkProfileAttributes> {
public:
    HRESULT GetInt(uint32_t key, int64_t* out) override {
        switch (key) {
        case BMDDeckLinkPersistentID: *out = 42; break;
        case BMDDeckLinkVideoInputConnections: *out = bmdVideoConnectionSDI | bmdVideoConnectionHDMI |
            bmdVideoConnectionComponent | bmdVideoConnectionComposite | bmdVideoConnectionSVideo; break;
        case BMDDeckLinkAudioInputConnections: *out = bmdAudioConnectionEmbedded | bmdAudioConnectionAnalogRCA; break;
        case BMDDeckLinkMaximumAudioChannels: *out = 2; break;
        default: return E_NOTIMPL;
        }
        return S_OK;
    }
    HRESULT GetFlag(uint32_t key, bool* value) override {
        if (key != BMDDeckLinkSupportsInputFormatDetection) return E_NOTIMPL;
        *value = true; return S_OK;
    }
    HRESULT GetFloat(uint32_t, double*) override { return E_NOTIMPL; }
    HRESULT GetString(uint32_t, Text*) override { return E_NOTIMPL; }
    HRESULT GetStringWithParam(uint32_t, uint64_t, Text*) override { return E_NOTIMPL; }
};

// Negative disables the status interface. Zero represents an unlocked connector.
std::atomic<int> idleMode{-1};
class Status final : public Object<IDeckLinkStatus> {
public:
    HRESULT GetFlag(uint32_t id, bool* out) override {
        if (id != bmdDeckLinkStatusVideoInputSignalLocked) return E_NOTIMPL;
        *out = idleMode.load() > 0; return S_OK;
    }
    HRESULT GetInt(uint32_t id, int64_t* out) override {
        if (id != bmdDeckLinkStatusDetectedVideoInputMode) return E_NOTIMPL;
        *out = idleMode.load(); return S_OK;
    }
    HRESULT GetFloat(uint32_t, double*) override { return E_NOTIMPL; }
    HRESULT GetString(uint32_t, Text*) override { return E_NOTIMPL; }
    HRESULT GetBytes(uint32_t, void*, uint32_t*) override { return E_NOTIMPL; }
    HRESULT GetInterface(uint32_t, void**) override { return E_NOTIMPL; }
    HRESULT GetFlagWithParam(uint32_t, uint64_t, bool*) override { return E_NOTIMPL; }
    HRESULT GetIntWithParam(uint32_t, uint64_t, int64_t*) override { return E_NOTIMPL; }
    HRESULT GetFloatWithParam(uint32_t, uint64_t, double*) override { return E_NOTIMPL; }
    HRESULT GetStringWithParam(uint32_t, uint64_t, Text*) override { return E_NOTIMPL; }
    HRESULT GetBytesWithParam(uint32_t, uint64_t, void*, uint32_t*) override { return E_NOTIMPL; }
};

class Card final : public IDeckLink, public IDeckLinkInput, public IDeckLinkConfiguration {
    std::atomic<ULONG> refs{1};
    cr_decklink::Owned<IDeckLinkInputCallback> callback;
    std::atomic<bool> receiving{false};
    std::thread worker;
    BMDPixelFormat activePixel = bmdFormat8BitYUV;
    bool wideAudio = false;
    BMDDisplayMode activeMode = bmdModeUnknown;
public:
    HRESULT QueryInterface(REFIID id, LPVOID* out) override {
        if (!std::memcmp(&id, &IID_IDeckLinkInput, sizeof(id))) *out = static_cast<IDeckLinkInput*>(this);
        else if (!std::memcmp(&id, &IID_IDeckLinkConfiguration, sizeof(id))) *out = static_cast<IDeckLinkConfiguration*>(this);
        else if (idleMode >= 0 && !std::memcmp(&id, &IID_IDeckLinkStatus, sizeof(id))) { *out = new Status(); return S_OK; }
        else if (!std::memcmp(&id, &IID_IDeckLinkProfileAttributes, sizeof(id))) { *out = new Attributes(); return S_OK; }
        else { *out = nullptr; return E_NOINTERFACE; }
        AddRef(); return S_OK;
    }
    ULONG AddRef() override { return ++refs; }
    ULONG Release() override { auto left = --refs; if (!left) delete this; return left; }
    HRESULT GetModelName(Text* out) override { return GetDisplayName(out); }
    HRESULT GetDisplayName(Text* out) override { *out = text("Studio SDK fixture"); return S_OK; }
    HRESULT DoesSupportVideoMode(BMDVideoConnection connection, BMDDisplayMode requested, BMDPixelFormat pixel,
        BMDVideoInputConversionMode, BMDSupportedVideoModeFlags, BMDDisplayMode* mode, bool* ok) override {
        *mode = requested;
        *ok = (requested == bmdModePALp || requested == bmdModeHD1080p25 ||
            (requested == bmdModeNTSC && connection == bmdVideoConnectionSDI)) &&
            (pixel == bmdFormat8BitYUV || pixel == bmdFormat10BitYUV);
        return S_OK;
    }
    HRESULT GetDisplayModeIterator(IDeckLinkDisplayModeIterator** out) override { *out = new Modes(); return S_OK; }
    HRESULT EnableVideoInput(BMDDisplayMode mode, BMDPixelFormat pixel, BMDVideoInputFlags) override {
        if ((mode != bmdModePALp && mode != bmdModeHD1080p25 && mode != bmdModeNTSC) ||
            (pixel != bmdFormat8BitYUV && pixel != bmdFormat10BitYUV)) return E_FAIL;
        if (failVideoOpen.exchange(false)) return E_FAIL;
        activeMode = mode;
        activePixel = pixel;
        return S_OK;
    }
    HRESULT EnableAudioInput(BMDAudioSampleRate rate, BMDAudioSampleType depth, uint32_t channels) override {
        if (rate != 48000 || (depth != 16 && depth != 32) || channels != 2) return E_FAIL;
        wideAudio = depth == 32;
        return S_OK;
    }
    HRESULT SetCallback(IDeckLinkInputCallback* next) override {
        if (next) next->AddRef();
        callback.reset(next);
        return S_OK;
    }
    HRESULT StartStreams() override {
        if (worker.joinable() || !callback) return E_FAIL;
        receiving = true;
        ++sessions;
        worker = std::thread([this] {
            auto next = std::chrono::steady_clock::now();
            for (int i = 0; receiving; ++i) {
                if (switchMode.exchange(false)) {
                    Mode nextMode(bmdModeHD1080p25);
                    callback->VideoInputFormatChanged(bmdVideoInputDisplayModeChanged, &nextMode, 0);
                }
                if (activeMode == bmdModeNTSC) {
                    ScanFrame frame(i, !signalPresent.load(), failRead.exchange(false));
                    callback->VideoInputFrameArrived(&frame, nullptr);
                } else {
                    Frame frame(i, !signalPresent.load(), failRead.exchange(false), activePixel);
                    Pcm audio(i, wideAudio);
                    callback->VideoInputFrameArrived(&frame, &audio);
                    ++deliveredPairs;
                }
                next += std::chrono::milliseconds(40);
                std::this_thread::sleep_until(next);
            }
        });
        return S_OK;
    }
    HRESULT StopStreams() override { receiving = false; if (worker.joinable()) worker.join(); return S_OK; }
    HRESULT DisableVideoInput() override { return S_OK; }
    HRESULT DisableAudioInput() override { return S_OK; }
    HRESULT SetInt(uint32_t key, int64_t value) override {
        if (key >= bmdDeckLinkConfigVANCSourceLine1Mapping && key <= bmdDeckLinkConfigVANCSourceLine3Mapping) {
            mappings[key - bmdDeckLinkConfigVANCSourceLine1Mapping] = static_cast<int>(value); return S_OK;
        }
        if (key == bmdDeckLinkConfigAudioInputConnection) { audioRoute = static_cast<int>(value); return S_OK; }
        if (key == bmdDeckLinkConfigAnalogVideoInputFlags) { analogFlags = static_cast<int>(value); return S_OK; }
        if (key != bmdDeckLinkConfigVideoInputConnection) return E_NOTIMPL;
        videoRoute = static_cast<int>(value); return S_OK;
    }
    HRESULT GetInt(uint32_t key, int64_t* out) override {
        if (key >= bmdDeckLinkConfigVANCSourceLine1Mapping && key <= bmdDeckLinkConfigVANCSourceLine3Mapping)
            *out = mappings[key - bmdDeckLinkConfigVANCSourceLine1Mapping].load();
        else if (key == bmdDeckLinkConfigVideoInputConnection) *out = videoRoute.load();
        else if (key == bmdDeckLinkConfigAudioInputConnection) *out = audioRoute;
        else if (key == bmdDeckLinkConfigAnalogVideoInputFlags) *out = analogFlags;
        else return E_NOTIMPL;
        return S_OK;
    }
    HRESULT GetDisplayMode(BMDDisplayMode, IDeckLinkDisplayMode**) override { return E_NOTIMPL; }
    HRESULT SetScreenPreviewCallback(IDeckLinkScreenPreviewCallback*) override { return E_NOTIMPL; }
    HRESULT EnableVideoInputWithAllocatorProvider(BMDDisplayMode, BMDPixelFormat, BMDVideoInputFlags, IDeckLinkVideoBufferAllocatorProvider*) override { return E_NOTIMPL; }
    HRESULT GetAvailableVideoFrameCount(uint32_t*) override { return E_NOTIMPL; }
    HRESULT GetAvailableAudioSampleFrameCount(uint32_t*) override { return E_NOTIMPL; }
    HRESULT PauseStreams() override { return E_NOTIMPL; }
    HRESULT FlushStreams() override { return E_NOTIMPL; }
    HRESULT GetHardwareReferenceClock(BMDTimeScale, BMDTimeValue*, BMDTimeValue*, BMDTimeValue*) override { return E_NOTIMPL; }
    HRESULT SetFlag(uint32_t key, bool value) override {
        if (key != bmdDeckLinkConfigAnalogAudioConsumerLevels) return E_NOTIMPL;
        consumerLevel = value; return S_OK;
    }
    HRESULT GetFlag(uint32_t key, bool* out) override {
        if (key != bmdDeckLinkConfigAnalogAudioConsumerLevels) return E_NOTIMPL;
        *out = consumerLevel != 0; return S_OK;
    }
    HRESULT SetFloat(uint32_t key, double value) override {
        if (key == bmdDeckLinkConfigAnalogAudioInputScaleChannel1) leftGain = value;
        else if (key == bmdDeckLinkConfigAnalogAudioInputScaleChannel2) rightGain = value;
        else return E_NOTIMPL;
        return S_OK;
    }
    HRESULT GetFloat(uint32_t key, double* out) override {
        if (key == bmdDeckLinkConfigAnalogAudioInputScaleChannel1) *out = leftGain;
        else if (key == bmdDeckLinkConfigAnalogAudioInputScaleChannel2) *out = rightGain;
        else return E_NOTIMPL;
        return S_OK;
    }
    HRESULT SetString(uint32_t, Text) override { return E_NOTIMPL; }
    HRESULT GetString(uint32_t, Text*) override { return E_NOTIMPL; }
    HRESULT SetFlagWithParam(uint32_t, uint64_t, bool) override { return E_NOTIMPL; }
    HRESULT GetFlagWithParam(uint32_t, uint64_t, bool*) override { return E_NOTIMPL; }
    HRESULT SetIntWithParam(uint32_t, uint64_t, int64_t) override { return E_NOTIMPL; }
    HRESULT GetIntWithParam(uint32_t, uint64_t, int64_t*) override { return E_NOTIMPL; }
    HRESULT SetFloatWithParam(uint32_t, uint64_t, double) override { return E_NOTIMPL; }
    HRESULT GetFloatWithParam(uint32_t, uint64_t, double*) override { return E_NOTIMPL; }
    HRESULT SetStringWithParam(uint32_t, uint64_t, Text) override { return E_NOTIMPL; }
    HRESULT GetStringWithParam(uint32_t, uint64_t, Text*) override { return E_NOTIMPL; }
    HRESULT WriteConfigurationToPreferences() override { return E_NOTIMPL; }
};

class Devices final : public Object<IDeckLinkIterator> {
    bool emitted = false;
public:
    HRESULT Next(IDeckLink** out) override {
        *out = emitted ? nullptr : new Card();
        emitted = true;
        return *out ? S_OK : S_FALSE;
    }
};
class Api final : public Object<IDeckLinkAPIInformation> {
public:
    HRESULT GetInt(uint32_t id, int64_t* value) override {
        if (id != BMDDeckLinkAPIVersion) return E_NOTIMPL;
        *value = 0x10000000; return S_OK;
    }
    HRESULT GetFlag(uint32_t, bool*) override { return E_NOTIMPL; }
    HRESULT GetFloat(uint32_t, double*) override { return E_NOTIMPL; }
    HRESULT GetString(uint32_t, Text*) override { return E_NOTIMPL; }
};
}

extern "C" IDeckLinkIterator* CreateDeckLinkIteratorInstance() { return new Devices(); }
extern "C" IDeckLinkAPIInformation* CreateDeckLinkAPIInformationInstance() { return new Api(); }
extern "C" int fixture_delivered_pairs() { return deliveredPairs.load(); }
extern "C" int fixture_sessions() { return sessions.load(); }
extern "C" void fixture_analog(int* video, int* audio, int* flags, int* consumer, double* left, double* right) {
    *video = videoRoute; *audio = audioRoute; *flags = analogFlags; *consumer = consumerLevel;
    *left = leftGain; *right = rightGain;
}
extern "C" int fixture_route() { return videoRoute.load(); }
extern "C" void fixture_signal(int value) { signalPresent = value; }
extern "C" void fixture_idle_mode(int mode) { idleMode = mode; }
extern "C" void fixture_external_route(int route) { videoRoute = route; }
extern "C" void fixture_change_mode() { switchMode = true; }
extern "C" void fixture_vanc(int scenario) { scanScenario = scenario; videoRoute = bmdVideoConnectionHDMI; }
extern "C" void fixture_fail_mapped_read() { failMappedRead = true; }
extern "C" int fixture_mappings() { return mappings[0] * 10000 + mappings[1] * 100 + mappings[2]; }
extern "C" void fixture_fail_open() { failVideoOpen = true; }
extern "C" void fixture_fail_read() { failRead = true; }
