using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace CaptureRack.Studio;

internal static class StudioShortcuts
{
    internal static void Install(UIElement root, Func<StudioShortcut, bool> invoke)
    {
        // A window-wide accelerator must not create a tooltip over every child control.
        root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        void Add(VirtualKey key, StudioShortcut command, VirtualKeyModifiers modifiers = VirtualKeyModifiers.None)
        {
            var binding = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            binding.Invoked += (_, args) => args.Handled = invoke(command);
            root.KeyboardAccelerators.Add(binding);
        }

        Add(VirtualKey.F11, StudioShortcut.Fullscreen);
        Add(VirtualKey.Escape, StudioShortcut.Escape);
        Add(VirtualKey.F5, StudioShortcut.Preview);
        Add(VirtualKey.F9, StudioShortcut.Record);
        Add(VirtualKey.Number1, StudioShortcut.Focus, VirtualKeyModifiers.Control);
        Add(VirtualKey.Number2, StudioShortcut.Split, VirtualKeyModifiers.Control);
        Add(VirtualKey.Number3, StudioShortcut.Scopes, VirtualKeyModifiers.Control);
        Add(VirtualKey.Number4, StudioShortcut.Spectrum, VirtualKeyModifiers.Control);
        Add(VirtualKey.Number5, StudioShortcut.Events, VirtualKeyModifiers.Control);
        Add(VirtualKey.I, StudioShortcut.Inspector, VirtualKeyModifiers.Control);
        Add(VirtualKey.M, StudioShortcut.Mute);
        Add(VirtualKey.Space, StudioShortcut.PlayPause);
        Add(VirtualKey.Left, StudioShortcut.PreviousField);
        Add(VirtualKey.Right, StudioShortcut.NextField);
        Add(VirtualKey.O, StudioShortcut.OpenFile, VirtualKeyModifiers.Control);
    }

    internal static bool HasOpenPopup(XamlRoot? root) =>
        root != null && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.Child is not ToolTip);

    internal static bool UsesFocusedInput(StudioShortcut command, XamlRoot? root)
    {
        if (root == null) return false;
        var focused = FocusManager.GetFocusedElement(root);
        return command.UsesFocusedInput(HasOpenPopup(root),
            focused is TextBox or NumberBox or RichEditBox or PasswordBox or AutoSuggestBox or ComboBox or ComboBoxItem,
            focused is Slider, focused is Button or CheckBox);
    }
}
