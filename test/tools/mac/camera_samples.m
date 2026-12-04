// Exercise the production delegate with Core Video's native row pitches and Core Media timestamps.
#import "../../../src/Capture/CaptureRack.Camera/MacOS/AvCameraStream.m"
#include <assert.h>

typedef struct {
    size_t length;
    int frames, drops, order;
} SampleCheck;

static void checkFrame(void *context, const uint8_t *bytes, size_t length, int order,
                       int64_t pts, int64_t duration, int drop)
{
    SampleCheck *check = context;
    if (drop) {
        assert(!bytes && !length);
        ++check->drops;
        return;
    }
    assert(length == check->length && pts == 20000000 && duration == 400000);
    assert(order == check->order);
    for (size_t i = 0; i < length; i++) assert(bytes[i] == (uint8_t)i);
    ++check->frames;
}

static void exercise(OSType subtype)
{
    const size_t width = 16, height = 8;
    CVPixelBufferRef pixels = NULL;
    NSDictionary *attributes = @{(__bridge NSString *)kCVPixelBufferBytesPerRowAlignmentKey: @64};
    assert(CVPixelBufferCreate(NULL, width, height, subtype, (__bridge CFDictionaryRef)attributes, &pixels) == 0);
    assert(CVPixelBufferLockBaseAddress(pixels, 0) == 0);
    size_t offset = 0;
    size_t planes = CVPixelBufferGetPlaneCount(pixels);
    for (size_t plane = 0; plane < (planes ? planes : 1); plane++) {
        uint8_t *data = planes ? CVPixelBufferGetBaseAddressOfPlane(pixels, plane) : CVPixelBufferGetBaseAddress(pixels);
        size_t stride = planes ? CVPixelBufferGetBytesPerRowOfPlane(pixels, plane) : CVPixelBufferGetBytesPerRow(pixels);
        size_t rows = plane == 0 ? height : height / 2;
        size_t columns = planes ? width : width * 2;
        assert(stride >= columns);
        for (size_t row = 0; row < rows; row++) {
            memset(data + row * stride, 0xed, stride);
            for (size_t x = 0; x < columns; x++) data[row * stride + x] = (uint8_t)offset++;
        }
    }
    CVPixelBufferUnlockBaseAddress(pixels, 0);
    CMVideoFormatDescriptionRef format = NULL;
    assert(CMVideoFormatDescriptionCreateForImageBuffer(NULL, pixels, &format) == 0);
    CMSampleTimingInfo timing = { CMTimeMake(1, 25), CMTimeMake(2, 1), kCMTimeInvalid };
    CMSampleBufferRef sample = NULL;
    assert(CMSampleBufferCreateReadyWithImageBuffer(NULL, pixels, format, &timing, &sample) == 0);
    SampleCheck check = { .length = offset, .order = scanOrder(format) };
    CRCameraOutput *sink = [CRCameraOutput new];
    sink.width = (uint32_t)width;
    sink.height = (uint32_t)height;
    sink.subtype = subtype;
    sink.scratch = [NSMutableData data];
    sink.frame = checkFrame;
    sink.context = &check;
    [sink captureOutput:nil didOutputSampleBuffer:sample fromConnection:nil];
    [sink captureOutput:nil didDropSampleBuffer:sample fromConnection:nil];
    assert(!sink.failure && check.frames == 1 && check.drops == 1);
    sink.width++;
    [sink captureOutput:nil didOutputSampleBuffer:sample fromConnection:nil];
    assert(sink.failure && check.frames == 1);
    CFRelease(sample);
    CFRelease(format);
    CFRelease(pixels);
}

static void exerciseJpeg(void)
{
    CMBlockBufferRef buffer = NULL;
    assert(CMBlockBufferCreateEmpty(NULL, 2, 0, &buffer) == 0);
    uint8_t a[] = {0, 1, 2}, b[] = {3, 4, 5, 6};
    assert(CMBlockBufferAppendMemoryBlock(buffer, a, sizeof(a), kCFAllocatorNull, NULL, 0, sizeof(a), 0) == 0);
    assert(CMBlockBufferAppendMemoryBlock(buffer, b, sizeof(b), kCFAllocatorNull, NULL, 0, sizeof(b), 0) == 0);
    NSDictionary *extensions = @{
        (__bridge NSString *)kCMFormatDescriptionExtension_FieldCount: @2,
        (__bridge NSString *)kCMFormatDescriptionExtension_FieldDetail:
            (__bridge NSString *)kCMFormatDescriptionFieldDetail_TemporalBottomFirst
    };
    CMVideoFormatDescriptionRef format = NULL;
    assert(CMVideoFormatDescriptionCreate(NULL, 'jpeg', 16, 8, (__bridge CFDictionaryRef)extensions, &format) == 0);
    CMSampleTimingInfo timing = { CMTimeMake(1, 25), CMTimeMake(2, 1), kCMTimeInvalid };
    size_t length = sizeof(a) + sizeof(b);
    CMSampleBufferRef sample = NULL;
    assert(CMSampleBufferCreateReady(NULL, buffer, format, 1, 1, &timing, 1, &length, &sample) == 0);
    SampleCheck check = { .length = length, .order = 3 };
    CRCameraOutput *sink = [CRCameraOutput new];
    sink.subtype = 'jpeg';
    sink.width = 16;
    sink.height = 8;
    sink.scratch = [NSMutableData data];
    sink.frame = checkFrame;
    sink.context = &check;
    [sink captureOutput:nil didOutputSampleBuffer:sample fromConnection:nil];
    assert(!sink.failure && check.frames == 1);
    CFRelease(sample);
    CFRelease(format);
    CFRelease(buffer);
}

int main(void)
{
    @autoreleasepool {
        exercise('2vuy');
        exercise('yuvs');
        exercise('420v');
        exercise('420f');
        exerciseJpeg();
    }
    return 0;
}
