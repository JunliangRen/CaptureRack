// Included with the window fixture's SDK Object implementation.
std::atomic<int> scanScenario{0};
std::atomic<bool> failMappedRead{false};
std::array<std::atomic<int>, 3> mappings{9, 10, 11};

class Packet final : public Object<IDeckLinkAncillaryPacket> {
    int index;
public:
    explicit Packet(int index) : index(index) {}
    HRESULT GetBytes(BMDAncillaryPacketFormat, const void**, uint32_t*) override { return E_NOTIMPL; }
    uint8_t GetDID() override { return 0; }
    uint8_t GetSDID() override { return 0; }
    uint32_t GetLineNumber() override { return index == 0 ? 12 : 15; }
    uint8_t GetDataStreamIndex() override { return 0; }
    BMDAncillaryDataSpace GetDataSpace() override { return index == 0 ? bmdAncillaryDataSpaceVANC : bmdAncillaryDataSpaceHANC; }
};

class PacketIterator final : public Object<IDeckLinkAncillaryPacketIterator> {
    int index = 0;
public:
    HRESULT Next(IDeckLinkAncillaryPacket** result) override {
        *result = index < 2 ? new Packet(index++) : nullptr;
        return *result ? S_OK : S_FALSE;
    }
};

class FramePackets final : public Object<IDeckLinkVideoFrameAncillaryPackets> {
public:
    HRESULT GetPacketIterator(IDeckLinkAncillaryPacketIterator** result) override { *result = new PacketIterator(); return S_OK; }
    HRESULT GetFirstPacketByID(uint8_t, uint8_t, IDeckLinkAncillaryPacket**) override { return E_NOTIMPL; }
    HRESULT AttachPacket(IDeckLinkAncillaryPacket*) override { return E_NOTIMPL; }
    HRESULT DetachPacket(IDeckLinkAncillaryPacket*) override { return E_NOTIMPL; }
    HRESULT DetachAllPackets() override { return E_NOTIMPL; }
};

static uint8_t caption(int x) {
    double clock = (x - 22.0) / 26.8125;
    int bit = static_cast<int>(std::floor(clock - 6.75));
    constexpr uint32_t word = 4 | (0xc1 << 3) | (0xc2 << 11);
    if (clock >= -0.25 && clock < 6.75) return static_cast<uint8_t>(std::round(64 + 48 * std::sin(6.283185307179586 * clock)));
    return bit >= 0 && bit < 19 && ((word >> bit) & 1) ? 112 : 16;
}

class RawAncillary final : public Object<IDeckLinkVideoFrameAncillary> {
    std::array<uint8_t, 1440> bytes{};
public:
    HRESULT GetBufferForVerticalBlankingLine(uint32_t line, void** data) override {
        if (line != 21) return E_FAIL;
        for (int x = 0; x < 720; x++) bytes[2 * x + 1] = caption(x);
        *data = bytes.data(); return S_OK;
    }
    BMDPixelFormat GetPixelFormat() override { return bmdFormat8BitYUV; }
    BMDDisplayMode GetDisplayMode() override { return bmdModeNTSC; }
};

class ScanFrame final : public Frame {
    std::vector<uint32_t> video;
public:
    ScanFrame(int index, bool noInput, bool fail) : Frame(index, noInput, fail, bmdFormat10BitYUV), video(480 * 486) {
        for (int row = 0; row < 3; row++) {
            int line = mappings[row].load();
            for (int x = 0; x < 720; x++) {
                int luma = line == 21 ? caption(x) : line == 18 && x % 56 < 28 ? 120 : 16;
                int slot = x * 2 + 1;
                video[row * 480 + slot / 3] |= static_cast<uint32_t>(luma * 4) << ((slot % 3) * 10);
            }
        }
    }
    long GetWidth() override { return 720; }
    long GetHeight() override { return 486; }
    long GetRowBytes() override { return 1920; }
    HRESULT GetBytes(void** data) override {
        if (failMappedRead.exchange(false)) return E_FAIL;
        auto hr = Frame::GetBytes(data);
        if (hr == S_OK) *data = video.data();
        return hr;
    }
    HRESULT QueryInterface(REFIID id, LPVOID* out) override {
        if (scanScenario == 1 && !std::memcmp(&id, &IID_IDeckLinkVideoFrameAncillaryPackets, sizeof(id))) {
            *out = static_cast<IDeckLinkVideoFrameAncillaryPackets*>(new FramePackets()); return S_OK;
        }
        return Frame::QueryInterface(id, out);
    }
    HRESULT GetAncillaryData(IDeckLinkVideoFrameAncillary** out) override {
        *out = scanScenario == 1 ? new RawAncillary() : nullptr;
        return *out ? S_OK : E_NOTIMPL;
    }
};
