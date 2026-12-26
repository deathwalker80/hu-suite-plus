using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using HuSuite.Core;

namespace HuSuite.UI
{
    /// <summary>A module of the suite: one of the single apps, compiled from its own repository at a fixed commit.</summary>
    public sealed class ModuleSpec
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string UnitsIt { get; set; } = "";
        public string UnitsEn { get; set; } = "";
        public string Version { get; set; } = "";
        public string Repo { get; set; } = "";

        /// <summary>Mutex of the single app: while it is open the suite does not open the same module, and the reverse.</summary>
        public string MutexName { get; set; } = "";

        /// <summary>
        /// Empty for the modules the detection points to. For an extra program: the module whose units it works on.
        /// </summary>
        public string ExtraFor { get; set; } = "";

        /// <summary>Never tried in a car: said on the tile, next to the version.</summary>
        public bool Untried { get; set; }

        /// <summary>
        /// The window is laid out for 96 dpi and leaves the scale to Windows (DpiUnawareGdiScaled), a mode a process takes
        /// once at its start: the suite opens the module in a new instance of itself instead of in place of the home page.
        /// </summary>
        public bool ScaledByWindows { get; set; }

        /// <summary>Null: the module is not in the suite yet.</summary>
        public Func<Form>? Create { get; set; }

        /// <summary>Writes the suite language into the module's own settings before its window is built.</summary>
        public Action<bool>? SetEnglish { get; set; }

        public Func<Image?> Logo { get; set; } = () => null;

        public bool Available
        {
            get { return Create != null; }
        }

        public string Units
        {
            get { return L.T(UnitsIt, UnitsEn); }
        }
    }

    public static class ModuleCatalog
    {
        public static readonly List<ModuleSpec> All = new List<ModuleSpec>
        {
            new ModuleSpec
            {
                Id = ModuleIds.NbtEvo,
                Name = "NBT Companion",
                UnitsIt = "NBT EVO (ID4 / ID5 / ID6) - BMW, MINI, Toyota Supra",
                UnitsEn = "NBT EVO (ID4 / ID5 / ID6) - BMW, MINI, Toyota Supra",
                Version = AssemblyVersion(typeof(NbtCompanion.UI.MainForm).Assembly),
                Repo = "deathwalker80/nbt-companion",
                MutexName = "NBT-Companion-DeathWalkeR",
                Create = () => new NbtCompanion.UI.MainForm(),
                SetEnglish = en =>
                {
                    NbtCompanion.Core.Settings s = NbtCompanion.Core.Settings.Load();
                    s.Language = en ? "en" : "it";
                    s.Save();
                },
                Logo = () => Resource(typeof(NbtCompanion.UI.MainForm).Assembly, "NbtCompanion.png"),
            },
            new ModuleSpec
            {
                Id = ModuleIds.NbtClassic,
                Name = "NBT Companion Classic",
                UnitsIt = "NBT originale (2013-2016) - BMW, MINI",
                UnitsEn = "Original NBT (2013-2016) - BMW, MINI",
                Version = AssemblyVersion(typeof(NbtClassic.UI.MainForm).Assembly),
                Repo = "deathwalker80/nbt-companion-classic",
                MutexName = "NBT-Companion-Classic-DeathWalkeR",
                Create = () => new NbtClassic.UI.MainForm(),
                SetEnglish = en =>
                {
                    NbtClassic.Core.Settings s = NbtClassic.Core.Settings.Load();
                    s.Language = en ? "en" : "it";
                    s.Save();
                },
                Logo = () => Resource(typeof(NbtClassic.UI.MainForm).Assembly, "NbtClassic.png"),
            },
            new ModuleSpec
            {
                Id = ModuleIds.Entry,
                Name = "Entry Plus",
                UnitsIt = "EntryNav2 / Entry Evo - BMW, MINI",
                UnitsEn = "EntryNav2 / Entry Evo - BMW, MINI",
                Version = AssemblyVersion(typeof(EntryPlus.UI.MainForm).Assembly),
                Repo = "deathwalker80/entry-plus",
                MutexName = "Entry-Plus-DeathWalkeR",
                Create = () => new EntryPlus.UI.MainForm(),
                SetEnglish = en =>
                {
                    EntryPlus.Core.Settings s = EntryPlus.Core.Settings.Load();
                    s.Language = en ? "en" : "it";
                    s.Save();
                },
                Logo = () => Resource(typeof(EntryPlus.UI.MainForm).Assembly, "EntryPlus.png"),
            },
            new ModuleSpec
            {
                Id = ModuleIds.Mgu,
                Name = "MGU Plus",
                UnitsIt = "MGU iDrive 7 / iDrive 8 - BMW, MINI, Toyota",
                UnitsEn = "MGU iDrive 7 / iDrive 8 - BMW, MINI, Toyota",
                Version = AssemblyVersion(typeof(MguPlus.UI.MainForm).Assembly),
                Repo = "deathwalker80/mgu-plus",
                MutexName = "MGU-Plus-DeathWalkeR",
                ScaledByWindows = true,
                Create = () => new MguPlus.UI.MainForm(),
                SetEnglish = en =>
                {
                    MguPlus.Core.Settings s = MguPlus.Core.Settings.Load();
                    s.Language = en ? "en" : "it";
                    s.Save();
                },
                Logo = () => Resource(typeof(MguPlus.UI.MainForm).Assembly, "MguPlus.png"),
            },
            new ModuleSpec
            {
                Id = ModuleIds.CarImage,
                Name = "Car Image Plus",
                UnitsIt = "Immagine dell'auto su NBT EVO (ID6) - BMW, MINI",
                UnitsEn = "Picture of the car on NBT EVO (ID6) - BMW, MINI",
                Version = AssemblyVersion(typeof(CarImagePlus.UI.MainForm).Assembly),
                Repo = "deathwalker80/car-image-plus",
                MutexName = "Car-Image-Plus-DeathWalkeR",
                ExtraFor = ModuleIds.NbtEvo,
                Untried = true,
                Create = () => new CarImagePlus.UI.MainForm(),
                SetEnglish = en =>
                {
                    CarImagePlus.Core.Settings s = CarImagePlus.Core.Settings.Load();
                    s.Language = en ? "en" : "it";
                    s.Save();
                },
                Logo = () => Resource(typeof(CarImagePlus.UI.MainForm).Assembly, "CarImagePlus.png"),
            },
        };

        private static string AssemblyVersion(Assembly a)
        {
            var info = a.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            return info?.InformationalVersion ?? a.GetName().Version?.ToString(3) ?? "?";
        }

        public static Image? Resource(Assembly a, string name)
        {
            using Stream? s = a.GetManifestResourceStream(name);
            if (s == null)
            {
                return null;
            }
            using var src = Image.FromStream(s);
            return new Bitmap(src);
        }
    }
}
