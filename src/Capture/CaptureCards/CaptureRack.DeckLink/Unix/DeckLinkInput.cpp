#include "DeckLinkSdk.h"
#include <atomic>
#include <cstring>
#include <mutex>
#include <new>

namespace {
using namespace cr_decklink;

struct Video {
    IDeckLinkVideoInputFrame* frame;
    int32_t width, height, stride;
    uint32_t format, flags;
};
using Samples = void (*)(const Video*, IDeckLinkAudioInputPacket*);
using ModeChanged = void (*)(uint32_t);

class Callback final : public IDeckLinkInputCallback {
    std::atomic<ULONG> refs{1};
    std::mutex gate;
    Samples samples;
    ModeChanged mode;
public:
    Callback(Samples samples, ModeChanged mode) : samples(samples), mode(mode) {}
    HRESULT QueryInterface(REFIID iid, LPVOID* result) override {
        if (!result) return E_POINTER;
        *result = nullptr;
        auto unknown = CFUUIDGetUUIDBytes(IUnknownUUID);
        if (std::memcmp(&iid, &unknown, sizeof(iid)) && std::memcmp(&iid, &IID_IDeckLinkInputCallback, sizeof(iid)))
            return E_NOINTERFACE;
        *result = static_cast<IDeckLinkInputCallback*>(this);
        AddRef();
        return S_OK;
    }
    ULONG AddRef() override { return ++refs; }
    ULONG Release() override {
        auto remaining = --refs;
        if (!remaining) delete this;
        return remaining;
    }
    HRESULT VideoInputFrameArrived(IDeckLinkVideoInputFrame* frame, IDeckLinkAudioInputPacket* audio) override {
        std::lock_guard<std::mutex> lock(gate);
        if (samples) {
            Video video{};
            if (frame) {
                video = {frame, static_cast<int32_t>(frame->GetWidth()), static_cast<int32_t>(frame->GetHeight()),
                    static_cast<int32_t>(frame->GetRowBytes()), frame->GetPixelFormat(), frame->GetFlags()};
            }
            samples(frame ? &video : nullptr, audio);
        }
        return S_OK;
    }
    HRESULT VideoInputFormatChanged(BMDVideoInputFormatChangedEvents, IDeckLinkDisplayMode* detected,
            BMDDetectedVideoInputFormatFlags) override {
        std::lock_guard<std::mutex> lock(gate);
        if (mode && detected) mode(detected->GetDisplayMode());
        return S_OK;
    }
    void detach() {
        // Drain active managed calls even if a disconnected device rejects SetCallback(nullptr).
        std::lock_guard<std::mutex> lock(gate);
        samples = nullptr;
        mode = nullptr;
    }
};

struct Input {
    Owned<IDeckLinkInput> input;
    Owned<IDeckLinkStatus> status;
    Owned<IDeckLinkConfiguration> config;
    Owned<Callback> callback;

    HRESULT clearCallback() {
        if (!callback) return S_OK;
        callback->detach();
        auto hr = input->SetCallback(nullptr);
        callback.reset();
        return hr;
    }
    ~Input() { clearCallback(); }
};
}

extern "C" {
int cr_decklink_open(int index, int useId, int64_t persistentId, Input** result) {
    *result = nullptr;
    Owned<IDeckLinkIterator> iterator(CreateDeckLinkIteratorInstance());
    if (!iterator) return E_FAIL;
    for (int current = 0; ; ++current) {
        IDeckLink* raw = nullptr;
        auto hr = iterator->Next(&raw);
        Owned<IDeckLink> device(raw);
        if (hr != S_OK || !device) return hr < 0 ? hr : E_HANDLE;
        if (useId) {
            auto attrs = query<IDeckLinkProfileAttributes>(device.get(), IID_IDeckLinkProfileAttributes);
            int64_t id;
            if (!attrs || attrs->GetInt(BMDDeckLinkPersistentID, &id) != S_OK || id != persistentId) continue;
        } else if (current != index) continue;
        auto input = query<IDeckLinkInput>(device.get(), IID_IDeckLinkInput);
        if (!input) return E_NOINTERFACE;
        *result = new (std::nothrow) Input{std::move(input), query<IDeckLinkStatus>(device.get(), IID_IDeckLinkStatus),
            query<IDeckLinkConfiguration>(device.get(), IID_IDeckLinkConfiguration), {}};
        return *result ? S_OK : E_OUTOFMEMORY;
    }
}
int cr_decklink_open_for_status(int index, int useId, int64_t persistentId, Input** result) {
    auto hr = cr_decklink_open(index, useId, persistentId, result);
    return hr == E_HANDLE ? S_FALSE : hr;
}
void cr_decklink_close(Input* h) { delete h; }
int cr_decklink_has_status(Input* h) { return h->status ? 1 : 0; }
int cr_decklink_busy(Input* h, int64_t* value) {
    return h->status ? h->status->GetInt(bmdDeckLinkStatusBusy, value) : E_NOINTERFACE;
}
int cr_decklink_detected(Input* h, int64_t* mode) {
    return h->status ? h->status->GetInt(bmdDeckLinkStatusDetectedVideoInputMode, mode) : E_NOINTERFACE;
}
int cr_decklink_lock(Input* h, int* locked) {
    bool value = false;
    auto hr = h->status ? h->status->GetFlag(bmdDeckLinkStatusVideoInputSignalLocked, &value) : E_NOINTERFACE;
    *locked = value;
    return hr;
}
int cr_decklink_get_int(Input* h, uint32_t id, int64_t* value) { return h->config ? h->config->GetInt(id, value) : E_NOINTERFACE; }
int cr_decklink_set_int(Input* h, uint32_t id, int64_t value) { return h->config ? h->config->SetInt(id, value) : E_NOINTERFACE; }
int cr_decklink_get_flag(Input* h, uint32_t id, int* value) {
    bool flag = false;
    auto hr = h->config ? h->config->GetFlag(id, &flag) : E_NOINTERFACE;
    *value = flag;
    return hr;
}
int cr_decklink_set_flag(Input* h, uint32_t id, int value) { return h->config ? h->config->SetFlag(id, value != 0) : E_NOINTERFACE; }
int cr_decklink_get_float(Input* h, uint32_t id, double* value) { return h->config ? h->config->GetFloat(id, value) : E_NOINTERFACE; }
int cr_decklink_set_float(Input* h, uint32_t id, double value) { return h->config ? h->config->SetFloat(id, value) : E_NOINTERFACE; }

int cr_decklink_enable_video(Input* h, uint32_t mode, uint32_t format, uint32_t flags) {
    return h->input->EnableVideoInput(mode, format, flags);
}
int cr_decklink_enable_audio(Input* h, uint32_t rate, uint32_t depth, uint32_t channels) {
    return h->input->EnableAudioInput(rate, depth, channels);
}
int cr_decklink_callback(Input* h, Samples samples, ModeChanged mode) {
    if (!samples) return h->clearCallback();
    if (h->callback) return E_UNEXPECTED;
    h->callback.reset(new (std::nothrow) Callback(samples, mode));
    if (!h->callback) return E_OUTOFMEMORY;
    auto hr = h->input->SetCallback(h->callback.get());
    if (hr < 0) { h->callback->detach(); h->callback.reset(); }
    return hr;
}
int cr_decklink_start(Input* h) { return h->input->StartStreams(); }
int cr_decklink_stop(Input* h) { return h->input->StopStreams(); }
int cr_decklink_disable_video(Input* h) { return h->input->DisableVideoInput(); }
int cr_decklink_disable_audio(Input* h) { return h->input->DisableAudioInput(); }

int cr_decklink_time(IDeckLinkVideoInputFrame* frame, int64_t* time, int64_t* duration, int64_t scale) {
    return frame->GetStreamTime(time, duration, scale);
}
int cr_decklink_read(IDeckLinkVideoInputFrame* frame, IDeckLinkVideoBuffer** result) {
    auto buffer = query<IDeckLinkVideoBuffer>(frame, IID_IDeckLinkVideoBuffer);
    if (!buffer) return E_NOINTERFACE;
    auto hr = buffer->StartAccess(bmdBufferAccessRead);
    if (hr >= 0) *result = buffer.release();
    return hr;
}
int cr_decklink_buffer(IDeckLinkVideoBuffer* buffer, void** data, uint64_t* length) {
    auto hr = buffer->GetBytes(data);
    return hr < 0 ? hr : buffer->GetSize(length);
}
int cr_decklink_end_read(IDeckLinkVideoBuffer* buffer) {
    Owned<IDeckLinkVideoBuffer> owned(buffer);
    return buffer->EndAccess(bmdBufferAccessRead);
}
int cr_decklink_packet_iterator(IDeckLinkVideoInputFrame* frame, IDeckLinkAncillaryPacketIterator** result) {
    auto packets = query<IDeckLinkVideoFrameAncillaryPackets>(frame, IID_IDeckLinkVideoFrameAncillaryPackets);
    return packets ? packets->GetPacketIterator(result) : E_NOINTERFACE;
}
int cr_decklink_next_vanc_line(IDeckLinkAncillaryPacketIterator* iterator, uint32_t* line) {
    IDeckLinkAncillaryPacket* raw = nullptr;
    auto hr = iterator->Next(&raw);
    Owned<IDeckLinkAncillaryPacket> packet(raw);
    if (hr != S_OK || !packet) return hr == S_OK ? S_FALSE : hr;
    *line = packet->GetDataSpace() == bmdAncillaryDataSpaceVANC ? packet->GetLineNumber() : 0;
    return S_OK;
}
void cr_decklink_end_packets(IDeckLinkAncillaryPacketIterator* iterator) { iterator->Release(); }
int cr_decklink_ancillary(IDeckLinkVideoInputFrame* frame, IDeckLinkVideoFrameAncillary** result, uint32_t* format) {
    auto hr = frame->GetAncillaryData(result);
    if (hr == S_OK && *result) *format = (*result)->GetPixelFormat();
    return hr;
}
void* cr_decklink_vbi_row(IDeckLinkVideoFrameAncillary* ancillary, uint32_t line) {
    void* bytes = nullptr;
    return ancillary->GetBufferForVerticalBlankingLine(line, &bytes) == S_OK ? bytes : nullptr;
}
void cr_decklink_end_ancillary(IDeckLinkVideoFrameAncillary* ancillary) { ancillary->Release(); }
int cr_decklink_audio_frames(IDeckLinkAudioInputPacket* packet) { return static_cast<int>(packet->GetSampleFrameCount()); }
int cr_decklink_audio_time(IDeckLinkAudioInputPacket* packet, int64_t* time, int64_t scale) { return packet->GetPacketTime(time, scale); }
int cr_decklink_audio_data(IDeckLinkAudioInputPacket* packet, void** data) { return packet->GetBytes(data); }
}
