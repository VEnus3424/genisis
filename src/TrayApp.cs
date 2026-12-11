using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Media;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Clipador
{
    static class Program
    {
        public static string AppDir;
        // CLIPADOR_INSTANCE lets a second copy run side by side (testing); normally empty.
        public static readonly string Inst = Environment.GetEnvironmentVariable("CLIPADOR_INSTANCE") ?? "";
        public static readonly string SaveEventName = "Local\\ClipadorSaveClip" + Inst;
        public static readonly string ShowEventName = "Local\\ClipadorShowWindow" + Inst;

        [STAThread]
        static void Main(string[] args)
        {
            AppDir = Path.GetDirectoryName(Application.ExecutablePath);
            Log.FilePath = Path.Combine(AppDir, "clipador.log");
            string arg = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "";
            bool created;
            using (Mutex m = new Mutex(true, "Local\\ClipadorSingleInstance" + Inst, out created))
            {
                if (!created)
                {
                    // Already running: "--save" saves a clip (Stream Deck, macros); anything else opens the window.
                    EventWaitHandle ev;
                    if (EventWaitHandle.TryOpenExisting(arg == "--save" ? SaveEventName : ShowEventName, out ev)) { ev.Set(); ev.Dispose(); }
                    return;
                }
                if (arg == "--save") return;
                if (arg.StartsWith("--export-icon=")) { Brand.WriteIco(args[0].Trim().Substring(14)); return; }
                if (arg.StartsWith("--page=")) int.TryParse(arg.Substring(7), out MainForm.StartPage);
                Native.SetProcessDPIAware();
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Theme.S = g.DpiX / 96f;
                Application.ThreadException += (s, e) => Log.Write("ERRO na interface: " + e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("ERRO fatal: " + e.ExceptionObject);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApp(arg != "--tray"));
            }
        }

        public static string FindFfmpeg(string configured)
        {
            List<string> c = new List<string>();
            if (!string.IsNullOrEmpty(configured)) c.Add(Environment.ExpandEnvironmentVariables(configured));
            c.Add(Path.Combine(AppDir, "ffmpeg.exe"));
            c.Add(Path.Combine(AppDir, "ffmpeg", "bin", "ffmpeg.exe"));
            foreach (string d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                if (d.Trim().Length > 0) c.Add(Path.Combine(d.Trim(), "ffmpeg.exe"));
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string pk = Path.Combine(local, "Microsoft", "WinGet", "Packages");
            try
            {
                if (Directory.Exists(pk))
                    foreach (string d in Directory.GetDirectories(pk, "Gyan.FFmpeg*"))
                        foreach (string f in Directory.GetFiles(d, "ffmpeg.exe", SearchOption.AllDirectories)) c.Add(f);
            }
            catch { }
            foreach (string f in c)
                try { if (File.Exists(f)) return f; } catch { }
            return null;
        }
    }

    class TrayApp : ApplicationContext
    {
        public Config Cfg;
        public Recorder Rec;
        public string Ffmpeg;
        public Icon AppIcon;
        public bool Paused;
        public string HotkeyText = "F8";

        GlobalHotkey hotkey;
        readonly NotifyIcon icon;
        readonly Control ui; // marshals callbacks onto the UI thread
        Icon iconOn, iconOff;
        ToolStripMenuItem saveItem, pauseItem, autostartItem;
        MainForm window;
        Toast toast;

        public TrayApp(bool showWindow)
        {
            ui = new Control();
            ui.CreateControl();

            Cfg = Config.Load(Path.Combine(Program.AppDir, "clipador.ini"));
            ApplyThemeFromConfig();

            icon = new NotifyIcon();
            icon.Text = Brand.Name;
            if (Program.Inst.Length == 0) MigrateAutostart();
            icon.ContextMenuStrip = BuildMenu();
            icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
            icon.BalloonTipClicked += delegate { OpenLastClipInFolder(); };
            RefreshTrayIcon();
            icon.Visible = true;

            Listen(Program.SaveEventName, delegate { SaveClip(); });
            Listen(Program.ShowEventName, delegate { ui.BeginInvoke((Action)ShowWindow); });

            StartAll();
            if (Environment.GetEnvironmentVariable("CLIPADOR_TEST_RESTART") != null)
            {
                System.Windows.Forms.Timer tr = new System.Windows.Forms.Timer { Interval = 8000 };
                tr.Tick += delegate
                {
                    tr.Stop();
                    string alt = Path.Combine(Program.AppDir, "restart.ini");
                    if (File.Exists(alt)) File.Copy(alt, Path.Combine(Program.AppDir, "clipador.ini"), true);
                    Log.Write("TESTE: Restart() chamado");
                    Restart();
                    Log.Write("TESTE: Restart() retornou");
                };
                tr.Start();
            }
            if (showWindow) ShowWindow();
            else if (Rec != null && Rec.Target != null && !Rec.WaitingForWindow)
                ShowToast(Brand.Name + " gravando", Rec.CaptureW + "x" + Rec.CaptureH + " · " + Rec.Fps + " fps · " + HotkeyText + " salva os últimos " + Cfg.ClipSeconds + " s", false);
        }

        static void Listen(string name, Action a)
        {
            Thread t = new Thread(delegate ()
            {
                using (EventWaitHandle ev = new EventWaitHandle(false, EventResetMode.AutoReset, name))
                    while (ev.WaitOne()) a();
            });
            t.IsBackground = true;
            t.Start();
        }

        void ApplyThemeFromConfig()
        {
            Color acc;
            try { acc = Theme.Hex(Cfg.Accent); } catch { acc = Theme.Presets[0]; }
            Theme.GlassOn = Cfg.Glass;
            Theme.Apply(acc, Cfg.Glow, Cfg.Animations);
        }

        void StartAll()
        {
            Cfg = Config.Load(Path.Combine(Program.AppDir, "clipador.ini"));
            Ffmpeg = Program.FindFfmpeg(Cfg.FfmpegPath);
            if (Ffmpeg == null)
            {
                ShowToast("ffmpeg não encontrado", "Coloque o ffmpeg.exe ao lado do " + Brand.Name + ".exe", true);
                return;
            }

            if (hotkey != null) hotkey.Dispose();
            hotkey = new GlobalHotkey(Cfg.Hotkey);
            hotkey.Pressed += delegate { SaveClip(); };
            HotkeyText = hotkey.Text;
            saveItem.Text = "Salvar clipe agora (" + HotkeyText + ")";
            ApplyRecordHotkey(Cfg.RecordHotkey);
            ClipSound.Preload();

            Rec = new Recorder(Cfg, Ffmpeg);
            Recorder me = Rec;
            Rec.StatusChanged += s => ui.BeginInvoke((Action)delegate
            {
                if (me != Rec) return;
                icon.Text = s.Length > 63 ? s.Substring(0, 63) : s;
                try { icon.Icon = me.IsRunning ? iconOn : iconOff; } catch (Exception e) { Log.Write("icone da bandeja: " + e.Message); }
            });
            Rec.Notify += (m, err) => ui.BeginInvoke((Action)delegate
            {
                // success: the chime already played when the key was pressed; nothing on screen unless the toast is on
                if (err) { if (Cfg.Sound) SystemSounds.Hand.Play(); ShowToast(Brand.Name, m, true); }
                else if (Cfg.Toast) ShowToast(m.StartsWith("Gravação") ? "Gravação" : "Clipe salvo", m, false);
                if (!err && window != null && !window.IsDisposed) window.ClipsChanged();
            });
            Paused = false;
            Rec.Start();
            pauseItem.Text = "Pausar gravação";
        }

        // ------------------------------------------------------------ actions used by the window

        public void SaveClip()
        {
            Recorder r = Rec;
            if (r == null || Paused) return;
            if (Cfg.Sound) ClipSound.Play(); // instant feedback; writing the file takes a moment
            r.SaveClipAsync();
        }

        // Full recording: start/stop on the record key. Same capture as the buffer, so it costs the game nothing extra.
        public void ToggleRecording()
        {
            Recorder r = Rec;
            if (r == null) return;
            if (r.Recording)
            {
                if (r.RecStopping) return;
                if (Cfg.Sound) ClipSound.PlayRecordStop();
                r.StopRecordingAsync();
            }
            else
            {
                if (Paused) { ShowToast(Brand.Name, "Ative o buffer para gravar (a gravação usa a mesma captura).", true); return; }
                if (r.StartRecording() && Cfg.Sound) ClipSound.PlayRecordStart();
            }
            if (window != null && !window.IsDisposed) window.RecordingChanged();
        }

        public string RecordHotkeyText = "F9";

        public void ApplyRecordHotkey(string value)
        {
            Cfg.RecordHotkey = value;
            if (recHotkey != null) recHotkey.Dispose();
            recHotkey = new GlobalHotkey(value);
            recHotkey.Pressed += delegate { ToggleRecording(); };
            RecordHotkeyText = recHotkey.Text;
        }

        GlobalHotkey recHotkey;

        public void TogglePause()
        {
            if (Rec == null) return;
            if (!Paused) { Recorder r = Rec; ThreadPool.QueueUserWorkItem(delegate { r.Stop(); }); Paused = true; pauseItem.Text = "Retomar gravação"; icon.Icon = iconOff; }
            else { Rec.Start(); Paused = false; pauseItem.Text = "Pausar gravação"; }
        }

        bool restarting;

        // Stopping ffmpeg can take a couple of seconds (it finishes the current segment), so it happens off the UI thread.
        public bool Restarting { get { return restarting; } }

        // New save key without touching the recording (the buffer keeps going).
        public void ApplyHotkey(string value)
        {
            Cfg.Hotkey = value;
            if (hotkey != null) hotkey.Dispose();
            hotkey = new GlobalHotkey(Cfg.Hotkey);
            hotkey.Pressed += delegate { SaveClip(); };
            HotkeyText = hotkey.Text;
            saveItem.Text = "Salvar clipe agora (" + HotkeyText + ")";
        }

        public void Restart()
        {
            if (restarting) return;
            restarting = true;
            Recorder old = Rec;
            Rec = null;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { if (old != null) old.Stop(); }
                catch (Exception e) { Log.Write("erro ao parar a gravacao: " + e); }
                ui.BeginInvoke((Action)delegate
                {
                    restarting = false;
                    try { StartAll(); }
                    catch (Exception e) { Log.Write("erro ao reiniciar: " + e); ShowToast(Brand.Name, "Não consegui reiniciar a gravação: " + e.Message, true); }
                });
            });
        }

        public void OpenClips()
        {
            string d = Cfg.ResolvedClipsDir();
            Directory.CreateDirectory(d);
            Process.Start("explorer.exe", "\"" + d + "\"");
        }

        void OpenLastClipInFolder()
        {
            if (Rec != null && Rec.LastClip != null && File.Exists(Rec.LastClip))
                Process.Start("explorer.exe", "/select,\"" + Rec.LastClip + "\"");
        }

        public void ShowToast(string title, string text, bool error)
        {
            if (!Cfg.Toast && !error)
            {
                icon.ShowBalloonTip(2500, title, text, ToolTipIcon.Info);
                return;
            }
            if (toast == null || toast.IsDisposed) toast = new Toast();
            toast.Pop(title, text, error);
        }

        public void ShowWindow()
        {
            if (window == null || window.IsDisposed)
            {
                window = new MainForm(this);
                window.FormClosed += delegate
                {
                    window.Dispose();
                    window = null;
                    // give back the memory the UI used
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    Native.EmptyWorkingSet(Process.GetCurrentProcess().Handle);
                };
                window.Show();
            }
            if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
            window.Activate();
        }

        public void RefreshTrayIcon()
        {
            Icon a = iconOn, b = iconOff;
            iconOn = MakeIcon(Theme.Accent, true);
            iconOff = MakeIcon(Color.FromArgb(120, 128, 145), false);
            AppIcon = iconOn;
            try { icon.Icon = Rec != null && Rec.IsRunning ? iconOn : iconOff; } catch (Exception e) { Log.Write("icone da bandeja: " + e.Message); }
            // the old icons are not disposed here: the window and pending tray updates may still hold them (that crashed NotifyIcon.UpdateIcon)
        }

        // ------------------------------------------------------------ tray menu

        ContextMenuStrip BuildMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip { Renderer = new DarkRenderer(), Font = Theme.F(9.5f) };
            m.Items.Add(new ToolStripMenuItem("Abrir " + Brand.Name, null, delegate { ShowWindow(); }) { Font = Theme.F(9.5f, FontStyle.Bold) });
            saveItem = new ToolStripMenuItem("Salvar clipe agora", null, delegate { SaveClip(); });
            m.Items.Add(saveItem);
            ToolStripMenuItem recItem = new ToolStripMenuItem("Iniciar gravação", null, delegate { ToggleRecording(); });
            m.Items.Add(recItem);
            m.Opening += delegate { recItem.Text = (Rec != null && Rec.Recording ? "Parar gravação" : "Iniciar gravação completa") + " (" + RecordHotkeyText + ")"; };
            m.Items.Add(new ToolStripMenuItem("Abrir pasta de clipes", null, delegate { OpenClips(); }));
            m.Items.Add(new ToolStripSeparator());
            pauseItem = new ToolStripMenuItem("Pausar gravação", null, delegate { TogglePause(); });
            m.Items.Add(pauseItem);
            autostartItem = new ToolStripMenuItem("Iniciar com o Windows", null, delegate { ToggleAutostart(); });
            autostartItem.Checked = AutostartEnabled();
            m.Items.Add(autostartItem);
            m.Items.Add(new ToolStripMenuItem("Editar clipador.ini", null, delegate
            {
                Process.Start("notepad.exe", "\"" + Path.Combine(Program.AppDir, "clipador.ini") + "\"");
            }));
            m.Items.Add(new ToolStripMenuItem("Recarregar configurações", null, delegate { ApplyThemeFromConfig(); Restart(); }));
            m.Items.Add(new ToolStripMenuItem("Ver log", null, delegate
            {
                if (File.Exists(Log.FilePath)) Process.Start("notepad.exe", "\"" + Log.FilePath + "\"");
            }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem("Sair", null, delegate { Quit(); }));
            return m;
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        bool AutostartEnabled()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && (k.GetValue(Brand.Name) != null || k.GetValue("Clipador") != null);
        }

        // Older builds registered "Clipador" -> Clipador.exe; point autostart at this exe under the new name.
        void MigrateAutostart()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null || k.GetValue("Clipador") == null) return;
                    k.DeleteValue("Clipador", false);
                    k.SetValue(Brand.Name, "\"" + Application.ExecutablePath + "\" --tray");
                }
            }
            catch { }
        }

        void ToggleAutostart()
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (AutostartEnabled()) { k.DeleteValue(Brand.Name, false); k.DeleteValue("Clipador", false); }
                else k.SetValue(Brand.Name, "\"" + Application.ExecutablePath + "\" --tray");
            }
            autostartItem.Checked = AutostartEnabled();
        }

        void Quit()
        {
            if (window != null) window.Close();
            if (Rec != null) Rec.Stop();
            if (hotkey != null) hotkey.Dispose();
            if (recHotkey != null) recHotkey.Dispose();
            icon.Visible = false;
            icon.Dispose();
            ExitThread();
        }

        static Icon MakeIcon(Color c, bool on)
        {
            int sz = (int)Math.Round(16 * Theme.S) <= 16 ? 16 : (int)Math.Round(16 * Theme.S) <= 24 ? 24 : 32;
            return Brand.MakeIcon(sz, c, on);
        }
    }
}
