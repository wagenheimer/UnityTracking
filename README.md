# Tracking Helper

[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-FFDD00?style=flat&logo=buymeacoffee&logoColor=000000)](https://buymeacoffee.com/wagenheimer)

[![Unity](https://img.shields.io/badge/Unity-2022.3%2B-black?logo=unity)](https://unity.com)
[![Platform](https://img.shields.io/badge/platform-iOS-blue?logo=apple)](https://developer.apple.com/documentation/apptrackingtransparency)
[![Version](https://img.shields.io/github/v/tag/wagenheimer/UnityTracking?label=version&color=brightgreen)](https://github.com/wagenheimer/UnityTracking/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![Install](https://img.shields.io/badge/install-Git%20URL-orange)](#installation)

A single, reusable owner for **App Tracking Transparency (ATT)** in Unity iOS builds:

- Runtime consent gate with a request history and a safe re-request path.
- Native iOS probe (`ATTrackingManager`, `NSUserTrackingUsageDescription`).
- Build processor that writes/removes the purpose string from the generated `Info.plist`, translated
  into 13 languages through `<lang>.lproj/InfoPlist.strings` (iOS translates the alert buttons itself).
- Automated editor **checker** with pass/warn/fail findings, fix actions and a copyable report.
- Runtime **debug overlay** (`F9`, requires `com.wagenheimer.debugkit`): status, history, checks, re-request, Settings deep link.
- Ads-agnostic: any SDK that needs the advertising identifier waits for the answer through `TrackingConsent.WaitUntilResolved`.

---

## Table of Contents

- [Why this package](#why-this-package)
- [Installation](#installation)
- [Quick Start](#quick-start)
- [Settings](#settings)
- [Runtime API](#runtime-api)
- [Build Processor](#build-processor)
- [Localized purpose string](#localized-purpose-string)
- [Editor Checker](#editor-checker)
- [Mandatory mode (single source of truth)](#mandatory-mode-single-source-of-truth)
- [Runtime Debug Overlay](#runtime-debug-overlay)
- [Integrating with an ad SDK](#integrating-with-an-ad-sdk)
- [Testing / QA](#testing--qa)
- [Troubleshooting](#troubleshooting)
- [Architecture](#architecture)
- [License](#license)

---

## Why this package

ATT is a legal requirement tied to the App Privacy label, not to an ad SDK. In practice the
answer is consumed by ad SDKs, so the request must happen **before** any SDK initializes and
the `Info.plist` key must exist exactly when the build declares tracking.

Doing this in game code tends to drift: a key written by the project, a request made by the SDK,
two different triggers and no way to prove what the running app sees. This package centralizes:

1. **One owner for the purpose string** — the build processor writes or removes
   `NSUserTrackingUsageDescription` based on a declaration rule (always / never / scripting define).
2. **One owner for the request** — a runner that waits for the first frame, requests once, retries
   once if the alert did not appear, and resolves the status for every SDK.
3. **One diagnostic surface** — editor checker + in-game overlay that answer
   "was ATT already asked?", "why is the alert not showing?" and "what does the device see?".

---

## Installation

Unity Package Manager → **+** → **Add package from git URL...**

```
https://github.com/wagenheimer/UnityTracking.git
```

Pin a release:

```
https://github.com/wagenheimer/UnityTracking.git#vX.Y.Z
```

Requirements:

| Requirement | Version |
|---|---|
| Unity | 2022.3 LTS or newer (tested on Unity 6) |
| iOS | 14.5+ for the ATT API |
| Package | `com.unity.ads.ios-support` (declared as a dependency) |

---

## Quick Start

1. Install the package.
2. `Tools > Wagenheimer > Tracking > Create Settings Asset...` (creates
   `Assets/Resources/Wagenheimer/TrackingSettings.asset`).
3. In the settings:
   - leave **Declaration Mode** on `ScriptingDefine` and add the define (default
     `WAGENHEIMER_TRACKING`) to the iOS Scripting Define Symbols, or to the iOS build profile, of every
     build that shows ads. Settings created before 0.7 use the old default `FTDOTD_TRACKING`; the
     checker offers a one-click rename when nothing applies it;
   - review the **Purpose String** — Apple rejects vague descriptions;
   - keep **Fail Build On Invalid Configuration** enabled.
4. Open `Tools > Wagenheimer > Tracking > Tracking Checker...` and fix every **FAIL**.
5. Gate your ad SDK:

```csharp
using Wagenheimer.Tracking;

IEnumerator Start()
{
    yield return TrackingConsent.WaitUntilResolved();
    Ads.Initialize();
}
```

6. Build iOS Free (the profile with the define), run on device and press `F9` (or tap
   `TRACK DBG`).

---

## Settings

Asset path: `Assets/Resources/Wagenheimer/TrackingSettings.asset`
(`Resources.Load<TrackingSettings>("Wagenheimer/TrackingSettings")`).
Without an asset the package uses safe defaults and logs a warning.

### Activation

| Field | Meaning |
|---|---|
| `enabled` | Master switch. Off = no request, no plist write, overlay reports N/A. |
| `declarationMode` | `Never`, `Always` or `ScriptingDefine`. Decides whether a build declares tracking (and therefore whether the key is written). |
| `scriptingDefine` | Define inspected by `ScriptingDefine` mode (default `WAGENHEIMER_TRACKING`). |
| `adsDefine` | Build profile define that marks an ad-supported build (e.g. `GAME_ADS`). When set, every iOS profile in `ProjectBuildConfig` that applies it must also apply `scriptingDefine`. Empty = profile rule off. |
| `requirementMode` | Runtime requirement: `Auto` (plist key present), `ForceRequired` (QA), `ForceNotRequired`. |
| `requestOnBoot` | `true`: request when the status is `NotDetermined`. `false`: only read the status. |
| `requireTracking` | Marks ATT as a **release requirement**: the checker fails (not warns) and the iOS pre-build blocks the build while a mandatory item fails. See [Mandatory mode](#mandatory-mode-single-source-of-truth). |

### Letting a host decide WHEN the alert appears

The alert should not appear on the first frame, over a loading screen or over another dialog. A host that owns the
startup modal queue (LevelPlayHelper's `StartupModalCoordinator` does, for every game that uses it) sets
`TrackingConsent.DeferPromptToHost = true` before the first scene loads. The runner then keeps `IsResolved` false (ad SDKs
keep waiting), sets `TrackingConsent.IsPromptPending`, and sends the alert only after the host calls
`TrackingConsent.ReleasePrompt()`. If the host never calls it, the runner sends the alert anyway after
`TrackingConsent.HostWaitFailsafeSeconds` (180 s) and logs an error, so ads are never blocked forever.
Games do not call these members: the host does. `RequestAgain()` is not deferred.


### iOS Info.plist

| Field | Meaning |
|---|---|
| `writePurposeString` | Write `NSUserTrackingUsageDescription` when the build declares tracking. |
| `purposeString` | The text written to the key. Never ship the placeholder. |
| `localizePurposeString` | Also write `<lang>.lproj/InfoPlist.strings` so the alert text follows the player's language. See [Localized purpose string](#localized-purpose-string). |
| `purposeStringLanguages` | `.lproj` languages to write (default: all 13 built-in). Keep only the languages the game ships: the App Store lists the binary's localizations. |
| `purposeStringOverrides` | Per-language text (`language` + `text`). Overrides a built-in translation or adds a language. Required for every language when `purposeString` is customized. |
| `removeWhenNotDeclared` | Remove the key, **and its localized entries**, from builds that do not declare tracking (Full games, etc.). |
| `failBuildOnInvalidConfiguration` | Fail the build instead of shipping a broken ATT declaration. |

### Timing

| Field | Meaning |
|---|---|
| `initialDelaySeconds` | Wait after the first scene before requesting (default 0.75 s). |
| `timeoutSeconds` | Maximum wait for an answer (default 30 s). |
| `retryDelaySeconds` / `retryOnce` | One retry when the alert did not appear (default 6 s). |

### History

| Field | Meaning |
|---|---|
| `persistHistory` | Persist attempts and timestamps in `PlayerPrefs`. Off = session-only. |
| `historyKeyPrefix` | PlayerPrefs prefix. Change it to reset history between QA runs. |

### Diagnostics / Overlay

| Field | Meaning |
|---|---|
| `stackDescription` | Added to the AI prompt. |
| `contextFiles` | Project files added to the AI prompt (one per line). |
| `includeAiPrompt` | Enables the "Copy for AI" action. |
| `enableDebugOverlay` | Creates the runtime panel. |
| `showInReleaseBuilds` | Also show it in non-development builds (QA only). |
| `toggleKey` | Hot key of the overlay page (F9). |

Change any value while playing and press **Refresh** in the overlay (or reload Play mode).

---

## Runtime API

```csharp
using Wagenheimer.Tracking;

// Gate any SDK that reads the advertising identifier.
yield return TrackingConsent.WaitUntilResolved();

// Observe state.
bool required   = TrackingConsent.IsRequired;
bool answered   = TrackingConsent.IsAnswered;
bool resolved   = TrackingConsent.IsResolved;   // boot wait finished
var  status     = TrackingConsent.Current;      // Authorized, Denied, Restricted, ...
bool requesting = TrackingConsent.IsRequesting;

// History ("was ATT already asked on this device?").
int attempts          = TrackingConsent.RequestCount;
DateTime? first       = TrackingConsent.FirstRequestUtc;
DateTime? last        = TrackingConsent.LastRequestUtc;
bool wasRequested     = TrackingConsent.WasRequested;

// QA actions.
bool started = TrackingConsent.RequestAgain();  // re-sends the request even with a final answer
TrackingConsent.RefreshStatus();                // re-read the native status
TrackingConsent.ResetHistory();                 // clear local history only
TrackingDiagnostics.OpenAppSettings();          // opens this app's Settings page

// Diagnostics.
var snapshot = TrackingDiagnostics.GetAttSnapshot();
var checks   = TrackingDiagnostics.GetChecks();
string report = TrackingDiagnostics.BuildReport();
string ai     = TrackingDiagnostics.BuildAiPrompt();
```

### Events

| API | When |
|---|---|
| `TrackingConsent.Changed` | Status, request state or history changed. |
| `TrackingDiagnostics.AddCheckProvider(...)` | Register project-specific checks (for example the ad SDK state). |
| `TrackingDiagnostics.RemoveCheckProvider(...)` | Unregister. |

### Re-request semantics (iOS)

iOS presents the ATT alert only while the status is `NotDetermined`. Calling
`RequestAgain()` with a final status still sends the request (it returns immediately), records
the attempt and re-reads the status — useful to prove the behavior — but the alert does not
reappear. To see it again the permission must be reset:

- **Settings → Privacy & Security → Tracking** (allow apps to request tracking), or
- delete and reinstall the app.

The overlay explains this and offers **Open app settings**.

---

## Build Processor

- **Pre-build** (`callbackOrder 1001`): when the target is iOS and the build declares tracking,
  validates the purpose string, the iOS support package and the native plugin. With
  `failBuildOnInvalidConfiguration` a missing purpose string fails the build instead of shipping
  an ATT request that iOS silently ignores. When `requireTracking` is on, every mandatory checker
  item (project requirements, single-owner rules, build safety) blocks the build regardless of
  `failBuildOnInvalidConfiguration`.
- **Post-build** (`callbackOrder 1001`, after SDK processors): writes or removes
  `NSUserTrackingUsageDescription` from the generated `Info.plist` and from every
  `<lang>.lproj/InfoPlist.strings`, verifies the result, and records
  `Library/Wagenheimer.Tracking/last-build.json` (including the languages written) for the checker.

The declaration rule is evaluated against the scripting defines of the build target, so the same
project can ship a Free build that declares tracking and a Full build that does not.

---

## Localized purpose string

iOS translates the ATT alert's title and buttons by itself; only the purpose text comes from the
app. With `localizePurposeString` on (the default), a build that declares tracking gets:

- the English `purposeString` as the base `Info.plist` value (shown when no language matches);
- `<lang>.lproj/InfoPlist.strings` with `"NSUserTrackingUsageDescription" = "...";` for every
  language in `purposeStringLanguages` (UTF-8, quotes and backslashes escaped). An existing file is
  **merged**: other keys, such as a localized app name, are kept;
- each `<lang>.lproj` folder added to the Xcode project as a folder reference copied by the app
  target (`Unity-iPhone`), so it lands in the bundle;
- the languages added to `CFBundleLocalizations` (`Info.plist`) and to the project's `knownRegions`.

Text per language: a non-empty override wins, then `en` uses `purposeString`, then the built-in
translation. Built-in translations of the default English text:

`en`, `pt-BR`, `pt`, `es`, `fr`, `de`, `it`, `nl`, `ja`, `ko`, `zh-Hans`, `zh-Hant`, `ru`.

Use iOS folder names (`pt-BR`, not `pt-br` or `pt_BR`; `zh-Hans`, not `zh-CN`). A device in
Portuguese (Portugal) falls back to `pt`, one in Brazilian Portuguese to `pt-BR`.

> **Trim the list to the game's languages.** The App Store reads the localizations in the binary,
> so every language written here is listed on the product page. A game that ships English, German,
> French, Dutch, Korean and Portuguese should list `en, de, fr, nl, ko, pt-BR, pt`.

> **Custom English text?** The built-in translations translate the *default* sentence, so they are
> **not written** once `purposeString` is changed: those languages fall back to the English text
> (never a translation that says something else). The checker and the build warn and list them;
> the inspector's **Add overrides for languages without their own text** button seeds overrides
> with the default translation as a starting point, and a language is written again only once its
> override differs from that default translation.

The package is the single owner of `NSUserTrackingUsageDescription`, so a language it does not
write in this build loses the key: a language dropped from the list (append builds), a stale one,
or every language when localization is off. When the build does not declare tracking
(`removeWhenNotDeclared`), the key is removed from every `<lang>.lproj/InfoPlist.strings`. A file
left empty is deleted with its folder reference.
`CFBundleLocalizations` is not trimmed, because the game may rely on it.

Why folder references and not an `InfoPlist.strings` variant group: Unity's Xcode template already
has an `InfoPlist.strings` variant group for the test target, and `PBXProject.AddLocaleVariantFile`
reuses it by name, which makes Xcode produce the same `en.lproj/InfoPlist.strings` twice.

The checker reports the languages that will be written and flags missing text, invalid codes and
stale translations (**Configuration → Localized purpose string**), then lists the languages found
in the last build (**Last build → Localized purpose strings**). A listed language without text fails
the pre-build with `failBuildOnInvalidConfiguration`.

---

## Editor Checker

`Tools > Wagenheimer > Tracking > Tracking Checker...`

Sections:

1. **Mandatory** — the policy switch (`requireTracking`), the project requirements registered through
   `TrackingRequirements.SetProvider(...)` and the two single-owner scans (plist key and ATT request).
2. **Configuration** — settings asset, master switch, declaration mode/define, purpose string,
   localized purpose strings, build safety, timing and overlay values.
3. **iOS readiness** — `com.unity.ads.ios-support`, native plugin, minimum iOS version.
4. **Last build** — reads `last-build.json` and verifies the generated `Info.plist` key, the
   `<lang>.lproj/InfoPlist.strings` translations and the `AppTrackingTransparency.framework` link. You can also point it at any build folder.
5. **Integration** — detects the LevelPlay Helper prefab and warns when its own ATT request is
   still enabled (double owner), with a one-click fix.
6. **Runtime** — how to validate on device.

Each finding can be copied (report) and, when it fails, comes with a ready-to-paste AI prompt.

### Mandatory mode (single source of truth)

Two rules are enforced everywhere (checker, CI, build):

1. **One writer** — only this package writes `NSUserTrackingUsageDescription`.
2. **One requester** — only this package calls the ATT request.

With `requireTracking` on, a violation becomes a **FAIL**, the iOS build is blocked before compiling
and `TrackingCheckerCli` exits with an error. With it off, the same findings are warnings, so the
package can be adopted gradually.

The active build target only knows the defines currently applied, which is not enough for projects
that build several profiles from one project (a Free profile that ships ads and declares tracking, a
Full profile that ships nothing).

#### Build pipeline integration (no code)

If the project uses `com.wagenheimer.buildpipeline`, the package finds `ProjectBuildConfig` by asset
type and validates every profile. The only configuration is in `TrackingSettings`:

| Field | Meaning |
|---|---|
| `scriptingDefine` | define that means "this build declares ATT" (default `WAGENHEIMER_TRACKING`). |
| `adsDefine` | define that means "this build ships ads" (e.g. `GAME_ADS`). |

A profile that applies `adsDefine` must also apply `scriptingDefine`. The pipeline's removal syntax
counts as absent (`!GAME_ADS` / `-GAME_ADS`), so the same rule works for Full
profiles that remove a define inherited from ProjectSettings.

The rule is evaluated per profile, so iOS (Free) and iOS (Full) are checked independently, with a
one-click fix that adds the tracking define to the offending profile. No editor script is needed, and
projects without the build pipeline simply see the rule skipped.

#### Custom requirements

`TrackingRequirements.SetProvider(...)` remains available for rules that are not expressible as
defines (bundle ids, store kits, remote config). The build-pipeline integration uses the same
provider internally, so a custom provider replaces it.

#### Stable profile ids

Every mobile profile needs an `id` (for example `iOSFree`). The checker reports a warning when it is
missing: the AppDeployHub repo scan skips id-less profiles and `-buildProfile <id>` cannot target
them, so the dashboard matrix drifts from the repository.

#### CLI profile gate

With `requireTracking` on, an iOS build that receives `-buildProfile` / `-publisher` is blocked when:

- the id does not match any profile in the project (`id`, publisher enum name, publisher number or
  display name);
- the matched profile declares tracking but the tracking define did not reach the build.

That closes the silent case where a stale dashboard id compiles the target with the wrong defines —
no bundle id, no ad define and, critically, no ATT declaration.

### CI

The checker also runs headless and exits with code 1 on failures:

```bash
Unity -batchmode -nographics -quit -projectPath "<project>" \
  -executeMethod Wagenheimer.Tracking.Editor.TrackingCheckerCli.Run
```

`TrackingCheckerCli.FixLevelPlayAttRequest` disables the LevelPlay Helper's own ATT request
(the double-owner warning) when that package is installed.

---

## Runtime Debug Overlay

The overlay is a page of the shared debug overlay and needs `com.wagenheimer.debugkit`
(`https://github.com/wagenheimer/UnityDebugKit.git#v1.0.0`). Without it the package still compiles, with no overlay.

- Open with `F9` or the floating `DEBUG` button, then **ATT / Tracking** (the menu badge shows FAIL/WARN).
- Cards: diagnosis, ATT (status/answered/history/purpose string), environment/build, checks.
- Actions: request again, open Settings, read status, clear history, copy report, copy for AI.

The overlay is available in the editor and development builds; `showInReleaseBuilds` enables it in
a store-identical QA build.

---

### Hiding every Wagenheimer debug overlay at once

For screenshots, trailers or store captures, **Tools ▸ Wagenheimer ▸ Debug Overlays** (Package Hub) turns off
every Wagenheimer overlay together (POOLS, console, RATE, SOCIAL, TRACK, ADS, BUILD, IAP):

- **Hide All Debug Overlays**: hides them in Play Mode right away (PlayerPrefs key `Wagenheimer.DebugOverlays.Hidden` = 1);
  untick it and they come back. Game code can do the same with `Wagenheimer.DebugKit.DebugKit.SetHidden(true)`, also in a development build.
- **Strip From Builds (current platform)**: adds the `WAGENHEIMER_NO_DEBUG_OVERLAYS` scripting define, so no overlay is created
  at all, in the Editor or in builds.

Without Package Hub, set that key or define yourself. This overlay's own settings keep working; the shared switch only adds an "off".

## Integrating with an ad SDK

The gate is the only integration point:

```csharp
yield return TrackingConsent.WaitUntilResolved();
sdk.Initialize();
```

For **LevelPlay Helper**, keep the helper's own `requestAuthorization` **off** — the package owns
the request. The checker detects it and offers a one-click fix (or run
`TrackingCheckerCli.FixLevelPlayAttRequest` in batch mode). Register the SDK state as extra overlay checks:

```csharp
TrackingDiagnostics.AddCheckProvider(() => new[]
{
    new TrackingDiagnostics.Check(
        "Ads SDK",
        Ads.IsInitialized ? TrackingDiagnostics.CheckStatus.Ok : TrackingDiagnostics.CheckStatus.Warning,
        Ads.IsInitialized ? "SDK initialized." : "SDK not initialized yet.")
});
```

---

## Testing / QA

1. Build with the define applied (iOS Free).
2. First install → alert appears; overlay shows `NotDetermined` → answer → the status updates.
3. Press **Request ATT again** → the log shows `Re-sending the ATT request with status ...` and
   the status does not change (expected).
4. **Open app settings** → toggle tracking → return → the overlay refreshes on focus.
5. Reset: delete/reinstall the app or reset the permission in Settings.

The package ships EditMode tests under `Tests/Editor` (add the package to `testables` in
`manifest.json` to run them).

---

## Troubleshooting

| Symptom | Cause / fix |
|---|---|
| Alert never appears | Key missing, build does not declare tracking, or a previous answer exists. Check the checker and the overlay history. |
| `NotDetermined` after the request | The alert was not presented (app not foreground, key missing, or the system "Allow Apps to Request to Track" is off). |
| Build fails on the purpose string | Fill a specific description in the settings. |
| Full game shows the key | `removeWhenNotDeclared` off, or another SDK post-processor wrote it. The checker verifies the generated plist. |
| Two alerts / request from another SDK | Disable the SDK's own ATT request; use this package as the single owner. |

---

## Architecture

```
Runtime/
  TrackingSettings.cs      ScriptableObject configuration (Resources)
  TrackingDeclaration.cs   Pure declaration rules (tested)
  TrackingConsent.cs       Runtime gate, request runner, history, events
  TrackingDiagnostics.cs   Snapshot, checks, reports, native probe
  UI/TrackingDebugOverlay.cs
  Plugins/iOS/WagenheimerTracking.mm
Editor/
  TrackingChecker.cs        Checks model + report/prompt (shared with CI)
  TrackingRequirements.cs   Public API for project-supplied requirements (build profiles)
  TrackingBuildProfiles.cs  Automatic com.wagenheimer.buildpipeline integration (adsDefine rule)
  TrackingCheckerCli.cs     Batch-mode entry point (exit 1 on failures)
  TrackingCheckerWindow.cs  UI Toolkit window
  TrackingBuildProcessor.cs Pre/post build (Info.plist)
  TrackingLastBuild.cs      Last-build manifest for the checker
  TrackingSettingsEditor.cs Inspector
  TrackingPackageInfo.cs    Version/path
  TrackingMenuItems.cs      Tools menu
Tests/Editor/
  TrackingDeclarationTests.cs
  TrackingCheckerTests.cs
  TrackingRequirementsTests.cs
  TrackingBuildProfilesTests.cs
```

---

## License

MIT — see [LICENSE](LICENSE).

---

### Wagenheimer Unity ecosystem

[Package Hub](https://github.com/wagenheimer/UnityPackageHub) ·
[Unity Utils](https://github.com/wagenheimer/UnityUtils) ·
[Build Pipeline](https://github.com/wagenheimer/UnityBuildPipeline) ·
[Cloud Save](https://github.com/wagenheimer/UnityCloudSave) ·
[Rate Control](https://github.com/wagenheimer/UnityRateControl) ·
[IAP Helper](https://github.com/wagenheimer/UnityIAPHelper) ·
[LevelPlay Helper](https://github.com/wagenheimer/UnityLevelPlayHelper) ·
[Native Social](https://github.com/wagenheimer/UnityNativeSocial) ·
[Rewired Helper](https://github.com/wagenheimer/RewiredHelper) ·
[Timeline Typewriter](https://github.com/wagenheimer/UnityTimelineTypewriter) ·
[Tk2d Porter](https://github.com/wagenheimer/UnityTk2dPorter) ·
[Tracking](https://github.com/wagenheimer/UnityTracking) ·
[I2 Localization](https://github.com/wagenheimer/UnityI2Localization)

Explore every project at **[wagenheimer.com/opensource](https://wagenheimer.com/opensource)**.

## Game analytics (Unity Analytics)

`Runtime/Analytics` wraps **Unity Analytics** (`com.unity.services.analytics` 5+) in one static class,
`Wagenheimer.Tracking.GameAnalytics`. It replaces the deprecated `UnityEngine.Analytics.Analytics.CustomEvent`
(package `com.unity.analytics`) and compiles only when `com.unity.services.analytics` is installed.

```csharp
GameAnalytics.Initialize(waitForConsent: false);   // once, at startup; true when a consent dialog decides
GameAnalytics.SetConsent(true);                     // call when the player accepts (false to stop collecting)

GameAnalytics.LevelStart(12, attempt: 1);
GameAnalytics.Track("hintUsed", ("level", 12), ("paid", false));   // custom event, name/value pairs
GameAnalytics.Track("oldStyle", new Dictionary<string, object> { { "k", 1 } }); // same shape as CustomEvent
```

* Events recorded before the SDK is ready are buffered (200 max) and sent once collection starts.
* Names are sanitized (letters, digits, `_`); values are normalized (enums become text, null is skipped).
* Nothing throws: SDK errors are logged as warnings.
* Unity Services can only be initialized in Play Mode; in the Editor outside Play Mode events are buffered.
* Typed helpers share one taxonomy across games: `LevelStart/Complete/Fail/Quit`, `PowerUpUsed`, `TutorialStep`,
  `AchievementUnlocked`, `Economy`, `PaywallShown/Dismissed`, `PurchaseStarted/Failed`, `PurchasesRestored`,
  `Purchase` (standard `transaction` event), `AdShown`, `AdImpression` (standard `adImpression` event),
  `LanguageChanged`, `ScreenView`.
* Link the project to a Unity Cloud project and enable Analytics in the Unity Dashboard, otherwise nothing is received.

The UnityUtils Cleanup Suite (Code scan) detects `Analytics.CustomEvent` calls and the deprecated package and
migrates the calls to `GameAnalytics.Track`.
