#include <stdatomic.h>
#include <stdio.h>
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
    "{\"index\":1,\"subtype\":846624121,\"width\":1280,\"height\":720,\"ranges\":[[[1,25],[1,25]]]}," \
    "{\"index\":2,\"subtype\":1785750887,\"width\":1280,\"height\":720,\"ranges\":[[[1,25],[1,25]]]}," \
    "{\"index\":3,\"subtype\":1983000880,\"width\":1280,\"height\":720,\"ranges\":[[[1,25],[1,25]]]}," \
    "{\"index\":4,\"subtype\":1836069494,\"width\":1280,\"height\":720,\"ranges\":[[[1,25],[1,25]]]}," \
    "{\"index\":5,\"subtype\":1515870810,\"width\":1280,\"height\":720,\"ranges\":[[[1,25],[1,25]]]}]"

char *cr_camera_catalog(void)
{
    static const char *const responses[] = {
        "{\"access\":0,\"devices\":[]}", "{\"access\":1,\"devices\":[]}", "{\"access\":2,\"devices\":[]}",
        "{\"access\":3,\"devices\":[]}",
        "{\"access\":3,\"devices\":[{\"id\":\"A\",\"name\":\"Camera\"," MODES "},{\"id\":\"B\",\"name\":\"Camera\"," MODES "}]}",
        "{\"access\":0,\"devices\":[]}",
        "{\"access\":3,\"devices\":[{\"id\":\"A\",\"name\":\"Camera\"," MODES "}]}",
        "{\"access\":3,\"devices\":[{\"id\":\"B\",\"name\":\"Camera\"," MODES "},{\"id\":\"A\",\"name\":\"Camera\"," MODES "}]}"
    };
    int value = atomic_load(&state);
    return strdup(responses[value]);
}

static atomic_int focus = 2;
int fixture_focus_mode(void) { return atomic_load(&focus); }

char *cr_camera_properties(const char *id, const char *edit, int mode, char **failure)
{
    *failure = NULL;
    if (atomic_load(&state) != 4 || strcmp(id, "B")) {
        *failure = strdup("Camera disconnected."); return NULL;
    }
    if (edit) {
        if (strcmp(edit, "Focus") || (mode != 0 && mode != 2)) {
            *failure = strdup("Unsupported mode."); return NULL;
        }
        atomic_store(&focus, mode);
    }
    char json[192];
    snprintf(json, sizeof(json), "[{\"id\":\"Focus\",\"current\":%d,\"modes\":[0,2]}]", atomic_load(&focus));
    return strdup(json);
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

static atomic_int audio_access, audio_requests, lose_audio, pause_audio;
void fixture_audio_pause(int paused) { atomic_store(&pause_audio, paused); }

void fixture_audio_set(int access) { atomic_store(&audio_access, access); }
int fixture_audio_requests(void) { return atomic_load(&audio_requests); }
void fixture_audio_disconnect(void) { atomic_store(&lose_audio, 1); }

char *cr_audio_catalog(void)
{
    static const char *const json[] = {
        "{\"access\":0,\"devices\":[]}", "{\"access\":1,\"devices\":[]}", "{\"access\":2,\"devices\":[]}",
        "{\"access\":3,\"devices\":[{\"Id\":\"mic-B\",\"Name\":\"Stereo input\",\"Rate\":48000,\"Channels\":2,\"Bits\":16}]}"
    };
    return strdup(json[atomic_load(&audio_access)]);
}

int cr_audio_request(void (*complete)(void *), void *context)
{
    atomic_fetch_add(&audio_requests, 1);
    atomic_store(&audio_access, 2);
    complete(context);
    return 1;
}

static atomic_int sessions, drop_requested, picture_state;
void fixture_picture_state(int value) { atomic_store(&picture_state, value); }
int fixture_camera_sessions(void) { return atomic_load(&sessions); }
void fixture_camera_drop(void) { atomic_store(&drop_requested, 1); }

char *cr_camera_run_av_v2(const char *id, uint32_t index, uint32_t subtype, uint32_t width, uint32_t height,
                    uint32_t numerator, uint32_t denominator, void *context, int (*stop)(void *),
                    void (*frame)(void *, const uint8_t *, size_t, int, int64_t, int64_t, int),
                    const char *audio_id, int rate, int channels, int bits,
                    void (*pcm)(void *, const uint8_t *, size_t, int64_t, int64_t, const char *), int metadataOnly)
{
    if (atomic_load(&picture_state) == 3) return strdup("Camera disconnected.");
    int jpeg = index == 2 && subtype == 0x6a706567;
    int v210 = index == 3 && subtype == 0x76323130;
    int mpeg2 = index == 4 && subtype == 0x6d703276;
    int opaque = index == 5 && subtype == 0x5a5a5a5a;
    if (metadataOnly != opaque || strcmp(id, "B") || (!opaque && !jpeg && !v210 && !mpeg2 && (index != 1 || subtype != 0x32767579)) || width != 1280 || height != 720 ||
        numerator != 1 || denominator != 25) return strdup("Unexpected camera configuration.");
    if (audio_id && (strcmp(audio_id, "mic-B") || rate != 48000 || channels != 2 || bits != 16))
        return strdup("Unexpected PCM input or format.");
    int16_t stereo[1920 * 2];
    for (int i = 0; i < 1920; ++i) {
        stereo[i * 2] = (int16_t)(i - 960);
        stereo[i * 2 + 1] = (int16_t)(8192 - i);
    }
    size_t pitch = v210 ? ((width + 47) / 48) * 128 : width * 2;
    size_t size = pitch * height;
    uint8_t *bytes = malloc(size);
    if (!bytes) return strdup("Camera fixture allocation failed.");
    if (jpeg || mpeg2) {
        const char *path = getenv(jpeg ? "CAPTURERACK_TEST_JPEG" : "CAPTURERACK_TEST_MPEG2");
        FILE *file = path ? fopen(path, "rb") : NULL;
        size_t length = file ? fread(bytes, 1, size, file) : 0;
        if (file) fclose(file);
        if (length <= 2 || length == size) { free(bytes); return strdup("Missing or invalid compressed camera sample."); }
        size = length;
    }
    atomic_fetch_add(&sessions, 1);
    for (int64_t i = 0; !stop(context); ++i) {
        int state = atomic_load(&picture_state);
        if (atomic_exchange(&drop_requested, 0)) {
            frame(context, NULL, 0, 0, INT64_MIN, INT64_MIN, 1);
        } else if (state != 1) {
            if (v210) {
                memset(bytes, 0, size);
                for (unsigned row = 0; row < height; ++row) {
                    uint32_t y = 65 + 4 * ((i + row) % 200);
                    uint32_t u = 321 + row % 16, v = 683 - row % 16;
                    uint32_t *words = (uint32_t *)(bytes + pitch * row);
                    for (unsigned x = 0; x < width; x += 6, words += 4) {
                        words[0] = u | (y << 10) | (v << 20);
                        words[1] = y;
                        if (x + 2 < width) {
                            words[1] |= (u << 10) | (y << 20);
                            words[2] = v | (y << 10);
                        }
                        if (x + 4 < width) {
                            words[2] |= u << 20;
                            words[3] = y | (v << 10) | (y << 20);
                        }
                    }
                }
            } else if (!opaque && !jpeg && !mpeg2) {
                for (size_t offset = 0; offset < size; offset += 2) {
                    bytes[offset] = 128;
                    bytes[offset + 1] = (uint8_t)(16 + i % 200);
                }
            }
            frame(context, opaque ? NULL : bytes, opaque ? 13 : jpeg && state == 2 ? 2 : size, 1, 50000000 + i * 400000, 400000, opaque ? 2 : 0);
        }
        if (audio_id) {
            if (atomic_exchange(&lose_audio, 0)) {
                pcm(context, NULL, 0, INT64_MIN, INT64_MIN, "Simulated microphone disconnected.");
                audio_id = NULL;
            } else if (!atomic_load(&pause_audio)) {
                pcm(context, (const uint8_t *)stereo, sizeof(stereo), 50100000 + i * 400000, 400000, NULL);
            }
        }
        usleep(40000);
    }
    free(bytes);
    return NULL;
}
