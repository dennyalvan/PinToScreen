// Pengaturan hotkey. Portable: disimpan sebagai PinToScreen.ini di samping exe.
// Kalau folder itu tidak bisa ditulisi, dipakai %APPDATA%\PinToScreen\settings.ini.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PinToScreen
{
    static class Settings
    {
        public const Keys DefaultCapture = Keys.Control | Keys.Alt | Keys.X;       // capture & pin
        public const Keys DefaultCaptureRegion = Keys.Control | Keys.Alt | Keys.C; // capture region ke clipboard
        public const Keys DefaultOcr = Keys.Control | Keys.Alt | Keys.Space;
        public const Keys DefaultPinClipboard = Keys.Control | Keys.Alt | Keys.V;

        public static Keys Capture = DefaultCapture;
        public static Keys CaptureRegion = DefaultCaptureRegion;
        public static Keys Ocr = DefaultOcr;
        public static Keys PinClipboard = DefaultPinClipboard;

        // Susunan tombol (posisi -> nomor tombol) dan pergeseran toolbar dari tempat otomatisnya.
        public static int[] ToolOrder = Sequence(10);
        public static int[] ActionOrder = Sequence(5);
        public static Point ToolOffset, ActionOffset;

        static int[] Sequence(int count)
        {
            int[] a = new int[count];
            for (int i = 0; i < count; i++) a[i] = i;
            return a;
        }

        // Susunan dari file hanya dipakai kalau berisi setiap tombol tepat satu kali.
        static void ReadOrder(string text, int[] order)
        {
            string[] parts = text.Split(',');
            if (parts.Length != order.Length) return;
            int[] result = new int[order.Length];
            bool[] seen = new bool[order.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                int v;
                if (!int.TryParse(parts[i], out v) || v < 0 || v >= order.Length || seen[v]) return;
                seen[v] = true;
                result[i] = v;
            }
            result.CopyTo(order, 0);
        }

        static string WriteOrder(int[] order)
        {
            return string.Join(",", Array.ConvertAll(order, delegate(int v) { return v.ToString(); }));
        }

        public static string FilePath = Path.ChangeExtension(Application.ExecutablePath, ".ini");
        public static string FallbackPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"PinToScreen\settings.ini");

        public static void Load()
        {
            // Kalau keduanya ada, yang terakhir disimpan yang berlaku.
            string source = File.Exists(FilePath) ? FilePath : FallbackPath;
            if (File.Exists(FilePath) && File.Exists(FallbackPath) && File.GetLastWriteTimeUtc(FallbackPath) > File.GetLastWriteTimeUtc(FilePath))
                source = FallbackPath;
            if (!File.Exists(source)) return;
            try
            {
                foreach (string line in File.ReadAllLines(source))
                {
                    string[] kv = line.Split('=');
                    int value;
                    if (kv.Length != 2) continue;
                    if (kv[0] == "toolorder") ReadOrder(kv[1], ToolOrder);
                    else if (kv[0] == "actionorder") ReadOrder(kv[1], ActionOrder);
                    if (!int.TryParse(kv[1], out value)) continue;
                    if (kv[0] == "capture") Capture = (Keys)value;
                    else if (kv[0] == "captureregion") CaptureRegion = (Keys)value;
                    else if (kv[0] == "ocr") Ocr = (Keys)value;
                    else if (kv[0] == "pinclipboard") PinClipboard = (Keys)value;
                    else if (kv[0] == "toolx") ToolOffset.X = value;
                    else if (kv[0] == "tooly") ToolOffset.Y = value;
                    else if (kv[0] == "actionx") ActionOffset.X = value;
                    else if (kv[0] == "actiony") ActionOffset.Y = value;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public static void Save()
        {
            string[] lines = { "capture=" + (int)Capture, "captureregion=" + (int)CaptureRegion, "ocr=" + (int)Ocr, "pinclipboard=" + (int)PinClipboard,
                               "toolorder=" + WriteOrder(ToolOrder), "actionorder=" + WriteOrder(ActionOrder),
                               "toolx=" + ToolOffset.X, "tooly=" + ToolOffset.Y,
                               "actionx=" + ActionOffset.X, "actiony=" + ActionOffset.Y };
            try { File.WriteAllLines(FilePath, lines); return; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Directory.CreateDirectory(Path.GetDirectoryName(FallbackPath));
            File.WriteAllLines(FallbackPath, lines);
        }

        public static string Describe(Keys key)
        {
            if (key == Keys.None) return "(nonaktif)";
            List<string> parts = new List<string>();
            if ((key & Keys.Control) != 0) parts.Add("Ctrl");
            if ((key & Keys.Alt) != 0) parts.Add("Alt");
            if ((key & Keys.Shift) != 0) parts.Add("Shift");
            Keys code = key & Keys.KeyCode;
            if (code == Keys.PrintScreen) parts.Add("PrtSc");
            else if (code >= Keys.D0 && code <= Keys.D9) parts.Add(((int)(code - Keys.D0)).ToString());
            else parts.Add(code.ToString());
            return string.Join("+", parts.ToArray());
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool StartWithWindows
        {
            get
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                    // Tercentang hanya kalau menunjuk exe ini (exe portable bisa saja sudah dipindah).
                    return k != null && string.Equals(k.GetValue("PinToScreen") as string,
                        "\"" + Application.ExecutablePath + "\"", StringComparison.OrdinalIgnoreCase);
            }
            set
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue("PinToScreen", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("PinToScreen", false);
                }
            }
        }
    }

    // Kotak yang merekam kombinasi tombol yang ditekan.
    class HotkeyBox : TextBox
    {
        Keys value;

        public Keys Value
        {
            get { return value; }
            set { this.value = value; Text = Settings.Describe(value); }
        }

        public HotkeyBox()
        {
            ReadOnly = true;
            ShortcutsEnabled = false;
            BackColor = SystemColors.Window;
            TextAlign = HorizontalAlignment.Center;
        }

        void Take(Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            if (code == Keys.ControlKey || code == Keys.Menu || code == Keys.ShiftKey || code == Keys.LWin || code == Keys.RWin || code == Keys.None) return;
            bool hasModifier = (keyData & (Keys.Control | Keys.Alt)) != 0;
            bool standalone = (code >= Keys.F1 && code <= Keys.F24) || code == Keys.PrintScreen || code == Keys.Pause;
            // Huruf biasa tanpa Ctrl/Alt ditolak agar tidak membajak pengetikan.
            if (hasModifier || standalone) Value = keyData;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Tab || keyData == (Keys.Shift | Keys.Tab) || keyData == Keys.Escape || keyData == (Keys.Alt | Keys.F4))
                return base.ProcessCmdKey(ref msg, keyData);
            if (keyData == Keys.Delete || keyData == Keys.Back) Value = Keys.None;
            else Take(keyData);
            return true;
        }

        // Windows hanya mengirim PrtSc saat tombol dilepas.
        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.KeyCode == Keys.PrintScreen) Take(e.KeyData);
        }
    }

    class SettingsForm : Form
    {
        readonly HotkeyBox capture = new HotkeyBox();
        readonly HotkeyBox captureRegion = new HotkeyBox();
        readonly HotkeyBox ocr = new HotkeyBox();
        readonly HotkeyBox clipboard = new HotkeyBox();
        readonly CheckBox startup = new CheckBox();

        public SettingsForm()
        {
            Text = "Pengaturan Pin to Screen";
            Icon = Ui.AppIcon();
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Font = new Font("Segoe UI", 9.5f);

            TableLayoutPanel table = new TableLayoutPanel();
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.ColumnCount = 2;
            table.Padding = new Padding(Ui.S(12));

            AddRow(table, "Capture region (ke clipboard)", captureRegion, Settings.CaptureRegion);
            AddRow(table, "Capture & pin", capture, Settings.Capture);
            AddRow(table, "OCR area", ocr, Settings.Ocr);
            AddRow(table, "Pin dari clipboard", clipboard, Settings.PinClipboard);

            Label help = new Label();
            help.Text = "Klik kotak lalu tekan kombinasi baru. Delete = nonaktifkan.";
            help.AutoSize = true;
            help.ForeColor = SystemColors.GrayText;
            help.Margin = new Padding(3, Ui.S(8), 3, Ui.S(8));
            table.Controls.Add(help);
            table.SetColumnSpan(help, 2);

            startup.Text = "Jalankan saat Windows menyala";
            startup.AutoSize = true;
            startup.Checked = Settings.StartWithWindows;
            table.Controls.Add(startup);
            table.SetColumnSpan(startup, 2);

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.AutoSize = true;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Dock = DockStyle.Fill;
            buttons.Margin = new Padding(0, Ui.S(10), 0, 0);
            Button cancel = MakeButton("Batal");
            cancel.DialogResult = DialogResult.Cancel;
            Button save = MakeButton("Simpan");
            save.Click += delegate { Apply(); };
            Button reset = MakeButton("Default");
            reset.Click += delegate
            {
                capture.Value = Settings.DefaultCapture;
                captureRegion.Value = Settings.DefaultCaptureRegion;
                ocr.Value = Settings.DefaultOcr;
                clipboard.Value = Settings.DefaultPinClipboard;
            };
            buttons.Controls.AddRange(new Control[] { cancel, save, reset });
            table.Controls.Add(buttons);
            table.SetColumnSpan(buttons, 2);

            Controls.Add(table);
            CancelButton = cancel;
        }

        static Button MakeButton(string text)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = true;
            return b;
        }

        static void AddRow(TableLayoutPanel table, string name, HotkeyBox box, Keys value)
        {
            Label label = new Label();
            label.Text = name;
            label.AutoSize = true;
            label.Anchor = AnchorStyles.Left;
            box.Width = Ui.S(190);
            box.Value = value;
            table.Controls.Add(label);
            table.Controls.Add(box);
        }

        void Apply()
        {
            Keys[] keys = { capture.Value, captureRegion.Value, ocr.Value, clipboard.Value };
            for (int i = 0; i < keys.Length; i++)
                for (int j = i + 1; j < keys.Length; j++)
                    if (keys[i] != Keys.None && keys[i] == keys[j])
                    {
                        MessageBox.Show(this, "Dua fungsi memakai hotkey yang sama: " + Settings.Describe(keys[i]), "Pengaturan");
                        return;
                    }
            try
            {
                Settings.Capture = capture.Value;
                Settings.CaptureRegion = captureRegion.Value;
                Settings.Ocr = ocr.Value;
                Settings.PinClipboard = clipboard.Value;
                Settings.Save();
                if (startup.Checked != Settings.StartWithWindows) Settings.StartWithWindows = startup.Checked;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Gagal menyimpan");
                return;
            }
            DialogResult = DialogResult.OK;
        }
    }
}
