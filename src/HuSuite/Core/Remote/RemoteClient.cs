using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using HuRemote;

namespace HuSuite.Core.Remote
{
    /// <summary>
    /// Suite end of a remote session (protocol 1, read only). Connects to the Agent over the tailnet, proves it holds the
    /// invite's secret and checks that the Agent holds it too, then asks the three read only operations.
    /// </summary>
    public sealed class RemoteClient : IDisposable
    {
        private readonly TcpClient _tcp;
        private readonly NetworkStream _s;
        private readonly object _gate = new object();
        private long _id;

        public string AgentVersion { get; }

        private RemoteClient(TcpClient tcp, NetworkStream s, string agentVersion)
        {
            _tcp = tcp;
            _s = s;
            AgentVersion = agentVersion;
        }

        public static RemoteClient Connect(string host, int port, byte[] secret)
        {
            var tcp = new TcpClient();
            try
            {
                if (!tcp.ConnectAsync(host, port).Wait(10000) || !tcp.Connected)
                {
                    throw new StepException(L.T("L'Agent non risponde su ", "The Agent does not answer on ") + host + ":" + port);
                }
                tcp.NoDelay = true;
                NetworkStream s = tcp.GetStream();
                s.ReadTimeout = 20000;
                s.WriteTimeout = 20000;
                JsonObject hello = Protocol.Receive(s);
                if (Protocol.Str(hello, "t") != "hello" || Protocol.Num(hello, "proto") != Protocol.ProtocolVersion)
                {
                    throw new StepException(L.T("L'Agent parla un'altra versione del protocollo.", "The Agent speaks another protocol version."));
                }
                string agentNonce = Protocol.Str(hello, "nonce");
                string suiteNonce = Protocol.NewNonce();
                Protocol.Send(s, new JsonObject
                {
                    ["t"] = "auth",
                    ["proto"] = Protocol.ProtocolVersion,
                    ["suite"] = AppInfo.Version,
                    ["nonce"] = suiteNonce,
                    ["mac"] = Protocol.Mac(secret, "suite", agentNonce, suiteNonce),
                });
                JsonObject ok = Protocol.Receive(s);
                if (Protocol.Str(ok, "t") != "ok")
                {
                    throw new StepException(L.T("L'Agent ha rifiutato la sessione: ", "The Agent refused the session: ") + Protocol.Str(ok, "reason"));
                }
                if (!Protocol.SameMac(Protocol.Mac(secret, "agent", suiteNonce, agentNonce), Protocol.Str(ok, "mac")))
                {
                    throw new StepException(L.T("L'Agent non ha dimostrato di avere il codice di questa sessione: collegamento chiuso.",
                        "The Agent did not prove it holds this session's code: link closed."));
                }
                string v = Protocol.Str(hello, "agent");
                Log.Write("Remote session: HU Suite Remote Agent " + v + " at " + host + ", codes verified both ways");
                return new RemoteClient(tcp, s, v);
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is AggregateException)
            {
                tcp.Dispose();
                Exception inner = ex is AggregateException a && a.InnerException != null ? a.InnerException : ex;
                throw new StepException(L.T("Collegamento all'Agent non riuscito: ", "Link to the Agent failed: ") + inner.Message);
            }
            catch
            {
                tcp.Dispose();
                throw;
            }
        }

        private JsonObject Call(string op, JsonObject? args = null)
        {
            lock (_gate)
            {
                long id = ++_id;
                var req = new JsonObject { ["t"] = "req", ["id"] = id, ["op"] = op };
                if (args != null)
                {
                    req["args"] = args;
                }
                try
                {
                    Protocol.Send(_s, req);
                    JsonObject res = Protocol.Receive(_s);
                    if (Protocol.Num(res, "id") != id)
                    {
                        throw new StepException("remote session: answer to another request");
                    }
                    if (!(res["ok"] is JsonValue v && v.TryGetValue(out bool ok) && ok))
                    {
                        throw new StepException(Protocol.Str(res, "error"));
                    }
                    return res["data"] as JsonObject ?? new JsonObject();
                }
                catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException)
                {
                    throw new StepException(L.T("Collegamento con l'Agent interrotto: ", "Link to the Agent interrupted: ") + ex.Message);
                }
            }
        }

        public List<string> Adapters()
        {
            var list = new List<string>();
            if (Call(Protocol.OpAdapters)["addresses"] is JsonArray a)
            {
                foreach (JsonNode? n in a)
                {
                    if (n is JsonValue v && v.TryGetValue(out string? s) && s != null)
                    {
                        list.Add(s);
                    }
                }
            }
            return list;
        }

        public Gateway? Discover()
        {
            JsonObject d = Call(Protocol.OpDiscover);
            if (!(d["found"] is JsonValue f && f.TryGetValue(out bool found) && found))
            {
                return null;
            }
            return new Gateway { Ip = Protocol.Str(d, "ip"), Vin = Protocol.Str(d, "vin"), LocalAddress = Protocol.Str(d, "local") };
        }

        /// <summary>Raw positive answer 62 F1 01 ...; StepException with the Agent's reason on error.</summary>
        public byte[] ReadSvk(string gateway)
        {
            JsonObject d = Call(Protocol.OpReadSvk, new JsonObject { ["gateway"] = gateway });
            return Convert.FromBase64String(Protocol.Str(d, "payload"));
        }

        public void Dispose()
        {
            _tcp.Dispose();
        }
    }
}
