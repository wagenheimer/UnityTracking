using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.PackageManager;
using UnityEngine;

namespace Wagenheimer.Tracking.Editor
{
    internal enum CheckStatus
    {
        Pass,
        Warning,
        Fail,
        Info
    }

    internal sealed class CheckResult
    {
        public string Title = string.Empty;
        public CheckStatus Status = CheckStatus.Info;
        public string Detail = string.Empty;
        public readonly List<string> Facts = new List<string>();
        public string ActionLabel;
        public Action Action;

        /// <summary>
        /// True when the item is a release requirement: a failure blocks the iOS build (pre-build gate)
        /// and makes the CLI exit with an error code.
        /// </summary>
        public bool Mandatory;

        public CheckResult WithFacts(params string[] facts)
        {
            Facts.AddRange(facts);
            return this;
        }
    }

    internal sealed class Section
    {
        public string Title = string.Empty;
        public string Description = string.Empty;
        public readonly List<CheckResult> Items = new List<CheckResult>();

        public int Failures => Items.Count(i => i.Status == CheckStatus.Fail);
        public int Warnings => Items.Count(i => i.Status == CheckStatus.Warning);
        public int Passed => Items.Count(i => i.Status == CheckStatus.Pass);
    }

    /// <summary>
    /// Automated project checker. It validates the settings, the iOS prerequisites, the last build
    /// output and the ad-SDK integration, and produces a copyable report/prompt. The runtime overlay
    /// reuses the same vocabulary (PASS/WARN/FAIL) so editor and device findings match.
    /// </summary>
    internal static class TrackingChecker
    {
        private static BuildVerification manualVerification;

        // ── Public entry points ──────────────────────────────────────────────

        internal static List<Section> Run()
        {
            var settings = FindSettings(out bool settingsExists, out string settingsPath);
            var sections = new List<Section>
            {
                BuildMandatorySection(settings, settingsExists, settingsPath),
                BuildConfigurationSection(settings, settingsExists, settingsPath),
                BuildIosSection(settings),
                BuildLastBuildSection(settings),
                BuildIntegrationSection(settings),
                BuildRuntimeSection(settings)
            };

            return sections;
        }

        /// <summary>
        /// Mandatory failures only. The build processor calls this before an iOS build so a release
        /// cannot ship with a broken ATT declaration or with a second owner of the permission.
        /// </summary>
        internal static List<CheckResult> MandatoryFailures()
        {
            var failures = new List<CheckResult>();

            foreach (var section in Run())
            {
                foreach (var item in section.Items)
                {
                    if (item.Mandatory && item.Status == CheckStatus.Fail)
                        failures.Add(item);
                }
            }

            return failures;
        }

        internal static string BuildReport(List<Section> sections)
        {
            var settings = FindSettings(out bool settingsExists, out _);
            var builder = new StringBuilder(3200);
            builder.AppendLine("===== TRACKING HELPER CHECKER =====");
            builder.AppendLine($"Date: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            builder.AppendLine($"Package: {TrackingPackageInfo.PackageName} {TrackingPackageInfo.Version}");
            builder.AppendLine($"Unity: {Application.unityVersion}");
            builder.AppendLine($"Active target: {EditorUserBuildSettings.activeBuildTarget}");
            builder.AppendLine($"ATT requirement: {(settings.RequireTracking ? "MANDATORY (build is blocked on failures)" : "advisory")}" +
                               (settingsExists ? string.Empty : " — no settings asset, using defaults"));
            builder.AppendLine();

            int pass = 0, warn = 0, fail = 0, mandatoryFail = 0;

            foreach (var section in sections)
            {
                builder.AppendLine($"[{section.Title}]");
                foreach (var item in section.Items)
                {
                    switch (item.Status)
                    {
                        case CheckStatus.Pass: pass++; break;
                        case CheckStatus.Warning: warn++; break;
                        case CheckStatus.Fail:
                            fail++;
                            if (item.Mandatory) mandatoryFail++;
                            break;
                    }

                    string tag = item.Mandatory && item.Status == CheckStatus.Fail ? " [MANDATORY]" : string.Empty;
                    builder.AppendLine($"  [{Label(item.Status)}] {item.Title}: {item.Detail}{tag}");
                    foreach (var fact in item.Facts)
                        builder.AppendLine($"      - {fact}");
                }

                builder.AppendLine();
            }

            builder.AppendLine($"SUMMARY: {pass} pass, {warn} warning(s), {fail} fail(s)" +
                               (mandatoryFail > 0 ? $" — {mandatoryFail} mandatory" : string.Empty));
            return builder.ToString();
        }

        internal static string BuildPrompt(List<Section> sections, CheckResult only = null)
        {
            var settings = FindSettings(out _, out _);
            var builder = new StringBuilder(3600);
            builder.AppendLine("You are a Unity/iOS engineer. Fix the tracking (ATT) configuration below.");
            builder.AppendLine();
            builder.AppendLine("CONTEXT");
            builder.AppendLine($"- Unity: {Application.unityVersion}");
            builder.AppendLine($"- Package: {TrackingPackageInfo.PackageName} {TrackingPackageInfo.Version} ({TrackingPackageInfo.PackagePath})");
            builder.AppendLine($"- Active target: {EditorUserBuildSettings.activeBuildTarget}");
            builder.AppendLine($"- Declaration mode: {settings.DeclarationMode} (define '{settings.ScriptingDefine}').");
            builder.AppendLine($"- Requirement mode: {settings.RequirementMode}.");
            builder.AppendLine($"- Package files: {TrackingPackageInfo.PackagePath}/Runtime/TrackingConsent.cs, " +
                               $"{TrackingPackageInfo.PackagePath}/Runtime/TrackingDiagnostics.cs, " +
                               $"{TrackingPackageInfo.PackagePath}/Editor/TrackingBuildProcessor.cs");
            builder.AppendLine();

            builder.AppendLine("PROBLEMS");
            bool any = false;

            foreach (var section in sections)
            {
                foreach (var item in section.Items)
                {
                    if (only != null && !ReferenceEquals(item, only))
                        continue;

                    if (item.Status != CheckStatus.Fail && item.Status != CheckStatus.Warning)
                        continue;

                    any = true;
                    builder.AppendLine($"- [{Label(item.Status)}] {item.Title}: {item.Detail}");
                    foreach (var fact in item.Facts)
                        builder.AppendLine($"    - {fact}");
                }
            }

            if (!any)
                builder.AppendLine("- none");

            builder.AppendLine();
            builder.AppendLine("FULL CHECKER REPORT");
            builder.AppendLine(BuildReport(sections));
            builder.AppendLine("RESPOND WITH");
            builder.AppendLine("1. Probable cause of each problem.");
            builder.AppendLine("2. Exact patch (file + diff).");
            builder.AppendLine("3. How to validate on device ([Tracking] log/overlay) and in the build (checker).");
            return builder.ToString();
        }

        // ── Sections ─────────────────────────────────────────────────────────

        /// <summary>
        /// Release requirements: the policy switch, the project-supplied requirements (build profiles)
        /// and the single-owner rules. Everything here is mandatory when the settings mark ATT as
        /// required, and blocks the iOS build through <see cref="MandatoryFailures"/>.
        /// </summary>
        private static Section BuildMandatorySection(
            TrackingSettings settings, bool settingsExists, string settingsPath)
        {
            var section = new Section
            {
                Title = "Mandatory",
                Description = settings.RequireTracking
                    ? "ATT is a release requirement: any FAIL here blocks the iOS build and the CI check."
                    : "ATT is advisory in this project (requireTracking off): the findings below are warnings."
            };

            var policy = new CheckResult
            {
                Title = "ATT is mandatory",
                Status = settings.RequireTracking ? CheckStatus.Pass : CheckStatus.Info,
                Detail = settings.RequireTracking
                    ? "requireTracking is on. The checker fails and the pre-build step blocks the iOS build while a mandatory item fails."
                    : "requireTracking is off. Turn it on to fail the checker and block the iOS build when ATT is not configured.",
                Mandatory = settings.RequireTracking
            };

            if (!settings.RequireTracking)
            {
                policy.ActionLabel = settingsExists ? "Open settings" : "Create settings";
                policy.Action = settingsExists ? () => OpenSettingsAsset(settingsPath) : CreateSettingsAsset;
            }

            section.Items.Add(policy);

            if (settings.RequireTracking && !settingsExists)
            {
                section.Items.Add(new CheckResult
                {
                    Title = "Settings asset",
                    Status = CheckStatus.Fail,
                    Detail = "ATT is mandatory but there is no TrackingSettings asset; the package is running on defaults.",
                    Mandatory = true,
                    ActionLabel = "Create",
                    Action = CreateSettingsAsset
                });
            }

            AddRequirementItems(section, settings);
            AddSingleOwnerItems(section, settings);

            return section;
        }

        private static void AddRequirementItems(Section section, TrackingSettings settings)
        {
            bool required = settings.RequireTracking;

            if (!TrackingRequirements.HasProvider)
            {
                section.Items.Add(new CheckResult
                {
                    Title = "Project requirements",
                    Status = required ? CheckStatus.Warning : CheckStatus.Info,
                    Detail = "No provider registered. Call TrackingRequirements.SetProvider(...) from an editor " +
                             "script to validate the build profiles (for example: every iOS profile that ships ads " +
                             "must declare tracking).",
                    Mandatory = false
                });
                return;
            }

            var requirements = TrackingRequirements.Evaluate();

            if (requirements.Count == 0)
            {
                section.Items.Add(new CheckResult
                {
                    Title = "Project requirements",
                    Status = CheckStatus.Info,
                    Detail = "The registered provider returned no requirements (nothing to enforce).",
                    Mandatory = false
                });
                return;
            }

            foreach (var requirement in requirements)
            {
                CheckStatus status = ToCheckStatus(requirement.Status);

                // A provider failure only blocks the build when the project marks ATT as mandatory.
                if (!required && status == CheckStatus.Fail)
                    status = CheckStatus.Warning;

                var item = new CheckResult
                {
                    Title = requirement.Title,
                    Status = status,
                    Detail = requirement.Detail,
                    Mandatory = required && requirement.Status == TrackingRequirementStatus.Fail,
                    ActionLabel = requirement.FixLabel,
                    Action = requirement.Fix
                };

                foreach (var fact in requirement.Facts)
                    item.Facts.Add(fact);

                section.Items.Add(item);
            }
        }

        /// <summary>
        /// Enforces the "two owners" rule: only the tracking package may write the purpose string or
        /// request ATT. Project scripts that do either are reported with file and line.
        /// </summary>
        private static void AddSingleOwnerItems(Section section, TrackingSettings settings)
        {
            bool required = settings.RequireTracking;
            CheckStatus problem = required ? CheckStatus.Fail : CheckStatus.Warning;

            var plistWriters = PlistWriterHits();

            var writerItem = new CheckResult
            {
                Title = "Single owner — Info.plist key",
                Status = plistWriters.Count == 0 ? CheckStatus.Pass : problem,
                Detail = plistWriters.Count == 0
                    ? "Only the tracking package writes NSUserTrackingUsageDescription."
                    : $"{plistWriters.Count} project script line(s) write or mention the key outside the package; " +
                      "the package must be the only writer.",
                Mandatory = required
            };

            if (plistWriters.Count > 0)
            {
                writerItem.ActionLabel = "Open first";
                writerItem.Action = () => OpenHit(plistWriters[0]);
                foreach (var hit in plistWriters.GetRange(0, Math.Min(3, plistWriters.Count)))
                    writerItem.Facts.Add(hit.ToString());
            }

            section.Items.Add(writerItem);

            var requesters = AttRequesterHits();

            var requesterItem = new CheckResult
            {
                Title = "Single owner — ATT request",
                Status = requesters.Count == 0 ? CheckStatus.Pass : problem,
                Detail = requesters.Count == 0
                    ? "No project script requests ATT outside the package."
                    : $"{requesters.Count} project script line(s) request ATT or use ATTrackingManager outside the package.",
                Mandatory = required
            };

            if (requesters.Count > 0)
            {
                requesterItem.ActionLabel = "Open first";
                requesterItem.Action = () => OpenHit(requesters[0]);
                foreach (var hit in requesters.GetRange(0, Math.Min(3, requesters.Count)))
                    requesterItem.Facts.Add(hit.ToString());
            }

            section.Items.Add(requesterItem);
        }

        private static Section BuildConfigurationSection(
            TrackingSettings settings, bool settingsExists, string settingsPath)
        {
            var section = new Section
            {
                Title = "Configuration",
                Description = "Settings asset, declaration rule and build safety."
            };

            if (settingsExists)
            {
                var item = new CheckResult
                {
                    Title = "Settings asset",
                    Status = CheckStatus.Pass,
                    Detail = "Assets/Resources/Wagenheimer/TrackingSettings.asset",
                    ActionLabel = "Select",
                    Action = () => PingSettings(settingsPath)
                };
                section.Items.Add(item);
            }
            else
            {
                section.Items.Add(new CheckResult
                {
                    Title = "Settings asset",
                    Status = CheckStatus.Fail,
                    Detail = "No TrackingSettings asset found. The package falls back to safe defaults without a purpose string path.",
                    ActionLabel = "Create",
                    Action = CreateSettingsAsset
                });
            }

            section.Items.Add(new CheckResult
            {
                Title = "Master switch",
                Status = settings.Enabled ? CheckStatus.Pass : CheckStatus.Info,
                Detail = settings.Enabled
                    ? "Tracking Helper is enabled."
                    : "Disabled: no request and no plist key. Enable it in the settings for tracking builds."
            });

            section.Items.Add(BuildDeclarationItem(settings, settingsPath));

            var legacyDefine = BuildLegacyDefineItem(settings, settingsPath);
            if (legacyDefine != null)
                section.Items.Add(legacyDefine);

            string purposeIssue = ValidatePurposeString(settings.PurposeString);
            CheckStatus purposeStatus;
            if (string.IsNullOrWhiteSpace(settings.PurposeString))
                purposeStatus = CheckStatus.Fail;
            else if (purposeIssue != null)
                purposeStatus = settings.RequireTracking ? CheckStatus.Fail : CheckStatus.Warning;
            else
                purposeStatus = CheckStatus.Pass;

            section.Items.Add(new CheckResult
            {
                Title = "Purpose string",
                Status = purposeStatus,
                Detail = purposeStatus == CheckStatus.Pass
                    ? $"\"{settings.PurposeString}\""
                    : purposeIssue,
                Mandatory = settings.RequireTracking
            }.WithFacts(
                $"Chars: {settings.PurposeString.Length}",
                "Written to NSUserTrackingUsageDescription only for builds that declare tracking."));

            section.Items.Add(BuildLocalizationItem(settings, settingsPath));

            section.Items.Add(new CheckResult
            {
                Title = "Build safety",
                Status = settings.FailBuildOnInvalidConfiguration
                    ? CheckStatus.Pass
                    : settings.RequireTracking ? CheckStatus.Fail : CheckStatus.Warning,
                Detail = settings.FailBuildOnInvalidConfiguration
                    ? "A build that declares tracking without a valid purpose string fails before compiling."
                    : settings.RequireTracking
                        ? "Invalid configurations only log a warning, so a broken ATT build can be shipped even though ATT is mandatory here."
                        : "Invalid configurations only log a warning. A broken ATT build can be shipped.",
                Mandatory = settings.RequireTracking,
                ActionLabel = "Fix",
                Action = () => OpenSettingsAsset(settingsPath)
            });

            var timing = new CheckResult
            {
                Title = "Timing",
                Status = CheckStatus.Pass,
                Detail = $"Delay {Seconds(settings.InitialDelaySeconds)}, timeout {Seconds(settings.TimeoutSeconds)}, " +
                         $"retry {(settings.RetryOnce ? Seconds(settings.RetryDelaySeconds) : "off")}."
            };

            if (settings.InitialDelaySeconds < 0.25f)
            {
                timing.Status = CheckStatus.Warning;
                timing.Detail += " The initial delay is very short; iOS may drop the alert if the window is not active.";
            }
            else if (settings.TimeoutSeconds < 5f)
            {
                timing.Status = CheckStatus.Warning;
                timing.Detail += " The timeout is short; ad SDKs may initialize before the player answers.";
            }

            section.Items.Add(timing);

            section.Items.Add(new CheckResult
            {
                Title = "Overlay scale",
                Status = CheckStatus.Pass,
                Detail = $"Mobile {Number(settings.MobileScale)}x, desktop {Number(settings.DesktopScale)}x " +
                         $"(adjustable in-game with A-/A+)."
            });

            return section;
        }

        /// <summary>
        /// The localized purpose strings: which languages the next tracking build writes to
        /// <c>&lt;lang&gt;.lproj/InfoPlist.strings</c>, and which are missing, invalid or out of date.
        /// </summary>
        private static CheckResult BuildLocalizationItem(TrackingSettings settings, string settingsPath)
        {
            var review = TrackingPurposeReview.Inspect(settings);

            if (!review.Enabled)
            {
                return new CheckResult
                {
                    Title = "Localized purpose string",
                    Status = CheckStatus.Info,
                    Detail = "Off: every player sees the English text. iOS still translates the alert buttons.",
                    ActionLabel = "Open settings",
                    Action = () => OpenSettingsAsset(settingsPath)
                }.WithFacts("Turn on 'Localize Purpose String' to write <lang>.lproj/InfoPlist.strings.");
            }

            var problems = review.Describe();
            CheckStatus status = review.HasErrors
                ? settings.RequireTracking ? CheckStatus.Fail : CheckStatus.Warning
                : review.HasWarnings ? CheckStatus.Warning : CheckStatus.Pass;

            var item = new CheckResult
            {
                Title = "Localized purpose string",
                Status = status,
                Detail = status == CheckStatus.Pass
                    ? $"{review.Ready.Count} language(s): {string.Join(", ", review.Ready)}."
                    : string.Join(" ", problems),
                Mandatory = settings.RequireTracking && review.HasErrors
            };

            if (status != CheckStatus.Pass)
            {
                item.ActionLabel = "Open settings";
                item.Action = () => OpenSettingsAsset(settingsPath);
            }

            return item.WithFacts(
                $"Written: {(review.Ready.Count > 0 ? string.Join(", ", review.Ready) : "(none)")}",
                $"Missing: {(review.Missing.Count > 0 ? string.Join(", ", review.Missing) : "(none)")}",
                $"Invalid: {(review.Invalid.Count > 0 ? string.Join(", ", review.Invalid) : "(none)")}",
                $"Built-in translations available: {string.Join(", ", TrackingPurposeTranslations.BuiltInLanguages)}",
                "Each language is added to CFBundleLocalizations; the App Store lists the binary's localizations, " +
                "so keep only the languages the game ships.");
        }

        private static string Number(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

        private static string Seconds(float value) => Number(value) + "s";

        /// <summary>
        /// Says, in plain words, whether the next iOS build declares tracking and whether that is right
        /// for this project: an app that ships an ad SDK without declaring tracking loses the IDFA.
        /// </summary>
        private static CheckResult BuildDeclarationItem(TrackingSettings settings, string settingsPath)
        {
            string iosDefines = IOSDefines();
            bool definePresent = HasDefine(iosDefines, settings.ScriptingDefine);
            bool declares = TrackingDeclaration.DeclaresTracking(
                settings.Enabled, settings.DeclarationMode, definePresent);
            var adSdks = DetectAdSdks();

            var item = new CheckResult
            {
                Title = "Declaration rule",
                Status = CheckStatus.Pass,
                Detail = TrackingDeclaration.Describe(
                    settings.Enabled, settings.DeclarationMode, settings.ScriptingDefine, definePresent)
            };
            item.WithFacts(
                $"Mode: {settings.DeclarationMode}",
                $"Tracking define: {settings.ScriptingDefine}",
                $"iOS Scripting Define Symbols: {(string.IsNullOrWhiteSpace(iosDefines) ? "(none)" : iosDefines)}",
                $"Ad SDKs detected: {(adSdks.Count == 0 ? "none" : string.Join(", ", adSdks))}");

            if (settings.Enabled &&
                settings.DeclarationMode == TrackingDeclarationMode.ScriptingDefine &&
                !TrackingBuildProfiles.IsActive)
            {
                var profiles = TrackingBuildProfiles.ReadIosProfiles(settings.ScriptingDefine);
                if (profiles.Count > 0)
                    return DescribeProfiles(item, settings, profiles, definePresent, adSdks);
            }

            if (!settings.Enabled || declares)
            {
                item.Status = settings.Enabled ? CheckStatus.Pass : CheckStatus.Info;
                return item;
            }

            string reason = settings.DeclarationMode == TrackingDeclarationMode.ScriptingDefine
                ? $"the define '{settings.ScriptingDefine}' is not in the iOS Scripting Define Symbols"
                : "the declaration mode is Never";
            string consequence = "The iOS build will ship without NSUserTrackingUsageDescription and will never " +
                                 "show the ATT prompt, so ads run without the IDFA (non-personalized, lower revenue).";

            if (TrackingBuildProfiles.IsActive)
            {
                // The build-pipeline profiles own the truth (a Free profile declares tracking, a Full one
                // does not), so the active-target define alone says nothing about the shipped builds.
                item.Status = CheckStatus.Info;
                item.Detail = $"The current iOS target does not declare tracking ({reason}). " +
                              "Each build profile applies its own defines; the project requirements above check every profile.";
                return item;
            }

            if (settings.RequireTracking || adSdks.Count > 0)
            {
                item.Status = settings.RequireTracking ? CheckStatus.Fail : CheckStatus.Warning;
                item.Mandatory = settings.RequireTracking;
                item.Detail = (settings.RequireTracking
                                  ? "ATT is mandatory for this project, but the next iOS build does not declare tracking: "
                                  : $"{string.Join(", ", adSdks)} found, but the next iOS build does not declare tracking: ") +
                              reason + ". " + consequence +
                              (settings.RequireTracking ? string.Empty : " Ignore this if the iOS build shows no ads.");

                if (settings.DeclarationMode == TrackingDeclarationMode.ScriptingDefine)
                {
                    item.ActionLabel = "Apply define to iOS";
                    item.Action = () => ApplyIosScriptingDefine();
                }
                else
                {
                    item.ActionLabel = "Open settings";
                    item.Action = () => OpenSettingsAsset(settingsPath);
                }

                return item;
            }

            item.Status = CheckStatus.Info;
            item.Detail = $"The next iOS build does not declare tracking ({reason}). That is correct here: " +
                          "no ad SDK was detected, so no ATT prompt and no NSUserTrackingUsageDescription are needed.";
            return item;
        }

        /// <summary>
        /// With build-pipeline iOS profiles, each build gets the PlayerSettings defines plus its profile's own
        /// (a <c>!DEFINE</c> entry removes one). A define left in PlayerSettings therefore reaches the paid
        /// build too, which ships no ads and must not carry the ATT purpose string. The right place is the
        /// profile of every free (ad-supported) build.
        /// </summary>
        private static CheckResult DescribeProfiles(
            CheckResult item, TrackingSettings settings, List<TrackingBuildProfiles.IosProfile> profiles,
            bool inPlayerSettings, List<string> adSdks)
        {
            string define = settings.ScriptingDefine;
            var declaring = profiles.Where(p => p.EffectiveDeclares(inPlayerSettings)).ToList();
            var paidDeclaring = declaring.Where(p => p.IsFullGame).ToList();
            var free = profiles.Where(p => !p.IsFullGame).ToList();
            var freeMissing = free.Where(p => !p.EffectiveDeclares(inPlayerSettings)).ToList();

            item.Facts.AddRange(profiles.Select(p =>
                $"Profile {p.Name} ({(p.IsFullGame ? "paid" : "free")}): " +
                (p.EffectiveDeclares(inPlayerSettings)
                    ? (p.Declares ? "declares (profile define)" : "declares (inherited from PlayerSettings)")
                    : "does not declare")));

            if (paidDeclaring.Count > 0 || (inPlayerSettings && free.Count > 0))
            {
                item.Status = CheckStatus.Warning;
                item.Detail = paidDeclaring.Count > 0
                    ? $"'{define}' is in the iOS PlayerSettings, so every iOS build declares tracking, including the paid " +
                      $"{string.Join(", ", paidDeclaring.Select(p => p.Name))} (no ads: it would show the ATT prompt for nothing " +
                      "and App Review may ask why). Declare it only in the free profiles."
                    : $"'{define}' is in the iOS PlayerSettings instead of the free profiles. It works today, but a paid " +
                      "profile added later would inherit it. Move it to the free profiles.";
                item.ActionLabel = free.Count > 0
                    ? "Move to " + string.Join(", ", free.Select(p => p.Name))
                    : "Remove from iOS PlayerSettings";
                item.Action = () => MoveDefineToProfiles(define, free);
                return item;
            }

            if (declaring.Count > 0)
            {
                item.Status = freeMissing.Count > 0 && adSdks.Count > 0 ? CheckStatus.Warning : CheckStatus.Pass;
                item.Detail = $"Declared by {string.Join(", ", declaring.Select(p => p.Name))}; the paid builds stay without ATT." +
                              (item.Status == CheckStatus.Warning
                                  ? $" {string.Join(", ", freeMissing.Select(p => p.Name))} is free too and does not declare it."
                                  : string.Empty);
                if (item.Status == CheckStatus.Warning)
                {
                    item.ActionLabel = "Add to " + string.Join(", ", freeMissing.Select(p => p.Name));
                    item.Action = () => MoveDefineToProfiles(define, freeMissing);
                }

                return item;
            }

            if (!settings.RequireTracking && adSdks.Count == 0)
            {
                item.Status = CheckStatus.Info;
                item.Detail = "No iOS profile declares tracking. That is correct here: no ad SDK was detected.";
                return item;
            }

            var targets = free.Count > 0 ? free : profiles;
            item.Status = settings.RequireTracking ? CheckStatus.Fail : CheckStatus.Warning;
            item.Mandatory = settings.RequireTracking;
            item.Detail = (adSdks.Count > 0 ? $"{string.Join(", ", adSdks)} found, but" : "ATT is mandatory, but") +
                          " no iOS profile declares tracking: the free build ships without NSUserTrackingUsageDescription " +
                          "and never shows the ATT prompt (ads without the IDFA, lower revenue).";
            item.ActionLabel = "Add to " + string.Join(", ", targets.Select(p => p.Name));
            item.Action = () => MoveDefineToProfiles(define, targets);
            return item;
        }

        /// <summary>Takes the define out of the iOS PlayerSettings and adds it to the given profiles.</summary>
        private static void MoveDefineToProfiles(string define, List<TrackingBuildProfiles.IosProfile> profiles)
        {
            RemoveDefineFromTarget(NamedBuildTarget.iOS, define);
            foreach (var profile in profiles)
                TrackingBuildProfiles.AddDefineToProfile(profile.Index, define);

            Debug.Log($"[Tracking] '{define}' now comes from the profile(s) " +
                      $"{string.Join(", ", profiles.Select(p => p.Name))}, not from the iOS PlayerSettings.");
        }

        private static void RemoveDefineFromTarget(NamedBuildTarget target, string define)
        {
            try
            {
                string current = PlayerSettings.GetScriptingDefineSymbols(target);
                if (!HasDefine(current, define))
                    return;

                var kept = current.Split(';')
                    .Select(d => d.Trim())
                    .Where(d => d.Length > 0 && !string.Equals(d, define, StringComparison.Ordinal))
                    .ToArray();
                PlayerSettings.SetScriptingDefineSymbols(target, kept);
            }
            catch (Exception)
            {
                // Target module not installed: nothing to remove.
            }
        }

        /// <summary>
        /// Settings created before 0.7 carry the old default define, named after another game. When no
        /// target, build profile or script uses it, renaming costs nothing and removes the confusion.
        /// </summary>
        private static CheckResult BuildLegacyDefineItem(TrackingSettings settings, string settingsPath)
        {
            if (string.IsNullOrEmpty(settingsPath) ||
                !string.Equals(settings.ScriptingDefine, TrackingSettings.LegacyDefaultDefine, StringComparison.Ordinal))
            {
                return null;
            }

            // A script that tests the old name (#if FTDOTD_TRACKING) would silently change behaviour.
            if (GetProjectScan().DefineMentions.Contains(settings.ScriptingDefine))
            {
                return new CheckResult
                {
                    Title = "Tracking define name",
                    Status = CheckStatus.Info,
                    Detail = $"'{TrackingSettings.LegacyDefaultDefine}' is the old package default. Project scripts test it " +
                             "with #if, so it stays as is. Rename those scripts first to switch to " +
                             $"'{TrackingSettings.DefaultDefine}'."
                };
            }

            var places = DefineLocations(settings.ScriptingDefine);
            return new CheckResult
            {
                Title = "Tracking define name",
                Status = CheckStatus.Warning,
                Detail = $"'{TrackingSettings.LegacyDefaultDefine}' is the old package default, named after another game. " +
                         $"Rename it to '{TrackingSettings.DefaultDefine}'. The fix renames it in TrackingSettings" +
                         (places.Count > 0 ? " and in " + string.Join(", ", places) : string.Empty) +
                         "; no script tests it, so nothing else changes.",
                ActionLabel = $"Rename to {TrackingSettings.DefaultDefine}",
                Action = () => RenameDefineEverywhere(settingsPath, settings.ScriptingDefine, TrackingSettings.DefaultDefine)
            };
        }

        /// <summary>Where the define is applied today: player targets and build-pipeline profiles.</summary>
        private static List<string> DefineLocations(string define)
        {
            var places = new List<string>();
            foreach (var target in DefineTargets)
            {
                try
                {
                    if (HasDefine(PlayerSettings.GetScriptingDefineSymbols(target), define))
                        places.Add((target == NamedBuildTarget.iOS ? "iOS" : target.TargetName) + " PlayerSettings");
                }
                catch (Exception)
                {
                    // Target module not installed.
                }
            }

            places.AddRange(TrackingBuildProfiles.ReadIosProfiles(define)
                .Where(p => p.Declares || p.Removes)
                .Select(p => "profile " + p.Name));
            return places;
        }

        private static void RenameDefineEverywhere(string settingsPath, string from, string to)
        {
            foreach (var target in DefineTargets)
            {
                try
                {
                    string current = PlayerSettings.GetScriptingDefineSymbols(target);
                    if (!HasDefine(current, from))
                        continue;

                    var renamed = current.Split(';')
                        .Select(d => d.Trim())
                        .Where(d => d.Length > 0)
                        .Select(d => string.Equals(d, from, StringComparison.Ordinal) ? to : d)
                        .Distinct(StringComparer.Ordinal)
                        .ToArray();
                    PlayerSettings.SetScriptingDefineSymbols(target, renamed);
                }
                catch (Exception)
                {
                    // Target module not installed: it cannot carry the define either.
                }
            }

            int profiles = TrackingBuildProfiles.RenameDefineInProfiles(from, to);
            RenameScriptingDefine(settingsPath, to);
            if (profiles > 0)
                Debug.Log($"[Tracking] '{from}' renamed to '{to}' in {profiles} build profile define(s).");
        }

        private static readonly NamedBuildTarget[] DefineTargets =
        {
            NamedBuildTarget.iOS, NamedBuildTarget.Android, NamedBuildTarget.Standalone,
            NamedBuildTarget.WebGL, NamedBuildTarget.Server
        };

        private static void RenameScriptingDefine(string settingsPath, string newDefine)
        {
            var asset = AssetDatabase.LoadAssetAtPath<TrackingSettings>(settingsPath);
            if (asset == null)
                return;

            var serialized = new SerializedObject(asset);
            serialized.FindProperty("scriptingDefine").stringValue = newDefine;
            serialized.ApplyModifiedProperties();
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Tracking] Tracking define renamed to '{newDefine}' in {settingsPath}.");
        }

        private static readonly (string Name, string Package, string Type)[] KnownAdSdks =
        {
            ("Unity Ads", "com.unity.ads", "UnityEngine.Advertisements.Advertisement"),
            ("LevelPlay", "com.unity.services.levelplay", "Unity.Services.LevelPlay.LevelPlay"),
            ("ironSource", null, "IronSource"),
            ("Google AdMob", "com.google.ads.mobile", "GoogleMobileAds.Api.MobileAds"),
            ("AppLovin MAX", "com.applovin.mediation.ads", "MaxSdk"),
            ("LevelPlay Helper", "com.wagenheimer.levelplayhelper", null)
        };

        /// <summary>Ad SDKs in the project, found by UPM package name or by their public entry type.</summary>
        internal static List<string> DetectAdSdks()
        {
            var packages = new HashSet<string>(
                UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages().Select(p => p.name));
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            var found = new List<string>();

            foreach (var sdk in KnownAdSdks)
            {
                bool hasPackage = sdk.Package != null && packages.Contains(sdk.Package);
                bool hasType = sdk.Type != null && assemblies.Any(a => HasType(a, sdk.Type));
                if (hasPackage || hasType)
                    found.Add(sdk.Name);
            }

            return found;
        }

        private static bool HasType(System.Reflection.Assembly assembly, string typeName)
        {
            try
            {
                return assembly.GetType(typeName, false) != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static Section BuildIosSection(TrackingSettings settings)
        {
            var section = new Section
            {
                Title = "iOS readiness",
                Description = "Native ATT support and the minimum OS version."
            };

            bool iosSupport = Type.GetType(
                "Unity.Advertisement.IosSupport.ATTrackingStatusBinding, Unity.Advertisement.IosSupport") != null;

            section.Items.Add(new CheckResult
            {
                Title = "iOS support binding",
                Status = iosSupport ? CheckStatus.Pass : CheckStatus.Fail,
                Detail = iosSupport
                    ? "com.unity.ads.ios-support is installed (ATTrackingStatusBinding found)."
                    : "com.unity.ads.ios-support is missing; the package cannot request ATT."
            });

            bool plugin = File.Exists(TrackingPackageInfo.NativePluginPath);
            section.Items.Add(new CheckResult
            {
                Title = "Native plugin",
                Status = plugin ? CheckStatus.Pass : CheckStatus.Fail,
                Detail = plugin
                    ? "WagenheimerTracking.mm is present."
                    : "WagenheimerTracking.mm is missing from the package.",
            }.WithFacts(TrackingPackageInfo.NativePluginPath));

            string targetVersion = PlayerSettings.iOS.targetOSVersionString;
            bool parsed = Version.TryParse(targetVersion, out var version);
            bool supported = parsed && version >= new Version(14, 0);

            section.Items.Add(new CheckResult
            {
                Title = "Minimum iOS version",
                Status = supported ? CheckStatus.Pass : CheckStatus.Warning,
                Detail = supported
                    ? $"iOS {targetVersion} (ATT requires 14.5+ at runtime)."
                    : $"iOS {targetVersion} is below 14.0; ATT is unavailable on those devices.",
                ActionLabel = "Player Settings",
                Action = () => SettingsService.OpenProjectSettings("Project/Player")
            });

            bool declare = TrackingDeclaration.DeclaresTracking(
                settings.Enabled, settings.DeclarationMode, HasDefine(IOSDefines(), settings.ScriptingDefine));

            string notDeclared = settings.RemoveWhenNotDeclared
                ? "This build does not declare tracking, so the build processor removes NSUserTrackingUsageDescription " +
                  "and the app never asks for ATT."
                : "This build does not declare tracking. The build processor leaves NSUserTrackingUsageDescription " +
                  "as it is (removeWhenNotDeclared is off) and the app never asks for ATT.";

            section.Items.Add(new CheckResult
            {
                Title = "Info.plist key",
                Status = declare ? CheckStatus.Pass : CheckStatus.Info,
                Detail = declare
                    ? "The build processor writes NSUserTrackingUsageDescription with the configured purpose string."
                    : notDeclared + " The 'Declaration rule' item says whether that is right for this project."
            });

            return section;
        }

        private static Section BuildLastBuildSection(TrackingSettings settings)
        {
            var section = new Section
            {
                Title = "Last build",
                Description = "Verifies the generated Info.plist and the Xcode project."
            };

            var verification = manualVerification;
            if (verification == null)
            {
                var last = TrackingLastBuild.Load();
                if (last != null && !string.IsNullOrEmpty(last.path))
                    verification = VerifyBuild(last.path, last.declaresTracking);
            }

            if (verification == null)
            {
                section.Items.Add(new CheckResult
                {
                    Title = "Build verification",
                    Status = CheckStatus.Info,
                    Detail = "No iOS build verified yet. Build once, or point the checker at an existing Xcode project folder.",
                    ActionLabel = "Verify folder...",
                    Action = VerifyFolder
                });
                return section;
            }

            var item = new CheckResult
            {
                Title = "Info.plist purpose string",
                Status = verification.PlistKeyPresent == verification.ExpectedDeclares
                    ? CheckStatus.Pass
                    : CheckStatus.Fail,
                Detail = verification.PlistKeyPresent
                    ? "NSUserTrackingUsageDescription is present."
                    : "NSUserTrackingUsageDescription is absent."
            };
            item.WithFacts(
                $"Folder: {verification.Path}",
                $"Expected declaring tracking: {verification.ExpectedDeclares}",
                $"Purpose string: {(string.IsNullOrEmpty(verification.PurposeString) ? "(none)" : verification.PurposeString)}");

            if (verification.PlistKeyPresent != verification.ExpectedDeclares)
            {
                item.ActionLabel = "Re-verify";
                item.Action = VerifyFolder;
            }

            section.Items.Add(item);

            section.Items.Add(BuildLocalizedBuildItem(settings, verification, TrackingLastBuild.Load()));

            section.Items.Add(new CheckResult
            {
                Title = "AppTrackingTransparency.framework",
                Status = verification.FrameworkLinked ? CheckStatus.Pass : CheckStatus.Warning,
                Detail = verification.FrameworkLinked
                    ? "Linked (or weak-linked) in the generated Xcode project."
                    : "Not found in project.pbxproj. The runtime probe still dlopens it, but review the Xcode project.",
                ActionLabel = "Verify folder...",
                Action = VerifyFolder
            });

            bool declareNow = TrackingDeclaration.DeclaresTracking(
                settings.Enabled, settings.DeclarationMode, HasDefine(IOSDefines(), settings.ScriptingDefine));

            if (verification.ExpectedDeclares != declareNow)
            {
                section.Items.Add(new CheckResult
                {
                    Title = "Settings changed since the build",
                    Status = CheckStatus.Info,
                    Detail = $"The verified build declared tracking={verification.ExpectedDeclares}; the current settings would produce {declareNow}. Rebuild to validate."
                });
            }

            return section;
        }

        /// <summary>
        /// Compares the <c>.lproj</c> files found in the verified build with what the build declared: every
        /// configured language for a tracking build, none for a build that does not declare tracking.
        /// </summary>
        private static CheckResult BuildLocalizedBuildItem(
            TrackingSettings settings, BuildVerification verification, TrackingLastBuild last)
        {
            var found = verification.LocalizedLanguages;
            bool sameBuild = last != null && string.Equals(last.path, verification.Path, StringComparison.Ordinal);

            // Expected languages: what the build processor reported for this folder, else what the settings say now.
            var expected = sameBuild && last.localizedLanguages != null && last.localizedLanguages.Length > 0
                ? last.localizedLanguages.ToList()
                : TrackingPurposeReview.Inspect(settings).Ready;

            var item = new CheckResult { Title = "Localized purpose strings (InfoPlist.strings)" };

            if (!verification.ExpectedDeclares)
            {
                item.Status = found.Count == 0 ? CheckStatus.Pass : CheckStatus.Fail;
                item.Detail = found.Count == 0
                    ? "No .lproj/InfoPlist.strings holds the purpose key, as expected for a build without tracking."
                    : $"This build does not declare tracking, but {string.Join(", ", found)} still hold NSUserTrackingUsageDescription.";
            }
            else if (!settings.LocalizePurposeString && found.Count == 0)
            {
                item.Status = CheckStatus.Info;
                item.Detail = "Localization is off: only the English base text is in the build.";
            }
            else
            {
                var absent = expected.Where(l => !found.Contains(l)).ToList();
                item.Status = absent.Count == 0 && found.Count > 0 ? CheckStatus.Pass : CheckStatus.Warning;
                item.Detail = absent.Count == 0 && found.Count > 0
                    ? $"{found.Count} language(s) in the build: {string.Join(", ", found)}."
                    : found.Count == 0
                        ? "No <lang>.lproj/InfoPlist.strings with the purpose key: players see the English text. " +
                          "Rebuild for iOS (the files are written by the post-build step on an iOS build)."
                        : $"Missing from the build: {string.Join(", ", absent)}. Rebuild for iOS.";
            }

            item.WithFacts(
                $"Found in build: {(found.Count > 0 ? string.Join(", ", found) : "(none)")}",
                $"Expected: {(verification.ExpectedDeclares && expected.Count > 0 ? string.Join(", ", expected) : "(none)")}");

            if (sameBuild && last.missingLanguages != null && last.missingLanguages.Length > 0)
                item.WithFacts($"Skipped by the last build (no valid text): {string.Join(", ", last.missingLanguages)}");

            if (item.Status != CheckStatus.Pass)
            {
                item.ActionLabel = "Re-verify";
                item.Action = VerifyFolder;
            }

            return item;
        }

        private static Section BuildIntegrationSection(TrackingSettings settings)
        {
            var section = new Section
            {
                Title = "Integration",
                Description = "Ad SDKs in the project and whether they wait for the ATT answer."
            };

            var adSdks = DetectAdSdks();
            section.Items.Add(new CheckResult
            {
                Title = "Ad SDKs",
                Status = CheckStatus.Info,
                Detail = adSdks.Count == 0
                    ? "No ad SDK detected (Unity Ads, LevelPlay/ironSource, AdMob, AppLovin MAX). ATT is only needed when the app shows ads or shares data for tracking."
                    : $"Detected: {string.Join(", ", adSdks)}. Every ad SDK must start only after the ATT answer, or it reads an empty IDFA."
            });

            section.Items.Add(BuildAdInitGateItem(settings, adSdks.Count > 0));

            var package = UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages()
                .FirstOrDefault(p => p.name == "com.wagenheimer.levelplayhelper");

            if (package == null)
                return section;

            bool found = TryFindLevelPlayRequest(out bool requestOn, out string prefabPath);

            if (!found)
            {
                section.Items.Add(new CheckResult
                {
                    Title = "LevelPlay Helper",
                    Status = CheckStatus.Info,
                    Detail = $"Installed ({package.version}), but no LevelPlayHelper prefab was found. Nothing to disable."
                });
                return section;
            }

            section.Items.Add(new CheckResult
            {
                Title = "LevelPlay ATT request",
                Status = requestOn
                    ? settings.RequireTracking ? CheckStatus.Fail : CheckStatus.Warning
                    : CheckStatus.Pass,
                Detail = requestOn
                    ? "The helper is still configured to request ATT — two owners request the same permission and the second request is a no-op (or an unexpected prompt)."
                    : "The helper's own ATT request is disabled; this package is the single owner.",
                Mandatory = settings.RequireTracking,
                ActionLabel = requestOn ? "Disable on prefab" : null,
                Action = requestOn ? () => DisableLevelPlayRequest(prefabPath) : null
            }.WithFacts(prefabPath));

            return section;
        }

        private const string ConsentGateSnippet =
            "yield return Wagenheimer.Tracking.TrackingConsent.WaitUntilResolved(); // before the ad SDK Initialize";

        /// <summary>
        /// Ad SDKs read the IDFA when they initialize. A project script that starts one without going
        /// through <c>TrackingConsent</c> initializes before the player answers the ATT alert.
        /// </summary>
        private static CheckResult BuildAdInitGateItem(TrackingSettings settings, bool hasAdSdk)
        {
            var scan = GetProjectScan();
            var ungated = scan.AdInitCalls.Where(hit => !scan.ConsentGateFiles.Contains(hit.Path)).ToList();

            var item = new CheckResult { Title = "Ad init waits for ATT" };

            if (scan.AdInitCalls.Count == 0)
            {
                item.Status = CheckStatus.Info;
                item.Detail = hasAdSdk
                    ? "No ad SDK Initialize call in the project scripts (it may live in a package). " +
                      "Make sure that code waits for TrackingConsent before initializing."
                    : "No ad SDK Initialize call in the project scripts.";
                return item.WithFacts(ConsentGateSnippet);
            }

            if (ungated.Count == 0)
            {
                item.Status = CheckStatus.Pass;
                item.Detail = $"{scan.AdInitCalls.Count} ad SDK Initialize call(s), all in scripts that use TrackingConsent.";
                foreach (var hit in scan.AdInitCalls.Take(3))
                    item.Facts.Add(hit.ToString());
                return item;
            }

            item.Status = settings.Enabled ? CheckStatus.Warning : CheckStatus.Info;
            item.Detail = $"{ungated.Count} ad SDK Initialize call(s) in scripts that never reference TrackingConsent. " +
                          "The SDK starts before the player answers the ATT alert, so the first session runs without " +
                          "the IDFA. Wait for TrackingConsent.WaitUntilResolved() before calling it.";
            item.ActionLabel = "Open first";
            item.Action = () => OpenHit(ungated[0]);
            foreach (var hit in ungated.Take(3))
                item.Facts.Add(hit.ToString());
            item.Facts.Add("Fix: " + ConsentGateSnippet);
            return item;
        }

        private static Section BuildRuntimeSection(TrackingSettings settings)
        {
            var section = new Section
            {
                Title = "Runtime",
                Description = "How to validate on device."
            };

            section.Items.Add(new CheckResult
            {
                Title = "Consent gate",
                Status = settings.Enabled ? CheckStatus.Pass : CheckStatus.Info,
                Detail = settings.Enabled
                    ? "TrackingConsent.WaitUntilResolved() completes once the ATT answer is known. It only protects " +
                      "the ad SDKs whose initialization waits for it (see 'Ad init waits for ATT')."
                    : "The master switch is off; the gate resolves immediately."
            });

            section.Items.Add(new CheckResult
            {
                Title = "Debug overlay",
                Status = settings.ShowInReleaseBuilds ? CheckStatus.Warning : CheckStatus.Pass,
                Detail = settings.ShowInReleaseBuilds
                    ? "The overlay is enabled in release builds. Disable showInReleaseBuilds before shipping."
                    : "Available in the editor and development builds (F9 / TRACK DBG)."
            });

            section.Items.Add(new CheckResult
            {
                Title = "Device test",
                Status = CheckStatus.Info,
                Detail = "Install on a device, answer the alert, press 'Request ATT again' (no second alert is expected), " +
                         "use 'Open app settings' to change the permission and reinstall to reset the prompt."
            });

            section.Items.Add(new CheckResult
            {
                Title = "Documentation",
                Status = CheckStatus.Info,
                Detail = "Full guide: README.md in the package.",
                ActionLabel = "Open",
                Action = TrackingPackageInfo.OpenDocumentation
            });

            return section;
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private static CheckStatus ToCheckStatus(TrackingRequirementStatus status) => status switch
        {
            TrackingRequirementStatus.Pass => CheckStatus.Pass,
            TrackingRequirementStatus.Warning => CheckStatus.Warning,
            TrackingRequirementStatus.Fail => CheckStatus.Fail,
            _ => CheckStatus.Info
        };

        private static readonly Regex AttRequestPattern = new Regex(
            @"\bRequestAuthorizationTracking\s*\(|\bRequestTrackingAuthorization\s*\(|\bATTrackingManager\b|\bATTrackingStatusBinding\b",
            RegexOptions.Compiled);

        private static bool IsAttRequestLine(string line) =>
            !string.IsNullOrEmpty(line) && AttRequestPattern.IsMatch(line);

        private sealed class ScriptHit
        {
            public ScriptHit(string path, int line, string text)
            {
                Path = path;
                Line = line;
                Text = text;
            }

            public string Path { get; }
            public int Line { get; }
            public string Text { get; }

            public override string ToString() => $"{Path}:{Line} — {Text}";
        }

        private static readonly Regex AdInitPattern = new Regex(
            @"\bAdvertisement\.Initialize\s*\(|\bLevelPlay\.Init\s*\(|\bIronSource\.Agent\.init\s*\(|" +
            @"\bMobileAds\.Initialize\s*\(|\bMaxSdk\.InitializeSdk\s*\(",
            RegexOptions.Compiled);

        private static readonly Regex DefineDirectivePattern = new Regex(
            @"^#\s*(?:if|elif)\b(.*)$", RegexOptions.Compiled);

        private static readonly Regex IdentifierPattern = new Regex(@"[A-Za-z_][A-Za-z0-9_]*", RegexOptions.Compiled);

        private sealed class ProjectScan
        {
            public readonly List<ScriptHit> PlistWriters = new List<ScriptHit>();
            public readonly List<ScriptHit> AttRequesters = new List<ScriptHit>();

            /// <summary>Project lines that start an ad SDK (Initialize/Init calls).</summary>
            public readonly List<ScriptHit> AdInitCalls = new List<ScriptHit>();

            /// <summary>Project scripts that reference TrackingConsent (the consent gate).</summary>
            public readonly HashSet<string> ConsentGateFiles = new HashSet<string>(StringComparer.Ordinal);

            /// <summary>Symbols used in #if/#elif directives of project scripts.</summary>
            public readonly HashSet<string> DefineMentions = new HashSet<string>(StringComparer.Ordinal);

            public double Timestamp;
        }

        private const double ScanCacheSeconds = 10d;
        private static ProjectScan scanCache;

        /// <summary>
        /// Scans the project's own scripts (not packages, not Library) so the checker can prove that the
        /// package is the only owner of the plist key and of the ATT request. Cached for a minute because
        /// some projects carry thousands of scripts.
        /// </summary>
        private static ProjectScan GetProjectScan()
        {
            if (scanCache != null &&
                EditorApplication.timeSinceStartup - scanCache.Timestamp < ScanCacheSeconds)
            {
                return scanCache;
            }

            var scan = new ProjectScan();
            string assetsRoot = Application.dataPath;
            string projectRoot = Directory.GetParent(assetsRoot)?.FullName ?? assetsRoot;

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(assetsRoot, "*.cs", SearchOption.AllDirectories);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Tracking] Could not scan the project scripts: {exception.Message}");
                scan.Timestamp = EditorApplication.timeSinceStartup;
                scanCache = scan;
                return scan;
            }

            foreach (string file in files)
            {
                if (IsInsidePackage(file))
                    continue;

                string assetPath;
                try
                {
                    assetPath = file.Substring(projectRoot.Length).TrimStart('\\', '/').Replace('\\', '/');
                }
                catch (Exception)
                {
                    assetPath = file;
                }

                try
                {
                    int lineNumber = 0;
                    foreach (string rawLine in File.ReadLines(file))
                    {
                        lineNumber++;

                        string line = rawLine.TrimStart();
                        if (line.Length == 0)
                            continue;

                        // Skip comments: the rule is about code that writes/requests, and the project's
                        // own documentation about the key must not be reported as a second owner.
                        if (line.StartsWith("//", StringComparison.Ordinal) ||
                            line.StartsWith("*", StringComparison.Ordinal) ||
                            line.StartsWith("/*", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        if (line.IndexOf("NSUserTrackingUsageDescription", StringComparison.Ordinal) >= 0)
                            scan.PlistWriters.Add(new ScriptHit(assetPath, lineNumber, line.Trim()));

                        if (IsAttRequestLine(line))
                            scan.AttRequesters.Add(new ScriptHit(assetPath, lineNumber, line.Trim()));

                        if (AdInitPattern.IsMatch(line))
                            scan.AdInitCalls.Add(new ScriptHit(assetPath, lineNumber, line.Trim()));

                        if (line.IndexOf("TrackingConsent", StringComparison.Ordinal) >= 0)
                            scan.ConsentGateFiles.Add(assetPath);

                        var directive = DefineDirectivePattern.Match(line);
                        if (directive.Success)
                        {
                            foreach (Match symbol in IdentifierPattern.Matches(directive.Groups[1].Value))
                                scan.DefineMentions.Add(symbol.Value);
                        }
                    }
                }
                catch (Exception)
                {
                    // Unreadable/generated file: skip it, the checker must never fail because of I/O.
                }
            }

            scan.Timestamp = EditorApplication.timeSinceStartup;
            scanCache = scan;
            return scan;
        }

        private static bool IsInsidePackage(string file)
        {
            try
            {
                string packageRoot = Path.GetFullPath(TrackingPackageInfo.PackagePath);
                return Path.GetFullPath(file).StartsWith(packageRoot, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static List<ScriptHit> PlistWriterHits() => GetProjectScan().PlistWriters;

        private static List<ScriptHit> AttRequesterHits() => GetProjectScan().AttRequesters;

        private static void OpenHit(ScriptHit hit)
        {
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(hit.Path);
            if (script != null)
                AssetDatabase.OpenAsset(script, hit.Line);
        }

        /// <summary>Adds the configured define to the iOS target (one-click fix for ScriptingDefine mode).</summary>
        internal static bool ApplyIosScriptingDefine()
        {
            var settings = FindSettings(out _, out _);
            var target = NamedBuildTarget.iOS;

            string current = PlayerSettings.GetScriptingDefineSymbols(target);
            if (HasDefine(current, settings.ScriptingDefine))
                return false;

            string updated = string.IsNullOrWhiteSpace(current)
                ? settings.ScriptingDefine
                : current.TrimEnd(';') + ";" + settings.ScriptingDefine;

            PlayerSettings.SetScriptingDefineSymbols(target, updated);
            Debug.Log($"[Tracking] Added '{settings.ScriptingDefine}' to the iOS scripting defines.");
            return true;
        }

        internal static TrackingSettings FindSettings(out bool exists, out string path)
        {
            var guids = AssetDatabase.FindAssets("t:TrackingSettings");
            if (guids.Length > 0)
            {
                path = AssetDatabase.GUIDToAssetPath(guids[0]);
                var asset = AssetDatabase.LoadAssetAtPath<TrackingSettings>(path);
                if (asset != null)
                {
                    exists = true;
                    return asset;
                }
            }

            exists = false;
            path = null;
            return TrackingSettings.CreateDefaults();
        }

        /// <summary>Returns null when the purpose string is acceptable, otherwise a message.</summary>
        internal static string ValidatePurposeString(string purpose) => ValidatePurposeString(purpose, null);

        /// <summary>
        /// Same rules for a translation; Japanese, Korean and Chinese say more per character, so their
        /// minimum length is lower.
        /// </summary>
        internal static string ValidatePurposeString(string purpose, string language)
        {
            if (string.IsNullOrWhiteSpace(purpose))
                return "The purpose string is empty. iOS terminates the app when ATT is requested without NSUserTrackingUsageDescription.";

            string trimmed = purpose.Trim();
            int minimum = TrackingPurposeTranslations.IsDenseScript(language) ? 10 : 30;

            if (trimmed.Length < minimum)
                return "The purpose string is too short to be meaningful. Apple review rejects vague descriptions.";

            if (trimmed.Length > 300)
                return "The purpose string is very long. Keep it specific and concise for the App Review team.";

            if (trimmed.IndexOf("lorem", StringComparison.OrdinalIgnoreCase) >= 0 ||
                trimmed.IndexOf("TODO", StringComparison.OrdinalIgnoreCase) >= 0 ||
                trimmed.IndexOf("placeholder", StringComparison.OrdinalIgnoreCase) >= 0)
                return "The purpose string looks like a placeholder.";

            return null;
        }

        internal static string IOSDefines()
        {
            try
            {
                return PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.iOS);
            }
            catch
            {
                return string.Empty;
            }
        }

        internal static bool HasDefine(string defines, string define)
        {
            if (string.IsNullOrWhiteSpace(defines) || string.IsNullOrWhiteSpace(define))
                return false;

            return defines
                .Split(';')
                .Any(d => string.Equals(d.Trim(), define.Trim(), StringComparison.Ordinal));
        }

        internal static void CreateSettingsAsset()
        {
            const string folder = "Assets/Resources/Wagenheimer";
            const string path = folder + "/TrackingSettings.asset";

            EnsureFolder("Assets/Resources");
            EnsureFolder(folder);

            if (File.Exists(path))
            {
                TrackingSettings.Reload();
                var existing = AssetDatabase.LoadAssetAtPath<TrackingSettings>(path);
                Selection.activeObject = existing;
                EditorGUIUtility.PingObject(existing);
                return;
            }

            var settings = ScriptableObject.CreateInstance<TrackingSettings>();
            AssetDatabase.CreateAsset(settings, path);
            AssetDatabase.SaveAssets();
            TrackingSettings.Reload();

            Selection.activeObject = settings;
            EditorGUIUtility.PingObject(settings);
            Debug.Log($"[Tracking] Settings asset created at {path}");
        }

        internal static void VerifyFolder()
        {
            var last = TrackingLastBuild.Load();
            string start = last != null && Directory.Exists(last.path) ? last.path : string.Empty;
            string path = EditorUtility.OpenFolderPanel(
                "Select the folder that contains Info.plist", start, string.Empty);

            if (string.IsNullOrEmpty(path))
                return;

            var settings = FindSettings(out _, out _);
            bool expected = TrackingDeclaration.DeclaresTracking(
                settings.Enabled, settings.DeclarationMode, HasDefine(IOSDefines(), settings.ScriptingDefine));

            manualVerification = VerifyBuild(path, expected);
            Debug.Log($"[Tracking] Build verified: {path} (key={manualVerification.PlistKeyPresent}, framework={manualVerification.FrameworkLinked})");
        }

        private static BuildVerification VerifyBuild(string path, bool expectedDeclares)
        {
            var verification = new BuildVerification
            {
                Path = path,
                PathExists = Directory.Exists(path),
                ExpectedDeclares = expectedDeclares
            };

            string infoPlist = Path.Combine(path, "Info.plist");
            if (File.Exists(infoPlist))
            {
                string text = File.ReadAllText(infoPlist);
                verification.PlistKeyPresent =
                    Regex.IsMatch(text, "<key>\\s*NSUserTrackingUsageDescription\\s*</key>");

                var match = Regex.Match(
                    text,
                    "<key>\\s*NSUserTrackingUsageDescription\\s*</key>\\s*<string>(.*?)</string>",
                    RegexOptions.Singleline);

                if (match.Success)
                    verification.PurposeString = Regex.Unescape(match.Groups[1].Value.Trim());
            }

            string project = Path.Combine(path, "Unity-iPhone.xcodeproj", "project.pbxproj");
            if (!File.Exists(project))
                project = Path.Combine(path, "project.pbxproj");

            if (File.Exists(project))
                verification.FrameworkLinked = File.ReadAllText(project).Contains("AppTrackingTransparency.framework");

            verification.LocalizedLanguages = TrackingPurposeLocalization.FindWrittenLanguages(path);
            return verification;
        }

        private static bool TryFindLevelPlayRequest(out bool requestOn, out string prefabPath)
        {
            requestOn = false;
            prefabPath = null;

            foreach (string guid in AssetDatabase.FindAssets("LevelPlayHelper t:Prefab"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null)
                    continue;

                foreach (var behaviour in prefab.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (behaviour == null || behaviour.GetType().FullName != "Wagenheimer.LevelPlayHelper.LevelPlayHelper")
                        continue;

                    var serialized = new SerializedObject(behaviour);
                    var tracking = serialized.FindProperty("trackingConfig");
                    var request = tracking?.FindPropertyRelative("requestAuthorization");
                    if (request == null)
                        continue;

                    requestOn = request.boolValue;
                    prefabPath = path;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Disables the LevelPlay Helper ATT request when it is enabled. Returns true when changed.</summary>
        internal static bool DisableLevelPlayRequest()
        {
            if (!TryFindLevelPlayRequest(out bool requestOn, out string prefabPath) ||
                !requestOn ||
                string.IsNullOrEmpty(prefabPath))
                return false;

            DisableLevelPlayRequest(prefabPath);
            return true;
        }

        private static void DisableLevelPlayRequest(string prefabPath)
        {            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null)
                return;

            foreach (var behaviour in prefab.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (behaviour == null || behaviour.GetType().FullName != "Wagenheimer.LevelPlayHelper.LevelPlayHelper")
                    continue;

                var serialized = new SerializedObject(behaviour);
                var tracking = serialized.FindProperty("trackingConfig");
                var request = tracking?.FindPropertyRelative("requestAuthorization");
                if (request == null || !request.boolValue)
                    continue;

                request.boolValue = false;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(behaviour);
                Debug.Log($"[Tracking] Disabled the LevelPlay Helper ATT request on {prefabPath}.");
            }

            AssetDatabase.SaveAssets();
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path))
                return;

            string parent = Path.GetDirectoryName(path)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
                EnsureFolder(parent);

            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        private static void PingSettings(string path)
        {
            var asset = AssetDatabase.LoadAssetAtPath<TrackingSettings>(path);
            if (asset == null)
                return;

            Selection.activeObject = asset;
            EditorGUIUtility.PingObject(asset);
        }

        private static void OpenSettingsAsset(string path)
        {
            var asset = AssetDatabase.LoadAssetAtPath<TrackingSettings>(path);
            if (asset != null)
                Selection.activeObject = asset;
        }

        private static string Label(CheckStatus status) => status switch
        {
            CheckStatus.Pass => "PASS",
            CheckStatus.Warning => "WARN",
            CheckStatus.Fail => "FAIL",
            _ => "INFO"
        };

        private sealed class BuildVerification
        {
            public string Path;
            public bool PathExists;
            public bool PlistKeyPresent;
            public string PurposeString;
            public bool FrameworkLinked;
            public bool ExpectedDeclares;

            /// <summary>Languages whose <c>&lt;lang&gt;.lproj/InfoPlist.strings</c> holds the purpose key.</summary>
            public List<string> LocalizedLanguages = new List<string>();
        }
    }
}
