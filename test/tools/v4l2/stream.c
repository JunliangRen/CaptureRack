// MMAP capture fixture built against the host UAPI. Mapping, FD close and unmapping use libc.
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <linux/videodev2.h>
#include <poll.h>
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include <stdatomic.h>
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
static unsigned current_input;
static unsigned input_sets;
int input_ioctl(unsigned long request, void *value)
{
    if (request == VIDIOC_ENUMINPUT) {
        struct v4l2_input *input = value;
        if (input->index > 1) { errno = EINVAL; return -1; }
        strcpy((char *)input->name, input->index ? "S-Video" : "Composite");
        input->type = V4L2_INPUT_TYPE_CAMERA;
        return 0;
    }
    if (request == VIDIOC_G_INPUT) { *(unsigned *)value = current_input; return 0; }
    if (*(unsigned *)value > 1 || !strcmp(scenario, "input-reject")) { errno = EINVAL; return -1; }
    if (strcmp(scenario, "input-mismatch")) current_input = *(unsigned *)value;
    input_sets++;
    return 0;
}
unsigned fixture_input_sets(void) { return input_sets; }
// Window tests hold delivery, flag corrupt buffers, then release the same stream.
static atomic_int picture_state;
void fixture_picture_state(int value) { atomic_store(&picture_state, value); }
static atomic_uint sequence_offset;
void fixture_skip_sequences(int count) { atomic_fetch_add(&sequence_offset, (unsigned)count); }
static int fail(int error) { errno = error; return -1; }

// Device-wide controls are visible on idle descriptors and the active MMAP descriptor.
static int focus = 25, auto_focus = 1, exposure = 110, exposure_mode = V4L2_EXPOSURE_APERTURE_PRIORITY;
static int wb = 4500, auto_wb = 1;
static int pan, tilt, iris = 4;
static int *control_value(unsigned id)
{
    switch (id) {
    case V4L2_CID_FOCUS_ABSOLUTE: return &focus;
    case V4L2_CID_FOCUS_AUTO: return &auto_focus;
    case V4L2_CID_PAN_ABSOLUTE: return &pan;
    case V4L2_CID_TILT_ABSOLUTE: return &tilt;
    case V4L2_CID_IRIS_ABSOLUTE: return &iris;
    case V4L2_CID_EXPOSURE_ABSOLUTE: return &exposure;
    case V4L2_CID_EXPOSURE_AUTO: return &exposure_mode;
    case V4L2_CID_WHITE_BALANCE_TEMPERATURE: return &wb;
    case V4L2_CID_AUTO_WHITE_BALANCE: return &auto_wb;
    default: return NULL;
    }
}
int fixture_focus(void) { return focus; }
int fixture_auto_focus(void) { return auto_focus; }
int fixture_exposure_mode(void) { return exposure_mode; }

int properties_ioctl(unsigned long request, void *arg)
{
    if (request == VIDIOC_QUERYCTRL) {
        struct v4l2_queryctrl *q = arg;
        if (!control_value(q->id)) return fail(EINVAL);
        q->type = V4L2_CTRL_TYPE_BOOLEAN; q->minimum = 0; q->maximum = 1; q->step = 1; q->default_value = 1;
        if (q->id == V4L2_CID_FOCUS_ABSOLUTE) {
            q->type = V4L2_CTRL_TYPE_INTEGER; q->maximum = 100; q->step = 5; q->default_value = 25;
            if (auto_focus) q->flags = V4L2_CTRL_FLAG_INACTIVE;
        } else if (q->id == V4L2_CID_PAN_ABSOLUTE || q->id == V4L2_CID_TILT_ABSOLUTE) {
            q->type = V4L2_CTRL_TYPE_INTEGER; q->maximum = q->id == V4L2_CID_PAN_ABSOLUTE ? 36000 : 18000;
            q->minimum = -q->maximum; q->step = 3600; q->default_value = 0;
        } else if (q->id == V4L2_CID_IRIS_ABSOLUTE) {
            q->type = V4L2_CTRL_TYPE_INTEGER; q->minimum = 2; q->maximum = 16; q->step = 2; q->default_value = 4;
        } else if (q->id == V4L2_CID_EXPOSURE_AUTO) {
            q->type = V4L2_CTRL_TYPE_MENU; q->maximum = 3; q->default_value = 3;
        } else if (q->id == V4L2_CID_EXPOSURE_ABSOLUTE) {
            q->type = V4L2_CTRL_TYPE_INTEGER; q->minimum = 10; q->maximum = 500; q->default_value = 110;
            if (exposure_mode == 3) q->flags = V4L2_CTRL_FLAG_INACTIVE;
        } else if (q->id == V4L2_CID_WHITE_BALANCE_TEMPERATURE) {
            q->type = V4L2_CTRL_TYPE_INTEGER; q->minimum = 3000; q->maximum = 6500; q->step = 50; q->default_value = 4500;
            if (auto_wb) q->flags = V4L2_CTRL_FLAG_INACTIVE;
        }
        return 0;
    }
    if (request == VIDIOC_QUERYMENU) {
        const struct v4l2_querymenu *q = arg;
        return q->id == V4L2_CID_EXPOSURE_AUTO && (q->index == 1 || q->index == 3) ? 0 : fail(EINVAL);
    }
    if (request == VIDIOC_G_CTRL || request == VIDIOC_S_CTRL) {
        struct v4l2_control *c = arg;
        int *v = control_value(c->id);
        if (!v) return fail(EINVAL);
        if (request == VIDIOC_G_CTRL) c->value = *v;
        else {
            if (c->id == V4L2_CID_FOCUS_ABSOLUTE && (auto_focus || c->value == 85)) return fail(EINVAL);
            *v = c->value;
        }
        return 0;
    }
    return fail(ENOTTY);
}

int open(const char *path, int flags, ...)
{
    if (strncmp(path, "fixture/", 8) || strlen(path + 8) >= sizeof(scenario) ||
        ((flags & O_ACCMODE) != O_RDWR && !strstr(path, "input-")) || !(flags & O_NONBLOCK) || !(flags & O_CLOEXEC))
        return fail(EINVAL);
    strcpy(scenario, path + 8);
    window_source = !strcmp(scenario, "window");
    if (!window_source) { current_input = 0; input_sets = 0; }
    if (!strcmp(scenario, "input-readonly") && (flags & O_ACCMODE) == O_RDWR) return fail(EACCES);
    extent = window_source ? 4 * 1024 * 1024 : 4096;
    queued = dequeued = returned = stopped = 0;
    atomic_store(&sequence_offset, 0);
    active = 0;
    int fd = memfd_create("capturerack-v4l2-stream", MFD_CLOEXEC);
    if (fd < 0) return -1;
    if (ftruncate(fd, 6 * extent) < 0) { close(fd); return -1; }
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
    if (window_source) {
        usleep(33333);
        if (atomic_load(&picture_state) == 1) return 0;
    }
    fds->revents = !strcmp(scenario, "disconnect") || (window_source && atomic_load(&picture_state) == 3) ? POLLHUP : POLLIN;
    return 1;
}

// Padding, offsets and plane tails deliberately differ from the visible Y and UV bytes.
static int write_yuv420(int fd, struct v4l2_buffer *b, unsigned frame, int separate)
{
    const int v_first = pixel_format == V4L2_PIX_FMT_YVU420M;
    const unsigned planes = v_first || pixel_format == V4L2_PIX_FMT_YUV420 ? 3 : 2;
    for (unsigned p = 0; p < (separate ? planes : 1u); p++) {
        unsigned offset = separate ? 11 + p : 0;
        unsigned mapping = separate ? planes * b->index + p : b->index;
        unsigned char *data = mmap(NULL, extent, PROT_READ | PROT_WRITE, MAP_SHARED, fd, mapping * extent);
        if (data == MAP_FAILED) return -1;
        unsigned used = offset;
        for (unsigned component = p; component < (separate ? p + 1 : planes); component++) {
            unsigned rows = component ? height / 2 : height;
            unsigned columns = component && planes == 3 ? width / 2 : width;
            unsigned pitch = separate ? columns + 8 * (component + 1) : (width + 8) * columns / width;
            if (used + rows * pitch + 7 > extent) { munmap(data, extent); return fail(EINVAL); }
            for (unsigned row = 0; row < rows; row++) {
                unsigned char *line = data + used + row * pitch;
                memset(line, 0xed, pitch);
                if (!component) memset(line, 16 + (frame + row) % 200, width);
                else if (planes == 3) {
                    int v = (component == 1) == v_first;
                    for (unsigned x = 0; x < columns; x++) line[x] = v ? 170 + (2 * x) % 16 : 80 + row % 16;
                }
                else for (unsigned x = 0; x < width; x += 2) { line[x] = 80 + row % 16; line[x+1] = 170 + x % 16; }
            }
            used += rows * pitch;
        }
        if (separate) {
            b->m.planes[p].data_offset = offset;
            b->m.planes[p].bytesused = used + 7;
        } else b->bytesused = used;
        munmap(data, extent);
    }
    return 0;
}

int ioctl(int fd, unsigned long request, void *value)
{
    if (request == VIDIOC_QUERYCTRL || request == VIDIOC_QUERYMENU || request == VIDIOC_G_CTRL || request == VIDIOC_S_CTRL)
        return properties_ioctl(request, value);
    if (request == VIDIOC_ENUMINPUT || request == VIDIOC_G_INPUT || request == VIDIOC_S_INPUT) {
        if (!window_source && strncmp(scenario, "input-", 6)) return fail(ENOTTY);
        return input_ioctl(request, value);
    }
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
        if (strcmp(scenario, "legacy-range")) cap->device_caps |= V4L2_CAP_EXT_PIX_FORMAT;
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
        if (!strcmp(scenario, "input-route") && current_input != 1) return fail(EINVAL);
        if (fmt->type == V4L2_BUF_TYPE_VIDEO_CAPTURE_MPLANE) {
            pixel_format = fmt->fmt.pix_mp.pixelformat;
            width = fmt->fmt.pix_mp.width;
            height = fmt->fmt.pix_mp.height;
            fmt->fmt.pix_mp.num_planes = pixel_format == V4L2_PIX_FMT_YVU420M ? 3 : 2;
            fmt->fmt.pix_mp.quantization = V4L2_QUANTIZATION_FULL_RANGE;
            for (unsigned p = 0; p < fmt->fmt.pix_mp.num_planes; p++) {
                fmt->fmt.pix_mp.plane_fmt[p].sizeimage = extent;
                fmt->fmt.pix_mp.plane_fmt[p].bytesperline = window_source ? (p && pixel_format == V4L2_PIX_FMT_YVU420M ? width / 2 : width) + 8 * (p + 1) : 4;
            }
        } else {
            pixel_format = fmt->fmt.pix.pixelformat;
            width = fmt->fmt.pix.width;
            height = fmt->fmt.pix.height;
            fmt->fmt.pix.field = V4L2_FIELD_NONE;
            fmt->fmt.pix.bytesperline = width * 2;
            if (window_source && (pixel_format == V4L2_PIX_FMT_GREY || pixel_format == V4L2_PIX_FMT_Y16_BE))
                fmt->fmt.pix.bytesperline = width * (pixel_format == V4L2_PIX_FMT_GREY ? 1 : 2) + 8;
            if (!strcmp(scenario, "rgb-rows")) {
                if (width != 3 || height != 2 || pixel_format != V4L2_PIX_FMT_RGB24) return fail(EINVAL);
                fmt->fmt.pix.bytesperline = 12;
            }
            if (window_source && (pixel_format == V4L2_PIX_FMT_YUYV || pixel_format == V4L2_PIX_FMT_UYVY || pixel_format == V4L2_PIX_FMT_YVYU))
                fmt->fmt.pix.bytesperline += 16;
            if (pixel_format == V4L2_PIX_FMT_NV12 || pixel_format == V4L2_PIX_FMT_YUV420) {
                if (!strcmp(scenario, "legacy-range")) {
                    if (fmt->fmt.pix.priv) return fail(EINVAL);
                } else if (fmt->fmt.pix.priv != V4L2_PIX_FMT_PRIV_MAGIC) return fail(EINVAL);
                fmt->fmt.pix.bytesperline = window_source ? width + 8 : width;
                fmt->fmt.pix.colorspace = V4L2_COLORSPACE_JPEG;
                fmt->fmt.pix.quantization = V4L2_QUANTIZATION_LIM_RANGE;
            }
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
            if (b->length != (pixel_format == V4L2_PIX_FMT_YVU420M ? 3u : 2u)) return fail(EINVAL);
            for (unsigned p = 0; p < b->length; p++) {
                b->m.planes[p].length = extent;
                b->m.planes[p].m.mem_offset = extent * (b->index * b->length + p);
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
        if (!strcmp(scenario, "reordered-clock")) {
            static const unsigned display[] = { 0, 3, 1, 2, 4, 5 };
            if (frame >= sizeof(display) / sizeof(display[0])) return fail(EINVAL);
            b->timestamp.tv_usec = display[frame] * 33333;
            b->sequence = frame + (frame >= 3);
            b->flags = V4L2_BUF_FLAG_TIMESTAMP_MONOTONIC | (frame == 4 ? V4L2_BUF_FLAG_ERROR : 0);
        }
        if (window_source) {
            struct timespec now;
            if (clock_gettime(CLOCK_MONOTONIC, &now)) return -1;
            b->timestamp.tv_sec = now.tv_sec;
            b->timestamp.tv_usec = now.tv_nsec / 1000;
            b->sequence = frame + atomic_load(&sequence_offset);
            b->flags = V4L2_BUF_FLAG_TIMESTAMP_MONOTONIC;
            if (atomic_load(&picture_state) == 2) b->flags |= V4L2_BUF_FLAG_ERROR;
            if (pixel_format == V4L2_PIX_FMT_NV12 || pixel_format == V4L2_PIX_FMT_NV12M ||
                pixel_format == V4L2_PIX_FMT_YUV420 || pixel_format == V4L2_PIX_FMT_YVU420M)
                return write_yuv420(fd, b, frame, multi);
            unsigned char *pixels = mmap(NULL, extent, PROT_READ | PROT_WRITE, MAP_SHARED, fd, b->index * extent);
            if (pixels == MAP_FAILED) return -1;
            if (pixel_format == v4l2_fourcc('Z','Z','Z','Z')) {
                memset(pixels, 0xa5, 13);
                b->bytesused = 13;
            } else if (pixel_format == V4L2_PIX_FMT_H264) {
                const unsigned char packet[] = {0, 0, 0, 1, 9, 0xf0};
                memcpy(pixels, packet, sizeof(packet));
                b->bytesused = sizeof(packet);
            } else if (pixel_format == V4L2_PIX_FMT_MJPEG || pixel_format == V4L2_PIX_FMT_MPEG2) {
                const char *path = getenv(pixel_format == V4L2_PIX_FMT_MJPEG ? "CAPTURERACK_TEST_JPEG" : "CAPTURERACK_TEST_MPEG2");
                FILE *file = path ? fopen(path, "rb") : NULL;
                if (!file) { munmap(pixels, extent); return -1; }
                b->bytesused = fread(pixels, 1, extent, file);
                fclose(file);
            } else if (pixel_format == V4L2_PIX_FMT_GREY || pixel_format == V4L2_PIX_FMT_Y16_BE) {
                unsigned step = pixel_format == V4L2_PIX_FMT_GREY ? 1 : 2;
                unsigned pitch = width * step + 8;
                if ((size_t)pitch * height > extent) { munmap(pixels, extent); return fail(EINVAL); }
                memset(pixels, 0xee, pitch * height);
                for (unsigned y = 0; y < height; y++)
                    for (unsigned x = 0; x < width; x++) {
                        unsigned char *pixel = pixels + y * pitch + x * step;
                        pixel[0] = (frame + y) % 200;
                        if (step == 2) pixel[1] = (unsigned char)x;
                    }
                b->bytesused = pitch * height - 8;
            } else {
                const unsigned row_bytes = width * 2, pitch = row_bytes + 16;
                b->bytesused = pitch * height - (frame % 2 ? 16 : 0);
                if (b->bytesused > extent) { munmap(pixels, extent); return fail(EINVAL); }
                memset(pixels, 0xed, b->bytesused);
                for (unsigned y = 0; y < height; y++) {
                    unsigned char *row = pixels + y * pitch;
                    for (unsigned x = 0; x < width; x += 2, row += 4) {
                        unsigned char luma = 16 + frame % 200;
                        if (pixel_format == V4L2_PIX_FMT_UYVY) {
                            row[0] = 80 + y % 16; row[1] = luma;
                            row[2] = 160 + x % 16; row[3] = 220 - y % 32;
                        } else if (pixel_format == V4L2_PIX_FMT_YVYU) {
                            row[0] = luma; row[1] = 160 + x % 16;
                            row[2] = 220 - y % 32; row[3] = 80 + y % 16;
                        } else {
                            row[0] = row[2] = luma;
                            row[1] = row[3] = 128;
                        }
                    }
                }
            }
            munmap(pixels, extent);
            return 0;
        }
        if (!strcmp(scenario, "rgb-rows")) {
            unsigned char rows[21] = {0};
            for (unsigned i = 0; i < 9; i++) {
                rows[i] = frame + i;
                rows[12 + i] = frame + 9 + i;
            }
            memset(rows + 9, 0xed, 3);
            b->bytesused = sizeof(rows) - (frame == 1);
            return pwrite(fd, rows, b->bytesused, extent * b->index) == (ssize_t)b->bytesused ? 0 : -1;
        }
        if (!strcmp(scenario, "bad-index")) { b->index = 2; return 0; }
        for (unsigned p = 0; p < (multi ? 2u : 1u); p++) {
            unsigned length = multi ? 8u >> p : pixel_format == V4L2_PIX_FMT_NV12 ? 12 : 16;
            if (p == 1 && !strcmp(scenario, "short-uv") && frame == 1) length--;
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
