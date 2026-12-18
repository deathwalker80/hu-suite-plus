using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HuRemote;

namespace HuSuite.Core.Remote
{
    /// <summary>
    /// Tailscale side of the suite:
    ///  - the OAuth client (scope auth_keys, tag tag:hu-agent) is kept on this PC only, encrypted for the Windows user
    ///    (DPAPI);
    ///  - for every session a one-time, ephemeral, pre-approved auth key with tag:hu-agent is created
    ///    (POST https://api.tailscale.com/api/v2/tailnet/-/keys);
    ///  - the Agent's node is found with the Tailscale app of this PC (tailscale status --json).
    /// </summary>
    public static class Tailnet
    {
        public const string AgentTag = "tag:hu-agent";
        public const string Api = "https://api.tailscale.com/api/v2";

        /// <summary>Lifetime of the invite and of its auth key.</summary>
        public const int InviteMinutes = 60;

        public sealed class Credentials
        {
            public string ClientId { get; set; } = "";
            public string ClientSecret { get; set; } = "";
        }

        private static string CredFile
        {
            get { return Path.Combine(AppPaths.Root, "remote-oauth.bin"); }
        }

        public static bool HasCredentials
        {
            get { return LoadCredentials() != null; }
        }

        public static Credentials? LoadCredentials()
        {
            try
            {
                if (!File.Exists(CredFile) || !OperatingSystem.IsWindows())
                {
                    return null;
                }
                byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(CredFile), Entropy, DataProtectionScope.CurrentUser);
                var c = JsonSerializer.Deserialize<Credentials>(plain);
                return c != null && c.ClientId.Length > 0 && c.ClientSecret.Length > 0 ? c : null;
            }
            catch (Exception ex) when (ex is CryptographicException || ex is IOException || ex is JsonException)
            {
                Log.Write("Tailscale OAuth client not readable: " + ex.Message);
                return null;
            }
        }

        public static void SaveCredentials(string clientId, string clientSecret)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new StepException("DPAPI is only available on Windows");
            }
            var c = new Credentials { ClientId = clientId.Trim(), ClientSecret = clientSecret.Trim() };
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(c);
            File.WriteAllBytes(CredFile, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
            Log.Write("Tailscale OAuth client saved (encrypted for this Windows user): " + CredFile);
        }

        public static void ForgetCredentials()
        {
            if (File.Exists(CredFile))
            {
                File.Delete(CredFile);
            }
            Log.Write("Tailscale OAuth client removed from this PC");
        }

        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("HU-Suite-Plus remote OAuth v1");

        private static HttpClient Http()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
            return h;
        }

        /// <summary>A one-time, ephemeral, pre-approved auth key with tag:hu-agent, valid InviteMinutes.</summary>
        public static string CreateSessionKey(string hostname)
        {
            Credentials c = LoadCredentials()
                ?? throw new StepException(L.T("Client OAuth di Tailscale non impostato su questo PC.", "Tailscale OAuth client not set on this PC."));
            using HttpClient http = Http();

            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = c.ClientId,
                ["client_secret"] = c.ClientSecret,
            });
            HttpResponseMessage tr = http.PostAsync(Api + "/oauth/token", form).GetAwaiter().GetResult();
            string tbody = tr.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (!tr.IsSuccessStatusCode)
            {
                throw new StepException(L.T("Tailscale ha rifiutato il client OAuth (HTTP ", "Tailscale refused the OAuth client (HTTP ")
                    + (int)tr.StatusCode + "): " + Short(tbody));
            }
            string token = (JsonNode.Parse(tbody) as JsonObject) is JsonObject to ? Protocol.Str(to, "access_token") : "";
            if (token.Length == 0)
            {
                throw new StepException(L.T("Tailscale non ha dato il token di accesso.", "Tailscale gave no access token."));
            }

            var body = new JsonObject
            {
                ["capabilities"] = new JsonObject
                {
                    ["devices"] = new JsonObject
                    {
                        ["create"] = new JsonObject
                        {
                            ["reusable"] = false,
                            ["ephemeral"] = true,
                            ["preauthorized"] = true,
                            ["tags"] = new JsonArray(JsonValue.Create(AgentTag)),
                        },
                    },
                },
                ["expirySeconds"] = InviteMinutes * 60,
                ["description"] = "HU Suite remote " + hostname,
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, Api + "/tailnet/-/keys")
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            HttpResponseMessage kr = http.SendAsync(req).GetAwaiter().GetResult();
            string kbody = kr.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (!kr.IsSuccessStatusCode)
            {
                throw new StepException(L.T("Tailscale non ha creato la chiave della sessione (HTTP ", "Tailscale did not create the session key (HTTP ")
                    + (int)kr.StatusCode + "): " + Short(kbody));
            }
            string key = (JsonNode.Parse(kbody) as JsonObject) is JsonObject ko ? Protocol.Str(ko, "key") : "";
            if (!key.StartsWith("tskey-", StringComparison.Ordinal))
            {
                throw new StepException(L.T("Risposta di Tailscale senza chiave.", "Tailscale answer without a key."));
            }
            Log.Write("Tailscale: one-time ephemeral key created for " + hostname + " (" + AgentTag + ", valid " + InviteMinutes + " min)");
            return key;
        }

        private static string Short(string s)
        {
            s = s.Replace('\n', ' ').Replace('\r', ' ');
            return s.Length > 300 ? s.Substring(0, 300) + "..." : s;
        }

        // ------------------------------------------------------------------ Tailscale app of this PC

        public static string? CliPath()
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string[] candidates =
            {
                Path.Combine(pf, "Tailscale", "tailscale.exe"),
                Path.Combine(pf, "Tailscale IPN", "tailscale.exe"),
            };
            foreach (string c in candidates)
            {
                if (File.Exists(c))
                {
                    return c;
                }
            }
            string? path = Environment.GetEnvironmentVariable("PATH");
            foreach (string dir in (path ?? "").Split(Path.PathSeparator))
            {
                if (dir.Length == 0)
                {
                    continue;
                }
                string p = Path.Combine(dir, OperatingSystem.IsWindows() ? "tailscale.exe" : "tailscale");
                if (File.Exists(p))
                {
                    return p;
                }
            }
            return null;
        }

        public sealed class LocalState
        {
            public bool Installed { get; set; }
            public string Backend { get; set; } = "";
            public string Self { get; set; } = "";
            public string Error { get; set; } = "";
            public JsonObject? Status { get; set; }

            public bool Running
            {
                get { return Backend == "Running"; }
            }
        }

        /// <summary>tailscale status --json of this PC.</summary>
        public static LocalState Status()
        {
            var st = new LocalState();
            string? cli = CliPath();
            if (cli == null)
            {
                st.Error = L.T("app Tailscale non installata su questo PC", "Tailscale app not installed on this PC");
                return st;
            }
            st.Installed = true;
            try
            {
                var psi = new ProcessStartInfo(cli, "status --json")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using Process p = Process.Start(psi)!;
                string outText = p.StandardOutput.ReadToEnd();
                p.WaitForExit(10000);
                var o = JsonNode.Parse(outText) as JsonObject;
                if (o == null)
                {
                    st.Error = "tailscale status: no JSON";
                    return st;
                }
                st.Status = o;
                st.Backend = Protocol.Str(o, "BackendState");
                if (o["Self"] is JsonObject self)
                {
                    st.Self = Protocol.Str(self, "HostName");
                }
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            {
                st.Error = "tailscale status: " + ex.Message;
            }
            return st;
        }

        /// <summary>IPv4 of the Agent's node (host name, online, tag:hu-agent), or null.</summary>
        public static string? FindAgent(LocalState st, string hostname)
        {
            if (st.Status?["Peer"] is not JsonObject peers)
            {
                return null;
            }
            foreach (KeyValuePair<string, JsonNode?> kv in peers)
            {
                if (kv.Value is not JsonObject p)
                {
                    continue;
                }
                if (!string.Equals(Protocol.Str(p, "HostName"), hostname, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                bool online = p["Online"] is JsonValue ov && ov.TryGetValue(out bool b) && b;
                bool tagged = false;
                if (p["Tags"] is JsonArray tags)
                {
                    foreach (JsonNode? t in tags)
                    {
                        if (t is JsonValue tv && tv.TryGetValue(out string? ts) && ts == AgentTag)
                        {
                            tagged = true;
                        }
                    }
                }
                if (!online || !tagged)
                {
                    continue;
                }
                if (p["TailscaleIPs"] is JsonArray ips)
                {
                    foreach (JsonNode? ip in ips)
                    {
                        if (ip is JsonValue iv && iv.TryGetValue(out string? s) && s != null && s.Contains('.'))
                        {
                            return s;
                        }
                    }
                }
            }
            return null;
        }

        /// <summary>A new invite: host name and secret of the session, one-time key from Tailscale.</summary>
        public static Invite NewInvite()
        {
            string hostname = "hu-agent-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant();
            string key = CreateSessionKey(hostname);
            return new Invite
            {
                AuthKey = key,
                Hostname = hostname,
                Secret = RandomNumberGenerator.GetBytes(32),
                Expires = DateTimeOffset.UtcNow.AddMinutes(InviteMinutes),
            };
        }
    }
}
