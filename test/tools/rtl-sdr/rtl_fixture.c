/* A small ABI fixture for the portable receiver tests. The complex tone has half-scale amplitude at +sample_rate/4. */
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#ifdef _WIN32
#include <windows.h>
typedef volatile LONG counter;
static int get(counter *v) { return InterlockedCompareExchange(v, 0, 0); }
static void set(counter *v, int n) { InterlockedExchange(v, n); }
static void delay(uint32_t us) { Sleep((us + 999) / 1000); }
#else
#include <stdatomic.h>
#include <unistd.h>
typedef _Atomic int counter;
static int get(counter *v) { return atomic_load(v); }
static void set(counter *v, int n) { atomic_store(v, n); }
static void delay(uint32_t us) { usleep(us); }
#endif

static counter mode, opens, closes, cancels, reading, vga;
static uint32_t frequency, rate;
static int gain, agc, manual;
void fixture_mode(int n) { set(&mode, n); }
int fixture_value(int key) {
    switch (key) {
        case 0: return get(&opens);
        case 1: return get(&closes);
        case 2: return get(&cancels);
        case 3: return get(&reading);
        case 4: return get(&vga);
        case 5: return manual;
        case 6: return gain;
        case 7: return agc;
        default: return -1;
    }
}
uint32_t rtlsdr_get_device_count(void) { return get(&mode) == 1 ? 0 : 1; }
const char *rtlsdr_get_device_name(uint32_t index) { (void)index; return "RTL fixture"; }
int rtlsdr_get_device_usb_strings(uint32_t index, char *m, char *p, char *s) {
    (void)index; strcpy(m,"RTLSDRBlog"); strcpy(p,"Blog V4"); strcpy(s,"fixture"); return 0;
}
int rtlsdr_open(void **handle, uint32_t index) {
    if (index || get(&mode) == 2) return -6;
    *handle = &rate; set(&opens, get(&opens)+1); return 0;
}
int rtlsdr_close(void *dev) { (void)dev; set(&closes, get(&closes)+1); return 0; }
int rtlsdr_get_tuner_type(void *d) { (void)d; return 6; }
int rtlsdr_get_tuner_gains(void *d, int *g) { (void)d; if (g) g[0]=0; return 1; }
int rtlsdr_is_blog_v4(void *d) { (void)d; return get(&mode) != 6; }
int rtlsdr_set_blog_v4_vga_index(void *d, int n) { (void)d; set(&vga,n); return 0; }
int rtlsdr_set_center_freq(void *d, uint32_t n) { (void)d; frequency=n; return 0; }
uint32_t rtlsdr_get_center_freq(void *d) { (void)d; return frequency; }
int rtlsdr_set_sample_rate(void *d, uint32_t n) { (void)d; rate=n; return 0; }
uint32_t rtlsdr_get_sample_rate(void *d) { (void)d; return rate; }
int rtlsdr_set_tuner_gain(void *d, int n) { (void)d; gain=n; return 0; }
int rtlsdr_get_tuner_gain(void *d) { (void)d; return gain; }
int rtlsdr_set_tuner_gain_mode(void *d, int n) { (void)d; manual=n; return 0; }
int rtlsdr_set_agc_mode(void *d, int n) { (void)d; agc=n; return 0; }
int rtlsdr_get_freq_correction(void *d) { (void)d; return 0; }
int rtlsdr_reset_buffer(void *d) { (void)d; return 0; }
int rtlsdr_cancel_async(void *d) {
    (void)d; set(&cancels,get(&cancels)+1); set(&reading,0); return 0;
}
typedef void (*callback)(unsigned char *,uint32_t,void *);
int rtlsdr_read_async(void *d, callback cb, void *ctx, uint32_t blocks, uint32_t len) {
    (void)d; (void)blocks;
    unsigned char *buf = (unsigned char *)malloc(len);
    if (!buf) return -1;
    int error = 0;
    uint32_t sequence = 0;
    /* One unsigned byte per component. Deliver each block at the configured pair rate. */
    uint32_t interval_us = rate ? (uint32_t)((uint64_t)len * 500000 / rate) : 2000;
    set(&reading,1);
    while (get(&reading)) {
        int m=get(&mode);
        if (m==4) { error=-4; break; }
        if (m!=3) {
            for (uint32_t i=0;i<len;i+=2) {
                static const unsigned char tone[8] = {192,128,128,192,64,128,128,64};
                uint32_t phase = (sequence++ % 4) * 2;
                buf[i]=tone[phase]; buf[i+1]=tone[phase+1];
            }
            cb(buf,m==5 ? len-2 : len,ctx);
            memset(buf, 0, len);
        }
        delay(interval_us);
    }
    set(&reading,0); free(buf); return error;
}
