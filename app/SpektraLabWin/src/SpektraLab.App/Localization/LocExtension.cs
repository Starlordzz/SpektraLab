using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;
using SpektraLab.Core.Localization;

namespace SpektraLab.App.Localization;

public sealed class LocProxy : INotifyPropertyChanged
{
    private readonly string _key;
    private readonly string? _context;

    public event PropertyChangedEventHandler? PropertyChanged;

    public LocProxy(string key, string? context = null)
    {
        _key = key;
        _context = context;
        PropertyChangedEventManager.AddHandler(Localizer.Shared, OnLanguageChanged, nameof(Localizer.Current));
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs args) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));

    public string Value => Localizer.Shared.Get(_key, _context);
}

[MarkupExtensionReturnType(typeof(BindingExpression))]
public sealed class LocExtension : MarkupExtension
{
    public string Key { get; set; } = string.Empty;
    public string? Context { get; set; }

    public LocExtension() { }
    public LocExtension(string key) => Key = key;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var proxy = new LocProxy(Key, Context);
        var binding = new Binding(nameof(LocProxy.Value))
        {
            Source = proxy,
            Mode = BindingMode.OneWay
        };
        return binding.ProvideValue(serviceProvider);
    }
}

[MarkupExtensionReturnType(typeof(MultiBindingExpression))]
public sealed class LocEnumExtension : MarkupExtension
{
    public string? Path { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new MultiBinding { Mode = BindingMode.OneWay, Converter = EnumLabelConverter.Instance };
        binding.Bindings.Add(Path == null ? new Binding() : new Binding(Path));
        binding.Bindings.Add(new Binding(nameof(Localizer.Current)) { Source = Localizer.Shared });
        return binding.ProvideValue(serviceProvider);
    }
}

internal sealed class EnumLabelConverter : IMultiValueConverter
{
    public static EnumLabelConverter Instance { get; } = new();

    public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        values[0] switch
        {
            SpektraLab.Core.Model.SoftFilter filter => SpektraLab.Core.Model.SoftFilterExtensions.Label(filter),
            SpektraLab.Core.Model.LeakKind leak => SpektraLab.Core.Model.LeakKindExtensions.Label(leak),
            SpektraLab.Core.Model.PrintPaper paper => SpektraLab.Core.Model.PrintPaperExtensions.Title(paper),
            SpektraLab.Core.Model.FilmEdgeFormat film => Localizer.L(SpektraLab.Core.Model.FilmEdgeFormatExtensions.Label(film)),
            Enum value => Localizer.L(LabelKey(value)),
            string key => Localizer.L(key),
            _ => ""
        };

    private static string LabelKey(Enum value)
    {
        string name = value.ToString();
        return name switch
        {
            "Jpeg" => "JPEG",
            "Png8" => "8-bit PNG",
            "Png16" => "16-bit PNG",
            "Tiff16" => "16-bit TIFF",
            "Heif" => "HEIF",
            "Dpx10" => "10-bit DPX",
            "TiffDi" => "DI TIFF",
            "Cube" => "3D LUT (.cube)",
            "SRgb" => "sRGB",
            "DisplayP3" => "Display P3",
            "AdobeRgb" => "Adobe RGB",
            "ProPhoto" => "ProPhoto RGB",
            "Lcd" => "LCD",
            "Us" => "US",
            "RawOnly" => "Raw Only",
            "FilmPairsAndDoubles" => "Film Pairs and Doubles",
            "Rated3Plus" => "Rated 3 Plus",
            "ByFilmStock" => "By Film Stock",
            "SideBySide" => "Side by Side",
            "In4x6" => "In 4 x 6",
            "In5x7" => "In 5 x 7",
            "In8x10" => "In 8 x 10",
            "In11x14" => "In 11 x 14",
            _ => System.Text.RegularExpressions.Regex.Replace(name, "([a-z])([A-Z])", "$1 $2")
        };
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}
