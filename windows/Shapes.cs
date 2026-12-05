// Bentuk anotasi dan ikon toolbar (digambar sendiri, tidak bergantung pada Lightshot).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Text;

namespace PinToScreen
{
    enum Tool { None, Arrow, SketchArrow, Line, Rect, FillRect, Pen, Marker, Text }

    abstract class Shape
    {
        public Color Color;
        public int Level; // ketebalan 1..12

        protected float Stroke { get { return Math.Max(1f, Level * Ui.Scale); } }

        public abstract void Drag(Point p, bool shift);
        public abstract void Draw(Graphics g);
        public abstract Rectangle Bounds { get; }
        public abstract bool IsValid { get; }

        // Area yang perlu digambar ulang sejak panggilan sebelumnya.
        Rectangle last;
        public virtual Rectangle TakeDirty()
        {
            Rectangle now = Bounds;
            Rectangle r = last.IsEmpty ? now : Rectangle.Union(last, now);
            last = now;
            return r;
        }

        protected static Pen RoundPen(Color c, float width)
        {
            Pen p = new Pen(c, width);
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;
            return p;
        }

        protected static Rectangle Around(Point a, Point b, float pad)
        {
            Rectangle r = Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);
            r.Inflate((int)pad + 2, (int)pad + 2);
            return r;
        }

        public static Shape Create(Tool tool, Point start, Color color, int level)
        {
            Shape s;
            switch (tool)
            {
                case Tool.Arrow: s = new LineShape(start, true); break;
                case Tool.SketchArrow: s = new SketchArrow(start); break;
                case Tool.Line: s = new LineShape(start, false); break;
                case Tool.Rect: s = new RectShape(start, false); break;
                case Tool.FillRect: s = new RectShape(start, true); break;
                case Tool.Pen: s = new Freehand(start, false); break;
                case Tool.Marker: s = new Freehand(start, true); break;
                default: s = new TextShape(start); break;
            }
            s.Color = color;
            s.Level = level;
            return s;
        }
    }

    // Garis lurus dan panah lurus. Shift = kunci sudut 45 derajat.
    class LineShape : Shape
    {
        readonly Point a;
        Point b;
        readonly bool arrow;

        public LineShape(Point start, bool arrow) { a = b = start; this.arrow = arrow; }

        public override void Drag(Point p, bool shift)
        {
            if (shift)
            {
                double len = Math.Sqrt(Math.Pow(p.X - a.X, 2) + Math.Pow(p.Y - a.Y, 2));
                double ang = Math.Round(Math.Atan2(p.Y - a.Y, p.X - a.X) / (Math.PI / 4)) * (Math.PI / 4);
                p = new Point(a.X + (int)Math.Round(len * Math.Cos(ang)), a.Y + (int)Math.Round(len * Math.Sin(ang)));
            }
            b = p;
        }

        float Head { get { return Stroke * 2.8f + 6 * Ui.Scale; } }
        public override bool IsValid { get { return Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) > 3; } }
        public override Rectangle Bounds { get { return Around(a, b, arrow ? Head : Stroke); } }

        public override void Draw(Graphics g)
        {
            float dx = b.X - a.X, dy = b.Y - a.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            using (Pen pen = RoundPen(Color, Stroke))
            {
                if (!arrow || len < 1) { g.DrawLine(pen, a, b); return; }
                float ux = dx / len, uy = dy / len;
                float head = Math.Min(Head, len);
                PointF back = new PointF(b.X - ux * head, b.Y - uy * head);
                g.DrawLine(pen, a, new PointF(b.X - ux * head * 0.7f, b.Y - uy * head * 0.7f));
                PointF[] tri = { b, new PointF(back.X - uy * head * 0.45f, back.Y + ux * head * 0.45f),
                                    new PointF(back.X + uy * head * 0.45f, back.Y - ux * head * 0.45f) };
                using (Brush fill = new SolidBrush(Color)) g.FillPolygon(fill, tri);
            }
        }
    }

    // Panah melengkung gaya gambar tangan: satu garis yang menebal dari ekor ke kepala.
    // Shift = balik arah lengkungan.
    class SketchArrow : Shape
    {
        readonly Point a;
        Point b;
        bool flip;

        public SketchArrow(Point start) { a = b = start; }

        public override void Drag(Point p, bool shift) { b = p; flip = shift; }

        float Length { get { return (float)Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2)); } }
        float Head { get { return Math.Min(Stroke * 3f + 8 * Ui.Scale, Length * 0.35f); } }
        public override bool IsValid { get { return Length > 6; } }
        public override Rectangle Bounds { get { return Around(a, b, Length * 0.24f + Stroke + Head + 4 * Ui.Scale); } }

        public override void Draw(Graphics g)
        {
            float len = Length;
            if (len < 2) return;
            // Satu lengkungan (tanpa S): paling melengkung di sisi ekor, ujungnya searah tarikan.
            float ax = (b.X - a.X) / len, ay = (b.Y - a.Y) / len; // arah tarikan
            float side0 = flip ? 1 : -1;
            float nx = -ay * side0, ny = ax * side0;
            PointF c1 = new PointF(a.X + (ax * 0.18f + nx * 0.27f) * len, a.Y + (ay * 0.18f + ny * 0.27f) * len);
            PointF c2 = new PointF(b.X + (-ax * 0.34f + nx * 0.11f) * len, b.Y + (-ay * 0.34f + ny * 0.11f) * len);

            float width = Stroke * 1.15f;
            const int steps = 48;
            PointF[] outline = new PointF[(steps + 1) * 2];
            for (int i = 0; i <= steps; i++)
            {
                float t = (float)i / steps, s = 1 - t;
                float x = s * s * s * a.X + 3 * s * s * t * c1.X + 3 * s * t * t * c2.X + t * t * t * b.X;
                float y = s * s * s * a.Y + 3 * s * s * t * c1.Y + 3 * s * t * t * c2.Y + t * t * t * b.Y;
                float dx = s * s * (c1.X - a.X) + 2 * s * t * (c2.X - c1.X) + t * t * (b.X - c2.X);
                float dy = s * s * (c1.Y - a.Y) + 2 * s * t * (c2.Y - c1.Y) + t * t * (b.Y - c2.Y);
                float d = Math.Max(0.001f, (float)Math.Sqrt(dx * dx + dy * dy));
                float half = width * (0.30f + 0.20f * Math.Min(1f, t * 1.6f)); // ekor lebih tipis
                outline[i] = new PointF(x - dy / d * half, y + dx / d * half);
                outline[outline.Length - 1 - i] = new PointF(x + dy / d * half, y - dx / d * half);
            }

            using (Brush fill = new SolidBrush(Color))
            {
                g.FillPolygon(fill, outline, FillMode.Winding);
                float tail = width * 0.60f;
                g.FillEllipse(fill, a.X - tail / 2, a.Y - tail / 2, tail, tail);
            }

            // Kepala: dua goresan berujung bulat, sedikit melengkung.
            float tx = b.X - c2.X, ty = b.Y - c2.Y;
            float tl = Math.Max(0.001f, (float)Math.Sqrt(tx * tx + ty * ty));
            tx /= tl;
            ty /= tl;
            using (Pen pen = RoundPen(Color, width))
                foreach (int side in new int[] { -1, 1 })
                {
                    double angle = Math.PI + side * 42 * Math.PI / 180;
                    float ux = (float)(tx * Math.Cos(angle) - ty * Math.Sin(angle));
                    float uy = (float)(tx * Math.Sin(angle) + ty * Math.Cos(angle));
                    float arm = Head * (side < 0 ? 1.08f : 0.95f); // tidak persis simetris
                    PointF end = new PointF(b.X + ux * arm, b.Y + uy * arm);
                    PointF mid = new PointF(b.X + ux * arm * 0.5f - uy * side * arm * 0.07f, b.Y + uy * arm * 0.5f + ux * side * arm * 0.07f);
                    g.DrawBezier(pen, b, mid, mid, end);
                }
        }
    }

    // Kotak garis tepi atau kotak blok penuh. Shift = persegi.
    class RectShape : Shape
    {
        readonly Point a;
        Point b;
        readonly bool filled;

        public RectShape(Point start, bool filled) { a = b = start; this.filled = filled; }

        public override void Drag(Point p, bool shift)
        {
            if (shift)
            {
                int side = Math.Max(Math.Abs(p.X - a.X), Math.Abs(p.Y - a.Y));
                p = new Point(a.X + side * (p.X < a.X ? -1 : 1), a.Y + side * (p.Y < a.Y ? -1 : 1));
            }
            b = p;
        }

        Rectangle Box { get { return Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)); } }
        public override bool IsValid { get { return Box.Width > 2 && Box.Height > 2; } }
        public override Rectangle Bounds { get { return Around(a, b, Stroke); } }

        public override void Draw(Graphics g)
        {
            if (filled)
            {
                SmoothingMode old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.None; // tepi tegas, tidak ada piksel tembus di pinggir
                using (Brush br = new SolidBrush(Color)) g.FillRectangle(br, Box);
                g.SmoothingMode = old;
            }
            else using (Pen pen = new Pen(Color, Stroke)) g.DrawRectangle(pen, Box);
        }
    }

    // Pena bebas dan marker (stabilo tembus pandang).
    class Freehand : Shape
    {
        readonly List<Point> points = new List<Point>();
        readonly bool marker;
        int drawn;

        public Freehand(Point start, bool marker) { points.Add(start); this.marker = marker; }

        public override void Drag(Point p, bool shift)
        {
            if (shift) { points.RemoveRange(1, points.Count - 1); drawn = 0; p.Y = points[0].Y; }
            if (points[points.Count - 1] != p) points.Add(p);
        }

        float Thickness { get { return marker ? Math.Max(8f, Level * 5 * Ui.Scale) : Stroke; } }
        public override bool IsValid { get { return true; } }
        public override Rectangle Bounds { get { return Span(0); } }

        Rectangle Span(int from)
        {
            int l = int.MaxValue, t = int.MaxValue, r = int.MinValue, b = int.MinValue;
            for (int i = from; i < points.Count; i++)
            {
                Point p = points[i];
                if (p.X < l) l = p.X;
                if (p.Y < t) t = p.Y;
                if (p.X > r) r = p.X;
                if (p.Y > b) b = p.Y;
            }
            return Around(new Point(l, t), new Point(r, b), Thickness);
        }

        // Hanya ujung goresan yang baru, agar tetap ringan walau goresannya panjang.
        public override Rectangle TakeDirty()
        {
            Rectangle r = Span(Math.Max(0, drawn - 3));
            drawn = points.Count;
            return r;
        }

        public override void Draw(Graphics g)
        {
            Color c = marker ? System.Drawing.Color.FromArgb(100, Color) : Color;
            if (points.Count == 1)
            {
                float d = Thickness;
                using (Brush br = new SolidBrush(c)) g.FillEllipse(br, points[0].X - d / 2, points[0].Y - d / 2, d, d);
                return;
            }
            using (Pen pen = RoundPen(c, Thickness)) g.DrawLines(pen, points.ToArray());
        }
    }

    class TextShape : Shape
    {
        Point origin;
        public readonly StringBuilder Value = new StringBuilder();
        public bool Editing = true;
        public bool CaretOn = true; // untuk kedipan kursor

        public TextShape(Point start) { origin = start; }

        public Point Origin { get { return origin; } set { origin = value; } }

        public TextShape Clone()
        {
            TextShape t = new TextShape(origin);
            t.Color = Color;
            t.Level = Level;
            t.Value.Append(Value.ToString());
            return t;
        }

        public override void Drag(Point p, bool shift) { }
        public override bool IsValid { get { return Value.ToString().Trim().Length > 0; } }

        Font MakeFont() { return new Font("Segoe UI", (12 + Level * 3) * Ui.Scale, FontStyle.Bold, GraphicsUnit.Pixel); }

        public override Rectangle Bounds
        {
            get
            {
                using (Bitmap one = new Bitmap(1, 1))
                using (Graphics g = Graphics.FromImage(one))
                using (Font f = MakeFont())
                {
                    SizeF s = g.MeasureString(Value.ToString() + "W", f, PointF.Empty, StringFormat.GenericTypographic);
                    float lines = Value.ToString().Split('\n').Length;
                    return new Rectangle(origin.X - 4, origin.Y - 4, (int)s.Width + 12, (int)Math.Max(s.Height, lines * f.GetHeight(g)) + 8);
                }
            }
        }

        public override void Draw(Graphics g)
        {
            using (Font f = MakeFont())
            using (Brush br = new SolidBrush(Color))
            using (StringFormat fmt = new StringFormat(StringFormat.GenericTypographic))
            {
                fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                string[] lines = Value.ToString().Split('\n');
                float h = f.GetHeight(g);
                for (int i = 0; i < lines.Length; i++) g.DrawString(lines[i], f, br, origin.X, origin.Y + i * h, fmt);
                if (!Editing) return;
                float w = lines[lines.Length - 1].Length == 0 ? 0 : g.MeasureString(lines[lines.Length - 1], f, PointF.Empty, fmt).Width;
                float x = origin.X + w + 1, y = origin.Y + (lines.Length - 1) * h;
                if (CaretOn)
                    using (Pen caret = new Pen(Color, Math.Max(2f, Ui.Scale * 1.5f))) g.DrawLine(caret, x, y, x, y + h);
                // Bingkai putus-putus: tanda teks bisa digeser.
                Rectangle box = Bounds;
                box.Width -= 1;
                box.Height -= 1;
                using (Pen frame = new Pen(System.Drawing.Color.FromArgb(170, 90, 90, 90), 1))
                {
                    frame.DashStyle = DashStyle.Dash;
                    g.DrawRectangle(frame, box);
                }
            }
        }
    }

    enum Glyph { Arrow, SketchArrow, Line, Rect, FillRect, Pen, Marker, Text, Color, Undo, Pin, Copy, Save, Ocr, Close }

    // Ikon vektor pada kisi 20x20.
    static class Icons
    {
        public static void Draw(Graphics g, Glyph glyph, Rectangle r, Color c)
        {
            GraphicsState state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float u = Math.Min(r.Width, r.Height) / 20f;
            g.TranslateTransform(r.X + (r.Width - 20 * u) / 2, r.Y + (r.Height - 20 * u) / 2);
            g.ScaleTransform(u, u);
            using (Pen p = new Pen(c, 1.8f))
            using (Brush b = new SolidBrush(c))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                switch (glyph)
                {
                    case Glyph.Arrow:
                        g.DrawLine(p, 3, 17, 13, 7);
                        g.FillPolygon(b, new PointF[] { new PointF(18, 2), new PointF(15.5f, 11), new PointF(9, 4.5f) });
                        break;
                    case Glyph.SketchArrow:
                        g.DrawBezier(p, 3, 18, 3, 9, 8, 5, 17, 5);
                        g.DrawLines(p, new PointF[] { new PointF(13, 1.5f), new PointF(17.5f, 5), new PointF(13.5f, 9.5f) });
                        break;
                    case Glyph.Line: g.DrawLine(p, 3, 17, 17, 3); break;
                    case Glyph.Rect: g.DrawRectangle(p, 2.5f, 4.5f, 15, 11); break;
                    case Glyph.FillRect: g.FillRectangle(b, 2, 4, 16, 12); break;
                    case Glyph.Pen:
                        g.DrawPolygon(p, new PointF[] { new PointF(13, 2), new PointF(18, 7), new PointF(8, 17), new PointF(2, 18), new PointF(3, 12) });
                        g.DrawLine(p, 11, 4, 16, 9);
                        break;
                    case Glyph.Marker:
                        g.FillPolygon(b, new PointF[] { new PointF(12, 1), new PointF(19, 8), new PointF(11, 14), new PointF(6, 9) });
                        g.FillPolygon(b, new PointF[] { new PointF(5.5f, 10.5f), new PointF(9.5f, 14.5f), new PointF(3, 15) });
                        using (Brush hl = new SolidBrush(System.Drawing.Color.FromArgb(120, c))) g.FillRectangle(hl, 2, 17, 16, 3);
                        break;
                    case Glyph.Text:
                        g.FillRectangle(b, 3, 3, 14, 2.6f);
                        g.FillRectangle(b, 8.7f, 3, 2.6f, 14);
                        break;
                    case Glyph.Color:
                        g.FillRectangle(b, 3, 3, 14, 14);
                        g.DrawRectangle(Pens.Gray, 3, 3, 14, 14);
                        break;
                    case Glyph.Undo:
                        g.DrawBezier(p, 5, 7, 12, 3, 19, 8, 14, 16);
                        g.DrawLines(p, new PointF[] { new PointF(5.5f, 2.5f), new PointF(4, 7.5f), new PointF(9.5f, 9) });
                        break;
                    case Glyph.Pin:
                        g.TranslateTransform(10, 10);
                        g.RotateTransform(45);
                        g.FillRectangle(b, -4, -10, 8, 2.5f);
                        g.FillRectangle(b, -2.5f, -8, 5, 7);
                        g.FillRectangle(b, -5.5f, -1.5f, 11, 2.5f);
                        g.DrawLine(p, 0, 1, 0, 10);
                        break;
                    case Glyph.Copy:
                        g.DrawRectangle(p, 3, 6, 10, 12);
                        g.DrawLines(p, new PointF[] { new PointF(7, 3), new PointF(17, 3), new PointF(17, 14) });
                        break;
                    case Glyph.Save:
                        g.DrawPolygon(p, new PointF[] { new PointF(3, 3), new PointF(14, 3), new PointF(17, 6), new PointF(17, 17), new PointF(3, 17) });
                        g.FillRectangle(b, 6, 3, 7, 5);
                        g.FillRectangle(b, 6, 11, 8, 6);
                        break;
                    case Glyph.Ocr:
                        g.DrawLines(p, new PointF[] { new PointF(2, 6), new PointF(2, 2), new PointF(6, 2) });
                        g.DrawLines(p, new PointF[] { new PointF(14, 2), new PointF(18, 2), new PointF(18, 6) });
                        g.DrawLines(p, new PointF[] { new PointF(18, 14), new PointF(18, 18), new PointF(14, 18) });
                        g.DrawLines(p, new PointF[] { new PointF(6, 18), new PointF(2, 18), new PointF(2, 14) });
                        g.DrawLine(p, 6, 7, 14, 7);
                        g.DrawLine(p, 10, 7, 10, 14);
                        break;
                    case Glyph.Close:
                        p.Width = 3;
                        g.DrawLine(p, 4, 4, 16, 16);
                        g.DrawLine(p, 16, 4, 4, 16);
                        break;
                }
            }
            g.Restore(state);
        }
    }
}
