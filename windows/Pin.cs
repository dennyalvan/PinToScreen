// Jendela pin: gambar selalu di atas, dengan bayangan lembut (layered window).
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PinToScreen
{
    class PinForm : Form
    {
        static readonly int Margin_ = Ui.S(18);  // ruang untuk bayangan
        const int ThumbSize = 100;
        readonly Bitmap image;
        int zoom = 100;
        byte alpha = 255;
        bool minimized;
        Point dragOffset;
        bool dragging;

        public PinForm(Bitmap image, Point imageLocation)
        {
            this.image = image;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            Size s = ImageSize();
            Bounds = new Rectangle(imageLocation.X - Margin_, imageLocation.Y - Margin_, s.Width + Margin_ * 2, s.Height + Margin_ * 2);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x80000; // WS_EX_TOOLWINDOW (tidak di Alt+Tab) | WS_EX_LAYERED
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Render();
        }

        Size ImageSize()
        {
            double scale = zoom / 100.0;
            if (minimized) scale = Math.Min(1.0, (double)ThumbSize / Math.Max(image.Width, image.Height));
            return new Size(Math.Max(1, (int)Math.Round(image.Width * scale)), Math.Max(1, (int)Math.Round(image.Height * scale)));
        }

        // Bitmap jendela: bayangan + bingkai tipis + gambar.
        Bitmap BuildSurface()
        {
            Size s = ImageSize();
            Bitmap surface = new Bitmap(s.Width + Margin_ * 2, s.Height + Margin_ * 2, PixelFormat.Format32bppPArgb);
            DrawShadow(surface, new Rectangle(Margin_, Margin_, s.Width, s.Height));
            using (Graphics g = Graphics.FromImage(surface))
            {
                Rectangle dest = new Rectangle(Margin_, Margin_, s.Width, s.Height);
                g.InterpolationMode = s == image.Size ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.CompositingMode = CompositingMode.SourceCopy;
                using (ImageAttributes wrap = new ImageAttributes())
                {
                    wrap.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(image, dest, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, wrap);
                }
                g.PixelOffsetMode = PixelOffsetMode.Default;
                g.CompositingMode = CompositingMode.SourceOver;
                // Bingkai 1px di luar gambar agar tetap terlihat di latar gelap.
                using (Pen pen = new Pen(Color.FromArgb(210, 60, 170, 235), 1))
                    g.DrawRectangle(pen, dest.X - 1, dest.Y - 1, dest.Width + 1, dest.Height + 1);
            }
            return surface;
        }

        static void DrawShadow(Bitmap surface, Rectangle content)
        {
            int w = surface.Width, h = surface.Height;
            int drop = Margin_ / 5;                 // bayangan sedikit turun
            float radius = Margin_ - drop;
            Rectangle shadow = content;
            shadow.Offset(0, drop);
            BitmapData data = surface.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            int[] row = new int[w];
            for (int y = 0; y < h; y++)
            {
                int dy = Math.Max(Math.Max(shadow.Top - y, y - (shadow.Bottom - 1)), 0);
                for (int x = 0; x < w; x++)
                {
                    int dx = Math.Max(Math.Max(shadow.Left - x, x - (shadow.Right - 1)), 0);
                    float d = dx == 0 ? dy : dy == 0 ? dx : (float)Math.Sqrt(dx * dx + dy * dy);
                    float k = Math.Max(0f, 1f - d / radius);
                    // Alpha minimal 1 agar seluruh jendela tetap bisa diklik secara konsisten.
                    int a = Math.Max(1, (int)(170 * k * k));
                    row[x] = a << 24; // hitam premultiplied
                }
                Marshal.Copy(row, 0, new IntPtr(data.Scan0.ToInt64() + y * data.Stride), w);
            }
            surface.UnlockBits(data);
        }

        void Render()
        {
            using (Bitmap surface = BuildSurface())
            {
                IntPtr screen = Native.GetDC(IntPtr.Zero);
                IntPtr dc = Native.CreateCompatibleDC(screen);
                IntPtr hbmp = surface.GetHbitmap(Color.FromArgb(0));
                IntPtr old = Native.SelectObject(dc, hbmp);
                Native.POINT dst = new Native.POINT { X = Left, Y = Top };
                Native.POINT src = new Native.POINT();
                Native.SIZE size = new Native.SIZE { W = surface.Width, H = surface.Height };
                Native.BLEND blend = new Native.BLEND { Op = 0, Flags = 0, Alpha = alpha, Format = 1 };
                Native.UpdateLayeredWindow(Handle, screen, ref dst, ref size, dc, ref src, 0, ref blend, 2);
                UpdateBounds(); // samakan ukuran yang disimpan WinForms dengan jendela asli
                Native.SelectObject(dc, old);
                Native.DeleteObject(hbmp);
                Native.DeleteDC(dc);
                Native.ReleaseDC(IntPtr.Zero, screen);
            }
        }

        void SetZoom(int value)
        {
            zoom = Math.Max(20, Math.Min(500, value));
            Render();
        }

        void ToggleMinimize()
        {
            minimized = !minimized;
            Render();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) { dragging = true; dragOffset = e.Location; Cursor = Cursors.SizeAll; }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging) Location = new Point(Cursor.Position.X - dragOffset.X, Cursor.Position.Y - dragOffset.Y);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left) { dragging = false; Cursor = Cursors.Default; }
            // Klik kanan = tutup. Ditutup saat tombol dilepas agar klik tidak tembus ke jendela di bawah.
            else if (e.Button == MouseButtons.Right || e.Button == MouseButtons.Middle) Close();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left) { dragging = false; ToggleMinimize(); }
        }

        // Scroll = zoom, Ctrl+scroll = transparansi.
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int dir = Math.Sign(e.Delta);
            if ((ModifierKeys & Keys.Control) != 0) { alpha = (byte)Math.Max(30, Math.Min(255, alpha + dir * 25)); Render(); }
            else if (!minimized) SetZoom(zoom + dir * 10);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { Close(); return; }
            if (e.Control && e.KeyCode == Keys.C) Images.Copy(image);
            else if (e.Control && e.KeyCode == Keys.S) Images.Save(image, this);
            else if (e.KeyCode == Keys.D0) { minimized = false; alpha = 255; SetZoom(100); }
            else
            {
                int step = e.Shift ? 10 : 1;
                if (e.KeyCode == Keys.Left) Left -= step;
                else if (e.KeyCode == Keys.Right) Left += step;
                else if (e.KeyCode == Keys.Up) Top -= step;
                else if (e.KeyCode == Keys.Down) Top += step;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) image.Dispose();
            base.Dispose(disposing);
        }
    }
}
