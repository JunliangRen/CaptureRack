using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace CaptureRack.Uno;

public sealed partial class MainPage
{
    private StudioWorkspaceShortcuts workspaceShortcuts = null!;

    private void InstallMonitorShortcuts()
    {
        workspaceShortcuts = new StudioWorkspaceShortcuts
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
        };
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

    private bool RunStudioShortcut(StudioShortcut command)
    {
        if (closing) return false;
        if (command == StudioShortcut.Escape)
        {
            if (fullscreen && RfContent.ToggleFullscreen is { } exit) exit();
            else if (XamlRoot is { } root && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.Child is not ToolTip)) return false;
            else if (SettingsPage.Visibility == Visibility.Visible) CloseSettings();
            else if (monitoring && inspector.Overlay) ChangeInspector(InspectorAction.Dismiss);
            else return false;
            return true;
        }
        if (command == StudioShortcut.Inspector && !fullscreen)
        {
            if (SettingsPage.Visibility == Visibility.Visible) CloseSettings();
            if (!monitoring) ShowWorkspace(true);
            ChangeInspector(InspectorAction.Toggle);
            return true;
        }
        bool capture = monitoring && SourceHasMonitor && SettingsPage.Visibility != Visibility.Visible;
        if (command == StudioShortcut.Fullscreen)
        {
            if (!capture || RfContent.ToggleFullscreen is not { } toggle ||
                !fullscreen && !(rfSelected ? RfContent.CanEnterFullscreen : MonitorContent.CanEnterFullscreen))
                return false;
            toggle();
            return true;
        }
        return workspaceShortcuts.TryInvoke(command, capture, fullscreen);
    }
}
