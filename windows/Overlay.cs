// Overlay pemilihan area dan editor bergaya Lightshot.
// Hanya bagian yang berubah yang digambar ulang, dan hasilnya langsung dikirim ke layar
// (tanpa menunggu vblank) supaya posisi mouse yang tampil selalu yang terbaru.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace PinToScreen
{
    // Bitmap GDI di memori, untuk BitBlt cepat.
    class Surface : IDisposable
    {
        public readonly IntPtr Dc;
        readonly IntPtr bitmap, old;

        public Surface(int w, int h)
        {
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            Dc = Native.CreateCompatibleDC(screen);
            bitmap = Native.CreateCompatibleBitmap(screen, w, h);
            Native.ReleaseDC(IntPtr.Zero, screen);
            old = Native.SelectObject(Dc, bitmap);
        }

        public void Draw(Image img)
        {
            using (Graphics g = Graphics.FromHdc(Dc))
                g.DrawImage(img, new Rectangle(0, 0, img.Width, img.Height), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel);
        }

        public void Blit(Surface source, Rectangle r)
        {
            Native.BitBlt(Dc, r.X, r.Y, r.Width, r.Height, source.Dc, r.X, r.Y, Native.SRCCOPY);
        }

        public Bitmap ToBitmap() { return Image.FromHbitmap(bitmap); }

        public void Dispose()
        {
            Native.SelectObject(Dc, old);
            Native.DeleteObject(bitmap);
            Native.DeleteDC(Dc);
        }
    }

    enum SelectionAction { Cancel, Pin, Copy, Save, Ocr }

    class SelectionForm : Form
    {
        enum Drag { None, Create, Move, Resize, Draw, MoveText, MoveBar, Reorder }

        static readonly Glyph[] ToolItems = { Glyph.Arrow, Glyph.SketchArrow, Glyph.Line, Glyph.Rect, Glyph.FillRect,
                                              Glyph.Pen, Glyph.Marker, Glyph.Text, Glyph.Color, Glyph.Undo };
        static readonly Glyph[] ActionItems = { Glyph.Pin, Glyph.Copy, Glyph.Save, Glyph.Ocr, Glyph.Close };
        static readonly string[] ToolTips = { "Panah (Shift: 45°)", "Panah sketsa (Shift: balik lengkung)", "Garis (Shift: 45°)",
            "Kotak (Shift: persegi)", "Kotak blok", "Pena", "Marker (Shift: lurus)", "Teks (Esc: selesai)", "Warna", "Urungkan (Ctrl+Z)" };
        static readonly string[] ActionTips = { "Pin ke layar (Enter)", "Salin (Ctrl+C)", "Simpan (Ctrl+S)", "Baca teks / OCR", "Tutup (Esc)" };
        static readonly Color[] Palette = {
            Color.FromArgb(235, 40, 40), Color.FromArgb(255, 140, 0), Color.FromArgb(255, 220, 0), Color.FromArgb(40, 180, 70), Color.FromArgb(0, 180, 200),
            Color.FromArgb(25, 110, 230), Color.FromArgb(140, 70, 210), Color.FromArgb(240, 80, 160), Color.White, Color.Black };

        // Diingat antar-capture selama aplikasi berjalan.
        static Color color = Palette[0];
        static int level = 3;

        readonly Bitmap shot;
        readonly bool ocrMode;
        readonly SelectionAction? instant;   // pilih area lalu langsung Pin/Copy, tanpa toolbar
        readonly Size canvas;
        readonly Surface bright, dim, layer, back; // layer = gambar terang + anotasi yang sudah jadi
        readonly Surface dashH, dashV;
        readonly Font labelFont;
        readonly List<Shape> shapes = new List<Shape>();
        // Riwayat berupa potret daftar anotasi, sehingga pindah/edit teks juga bisa diurungkan.
        readonly Stack<Shape[]> undo = new Stack<Shape[]>();
        readonly Stack<Shape[]> redo = new Stack<Shape[]>();
        TextShape original;                 // teks lama yang sedang diangkat untuk digeser/diedit
        int originalIndex;
        Point textAtDragStart;
        bool textMoved;
        bool autoText;                      // alat Teks dipilih otomatis karena teks lama diklik
        readonly Timer caretTimer = new Timer();

        Rectangle sel, selAtDragStart, drawnSel;
        Point mouse, anchor;
        Drag drag = Drag.None;
        Tool tool = Tool.None;
        Shape active;
        bool paletteOpen;
        int handle = -1;                    // 0..7 searah jarum jam mulai kiri-atas
        int hoverTool = -1, hoverAction = -1;
        List<Rectangle> drawn = new List<Rectangle>();
        readonly List<Rectangle> extra = new List<Rectangle>(); // area tambahan yang harus digambar ulang
        Rectangle toolsDrawn, actionsDrawn, paletteDrawn;
        string barKey = "";
        int pressBar;                       // 0 tidak ada, 1 toolbar alat, 2 toolbar aksi
        int pressSlot = -1;                 // posisi tombol yang sedang ditekan/digeser
        Point barOffsetAtStart;
        bool swallowUp;                     // lepas tombol sesudah reset bukan sebuah klik

        public SelectionAction Action { get; private set; }
        public Rectangle Selection { get { return sel; } }

        public SelectionForm(Bitmap shot, Rectangle bounds, bool ocrMode, SelectionAction? instant)
        {
            this.shot = shot;
            this.ocrMode = ocrMode;
            this.instant = instant;
            canvas = shot.Size;
            bright = new Surface(canvas.Width, canvas.Height);
            dim = new Surface(canvas.Width, canvas.Height);
            layer = new Surface(canvas.Width, canvas.Height);
            back = new Surface(canvas.Width, canvas.Height);
            Rectangle all = new Rectangle(Point.Empty, canvas);
            bright.Draw(shot);
            layer.Blit(bright, all);
            dim.Blit(bright, all);
            using (Graphics g = Graphics.FromHdc(dim.Dc))
            using (Brush b = new SolidBrush(Color.FromArgb(120, Color.Black)))
                g.FillRectangle(b, all);
            back.Blit(dim, all);
            labelFont = new Font("Segoe UI", 12f * Ui.Scale, GraphicsUnit.Pixel);
            dashH = Dashes(canvas.Width, 1);
            dashV = Dashes(1, canvas.Height);

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            TopMost = true;
            ShowInTaskbar = false;
            Cursor = Cursors.Default; // sama seperti Lightshot: panah standar
            KeyPreview = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
            mouse = new Point(Cursor.Position.X - bounds.X, Cursor.Position.Y - bounds.Y);
            Compose();
            caretTimer.Interval = 530;
            caretTimer.Tick += delegate
            {
                TextShape t = active as TextShape;
                if (t == null) return;
                t.CaretOn = !t.CaretOn;
                Redraw();
            };
            caretTimer.Start();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Native.SetForegroundWindow(Handle);
            Activate();
        }

        // Hasil akhir: area terpilih beserta anotasinya.
        public Bitmap Export()
        {
            Bitmap result = new Bitmap(sel.Width, sel.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.DrawImage(shot, new Rectangle(0, 0, sel.Width, sel.Height), sel, GraphicsUnit.Pixel);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TranslateTransform(-sel.X, -sel.Y);
                foreach (Shape s in shapes) s.Draw(g);
            }
            return result;
        }

        // ---------- tata letak ----------

        Rectangle ScreenAt(Point p)
        {
            Rectangle r = Screen.FromPoint(new Point(p.X + Left, p.Y + Top)).Bounds;
            r.Offset(-Left, -Top);
            r.Intersect(new Rectangle(Point.Empty, canvas));
            return r.IsEmpty ? new Rectangle(Point.Empty, canvas) : r;
        }

        bool BarsVisible
        {
            get
            {
                return !ocrMode && instant == null && !sel.IsEmpty && (drag == Drag.None || drag == Drag.Draw || drag == Drag.MoveText
                    || drag == Drag.MoveBar || drag == Drag.Reorder);
            }
        }

        // Area pegang kotak teks yang sedang diketik: sedikit lebih luas dari bingkainya.
        bool InGrabArea(TextShape t, Point p)
        {
            Rectangle r = t.Bounds;
            r.Inflate(Ui.S(14), Ui.S(14));
            return r.Contains(p);
        }

        // Teks bisa digeser saat alat Teks aktif atau tanpa alat.
        bool OverText(Point p)
        {
            if (ocrMode || instant != null || !(tool == Tool.None || tool == Tool.Text)) return false;
            TextShape typing = active as TextShape;
            if (typing != null && InGrabArea(typing, p)) return true;
            return sel.Contains(p) && TextIndexAt(p) >= 0;
        }

        int TextIndexAt(Point p)
        {
            for (int i = shapes.Count - 1; i >= 0; i--)
                if (shapes[i] is TextShape && shapes[i].Bounds.Contains(p)) return i;
            return -1;
        }
        static int Cell { get { return Ui.S(28); } }
        static int Pad { get { return Ui.S(3); } }
        static int Gap { get { return Ui.S(6); } }

        static int Grip { get { return Ui.S(12); } } // pegangan untuk menggeser seluruh toolbar

        // Tempat otomatis ditambah geseran pengguna, tetap di dalam layar.
        Rectangle Shifted(Rectangle r, Point offset)
        {
            if (offset.IsEmpty) return r;
            r.Offset(offset);
            Rectangle screen = ScreenAt(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
            r.X = Math.Max(screen.Left, Math.Min(r.X, screen.Right - r.Width));
            r.Y = Math.Max(screen.Top, Math.Min(r.Y, screen.Bottom - r.Height));
            return r;
        }

        // Satu toolbar tegak di samping area: alat di atas, aksi di bawah, satu panel.

        Rectangle ActionBar() { return Shifted(AutoActionBar(), Settings.ToolOffset); }

        Rectangle ToolBar() { return Shifted(AutoToolBar(), Settings.ToolOffset); }

        Rectangle AutoColumn()
        {
            Size size = new Size(Cell + Pad * 2,
                Cell * ToolItems.Length + Pad * 2 + Grip + Cell * ActionItems.Length + Pad * 2);
            Rectangle screen = ScreenAt(new Point(sel.Right - 1, sel.Bottom - 1));
            int x = sel.Right + Gap;
            if (x + size.Width > screen.Right) x = sel.Left - Gap - size.Width;
            if (x < screen.Left) x = Math.Max(screen.Left, Math.Min(sel.Right, screen.Right - size.Width));
            int y = Math.Max(screen.Top, Math.Min(sel.Bottom - size.Height, screen.Bottom - size.Height));
            return new Rectangle(new Point(x, y), size);
        }

        Rectangle AutoToolBar()
        {
            Rectangle c = AutoColumn();
            return new Rectangle(c.X, c.Y, c.Width, Cell * ToolItems.Length + Pad * 2 + Grip);
        }

        Rectangle AutoActionBar()
        {
            Rectangle c = AutoColumn();
            int top = c.Y + Cell * ToolItems.Length + Pad * 2 + Grip;
            return new Rectangle(c.X, top, c.Width, Cell * ActionItems.Length + Pad * 2);
        }

        Rectangle ToolButton(int i) { Rectangle t = ToolBar(); return new Rectangle(t.X + Pad, t.Y + Pad + Grip + i * Cell, Cell, Cell); }
        Rectangle Button(int i) { Rectangle t = ActionBar(); return new Rectangle(t.X + Pad, t.Y + Pad + i * Cell, Cell, Cell); }

        Rectangle PaletteBox()
        {
            Rectangle colorButton = ToolButton(Array.IndexOf(Settings.ToolOrder, 8));
            Size size = new Size(Cell * 5 + Pad * 2, Cell * 2 + Pad * 2);
            Rectangle screen = ScreenAt(colorButton.Location);
            int x = ToolBar().Left - size.Width - Pad;
            if (x < screen.Left) x = ToolBar().Right + Pad;
            int y = Math.Min(colorButton.Top, screen.Bottom - size.Height);
            return new Rectangle(new Point(x, y), size);
        }

        Rectangle Swatch(int i)
        {
            Rectangle p = PaletteBox();
            return new Rectangle(p.X + Pad + (i % 5) * Cell, p.Y + Pad + (i / 5) * Cell, Cell, Cell);
        }

        Point[] HandlePoints()
        {
            int l = sel.Left, t = sel.Top, r = sel.Right - 1, b = sel.Bottom - 1, cx = (l + r) / 2, cy = (t + b) / 2;
            return new Point[] { new Point(l, t), new Point(cx, t), new Point(r, t), new Point(r, cy),
                                 new Point(r, b), new Point(cx, b), new Point(l, b), new Point(l, cy) };
        }

        int HandleAt(Point p)
        {
            if (sel.IsEmpty) return -1;
            int reach = Ui.S(6);
            Point[] pts = HandlePoints();
            for (int i = 0; i < pts.Length; i++)
                if (Math.Abs(p.X - pts[i].X) <= reach && Math.Abs(p.Y - pts[i].Y) <= reach) return i;
            return -1;
        }

        bool OverBars(Point p)
        {
            return BarsVisible && (ToolBar().Contains(p) || ActionBar().Contains(p) || (paletteOpen && PaletteBox().Contains(p)));
        }

        static int IndexIn(Rectangle bar, Point p, bool vertical, int count, int lead)
        {
            if (!bar.Contains(p)) return -1;
            int along = (vertical ? p.Y - bar.Y : p.X - bar.X) - Pad - lead;
            if (along < 0) return -1;
            int i = along / Cell;
            return i < count ? i : -1;
        }

        // Toolbar yang pegangannya ada di titik p: 1 alat, 2 aksi, 0 bukan pegangan.
        int GripAt(Point p)
        {
            if (!BarsVisible || (paletteOpen && PaletteBox().Contains(p))) return 0;
            Rectangle t = ToolBar();
            return t.Contains(p) && p.Y < t.Y + Pad + Grip ? 1 : 0;
        }

        Cursor CursorFor(Point p)
        {
            if (drag == Drag.Create || drag == Drag.Draw) return tool == Tool.Text ? Cursors.IBeam : Cursors.Default;
            if (drag == Drag.Move || drag == Drag.MoveText) return Cursors.SizeAll;
            if (drag == Drag.MoveBar) return Cursors.SizeAll;
            if (drag == Drag.Reorder) return Cursors.Hand;
            if (OverBars(p)) return GripAt(p) != 0 ? Cursors.SizeAll : Cursors.Default;
            if (drag == Drag.None && OverText(p)) return Cursors.SizeAll;
            int h = drag == Drag.Resize ? handle : HandleAt(p);
            if (h >= 0)
            {
                Cursor[] c = { Cursors.SizeNWSE, Cursors.SizeNS, Cursors.SizeNESW, Cursors.SizeWE };
                return c[h % 4];
            }
            if (!sel.Contains(p)) return Cursors.Default;
            if (tool == Tool.Text) return Cursors.IBeam;
            return tool == Tool.None ? Cursors.SizeAll : Cursors.Default;
        }

        Rectangle SizeLabel(out string text)
        {
            text = sel.Width + "x" + sel.Height;
            Size s = TextRenderer.MeasureText(text, labelFont);
            s = new Size(s.Width + Ui.S(6), s.Height + Ui.S(4));
            int y = sel.Top - s.Height - Ui.S(4);
            if (y < ScreenAt(sel.Location).Top) y = sel.Top + Ui.S(4);
            int x = Math.Min(sel.Left, canvas.Width - s.Width);
            return new Rectangle(new Point(x, y), s);
        }

        Rectangle FloatingLabel(string text, Point near)
        {
            Size s = TextRenderer.MeasureText(text, labelFont);
            s = new Size(s.Width + Ui.S(10), s.Height + Ui.S(6));
            Rectangle screen = ScreenAt(near);
            int x = near.X + Ui.S(14), y = near.Y + Ui.S(20);
            if (x + s.Width > screen.Right) x = near.X - s.Width - Ui.S(6);
            if (y + s.Height > screen.Bottom) y = near.Y - s.Height - Ui.S(6);
            return new Rectangle(new Point(x, y), s);
        }

        // Teks petunjuk yang mengikuti kursor, kalau ada.
        string HintText()
        {
            if (sel.IsEmpty) return drag == Drag.None ? (ocrMode ? "Select text area (OCR)" : instant == SelectionAction.Pin ? "Select area to pin" : instant == SelectionAction.Copy ? "Select area to copy" : "Select area") : null;
            if (drag != Drag.None || !BarsVisible) return null;
            if (hoverTool >= 0) return ToolTips[Settings.ToolOrder[hoverTool]];
            if (hoverAction >= 0) return ActionTips[Settings.ActionOrder[hoverAction]];
            if (GripAt(mouse) != 0) return "Seret untuk pindah (klik 2x: reset)";
            return null;
        }

        // Lingkaran seukuran ketebalan di ujung kursor saat alat gambar aktif.
        Rectangle BrushRing()
        {
            if (tool == Tool.None || tool == Tool.Text || tool == Tool.FillRect || !sel.Contains(mouse) || OverBars(mouse) || HandleAt(mouse) >= 0)
                return Rectangle.Empty;
            int d = (int)Math.Max(4, (tool == Tool.Marker ? level * 5 : level) * Ui.Scale);
            return new Rectangle(mouse.X - d / 2, mouse.Y - d / 2, d, d);
        }

        // Area hiasan yang ikut berubah tiap frame (bingkai, handle, label, cincin kuas).
        List<Rectangle> Decorations()
        {
            List<Rectangle> list = new List<Rectangle>();
            string hint = HintText();
            if (hint != null) list.Add(FloatingLabel(hint, mouse));
            if (sel.IsEmpty) return list;
            int m = Ui.S(6);
            list.Add(new Rectangle(sel.Left - m, sel.Top - m, sel.Width + m * 2, m * 2));
            list.Add(new Rectangle(sel.Left - m, sel.Bottom - m, sel.Width + m * 2, m * 2));
            list.Add(new Rectangle(sel.Left - m, sel.Top - m, m * 2, sel.Height + m * 2));
            list.Add(new Rectangle(sel.Right - m, sel.Top - m, m * 2, sel.Height + m * 2));
            string text;
            list.Add(SizeLabel(out text));
            Rectangle ring = BrushRing();
            if (!ring.IsEmpty) { ring.Inflate(3, 3); list.Add(ring); }
            return list;
        }

        // ---------- menggambar ----------

        // Perbarui back buffer; kembalikan area yang berubah.
        Region Compose()
        {
            List<Rectangle> now = Decorations();
            Region dirty = new Region(Rectangle.Empty);
            using (Region diff = new Region(drawnSel))
            {
                diff.Xor(sel);
                dirty.Union(diff);
            }
            foreach (Rectangle r in drawn) dirty.Union(r);
            foreach (Rectangle r in now) dirty.Union(r);
            foreach (Rectangle r in extra) dirty.Union(r);
            extra.Clear();
            if (active != null) dirty.Union(active.TakeDirty());

            // Toolbar hanya digambar ulang kalau tampilannya berubah.
            bool bars = BarsVisible;
            Rectangle tools = bars ? ToolBar() : Rectangle.Empty;
            Rectangle actions = bars ? ActionBar() : Rectangle.Empty;
            Rectangle palette = bars && paletteOpen ? PaletteBox() : Rectangle.Empty;
            string key = "" + tools + actions + palette + hoverTool + "," + hoverAction + "," + tool + color.ToArgb()
                + "/" + string.Join("", Array.ConvertAll(Settings.ToolOrder, delegate(int v) { return v.ToString(); }))
                + "/" + string.Join("", Array.ConvertAll(Settings.ActionOrder, delegate(int v) { return v.ToString(); }))
                + "/" + (drag == Drag.Reorder ? pressBar * 100 + pressSlot : -1);
            if (key != barKey)
            {
                foreach (Rectangle r in new Rectangle[] { tools, actions, palette, toolsDrawn, actionsDrawn, paletteDrawn })
                    if (!r.IsEmpty) dirty.Union(r);
                barKey = key;
                toolsDrawn = tools;
                actionsDrawn = actions;
                paletteDrawn = palette;
            }
            dirty.Intersect(new Rectangle(Point.Empty, canvas));

            using (Matrix identity = new Matrix())
                foreach (RectangleF f in dirty.GetRegionScans(identity))
                {
                    Rectangle r = Rectangle.Round(f);
                    back.Blit(dim, r);
                    Rectangle inside = Rectangle.Intersect(r, sel);
                    if (!inside.IsEmpty) back.Blit(layer, inside);
                }

            if (active != null && !sel.IsEmpty)
                using (Graphics g = Graphics.FromHdc(back.Dc))
                {
                    g.SetClip(dirty, CombineMode.Replace);
                    g.IntersectClip(sel);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    active.Draw(g);
                }

            if (!sel.IsEmpty) DrawBorder();
            using (Graphics g = Graphics.FromHdc(back.Dc))
            {
                g.SetClip(dirty, CombineMode.Replace);
                DrawDecorations(g, dirty);
            }
            drawn = now;
            drawnSel = sel;
            return dirty;
        }

        static Surface Dashes(int w, int h)
        {
            Surface s = new Surface(w, h);
            using (Graphics g = Graphics.FromHdc(s.Dc))
            {
                g.Clear(Color.Black);
                for (int i = 0; i < Math.Max(w, h); i += 8)
                    g.FillRectangle(Brushes.White, w > 1 ? i : 0, h > 1 ? i : 0, w > 1 ? 4 : 1, h > 1 ? 4 : 1);
            }
            return s;
        }

        void DrawBorder()
        {
            Native.BitBlt(back.Dc, sel.Left, sel.Top, sel.Width, 1, dashH.Dc, 0, 0, Native.SRCCOPY);
            Native.BitBlt(back.Dc, sel.Left, sel.Bottom - 1, sel.Width, 1, dashH.Dc, 0, 0, Native.SRCCOPY);
            Native.BitBlt(back.Dc, sel.Left, sel.Top, 1, sel.Height, dashV.Dc, 0, 0, Native.SRCCOPY);
            Native.BitBlt(back.Dc, sel.Right - 1, sel.Top, 1, sel.Height, dashV.Dc, 0, 0, Native.SRCCOPY);
        }

        void DrawDecorations(Graphics g, Region dirty)
        {
            if (!sel.IsEmpty)
            {
                int h = Ui.S(6);
                foreach (Point p in HandlePoints())
                {
                    Rectangle box = new Rectangle(p.X - h / 2, p.Y - h / 2, h, h);
                    g.FillRectangle(Brushes.Black, box);
                    g.DrawRectangle(Pens.White, box);
                }
                string text;
                Rectangle label = SizeLabel(out text);
                DrawLabel(g, label, text);

                Rectangle ring = BrushRing();
                if (!ring.IsEmpty)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.DrawEllipse(Pens.White, ring);
                    ring.Inflate(1, 1);
                    g.DrawEllipse(Pens.Black, ring);
                    g.SmoothingMode = SmoothingMode.None;
                }
            }

            if (BarsVisible)
            {
                // Toolbar alat digambar terakhir: sama dengan prioritas klik kalau keduanya bertumpuk.
                // Satu panel membungkus alat dan aksi; garis pemisah tipis di antaranya.
                Rectangle column = Rectangle.Union(toolsDrawn, actionsDrawn);
                if (dirty.IsVisible(column))
                {
                    DrawPanel(g, column);
                    g.SmoothingMode = SmoothingMode.None;
                    g.DrawLine(Pens.Gray, column.Left + Pad, actionsDrawn.Top, column.Right - Pad, actionsDrawn.Top);
                    DrawBar(g, toolsDrawn, ToolItems, true);
                    DrawBar(g, actionsDrawn, ActionItems, false);
                }
                if (paletteOpen && dirty.IsVisible(paletteDrawn)) DrawPalette(g);
            }

            string hint = HintText();
            if (hint != null) DrawLabel(g, FloatingLabel(hint, mouse), hint);
        }

        void DrawLabel(Graphics g, Rectangle r, string text)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Rounded(r, Ui.S(3)))
            using (Brush b = new SolidBrush(Color.FromArgb(210, 0, 0, 0)))
                g.FillPath(b, path);
            g.SmoothingMode = SmoothingMode.None;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (StringFormat f = new StringFormat())
            {
                f.Alignment = StringAlignment.Center;
                f.LineAlignment = StringAlignment.Center;
                f.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(text, labelFont, Brushes.White, r, f);
            }
        }

        static GraphicsPath Rounded(Rectangle r, int radius)
        {
            int d = Math.Max(1, radius * 2);
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.Left, r.Top, d, d, 180, 90);
            p.AddArc(r.Right - d - 1, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d - 1, r.Bottom - d - 1, d, d, 0, 90);
            p.AddArc(r.Left, r.Bottom - d - 1, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        static void DrawPanel(Graphics g, Rectangle r)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Rounded(r, Ui.S(3)))
            using (Brush fill = new SolidBrush(Color.FromArgb(236, 238, 240)))
            {
                g.FillPath(fill, path);
                g.DrawPath(Pens.Gray, path);
            }
        }

        void DrawBar(Graphics g, Rectangle bar, Glyph[] items, bool isTools)
        {
            if (isTools)
            {
                g.SmoothingMode = SmoothingMode.None;
                int dot = Math.Max(2, Ui.S(2));
                for (int k = -1; k <= 1; k++)
                {
                    int cx = bar.X + bar.Width / 2;
                    int cy = bar.Y + Pad + Grip / 2 + k * dot * 2;
                    g.FillRectangle(Brushes.Gray, cx - dot / 2, cy - dot / 2, dot, dot);
                }
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int[] order = isTools ? Settings.ToolOrder : Settings.ActionOrder;
            for (int i = 0; i < items.Length; i++)
            {
                Rectangle b = isTools ? ToolButton(i) : Button(i);
                int id = order[i];
                bool moving = drag == Drag.Reorder && pressBar == (isTools ? 1 : 2) && pressSlot == i;
                bool hover = moving || (isTools ? hoverTool : hoverAction) == i;
                bool on = isTools && id < 8 && tool == (Tool)(id + 1);
                if (moving) using (Brush br = new SolidBrush(Color.FromArgb(255, 226, 150))) g.FillRectangle(br, b);
                else if (on) using (Brush br = new SolidBrush(Color.FromArgb(190, 215, 240))) g.FillRectangle(br, b);
                else if (hover) g.FillRectangle(Brushes.White, b);
                Rectangle icon = b;
                icon.Inflate(-Ui.S(5), -Ui.S(5));
                Color c = items[id] == Glyph.Color ? color : (on || hover ? Color.FromArgb(18, 120, 200) : Color.FromArgb(45, 45, 45));
                Icons.Draw(g, items[id], icon, c);
            }
        }

        void DrawPalette(Graphics g)
        {
            DrawPanel(g, paletteDrawn);
            g.SmoothingMode = SmoothingMode.None;
            for (int i = 0; i < Palette.Length; i++)
            {
                Rectangle r = Swatch(i);
                r.Inflate(-Ui.S(3), -Ui.S(3));
                using (Brush b = new SolidBrush(Palette[i])) g.FillRectangle(b, r);
                g.DrawRectangle(Palette[i].ToArgb() == color.ToArgb() ? Pens.DodgerBlue : Pens.Gray, r);
            }
        }

        void Present(Region dirty)
        {
            if (!IsHandleCreated || !Visible) return;
            IntPtr dc = Native.GetDC(Handle);
            using (Matrix identity = new Matrix())
                foreach (RectangleF f in dirty.GetRegionScans(identity))
                {
                    Rectangle r = Rectangle.Round(f);
                    Native.BitBlt(dc, r.X, r.Y, r.Width, r.Height, back.Dc, r.X, r.Y, Native.SRCCOPY);
                }
            Native.ReleaseDC(Handle, dc);
        }

        void Redraw()
        {
            using (Region dirty = Compose()) Present(dirty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Rectangle r = e.ClipRectangle;
            IntPtr dc = e.Graphics.GetHdc();
            Native.BitBlt(dc, r.X, r.Y, r.Width, r.Height, back.Dc, r.X, r.Y, Native.SRCCOPY);
            e.Graphics.ReleaseHdc(dc);
        }

        // ---------- anotasi ----------

        void DrawOnLayer(Shape s)
        {
            using (Graphics g = Graphics.FromHdc(layer.Dc))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                s.Draw(g);
            }
        }

        void Commit()
        {
            if (active == null) return;
            Shape s = active;
            active = null;
            TextShape t = s as TextShape;
            extra.Add(s.Bounds);
            if (t != null) t.Editing = false;
            if (original != null)
            {
                // Teks lama dikembalikan ke urutannya; riwayat hanya dicatat kalau ada perubahan.
                TextShape before = original;
                original = null;
                bool same = t.IsValid && t.Origin == before.Origin && t.Level == before.Level
                    && t.Color == before.Color && t.Value.ToString() == before.Value.ToString();
                if (same) shapes.Insert(originalIndex, before);
                else
                {
                    shapes.Insert(originalIndex, before);
                    Remember();
                    shapes.RemoveAt(originalIndex);
                    if (t.IsValid) shapes.Insert(originalIndex, t);
                }
                RebuildLayer();
                return;
            }
            if (!s.IsValid) return;
            Remember();
            shapes.Add(s);
            DrawOnLayer(s);
        }

        void Remember()
        {
            undo.Push(shapes.ToArray());
            redo.Clear();
        }

        // Angkat teks yang sudah jadi supaya bisa digeser atau diketik lagi.
        void PickUpText(int index)
        {
            originalIndex = index;
            original = (TextShape)shapes[index];
            TextShape copy = original.Clone();
            shapes.RemoveAt(index);
            RebuildLayer();
            active = copy;
        }

        void RebuildLayer()
        {
            layer.Blit(bright, new Rectangle(Point.Empty, canvas));
            foreach (Shape s in shapes) DrawOnLayer(s);
            extra.Add(sel);
        }

        void Undo() { Commit(); Restore(undo, redo); }

        void Redo() { Commit(); Restore(redo, undo); }

        void Restore(Stack<Shape[]> from, Stack<Shape[]> to)
        {
            if (from.Count == 0) return;
            to.Push(shapes.ToArray());
            shapes.Clear();
            shapes.AddRange(from.Pop());
            RebuildLayer();
        }

        void SetTool(Tool value)
        {
            Commit();
            tool = tool == value ? Tool.None : value;
            autoText = false;
            paletteOpen = tool != Tool.None; // pilih alat sekaligus pilih warna, baru gambar
        }

        void SetColor(Color value)
        {
            color = value;
            paletteOpen = false;
            if (active != null) { active.Color = value; extra.Add(active.Bounds); }
        }

        // ---------- interaksi ----------

        void Finish(SelectionAction action)
        {
            if (action != SelectionAction.Cancel && sel.IsEmpty) return;
            Commit();
            Action = action;
            Close();
        }

        void UpdateHover(Point p)
        {
            hoverTool = BarsVisible && drag == Drag.None ? IndexIn(ToolBar(), p, true, ToolItems.Length, Grip) : -1;
            hoverAction = BarsVisible && drag == Drag.None ? IndexIn(ActionBar(), p, true, ActionItems.Length, 0) : -1;
        }

        void PointerDown(Point p)
        {
            mouse = p;
            if (OverBars(p)) { PressBar(p); return; } // aksi dijalankan saat tombol dilepas
            pressBar = 0;
            paletteOpen = false;
            anchor = p;
            selAtDragStart = sel;
            handle = HandleAt(p);
            hoverTool = hoverAction = -1;

            if (handle < 0 && OverText(p))
            {
                TextShape typing = active as TextShape;
                if (typing == null || !InGrabArea(typing, p))
                {
                    Commit();
                    int index = TextIndexAt(p);
                    if (index >= 0) PickUpText(index);
                }
                typing = active as TextShape;
                if (typing != null)
                {
                    textAtDragStart = typing.Origin;
                    textMoved = false;
                    drag = Drag.MoveText;
                    Redraw();
                    return;
                }
            }

            Commit();
            if (autoText) { tool = Tool.None; autoText = false; }
            if (handle >= 0) drag = Drag.Resize;
            else if (tool != Tool.None)
            {
                if (sel.Contains(p))
                {
                    active = Shape.Create(tool, p, color, level);
                    drag = Drag.Draw;
                }
            }
            else if (sel.Contains(p)) drag = Drag.Move;
            else { drag = Drag.Create; sel = Rectangle.Empty; }
            Redraw();
        }

        // Tekan di toolbar: pegangan menggeser seluruh toolbar, tombol bisa diklik atau diseret.
        void PressBar(Point p)
        {
            anchor = p;
            pressBar = 0;
            pressSlot = -1;
            int grip = GripAt(p);
            if (grip != 0)
            {
                pressBar = grip;
                Rectangle now = grip == 1 ? ToolBar() : ActionBar();
                Rectangle auto = grip == 1 ? AutoToolBar() : AutoActionBar();
                barOffsetAtStart = new Point(now.X - auto.X, now.Y - auto.Y);
                drag = Drag.MoveBar;
            }
            else if (!(paletteOpen && PaletteBox().Contains(p)))
            {
                int t = IndexIn(ToolBar(), p, true, ToolItems.Length, Grip);
                int a = IndexIn(ActionBar(), p, true, ActionItems.Length, 0);
                if (t >= 0) { pressBar = 1; pressSlot = t; }
                else if (a >= 0) { pressBar = 2; pressSlot = a; }
            }
            UpdateHover(p);
            Cursor = CursorFor(p);
            Redraw();
        }

        // Tombol yang diseret langsung pindah ke posisi di bawah kursor.
        void ReorderTo(Point p)
        {
            bool vertical = pressBar == 1;
            int[] order = vertical ? Settings.ToolOrder : Settings.ActionOrder;
            int slot = IndexIn(vertical ? ToolBar() : ActionBar(), p, true, order.Length, vertical ? Grip : 0);
            if (slot < 0 || slot == pressSlot) return;
            List<int> list = new List<int>(order);
            int id = list[pressSlot];
            list.RemoveAt(pressSlot);
            list.Insert(slot, id);
            list.CopyTo(order);
            pressSlot = slot;
        }

        void SaveLayout()
        {
            try { Settings.Save(); }
            catch (System.IO.IOException) { }
            catch (UnauthorizedAccessException) { } // susunan tetap berlaku sampai aplikasi ditutup
        }

        void PointerMove(Point p)
        {
            mouse = p;
            // Geser sedikit saat klik tidak dianggap menyeret tombol.
            if (drag == Drag.None && pressBar != 0 && pressSlot >= 0
                && Math.Max(Math.Abs(p.X - anchor.X), Math.Abs(p.Y - anchor.Y)) > Ui.S(5))
            {
                drag = Drag.Reorder;
                paletteOpen = false;
            }
            if (drag == Drag.Reorder) ReorderTo(p);
            else if (drag == Drag.MoveBar)
            {
                Point offset = new Point(barOffsetAtStart.X + p.X - anchor.X, barOffsetAtStart.Y + p.Y - anchor.Y);
                if (p != anchor)
                {
                    if (pressBar == 1) Settings.ToolOffset = offset; else Settings.ActionOffset = offset;
                }
            }
            else if (drag == Drag.Create) sel = Span(anchor.X, anchor.Y, p.X, p.Y);
            else if (drag == Drag.Move)
            {
                Rectangle s = selAtDragStart;
                s.X = Math.Max(0, Math.Min(canvas.Width - s.Width, s.X + p.X - anchor.X));
                s.Y = Math.Max(0, Math.Min(canvas.Height - s.Height, s.Y + p.Y - anchor.Y));
                sel = s;
            }
            else if (drag == Drag.Resize)
            {
                Rectangle s = selAtDragStart;
                int l = s.Left, t = s.Top, r = s.Right, b = s.Bottom;
                if (handle == 0 || handle == 6 || handle == 7) l = p.X;
                if (handle >= 2 && handle <= 4) r = p.X + 1;
                if (handle <= 2) t = p.Y;
                if (handle >= 4 && handle <= 6) b = p.Y + 1;
                sel = Span(l, t, r, b);
            }
            else if (drag == Drag.Draw && active != null) active.Drag(p, (ModifierKeys & Keys.Shift) != 0);
            else if (drag == Drag.MoveText)
            {
                // Getaran kecil saat klik tidak dianggap menggeser.
                if (Math.Abs(p.X - anchor.X) > 2 || Math.Abs(p.Y - anchor.Y) > 2) textMoved = true;
                if (textMoved)
                    MoveText(new Point(textAtDragStart.X + p.X - anchor.X, textAtDragStart.Y + p.Y - anchor.Y));
            }
            UpdateHover(p);
            Cursor = CursorFor(p);
            Redraw();
        }

        void PointerUp(Point p)
        {
            if (swallowUp) { swallowUp = false; return; }
            if (drag == Drag.MoveBar || drag == Drag.Reorder)
            {
                PointerMove(p);
                drag = Drag.None;
                pressBar = 0;
                SaveLayout();
                UpdateHover(p);
                Cursor = CursorFor(p);
                Redraw();
                return;
            }
            pressBar = 0;
            if (drag == Drag.None)
            {
                if (paletteOpen && PaletteBox().Contains(p))
                {
                    for (int i = 0; i < Palette.Length; i++) if (Swatch(i).Contains(p)) SetColor(Palette[i]);
                }
                else if (BarsVisible)
                {
                    int t = IndexIn(ToolBar(), p, true, ToolItems.Length, Grip);
                    int a = IndexIn(ActionBar(), p, true, ActionItems.Length, 0);
                    if (t >= 0) t = Settings.ToolOrder[t];
                    if (a >= 0) a = Settings.ActionOrder[a];
                    if (t >= 0)
                    {
                        if (t < 8) SetTool((Tool)(t + 1));
                        else if (t == 8) paletteOpen = !paletteOpen;
                        else Undo();
                    }
                    else if (a >= 0)
                    {
                        Finish(new SelectionAction[] { SelectionAction.Pin, SelectionAction.Copy, SelectionAction.Save, SelectionAction.Ocr, SelectionAction.Cancel }[a]);
                        return;
                    }
                }
                Redraw();
                return;
            }
            PointerMove(p);
            Drag was = drag;
            drag = Drag.None;
            if (was == Drag.Draw)
            {
                if (!(active is TextShape)) Commit(); // teks tetap diedit sampai Esc / klik lain
            }
            else if (was == Drag.MoveText)
            {
                // Setelah digeser tetap dalam mode ketik, dengan kursor di posisi baru.
                if (tool == Tool.None) { tool = Tool.Text; autoText = true; }
                TextShape moved = active as TextShape;
                if (moved != null) moved.CaretOn = true;
            }
            else if (sel.Width < 3 || sel.Height < 3) sel = Rectangle.Empty;
            else if (ocrMode && was == Drag.Create) { Finish(SelectionAction.Ocr); return; }
            else if (instant != null && was == Drag.Create) { Finish(instant.Value); return; }
            UpdateHover(p);
            Cursor = CursorFor(p);
            Redraw();
        }

        // Teks dijaga tetap di dalam area terpilih agar tidak terpotong habis.
        void MoveText(Point to)
        {
            TextShape t = active as TextShape;
            if (t == null) return;
            to.X = Math.Max(sel.Left, Math.Min(sel.Right - Ui.S(10), to.X));
            to.Y = Math.Max(sel.Top, Math.Min(sel.Bottom - Ui.S(10), to.Y));
            t.Origin = to;
        }

        Rectangle Span(int x1, int y1, int x2, int y2)
        {
            Rectangle r = Rectangle.FromLTRB(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
            r.Intersect(new Rectangle(Point.Empty, canvas));
            return r;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) PointerDown(e.Location);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (e.Location != mouse) PointerMove(e.Location);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) PointerUp(e.Location);
            else if (e.Button == MouseButtons.Right)
            {
                // Klik kanan: lepas alat dulu, baru menutup, agar coretan tidak hilang tak sengaja.
                if (tool != Tool.None || paletteOpen) { Commit(); tool = Tool.None; autoText = false; paletteOpen = false; Redraw(); }
                else Finish(SelectionAction.Cancel);
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            int grip = GripAt(e.Location);
            if (e.Button == MouseButtons.Left && grip != 0)
            {
                // Klik 2x pada pegangan: posisi dan susunan toolbar itu kembali ke semula.
                int[] order = grip == 1 ? Settings.ToolOrder : Settings.ActionOrder;
                for (int i = 0; i < order.Length; i++) order[i] = i;
                if (grip == 1) Settings.ToolOffset = Point.Empty; else Settings.ActionOffset = Point.Empty;
                drag = Drag.None;
                pressBar = 0;
                swallowUp = true;
                SaveLayout();
                Redraw();
                return;
            }
            if (e.Button == MouseButtons.Left && tool == Tool.None && !ocrMode && instant == null && sel.Contains(e.Location) && !OverBars(e.Location))
                Finish(SelectionAction.Pin);
        }

        // Scroll mengatur ketebalan garis / ukuran teks.
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (ocrMode || instant != null) return;
            level = Math.Max(1, Math.Min(12, level + Math.Sign(e.Delta)));
            if (active != null)
            {
                extra.Add(active.Bounds);
                active.Level = level;
                extra.Add(active.Bounds);
            }
            Redraw();
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            TextShape t = active as TextShape;
            if (t == null) return;
            if (e.KeyChar == '\b') { if (t.Value.Length > 0) t.Value.Length--; }
            else if (e.KeyChar == '\r') t.Value.Append('\n');
            else if (!char.IsControl(e.KeyChar)) t.Value.Append(e.KeyChar);
            t.CaretOn = true;
            e.Handled = true;
            Redraw();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            bool ctrl = (keyData & Keys.Control) != 0;

            TextShape typing = active as TextShape;
            if (typing != null)
            {
                if (key == Keys.Escape || (ctrl && key == Keys.Enter)) { Commit(); Redraw(); return true; }
                if (key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down)
                {
                    int step = (keyData & Keys.Shift) != 0 ? 10 : 1;
                    MoveText(new Point(typing.Origin.X + (key == Keys.Left ? -step : key == Keys.Right ? step : 0),
                                       typing.Origin.Y + (key == Keys.Up ? -step : key == Keys.Down ? step : 0)));
                    Redraw();
                    return true;
                }
                if (ctrl && key == Keys.V)
                {
                    if (Clipboard.ContainsText()) typing.Value.Append(Clipboard.GetText().Replace("\r", ""));
                    Redraw();
                    return true;
                }
                // Tombol lain diteruskan agar menjadi karakter (OnKeyPress).
                return false;
            }

            if (key == Keys.Escape) Finish(SelectionAction.Cancel);
            else if (ocrMode || instant != null) return base.ProcessCmdKey(ref msg, keyData);
            else if (key == Keys.Enter) Finish(SelectionAction.Pin);
            else if (ctrl && key == Keys.C) Finish(SelectionAction.Copy);
            else if (ctrl && key == Keys.S) Finish(SelectionAction.Save);
            else if (ctrl && key == Keys.Z) { Undo(); Redraw(); }
            else if (ctrl && key == Keys.Y) { Redo(); Redraw(); }
            else if (ctrl && key == Keys.A) { sel = ScreenAt(mouse); drag = Drag.None; Redraw(); }
            else if (!sel.IsEmpty && (key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down))
            {
                int dx = key == Keys.Left ? -1 : key == Keys.Right ? 1 : 0;
                int dy = key == Keys.Up ? -1 : key == Keys.Down ? 1 : 0;
                Rectangle s = sel;
                if ((keyData & Keys.Shift) != 0) { s.Width = Math.Max(3, s.Width + dx); s.Height = Math.Max(3, s.Height + dy); }
                else s.Offset(dx, dy);
                s.Intersect(new Rectangle(Point.Empty, canvas));
                if (!s.IsEmpty) sel = s;
                Redraw();
            }
            else return base.ProcessCmdKey(ref msg, keyData);
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                caretTimer.Dispose();
                bright.Dispose();
                dim.Dispose();
                layer.Dispose();
                back.Dispose();
                dashH.Dispose();
                dashV.Dispose();
                labelFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
