using System;
using System.Windows.Data;
using System.Windows.Markup;

namespace ScreenSplit;

[MarkupExtensionReturnType(typeof(object))]
public sealed class LocExtension : MarkupExtension
{
    public string Key { get; }
    public LocExtension(string key) => Key = key;
    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = Localization.Current, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
