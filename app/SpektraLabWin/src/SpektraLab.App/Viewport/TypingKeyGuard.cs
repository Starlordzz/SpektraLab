using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SpektraLab.Core.Session;

namespace SpektraLab.App.Viewport;

/// <summary>
/// Intercepts PreviewKeyDown at window scope and suppresses single-key shortcuts when a text field holds focus (Trap 32).
/// </summary>
public sealed class TypingKeyGuard
{
    public event Action<AppShortcutAction>? ShortcutTriggered;

    private bool _composing;

    public static bool IsTextInputFocused(DependencyObject? focused)
    {
        for (var item = focused; item != null; item = ParentOf(item))
        {
            if (item is TextBoxBase or PasswordBox or ComboBox or ComboBoxItem)
                return true;
        }
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject item) =>
        item is Visual ? VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item);

    public void Attach(Window window)
    {
        window.PreviewKeyDown += OnPreviewKeyDown;
        window.PreviewLostKeyboardFocus += OnLostFocus;
        TextCompositionManager.AddPreviewTextInputStartHandler(window, OnCompositionStart);
        TextCompositionManager.AddPreviewTextInputHandler(window, OnCompositionComplete);
    }

    public void Detach(Window window)
    {
        window.PreviewKeyDown -= OnPreviewKeyDown;
        window.PreviewLostKeyboardFocus -= OnLostFocus;
        TextCompositionManager.RemovePreviewTextInputStartHandler(window, OnCompositionStart);
        TextCompositionManager.RemovePreviewTextInputHandler(window, OnCompositionComplete);
    }

    private void OnCompositionStart(object sender, TextCompositionEventArgs e) => _composing = true;
    private void OnCompositionComplete(object sender, TextCompositionEventArgs e) => _composing = false;
    private void OnLostFocus(object sender, KeyboardFocusChangedEventArgs e) => _composing = false;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_composing || e.Key is Key.ImeProcessed or Key.DeadCharProcessed)
            return;
        if (e.Key == Key.Space && Keyboard.FocusedElement is ButtonBase)
            return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        bool typing = IsTextInputFocused(Keyboard.FocusedElement as DependencyObject);

        string keyName = e.Key == Key.System ? e.SystemKey.ToString() : e.Key.ToString();
        var action = ShortcutRouter.Resolve(keyName, ctrl, shift, alt, typing);
        if (action == AppShortcutAction.None) return;
        if (e.IsRepeat && action is not (AppShortcutAction.PreviousFrame or AppShortcutAction.NextFrame))
            return;

        e.Handled = true;
        ShortcutTriggered?.Invoke(action);
    }
}
