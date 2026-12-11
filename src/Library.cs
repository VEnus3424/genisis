using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace Clipador
{
    // A saved clip. Names look like "<App>_2026-12-10_19-01-57[_suffix].mp4"; old ones start with "Clipador_".
    class ClipInfo
    {
        public FileInfo File;
        public string App = "";     // game/app the clip came from ("" = unknown)
        public DateTime When;
        public double Duration = -1;
        public int W, H;
        public string Codec = "";

        static readonly Regex Pattern = new Regex(@"^(?:(.*?)_)?(\d{4}-\d{2}-\d{2})_(\d{2}-\d{2}-\d{2})(.*)$");

        public string Name { get { return Path.GetFileNameWithoutExtension(File.Name); } }

        public static ClipInfo From(FileInfo f)
        {
            ClipInfo c = new ClipInfo { File = f, When = f.LastWriteTime };
            Match m = Pattern.Match(Path.GetFileNameWithoutExtension(f.Name));
            if (m.Success)
            {
                DateTime w;
                if (DateTime.TryParseExact(m.Groups[2].Value + " " + m.Groups[3].Value, "yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out w)) c.When = w;
                string app = m.Groups[1].Value.Trim();
                c.App = string.Equals(app, "Clipador", StringComparison.OrdinalIgnoreCase) || string.Equals(app, Brand.Name, StringComparison.OrdinalIgnoreCase) ? "" : app;
            }
            ClipMedia.ReadMeta(c);
            return c;
        }

        public string DurationText { get { return Duration < 0 ? "" : FormatTime(Duration); } }

        public string ResText
        {
            get
            {
                if (H <= 0) return "";
                if (H == 2160) return "4K";
                return H + "p";
            }
        }

        public static string FormatTime(double s)
        {
            s = Math.Max(0, s);
            int t = (int)Math.Round(s);
            return t >= 3600 ? (t / 3600) + ":" + (t / 60 % 60).ToString("00") + ":" + (t % 60).ToString("00") : (t / 60) + ":" + (t % 60).ToString("00");
        }

        public static string FormatPrecise(double s)
        {
            s = Math.Max(0, s);
            int m = (int)(s / 60);
            return m + ":" + (s - m * 60).ToString("00.0", CultureInfo.InvariantCulture);
        }
    }

    // Cached previews in <clips>\.thumbs: cover image, metadata, keyframe strip and waveform.
    // All made by ffmpeg in the background at low priority, at most two at a time.
    static class ClipMedia
    {
        public static string Ffmpeg;
        static readonly SemaphoreSlim gate = new SemaphoreSlim(2);

        static string Dir(FileInfo f) { return Path.Combine(f.DirectoryName, ".thumbs"); }
        static string Base(FileInfo f) { return Path.Combine(Dir(f), Path.GetFileNameWithoutExtension(f.Name)); }
        public static string ThumbPath(FileInfo f) { return Base(f) + ".jpg"; }
        static string MetaPath(FileInfo f) { return Base(f) + ".meta"; }
        public static string StripPath(FileInfo f) { return Base(f) + ".strip.jpg"; }
        public static string WavePath(FileInfo f) { return Base(f) + ".wave.png"; }
        static readonly string[] Suffixes = { ".jpg", ".meta", ".strip.jpg", ".strip.txt", ".wave.png", ".jpg.txt" };

        public static void ReadMeta(ClipInfo c)
        {
            try
            {
                string mp = MetaPath(c.File);
                if (!File.Exists(mp)) return;
                foreach (string line in File.ReadAllLines(mp))
                {
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    double d; int n;
                    if (k == "duration" && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) c.Duration = d;
                    else if (k == "width" && int.TryParse(v, out n)) c.W = n;
                    else if (k == "height" && int.TryParse(v, out n)) c.H = n;
                    else if (k == "codec_name") c.Codec = v;
                }
            }
            catch { }
        }

        public static bool HasCover(ClipInfo c) { return File.Exists(ThumbPath(c.File)) && File.Exists(MetaPath(c.File)); }

        public static void EnsureCover(ClipInfo c, Action done)
        {
            if (HasCover(c) || Ffmpeg == null) { done(); return; }
            Background(delegate
            {
                FileInfo f = c.File;
                string tp = ThumbPath(f);
                if (!File.Exists(tp))
                    Run(Ffmpeg, "-hide_banner -loglevel error -y -ss 1 -i \"" + f.FullName + "\" -frames:v 1 -vf \"scale=" + Theme.D(400) + ":-2:flags=lanczos,format=yuvj420p\" -q:v 3 \"" + tp + "\"");
                string probe = Path.Combine(Path.GetDirectoryName(Ffmpeg), "ffprobe.exe");
                if (File.Exists(probe))
                    File.WriteAllText(MetaPath(f), Run(probe, "-v error -select_streams v:0 -show_entries stream=codec_name,width,height:format=duration -of default=nw=1 \"" + f.FullName + "\""));
                ReadMeta(c);
            }, done);
        }

        // One frame per keyframe (every 2 s), decoding only keyframes: fast even for long 4:4:4 clips.
        public static void EnsureStrip(ClipInfo c, Action done)
        {
            if (File.Exists(StripPath(c.File)) || Ffmpeg == null) { done(); return; }
            Background(delegate
            {
                FileInfo f = c.File;
                string probe = Path.Combine(Path.GetDirectoryName(Ffmpeg), "ffprobe.exe");
                int keys = 0;
                if (File.Exists(probe))
                    int.TryParse(Run(probe, "-v error -skip_frame nokey -select_streams v:0 -count_frames -show_entries stream=nb_read_frames -of csv=p=0 \"" + f.FullName + "\"").Trim(), out keys);
                if (keys <= 0) keys = Math.Max(4, (int)Math.Ceiling(Math.Max(c.Duration, 8) / 2));
                int every = Math.Max(1, (int)Math.Ceiling(keys / 24.0));
                int n = (int)Math.Ceiling(keys / (double)every);
                Run(Ffmpeg, "-hide_banner -loglevel error -y -threads 2 -skip_frame nokey -i \"" + f.FullName + "\" -an -fps_mode passthrough -vf \"select='not(mod(n\\," + every + "))',scale="
                    + Theme.D(128) + ":-2:flags=bilinear,format=yuvj420p,tile=" + n + "x1\" -frames:v 1 -q:v 4 \"" + StripPath(f) + "\"");
                File.WriteAllText(Base(f) + ".strip.txt", n.ToString());
            }, done);
        }

        public static int StripFrames(ClipInfo c)
        {
            int n;
            try { if (int.TryParse(File.ReadAllText(Base(c.File) + ".strip.txt").Trim(), out n) && n > 0) return n; } catch { }
            return 1;
        }

        public static void EnsureWave(ClipInfo c, Action done)
        {
            if (File.Exists(WavePath(c.File)) || Ffmpeg == null) { done(); return; }
            Background(delegate
            {
                Run(Ffmpeg, "-hide_banner -loglevel error -y -i \"" + c.File.FullName + "\" -filter_complex \"[0:a:0]aformat=channel_layouts=mono,showwavespic=s=1200x96:colors=white:scale=sqrt[w]\" -map \"[w]\" -frames:v 1 \"" + WavePath(c.File) + "\"");
                if (!File.Exists(WavePath(c.File))) File.WriteAllBytes(WavePath(c.File), new byte[0]); // no audio: remember it
            }, done);
        }

        // Image loaded into memory so the file is not locked.
        public static Bitmap Load(string path)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length == 0) return null;
                using (FileStream fs = File.OpenRead(path)) using (Image im = Image.FromStream(fs)) return new Bitmap(im);
            }
            catch { return null; }
        }

        // Favorites: file names listed in <clips>\.thumbs\favoritos.txt (survives app updates, travels with the folder).
        static HashSet<string> favs;
        static string favDir;

        static HashSet<string> Favs(string clipsDir)
        {
            if (favs == null || !string.Equals(favDir, clipsDir, StringComparison.OrdinalIgnoreCase))
            {
                favDir = clipsDir;
                favs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try { string p = Path.Combine(clipsDir, ".thumbs", "favoritos.txt"); if (File.Exists(p)) foreach (string l in File.ReadAllLines(p)) if (l.Trim().Length > 0) favs.Add(l.Trim()); } catch { }
            }
            return favs;
        }

        public static bool IsFavorite(FileInfo f) { return Favs(f.DirectoryName).Contains(f.Name); }

        public static void SetFavorite(FileInfo f, bool on)
        {
            HashSet<string> s = Favs(f.DirectoryName);
            if (on) s.Add(f.Name); else s.Remove(f.Name);
            SaveFavs();
        }

        static void SaveFavs()
        {
            try
            {
                DirectoryInfo di = Directory.CreateDirectory(Path.Combine(favDir, ".thumbs"));
                di.Attributes |= FileAttributes.Hidden;
                File.WriteAllLines(Path.Combine(favDir, ".thumbs", "favoritos.txt"), new List<string>(favs).ToArray());
            }
            catch { }
        }

        static void RenameFavorite(FileInfo oldFile, string newName)
        {
            HashSet<string> s = Favs(oldFile.DirectoryName);
            if (s.Remove(oldFile.Name)) { s.Add(newName); SaveFavs(); }
        }

        public static void RenameCache(FileInfo oldFile, string newBase)
        {
            RenameFavorite(oldFile, newBase + oldFile.Extension);
            string ob = Base(oldFile), nb = Path.Combine(Dir(oldFile), newBase);
            foreach (string s in Suffixes)
                try { if (File.Exists(ob + s)) File.Move(ob + s, nb + s); } catch { }
        }

        public static void DeleteCache(FileInfo f)
        {
            string b = Base(f);
            foreach (string s in Suffixes) try { if (File.Exists(b + s)) File.Delete(b + s); } catch { }
        }

        static void Background(Action work, Action done)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                gate.Wait();
                try { work(); } catch (Exception e) { Log.Write("previa: " + e.Message); }
                finally { gate.Release(); }
                done();
            });
        }

        public static void EnsureDir(FileInfo f)
        {
            try { DirectoryInfo di = Directory.CreateDirectory(Dir(f)); di.Attributes |= FileAttributes.Hidden; } catch { }
        }

        public static string Run(string exe, string args)
        {
            ProcessStartInfo si = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (Process p = Process.Start(si))
            {
                ChildJob.Add(p);
                try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                p.ErrorDataReceived += delegate { };
                p.BeginErrorReadLine();
                string o = p.StandardOutput.ReadToEnd();
                p.WaitForExit(60000);
                return o;
            }
        }

        public static void CopyToClipboard(string file)
        {
            StringCollection sc = new StringCollection();
            sc.Add(file);
            Clipboard.SetFileDropList(sc);
        }

        public static bool Recycle(FileInfo f)
        {
            try
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(f.FullName, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                DeleteCache(f);
                return true;
            }
            catch { return false; }
        }
    }

    // One clip in the library: cover with duration, date, app and resolution, and a scrub preview
    // on hover (moving the mouse across the cover shows the clip from start to end).
    class ClipTile : UiControl
    {
        public readonly ClipInfo Clip;
        public bool Match = true; // passes the current filter (Visible is unreliable before the window is shown)
        Bitmap cover, strip;
        int stripN = 1;
        float scrub = -1;
        bool selected;
        readonly System.Windows.Forms.Timer hoverDelay = new System.Windows.Forms.Timer { Interval = 220 };

        public event Action<ClipTile> Picked, Play, Copy, Cut, Delete, Rename, Reveal, FavoriteChanged;
        public bool Favorite;

        public bool Selected { get { return selected; } set { if (selected != value) { selected = value; Invalidate(); } } }

        public ClipTile(ClipInfo c)
        {
            Clip = c;
            Favorite = ClipMedia.IsFavorite(c.File);
            Cursor = Cursors.Hand;
            ContextMenuStrip = BuildMenu();
            hoverDelay.Tick += delegate { hoverDelay.Stop(); LoadStrip(); };
            ClipMedia.EnsureDir(c.File);
            ClipMedia.EnsureCover(c, delegate { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)LoadCover); });
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); if (ClipMedia.HasCover(Clip)) LoadCover(); }

        void LoadCover()
        {
            if (IsDisposed) return;
            if (cover != null) cover.Dispose();
            cover = ClipMedia.Load(ClipMedia.ThumbPath(Clip.File));
            ClipMedia.ReadMeta(Clip);
            Invalidate();
        }

        void LoadStrip()
        {
            if (!isHover) return;
            ClipMedia.EnsureStrip(Clip, delegate
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)delegate
                {
                    if (IsDisposed || !isHover || strip != null) return;
                    strip = ClipMedia.Load(ClipMedia.StripPath(Clip.File));
                    stripN = ClipMedia.StripFrames(Clip);
                    Invalidate();
                });
            });
        }

        ContextMenuStrip BuildMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip { Renderer = new DarkRenderer(), Font = Theme.F(9.5f), ShowImageMargin = false };
            m.Items.Add("Assistir", null, delegate { Fire(Play); });
            m.Items.Add("Favoritar / desfavoritar", null, delegate { ToggleFavorite(); });
            m.Items.Add("Cortar trecho…", null, delegate { Fire(Cut); });
            m.Items.Add("Renomear", null, delegate { Fire(Rename); });
            m.Items.Add("Copiar (colar no Discord)", null, delegate { Fire(Copy); });
            m.Items.Add("Mostrar na pasta", null, delegate { Fire(Reveal); });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Excluir (lixeira)", null, delegate { Fire(Delete); });
            return m;
        }

        void Fire(Action<ClipTile> h) { if (h != null) h(this); }

        public void ToggleFavorite()
        {
            Favorite = !Favorite;
            ClipMedia.SetFavorite(Clip.File, Favorite);
            Invalidate();
            Fire(FavoriteChanged);
        }

        Rectangle StarRect { get { RectangleF c = Cover; int s = Theme.D(26); return new Rectangle((int)(c.Right - Theme.D(6) - s), (int)(c.Y + Theme.D(6)), s, Theme.D(22)); } }

        RectangleF Inner { get { return new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f); } }
        RectangleF Cover { get { float p = Theme.D(6); RectangleF r = Inner; return new RectangleF(r.X + p, r.Y + p, r.Width - p * 2, (r.Width - p * 2) * 9 / 16); } }
        Rectangle IconRect(int i) { int s = Theme.D(28); return new Rectangle(Width - Theme.D(8) - s * (i + 1) - Theme.D(2) * i, Height - Theme.D(8) - s, s, s); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            RectangleF c = Cover;
            float s = c.Contains(e.Location) ? (e.X - c.X) / c.Width : -1;
            if (Math.Abs(s - scrub) > 0.002f) { scrub = s; Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hoverDelay.Start(); }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hoverDelay.Stop();
            scrub = -1;
            if (strip != null) { strip.Dispose(); strip = null; } // keep memory low: strips only live while hovered
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            if (StarRect.Contains(e.Location)) { ToggleFavorite(); return; }
            if (IconRect(0).Contains(e.Location)) { Fire(isHover ? Delete : Copy); return; }
            if (isHover && IconRect(1).Contains(e.Location)) { Fire(Cut); return; }
            if (isHover && IconRect(2).Contains(e.Location)) { Fire(Copy); return; }
            Fire(Picked);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); if (e.Button == MouseButtons.Left) Fire(Play); }

        protected override void Dispose(bool d)
        {
            hoverDelay.Dispose();
            if (cover != null) { cover.Dispose(); cover = null; }
            if (strip != null) { strip.Dispose(); strip = null; }
            if (d && ContextMenuStrip != null) ContextMenuStrip.Dispose();
            base.Dispose(d);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            RectangleF r = Inner;
            float rad = Theme.D(12);
            Theme.GlassPane(g, r, rad, hover * 0.8f, selected);

            RectangleF ir = Cover;
            float irad = Theme.D(8);
            using (GraphicsPath clip = Theme.Round(ir, irad))
            {
                Region old = g.Clip;
                g.SetClip(clip, CombineMode.Intersect);
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                if (strip != null && scrub >= 0)
                {
                    int i = Math.Min(stripN - 1, (int)(scrub * stripN));
                    float fw = strip.Width / (float)stripN;
                    g.DrawImage(strip, ir, new RectangleF(i * fw, 0, fw, strip.Height), GraphicsUnit.Pixel);
                }
                else if (cover != null) g.DrawImage(cover, ir);
                else using (SolidBrush b = new SolidBrush(Color.FromArgb(40, 0, 0, 0))) g.FillRectangle(b, ir);
                if (scrub >= 0)
                {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillRectangle(b, ir.X, ir.Bottom - Theme.D(3), ir.Width, Theme.D(3));
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(230, 255, 255, 255))) g.FillRectangle(b, ir.X, ir.Bottom - Theme.D(3), ir.Width * scrub, Theme.D(3));
                }
                g.Clip = old;
            }
            using (Pen p = new Pen(Color.FromArgb(30, 255, 255, 255))) using (GraphicsPath gp = Theme.Round(ir, irad)) g.DrawPath(p, gp);

            // badges on the cover: duration (or scrub time) top-left, resolution bottom-right
            string dur = scrub >= 0 && Clip.Duration > 0 ? ClipInfo.FormatTime(scrub * Clip.Duration) : Clip.DurationText;
            if (dur.Length > 0) Badge(g, dur, ir.X + Theme.D(6), ir.Y + Theme.D(6), false);
            if (Clip.ResText.Length > 0) Badge(g, Clip.ResText, ir.Right - Theme.D(6), ir.Bottom - Theme.D(6) - Theme.D(scrub >= 0 ? 3 : 0), true);
            if (Favorite || hover > 0.05f)
            {
                Rectangle sr = StarRect;
                bool over = isHover && sr.Contains(PointToClient(Cursor.Position));
                Theme.FillRound(g, sr, Theme.D(6), Color.FromArgb(over ? 190 : 150, 8, 10, 14));
                Color sc = Favorite ? Theme.Warn : Color.FromArgb(over ? 255 : (int)(200 * Math.Max(hover, 0.3f)), 255, 255, 255);
                Theme.TextCenter(g, Favorite ? Theme.IcStarOn : Theme.IcStar, Theme.Icons(8.5f), sc, sr);
            }

            int tx = (int)ir.X + Theme.D(4);
            Theme.TextLeft(g, Clip.When.ToString("dd/MM/yyyy  HH:mm"), Theme.F(9f), Theme.Sub, new Rectangle(tx, (int)ir.Bottom + Theme.D(8), (int)ir.Width - Theme.D(8), Theme.D(18)));

            // app tag
            string app = Clip.App.Length > 0 ? Clip.App : "Tela";
            Font af = Theme.F(8.5f, FontStyle.Bold);
            int maxTag = Width - Theme.D(110);
            int aw = Math.Min(maxTag, TextRenderer.MeasureText(app, af, Size.Empty, TextFormatFlags.NoPadding).Width + Theme.D(16));
            RectangleF tag = new RectangleF(tx, Height - Theme.D(8) - Theme.D(26) + Theme.D(1), aw, Theme.D(24));
            Theme.FillRound(g, tag, Theme.D(7), Color.FromArgb(18, 255, 255, 255));
            Theme.StrokeRound(g, tag, Theme.D(7), Color.FromArgb(30, 255, 255, 255), 1f);
            Theme.TextCenter(g, app, af, Theme.Text, Rectangle.Round(tag));

            // actions: share always, cut/delete on hover
            Icon(g, IconRect(0), isHover ? Theme.IcDelete : Theme.IcShare, isHover, isHover);
            if (hover > 0.05f)
            {
                Icon(g, IconRect(1), Theme.IcCut, true, false);
                Icon(g, IconRect(2), Theme.IcShare, true, false);
            }
        }

        void Icon(Graphics g, Rectangle r, string glyph, bool framed, bool danger)
        {
            Point m = PointToClient(Cursor.Position);
            bool over = isHover && r.Contains(m);
            if (framed)
            {
                Theme.FillRound(g, r, Theme.D(7), Color.FromArgb(over ? 40 : (int)(18 * hover), 255, 255, 255));
                if (over) Theme.StrokeRound(g, r, Theme.D(7), Color.FromArgb(46, 255, 255, 255), 1f);
            }
            Color c = over ? (danger ? Theme.Danger : Theme.Text) : Theme.Sub;
            Theme.TextCenter(g, glyph, Theme.Icons(9.5f), c, r);
        }

        static void Badge(Graphics g, string s, float x, float y, bool alignRight)
        {
            Font f = Theme.F(8f, FontStyle.Bold);
            float w = Theme.NumWidth(s, f) + Theme.D(12), h = Theme.D(20);
            RectangleF r = alignRight ? new RectangleF(x - w, y - h, w, h) : new RectangleF(x, y, w, h);
            Theme.FillRound(g, r, Theme.D(6), Color.FromArgb(150, 8, 10, 14));
            Theme.DrawNum(g, s, f, Color.FromArgb(240, 255, 255, 255), Rectangle.Round(r), 0);
        }
    }

    // Filmstrip + waveform with in/out handles. Times in seconds.
    class TrimBar : UiControl
    {
        public Bitmap Strip, Wave;
        public int StripN = 1;
        public double Duration = 1;
        public double In, Out = 1;
        public event Action Changed;
        int drag; // 0 none, 1 in, 2 out, 3 both
        double grabT, grabIn, grabOut;

        public TrimBar() { Cursor = Cursors.Hand; }

        public void Reset(double duration)
        {
            Duration = Math.Max(0.5, duration);
            In = 0; Out = Duration;
            Invalidate();
        }

        RectangleF Track { get { int h = Theme.D(14); return new RectangleF(h, Theme.D(2), Width - h * 2, Height - Theme.D(4)); } }
        float X(double t) { RectangleF r = Track; return r.X + (float)(t / Duration) * r.Width; }
        double T(int x) { RectangleF r = Track; return Math.Max(0, Math.Min(Duration, (x - r.X) / r.Width * Duration)); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            float xi = X(In), xo = X(Out);
            int grab = Theme.D(12);
            if (Math.Abs(e.X - xi) <= grab && Math.Abs(e.X - xi) <= Math.Abs(e.X - xo)) drag = 1;
            else if (Math.Abs(e.X - xo) <= grab) drag = 2;
            else if (e.X > xi && e.X < xo) drag = 3;
            else { drag = e.X < xi ? 1 : 2; DragTo(e.X); }
            grabT = T(e.X); grabIn = In; grabOut = Out;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (drag != 0) DragTo(e.X);
            else
            {
                float xi = X(In), xo = X(Out);
                Cursor = Math.Abs(e.X - xi) <= Theme.D(12) || Math.Abs(e.X - xo) <= Theme.D(12) ? Cursors.SizeWE : Cursors.Hand;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = 0; }

        void DragTo(int x)
        {
            double t = T(x), min = Math.Min(1.0, Duration);
            if (drag == 1) In = Math.Min(t, Out - min);
            else if (drag == 2) Out = Math.Max(t, In + min);
            else if (drag == 3)
            {
                double d = t - grabT, len = grabOut - grabIn;
                In = Math.Max(0, Math.Min(Duration - len, grabIn + d));
                Out = In + len;
            }
            In = Math.Max(0, In); Out = Math.Min(Duration, Out);
            Invalidate();
            Action h = Changed; if (h != null) h();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            RectangleF t = Track;
            float waveH = Wave != null ? Theme.D(22) : 0;
            RectangleF film = new RectangleF(t.X, t.Y, t.Width, t.Height - waveH - (waveH > 0 ? Theme.D(4) : 0));
            float rad = Theme.D(8);
            using (GraphicsPath p = Theme.Round(film, rad))
            {
                Region old = g.Clip;
                g.SetClip(p, CombineMode.Intersect);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(60, 0, 0, 0))) g.FillRectangle(b, film);
                if (Strip != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    float fw = Strip.Width / (float)StripN;
                    float cellW = film.Height * 16f / 9f;
                    int cells = Math.Max(1, (int)Math.Ceiling(film.Width / cellW));
                    for (int i = 0; i < cells; i++)
                    {
                        int fi = Math.Min(StripN - 1, (int)((i + 0.5f) / cells * StripN));
                        g.DrawImage(Strip, new RectangleF(film.X + i * cellW, film.Y, cellW + 0.5f, film.Height), new RectangleF(fi * fw, 0, fw, Strip.Height), GraphicsUnit.Pixel);
                    }
                }
                // dim outside the selection
                using (SolidBrush b = new SolidBrush(Color.FromArgb(150, 10, 12, 16)))
                {
                    g.FillRectangle(b, film.X, film.Y, X(In) - film.X, film.Height);
                    g.FillRectangle(b, X(Out), film.Y, film.Right - X(Out), film.Height);
                }
                g.Clip = old;
            }
            if (Wave != null)
            {
                RectangleF wr = new RectangleF(t.X, film.Bottom + Theme.D(4), t.Width, waveH);
                using (Pen bl = new Pen(Color.FromArgb(40, 255, 255, 255))) g.DrawLine(bl, wr.X, wr.Y + wr.Height / 2, wr.Right, wr.Y + wr.Height / 2);
                System.Drawing.Imaging.ImageAttributes ia = new System.Drawing.Imaging.ImageAttributes();
                System.Drawing.Imaging.ColorMatrix cm = new System.Drawing.Imaging.ColorMatrix { Matrix33 = 0.35f };
                ia.SetColorMatrix(cm);
                g.DrawImage(Wave, Rectangle.Round(wr), 0, 0, Wave.Width, Wave.Height, GraphicsUnit.Pixel, ia);
                cm.Matrix33 = 0.9f; ia.SetColorMatrix(cm);
                float a = X(In), b2 = X(Out);
                RectangleF sel = new RectangleF(a, wr.Y, b2 - a, wr.Height);
                g.DrawImage(Wave, Rectangle.Round(sel), (sel.X - wr.X) / wr.Width * Wave.Width, 0, sel.Width / wr.Width * Wave.Width, Wave.Height, GraphicsUnit.Pixel, ia);
                ia.Dispose();
            }
            // selection frame with handles
            RectangleF sr = new RectangleF(X(In), film.Y, X(Out) - X(In), film.Height);
            using (Pen p = new Pen(Color.FromArgb(235, 255, 255, 255), Theme.D(2))) using (GraphicsPath gp = Theme.Round(sr, Theme.D(6))) g.DrawPath(p, gp);
            foreach (float hx in new[] { sr.Left, sr.Right })
            {
                RectangleF h = new RectangleF(hx - Theme.D(5), film.Y + film.Height * 0.2f, Theme.D(10), film.Height * 0.6f);
                Theme.FillRound(g, h, Theme.D(4), Color.FromArgb(245, 236, 240, 245));
                using (Pen p = new Pen(Color.FromArgb(120, 20, 24, 30), 1.2f)) g.DrawLine(p, hx, h.Y + h.Height * 0.3f, hx, h.Bottom - h.Height * 0.3f);
            }
        }
    }

    // Small text field on glass (rename).
    class TextField : UiControl
    {
        public readonly TextBox Box;
        static readonly Color Fill = Theme.Hex("#1C2129");
        public event Action Commit, Cancel;

        public TextField()
        {
            Box = new TextBox { BorderStyle = BorderStyle.None, BackColor = Fill, ForeColor = Theme.Text, Font = Theme.F(10.5f, FontStyle.Bold) };
            Box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Action h = Commit; if (h != null) h(); }
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Action h = Cancel; if (h != null) h(); }
            };
            Box.GotFocus += delegate { Invalidate(); };
            Box.LostFocus += delegate { Invalidate(); Action h = Commit; if (h != null) h(); };
            Controls.Add(Box);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int h = Box.PreferredHeight;
            Box.SetBounds(Theme.D(12), (Height - h) / 2 + 1, Width - Theme.D(40), h);
        }

        protected override void OnClick(EventArgs e) { Box.Focus(); base.OnClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
            Theme.FillRound(g, r, Theme.D(8), Fill);
            Theme.StrokeRound(g, r, Theme.D(8), Box.Focused ? Color.FromArgb(110, 255, 255, 255) : Color.FromArgb(28 + (int)(hover * 30), 255, 255, 255), 1f);
            Theme.TextCenter(g, Theme.IcRename, Theme.Icons(9f), Box.Focused ? Theme.Text : Theme.Dim, new Rectangle(Width - Theme.D(30), 0, Theme.D(24), Height));
        }
    }
}
