namespace SpektraLab.Core.Session;

public enum AppShortcutAction
{
    None = 0,
    Undo,
    Redo,
    Export,
    Import,
    Settings,
    CompareHold,
    ToggleCrop,
    ToggleMaskOverlay,
    ToggleFitZoom,
    ToggleFavourite,
    SetRating1,
    SetRating2,
    SetRating3,
    SetRating4,
    SetRating5,
    DeleteSelection,
    PreviousFrame,
    NextFrame
}

/// <summary>
/// Routes the workspace's shortcuts while giving text editing its native input behavior (Trap 32).
/// </summary>
public static class ShortcutRouter
{
    public static AppShortcutAction Resolve(
        string keyName,
        bool ctrl,
        bool shift,
        bool alt,
        bool isTextInputFocused)
    {
        if (alt) return AppShortcutAction.None;

        string k = keyName.Trim();
        if (ctrl)
        {
            if (isTextInputFocused && k.ToUpperInvariant() is "Z" or "Y")
                return AppShortcutAction.None;
            if (k.Equals("Z", StringComparison.OrdinalIgnoreCase))
                return shift ? AppShortcutAction.Redo : AppShortcutAction.Undo;
            if (k.Equals("Y", StringComparison.OrdinalIgnoreCase))
                return AppShortcutAction.Redo;
            if (k.Equals("E", StringComparison.OrdinalIgnoreCase))
                return AppShortcutAction.Export;
            if (k.Equals("O", StringComparison.OrdinalIgnoreCase))
                return AppShortcutAction.Import;
            if (k is "OemComma" or "Comma" or ",")
                return AppShortcutAction.Settings;
            return AppShortcutAction.None;
        }

        if (isTextInputFocused) return AppShortcutAction.None;

        return k.ToUpperInvariant() switch
        {
            "OEMPIPE" or "OEM5" or "OEMBACKSLASH" or "\\" => AppShortcutAction.CompareHold,
            "C" => AppShortcutAction.ToggleCrop,
            "O" => AppShortcutAction.ToggleMaskOverlay,
            "Z" or "SPACE" => AppShortcutAction.ToggleFitZoom,
            "F" => AppShortcutAction.ToggleFavourite,
            "D1" or "NUMPAD1" or "1" => AppShortcutAction.SetRating1,
            "D2" or "NUMPAD2" or "2" => AppShortcutAction.SetRating2,
            "D3" or "NUMPAD3" or "3" => AppShortcutAction.SetRating3,
            "D4" or "NUMPAD4" or "4" => AppShortcutAction.SetRating4,
            "D5" or "NUMPAD5" or "5" => AppShortcutAction.SetRating5,
            "LEFT" => AppShortcutAction.PreviousFrame,
            "RIGHT" => AppShortcutAction.NextFrame,
            _ => AppShortcutAction.None
        };
    }
}
