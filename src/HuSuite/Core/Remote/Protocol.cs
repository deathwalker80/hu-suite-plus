using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// Same file, byte for byte, in hu-suite-remote-agent (src/RemoteAgent/Core/Protocol.cs) and in hu-suite-plus
// (src/HuSuite/Core/Remote/Protocol.cs). A change here is a change of the protocol: bump ProtocolVersion.
namespace HuRemote
{
    /// <summary>
    /// Remote session between HU Suite Plus and HU Suite Remote Agent, over the tailnet (TCP port 6870 of the Agent's
    /// ephemeral node).
    /// Frames: u32 big-endian length + UTF-8 JSON object, at most 1 MiB.
    /// Handshake:
    ///   Agent -> {"t":"hello","proto":1,"agent":"0.1.0","nonce":A}
    ///   Suite -> {"t":"auth","proto":1,"suite":"0.4.0","nonce":S,"mac":HMAC(secret,"suite|A|S")}
    ///   Agent -> {"t":"ok","mac":HMAC(secret,"agent|S|A")}  or  {"t":"denied","reason":"..."} and close
    /// Then requests {"t":"req","id":n,"op":"...","args":{...}} and answers {"t":"res","id":n,"ok":true,"data":{...}}
    /// or {"t":"res","id":n,"ok":false,"error":"..."}.
    /// The secret (32 random bytes) travels only inside the invite code, from the suite to the car owner.
    /// </summary>
    public static class Protocol
    {
        public const int ProtocolVersion = 1;
        public const int Port = 6870;
        public const int MaxFrame = 1 << 20;
        public const string InvitePrefix = "HUSRA1-";

        /// <summary>Read only operations of protocol 1. Anything else is refused by the Agent.</summary>
        public const string OpAdapters = "adapters";
        public const string OpDiscover = "discover";
        public const string OpReadSvk = "read_svk";

        public static readonly string[] Operations = { OpAdapters, OpDiscover, OpReadSvk };

        public static void Send(Stream s, JsonObject msg)
        {
            byte[] body = Encoding.UTF8.GetBytes(msg.ToJsonString());
            if (body.Length > MaxFrame)
            {
                throw new IOException("frame too large: " + body.Length + " bytes");
            }
            var head = new byte[4];
            head[0] = (byte)(body.Length >> 24);
            head[1] = (byte)(body.Length >> 16);
            head[2] = (byte)(body.Length >> 8);
            head[3] = (byte)body.Length;
            s.Write(head, 0, 4);
            s.Write(body, 0, body.Length);
            s.Flush();
        }

        /// <summary>Next frame. IOException when the other side closed or sent something that is not a frame.</summary>
        public static JsonObject Receive(Stream s)
        {
            byte[] head = ReadExactly(s, 4);
            int len = (head[0] << 24) | (head[1] << 16) | (head[2] << 8) | head[3];
            if (len <= 0 || len > MaxFrame)
            {
                throw new IOException("bad frame length " + len);
            }
            byte[] body = ReadExactly(s, len);
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(body);
            }
            catch (JsonException ex)
            {
                throw new IOException("frame is not JSON: " + ex.Message);
            }
            if (node is not JsonObject obj)
            {
                throw new IOException("frame is not a JSON object");
            }
            return obj;
        }

        private static byte[] ReadExactly(Stream s, int n)
        {
            var b = new byte[n];
            int got = 0;
            while (got < n)
            {
                int k = s.Read(b, got, n - got);
                if (k <= 0)
                {
                    throw new IOException("connection closed");
                }
                got += k;
            }
            return b;
        }

        public static string NewNonce()
        {
            return Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        }

        public static string Mac(byte[] secret, string role, string first, string second)
        {
            byte[] data = Encoding.UTF8.GetBytes(role + "|" + first + "|" + second);
            return Convert.ToBase64String(HMACSHA256.HashData(secret, data));
        }

        public static bool SameMac(string expected, string? got)
        {
            if (got == null)
            {
                return false;
            }
            byte[] a = Encoding.UTF8.GetBytes(expected);
            byte[] b = Encoding.UTF8.GetBytes(got);
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }

        public static string Str(JsonObject o, string key)
        {
            return o.TryGetPropertyValue(key, out JsonNode? n) && n is JsonValue v && v.TryGetValue(out string? s) && s != null ? s : "";
        }

        public static long Num(JsonObject o, string key)
        {
            if (o.TryGetPropertyValue(key, out JsonNode? n) && n is JsonValue v)
            {
                if (v.TryGetValue(out long l))
                {
                    return l;
                }
                if (v.TryGetValue(out int i))
                {
                    return i;
                }
            }
            return -1;
        }
    }

    /// <summary>What the suite gives the car owner: one line to paste into the Agent.</summary>
    public sealed class Invite
    {
        public string AuthKey { get; set; } = "";
        public string Hostname { get; set; } = "";
        public byte[] Secret { get; set; } = Array.Empty<byte>();
        public DateTimeOffset Expires { get; set; }

        public string Encode()
        {
            var o = new JsonObject
            {
                ["v"] = Protocol.ProtocolVersion,
                ["k"] = AuthKey,
                ["h"] = Hostname,
                ["s"] = Convert.ToBase64String(Secret),
                ["e"] = Expires.ToUnixTimeSeconds(),
            };
            string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(o.ToJsonString()))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return Protocol.InvitePrefix + b64;
        }

        /// <summary>Null with a reason when the text is not a valid invite of protocol 1.</summary>
        public static Invite? Decode(string text, out string reason)
        {
            reason = "";
            string t = (text ?? "").Trim();
            if (!t.StartsWith(Protocol.InvitePrefix, StringComparison.Ordinal))
            {
                reason = "not an HU Suite invite (it must start with " + Protocol.InvitePrefix + ")";
                return null;
            }
            string b64 = t.Substring(Protocol.InvitePrefix.Length).Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            try
            {
                var o = JsonNode.Parse(Convert.FromBase64String(b64)) as JsonObject;
                if (o == null || Protocol.Num(o, "v") != Protocol.ProtocolVersion)
                {
                    reason = "invite of another version";
                    return null;
                }
                var inv = new Invite
                {
                    AuthKey = Protocol.Str(o, "k"),
                    Hostname = Protocol.Str(o, "h"),
                    Secret = Convert.FromBase64String(Protocol.Str(o, "s")),
                    Expires = DateTimeOffset.FromUnixTimeSeconds(Protocol.Num(o, "e")),
                };
                if (!inv.AuthKey.StartsWith("tskey-", StringComparison.Ordinal) || inv.Hostname.Length == 0 || inv.Secret.Length != 32)
                {
                    reason = "invite incomplete";
                    return null;
                }
                return inv;
            }
            catch (Exception ex) when (ex is FormatException || ex is JsonException || ex is ArgumentException)
            {
                reason = "invite damaged (" + ex.Message + ")";
                return null;
            }
        }
    }
}
