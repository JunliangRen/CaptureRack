/* Driver-level deterministic fixture for the Unix receiver. Built against the host libusb ABI. */
#include <libusb.h>
#include <stdlib.h>
#include <stdint.h>
#include <string.h>
#include <unistd.h>

struct libusb_context { int unused; };
struct libusb_device { int unused; };
struct libusb_device_handle {
    uint64_t sample;
    unsigned char reg[256], latch;
    int claimed, running;
};
static int cancelled, callbacks, premature_free;
int ddd_cancelled(void) { return cancelled; }
int ddd_callbacks(void) { return callbacks; }
int ddd_premature_free(void) { return premature_free; }
static struct libusb_context ctx;
static struct libusb_device dev;
static struct libusb_device *devices[] = { &dev, NULL };
static struct libusb_endpoint_descriptor ep = { .bEndpointAddress = 0x81, .bmAttributes = 2, .wMaxPacketSize = 1024 };
static struct libusb_interface_descriptor alt = { .bNumEndpoints = 1, .endpoint = &ep };
static struct libusb_interface interface = { .altsetting = &alt, .num_altsetting = 1 };
static struct libusb_config_descriptor config = { .bNumInterfaces = 1, .interface = &interface };

int libusb_init(libusb_context **out) { *out = &ctx; return 0; }
void libusb_exit(libusb_context *c) { (void)c; }
ssize_t libusb_get_device_list(libusb_context *c, libusb_device ***out) { (void)c; *out = devices; return getenv("CAPTURERACK_FIXTURE_DDD_ABSENT") ? 0 : 1; }
void libusb_free_device_list(libusb_device **list, int unref) { (void)list; (void)unref; }
uint8_t libusb_get_bus_number(libusb_device *d) { (void)d; return 7; }
uint8_t libusb_get_device_address(libusb_device *d) { (void)d; return 2; }
int libusb_get_port_numbers(libusb_device *d, uint8_t *p, int n) { (void)d; if (n < 1) return -1; *p = 2; return 1; }
int libusb_get_device_descriptor(libusb_device *d, struct libusb_device_descriptor *out) {
    (void)d;
    *out = (struct libusb_device_descriptor){ .bLength = 18, .bDescriptorType = 1, .bcdUSB = 0x300,
        .idVendor = 0x1209, .idProduct = 0x2347, .bcdDevice = 0x100, .iProduct = 1 };
    return 0;
}
int libusb_open(libusb_device *d, libusb_device_handle **h) { (void)d; *h = calloc(1, sizeof(**h)); return *h ? 0 : -11; }
void libusb_close(libusb_device_handle *h) { free(h); }
libusb_device *libusb_get_device(libusb_device_handle *h) { (void)h; return &dev; }
int libusb_get_active_config_descriptor(libusb_device *d, struct libusb_config_descriptor **out) { (void)d; *out = &config; return 0; }
void libusb_free_config_descriptor(struct libusb_config_descriptor *c) { (void)c; }
int libusb_get_string_descriptor_ascii(libusb_device_handle *h, uint8_t idx, unsigned char *data, int capacity) {
    const char *name = "Domesday Duplicator (bb2e11aa)";
    (void)h;
    if (idx != 1 || capacity < (int)strlen(name)) return -1;
    memcpy(data, name, strlen(name)); return (int)strlen(name);
}
int libusb_claim_interface(libusb_device_handle *h, int i) { if (i || h->claimed) return -6; h->claimed = 1; return 0; }
int libusb_release_interface(libusb_device_handle *h, int i) { if (i || !h->claimed || h->running) return -6; h->claimed = 0; return 0; }
int libusb_set_interface_alt_setting(libusb_device_handle *h, int i, int a) { (void)h; return i || a ? -1 : 0; }
int libusb_clear_halt(libusb_device_handle *h, unsigned char e) { (void)h; return e == 0x81 ? 0 : -1; }
int libusb_control_transfer(libusb_device_handle *h, uint8_t type, uint8_t request, uint16_t value,
    uint16_t index, unsigned char *data, uint16_t length, unsigned int timeout) {
    (void)index; (void)timeout;
    if (!h->claimed) return -4;
    if (type == 0x81 && request == 10 && length == 1) return LIBUSB_ERROR_PIPE;
    if (type == 0xc0 && request == 0xb7 && length == 12) {
        memcpy(data, "\x44\x02\x02" "bb2e11aa" "\x01", 12); return 12;
    }
    if (type == 0xc0 && request == 0xb7 && length == 1) { *data = h->reg[value & 255]; return 1; }
    if (type == 0x40 && request == 0xb8) { h->reg[value >> 8] = (unsigned char)value; return 0; }
    if (type == 0x40 && request == 0xb5) { h->running = value; return 0; }
    return -9;
}

/* Transfers complete only in the event pump, in submission order. */
static struct libusb_transfer *pending[64];
static int count;
struct libusb_transfer *libusb_alloc_transfer(int iso) { return iso ? NULL : calloc(1, sizeof(struct libusb_transfer)); }
void libusb_free_transfer(struct libusb_transfer *t) {
    if (callbacks < cancelled) premature_free++;
    free(t);
}
int libusb_submit_transfer(struct libusb_transfer *t) {
    if (!t->dev_handle->running || count == 64) return -6;
    t->status = LIBUSB_TRANSFER_COMPLETED;
    pending[count++] = t; return 0;
}
int libusb_cancel_transfer(struct libusb_transfer *t) {
    for (int i = 0; i < count; i++)
        if (pending[i]->endpoint == t->endpoint && pending[i]->status != LIBUSB_TRANSFER_CANCELLED) {
            pending[i]->status = LIBUSB_TRANSFER_CANCELLED; cancelled++;
        }
    return 0;
}
int libusb_handle_events_timeout_completed(libusb_context *c, struct timeval *tv, int *completed) {
    (void)c;
    if (!count || *completed || (!tv->tv_sec && !tv->tv_usec)) return 0;
    struct libusb_transfer *t = pending[0];
    memmove(pending, pending + 1, (size_t)--count * sizeof(*pending));
    libusb_device_handle *h = t->dev_handle;
    if (t->status == LIBUSB_TRANSFER_CANCELLED) { callbacks++; t->actual_length = 0; }
    else if (t->type == LIBUSB_TRANSFER_TYPE_CONTROL) {
        unsigned char *p = t->buffer + 8;
        if (t->length != 31 || t->buffer[0] != 0xc0 || t->buffer[2] != 0x40) return -2;
        memset(p, 0, 23); p[0] = 0xbd; p[1] = 1; p[2] = ++h->latch;
        p[4] = 8; p[6] = 32; p[18] = 64; p[20] = 32; t->actual_length = 23;
    } else {
        int fault = getenv("CAPTURERACK_DDD_CANCEL_TEST") != NULL;
        for (int i = 0; i < t->length / 2; i++, h->sample++) {
            uint64_t n = h->sample;
            // Skip one ADC code after startup discard and one complete delivered transfer.
            if (fault && n >= 4194304 + 131072 + 12345) n++;
            ((uint16_t *)t->buffer)[i] = (uint16_t)((n / 65536 % 63) << 10 | n % 1021);
        }
        t->actual_length = t->length;
        usleep(3000);
    }
    t->callback(t);
    return 0;
}
