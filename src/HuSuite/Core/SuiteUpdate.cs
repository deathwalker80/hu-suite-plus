using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;

namespace HuSuite.Core
{
    public sealed class GhAsset
    {
        public string Name { get; set; } = "";
        public long Size { get; set; }
        public string Sha256 { get; set; } = "";
        public string Url { get; set; } = "";
    }

    public sealed class GhRelease
    {
        public string Tag { get; set; } = "";
        public string Name { get; set; } = "";
        public bool Prerelease { get; set; }
        public DateTime Published { get; set; }
        public string Body { get; set; } = "";
        public List<GhAsset> Assets { get; set; } = new List<GhAsset>();

        public GhAsset? Asset(string name)
        {
            return Assets.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// Self-update of the suite from the releases of deathwalker80/hu-suite-plus (no pre-releases), same rules as the
    /// single apps: asset HU-Suite-Plus.exe with the SHA-256 published by GitHub, version inside the downloaded exe
    /// equal to the tag, running exe renamed to .old (deleted at the next start), new one started.
    /// </summary>
    public static class SuiteUpdate
    {
        public const string Repo = "deathwalker80/hu-suite-plus";
        public const string AssetName = "HU-Suite-Plus.exe";
        public const string UpdatedArg = "--updated";

        private static readonly HttpClient Http = CreateClient();

        public sealed class Available
        {
            public GhRelease Release { get; set; } = new GhRelease();
            public GhAsset Asset { get; set; } = new GhAsset();
            public Version Version { get; set; } = new Version(0, 0);
        }

        private static HttpClient CreateClient()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
            h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            return h;
        }

        public static Version? ParseVersion(string tag)
        {
            string t = tag.Trim();
            if (t.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                t = t.Substring(1);
            }
            if (!Version.TryParse(t, out Version? v))
            {
                return null;
            }
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        }

        public static Version Current
        {
            get { return ParseVersion(AppInfo.Version) ?? new Version(0, 0, 0); }
        }

        /// <summary>Newest release newer than this program with a usable exe, or null.</summary>
        public static Available? Check()
        {
            return Pick(Releases(), Current);
        }

        public static Available? Pick(IEnumerable<GhRelease> releases, Version current)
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

        private static List<GhRelease> Releases()
        {
            string url = "https://api.github.com/repos/" + Repo + "/releases?per_page=100";
            HttpResponseMessage resp;
            try
            {
                resp = Http.GetAsync(url).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
            {
                throw new StepException(L.T("GitHub non raggiungibile (", "GitHub not reachable (") + ex.Message + ")");
            }
            using (resp)
            {
                string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!resp.IsSuccessStatusCode)
                {
                    throw new StepException(L.T("Repository ", "Repository ") + Repo + L.T(" non raggiungibile o privato (GitHub ", " not reachable or private (GitHub ")
                        + (int)resp.StatusCode + ")");
                }
                return Parse(body);
            }
        }

        public static List<GhRelease> Parse(string json)
        {
            var list = new List<GhRelease>();
            using JsonDocument doc = JsonDocument.Parse(json);
            foreach (JsonElement e in doc.RootElement.EnumerateArray())
            {
                if (e.TryGetProperty("draft", out JsonElement d) && d.ValueKind == JsonValueKind.True)
                {
                    continue;
                }
                var r = new GhRelease
                {
                    Tag = Str(e, "tag_name"),
                    Name = Str(e, "name"),
                    Prerelease = e.TryGetProperty("prerelease", out JsonElement p) && p.ValueKind == JsonValueKind.True,
                    Body = Str(e, "body"),
                };
                if (DateTime.TryParse(Str(e, "published_at"), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out DateTime dt))
                {
                    r.Published = dt;
                }
                if (e.TryGetProperty("assets", out JsonElement assets))
                {
                    foreach (JsonElement a in assets.EnumerateArray())
                    {
                        string digest = Str(a, "digest");
                        r.Assets.Add(new GhAsset
                        {
                            Name = Str(a, "name"),
                            Size = a.TryGetProperty("size", out JsonElement s) && s.TryGetInt64(out long sz) ? sz : 0,
                            Sha256 = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest.Substring(7).ToLowerInvariant() : "",
                            Url = Str(a, "browser_download_url"),
                        });
                    }
                }
                list.Add(r);
            }
            return list.OrderByDescending(x => x.Published).ToList();
        }

        private static string Str(JsonElement e, string name)
        {
            return e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        }

        /// <summary>Downloads and checks the new exe, swaps it with the running one and starts it. The caller then exits.</summary>
        public static void Apply(Available up)
        {
            string? current = Environment.ProcessPath;
            if (string.IsNullOrEmpty(current) || !File.Exists(current))
            {
                throw new StepException(L.T("Percorso del programma non leggibile: aggiornamento non possibile.",
                    "Program path not readable: update not possible."));
            }
            Log.Write("Download " + up.Asset.Url);
            byte[] data;
            try
            {
                data = Http.GetByteArrayAsync(up.Asset.Url).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
            {
                throw new StepException(L.T("Download non riuscito: ", "Download failed: ") + ex.Message);
            }
            if (up.Asset.Size > 0 && data.Length != up.Asset.Size)
            {
                throw new StepException(AssetName + ": " + data.Length + L.T(" byte scaricati, GitHub ne dichiara ", " bytes downloaded, GitHub declares ") + up.Asset.Size);
            }
            string sha = Hash.Sha256(data);
            if (sha != up.Asset.Sha256)
            {
                throw new StepException(AssetName + ": SHA-256 " + sha + L.T(" diverso da quello pubblicato da GitHub ", " differs from the one published by GitHub ") + up.Asset.Sha256);
            }
            Log.Write(AssetName + ": SHA-256 checked with GitHub (" + sha + ")");
            string staged = Path.Combine(AppPaths.Sub("update"), "HU-Suite-Plus-" + up.Version + ".exe");
            File.WriteAllBytes(staged, data);
            FileVersionInfo fv = FileVersionInfo.GetVersionInfo(staged);
            Version? inside = ParseVersion(fv.ProductVersion ?? "");
            if (inside == null || inside != up.Version)
            {
                throw new StepException(L.T("L'exe scaricato dichiara la versione ", "The downloaded exe reports version ")
                    + (fv.ProductVersion ?? "?") + L.T(" invece di ", " instead of ") + up.Version + L.T(": non lo installo.", ": not installed."));
            }
            string old = current + ".old";
            try
            {
                if (File.Exists(old))
                {
                    File.Delete(old);
                }
                File.Move(current, old);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new StepException(L.T("Non posso sostituire il programma nella sua cartella (", "Cannot replace the program in its folder (")
                    + ex.Message + L.T("). Spostalo in una cartella tua (es. Documenti) o scarica a mano: ", "). Move it to a folder of yours (e.g. Documents) or download by hand: ")
                    + staged);
            }
            try
            {
                File.Copy(staged, current, false);
            }
            catch (Exception ex)
            {
                File.Move(old, current);
                throw new StepException(L.T("Copia del nuovo programma non riuscita, rimesso quello di prima: ", "Copy of the new program failed, the previous one was put back: ") + ex.Message);
            }
            Log.Write("Updated " + AppInfo.Version + " -> " + up.Version + ". Restarting.");
            Process.Start(new ProcessStartInfo(current, UpdatedArg) { UseShellExecute = false });
        }

        /// <summary>At start: removes the previous exe left by an update and the staged copies.</summary>
        public static void Cleanup()
        {
            try
            {
                string? current = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(current) && File.Exists(current + ".old"))
                {
                    File.Delete(current + ".old");
                }
                string dir = Path.Combine(AppPaths.Root, "update");
                if (Directory.Exists(dir))
                {
                    foreach (string f in Directory.GetFiles(dir, "*.exe"))
                    {
                        File.Delete(f);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log.Write("Cleanup after the update not completed: " + ex.Message);
            }
        }
    }
}
