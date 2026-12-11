using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace Clipador
{
    // Genisis identity: name and the mark. The mark is a "G" made of one thick arc (the lens that
    // captures) and the inward bar (the moment kept), with a cold specular highlight on the outer
    // edge and a faint spectral fringe on the inner edge, like light split by a prism.
    static class Brand
    {
        public const string Name = "Genisis";

        // The real mark (assets\genisis-mark.png, glass "G" on transparency). Scaled copies are cached per size;
        // the vector mark below is only the fallback when the file is missing.
        static Bitmap markSrc;
        static bool markTried;
        static readonly Dictionary<string, Bitmap> scaled = new Dictionary<string, Bitmap>();

        public static Bitmap MarkImage
        {
            get
            {
                if (!markTried)
                {
                    markTried = true;
                    try
                    {
                        string p = Path.Combine(Program.AppDir ?? AppDomain.CurrentDomain.BaseDirectory, "assets", "genisis-mark.png");
                        if (File.Exists(p)) using (Bitmap tmp = new Bitmap(p)) markSrc = new Bitmap(tmp); // copy: no file lock
                    }
                    catch { markSrc = null; }
                }
                return markSrc;
            }
        }

        static Bitmap Scaled(int size, bool active)
        {
            string k = size + (active ? "a" : "i");
            Bitmap b;
            if (scaled.TryGetValue(k, out b)) return b;
            b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                using (ImageAttributes ia = new ImageAttributes())
                {
                    if (!active)
                    {
                        // paused: desaturated and dimmed
                        float l = 0.33f;
                        ia.SetColorMatrix(new ColorMatrix(new[]
                        {
                            new[] { l, l, l, 0, 0 }, new[] { l, l, l, 0, 0 }, new[] { l, l, l, 0, 0 },
                            new[] { 0f, 0, 0, 0.55f, 0 }, new[] { 0f, 0, 0, 0, 1 }
                        }));
                    }
                    ia.SetWrapMode(WrapMode.TileFlipXY); // no dark fringe at the edges
                    g.DrawImage(markSrc, new Rectangle(0, 0, size, size), 0, 0, markSrc.Width, markSrc.Height, GraphicsUnit.Pixel, ia);
                }
            }
            scaled[k] = b;
            return b;
        }

        public static void DrawMark(Graphics g, RectangleF r, Color tint, bool active)
        {
            if (MarkImage != null)
            {
                int sz = (int)Math.Round(Math.Min(r.Width, r.Height));
                if (sz > 0) g.DrawImage(Scaled(sz, active), (int)Math.Round(r.X + (r.Width - sz) / 2), (int)Math.Round(r.Y + (r.Height - sz) / 2), sz, sz);
                return;
            }
            SmoothingMode sm = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = Math.Min(r.Width, r.Height);
            float t = s * 0.21f;                      // stroke thickness
            float m = s * 0.03f + t / 2;
            RectangleF arc = new RectangleF(r.X + m, r.Y + m, s - m * 2, s - m * 2);
            float cx = arc.X + arc.Width / 2, cy = arc.Y + arc.Height / 2;

            Color top = active ? Color.FromArgb(255, 250, 252, 255) : Color.FromArgb(255, 160, 166, 176);
            Color bottom = active ? Theme.Mix(tint, Color.FromArgb(255, 150, 160, 175), 0.45f) : Color.FromArgb(255, 105, 112, 124);
            using (LinearGradientBrush body = new LinearGradientBrush(new PointF(r.X, r.Y), new PointF(r.Right, r.Bottom), top, bottom))
            {
                using (Pen p = new Pen(body, t) { StartCap = LineCap.Flat, EndCap = LineCap.Round })
                    g.DrawArc(p, arc, 0, 300);            // open at the upper right, like a G
                // the bar: from the arc's 3 o'clock end toward the center
                float bx0 = cx + t * 0.05f, bx1 = arc.Right + t / 2;
                using (GraphicsPath bar = Theme.Round(new RectangleF(bx0, cy - t / 2, bx1 - bx0, t), t * 0.22f))
                    g.FillPath(body, bar);
            }
            if (active && s >= 14)
            {
                // specular: light hitting the outer top-left of the lens
                using (Pen hl = new Pen(Color.FromArgb(200, 255, 255, 255), Math.Max(1f, t * 0.16f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(hl, RectangleF.Inflate(arc, t * 0.36f, t * 0.36f), 160, 85);
                // refraction: two faint tints on the inner edge
                float k = t * 0.38f;
                using (Pen c1 = new Pen(Color.FromArgb(110, 140, 210, 255), Math.Max(1f, t * 0.12f)))
                    g.DrawArc(c1, RectangleF.Inflate(arc, -k, -k), 40, 120);
                using (Pen c2 = new Pen(Color.FromArgb(80, 255, 205, 140), Math.Max(1f, t * 0.10f)))
                    g.DrawArc(c2, RectangleF.Inflate(arc, -k - t * 0.13f, -k - t * 0.13f), 55, 95);
            }
            g.SmoothingMode = sm;
        }

        public static Bitmap Render(int size, Color tint, bool active)
        {
            Bitmap b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.Clear(Color.Transparent);
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float pad = size <= 24 ? 0 : size * 0.04f;
                DrawMark(g, new RectangleF(pad, pad, size - pad * 2, size - pad * 2), tint, active);
            }
            return b;
        }

        public static Icon MakeIcon(int size, Color tint, bool active)
        {
            using (Bitmap b = Render(size, tint, active)) return Icon.FromHandle(b.GetHicon());
        }

        // Multi-size .ico (PNG entries) for the executable: Genisis.exe --export-icon=path
        public static void WriteIco(string path)
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
            List<byte[]> pngs = new List<byte[]>();
            foreach (int s in sizes)
                using (Bitmap b = Render(s, Theme.Hex(Theme.DefaultAccent), true))
                using (MemoryStream ms = new MemoryStream())
                {
                    if (s >= 256) b.Save(ms, ImageFormat.Png);
                    else
                    {
                        // BITMAPINFOHEADER + 32-bit BGRA bottom-up + empty AND mask
                        BinaryWriter d = new BinaryWriter(ms);
                        d.Write(40); d.Write(s); d.Write(s * 2); d.Write((short)1); d.Write((short)32);
                        d.Write(0); d.Write(0); d.Write(0); d.Write(0); d.Write(0); d.Write(0);
                        for (int y = s - 1; y >= 0; y--)
                            for (int x = 0; x < s; x++) d.Write(b.GetPixel(x, y).ToArgb());
                        int maskRow = ((s + 31) / 32) * 4;
                        d.Write(new byte[maskRow * s]);
                        d.Flush();
                    }
                    pngs.Add(ms.ToArray());
                }
            using (BinaryWriter w = new BinaryWriter(File.Create(path)))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                    w.Write(pngs[i].Length); w.Write(offset);
                    offset += pngs[i].Length;
                }
                foreach (byte[] p in pngs) w.Write(p);
            }
        }
    }
}
