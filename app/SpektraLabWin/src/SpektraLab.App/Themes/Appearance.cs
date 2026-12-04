using System.Windows;
using System.Windows.Media;
using SpektraLab.App.Interop;
using SpektraLab.Core.Model;
using SpektraLab.Core.Storage;

namespace SpektraLab.App.Themes;

internal static class Appearance
{
    private static ResourceDictionary? _lightPalette;
    private static double _scale = 1;

    public static AppTheme Theme { get; private set; }

    public static bool Apply(AppSettingsData settings)
    {
        if (Theme == settings.Theme && _scale == settings.UiScale) return false;
        var app = Application.Current;
        if (app == null) return false;
        var resources = app.Resources.MergedDictionaries;
        if (settings.Theme == AppTheme.Light)
        {
            string assembly = typeof(Appearance).Assembly.GetName().Name!;
            _lightPalette ??= new ResourceDictionary
            {
                Source = new Uri($"/{assembly};component/Themes/LightPalette.xaml", UriKind.Relative)
            };
            if (!resources.Contains(_lightPalette)) resources.Add(_lightPalette);
        }
        else if (_lightPalette != null)
        {
            resources.Remove(_lightPalette);
        }

        Theme = settings.Theme;
        _scale = settings.UiScale;
        foreach (Window window in app.Windows)
        {
            if (window is Viewport.CanvasOverlayWindow) continue;
            ApplyTo(window);
        }
        return true;
    }

    public static void ApplyTo(Window window)
    {
        var background = (SolidColorBrush)window.FindResource("BrushBgSurface");
        var foreground = (SolidColorBrush)window.FindResource("BrushTextPrimary");
        DwmHelper.Apply(window, Theme != AppTheme.Light, background.Color, foreground.Color);
        if (window.Content is FrameworkElement root)
            root.LayoutTransform = _scale == 1 ? Transform.Identity : new ScaleTransform(_scale, _scale);
    }

    public static Color CanvasColor =>
        Application.Current?.TryFindResource("BrushBgBase") is SolidColorBrush brush
            ? brush.Color : Color.FromRgb(26, 29, 34);
}
