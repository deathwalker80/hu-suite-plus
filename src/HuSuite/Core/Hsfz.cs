using System;
using System.IO;
using System.Net.Sockets;

namespace HuSuite.Core
{
    /// <summary>Raw answer of the SVK read, kept for the log and the units file.</summary>
    public sealed class SvkReading
    {
        public byte[] Payload { get; set; } = Array.Empty<byte>();
        public Svk? Svk { get; set; }
        public string Error { get; set; } = "";
    }

    /// <summary>
    /// READ-ONLY identification of the head unit over BMW HSFZ (TCP 6801 on the gateway found with UDP 6811).
    /// Frame: u32 length of [source][target][UDS] | u16 control word (0x0001 diagnostic, 0x0002 ack) | payload.
    /// Tester 0xF4, head unit 0x63 (the address used by NBT Companion, Entry Plus and MGU Plus).
    /// The only request this class can send is 22 F1 01 (ReadDataByIdentifier SVK): no session change, no security
    /// access, no routine, no write.
    /// </summary>
    public static class Hsfz
    {
        public const int Port = 6801;
        public const byte Tester = 0xF4;
        public const byte HeadUnit = 0x63;
        public const ushort ControlDiag = 0x0001;
        public const ushort ControlAck = 0x0002;

        private static readonly byte[] ReadSvkRequest = { 0x22, 0xF1, 0x01 };

        /// <summary>Same overall time MGU Plus gives the SVK read (profile delphi-svk, 10 s).</summary>
        public const int OverallMs = 10000;

        public static SvkReading ReadSvk(string gateway)
        {
            var r = new SvkReading();
            using var client = new TcpClient();
            try
            {
                if (!client.ConnectAsync(gateway, Port).Wait(3000) || !client.Connected)
                {
                    r.Error = L.T("nessuna risposta da ", "no answer from ") + gateway + ":" + Port;
                    return r;
                }
            }
            catch (Exception ex)
            {
                r.Error = L.T("nessuna connessione a ", "no connection to ") + gateway + ":" + Port + " (" + Inner(ex).Message + ")";
                return r;
            }
            client.NoDelay = true;
            NetworkStream s = client.GetStream();
            s.WriteTimeout = 3000;
            try
            {
                Log.Write("HSFZ " + gateway + ":" + Port + " -> 0x63: 22 F1 01 (read SVK)");
                s.Write(Frame(ReadSvkRequest));
                DateTime end = DateTime.UtcNow.AddMilliseconds(OverallMs);
                while (DateTime.UtcNow < end)
                {
                    int left = (int)Math.Max(100, (end - DateTime.UtcNow).TotalMilliseconds);
                    s.ReadTimeout = left;
                    byte[] frame = ReadFrame(s, out ushort control);
                    if (control == ControlAck)
                    {
                        continue; // the gateway's copy of our request
                    }
                    if (control != ControlDiag || frame.Length < 3)
                    {
                        Log.Write("HSFZ: frame ignored (control 0x" + control.ToString("X4") + ", " + frame.Length + " bytes)");
                        continue;
                    }
                    byte src = frame[0];
                    byte dst = frame[1];
                    byte[] uds = frame.AsSpan(2).ToArray();
                    if (src != HeadUnit || dst != Tester)
                    {
                        Log.Write("HSFZ: answer of 0x" + src.ToString("X2") + " to 0x" + dst.ToString("X2") + " ignored");
                        continue;
                    }
                    if (uds.Length >= 3 && uds[0] == 0x7F && uds[1] == 0x22 && uds[2] == 0x78)
                    {
                        Log.Write("HSFZ: 7F 22 78 (response pending)");
                        continue;
                    }
                    if (uds.Length >= 3 && uds[0] == 0x7F && uds[1] == 0x22)
                    {
                        r.Error = L.T("la testata ha rifiutato la lettura, NRC ", "the head unit refused the read, NRC ") + uds[2].ToString("X2");
                        Log.Write("HSFZ: " + Hex.Of(uds));
                        return r;
                    }
                    if (uds.Length >= 3 && uds[0] == 0x62 && uds[1] == 0xF1 && uds[2] == 0x01)
                    {
                        r.Payload = uds;
                        Log.Write("SVK raw (" + uds.Length + " bytes): " + Hex.Of(uds));
                        try
                        {
                            r.Svk = Svk.Parse(uds);
                        }
                        catch (SvkException ex)
                        {
                            r.Error = ex.Message;
                        }
                        return r;
                    }
                    Log.Write("HSFZ: other answer ignored: " + Hex.Of(uds, 32));
                }
                r.Error = L.T("nessuna risposta della testata entro ", "no answer of the head unit within ") + (OverallMs / 1000) + " s";
                return r;
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException)
            {
                r.Error = L.T("collegamento HSFZ interrotto: ", "HSFZ link interrupted: ") + Inner(ex).Message;
                return r;
            }
        }

        public static byte[] Frame(byte[] uds)
        {
            if (uds.Length != 3 || uds[0] != 0x22 || uds[1] != 0xF1 || uds[2] != 0x01)
            {
                throw new ArgumentException("only 22 F1 01 is allowed");
            }
            int len = uds.Length + 2;
            var f = new byte[6 + len];
            f[0] = (byte)(len >> 24);
            f[1] = (byte)(len >> 16);
            f[2] = (byte)(len >> 8);
            f[3] = (byte)len;
            f[4] = (byte)(ControlDiag >> 8);
            f[5] = (byte)ControlDiag;
            f[6] = Tester;
            f[7] = HeadUnit;
            Array.Copy(uds, 0, f, 8, uds.Length);
            return f;
        }

        /// <summary>One HSFZ frame: returns [source][target][UDS...] and the control word.</summary>
        private static byte[] ReadFrame(NetworkStream s, out ushort control)
        {
            byte[] h = ReadExactly(s, 6);
            int len = (h[0] << 24) | (h[1] << 16) | (h[2] << 8) | h[3];
            control = (ushort)((h[4] << 8) | h[5]);
            if (len < 0 || len > 1 << 20)
            {
                throw new IOException("HSFZ frame length " + len);
            }
            return ReadExactly(s, len);
        }

        private static byte[] ReadExactly(NetworkStream s, int n)
        {
            var b = new byte[n];
            int got = 0;
            while (got < n)
            {
                int k = s.Read(b, got, n - got);
                if (k <= 0)
                {
                    throw new IOException("HSFZ closed");
                }
                got += k;
            }
            return b;
        }

        private static Exception Inner(Exception ex)
        {
            return ex is AggregateException a && a.InnerException != null ? a.InnerException : ex;
        }
    }
}
