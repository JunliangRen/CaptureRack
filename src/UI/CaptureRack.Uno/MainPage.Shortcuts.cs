using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace CaptureRack.Uno;

public sealed partial class MainPage
{
    private void InstallMonitorShortcuts()
    {
        var back = new KeyboardAccelerator { Key = VirtualKey.Left, Modifiers = VirtualKeyModifiers.Menu };
        back.Invoked += (_, args) =>
        {
            if (closing || SettingsPage.Visibility != Visibility.Visible) return;
            CloseSettings();
            args.Handled = true;
        };
        KeyboardAccelerators.Add(back);
        Studio.StudioShortcuts.Install(this, RunStudioShortcut);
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
        if (!monitoring || !SourceHasMonitor || SettingsPage.Visibility == Visibility.Visible) return false;
        if (command.Layout() is { } layout)
        {
            var caps = rfSelected ? RfContent.ShortcutCapabilities : MonitorContent.CurrentCapabilities;
            if (!StudioShortcutPolicy.AllowsLayout(layout, monitoring, fullscreen, caps)) return false;
            if (rfSelected) RfContent.SelectLayout(layout); else MonitorContent.SelectLayout(layout);
            return true;
        }
        switch (command)
        {
            case StudioShortcut.Fullscreen when RfContent.ToggleFullscreen is { } toggle && (fullscreen ||
                (rfSelected ? RfContent.CanEnterFullscreen : MonitorContent.CanEnterFullscreen)):
                toggle();
                return true;
            case StudioShortcut.Mute:
                if (!(rfSelected ? RfContent.HasMonitorAudio : MonitorContent.CurrentCapabilities.SupportsLocalAudioMonitor) || Studio.StudioShortcuts.UsesFocusedInput(command, XamlRoot))
                    return false;
                ToggleSpeaker();
                return true;
            default:
                if (command is StudioShortcut.PlayPause or StudioShortcut.PreviousField or StudioShortcut.NextField &&
                    Studio.StudioShortcuts.UsesFocusedInput(command, XamlRoot)) return false;
                return rfSelected ? RfContent.RunShortcut(command) : MonitorContent.RunShortcut(command);
        }
    }
}
