// Exercise the production delegate with Core Video's native row pitches and Core Media timestamps.
#import "../../../src/Capture/CaptureRack.Camera/MacOS/AvCameraStream.m"
#include <assert.h>

typedef struct {
    size_t length;
    int frames, drops, order, metadata;
} SampleCheck;

static void checkFrame(void *context, const uint8_t *bytes, size_t length, int order,
                       int64_t pts, int64_t duration, int drop)
{
    SampleCheck *check = context;
    if (drop == 2) {
        assert(!bytes && length == check->length && order == check->order);
        assert(pts == 20000000 && duration == 400000);
        ++check->metadata;
        return;
    }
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

static void releaseRows(void *unused, const void *rows)
{
    (void)unused;
    free((void *)rows);
}

static void exercise(OSType subtype, size_t bytesPerPixel)
{
    BOOL mono = subtype == kCVPixelFormatType_OneComponent8 || subtype == kCVPixelFormatType_OneComponent16 ||
                subtype == kCVPixelFormatType_16Gray;
    BOOL v210 = subtype == kCVPixelFormatType_422YpCbCr10;
    const size_t width = v210 ? 50 : mono || bytesPerPixel > 2 ? 14 : 16, height = 8;
    fprintf(stderr, "Checking Core Video subtype 0x%08x\n", (unsigned)subtype);
    CVPixelBufferRef pixels = NULL;
    NSDictionary *attributes = @{(__bridge NSString *)kCVPixelBufferBytesPerRowAlignmentKey: @64};
    CVReturn result;
    if (v210) {
        // 50 pixels require a 256-byte v210 row. Deliberately supply a larger Core Video pitch.
        const size_t pitch = 384;
        void *rows = calloc(height, pitch);
        assert(rows);
        result = CVPixelBufferCreateWithBytes(NULL, width, height, subtype, rows, pitch,
                                             releaseRows, NULL, NULL, &pixels);
        if (result != kCVReturnSuccess) free(rows);
    } else if (mono || bytesPerPixel > 2) {
        CFDictionaryRef description = CVPixelFormatDescriptionCreateWithPixelFormatType(NULL, subtype);
        if (description) CFRelease(description);
        else {
            // Some SDK constants are not registered by the stock runtime. A device plug-in
            // may supply the format. Register a test-only packed layout to exercise delivery.
            fprintf(stderr, "Registering fixture packed format 0x%08x\n", (unsigned)subtype);
            NSDictionary *layout = @{
                (__bridge NSString *)kCVPixelFormatName: [NSString stringWithFormat:@"FixturePacked%08x", (unsigned)subtype],
                (__bridge NSString *)kCVPixelFormatConstant: @(subtype),
                (__bridge NSString *)kCVPixelFormatBitsPerBlock: @(bytesPerPixel * 8),
                (__bridge NSString *)kCVPixelFormatContainsRGB: @(!mono),
                (__bridge NSString *)kCVPixelFormatContainsAlpha: @(bytesPerPixel == 4)
            };
            CVPixelFormatDescriptionRegisterDescriptionWithPixelFormatType((__bridge CFDictionaryRef)layout, subtype);
        }
        const size_t pitch = 64;
        void *rows = calloc(height, pitch);
        assert(rows);
        result = CVPixelBufferCreateWithBytes(NULL, width, height, subtype, rows, pitch,
                                             releaseRows, NULL, NULL, &pixels);
        if (result != kCVReturnSuccess) free(rows);
    } else {
        result = CVPixelBufferCreate(NULL, width, height, subtype, (__bridge CFDictionaryRef)attributes, &pixels);
    }
    if (result != kCVReturnSuccess) fprintf(stderr, "Core Video creation returned %d\n", (int)result);
    assert(result == kCVReturnSuccess);
    assert(CVPixelBufferLockBaseAddress(pixels, 0) == 0);
    size_t offset = 0;
    size_t planes = CVPixelBufferGetPlaneCount(pixels);
    for (size_t plane = 0; plane < (planes ? planes : 1); plane++) {
        uint8_t *data = planes ? CVPixelBufferGetBaseAddressOfPlane(pixels, plane) : CVPixelBufferGetBaseAddress(pixels);
        size_t stride = planes ? CVPixelBufferGetBytesPerRowOfPlane(pixels, plane) : CVPixelBufferGetBytesPerRow(pixels);
        size_t rows = plane == 0 ? height : height / 2;
        size_t columns = planes == 3 && plane ? width / 2 : planes ? width : v210 ? 256 : width * bytesPerPixel;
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
    sink.metadataOnly = YES;
    check.length = 0;
    if (planes) {
        for (size_t i = 0; i < planes; ++i)
            check.length += CVPixelBufferGetBytesPerRowOfPlane(pixels, i) * CVPixelBufferGetHeightOfPlane(pixels, i);
    } else check.length = CVPixelBufferGetBytesPerRow(pixels) * height;
    [sink captureOutput:nil didOutputSampleBuffer:sample fromConnection:nil];
    assert(!sink.failure && check.metadata == 1);
    sink.width++;
    [sink captureOutput:nil didOutputSampleBuffer:sample fromConnection:nil];
    assert(sink.failure && check.frames == 1);
    CFRelease(sample);
    CFRelease(format);
    CFRelease(pixels);
}

static void exerciseCompressed(OSType subtype)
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
    assert(CMVideoFormatDescriptionCreate(NULL, subtype, 16, 8, (__bridge CFDictionaryRef)extensions, &format) == 0);
    CMSampleTimingInfo timing = { CMTimeMake(1, 25), CMTimeMake(2, 1), kCMTimeInvalid };
    size_t length = sizeof(a) + sizeof(b);
    CMSampleBufferRef sample = NULL;
    assert(CMSampleBufferCreateReady(NULL, buffer, format, 1, 1, &timing, 1, &length, &sample) == 0);
    SampleCheck check = { .length = length, .order = 3 };
    CRCameraOutput *sink = [CRCameraOutput new];
    sink.subtype = subtype;
    sink.width = 16;
    sink.height = 8;
    sink.scratch = [NSMutableData data];
    sink.frame = checkFrame;
    sink.context = &check;
    [sink captureOutput:nil didOutputSampleBuffer:sample fromConnection:nil];
    assert(!sink.failure && check.frames == 1);
    sink.metadataOnly = YES;
    [sink captureOutput:nil didOutputSampleBuffer:sample fromConnection:nil];
    assert(!sink.failure && check.metadata == 1);
    sink.subtype = 'BGRA';
    [sink captureOutput:nil didOutputSampleBuffer:sample fromConnection:nil];
    assert(sink.failure && check.frames == 1);
    CFRelease(sample);
    CFRelease(format);
    CFRelease(buffer);
}

typedef struct { int packets, errors; uint8_t expected[48]; size_t size; } PcmCheck;

static void checkPcm(void *context, const uint8_t *data, size_t size, int64_t pts, int64_t duration, const char *error)
{
    PcmCheck *check = context;
    if (error) { assert(data == NULL); ++check->errors; return; }
    assert(size == check->size && !memcmp(data, check->expected, size));
    assert(pts == 20000000 && duration == ticks(CMTimeMake(3, 48000)));
    ++check->packets;
}

static void exercisePcm(int bits, int channels)
{
    UInt32 align = channels * (bits / 8);
    AudioStreamBasicDescription spec = { .mSampleRate = 48000, .mFormatID = kAudioFormatLinearPCM,
        .mFormatFlags = kAudioFormatFlagIsSignedInteger | kAudioFormatFlagIsPacked, .mBytesPerPacket = align,
        .mFramesPerPacket = 1, .mBytesPerFrame = align, .mChannelsPerFrame = channels, .mBitsPerChannel = bits };
    CMAudioFormatDescriptionRef format = NULL;
    assert(CMAudioFormatDescriptionCreate(NULL, &spec, 0, NULL, 0, NULL, NULL, &format) == 0);
    CMBlockBufferRef buffer = NULL;
    assert(CMBlockBufferCreateEmpty(NULL, 2, 0, &buffer) == 0);
    PcmCheck check = { .size = align * 3 };
    for (size_t i = 0; i < check.size; ++i) check.expected[i] = 255 - i;
    // Split the second frame across disjoint memory blocks.
    uint8_t first[48], second[48];
    size_t split = align + 1;
    memcpy(first, check.expected, split);
    memcpy(second, check.expected + split, check.size - split);
    assert(CMBlockBufferAppendMemoryBlock(buffer, first, split, kCFAllocatorNull, NULL, 0, split, 0) == 0);
    assert(CMBlockBufferAppendMemoryBlock(buffer, second, check.size - split, kCFAllocatorNull, NULL, 0, check.size - split, 0) == 0);
    CMSampleBufferRef sample = NULL;
    CMSampleTimingInfo timing = {CMTimeMake(1, 48000), CMTimeMake(2, 1), kCMTimeInvalid};
    size_t frameBytes = align;
    assert(CMSampleBufferCreateReady(NULL, buffer, format, 3, 1, &timing, 1, &frameBytes, &sample) == 0);
    CRCameraAudio *sink = [CRCameraAudio new];
    sink.context = &check;
    sink.receive = checkPcm;
    sink.scratch = [NSMutableData data];
    sink.rate = 48000;
    sink.channels = channels;
    sink.bits = bits;
    [sink captureOutput:nil didOutputSampleBuffer:sample fromConnection:nil];
    sink.rate = 44100;
    [sink captureOutput:nil didOutputSampleBuffer:sample fromConnection:nil];
    [sink captureOutput:nil didOutputSampleBuffer:sample fromConnection:nil];
    assert(check.packets == 1 && check.errors == 1);
    CFRelease(sample);
    CFRelease(buffer);
    CFRelease(format);
}

int main(void)
{
    @autoreleasepool {
        exercise(kCVPixelFormatType_422YpCbCr10, 0);
        exercise('2vuy', 2);
        exercise('yuvs', 2);
        exercise('420v', 1);
        exercise('420f', 1);
        exercise(kCVPixelFormatType_420YpCbCr8Planar, 1);
        exercise(kCVPixelFormatType_420YpCbCr8PlanarFullRange, 1);
        exercise(kCVPixelFormatType_OneComponent8, 1);
        exercise(kCVPixelFormatType_OneComponent16, 2);
        exercise(kCVPixelFormatType_16Gray, 2);
        exercise(kCVPixelFormatType_24RGB, 3);
        exercise(kCVPixelFormatType_24BGR, 3);
        exercise(kCVPixelFormatType_32ARGB, 4);
        exercise(kCVPixelFormatType_32RGBA, 4);
        exercise(kCVPixelFormatType_32BGRA, 4);
        exercise(kCVPixelFormatType_32ABGR, 4);
        exerciseCompressed('jpeg');
        exerciseCompressed('dmb1');
        exerciseCompressed('avc1');
        exerciseCompressed('hvc1');
        exerciseCompressed('mp2v');
        exercisePcm(16, 1);
        exercisePcm(24, 2);
        exercisePcm(32, 4);
    }
    return 0;
}
