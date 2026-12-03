using System;
using System.IO;
using UnityEngine;

namespace Wagenheimer.Tracking.Editor
{
    /// <summary>
    /// Result of the last iOS build, written by <see cref="TrackingBuildProcessor"/> and read by the
    /// checker. It lives under <c>Library/</c> (never shipped) and records what the build actually
    /// declared, not what the settings say today.
    /// </summary>
    [Serializable]
    internal sealed class TrackingLastBuild
    {
        public string path;
        public string platform;
        public bool declaresTracking;
        public bool purposeStringWritten;

        /// <summary>Languages written to <c>&lt;lang&gt;.lproj/InfoPlist.strings</c> (empty when localization is off).</summary>
        public string[] localizedLanguages = new string[0];

        /// <summary>Listed languages skipped because their text was missing, empty or their code invalid.</summary>
        public string[] missingLanguages = new string[0];

        /// <summary>Languages whose purpose key was removed because the build does not declare tracking.</summary>
        public string[] removedLanguages = new string[0];
        public string timestampUtc;
        public string unityVersion;
        public string packageVersion;

        private static string FilePath =>
            Path.Combine(Directory.GetCurrentDirectory(), "Library", "Wagenheimer.Tracking", "last-build.json");

        public static void Save(TrackingLastBuild info)
        {
            if (info == null)
                return;

            try
            {
                string directory = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                File.WriteAllText(FilePath, JsonUtility.ToJson(info, true));
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Tracking] Could not write the last-build report: {exception.Message}");
            }
        }

        public static TrackingLastBuild Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                    return null;

                return JsonUtility.FromJson<TrackingLastBuild>(File.ReadAllText(FilePath));
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
