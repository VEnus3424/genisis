using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Clipador
{
    // Runs one long-lived ffmpeg that captures the monitor on its own GPU (Desktop Duplication),
    // converts and encodes it on that same GPU's hardware encoder (no frame ever touches the CPU or RAM),
    // and writes a ring of short MPEG-TS segments to disk. Saving a clip = stream-copying the last
    // segments into an MP4 (no re-encode, takes a second).
    class Recorder
    {
        readonly Config cfg;
        readonly string ffmpeg;
        readonly object gate = new object();
        readonly object saveGate = new object();

        Process proc;
        AudioLoopback audio;
        bool wantRunning;
        DateTime launchedAt;
        int fastFails;
        bool force420;
        static int pipeCounter;
        System.Threading.Timer restartTimer;
        readonly Queue<string> lastErrors = new Queue<string>();

        public OutputInfo Target;
        public WindowInfo Window;        // set when recording a single app window
        public bool WaitingForWindow;    // window mode, app not open yet
        public int CaptureW, CaptureH;
        System.Threading.Timer watchTimer;
        public int Fps;
        public string Encoder = "";
        // GPU that receives the frames and encodes them. Full screen: the GPU driving that monitor (ddagrab needs it).
        // Window mode: the NVIDIA GPU when there is one. On hybrid laptops the game renders there anyway; encoding on the
        // integrated GPU that also composes the desktop starves the capture (bursts, ~20 unique fps in a 144 fps file).
        public int EncAdapter;
        public uint EncVendor;
        public string EncAdapterName = "";
        public bool Using444;
        // Window mode, default: Desktop Duplication of the window's monitor cropped to its client area. Windows.Graphics.Capture
        // of a window is capped at 60 fps by Windows (measured: 60.0 on a 144 Hz panel for any source), ddagrab is not.
        public bool CropMode;
        int cropX, cropY;
        bool cropWhole;

        public event Action<string> StatusChanged;
        public event Action<string, bool> Notify; // message, isError

        public Recorder(Config c, string ffmpegPath)
        {
            cfg = c;
            ffmpeg = ffmpegPath;
        }

        string BufferDir { get { return cfg.ResolvedBufferDir(); } }

        public bool IsRunning
        {
            get { lock (gate) return proc != null && !proc.HasExited; }
        }

        public void Start()
        {
            lock (gate)
            {
                wantRunning = true;
                fastFails = 0;
                force420 = false;
                Launch();
                if (janitor == null) janitor = new System.Threading.Timer(delegate { lock (recGate) Tidy(false); }, null, 1000, 1000);
            }
        }

        public void Stop()
        {
            lock (gate)
            {
                wantRunning = false;
                if (restartTimer != null) { restartTimer.Dispose(); restartTimer = null; }
                if (watchTimer != null) { watchTimer.Dispose(); watchTimer = null; }
                if (janitor != null) { janitor.Dispose(); janitor = null; }
                WaitingForWindow = false;
                KillCurrent();
            }
            // a recording in progress ends here (pause, settings change, quit): keep what was recorded
            bool finish;
            lock (recGate) { finish = recording; if (finish) { Tidy(true); recording = false; } }
            if (finish) FinishRecording();
            Status(Brand.Name + " - pausado");
        }

        void KillCurrent()
        {
            Process p = proc;
            proc = null;
            if (p != null)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        try { p.StandardInput.Write("q"); p.StandardInput.Flush(); } catch { }
                        if (!p.WaitForExit(3000)) p.Kill();
                    }
                }
                catch { }
                p.Dispose();
            }
            if (audio != null) { audio.Stop(); audio = null; }
        }

        void Launch()
        {
            List<OutputInfo> outs = Display.Enumerate();
            Window = null;
            WaitingForWindow = false;
            if (!string.IsNullOrEmpty(cfg.Window))
            {
                WindowInfo w = WindowFinder.Find(cfg.Window);
                if (w == null)
                {
                    // App not open yet: check again in a moment (the last buffer stays on disk until then).
                    WaitingForWindow = true;
                    Status(Brand.Name + " - aguardando " + cfg.Window + " abrir");
                    ScheduleLaunch(2000);
                    return;
                }
                Window = w;
                Target = WindowFinder.OutputOf(w.Hwnd, outs) ?? Display.Pick(outs, cfg.Monitor);
                CropMode = false;
                string dev; int cx, cy, cw, ch; bool whole;
                if (!cfg.WindowWgc && WindowFinder.ClientOnMonitor(w.Hwnd, out dev, out cx, out cy, out cw, out ch, out whole))
                {
                    OutputInfo o = outs.FirstOrDefault(d => string.Equals(d.DeviceName, dev, StringComparison.OrdinalIgnoreCase));
                    if (o != null) { Target = o; CropMode = true; cropX = cx; cropY = cy; cropWhole = whole; w.W = cw; w.H = ch; }
                }
            }
            else Target = Display.Pick(outs, cfg.Monitor);
            if (Target == null)
            {
                Fail("Nenhum monitor encontrado pelo DXGI.");
                return;
            }
            EncAdapter = Target.Adapter; EncVendor = Target.Vendor; EncAdapterName = Target.AdapterName ?? "";
            if (Window != null && !CropMode)
            {
                OutputInfo nv = outs.FirstOrDefault(o => o.Vendor == 0x10DE);
                if (nv != null) { EncAdapter = nv.Adapter; EncVendor = nv.Vendor; EncAdapterName = nv.AdapterName ?? ""; }
            }
            Fps = cfg.Fps > 0 ? cfg.Fps : Target.Refresh;
            CaptureW = Window != null && !(CropMode && cropWhole) ? Window.W & ~1 : Target.Width;
            CaptureH = Window != null && !(CropMode && cropWhole) ? Window.H & ~1 : Target.Height;
            Using444 = cfg.Chroma444 && !cfg.H264 && !force420 && EncVendor != 0x1002 && EncVendor != 0x1022;

            string buf = BufferDir;
            Directory.CreateDirectory(buf);
            lock (recGate)
            {
                Tidy(true); // a recording keeps the last segments of the previous run (they are complete now)
                foreach (string f in Directory.GetFiles(buf, "seg*.ts"))
                    try { File.Delete(f); } catch { }
                recPre.Clear(); recLinked.Clear(); // the new run numbers its segments from 0 again
            }

            // Common time origin for audio and video (see Audio.cs).
            double origin = NativeTime.UnixSecondsPrecise();
            Stopwatch originClock = Stopwatch.StartNew();

            if (cfg.Audio)
            {
                Interlocked.Increment(ref pipeCounter);
                audio = new AudioLoopback("clipador_audio_" + Process.GetCurrentProcess().Id + "_" + pipeCounter, originClock, origin);
            }

            string args = BuildArgs(origin);
            Log.Write("ffmpeg " + args);

            ProcessStartInfo si = new ProcessStartInfo(ffmpeg, args);
            si.UseShellExecute = false;
            si.CreateNoWindow = true;
            si.RedirectStandardInput = true;
            si.RedirectStandardError = true;
            si.RedirectStandardOutput = true;
            si.WorkingDirectory = buf;

            Process p = new Process();
            p.StartInfo = si;
            p.EnableRaisingEvents = true;
            p.ErrorDataReceived += OnStderr;
            p.OutputDataReceived += delegate { };
            p.Exited += OnExited;
            lastErrors.Clear();
            try
            {
                p.Start();
            }
            catch (Exception e)
            {
                if (audio != null) { audio.Stop(); audio = null; }
                Fail("Nao consegui iniciar o ffmpeg: " + e.Message);
                return;
            }
            ChildJob.Add(p);
            try { p.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
            p.BeginErrorReadLine();
            p.BeginOutputReadLine();
            proc = p;
            launchedAt = DateTime.UtcNow;
            if (audio != null) audio.Start();

            if (Window != null)
            {
                IntPtr hwnd = Window.Hwnd;
                int w0 = Window.W, h0 = Window.H;
                string sig0 = CropMode ? CropSignature(hwnd) : null;
                if (watchTimer != null) watchTimer.Dispose();
                watchTimer = new System.Threading.Timer(delegate { WatchWindow(hwnd, w0, h0, sig0); }, null, 2000, 2000);
            }
            Status(Brand.Name + " - gravando " + (Window != null ? Window.Exe + " " : "") + CaptureW + "x" + CaptureH + " " + Fps + "fps " + Encoder + (Using444 ? " 4:4:4" : " 4:2:0"));
        }

        void ScheduleLaunch(int ms)
        {
            if (restartTimer != null) restartTimer.Dispose();
            restartTimer = new System.Threading.Timer(delegate
            {
                lock (gate) { if (wantRunning && proc == null) Launch(); }
            }, null, ms, Timeout.Infinite);
        }

        // Window mode: restart when the app closes or its window changes size (e.g. windowed -> fullscreen),
        // since the capture keeps the size it started with.
        // Crop mode also restarts when the window moves to another place or monitor (minimized: keep going).
        static string CropSignature(IntPtr hwnd)
        {
            string dev; int x, y, w, h; bool whole;
            return WindowFinder.ClientOnMonitor(hwnd, out dev, out x, out y, out w, out h, out whole) ? dev + "|" + x + "|" + y + "|" + w + "|" + h : null;
        }

        void WatchWindow(IntPtr hwnd, int w0, int h0, string sig0)
        {
            lock (gate)
            {
                if (!wantRunning || proc == null || Window == null || Window.Hwnd != hwnd) return;
                int w = w0, h = h0;
                bool alive = WindowFinder.SizeOf(hwnd, ref w, ref h);
                if (alive && sig0 != null)
                {
                    string sig = CropSignature(hwnd);
                    if (sig == null || sig == sig0) return;
                    Log.Write("janela mudou de lugar/tamanho: " + sig);
                    if (watchTimer != null) { watchTimer.Dispose(); watchTimer = null; }
                    KillCurrent();
                    ScheduleLaunch(500);
                    return;
                }
                if (alive && w == w0 && h == h0) return;
                Log.Write(!alive ? "janela fechada: " + cfg.Window : "janela mudou de tamanho: " + w + "x" + h);
                if (watchTimer != null) { watchTimer.Dispose(); watchTimer = null; }
                KillCurrent();
                ScheduleLaunch(alive ? 500 : 2000);
            }
        }

        string BuildArgs(double origin)
        {
            string o = origin.ToString("0.000000", CultureInfo.InvariantCulture);
            int qp = cfg.Qp;
            int seg = cfg.SegmentSeconds;
            keepSegs = (int)Math.Ceiling(cfg.ClipSeconds / (double)seg) + 6;

            StringBuilder a = new StringBuilder();
            a.Append("-hide_banner -nostats -loglevel warning -filter_threads 1 ");
            a.Append("-init_hw_device d3d11va=dx:" + EncAdapter + " -filter_hw_device dx ");
            if (audio != null)
                a.Append("-nofind_stream_info -probesize 32 -f f32le -ar " + AudioLoopback.Rate + " -ac " + AudioLoopback.Channels + " -i \"" + audio.PipePath + "\" ");

            // GPU capture with ddagrab's own capture timestamps (exact, no jitter). The setpts expression
            // only prints the wall time of frame 0 to stderr, so the audio can be aligned to it.
            // Window mode uses Windows.Graphics.Capture (gfxcapture): also GPU-only, and works when the window is covered.
            string ddaCrop = CropMode && !cropWhole ? ":offset_x=" + cropX + ":offset_y=" + cropY + ":video_size=" + CaptureW + "x" + CaptureH : "";
            string grab = (Window != null && !CropMode
                            ? "gfxcapture=hwnd=" + Window.Hwnd.ToInt64() + ":max_framerate=" + Fps + ":capture_cursor=" + (cfg.DrawMouse ? 1 : 0) + ":width=-2:height=-2"
                            : "ddagrab=output_idx=" + Target.Output + ":framerate=" + Fps + ":draw_mouse=" + (cfg.DrawMouse ? 1 : 0) + ddaCrop)
                        + ",setpts='PTS+if(eq(N,0),0*print(time(0),16),0)'";
            string vf, venc, matrix;
            string codec = cfg.H264 ? "h264" : "hevc";
            bool ten = cfg.TenBit && !cfg.H264 && !force420;

            if (EncVendor == 0x8086)
            {
                Encoder = "QSV";
                // Intel: RGB->YUV (BT.709) on the GPU's video engine, zero-copy into Quick Sync.
                vf = grab + ",hwmap=derive_device=qsv,format=qsv,vpp_qsv=format=" + (Using444 ? (ten ? "xv30" : "vuyx") : (ten ? "p010" : "nv12"))
                   + ":out_range=tv:out_color_matrix=bt709:out_color_primaries=bt709:out_color_transfer=bt709:async_depth=1";
                venc = "-c:v " + codec + "_qsv " + (Using444 ? "-profile:v rext " : (cfg.H264 ? "-profile:v high " : (ten ? "-profile:v main10 " : ""))) + "-global_quality " + qp
                     + " -low_power 1 -async_depth 1 -look_ahead_depth 0 -bf 0 -g 99999 -forced_idr 1";
                matrix = "1";
            }
            else if (EncVendor == 0x10DE)
            {
                Encoder = "NVENC";
                // NVIDIA: NVENC takes the captured RGB texture directly; its internal conversion is BT.601.
                vf = grab;
                venc = "-c:v " + codec + "_nvenc -preset p4 -tune hq -rc constqp -qp " + qp + " -rgb_mode " + (Using444 ? "yuv444" : "yuv420")
                     + (ten ? " -highbitdepth 1" : "") + " -bf 0 -g 99999 -forced-idr 1 -delay 0";
                matrix = "6";
            }
            else
            {
                Encoder = "AMF";
                vf = grab;
                venc = "-c:v " + codec + "_amf -rc cqp -qp_i " + qp + " -qp_p " + qp + " -bf 0 -g 99999 -forced_idr 1";
                matrix = "1";
            }

            a.Append("-filter_complex \"" + vf + "[v]\" -map \"[v]\" ");
            if (audio != null) a.Append("-map 0:a ");
            a.Append(venc + " ");
            a.Append("-fps_mode cfr ");
            a.Append("-force_key_frames \"expr:gte(t,n_forced*" + seg + ")\" ");
            a.Append("-bsf:v " + codec + "_metadata=colour_primaries=1:transfer_characteristics=1:matrix_coefficients=" + matrix + ":video_full_range_flag=0 ");
            if (audio != null) a.Append("-af asetpts=N/SR/TB -c:a aac -b:a 256k ");
            // numbered without wrapping: the app trims old segments itself (Tidy), so a recording can keep them
            a.Append("-f segment -segment_time " + seg + " -segment_format mpegts -reset_timestamps 1 ");
            a.Append("\"" + Path.Combine(BufferDir, "seg%06d.ts") + "\"");
            return a.ToString();
        }

        void OnStderr(object sender, DataReceivedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Data)) return;
            if (e.Data.StartsWith("[Eval @"))
            {
                double w;
                string num = e.Data.Substring(e.Data.LastIndexOf(' ') + 1);
                AudioLoopback au = audio;
                if (double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out w) && au != null) au.SetVideoStart(w);
                return;
            }
            Log.Write("ffmpeg: " + e.Data);
            lock (lastErrors)
            {
                lastErrors.Enqueue(e.Data);
                while (lastErrors.Count > 6) lastErrors.Dequeue();
            }
        }

        // Process raises Exited while holding its own internal lock, and Process.Dispose (called by Stop under
        // "gate") takes that same lock. Handling the exit on another thread avoids that deadlock.
        void OnExited(object sender, EventArgs e)
        {
            ThreadPool.QueueUserWorkItem(delegate { HandleExit(sender); });
        }

        void HandleExit(object sender)
        {
            lock (gate)
            {
                if (sender != proc || !wantRunning) return;
                int code = -1;
                try { code = proc.ExitCode; } catch { }
                Log.Write("ffmpeg saiu inesperadamente (codigo " + code + ")");
                bool fast = (DateTime.UtcNow - launchedAt).TotalSeconds < 10;
                fastFails = fast ? fastFails + 1 : 0;
                if (Window != null && !WindowFinder.Alive(Window.Hwnd)) fastFails = 0; // app closed: not a failure
                if (watchTimer != null) { watchTimer.Dispose(); watchTimer = null; }
                KillCurrent();

                int delay = 1000;
                string errs;
                lock (lastErrors) errs = string.Join(" ", lastErrors.ToArray()).ToLowerInvariant();
                bool encoderError = false;
                foreach (string k in new[] { "qsv", "nvenc", "amf", "profile", "rext", "vpp", "encoder", "unsupported", "not supported", "not implemented", "external library", "invalid param" })
                    if (errs.Contains(k)) encoderError = true;
                if (fastFails >= 2 && encoderError && (Using444 || cfg.TenBit) && !force420)
                {
                    force420 = true;
                    fastFails = 0;
                    Log.Write("4:4:4/10-bit nao funcionou nesta GPU, usando 4:2:0 8-bit");
                }
                else if (fastFails >= 3)
                {
                    string last;
                    lock (lastErrors) last = string.Join(" | ", lastErrors.ToArray());
                    Fail("A gravacao falhou varias vezes. Tentando de novo em 15 s. " + last);
                    delay = 15000;
                    fastFails = 0;
                }
                Status(Brand.Name + " - reiniciando gravacao...");
                ScheduleLaunch(delay);
            }
        }

        // ---------------------------------------------------------------- saving

        public void SaveClipAsync()
        {
            ThreadPool.QueueUserWorkItem(delegate { SaveClip(); });
        }

        void SaveClip()
        {
            if (!Monitor.TryEnter(saveGate)) return; // a save is already running
            // Name the clip after the game: the recorded window, or whatever is in front when the key is pressed.
            string app = Window != null ? WindowFinder.FriendlyName(Window.Title, Window.Exe) : WindowFinder.ForegroundAppName();
            try
            {
                if (!IsRunning) { Raise("A gravacao nao esta rodando.", true); return; }
                // The segment ffmpeg is writing when the key is pressed holds "now": wait until ffmpeg closes it
                // (a newer segment appears) and end the clip with it. Segment names are numbered in order, so
                // they say which is which; sizes and write times don't (the open segment often reads 0 bytes).
                string cur = NewestSegment();
                Stopwatch waited = Stopwatch.StartNew();
                while (waited.ElapsedMilliseconds < cfg.SegmentSeconds * 1000 + 3000)
                {
                    Thread.Sleep(100);
                    string now = NewestSegment();
                    if (cur == null) cur = now;
                    else if (now != null && string.CompareOrdinal(now, cur) > 0) break;
                }
                Thread.Sleep(150); // let the closed file's last bytes land

                FileInfo[] all = new DirectoryInfo(BufferDir).GetFiles("seg*.ts")
                    .OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
                string open = all.Length > 0 ? all[all.Length - 1].Name : null; // still being written
                FileInfo[] done = all.Where(f => f.Name != open && f.Length > 0
                                              && (cur == null || string.CompareOrdinal(f.Name, cur) <= 0)).ToArray();
                if (done.Length < 1) { Raise("O buffer ainda esta vazio, espere alguns segundos.", true); return; }

                int need = (int)Math.Ceiling(cfg.ClipSeconds / (double)cfg.SegmentSeconds);
                FileInfo[] use = done.Skip(Math.Max(0, done.Length - need)).ToArray();

                string list = Path.Combine(BufferDir, "concat.txt");
                StringBuilder sb = new StringBuilder();
                foreach (FileInfo f in use) sb.Append("file '" + f.FullName.Replace("\\", "/").Replace("'", "'\\''") + "'\n");
                File.WriteAllText(list, sb.ToString(), new UTF8Encoding(false));

                string dir = cfg.ResolvedClipsDir();
                Directory.CreateDirectory(dir);
                string outFile = Path.Combine(dir, (string.IsNullOrEmpty(app) ? Brand.Name : app) + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".mp4");

                // high-bitrate segments start with ~1 s of video before the first audio packet: probe far enough to find it
            string args = "-hide_banner -loglevel error -y -probesize 400M -analyzeduration 10M -f concat -safe 0 -i \"" + list + "\" -map 0 -c copy " + (cfg.H264 ? "" : "-tag:v hvc1 ") + "-movflags +faststart \"" + outFile + "\"";
                ProcessStartInfo si = new ProcessStartInfo(ffmpeg, args);
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                si.RedirectStandardError = true;
                using (Process p = Process.Start(si))
                {
                    ChildJob.Add(p);
                    try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                    string err = p.StandardError.ReadToEnd();
                    p.WaitForExit(120000);
                    if (p.ExitCode != 0 || !File.Exists(outFile))
                    {
                        Log.Write("concat falhou: " + err);
                        Raise("Falha ao salvar o clipe: " + err, true);
                        return;
                    }
                }
                double secs = use.Length * cfg.SegmentSeconds;
                Log.Write("clipe salvo: " + outFile);
                LastClip = outFile;
                Raise(secs.ToString("0") + " s  ·  " + Path.GetFileName(outFile), false);
            }
            catch (Exception e)
            {
                Log.Write("erro ao salvar: " + e);
                Raise("Erro ao salvar o clipe: " + e.Message, true);
            }
            finally { Monitor.Exit(saveGate); }
        }

        public string LastClip;

        string NewestSegment()
        {
            try
            {
                string best = null;
                foreach (string f in Directory.GetFiles(BufferDir, "seg*.ts"))
                {
                    string n = Path.GetFileName(f);
                    if (best == null || string.CompareOrdinal(n, best) > 0) best = n;
                }
                return best;
            }
            catch { return null; }
        }

        // ---------------------------------------------------------------- continuous recording
        // The same capture as the replay buffer (no second encoder, no restart). While recording, every finished
        // segment gets a hard link in <buffer>\rec (no copy, same disk), so trimming the ring doesn't touch it and
        // capture restarts (window moved, ffmpeg recovered) just continue the list. Stop = concat into one MP4.
        // Lock order: gate before recGate, never the other way.

        readonly object recGate = new object();
        readonly HashSet<string> recPre = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> recLinked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        volatile bool recording, recStopping;
        string recName;
        int recCount;
        int keepSegs = 40;
        System.Threading.Timer janitor;
        public DateTime RecStartedUtc;
        public long RecBytes;

        public bool Recording { get { return recording; } }
        public bool RecStopping { get { return recStopping; } }
        string RecDir { get { return Path.Combine(BufferDir, "rec"); } }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateHardLink(string newFile, string existing, IntPtr sa);

        // Under recGate. final = ffmpeg is not writing anymore, so the newest segment is complete too.
        void Tidy(bool final)
        {
            FileInfo[] files;
            try { files = new DirectoryInfo(BufferDir).GetFiles("seg*.ts").OrderBy(f => f.Name, StringComparer.Ordinal).ToArray(); }
            catch { return; }
            int done = final ? files.Length : Math.Max(0, files.Length - 1);
            if (recording)
                for (int i = 0; i < done; i++)
                {
                    FileInfo f = files[i];
                    if (f.Length == 0 || recPre.Contains(f.Name) || recLinked.Contains(f.Name)) continue;
                    try
                    {
                        Directory.CreateDirectory(RecDir);
                        string dst = Path.Combine(RecDir, "rec_" + (++recCount).ToString("000000") + ".ts");
                        if (!CreateHardLink(dst, f.FullName, IntPtr.Zero)) File.Copy(f.FullName, dst, true);
                        recLinked.Add(f.Name);
                        RecBytes += f.Length;
                    }
                    catch (Exception e) { Log.Write("gravacao: nao consegui guardar " + f.Name + ": " + e.Message); }
                }
            for (int i = 0; i < done - keepSegs; i++)
            {
                try { files[i].Delete(); recPre.Remove(files[i].Name); recLinked.Remove(files[i].Name); }
                catch { } // open by a clip save right now: next pass
            }
        }

        public bool StartRecording()
        {
            if (!IsRunning) { Raise("A captura não está rodando: ative o buffer para gravar.", true); return false; }
            string app = Window != null ? WindowFinder.FriendlyName(Window.Title, Window.Exe) : WindowFinder.ForegroundAppName();
            lock (recGate)
            {
                if (recording) return false;
                try { if (Directory.Exists(RecDir)) Directory.Delete(RecDir, true); } catch { }
                Directory.CreateDirectory(RecDir);
                recPre.Clear(); recLinked.Clear(); recCount = 0; RecBytes = 0;
                // everything already finished belongs to the buffer; the segment being written now is the first one
                FileInfo[] files = new DirectoryInfo(BufferDir).GetFiles("seg*.ts").OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.Name).ToArray();
                for (int i = 0; i < files.Length - 1; i++) recPre.Add(files[i].Name);
                recName = (string.IsNullOrEmpty(app) ? Brand.Name : app) + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + "_gravacao";
                RecStartedUtc = DateTime.UtcNow;
                recording = true;
            }
            Log.Write("gravacao iniciada: " + recName);
            return true;
        }

        public void StopRecordingAsync()
        {
            if (!recording || recStopping) return;
            recStopping = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    Thread.Sleep(cfg.SegmentSeconds * 1000 + 500); // let ffmpeg close the segment that holds "now"
                    bool running = IsRunning, finish;
                    lock (recGate) { finish = recording; if (finish) { Tidy(!running); recording = false; } }
                    if (finish) FinishRecording();
                }
                finally { recStopping = false; }
            });
        }

        void FinishRecording()
        {
            try
            {
                string[] parts = Directory.Exists(RecDir) ? Directory.GetFiles(RecDir, "rec_*.ts").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray() : new string[0];
                if (parts.Length == 0) { Raise("A gravação ficou vazia (parou rápido demais).", true); return; }
                string list = Path.Combine(RecDir, "list.txt");
                StringBuilder sb = new StringBuilder();
                foreach (string p in parts) sb.Append("file '" + p.Replace("\\", "/") + "'\n");
                File.WriteAllText(list, sb.ToString(), new UTF8Encoding(false));
                string dir = cfg.ResolvedClipsDir();
                Directory.CreateDirectory(dir);
                string outFile = Path.Combine(dir, recName + ".mp4");
                string args = "-hide_banner -loglevel error -y -probesize 400M -analyzeduration 10M -f concat -safe 0 -i \"" + list + "\" -map 0 -c copy "
                            + (cfg.H264 ? "" : "-tag:v hvc1 ") + "-movflags +faststart \"" + outFile + "\"";
                ProcessStartInfo si = new ProcessStartInfo(ffmpeg, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                using (Process p = Process.Start(si))
                {
                    ChildJob.Add(p);
                    try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                    string err = p.StandardError.ReadToEnd();
                    p.WaitForExit(600000);
                    if (p.ExitCode != 0 || !File.Exists(outFile))
                    {
                        Log.Write("gravacao: concat falhou: " + err);
                        Raise("Falha ao salvar a gravação (os pedaços ficaram em " + RecDir + "): " + err, true);
                        return;
                    }
                }
                try { Directory.Delete(RecDir, true); } catch { }
                TimeSpan len = TimeSpan.FromSeconds(parts.Length * cfg.SegmentSeconds);
                Log.Write("gravacao salva: " + outFile);
                LastClip = outFile;
                Raise("Gravação salva  ·  " + (int)len.TotalMinutes + " min " + len.Seconds.ToString("00") + " s  ·  " + Path.GetFileName(outFile), false);
            }
            catch (Exception e)
            {
                Log.Write("gravacao: erro: " + e);
                Raise("Erro ao salvar a gravação: " + e.Message, true);
            }
        }

        public int FfmpegPid
        {
            get { lock (gate) { try { return proc != null && !proc.HasExited ? proc.Id : 0; } catch { return 0; } } }
        }

        // Bytes on disk and seconds of video currently held in the ring buffer.
        public void BufferStats(out long bytes, out double seconds)
        {
            bytes = 0; seconds = 0;
            try
            {
                FileInfo[] f = new DirectoryInfo(BufferDir).GetFiles("seg*.ts");
                foreach (FileInfo x in f) bytes += x.Length;
                seconds = Math.Max(0, f.Length - 1) * cfg.SegmentSeconds;
            }
            catch { }
        }

        void Fail(string msg) { Log.Write(msg); Raise(msg, true); }
        void Raise(string msg, bool err) { Action<string, bool> h = Notify; if (h != null) h(msg, err); }
        void Status(string s) { Action<string> h = StatusChanged; if (h != null) h(s); }
    }

    static class NativeTime
    {
        [DllImport("kernel32.dll")]
        static extern void GetSystemTimePreciseAsFileTime(out long fileTime);

        // Same clock as ffmpeg's time(0) (av_gettime -> GetSystemTimePreciseAsFileTime).
        public static double UnixSecondsPrecise()
        {
            long ft;
            GetSystemTimePreciseAsFileTime(out ft);
            return (ft - 116444736000000000L) / 1e7;
        }
    }

    // Child processes die with us (no orphan ffmpeg left recording if the app crashes).
    static class ChildJob
    {
        [StructLayout(LayoutKind.Sequential)]
        struct BASIC
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct IO { public ulong a, b, c, d, e, f; }
        [StructLayout(LayoutKind.Sequential)]
        struct EXTENDED
        {
            public BASIC Basic;
            public IO Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attrs, string name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int cls, ref EXTENDED info, int len);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        static IntPtr job;

        public static void Add(Process p)
        {
            try
            {
                if (job == IntPtr.Zero)
                {
                    job = CreateJobObject(IntPtr.Zero, null);
                    EXTENDED info = new EXTENDED();
                    info.Basic.LimitFlags = 0x2000; // KILL_ON_JOB_CLOSE
                    SetInformationJobObject(job, 9, ref info, Marshal.SizeOf(typeof(EXTENDED)));
                }
                AssignProcessToJobObject(job, p.Handle);
            }
            catch { }
        }
    }

    static class Log
    {
        static readonly object l = new object();
        public static string FilePath;

        public static void Write(string s)
        {
            if (FilePath == null) return;
            lock (l)
            {
                try
                {
                    FileInfo fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 2 * 1024 * 1024) fi.Delete();
                    File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + s + "\r\n");
                }
                catch { }
            }
        }
    }
}
