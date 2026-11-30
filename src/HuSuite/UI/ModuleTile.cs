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

        public Button Action { get; }

        public ModuleTile(ModuleSpec m)
        {
            _m = m;
            BackColor = Theme.Back;
            var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(14, 12, 14, 12) };
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, BackColor = Theme.Panel };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

            var logo = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                Image = m.Logo(),
                BackColor = Theme.Panel,
                Margin = new Padding(0, 0, 0, 6),
                MinimumSize = new Size(60, 60),
            };
            grid.Controls.Add(logo, 0, 0);
            grid.Controls.Add(Centered(m.Name, Theme.Bold, Theme.Text), 0, 1);
            grid.Controls.Add(Centered(m.Units, Theme.Small, Theme.Dim), 0, 2);
            grid.Controls.Add(Centered(m.Available ? L.T("versione ", "version ") + m.Version : L.T("non ancora nella suite", "not in the suite yet"), Theme.Small, Theme.Dim), 0, 3);
            _state = Centered("", Theme.Bold, Theme.Dim);
            grid.Controls.Add(_state, 0, 4);
            Action = Theme.Button(m.Available ? L.T("Apri ", "Open ") + m.Name : m.Name + L.T(" su GitHub", " on GitHub"));
            Action.Anchor = AnchorStyles.None;
            Action.Margin = new Padding(0, 4, 0, 0);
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
