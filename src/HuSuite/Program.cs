using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using HuSuite.Core;
using HuSuite.UI;

namespace HuSuite
{
    internal static class Program
    {
        private const string MutexName = "HU-Suite-Plus-DeathWalkeR";

        /// <summary>Started again by the suite itself to go back to the home page after a module.</summary>
        private const string RestartArg = "--home";

        /// <summary>Started again by the suite itself to open a module with its own scale mode; the module's id follows.</summary>
        private const string ModuleArg = "--module";

        private static ApplicationContext _context = null!;
        private static Settings _settings = null!;

        /// <summary>Mutex of the single app whose module is open: the single app refuses to start while the suite holds it.</summary>
        private static Mutex? _moduleMutex;

        private static bool _restart;

        /// <summary>Id of the module to open in the next instance (ModuleSpec.ScaledByWindows).</summary>
        private static string _nextModule = "";

        /// <summary>This instance was started to open one module, without the home page.</summary>
        private static bool _direct;

        [STAThread]
        private static void Main(string[] args)
        {
            using var single = new Mutex(true, MutexName, out bool first);
            bool waitPrevious = Array.IndexOf(args, SuiteUpdate.UpdatedArg) >= 0 || Array.IndexOf(args, RestartArg) >= 0
                || Array.IndexOf(args, ModuleArg) >= 0;
            if (!first && waitPrevious)
            {
                // started by the self-update or by the suite itself: the previous instance is closing, wait for it
                try
                {
                    first = single.WaitOne(TimeSpan.FromSeconds(30));
                }
                catch (AbandonedMutexException)
                {
                    first = true;
                }
            }
            _settings = Settings.Load();
            L.English = (_settings.Language.Length > 0 ? _settings.Language : L.DefaultLanguage()) == "en";
            if (!first)
            {
                MessageBox.Show(AppInfo.Name + L.T(" e' gia' aperto.", " is already open."), AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            SuiteUpdate.Cleanup();
            int at = Array.IndexOf(args, ModuleArg);
            ModuleSpec? direct = at >= 0 && at + 1 < args.Length ? ModuleCatalog.All.FirstOrDefault(m => m.Id == args[at + 1]) : null;
            _direct = direct != null;
            Application.SetHighDpiMode(direct != null && direct.ScaledByWindows ? HighDpiMode.DpiUnawareGdiScaled : HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                Log.Write("ERROR (UI): " + e.Exception);
                MessageBox.Show(e.Exception.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("ERROR: " + e.ExceptionObject);

            if (direct != null)
            {
                _context = new ApplicationContext();
                if (OpenModule(direct))
                {
                    Application.Run(_context);
                }
                else
                {
                    // the reason was shown: back to the home page
                    _restart = true;
                }
            }
            else
            {
                _context = new ApplicationContext(new SuiteForm(_settings, OpenModule));
                Application.Run(_context);
            }

            _moduleMutex?.Dispose();
            if (_restart || _nextModule.Length > 0)
            {
                // the mutex of the suite is released when Main ends: the new instance waits for it (RestartArg, ModuleArg)
                string? exe = Environment.ProcessPath;
                if (exe != null)
                {
                    Process.Start(new ProcessStartInfo(exe, _nextModule.Length > 0 ? ModuleArg + " " + _nextModule : RestartArg) { UseShellExecute = false });
                }
            }
        }

        /// <summary>
        /// Opens a module in place of the home page. The module window becomes the main window of the process; the
        /// home page is closed. When the module is closed the user chooses: back to the home page (a new, clean
        /// instance of the suite: nothing of the module keeps running in the background) or exit.
        /// A module scaled by Windows is opened the same way by a new instance, started when this one ends.
        /// </summary>
        private static bool OpenModule(ModuleSpec m)
        {
            if (m.Create == null)
            {
                return false;
            }
            if (m.MutexName.Length > 0)
            {
                var mx = new Mutex(true, m.MutexName, out bool created);
                if (!created)
                {
                    mx.Dispose();
                    Log.Write(m.Name + " not opened: the single app is open");
                    MessageBox.Show(L.T(m.Name + " e' gia' aperto come programma singolo. Chiudilo prima di aprirlo nella suite: due programmi non devono lavorare insieme sulla stessa testata.",
                        m.Name + " is already open as a single program. Close it before opening it in the suite: two programs must not work on the same head unit together."),
                        AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return false;
                }
                _moduleMutex = mx;
            }
            if (m.ScaledByWindows && !_direct)
            {
                // free again for the new instance, which takes it before it opens the module
                _moduleMutex?.Dispose();
                _moduleMutex = null;
                _nextModule = m.Id;
                Log.Write(m.Name + " " + m.Version + ": opened by a new instance of the suite, scaled by Windows");
                if (_context.MainForm is SuiteForm open)
                {
                    open.StopDetection();
                    open.Close();
                }
                return true;
            }
            Form form;
            try
            {
                m.SetEnglish?.Invoke(L.English);
                // NBT Companion shares the theme with the home page: it computes its own fit from full size
                NbtCompanion.UI.Theme.SetZoom(1f);
                Log.Write("Opening " + m.Name + " " + m.Version + " (language " + (L.English ? "en" : "it") + ")");
                form = m.Create();
            }
            catch (Exception ex)
            {
                Log.Write("ERROR opening " + m.Name + ": " + ex);
                _moduleMutex?.Dispose();
                _moduleMutex = null;
                MessageBox.Show(m.Name + ": " + ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            form.Text = AppInfo.Name + " " + AppInfo.Version + "  |  " + form.Text;
            form.FormClosed += (s, e) =>
            {
                Log.Write(m.Name + " closed");
                form.Hide();
                DialogResult r = MessageBox.Show(
                    L.T("Tornare alla pagina iniziale di HU Suite Plus (per un'altra auto o un altro programma)?\n\nNo = chiudi HU Suite Plus.",
                        "Back to the home page of HU Suite Plus (for another car or another program)?\n\nNo = close HU Suite Plus."),
                    AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
                _restart = r == DialogResult.Yes;
                Log.Write(_restart ? "Back to the home page (new instance)" : "HU Suite Plus closed by the user");
            };
            Form? home = _context.MainForm;
            if (home is SuiteForm sf)
            {
                sf.StopDetection();
            }
            _context.MainForm = form;
            form.Show();
            if (_direct)
            {
                form.Activate();
            }
            home?.Close();
            return true;
        }
    }
}
