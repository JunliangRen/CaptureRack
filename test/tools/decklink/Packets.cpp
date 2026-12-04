// Use the production callback and the SDK's actual C++ interfaces on both Unix ABIs.
#include "../../../src/Capture/CaptureCards/CaptureRack.DeckLink/Unix/DeckLinkInput.cpp"
#include <array>

namespace {
class Frame final : public IDeckLinkVideoInputFrame, public IDeckLinkVideoBuffer {
    unsigned refs = 1;
    bool reading = false;
    std::array<uint8_t, 128 * 8> data;
    BMDPixelFormat pixel;
    int index;
    bool noInput;
    bool failRead;
public:
    Frame(int index, bool noInput, bool failRead = false, BMDPixelFormat pixel = bmdFormat8BitYUV)
        : pixel(pixel), index(index), noInput(noInput), failRead(failRead) { data.fill(static_cast<uint8_t>(index)); }
    bool released() const { return !reading && refs == 1; }
    HRESULT QueryInterface(REFIID id, LPVOID* out) override {
        *out = nullptr;
        if (std::memcmp(&id, &IID_IDeckLinkVideoBuffer, sizeof(id))) return E_NOINTERFACE;
        *out = static_cast<IDeckLinkVideoBuffer*>(this);
        AddRef();
        return S_OK;
    }
    ULONG AddRef() override { return ++refs; }
    ULONG Release() override { return --refs; }
    long GetWidth() override { return 32; }
    long GetHeight() override { return 8; }
    long GetRowBytes() override { return pixel == bmdFormat8BitYUV ? 64 : 128; }
    BMDPixelFormat GetPixelFormat() override { return pixel; }
    BMDFrameFlags GetFlags() override { return noInput ? bmdFrameHasNoInputSource : bmdFrameFlagDefault; }
    HRESULT GetStreamTime(BMDTimeValue* time, BMDTimeValue* duration, BMDTimeScale scale) override {
        *duration = scale / 25;
        *time = index * *duration;
        return S_OK;
    }
    HRESULT GetBytes(void** value) override { *value = data.data(); return reading && !failRead ? S_OK : E_FAIL; }
    HRESULT GetSize(uint64_t* size) override { *size = GetRowBytes() * GetHeight(); return reading ? S_OK : E_FAIL; }
    HRESULT StartAccess(BMDBufferAccessFlags flags) override {
        if (reading || flags != bmdBufferAccessRead) return E_FAIL;
        reading = true;
        return S_OK;
    }
    HRESULT EndAccess(BMDBufferAccessFlags flags) override {
        if (!reading || flags != bmdBufferAccessRead) return E_FAIL;
        reading = false;
        data.fill(0);
        return S_OK;
    }
    HRESULT GetTimecode(BMDTimecodeFormat, IDeckLinkTimecode**) override { return E_NOTIMPL; }
    HRESULT GetAncillaryData(IDeckLinkVideoFrameAncillary**) override { return E_NOTIMPL; }
    HRESULT GetHardwareReferenceTimestamp(BMDTimeScale, BMDTimeValue*, BMDTimeValue*) override { return E_NOTIMPL; }
};
class Pcm final : public IDeckLinkAudioInputPacket {
    std::array<int16_t, 1920 * 2> samples;
    std::array<int32_t, 1920 * 2> wideSamples;
    int index;
    bool wide;
public:
    explicit Pcm(int index, bool wide = false) : index(index), wide(wide) {
        const auto value = static_cast<int16_t>(index * 257);
        if (wide) wideSamples.fill(static_cast<int32_t>(value) * 65536 + 123);
        else samples.fill(value);
    }
    HRESULT QueryInterface(REFIID, LPVOID* out) override { *out = nullptr; return E_NOINTERFACE; }
    ULONG AddRef() override { return 2; }
    ULONG Release() override { return 1; }
    long GetSampleFrameCount() override { return 1920; }
    HRESULT GetPacketTime(BMDTimeValue* time, BMDTimeScale scale) override { *time = index * scale / 25; return S_OK; }
    HRESULT GetBytes(void** value) override { *value = wide ? static_cast<void*>(wideSamples.data()) : static_cast<void*>(samples.data()); return S_OK; }
};
}

extern "C" int cr_fixture_emit(Samples delivery, int index, int noInput) {
    Callback receiver(delivery, nullptr);
    Frame frame(index, noInput != 0);
    Pcm pcm(index);
    receiver.VideoInputFrameArrived(&frame, &pcm);
    receiver.detach();
    receiver.VideoInputFrameArrived(&frame, &pcm); // must never call the managed target again
    return frame.released() ? 0 : 1;
}
