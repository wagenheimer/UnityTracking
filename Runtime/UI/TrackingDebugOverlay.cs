#if WAGENHEIMER_DEBUGKIT
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UIElements;
using Wagenheimer.DebugKit;

namespace Wagenheimer.Tracking
{
    /// <summary>
    /// ATT diagnostics page of the shared debug overlay (<c>com.wagenheimer.debugkit</c>).
    ///
    /// It answers "was ATT already asked?", shows the native and managed status, the local request
    /// history, the purpose string, the build identity and every diagnostic check. Project-specific
    /// checks registered with <see cref="TrackingDiagnostics.AddCheckProvider"/> appear automatically.
    /// </summary>
    [AddComponentMenu("Tools/Wagenheimer/Tracking/Tracking Debug Overlay")]
    [DisallowMultipleComponent]
    public sealed class TrackingDebugOverlay : DebugModule
    {
        private const float BadgeCacheSeconds = 2f;

        // ── State ────────────────────────────────────────────────────────────
        private TrackingSettings settings;
        private string checksSignature = string.Empty;
        private float lastActionUntil;
        private float nextBadgeCheck;
        private string badge;
        private Color badgeColor;

        private Label verdictBadge;
        private VisualElement diagnosisCard;
        private Label diagnosisTitle;
        private Label diagnosisDetail;
        private Label diagnosisFix;
        private Label lastActionLabel;

        private Label attStatePill;
        private Label attAskedPill;
        private Label attFrameworkPill;
        private Label attPurposePill;
        private Label attNativeValue;
        private Label attManagedValue;
        private Label attResolvedValue;
        private Label attHistoryValue;
        private Label attFirstValue;
        private Label attLastValue;
        private Label attPurposeValue;
        private Label attBlockedValue;
        private Label attNote;
        private Button requestButton;
        private Button settingsButton;

        private Label envLabel;
        private Label envSubLabel;
        private VisualElement checksContainer;
        private Label checksTitle;

        public override string Title => "ATT / Tracking";
        public override string Hint => "Consent status, request history and checks";
        public override int Order => 80;
        public override float PreferredWidth => 720f;
        public override float RefreshInterval => 0.4f;

        public override string Badge
        {
            get
            {
                UpdateBadge();
                return badge;
            }
        }

        public override Color BadgeColor => badgeColor;

        private bool CanShow => settings != null && settings.Enabled && settings.IsOverlayAllowed;

        /// <summary>Creates the overlay if one does not exist. Used by the bootstrap.</summary>
        public static TrackingDebugOverlay CreateIfNeeded()
        {
            if (Wagenheimer.DebugKit.DebugKit.IsStripped)
                return null;

            var existing = FindAnyObjectByType<TrackingDebugOverlay>();
            if (existing != null)
                return existing;

            var host = new GameObject("[WagenheimerTrackingOverlay]");
            DontDestroyOnLoad(host);
            return host.AddComponent<TrackingDebugOverlay>();
        }

        // ─────────────────────────────────────────────────────────────────────
        // Lifecycle
        // ─────────────────────────────────────────────────────────────────────

        private void Reset()
        {
            toggleKey = KeyCode.F9;
        }

        protected override void Awake()
        {
            settings = TrackingSettings.Instance;

            if (!CanShow)
            {
                enabled = false;
                Destroy(gameObject);
                return;
            }

            // The settings asset stays the source of truth; set before the base release-build check.
            toggleKey = settings.ToggleKey;
            enableInReleaseBuilds = settings.ShowInReleaseBuilds;

            base.Awake();
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            TrackingConsent.Changed += HandleConsentChanged;
        }

        protected override void OnDisable()
        {
            TrackingConsent.Changed -= HandleConsentChanged;
            base.OnDisable();
        }

        // Coming back from Settings may have changed the permission.
        private void OnApplicationFocus(bool focused)
        {
            if (!focused || !IsOpen || !IsBuilt)
                return;

            TrackingConsent.RefreshStatus();
            Redraw();
        }

        private void HandleConsentChanged()
        {
            if (IsOpen && IsBuilt)
                Redraw();
        }

        private void UpdateBadge()
        {
            if (Time.unscaledTime < nextBadgeCheck)
                return;

            nextBadgeCheck = Time.unscaledTime + BadgeCacheSeconds;

            int errors = 0, warnings = 0;
            foreach (var check in TrackingDiagnostics.GetChecks())
            {
                if (check.Status == TrackingDiagnostics.CheckStatus.Error)
                    errors++;
                else if (check.Status == TrackingDiagnostics.CheckStatus.Warning)
                    warnings++;
            }

            badge = errors > 0 ? $"FAIL {errors}" : warnings > 0 ? $"WARN {warnings}" : null;
            badgeColor = errors > 0 ? DebugUi.Red : DebugUi.Amber;
        }

        // ─────────────────────────────────────────────────────────────────────
        // Cards
        // ─────────────────────────────────────────────────────────────────────

        protected override void BuildContent(VisualElement content)
        {
            BuildDiagnosisCard(content);
            BuildAttCard(content);
            BuildEnvironmentCard(content);
            BuildChecksCard(content);
        }

        private void BuildDiagnosisCard(VisualElement content)
        {
            diagnosisCard = DebugUi.Card(content);

            verdictBadge = DebugUi.Badge(diagnosisCard, "-", DebugUi.Muted);
            verdictBadge.style.marginBottom = 4;

            diagnosisTitle = DebugUi.Label(diagnosisCard, string.Empty, 13);
            diagnosisTitle.style.unityFontStyleAndWeight = FontStyle.Bold;

            diagnosisDetail = DebugUi.Label(diagnosisCard, string.Empty, 11.5f);
            diagnosisDetail.style.marginTop = 3;

            diagnosisFix = DebugUi.Label(diagnosisCard, string.Empty, 11, DebugUi.Amber);
            diagnosisFix.style.marginTop = 4;

            var actions = DebugUi.ButtonRow(diagnosisCard);
            actions.style.marginTop = 8;
            DebugUi.Button(actions, "Copy report",
                () => Copy(TrackingDiagnostics.BuildReport(), "Report"), DebugButtonStyle.Primary);

            if (settings.IncludeAiPrompt)
            {
                DebugUi.Button(actions, "Copy for AI",
                    () => Copy(TrackingDiagnostics.BuildAiPrompt(), "AI prompt"));
            }

            DebugUi.Button(actions, "Refresh", RefreshFromSystem);

            lastActionLabel = DebugUi.Label(diagnosisCard, string.Empty, 11, DebugUi.Green);
            lastActionLabel.style.marginTop = 4;
            lastActionLabel.style.display = DisplayStyle.None;
        }

        private void BuildAttCard(VisualElement content)
        {
            var card = DebugUi.Card(content, "APP TRACKING TRANSPARENCY (ATT)");

            var pills = DebugUi.ButtonRow(card);
            attStatePill = Pill(pills);
            attAskedPill = Pill(pills);
            attFrameworkPill = Pill(pills);
            attPurposePill = Pill(pills);

            attNativeValue = DebugUi.Row(card, "Native status");
            attManagedValue = DebugUi.Row(card, "Managed status");
            attResolvedValue = DebugUi.Row(card, "Boot wait");
            attHistoryValue = DebugUi.Row(card, "Attempts");
            attFirstValue = DebugUi.Row(card, "First request");
            attLastValue = DebugUi.Row(card, "Last request");
            attPurposeValue = DebugUi.Row(card, "Purpose string");
            attBlockedValue = DebugUi.Row(card, "Blocked");
            attBlockedValue.parent.style.display = DisplayStyle.None;

            var buttons = DebugUi.ButtonRow(card);
            buttons.style.marginTop = 8;
            requestButton = DebugUi.Button(buttons, "Request ATT again", RequestAgain, DebugButtonStyle.Primary);
            settingsButton = DebugUi.Button(buttons, "Open app settings", OpenSettings);
            DebugUi.Button(buttons, "Read status", RefreshFromSystem);

            var copyRow = DebugUi.ButtonRow(card);
            DebugUi.Button(copyRow, "Copy ATT status",
                () => Copy(TrackingDiagnostics.BuildAttStatusText(), "ATT status"));
            DebugUi.Button(copyRow, "Clear local history", ResetHistory, DebugButtonStyle.Danger);

            attNote = DebugUi.Label(card, string.Empty, 11, DebugUi.Muted);
            attNote.style.marginTop = 6;
        }

        private static Label Pill(VisualElement parent)
        {
            var pill = DebugUi.Badge(parent, "-", DebugUi.Muted);
            pill.style.marginRight = 6;
            pill.style.marginBottom = 4;
            return pill;
        }

        private void BuildEnvironmentCard(VisualElement content)
        {
            var card = DebugUi.Card(content, "ENVIRONMENT / BUILD");

            envLabel = DebugUi.Label(card, string.Empty, 11.5f);

            envSubLabel = DebugUi.Label(card, string.Empty, 11, DebugUi.Muted);
            envSubLabel.style.marginTop = 4;
        }

        private void BuildChecksCard(VisualElement content)
        {
            var card = DebugUi.Card(content);

            checksTitle = DebugUi.Label(card, "CHECKS", 12, DebugUi.Cyan);
            checksTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            checksTitle.style.marginBottom = 6;

            checksContainer = new VisualElement();
            card.Add(checksContainer);
        }

        // ─────────────────────────────────────────────────────────────────────
        // Refresh
        // ─────────────────────────────────────────────────────────────────────

        protected override void RefreshContent()
        {
            Redraw();

            if (Time.unscaledTime >= lastActionUntil)
                lastActionLabel.style.display = DisplayStyle.None;
        }

        private void Redraw()
        {
            if (checksContainer == null)
                return;

            var checks = TrackingDiagnostics.GetChecks();
            var att = TrackingDiagnostics.GetAttSnapshot();

            UpdateVerdict(checks);
            UpdateAtt(att);
            UpdateEnvironment(att);
            UpdateChecks(checks);
        }

        private void UpdateVerdict(List<TrackingDiagnostics.Check> checks)
        {
            int errors = 0, warnings = 0;
            TrackingDiagnostics.Check firstProblem = null;

            foreach (var check in checks)
            {
                if (check.Status == TrackingDiagnostics.CheckStatus.Error)
                {
                    errors++;
                    if (firstProblem == null || firstProblem.Status != TrackingDiagnostics.CheckStatus.Error)
                        firstProblem = check;
                }
                else if (check.Status == TrackingDiagnostics.CheckStatus.Warning)
                {
                    warnings++;
                    if (firstProblem == null)
                        firstProblem = check;
                }
            }

            Color color;
            string label;
            string title;
            string detail;
            string fix = string.Empty;

            if (errors > 0)
            {
                color = DebugUi.Red;
                label = "FAIL";
                title = $"{errors} problem(s) to fix" + (warnings > 0 ? $" + {warnings} warning(s)" : string.Empty);
                detail = firstProblem != null ? $"{firstProblem.Title}: {firstProblem.Detail}" : string.Empty;
                fix = firstProblem != null ? firstProblem.Fix : string.Empty;
            }
            else if (warnings > 0)
            {
                color = DebugUi.Amber;
                label = "WARN";
                title = $"{warnings} warning(s)";
                detail = firstProblem != null ? $"{firstProblem.Title}: {firstProblem.Detail}" : string.Empty;
                fix = firstProblem != null ? firstProblem.Fix : string.Empty;
            }
            else if (!TrackingConsent.IsRequired)
            {
                color = DebugUi.Muted;
                label = "N/A";
                title = "ATT does not apply to this build";
                detail = "This build does not declare tracking (no purpose string in the bundle). " +
                         "The panel still reports the build identity and the environment.";
            }
            else
            {
                color = DebugUi.Green;
                label = "OK";
                title = "ATT ready";
                detail = "Framework, purpose string and the player's answer are consistent.";
            }

            DebugUi.SetBadge(verdictBadge, label, color);
            diagnosisTitle.text = title;
            diagnosisTitle.style.color = color;
            diagnosisDetail.text = detail;
            diagnosisFix.text = string.IsNullOrEmpty(fix) ? string.Empty : $"Fix: {fix}";
            diagnosisFix.style.display = string.IsNullOrEmpty(fix) ? DisplayStyle.None : DisplayStyle.Flex;

            Tint(diagnosisCard, color, 0.12f);
        }

        private void UpdateAtt(TrackingDiagnostics.AttSnapshot att)
        {
            if (!att.Enabled)
            {
                DebugUi.SetBadge(attStatePill, "DISABLED", DebugUi.Muted);
                DebugUi.SetBadge(attAskedPill, "ASKED: N/A", DebugUi.Muted);
                DebugUi.SetBadge(attFrameworkPill, "FRAMEWORK N/A", DebugUi.Muted);
                DebugUi.SetBadge(attPurposePill, "PLIST N/A", DebugUi.Muted);
            }
            else if (!att.Required)
            {
                DebugUi.SetBadge(attStatePill, "ATT N/A", DebugUi.Muted);
                DebugUi.SetBadge(attAskedPill, "ASKED: N/A", DebugUi.Muted);
                DebugUi.SetBadge(attFrameworkPill, att.FrameworkAvailable ? "FRAMEWORK OK" : "FRAMEWORK N/A",
                    att.FrameworkAvailable ? DebugUi.Green : DebugUi.Muted);
                DebugUi.SetBadge(attPurposePill, att.HasPurposeString ? "PLIST OK" : "PLIST N/A",
                    att.HasPurposeString ? DebugUi.Green : DebugUi.Muted);
            }
            else if (att.Requesting)
            {
                DebugUi.SetBadge(attStatePill, "REQUESTING...", DebugUi.Amber);
                DebugUi.SetBadge(attAskedPill, "REQUEST IN PROGRESS", DebugUi.Amber);
                DebugUi.SetBadge(attFrameworkPill, att.FrameworkAvailable ? "FRAMEWORK OK" : "FRAMEWORK MISSING",
                    att.FrameworkAvailable ? DebugUi.Green : DebugUi.Red);
                DebugUi.SetBadge(attPurposePill, att.HasPurposeString ? "PLIST OK" : "PLIST MISSING",
                    att.HasPurposeString ? DebugUi.Green : DebugUi.Red);
            }
            else
            {
                DebugUi.SetBadge(attStatePill, StatusPillText(att.NativeStatus), StatusPillColor(att.NativeStatus));

                if (att.Answered)
                    DebugUi.SetBadge(attAskedPill, "ASKED: YES", DebugUi.Green);
                else if (att.WasRequested)
                    DebugUi.SetBadge(attAskedPill, $"SENT, NO ANSWER ({att.RequestCount}x)", DebugUi.Amber);
                else if (!att.Resolved)
                    DebugUi.SetBadge(attAskedPill, "WAITING TO ASK", DebugUi.Muted);
                else
                    DebugUi.SetBadge(attAskedPill, "NOT ASKED", DebugUi.Amber);

                DebugUi.SetBadge(attFrameworkPill, att.FrameworkAvailable ? "FRAMEWORK OK" : "FRAMEWORK MISSING",
                    att.FrameworkAvailable ? DebugUi.Green : DebugUi.Red);
                DebugUi.SetBadge(attPurposePill, att.HasPurposeString ? "PLIST OK" : "PLIST MISSING",
                    att.HasPurposeString ? DebugUi.Green : DebugUi.Red);
            }

            attNativeValue.text = att.NativeStatus == TrackingDiagnostics.NativeAttStatus.Unavailable
                ? "unavailable on this platform"
                : $"{att.NativeStatus} ({(int)att.NativeStatus})";
            attManagedValue.text = att.ManagedState.ToString();
            attResolvedValue.text = att.Resolved
                ? "finished — ad SDKs may initialize"
                : "waiting for the player's answer";
            attHistoryValue.text = att.WasRequested
                ? $"{att.RequestCount} attempt(s) recorded on this device"
                : "none recorded since the install";
            attFirstValue.text = FormatLocal(att.FirstRequestUtc);
            attLastValue.text = FormatLocal(att.LastRequestUtc);
            attPurposeValue.text = att.HasPurposeString ? $"\"{att.PurposeString}\"" : "missing from Info.plist";

            attBlockedValue.parent.style.display = att.Blocked ? DisplayStyle.Flex : DisplayStyle.None;
            attBlockedValue.text = att.BlockedReason;

            requestButton.SetEnabled(att.CanRequest && !att.Requesting);
            requestButton.text = att.Requesting ? "Requesting..." : "Request ATT again";

            settingsButton.SetEnabled(Application.platform == RuntimePlatform.IPhonePlayer);

            attNote.text = BuildAttNote(att);
        }

        private static string BuildAttNote(TrackingDiagnostics.AttSnapshot att)
        {
            if (!att.Enabled)
                return "The package is disabled in the settings (master switch off).";

            if (!att.Required)
                return "ATT is not required for this build. The overlay still reports the build and the checks.";

            if (att.NativeStatus == TrackingDiagnostics.NativeAttStatus.Unavailable)
                return "ATTrackingManager is not available in this app. Check the weak link of AppTrackingTransparency.framework.";

            if (!att.HasPurposeString)
                return "Without NSUserTrackingUsageDescription iOS terminates the app when ATT is requested — the request was blocked on purpose.";

            if (!att.Resolved && !att.WasRequested && !att.Requesting)
                return "The boot request is about to run (the game waits for the first frame + the initial delay so the alert has a window to appear).";

            if (att.Answered)
                return "iOS has a final answer and does NOT show the alert again. 'Request ATT again' re-sends the request " +
                       "(returns immediately, no alert) and re-reads the status. To see the alert again: Settings > Privacy & " +
                       "Security > Tracking (allow requests) or delete and reinstall the app.";

            if (att.WasRequested)
                return "The request was sent, but iOS is still NotDetermined. If the alert did not appear, confirm that the app " +
                       "was foreground, that the purpose string is in Info.plist, and check the [Tracking] log on the device. " +
                       "You can re-send it with the button above.";

            return "No ATT request was recorded on this device. Use 'Request ATT again' to trigger the alert now; " +
                   "the [Tracking] log shows the full sequence.";
        }

        private void UpdateEnvironment(TrackingDiagnostics.AttSnapshot att)
        {
            var builder = new StringBuilder();
            builder.Append("App: ").Append(Application.identifier);
            builder.Append("    Version: ").Append(Application.version);
            builder.Append(" (").Append(string.IsNullOrEmpty(TrackingDiagnostics.BundleBuildNumber)
                ? "?"
                : TrackingDiagnostics.BundleBuildNumber).Append(')');
            builder.Append('\n').Append("Platform: ").Append(Application.platform);
            builder.Append("    OS: ").Append(SystemInfo.operatingSystem);
            builder.Append('\n').Append("Device: ").Append(SystemInfo.deviceModel);
            builder.Append('\n').Append("Declares tracking: ").Append(att.HasPurposeString ? "yes" : "no");
            builder.Append("    Build: ").Append(Debug.isDebugBuild ? "development" : "release");
            builder.Append('\n').Append("Declaration mode: ").Append(settings.DeclarationMode);
            builder.Append("    Requirement: ").Append(settings.RequirementMode);
            envLabel.text = builder.ToString();

            envSubLabel.text =
                $"Define: {settings.ScriptingDefine}" +
                $"    Framework: {(att.FrameworkAvailable ? "loaded" : "not loaded")}" +
                $"    Purpose string: {(att.HasPurposeString ? "present" : "missing")}";
        }

        private void UpdateChecks(List<TrackingDiagnostics.Check> checks)
        {
            var signature = new StringBuilder();
            foreach (var check in checks)
            {
                signature.Append((int)check.Status)
                    .Append(check.Title)
                    .Append(check.Detail)
                    .Append(check.Fix)
                    .Append('|');
            }

            string value = signature.ToString();
            checksTitle.text = $"CHECKS ({checks.Count})";

            if (value == checksSignature)
                return;

            checksSignature = value;
            checksContainer.Clear();

            foreach (var check in checks)
                BuildCheckRow(checksContainer, check);
        }

        private void BuildCheckRow(VisualElement parent, TrackingDiagnostics.Check check)
        {
            Color color = StatusColor(check.Status);

            var row = DebugUi.Card(parent);
            row.style.marginBottom = 5;
            Tint(row, color, 0.10f);

            var header = new VisualElement();
            header.style.flexDirection = FlexDirection.Row;
            header.style.alignItems = Align.Center;
            row.Add(header);

            var statusBadge = DebugUi.Badge(header, check.StatusLabel, color);
            statusBadge.style.minWidth = 46;
            statusBadge.style.alignSelf = Align.Center;

            var title = DebugUi.Label(header, check.Title, 12);
            title.style.marginLeft = 6;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.flexGrow = 1;
            title.style.flexShrink = 1;

            if (check.IsProblem)
            {
                DebugUi.Button(header, "Copy",
                    () => Copy(TrackingDiagnostics.BuildCheckText(check), check.Title), DebugButtonStyle.Mini);

                if (settings.IncludeAiPrompt)
                {
                    DebugUi.Button(header, "AI",
                        () => Copy(TrackingDiagnostics.BuildAiPrompt(check), $"AI prompt ({check.Title})"),
                        DebugButtonStyle.Mini);
                }
            }

            var detail = DebugUi.Label(row, check.Detail, 11, DebugUi.Muted);
            detail.style.marginTop = 3;

            if (check.IsProblem && !string.IsNullOrEmpty(check.Fix))
            {
                var fix = DebugUi.Label(row, $"Fix: {check.Fix}", 11, DebugUi.Amber);
                fix.style.marginTop = 3;
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Actions
        // ─────────────────────────────────────────────────────────────────────

        private void RefreshFromSystem()
        {
            TrackingConsent.RefreshStatus();
            Redraw();
            ShowAction("Status re-read from the system");
        }

        private void RequestAgain()
        {
            if (TrackingConsent.RequestAgain())
            {
                ShowAction("ATT request re-sent — see the [Tracking] log");
                Redraw();
            }
            else
            {
                ShowAction("Could not re-send (request in progress or ATT unavailable)");
            }
        }

        private void OpenSettings()
        {
            if (TrackingDiagnostics.OpenAppSettings())
                ShowAction("Opening the app Settings page");
            else
                ShowAction("Settings is only available on an iOS device");
        }

        private void ResetHistory()
        {
            TrackingConsent.ResetHistory();
            checksSignature = string.Empty;
            Redraw();
            ShowAction("Local history cleared (the iOS permission is unchanged)");
        }

        private void Copy(string text, string what)
        {
            TrackingDiagnostics.CopyToClipboard(text);
            ShowAction($"{what} copied");
        }

        private void ShowAction(string message)
        {
            lastActionUntil = Time.unscaledTime + 3f;

            if (lastActionLabel != null)
            {
                lastActionLabel.text = message;
                lastActionLabel.style.display = DisplayStyle.Flex;
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────────

        private static void Tint(VisualElement element, Color tint, float amount)
        {
            element.style.backgroundColor = Color.Lerp(DebugUi.CardColor, tint, amount);
            DebugUi.Border(element, Color.Lerp(DebugUi.BorderColor, tint, amount * 3f));
        }

        private static Color StatusColor(TrackingDiagnostics.CheckStatus status) => status switch
        {
            TrackingDiagnostics.CheckStatus.Ok => DebugUi.Green,
            TrackingDiagnostics.CheckStatus.Warning => DebugUi.Amber,
            TrackingDiagnostics.CheckStatus.Error => DebugUi.Red,
            _ => DebugUi.Muted
        };

        private static string StatusPillText(TrackingDiagnostics.NativeAttStatus status) => status switch
        {
            TrackingDiagnostics.NativeAttStatus.Authorized => "AUTHORIZED",
            TrackingDiagnostics.NativeAttStatus.Denied => "DENIED",
            TrackingDiagnostics.NativeAttStatus.Restricted => "RESTRICTED",
            TrackingDiagnostics.NativeAttStatus.NotDetermined => "NOT DETERMINED",
            _ => "UNAVAILABLE"
        };

        private static Color StatusPillColor(TrackingDiagnostics.NativeAttStatus status) => status switch
        {
            TrackingDiagnostics.NativeAttStatus.Authorized => DebugUi.Green,
            TrackingDiagnostics.NativeAttStatus.Denied => DebugUi.Amber,
            TrackingDiagnostics.NativeAttStatus.Restricted => DebugUi.Amber,
            TrackingDiagnostics.NativeAttStatus.NotDetermined => DebugUi.Orange,
            _ => DebugUi.Red
        };

        private static string FormatLocal(DateTime? utc) =>
            utc.HasValue ? utc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss") : "never";
    }
}
#else
using UnityEngine;

namespace Wagenheimer.Tracking
{
    /// <summary>
    /// No-op stand-in: the runtime debug overlay needs <c>com.wagenheimer.debugkit</c>.
    /// </summary>
    [AddComponentMenu("Tools/Wagenheimer/Tracking/Tracking Debug Overlay")]
    [DisallowMultipleComponent]
    public sealed class TrackingDebugOverlay : MonoBehaviour
    {
        /// <summary>Does nothing without the debug kit.</summary>
        public static TrackingDebugOverlay CreateIfNeeded() => null;
    }
}
#endif
