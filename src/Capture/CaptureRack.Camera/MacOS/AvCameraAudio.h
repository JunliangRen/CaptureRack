// Included by the AVFoundation bridge after its Core Media timestamp helper.
typedef void (*PcmSample)(void *, const uint8_t *, size_t, int64_t, int64_t, const char *);

@interface CRCameraAudio : NSObject <AVCaptureAudioDataOutputSampleBufferDelegate>
@property(nonatomic) void *context;
@property(nonatomic) PcmSample receive;
@property(nonatomic) int rate;
@property(nonatomic) int channels;
@property(nonatomic) int bits;
@property(nonatomic) BOOL failed;
@property(nonatomic, strong) NSMutableData *scratch;
@end

@implementation CRCameraAudio
- (void)fail:(const char *)detail
{
    if (self.failed) return;
    self.failed = YES;
    self.receive(self.context, NULL, 0, INT64_MIN, INT64_MIN, detail);
}

- (void)captureOutput:(AVCaptureOutput *)output didOutputSampleBuffer:(CMSampleBufferRef)sample
       fromConnection:(AVCaptureConnection *)connection
{
    (void)output; (void)connection;
    if (self.failed) return;
    @autoreleasepool {
        CMFormatDescriptionRef fmt = CMSampleBufferGetFormatDescription(sample);
        const AudioStreamBasicDescription *spec = fmt && CMFormatDescriptionGetMediaType(fmt) == kCMMediaType_Audio
            ? CMAudioFormatDescriptionGetStreamBasicDescription(fmt) : NULL;
        UInt32 align = self.channels * (self.bits / 8);
        if (!spec || !CMSampleBufferDataIsReady(sample) || spec->mFormatID != kAudioFormatLinearPCM ||
            !(spec->mFormatFlags & kAudioFormatFlagIsSignedInteger) ||
            (spec->mFormatFlags & (kAudioFormatFlagIsBigEndian | kAudioFormatFlagIsFloat | kAudioFormatFlagIsNonInterleaved)) ||
            spec->mChannelsPerFrame != (UInt32)self.channels || spec->mBitsPerChannel != (UInt32)self.bits ||
            spec->mSampleRate != self.rate || spec->mBytesPerFrame != align) {
            [self fail:"The audio input changed PCM format."];
            return;
        }
        CMItemCount frames = CMSampleBufferGetNumSamples(sample);
        CMBlockBufferRef block = CMSampleBufferGetDataBuffer(sample);
        size_t size = block ? CMBlockBufferGetDataLength(block) : 0;
        int64_t pts = ticks(CMSampleBufferGetPresentationTimeStamp(sample));
        if (pts == INT64_MIN || frames <= 0 || frames > INT_MAX / align || size != (size_t)frames * align) {
            [self fail:"Incomplete AVFoundation PCM sample or timestamp."];
            return;
        }
        size_t contiguous = 0;
        char *data = NULL;
        if (CMBlockBufferGetDataPointer(block, 0, &contiguous, NULL, &data) || !data || contiguous != size) {
            self.scratch.length = size;
            data = self.scratch.mutableBytes;
            if (CMBlockBufferCopyDataBytes(block, 0, size, data)) { [self fail:"Could not read camera PCM."]; return; }
        }
        self.receive(self.context, (const uint8_t *)data, size, pts, ticks(CMTimeMake(frames, self.rate)), NULL);
    }
}
@end

static NSString *configureAudio(AVCaptureSession *session, AVCaptureDevice *device, AVCaptureAudioDataOutput *output,
                                CRCameraAudio *sink)
{
    if ([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio] != AVAuthorizationStatusAuthorized)
        return @"Microphone access is unavailable.";
    if (!device.isConnected) return @"The selected audio input is disconnected.";
    AVCaptureDeviceInput *input = nil;
    for (AVCaptureDeviceInput *candidate in session.inputs)
        if ([candidate.device.uniqueID isEqualToString:device.uniqueID]) { input = candidate; break; }
    if (!input) {
        NSError *error = nil;
        input = [AVCaptureDeviceInput deviceInputWithDevice:device error:&error];
        if (!input || ![session canAddInput:input]) return error.localizedDescription ?: @"Unavailable audio input.";
        [session addInputWithNoConnections:input];
    }
    AVCaptureInputPort *audioPort = nil;
    for (AVCaptureInputPort *port in input.ports)
        if ([port.mediaType isEqual:AVMediaTypeAudio]) { audioPort = port; break; }
    if (!audioPort || ![session canAddOutput:output]) return @"Unavailable camera audio output.";
    [session addOutputWithNoConnections:output];
    AVCaptureConnection *connection = [AVCaptureConnection connectionWithInputPorts:@[audioPort] output:output];
    if (![session canAddConnection:connection]) return @"Cannot connect the selected audio input.";
    [session addConnection:connection];
    output.audioSettings = @{AVFormatIDKey:@(kAudioFormatLinearPCM), AVSampleRateKey:@(sink.rate),
        AVNumberOfChannelsKey:@(sink.channels), AVLinearPCMBitDepthKey:@(sink.bits),
        AVLinearPCMIsFloatKey:@NO, AVLinearPCMIsBigEndianKey:@NO, AVLinearPCMIsNonInterleaved:@NO};
    return nil;
}
