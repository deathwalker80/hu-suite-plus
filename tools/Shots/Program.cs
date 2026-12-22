using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using HuSuite.Core;
using HuSuite.UI;
using NbtCompanion.UI;

namespace HuSuite.Shots
{
    /// <summary>
    /// "FOLDER": one run per screen below, each in its own process (the scale is read once per process); the exit code is
    /// not 0 if in any of them something is cut. "FOLDER dpi width height name": the windows with that scale and room.
    /// </summary>
    internal static class Program
    {
        private static readonly (string name, int dpi, int w, int h)[] Screens =
        {
            // room of a maximized window: screen minus taskbar (48 points) minus title bar (32 points)
            ("1920x1080-150", 144, 1920, 1080 - 72 - 48),
            ("1920x1080-175", 168, 1920, 1080 - 84 - 56),
            ("1920x1080-125", 120, 1920, 1080 - 60 - 40),
            ("1366x768-100", 96, 1366, 768 - 48 - 32),
            ("1280x800-100", 96, 1280, 800 - 48 - 32),
            ("2560x1440-150", 144, 2560, 1440 - 72 - 48),
            // not maximized: the window the suite opens on a 1920x1080 screen at 100%
            ("1920x1080-100", 96, 1424, 861),
        };

        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic;

        [STAThread]
        private static int Main(string[] args)
        {
            string dir = Path.GetFullPath(args[0]);
            Directory.CreateDirectory(dir);
            if (args.Length == 1)
            {
                int bad = 0;
                foreach ((string name, int dpi, int w, int h) in Screens)
                {
                    using Process p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!,
                        "\"" + dir + "\" " + dpi + " " + w + " " + h + " " + name) { UseShellExecute = false })!;
                    if (!p.WaitForExit(120000))
                    {
                        p.Kill();
                        bad++;
                    }
                    else if (p.ExitCode != 0)
                    {
                        bad++;
                    }
                }
                return bad;
            }
            try
            {
                return Draw(dir, int.Parse(args[1]), new Size(int.Parse(args[2]), int.Parse(args[3])), args[4]);
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(dir, args[4] + ".txt"), ex.ToString());
                return 1;
            }
        }

        private static int Draw(string dir, int dpi, Size room, string label)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Theme.Init(dpi);
            SuiteForm.FitClient = room;
            var cut = new List<string>();
            string sizes = "";
            foreach (bool en in new[] { false, true })
            {
                L.English = en;
                string lang = en ? "en" : "it";
                Theme.SetZoom(1f);
                var home = new SuiteForm(new Settings { Language = lang }, m => false);
                Place(home);
                Show(home, room);
                Pump(6000);
                home.StopDetection();
                Pump(1500);
                // a car as the detection reports it (simulated): NBT family for one language, MGU for the other
                Svk svk = Svk.Parse(en
                    ? new byte[] { 0x62, 0xF1, 0x01, 1, 0, 0, 0x11, 0x11, 1, 0, 0, 6, 0, 0, 0x12, 0x75, 2, 0, 0 }
                    : new byte[] { 0x62, 0xF1, 0x01, 1, 0, 0, 0x5F, 0x31, 30, 16, 2, 6, 0, 0, 0x3F, 0x36, 1, 2, 3 });
                Detection d = Detector.Classify(svk);
                d.Gateway = new Gateway { Ip = "169.254.0.1", Vin = "WMW00000000TEST01" };
                d.Reading = new SvkReading { Svk = svk };
                typeof(SuiteForm).GetMethod("ShowDetection", Any)!.Invoke(home, new object?[] { d });
                Pump(800);
                Cut(home, cut, lang + " home");
                Check(home, room);
                Capture(home, Path.Combine(dir, label + "-home-" + lang + ".png"));
                sizes += lang + ": home " + home.ClientSize.Width + "x" + home.ClientSize.Height + ", reduction " + Math.Round(Theme.Zoom * 100) + "%";

                var remote = new RemoteForm();
                Size client = remote.WantedClient;
                Place(remote);
                Show(remote, client);
                Pump(2500);
                Cut(remote, cut, lang + " remote");
                Check(remote, client);
                Capture(remote, Path.Combine(dir, label + "-remote-" + lang + ".png"));
                sizes += "; remote session " + client.Width + "x" + client.Height + "\r\n";
                remote.Close();
                home.Close();
            }
            File.WriteAllText(Path.Combine(dir, label + ".txt"), "scale " + Math.Round(dpi / 96f * 100) + "%, room " + room.Width + "x" + room.Height + "\r\n" + sizes
                + (cut.Count == 0 ? "nothing cut\r\n" : "CUT:\r\n" + string.Join("\r\n", cut) + "\r\n"));
            return cut.Count == 0 ? 0 : 1;
        }

        /// <summary>Out of every screen: nothing appears and nothing takes the mouse.</summary>
        private static void Place(Form f)
        {
            f.StartPosition = FormStartPosition.Manual;
            f.WindowState = FormWindowState.Normal;
            f.ShowInTaskbar = false;
            f.FormBorderStyle = FormBorderStyle.None;
            f.MinimumSize = Size.Empty;
            f.Location = new Point(SystemInformation.VirtualScreen.Right + 200, SystemInformation.VirtualScreen.Top);
        }

        /// <summary>
        /// Shows the window with the room asked for. Windows holds a window to the size of the screen it runs on (also
        /// when it is shown), and the room can be larger: the limit is lifted, and the size set again before Shown.
        /// </summary>
        private static void Show(Form f, Size client)
        {
            f.Show();
            var free = new AnySize();
            free.AssignHandle(f.Handle);
            Hooks.Add(free);
            // not Form.ClientSize: it holds the window to the screen too (SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE)
            SetWindowPos(f.Handle, IntPtr.Zero, 0, 0, client.Width, client.Height, 0x0002 | 0x0004 | 0x0010);
            Check(f, client);
        }

        private static void Check(Form f, Size client)
        {
            if (f.ClientSize != client)
            {
                throw new InvalidOperationException("window " + f.ClientSize + " instead of " + client);
            }
        }

        private static readonly List<AnySize> Hooks = new List<AnySize>();

        private sealed class AnySize : NativeWindow
        {
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg == 0x0024)
                {
                    // WM_GETMINMAXINFO: ptMaxTrackSize is the fifth point
                    Marshal.WriteInt32(m.LParam, 32, 10000);
                    Marshal.WriteInt32(m.LParam, 36, 10000);
                }
            }
        }

        /// <summary>
        /// Every button and label must be whole: inside its parent (the scrolled content apart), with room for its own
        /// text, and not over another button or label of the same panel.
        /// </summary>
        private static void Cut(Control root, List<string> cut, string where)
        {
            foreach (Control c in All(root).Where(c => c.Visible && (c is Label || c is Button) && c.Text.Length > 0 && c.Parent != null))
            {
                string name = where + ": " + c.GetType().Name + " \"" + (c.Text.Length > 50 ? c.Text.Substring(0, 50) + "..." : c.Text) + "\"";
                if (!c.Parent!.ClientRectangle.Contains(c.Bounds))
                {
                    cut.Add(name + " out of its panel: " + c.Bounds + " in " + c.Parent.ClientSize);
                }
                if (c is Label l && !l.AutoEllipsis)
                {
                    Size need = TextRenderer.MeasureText(l.Text, l.Font, new Size(l.Width, 0), TextFormatFlags.WordBreak);
                    if (need.Height > l.Height + 2)
                    {
                        cut.Add(name + " text higher than the label: " + need + " in " + l.Size);
                    }
                }
                if (c is Button b && TextRenderer.MeasureText(b.Text, b.Font).Width > b.Width)
                {
                    cut.Add(name + " text wider than the button");
                }
                foreach (Control o in c.Parent.Controls)
                {
                    if (o != c && o.Visible && (o is Label || o is Button) && o.Text.Length > 0 && o.Bounds.IntersectsWith(c.Bounds) && o.TabIndex > c.TabIndex)
                    {
                        cut.Add(name + " over \"" + o.Text + "\"");
                    }
                }
            }
        }

        private static IEnumerable<Control> All(Control c)
        {
            foreach (Control k in c.Controls)
            {
                yield return k;
                foreach (Control g in All(k))
                {
                    yield return g;
                }
            }
        }

        /// <summary>The window as the screen shows it (DrawToBitmap misplaces nested controls and native scroll bars).</summary>
        private static void Capture(Form f, string path)
        {
            using var bmp = new Bitmap(f.ClientSize.Width, f.ClientSize.Height);
            // now and then PrintWindow gives a black picture of a window just shown: asked again
            for (int i = 0; i < 6; i++)
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    PrintWindow(f.Handle, hdc, 2);
                    g.ReleaseHdc(hdc);
                }
                if (bmp.GetPixel(4, bmp.Height - 4).ToArgb() == Theme.Back.ToArgb())
                {
                    bmp.Save(path, ImageFormat.Png);
                    return;
                }
                f.Invalidate(true);
                Pump(1000);
            }
            throw new InvalidOperationException("black picture: " + Path.GetFileName(path));
        }

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        private static void Pump(int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
        }
    }
}
