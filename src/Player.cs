using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Clipador
{
    // In-app clip player. Clips are often HEVC 4:4:4 10-bit, which the Windows players can't open,
    // so the bundled ffmpeg decodes them: one process sends raw BGRA frames already scaled to the
    // view, another sends 48 kHz PCM for waveOut. Video follows a stopwatch that is nudged to the
    // audio position, so motion stays smooth and sound stays in sync. Seeking restarts both
    // decoders at the new time (input seek, frame-accurate).
    class ClipPlayer : IDisposable
    {
        readonly string ffmpeg, file;
        public double Duration, Fps = 60;
        public int SrcW, SrcH;
        public bool HasAudio;
        public int OutW, OutH;

        public bool Playing { get; private set; }
        public bool Ended { get; private set; }
        public double LastPts { get; private set; }  // time of the frame on screen
        public event Action FrameReady;                // decode thread
        public event Action StateChanged;              // decode thread

        public readonly object FrameLock = new object();
        public byte[] Front;
        public int FrontW, FrontH;

        float volume = 1f;
        bool muted;
        readonly object clk = new object();
        Session cur;

        const int Rate = 48000, BytesPerSec = Rate * 4, AudioChunk = Rate / 20 * 4, AudioBuffers = 6;

        class Session
        {
            public volatile bool Stop, Started;
            public Process V, A;
            public Thread VT, AT;
            public double StartT, SwBase;
            public readonly Stopwatch Sw = new Stopwatch();
            public readonly ManualResetEvent AudioReady = new ManualResetEvent(false);
            public IntPtr Wave;
        }

        public ClipPlayer(string ffmpegPath, string path) { ffmpeg = ffmpegPath; file = path; }

        // Reads duration, frame rate, size and whether there is sound. False if the file can't be read.
        public bool Probe()
        {
            string probe = Path.Combine(Path.GetDirectoryName(ffmpeg), "ffprobe.exe");
            if (!File.Exists(probe)) return false;
            string o = RunText(probe, "-v error -show_entries stream=codec_type,width,height,r_frame_rate:format=duration -of default=nw=1 \"" + file + "\"");
            foreach (string raw in o.Split('\n'))
            {
                string line = raw.Trim();
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string k = line.Substring(0, eq), v = line.Substring(eq + 1);
                double d; int n;
                if (k == "codec_type" && v == "audio") HasAudio = true;
                else if (k == "width" && int.TryParse(v, out n) && SrcW == 0) SrcW = n;
                else if (k == "height" && int.TryParse(v, out n) && SrcH == 0) SrcH = n;
                else if (k == "duration" && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) Duration = d;
                else if (k == "r_frame_rate" && v.Contains("/") && Fps == 60 && SrcW > 0)
                {
                    string[] p = v.Split('/');
                    double a, b;
                    if (double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out a) && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out b) && a > 0 && b > 0 && a / b < 1000)
                        Fps = a / b;
                }
            }
            return SrcW > 0 && SrcH > 0 && Duration > 0;
        }

        // Largest size with the clip's aspect that fits the box (never larger than the clip itself).
        public void FitTo(int bw, int bh)
        {
            double s = Math.Min(1.0, Math.Min(bw / (double)SrcW, bh / (double)SrcH));
            OutW = Math.Max(2, (int)(SrcW * s) & ~1);
            OutH = Math.Max(2, (int)(SrcH * s) & ~1);
        }

        public double Position
        {
            get
            {
                Session s = cur;
                if (s == null) return LastPts;
                return Math.Max(0, Math.Min(Duration, Now(s)));
            }
        }

        static double Now(Session s) { return s.Started ? s.SwBase + s.Sw.Elapsed.TotalSeconds : s.StartT; }

        public void Start(double t, bool play)
        {
            StopSession();
            t = Math.Max(0, Math.Min(Math.Max(0, Duration - 0.05), t));
            Ended = false;
            Playing = play;
            LastPts = t;
            Session s = new Session { StartT = t, SwBase = t };
            cur = s;
            s.V = Spawn("-hide_banner -loglevel error -nostdin -threads 0 -filter_threads 4 -ss " + Sec(t) + " -i \"" + file + "\" -map 0:v:0 -an -sn -dn -vf \"scale="
                        + OutW + ":" + OutH + ":flags=area,format=bgra\" -fps_mode cfr -r " + Sec(Fps) + " -f rawvideo -");
            if (HasAudio)
                s.A = Spawn("-hide_banner -loglevel error -nostdin -ss " + Sec(t) + " -i \"" + file + "\" -map 0:a:0 -vn -sn -dn -ac 2 -ar " + Rate + " -f s16le -");
            if (s.A == null) s.AudioReady.Set();
            else { s.AT = new Thread(() => AudioLoop(s)) { IsBackground = true, Name = "player-audio" }; s.AT.Start(); }
            s.VT = new Thread(() => VideoLoop(s)) { IsBackground = true, Name = "player-video", Priority = ThreadPriority.AboveNormal };
            s.VT.Start();
        }

        public void Seek(double t) { Start(t, Playing && !Ended); }

        public void Step(int frames) { SetPlaying(false); Start(LastPts + frames / Fps, false); }

        public void Toggle()
        {
            if (Ended || cur == null) { Start(Ended ? 0 : LastPts, true); return; }
            SetPlaying(!Playing);
        }

        public void SetPlaying(bool p)
        {
            lock (clk)
            {
                if (Playing == p) return;
                Playing = p;
                Session s = cur;
                if (s == null || !s.Started) return; // the decode thread starts the clock once the first frame is up
                if (p) { if (s.Wave != IntPtr.Zero) waveOutRestart(s.Wave); s.Sw.Start(); }
                else { if (s.Wave != IntPtr.Zero) waveOutPause(s.Wave); s.Sw.Stop(); }
            }
        }

        public float Volume { get { return volume; } set { volume = Math.Max(0, Math.Min(1, value)); ApplyVolume(); } }
        public bool Muted { get { return muted; } set { muted = value; ApplyVolume(); } }

        void ApplyVolume()
        {
            Session s = cur;
            if (s == null || s.Wave == IntPtr.Zero) return;
            uint v = (uint)((muted ? 0 : volume) * 0xFFFF);
            waveOutSetVolume(s.Wave, v | (v << 16));
        }

        // ------------------------------------------------------------------ video

        void VideoLoop(Session s)
        {
            timeBeginPeriod(1);
            try
            {
                int size = OutW * OutH * 4;
                byte[] back = new byte[size];
                Stream st = s.V.StandardOutput.BaseStream;
                long i = 0;
                int lastShown = Environment.TickCount;
                while (!s.Stop)
                {
                    if (!ReadFull(st, back, size)) break;
                    double due = s.StartT + i / Fps;
                    i++;
                    if (!s.Started)
                    {
                        back = Present(s, back, due);
                        s.AudioReady.WaitOne(2500);
                        lock (clk)
                        {
                            if (s.Stop) break;
                            s.SwBase = s.StartT;
                            s.Started = true;
                            if (Playing) { if (s.Wave != IntPtr.Zero) waveOutRestart(s.Wave); s.Sw.Start(); }
                        }
                        lastShown = Environment.TickCount;
                        continue;
                    }
                    while (!s.Stop)
                    {
                        if (!Playing) { Thread.Sleep(8); continue; }
                        double wait = due - Now(s);
                        if (wait <= 0.001) break;
                        Thread.Sleep(wait > 0.003 ? (int)((wait - 0.0015) * 1000) : 0);
                    }
                    if (s.Stop) break;
                    // behind (slow decode): drop frames, but never freeze the picture for long
                    bool late = Now(s) - due > 2.5 / Fps;
                    if (!late || Environment.TickCount - lastShown > 60)
                    {
                        back = Present(s, back, due);
                        lastShown = Environment.TickCount;
                    }
                }
                if (!s.Stop)
                {
                    lock (clk)
                    {
                        Ended = true;
                        Playing = false;
                        LastPts = Duration;
                        if (s.Wave != IntPtr.Zero) waveOutPause(s.Wave);
                        s.Sw.Stop();
                    }
                    Action h = StateChanged; if (h != null) h();
                }
            }
            catch { }
            finally { timeEndPeriod(1); }
        }

        byte[] Present(Session s, byte[] frame, double pts)
        {
            byte[] old;
            lock (FrameLock)
            {
                if (s.Stop) return frame;
                old = Front;
                Front = frame;
                FrontW = OutW; FrontH = OutH;
                LastPts = pts;
            }
            Action h = FrameReady; if (h != null) h();
            return old != null && old.Length == frame.Length ? old : new byte[frame.Length];
        }

        // ------------------------------------------------------------------ audio

        void AudioLoop(Session s)
        {
            IntPtr[] hdr = new IntPtr[AudioBuffers], buf = new IntPtr[AudioBuffers];
            bool[] used = new bool[AudioBuffers];
            int hdrSize = IntPtr.Size * 4 + 16, flagsAt = IntPtr.Size * 2 + 8;
            IntPtr h = IntPtr.Zero;
            try
            {
                WAVEFORMATEX fmt = new WAVEFORMATEX { wFormatTag = 1, nChannels = 2, nSamplesPerSec = Rate, wBitsPerSample = 16, nBlockAlign = 4, nAvgBytesPerSec = BytesPerSec };
                if (waveOutOpen(out h, -1, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0) { h = IntPtr.Zero; return; }
                waveOutPause(h);
                lock (clk) { if (s.Stop) return; s.Wave = h; }
                ApplyVolume();
                for (int k = 0; k < AudioBuffers; k++)
                {
                    buf[k] = Marshal.AllocHGlobal(AudioChunk);
                    hdr[k] = Marshal.AllocHGlobal(hdrSize);
                    for (int b = 0; b < hdrSize; b++) Marshal.WriteByte(hdr[k], b, 0);
                    Marshal.WriteIntPtr(hdr[k], 0, buf[k]);
                    Marshal.WriteInt32(hdr[k], IntPtr.Size, AudioChunk);
                    waveOutPrepareHeader(h, hdr[k], hdrSize);
                }
                Stream st = s.A.StandardOutput.BaseStream;
                byte[] chunk = new byte[AudioChunk];
                int writes = 0;
                long queued = 0;
                bool eof = false;
                while (!s.Stop)
                {
                    bool wrote = false;
                    for (int k = 0; k < AudioBuffers && !eof && !s.Stop; k++)
                    {
                        if (used[k] && (Marshal.ReadInt32(hdr[k], flagsAt) & 1) == 0) continue; // WHDR_DONE not set yet
                        int n = ReadSome(st, chunk, AudioChunk);
                        if (n <= 0) { eof = true; break; }
                        Marshal.Copy(chunk, 0, buf[k], n);
                        Marshal.WriteInt32(hdr[k], IntPtr.Size, n);
                        waveOutWrite(h, hdr[k], hdrSize);
                        used[k] = true;
                        queued += n;
                        wrote = true;
                        if (++writes == AudioBuffers) s.AudioReady.Set();
                    }
                    if (eof) s.AudioReady.Set();
                    // keep the picture's clock on the sound (device clocks drift; start latency)
                    if (s.Started && Playing && !eof)
                    {
                        MMTIME mm = new MMTIME { wType = 4 };
                        if (waveOutGetPosition(h, ref mm, 12) == 0 && mm.u > BytesPerSec / 10)
                        {
                            double ap = s.StartT + mm.u / (double)BytesPerSec;
                            lock (clk)
                            {
                                if (s.Sw.IsRunning && Math.Abs(ap - Now(s)) > 0.035) s.SwBase = ap - s.Sw.Elapsed.TotalSeconds;
                            }
                        }
                    }
                    if (eof)
                    {
                        bool pending = false;
                        for (int k = 0; k < AudioBuffers; k++) if (used[k] && (Marshal.ReadInt32(hdr[k], flagsAt) & 1) == 0) pending = true;
                        if (!pending) break;
                    }
                    if (!wrote) Thread.Sleep(5);
                }
                while (!s.Stop) Thread.Sleep(20); // keep the device until the session ends
            }
            catch { }
            finally
            {
                s.AudioReady.Set();
                if (h != IntPtr.Zero)
                {
                    lock (clk) { s.Wave = IntPtr.Zero; }
                    waveOutReset(h);
                    for (int k = 0; k < AudioBuffers; k++) if (hdr[k] != IntPtr.Zero) waveOutUnprepareHeader(h, hdr[k], hdrSize);
                    waveOutClose(h);
                }
                for (int k = 0; k < AudioBuffers; k++)
                {
                    if (hdr[k] != IntPtr.Zero) Marshal.FreeHGlobal(hdr[k]);
                    if (buf[k] != IntPtr.Zero) Marshal.FreeHGlobal(buf[k]);
                }
            }
        }

        // ------------------------------------------------------------------ plumbing

        void StopSession()
        {
            Session s = cur;
            if (s == null) return;
            cur = null;
            lock (clk) { s.Stop = true; }
            lock (FrameLock) { } // a Present in progress finishes first
            s.AudioReady.Set();
            Kill(s.V); Kill(s.A);
            if (s.VT != null) s.VT.Join(1500);
            if (s.AT != null) s.AT.Join(1500);
            if (s.V != null) s.V.Dispose();
            if (s.A != null) s.A.Dispose();
        }

        public void Dispose()
        {
            StopSession();
            lock (FrameLock) { Front = null; }
        }

        Process Spawn(string args)
        {
            try
            {
                Process p = Process.Start(new ProcessStartInfo(ffmpeg, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
                ChildJob.Add(p);
                return p;
            }
            catch { return null; }
        }

        static void Kill(Process p) { try { if (p != null && !p.HasExited) p.Kill(); } catch { } }

        static string RunText(string exe, string args)
        {
            try
            {
                using (Process p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(4000);
                    return o;
                }
            }
            catch { return ""; }
        }

        static string Sec(double t) { return t.ToString("0.######", CultureInfo.InvariantCulture); }

        static bool ReadFull(Stream st, byte[] b, int n)
        {
            int got = 0;
            while (got < n) { int r = st.Read(b, got, n - got); if (r <= 0) return false; got += r; }
            return true;
        }

        // Up to n bytes, whole stereo samples only; 0 at the end of the stream.
        static int ReadSome(Stream st, byte[] b, int n)
        {
            int got = 0;
            while (got < n) { int r = st.Read(b, got, n - got); if (r <= 0) break; got += r; }
            return got & ~3;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WAVEFORMATEX { public short wFormatTag, nChannels; public int nSamplesPerSec, nAvgBytesPerSec; public short nBlockAlign, wBitsPerSample, cbSize; }
        [StructLayout(LayoutKind.Sequential)]
        struct MMTIME { public uint wType, u, pad; }

        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, int dev, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutPause(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutRestart(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutSetVolume(IntPtr h, uint v);
        [DllImport("winmm.dll")] static extern int waveOutGetPosition(IntPtr h, ref MMTIME t, int size);
        [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
        [DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);
    }

    // Shows the player's frames 1:1 (already scaled by ffmpeg) with a plain GDI blit.
    class VideoView : Control
    {
        ClipPlayer player;
        IntPtr hwnd;
        public Bitmap Poster; // cover shown until the first frame arrives
        public event Action Toggle;

        public VideoView()
        {
            SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.OptimizedDoubleBuffer, false);
            BackColor = Color.Black;
            Cursor = Cursors.Hand;
        }

        public ClipPlayer Player
        {
            get { return player; }
            set
            {
                if (player != null) { player.FrameReady -= FrameArrived; player.StateChanged -= FrameArrived; }
                player = value;
                if (player != null) { player.FrameReady += FrameArrived; player.StateChanged += FrameArrived; }
                Invalidate();
            }
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); hwnd = Handle; }
        protected override void OnHandleDestroyed(EventArgs e) { hwnd = IntPtr.Zero; base.OnHandleDestroyed(e); }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            using (GraphicsPath p = Theme.Round(new RectangleF(0, 0, Width, Height), Theme.D(12))) Region = new Region(p);
        }

        // any thread
        void FrameArrived() { IntPtr h = hwnd; if (h != IntPtr.Zero) InvalidateRect(h, IntPtr.Zero, false); }

        protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(e); if (e.Button == MouseButtons.Left) { Action t = Toggle; if (t != null) t(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            ClipPlayer p = player;
            Rectangle img = Rectangle.Empty;
            bool drawn = false;
            if (p != null)
            {
                lock (p.FrameLock)
                {
                    if (p.Front != null)
                    {
                        img = new Rectangle((Width - p.FrontW) / 2, (Height - p.FrontH) / 2, p.FrontW, p.FrontH);
                        FillBars(g, img);
                        BITMAPINFOHEADER bi = new BITMAPINFOHEADER { biSize = 40, biWidth = p.FrontW, biHeight = -p.FrontH, biPlanes = 1, biBitCount = 32 };
                        IntPtr hdc = g.GetHdc();
                        try { SetDIBitsToDevice(hdc, img.X, img.Y, (uint)img.Width, (uint)img.Height, 0, 0, 0, (uint)img.Height, p.Front, ref bi, 0); }
                        finally { g.ReleaseHdc(hdc); }
                        drawn = true;
                    }
                }
            }
            if (!drawn)
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 6, 7, 9))) g.FillRectangle(b, ClientRectangle);
                if (Poster != null && p != null && p.OutW > 0)
                {
                    img = new Rectangle((Width - p.OutW) / 2, (Height - p.OutH) / 2, p.OutW, p.OutH);
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(Poster, img);
                }
            }
            // paused: a quiet play mark in the middle
            if (p != null && !p.Playing && drawn)
            {
                Theme.Hq(g);
                float d = Theme.D(64);
                RectangleF c = new RectangleF((Width - d) / 2, (Height - d) / 2, d, d);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(140, 8, 10, 14))) g.FillEllipse(b, c);
                using (Pen pen = new Pen(Color.FromArgb(60, 255, 255, 255), 1f)) g.DrawEllipse(pen, c);
                Theme.TextCenter(g, p.Ended ? Theme.IcRefresh : Theme.IcPlay, Theme.Icons(18f), Color.White, Rectangle.Round(new RectangleF(c.X + (p.Ended ? 0 : Theme.D(2)), c.Y, c.Width, c.Height)));
            }
        }

        void FillBars(Graphics g, Rectangle img)
        {
            using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 6, 7, 9)))
            {
                if (img.Y > 0) { g.FillRectangle(b, 0, 0, Width, img.Y); g.FillRectangle(b, 0, img.Bottom, Width, Height - img.Bottom); }
                if (img.X > 0) { g.FillRectangle(b, 0, img.Y, img.X, img.Height); g.FillRectangle(b, img.Right, img.Y, Width - img.Right, img.Height); }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("gdi32.dll")] static extern int SetDIBitsToDevice(IntPtr hdc, int x, int y, uint w, uint h, int sx, int sy, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint use);
        [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr h, IntPtr r, bool erase);
    }

    // Timeline under the player: played part in the accent color, knob on hover, click or drag to seek.
    class SeekBar : UiControl
    {
        public double Duration = 1, Position;
        public double MarkIn = -1, MarkOut = -1; // the editor's selection, if any
        public event Action<double, bool> Seek;   // time, final (mouse released)
        bool drag;
        int mouseX = -1;

        public bool Dragging { get { return drag; } }

        public SeekBar() { Cursor = Cursors.Hand; Height = Theme.D(40); }

        float X0 { get { return Theme.D(10); } }
        float X1 { get { return Width - Theme.D(10); } }
        float XOf(double t) { return X0 + (float)(Math.Max(0, Math.Min(1, t / Math.Max(0.001, Duration)))) * (X1 - X0); }
        double TOf(int x) { return Math.Max(0, Math.Min(Duration, (x - X0) / Math.Max(1f, X1 - X0) * Duration)); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            drag = true;
            Position = TOf(e.X);
            Invalidate();
            Fire(Position, false);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            mouseX = e.X;
            if (drag) { Position = TOf(e.X); Fire(Position, false); }
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!drag) return;
            drag = false;
            Position = TOf(e.X);
            Invalidate();
            Fire(Position, true);
        }

        protected override void OnMouseLeave(EventArgs e) { mouseX = -1; base.OnMouseLeave(e); }

        void Fire(double t, bool final) { Action<double, bool> h = Seek; if (h != null) h(t, final); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            float cy = Height / 2f;
            float th = Theme.D(4) + hover * Theme.D(2);
            RectangleF track = new RectangleF(X0, cy - th / 2, X1 - X0, th);
            Theme.FillRound(g, track, th / 2, Color.FromArgb(34, 255, 255, 255));
            if (MarkIn >= 0 && MarkOut > MarkIn)
                Theme.FillRound(g, new RectangleF(XOf(MarkIn), cy - th / 2, Math.Max(th, XOf(MarkOut) - XOf(MarkIn)), th), th / 2, Color.FromArgb(46, 255, 255, 255));
            if (mouseX >= 0 && !drag)
            {
                float hx = Math.Max(X0, Math.Min(X1, mouseX));
                Theme.FillRound(g, new RectangleF(X0, cy - th / 2, Math.Max(th, hx - X0), th), th / 2, Color.FromArgb(30, 255, 255, 255));
            }
            float xv = XOf(Position);
            Theme.FillRound(g, new RectangleF(X0, cy - th / 2, Math.Max(th, xv - X0), th), th / 2, Theme.Alpha(Theme.Accent, 235));
            float k = Theme.D(6) + Math.Max(hover, drag ? 1f : 0f) * Theme.D(8);
            RectangleF kr = new RectangleF(xv - k / 2, cy - k / 2, k, k);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(60, 0, 0, 0))) g.FillEllipse(b, kr.X, kr.Y + 1.5f, k, k);
            using (SolidBrush b = new SolidBrush(Color.White)) g.FillEllipse(b, kr);
        }
    }
}
