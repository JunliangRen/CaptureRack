#import <AVFoundation/AVFoundation.h>
#include <stdlib.h>
#include <string.h>

static BOOL supported(AVCaptureDevice *device, NSInteger property, NSInteger mode)
{
    switch (property) {
    case 0: return [device isExposureModeSupported:(AVCaptureExposureMode)mode];
    case 1: return [device isFocusModeSupported:(AVCaptureFocusMode)mode];
    default: return [device isWhiteBalanceModeSupported:(AVCaptureWhiteBalanceMode)mode];
    }
}

static char *readProperties(AVCaptureDevice *device, const char *edit, int mode, char **failure)
{
    NSArray<NSString *> *ids = @[@"Exposure", @"Focus", @"WhiteBalance"];
    BOOL locked = NO;
    @try {
        if (edit) {
            NSUInteger index = [ids indexOfObject:[NSString stringWithUTF8String:edit]];
            if (index == NSNotFound || mode < 0 || mode > 2 || !supported(device, index, mode)) {
                *failure = strdup("Unsupported camera mode."); return NULL;
            }
            NSError *error = nil;
            if (![device lockForConfiguration:&error]) {
                *failure = strdup(error.localizedDescription.UTF8String ?: "Could not configure camera."); return NULL;
            }
            locked = YES;
            switch (index) {
            case 0: device.exposureMode = (AVCaptureExposureMode)mode; break;
            case 1: device.focusMode = (AVCaptureFocusMode)mode; break;
            default: device.whiteBalanceMode = (AVCaptureWhiteBalanceMode)mode; break;
            }
        }
        NSMutableArray *properties = [NSMutableArray array];
        for (NSUInteger i = 0; i < ids.count; ++i) {
            NSMutableArray *modes = [NSMutableArray array];
            for (int m = 0; m <= 2; ++m) if (supported(device, i, m)) [modes addObject:@(m)];
            if (!modes.count) continue;
            NSInteger current = i == 0 ? (NSInteger)device.exposureMode :
                i == 1 ? (NSInteger)device.focusMode : (NSInteger)device.whiteBalanceMode;
            [properties addObject:@{@"id": ids[i], @"current": @(current), @"modes": modes}];
        }
        NSData *json = [NSJSONSerialization dataWithJSONObject:properties options:0 error:NULL];
        NSString *text = json ? [[NSString alloc] initWithData:json encoding:NSUTF8StringEncoding] : nil;
        if (!text) { *failure = strdup("Could not read camera properties."); return NULL; }
        return strdup(text.UTF8String);
    }
    @catch (NSException *error) {
        *failure = strdup(error.reason.UTF8String ?: "Could not configure camera."); return NULL;
    }
    @finally {
        if (locked) [device unlockForConfiguration];
    }
}

// Returns serialized capabilities and the actual modes. Both strings are owned by the caller.
char *cr_camera_properties(const char *deviceID, const char *edit, int mode, char **failure)
{
    @autoreleasepool {
        *failure = NULL;
        if ([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeVideo] != AVAuthorizationStatusAuthorized) {
            *failure = strdup("Camera access is unavailable."); return NULL;
        }
        AVCaptureDevice *device = [AVCaptureDevice deviceWithUniqueID:[NSString stringWithUTF8String:deviceID]];
        if (!device.isConnected) { *failure = strdup("The selected camera is disconnected."); return NULL; }
        return readProperties(device, edit, mode, failure);
    }
}
