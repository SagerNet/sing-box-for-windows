using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.Windows.ApplicationModel.Resources;
using Microsoft.Windows.Globalization;
using SagerNet;

namespace SFW;

internal static class L
{
    private static readonly Lazy<ResourceLoader> Loader = new(() => new ResourceLoader());
    internal static readonly string[] Languages = ["auto", "en", "zh-Hans", "zh-Hant", "fa", "ru"];
    internal static string Preference { get; private set; } = "auto";
    internal static string Language { get; private set; } = "en";
    internal static FlowDirection Direction => Language == "fa" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    internal static void Initialize(string preference)
    {
        Preference = Languages.Contains(preference) ? preference : "auto";
        var system = CultureInfo.CurrentUICulture;
        Language = Preference != "auto" ? Preference : system.TwoLetterISOLanguageName switch
        {
            "zh" when system.Name == "zh-Hant" || system.Parent.Name == "zh-Hant" => "zh-Hant",
            "zh" => "zh-Hans",
            "fa" => "fa",
            "ru" => "ru",
            _ => "en",
        };
        ApplicationLanguages.PrimaryLanguageOverride = Language == "en" ? "en-US" : Language;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo(ApplicationLanguages.PrimaryLanguageOverride);
        Libbox.SetLocale(Language);
    }

    internal static string Get(string name) => Loader.Value.GetString(name);

    internal static string Format(string name, params object?[] values) =>
        string.Format(CultureInfo.CurrentCulture, Get(name), values);
}
