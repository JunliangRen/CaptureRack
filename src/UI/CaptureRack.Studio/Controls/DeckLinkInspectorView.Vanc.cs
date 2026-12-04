using CaptureRack.Core;
using CaptureRack.DeckLink;

namespace CaptureRack.App.Views;

public sealed partial class DeckLinkInspectorView
{
    internal delegate VancScanResult ScanInput(CaptureDevice device, CaptureRouting routing, uint? mode,
        AnalogInputOptions analog, IProgress<VancScanProgress> progress, CancellationToken cancellation);
    private CaptureOperation? scanOperation;
    internal Task? ActiveVancScan => scanOperation?.Completion;

    internal void CancelVancScan()
    {
        if (scanOperation == null) return;
        scanOperation.RequestStop();
        ShowVancScanStatus(localize("VancScanCancelling"), scanning: true);
    }

    internal async Task RunVancScanAsync(ScanInput scan, Func<bool> closing, Action updateControls)
    {
        if (scanOperation != null) { CancelVancScan(); return; }
        if (!HasCompleteSelection || !DeckLinkCapture.IsVancScanInput(SelectedVideoSource!.Id)) return;
        var input = ReadCaptureSelection();
        using var run = new CaptureOperation();
        scanOperation = run;
        var progress = new Progress<VancScanProgress>(update =>
        {
            if (scanOperation != run || run.IsStopping || closing()) return;
            ShowVancScanStatus(update.TotalLines == 0 ? localize("VancScanReading") :
                FormatScanText("VancScanMapping", update.LinesScanned, update.TotalLines), scanning: true);
        });
        try
        {
            ShowVancScanStatus(localize("VancScanReading"), scanning: true);
            updateControls();
            var result = await Task.Run(() => scan(input.Device, input.Routing with { VancInput = null },
                input.Mode, input.Analog, progress, run.Token));
            run.Token.ThrowIfCancellationRequested();
            if (closing()) return;
            var status = FormatVancScanResult(result);
            if (input.Device.SupportsVancInputMapping && VancInput.WithDetectedLines(result.Lines) is { } filled)
            {
                FillVancInputLines(filled);
                status += "\n" + FormatScanText("VancScanFilled", filled.Line1, filled.Line2, filled.Line3);
            }
            ShowVancScanStatus(status, false, result.Readable && result.Lines.Count > 0 ? TelemetrySeverity.Info : TelemetrySeverity.Caution);
        }
        catch (OperationCanceledException) when (run.IsStopping)
        {
            if (!closing()) ShowVancScanStatus(localize("VancScanCancelled"), false, TelemetrySeverity.Caution);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or
            InvalidCastException or IOException or UnauthorizedAccessException or ArgumentException or OverflowException or
            NotSupportedException or System.ComponentModel.Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            if (!closing()) ShowVancScanStatus(FormatScanText("VancScanFailed", ex.Message), false, TelemetrySeverity.Danger);
        }
        finally
        {
            scanOperation = null;
            if (!closing()) updateControls();
        }
    }

    private string FormatScanText(string key, params object[] args) => string.Format(culture, localize(key), args);

    private string FormatVancScanResult(VancScanResult result)
    {
        var method = localize(result.Method == VancScanMethod.Direct ? "VancScanDirectResult" : "VancScanMappedResult");
        if (!result.Readable)
            return FormatScanText("VancScanUnreadable", result.Mode.Name);
        if (result.Lines.Count == 0)
            return FormatScanText("VancScanNoLines", result.Mode.Name, method);

        var rows = result.Lines.GroupBy(line => line.Kind).OrderByDescending(group => group.Key)
            .Select(group => FormatScanText(group.Key switch
            {
                VancLineKind.AncPacket => "VancScanAncLines",
                VancLineKind.Caption608 => "VancScanCaptionLines",
                _ => "VancScanWaveformLines"
            }, string.Join(", ", group.Select(line => line.Line))));
        return FormatScanText("VancScanFound", result.Mode.Name, method) + "\n" + string.Join("\n", rows);
    }
}
