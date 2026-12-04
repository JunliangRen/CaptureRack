#pragma once
#include "DeckLinkAPI.h"
#include <memory>

namespace cr_decklink {
struct Release {
    template<class T> void operator()(T* value) const { value->Release(); }
};
template<class T> using Owned = std::unique_ptr<T, Release>;
template<class T> Owned<T> query(IUnknown* device, REFIID id) {
    void* ptr = nullptr;
    if (device->QueryInterface(id, &ptr) != S_OK) return {};
    return Owned<T>(static_cast<T*>(ptr));
}
}
