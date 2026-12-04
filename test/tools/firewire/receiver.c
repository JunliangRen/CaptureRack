#include <libraw1394/raw1394.h>
#include <libiec61883/iec61883.h>
#include <libavc1394/avc1394.h>
#include <libavc1394/rom1394.h>
#include <assert.h>
#include <fcntl.h>
#include <stdlib.h>
#include <stdatomic.h>
#include <libraw1394/csr.h>
#include <string.h>
#include <unistd.h>

struct raw1394_handle {
    int fd;
    unsigned generation, packet;
    raw1394_iso_recv_handler_t cb;
    fcp_handler_t fcp;
};
static int mode, disconnects, shutdowns;
static atomic_int handles, queries, release_status;
int fixture_queries(void) { return queries; }
void fixture_release_status(void) { release_status = 1; }
static unsigned char dv_frame[144000];
static int dv_size;
void fixture_dv(const unsigned char *data, int size) {
    assert(size == 120000 || size == 144000);
    memcpy(dv_frame, data, size);
    dv_size = size;
}
void fixture_reset(int scenario) {
    assert(handles == 0);
    mode = scenario;
    queries = release_status = 0;
    disconnects = shutdowns = 0;
}
int fixture_handles(void) { return handles; }
int fixture_disconnects(void) { return disconnects; }
int fixture_shutdowns(void) { return shutdowns; }
raw1394handle_t raw1394_new_handle(void) {
    raw1394handle_t h = calloc(1, sizeof(*h));
    h->fd = open("/dev/zero", O_RDONLY);
    assert(h->fd >= 0);
    handles++;
    return h;
}
void raw1394_destroy_handle(raw1394handle_t h) {
    close(h->fd);
    free(h);
    handles--;
}
int raw1394_get_port_info(raw1394handle_t h, struct raw1394_portinfo *info, int maxports) { return 1; }
raw1394handle_t raw1394_new_handle_on_port(int port) { return port == 0 ? raw1394_new_handle() : NULL; }
nodeid_t raw1394_get_local_id(raw1394handle_t h) { return 0xffc0; }
int raw1394_get_nodecount(raw1394handle_t h) { return 3; }
unsigned raw1394_get_generation(raw1394handle_t h) { return h->generation; }
int avc1394_check_subunit_type(raw1394handle_t h, nodeid_t node, int type) {
    return type == AVC1394_SUBUNIT_TYPE_VCR && node == 0xffc2;
}
octlet_t rom1394_get_guid(raw1394handle_t h, nodeid_t node) { return node == 0xffc2 ? 0x0123456789abcdefULL : 0; }
int iec61883_cmp_connect(raw1394handle_t h, nodeid_t output, int *op, nodeid_t input, int *ip, int *bw) {
    assert(output == 0xffc2 && input == 0xffc0 && *op == -1 && *ip == -1 && *bw);
    *op = 2; *ip = 0; *bw = 32;
    return mode == 4 ? -1 : 19;
}
int iec61883_cmp_disconnect(raw1394handle_t h, nodeid_t output, int op, nodeid_t input, int ip, unsigned channel, unsigned bw) {
    assert(output == 0xffc2 && input == 0xffc0 && op == 2 && ip == 0 && channel == 19 && bw == 32);
    disconnects++;
    return mode == 7 || mode == 8 ? -1 : 0;
}
int raw1394_iso_recv_init(raw1394handle_t h, raw1394_iso_recv_handler_t cb, unsigned packets, unsigned size,
    unsigned char channel, enum raw1394_iso_dma_recv_mode dma, int interval) {
    assert(channel == 19 && size >= 488 && dma == RAW1394_DMA_PACKET_PER_BUFFER);
    h->cb = cb;
    return mode == 5 ? -1 : 0;
}
int raw1394_iso_recv_start(raw1394handle_t h, int cycle, int tags, int sync) {
    assert(tags == 2 && cycle == -1);
    return mode == 6 ? -1 : 0;
}
void raw1394_iso_shutdown(raw1394handle_t h) { shutdowns++; }
int raw1394_get_fd(raw1394handle_t h) { return h->fd; }
fcp_handler_t raw1394_set_fcp_handler(raw1394handle_t h, fcp_handler_t cb) {
    fcp_handler_t old = h->fcp;
    h->fcp = cb;
    return old;
}
int raw1394_start_fcp_listen(raw1394handle_t h) { return mode >= 10 ? 0 : -1; }
int raw1394_stop_fcp_listen(raw1394handle_t h) { return 0; }
int raw1394_write(raw1394handle_t h, nodeid_t node, nodeaddr_t addr, size_t len, quadlet_t *data) {
    unsigned char reply[12];
    assert(h->cb == NULL && h->fcp != NULL && node == 0xffc2);
    assert(addr == CSR_REGISTER_BASE + CSR_FCP_COMMAND);
    assert(len <= sizeof(reply) && len >= 4 && len % 4 == 0);
    memcpy(reply, data, len);
    assert(reply[0] == 1); /* STATUS only */
    if (++queries == 1 && mode == 10)
        for (int i = 0; i < 1000 && !release_status; i++) usleep(1000);
    if (mode == 11) { h->generation++; return -1; }
    reply[0] = 0x0c;
    if (reply[2] == 0xd0) {
        reply[2] = 0xc4; reply[3] = 0x65;
        h->fcp(h, 0xffc1, 1, len, reply); /* wrong deck */
        h->fcp(h, node, 0, len, reply); /* command, not a response */
        reply[0] = 0x0f;
        h->fcp(h, node, 1, len, reply); /* interim */
        reply[0] = 0x0c; reply[2] = 0xc3; reply[3] = 0x75;
    } else if (reply[2] == 0x57) {
        reply[4] = 0x94; reply[5] = 0x35; reply[6] = 0x02; reply[7] = 0x01;
    } else if (reply[2] == 0xb2) reply[3] = 0x70;
    else reply[0] = 8;
    h->fcp(h, node, 1, len, reply);
    return 0;
}
int raw1394_loop_iterate(raw1394handle_t h) {
    if (h->fcp) return 0;
    if (mode >= 10) usleep(1000);
    unsigned n = h->packet++;
    if (mode == 9) {
        unsigned char dv[488] = {0};
        dv[1] = 120; dv[3] = n; dv[4] = 0x80; dv[5] = dv_size == 144000 ? 0x80 : 0;
        memcpy(dv + 8, dv_frame + ((n + 1) * 480 % dv_size), 480);
        h->cb(h, dv, sizeof(dv), 19, 1, 0, n, 0);
        return 0;
    }
    if (n == 4 && mode == 2) { h->generation++; return 0; }
    if (n == 4 && mode == 3) return -1;
    unsigned char p[200] = {0};
    p[1] = 6; p[2] = 0xc4; p[3] = n * 8; p[4] = 0xa0;
    p[8] = 0xf1; p[9] = 0x23; p[10] = 0x45; p[11] = n;
    p[12] = 0x47; p[13] = 0x1f; p[14] = 0xff; p[15] = 0x10 | (n & 15);
    h->cb(h, p, sizeof(p), 19, 1, 0, n, (mode == 1 || mode == 8) && n == 4 ? 2 : 0);
    return 0;
}
