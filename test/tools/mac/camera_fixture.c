#include <stdatomic.h>
#include <stdint.h>
#include <unistd.h>
#include <stdlib.h>
#include <string.h>

// The window drives permission and hot-plug changes through these test-only exports.
static atomic_int state, requests;
static void (*pending)(void *);
static void *pending_context;
void fixture_camera_set(int next) { atomic_store(&state, next); }
int fixture_camera_requests(void) { return atomic_load(&requests); }

#define MODES "\"minDuration\":[1001,30000],\"maxDuration\":[1001,30000],\"active\":0," \
    "\"formats\":[{\"index\":0,\"subtype\":846624121,\"width\":720,\"height\":480,\"ranges\":[[[1001,30000],[1001,30000]]]}," \
    "{\"index\":1,\"subtype\":846624121,\"width\":1280,\"height\":720,\"ranges\":[[[1,25],[1,25]]]}]"

char *cr_camera_catalog(void)
{
    static const char *const responses[] = {
        "{\"access\":0,\"devices\":[]}", "{\"access\":1,\"devices\":[]}", "{\"access\":2,\"devices\":[]}",
        "{\"access\":3,\"devices\":[]}",
        "{\"access\":3,\"devices\":[{\"id\":\"A\",\"name\":\"Camera\"," MODES "},{\"id\":\"B\",\"name\":\"Camera\"," MODES "}]}"
    };
    int value = atomic_load(&state);
    return strdup(responses[value == 5 ? 0 : value]);
}

void cr_camera_free(void *value) { free(value); }

int cr_camera_request(void (*complete)(void *), void *context)
{
    if (atomic_load(&state) == 5) {
        pending = complete;
        pending_context = context;
        atomic_fetch_add(&requests, 1);
        return 1;
    }
    atomic_fetch_add(&requests, 1);
    atomic_store(&state, 2);
    complete(context);
    return 1;
}

void fixture_camera_finish(void)
{
    atomic_store(&state, 2);
    pending(pending_context);
    pending = NULL;
    pending_context = NULL;
}

static atomic_int sessions, drop_requested;
int fixture_camera_sessions(void) { return atomic_load(&sessions); }
void fixture_camera_drop(void) { atomic_store(&drop_requested, 1); }

char *cr_camera_run(const char *id, uint32_t index, uint32_t subtype, uint32_t width, uint32_t height,
                    uint32_t numerator, uint32_t denominator, void *context, int (*stop)(void *),
                    void (*frame)(void *, const uint8_t *, size_t, int, int64_t, int64_t, int))
{
    if (strcmp(id, "B") || index != 1 || subtype != 0x32767579 || width != 1280 || height != 720 ||
        numerator != 1 || denominator != 25) return strdup("Unexpected camera configuration.");
    size_t size = (size_t)width * height * 2;
    uint8_t *bytes = malloc(size);
    if (!bytes) return strdup("Camera fixture allocation failed.");
    atomic_fetch_add(&sessions, 1);
    for (int64_t i = 0; !stop(context); ++i) {
        if (atomic_exchange(&drop_requested, 0)) {
            frame(context, NULL, 0, 0, INT64_MIN, INT64_MIN, 1);
        } else {
            for (size_t offset = 0; offset < size; offset += 2) {
                bytes[offset] = 128;
                bytes[offset + 1] = (uint8_t)(16 + i % 200);
            }
            frame(context, bytes, size, 1, 50000000 + i * 400000, 400000, 0);
        }
        usleep(40000);
    }
    free(bytes);
    return NULL;
}
