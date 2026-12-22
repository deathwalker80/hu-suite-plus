using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using HuSuite.Core;
using NbtCompanion.UI;

namespace HuSuite.UI
{
    /// <summary>
    /// Fit of the home page to the screen, by computation and not by eye (as NBT Companion and Entry Plus): sizes are
    /// designed at 100% and follow the scale of Windows (Theme.S). The room needed is the sum of the fixed rows, of the
    /// least tiles and of the least log, and the widest of header and tiles. If the window has not that room it is
    /// enlarged, then maximized; if the screen has not it either, text and sizes are reduced by the exact ratio
    /// (down to Theme.MinZoom). The window can then not be made smaller than what fits.
    /// </summary>
    public sealed partial class SuiteForm
    {
        // heights at 100%
        private const int HeaderHeight = 64;
        private const int BusyHeight = 3;
        private const int StateHeight = 46;
        private const int CarHeight = 170;
        private const int LogStart = 200;
        private const int LogMin = 146;

        /// <summary>Size of the window at 100% when the screen has room for it.</summary>
        private const int StartWidth = 1440;
        private const int StartHeight = 900;

        private Func<int> _headerNeed = () => 0;

        /// <summary>
        /// Only for pictures of the windows (tools/Shots): the room of a given screen, used instead of the real one.
        /// </summary>
        internal static Size? FitClient { get; set; }

        private void StartSize()
        {
            Rectangle work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1366, 728);
            Size = new Size(Math.Min(work.Width, Theme.S(StartWidth)), Math.Min(work.Height, Theme.S(StartHeight)));
        }

        /// <summary>Header, busy bar, state chips, car card, least tiles, margins of the centre.</summary>
        private static int CenterNeed()
        {
            return Theme.S(HeaderHeight) + Theme.S(BusyHeight) + Theme.S(StateHeight)
                + Theme.S(4) + Theme.S(6) + Theme.S(CarHeight) + ModuleTile.NeedHeight();
        }

        private static int NeedHeight()
        {
            return CenterNeed() + Theme.S(LogMin);
        }

        private int NeedWidth()
        {
            int tile = _tiles.Values.Max(t => t.NeedWidth());
            return Math.Max(_headerNeed(), Theme.S(16) * 2 + (tile + Theme.S(6) * 2) * _tiles.Count);
        }

        /// <summary>The log gets what the rest leaves, from LogMin to LogStart; beyond that the tiles grow.</summary>
        private static void PlaceLog(TableLayoutPanel root)
        {
            int h = Math.Max(Theme.S(LogMin), Math.Min(Theme.S(LogStart), root.ClientSize.Height - CenterNeed()));
            RowStyle row = root.RowStyles[4];
            if ((int)row.Height != h)
            {
                row.Height = h;
            }
        }

        private void FitToScreen()
        {
            Rectangle work = Screen.FromControl(this).WorkingArea;
            for (int round = 0; round < 8; round++)
            {
                int needH = NeedHeight();
                int needW = NeedWidth();
                if (needH <= ClientSize.Height && needW <= ClientSize.Width)
                {
                    break;
                }
                if (WindowState != FormWindowState.Maximized && FitClient == null)
                {
                    int frameW = Width - ClientSize.Width;
                    int frameH = Height - ClientSize.Height;
                    if (needW + frameW <= work.Width && needH + frameH <= work.Height)
                    {
                        Size = new Size(Math.Max(Width, needW + frameW), Math.Max(Height, needH + frameH));
                        Location = new Point(work.Left + (work.Width - Width) / 2, work.Top + (work.Height - Height) / 2);
                        continue;
                    }
                    WindowState = FormWindowState.Maximized;
                    continue;
                }
                float ratio = Math.Min((float)ClientSize.Height / needH, (float)ClientSize.Width / needW);
                float zoom = Theme.Zoom * ratio * 0.99f;
                if (Theme.Zoom <= Theme.MinZoom || zoom >= Theme.Zoom)
                {
                    break;
                }
                var lines = new List<(string text, Color color)>(_log.Lines);
                bool running = _busyBar.Running;
                Theme.SetZoom(zoom);
                Font = Theme.Body;
                BuildUi();
                _busyBar.Running = running;
                _log.SetLines(lines);
            }
            int minW = NeedWidth() + (Width - ClientSize.Width);
            int minH = NeedHeight() + (Height - ClientSize.Height);
            if (FitClient == null)
            {
                MinimumSize = new Size(Math.Min(minW, work.Width), Math.Min(minH, work.Height));
            }
            Log.Write("Screen: scale " + Math.Round(Theme.Dpi / 96f * 100) + "%, reduction " + Math.Round(Theme.Zoom * 100)
                + "%, window " + ClientSize.Width + "x" + ClientSize.Height + ", needed " + NeedWidth() + "x" + NeedHeight() + ".");
        }
    }
}
