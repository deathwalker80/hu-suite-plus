using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;

namespace HuSuite.Core
{
    /// <summary>Module ids used by the detection and by the window.</summary>
    public static class ModuleIds
    {
        public const string NbtEvo = "nbtevo";
        public const string NbtClassic = "nbtclassic";
        public const string Entry = "entry";
        public const string Mgu = "mgu";

        /// <summary>The modules the detection can point to.</summary>
        public static readonly string[] All = { NbtEvo, NbtClassic, Entry, Mgu };

        /// <summary>Extra program for NBT EVO units (picture of the car): never proposed by the detection nor remembered as a choice.</summary>
        public const string CarImage = "carimage";
    }

    public enum DetectState
    {
        /// <summary>No 169.254.x.x adapter: ENET cable not plugged in (or adapter without APIPA address).</summary>
        NoLink,

        /// <summary>Adapter present, nobody answered the vehicle announcement (ignition off, car asleep).</summary>
        NoGateway,

        /// <summary>Gateway found, SVK of the head unit not read.</summary>
        NoSvk,

        /// <summary>SVK read: see Match.</summary>
        Read,
    }

    public enum DetectMatch
    {
        None,

        /// <summary>The SVK matches a rule taken from the verified code of the single apps.</summary>
        Known,

        /// <summary>The SVK matches a family with more than one module (NBT: original or EVO): the user chooses.</summary>
        Family,

        /// <summary>Not in the table, but the user already chose a module for this hardware/bootloader on this PC.</summary>
        Learned,

        /// <summary>Not in the table: the user chooses.</summary>
        Unknown,
    }

    public sealed class Detection
    {
        public DetectState State { get; set; }
        public DetectMatch Match { get; set; }

        /// <summary>When the detection was made (UTC).</summary>
        public DateTime At { get; set; } = DateTime.UtcNow;
        public Gateway? Gateway { get; set; }
        public SvkReading? Reading { get; set; }
        public MguVariant? Mgu { get; set; }

        /// <summary>Module proposed to the user (still to be confirmed), or null.</summary>
        public string? Proposed { get; set; }

        /// <summary>Modules that fit the reading (all of them when nothing is known).</summary>
        public List<string> Candidates { get; set; } = new List<string>(ModuleIds.All);

        public string It { get; set; } = "";
        public string En { get; set; } = "";

        public string Text
        {
            get { return L.T(It, En); }
        }

        /// <summary>Key of the unit for the learned choices: first HWEL and first BTLD ids.</summary>
        public string Key
        {
            get
            {
                Svk? s = Reading?.Svk;
                return s == null ? "" : Detector.KeyOf(s);
            }
        }
    }

    /// <summary>
    /// What is connected, from the head unit's SVK (read only). The table holds only rules taken from code that
    /// already works on real cars; everything else is chosen by the user and never guessed:
    ///  - BTLD 00003F36, or the MGU rule of MGU Plus (detect_variant)  -> MGU iDrive 7/8
    ///  - exactly one BTLD 00001275 or 00001FFD (MGU Plus, Svk.is_nbt)   -> NBT family (original NBT or NBT EVO)
    /// </summary>
    public static class Detector
    {
        /// <summary>Bootloaders MGU Plus calls NBT (mgu7/diag.py BTC_NBT). They do not tell original NBT from NBT EVO.</summary>
        public static readonly string[] NbtBootloaders = { "00001275", "00001FFD" };

        /// <summary>SVK read again for the same car only after this time when the last read failed.</summary>
        public const int SvkRetrySeconds = 30;

        /// <summary>
        /// Adapters, vehicle announcement, SVK. A car already read (same gateway and VIN as <paramref name="previous"/>)
        /// is not read again: only the announcement is repeated, so the head unit gets one SVK request per car.
        /// </summary>
        public static Detection Run(Detection? previous)
        {
            List<IPAddress> ll = Discovery.LinkLocalAddresses();
            if (ll.Count == 0)
            {
                return new Detection
                {
                    State = DetectState.NoLink,
                    It = "Nessuna scheda di rete con indirizzo 169.254.x.x: collega il cavo ENET all'auto e al PC.",
                    En = "No network adapter with a 169.254.x.x address: plug the ENET cable into the car and the PC.",
                };
            }
            Gateway? gw = Discovery.Find(ll, 600);
            if (gw == null)
            {
                return new Detection
                {
                    State = DetectState.NoGateway,
                    It = "Cavo collegato (" + string.Join(", ", ll) + ") ma l'auto non risponde all'annuncio HSFZ (UDP 6811): accendi il quadro.",
                    En = "Cable plugged in (" + string.Join(", ", ll) + ") but the car does not answer the HSFZ announcement (UDP 6811): switch the ignition on.",
                };
            }
            bool sameCar = previous?.Gateway != null && previous.Gateway.Ip == gw.Ip && previous.Gateway.Vin == gw.Vin;
            if (sameCar && previous!.State == DetectState.Read)
            {
                return previous;
            }
            if (sameCar && previous!.State == DetectState.NoSvk && (DateTime.UtcNow - previous.At).TotalSeconds < SvkRetrySeconds)
            {
                return previous;
            }
            Log.Write("Car found: gateway " + gw.Ip + (gw.LocalAddress.Length > 0 ? " (adapter " + gw.LocalAddress + ")" : "") + ", VIN " + (gw.Vin.Length > 0 ? gw.Vin : "-"));
            SvkReading reading = Hsfz.ReadSvk(gw.Ip);
            if (reading.Svk == null)
            {
                return new Detection
                {
                    State = DetectState.NoSvk,
                    Gateway = gw,
                    Reading = reading,
                    It = "Auto trovata (gateway " + gw.Ip + "), identificazione della testata non letta: " + reading.Error,
                    En = "Car found (gateway " + gw.Ip + "), head unit identification not read: " + reading.Error,
                };
            }
            Detection d = Classify(reading.Svk);
            d.State = DetectState.Read;
            d.Gateway = gw;
            d.Reading = reading;
            Log.Write("Head unit SVK: " + reading.Svk.Summary());
            Log.Write("Detection: " + d.En + (d.Proposed != null ? " Proposed module: " + d.Proposed + "." : ""));
            SaveUnitFile(d);
            return d;
        }

        /// <summary>
        /// Same steps as Run, on the PC of a remote session (HU Suite Remote Agent): adapters, vehicle announcement,
        /// SVK read by the Agent (22 F1 01 only), rules of this PC on the raw answer.
        /// </summary>
        public static Detection RunRemote(Remote.RemoteClient rc)
        {
            List<string> ll = rc.Adapters();
            if (ll.Count == 0)
            {
                return new Detection
                {
                    State = DetectState.NoLink,
                    It = "PC remoto: nessuna scheda di rete con indirizzo 169.254.x.x. Il cavo ENET va collegato all'auto e a quel PC.",
                    En = "Remote PC: no network adapter with a 169.254.x.x address. The ENET cable must be plugged into the car and that PC.",
                };
            }
            Gateway? gw = rc.Discover();
            if (gw == null)
            {
                return new Detection
                {
                    State = DetectState.NoGateway,
                    It = "PC remoto: cavo collegato (" + string.Join(", ", ll) + ") ma l'auto non risponde all'annuncio HSFZ (UDP 6811): il quadro va acceso.",
                    En = "Remote PC: cable plugged in (" + string.Join(", ", ll) + ") but the car does not answer the HSFZ announcement (UDP 6811): the ignition must be on.",
                };
            }
            Log.Write("Remote car found: gateway " + gw.Ip + (gw.LocalAddress.Length > 0 ? " (adapter " + gw.LocalAddress + ")" : "") + ", VIN " + (gw.Vin.Length > 0 ? gw.Vin : "-"));
            var reading = new SvkReading();
            try
            {
                reading.Payload = rc.ReadSvk(gw.Ip);
                Log.Write("Remote SVK raw (" + reading.Payload.Length + " bytes): " + Hex.Of(reading.Payload));
                reading.Svk = Svk.Parse(reading.Payload);
            }
            catch (StepException ex)
            {
                reading.Error = ex.Message;
            }
            catch (SvkException ex)
            {
                reading.Error = ex.Message;
            }
            if (reading.Svk == null)
            {
                return new Detection
                {
                    State = DetectState.NoSvk,
                    Gateway = gw,
                    Reading = reading,
                    It = "PC remoto: auto trovata (gateway " + gw.Ip + "), identificazione della testata non letta: " + reading.Error,
                    En = "Remote PC: car found (gateway " + gw.Ip + "), head unit identification not read: " + reading.Error,
                };
            }
            Detection d = Classify(reading.Svk);
            d.State = DetectState.Read;
            d.Gateway = gw;
            d.Reading = reading;
            Log.Write("Remote head unit SVK: " + reading.Svk.Summary());
            Log.Write("Remote detection: " + d.En + (d.Proposed != null ? " Proposed module: " + d.Proposed + "." : ""));
            SaveUnitFile(d);
            return d;
        }

        /// <summary>Rules on the SVK only (no network): used by Run and by the tests.</summary>
        public static Detection Classify(Svk svk)
        {
            var d = new Detection { State = DetectState.Read };
            string hw = svk.First("HWEL")?.VersionHex ?? "?";
            string bl = svk.First("BTLD")?.VersionHex ?? "?";
            if (NbtBootloaders.Any(b => svk.Find("BTLD", b) != null))
            {
                d.Match = DetectMatch.Family;
                d.Candidates = new List<string> { ModuleIds.NbtEvo, ModuleIds.NbtClassic };
                d.It = "Testata della famiglia NBT (bootloader " + bl + ", hardware " + hw + "). Dall'SVK non si distingue l'NBT originale dalla NBT EVO: scegli tu.";
                d.En = "Head unit of the NBT family (bootloader " + bl + ", hardware " + hw + "). The SVK does not tell the original NBT from the NBT EVO: choose yourself.";
            }
            else
            {
                MguVariant v = MguRules.DetectVariant(svk);
                if (v.Family != null)
                {
                    d.Match = DetectMatch.Known;
                    d.Mgu = v;
                    d.Proposed = ModuleIds.Mgu;
                    d.Candidates = new List<string> { ModuleIds.Mgu };
                    d.It = v.It;
                    d.En = v.En;
                }
                else
                {
                    d.Match = DetectMatch.Unknown;
                    d.It = "Testata non nella tabella delle unita' note (hardware " + hw + ", bootloader " + bl + "): scegli tu il modulo.";
                    d.En = "Head unit not in the table of known units (hardware " + hw + ", bootloader " + bl + "): choose the module yourself.";
                }
            }
            string? learned = Learned.Get(KeyOf(svk));
            if (learned != null && d.Match != DetectMatch.Known && d.Candidates.Contains(learned))
            {
                d.Match = d.Match == DetectMatch.Unknown ? DetectMatch.Learned : d.Match;
                d.Proposed = learned;
                d.It += " Su questo PC per la stessa unita' hai scelto " + ModuleNames.Of(learned) + ".";
                d.En += " On this PC you chose " + ModuleNames.Of(learned) + " for the same unit.";
            }
            return d;
        }

        public static string KeyOf(Svk svk)
        {
            return "HWEL=" + (svk.First("HWEL")?.VersionHex ?? "-") + ";BTLD=" + (svk.First("BTLD")?.VersionHex ?? "-");
        }

        /// <summary>Documents\HU-Suite-Plus\units\VIN-date.txt: everything read, to grow the table with real units.</summary>
        private static void SaveUnitFile(Detection d)
        {
            try
            {
                string vin = d.Gateway != null && d.Gateway.Vin.Length > 0 ? d.Gateway.Vin : "NOVIN";
                foreach (char c in Path.GetInvalidFileNameChars())
                {
                    vin = vin.Replace(c, '_');
                }
                string path = Path.Combine(AppPaths.Units, vin + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");
                var sb = new StringBuilder();
                sb.AppendLine(AppInfo.Name + " " + AppInfo.Version + " - head unit identification (read only)");
                sb.AppendLine("Date:      " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("VIN:       " + (d.Gateway?.Vin ?? ""));
                sb.AppendLine("Gateway:   " + (d.Gateway?.Ip ?? ""));
                sb.AppendLine("Key:       " + d.Key);
                sb.AppendLine("Detection: " + d.Match + " - " + d.En);
                sb.AppendLine("SVK raw:   " + Hex.Of(d.Reading?.Payload ?? Array.Empty<byte>(), int.MaxValue));
                sb.AppendLine("Records:");
                foreach (SvkRecord r in d.Reading?.Svk?.Records ?? new List<SvkRecord>())
                {
                    sb.AppendLine("  " + r);
                }
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                Log.Write("Identification saved: " + path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log.Write("Identification file not written: " + ex.Message);
            }
        }
    }

    /// <summary>Display names of the modules (same names as the single apps).</summary>
    public static class ModuleNames
    {
        public static string Of(string id)
        {
            switch (id)
            {
                case ModuleIds.NbtEvo:
                    return "NBT Companion";
                case ModuleIds.NbtClassic:
                    return "NBT Companion Classic";
                case ModuleIds.Entry:
                    return "Entry Plus";
                case ModuleIds.Mgu:
                    return "MGU Plus";
                case ModuleIds.CarImage:
                    return "Car Image Plus";
                default:
                    return id;
            }
        }
    }

    /// <summary>
    /// Choices made by the user on this PC for units not in the table (key: first HWEL and BTLD of the SVK).
    /// Only a proposal for the next time: every module is still opened by the user.
    /// </summary>
    public static class Learned
    {
        private static readonly object Gate = new object();

        public sealed class Entry
        {
            public string Module { get; set; } = "";
            public string Vin { get; set; } = "";
            public DateTime When { get; set; }
        }

        private static Dictionary<string, Entry> Load()
        {
            try
            {
                if (File.Exists(AppPaths.LearnedFile))
                {
                    return JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(AppPaths.LearnedFile))
                        ?? new Dictionary<string, Entry>();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                Log.Write("learned-units.json not readable: " + ex.Message);
            }
            return new Dictionary<string, Entry>();
        }

        public static string? Get(string key)
        {
            if (key.Length == 0)
            {
                return null;
            }
            lock (Gate)
            {
                return Load().TryGetValue(key, out Entry? e) && ModuleIds.All.Contains(e.Module) ? e.Module : null;
            }
        }

        public static void Remember(string key, string module, string vin)
        {
            if (key.Length == 0)
            {
                return;
            }
            lock (Gate)
            {
                Dictionary<string, Entry> all = Load();
                all[key] = new Entry { Module = module, Vin = vin, When = DateTime.Now };
                var opt = new JsonSerializerOptions { WriteIndented = true };
                File.WriteAllText(AppPaths.LearnedFile, JsonSerializer.Serialize(all, opt), new UTF8Encoding(false));
            }
            Log.Write("Choice remembered for " + key + ": " + ModuleNames.Of(module));
        }
    }
}
