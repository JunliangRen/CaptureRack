#import <AVFoundation/AVFoundation.h>
#include <stdlib.h>
#include <string.h>

// Catalog strings are owned by the caller until cr_camera_free. Discovery never requests access.
static NSArray *duration(CMTime time)
{
    if (!CMTIME_IS_NUMERIC(time) || time.value <= 0 || time.timescale <= 0) return @[];
    return @[@(time.value), @(time.timescale)];
}

static NSDictionary *describe(AVCaptureDevice *device)
{
    NSMutableArray *formats = [NSMutableArray array];
    NSInteger active = -1;
    NSArray<AVCaptureDeviceFormat *> *available = device.formats;
    for (NSUInteger index = 0; index < available.count; index++) {
        AVCaptureDeviceFormat *format = available[index];
        CMFormatDescriptionRef description = format.formatDescription;
        if (CMFormatDescriptionGetMediaType(description) != kCMMediaType_Video) continue;
        CMVideoDimensions size = CMVideoFormatDescriptionGetDimensions(description);
        if (size.width <= 0 || size.height <= 0) continue;
        NSMutableArray *ranges = [NSMutableArray array];
        for (AVFrameRateRange *rate in format.videoSupportedFrameRateRanges)
            [ranges addObject:@[duration(rate.minFrameDuration), duration(rate.maxFrameDuration)]];
        [formats addObject:@{@"index": @(index), @"width": @(size.width), @"height": @(size.height),
                             @"subtype": @(CMFormatDescriptionGetMediaSubType(description)), @"ranges": ranges}];
        if ([format isEqual:device.activeFormat]) active = (NSInteger)index;
    }
    return @{@"id": device.uniqueID, @"name": device.localizedName, @"formats": formats,
             @"active": @(active), @"minDuration": duration(device.activeVideoMinFrameDuration),
             @"maxDuration": duration(device.activeVideoMaxFrameDuration)};
}

char *cr_camera_catalog(void)
{
    @autoreleasepool {
        AVAuthorizationStatus access = [AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeVideo];
        NSMutableArray *devices = [NSMutableArray array];
        if (access == AVAuthorizationStatusAuthorized) {
            NSMutableArray *types = [NSMutableArray arrayWithObject:AVCaptureDeviceTypeBuiltInWideAngleCamera];
            if (@available(macOS 14.0, *)) {
                [types addObject:AVCaptureDeviceTypeExternal];
                [types addObject:AVCaptureDeviceTypeContinuityCamera];
            } else {
                [types addObject:AVCaptureDeviceTypeExternalUnknown];
            }
            AVCaptureDeviceDiscoverySession *session =
                [AVCaptureDeviceDiscoverySession discoverySessionWithDeviceTypes:types
                    mediaType:AVMediaTypeVideo position:AVCaptureDevicePositionUnspecified];
            for (AVCaptureDevice *device in session.devices) [devices addObject:describe(device)];
        }
        NSData *json = [NSJSONSerialization dataWithJSONObject:@{@"access": @(access), @"devices": devices}
                                                      options:0 error:NULL];
        return json ? strndup(json.bytes, json.length) : NULL;
    }
}

void cr_camera_free(void *bytes) { free(bytes); }

// Called only for an explicit user action. The completion carries no borrowed Objective-C objects.
int cr_camera_request(void (*completed)(void *), void *context)
{
    if (![[NSBundle.mainBundle objectForInfoDictionaryKey:@"NSCameraUsageDescription"] length]) return 0;
    [AVCaptureDevice requestAccessForMediaType:AVMediaTypeVideo completionHandler:^(BOOL granted) {
        (void)granted;
        completed(context);
    }];
    return 1;
}
