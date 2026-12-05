namespace CaptureRack.Core;

internal static class AtomicFile
{
    // A Windows reader without delete sharing can briefly prevent replacing an existing file.
    internal static void Replace(string source, string destination) =>
        Replace(source, destination, Thread.Sleep);

    internal static void Replace(string source, string destination, Action<int> waitBeforeRetry)
    {
        for (int delay = 10; ; delay *= 2)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception error) when (OperatingSystem.IsWindows() && delay <= 160 &&
                (error is IOException or UnauthorizedAccessException) && (error.HResult & 0xffff) is 5 or 32 or 33)
            {
                waitBeforeRetry(delay);
            }
        }
    }
}
