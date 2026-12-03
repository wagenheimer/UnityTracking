using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Wagenheimer.Tracking.Editor;

namespace Wagenheimer.Tracking.Tests
{
    public sealed class TrackingPurposeLocalizationTests
    {
        private const string Key = "NSUserTrackingUsageDescription";

        [Test]
        public void BuiltInLanguagesAllHaveValidTranslations()
        {
            foreach (string language in TrackingPurposeTranslations.BuiltInLanguages)
            {
                Assert.IsTrue(TrackingPurposeTranslations.IsValidLanguageCode(language), language);
                string text = TrackingPurposeTranslations.Get(language);
                Assert.IsNull(TrackingChecker.ValidatePurposeString(text, language), language);
            }

            foreach (string required in new[] { "en", "pt-BR", "es", "fr", "de", "it", "ja", "ko", "zh-Hans", "zh-Hant", "ru" })
                Assert.IsTrue(TrackingPurposeTranslations.HasBuiltIn(required), required);
        }

        [TestCase("en", true)]
        [TestCase("pt-BR", true)]
        [TestCase("zh-Hans", true)]
        [TestCase("es-419", true)]
        [TestCase("pt-br", false)]
        [TestCase("PT", false)]
        [TestCase("en_US", false)]
        [TestCase("", false)]
        public void ValidatesLprojNames(string code, bool valid)
        {
            Assert.AreEqual(valid, TrackingPurposeTranslations.IsValidLanguageCode(code));
        }

        [Test]
        public void EscapesQuotesBackslashesAndNewlines()
        {
            string text = "Say \"hi\"\\now\nplease";
            string entry = TrackingPurposeLocalization.Entry(text);

            Assert.AreEqual("\"" + Key + "\" = \"Say \\\"hi\\\"\\\\now\\nplease\";", entry);
            Assert.AreEqual(text, TrackingPurposeLocalization.ReadValue(entry));
        }

        [Test]
        public void MergeKeepsOtherKeysAndReplacesOnce()
        {
            string existing = "/* app */\n\"CFBundleDisplayName\" = \"Santa\";\n\"" + Key + "\" = \"old\";\n";

            string merged = TrackingPurposeLocalization.Merge(existing, "new");
            string again = TrackingPurposeLocalization.Merge(merged, "new");

            StringAssert.Contains("CFBundleDisplayName", merged);
            Assert.AreEqual("new", TrackingPurposeLocalization.ReadValue(merged));
            Assert.AreEqual(merged, again);
            Assert.AreEqual(1, again.Split('\n').Count(l => l.Contains(Key)));
        }

        [Test]
        public void MergeAppendsToFileWithoutTrailingNewline()
        {
            string merged = TrackingPurposeLocalization.Merge("\"CFBundleDisplayName\" = \"Santa\";", "text");

            Assert.AreEqual("\"CFBundleDisplayName\" = \"Santa\";\n\"" + Key + "\" = \"text\";\n", merged);
        }

        [Test]
        public void RemoveLeavesOtherKeys()
        {
            string existing = "\"CFBundleDisplayName\" = \"Santa\";\n\"" + Key + "\" = \"a \\\" b\";\n";

            string remaining = TrackingPurposeLocalization.Remove(existing);

            Assert.IsNull(TrackingPurposeLocalization.ReadValue(remaining));
            StringAssert.Contains("CFBundleDisplayName", remaining);
            Assert.IsFalse(TrackingPurposeLocalization.IsEffectivelyEmpty(remaining));
            Assert.IsTrue(TrackingPurposeLocalization.IsEffectivelyEmpty(
                TrackingPurposeLocalization.Remove("/* c */\n\"" + Key + "\" = \"x\";\n")));
        }

        [Test]
        public void ParsesKnownRegions()
        {
            var regions = TrackingPurposeLocalization.ParseKnownRegions(
                "knownRegions = (\n English,\n en,\n \"pt-BR\",\n Base,\n);");

            CollectionAssert.AreEqual(new[] { "English", "en", "pt-BR", "Base" }, regions);
        }

        [Test]
        public void ResolvesOverrideThenBaseThenBuiltIn()
        {
            var settings = TrackingSettings.CreateDefaults();
            try
            {
                SetOverrides(settings, ("pt-BR", "Texto próprio do jogo para o identificador de publicidade."), ("fr", "  "));

                Assert.AreEqual(PurposeStringSource.Base, settings.ResolvePurposeString("en").Source);
                Assert.AreEqual(PurposeStringSource.Override, settings.ResolvePurposeString("pt-BR").Source);
                Assert.AreEqual(PurposeStringSource.BuiltIn, settings.ResolvePurposeString("fr").Source);
                Assert.AreEqual(PurposeStringSource.Missing, settings.ResolvePurposeString("sv").Source);
                Assert.AreEqual(TrackingPurposeTranslations.BuiltInLanguages.Count, settings.ResolvePurposeStrings().Count);
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void CustomEnglishNeverShipsDefaultTranslations()
        {
            var settings = TrackingSettings.CreateDefaults();
            try
            {
                var serialized = new SerializedObject(settings);
                serialized.FindProperty("purposeString").stringValue =
                    "We use your device's advertising identifier to show relevant ads in this game.";
                serialized.ApplyModifiedPropertiesWithoutUndo();
                SetOverrides(settings,
                    ("de", TrackingPurposeTranslations.Get("de")),
                    ("fr", "Nous utilisons l'identifiant publicitaire pour afficher des publicités pertinentes.\r\nMerci."));

                Assert.AreEqual(PurposeStringSource.Stale, settings.ResolvePurposeString("es").Source);
                Assert.IsTrue(settings.ResolvePurposeString("es").IsMissing);
                Assert.AreEqual(PurposeStringSource.Stale, settings.ResolvePurposeString("de").Source);

                var fr = settings.ResolvePurposeString("fr");
                Assert.AreEqual(PurposeStringSource.Override, fr.Source);
                Assert.IsFalse(fr.Text.Contains("\r"));

                var review = TrackingPurposeReview.Inspect(settings);
                CollectionAssert.Contains(review.Stale, "de");
                CollectionAssert.DoesNotContain(review.Ready, "es");
                CollectionAssert.Contains(review.Ready, "fr");
                Assert.IsFalse(review.HasErrors);
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void IgnoresCommentedOutEntries()
        {
            string content = "/* \"" + Key + "\" = \"old\"; */\n// \"" + Key + "\" = \"older\";\n";

            Assert.IsNull(TrackingPurposeLocalization.ReadValue(content));
            Assert.AreEqual("new", TrackingPurposeLocalization.ReadValue(TrackingPurposeLocalization.Merge(content, "new")));
        }

        [Test]
        public void DefaultsReviewClean()
        {
            var settings = TrackingSettings.CreateDefaults();
            try
            {
                var review = TrackingPurposeReview.Inspect(settings);

                Assert.IsTrue(review.Enabled);
                Assert.IsFalse(review.HasErrors, string.Join("\n", review.Describe()));
                Assert.IsFalse(review.HasWarnings, string.Join("\n", review.Describe()));
                Assert.AreEqual(TrackingPurposeTranslations.BuiltInLanguages.Count, review.Ready.Count);
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void FlagsMissingInvalidAndStaleTranslations()
        {
            var settings = TrackingSettings.CreateDefaults();
            try
            {
                var serialized = new SerializedObject(settings);
                serialized.FindProperty("purposeString").stringValue =
                    "We use your device's advertising identifier to show relevant ads in this game.";
                var languages = serialized.FindProperty("purposeStringLanguages");
                languages.ClearArray();
                foreach (string code in new[] { "en", "de", "sv", "pt-br" })
                {
                    languages.InsertArrayElementAtIndex(languages.arraySize);
                    languages.GetArrayElementAtIndex(languages.arraySize - 1).stringValue = code;
                }

                serialized.ApplyModifiedPropertiesWithoutUndo();

                var review = TrackingPurposeReview.Inspect(settings);

                CollectionAssert.AreEqual(new[] { "sv" }, review.Missing);
                CollectionAssert.AreEqual(new[] { "pt-br" }, review.Invalid);
                CollectionAssert.AreEqual(new[] { "de" }, review.Stale);
                Assert.IsTrue(review.HasErrors);
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        private static void SetOverrides(TrackingSettings settings, params (string language, string text)[] entries)
        {
            var serialized = new SerializedObject(settings);
            var list = serialized.FindProperty("purposeStringOverrides");
            list.ClearArray();
            foreach (var (language, text) in entries)
            {
                list.InsertArrayElementAtIndex(list.arraySize);
                var element = list.GetArrayElementAtIndex(list.arraySize - 1);
                element.FindPropertyRelative("language").stringValue = language;
                element.FindPropertyRelative("text").stringValue = text;
            }

            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
