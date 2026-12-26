using System;
using System.Collections.Generic;
using System.Linq;

namespace HuSuite.Core
{
    /// <summary>One record of the SVK (Steuergeraete-Verbau-Kennung): process class, id, version a.b.c.</summary>
    public sealed class SvkRecord
    {
        /// <summary>Process classes known to MGU Plus (mgu7/diag.py SVK_TYPES).</summary>
        public static readonly Dictionary<byte, string> Types = new Dictionary<byte, string>
        {
            [1] = "HWEL",
            [5] = "CAFD",
            [6] = "BTLD",
            [8] = "SWFL",
            [13] = "SWFK",
        };

        public byte Type { get; }
        public string Name { get; }
        public uint Version { get; }
        public byte A { get; }
        public byte B { get; }
        public byte C { get; }

        public SvkRecord(byte type, uint version, byte a, byte b, byte c)
        {
            Type = type;
            Name = Types.TryGetValue(type, out string? n) ? n : "?" + type;
            Version = version;
            A = a;
            B = b;
            C = c;
        }

        public string VersionHex
        {
            get { return Version.ToString("X8"); }
        }

        public string TripText
        {
            get { return A.ToString("000") + "." + B.ToString("000") + "." + C.ToString("000"); }
        }

        public override string ToString()
        {
            return Name + " " + VersionHex + "_" + TripText;
        }
    }

    /// <summary>
    /// SVK of the head unit (UDS 22 F1 01). Parser and rules ported 1:1 from MGU Plus (mgu7/diag.py: parse_svk,
    /// Svk.find, detect_variant), so the suite reads a unit exactly as MGU Plus does.
    /// </summary>
    public sealed class Svk
    {
        public List<SvkRecord> Records { get; }

        public Svk(List<SvkRecord> records)
        {
            Records = records;
        }

        public List<SvkRecord> AllNamed(string name)
        {
            return Records.Where(r => r.Name == name).ToList();
        }

        /// <summary>The record with this name when there is exactly one (and with this id, when given), else null.</summary>
        public SvkRecord? Find(string name, string? versionHex = null)
        {
            List<SvkRecord> recs = AllNamed(name);
            if (recs.Count != 1)
            {
                return null;
            }
            if (versionHex != null && recs[0].VersionHex != versionHex)
            {
                return null;
            }
            return recs[0];
        }

        /// <summary>First record with this name, or null.</summary>
        public SvkRecord? First(string name)
        {
            return Records.FirstOrDefault(r => r.Name == name);
        }

        public string Summary()
        {
            return string.Join(", ", Records.Select(r => r.ToString()));
        }

        /// <summary>
        /// Parses the positive answer of 22 F1 01 (mgu7/diag.py parse_svk). Strict form: "62 F1 01" at the start and a
        /// body made of 8-byte records. Otherwise the first offset where two known records follow each other (class
        /// byte known, first two id bytes 00) is taken as the start. Unknown classes are skipped 8 bytes at a time.
        /// </summary>
        public static Svk Parse(byte[] payload)
        {
            if (payload == null || payload.Length == 0)
            {
                throw new SvkException("The SVK response is missing.");
            }
            int idx = IndexOf(payload, new byte[] { 0x62, 0xF1, 0x01 });
            if (idx < 0)
            {
                throw new SvkException("The SVK response does not contain 62 F1 01.");
            }
            byte[] body = payload.AsSpan(idx + 3).ToArray();
            bool strictOk = idx == 0 && body.Length % 8 == 0;
            int start = -1;
            if (strictOk)
            {
                start = 0;
            }
            else
            {
                for (int i = 0; i < body.Length - 16 + 1; i++)
                {
                    if (RecordAt(body, i) && RecordAt(body, i + 8))
                    {
                        start = i;
                        break;
                    }
                }
            }
            if (start < 0)
            {
                throw new SvkException("The SVK response contains no known record pairs.");
            }
            var records = new List<SvkRecord>();
            int p = start;
            while (p + 7 < body.Length)
            {
                if (SvkRecord.Types.ContainsKey(body[p]))
                {
                    uint version = ((uint)body[p + 1] << 24) | ((uint)body[p + 2] << 16) | ((uint)body[p + 3] << 8) | body[p + 4];
                    records.Add(new SvkRecord(body[p], version, body[p + 5], body[p + 6], body[p + 7]));
                }
                p += 8;
            }
            if (records.Count == 0)
            {
                throw new SvkException("The SVK response contains no known records.");
            }
            return new Svk(records);
        }

        private static bool RecordAt(byte[] body, int i)
        {
            return i + 7 < body.Length && SvkRecord.Types.ContainsKey(body[i]) && body[i + 1] == 0 && body[i + 2] == 0;
        }

        private static int IndexOf(byte[] data, byte[] pattern)
        {
            for (int i = 0; i + pattern.Length <= data.Length; i++)
            {
                bool ok = true;
                for (int j = 0; j < pattern.Length; j++)
                {
                    if (data[i + j] != pattern[j])
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok)
                {
                    return i;
                }
            }
            return -1;
        }
    }

    public sealed class SvkException : Exception
    {
        public SvkException(string message) : base(message)
        {
        }
    }

    /// <summary>Result of the MGU variant rule (mgu7/diag.py detect_variant).</summary>
    public sealed class MguVariant
    {
        /// <summary>"id7" when certain, otherwise null (ID8 or unknown: the user confirms).</summary>
        public string? Code { get; set; }

        /// <summary>"id7", "id8", "mgu" or null.</summary>
        public string? Family { get; set; }

        /// <summary>"sure", "partial" or "unknown".</summary>
        public string Confidence { get; set; } = "unknown";

        public string? Software { get; set; }
        public string It { get; set; } = "";
        public string En { get; set; } = "";
    }

    public static class MguRules
    {
        /// <summary>Bootloader of the MGU iDrive 7 (also ID8 BDC3, for the data so far) - mgu7/diag.py ID7_BTLD.</summary>
        public const string Id7Btld = "00003F36";

        /// <summary>MGU18 hardware (iDrive 7): seen 00005F31, 00005F32 - mgu7/diag.py MGU18_HWEL_PREFIX.</summary>
        public const string Mgu18HwelPrefix = "00005F3";

        /// <summary>Other iDrive 7 hardware, recognised only together with software 030 - mgu7/diag.py ID7_HWEL_030.</summary>
        public static readonly string[] Id7Hwel030 = { "0000786A", "0000786B", "0000786C", "0000786E", "00009537" };

        /// <summary>Port of detect_variant: same order of checks, same texts.</summary>
        public static MguVariant DetectVariant(Svk svk)
        {
            SvkRecord? btld = null;
            SvkRecord? hwel = null;
            foreach (SvkRecord r in svk.Records)
            {
                if (r.Name == "BTLD" && btld == null)
                {
                    btld = r;
                }
                if (r.Name == "HWEL" && hwel == null)
                {
                    hwel = r;
                }
            }
            int? major = btld != null ? btld.A : (int?)null;
            if (major == null)
            {
                List<SvkRecord> swfl = svk.Records.Where(r => r.Name == "SWFL").ToList();
                if (swfl.Count > 0)
                {
                    major = swfl.Max(r => (int)r.A);
                }
            }
            string? sw = btld?.TripText;
            string hwelHex = hwel != null ? hwel.VersionHex : "";
            bool isKnownMgu = svk.Records.Any(r => r.Name == "BTLD" && r.VersionHex == Id7Btld);
            if (isKnownMgu && hwelHex.StartsWith(Mgu18HwelPrefix, StringComparison.Ordinal))
            {
                return new MguVariant
                {
                    Code = "id7",
                    Family = "id7",
                    Confidence = "sure",
                    Software = sw,
                    It = "MGU iDrive 7 (MGU18, hardware " + hwelHex + ", software " + (sw ?? "?") + "): variante impostata in automatico.",
                    En = "MGU iDrive 7 (MGU18, hardware " + hwelHex + ", software " + (sw ?? "?") + "): variant set automatically.",
                };
            }
            if (isKnownMgu && Id7Hwel030.Contains(hwelHex) && major == 30)
            {
                return new MguVariant
                {
                    Code = "id7",
                    Family = "id7",
                    Confidence = "sure",
                    Software = sw,
                    It = "MGU iDrive 7 (hardware " + hwelHex + ", software " + (sw ?? "?") + "): variante impostata in automatico.",
                    En = "MGU iDrive 7 (hardware " + hwelHex + ", software " + (sw ?? "?") + "): variant set automatically.",
                };
            }
            if (major == 36)
            {
                return new MguVariant
                {
                    Family = "id8",
                    Confidence = "partial",
                    Software = sw,
                    It = "MGU iDrive 8 (software " + (sw ?? "?") + "): conferma tu se è BDC3 o BCP prima del flash.",
                    En = "MGU iDrive 8 (software " + (sw ?? "?") + "): confirm whether it is BDC3 or BCP before flashing.",
                };
            }
            if (isKnownMgu)
            {
                return new MguVariant
                {
                    Family = "mgu",
                    Confidence = "partial",
                    Software = sw,
                    It = "MGU riconosciuta (hardware " + (hwelHex.Length > 0 ? hwelHex : "?") + ", software " + (sw ?? "?") + "): conferma tu il tipo prima del flash.",
                    En = "MGU recognised (hardware " + (hwelHex.Length > 0 ? hwelHex : "?") + ", software " + (sw ?? "?") + "): confirm the type before flashing.",
                };
            }
            return new MguVariant
            {
                Confidence = "unknown",
                Software = sw,
                It = "Variante non riconosciuta dai dati: scegli tu il tipo di MGU.",
                En = "Variant not recognised from the data: choose the MGU type yourself.",
            };
        }
    }
}
