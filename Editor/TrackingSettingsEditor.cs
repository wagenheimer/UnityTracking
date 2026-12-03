using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Wagenheimer.Tracking.Editor
{
    /// <summary>
    /// Inspector for <see cref="TrackingSettings"/>: keeps the default fields but surfaces the
    /// validation and the checker entry point.
    /// </summary>
    [CustomEditor(typeof(TrackingSettings))]
    internal sealed class TrackingSettingsEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var settings = (TrackingSettings)target;

            EditorGUILayout.HelpBox(
                "Tracking Helper is the single owner of ATT: it requests the permission and writes " +
                "NSUserTrackingUsageDescription. Ad SDKs must wait for TrackingConsent.WaitUntilResolved().",
                MessageType.Info);

            DrawDefaultInspector();

            EditorGUILayout.Space(6);

            bool defineOn = TrackingChecker.HasDefine(
                TrackingChecker.IOSDefines(), settings.ScriptingDefine);
            bool declares = TrackingDeclaration.DeclaresTracking(
                settings.Enabled, settings.DeclarationMode, defineOn);

            string summary = declares
                ? "This configuration declares tracking: the purpose string will be written to the iOS build."
                : "This configuration does not declare tracking: the purpose string will be removed from the iOS build.";

            EditorGUILayout.HelpBox(
                summary + "\n" +
                $"iOS define {settings.ScriptingDefine}: {(defineOn ? "applied" : "not applied")}.",
                declares ? MessageType.Info : MessageType.Warning);

            string purposeIssue = TrackingChecker.ValidatePurposeString(settings.PurposeString);
            if (purposeIssue != null)
            {
                EditorGUILayout.HelpBox(
                    purposeIssue,
                    string.IsNullOrWhiteSpace(settings.PurposeString) ? MessageType.Error : MessageType.Warning);
            }

            DrawLocalization(settings);

            if (settings.RequireTracking)
            {
                EditorGUILayout.HelpBox(
                    "ATT is mandatory in this project (requireTracking). A failing mandatory item blocks the " +
                    "iOS build, and the checker reports FAIL instead of WARN.\n" +
                    "Mandatory items: purpose string, build safety, the project requirements " +
                    "(TrackingRequirements) and the single-owner rules (plist key and ATT request).",
                    MessageType.Info);
            }
            else
            {
                EditorGUILayout.HelpBox(
                    "ATT is advisory in this project. Turn on 'Require Tracking' to block the iOS build " +
                    "while a mandatory item fails.",
                    MessageType.None);
            }

            EditorGUILayout.Space(4);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Open Checker", GUILayout.Height(26)))
                    TrackingCheckerWindow.Open();

                if (GUILayout.Button("Copy Report", GUILayout.Height(26)))
                {
                    EditorGUIUtility.systemCopyBuffer = TrackingChecker.BuildReport(TrackingChecker.Run());
                    Debug.Log("[Tracking] Checker report copied to the clipboard.");
                }
            }
        }

        /// <summary>Summarizes the localized purpose strings and offers to seed editable overrides.</summary>
        private void DrawLocalization(TrackingSettings settings)
        {
            var review = TrackingPurposeReview.Inspect(settings);
            if (!review.Enabled)
            {
                EditorGUILayout.HelpBox(
                    "Localized purpose string is off: every player sees the English text.", MessageType.None);
                return;
            }

            var problems = review.Describe();
            string summary = $"Localized purpose string: {review.Ready.Count} language(s) " +
                             $"({(review.Ready.Count > 0 ? string.Join(", ", review.Ready) : "none")}) written to " +
                             "<lang>.lproj/InfoPlist.strings and CFBundleLocalizations. iOS translates the alert buttons itself.";

            EditorGUILayout.HelpBox(
                problems.Count == 0 ? summary : summary + "\n\n" + string.Join("\n", problems),
                review.HasErrors ? MessageType.Error : review.HasWarnings ? MessageType.Warning : MessageType.Info);

            if (review.Stale.Count == 0 && review.Missing.Count == 0)
                return;

            if (GUILayout.Button("Add overrides for languages without their own text", GUILayout.Height(22)))
                AddMissingOverrides(review);
        }

        /// <summary>
        /// Adds an override per stale or missing language, prefilled with the built-in translation (when one
        /// exists) so the text can be adapted instead of typed from scratch.
        /// </summary>
        private void AddMissingOverrides(TrackingPurposeReview review)
        {
            serializedObject.Update();
            var list = serializedObject.FindProperty("purposeStringOverrides");
            if (list == null)
                return;

            foreach (string language in review.Stale.Concat(review.Missing))
            {
                bool exists = false;
                for (int i = 0; i < list.arraySize; i++)
                {
                    var entry = list.GetArrayElementAtIndex(i).FindPropertyRelative("language");
                    if (entry != null && string.Equals(entry.stringValue?.Trim(), language, System.StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }

                if (exists)
                    continue;

                int index = list.arraySize;
                list.InsertArrayElementAtIndex(index);
                var element = list.GetArrayElementAtIndex(index);
                element.FindPropertyRelative("language").stringValue = language;
                element.FindPropertyRelative("text").stringValue = TrackingPurposeTranslations.Get(language) ?? string.Empty;
            }

            serializedObject.ApplyModifiedProperties();
        }
    }
}
