using System;
using System.Globalization;
using System.Windows;

namespace WaterQuality.Models
{
    public enum Language
    {
        AUTO,
        EN_US,
        ZH_CN,
        ZH_TW,
        JA_JP,
        RU_RU,
        FR_FR,
        DE_DE,
        KO_KR,
        PT_BR,
        ES_ES,
    }
    public static class LanguageExt
    {
        internal static ListItem[] InterfaceOptions(bool shipNames = false) =>
        [
            new() { Value = nameof(Language.AUTO), Content = Application.Current.FindResource(shipNames ? "ShipNamesFollowInterface" : "ComboBoxItemLanguageAuto") },
            new() { Value = nameof(Language.ZH_TW), Content = "繁體中文" },
            new() { Value = nameof(Language.ZH_CN), Content = "简体中文" },
            new() { Value = nameof(Language.EN_US), Content = "English" },
            new() { Value = nameof(Language.JA_JP), Content = "日本語" },
            new() { Value = nameof(Language.KO_KR), Content = "한국어" },
            new() { Value = nameof(Language.RU_RU), Content = "Русский" },
            new() { Value = nameof(Language.FR_FR), Content = "Français" },
            new() { Value = nameof(Language.DE_DE), Content = "Deutsch" },
            new() { Value = nameof(Language.PT_BR), Content = "Português (Brasil)" },
            new() { Value = nameof(Language.ES_ES), Content = "Español" },
        ];

        public static Language GetLanguageByName(string name) =>
            Enum.TryParse<Language>(name, out var value) && Enum.GetName(value) == name
                ? value : throw new ArgumentException(nameof(name));

        public static string GetNameByLanguage(Language language) =>
            Enum.GetName(language) ?? throw new ArgumentException(nameof(language));

        public static Language Resolve(Language language) =>
            language == Language.AUTO ? FromCulture(CultureInfo.CurrentUICulture) : language;

        internal static Language FromCulture(CultureInfo culture)
        {
            if (culture.TwoLetterISOLanguageName != "zh")
                return culture.TwoLetterISOLanguageName switch
                {
                    "ja" => Language.JA_JP, "ko" => Language.KO_KR,
                    "ru" => Language.RU_RU, "fr" => Language.FR_FR,
                    "de" => Language.DE_DE, "pt" => Language.PT_BR,
                    "es" => Language.ES_ES, _ => Language.EN_US,
                };
            for (; culture.Name.Length > 0; culture = culture.Parent)
                if (culture.Name == "zh-Hant" || culture.Name == "zh-TW" || culture.Name == "zh-HK" || culture.Name == "zh-MO")
                    return Language.ZH_TW;
            return Language.ZH_CN;
        }

        public static ResourceDictionary GetResourceDictionaryByLanguage(Language language)
        {
            string locale = GetNameByLanguage(Resolve(language)).ToLowerInvariant().Replace('_', '-');
            string assemblyName = typeof(LanguageExt).Assembly.GetName().Name!;
            return new ResourceDictionary { Source = new Uri($"/{assemblyName};component/Resources/Localization/{locale}.xaml", UriKind.Relative) };
        }
    }
}
