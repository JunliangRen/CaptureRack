#include "DeckLinkAPI.h"
#include <cstdlib>
#include <memory>
#include <string>

namespace {
struct Release {
    template<class T> void operator()(T* value) const { value->Release(); }
};
template<class T> using Owned = std::unique_ptr<T, Release>;
template<class T> Owned<T> query(IDeckLink* device, REFIID id) {
    void* ptr = nullptr;
    if (device->QueryInterface(id, &ptr) != S_OK) return {};
    return Owned<T>(static_cast<T*>(ptr));
}

#ifdef __APPLE__
using VendorString = CFStringRef;
struct ReleaseString { void operator()(VendorString str) const { CFRelease(str); } };
std::string copyString(VendorString value) {
    std::unique_ptr<const __CFString, ReleaseString> owned(value);
    auto capacity = CFStringGetMaximumSizeForEncoding(CFStringGetLength(value), kCFStringEncodingUTF8);
    std::string result(static_cast<size_t>(capacity) + 1, '\0');
    if (!CFStringGetCString(value, result.data(), result.size(), kCFStringEncodingUTF8)) return {};
    result.resize(std::char_traits<char>::length(result.c_str()));
    return result;
}
#else
using VendorString = const char*;
std::string copyString(VendorString value) {
    std::unique_ptr<void, decltype(&std::free)> owned(const_cast<char*>(value), std::free);
    return value;
}
#endif

struct Device {
    int64_t persistentId;
    uint32_t hasId, videoMask, audioMask, currentVideo, currentAudio, maxChannels;
    uint32_t hasInput, detectsFormat, hardwareEncoder, vancMapping, analogFlags, consumerLevels, audioGain;
    int32_t locked; // -1 when the device does not report signal status
};
using OnDevice = int (*)(const Device*, const char*);
using OnMode = int (*)(uint32_t, uint32_t, uint32_t, int32_t, int32_t, int64_t, int64_t, uint32_t, const char*);

int readModes(IDeckLinkInput* input, uint32_t mask, uint32_t current, OnMode onMode) {
    IDeckLinkDisplayModeIterator* raw = nullptr;
    if (input->GetDisplayModeIterator(&raw) != S_OK || !raw) return -1;
    Owned<IDeckLinkDisplayModeIterator> iterator(raw);
    for (;;) {
        IDeckLinkDisplayMode* rawMode = nullptr;
        auto hr = iterator->Next(&rawMode);
        Owned<IDeckLinkDisplayMode> mode(rawMode);
        if (hr == S_FALSE) return 0;
        if (hr != S_OK || !mode) return -1;
        VendorString text = nullptr;
        BMDTimeValue duration;
        BMDTimeScale scale;
        if (mode->GetName(&text) != S_OK || !text) return -1;
        auto name = copyString(text);
        if (mode->GetFrameRate(&duration, &scale) != S_OK || duration <= 0 || scale <= 0) return -1;
        auto id = mode->GetDisplayMode();
        // Connection zero queries the currently available formats on devices with no configured connection.
        for (uint64_t bit = 0; bit <= UINT32_MAX; bit = bit == 0 ? 1 : bit << 1) {
            auto connection = static_cast<uint32_t>(bit);
            if (connection != current && !(connection & mask)) continue;
            for (auto format : {bmdFormat10BitYUV, bmdFormat8BitYUV}) {
                bool supported = false;
                BMDDisplayMode actual{};
                if (input->DoesSupportVideoMode(connection, id, format, bmdNoVideoInputConversion,
                        bmdSupportedVideoModeDefault, &actual, &supported) != S_OK) return -1;
                if (supported && !onMode(connection, format, id, mode->GetWidth(), mode->GetHeight(),
                        duration, scale, mode->GetFieldDominance(), name.c_str())) return -1;
            }
        }
    }
}

int readDevice(IDeckLink* device, OnDevice onDevice, OnMode onMode) {
    Device row{};
    row.locked = -1;
    auto input = query<IDeckLinkInput>(device, IID_IDeckLinkInput);
    row.hasInput = input != nullptr;
    row.hardwareEncoder = query<IDeckLinkEncoderInput>(device, IID_IDeckLinkEncoderInput) != nullptr;
    if (auto attrs = query<IDeckLinkProfileAttributes>(device, IID_IDeckLinkProfileAttributes)) {
        row.hasId = attrs->GetInt(BMDDeckLinkPersistentID, &row.persistentId) == S_OK;
        int64_t value;
        bool flag;
        if (attrs->GetInt(BMDDeckLinkVideoInputConnections, &value) == S_OK) row.videoMask = static_cast<uint32_t>(value);
        if (attrs->GetInt(BMDDeckLinkAudioInputConnections, &value) == S_OK) row.audioMask = static_cast<uint32_t>(value);
        if (attrs->GetInt(BMDDeckLinkMaximumAudioChannels, &value) == S_OK && value > 0 && value <= UINT32_MAX)
            row.maxChannels = static_cast<uint32_t>(value);
        row.detectsFormat = attrs->GetFlag(BMDDeckLinkSupportsInputFormatDetection, &flag) == S_OK && flag;
    }
    if (auto config = query<IDeckLinkConfiguration>(device, IID_IDeckLinkConfiguration)) {
        int64_t value;
        bool flag;
        double gain;
        if (config->GetInt(bmdDeckLinkConfigVideoInputConnection, &value) == S_OK) row.currentVideo = static_cast<uint32_t>(value);
        if (config->GetInt(bmdDeckLinkConfigAudioInputConnection, &value) == S_OK) row.currentAudio = static_cast<uint32_t>(value);
        row.analogFlags = config->GetInt(bmdDeckLinkConfigAnalogVideoInputFlags, &value) == S_OK;
        row.consumerLevels = config->GetFlag(bmdDeckLinkConfigAnalogAudioConsumerLevels, &flag) == S_OK;
        row.audioGain = config->GetFloat(bmdDeckLinkConfigAnalogAudioInputScaleChannel1, &gain) == S_OK;
        row.vancMapping = config->GetInt(bmdDeckLinkConfigVANCSourceLine1Mapping, &value) == S_OK &&
            config->GetInt(bmdDeckLinkConfigVANCSourceLine2Mapping, &value) == S_OK &&
            config->GetInt(bmdDeckLinkConfigVANCSourceLine3Mapping, &value) == S_OK;
    }
    if (auto status = query<IDeckLinkStatus>(device, IID_IDeckLinkStatus)) {
        bool locked;
        if (status->GetFlag(bmdDeckLinkStatusVideoInputSignalLocked, &locked) == S_OK) row.locked = locked ? 1 : 0;
    }
    VendorString text = nullptr;
    if (device->GetDisplayName(&text) != S_OK || !text) return -1;
    auto name = copyString(text);
    if (!onDevice(&row, name.c_str())) return -1;
    return input ? readModes(input.get(), row.videoMask, row.currentVideo, onMode) : 0;
}
}

extern "C" int cr_decklink_catalog(uint32_t* version, OnDevice onDevice, OnMode onMode) noexcept {
    try {
        Owned<IDeckLinkAPIInformation> info(CreateDeckLinkAPIInformationInstance());
        if (!info) return 1; // Desktop Video runtime unavailable
        int64_t value;
        if (info->GetInt(BMDDeckLinkAPIVersion, &value) != S_OK) return -1;
        *version = static_cast<uint32_t>(value);
        Owned<IDeckLinkIterator> iterator(CreateDeckLinkIteratorInstance());
        if (!iterator) return -1;
        for (;;) {
            IDeckLink* raw = nullptr;
            auto hr = iterator->Next(&raw);
            Owned<IDeckLink> device(raw);
            if (hr == S_FALSE) return 0;
            if (hr != S_OK || !device || readDevice(device.get(), onDevice, onMode) != 0) return -1;
        }
    } catch (...) {
        return -1;
    }
}
