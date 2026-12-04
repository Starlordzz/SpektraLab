using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using SpektraLab.App.Themes;

namespace SpektraLab.App.Interop;

internal static class DwmHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

    public static void Track(Window window)
    {
        window.SourceInitialized += (_, _) => Appearance.ApplyTo(window);
        if (PresentationSource.FromVisual(window) != null)
            Appearance.ApplyTo(window);
    }

    internal static void Apply(Window window, bool dark, Color background, Color foreground)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;

        int useDark = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
        int captionColor = background.R | background.G << 8 | background.B << 16;
        int captionText = foreground.R | foreground.G << 8 | foreground.B << 16;
        _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColor, sizeof(int));
        _ = DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref captionText, sizeof(int));
    }
}
