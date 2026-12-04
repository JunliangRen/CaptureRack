// MMAP capture fixture built against the host UAPI. Mapping, FD close and unmapping use libc.
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <linux/videodev2.h>
#include <poll.h>
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include <string.h>
#include <time.h>
#include <sys/mman.h>
#include <sys/syscall.h>
#include <unistd.h>

static unsigned dequeued, queued, returned, stopped;
static int active;
static char scenario[32];
static unsigned pixel_format;
static unsigned extent, width, height;
static int window_source;
static int fail(int error) { errno = error; return -1; }

int open(const char *path, int flags, ...)
{
    if (strncmp(path, "fixture/", 8) || strlen(path + 8) >= sizeof(scenario) ||
        (flags & O_ACCMODE) != O_RDWR || !(flags & O_NONBLOCK) || !(flags & O_CLOEXEC))
        return fail(EINVAL);
    strcpy(scenario, path + 8);
    window_source = !strcmp(scenario, "window");
    extent = window_source ? 4 * 1024 * 1024 : 4096;
    queued = dequeued = returned = stopped = 0;
    active = 0;
    int fd = memfd_create("capturerack-v4l2-stream", MFD_CLOEXEC);
    if (fd < 0) return -1;
    if (ftruncate(fd, 4 * extent) < 0) { close(fd); return -1; }
    return fd;
}

int munmap(void *address, size_t length)
{
    int result = (int)syscall(SYS_munmap, address, length);
    return result == 0 && !strcmp(scenario, "unmap-error") ? fail(EIO) : result;
}

int poll(struct pollfd *fds, nfds_t count, int timeout)
{
    if (count != 1 || timeout < 0 || !active) return fail(EINVAL);
    if (!strcmp(scenario, "idle")) { usleep(timeout * 1000); return 0; }
    if (window_source) usleep(33333);
    fds->revents = !strcmp(scenario, "disconnect") ? POLLHUP : POLLIN;
    return 1;
}

int ioctl(int fd, unsigned long request, void *value)
{
    struct v4l2_format *fmt = value;
    struct v4l2_streamparm *parm = value;
    struct v4l2_buffer *b = value;
    const int multi = (request == VIDIOC_QUERYBUF || request == VIDIOC_DQBUF) && b->type == V4L2_BUF_TYPE_VIDEO_CAPTURE_MPLANE;
    switch (request) {
    case VIDIOC_QUERYCAP: {
        struct v4l2_capability *cap = value;
        cap->capabilities = V4L2_CAP_DEVICE_CAPS;
        cap->device_caps = !strcmp(scenario, "replaced") ? V4L2_CAP_META_CAPTURE :
            V4L2_CAP_VIDEO_CAPTURE | V4L2_CAP_VIDEO_CAPTURE_MPLANE | V4L2_CAP_STREAMING;
        return 0;
    }
    case VIDIOC_G_FMT:
        if (fmt->type == V4L2_BUF_TYPE_VIDEO_CAPTURE_MPLANE) {
            fmt->fmt.pix_mp.width = 4;
            fmt->fmt.pix_mp.height = 2;
        } else {
            fmt->fmt.pix.width = 4;
            fmt->fmt.pix.height = 2;
        }
        return 0;
    case VIDIOC_S_FMT:
        if (fmt->type == V4L2_BUF_TYPE_VIDEO_CAPTURE_MPLANE) {
            pixel_format = fmt->fmt.pix_mp.pixelformat;
            fmt->fmt.pix_mp.num_planes = 2;
            for (unsigned p = 0; p < 2; p++) {
                fmt->fmt.pix_mp.plane_fmt[p].sizeimage = extent;
                fmt->fmt.pix_mp.plane_fmt[p].bytesperline = 4;
            }
        } else {
            pixel_format = fmt->fmt.pix.pixelformat;
            width = fmt->fmt.pix.width;
            height = fmt->fmt.pix.height;
            fmt->fmt.pix.field = V4L2_FIELD_NONE;
            fmt->fmt.pix.bytesperline = width * 2;
            fmt->fmt.pix.sizeimage = extent;
        }
        return 0;
    case VIDIOC_G_PARM:
        parm->parm.capture.capability = V4L2_CAP_TIMEPERFRAME;
        parm->parm.capture.timeperframe = (struct v4l2_fract){1, 25};
        return 0;
    case VIDIOC_S_PARM:
        if (!window_source && (parm->parm.capture.timeperframe.numerator != 1001 ||
            parm->parm.capture.timeperframe.denominator != 30000)) return fail(EINVAL);
        parm->parm.capture.timeperframe = (struct v4l2_fract){1, 30};
        return 0;
    case VIDIOC_REQBUFS: {
        struct v4l2_requestbuffers *r = value;
        if (r->memory != V4L2_MEMORY_MMAP || r->count < 2) return fail(EINVAL);
        r->count = 2;
        return 0;
    }
    case VIDIOC_QUERYBUF:
        if (b->index >= 2 || b->memory != V4L2_MEMORY_MMAP) return fail(EINVAL);
        if (multi) {
            if (b->length != 2) return fail(EINVAL);
            for (unsigned p = 0; p < b->length; p++) {
                b->m.planes[p].length = extent;
                b->m.planes[p].m.mem_offset = extent * (b->index * 2 + p);
            }
        } else {
            b->length = extent;
            b->m.offset = !strcmp(scenario, "bad-map") && b->index == 1 ? 1 : extent * b->index;
        }
        return 0;
    case VIDIOC_QBUF:
        if (b->index >= 2 || (queued & (1u << b->index))) return fail(EINVAL);
        queued |= 1u << b->index;
        if (active) returned++;
        return 0;
    case VIDIOC_STREAMON:
        if (queued != 3 || active) return fail(EINVAL);
        active = 1;
        return 0;
    case VIDIOC_DQBUF: {
        if (!active || !queued) return fail(EINVAL);
        if (dequeued++ == 0) return fail(EAGAIN);
        unsigned frame = dequeued - 2;
        b->index = frame % 2;
        if (!(queued & (1u << b->index))) return fail(EINVAL);
        queued &= ~(1u << b->index);
        b->timestamp.tv_sec = 125;
        b->timestamp.tv_sec += frame / 30;
        b->timestamp.tv_usec = (frame % 30) * 33333;
        b->sequence = UINT32_MAX + frame + (frame >= 2 ? 1 : 0);
        b->flags = V4L2_BUF_FLAG_TIMESTAMP_MONOTONIC | (frame == 3 ? V4L2_BUF_FLAG_ERROR : 0);
        b->field = V4L2_FIELD_NONE;
        if (window_source) {
            struct timespec now;
            if (clock_gettime(CLOCK_MONOTONIC, &now)) return -1;
            b->timestamp.tv_sec = now.tv_sec;
            b->timestamp.tv_usec = now.tv_nsec / 1000;
            b->sequence = frame;
            b->flags = V4L2_BUF_FLAG_TIMESTAMP_MONOTONIC;
            unsigned char *pixels = mmap(NULL, extent, PROT_READ | PROT_WRITE, MAP_SHARED, fd, b->index * extent);
            if (pixels == MAP_FAILED) return -1;
            if (pixel_format == V4L2_PIX_FMT_MJPEG) {
                FILE *jpeg = fopen(getenv("CAPTURERACK_TEST_JPEG"), "rb");
                if (!jpeg) { munmap(pixels, extent); return -1; }
                b->bytesused = fread(pixels, 1, extent, jpeg);
                fclose(jpeg);
            } else {
                b->bytesused = width * height * 2;
                if (b->bytesused > extent) { munmap(pixels, extent); return fail(EINVAL); }
                for (unsigned j = 0; j < b->bytesused; j += 2) {
                    pixels[j] = 16 + frame % 200;
                    pixels[j + 1] = 128;
                }
            }
            munmap(pixels, extent);
            return 0;
        }
        if (!strcmp(scenario, "bad-index")) { b->index = 2; return 0; }
        for (unsigned p = 0; p < (multi ? 2u : 1u); p++) {
            unsigned length = multi ? 8u >> p : 16;
            unsigned offset = multi ? 2 + p : 0;
            unsigned where = extent * (multi ? b->index * 2 + p : b->index);
            unsigned char bytes[16];
            memset(bytes, 0x20 + frame + p, length);
            if (pwrite(fd, bytes, length, where + offset) != (ssize_t)length) return -1;
            if (multi) {
                b->m.planes[p].bytesused = length + offset;
                b->m.planes[p].data_offset = !strcmp(scenario, "bad-offset") ? extent : offset;
            } else b->bytesused = !strcmp(scenario, "bad-length") ? extent + 1 : length;
        }
        return 0;
    }
    case VIDIOC_STREAMOFF:
        stopped++;
        active = 0;
        if (!strcmp(scenario, "stop-error")) return fail(EIO);
        return 0;
    default: return fail(ENOTTY);
    }
}

unsigned stream_stops(void) { return stopped; }
unsigned stream_returns(void) { return returned; }
unsigned stream_format(void) { return pixel_format; }
