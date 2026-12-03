using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Wagenheimer.Tracking
{
    /// <summary>Where the text written for one language comes from.</summary>
    public enum PurposeStringSource
    {
        /// <summary>No text: the language is listed but neither an override nor a built-in exists.</summary>
        Missing = 0,

        /// <summary>The English purpose string of the settings (base language only).</summary>
        Base = 1,

        /// <summary>A translation shipped by the package.</summary>
        BuiltIn = 2,

        /// <summary>A per-language override of the settings.</summary>
        Override = 3,

        /// <summary>
        /// Not written: the English text is customized but this language only has the translation of the
        /// default text (built-in, or an override still equal to it). Players see the English text instead.
        /// </summary>
        Stale = 4
    }

    /// <summary>The resolved purpose string for one language.</summary>
    public readonly struct LocalizedPurposeString
    {
        public LocalizedPurposeString(string language, string text, PurposeStringSource source)
        {
            Language = language;
            Text = text;
            Source = source;
        }

        public string Language { get; }
        public string Text { get; }
        public PurposeStringSource Source { get; }
        public bool IsMissing => string.IsNullOrWhiteSpace(Text);

        /// <summary>Normalizes line endings so the text survives a <c>.strings</c> round trip.</summary>
        public static string Normalize(string text) =>
            (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
    }

    /// <summary>
    /// Built-in translations of <see cref="TrackingSettings.DefaultPurposeString"/>, keyed by the
    /// <c>.lproj</c> folder name iOS uses (<c>pt-BR</c>, <c>zh-Hans</c>...). iOS translates the
    /// buttons of the ATT alert itself; only the purpose text needs <c>InfoPlist.strings</c>.
    ///
    /// These translations describe the default English text. When a project writes its own
    /// purpose string, it must also provide its own translations (overrides in the settings).
    /// </summary>
    public static class TrackingPurposeTranslations
    {
        /// <summary>The development language: its text is the base <c>Info.plist</c> value.</summary>
        public const string BaseLanguage = "en";

        /// <summary>The package's default English purpose string.</summary>
        public const string DefaultEnglish =
            "Your advertising identifier is used to show you ads based on your interests and to measure ad performance.";

        private static readonly Dictionary<string, string> BuiltIn =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["en"] = DefaultEnglish,
                ["pt-BR"] = "Seu identificador de publicidade é usado para mostrar anúncios baseados nos seus interesses e para medir o desempenho dos anúncios.",
                ["pt"] = "O seu identificador de publicidade é utilizado para lhe mostrar anúncios baseados nos seus interesses e para medir o desempenho dos anúncios.",
                ["es"] = "Tu identificador de publicidad se usa para mostrarte anuncios basados en tus intereses y para medir el rendimiento de los anuncios.",
                ["fr"] = "Votre identifiant publicitaire est utilisé pour vous montrer des publicités adaptées à vos centres d'intérêt et pour mesurer leurs performances.",
                ["de"] = "Deine Werbe-ID wird verwendet, um dir Werbung passend zu deinen Interessen zu zeigen und die Leistung der Werbung zu messen.",
                ["it"] = "Il tuo identificatore pubblicitario viene usato per mostrarti annunci in base ai tuoi interessi e per misurare il rendimento degli annunci.",
                ["nl"] = "Je advertentie-ID wordt gebruikt om je advertenties te tonen op basis van je interesses en om de prestaties van advertenties te meten.",
                ["ja"] = "広告識別子は、お客様の興味に合わせた広告を表示し、広告の効果を測定するために使用されます。",
                ["ko"] = "광고 식별자는 관심사에 맞는 광고를 표시하고 광고 성과를 측정하는 데 사용됩니다.",
                ["zh-Hans"] = "您的广告标识符将用于向您展示符合您兴趣的广告，并衡量广告效果。",
                ["zh-Hant"] = "您的廣告識別碼將用於向您顯示符合您興趣的廣告，並衡量廣告成效。",
                ["ru"] = "Ваш рекламный идентификатор используется для показа рекламы с учётом ваших интересов и для оценки эффективности рекламы."
            };

        /// <summary>Languages with a built-in translation, in the order the settings list them by default.</summary>
        public static readonly IReadOnlyList<string> BuiltInLanguages = new[]
        {
            "en", "pt-BR", "pt", "es", "fr", "de", "it", "nl", "ja", "ko", "zh-Hans", "zh-Hant", "ru"
        };

        // iOS localization folder names: ISO 639 language, optional script or region (en, pt-BR, zh-Hans, es-419).
        private static readonly Regex LanguageCodePattern =
            new Regex("^[a-z]{2,3}(-([A-Z][a-z]{3}|[A-Z]{2}|[0-9]{3}))?$", RegexOptions.CultureInvariant);

        /// <summary>The built-in translation for <paramref name="language"/>, or null.</summary>
        public static string Get(string language)
        {
            if (string.IsNullOrWhiteSpace(language))
                return null;

            return BuiltIn.TryGetValue(language.Trim(), out string text) ? text : null;
        }

        /// <summary>True when the package ships a translation for <paramref name="language"/>.</summary>
        public static bool HasBuiltIn(string language) => Get(language) != null;

        /// <summary>
        /// True when <paramref name="language"/> is a valid <c>.lproj</c> name (<c>en</c>, <c>pt-BR</c>,
        /// <c>zh-Hans</c>, <c>es-419</c>). Case matters: iOS matches <c>pt-BR</c>, not <c>pt-br</c>.
        /// </summary>
        public static bool IsValidLanguageCode(string language) =>
            !string.IsNullOrEmpty(language) && LanguageCodePattern.IsMatch(language);

        /// <summary>CJK scripts carry more meaning per character, so length rules are relaxed for them.</summary>
        public static bool IsDenseScript(string language)
        {
            if (string.IsNullOrEmpty(language))
                return false;

            string primary = language.Split('-')[0].ToLowerInvariant();
            return primary == "ja" || primary == "ko" || primary == "zh";
        }
    }
}
