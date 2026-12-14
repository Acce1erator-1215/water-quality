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
    }
    public static class LanguageExt
    {
        public static Language GetLanguageByName(string name)
        {
            return name switch
            {
                "AUTO" => Language.AUTO,
                "EN_US" => Language.EN_US,
                "ZH_TW" => Language.ZH_TW,
                "ZH_CN" => Language.ZH_CN,
                _ => throw new ArgumentException(),
            };
        }
        public static string GetNameByLanguage(Language language)
        {
            return language switch
            {
                Language.AUTO => "AUTO",
                Language.EN_US => "EN_US",
                Language.ZH_CN => "ZH_CN",
                Language.ZH_TW => "ZH_TW",
                _ => throw new ArgumentException(),
            };
        }
        public static Language Resolve(Language language)
        {
            if (language != Language.AUTO) return language;
            var culture = CultureInfo.CurrentUICulture;
            if (culture.TwoLetterISOLanguageName != "zh") return Language.EN_US;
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
