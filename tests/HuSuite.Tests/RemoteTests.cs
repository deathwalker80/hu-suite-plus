using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Threading;
using HuRemote;
using HuSuite.Core;
using HuSuite.Core.Remote;

namespace HuSuite.Tests
{
    /// <summary>
    /// Suite side of the remote session: invite code, Agent lookup in "tailscale status --json", handshake both ways and
    /// remote detection against a fake Agent that speaks protocol 1 (the real Agent is tested in its own repository).
    /// </summary>
    internal static class RemoteTests
    {
        private static Action<bool, string> _check = null!;

        // SVK of an MGU iDrive 7 (tests/data/svk-cases.json, case 0)
        private static readonly byte[] SvkPayload = Convert.FromHexString("62f1010100005f311e10020600003f360102030800004a111e1002");

        public static void Run(Action<bool, string> check)
        {
            _check = check;
            L.English = true;
            int n = 0;
            _check = (ok, what) =>
            {
                n++;
                check(ok, what);
            };
            InviteCode();
            PeerLookup();
            Handshake();
            Console.WriteLine("Remote session checks: " + n);
        }

        private static void InviteCode()
        {
            var secret = new byte[32];
            new Random(3).NextBytes(secret);
            var inv = new Invite { AuthKey = "tskey-auth-k1-abc", Hostname = "hu-agent-0a1b2c", Secret = secret, Expires = DateTimeOffset.FromUnixTimeSeconds(1800000000) };
            Invite? back = Invite.Decode(inv.Encode(), out string reason);
            _check(back != null && back.Hostname == inv.Hostname && back.AuthKey == inv.AuthKey && back.Expires == inv.Expires
                && Convert.ToHexString(back.Secret) == Convert.ToHexString(secret), "invite round trip " + reason);
            _check(Invite.Decode("HUSRA1-%%%", out _) == null, "damaged invite refused");
        }

        private static void PeerLookup()
        {
            string json = @"{
              ""BackendState"": ""Running"",
              ""Self"": { ""HostName"": ""deathcoding"", ""TailscaleIPs"": [""100.64.0.1""] },
              ""Peer"": {
                ""nodekey:01"": { ""HostName"": ""hu-agent-0a1b2c"", ""Online"": false, ""Tags"": [""tag:hu-agent""], ""TailscaleIPs"": [""100.64.0.9"", ""fd7a:115c:a1e0::9""] },
                ""nodekey:02"": { ""HostName"": ""hu-agent-0a1b2c"", ""Online"": true, ""TailscaleIPs"": [""100.64.0.10""] },
                ""nodekey:03"": { ""HostName"": ""HU-AGENT-0A1B2C"", ""Online"": true, ""Tags"": [""tag:hu-agent""], ""TailscaleIPs"": [""fd7a:115c:a1e0::11"", ""100.64.0.11""] },
                ""nodekey:04"": { ""HostName"": ""hu-agent-ffffff"", ""Online"": true, ""Tags"": [""tag:hu-agent""], ""TailscaleIPs"": [""100.64.0.12""] }
              }
            }";
            var st = new Tailnet.LocalState { Installed = true, Backend = "Running", Status = JsonNode.Parse(json) as JsonObject };
            _check(Tailnet.FindAgent(st, "hu-agent-0a1b2c") == "100.64.0.11", "Agent found: online, tagged, IPv4 (offline and untagged nodes skipped)");
            _check(Tailnet.FindAgent(st, "hu-agent-123456") == null, "other session not found");
            _check(Tailnet.FindAgent(new Tailnet.LocalState(), "hu-agent-0a1b2c") == null, "no status, no Agent");
        }

        private static void Handshake()
        {
            var secret = new byte[32];
            new Random(5).NextBytes(secret);

            using (var agent = new FakeAgent(secret, proveItself: true))
            {
                using RemoteClient rc = RemoteClient.Connect("127.0.0.1", agent.Port, secret);
                _check(rc.AgentVersion == "0.1.0", "connected to Agent " + rc.AgentVersion);
                Detection d = Detector.RunRemote(rc);
                _check(d.State == DetectState.Read && d.Proposed == ModuleIds.Mgu && d.Gateway?.Vin == "WMW00000000TEST01",
                    "remote detection: " + d.En);
                _check(agent.Ops == "adapters,discover,read_svk", "operations asked: " + agent.Ops);
            }

            using (var agent = new FakeAgent(secret, proveItself: true, adapters: false))
            {
                using RemoteClient rc = RemoteClient.Connect("127.0.0.1", agent.Port, secret);
                Detection d = Detector.RunRemote(rc);
                _check(d.State == DetectState.NoLink && agent.Ops == "adapters", "remote PC without the ENET cable: " + d.En);
            }

            var other = new byte[32];
            using (var agent = new FakeAgent(other, proveItself: true))
            {
                try
                {
                    using RemoteClient rc = RemoteClient.Connect("127.0.0.1", agent.Port, secret);
                    _check(false, "Agent with another secret accepted");
                }
                catch (StepException ex)
                {
                    _check(ex.Message.Contains("refused"), "Agent of another session refuses us: " + ex.Message);
                }
            }

            using (var agent = new FakeAgent(secret, proveItself: false))
            {
                try
                {
                    using RemoteClient rc = RemoteClient.Connect("127.0.0.1", agent.Port, secret);
                    _check(false, "Agent that cannot prove the secret accepted");
                }
                catch (StepException ex)
                {
                    _check(ex.Message.Contains("did not prove"), "impostor Agent refused: " + ex.Message);
                }
            }
        }

        /// <summary>Minimal Agent of protocol 1 with canned answers.</summary>
        private sealed class FakeAgent : IDisposable
        {
            private readonly TcpListener _l;
            private readonly Thread _t;

            public int Port { get; }
            public string Ops { get; private set; } = "";

            public FakeAgent(byte[] secret, bool proveItself, bool adapters = true)
            {
                _l = new TcpListener(IPAddress.Loopback, 0);
                _l.Start();
                Port = ((IPEndPoint)_l.LocalEndpoint).Port;
                _t = new Thread(() =>
                {
                    try
                    {
                        using TcpClient c = _l.AcceptTcpClient();
                        NetworkStream s = c.GetStream();
                        s.ReadTimeout = 10000;
                        string an = Protocol.NewNonce();
                        Protocol.Send(s, new JsonObject { ["t"] = "hello", ["proto"] = 1, ["agent"] = "0.1.0", ["nonce"] = an });
                        JsonObject auth = Protocol.Receive(s);
                        string sn = Protocol.Str(auth, "nonce");
                        if (!Protocol.SameMac(Protocol.Mac(secret, "suite", an, sn), Protocol.Str(auth, "mac")))
                        {
                            Protocol.Send(s, new JsonObject { ["t"] = "denied", ["reason"] = "wrong session" });
                            return;
                        }
                        Protocol.Send(s, new JsonObject { ["t"] = "ok", ["mac"] = proveItself ? Protocol.Mac(secret, "agent", sn, an) : "nope" });
                        while (true)
                        {
                            JsonObject req = Protocol.Receive(s);
                            string op = Protocol.Str(req, "op");
                            Ops += (Ops.Length > 0 ? "," : "") + op;
                            var res = new JsonObject { ["t"] = "res", ["id"] = Protocol.Num(req, "id"), ["ok"] = true };
                            switch (op)
                            {
                                case "adapters":
                                    res["data"] = new JsonObject { ["addresses"] = adapters ? new JsonArray(JsonValue.Create("169.254.10.20")) : new JsonArray() };
                                    break;
                                case "discover":
                                    res["data"] = new JsonObject { ["found"] = true, ["ip"] = "169.254.1.1", ["vin"] = "WMW00000000TEST01", ["local"] = "169.254.10.20" };
                                    break;
                                case "read_svk":
                                    res["data"] = new JsonObject { ["payload"] = Convert.ToBase64String(SvkPayload) };
                                    break;
                                default:
                                    res["ok"] = false;
                                    res["error"] = "operation not allowed: " + op;
                                    break;
                            }
                            Protocol.Send(s, res);
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException)
                    {
                    }
                })
                { IsBackground = true };
                _t.Start();
            }

            public void Dispose()
            {
                _l.Stop();
                _t.Join(3000);
            }
        }
    }
}
