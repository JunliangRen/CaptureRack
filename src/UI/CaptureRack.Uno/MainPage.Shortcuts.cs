using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace CaptureRack.Uno;

public sealed partial class MainPage
{
    private StudioWindowCommands windowCommands = null!;

    private void InstallMonitorShortcuts(Action toggleFullscreen)
    {
        windowCommands = new(pageNavigation)
        {
            ShowCapture = () => ShowWorkspace(true),
            BackFromSettings = CloseSettings,
            PopupOpen = () => Studio.StudioShortcuts.HasOpenPopup(XamlRoot),
            InspectorOpen = () => inspector.IsOpen(ActualWidth),
            ChangeInspector = ChangeInspector,
            CanEnterFullscreen = () => rfSelected ? RfContent.CanEnterFullscreen : MonitorContent.CanEnterFullscreen,
            ToggleFullscreen = toggleFullscreen,
            Workspace = new()
            {
                Capabilities = () => rfSelected ? RfContent.ShortcutCapabilities : MonitorContent.CurrentCapabilities,
                SelectLayout = layout =>
                {
                    if (rfSelected) RfContent.SelectLayout(layout);
                    else MonitorContent.SelectLayout(layout);
                },
                InputReserved = command => Studio.StudioShortcuts.UsesFocusedInput(command, XamlRoot),
                CanMute = () => rfSelected ? RfContent.HasMonitorAudio : MonitorContent.CurrentCapabilities.SupportsLocalAudioMonitor,
                ToggleSpeaker = ToggleSpeaker,
                InvokeTransport = command => rfSelected ? RfContent.RunShortcut(command) : MonitorContent.RunShortcut(command)
            }
        };
        StudioHeader.BindInspector(windowCommands, MonitorContent.CapturePage, RfContent.CapturePage);
        Studio.StudioShortcuts.Install(this, RunStudioShortcut);

        var back = new KeyboardAccelerator { Key = VirtualKey.Left, Modifiers = VirtualKeyModifiers.Menu };
        back.Invoked += (_, args) =>
        {
            if (closing || SettingsPage.Visibility != Visibility.Visible) return;
            CloseSettings();
            args.Handled = true;
        };
        KeyboardAccelerators.Add(back);
    }

    private bool RunStudioShortcut(StudioShortcut command) =>
        !closing && windowCommands.TryInvoke(command, fullscreen, inspector.Overlay, SourceHasMonitor);
}
