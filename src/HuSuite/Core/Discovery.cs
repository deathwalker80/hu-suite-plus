using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace HuSuite.Core
{
    public sealed class Gateway
    {
        public string Ip { get; set; } = "";
        public string Vin { get; set; } = "";
        public string LocalAddress { get; set; } = "";
    }

    /// <summary>
    /// Diagnostic network: link-local adapters and the HSFZ vehicle announcement (UDP 6811, 6 bytes: length 0,
    /// control word 0x0011; the gateway answers "...BMWVIN" + 17 characters of VIN).
    /// Broadcasts tried, in order: 169.254.255.255 from every 169.254.x.x adapter (NBT Companion, Entry Plus,
    /// NBT Companion Classic), then 255.255.255.255 and 169.254.255.255 with the source chosen by Windows
    /// (MGU Plus, issue #48: the APIPA broadcast of the ENET adapter is not always exposed per adapter).
    /// </summary>
    public static class Discovery
    {
        public const int AnnouncePort = 6811;
        private static readonly byte[] Probe = { 0x00, 0x00, 0x00, 0x00, 0x00, 0x11 };
        private static readonly string[] Fallbacks = { "255.255.255.255", "169.254.255.255" };
        private static bool _adapterErrorLogged;

        public static List<IPAddress> LinkLocalAddresses()
        {
            var list = new List<IPAddress>();
            NetworkInterface[] all;
            try
            {
                all = NetworkInterface.GetAllNetworkInterfaces();
            }
            catch (NetworkInformationException ex)
            {
                if (!_adapterErrorLogged)
                {
                    _adapterErrorLogged = true;
                    Log.Write("Network adapters not readable: " + ex.Message);
                }
                return list;
            }
            foreach (NetworkInterface ni in all)
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }
                foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        continue;
                    }
                    byte[] b = ua.Address.GetAddressBytes();
                    if (b[0] == 169 && b[1] == 254)
                    {
                        list.Add(ua.Address);
                    }
                }
            }
            return list;
        }

        /// <summary>First gateway that answers with a VIN, or null. Read only: one UDP probe per broadcast.</summary>
        public static Gateway? Find(List<IPAddress> linkLocal, int timeoutMs)
        {
            foreach (IPAddress local in linkLocal)
            {
                Gateway? g = Ask(new IPEndPoint(local, 0), "169.254.255.255", timeoutMs);
                if (g != null)
                {
                    g.LocalAddress = local.ToString();
                    return g;
                }
            }
            foreach (string b in Fallbacks)
            {
                Gateway? g = Ask(new IPEndPoint(IPAddress.Any, 0), b, timeoutMs);
                if (g != null)
                {
                    return g;
                }
            }
            return null;
        }

        private static Gateway? Ask(IPEndPoint source, string broadcast, int timeoutMs)
        {
            try
            {
                using var udp = new UdpClient(source);
                udp.EnableBroadcast = true;
                udp.Client.ReceiveTimeout = timeoutMs;
                udp.Send(Probe, Probe.Length, new IPEndPoint(IPAddress.Parse(broadcast), AnnouncePort));
                DateTime end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                while (DateTime.UtcNow < end)
                {
                    var remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] answer = udp.Receive(ref remote);
                    string? vin = ParseReply(answer);
                    if (vin == null)
                    {
                        Log.Write("UDP " + AnnouncePort + " answer from " + remote.Address + " ignored (no BMWVIN marker)");
                        continue;
                    }
                    return new Gateway { Ip = remote.Address.ToString(), Vin = vin };
                }
            }
            catch (SocketException)
            {
                // no answer on this way
            }
            return null;
        }

        /// <summary>Same rule as MGU Plus (discovery.parse_reply): NULs removed, 17 characters after "BMWVIN".</summary>
        public static string? ParseReply(byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                return null;
            }
            var sb = new StringBuilder(data.Length);
            foreach (byte b in data)
            {
                if (b == 0)
                {
                    continue;
                }
                sb.Append(b < 0x80 ? (char)b : '�');
            }
            string text = sb.ToString();
            int i = text.IndexOf("BMWVIN", StringComparison.Ordinal);
            if (i < 0)
            {
                return null;
            }
            int start = i + 6;
            int len = Math.Min(17, Math.Max(0, text.Length - start));
            return text.Substring(start, len);
        }
    }
}
