using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;

namespace Tsume.App.Language;

/// <summary>
/// Live string source for XAML bindings. Calling <see cref="Refresh"/> re-evaluates every
/// <c>{lang:Loc Key}</c> expression in the visual tree immediately when the app language changes.
/// </summary>
public sealed class LocSource : INotifyPropertyChanged
{
    public static LocSource Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] => Strings.Lookup(key);

    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
}

/// <summary>
/// XAML markup extension for live-updating localized strings: <c>Text="{lang:Loc Settings}"</c>.
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension() { }

    public LocExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]")
        {
            Source = LocSource.Instance,
            Mode = BindingMode.OneWay,
        };
        return binding.ProvideValue(serviceProvider);
    }
}
