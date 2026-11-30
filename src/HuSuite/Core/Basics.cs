using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HuSuite.Core
{
    /// <summary>Interface language of the suite: every visible text is written as T("italiano", "english").</summary>
    public static class L
    {
        public static bool English { get; set; }

        public static string T(string it, string en)
        {
            return English ? en : it;
        }

        /// <summary>First start: Italian on an Italian Windows, English everywhere else.</summary>
        public static string DefaultLanguage()
        {
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "it" ? "it" : "en";
        }
    }

    public static class AppInfo
    {
        public const string Name = "HU Suite Plus";

        public static string Version
        {
            get
            {
                var a = Assembly.GetExecutingAssembly();
                var info = a.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
                if (info != null && !string.IsNullOrEmpty(info.InformationalVersion))
                {
                    return info.InformationalVersion;
                }
                return a.GetName().Version?.ToString(3) ?? "?";
            }
        }

        public static string UserAgent
        {
            get { return "HU-Suite-Plus/" + Version; }
        }
    }

    /// <summary>
    /// Folders of the suite on the PC. The modules keep their own folders (the same ones as the single apps), so
    /// backups, settings and logs of a car are the same whether the module runs alone or inside the suite.
    /// </summary>
    public static class AppPaths
    {
        public static string Root
        {
            get
            {
                string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HU-Suite-Plus");
                Directory.CreateDirectory(p);
                return p;
            }
        }

        public static string Sub(string name)
        {
            string p = Path.Combine(Root, name);
            Directory.CreateDirectory(p);
            return p;
        }

        public static string Logs { get { return Sub("logs"); } }

        /// <summary>Identification of every unit read (VIN, SVK): files to send for the table of known units.</summary>
        public static string Units
        {
            get
            {
                string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "HU-Suite-Plus", "units");
                Directory.CreateDirectory(p);
                return p;
            }
        }

        public static string SettingsFile { get { return Path.Combine(Root, "settings.json"); } }
        public static string LearnedFile { get { return Path.Combine(Root, "learned-units.json"); } }
    }

    /// <summary>Complete log of the suite, on screen and in a file.</summary>
    public static class Log
    {
        private static readonly object Gate = new object();
        private static string? _file;

        public static event Action<string>? Line;

        public static string FilePath
        {
            get
            {
                lock (Gate)
                {
                    if (_file == null)
                    {
                        _file = Path.Combine(AppPaths.Logs, "hu-suite-plus-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
                    }
                    return _file;
                }
            }
        }

        public static void Write(string text)
        {
            string clean = text.Replace("\r\n", "\n").Replace('\r', '\n');
            string stamp = DateTime.Now.ToString("HH:mm:ss");
            var sb = new StringBuilder();
            foreach (string part in clean.Split('\n'))
            {
                sb.Append(stamp).Append("  ").Append(part).Append(Environment.NewLine);
            }
            string block = sb.ToString();
            lock (Gate)
            {
                File.AppendAllText(FilePath, block, new UTF8Encoding(false));
            }
            Line?.Invoke(block);
        }

        public static void Section(string title)
        {
            Write("==== " + title + " ====");
        }
    }

    public static class Hash
    {
        public static string Sha256(byte[] data)
        {
            return Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        }
    }

    public sealed class Settings
    {
        public string Language { get; set; } = "";

        public static Settings Load()
        {
            try
            {
                if (File.Exists(AppPaths.SettingsFile))
                {
                    var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(AppPaths.SettingsFile));
                    if (s != null)
                    {
                        return s;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("settings.json not readable, using the initial values: " + ex.Message);
            }
            return new Settings();
        }

        public void Save()
        {
            var opt = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(this, opt), new UTF8Encoding(false));
        }
    }

    /// <summary>Error with a message meant for the user (already in the current language).</summary>
    public sealed class StepException : Exception
    {
        public StepException(string message) : base(message)
        {
        }
    }

    /// <summary>Hex text "62 F1 01 ..." of a byte array, for the log.</summary>
    public static class Hex
    {
        public static string Of(byte[] data, int max = 4096)
        {
            int n = Math.Min(data.Length, max);
            var sb = new StringBuilder(n * 3);
            for (int i = 0; i < n; i++)
            {
                if (i > 0)
                {
                    sb.Append(' ');
                }
                sb.Append(data[i].ToString("X2"));
            }
            if (data.Length > n)
            {
                sb.Append(" ... (" + data.Length + " bytes)");
            }
            return sb.ToString();
        }
    }
}
