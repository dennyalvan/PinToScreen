// OCR memakai mesin bawaan Windows (Windows.Media.Ocr), berjalan lokal tanpa internet.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using Size = System.Drawing.Size;

namespace PinToScreen
{
    static class Ocr
    {
        public static string Recognize(Bitmap image)
        {
            // Diperbesar 2x karena teks layar yang kecil jauh lebih sering terbaca benar.
            int max = (int)OcrEngine.MaxImageDimension;
            double scale = Math.Min(2.0, (double)max / Math.Max(image.Width, image.Height));
            int pad = 16;
            int w = Math.Max(1, (int)(image.Width * scale)), h = Math.Max(1, (int)(image.Height * scale));
            if (Math.Max(w, h) + pad * 2 > max) pad = 0;
            using (Bitmap big = new Bitmap(w + pad * 2, h + pad * 2, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(big))
                {
                    g.Clear(image.GetPixel(0, 0));
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(image, new Rectangle(pad, pad, w, h));
                }
                BitmapData data = big.LockBits(new Rectangle(0, 0, big.Width, big.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                byte[] pixels = new byte[big.Width * big.Height * 4]; // 32bpp: stride = lebar x 4
                Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                big.UnlockBits(data);
                int bw = big.Width, bh = big.Height;
                return Task.Factory.StartNew(() => Read(pixels, bw, bh)).Result;
            }
        }

        static string Read(byte[] pixels, int width, int height)
        {
            DataWriter writer = new DataWriter();
            writer.WriteBytes(pixels);
            SoftwareBitmap bitmap = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Bgra8, width, height);
            OcrEngine engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine == null)
                foreach (var language in OcrEngine.AvailableRecognizerLanguages)
                {
                    engine = OcrEngine.TryCreateFromLanguage(language);
                    break;
                }
            if (engine == null) throw new InvalidOperationException("Tidak ada bahasa OCR terpasang di Windows.");
            IAsyncOperation<OcrResult> operation = engine.RecognizeAsync(bitmap);
            while (operation.Status == AsyncStatus.Started) Thread.Sleep(5);
            if (operation.Status != AsyncStatus.Completed) throw new InvalidOperationException("Mesin OCR gagal memproses gambar.");
            OcrResult result = operation.GetResults();
            StringBuilder text = new StringBuilder();
            foreach (OcrLine line in result.Lines) text.AppendLine(line.Text);
            return text.ToString().TrimEnd();
        }
    }

    // Hasil OCR: sudah otomatis tersalin, tetap bisa diedit sebelum disalin ulang.
    class OcrForm : Form
    {
        public OcrForm(string text)
        {
            Text = "Hasil OCR (sudah disalin ke clipboard)";
            Icon = Ui.AppIcon();
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            KeyPreview = true;
            ClientSize = new Size(Ui.S(480), Ui.S(300));

            TextBox box = new TextBox();
            box.Multiline = true;
            box.ScrollBars = ScrollBars.Both;
            box.WordWrap = true;
            box.Dock = DockStyle.Fill;
            box.Font = new Font("Segoe UI", 10.5f);
            box.Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
            box.Select(0, 0);

            Button copy = new Button();
            copy.Text = "Salin && tutup";
            copy.Dock = DockStyle.Bottom;
            copy.Height = Ui.S(34);
            copy.Click += delegate { if (box.Text.Length > 0) Images.CopyText(box.Text); Close(); };

            Controls.Add(box);
            Controls.Add(copy);
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
        }
    }
}
