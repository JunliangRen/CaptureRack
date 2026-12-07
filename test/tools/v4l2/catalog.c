// Linux ioctl ABI fixture. This library is resolved only by the desktop acceptance hook.
#include <errno.h>
#include <fcntl.h>
#include <linux/videodev2.h>
#include <stdint.h>
#include <stdatomic.h>
#include <string.h>
#include <sys/syscall.h>
#include <sys/stat.h>
#include <sys/sysmacros.h>
#include <unistd.h>

int input_ioctl(unsigned long request, void *value);
int stream_open(const char *, int, ...);
int stream_ioctl(int, unsigned long, void *);

static atomic_int deny_read;
void fixture_deny_read(int value) { atomic_store(&deny_read, value); }

int open(const char *path, int flags, ...)
{
    const char *name = strrchr(path, '/');
    if (!name) { errno = ENOENT; return -1; }
    if (!strcmp(name, "/video199") && (flags & O_ACCMODE) == O_RDWR)
        return stream_open("fixture/window", flags);
    if ((flags & O_ACCMODE) != O_RDONLY || !(flags & O_NONBLOCK) || !(flags & O_CLOEXEC)) {
        errno = EINVAL;
        return -1;
    }
    if (!strcmp(name, "/video199") && atomic_load(&deny_read)) { errno = EACCES; return -1; }
    if (strcmp(name, "/video197") == 0) { errno = EACCES; return -1; }
    if (strcmp(name, "/video199") == 0) return (int)syscall(SYS_openat, AT_FDCWD, "/dev/null", flags, 0);
    if (strcmp(name, "/video198") == 0) return (int)syscall(SYS_openat, AT_FDCWD, "/dev/zero", flags, 0);
    errno = ENOENT;
    return -1;
}

static int end_list(void) { errno = EINVAL; return -1; }

int properties_ioctl(unsigned long request, void *arg);

int ioctl(int fd, unsigned long request, void *arg)
{
    struct stat st;
    if (fstat(fd, &st) < 0) return -1;
    if (request == VIDIOC_QUERYCTRL || request == VIDIOC_QUERYMENU || request == VIDIOC_G_CTRL || request == VIDIOC_S_CTRL)
        return properties_ioctl(request, arg);
    // Writable probes and MMAP streams open separate memfds. Only an idle probe enumerates inputs.
    // The MMAP fixture never uses its file position for payloads; use it to mark this descriptor.
    if (S_ISREG(st.st_mode) && request == VIDIOC_ENUMINPUT && lseek(fd, 1, SEEK_SET) < 0) return -1;
    if (request == VIDIOC_ENUMINPUT || request == VIDIOC_G_INPUT || request == VIDIOC_S_INPUT)
        return input_ioctl(request, arg);
    if (S_ISREG(st.st_mode) && lseek(fd, 0, SEEK_CUR) == 0) return stream_ioctl(fd, request, arg);
    switch (request) {
    case VIDIOC_QUERYCAP: {
        struct v4l2_capability *cap = arg;
        strcpy((char *)cap->card, "V4L2 ABI fixture");
        cap->capabilities = V4L2_CAP_DEVICE_CAPS | V4L2_CAP_VIDEO_CAPTURE;
        cap->device_caps = minor(st.st_rdev) == 5 ? V4L2_CAP_META_CAPTURE : V4L2_CAP_VIDEO_CAPTURE | V4L2_CAP_VIDEO_CAPTURE_MPLANE;
        return 0;
    }
    case VIDIOC_ENUM_FMT: {
        struct v4l2_fmtdesc *fmt = arg;
        unsigned selected = 0;
        input_ioctl(VIDIOC_G_INPUT, &selected);
        if (!selected) {
            if (fmt->type != V4L2_BUF_TYPE_VIDEO_CAPTURE || fmt->index) return end_list();
            fmt->pixelformat = V4L2_PIX_FMT_YUYV;
            return 0;
        }
        if (fmt->type == V4L2_BUF_TYPE_VIDEO_CAPTURE_MPLANE && fmt->index < 2)
            fmt->pixelformat = fmt->index ? V4L2_PIX_FMT_YVU420M : V4L2_PIX_FMT_NV12M;
        else {
            static const unsigned formats[] = {V4L2_PIX_FMT_YUYV, V4L2_PIX_FMT_MJPEG, V4L2_PIX_FMT_NV12, V4L2_PIX_FMT_UYVY, V4L2_PIX_FMT_YUV420,
                V4L2_PIX_FMT_GREY, V4L2_PIX_FMT_Y16_BE, V4L2_PIX_FMT_YVYU, V4L2_PIX_FMT_H264, V4L2_PIX_FMT_MPEG2, v4l2_fourcc('Z','Z','Z','Z')};
            if (fmt->type != V4L2_BUF_TYPE_VIDEO_CAPTURE || fmt->index >= sizeof(formats) / sizeof(formats[0])) return end_list();
            fmt->pixelformat = formats[fmt->index];
        }
        return 0;
    }
    case VIDIOC_G_FMT: {
        struct v4l2_format *fmt = arg;
        if (fmt->type != V4L2_BUF_TYPE_VIDEO_CAPTURE) return end_list();
        fmt->fmt.pix.width = 720;
        fmt->fmt.pix.height = 480;
        fmt->fmt.pix.pixelformat = V4L2_PIX_FMT_YUYV;
        return 0;
    }
    case VIDIOC_G_PARM: {
        struct v4l2_streamparm *parm = arg;
        if (parm->type != V4L2_BUF_TYPE_VIDEO_CAPTURE) return end_list();
        parm->parm.capture.capability = V4L2_CAP_TIMEPERFRAME;
        parm->parm.capture.timeperframe = (struct v4l2_fract){1001, 30000};
        return 0;
    }
    case VIDIOC_ENUM_FRAMESIZES: {
        struct v4l2_frmsizeenum *size = arg;
        if (size->index) return end_list();
        if (size->pixel_format == V4L2_PIX_FMT_MJPEG) {
            size->type = V4L2_FRMSIZE_TYPE_STEPWISE;
            size->stepwise = (struct v4l2_frmsize_stepwise){320, 1920, 16, 240, 1080, 8};
        } else {
            size->type = V4L2_FRMSIZE_TYPE_DISCRETE;
            size->discrete = (struct v4l2_frmsize_discrete){720, 480};
        }
        return 0;
    }
    case VIDIOC_ENUM_FRAMEINTERVALS: {
        struct v4l2_frmivalenum *time = arg;
        if (time->pixel_format == V4L2_PIX_FMT_MJPEG) {
            if (time->index) return end_list();
            time->type = V4L2_FRMIVAL_TYPE_STEPWISE;
            time->stepwise = (struct v4l2_frmival_stepwise){{1, 60}, {1, 15}, {1, 120}};
        } else {
            if (time->index > 1 || time->width != 720 || time->height != 480) return end_list();
            time->type = V4L2_FRMIVAL_TYPE_DISCRETE;
            time->discrete = time->index ? (struct v4l2_fract){1, 25} : (struct v4l2_fract){1001, 30000};
        }
        return 0;
    }
    default: errno = ENOTTY; return -1;
    }
}
