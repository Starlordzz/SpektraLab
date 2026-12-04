using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using SpektraLab.Core.Session;

namespace SpektraLab.App.Viewport;

/// <summary>
/// Intercepts PreviewKeyDown at window scope and suppresses single-key shortcuts when a text field holds focus (Trap 32).
/// </summary>
public sealed class TypingKeyGuard
{
    public event Action<AppShortcutAction>? ShortcutTriggered;

    public static bool IsTextInputFocused(DependencyObject? focused) => focused switch
    {
        TextBoxBase => true,
        PasswordBox => true,
        ComboBox cb => cb.IsEditable,
        _ => false
    };

    public void Attach(Window window)
    {
        window.PreviewKeyDown += OnPreviewKeyDown;
    }

    public void Detach(Window window)
    {
        window.PreviewKeyDown -= OnPreviewKeyDown;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        bool typing = IsTextInputFocused(Keyboard.FocusedElement as DependencyObject);

        string keyName = e.Key == Key.System ? e.SystemKey.ToString() : e.Key.ToString();
        var action = ShortcutRouter.Resolve(keyName, ctrl, shift, alt, typing);
        if (action == AppShortcutAction.None) return;

        e.Handled = true;
        ShortcutTriggered?.Invoke(action);
    }
}
