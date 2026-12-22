using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using HuSuite.Core;
using NbtCompanion.UI;

namespace HuSuite.UI
{
    /// <summary>
    /// Home of the suite: header, state bar, "Connected car" card (what the head unit's SVK says), one tile per module
    /// with the same layout and the action always in the same place, complete log at the bottom.
    /// The look is the one of the single apps: the suite uses NBT Companion's Theme and controls as they are.
    /// </summary>
    public sealed partial class SuiteForm : Form
    {
        private const int DetectIntervalMs = 4000;

        private readonly Settings _settings;
        private readonly Func<ModuleSpec, bool> _open;
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = DetectIntervalMs };
        /// <summary>Log blocks written before the window is on screen: shown as soon as it is.</summary>
        private readonly List<string> _early = new List<string>();
        private bool _ready;
        private Detection? _last;
        private string _lastLogged = "";
        private volatile bool _detecting;
        private bool _busy;
        private RemoteForm? _remote;

        private LogView _log = null!;
        private BusyBar _busyBar = null!;
        private Chip _stNet = null!;
        private Chip _stCar = null!;
        private Chip _stUnit = null!;
        private Chip _stModule = null!;
        private Label _carText = null!;
        private Label _carSvk = null!;
        private readonly Dictionary<string, ModuleTile> _tiles = new Dictionary<string, ModuleTile>();

        /// <param name="open">Opens a module (returns false when it was not opened).</param>
        public SuiteForm(Settings settings, Func<ModuleSpec, bool> open)
        {
            Theme.Init();
            _settings = settings;
            _open = open;
            Text = AppInfo.Name + " " + AppInfo.Version + " by DeathWalkeR";
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterScreen;
            StartSize();
            Theme.DarkTitleBar(this);
            try
            {
                if (Environment.ProcessPath != null)
                {
                    Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
                }
            }
            catch (Exception)
            {
                // default icon
            }
            Log.Line += OnLogLine;
            BuildUi();
            Log.Write(AppInfo.Name + " " + AppInfo.Version + " started. Complete log: " + Log.FilePath);
            foreach (ModuleSpec m in ModuleCatalog.All)
            {
                Log.Write("Module " + m.Name + (m.Available ? " " + m.Version + " (" + m.Repo + ")" : ": not in the suite yet"));
            }
            _timer.Tick += (s, e) => DetectTick();
            Shown += (s, e) => FitToScreen();
            Shown += (s, e) =>
            {
                // lines written before the window was on screen (a ListBox fed before its handle exists drops them)
                List<string> early;
                lock (_early)
                {
                    _ready = true;
                    early = new List<string>(_early);
                    _early.Clear();
                }
                foreach (string block in early)
                {
                    OnLogLine(block);
                }
                DetectTick();
                _timer.Start();
                RunTask(L.T("Controllo aggiornamenti di HU Suite Plus", "HU Suite Plus update check"), () => CheckUpdate(false));
            };
            FormClosed += (s, e) =>
            {
                _timer.Stop();
                _timer.Dispose();
                Log.Line -= OnLogLine;
            };
        }

        /// <summary>Stops the detection for good (a module is being opened in its place).</summary>
        public void StopDetection()
        {
            _timer.Stop();
        }

        // ------------------------------------------------------------------ layout

        private void BuildUi()
        {
            SuspendLayout();
            Controls.Clear();
            _tiles.Clear();

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                BackColor = Theme.Back,
                Padding = new Padding(0),
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(HeaderHeight)));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(BusyHeight)));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(StateHeight)));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(LogStart)));
            root.SizeChanged += (s, e) => PlaceLog(root);

            root.Controls.Add(BuildHeader(), 0, 0);

            _busyBar = new BusyBar { Dock = DockStyle.Fill, Margin = new Padding(0) };
            root.Controls.Add(_busyBar, 0, 1);

            var state = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.Back,
                Padding = Theme.P(16, 10, 0, 0),
                WrapContents = false,
                Margin = new Padding(0),
            };
            _stNet = new Chip();
            _stCar = new Chip();
            _stUnit = new Chip();
            _stModule = new Chip();
            state.Controls.AddRange(new Control[] { _stNet, _stCar, _stUnit, _stModule });
            root.Controls.Add(state, 0, 2);

            root.Controls.Add(BuildCenter(), 0, 3);
            root.Controls.Add(BuildLog(), 0, 4);

            Controls.Add(root);
            ShowDetection(_last);
            ResumeLayout(true);
        }

        private Control BuildHeader()
        {
            var header = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Margin = new Padding(0) };
            var logo = new PictureBox
            {
                Size = Theme.S(46, 46),
                Location = new Point(Theme.S(14), Theme.S(9)),
                SizeMode = PictureBoxSizeMode.Zoom,
                Image = ModuleCatalog.Resource(typeof(SuiteForm).Assembly, "HuSuite.png"),
            };
            header.Controls.Add(logo);
            var title = Theme.Label(AppInfo.Name, Theme.Heading);
            title.Location = new Point(Theme.S(68), Theme.S(9));
            header.Controls.Add(title);
            var version = Theme.Label(AppInfo.Version + "  by DeathWalkeR", Theme.Small, Theme.Dim);
            version.Location = new Point(Theme.S(70), Theme.S(37));
            header.Controls.Add(version);
            var sub = Theme.Label(L.T("Riconosce la testata collegata col cavo ENET e apre il programma giusto",
                "Recognises the head unit connected with the ENET cable and opens the right program"), Theme.Small, Theme.Dim);
            sub.Location = new Point(Theme.S(68) + Math.Max(title.PreferredWidth, version.PreferredWidth) + Theme.S(34), Theme.S(23));
            header.Controls.Add(sub);
            var lang = Theme.Button(L.English ? "Italiano" : "English");
            lang.MinimumSize = Theme.S(100, 34);
            lang.Click += (s, e) =>
            {
                if (_busy)
                {
                    return;
                }
                L.English = !L.English;
                _settings.Language = L.English ? "en" : "it";
                _settings.Save();
                var lines = new List<(string text, Color color)>(_log.Lines);
                BuildUi();
                _log.SetLines(lines);
                FitToScreen();
            };
            header.Controls.Add(lang);
            var upd = Theme.Button(L.T("Aggiornamenti", "Updates"));
            upd.MinimumSize = Theme.S(130, 34);
            upd.Click += (s, e) => RunTask(L.T("Controllo aggiornamenti di HU Suite Plus", "HU Suite Plus update check"), () => CheckUpdate(true));
            header.Controls.Add(upd);
            var remote = Theme.Button(L.T("Sessione remota", "Remote session"));
            remote.MinimumSize = Theme.S(150, 34);
            remote.Click += (s, e) => OpenRemote();
            header.Controls.Add(remote);
            header.Resize += (s, e) =>
            {
                lang.Location = new Point(header.Width - lang.Width - Theme.S(18), Theme.S(15));
                upd.Location = new Point(lang.Left - upd.Width - Theme.S(10), Theme.S(15));
                remote.Location = new Point(upd.Left - remote.Width - Theme.S(10), Theme.S(15));
            };
            _headerNeed = () => sub.Left + sub.PreferredWidth + Theme.S(20) + Theme.S(10) * 2 + Theme.S(18)
                + remote.GetPreferredSize(Size.Empty).Width + upd.GetPreferredSize(Size.Empty).Width + lang.GetPreferredSize(Size.Empty).Width;
            return header;
        }

        private Control BuildCenter()
        {
            var center = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = Theme.Back,
                Padding = Theme.P(16, 4, 16, 6),
                Margin = new Padding(0),
            };
            center.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            center.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(CarHeight)));
            center.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            // connected car
            var car = new Card { Dock = DockStyle.Fill, Margin = Theme.P(0, 0, 0, 10) };
            var carGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Theme.Panel };
            carGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            carGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            carGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            carGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            carGrid.Controls.Add(Theme.Label(L.T("Auto collegata", "Connected car"), Theme.Bold, Theme.Dim), 0, 0);
            _carText = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Text, Font = Theme.Body, AutoSize = false, Margin = Theme.P(0, 2, 0, 2) };
            carGrid.Controls.Add(_carText, 0, 1);
            _carSvk = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Dim, Font = Theme.Mono, AutoSize = false, Height = Theme.S(22), AutoEllipsis = true, Margin = Theme.P(0, 0, 0, 4) };
            carGrid.Controls.Add(_carSvk, 0, 2);
            var carButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Panel, Margin = new Padding(0) };
            var again = Theme.Button(L.T("Rileva di nuovo", "Detect again"));
            again.Click += (s, e) =>
            {
                _last = null;
                _lastLogged = "";
                DetectTick();
            };
            var units = Theme.Button(L.T("Apri cartella identificazioni", "Open identifications folder"));
            units.Click += (s, e) => OpenFolder(AppPaths.Units);
            carButtons.Controls.Add(again);
            carButtons.Controls.Add(units);
            carGrid.Controls.Add(carButtons, 0, 3);
            car.Controls.Add(carGrid);
            center.Controls.Add(car, 0, 0);

            // modules
            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = ModuleCatalog.All.Count,
                RowCount = 1,
                BackColor = Theme.Back,
                Margin = new Padding(0),
            };
            for (int i = 0; i < ModuleCatalog.All.Count; i++)
            {
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / ModuleCatalog.All.Count));
            }
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < ModuleCatalog.All.Count; i++)
            {
                ModuleSpec m = ModuleCatalog.All[i];
                var tile = new ModuleTile(m)
                {
                    Dock = DockStyle.Fill,
                    Margin = Theme.P(i == 0 ? 0 : 6, 0, i == ModuleCatalog.All.Count - 1 ? 0 : 6, 0),
                };
                tile.Action.Click += (s, e) => OnTileAction(m);
                _tiles[m.Id] = tile;
                grid.Controls.Add(tile, i, 0);
            }
            center.Controls.Add(grid, 0, 1);
            return center;
        }

        private Control BuildLog()
        {
            var logOuter = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back, Padding = Theme.P(16, 6, 16, 14), Margin = new Padding(0) };
            var logCard = new Card { Dock = DockStyle.Fill, Padding = Theme.P(14, 8, 14, 12) };
            _log = new LogView { Dock = DockStyle.Fill };
            var logBar = new TableLayoutPanel { Dock = DockStyle.Top, Height = Theme.S(46), ColumnCount = 2, BackColor = Theme.Panel };
            logBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            logBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var logTitle = Theme.Label(L.T("Log completo", "Complete log"), Theme.Bold, Theme.Dim);
            logTitle.Anchor = AnchorStyles.Left;
            logBar.Controls.Add(logTitle, 0, 0);
            var openLog = Theme.Button(L.T("Apri cartella dei log", "Open log folder"));
            openLog.Click += (s, e) => OpenFolder(AppPaths.Logs);
            var clear = Theme.Button(L.T("Pulisci finestra", "Clear window"));
            clear.Click += (s, e) => _log.ClearLines();
            var logButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Panel, Margin = Theme.P(0, 2, 0, 0) };
            logButtons.Controls.Add(openLog);
            logButtons.Controls.Add(clear);
            logBar.Controls.Add(logButtons, 1, 0);
            logCard.Controls.Add(new Frame(_log) { Dock = DockStyle.Fill });
            logCard.Controls.Add(logBar);
            logOuter.Controls.Add(logCard);
            return logOuter;
        }

        // ------------------------------------------------------------------ detection

        /// <summary>Every 4 s, in the background: adapters, vehicle announcement, SVK (only for a car not read yet).</summary>
        private void DetectTick()
        {
            if (_detecting || _busy)
            {
                return;
            }
            _detecting = true;
            Detection? previous = _last;
            Task.Run(() =>
            {
                Detection d;
                try
                {
                    d = Detector.Run(previous);
                }
                catch (Exception ex)
                {
                    d = new Detection
                    {
                        State = DetectState.NoGateway,
                        It = "Rilevamento non riuscito: " + ex.Message,
                        En = "Detection failed: " + ex.Message,
                    };
                    Log.Write("ERROR detection: " + ex);
                }
                finally
                {
                    _detecting = false;
                }
                if (IsDisposed)
                {
                    return;
                }
                try
                {
                    BeginInvoke(new Action(() => ShowDetection(d)));
                }
                catch (InvalidOperationException)
                {
                    // window closed meanwhile
                }
            });
        }

        private void ShowDetection(Detection? d)
        {
            if (IsDisposed || _carText == null)
            {
                return;
            }
            _last = d;
            if (d != null && d.En != _lastLogged && d.State != DetectState.Read)
            {
                _lastLogged = d.En;
                Log.Write(d.En);
            }
            if (d != null && d.State == DetectState.Read)
            {
                _lastLogged = d.En;
            }

            List<System.Net.IPAddress> ll = d == null ? new List<System.Net.IPAddress>() : Discovery.LinkLocalAddresses();
            _stNet.Text = L.T("Rete: ", "Network: ") + (ll.Count > 0 ? string.Join(", ", ll) : L.T("nessun 169.254.x.x", "no 169.254.x.x"));
            _stNet.ForeColor = ll.Count > 0 ? Theme.Good : Theme.Warn;
            Gateway? gw = d?.Gateway;
            _stCar.Text = L.T("Auto: ", "Car: ") + (gw != null ? (gw.Vin.Length > 0 ? L.T("telaio ", "VIN ") + gw.Vin : gw.Ip) : L.T("non trovata", "not found"));
            _stCar.ForeColor = gw != null ? Theme.Good : Theme.Dim;
            Svk? svk = d?.Reading?.Svk;
            _stUnit.Text = L.T("Testata: ", "Head unit: ") + (svk != null ? d!.Key.Replace(";", "  ") : d?.State == DetectState.NoSvk ? L.T("non letta", "not read") : "-");
            _stUnit.ForeColor = svk != null ? Theme.Good : d?.State == DetectState.NoSvk ? Theme.Warn : Theme.Dim;
            string? proposed = d?.Proposed;
            _stModule.Text = L.T("Modulo: ", "Module: ") + (proposed != null ? ModuleNames.Of(proposed) : svk != null ? L.T("da scegliere", "to be chosen") : "-");
            _stModule.ForeColor = proposed != null ? Theme.Good : svk != null ? Theme.Warn : Theme.Dim;

            _carText.Text = d == null ? L.T("Ricerca dell'auto in corso...", "Looking for the car...") : d.Text;
            _carSvk.Text = svk != null ? "SVK: " + svk.Summary() : "";

            foreach (ModuleSpec m in ModuleCatalog.All)
            {
                _tiles[m.Id].SetState(StateOf(m, d));
            }
        }

        private static TileState StateOf(ModuleSpec m, Detection? d)
        {
            if (!m.Available)
            {
                return d?.Proposed == m.Id ? TileState.ProposedNotYet : TileState.NotYet;
            }
            if (d == null || d.State != DetectState.Read)
            {
                return TileState.NoCar;
            }
            if (d.Proposed == m.Id)
            {
                return TileState.Proposed;
            }
            if (m.ExtraFor.Length > 0)
            {
                return FitsUnit(m, d) ? TileState.Extra : TileState.NotForThisUnit;
            }
            return d.Candidates.Contains(m.Id) ? TileState.Possible : TileState.NotForThisUnit;
        }

        /// <summary>
        /// The module fits the identification. An extra program fits where its module does, unless the choice remembered
        /// for this unit is another module.
        /// </summary>
        private static bool FitsUnit(ModuleSpec m, Detection d)
        {
            return m.ExtraFor.Length == 0
                ? d.Candidates.Contains(m.Id)
                : d.Candidates.Contains(m.ExtraFor) && (d.Proposed == null || d.Proposed == m.ExtraFor);
        }

        // ------------------------------------------------------------------ actions

        /// <summary>One remote session window at a time, beside the home page (the log stays visible here).</summary>
        private void OpenRemote()
        {
            if (_remote != null && !_remote.IsDisposed)
            {
                _remote.Activate();
                return;
            }
            Log.Write("Remote session window opened");
            _remote = new RemoteForm();
            _remote.FormClosed += (s, e) => _remote = null;
            _remote.Show(this);
        }

        private void OnTileAction(ModuleSpec m)
        {
            if (_busy)
            {
                return;
            }
            if (!m.Available)
            {
                OpenUrl("https://github.com/" + m.Repo + "/releases");
                return;
            }
            Detection? d = _last;
            if (d != null && d.State == DetectState.Read && !FitsUnit(m, d))
            {
                DialogResult r = MessageBox.Show(this,
                    L.T("Secondo l'identificazione letta dalla testata, " + m.Name + " non e' il programma per questa unita'.\n\n", "According to the identification read from the head unit, " + m.Name + " is not the program for this unit.\n\n")
                    + d.Text + "\n\n" + L.T("Aprirlo lo stesso?", "Open it anyway?"),
                    AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (r != DialogResult.Yes)
                {
                    return;
                }
                Log.Write("User opens " + m.Name + " although the identification does not point to it");
            }
            _timer.Stop();
            if (!_open(m))
            {
                _timer.Start();
                return;
            }
            if (m.ExtraFor.Length == 0 && d != null && d.State == DetectState.Read && d.Match != DetectMatch.Known && d.Gateway != null)
            {
                Learned.Remember(d.Key, m.Id, d.Gateway.Vin);
            }
        }

        private void CheckUpdate(bool userAsked)
        {
            SuiteUpdate.Available? up;
            try
            {
                up = SuiteUpdate.Check();
            }
            catch (StepException ex)
            {
                Log.Write("HU Suite Plus update check failed: " + ex.Message);
                if (userAsked)
                {
                    throw;
                }
                return;
            }
            if (up == null)
            {
                Log.Write("HU Suite Plus " + AppInfo.Version + ": no newer version published");
                return;
            }
            Log.Write("HU Suite Plus " + up.Version + " available (" + up.Release.Published.ToString("yyyy-MM-dd") + ")");
            bool yes = (bool)Invoke(new Func<bool>(() => MessageBox.Show(this,
                L.T("E' disponibile HU Suite Plus ", "HU Suite Plus ") + up.Version + L.T(" (in uso: ", " is available (running: ") + AppInfo.Version + ").\n\n"
                + (up.Release.Body.Length > 0 ? up.Release.Body + "\n\n" : "")
                + L.T("Scarico, controllo lo SHA-256 e riavvio il programma aggiornato?", "Download, check the SHA-256 and restart the updated program?"),
                AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1) == DialogResult.Yes));
            if (!yes)
            {
                Log.Write("Update postponed by the user");
                return;
            }
            SuiteUpdate.Apply(up);
            BeginInvoke(new Action(Close));
        }

        /// <summary>One task at a time, in the background; errors in the log and, for the user's own clicks, on screen.</summary>
        private void RunTask(string title, Action work)
        {
            if (_busy)
            {
                return;
            }
            _busy = true;
            _busyBar.Running = true;
            Task.Run(() =>
            {
                try
                {
                    work();
                }
                catch (StepException ex)
                {
                    Log.Write("ERROR " + title + ": " + ex.Message);
                    ShowError(ex.Message);
                }
                catch (Exception ex)
                {
                    Log.Write("ERROR " + title + ": " + ex);
                    ShowError(ex.Message);
                }
                finally
                {
                    if (!IsDisposed)
                    {
                        try
                        {
                            BeginInvoke(new Action(() =>
                            {
                                _busy = false;
                                _busyBar.Running = false;
                            }));
                        }
                        catch (InvalidOperationException)
                        {
                            // window closed meanwhile
                        }
                    }
                }
            });
        }

        private void ShowError(string text)
        {
            if (IsDisposed)
            {
                return;
            }
            try
            {
                BeginInvoke(new Action(() => MessageBox.Show(this, text, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error)));
            }
            catch (InvalidOperationException)
            {
                // window closed meanwhile
            }
        }

        private void OnLogLine(string block)
        {
            if (IsDisposed)
            {
                return;
            }
            lock (_early)
            {
                if (!_ready)
                {
                    _early.Add(block);
                    return;
                }
            }
            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke(new Action<string>(OnLogLine), block);
                }
                catch (InvalidOperationException)
                {
                    // window closed meanwhile
                }
                return;
            }
            if (_log == null || _log.IsDisposed)
            {
                return;
            }
            bool bad = block.Contains("ERROR") || block.Contains("FAILED");
            Color color = bad ? Theme.Bad : Theme.Text;
            _log.BeginUpdate();
            foreach (string line in block.Replace("\r\n", "\n").TrimEnd('\n').Split('\n'))
            {
                _log.AddLine(line, color);
            }
            _log.EndUpdate();
        }

        private static void OpenFolder(string path)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
        }

        private static void OpenUrl(string url)
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }
}
