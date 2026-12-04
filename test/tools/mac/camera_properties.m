#import "../../../src/Capture/CaptureRack.Camera/MacOS/AvCameraProperties.m"
#include <assert.h>

// Exercise the shipped Objective-C mode queries, setters and lock lifetime with a deterministic device.
@interface PropertyDevice : NSObject
@property(nonatomic) AVCaptureExposureMode exposureMode;
@property(nonatomic) AVCaptureFocusMode focusMode;
@property(nonatomic) AVCaptureWhiteBalanceMode whiteBalanceMode;
@property BOOL refuse, raise, locked;
@property int writes, unlocks;
@end

@implementation PropertyDevice
- (BOOL)isExposureModeSupported:(AVCaptureExposureMode)mode { return mode == AVCaptureExposureModeLocked; }
- (BOOL)isFocusModeSupported:(AVCaptureFocusMode)mode { return mode != AVCaptureFocusModeAutoFocus; }
- (BOOL)isWhiteBalanceModeSupported:(AVCaptureWhiteBalanceMode)mode { (void)mode; return NO; }
- (BOOL)lockForConfiguration:(NSError **)error
{
    (void)error;
    assert(!self.locked);
    self.locked = !self.refuse;
    return self.locked;
}
- (void)unlockForConfiguration { assert(self.locked); self.locked = NO; self.unlocks++; }
- (void)setFocusMode:(AVCaptureFocusMode)mode
{
    assert(self.locked);
    if (self.raise) [NSException raise:@"TestWriteFailure" format:@"focus write failed"];
    _focusMode = mode;
    self.writes++;
}
@end

int main(void)
{
    @autoreleasepool {
        PropertyDevice *device = [PropertyDevice new];
        char *failure = NULL;
        char *json = readProperties((id)device, NULL, 0, &failure);
        assert(json && !failure && device.unlocks == 0);
        NSArray *items = [NSJSONSerialization JSONObjectWithData:
            [[NSString stringWithUTF8String:json] dataUsingEncoding:NSUTF8StringEncoding] options:0 error:NULL];
        free(json);
        assert(items.count == 2 && [items[1][@"modes"] isEqual:(@[@0, @2])]);
        json = readProperties((id)device, "Focus", 2, &failure);
        assert(json && !failure && device.focusMode == 2 && device.writes == 1 && device.unlocks == 1);
        free(json);
        assert(!readProperties((id)device, "Focus", 1, &failure) && failure && device.unlocks == 1);
        free(failure); failure = NULL;
        device.refuse = YES;
        assert(!readProperties((id)device, "Focus", 0, &failure) && failure && device.unlocks == 1);
        free(failure); failure = NULL;
        device.refuse = NO; device.raise = YES;
        assert(!readProperties((id)device, "Focus", 0, &failure) && failure && device.unlocks == 2 && !device.locked);
        free(failure);
    }
    return 0;
}
