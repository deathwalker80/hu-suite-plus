using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using HuRemote;
using HuSuite.Core;
using HuSuite.Core.Remote;
using NbtCompanion.UI;

namespace HuSuite.UI
{
    /// <summary>
    /// Remote session, phase 1 (read only): the car stays at the owner's PC with HU Suite Remote Agent; from here the
    /// suite creates the invite, finds the Agent on the tailnet and reads the identification of the car and of the head
    /// unit. No module is opened remotely in this phase.
    /// </summary>
    public sealed class RemoteForm : Form
    {
        private readonly Timer _poll = new Timer { Interval = 3000 };
        private Label _tsState = null!;
        private Label _oauthState = null!;
        private TextBox _clientId = null!;
        private TextBox _clientSecret = null!;
        private TextBox _code = null!;
        private Label _codeInfo = null!;
        private Label _sessionState = null!;
        private Label _result = null!;
        private Label _svk = null!;
        private Button _create = null!;
        private Button _copy = null!;
        private Button _again = null!;
        private Button _close = null!;
        private BusyBar _busyBar = null!;
        private TableLayoutPanel _root = null!;
        private Label _note = null!;
        private ScrollPane _pane = null!;
        private readonly List<Label> _lines = new List<Label>();

        private Invite? _invite;
        private RemoteClient? _client;
        private bool _busy;

        public RemoteForm()
        {
            Text = AppInfo.Name + " " + AppInfo.Version + "  |  " + L.T("Sessione remota", "Remote session");
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterParent;
            Theme.DarkTitleBar(this);
            BuildUi();
            StartSize();
            _poll.Tick += (s, e) => Poll();
            Shown += (s, e) => RefreshTailscale();
            FormClosed += (s, e) =>
            {
                _poll.Stop();
                _poll.Dispose();
                EndSession(L.T("finestra chiusa", "window closed"));
            };
        }

        // ------------------------------------------------------------------ layout

        private void BuildUi()
        {
            var root = new TableLayoutPanel { ColumnCount = 1, RowCount = 6, BackColor = Theme.Back, Padding = Theme.P(16, 0, 16, 14) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(3)));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _busyBar = new BusyBar { Dock = DockStyle.Fill, Margin = new Padding(0) };
            root.Controls.Add(_busyBar, 0, 0);

            // 1. Tailscale on this PC + OAuth client
            var ts = NewCard(L.T("1. Tailscale su questo PC", "1. Tailscale on this PC"), out TableLayoutPanel tsGrid);
            _tsState = Line(tsGrid);
            _oauthState = Line(tsGrid);
            var fields = new TableLayoutPanel { AutoSize = true, ColumnCount = 4, BackColor = Theme.Panel, Dock = DockStyle.Fill, Margin = Theme.P(0, 4, 0, 4) };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
            _clientId = Theme.TextBox();
            _clientId.Dock = DockStyle.Fill;
            _clientSecret = Theme.TextBox();
            _clientSecret.Dock = DockStyle.Fill;
            _clientSecret.UseSystemPasswordChar = true;
            fields.Controls.Add(Theme.Label(L.T("Client ID", "Client ID"), Theme.Small, Theme.Dim), 0, 0);
            fields.Controls.Add(new Frame(_clientId) { Dock = DockStyle.Fill, Height = Theme.S(30), Margin = Theme.P(0, 0, 14, 0) }, 1, 0);
            fields.Controls.Add(Theme.Label(L.T("Segreto", "Secret"), Theme.Small, Theme.Dim), 2, 0);
            fields.Controls.Add(new Frame(_clientSecret) { Dock = DockStyle.Fill, Height = Theme.S(30), Margin = new Padding(0) }, 3, 0);
            tsGrid.Controls.Add(fields);
            var tsButtons = Buttons(tsGrid);
            var save = Theme.Button(L.T("Salva client", "Save client"));
            save.Click += (s, e) => SaveClient();
            var forget = Theme.Button(L.T("Elimina client", "Remove client"));
            forget.Click += (s, e) =>
            {
                Tailnet.ForgetCredentials();
                RefreshTailscale();
            };
            var check = Theme.Button(L.T("Controlla di nuovo", "Check again"));
            check.Click += (s, e) => RefreshTailscale();
            tsButtons.Controls.AddRange(new Control[] { save, forget, check });
            ts.Margin = Theme.P(0, 10, 0, 10);
            root.Controls.Add(ts, 0, 1);

            // 2. invite
            var inv = NewCard(L.T("2. Invito per chi e' all'auto", "2. Invite for the person at the car"), out TableLayoutPanel invGrid);
            Line(invGrid).Text = L.T("Chi e' all'auto apre HU Suite Remote Agent, incolla questo codice e preme \"Avvia sessione\". Il codice vale una volta sola e scade dopo " + Tailnet.InviteMinutes + " minuti.",
                "The person at the car opens HU Suite Remote Agent, pastes this code and presses \"Start session\". The code works once and expires after " + Tailnet.InviteMinutes + " minutes.");
            _code = Theme.TextBox(true, true);
            _code.ReadOnly = true;
            _code.Dock = DockStyle.Fill;
            invGrid.Controls.Add(new Frame(_code) { Dock = DockStyle.Fill, Height = Theme.S(64), Margin = Theme.P(0, 4, 0, 4) });
            _codeInfo = Line(invGrid);
            var invButtons = Buttons(invGrid);
            _create = Theme.Button(L.T("Crea invito", "Create invite"), true);
            _create.Click += (s, e) => CreateInvite();
            _copy = Theme.Button(L.T("Copia codice", "Copy code"));
            _copy.Click += (s, e) =>
            {
                if (_code.Text.Length > 0)
                {
                    Clipboard.SetText(_code.Text);
                    Log.Write("Remote session: invite copied to the clipboard");
                }
            };
            invButtons.Controls.AddRange(new Control[] { _create, _copy });
            root.Controls.Add(inv, 0, 2);

            // 3. session
            var ses = NewCard(L.T("3. Sessione (sola lettura)", "3. Session (read only)"), out TableLayoutPanel sesGrid);
            _sessionState = Line(sesGrid);
            _result = Line(sesGrid);
            _result.ForeColor = Theme.Text;
            _svk = Line(sesGrid);
            _svk.Font = Theme.Mono;
            _svk.ForeColor = Theme.Dim;
            var sesButtons = Buttons(sesGrid);
            _again = Theme.Button(L.T("Rileva di nuovo", "Detect again"));
            _again.Click += (s, e) => Detect();
            _close = Theme.Button(L.T("Chiudi sessione", "Close session"));
            _close.Click += (s, e) => EndSession(L.T("chiusa da HU Suite Plus", "closed by HU Suite Plus"));
            sesButtons.Controls.AddRange(new Control[] { _again, _close });
            root.Controls.Add(ses, 0, 3);

            var note = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ForeColor = Theme.Dim,
                Margin = Theme.P(0, 10, 0, 0),
                Text = L.T("Fase 1: a distanza si legge solo l'identificazione (gateway, telaio, SVK della testata). I moduli si aprono solo con l'auto collegata a questo PC. Tutto il dialogo con l'Agent e' nel log della finestra principale.",
                    "Phase 1: remotely only the identification is read (gateway, VIN, head unit SVK). The modules open only with the car connected to this PC. The whole talk with the Agent is in the log of the main window."),
            };
            root.Controls.Add(note, 0, 5);
            _note = note;
            _root = root;
            _pane = new ScrollPane(root, NeedHeight) { Dock = DockStyle.Fill };
            Controls.Add(_pane);
            ShowSession();
        }

        /// <summary>Height of the whole content at a given width, with every text wrapped at that width.</summary>
        private int NeedHeight(int width)
        {
            int inner = width - _root.Padding.Horizontal - Theme.S(6);
            _note.MaximumSize = new Size(inner, 0);
            foreach (Label l in _lines)
            {
                l.MaximumSize = new Size(inner - Theme.S(32), 0);
            }
            return _root.GetPreferredSize(new Size(width, 0)).Height;
        }

        /// <summary>Size computed by StartSize (tools/Shots: Windows holds the real one to the screen it runs on).</summary>
        internal Size WantedClient { get; private set; }

        /// <summary>As high as its content, never larger than the screen: with less room the content scrolls.</summary>
        private void StartSize()
        {
            Size room = SuiteForm.FitClient ?? (Screen.PrimaryScreen?.WorkingArea.Size ?? new Size(1366, 728));
            int frameW = Width - ClientSize.Width;
            int frameH = Height - ClientSize.Height;
            int w = Math.Min(room.Width - frameW, Theme.S(1040));
            int h = Math.Min(room.Height - frameH, NeedHeight(w) + Theme.S(60));
            WantedClient = new Size(w, h);
            ClientSize = WantedClient;
            MinimumSize = new Size(Math.Min(room.Width, Theme.S(760)), Math.Min(room.Height, Theme.S(420)));
        }

        private static Card NewCard(string title, out TableLayoutPanel grid)
        {
            var card = new Card { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Theme.P(0, 0, 0, 10) };
            grid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, BackColor = Theme.Panel };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.Controls.Add(Theme.Label(title, Theme.Bold, Theme.Dim));
            card.Controls.Add(grid);
            return card;
        }

        private Label Line(TableLayoutPanel grid)
        {
            var l = new Label { AutoSize = true, ForeColor = Theme.Text, Margin = Theme.P(0, 3, 0, 3) };
            _lines.Add(l);
            grid.Controls.Add(l);
            return l;
        }

        private static FlowLayoutPanel Buttons(TableLayoutPanel grid)
        {
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Panel, Margin = Theme.P(0, 6, 0, 0) };
            grid.Controls.Add(f);
            return f;
        }

        // ------------------------------------------------------------------ Tailscale and OAuth

        private void RefreshTailscale()
        {
            Run(() =>
            {
                Tailnet.LocalState st = Tailnet.Status();
                bool has = Tailnet.HasCredentials;
                Ui(() =>
                {
                    if (!st.Installed)
                    {
                        _tsState.Text = L.T("App Tailscale: non installata. Installala e accedi col tuo account.", "Tailscale app: not installed. Install it and sign in with your account.");
                        _tsState.ForeColor = Theme.Warn;
                    }
                    else if (!st.Running)
                    {
                        _tsState.Text = L.T("App Tailscale: installata ma non collegata (stato ", "Tailscale app: installed but not connected (state ") + (st.Backend.Length > 0 ? st.Backend : st.Error) + ").";
                        _tsState.ForeColor = Theme.Warn;
                    }
                    else
                    {
                        _tsState.Text = L.T("App Tailscale: collegata come ", "Tailscale app: connected as ") + st.Self + ".";
                        _tsState.ForeColor = Theme.Good;
                    }
                    _oauthState.Text = has
                        ? L.T("Client OAuth: impostato (salvato cifrato per il tuo utente Windows).", "OAuth client: set (saved encrypted for your Windows user).")
                        : L.T("Client OAuth: non impostato. Serve un client con permesso auth_keys e tag " + Tailnet.AgentTag + ".", "OAuth client: not set. A client with the auth_keys permission and tag " + Tailnet.AgentTag + " is needed.");
                    _oauthState.ForeColor = has ? Theme.Good : Theme.Warn;
                    ShowSession();
                });
            });
        }

        private void SaveClient()
        {
            string id = _clientId.Text.Trim();
            string secret = _clientSecret.Text.Trim();
            if (id.Length == 0 || secret.Length == 0)
            {
                MessageBox.Show(L.T("Scrivi Client ID e segreto.", "Fill in Client ID and secret."), AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Tailnet.SaveCredentials(id, secret);
            _clientSecret.Text = "";
            RefreshTailscale();
        }

        // ------------------------------------------------------------------ invite and session

        private void CreateInvite()
        {
            if (_client != null)
            {
                return;
            }
            Run(() =>
            {
                Invite inv = Tailnet.NewInvite();
                Ui(() =>
                {
                    _invite = inv;
                    _code.Text = inv.Encode();
                    _codeInfo.Text = L.T("Sessione ", "Session ") + inv.Hostname + L.T(", valido fino alle ", ", valid until ") + inv.Expires.ToLocalTime().ToString("HH:mm") + ".";
                    Log.Write("Remote session " + inv.Hostname + ": invite created, valid until " + inv.Expires.ToLocalTime().ToString("HH:mm") + ". Waiting for the Agent.");
                    _poll.Start();
                    ShowSession();
                });
            });
        }

        private void Poll()
        {
            if (_invite == null || _client != null || _busy)
            {
                return;
            }
            if (_invite.Expires < DateTimeOffset.UtcNow)
            {
                _poll.Stop();
                Log.Write("Remote session " + _invite.Hostname + ": invite expired without the Agent");
                _invite = null;
                _code.Text = "";
                _codeInfo.Text = L.T("Invito scaduto: creane uno nuovo.", "Invite expired: create a new one.");
                ShowSession();
                return;
            }
            Invite inv = _invite;
            Run(() =>
            {
                string? ip = Tailnet.FindAgent(Tailnet.Status(), inv.Hostname);
                if (ip == null)
                {
                    return;
                }
                Log.Write("Remote session " + inv.Hostname + ": Agent online at " + ip);
                RemoteClient rc = RemoteClient.Connect(ip, Protocol.Port, inv.Secret);
                Ui(() =>
                {
                    _poll.Stop();
                    _client = rc;
                    ShowSession();
                });
                DetectWith(rc);
            }, quiet: true);
        }

        private void Detect()
        {
            RemoteClient? rc = _client;
            if (rc == null)
            {
                return;
            }
            Run(() => DetectWith(rc));
        }

        private void DetectWith(RemoteClient rc)
        {
            Detection d = Detector.RunRemote(rc);
            Ui(() =>
            {
                _result.Text = d.Text + (d.Gateway != null && d.Gateway.Vin.Length > 0 ? "  " + L.T("Telaio ", "VIN ") + d.Gateway.Vin + "." : "");
                _result.ForeColor = d.State == DetectState.Read ? Theme.Good : Theme.Warn;
                _svk.Text = d.Reading?.Svk != null ? "SVK: " + d.Reading.Svk.Summary() : "";
                _pane.PerformLayout();
            });
        }

        private void EndSession(string why)
        {
            _poll.Stop();
            RemoteClient? rc = _client;
            _client = null;
            if (rc != null)
            {
                rc.Dispose();
                Log.Write("Remote session ended: " + why);
            }
            if (_invite != null)
            {
                _invite = null;
                if (!IsDisposed)
                {
                    _code.Text = "";
                    _codeInfo.Text = "";
                }
            }
            if (!IsDisposed)
            {
                ShowSession();
            }
        }

        private void ShowSession()
        {
            if (IsDisposed || _sessionState == null)
            {
                return;
            }
            if (_client != null)
            {
                _sessionState.Text = L.T("Collegata a HU Suite Remote Agent ", "Connected to HU Suite Remote Agent ") + _client.AgentVersion + ".";
                _sessionState.ForeColor = Theme.Good;
            }
            else if (_invite != null)
            {
                _sessionState.Text = L.T("In attesa che l'Agent si colleghi a Tailscale con questo invito...", "Waiting for the Agent to join Tailscale with this invite...");
                _sessionState.ForeColor = Theme.Warn;
                _result.Text = "";
                _svk.Text = "";
            }
            else
            {
                _sessionState.Text = L.T("Nessuna sessione.", "No session.");
                _sessionState.ForeColor = Theme.Dim;
                _result.Text = "";
                _svk.Text = "";
            }
            _create.Enabled = _client == null && _invite == null && Tailnet.HasCredentials;
            _copy.Enabled = _invite != null;
            _again.Enabled = _client != null;
            _close.Enabled = _client != null || _invite != null;
            _pane?.PerformLayout();
        }

        // ------------------------------------------------------------------ helpers

        private void Run(Action work, bool quiet = false)
        {
            if (_busy)
            {
                return;
            }
            _busy = true;
            if (!quiet)
            {
                _busyBar.Running = true;
            }
            Task.Run(() =>
            {
                try
                {
                    work();
                }
                catch (StepException ex)
                {
                    Log.Write("ERROR remote session: " + ex.Message);
                    if (!quiet)
                    {
                        Ui(() => MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning));
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("ERROR remote session: " + ex);
                    Ui(() => MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error));
                }
                finally
                {
                    Ui(() =>
                    {
                        _busy = false;
                        _busyBar.Running = false;
                        ShowSession();
                    });
                }
            });
        }

        private void Ui(Action a)
        {
            if (IsDisposed)
            {
                return;
            }
            try
            {
                if (InvokeRequired)
                {
                    BeginInvoke(a);
                }
                else
                {
                    a();
                }
            }
            catch (InvalidOperationException)
            {
                // window closed meanwhile
            }
        }
    }
}
