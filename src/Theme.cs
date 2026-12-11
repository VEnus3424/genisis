using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Clipador
{
    // Palette, fonts, glass surfaces and the shared animation clock for the whole UI.
    // Neutral, deep tones: the clips are the colorful part of the screen, not the chrome.
    static class Theme
    {
        // Opaque fallbacks (menus, toast, when glass is off)
        public static readonly Color Bg = Hex("#101318");
        public static readonly Color Side = Hex("#13171D");
        public static readonly Color Card = Hex("#1A1E25");
        public static readonly Color CardHi = Hex("#222731");
        public static readonly Color Line = Color.FromArgb(34, 255, 255, 255);
        public static readonly Color LineSolid = Hex("#2A3039");
        public static readonly Color Text = Hex("#EEF1F5");
        public static readonly Color Sub = Hex("#A3ABB7");
        public static readonly Color Dim = Hex("#6F7783");
        public static readonly Color Danger = Hex("#E8707A");
        public static readonly Color Good = Hex("#86D49B");
        public static readonly Color Warn = Hex("#E6C27A");

        public const string DefaultAccent = "#DDE4EC";
        public static Color Accent = Hex(DefaultAccent);
        public static int GlowLevel = 45;        // 0..100: strength of reflections and hover light
        public static bool Animations = true;
        public static bool GlassOn = true;
        public static event Action Changed;

        // Muted presets: frost, steel, sage, sand, clay, mauve, water, moss.
        public static readonly Color[] Presets =
        {
            Hex("#DDE4EC"), Hex("#9FB6D3"), Hex("#93C9AE"), Hex("#DDBB8E"),
            Hex("#E0A08F"), Hex("#BFAED6"), Hex("#86C3CF"), Hex("#B9C48A")
        };

        public static float S = 1f; // DPI scale
        public static int D(float v) { return (int)Math.Round(v * S); }

        public static void Apply(Color accent, int glow, bool anim)
        {
            Accent = accent; GlowLevel = glow; Animations = anim;
            Action h = Changed; if (h != null) h();
        }

        public static void Notify() { Action h = Changed; if (h != null) h(); }

        public static Color Hex(string h)
        {
            h = h.TrimStart('#');
            int v = int.Parse(h, NumberStyles.HexNumber);
            return Color.FromArgb(255, (v >> 16) & 255, (v >> 8) & 255, v & 255);
        }

        public static string ToHex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }

        public static Color Mix(Color a, Color b, float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static Color Alpha(Color c, int a) { return Color.FromArgb(Math.Max(0, Math.Min(255, a)), c.R, c.G, c.B); }

        // Readable text color on top of the accent.
        public static Color OnAccent
        {
            get { return (Accent.R * 0.299 + Accent.G * 0.587 + Accent.B * 0.114) > 150 ? Hex("#11151B") : Color.White; }
        }

        // Light strength scaled by the user's setting (0..1 input -> alpha-ish multiplier).
        public static float Light { get { return 0.35f + GlowLevel / 100f * 0.9f; } }

        // ------------------------------------------------------------ fonts

        static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        static string iconFamily;
        static PrivateFontCollection brandFonts;
        static FontFamily regular, medium;
        static bool fontsTried;

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int AddFontResourceEx(string file, uint fl, IntPtr res);

        // Space Grotesk, shipped in <app>\fonts (OFL). Loaded for GDI+ (PrivateFontCollection) and for GDI
        // (AddFontResourceEx, private to this process) so TextRenderer uses it too. Falls back to Segoe UI.
        static void LoadFonts()
        {
            fontsTried = true;
            try
            {
                string dir = Path.Combine(Program.AppDir ?? AppDomain.CurrentDomain.BaseDirectory, "fonts");
                string[] files = { "SpaceGrotesk-Regular.ttf", "SpaceGrotesk-Medium.ttf", "SpaceGrotesk-Bold.ttf" };
                PrivateFontCollection pfc = new PrivateFontCollection();
                foreach (string fn in files)
                {
                    string p = Path.Combine(dir, fn);
                    if (!File.Exists(p)) continue;
                    pfc.AddFontFile(p);
                    AddFontResourceEx(p, 0x10 /*FR_PRIVATE*/, IntPtr.Zero);
                }
                foreach (FontFamily ff in pfc.Families)
                {
                    if (ff.Name == "Space Grotesk") regular = ff;
                    else if (ff.Name == "Space Grotesk Medium") medium = ff;
                }
                if (regular != null) brandFonts = pfc; else pfc.Dispose();
            }
            catch { regular = null; medium = null; }
        }

        public static string FontName { get { if (!fontsTried) LoadFonts(); return regular != null ? "Space Grotesk" : "Segoe UI"; } }

        public static Font F(float size, FontStyle style = FontStyle.Regular)
        {
            if (!fontsTried) LoadFonts();
            string k = "F" + size + style;
            Font f;
            if (!fonts.TryGetValue(k, out f))
            {
                f = regular != null ? new Font(regular, size, style, GraphicsUnit.Point) : new Font(Pick("Segoe UI Variable Text", "Segoe UI"), size, style, GraphicsUnit.Point);
                fonts[k] = f;
            }
            return f;
        }

        // Medium weight: labels and emphasis that should not shout.
        public static Font M(float size)
        {
            if (!fontsTried) LoadFonts();
            if (medium == null) return F(size, regular != null ? FontStyle.Bold : FontStyle.Regular);
            string k = "M" + size;
            Font f;
            if (!fonts.TryGetValue(k, out f)) { f = new Font(medium, size, FontStyle.Regular, GraphicsUnit.Point); fonts[k] = f; }
            return f;
        }

        public static Font Icons(float size)
        {
            if (iconFamily == null) iconFamily = Pick("Segoe Fluent Icons", "Segoe MDL2 Assets");
            string k = "I" + size;
            Font f;
            if (!fonts.TryGetValue(k, out f)) { f = new Font(iconFamily, size, FontStyle.Regular, GraphicsUnit.Point); fonts[k] = f; }
            return f;
        }

        static string Pick(string want, string fallback)
        {
            using (InstalledFontCollection c = new InstalledFontCollection())
                foreach (FontFamily ff in c.Families)
                    if (ff.Name == want) return want;
            return fallback;
        }

        // Tabular figures. GDI cannot switch on the OpenType "tnum" feature, so every digit is placed in a
        // cell as wide as the widest digit: timers, durations and counters keep their width while changing.
        // Drawn with GDI+ typographic measuring (exact advances, no GDI padding).
        static readonly Dictionary<Font, float> digitW = new Dictionary<Font, float>();
        static Graphics measureG;
        static StringFormat typo;

        static StringFormat Typo
        {
            get
            {
                if (typo == null)
                {
                    typo = (StringFormat)StringFormat.GenericTypographic.Clone();
                    typo.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
                }
                return typo;
            }
        }

        static float Measure(string s, Font f)
        {
            if (measureG == null) { measureG = Graphics.FromImage(new Bitmap(1, 1)); measureG.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; }
            return measureG.MeasureString(s, f, PointF.Empty, Typo).Width;
        }

        static float DigitW(Font f)
        {
            float w;
            if (digitW.TryGetValue(f, out w)) return w;
            for (int d = 0; d <= 9; d++) w = Math.Max(w, Measure(((char)(48 + d)).ToString(), f));
            digitW[f] = w;
            return w;
        }

        public static int NumWidth(string s, Font f) { return (int)Math.Ceiling(NumWidthF(s, f)); }

        static float NumWidthF(string s, Font f)
        {
            float dw = DigitW(f), w = 0;
            foreach (string run in Runs(s)) w += char.IsDigit(run[0]) ? run.Length * dw : Measure(run, f);
            return w;
        }

        static IEnumerable<string> Runs(string s)
        {
            int i = 0;
            while (i < s.Length)
            {
                bool d = char.IsDigit(s[i]);
                int j = i;
                while (j < s.Length && char.IsDigit(s[j]) == d) j++;
                yield return s.Substring(i, j - i);
                i = j;
            }
        }

        // align: -1 left, 0 center, 1 right (vertically centered in r)
        public static void DrawNum(Graphics g, string s, Font f, Color c, Rectangle r, int align = -1)
        {
            if (string.IsNullOrEmpty(s)) return;
            float dw = DigitW(f), total = NumWidthF(s, f);
            float x = align < 0 ? r.X : align > 0 ? r.Right - total : r.X + (r.Width - total) / 2;
            float y = r.Y + (r.Height - f.GetHeight(g)) / 2;
            TextRenderingHint old = g.TextRenderingHint;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (SolidBrush b = new SolidBrush(c))
                foreach (string run in Runs(s))
                {
                    if (char.IsDigit(run[0]))
                        foreach (char ch in run)
                        {
                            string one = ch.ToString();
                            g.DrawString(one, f, b, x + (dw - Measure(one, f)) / 2, y, Typo);
                            x += dw;
                        }
                    else
                    {
                        g.DrawString(run, f, b, x, y, Typo);
                        x += Measure(run, f);
                    }
                }
            g.TextRenderingHint = old;
        }
        // ------------------------------------------------------------ shapes

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, RectangleF r, float rad, Color c)
        {
            using (GraphicsPath p = Round(r, rad)) using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void StrokeRound(Graphics g, RectangleF r, float rad, Color c, float w)
        {
            using (GraphicsPath p = Round(r, rad)) using (Pen pen = new Pen(c, w)) g.DrawPath(pen, p);
        }

        // A pane of glass: faint fill, light falling from the top, a hairline edge and a brighter
        // 1px specular line along the top where the light hits. No outer glow, no heavy shadow.
        public static void GlassPane(Graphics g, RectangleF r, float rad, float lift, bool selected = false)
        {
            float L = Light;
            int fill = (int)((selected ? 34 : 13) + lift * 12);
            using (GraphicsPath p = Round(r, rad))
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(fill, 255, 255, 255))) g.FillPath(b, p);
                // light from above, fading out by 60% of the height (Blend: no wrap seam)
                using (LinearGradientBrush lb = new LinearGradientBrush(new PointF(0, r.Top - 1), new PointF(0, r.Bottom + 1),
                           Color.FromArgb((int)(16 * L), 255, 255, 255), Color.FromArgb(0, 255, 255, 255)))
                {
                    lb.Blend = new Blend { Factors = new[] { 0f, 0.7f, 1f, 1f }, Positions = new[] { 0f, 0.3f, 0.6f, 1f } };
                    g.FillPath(lb, p);
                }
                using (Pen pen = new Pen(Color.FromArgb((int)((selected ? 120 : 26) + lift * 18), 255, 255, 255), selected ? 1.5f : 1f)) g.DrawPath(pen, p);
            }
            Specular(g, r, rad, (int)((selected ? 70 : 48) * L + lift * 30));
        }

        // Thin highlight on the top edge, fading out toward the corners.
        public static void Specular(Graphics g, RectangleF r, float rad, int alpha)
        {
            if (alpha <= 0 || r.Width < rad * 2 + 4) return;
            float y = r.Top + 0.5f;
            RectangleF lr = new RectangleF(r.Left + rad, y - 0.5f, r.Width - rad * 2, 1.5f);
            using (LinearGradientBrush b = new LinearGradientBrush(new PointF(lr.Left - 1, 0), new PointF(lr.Right + 1, 0), Color.Transparent, Color.Transparent))
            {
                ColorBlend cb = new ColorBlend(3);
                Color c = Color.FromArgb(Math.Min(255, alpha), 255, 255, 255);
                cb.Colors = new[] { Color.FromArgb(0, 255, 255, 255), c, Color.FromArgb(0, 255, 255, 255) };
                cb.Positions = new[] { 0f, 0.5f, 1f };
                b.InterpolationColors = cb;
                using (Pen pen = new Pen(b, 1f)) g.DrawLine(pen, lr.Left, y, lr.Right, y);
            }
        }

        // Soft, low light around a focused element (kept for focus/press only).
        public static void Glow(Graphics g, RectangleF r, float rad, Color c, float strength)
        {
            float k = strength * GlowLevel / 100f;
            if (k <= 0.01f) return;
            int layers = 4;
            float step = D(1.4f);
            for (int i = layers; i >= 1; i--)
            {
                float grow = i * step;
                int a = (int)(k * 14 * (1f - (float)i / (layers + 1)));
                if (a <= 0) continue;
                using (GraphicsPath p = Round(RectangleF.Inflate(r, grow, grow), rad + grow))
                using (Pen pen = new Pen(Alpha(c, a), step * 1.15f))
                    g.DrawPath(pen, p);
            }
        }

        public static void Hq(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        }

        public static void TextLeft(Graphics g, string s, Font f, Color c, Rectangle r)
        {
            TextRenderer.DrawText(g, s, f, r, c, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        public static void TextRight(Graphics g, string s, Font f, Color c, Rectangle r)
        {
            TextRenderer.DrawText(g, s, f, r, c, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        public static void TextCenter(Graphics g, string s, Font f, Color c, Rectangle r)
        {
            TextRenderer.DrawText(g, s, f, r, c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        // Anti-aliased text that keeps alpha (for text on translucent overlays, e.g. thumbnails).
        public static void TextAA(Graphics g, string s, Font f, Color c, RectangleF r, StringAlignment h = StringAlignment.Near)
        {
            TextRenderingHint old = g.TextRenderingHint;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (SolidBrush b = new SolidBrush(c))
            using (StringFormat sf = new StringFormat { Alignment = h, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(s, f, b, r, sf);
            g.TextRenderingHint = old;
        }

        // Glyph strings for Segoe Fluent Icons / MDL2
        public const string IcHome = "", IcClips = "", IcCapture = "", IcPaint = "",
            IcFolder = "", IcSave = "", IcPause = "", IcPlay = "", IcDelete = "",
            IcCopy = "", IcClose = "", IcMin = "", IcCheck = "", IcWarn = "",
            IcRefresh = "", IcKey = "", IcCut = "", IcSearch = "", IcRename = "",
            IcShare = "", IcStatus = "", IcLibrary = "\uE8F1", IcRecent = "\uE823", IcStar = "\uE734", IcStarOn = "\uE735",
            IcEdit = "\uE70F", IcSettings = "\uE713", IcStorage = "\uEDA2";
    }

    // The window backdrop: the desktop wallpaper, heavily blurred and tinted, cut to the window's
    // position on screen. This is what Windows' Mica material does, computed once per move instead
    // of every frame, so it costs nothing while the window just sits there.
    static class Glass
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SystemParametersInfo(int action, int param, StringBuilder v, int winIni);

        static Bitmap blurred;          // wallpaper, blurred, ~1/12 scale (tiny)
        static Rectangle blurredFor;    // monitor bounds it was made for
        public static Bitmap Backdrop;  // client-sized composite used by every surface
        static Form owner;

        public static void Attach(Form f) { owner = f; }

        public static void Release()
        {
            if (Backdrop != null) { Backdrop.Dispose(); Backdrop = null; }
            if (blurred != null) { blurred.Dispose(); blurred = null; }
            owner = null;
        }

        // Rebuild the composite for the form's current position and size.
        public static void Compose(Form f)
        {
            if (f.ClientSize.Width <= 0 || f.ClientSize.Height <= 0) return;
            Rectangle mon = Screen.FromControl(f).Bounds;
            Point origin = f.PointToScreen(Point.Empty);
            Bitmap bmp = new Bitmap(f.ClientSize.Width, f.ClientSize.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(Point.Empty, bmp.Size), Theme.Hex("#1A1F27"), Theme.Hex("#0E1116"), 70f))
                    g.FillRectangle(b, 0, 0, bmp.Width, bmp.Height);
                if (Theme.GlassOn)
                {
                    if (blurred == null || blurredFor != mon) MakeBlur(mon);
                    if (blurred != null)
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        Rectangle dst = new Rectangle(mon.X - origin.X, mon.Y - origin.Y, mon.Width, mon.Height);
                        g.DrawImage(blurred, dst);
                        // tint: deep neutral so the wallpaper only colors the glass slightly
                        using (SolidBrush t = new SolidBrush(Color.FromArgb(196, 16, 19, 25))) g.FillRectangle(t, 0, 0, bmp.Width, bmp.Height);
                        using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(Point.Empty, bmp.Size), Color.FromArgb(10, 255, 255, 255), Color.FromArgb(40, 0, 0, 0), 90f))
                            g.FillRectangle(b, 0, 0, bmp.Width, bmp.Height);
                    }
                }
                Grain(bmp);
            }
            if (Backdrop != null) Backdrop.Dispose();
            Backdrop = bmp;
        }

        // A barely visible noise so large flat areas look like a material, not a gradient.
        static void Grain(Bitmap bmp)
        {
            Random rnd = new Random(7);
            BitmapData d = bmp.LockBits(new Rectangle(Point.Empty, bmp.Size), ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            try
            {
                int n = d.Stride * d.Height;
                byte[] px = new byte[n];
                Marshal.Copy(d.Scan0, px, 0, n);
                for (int i = 0; i < n; i += 4)
                {
                    int v = rnd.Next(5) - 2;
                    px[i] = Clamp(px[i] + v); px[i + 1] = Clamp(px[i + 1] + v); px[i + 2] = Clamp(px[i + 2] + v);
                }
                Marshal.Copy(px, 0, d.Scan0, n);
            }
            finally { bmp.UnlockBits(d); }
        }

        static byte Clamp(int v) { return (byte)(v < 0 ? 0 : v > 255 ? 255 : v); }

        static void MakeBlur(Rectangle mon)
        {
            if (blurred != null) { blurred.Dispose(); blurred = null; }
            blurredFor = mon;
            string path = WallpaperPath();
            if (path == null) return;
            try
            {
                using (FileStream fs = File.OpenRead(path))
                using (Image src = Image.FromStream(fs, false, false))
                {
                    // "fill": crop the wallpaper to the monitor's aspect ratio
                    float ar = mon.Width / (float)mon.Height;
                    RectangleF crop = new RectangleF(0, 0, src.Width, src.Height);
                    if (src.Width / (float)src.Height > ar) { crop.Width = src.Height * ar; crop.X = (src.Width - crop.Width) / 2; }
                    else { crop.Height = src.Width / ar; crop.Y = (src.Height - crop.Height) / 2; }
                    // two-step downscale = cheap, smooth wide blur
                    int w1 = Math.Max(8, mon.Width / 6), h1 = Math.Max(8, mon.Height / 6);
                    int w2 = Math.Max(4, mon.Width / 28), h2 = Math.Max(4, mon.Height / 28);
                    using (Bitmap a = new Bitmap(w1, h1))
                    {
                        using (Graphics g = Graphics.FromImage(a))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(src, new Rectangle(0, 0, w1, h1), crop, GraphicsUnit.Pixel);
                        }
                        blurred = new Bitmap(w2, h2);
                        using (Graphics g = Graphics.FromImage(blurred))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(a, new Rectangle(0, 0, w2, h2));
                        }
                    }
                }
            }
            catch { blurred = null; }
        }

        static string WallpaperPath()
        {
            try
            {
                StringBuilder sb = new StringBuilder(520);
                if (SystemParametersInfo(0x73, 520, sb, 0) && sb.Length > 0 && File.Exists(sb.ToString())) return sb.ToString(); // SPI_GETDESKWALLPAPER
                string t = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
                if (File.Exists(t)) return t;
            }
            catch { }
            return null;
        }

        // Paints the part of the backdrop that lies under control c.
        public static void PaintUnder(Control c, Graphics g)
        {
            if (Backdrop == null || owner == null || owner.IsDisposed) { g.Clear(Theme.Bg); return; }
            Point p = owner.PointToClient(c.PointToScreen(Point.Empty));
            CompositingMode om = g.CompositingMode;
            InterpolationMode oi = g.InterpolationMode;
            PixelOffsetMode op = g.PixelOffsetMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.None;
            g.DrawImage(Backdrop, new Rectangle(0, 0, c.Width, c.Height), new Rectangle(p.X, p.Y, c.Width, c.Height), GraphicsUnit.Pixel);
            g.CompositingMode = om; g.InterpolationMode = oi; g.PixelOffsetMode = op;
        }
    }

    // One timer for every animated control; it only runs while something is animating.
    static class Animator
    {
        static readonly List<Func<bool>> jobs = new List<Func<bool>>();
        static Timer timer;

        // job returns true while it still needs frames
        public static void Run(Func<bool> job)
        {
            if (!Theme.Animations) { job(); return; }
            if (!jobs.Contains(job)) jobs.Add(job);
            if (timer == null) { timer = new Timer(); timer.Interval = 16; timer.Tick += Tick; }
            if (!timer.Enabled) timer.Start();
        }

        static void Tick(object s, EventArgs e)
        {
            for (int i = jobs.Count - 1; i >= 0; i--)
            {
                bool more;
                try { more = jobs[i](); } catch { more = false; }
                if (!more) jobs.RemoveAt(i);
            }
            if (jobs.Count == 0) timer.Stop();
        }

        // Moves v toward target; returns true while not there yet.
        public static bool Approach(ref float v, float target, float speed)
        {
            if (!Theme.Animations) { v = target; return false; }
            float d = target - v;
            if (Math.Abs(d) < 0.01f) { v = target; return false; }
            v += d * speed;
            return true;
        }
    }

    static class Native
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("psapi.dll")] public static extern bool EmptyWorkingSet(IntPtr process);

        public static void RoundCorners(IntPtr hwnd)
        {
            try
            {
                int v = 2; DwmSetWindowAttribute(hwnd, 33, ref v, 4);   // DWMWA_WINDOW_CORNER_PREFERENCE = round
                int dark = 1; DwmSetWindowAttribute(hwnd, 20, ref dark, 4); // immersive dark mode
                int border = 0x00463E38; DwmSetWindowAttribute(hwnd, 34, ref border, 4); // DWMWA_BORDER_COLOR: soft neutral edge
            }
            catch { }
        }

        public static void Drag(Control c)
        {
            ReleaseCapture();
            SendMessage(c.FindForm().Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // WM_NCLBUTTONDOWN, HTCAPTION
        }
    }
}
