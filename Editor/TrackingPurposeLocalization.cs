using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
#if UNITY_IOS
using UnityEditor.iOS.Xcode;
#endif

namespace Wagenheimer.Tracking.Editor
{
    /// <summary>
    /// Writes and removes the localized <c>NSUserTrackingUsageDescription</c> in
    /// <c>&lt;lang&gt;.lproj/InfoPlist.strings</c>. The file is merged, never replaced: other keys
    /// (a localized app name, another usage description) written by the game or another plugin stay.
    /// </summary>
    internal static class TrackingPurposeLocalization
    {
        internal const string PurposeKey = "NSUserTrackingUsageDescription";
        internal const string StringsFileName = "InfoPlist.strings";
        internal const string LocalizationsKey = "CFBundleLocalizations";

        private static readonly Regex KeyLine = new Regex(
            "^[ \\t]*\"?" + PurposeKey + "\"?[ \\t]*=[ \\t]*\"(?:[^\"\\\\]|\\\\.)*\"[ \\t]*;[ \\t]*(\\r?\\n)?",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);

        // Anchored at the line start like KeyLine, so a "// old" line or a longer key never matches.
        private static readonly Regex KeyValue = new Regex(
            "^[ \\t]*\"?" + PurposeKey + "\"?[ \\t]*=[ \\t]*\"((?:[^\"\\\\]|\\\\.)*)\"[ \\t]*;",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);

        private static readonly Regex BlockComments = new Regex(
            "/\\*.*?\\*/", RegexOptions.Singleline | RegexOptions.CultureInvariant);

        private static readonly Regex Comments = new Regex(
            "/\\*.*?\\*/|//[^\\n]*", RegexOptions.Singleline | RegexOptions.CultureInvariant);

        /// <summary>Project-relative path of a language's strings file (<c>pt-BR.lproj/InfoPlist.strings</c>).</summary>
        internal static string RelativePath(string language) => language + ".lproj/" + StringsFileName;

        /// <summary>Escapes a value for a <c>.strings</c> literal.</summary>
        internal static string Escape(string value)
        {
            var builder = new StringBuilder(value?.Length ?? 0);
            foreach (char c in value ?? string.Empty)
            {
                switch (c)
                {
                    case '\\': builder.Append("\\\\"); break;
                    case '"': builder.Append("\\\""); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': break;
                    case '\t': builder.Append("\\t"); break;
                    default: builder.Append(c); break;
                }
            }

            return builder.ToString();
        }

        /// <summary>Reverses <see cref="Escape"/>.</summary>
        internal static string Unescape(string value)
        {
            if (string.IsNullOrEmpty(value))
                return value ?? string.Empty;

            var builder = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c != '\\' || i == value.Length - 1)
                {
                    builder.Append(c);
                    continue;
                }

                char next = value[++i];
                builder.Append(next == 'n' ? '\n' : next == 't' ? '\t' : next);
            }

            return builder.ToString();
        }

        internal static string Entry(string text) => $"\"{PurposeKey}\" = \"{Escape(text)}\";";

        /// <summary>Sets the purpose key in <paramref name="existing"/>, keeping every other line.</summary>
        internal static string Merge(string existing, string text)
        {
            string entry = Entry(text);
            string content = existing ?? string.Empty;

            if (KeyLine.IsMatch(content))
                return KeyLine.Replace(content, m => entry + (m.Groups[1].Success ? m.Groups[1].Value : "\n"), 1);

            if (content.Length > 0 && !content.EndsWith("\n", StringComparison.Ordinal))
                content += "\n";

            return content + entry + "\n";
        }

        /// <summary>Removes the purpose key from <paramref name="existing"/>, keeping every other line.</summary>
        internal static string Remove(string existing) =>
            string.IsNullOrEmpty(existing) ? string.Empty : KeyLine.Replace(existing, string.Empty);

        /// <summary>The purpose text stored in a strings file, or null when the key is absent.</summary>
        internal static string ReadValue(string content)
        {
            if (string.IsNullOrEmpty(content))
                return null;

            // A commented-out entry (block comment) is not the value iOS reads.
            var match = KeyValue.Match(BlockComments.Replace(content, string.Empty));
            return match.Success ? Unescape(match.Groups[1].Value) : null;
        }

        /// <summary>True when the file holds nothing but whitespace and comments.</summary>
        internal static bool IsEffectivelyEmpty(string content) =>
            string.IsNullOrWhiteSpace(Comments.Replace(content ?? string.Empty, string.Empty));

        /// <summary>Languages of the build folder whose <c>InfoPlist.strings</c> holds the purpose key.</summary>
        internal static List<string> FindWrittenLanguages(string buildPath)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(buildPath) || !Directory.Exists(buildPath))
                return result;

            foreach (string directory in Directory.GetDirectories(buildPath, "*.lproj"))
            {
                string file = Path.Combine(directory, StringsFileName);
                if (!File.Exists(file))
                    continue;

                string value = ReadValue(ReadText(file));
                if (!string.IsNullOrWhiteSpace(value))
                    result.Add(Path.GetFileNameWithoutExtension(directory));
            }

            result.Sort(StringComparer.Ordinal);
            return result;
        }

        internal static string ReadText(string file)
        {
            try
            {
                // Detects a UTF-16 BOM (old Xcode files) and falls back to UTF-8.
                return File.ReadAllText(file, Encoding.UTF8);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Tracking] Could not read {file}: {exception.Message}");
                return string.Empty;
            }
        }

        internal static void WriteText(string file, string content)
        {
            string directory = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.WriteAllText(file, content, new UTF8Encoding(false));
        }

        /// <summary>Region codes listed by <c>knownRegions</c> in a <c>project.pbxproj</c>.</summary>
        internal static List<string> ParseKnownRegions(string pbxproj)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(pbxproj))
                return result;

            var match = Regex.Match(pbxproj, "knownRegions\\s*=\\s*\\(([^)]*)\\)", RegexOptions.Singleline);
            if (!match.Success)
                return result;

            foreach (string raw in match.Groups[1].Value.Split(','))
            {
                string code = raw.Trim().Trim('"').Trim();
                if (code.Length > 0 && !result.Contains(code))
                    result.Add(code);
            }

            return result;
        }

        /// <summary>Result of <see cref="Apply"/>.</summary>
        internal sealed class Outcome
        {
            public readonly List<string> Written = new List<string>();
            public readonly List<string> Removed = new List<string>();
            public readonly List<string> Missing = new List<string>();
            public readonly List<string> Invalid = new List<string>();

            /// <summary>Left out on purpose: custom English text, only the default text's translation available.</summary>
            public readonly List<string> Stale = new List<string>();
        }

#if UNITY_IOS
        /// <summary>
        /// Writes (or removes) the localized purpose strings in the exported Xcode project, bundles each
        /// <c>&lt;lang&gt;.lproj</c> with the main target, and lists the languages in
        /// <c>CFBundleLocalizations</c> and the project's <c>knownRegions</c>.
        /// </summary>
        internal static Outcome Apply(
            string buildPath, IReadOnlyList<LocalizedPurposeString> entries, bool write, bool remove)
        {
            var outcome = new Outcome();
            string projectPath = PBXProject.GetPBXProjectPath(buildPath);
            if (!File.Exists(projectPath))
            {
                Debug.LogWarning($"[Tracking] Xcode project not found at {projectPath}; localized purpose strings skipped.");
                return outcome;
            }

            var project = new PBXProject();
            project.ReadFromFile(projectPath);
            string projectText = File.ReadAllText(projectPath);

            // The package is the single owner of NSUserTrackingUsageDescription (AGENTS.md), so every
            // language it does not write this time loses the key: a language dropped from the list on an
            // append build, a stale translation, or all of them when the build does not declare tracking.
            var keep = new HashSet<string>(StringComparer.Ordinal);
            if (write && entries != null && entries.Count > 0)
                WriteLanguages(buildPath, entries, project, projectText, outcome, keep);

            if (write || remove)
                RemoveLanguages(buildPath, project, outcome, keep);

            project.WriteToFile(projectPath);

            if (outcome.Written.Count > 0)
            {
                AddKnownRegions(projectPath, outcome.Written);
                AddBundleLocalizations(Path.Combine(buildPath, "Info.plist"), outcome.Written);
            }

            return outcome;
        }

        private static void WriteLanguages(
            string buildPath, IReadOnlyList<LocalizedPurposeString> entries, PBXProject project, string projectText,
            Outcome outcome, HashSet<string> keep)
        {
            foreach (var entry in entries)
            {
                if (entry.Source == PurposeStringSource.Stale)
                {
                    outcome.Stale.Add(entry.Language);
                    continue;
                }

                if (!TrackingPurposeTranslations.IsValidLanguageCode(entry.Language))
                {
                    outcome.Invalid.Add(entry.Language);
                    continue;
                }

                if (entry.IsMissing)
                {
                    outcome.Missing.Add(entry.Language);
                    continue;
                }

                string file = Path.Combine(buildPath, entry.Language + ".lproj", StringsFileName);
                string merged = Merge(File.Exists(file) ? ReadText(file) : string.Empty, entry.Text);
                WriteText(file, merged);

                if (ReadValue(ReadText(file)) != entry.Text)
                {
                    outcome.Missing.Add(entry.Language);
                    continue;
                }

                AddFolderToBuild(project, projectText, entry.Language + ".lproj");
                outcome.Written.Add(entry.Language);
                keep.Add(entry.Language);
            }
        }

        /// <summary>
        /// Registers <c>&lt;lang&gt;.lproj</c> as a folder reference copied by the main target, so the bundle
        /// gets <c>&lt;lang&gt;.lproj/InfoPlist.strings</c>. Not a variant group: Unity's template already has
        /// an <c>InfoPlist.strings</c> variant group for the test target, and
        /// <c>PBXProject.AddLocaleVariantFile</c> reuses it by name, which makes Xcode produce the same
        /// <c>en.lproj/InfoPlist.strings</c> twice. A folder reference that already exists (an append build,
        /// or another plugin's) is reused and only added to the app target when no target copies it yet.
        /// </summary>
        private static void AddFolderToBuild(PBXProject project, string projectText, string folder)
        {
            string guid = project.FindFileGuidByRealPath(folder, PBXSourceTree.Source) ??
                          project.FindFileGuidByProjectPath(folder);

            if (guid == null)
                guid = project.AddFolderReference(folder, folder, PBXSourceTree.Source);
            else if (projectText.Contains("/* " + folder + " in Resources */"))
                return;

            project.AddFileToBuild(project.GetUnityMainTargetGuid(), guid);
        }

        private static void RemoveLanguages(string buildPath, PBXProject project, Outcome outcome, HashSet<string> keep)
        {
            if (!Directory.Exists(buildPath))
                return;

            foreach (string directory in Directory.GetDirectories(buildPath, "*.lproj"))
            {
                string file = Path.Combine(directory, StringsFileName);
                if (!File.Exists(file))
                    continue;

                string content = ReadText(file);
                if (ReadValue(content) == null)
                    continue;

                string language = Path.GetFileNameWithoutExtension(directory);
                if (keep.Contains(language))
                    continue;

                string remaining = Remove(content);

                if (IsEffectivelyEmpty(remaining))
                {
                    File.Delete(file);

                    // Only a folder the package registered (a reference to the bare .lproj) is dropped.
                    if (!Directory.EnumerateFileSystemEntries(directory).Any())
                    {
                        string guid = project.FindFileGuidByRealPath(language + ".lproj", PBXSourceTree.Source);
                        if (!string.IsNullOrEmpty(guid))
                            project.RemoveFile(guid);

                        Directory.Delete(directory);
                    }
                }
                else
                {
                    WriteText(file, remaining);
                }

                outcome.Removed.Add(language);
            }
        }

        private static void AddKnownRegions(string projectPath, IEnumerable<string> languages)
        {
            // PBXProject can add regions but not list them: read the current list from the file first.
            var regions = ParseKnownRegions(File.ReadAllText(projectPath));
            var missing = languages.Where(l => !regions.Contains(l)).ToList();
            if (missing.Count == 0)
                return;

            var project = new PBXProject();
            project.ReadFromFile(projectPath);
            project.ClearKnownRegions();
            foreach (string region in regions.Concat(missing))
                project.AddKnownRegion(region);

            project.WriteToFile(projectPath);
        }

        private static void AddBundleLocalizations(string plistPath, IEnumerable<string> languages)
        {
            if (!File.Exists(plistPath))
                return;

            var plist = new PlistDocument();
            plist.ReadFromFile(plistPath);

            PlistElementArray array = null;
            if (plist.root.values.TryGetValue(LocalizationsKey, out var element))
            {
                try
                {
                    array = element.AsArray();
                }
                catch (Exception)
                {
                    array = null;
                }
            }

            if (array == null)
                array = plist.root.CreateArray(LocalizationsKey);

            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in array.values)
            {
                try
                {
                    present.Add(value.AsString());
                }
                catch (Exception)
                {
                    // Not a string: leave it alone.
                }
            }

            bool changed = false;
            foreach (string language in languages)
            {
                if (present.Add(language))
                {
                    array.AddString(language);
                    changed = true;
                }
            }

            if (changed)
                plist.WriteToFile(plistPath);
        }
#endif
    }
}
