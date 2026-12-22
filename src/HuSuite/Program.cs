using System;
using System.Diagnostics;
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

        private static ApplicationContext _context = null!;
        private static Settings _settings = null!;

        /// <summary>Mutex of the single app whose module is open: the single app refuses to start while the suite holds it.</summary>
        private static Mutex? _moduleMutex;

        private static bool _restart;

        [STAThread]
        private static void Main(string[] args)
        {
            using var single = new Mutex(true, MutexName, out bool first);
            bool waitPrevious = Array.IndexOf(args, SuiteUpdate.UpdatedArg) >= 0 || Array.IndexOf(args, RestartArg) >= 0;
            if (!first && waitPrevious)
            {
                // started by the self-update or by "back to HU Suite Plus": the previous instance is closing, wait for it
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
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                Log.Write("ERROR (UI): " + e.Exception);
                MessageBox.Show(e.Exception.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("ERROR: " + e.ExceptionObject);

            var home = new SuiteForm(_settings, OpenModule);
            _context = new ApplicationContext(home);
            Application.Run(_context);

            _moduleMutex?.Dispose();
            if (_restart)
            {
                // the mutex of the suite is released when Main ends: the new instance waits for it (RestartArg)
                string? exe = Environment.ProcessPath;
                if (exe != null)
                {
                    Process.Start(new ProcessStartInfo(exe, RestartArg) { UseShellExecute = false });
                }
            }
        }

        /// <summary>
        /// Opens a module in place of the home page. The module window becomes the main window of the process; the
        /// home page is closed. When the module is closed the user chooses: back to the home page (a new, clean
        /// instance of the suite: nothing of the module keeps running in the background) or exit.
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
            home?.Close();
            return true;
        }
    }
}
