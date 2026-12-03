using System;
using System.Collections.Generic;
using System.Linq;

namespace Wagenheimer.Tracking.Editor
{
    /// <summary>
    /// What the settings would write as localized purpose strings, and what is wrong with it. Shared by
    /// the build processor (blocks or warns), the checker and the inspector, so all three say the same.
    /// </summary>
    internal sealed class TrackingPurposeReview
    {
        /// <summary>Languages that will be written.</summary>
        public readonly List<string> Ready = new List<string>();

        /// <summary>Listed languages with neither an override nor a built-in translation (or an empty one).</summary>
        public readonly List<string> Missing = new List<string>();

        /// <summary>Listed languages whose code is not a valid <c>.lproj</c> name.</summary>
        public readonly List<string> Invalid = new List<string>();

        /// <summary>
        /// Languages left out because the English text is custom and they only have the translation of the
        /// default text. A warning, not an error: those players see the English text, which is still correct.
        /// </summary>
        public readonly List<string> Stale = new List<string>();

        /// <summary>Per-language content problems ("ja: too short...").</summary>
        public readonly List<string> Issues = new List<string>();

        public bool Enabled { get; private set; }
        public bool BaseListed { get; private set; }

        /// <summary>Problems that make a language unusable (it will not be written).</summary>
        public bool HasErrors => Missing.Count > 0 || Invalid.Count > 0;

        public bool HasWarnings => Stale.Count > 0 || Issues.Count > 0 || (Enabled && !BaseListed);

        /// <summary>Every problem, one per line, ready to paste into an issue.</summary>
        public List<string> Describe()
        {
            var lines = new List<string>();
            if (!Enabled)
                return lines;

            if (Missing.Count > 0)
                lines.Add($"No text for {string.Join(", ", Missing)}: add an override or remove the language.");

            if (Invalid.Count > 0)
                lines.Add($"Invalid .lproj code(s) {string.Join(", ", Invalid)}: use iOS names such as pt-BR, zh-Hans, es-419.");

            if (Stale.Count > 0)
                lines.Add($"The English purpose string is customized, but {string.Join(", ", Stale)} only have the translation " +
                          "of the default text, so they are not written and those players see the English text: add a translated override per language.");

            if (!BaseListed)
                lines.Add("en is not in the language list: English players get the base Info.plist text, but en.lproj is not declared.");

            lines.AddRange(Issues);
            return lines;
        }

        /// <summary>Reviews the localized purpose strings of <paramref name="settings"/>.</summary>
        internal static TrackingPurposeReview Inspect(TrackingSettings settings)
        {
            var review = new TrackingPurposeReview { Enabled = settings.LocalizePurposeString };
            if (!review.Enabled)
                return review;

            foreach (var entry in settings.ResolvePurposeStrings())
            {
                if (string.Equals(entry.Language, TrackingPurposeTranslations.BaseLanguage, StringComparison.Ordinal))
                    review.BaseListed = true;

                if (!TrackingPurposeTranslations.IsValidLanguageCode(entry.Language))
                {
                    review.Invalid.Add(entry.Language);
                    continue;
                }

                // Translation of the default text while English is custom: not written (English shows instead).
                if (entry.Source == PurposeStringSource.Stale)
                {
                    review.Stale.Add(entry.Language);
                    continue;
                }

                if (entry.IsMissing)
                {
                    review.Missing.Add(entry.Language);
                    continue;
                }

                review.Ready.Add(entry.Language);

                // The base text is already validated by the "Purpose string" item.
                if (entry.Source == PurposeStringSource.Base)
                    continue;

                string issue = TrackingChecker.ValidatePurposeString(entry.Text, entry.Language);
                if (issue != null)
                    review.Issues.Add($"{entry.Language}: {issue}");
            }

            var languages = settings.PurposeStringLanguages;
            foreach (var entry in settings.PurposeStringOverrides)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.language))
                    continue;

                string code = entry.language.Trim();
                if (!languages.Contains(code, StringComparer.OrdinalIgnoreCase))
                    review.Issues.Add($"{code}: has an override but is not in the language list, so it is not written.");
                else if (string.IsNullOrWhiteSpace(entry.text))
                    review.Issues.Add($"{code}: the override is empty, so the built-in translation (if any) is used.");
            }

            return review;
        }
    }
}
