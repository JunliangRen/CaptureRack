using CaptureRack.App;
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
        void Add(VirtualKey key, Func<bool> execute, VirtualKeyModifiers modifiers = VirtualKeyModifiers.None)
        {
            var shortcut = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            shortcut.Invoked += (_, args) =>
            {
                if (closing) return;
                if (key == VirtualKey.Left && modifiers == VirtualKeyModifiers.Menu)
                {
                    if (SettingsPage.Visibility == Visibility.Visible) { CloseSettings(); args.Handled = true; }
                    return;
                }
                if (!monitoring || !SourceHasMonitor || SettingsPage.Visibility == Visibility.Visible) return;
                if (modifiers == VirtualKeyModifiers.None && key is VirtualKey.M or VirtualKey.Space or VirtualKey.Left or VirtualKey.Right &&
                    XamlRoot is { } root && FocusManager.GetFocusedElement(root) is DependencyObject focused)
                {
                    for (DependencyObject? item = focused; item != null; item = VisualTreeHelper.GetParent(item))
                        if (item is TextBox or NumberBox or ComboBox or Slider || key == VirtualKey.Space && item is Button) return;
                }
                args.Handled = execute();
            };
            KeyboardAccelerators.Add(shortcut);
        }

        Add(VirtualKey.Left, () => false, VirtualKeyModifiers.Menu);
        foreach (var key in new[] { VirtualKey.F5, VirtualKey.F9, VirtualKey.Space, VirtualKey.Left, VirtualKey.Right, VirtualKey.O })
            Add(key, () => rfSelected ? RfContent.RunShortcut(key) : MonitorContent.RunShortcut(key),
                key == VirtualKey.O ? VirtualKeyModifiers.Control : VirtualKeyModifiers.None);
        Add(VirtualKey.I, () => { ChangeInspector(InspectorAction.Toggle); return true; }, VirtualKeyModifiers.Control);
        Add(VirtualKey.M, () =>
        {
            if (rfSelected && !RfContent.HasMonitorAudio) return false;
            ToggleSpeaker();
            return true;
        });
        var layouts = new[] { WorkspaceLayoutMode.Focus, WorkspaceLayoutMode.Split, WorkspaceLayoutMode.Scopes,
            WorkspaceLayoutMode.Spectrum, WorkspaceLayoutMode.Events };
        for (int i = 0; i < layouts.Length; i++)
        {
            var layout = layouts[i];
            Add(VirtualKey.Number1 + i, () =>
            {
                if (rfSelected && layout == WorkspaceLayoutMode.Events) return false;
                if (rfSelected) RfContent.SelectLayout(layout); else MonitorContent.SelectLayout(layout);
                return true;
            }, VirtualKeyModifiers.Control);
        }
    }
}
