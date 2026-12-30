using CaptureRack.QualityControl;

namespace CaptureRack.Monitoring.Session;

public sealed class CameraRecordingProgress
{
    private object? current;

    // Begin and End run on the owner context. A writer can still have messages queued
    // when its result has been presented or another clip has started.
    public Action<NativeContainerAttempt> Begin(Action<Action> post, Func<string, string> localize, Action<string> display)
    {
        var clip = current = new object();
        return attempt =>
        {
            var key = attempt.Status switch
            {
                NativeContainerStatus.Trying => "DsTryingContainer",
                NativeContainerStatus.Verifying => "DsVerifyingContainer",
                NativeContainerStatus.Selected when attempt.Container == "MKV" => "DsKeepingMkv",
                _ => null
            };
            if (key != null)
                post(() =>
                {
                    if (current == clip)
                        display(string.Format(localize(key), attempt.Container));
                });
        };
    }

    public void End() => current = null;
}
