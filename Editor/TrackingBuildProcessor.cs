using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
#if UNITY_IOS
using UnityEditor.iOS.Xcode;
#endif

namespace Wagenheimer.Tracking.Editor
{
    /// <summary>
    /// Single owner of <c>NSUserTrackingUsageDescription</c>.
    ///
    /// Pre-build: fails a build that declares tracking but cannot produce a valid key (missing
    /// purpose string, missing iOS binding or missing native plugin).
    ///
    /// Post-build (order 1001, after ad SDK processors): writes or removes the key and its
    /// <c>&lt;lang&gt;.lproj/InfoPlist.strings</c> translations, verifies the generated plist and records the
    /// result for <see cref="TrackingChecker"/>.
    /// </summary>
    internal sealed class TrackingBuildProcessor : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        private const string PurposeKey = "NSUserTrackingUsageDescription";

        public int callbackOrder => 1001;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.iOS)
                return;

            var settings = TrackingSettings.Instance;
            var target = NamedBuildTarget.FromBuildTargetGroup(
                BuildPipeline.GetBuildTargetGroup(report.summary.platform));

            bool definePresent = TrackingChecker.HasDefine(
                PlayerSettings.GetScriptingDefineSymbols(target), settings.ScriptingDefine);

            bool declares = TrackingDeclaration.DeclaresTracking(
                settings.Enabled, settings.DeclarationMode, definePresent);

            // Fail before the early return: a profile id that does not exist compiles the target with
            // the wrong defines (no bundle id, no tracking define), which is exactly how an ATT build
            // ships without the permission.
            EnforceCliProfile(settings, definePresent);

            if (!declares)
            {
                Debug.Log(
                    $"[Tracking] This iOS build does not declare tracking ({settings.DeclarationMode}" +
                    (settings.DeclarationMode == TrackingDeclarationMode.ScriptingDefine
                        ? $", define '{settings.ScriptingDefine}' absent"
                        : string.Empty) +
                    "). The purpose string will be " +
                    (settings.RemoveWhenNotDeclared ? "removed." : "kept."));
                return;
            }

            string issue = TrackingChecker.ValidatePurposeString(settings.PurposeString);
            if (issue != null)
                Report($"This iOS build declares tracking but the purpose string is invalid: {issue}", settings);

            var localization = TrackingPurposeReview.Inspect(settings);
            if (localization.HasErrors)
            {
                Report("This iOS build declares tracking but some localized purpose strings cannot be written: " +
                       string.Join(" ", localization.Describe()), settings);
            }
            else if (localization.HasWarnings)
            {
                Debug.LogWarning("[Tracking] Localized purpose strings: " + string.Join(" ", localization.Describe()));
            }

            if (Type.GetType("Unity.Advertisement.IosSupport.ATTrackingStatusBinding, Unity.Advertisement.IosSupport") == null)
            {
                Report(
                    "This iOS build declares tracking but com.unity.ads.ios-support is not installed; the ATT request cannot be made.",
                    settings);
            }

            if (!File.Exists(TrackingPackageInfo.NativePluginPath))
            {
                Report(
                    $"This iOS build declares tracking but the native diagnostics plugin is missing ({TrackingPackageInfo.NativePluginPath}).",
                    settings);
            }

            EnforceMandatoryRequirements(settings);
        }

        /// <summary>
        /// A silent profile mismatch (dashboard id ≠ ProjectBuildConfig id) compiles the right target
        /// with the wrong defines: no bundle id, no tracking define, no ad define. When ATT is
        /// mandatory the build is blocked instead of shipping without the permission.
        /// </summary>
        private static void EnforceCliProfile(TrackingSettings settings, bool definePresent)
        {
            if (!settings.RequireTracking)
                return;

            if (!TrackingBuildProfiles.TryGetCliProfileId(Environment.GetCommandLineArgs(), out string profileId))
                return;

            var config = TrackingBuildProfiles.FindConfig();

            if (!TrackingBuildProfiles.TryFindProfileIndex(
                    config, profileId, out _, out bool profileDeclares, out string define))
            {
                var available = TrackingBuildProfiles.DescribeAvailableIds(config);
                throw new BuildFailedException(
                    $"[Tracking] -buildProfile '{profileId}' não existe no ProjectBuildConfig. " +
                    $"Ids disponíveis: {available}. Corrija o perfil no AppDeployHub ou no repositório.");
            }

            if (profileDeclares && !definePresent)
            {
                throw new BuildFailedException(
                    $"[Tracking] O perfil '{profileId}' deveria aplicar '{define}', mas o define não chegou aos " +
                    "scripting define symbols da build. Verifique o ApplyScriptingDefinesStep e o -defines da CLI.");
            }
        }

        /// <summary>
        /// When the project marks ATT as mandatory (<see cref="TrackingSettings.RequireTracking"/>), a
        /// failing checker item blocks the build instead of shipping a broken declaration or a second
        /// owner of the permission. This is the release gate, so it ignores
        /// <c>failBuildOnInvalidConfiguration</c>.
        /// </summary>
        private static void EnforceMandatoryRequirements(TrackingSettings settings)
        {
            if (!settings.RequireTracking)
                return;

            var failures = TrackingChecker.MandatoryFailures();
            if (failures.Count == 0)
                return;

            var builder = new StringBuilder();
            builder.AppendLine($"[Tracking] Build blocked: ATT is mandatory (requireTracking) and {failures.Count} item(s) fail the checker.");

            foreach (var item in failures)
                builder.AppendLine($"  - {item.Title}: {item.Detail}");

            builder.AppendLine("Run Tools > Wagenheimer > Tracking > Tracking Checker... to see every item and the one-click fixes.");

            throw new BuildFailedException(builder.ToString());
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.iOS)
                return;

            var settings = TrackingSettings.Instance;
            var target = NamedBuildTarget.FromBuildTargetGroup(
                BuildPipeline.GetBuildTargetGroup(report.summary.platform));

            bool definePresent = TrackingChecker.HasDefine(
                PlayerSettings.GetScriptingDefineSymbols(target), settings.ScriptingDefine);

            bool declares = TrackingDeclaration.DeclaresTracking(
                settings.Enabled, settings.DeclarationMode, definePresent);

            bool shouldWrite = TrackingDeclaration.ShouldWritePurposeString(
                settings.Enabled, settings.DeclarationMode, definePresent, settings.WritePurposeString);

            bool shouldRemove = TrackingDeclaration.ShouldRemovePurposeString(
                settings.Enabled, settings.DeclarationMode, definePresent, settings.RemoveWhenNotDeclared);

            string path = report.summary.outputPath;
            bool written = false;
            var localized = new TrackingPurposeLocalization.Outcome();

#if UNITY_IOS
            written = ApplyPurposeString(path, settings, shouldWrite, shouldRemove);
            localized = ApplyLocalizedPurposeStrings(path, settings, shouldWrite && written, shouldRemove);
#else
            Debug.LogWarning(
                "[Tracking] iOS post-process skipped: the Xcode project can only be edited from an iOS build on macOS.");
#endif

            TrackingLastBuild.Save(new TrackingLastBuild
            {
                path = path,
                platform = report.summary.platform.ToString(),
                declaresTracking = declares,
                purposeStringWritten = written,
                localizedLanguages = localized.Written.ToArray(),
                missingLanguages = localized.Missing.Concat(localized.Invalid).ToArray(),
                removedLanguages = localized.Removed.ToArray(),
                timestampUtc = DateTime.UtcNow.ToString("o"),
                unityVersion = Application.unityVersion,
                packageVersion = TrackingPackageInfo.Version
            });
        }

#if UNITY_IOS
        private static bool ApplyPurposeString(
            string path, TrackingSettings settings, bool shouldWrite, bool shouldRemove)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            string plistPath = Path.Combine(path, "Info.plist");
            if (!File.Exists(plistPath))
            {
                Debug.LogWarning($"[Tracking] Info.plist not found at {plistPath}; the purpose string was not applied.");
                return false;
            }

            var plist = new PlistDocument();
            plist.ReadFromFile(plistPath);

            bool hasKey = plist.root.values != null && plist.root.values.ContainsKey(PurposeKey);

            if (shouldWrite)
            {
                string purpose = (settings.PurposeString ?? string.Empty).Trim();
                if (purpose.Length == 0)
                {
                    ReportOnPostBuild(
                        "The build declares tracking but the purpose string is empty; the key was not written.", settings);
                    return false;
                }

                plist.root.SetString(PurposeKey, purpose);
                plist.WriteToFile(plistPath);

                // Read it back: a later processor or a plist write failure must not slip through.
                var written = new PlistDocument();
                written.ReadFromFile(plistPath);

                bool ok = false;
                if (written.root.values != null &&
                    written.root.values.TryGetValue(PurposeKey, out var value) &&
                    value != null)
                {
                    try
                    {
                        ok = value.AsString() == purpose;
                    }
                    catch (Exception)
                    {
                        ok = false;
                    }
                }

                if (!ok)
                {
                    ReportOnPostBuild(
                        "NSUserTrackingUsageDescription could not be verified in the generated Info.plist.", settings);
                    return false;
                }

                Debug.Log($"[Tracking] NSUserTrackingUsageDescription written to Info.plist: \"{purpose}\"");
                return true;
            }

            if (shouldRemove && hasKey)
            {
                plist.root.values.Remove(PurposeKey);
                plist.WriteToFile(plistPath);
                Debug.Log("[Tracking] NSUserTrackingUsageDescription removed: this build does not declare tracking.");
            }

            return false;
        }

        /// <summary>
        /// Writes <c>&lt;lang&gt;.lproj/InfoPlist.strings</c> for every configured language (only once the base
        /// key is in Info.plist), or removes the localized key from a build that does not declare tracking.
        /// </summary>
        private static TrackingPurposeLocalization.Outcome ApplyLocalizedPurposeStrings(
            string path, TrackingSettings settings, bool write, bool remove)
        {
            if (string.IsNullOrEmpty(path) || (!write && !remove))
                return new TrackingPurposeLocalization.Outcome();

            var outcome = TrackingPurposeLocalization.Apply(path, settings.ResolvePurposeStrings(), write, remove);

            if (outcome.Written.Count > 0)
            {
                Debug.Log($"[Tracking] Localized NSUserTrackingUsageDescription written for {outcome.Written.Count} " +
                          $"language(s): {string.Join(", ", outcome.Written)} (<lang>.lproj/InfoPlist.strings, CFBundleLocalizations).");
            }

            if (outcome.Removed.Count > 0)
            {
                Debug.Log($"[Tracking] Localized NSUserTrackingUsageDescription removed from {string.Join(", ", outcome.Removed)}: " +
                          (write ? "localization is off." : "this build does not declare tracking."));
            }

            if (outcome.Stale.Count > 0)
            {
                Debug.LogWarning(
                    $"[Tracking] Localized purpose string not written for {string.Join(", ", outcome.Stale)}: the English " +
                    "text is customized and only the translation of the default text exists. Those players see the " +
                    "English text. Add a translated override per language.");
            }

            var skipped = outcome.Missing.Concat(outcome.Invalid).ToList();
            if (skipped.Count > 0)
            {
                ReportOnPostBuild(
                    $"Localized purpose string not written for {string.Join(", ", skipped)} (missing text or invalid " +
                    ".lproj code). Players with those languages see the English text.", settings);
            }

            return outcome;
        }

        private static void ReportOnPostBuild(string message, TrackingSettings settings)
        {
            if (settings.FailBuildOnInvalidConfiguration)
                throw new BuildFailedException("[Tracking] " + message);

            Debug.LogWarning("[Tracking] " + message);
        }
#endif

        private static void Report(string message, TrackingSettings settings)
        {
            if (settings.FailBuildOnInvalidConfiguration)
                throw new BuildFailedException("[Tracking] " + message);

            Debug.LogWarning("[Tracking] " + message);
        }
    }
}
