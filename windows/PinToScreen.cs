// PinToScreen - screenshot, anotasi, pin ke layar, dan OCR.
// Dibuat untuk compiler bawaan Windows (.NET Framework 4.x, C# 5). Build: build.ps1
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace PinToScreen
{
    static class Native
    {
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mod, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr icon);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        public const int SRCCOPY = 0x00CC0020;

        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int W, H; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLEND { public byte Op, Flags, Alpha, Format; }
        [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr hWnd, IntPtr dcDst, ref POINT dst, ref SIZE size,
            IntPtr dcSrc, ref POINT src, int key, ref BLEND blend, int flags);
    }

    static class Ui
    {
        public static readonly float Scale = ReadScale();
        static float ReadScale()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
        }
        public static int S(int v) { return (int)Math.Round(v * Scale); }

        public static Icon AppIcon()
        {
            using (Bitmap b = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillEllipse(Brushes.White, 0, 0, 31, 31);
                    Icons.Draw(g, Glyph.Pin, new Rectangle(4, 4, 24, 24), Color.FromArgb(18, 120, 200));
                }
                IntPtr h = b.GetHicon();
                Icon icon = (Icon)Icon.FromHandle(h).Clone();
                Native.DestroyIcon(h);
                return icon;
            }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool first;
            using (Mutex mutex = new Mutex(true, "PinToScreen_SingleInstance", out first))
            {
                if (!first) return;
                // Per-monitor DPI aware, agar area yang dipilih pas 1:1 dengan piksel layar.
                try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); }
                catch (EntryPointNotFoundException) { Native.SetProcessDPIAware(); }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Settings.Load();
                using (TrayApp app = new TrayApp()) Application.Run();
            }
        }
    }

    class TrayApp : NativeWindow, IDisposable
    {
        const int WM_HOTKEY = 0x0312;
        const int ID_CAPTURE = 1, ID_OCR = 2, ID_CLIPBOARD = 3, ID_REGION = 4;

        readonly NotifyIcon tray;
        readonly ToolStripMenuItem captureItem, regionItem, editorItem, ocrItem, clipboardItem;
        readonly List<PinForm> pins = new List<PinForm>();
        bool busy;

        public TrayApp()
        {
            CreateHandle(new CreateParams());

            ContextMenuStrip menu = new ContextMenuStrip();
            captureItem = new ToolStripMenuItem("Capture & pin", null, delegate { Capture(false, SelectionAction.Pin); });
            regionItem = new ToolStripMenuItem("Capture region", null, delegate { Capture(false, SelectionAction.Copy); });
            editorItem = new ToolStripMenuItem("Capture + edit", null, delegate { Capture(false, null); });
            ocrItem = new ToolStripMenuItem("OCR area", null, delegate { Capture(true, null); });
            clipboardItem = new ToolStripMenuItem("Pin dari clipboard", null, delegate { PinFromClipboard(); });
            menu.Items.AddRange(new ToolStripItem[] { regionItem, captureItem, editorItem, ocrItem, clipboardItem });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Tutup semua pin", null, delegate { CloseAll(); });
            menu.Items.Add("Pengaturan...", null, delegate { ShowSettings(); });
            menu.Items.Add("Keluar", null, delegate { CloseAll(); Application.Exit(); });

            tray = new NotifyIcon();
            tray.Icon = Ui.AppIcon();
            tray.Text = "Pin to Screen";
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Capture(false, null); };

            List<string> failed = RegisterHotkeys();
            if (failed.Count > 0)
                tray.ShowBalloonTip(8000, "Pin to Screen: hotkey bentrok",
                    string.Join(", ", failed.ToArray()) + " sudah dipakai aplikasi lain. Klik kanan ikon > Pengaturan untuk menggantinya.", ToolTipIcon.Warning);
            else
                tray.ShowBalloonTip(3000, "Pin to Screen aktif", "Capture & pin: " + Settings.Describe(Settings.Capture) + ", region: " + Settings.Describe(Settings.CaptureRegion), ToolTipIcon.Info);
        }

        List<string> RegisterHotkeys()
        {
            List<string> failed = new List<string>();
            Register(ID_REGION, Settings.CaptureRegion, "Capture region", regionItem, "Capture region", failed);
            Register(ID_CAPTURE, Settings.Capture, "Capture & pin", captureItem, "Capture & pin", failed);
            Register(ID_OCR, Settings.Ocr, "OCR", ocrItem, "OCR area", failed);
            Register(ID_CLIPBOARD, Settings.PinClipboard, "Pin clipboard", clipboardItem, "Pin dari clipboard", failed);
            return failed;
        }

        void Register(int id, Keys key, string name, ToolStripMenuItem item, string label, List<string> failed)
        {
            item.Text = label;
            if (key == Keys.None) return;
            uint mod = 0x4000; // MOD_NOREPEAT
            if ((key & Keys.Alt) != 0) mod |= 1;
            if ((key & Keys.Control) != 0) mod |= 2;
            if ((key & Keys.Shift) != 0) mod |= 4;
            if (Native.RegisterHotKey(Handle, id, mod, (uint)(key & Keys.KeyCode))) item.Text = label + "\t" + Settings.Describe(key);
            else failed.Add(name + " (" + Settings.Describe(key) + ")");
        }

        void UnregisterHotkeys()
        {
            for (int id = ID_CAPTURE; id <= ID_REGION; id++) Native.UnregisterHotKey(Handle, id);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == ID_CAPTURE) Capture(false, SelectionAction.Pin);
                else if (id == ID_REGION) Capture(false, SelectionAction.Copy);
                else if (id == ID_OCR) Capture(true, null);
                else if (id == ID_CLIPBOARD) PinFromClipboard();
            }
            base.WndProc(ref m);
        }

        void ShowSettings()
        {
            if (busy) return;
            busy = true;
            UnregisterHotkeys(); // agar kombinasi tombol bisa ditangkap di dialog
            bool saved;
            using (SettingsForm f = new SettingsForm()) saved = f.ShowDialog() == DialogResult.OK;
            List<string> failed = RegisterHotkeys();
            busy = false;
            if (saved && failed.Count > 0)
                MessageBox.Show("Hotkey berikut sudah dipakai aplikasi lain:\n\n" + string.Join("\n", failed.ToArray())
                    + "\n\nBuka Pengaturan lagi untuk memilih kombinasi lain.", "Pin to Screen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        void Capture(bool ocrMode, SelectionAction? instant)
        {
            if (busy) return;
            busy = true;
            try
            {
                Rectangle bounds = SystemInformation.VirtualScreen;
                using (Bitmap shot = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb))
                {
                    using (Graphics g = Graphics.FromImage(shot))
                        g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
                    SelectionAction action;
                    Rectangle r;
                    Bitmap result;
                    using (SelectionForm sel = new SelectionForm(shot, bounds, ocrMode, instant))
                    {
                        sel.ShowDialog();
                        action = sel.Action;
                        r = sel.Selection;
                        if (action == SelectionAction.Cancel) return;
                        // OCR membaca gambar asli, tanpa coretan.
                        result = action == SelectionAction.Ocr ? shot.Clone(r, shot.PixelFormat) : sel.Export();
                    }
                    if (action == SelectionAction.Pin)
                    {
                        AddPin(result, new Point(bounds.X + r.X, bounds.Y + r.Y));
                        return;
                    }
                    using (result)
                    {
                        if (action == SelectionAction.Copy) Images.Copy(result);
                        else if (action == SelectionAction.Save) Images.Save(result, null);
                        else RunOcr(result);
                    }
                }
            }
            catch (Exception ex)
            {
                tray.ShowBalloonTip(4000, "Gagal", ex.Message, ToolTipIcon.Error);
            }
            finally { busy = false; }
        }

        void RunOcr(Bitmap image)
        {
            string text;
            Cursor.Current = Cursors.WaitCursor;
            try { text = Ocr.Recognize(image); }
            catch (Exception ex)
            {
                Exception inner = ex.GetBaseException();
                tray.ShowBalloonTip(5000, "OCR gagal", inner.Message, ToolTipIcon.Error);
                return;
            }
            finally { Cursor.Current = Cursors.Default; }

            if (text.Length == 0)
            {
                tray.ShowBalloonTip(3000, "OCR", "Tidak ada teks yang terbaca.", ToolTipIcon.Info);
                return;
            }
            Images.CopyText(text);
            tray.ShowBalloonTip(1500, "OCR: teks disalin", text.Length > 80 ? text.Substring(0, 80) + "..." : text, ToolTipIcon.Info);
        }

        void PinFromClipboard()
        {
            try
            {
                Image img = Clipboard.ContainsImage() ? Clipboard.GetImage() : null;
                if (img == null)
                {
                    tray.ShowBalloonTip(3000, "Pin to Screen", "Clipboard tidak berisi gambar.", ToolTipIcon.Info);
                    return;
                }
                Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
                Point at = new Point(area.X + Math.Max(0, (area.Width - img.Width) / 2),
                                     area.Y + Math.Max(0, (area.Height - img.Height) / 2));
                AddPin(new Bitmap(img), at);
                img.Dispose();
            }
            catch (ExternalException ex)
            {
                tray.ShowBalloonTip(4000, "Clipboard sedang dipakai", ex.Message, ToolTipIcon.Warning);
            }
        }

        void AddPin(Bitmap image, Point imageLocation)
        {
            PinForm pin = new PinForm(image, imageLocation);
            pins.Add(pin);
            pin.FormClosed += delegate { pins.Remove(pin); };
            pin.Show();
            Native.SetForegroundWindow(pin.Handle);
        }

        void CloseAll()
        {
            foreach (PinForm pin in pins.ToArray()) pin.Close();
        }

        public void Dispose()
        {
            UnregisterHotkeys();
            tray.Visible = false;
            tray.Dispose();
            DestroyHandle();
        }
    }

    static class Images
    {
        public static void Copy(Bitmap image)
        {
            try { Clipboard.SetImage(image); }
            catch (ExternalException ex) { MessageBox.Show(ex.Message, "Gagal menyalin"); }
        }

        public static void CopyText(string text)
        {
            try { Clipboard.SetText(text); }
            catch (ExternalException ex) { MessageBox.Show(ex.Message, "Gagal menyalin"); }
        }

        public static void Save(Bitmap image, IWin32Window owner)
        {
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Filter = "PNG|*.png|JPEG|*.jpg";
                d.FileName = "Screenshot_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
                if (d.ShowDialog(owner) != DialogResult.OK) return;
                try { image.Save(d.FileName, d.FilterIndex == 2 ? ImageFormat.Jpeg : ImageFormat.Png); }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Gagal menyimpan"); }
            }
        }
    }
}
