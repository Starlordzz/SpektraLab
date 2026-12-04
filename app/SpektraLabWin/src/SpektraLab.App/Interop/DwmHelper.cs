using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SpektraLab.App.Interop;

internal static class DwmHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaCaptionColor = 35;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyDarkTitleBar(Window window, bool dark = true)
    {
        window.SourceInitialized += (_, _) => SetDark(window, dark);
        if (PresentationSource.FromVisual(window) != null)
            SetDark(window, dark);
    }

    public static void SetDark(Window window, bool dark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;

        int useDark = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));

        // BGR COLORREF matching #18181B
        int captionColor = dark ? 0x001B1818 : unchecked((int)0xFFFFFFFF);
        _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColor, sizeof(int));
    }
}
