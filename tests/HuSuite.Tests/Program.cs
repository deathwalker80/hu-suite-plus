using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using HuSuite.Core;

namespace HuSuite.Tests
{
    /// <summary>
    /// Tests of the suite's core. Usage: HuSuite.Tests &lt;tests/data/svk-cases.json&gt;
    ///  1. SVK parser and MGU rule against the answers of MGU Plus's own Python code (gen_svk_cases.py), case by case.
    ///  2. Announcement reply parser against MGU Plus's parse_reply.
    ///  3. Classification of the suite (NBT family, MGU, unknown, learned choice).
    ///  4. HSFZ SVK read against a fake gateway on 127.0.0.1:6801 (ack, foreign answer, response pending, answer).
    ///  5. Remote session (RemoteTests.cs): invite, peer lookup in tailscale status, handshake and detection with a fake Agent.
    ///  6. The iDrive 7 hardware list is the one of the MGU Plus carried by the suite.
    ///  7. carimage-tool carried by the suite is the build tested in its own repository.
    /// </summary>
    internal static class Program
    {
        private static int _fail;
        private static int _pass;

        private static int Main(string[] args)
        {
            string casesFile = args.Length > 0 ? args[0] : "tests/data/svk-cases.json";
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(casesFile));
            SvkAgainstPython(doc.RootElement.GetProperty("svk"));
            RepliesAgainstPython(doc.RootElement.GetProperty("replies"));
            Classification();
            FakeGateway();
            RemoteTests.Run(Check);
            MguHardware(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(casesFile))!, "..", "..")));
            HeadUnitProgram(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(casesFile))!, "..", "..")));
            Console.WriteLine((_fail == 0 ? "ALL PASS" : "FAILED") + ": " + _pass + " passed, " + _fail + " failed");
            return _fail == 0 ? 0 : 1;
        }

        private static void Check(bool ok, string what)
        {
            if (ok)
            {
                _pass++;
            }
            else
            {
                _fail++;
                Console.WriteLine("FAIL " + what);
            }
        }

        /// <summary>The iDrive 7 hardware the suite recognises is the list of the MGU Plus it carries.</summary>
        private static void MguHardware(string repo)
        {
            string source = File.ReadAllText(Path.Combine(repo, "modules", "mgu-plus", "src", "MguPlus", "Core", "Diag.cs"));
            var list = System.Text.RegularExpressions.Regex.Match(source, "string\\[\\] Id7Hwel030 = \\{([^}]*)\\}");
            string[] theirs = list.Groups[1].Value.Split(',').Select(s => s.Trim().Trim('"')).ToArray();
            Check(list.Success && theirs.SequenceEqual(MguRules.Id7Hwel030), "iDrive 7 hardware: suite " + string.Join(", ", MguRules.Id7Hwel030) + ", MGU Plus " + string.Join(", ", theirs));
        }

        /// <summary>carimage-tool in the module is the build its author tested: the SHA-256 is in its release workflow.</summary>
        private static void HeadUnitProgram(string repo)
        {
            string dir = Path.Combine(repo, "modules", "car-image-plus");
            var wanted = System.Text.RegularExpressions.Regex.Match(
                File.ReadAllText(Path.Combine(dir, ".github", "workflows", "release-exe.yml")), "\\$wanted = \"([0-9a-f]{64})\"");
            Check(wanted.Success, "carimage-tool: SHA-256 in the module's release workflow");
            byte[] data = File.ReadAllBytes(Path.Combine(dir, "tool", "out", "carimage-tool"));
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();
            Check(sha == wanted.Groups[1].Value, "carimage-tool: the tested build (" + sha + ")");
        }

        private static byte[] FromHex(string h)
        {
            return Convert.FromHexString(h);
        }

        private static string? Str(JsonElement e, string name)
        {
            return e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }

        private static void SvkAgainstPython(JsonElement cases)
        {
            int i = 0;
            foreach (JsonElement c in cases.EnumerateArray())
            {
                i++;
                byte[] payload = FromHex(c.GetProperty("payload").GetString()!);
                string? error = Str(c, "error");
                Svk? svk = null;
                string? got = null;
                try
                {
                    svk = Svk.Parse(payload);
                }
                catch (SvkException ex)
                {
                    got = ex.Message;
                }
                if (error != null)
                {
                    Check(got == error, "svk case " + i + ": expected error '" + error + "', got " + (got ?? svk!.Summary()));
                    continue;
                }
                if (svk == null)
                {
                    Check(false, "svk case " + i + ": unexpected error " + got);
                    continue;
                }
                string[] want = c.GetProperty("records").EnumerateArray().Select(x => x.GetString()!).ToArray();
                string[] have = svk.Records.Select(r => r.ToString()).ToArray();
                Check(want.SequenceEqual(have), "svk case " + i + ": records " + string.Join(", ", have) + " instead of " + string.Join(", ", want));
                JsonElement v = c.GetProperty("variant");
                MguVariant mv = MguRules.DetectVariant(svk);
                Check(Str(v, "code") == mv.Code, "svk case " + i + ": code " + mv.Code + " vs " + Str(v, "code"));
                Check(Str(v, "family") == mv.Family, "svk case " + i + ": family " + mv.Family + " vs " + Str(v, "family"));
                Check(Str(v, "confidence") == mv.Confidence, "svk case " + i + ": confidence " + mv.Confidence + " vs " + Str(v, "confidence"));
                Check(Str(v, "software") == mv.Software, "svk case " + i + ": software " + mv.Software + " vs " + Str(v, "software"));
                Check(Str(v, "it") == mv.It, "svk case " + i + ": it '" + mv.It + "' vs '" + Str(v, "it") + "'");
                Check(Str(v, "en") == mv.En, "svk case " + i + ": en '" + mv.En + "' vs '" + Str(v, "en") + "'");
                bool isNbt = Detector.NbtBootloaders.Any(b => svk.Find("BTLD", b) != null);
                Check(isNbt == c.GetProperty("is_nbt").GetBoolean(), "svk case " + i + ": is_nbt " + isNbt);
                bool mgu = svk.Find("BTLD", MguRules.Id7Btld) != null;
                Check(mgu == c.GetProperty("is_supported_mgu").GetBoolean(), "svk case " + i + ": is_supported_mgu " + mgu);
            }
            Console.WriteLine("SVK cases against MGU Plus: " + i);
        }

        private static void RepliesAgainstPython(JsonElement replies)
        {
            foreach (JsonElement r in replies.EnumerateArray())
            {
                string? want = Str(r, "vin");
                string? got = Discovery.ParseReply(FromHex(r.GetProperty("data").GetString()!));
                Check(want == got, "reply " + r.GetProperty("data").GetString() + ": '" + got + "' instead of '" + want + "'");
            }
        }

        private static byte[] SvkBytes(params (byte type, uint id, byte a, byte b, byte c)[] recs)
        {
            var l = new List<byte> { 0x62, 0xF1, 0x01 };
            foreach ((byte type, uint id, byte a, byte b, byte c) in recs)
            {
                l.Add(type);
                l.Add((byte)(id >> 24));
                l.Add((byte)(id >> 16));
                l.Add((byte)(id >> 8));
                l.Add((byte)id);
                l.Add(a);
                l.Add(b);
                l.Add(c);
            }
            return l.ToArray();
        }

        private static void Classification()
        {
            if (File.Exists(AppPaths.LearnedFile))
            {
                File.Delete(AppPaths.LearnedFile);
            }
            Detection nbt = Detector.Classify(Svk.Parse(SvkBytes((1, 0x00001111, 1, 0, 0), (6, 0x00001275, 2, 0, 0))));
            Check(nbt.Match == DetectMatch.Family && nbt.Proposed == null
                && nbt.Candidates.SequenceEqual(new[] { ModuleIds.NbtEvo, ModuleIds.NbtClassic }), "NBT family");
            Detection nbt2 = Detector.Classify(Svk.Parse(SvkBytes((1, 0x00001111, 1, 0, 0), (6, 0x00001FFD, 2, 0, 0))));
            Check(nbt2.Match == DetectMatch.Family, "NBT family 1FFD");
            // two NBT bootloaders: MGU Plus's is_nbt wants exactly one BTLD -> not NBT
            Detection two = Detector.Classify(Svk.Parse(SvkBytes((1, 0x1, 1, 0, 0), (6, 0x00001FFD, 2, 0, 0), (6, 0x00001275, 2, 0, 0))));
            Check(two.Match == DetectMatch.Unknown, "two BTLD records are not NBT");
            Detection mgu = Detector.Classify(Svk.Parse(SvkBytes((1, 0x00005F31, 30, 16, 2), (6, 0x00003F36, 1, 2, 3))));
            Check(mgu.Match == DetectMatch.Known && mgu.Proposed == ModuleIds.Mgu && mgu.Mgu?.Code == "id7", "MGU id7");
            Detection unk = Detector.Classify(Svk.Parse(SvkBytes((1, 0x00009999, 1, 0, 0), (6, 0x00008888, 2, 0, 0))));
            Check(unk.Match == DetectMatch.Unknown && unk.Proposed == null && unk.Candidates.Count == ModuleIds.All.Length, "unknown unit");
            Learned.Remember(Detector.KeyOf(Svk.Parse(SvkBytes((1, 0x00009999, 1, 0, 0), (6, 0x00008888, 2, 0, 0)))), ModuleIds.Entry, "TESTVIN");
            Detection again = Detector.Classify(Svk.Parse(SvkBytes((1, 0x00009999, 1, 0, 0), (6, 0x00008888, 2, 0, 0))));
            Check(again.Match == DetectMatch.Learned && again.Proposed == ModuleIds.Entry, "learned choice proposed");
            Learned.Remember("HWEL=00001111;BTLD=00001275", ModuleIds.NbtClassic, "TESTVIN");
            Detection nbtLearned = Detector.Classify(Svk.Parse(SvkBytes((1, 0x00001111, 1, 0, 0), (6, 0x00001275, 2, 0, 0))));
            Check(nbtLearned.Match == DetectMatch.Family && nbtLearned.Proposed == ModuleIds.NbtClassic, "learned choice inside the NBT family");
            File.Delete(AppPaths.LearnedFile);
        }

        /// <summary>Fake gateway: answers 22 F1 01 with an ack, a frame from another unit, 7F 22 78, then 62 F1 01.</summary>
        private static void FakeGateway()
        {
            byte[] answer = SvkBytes((1, 0x00005F32, 30, 16, 2), (6, 0x00003F36, 1, 2, 3), (8, 0x00004A11, 30, 16, 2));
            var listener = new TcpListener(IPAddress.Loopback, Hsfz.Port);
            listener.Start();
            byte[]? request = null;
            var t = new Thread(() =>
            {
                using TcpClient c = listener.AcceptTcpClient();
                NetworkStream s = c.GetStream();
                var buf = new byte[11];
                int got = 0;
                while (got < buf.Length)
                {
                    got += s.Read(buf, got, buf.Length - got);
                }
                request = buf;
                s.Write(Frame(0x0002, 0xF4, 0x63, new byte[] { 0x22, 0xF1, 0x01 }));
                s.Write(Frame(0x0001, 0x40, 0xF4, new byte[] { 0x62, 0xF1, 0x01, 0x01 }));
                s.Write(Frame(0x0001, 0x63, 0xF4, new byte[] { 0x7F, 0x22, 0x78 }));
                Thread.Sleep(300);
                s.Write(Frame(0x0001, 0x63, 0xF4, answer));
                Thread.Sleep(200);
            });
            t.Start();
            SvkReading r = Hsfz.ReadSvk("127.0.0.1");
            t.Join();
            listener.Stop();
            Check(request != null && Convert.ToHexString(request) == "000000050001F46322F101", "request frame " + (request != null ? Convert.ToHexString(request) : "none"));
            Check(r.Svk != null && r.Svk.Summary() == "HWEL 00005F32_030.016.002, BTLD 00003F36_001.002.003, SWFL 00004A11_030.016.002",
                "fake gateway SVK: " + (r.Svk?.Summary() ?? r.Error));

            // refusal
            listener = new TcpListener(IPAddress.Loopback, Hsfz.Port);
            listener.Start();
            t = new Thread(() =>
            {
                using TcpClient c = listener.AcceptTcpClient();
                NetworkStream s = c.GetStream();
                var buf = new byte[11];
                int got = 0;
                while (got < buf.Length)
                {
                    got += s.Read(buf, got, buf.Length - got);
                }
                s.Write(Frame(0x0001, 0x63, 0xF4, new byte[] { 0x7F, 0x22, 0x31 }));
                Thread.Sleep(200);
            });
            t.Start();
            SvkReading refused = Hsfz.ReadSvk("127.0.0.1");
            t.Join();
            listener.Stop();
            Check(refused.Svk == null && refused.Error.Contains("NRC 31"), "refusal: " + refused.Error);

            // nobody listening
            SvkReading none = Hsfz.ReadSvk("127.0.0.1");
            Check(none.Svk == null && none.Error.Length > 0, "no gateway: " + none.Error);
        }

        private static byte[] Frame(ushort control, byte src, byte dst, byte[] uds)
        {
            int len = uds.Length + 2;
            var f = new byte[6 + len];
            f[0] = (byte)(len >> 24);
            f[1] = (byte)(len >> 16);
            f[2] = (byte)(len >> 8);
            f[3] = (byte)len;
            f[4] = (byte)(control >> 8);
            f[5] = (byte)control;
            f[6] = src;
            f[7] = dst;
            Array.Copy(uds, 0, f, 8, uds.Length);
            return f;
        }
    }
}
