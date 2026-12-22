using System.Drawing;
using System.Windows.Forms;
using HuSuite.Core;
using NbtCompanion.UI;

namespace HuSuite.UI
{
    public enum TileState
    {
        /// <summary>No car read: every module can be opened by hand.</summary>
        NoCar,

        /// <summary>The module the identification points to.</summary>
        Proposed,

        /// <summary>One of the modules that fit the identification (the user chooses).</summary>
        Possible,

        /// <summary>Extra program that works on the identified units, beside the module.</summary>
        Extra,

        /// <summary>The identification points elsewhere (opening asks for a confirmation).</summary>
        NotForThisUnit,

        /// <summary>Module not in the suite yet.</summary>
        NotYet,

        /// <summary>Module not in the suite yet, but it is the one for the connected unit.</summary>
        ProposedNotYet,
    }

    /// <summary>
    /// One module: logo, name, units, version, state in clear, one action button at the bottom. Every tile has the
    /// same rows, so the button is always in the same place.
    /// </summary>
    public sealed class ModuleTile : Panel
    {
        private readonly ModuleSpec _m;
        private readonly Label _state;
        private readonly Label _version;

        /// <summary>Heights at 100% of name, units, version, state and button; the logo takes the rest, at least LogoMin.</summary>
        private static readonly int[] Rows = { 30, 40, 22, 44, 44 };
        private const int LogoMin = 60;

        public Button Action { get; }

        /// <summary>Least height of a tile: the rows, the smallest logo and the card's padding.</summary>
        public static int NeedHeight()
        {
            int h = Theme.S(LogoMin) + Theme.S(6) + Theme.S(12) * 2;
            foreach (int r in Rows)
            {
                h += Theme.S(r);
            }
            return h;
        }

        /// <summary>Least width of this tile: its button, and its version and longest state on one line.</summary>
        public int NeedWidth()
        {
            int w = Action.GetPreferredSize(Size.Empty).Width;
            foreach (string t in new[] { L.T("Indicato per l'auto collegata", "Right for the connected car"), _m.Name })
            {
                w = System.Math.Max(w, TextRenderer.MeasureText(t, Theme.Bold).Width);
            }
            w = System.Math.Max(w, TextRenderer.MeasureText(_version.Text, Theme.Small).Width);
            return w + Theme.S(14) * 2 + Theme.S(4);
        }

        public ModuleTile(ModuleSpec m)
        {
            _m = m;
            BackColor = Theme.Back;
            var card = new Card { Dock = DockStyle.Fill, Padding = Theme.P(14, 12, 14, 12) };
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, BackColor = Theme.Panel };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            foreach (int h in Rows)
            {
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(h)));
            }

            var logo = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                Image = m.Logo(),
                BackColor = Theme.Panel,
                Margin = Theme.P(0, 0, 0, 6),
                MinimumSize = Theme.S(LogoMin, LogoMin),
            };
            grid.Controls.Add(logo, 0, 0);
            grid.Controls.Add(Centered(m.Name, Theme.Bold, Theme.Text), 0, 1);
            grid.Controls.Add(Centered(m.Units, Theme.Small, Theme.Dim), 0, 2);
            _version = Centered(m.Available ? L.T("versione ", "version ") + m.Version + (m.Untried ? L.T(", mai provata in auto", ", not tried in a car yet") : "") : L.T("non ancora nella suite", "not in the suite yet"), Theme.Small, Theme.Dim);
            grid.Controls.Add(_version, 0, 3);
            _state = Centered("", Theme.Bold, Theme.Dim);
            grid.Controls.Add(_state, 0, 4);
            Action = Theme.Button(m.Available ? L.T("Apri ", "Open ") + m.Name : m.Name + L.T(" su GitHub", " on GitHub"));
            Action.Anchor = AnchorStyles.None;
            Action.Margin = Theme.P(0, 4, 0, 0);
            grid.Controls.Add(Action, 0, 5);
            card.Controls.Add(grid);
            Controls.Add(card);
            SetState(TileState.NoCar);
        }

        private static Label Centered(string text, Font font, Color color)
        {
            return new Label
            {
                Text = text,
                Dock = DockStyle.Fill,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = font,
                ForeColor = color,
                AutoEllipsis = true,
                Margin = new Padding(0),
            };
        }

        public void SetState(TileState s)
        {
            switch (s)
            {
                case TileState.Proposed:
                    _state.Text = L.T("Indicato per l'auto collegata", "Right for the connected car");
                    _state.ForeColor = Theme.Good;
                    break;
                case TileState.Possible:
                    _state.Text = L.T("Possibile: scegli tu", "Possible: you choose");
                    _state.ForeColor = Theme.Warn;
                    break;
                case TileState.Extra:
                    _state.Text = L.T("In piu', se e' una NBT EVO ID6", "Extra, if it is an NBT EVO ID6");
                    _state.ForeColor = Theme.Text;
                    break;
                case TileState.NotForThisUnit:
                    _state.Text = L.T("Non per questa testata", "Not for this head unit");
                    _state.ForeColor = Theme.Dim;
                    break;
                case TileState.NotYet:
                    _state.Text = L.T("In arrivo: per ora usa " + _m.Name, "Coming: use " + _m.Name + " for now");
                    _state.ForeColor = Theme.Dim;
                    break;
                case TileState.ProposedNotYet:
                    _state.Text = L.T("Indicato, ma in arrivo: usa " + _m.Name, "Right one, but coming: use " + _m.Name);
                    _state.ForeColor = Theme.Warn;
                    break;
                default:
                    _state.Text = L.T("Nessuna auto letta", "No car read");
                    _state.ForeColor = Theme.Dim;
                    break;
            }
            if (Action is RoundButton rb)
            {
                rb.Primary = s == TileState.Proposed;
                rb.Invalidate();
            }
        }
    }
}
