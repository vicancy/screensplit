using System;
using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace ScreenSplit;

// ResourceManager supplies culture-parent and neutral-English fallback. No WPF dependency here.
public sealed class Localization : INotifyPropertyChanged
{
    internal static readonly ResourceManager Resources = new("ScreenSplit.Resources.Strings", typeof(Localization).Assembly);
    private static readonly CultureInfo SystemCulture = CultureInfo.CurrentUICulture;
    public static Localization Current { get; } = new();
    public static bool IsSupportedLanguage(string? language) => language is "system" or "en" or "zh-Hans";
    public CultureInfo Culture { get; private set; } = ResolveCulture("system");
    public string this[string key] => Resources.GetString(key, Culture) ?? key;
    public string Format(string key, params object[] values) => string.Format(Culture, this[key], values);
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? LanguageChanged;

    public static CultureInfo ResolveCulture(string language, CultureInfo? systemCulture = null) =>
        language == "system" ? systemCulture ?? SystemCulture : CultureInfo.GetCultureInfo(language);

    public void SetLanguage(string language)
    {
        if (!IsSupportedLanguage(language)) throw new ArgumentException(this["ErrorUnsupportedLanguage"], nameof(language));
        var culture = ResolveCulture(language);
        if (culture.Equals(Culture)) return;
        Culture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        LanguageChanged?.Invoke();
    }
}
