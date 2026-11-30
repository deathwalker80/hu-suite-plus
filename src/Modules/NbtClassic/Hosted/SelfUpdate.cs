using System;
using System.Linq;

namespace NbtClassic.Core
{
    /// <summary>
    /// NBT Companion Classic inside HU Suite Plus: replaces the module's Core/SelfUpdate.cs at build time (same API).
    /// Inside the suite the program never updates itself: the running exe is HU-Suite-Plus.exe, and replacing it with
    /// NBT-Companion-Classic.exe would be wrong. The suite updates itself from its own releases, and every suite release carries the
    /// module at the commit fixed in the suite repository. Check() therefore always answers "nothing newer".
    /// </summary>
    public static class SelfUpdate
    {
        public const string Repo = "deathwalker80/nbt-companion-classic";
        public const string AssetName = "NBT-Companion-Classic.exe";
        public const string UpdatedArg = "--updated";

        public sealed class Available
        {
            public GhRelease Release { get; set; } = new GhRelease();
            public GhAsset Asset { get; set; } = new GhAsset();
            public Version Version { get; set; } = new Version(0, 0);

            /// <summary>Pre-release (only MGU Plus shows it): never set inside the suite.</summary>
            public bool Beta { get; set; }
        }

        /// <summary>Only MGU Plus reads it: inside the suite the version is the one the suite carries.</summary>
        public static bool CurrentIsBeta
        {
            get { return false; }
        }

        public static Version? ParseVersion(string tag)
        {
            string t = tag.Trim();
            if (t.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                t = t.Substring(1);
            }
            return Version.TryParse(t, out Version? v) ? Normalize(v) : null;
        }

        private static Version Normalize(Version v)
        {
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        }

        public static Version Current
        {
            get { return ParseVersion(AppInfo.Version) ?? new Version(0, 0, 0); }
        }

        /// <summary>Inside the suite: always null (the suite updates itself, module included).</summary>
        public static Available? Check()
        {
            Log.Write(L.T("NBT Companion Classic " + AppInfo.Version + " dentro HU Suite Plus: il programma si aggiorna con la suite (pulsante Aggiornamenti di HU Suite Plus).",
                "NBT Companion Classic " + AppInfo.Version + " inside HU Suite Plus: the program is updated with the suite (Updates button of HU Suite Plus)."));
            return null;
        }

        public static Available? Pick(System.Collections.Generic.IEnumerable<GhRelease> releases, Version current)
        {
            Available? best = null;
            foreach (GhRelease r in releases.Where(x => !x.Prerelease))
            {
                Version? v = ParseVersion(r.Tag);
                GhAsset? a = r.Asset(AssetName);
                if (v == null || a == null || a.Sha256.Length != 64 || v <= current)
                {
                    continue;
                }
                if (best == null || v > best.Version)
                {
                    best = new Available { Release = r, Asset = a, Version = v };
                }
            }
            return best;
        }

        /// <summary>Never reached inside the suite (Check() is always null); refused if it ever is.</summary>
        public static void Apply(Available up)
        {
            throw new StepException(L.T("Dentro HU Suite Plus NBT Companion Classic non si aggiorna da solo: usa Aggiornamenti di HU Suite Plus.",
                "Inside HU Suite Plus NBT Companion Classic does not update itself: use Updates of HU Suite Plus."));
        }

        /// <summary>Inside the suite there is nothing of the module's own updates to clean.</summary>
        public static void Cleanup()
        {
        }
    }
}
