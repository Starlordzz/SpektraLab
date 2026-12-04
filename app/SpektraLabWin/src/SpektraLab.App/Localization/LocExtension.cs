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
        Localizer.Shared.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(AppLanguage _) =>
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
