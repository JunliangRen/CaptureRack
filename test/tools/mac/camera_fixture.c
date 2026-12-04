#include <stdatomic.h>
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
