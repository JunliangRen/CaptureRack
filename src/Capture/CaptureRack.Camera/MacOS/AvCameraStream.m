#import <AVFoundation/AVFoundation.h>
#import <CoreVideo/CoreVideo.h>
#include <limits.h>
#include <string.h>

typedef int (*StopCapture)(void *);
typedef void (*Frame)(void *, const uint8_t *, size_t, int, int64_t, int64_t, int);

static BOOL packetizedVideo(uint32_t subtype)
{
    return subtype == 'jpeg' || subtype == 'dmb1' || subtype == 'avc1' || subtype == 'hvc1' || subtype == 'mp2v';
}

static int64_t ticks(CMTime time)
{
    if (!CMTIME_IS_NUMERIC(time)) return INT64_MIN;
    time = CMTimeConvertScale(time, 10000000, kCMTimeRoundingMethod_Default);
    return CMTIME_IS_NUMERIC(time) ? time.value : INT64_MIN;
}

#import "AvCameraAudio.h"

static int scanOrder(CMFormatDescriptionRef format)
{
    NSDictionary *extensions = (__bridge NSDictionary *)CMFormatDescriptionGetExtensions(format);
    NSNumber *fields = extensions[(__bridge NSString *)kCMFormatDescriptionExtension_FieldCount];
    if (fields.intValue == 1) return 1;
    if (fields.intValue != 2) return 0;
    NSString *detail = extensions[(__bridge NSString *)kCMFormatDescriptionExtension_FieldDetail];
    if ([detail isEqual:(__bridge NSString *)kCMFormatDescriptionFieldDetail_TemporalTopFirst]) return 2;
    if ([detail isEqual:(__bridge NSString *)kCMFormatDescriptionFieldDetail_TemporalBottomFirst]) return 3;
    return 0;
}

static size_t packedRowBytes(OSType subtype, size_t width)
{
    switch (subtype) {
        case kCVPixelFormatType_OneComponent8: return width;
        case kCVPixelFormatType_OneComponent16: case kCVPixelFormatType_16Gray: return width * 2;
        case kCVPixelFormatType_24RGB: case kCVPixelFormatType_24BGR: return width * 3;
        case kCVPixelFormatType_32BGRA: case kCVPixelFormatType_32RGBA:
        case kCVPixelFormatType_32ARGB: case kCVPixelFormatType_32ABGR: return width * 4;
        case kCVPixelFormatType_422YpCbCr10: return width % 2 ? 0 : ((width + 47) / 48) * 128;
        case 'yuvs': case '2vuy': return ((width + 1) / 2) * 4;
        default: return 0;
    }
}

@interface CRCameraOutput : NSObject <AVCaptureVideoDataOutputSampleBufferDelegate>
@property(nonatomic) void *context;
@property(nonatomic) Frame frame;
@property(nonatomic) BOOL metadataOnly;
@property(nonatomic) uint32_t subtype;
@property(nonatomic) uint32_t width;
@property(nonatomic) uint32_t height;
@property(nonatomic, strong) NSMutableData *scratch;
@property(atomic, copy) NSString *failure;
@end

@implementation CRCameraOutput
- (void)captureOutput:(AVCaptureOutput *)output didDropSampleBuffer:(CMSampleBufferRef)sample
       fromConnection:(AVCaptureConnection *)connection
{
    (void)output; (void)sample; (void)connection;
    self.frame(self.context, NULL, 0, 0, INT64_MIN, INT64_MIN, 1);
}

- (void)captureOutput:(AVCaptureOutput *)output didOutputSampleBuffer:(CMSampleBufferRef)sample
       fromConnection:(AVCaptureConnection *)connection
{
    (void)output; (void)connection;
    @autoreleasepool {
        if (self.failure) return;
        CMFormatDescriptionRef format = CMSampleBufferGetFormatDescription(sample);
        if (!format || !CMSampleBufferDataIsReady(sample) || CMSampleBufferGetNumSamples(sample) != 1) {
            self.failure = @"Missing or incomplete camera sample.";
            return;
        }
        CMVideoDimensions size = CMVideoFormatDescriptionGetDimensions(format);
        if (CMFormatDescriptionGetMediaSubType(format) != self.subtype ||
            size.width != (int32_t)self.width || size.height != (int32_t)self.height) {
            self.failure = @"AVFoundation delivered a different video format.";
            return;
        }
        int64_t pts = ticks(CMSampleBufferGetPresentationTimeStamp(sample));
        int64_t duration = ticks(CMSampleBufferGetDuration(sample));
        int order = scanOrder(format);
        if (self.metadataOnly) {
            CMBlockBufferRef block = CMSampleBufferGetDataBuffer(sample);
            size_t length = 0;
            if (block) {
                length = CMBlockBufferGetDataLength(block);
            } else {
                CVPixelBufferRef image = CMSampleBufferGetImageBuffer(sample);
                if (!image || CVPixelBufferGetPixelFormatType(image) != self.subtype ||
                    CVPixelBufferGetWidth(image) != self.width || CVPixelBufferGetHeight(image) != self.height) {
                    self.failure = @"The camera sample has no matching native picture buffer.";
                    return;
                }
                size_t planes = CVPixelBufferGetPlaneCount(image);
                for (size_t i = 0; i < (planes ? planes : 1); ++i) {
                    size_t stride = planes ? CVPixelBufferGetBytesPerRowOfPlane(image, i) : CVPixelBufferGetBytesPerRow(image);
                    size_t rows = planes ? CVPixelBufferGetHeightOfPlane(image, i) : CVPixelBufferGetHeight(image);
                    if (rows && stride > (INT_MAX - length) / rows) {
                        self.failure = @"Camera sample exceeds the inspection size limit.";
                        return;
                    }
                    length += stride * rows;
                }
            }
            self.frame(self.context, NULL, length, order, pts, duration, 2);
            return;
        }
        if (packetizedVideo(self.subtype)) {
            CMBlockBufferRef buffer = CMSampleBufferGetDataBuffer(sample);
            size_t length = buffer ? CMBlockBufferGetDataLength(buffer) : 0;
            if (!length || length > INT_MAX) { self.failure = @"Invalid compressed camera sample size."; return; }
            size_t contiguous = 0;
            char *data = NULL;
            if (CMBlockBufferGetDataPointer(buffer, 0, &contiguous, NULL, &data) || !data || contiguous != length) {
                self.scratch.length = length;
                data = self.scratch.mutableBytes;
                if (CMBlockBufferCopyDataBytes(buffer, 0, length, data)) {
                    self.failure = @"Could not read the compressed camera sample.";
                    return;
                }
            }
            self.frame(self.context, (const uint8_t *)data, length, order, pts, duration, 0);
            return;
        }

        CVPixelBufferRef image = CMSampleBufferGetImageBuffer(sample);
        if (!image || CVPixelBufferGetPixelFormatType(image) != self.subtype ||
            CVPixelBufferGetWidth(image) != self.width || CVPixelBufferGetHeight(image) != self.height ||
            CVPixelBufferLockBaseAddress(image, kCVPixelBufferLock_ReadOnly) != kCVReturnSuccess) {
            self.failure = @"Could not access the native packed camera picture.";
            return;
        }
        @try {
            BOOL planar = self.subtype == 'y420' || self.subtype == 'f420';
            if (planar || self.subtype == '420v' || self.subtype == '420f') {
                size_t planes = planar ? 3 : 2;
                if (CVPixelBufferGetPlaneCount(image) != planes || ((self.width | self.height) & 1)) {
                    self.failure = @"Invalid 4:2:0 camera format."; return;
                }
                self.scratch.length = (size_t)self.width * (self.height + self.height / 2);
                uint8_t *dst = self.scratch.mutableBytes;
                for (size_t plane = 0; plane < planes; ++plane) {
                    size_t rows = plane ? self.height / 2 : self.height;
                    size_t columns = plane && planar ? self.width / 2 : self.width;
                    size_t pitch = CVPixelBufferGetBytesPerRowOfPlane(image, plane);
                    const uint8_t *src = CVPixelBufferGetBaseAddressOfPlane(image, plane);
                    if (!src || pitch < columns || pitch > SIZE_MAX / rows ||
                        CVPixelBufferGetWidthOfPlane(image, plane) != (plane ? self.width / 2 : self.width) ||
                        CVPixelBufferGetHeightOfPlane(image, plane) != rows) {
                        self.failure = @"Invalid camera luminance or chrominance plane."; return;
                    }
                    for (size_t y = 0; y < rows; ++y, dst += columns)
                        memcpy(dst, src + y * pitch, columns);
                }
                self.frame(self.context, self.scratch.bytes, self.scratch.length, order, pts, duration, 0);
                return;
            }
            const uint8_t *base = CVPixelBufferGetBaseAddress(image);
            size_t stride = CVPixelBufferGetBytesPerRow(image);
            size_t row = packedRowBytes(self.subtype, self.width);
            if (!row || !base || stride < row || stride > SIZE_MAX / self.height ||
                CVPixelBufferGetDataSize(image) < (self.height - 1) * stride + row) {
                self.failure = @"Invalid camera row stride or plane size.";
                return;
            }
            if (stride != row) {
                self.scratch.length = row * self.height;
                uint8_t *dst = self.scratch.mutableBytes;
                for (size_t y = 0; y < self.height; ++y) memcpy(dst + y * row, base + y * stride, row);
                base = dst;
            }
            self.frame(self.context, base, row * self.height, order, pts, duration, 0);
        } @finally { CVPixelBufferUnlockBaseAddress(image, kCVPixelBufferLock_ReadOnly); }
    }
}
@end

static NSString *configure(AVCaptureSession *session, AVCaptureDevice *device, AVCaptureVideoDataOutput *output,
                           uint32_t index, CRCameraOutput *sink, CMTime interval, BOOL *locked)
{
    NSError *error = nil;
    AVCaptureDeviceInput *input = [AVCaptureDeviceInput deviceInputWithDevice:device error:&error];
    if (!input || ![session canAddInput:input]) return error.localizedDescription ?: @"Unavailable camera input.";
    [session addInput:input];
    if (![session canAddOutput:output]) return @"Unavailable camera video output.";
    [session addOutput:output];
    output.videoSettings = @{}; // Request the device's native samples, including compressed MJPEG.
    output.alwaysDiscardsLateVideoFrames = NO;
    if (![device lockForConfiguration:&error]) return error.localizedDescription ?: @"Could not configure the camera.";
    *locked = YES;
    NSArray *formats = device.formats;
    if (index >= formats.count) return @"The selected camera format is no longer available.";
    AVCaptureDeviceFormat *format = formats[index];
    CMVideoDimensions size = CMVideoFormatDescriptionGetDimensions(format.formatDescription);
    if (CMFormatDescriptionGetMediaSubType(format.formatDescription) != sink.subtype ||
        size.width != (int32_t)sink.width || size.height != (int32_t)sink.height)
        return @"The selected camera format changed. Refresh and select it again.";
    if (CMTIME_IS_VALID(interval)) {
        BOOL supported = NO;
        for (AVFrameRateRange *r in format.videoSupportedFrameRateRanges)
            if (CMTimeCompare(r.minFrameDuration, interval) <= 0 && CMTimeCompare(interval, r.maxFrameDuration) <= 0)
                supported = YES;
        if (!supported) return @"The selected camera frame rate is no longer available.";
    }
    device.activeFormat = format;
    if (CMTIME_IS_VALID(interval)) {
        device.activeVideoMinFrameDuration = interval;
        device.activeVideoMaxFrameDuration = interval;
    }
    return nil;
}

// Runs on the managed capture worker. Both callback pointers and context expire when this returns.
char *cr_camera_run_av_v2(const char *id, uint32_t index, uint32_t subtype, uint32_t width, uint32_t height,
                    uint32_t numerator, uint32_t denominator, void *context, StopCapture stop, Frame frame,
                       const char *audioID, int rate, int channels, int bits, PcmSample pcm, int metadataOnly)
{
    @autoreleasepool {
        if ([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeVideo] != AVAuthorizationStatusAuthorized)
            return strdup("Camera access is unavailable.");
        AVCaptureDevice *device = [AVCaptureDevice deviceWithUniqueID:[NSString stringWithUTF8String:id]];
        if (!device || !device.isConnected) return strdup("The selected camera is disconnected.");
        if (!subtype || !width || !height || width > 8192 || height > 8192 || denominator > INT_MAX ||
            (!metadataOnly && packedRowBytes(subtype, width) == 0 && !packetizedVideo(subtype) && subtype != '420v' && subtype != '420f' && subtype != 'y420' && subtype != 'f420'))
            return strdup("Unsupported camera format.");
        AVCaptureSession *session = [AVCaptureSession new];
        AVCaptureVideoDataOutput *output = [AVCaptureVideoDataOutput new];
        CRCameraOutput *sink = [CRCameraOutput new];
        sink.context = context;
        sink.frame = frame;
        sink.metadataOnly = metadataOnly != 0;
        sink.subtype = subtype;
        sink.width = width;
        sink.height = height;
        sink.scratch = [NSMutableData data];
        dispatch_queue_t queue = dispatch_queue_create("CaptureRack.camera.video", DISPATCH_QUEUE_SERIAL);
        CMTime interval = numerator && denominator ? CMTimeMake(numerator, (int32_t)denominator) : kCMTimeInvalid;
        AVCaptureDevice *microphone = nil;
        AVCaptureAudioDataOutput *audioOutput = nil;
        CRCameraAudio *audio = nil;
        if (audioID) {
            if (!pcm || rate <= 0 || channels <= 0 || channels > 32 || (bits != 16 && bits != 24 && bits != 32))
                return strdup("Invalid selected PCM format.");
            microphone = [AVCaptureDevice deviceWithUniqueID:[NSString stringWithUTF8String:audioID]];
            audioOutput = [AVCaptureAudioDataOutput new];
            audio = [CRCameraAudio new];
            audio.context = context;
            audio.receive = pcm;
            audio.rate = rate;
            audio.channels = channels;
            audio.bits = bits;
            audio.scratch = [NSMutableData data];
        }
        NSString *failure = nil;
        BOOL locked = NO;
        @try {
            [session beginConfiguration];
            @try {
                failure = configure(session, device, output, index, sink, interval, &locked);
                if (!failure && audio) failure = configureAudio(session, microphone, audioOutput, audio);
            }
            @finally { [session commitConfiguration]; }
            if (!failure && !stop(context)) {
                [output setSampleBufferDelegate:sink queue:queue];
                [audioOutput setSampleBufferDelegate:audio queue:queue];
                [session startRunning];
                // Hold the selected format through commit and startup on macOS.
                [device unlockForConfiguration];
                locked = NO;
                while (!stop(context) && !sink.failure) {
                    @autoreleasepool {
                        if (!device.isConnected || !session.isRunning) { failure = @"Camera stream ended."; break; }
                        if (CMTIME_IS_VALID(interval) && (CMTimeCompare(device.activeVideoMinFrameDuration, interval) ||
                            CMTimeCompare(device.activeVideoMaxFrameDuration, interval))) {
                            failure = @"Camera frame duration changed during capture."; break;
                        }
                        if (audio && !microphone.isConnected) {
                            dispatch_sync(queue, ^{ [audio fail:"The selected audio input disconnected."]; });
                            microphone = nil;
                            [audioOutput setSampleBufferDelegate:nil queue:NULL];
                            audio = nil;
                        }
                        [NSThread sleepForTimeInterval:0.05];
                    }
                }
            }
        } @catch (NSException *exception) { failure = exception.reason ?: @"Camera configuration failed."; }
        @finally {
            if (locked) [device unlockForConfiguration];
            [output setSampleBufferDelegate:nil queue:NULL];
            [audioOutput setSampleBufferDelegate:nil queue:NULL];
            [session stopRunning];
            dispatch_sync(queue, ^{});
        }
        failure = sink.failure ?: failure;
        return failure ? strdup(failure.UTF8String) : NULL;
    }
}

char *cr_camera_run_av(const char *id, uint32_t index, uint32_t subtype, uint32_t width, uint32_t height,
                    uint32_t numerator, uint32_t denominator, void *context, StopCapture stop, Frame frame,
                       const char *audioID, int rate, int channels, int bits, PcmSample pcm)
{
    return cr_camera_run_av_v2(id, index, subtype, width, height, numerator, denominator, context, stop, frame,
                               audioID, rate, channels, bits, pcm, 0);
}

char *cr_camera_run(const char *id, uint32_t index, uint32_t subtype, uint32_t width, uint32_t height,
                    uint32_t numerator, uint32_t denominator, void *context, StopCapture stop, Frame frame)
{
    return cr_camera_run_av(id, index, subtype, width, height, numerator, denominator, context, stop, frame,
                            NULL, 0, 0, 0, NULL);
}
