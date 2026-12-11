using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Clipador
{
    class MainForm : Form
    {
        readonly TrayApp app;
        readonly Surface titlebar, side, content;
        readonly StatusPill pill;
        readonly List<NavItem> navs = new List<NavItem>();
        readonly List<Surface> pages = new List<Surface>();
        readonly System.Windows.Forms.Timer stats = new System.Windows.Forms.Timer();
        int page = -1;

        // sidebar
        Toggle bufferT;
        GButton sideSave, sideRec;
        HotkeyBox hkRec;
        Label storageLabel;
        // library
        ScrollArea grid;
        Surface editor;
        Label libTitle, emptyLabel;
        NumLabel libCount;
        Surface chipRow;
        SearchBox search;
        string filter = "*";
        readonly List<ClipTile> tiles = new List<ClipTile>();
        ClipTile selected;
        // editor
        TextField nameField;
        Label edInfo;
        NumLabel edSel;
        GButton favBtn;
        TrimBar trim;
        GButton cutBtn;
        ClipInfo edClip;
        // player
        Surface playerPane;
        VideoView video;
        ClipPlayer pl;
        ClipInfo plClip;
        GButton plPlay, plVolBtn, plFav;
        NumLabel plTime;
        SeekBar plSeek;
        Slider plVol;
        Label plName, plInfo;
        readonly System.Windows.Forms.Timer plTimer = new System.Windows.Forms.Timer { Interval = 33 };
        int plLastSeek;
        bool plWasPlaying, plScrubbing;
        // status page
        RecDot dot;
        Label stTitle, stDetail;
        GButton saveBtn, pauseBtn;
        NumLabel[] statVal = new NumLabel[4];
        Label[] statSub = new Label[4];
        Label lastName;
        // capture settings
        GButton monBtn;
        string monValue, winValue;
        Segmented fpsSeg, chromaSeg, codecSeg;
        Slider qSlider, durSlider;
        Label qLabel, durLabel, dirLabel;
        HotkeyBox hk;
        Toggle audioT, mouseT;
        string clipsDirValue;
        Label applyNote;
        bool loadingCapture;
        readonly System.Windows.Forms.Timer recTicker = new System.Windows.Forms.Timer { Interval = 500 };
        readonly System.Windows.Forms.Timer applyTimer = new System.Windows.Forms.Timer { Interval = 700 };
        // appearance
        readonly List<Swatch> swatches = new List<Swatch>();
        Label hexLabel, glowLabel;

        static readonly int[] FpsValues = { 0, 60, 120, 144, 165, 240 };

        // pages: 0 library, 1 status, 2 settings (capture, mirrors clipador.ini), 3 appearance, 4 storage
        struct NavEntry { public string Label, Glyph, Filter; public int Page; }
        static readonly NavEntry[] NavSpec =
        {
            new NavEntry { Label = "Biblioteca", Glyph = Theme.IcLibrary, Page = 0, Filter = "*" },
            new NavEntry { Label = "Recentes", Glyph = Theme.IcRecent, Page = 0, Filter = "24h" },
            new NavEntry { Label = "Favoritos", Glyph = Theme.IcStar, Page = 0, Filter = "fav" },
            new NavEntry { Label = "Editor rápido", Glyph = Theme.IcEdit, Page = 0, Filter = "edit" },
            new NavEntry { Label = "Status", Glyph = Theme.IcStatus, Page = 1 },
            new NavEntry { Label = "Configurações", Glyph = Theme.IcSettings, Page = 2 },
            new NavEntry { Label = "Aparência", Glyph = Theme.IcPaint, Page = 3 },
            new NavEntry { Label = "Armazenamento", Glyph = Theme.IcStorage, Page = 4 },
        };
        const int TitleH = 56, SideW = 220;

        public static int StartPage;

        public MainForm(TrayApp a)
        {
            app = a;
            Text = Brand.Name;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg;
            ClientSize = new Size(D(1080), D(690));
            DoubleBuffered = true;
            Icon = a.AppIcon;
            KeyPreview = true;
            Glass.Attach(this);
            ClipMedia.Ffmpeg = a.Ffmpeg;

            titlebar = new Surface { Bounds = new Rectangle(0, 0, ClientSize.Width, D(TitleH)), DividerBottom = true };
            titlebar.Paint += PaintTitle;
            titlebar.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) Native.Drag(titlebar); };
            Controls.Add(titlebar);
            pill = new StatusPill { Bounds = new Rectangle((ClientSize.Width - D(560)) / 2, D(12), D(560), D(32)) };
            pill.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) Native.Drag(titlebar); };
            titlebar.Controls.Add(pill);
            GlyphButton close = new GlyphButton { Glyph = Theme.IcClose, DangerHover = true, Bounds = new Rectangle(ClientSize.Width - D(52), D(12), D(40), D(32)) };
            close.Click += delegate { Close(); };
            GlyphButton min = new GlyphButton { Glyph = Theme.IcMin, Bounds = new Rectangle(ClientSize.Width - D(96), D(12), D(40), D(32)) };
            min.Click += delegate { WindowState = FormWindowState.Minimized; };
            titlebar.Controls.Add(close);
            titlebar.Controls.Add(min);

            side = new Surface { Bounds = new Rectangle(0, D(TitleH), D(SideW), ClientSize.Height - D(TitleH)), DividerRight = true };
            side.Paint += PaintSide;
            Controls.Add(side);
            content = new Surface { Bounds = new Rectangle(D(SideW), D(TitleH), ClientSize.Width - D(SideW), ClientSize.Height - D(TitleH)) };
            Controls.Add(content);

            // sidebar: clip views (all open the library with a different filter), then the app itself
            int ny = D(14);
            for (int i = 0; i < NavSpec.Length; i++)
            {
                if (i == 0 || i == 4)
                {
                    Lbl(side, i == 0 ? "CLIPES" : "SISTEMA", Theme.F(7.5f, FontStyle.Bold), Theme.Dim, new Rectangle(D(24), ny, D(150), D(20)));
                    ny += D(22);
                }
                int idx = i;
                NavItem n = new NavItem { Text = NavSpec[i].Label, Glyph = NavSpec[i].Glyph, Bounds = new Rectangle(0, ny, side.Width - 1, D(36)) };
                n.Click += delegate { Nav(idx); };
                side.Controls.Add(n);
                navs.Add(n);
                ny += D(38);
                if (i == 3) ny += D(12);
            }
            for (int i = 0; i < 5; i++)
            {
                Surface p = new Surface { Bounds = new Rectangle(0, 0, content.Width, content.Height), Visible = false };
                content.Controls.Add(p);
                pages.Add(p);
            }
            BuildSideBottom();

            BuildLibrary(pages[0]);
            BuildStatus(pages[1]);
            BuildCapture(pages[2]);
            BuildAppearance(pages[3]);
            BuildStorage(pages[4]);
            ShowPage(StartPage);

            stats.Interval = 1000;
            stats.Tick += delegate { RefreshStats(); };
            // while stopping, the button says "Salvando…" until the file is ready
            recTicker.Tick += delegate { UpdateRecButton(); Recorder r = app.Rec; if (r == null || (!r.Recording && !r.RecStopping)) { recTicker.Enabled = false; RefreshStats(); } };
            stats.Start();
            RefreshStats();
            Theme.Changed += OnTheme;
        }

        static int D(float v) { return Theme.D(v); }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= 0x20000 | 0x80000; // WS_MINIMIZEBOX | WS_SYSMENU: taskbar minimize/restore
                cp.ClassStyle |= 0x20000;      // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.RoundCorners(Handle); }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Recompose();
            // testing aid: CLIPADOR_TEST_SELECT=n opens the editor on the n-th clip
            int n;
            if (int.TryParse(Environment.GetEnvironmentVariable("CLIPADOR_TEST_SELECT"), out n) && page == 0 && n < tiles.Count) Select(tiles[n], false);
        }

        void Recompose()
        {
            Glass.Compose(this);
            Invalidate(true);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x0232) Recompose();                         // WM_EXITSIZEMOVE: glass follows the new position
            else if (m.Msg == 0x001A && m.WParam.ToInt32() == 0x14) { Glass.Release(); Glass.Attach(this); Recompose(); } // wallpaper changed
            else if (m.Msg == 0x007E) Recompose();                    // display change
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            stats.Stop();
            ClosePlayer();
            Theme.Changed -= OnTheme;
            Glass.Release();
            base.OnFormClosed(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape && !(ActiveControl is HotkeyBox) && !(ActiveControl is TextField) && !(ActiveControl is SearchBox))
            {
                if (playerPane != null && playerPane.Visible) ClosePlayer();
                else if (editor != null && editor.Visible) CloseEditor(); else Close();
            }
            base.OnKeyDown(e);
        }

        void OnTheme() { Recompose(); UpdateSwatches(); }

        void PaintTitle(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            // the glass G already carries its own light: no tile behind it
            Brand.DrawMark(g, new RectangleF(D(18), D(12), D(32), D(32)), Theme.Accent, true);
            TextRenderer.DrawText(g, Brand.Name, Theme.F(13f, FontStyle.Bold), new Rectangle(D(58), 0, D(140), titlebar.Height - 1), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        void PaintSide(object s, PaintEventArgs e)
        {
            using (Pen p = new Pen(Theme.Line)) e.Graphics.DrawLine(p, D(16), side.Height - D(196), side.Width - D(16), side.Height - D(196));
        }

        void BuildSideBottom()
        {
            int y = side.Height - D(196);
            storageLabel = Lbl(side, "", Theme.F(8.5f), Theme.Dim, new Rectangle(D(22), y + D(12), side.Width - D(40), D(18)));
            Lbl(side, "Buffer", Theme.F(9.5f, FontStyle.Bold), Theme.Text, new Rectangle(D(22), y + D(42), D(120), D(26)));
            bufferT = new Toggle { Location = new Point(side.Width - D(64), y + D(42)) };
            bufferT.SetSilently(!app.Paused);
            bufferT.Changed += delegate { if (bufferT.Checked == app.Paused) app.TogglePause(); RefreshStats(); };
            side.Controls.Add(bufferT);
            sideSave = new GButton { Text = "Salvar clipe", Glyph = Theme.IcSave, Hint = app.HotkeyText, Bounds = new Rectangle(D(16), y + D(84), side.Width - D(33), D(40)) };
            sideSave.Click += delegate { app.SaveClip(); };
            side.Controls.Add(sideSave);
            sideRec = new GButton { Text = "Gravar", Glyph = "\uE7C8", Hint = app.RecordHotkeyText, Bounds = new Rectangle(D(16), y + D(132), side.Width - D(33), D(40)) };
            sideRec.Click += delegate { app.ToggleRecording(); };
            side.Controls.Add(sideRec);
            try
            {
                DirectoryInfo di = new DirectoryInfo(app.Cfg.ResolvedClipsDir());
                if (di.Exists) storageLabel.Text = "Armazenamento  ·  " + FormatSize(di.GetFiles("*.mp4").Sum(f => f.Length));
            }
            catch { }
        }

        void Nav(int k)
        {
            NavEntry n = NavSpec[k];
            if (n.Page == 0)
            {
                bool quickEdit = n.Filter == "edit";
                filter = quickEdit ? "*" : n.Filter;
                if (search != null && search.Box.Text.Length > 0) search.Box.Text = "";
                ShowPage(0, k);
                // quick editor: open the newest clip straight away
                if (quickEdit) { ClipTile t = tiles.FirstOrDefault(x => x.Match); if (t != null) Select(t, false); }
            }
            else ShowPage(n.Page, k);
        }

        void ShowPage(int i) { ShowPage(i, Array.FindIndex(NavSpec, n => n.Page == i)); }

        void ShowPage(int i, int navIdx)
        {
            ClosePlayer();
            page = i;
            for (int k = 0; k < pages.Count; k++) pages[k].Visible = k == i;
            for (int k = 0; k < navs.Count; k++) navs[k].Selected = k == navIdx;
            if (i == 0) LoadClips();
            if (i == 2) LoadCaptureValues();
            if (i == 4) LoadStorage();
            RefreshStats();
        }

        // keep the sidebar highlight in step with the filter chips
        void SyncNavToFilter()
        {
            if (page != 0) return;
            int k = filter == "24h" ? 1 : filter == "fav" ? 2 : 0;
            if (navs[3].Selected && filter == "*") k = 3;
            for (int i = 0; i < navs.Count; i++) navs[i].Selected = i == k;
            libTitle.Text = filter == "24h" ? "Recentes" : filter == "fav" ? "Favoritos" : filter == "rec" ? "Gravações" : filter.StartsWith("app:") ? filter.Substring(4) : k == 3 ? "Editor rápido" : "Biblioteca";
        }

        // ------------------------------------------------------------ full recording

        static string RecTime(Recorder r)
        {
            TimeSpan t = DateTime.UtcNow - r.RecStartedUtc;
            return t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00") : ((int)t.TotalMinutes) + ":" + t.Seconds.ToString("00");
        }

        void UpdateRecButton()
        {
            Recorder r = app.Rec;
            bool on = r != null && r.Recording;
            string text = r != null && r.RecStopping ? "Salvando…" : on ? "Parar  " + RecTime(r) : "Gravar";
            if (sideRec.Text != text || sideRec.Danger != on || sideRec.Hint != app.RecordHotkeyText)
            {
                sideRec.Text = text; sideRec.Danger = on; sideRec.Hint = app.RecordHotkeyText;
                sideRec.Glyph = on ? "\uE71A" : "\uE7C8";
                sideRec.Invalidate();
            }
        }

        // Started/stopped from the hotkey, the tray or the button: show it right away (and tick every second while on).
        public void RecordingChanged()
        {
            UpdateRecButton();
            RefreshStats();
            recTicker.Enabled = true;
        }

        // New clip saved / settings changed while the window is open.
        public void ClipsChanged() { if (page == 0) LoadClips(); else RefreshStats(); }

        static Label Lbl(Control parent, string text, Font f, Color c, Rectangle r, ContentAlignment al = ContentAlignment.MiddleLeft)
        {
            Label l = new Label { Text = text, Font = f, ForeColor = c, BackColor = Color.Transparent, AutoSize = false, Bounds = r, TextAlign = al, AutoEllipsis = true, UseMnemonic = false };
            parent.Controls.Add(l);
            return l;
        }

        void Header(Control p, string title, string sub)
        {
            Lbl(p, title, Theme.F(17f, FontStyle.Bold), Theme.Text, new Rectangle(D(28), D(14), D(520), D(36)));
            if (sub != null) Lbl(p, sub, Theme.F(9f), Theme.Sub, new Rectangle(D(29), D(48), D(700), D(20)));
        }

        // ------------------------------------------------------------ Library

        void BuildLibrary(Surface p)
        {
            libTitle = Lbl(p, "Biblioteca", Theme.F(17f, FontStyle.Bold), Theme.Text, new Rectangle(D(28), D(14), D(420), D(36)));
            GButton open = new GButton { Text = "Abrir pasta", Glyph = Theme.IcFolder, Bounds = new Rectangle(p.Width - D(28) - D(126), D(16), D(126), D(32)) };
            open.Click += delegate { app.OpenClips(); };
            p.Controls.Add(open);
            libCount = new NumLabel { Font = Theme.F(9f), ForeColor = Theme.Sub, Align = 1, Bounds = new Rectangle(p.Width - D(28) - D(126) - D(250), D(16), D(240), D(32)) };
            p.Controls.Add(libCount);

            chipRow = new Surface { Bounds = new Rectangle(D(26), D(60), p.Width - D(26) - D(28) - D(232), D(32)) };
            p.Controls.Add(chipRow);
            search = new SearchBox { Bounds = new Rectangle(p.Width - D(28) - D(220), D(60), D(220), D(32)) };
            search.Changed += delegate { ApplyFilter(); };
            p.Controls.Add(search);

            grid = new ScrollArea { Bounds = new Rectangle(D(20), D(104), p.Width - D(34), p.Height - D(104)) };
            grid.Relayout = LayoutTiles;
            grid.Resize += delegate { LayoutTiles(grid.Offset); };
            p.Controls.Add(grid);
            emptyLabel = Lbl(grid, "", Theme.F(10f), Theme.Sub, new Rectangle(D(8), D(40), grid.Width - D(30), D(60)), ContentAlignment.MiddleCenter);
            emptyLabel.Visible = false;
            p.MouseWheel += (s, e) => grid.HandleWheel(e.Delta);

            BuildEditor(p);
            BuildPlayer(p);
        }

        void LoadClips()
        {
            string keep = selected != null ? selected.Clip.File.FullName : (edClip != null ? edClip.File.FullName : null);
            grid.SuspendLayout();
            foreach (ClipTile t in tiles) { grid.Controls.Remove(t); t.Dispose(); }
            tiles.Clear();
            selected = null;
            FileInfo[] files = new FileInfo[0];
            try
            {
                DirectoryInfo di = new DirectoryInfo(app.Cfg.ResolvedClipsDir());
                if (di.Exists) files = di.GetFiles("*.mp4").OrderByDescending(f => f.LastWriteTimeUtc).Take(200).ToArray();
            }
            catch { }
            long total = files.Sum(f => f.Length);
            libCount.Text = files.Length + (files.Length == 1 ? " clipe" : " clipes") + "  ·  " + FormatSize(total);
            storageLabel.Text = "Armazenamento  ·  " + FormatSize(total);

            List<ClipInfo> clips = files.Select(ClipInfo.From).ToList();
            foreach (ClipInfo c in clips)
            {
                ClipTile t = new ClipTile(c);
                t.Picked += tt => Select(tt, false);
                t.Cut += tt => Select(tt, false);
                t.Rename += tt => { Select(tt, false); nameField.Box.Focus(); nameField.Box.SelectAll(); };
                t.Play += tt => OpenPlayer(tt.Clip, 0);
                t.Copy += tt => { ClipMedia.CopyToClipboard(tt.Clip.File.FullName); app.ShowToast("Copiado", "Cole (Ctrl+V) no Discord, WhatsApp ou numa pasta", false); };
                t.Reveal += tt => Process.Start("explorer.exe", "/select,\"" + tt.Clip.File.FullName + "\"");
                t.Delete += tt => DeleteClip(tt.Clip);
                t.FavoriteChanged += tt => { if (tt == selected) UpdateFavButton(); if (filter == "fav") ApplyFilter(); };
                t.MouseWheel += (s, e) => grid.HandleWheel(e.Delta);
                tiles.Add(t);
                grid.Controls.Add(t);
            }
            BuildChips(clips);
            grid.ResumeLayout(false);
            ApplyFilter();
            if (keep != null)
            {
                ClipTile again = tiles.FirstOrDefault(t => string.Equals(t.Clip.File.FullName, keep, StringComparison.OrdinalIgnoreCase));
                if (again != null) Select(again, true); else CloseEditor();
            }
            RefreshStats();
        }

        static string FormatSize(long b)
        {
            return b >= 1L << 30 ? (b / (double)(1L << 30)).ToString("0.0", CultureInfo.GetCultureInfo("pt-BR")) + " GB" : (b / 1048576.0).ToString("0") + " MB";
        }

        void BuildChips(List<ClipInfo> clips)
        {
            foreach (Control c in chipRow.Controls.Cast<Control>().ToArray()) c.Dispose();
            List<KeyValuePair<string, string>> items = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("*", "Todos"),
                new KeyValuePair<string, string>("24h", "Últimas 24h"),
                new KeyValuePair<string, string>("fav", "Favoritos")
            };
            if (clips.Any(c => c.Name.EndsWith("_gravacao", StringComparison.OrdinalIgnoreCase))) items.Add(new KeyValuePair<string, string>("rec", "Gravações"));
            foreach (var grp in clips.Where(c => c.App.Length > 0).GroupBy(c => c.App, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Take(5))
                items.Add(new KeyValuePair<string, string>("app:" + grp.Key, grp.Key));
            if (!items.Any(i => i.Key == filter)) filter = "*";
            int x = 0;
            foreach (var it in items)
            {
                Chip c = new Chip(it.Value) { Key = it.Key, Location = new Point(x, 0), Selected = it.Key == filter };
                string key = it.Key;
                c.Picked += delegate { filter = key; navs[3].Selected = false; foreach (Chip o in chipRow.Controls.OfType<Chip>()) o.Selected = o == c; ApplyFilter(); };
                if (x + c.Width > chipRow.Width) { c.Dispose(); break; }
                chipRow.Controls.Add(c);
                x += c.Width + D(8);
            }
        }

        bool Matches(ClipInfo c)
        {
            if (filter == "24h" && (DateTime.Now - c.When).TotalHours > 24) return false;
            if (filter == "fav" && !ClipMedia.IsFavorite(c.File)) return false;
            if (filter == "rec" && !c.Name.EndsWith("_gravacao", StringComparison.OrdinalIgnoreCase)) return false;
            if (filter.StartsWith("app:") && !string.Equals(c.App, filter.Substring(4), StringComparison.OrdinalIgnoreCase)) return false;
            string q = search.Box.Text.Trim();
            if (q.Length == 0) return true;
            string hay = c.Name + " " + c.App + " " + c.When.ToString("dd/MM/yyyy HH:mm");
            return hay.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void ApplyFilter()
        {
            foreach (ClipTile t in tiles) { t.Match = Matches(t.Clip); t.Visible = t.Match; }
            foreach (Chip o in chipRow.Controls.OfType<Chip>()) o.Selected = o.Key == filter;
            SyncNavToFilter();
            int shown = tiles.Count(t => t.Match);
            emptyLabel.Visible = shown == 0;
            emptyLabel.Text = tiles.Count == 0
                ? "Nenhum clipe ainda. Aperte " + app.HotkeyText + " durante o jogo para salvar os últimos " + app.Cfg.ClipSeconds + " segundos."
                : filter == "fav" ? "Nenhum favorito ainda. Clique na estrela de um clipe para guardar aqui."
                : filter == "24h" ? "Nenhum clipe nas últimas 24 horas."
                : "Nenhum clipe com esse filtro.";
            grid.Offset = 0;
            LayoutTiles(0);
            grid.Invalidate(true);
        }

        void LayoutTiles(int offset)
        {
            if (grid == null) return;
            int gap = D(12), avail = grid.Width - grid.Gutter - D(4);
            int cols = Math.Max(1, (avail + gap) / (D(176) + gap));
            int tw = (avail - gap * (cols - 1)) / cols;
            int th = (tw - D(12)) * 9 / 16 + D(82);
            int i = 0;
            foreach (ClipTile t in tiles)
            {
                if (!t.Match) continue;
                t.SetBounds(D(4) + (i % cols) * (tw + gap), D(4) + (i / cols) * (th + gap) - offset, tw, th);
                i++;
            }
            int rows = (i + cols - 1) / cols;
            grid.ContentHeight = rows * (th + gap) + D(8);
            emptyLabel.Width = grid.Width - D(30);
        }

        void Select(ClipTile t, bool keepEditorState)
        {
            if (selected != null && selected != t) selected.Selected = false;
            selected = t;
            t.Selected = true;
            OpenEditor(t.Clip, keepEditorState);
            // keep the selected tile visible above the editor
            if (t.Bottom > grid.Height) grid.ScrollTo(grid.Offset + t.Bottom - grid.Height + D(8));
            else if (t.Top < 0) grid.ScrollTo(grid.Offset + t.Top - D(4));
        }

        static void Play(string f) { try { Process.Start(f); } catch { } }

        void DeleteClip(ClipInfo c)
        {
            if (ClipMedia.Recycle(c.File))
            {
                if (edClip != null && edClip.File.FullName == c.File.FullName) CloseEditor();
                app.ShowToast("Clipe na lixeira", c.File.Name, false);
            }
            else app.ShowToast("Não consegui excluir", "O arquivo pode estar aberto em outro programa", true);
            LoadClips();
        }

        // ------------------------------------------------------------ Player (watch a clip inside the app)

        void BuildPlayer(Surface p)
        {
            int W = p.Width, H = p.Height;
            playerPane = new Surface { Bounds = new Rectangle(0, 0, W, H), Visible = false };
            p.Controls.Add(playerPane);
            playerPane.BringToFront();

            GButton back = new GButton { Quiet = true, Glyph = "", Bounds = new Rectangle(D(20), D(16), D(36), D(36)) };
            back.Click += delegate { ClosePlayer(); };
            playerPane.Controls.Add(back);
            plName = Lbl(playerPane, "", Theme.F(14f, FontStyle.Bold), Theme.Text, new Rectangle(D(64), D(10), W - D(64) - D(330), D(28)));
            plInfo = Lbl(playerPane, "", Theme.F(8.5f), Theme.Sub, new Rectangle(D(65), D(36), W - D(65) - D(330), D(20)));

            int bx = W - D(24);
            GButton cut = new GButton { Text = "Cortar trecho", Glyph = Theme.IcCut, Bounds = new Rectangle(bx -= D(150), D(16), D(150), D(36)) };
            cut.Click += delegate
            {
                ClipInfo c = plClip;
                ClosePlayer();
                if (c == null) return;
                ClipTile t = tiles.FirstOrDefault(x => string.Equals(x.Clip.File.FullName, c.File.FullName, StringComparison.OrdinalIgnoreCase));
                if (t != null) Select(t, false); else OpenEditor(c, false);
            };
            playerPane.Controls.Add(cut);
            bx -= D(8);
            GButton copy = new GButton { Text = "Copiar", Glyph = Theme.IcCopy, Bounds = new Rectangle(bx -= D(96), D(16), D(96), D(36)) };
            copy.Click += delegate { if (plClip != null) { ClipMedia.CopyToClipboard(plClip.File.FullName); app.ShowToast("Copiado", "Cole (Ctrl+V) no Discord, WhatsApp ou numa pasta", false); } };
            playerPane.Controls.Add(copy);
            bx -= D(6);
            plFav = new GButton { Quiet = true, Glyph = Theme.IcStar, Bounds = new Rectangle(bx -= D(36), D(16), D(36), D(36)) };
            plFav.Click += delegate
            {
                if (plClip == null) return;
                ClipTile t = tiles.FirstOrDefault(x => string.Equals(x.Clip.File.FullName, plClip.File.FullName, StringComparison.OrdinalIgnoreCase));
                if (t != null) t.ToggleFavorite(); else ClipMedia.SetFavorite(plClip.File, !ClipMedia.IsFavorite(plClip.File));
                UpdatePlayerFav();
            };
            playerPane.Controls.Add(plFav);

            int barY = H - D(60);
            video = new VideoView { Bounds = new Rectangle(D(24), D(66), W - D(48), barY - D(66) - D(10)) };
            video.Toggle += delegate { if (pl != null) { pl.Toggle(); UpdatePlayerUi(); } };
            playerPane.Controls.Add(video);

            plPlay = new GButton { Primary = true, Glyph = Theme.IcPlay, Bounds = new Rectangle(D(24), barY, D(46), D(42)) };
            plPlay.Click += delegate { if (pl != null) { pl.Toggle(); UpdatePlayerUi(); } };
            playerPane.Controls.Add(plPlay);
            plTime = new NumLabel { Font = Theme.F(9.5f, FontStyle.Bold), ForeColor = Theme.Text, Bounds = new Rectangle(D(82), barY, D(118), D(42)) };
            playerPane.Controls.Add(plTime);
            plSeek = new SeekBar { Bounds = new Rectangle(D(200), barY + D(1), W - D(200) - D(24) - D(160), D(40)) };
            plSeek.Seek += PlayerScrub;
            playerPane.Controls.Add(plSeek);
            plVolBtn = new GButton { Quiet = true, Glyph = "", Bounds = new Rectangle(W - D(24) - D(150), barY + D(4), D(34), D(34)) };
            plVolBtn.Click += delegate { if (pl != null) { pl.Muted = !pl.Muted; UpdatePlayerUi(); } };
            playerPane.Controls.Add(plVolBtn);
            plVol = new Slider { Min = 0, Max = 100, Value = 100, Bounds = new Rectangle(W - D(24) - D(112), barY + D(7), D(112), D(28)) };
            plVol.Changed += delegate { if (pl != null) { pl.Volume = plVol.Value / 100f; pl.Muted = false; UpdatePlayerUi(); } };
            playerPane.Controls.Add(plVol);

            plTimer.Tick += delegate { UpdatePlayerUi(); };
        }

        void OpenPlayer(ClipInfo c, double startAt)
        {
            if (app.Ffmpeg == null) { Play(c.File.FullName); return; }
            ClosePlayer();
            ClipPlayer p = new ClipPlayer(app.Ffmpeg, c.File.FullName);
            Cursor = Cursors.WaitCursor;
            bool ok = p.Probe();
            Cursor = Cursors.Default;
            if (!ok) { app.ShowToast("Não consegui abrir o clipe", "Abrindo no player do Windows", true); Play(c.File.FullName); return; }
            p.FitTo(video.Width, video.Height);
            p.Volume = plVol.Value / 100f;
            p.StateChanged += delegate { if (!IsDisposed) BeginInvoke((Action)UpdatePlayerUi); };
            pl = p;
            plClip = c;
            if (video.Poster != null) video.Poster.Dispose();
            video.Poster = ClipMedia.Load(ClipMedia.ThumbPath(c.File));
            video.Player = p;
            plName.Text = c.Name;
            plInfo.Text = c.When.ToString("dd/MM/yyyy  HH:mm") + "   ·   " + p.SrcW + "×" + p.SrcH + "  " + Math.Round(p.Fps) + " fps   ·   " + FormatSize(c.File.Length)
                          + (c.App.Length > 0 ? "   ·   " + c.App : "") + (p.HasAudio ? "" : "   ·   sem áudio");
            plSeek.Duration = p.Duration;
            plSeek.MarkIn = startAt > 0 && editor.Visible ? trim.In : -1;
            plSeek.MarkOut = startAt > 0 && editor.Visible ? trim.Out : -1;
            UpdatePlayerFav();
            playerPane.Visible = true;
            playerPane.BringToFront();
            ActiveControl = null;
            p.Start(startAt, true);
            plTimer.Start();
            UpdatePlayerUi();
        }

        void ClosePlayer()
        {
            if (playerPane == null) return;
            plTimer.Stop();
            if (pl != null) { video.Player = null; pl.Dispose(); pl = null; }
            if (video.Poster != null) { video.Poster.Dispose(); video.Poster = null; }
            plClip = null;
            plScrubbing = false;
            playerPane.Visible = false;
        }

        // Dragging the timeline: pause, show frames as the knob moves (a decoder restart at most every 90 ms), resume on release.
        void PlayerScrub(double t, bool final)
        {
            if (pl == null) return;
            if (!plScrubbing && !final) { plScrubbing = true; plWasPlaying = pl.Playing && !pl.Ended; pl.SetPlaying(false); }
            if (final)
            {
                bool resume = plScrubbing ? plWasPlaying : pl.Playing || pl.Ended;
                plScrubbing = false;
                pl.Start(t, resume);
            }
            else if (Environment.TickCount - plLastSeek > 90) { plLastSeek = Environment.TickCount; pl.Start(t, false); }
            UpdatePlayerUi();
        }

        void PlayerSeekBy(double dt) { if (pl != null) { pl.Start(pl.Position + dt, pl.Playing); UpdatePlayerUi(); } }

        void UpdatePlayerUi()
        {
            if (pl == null) return;
            double pos = plSeek.Dragging ? plSeek.Position : pl.Position;
            if (!plSeek.Dragging) { plSeek.Position = pos; plSeek.Invalidate(); }
            plTime.Text = ClipInfo.FormatTime(Math.Floor(pos)) + " / " + ClipInfo.FormatTime(pl.Duration);
            string g = pl.Playing ? Theme.IcPause : Theme.IcPlay;
            if (plPlay.Glyph != g) { plPlay.Glyph = g; plPlay.Invalidate(); }
            string vg = pl.Muted || pl.Volume <= 0 ? "" : "";
            if (plVolBtn.Glyph != vg) { plVolBtn.Glyph = vg; plVolBtn.Invalidate(); }
        }

        void UpdatePlayerFav()
        {
            bool on = plClip != null && ClipMedia.IsFavorite(plClip.File);
            plFav.Glyph = on ? Theme.IcStarOn : Theme.IcStar;
            plFav.GlyphColor = on ? Theme.Warn : Color.Empty;
            plFav.Invalidate();
        }

        // Player keys run before the dialog keys (arrows would otherwise move focus between buttons).
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (pl != null && playerPane.Visible && !(ActiveControl is TextField))
            {
                switch (keyData)
                {
                    case Keys.Space: case Keys.K: pl.Toggle(); UpdatePlayerUi(); return true;
                    case Keys.Left: case Keys.J: PlayerSeekBy(-5); return true;
                    case Keys.Right: case Keys.L: PlayerSeekBy(5); return true;
                    case Keys.Oemcomma: pl.Step(-1); UpdatePlayerUi(); return true;
                    case Keys.OemPeriod: pl.Step(1); UpdatePlayerUi(); return true;
                    case Keys.Home: pl.Start(0, pl.Playing); UpdatePlayerUi(); return true;
                    case Keys.M: pl.Muted = !pl.Muted; UpdatePlayerUi(); return true;
                    case Keys.Up: plVol.Value += 10; pl.Volume = plVol.Value / 100f; UpdatePlayerUi(); return true;
                    case Keys.Down: plVol.Value -= 10; pl.Volume = plVol.Value / 100f; UpdatePlayerUi(); return true;
                    case Keys.Escape: ClosePlayer(); return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ------------------------------------------------------------ Editor (trim, rename, actions)

        void BuildEditor(Surface p)
        {
            int h = D(212);
            editor = new Surface { Pane = true, Raised = true, Radius = 14, Bounds = new Rectangle(D(24), p.Height - h - D(16), p.Width - D(48), h), Visible = false };
            p.Controls.Add(editor);
            editor.BringToFront();
            int W = editor.Width;

            nameField = new TextField { Bounds = new Rectangle(D(16), D(14), D(300), D(34)) };
            nameField.Commit += CommitRename;
            nameField.Cancel += delegate { if (edClip != null) nameField.Box.Text = edClip.Name; ActiveControl = null; };
            editor.Controls.Add(nameField);
            favBtn = new GButton { Quiet = true, Glyph = Theme.IcStar, Bounds = new Rectangle(D(322), D(14), D(34), D(34)) };
            favBtn.Click += delegate { if (selected != null) selected.ToggleFavorite(); else if (edClip != null) { ClipMedia.SetFavorite(edClip.File, !ClipMedia.IsFavorite(edClip.File)); UpdateFavButton(); } };
            editor.Controls.Add(favBtn);
            edInfo = Lbl(editor, "", Theme.F(9f), Theme.Sub, new Rectangle(D(366), D(14), W - D(366) - D(56), D(34)));
            GButton x = new GButton { Quiet = true, Glyph = Theme.IcClose, Bounds = new Rectangle(W - D(48), D(14), D(34), D(34)) };
            x.Click += delegate { CloseEditor(); };
            editor.Controls.Add(x);

            trim = new TrimBar { Bounds = new Rectangle(D(6), D(58), W - D(12), D(92)) };
            trim.Changed += UpdateSelLabel;
            editor.Controls.Add(trim);

            edSel = new NumLabel { Font = Theme.F(9.5f, FontStyle.Bold), ForeColor = Theme.Text, Bounds = new Rectangle(D(18), D(162), D(205), D(36)) };
            editor.Controls.Add(edSel);
            int bx = W - D(16);
            Func<string, string, bool, int, GButton> add = (text, glyph, primary, w) =>
            {
                bx -= w;
                GButton b = new GButton { Text = text, Glyph = glyph, Primary = primary, Bounds = new Rectangle(bx, D(162), w, D(36)) };
                editor.Controls.Add(b);
                bx -= D(8);
                return b;
            };
            GButton del = add("", Theme.IcDelete, false, D(40));
            del.Danger = true;
            del.Click += delegate { if (edClip != null) DeleteClip(edClip); };
            GButton folder = add("Abrir pasta", Theme.IcFolder, false, D(122));
            folder.Click += delegate { if (edClip != null) Process.Start("explorer.exe", "/select,\"" + edClip.File.FullName + "\""); };
            GButton copy = add("Copiar", Theme.IcCopy, false, D(96));
            copy.Click += delegate { if (edClip != null) { ClipMedia.CopyToClipboard(edClip.File.FullName); app.ShowToast("Copiado", "Cole (Ctrl+V) no Discord, WhatsApp ou numa pasta", false); } };
            GButton play = add("Assistir", Theme.IcPlay, false, D(100));
            play.Click += delegate { if (edClip != null) OpenPlayer(edClip, trim.In > 0.05 ? trim.In : 0); };
            cutBtn = add("Cortar e exportar", Theme.IcCut, true, D(170));
            cutBtn.Click += delegate { ExportTrim(); };
        }

        void OpenEditor(ClipInfo c, bool keepState)
        {
            bool same = edClip != null && edClip.File.FullName == c.File.FullName;
            edClip = c;
            nameField.Box.Text = c.Name;
            edInfo.Text = c.When.ToString("dd/MM/yyyy  HH:mm") + "   ·   " + (c.DurationText.Length > 0 ? c.DurationText + "   ·   " : "")
                          + FormatSize(c.File.Length) + (c.ResText.Length > 0 ? "   ·   " + c.ResText : "") + (c.Codec.Length > 0 ? " " + c.Codec.ToUpperInvariant() : "")
                          + (c.App.Length > 0 ? "   ·   " + c.App : "");
            if (!same || !keepState)
            {
                if (trim.Strip != null) { trim.Strip.Dispose(); trim.Strip = null; }
                if (trim.Wave != null) { trim.Wave.Dispose(); trim.Wave = null; }
                trim.Reset(c.Duration > 0 ? c.Duration : 1);
                ClipInfo want = c;
                ClipMedia.EnsureStrip(c, delegate { if (!IsDisposed) BeginInvoke((Action)delegate { if (edClip == want && trim.Strip == null) { trim.Strip = ClipMedia.Load(ClipMedia.StripPath(want.File)); trim.StripN = ClipMedia.StripFrames(want); trim.Invalidate(); } }); });
                ClipMedia.EnsureWave(c, delegate { if (!IsDisposed) BeginInvoke((Action)delegate { if (edClip == want && trim.Wave == null) { trim.Wave = ClipMedia.Load(ClipMedia.WavePath(want.File)); trim.Invalidate(); } }); });
            }
            UpdateSelLabel();
            UpdateFavButton();
            if (!editor.Visible)
            {
                editor.Visible = true;
                grid.Height = editor.Top - grid.Top - D(12);
                LayoutTiles(grid.Offset);
            }
        }

        void CloseEditor()
        {
            edClip = null;
            if (selected != null) selected.Selected = false;
            selected = null;
            if (trim.Strip != null) { trim.Strip.Dispose(); trim.Strip = null; }
            if (trim.Wave != null) { trim.Wave.Dispose(); trim.Wave = null; }
            if (!editor.Visible) return;
            editor.Visible = false;
            grid.Height = pages[0].Height - grid.Top;
            LayoutTiles(Math.Min(grid.Offset, Math.Max(0, grid.ContentHeight - grid.Height)));
            grid.Invalidate(true);
        }

        void UpdateFavButton()
        {
            bool on = edClip != null && ClipMedia.IsFavorite(edClip.File);
            favBtn.Glyph = on ? Theme.IcStarOn : Theme.IcStar;
            favBtn.GlyphColor = on ? Theme.Warn : Color.Empty;
            favBtn.Invalidate();
        }

        void UpdateSelLabel()
        {
            double len = trim.Out - trim.In;
            bool whole = trim.In <= 0.05 && trim.Out >= trim.Duration - 0.05;
            edSel.Text = ClipInfo.FormatPrecise(trim.In) + "  –  " + ClipInfo.FormatPrecise(trim.Out) + "    " + len.ToString("0.0", CultureInfo.InvariantCulture) + " s";
            edSel.ForeColor = whole ? Theme.Sub : Theme.Text;
            if (cutBtn != null) cutBtn.Enabled = !whole;
            if (cutBtn != null) cutBtn.Invalidate();
        }

        // Lossless cut (stream copy). The start snaps to the keyframe before it (at most 2 s earlier).
        void ExportTrim()
        {
            if (edClip == null || app.Ffmpeg == null) return;
            ClipInfo c = edClip;
            double a = trim.In, b = trim.Out;
            if (a <= 0.05 && b >= trim.Duration - 0.05) { app.ShowToast("Escolha um trecho", "Arraste as alças da faixa para marcar o início e o fim", false); return; }
            string dir = c.File.DirectoryName;
            string baseName = c.Name + "_corte";
            string dst = Path.Combine(dir, baseName + ".mp4");
            for (int n = 2; File.Exists(dst); n++) dst = Path.Combine(dir, baseName + n + ".mp4");
            string args = "-hide_banner -loglevel error -y -ss " + a.ToString("0.000", CultureInfo.InvariantCulture) + " -to " + b.ToString("0.000", CultureInfo.InvariantCulture)
                        + " -i \"" + c.File.FullName + "\" -map 0 -c copy -avoid_negative_ts make_zero " + (c.Codec == "hevc" ? "-tag:v hvc1 " : "") + "-movflags +faststart \"" + dst + "\"";
            cutBtn.Enabled = false; cutBtn.Text = "Cortando…"; cutBtn.Invalidate();
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                try { ClipMedia.Run(app.Ffmpeg, args); ok = File.Exists(dst) && new FileInfo(dst).Length > 0; } catch { }
                if (IsDisposed) return;
                BeginInvoke((Action)delegate
                {
                    cutBtn.Text = "Cortar e exportar"; cutBtn.Enabled = true; cutBtn.Invalidate();
                    if (!ok) { app.ShowToast("Falha ao cortar", c.File.Name, true); return; }
                    app.ShowToast("Corte salvo, sem perder qualidade", Path.GetFileName(dst) + "  ·  início no quadro-chave mais próximo", false);
                    edClip = null;
                    selected = null;
                    LoadClips();
                    ClipTile t = tiles.FirstOrDefault(x => string.Equals(x.Clip.File.FullName, dst, StringComparison.OrdinalIgnoreCase));
                    if (t != null) Select(t, false);
                });
            });
        }

        bool renaming;

        void CommitRename()
        {
            if (renaming || edClip == null) return;
            string want = nameField.Box.Text.Trim();
            foreach (char ch in Path.GetInvalidFileNameChars()) want = want.Replace(ch.ToString(), "");
            if (want.Length == 0 || want == edClip.Name) { nameField.Box.Text = edClip.Name; return; }
            renaming = true;
            try
            {
                FileInfo old = edClip.File;
                string dst = Path.Combine(old.DirectoryName, want + old.Extension);
                if (File.Exists(dst)) { app.ShowToast("Já existe um clipe com esse nome", want, true); nameField.Box.Text = edClip.Name; return; }
                try
                {
                    File.Move(old.FullName, dst);
                    ClipMedia.RenameCache(old, want);
                    edClip = null;
                    LoadClips();
                    ClipTile t = tiles.FirstOrDefault(x => string.Equals(x.Clip.File.FullName, dst, StringComparison.OrdinalIgnoreCase));
                    if (t != null) Select(t, false);
                }
                catch (Exception e) { app.ShowToast("Não consegui renomear", e.Message, true); nameField.Box.Text = edClip != null ? edClip.Name : ""; }
            }
            finally { renaming = false; }
        }

        // ------------------------------------------------------------ Status

        void BuildStatus(Surface p)
        {
            Header(p, "Status", "Captura e compressão na placa de vídeo. O jogo praticamente não sente.");
            int W = p.Width - D(56);
            Card status = new Card { Bounds = new Rectangle(D(28), D(84), W, D(150)) };
            p.Controls.Add(status);
            dot = new RecDot { Bounds = new Rectangle(D(16), D(30), D(56), D(56)) };
            status.Controls.Add(dot);
            stTitle = Lbl(status, "Gravando", Theme.F(16f, FontStyle.Bold), Theme.Text, new Rectangle(D(80), D(24), D(330), D(34)));
            stDetail = Lbl(status, "", Theme.F(9f), Theme.Sub, new Rectangle(D(82), D(60), W - D(400), D(48)), ContentAlignment.TopLeft);
            saveBtn = new GButton { Primary = true, Text = "Salvar clipe", Glyph = Theme.IcSave, Bounds = new Rectangle(W - D(290), D(24), D(270), D(52)) };
            saveBtn.Click += delegate { app.SaveClip(); };
            status.Controls.Add(saveBtn);
            pauseBtn = new GButton { Text = "Pausar", Glyph = Theme.IcPause, Bounds = new Rectangle(W - D(290), D(88), D(131), D(38)) };
            pauseBtn.Click += delegate { app.TogglePause(); RefreshStats(); };
            status.Controls.Add(pauseBtn);
            GButton folder = new GButton { Text = "Pasta", Glyph = Theme.IcFolder, Bounds = new Rectangle(W - D(151), D(88), D(131), D(38)) };
            folder.Click += delegate { app.OpenClips(); };
            status.Controls.Add(folder);

            string[] titles = { "Buffer", "Memória", "Processador", "Qualidade" };
            int cw = (W - D(36)) / 4;
            for (int i = 0; i < 4; i++)
            {
                Card c = new Card { Title = titles[i], Bounds = new Rectangle(D(28) + i * (cw + D(12)), D(248), cw, D(108)) };
                p.Controls.Add(c);
                statVal[i] = new NumLabel { Text = "-", Font = Theme.F(16f, FontStyle.Bold), ForeColor = Theme.Text, Bounds = new Rectangle(D(18), D(36), cw - D(28), D(34)) };
                c.Controls.Add(statVal[i]);
                statSub[i] = Lbl(c, "", Theme.F(8.5f), Theme.Sub, new Rectangle(D(18), D(72), cw - D(30), D(22)));
            }

            Card last = new Card { Title = "Último clipe", Bounds = new Rectangle(D(28), D(370), W, D(104)) };
            p.Controls.Add(last);
            lastName = Lbl(last, "", Theme.F(10.5f, FontStyle.Bold), Theme.Text, new Rectangle(D(18), D(40), W - D(430), D(46)));
            GButton open = new GButton { Text = "Assistir", Glyph = Theme.IcPlay, Bounds = new Rectangle(W - D(404), D(46), D(120), D(38)) };
            open.Click += delegate { string f = LastClip(); if (f != null) Play(f); };
            GButton show = new GButton { Text = "Mostrar", Glyph = Theme.IcFolder, Bounds = new Rectangle(W - D(276), D(46), D(120), D(38)) };
            show.Click += delegate { string f = LastClip(); if (f != null) Process.Start("explorer.exe", "/select,\"" + f + "\""); };
            GButton copy = new GButton { Text = "Copiar", Glyph = Theme.IcCopy, Bounds = new Rectangle(W - D(148), D(46), D(128), D(38)) };
            copy.Click += delegate { string f = LastClip(); if (f != null) ClipMedia.CopyToClipboard(f); };
            last.Controls.Add(open); last.Controls.Add(show); last.Controls.Add(copy);

            Lbl(p, "\"Copiar\" coloca o arquivo na área de transferência: é só colar (Ctrl+V) no Discord ou no WhatsApp Web.",
                Theme.F(8.5f), Theme.Dim, new Rectangle(D(30), D(486), W, D(22)));
        }

        string LastClip()
        {
            string f = app.Rec != null ? app.Rec.LastClip : null;
            if (f != null && File.Exists(f)) return f;
            try
            {
                FileInfo fi = new DirectoryInfo(app.Cfg.ResolvedClipsDir()).GetFiles("*.mp4").OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault();
                return fi != null ? fi.FullName : null;
            }
            catch { return null; }
        }

        long lastCpu; DateTime lastCpuAt; int lastPid;

        void RefreshStats()
        {
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            Recorder r = app.Rec;
            bool rec = r != null && r.IsRunning;
            bool waiting = r != null && r.WaitingForWindow;
            string res = r != null && r.Target != null && !waiting ? ResName(r.CaptureW, r.CaptureH) + " " + r.Fps + "fps" : "";
            string source = waiting ? "aguardando " + app.Cfg.Window : r != null && r.Window != null ? r.Window.Exe + " detectado" : r != null && r.Target != null ? "tela " + r.Target.Number : "";
            if (app.Paused) pill.Set(Theme.Dim, 1, Brand.Name, "Buffer pausado", "Atalho: " + app.HotkeyText);
            else if (waiting) pill.Set(Theme.Warn, 1, Brand.Name, "Em espera", source, "Atalho: " + app.HotkeyText);
            else if (rec && r.Recording) pill.Set(Theme.Danger, 1, Brand.Name, "Gravando " + RecTime(r), res, FormatSize(r.RecBytes), app.RecordHotkeyText + " para parar");
            else if (rec) pill.Set(Theme.Good, 1, Brand.Name, "Buffer ativo", source, res, "Atalho: " + app.HotkeyText);
            else pill.Set(Theme.Warn, 1, Brand.Name, "Iniciando…", "Atalho: " + app.HotkeyText);
            if (bufferT.Checked == app.Paused) bufferT.Checked = !app.Paused;
            if (sideSave.Hint != app.HotkeyText) { sideSave.Hint = app.HotkeyText; sideSave.Invalidate(); }
            UpdateRecButton();

            if (page == 4) RefreshStorageBuffer();
            if (page != 1) return;
            dot.Recording = rec;
            dot.Waiting = waiting;
            stTitle.Text = app.Paused ? "Pausado" : rec ? "Gravando" : waiting ? "Aguardando app" : "Iniciando…";
            pauseBtn.Text = app.Paused ? "Retomar" : "Pausar";
            pauseBtn.Glyph = app.Paused ? Theme.IcPlay : Theme.IcPause;
            pauseBtn.Invalidate();
            saveBtn.Hint = app.HotkeyText;
            if (waiting)
                stDetail.Text = "Aguardando " + app.Cfg.Window + " abrir.\nComeça a gravar sozinho quando a janela aparecer.";
            else if (r != null && r.Target != null)
                stDetail.Text = r.CaptureW + "×" + r.CaptureH + "  ·  " + r.Fps + " fps  ·  " + (app.Cfg.H264 ? "H.264" : "HEVC") + " " + (r.Using444 ? "4:4:4" : "4:2:0") + (app.Cfg.TenBit && !app.Cfg.H264 ? " 10-bit" : "")
                              + "  ·  " + r.Encoder + "\n" + r.EncAdapterName.Trim() + "  ·  " + (r.Window != null ? "janela " + r.Window.Exe + (r.CropMode ? " (recorte da tela " + r.Target.Number + ")" : " (captura de janela, máx. 60 fps)") : "monitor " + r.Target.Number);

            long bytes = 0; double secs = 0;
            if (r != null) r.BufferStats(out bytes, out secs);
            statVal[0].Text = Math.Min(secs, app.Cfg.ClipSeconds).ToString("0") + " / " + app.Cfg.ClipSeconds + " s";
            statSub[0].Text = (bytes / 1048576.0).ToString("0") + " MB em disco";
            long ram = Process.GetCurrentProcess().PrivateMemorySize64;
            double cpu = 0;
            int pid = r != null ? r.FfmpegPid : 0;
            if (pid != 0)
            {
                try
                {
                    using (Process fp = Process.GetProcessById(pid))
                    {
                        ram += fp.PrivateMemorySize64;
                        long t = fp.TotalProcessorTime.Ticks;
                        if (pid == lastPid && lastCpuAt != DateTime.MinValue)
                            cpu = (t - lastCpu) / (double)(DateTime.UtcNow - lastCpuAt).Ticks / Environment.ProcessorCount * 100;
                        lastCpu = t; lastCpuAt = DateTime.UtcNow; lastPid = pid;
                    }
                }
                catch { }
            }
            statVal[1].Text = (ram / 1048576.0).ToString("0") + " MB";
            statSub[1].Text = "app + encoder (inclui GPU)";
            statVal[2].Text = cpu.ToString("0.0", CultureInfo.InvariantCulture) + " %";
            statSub[2].Text = "captura e encode na GPU";
            statVal[3].Text = "QP " + app.Cfg.Qp;
            statSub[3].Text = QualityName(app.Cfg.Qp);
            string lc = LastClip();
            lastName.Text = lc != null ? Path.GetFileName(lc) : "Nenhum clipe ainda. Aperte " + app.HotkeyText + " durante o jogo.";
        }

        static string ResName(int w, int h)
        {
            return h == 2160 ? "4K" : h + "p";
        }

        static string QualityName(int qp)
        {
            if (qp <= 10) return "Praticamente sem perdas";
            if (qp <= 14) return "Ultra: idêntico à tela";
            if (qp <= 17) return "Visualmente idêntico";
            if (qp <= 21) return "Muito alta";
            if (qp <= 25) return "Alta, arquivos leves";
            return "Econômica";
        }

        // ------------------------------------------------------------ Storage

        NumLabel stoClips, stoBuffer, stoFree;
        Label stoClipsSub, stoBufferSub, stoFreeSub, stoPath;
        Surface stoApps;
        List<Tuple<string, int, long>> stoAppRows = new List<Tuple<string, int, long>>();

        void BuildStorage(Surface p)
        {
            Header(p, "Armazenamento", "Onde ficam os clipes e quanto espaço eles ocupam.");
            int W = p.Width - D(56), cw = (W - D(24)) / 3;
            string[] titles = { "Clipes", "Buffer", "Espaço livre" };
            NumLabel[] vals = new NumLabel[3];
            Label[] subs = new Label[3];
            for (int i = 0; i < 3; i++)
            {
                Card c = new Card { Title = titles[i], Bounds = new Rectangle(D(28) + i * (cw + D(12)), D(84), cw, D(108)) };
                p.Controls.Add(c);
                vals[i] = new NumLabel { Text = "-", Font = Theme.F(16f, FontStyle.Bold), ForeColor = Theme.Text, Bounds = new Rectangle(D(18), D(36), cw - D(28), D(34)) };
                c.Controls.Add(vals[i]);
                subs[i] = Lbl(c, "", Theme.F(8.5f), Theme.Sub, new Rectangle(D(18), D(72), cw - D(30), D(22)));
            }
            stoClips = vals[0]; stoBuffer = vals[1]; stoFree = vals[2];
            stoClipsSub = subs[0]; stoBufferSub = subs[1]; stoFreeSub = subs[2];

            Card apps = new Card { Title = "Por jogo", Bounds = new Rectangle(D(28), D(206), W, D(196)) };
            p.Controls.Add(apps);
            stoApps = apps;
            stoApps.Paint += PaintStorageApps;

            Card folder = new Card { Title = "Pasta dos clipes", Bounds = new Rectangle(D(28), D(416), W, D(100)) };
            p.Controls.Add(folder);
            stoPath = Lbl(folder, "", Theme.F(9f), Theme.Text, new Rectangle(D(18), D(44), W - D(470), D(40)));
            int bx = W - D(18);
            Func<string, string, int, GButton> add = (text, glyph, w) =>
            {
                bx -= w;
                GButton b = new GButton { Text = text, Glyph = glyph, Bounds = new Rectangle(bx, D(44), w, D(38)) };
                folder.Controls.Add(b);
                bx -= D(8);
                return b;
            };
            GButton clean = add("Limpar prévias", Theme.IcRefresh, D(150));
            clean.Click += delegate { ClearPreviews(); };
            GButton change = add("Mudar", Theme.IcSettings, D(104));
            change.Click += delegate { Nav(5); };
            GButton open = add("Abrir", Theme.IcFolder, D(100));
            open.Click += delegate { app.OpenClips(); };
            Lbl(p, "As prévias (capas, tiras e ondas) são refeitas sozinhas quando você abre a biblioteca. O buffer nunca passa da duração do clipe.",
                Theme.F(8.5f), Theme.Dim, new Rectangle(D(30), D(528), W, D(22)));
        }

        void LoadStorage()
        {
            string dir = app.Cfg.ResolvedClipsDir();
            stoPath.Text = dir;
            FileInfo[] files = new FileInfo[0];
            try { DirectoryInfo di = new DirectoryInfo(dir); if (di.Exists) files = di.GetFiles("*.mp4"); } catch { }
            long total = files.Sum(f => f.Length);
            stoClips.Text = FormatSize(total);
            stoClipsSub.Text = files.Length + (files.Length == 1 ? " clipe" : " clipes") + (files.Length > 0 ? "  ·  média " + FormatSize(total / files.Length) : "");
            try
            {
                DriveInfo d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir)));
                stoFree.Text = FormatSize(d.AvailableFreeSpace);
                stoFreeSub.Text = "de " + FormatSize(d.TotalSize) + " no disco " + d.Name.TrimEnd(Path.DirectorySeparatorChar);
            }
            catch { stoFree.Text = "-"; stoFreeSub.Text = ""; }
            stoAppRows = files.Select(ClipInfo.From)
                .GroupBy(c => c.App.Length > 0 ? c.App : "Tela inteira", StringComparer.OrdinalIgnoreCase)
                .Select(g => Tuple.Create(g.Key, g.Count(), g.Sum(c => c.File.Length)))
                .OrderByDescending(t => t.Item3).Take(5).ToList();
            stoApps.Invalidate();
            RefreshStorageBuffer();
        }

        void RefreshStorageBuffer()
        {
            long bytes = 0; double secs = 0;
            if (app.Rec != null) app.Rec.BufferStats(out bytes, out secs);
            stoBuffer.Text = FormatSize(bytes);
            stoBufferSub.Text = Math.Min(secs, app.Cfg.ClipSeconds).ToString("0") + " de " + app.Cfg.ClipSeconds + " s guardados agora";
        }

        void PaintStorageApps(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            int ox = D(18), oy = D(44), areaW = stoApps.Width - D(36);
            if (stoAppRows.Count == 0)
            {
                Theme.TextLeft(g, "Nenhum clipe salvo ainda.", Theme.F(9f), Theme.Sub, new Rectangle(ox, oy, areaW, D(28)));
                return;
            }
            long max = Math.Max(1, stoAppRows.Max(r => r.Item3));
            int rowH = D(28), nameW = D(170), sizeW = D(170), barX = ox + nameW + D(12), barW = areaW - nameW - sizeW - D(36);
            for (int i = 0; i < stoAppRows.Count; i++)
            {
                var r = stoAppRows[i];
                int y = oy + i * rowH;
                Theme.TextLeft(g, r.Item1, Theme.F(9f, FontStyle.Bold), Theme.Text, new Rectangle(ox, y, nameW, rowH));
                RectangleF track = new RectangleF(barX, y + rowH / 2 - D(3), barW, D(6));
                Theme.FillRound(g, track, D(3), Color.FromArgb(16, 255, 255, 255));
                RectangleF fill = new RectangleF(barX, track.Y, Math.Max(D(6), barW * (float)(r.Item3 / (double)max)), D(6));
                Theme.FillRound(g, fill, D(3), Theme.Alpha(Theme.Accent, 210));
                Theme.DrawNum(g, FormatSize(r.Item3) + "  ·  " + r.Item2 + (r.Item2 == 1 ? " clipe" : " clipes"), Theme.F(9f), Theme.Sub, new Rectangle(ox + areaW - sizeW, y, sizeW, rowH), 1);
            }
        }
        void ClearPreviews()
        {
            int n = 0;
            try
            {
                DirectoryInfo th = new DirectoryInfo(Path.Combine(app.Cfg.ResolvedClipsDir(), ".thumbs"));
                if (th.Exists)
                    foreach (FileInfo f in th.GetFiles())
                        if (!f.Name.Equals("favoritos.txt", StringComparison.OrdinalIgnoreCase)) { try { f.Delete(); n++; } catch { } }
            }
            catch { }
            app.ShowToast("Prévias limpas", n + " arquivos de cache apagados. Serão refeitos quando precisar.", false);
            LoadStorage();
        }

        // ------------------------------------------------------------ Capture settings

        void BuildCapture(Surface p)
        {
            Header(p, "Configurações", "Espelham o clipador.ini e valem na hora. Mudanças de vídeo reiniciam a gravação (o buffer recomeça).");
            int colW = (p.Width - D(56) - D(16)) / 2;
            Card video = new Card { Title = "Vídeo", Bounds = new Rectangle(D(28), D(84), colW, D(446)) };
            Card clip = new Card { Title = "Clipe", Bounds = new Rectangle(D(28) + colW + D(16), D(84), colW, D(446)) };
            p.Controls.Add(video); p.Controls.Add(clip);
            int cx = D(18), cw = colW - D(36);

            int y = D(44);
            Lbl(video, "O que gravar", Theme.F(9.5f, FontStyle.Bold), Theme.Text, new Rectangle(cx, y, cw, D(22)));
            monBtn = new GButton { Text = "", Bounds = new Rectangle(cx, y + D(26), cw, D(36)) };
            monBtn.Click += delegate { MonitorMenu(); };
            video.Controls.Add(monBtn);
            y += D(80);
            Lbl(video, "Quadros por segundo", Theme.F(9.5f, FontStyle.Bold), Theme.Text, new Rectangle(cx, y, cw, D(22)));
            fpsSeg = new Segmented { Items = new[] { "Auto", "60", "120", "144", "165", "240" }, Bounds = new Rectangle(cx, y + D(26), cw, D(34)) };
            video.Controls.Add(fpsSeg);
            y += D(80);
            Lbl(video, "Qualidade", Theme.F(9.5f, FontStyle.Bold), Theme.Text, new Rectangle(cx, y, D(90), D(22)));
            qLabel = Lbl(video, "", Theme.F(9f), Theme.Sub, new Rectangle(cx + D(96), y, cw - D(96), D(22)), ContentAlignment.MiddleRight);
            qSlider = new Slider { Min = 0, Max = 20, Bounds = new Rectangle(cx - D(6), y + D(26), cw + D(12), D(30)) };
            qSlider.Changed += delegate { UpdateQLabel(); CaptureChanged(); };
            fpsSeg.Changed += CaptureChanged;
            video.Controls.Add(qSlider);
            y += D(80);
            Lbl(video, "Cor", Theme.F(9.5f, FontStyle.Bold), Theme.Text, new Rectangle(cx, y, D(60), D(22)));
            Lbl(video, "4:4:4 = cor completa  ·  10-bit = máxima fidelidade", Theme.F(8.5f), Theme.Dim, new Rectangle(cx + D(50), y, cw - D(50), D(22)), ContentAlignment.MiddleRight);
            chromaSeg = new Segmented { Items = new[] { "4:4:4", "4:4:4 10-bit", "4:2:0" }, Bounds = new Rectangle(cx, y + D(26), cw, D(34)) };
            video.Controls.Add(chromaSeg);
            chromaSeg.Changed += CaptureChanged;
            y += D(80);
            Lbl(video, "Codec", Theme.F(9.5f, FontStyle.Bold), Theme.Text, new Rectangle(cx, y, cw, D(22)));
            codecSeg = new Segmented { Items = new[] { "HEVC  máxima qualidade", "H.264  abre em tudo" }, Bounds = new Rectangle(cx, y + D(26), cw, D(34)) };
            video.Controls.Add(codecSeg);
            codecSeg.Changed += CaptureChanged;

            y = D(44);
            Lbl(clip, "Duração do clipe", Theme.F(9.5f, FontStyle.Bold), Theme.Text, new Rectangle(cx, y, cw / 2, D(22)));
            durLabel = Lbl(clip, "", Theme.F(9f), Theme.Sub, new Rectangle(cx + cw / 2, y, cw / 2, D(22)), ContentAlignment.MiddleRight);
            durSlider = new Slider { Min = 10, Max = 300, Step = 5, Bounds = new Rectangle(cx - D(6), y + D(26), cw + D(12), D(30)) };
            durSlider.Changed += delegate { durLabel.Text = FormatDur(durSlider.Value); CaptureChanged(); };
            clip.Controls.Add(durSlider);
            y += D(80);
            int half = (cw - D(12)) / 2;
            Lbl(clip, "Tecla do clipe", Theme.F(9.5f, FontStyle.Bold), Theme.Text, new Rectangle(cx, y, half, D(22)));
            Lbl(clip, "Tecla de gravar", Theme.F(9.5f, FontStyle.Bold), Theme.Text, new Rectangle(cx + half + D(12), y, half, D(22)));
            hk = new HotkeyBox { Bounds = new Rectangle(cx, y + D(26), half, D(36)) };
            hkRec = new HotkeyBox { Bounds = new Rectangle(cx + half + D(12), y + D(26), half, D(36)) };
            clip.Controls.Add(hkRec);
            hkRec.Changed += delegate
            {
                if (loadingCapture || string.IsNullOrEmpty(hkRec.Value)) return;
                app.Cfg.SetValue("record_hotkey", hkRec.Value);
                app.ApplyRecordHotkey(hkRec.Value);
                UpdateRecButton();
                ShowApplied("Tecla " + app.RecordHotkeyText + " grava a tela");
            };
            clip.Controls.Add(hk);
            hk.Changed += delegate
            {
                if (loadingCapture || string.IsNullOrEmpty(hk.Value)) return;
                app.Cfg.SetValue("hotkey", hk.Value);
                app.ApplyHotkey(hk.Value);
                sideSave.Hint = app.HotkeyText; sideSave.Invalidate();
                ShowApplied("Tecla " + app.HotkeyText + " ativa");
            };
            y += D(80);
            ToggleRow(clip, ref y, cx, cw, "Som do PC", "Grava o áudio que está tocando", out audioT);
            ToggleRow(clip, ref y, cx, cw, "Cursor do Windows", "Às vezes aparece com fundo branco", out mouseT);
            audioT.Changed += CaptureChanged;
            mouseT.Changed += CaptureChanged;
            Lbl(clip, "Pasta dos clipes", Theme.F(9.5f, FontStyle.Bold), Theme.Text, new Rectangle(cx, y, cw, D(22)));
            dirLabel = Lbl(clip, "", Theme.F(8.5f), Theme.Sub, new Rectangle(cx, y + D(24), cw - D(120), D(36)));
            GButton pick = new GButton { Text = "Escolher", Glyph = Theme.IcFolder, Bounds = new Rectangle(cx + cw - D(112), y + D(24), D(112), D(36)) };
            pick.Click += delegate
            {
                using (FolderBrowserDialog fb = new FolderBrowserDialog { SelectedPath = clipsDirValue, Description = "Pasta onde os clipes serão salvos" })
                    if (fb.ShowDialog(this) == DialogResult.OK)
                    {
                        clipsDirValue = fb.SelectedPath; dirLabel.Text = clipsDirValue;
                        string def = new Config().ResolvedClipsDir();
                        string v = string.Equals(clipsDirValue, def, StringComparison.OrdinalIgnoreCase) ? "" : clipsDirValue;
                        app.Cfg.SetValue("clips_dir", v);
                        app.Cfg.ClipsDir = v;
                        ShowApplied("Novos clipes vão para essa pasta");
                    }
            };
            clip.Controls.Add(pick);

            applyNote = Lbl(p, "", Theme.F(9f, FontStyle.Bold), Theme.Sub, new Rectangle(p.Width - D(28) - D(360), D(18), D(360), D(30)), ContentAlignment.MiddleRight);
            applyTimer.Tick += delegate { applyTimer.Stop(); ApplyCapture(); };
            Lbl(p, "4:4:4 + HEVC deixam o vídeo idêntico à tela (texto e HUD nítidos). 10-bit melhora vermelhos e azuis saturados. Use H.264 para apps que não abrem HEVC.",
                Theme.F(8.5f), Theme.Dim, new Rectangle(D(30), D(546), p.Width - D(58), D(48)), ContentAlignment.MiddleLeft);
        }

        void ToggleRow(Control c, ref int y, int cx, int cw, string title, string sub, out Toggle t)
        {
            Lbl(c, title, Theme.F(9.5f, FontStyle.Bold), Theme.Text, new Rectangle(cx, y, cw - D(60), D(22)));
            Lbl(c, sub, Theme.F(8.5f), Theme.Sub, new Rectangle(cx, y + D(22), cw - D(60), D(20)));
            t = new Toggle { Location = new Point(cx + cw - D(46), y + D(6)) };
            c.Controls.Add(t);
            y += D(62);
        }

        static string FormatDur(int s) { return s < 60 ? s + " s" : (s / 60) + " min" + (s % 60 != 0 ? " " + (s % 60) + " s" : ""); }

        void UpdateQLabel()
        {
            int qp = 28 - qSlider.Value;
            qLabel.Text = "QP " + qp + "  ·  " + QualityName(qp);
        }

        void LoadCaptureValues()
        {
            loadingCapture = true;
            Config c = app.Cfg;
            monValue = c.Monitor;
            winValue = c.Window;
            OutputInfo cur = Display.Pick(Display.Enumerate(), c.Monitor);
            monBtn.Text = !string.IsNullOrEmpty(winValue) ? WindowLabel(WindowFinder.Find(winValue), winValue) : cur != null ? "Tela " + cur.ToString() : "Tela principal";
            monBtn.Invalidate();
            int fi = Array.IndexOf(FpsValues, c.Fps);
            fpsSeg.SetSilently(fi < 0 ? 0 : fi);
            qSlider.Value = 28 - Math.Max(8, Math.Min(28, c.Qp));
            UpdateQLabel();
            chromaSeg.SetSilently(!c.Chroma444 ? 2 : c.TenBit ? 1 : 0);
            codecSeg.SetSilently(c.H264 ? 1 : 0);
            durSlider.Value = c.ClipSeconds;
            durLabel.Text = FormatDur(c.ClipSeconds);
            hk.Value = c.Hotkey; hk.Invalidate();
            hkRec.Value = c.RecordHotkey; hkRec.Invalidate();
            audioT.SetSilently(c.Audio);
            mouseT.SetSilently(c.DrawMouse);
            clipsDirValue = c.ResolvedClipsDir();
            dirLabel.Text = clipsDirValue;
            loadingCapture = false;
        }

        // Every capture option applies itself: the ini is written right away, the recorder restarts once
        // the changes settle (a slider drag or several clicks become one restart).
        void CaptureChanged()
        {
            if (loadingCapture) return;
            applyNote.Text = "Aplicando…";
            applyNote.ForeColor = Theme.Sub;
            applyTimer.Stop();
            applyTimer.Start();
        }

        void ShowApplied(string text)
        {
            applyNote.Text = text;
            applyNote.ForeColor = Theme.Good;
        }

        static string WindowLabel(WindowInfo w, string exe)
        {
            if (w == null) return "Janela: " + exe + "  (aguardando abrir)";
            string t = w.Title.Length > 30 ? w.Title.Substring(0, 29) + "…" : w.Title;
            return "Janela: " + t + "  (" + exe + ")";
        }

        void MonitorMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = true, Font = Theme.F(9.5f) };
            m.Items.Add(new ToolStripMenuItem("TELA INTEIRA") { Enabled = false });
            foreach (OutputInfo o in Display.Enumerate())
            {
                OutputInfo cur = o;
                ToolStripMenuItem it = new ToolStripMenuItem(o.ToString()) { Checked = string.IsNullOrEmpty(winValue) && monBtn.Text == "Tela " + o.ToString() };
                it.Click += delegate { winValue = ""; monValue = cur.Number.ToString(); monBtn.Text = "Tela " + cur.ToString(); monBtn.Invalidate(); CaptureChanged(); };
                m.Items.Add(it);
            }
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem("SÓ A JANELA DE UM APP  ·  até 144 fps") { Enabled = false });
            bool listed = false;
            foreach (WindowInfo w in WindowFinder.List())
            {
                WindowInfo cw = w;
                bool sel = string.Equals(winValue, w.Exe, StringComparison.OrdinalIgnoreCase);
                listed |= sel;
                ToolStripMenuItem it = new ToolStripMenuItem(w.ToString()) { Checked = sel };
                it.Click += delegate { winValue = cw.Exe; monBtn.Text = WindowLabel(cw, cw.Exe); monBtn.Invalidate(); CaptureChanged(); };
                m.Items.Add(it);
            }
            if (!string.IsNullOrEmpty(winValue) && !listed)
                m.Items.Add(new ToolStripMenuItem(winValue + "  (fechado agora: começa a gravar quando abrir)") { Checked = true });
            m.Show(monBtn, new Point(0, monBtn.Height + 2));
        }

        void ApplyCapture()
        {
            Config c = app.Cfg;
            c.SetValue("monitor", monValue ?? "primary");
            c.SetValue("window", winValue ?? "");
            c.SetValue("fps", FpsValues[fpsSeg.SelectedIndex].ToString());
            c.SetValue("qp", (28 - qSlider.Value).ToString());
            c.SetValue("chroma", chromaSeg.SelectedIndex == 2 ? "420" : "444");
            c.SetValue("bits", chromaSeg.SelectedIndex == 1 ? "10" : "8");
            c.SetValue("codec", codecSeg.SelectedIndex == 0 ? "hevc" : "h264");
            c.SetValue("clip_seconds", durSlider.Value.ToString());
            c.SetValue("audio", audioT.Checked ? "1" : "0");
            c.SetValue("draw_mouse", mouseT.Checked ? "1" : "0");
            if (app.Restarting) { applyTimer.Start(); return; } // the previous restart is still stopping: try again shortly
            app.Restart();
            ShowApplied("Aplicado  ·  gravação reiniciada");
        }

        // ------------------------------------------------------------ Appearance

        void BuildAppearance(Surface p)
        {
            Header(p, "Aparência", "Tudo é aplicado na hora.");
            int W = p.Width - D(56);
            Card color = new Card { Title = "Cor de destaque", Bounds = new Rectangle(D(28), D(84), W, D(128)) };
            p.Controls.Add(color);
            for (int i = 0; i < Theme.Presets.Length; i++)
            {
                Swatch s = new Swatch { Col = Theme.Presets[i], Location = new Point(D(12) + i * D(44), D(44)) };
                Swatch cap = s;
                s.Click += delegate { SetAccent(cap.Col); };
                color.Controls.Add(s);
                swatches.Add(s);
            }
            GButton custom = new GButton { Text = "Personalizada", Glyph = Theme.IcPaint, Bounds = new Rectangle(D(18) + Theme.Presets.Length * D(44) + D(12), D(46), D(156), D(36)) };
            custom.Click += delegate
            {
                using (ColorDialog cd = new ColorDialog { Color = Theme.Accent, FullOpen = true })
                    if (cd.ShowDialog(this) == DialogResult.OK) SetAccent(cd.Color);
            };
            color.Controls.Add(custom);
            hexLabel = Lbl(color, "", Theme.F(8.5f), Theme.Dim, new Rectangle(D(18), D(92), D(400), D(22)));

            Card fx = new Card { Title = "Vidro e movimento", Bounds = new Rectangle(D(28), D(226), W, D(320)) };
            p.Controls.Add(fx);
            Lbl(fx, "Reflexos", Theme.F(9.5f, FontStyle.Bold), Theme.Text, new Rectangle(D(18), D(44), D(300), D(22)));
            glowLabel = Lbl(fx, "", Theme.F(9f), Theme.Sub, new Rectangle(W - D(220), D(44), D(200), D(22)), ContentAlignment.MiddleRight);
            Slider glow = new Slider { Min = 0, Max = 100, Step = 5, Value = Theme.GlowLevel, Bounds = new Rectangle(D(12), D(70), W - D(24), D(30)) };
            glowLabel.Text = GlowName(Theme.GlowLevel);
            glow.Changed += delegate
            {
                glowLabel.Text = GlowName(glow.Value);
                Theme.GlowLevel = glow.Value;
                Invalidate(true);
                app.Cfg.SetValue("glow", glow.Value.ToString());
            };
            fx.Controls.Add(glow);
            int y = D(116);
            Toggle glassT, anim, toast;
            ToggleRow(fx, ref y, D(18), W - D(36), "Vidro translúcido", "O fundo da janela mostra seu papel de parede desfocado", out glassT);
            glassT.SetSilently(Theme.GlassOn);
            glassT.Changed += delegate
            {
                Theme.GlassOn = glassT.Checked;
                app.Cfg.SetValue("glass", glassT.Checked ? "1" : "0");
                Recompose();
            };
            ToggleRow(fx, ref y, D(18), W - D(36), "Animações", "Transições curtas nos botões e controles", out anim);
            anim.SetSilently(Theme.Animations);
            anim.Changed += delegate
            {
                Theme.Animations = anim.Checked;
                app.Cfg.SetValue("animations", anim.Checked ? "1" : "0");
            };
            ToggleRow(fx, ref y, D(18), W - D(36), "Aviso flutuante", "Um card discreto no canto da tela quando um clipe é salvo", out toast);
            toast.SetSilently(app.Cfg.Toast);
            toast.Changed += delegate { app.Cfg.Toast = toast.Checked; app.Cfg.SetValue("toast", toast.Checked ? "1" : "0"); };

            GButton demo = new GButton { Text = "Testar aviso", Glyph = Theme.IcCheck, Bounds = new Rectangle(D(28), D(560), D(160), D(38)) };
            demo.Click += delegate { app.ShowToast("Clipe salvo", "60 s  ·  Assim fica o aviso quando você salvar um clipe", false); };
            p.Controls.Add(demo);
            UpdateSwatches();
        }

        static string GlowName(int g)
        {
            if (g == 0) return "Desligados";
            if (g <= 30) return "Sutis (" + g + "%)";
            if (g <= 70) return "Equilibrados (" + g + "%)";
            return "Fortes (" + g + "%)";
        }

        void SetAccent(Color c)
        {
            Theme.Apply(c, Theme.GlowLevel, Theme.Animations);
            app.Cfg.SetValue("accent", Theme.ToHex(c));
            app.Cfg.Accent = Theme.ToHex(c);
            app.RefreshTrayIcon();
        }

        void UpdateSwatches()
        {
            foreach (Swatch s in swatches) { s.Selected = s.Col.ToArgb() == Theme.Accent.ToArgb(); s.Invalidate(); }
            if (hexLabel != null) hexLabel.Text = "Atual: " + Theme.ToHex(Theme.Accent);
        }
    }

    // Close/minimize buttons.
    class GlyphButton : UiControl
    {
        public string Glyph;
        public bool DangerHover;
        public GlyphButton() { Cursor = Cursors.Hand; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            if (hover > 0.01f)
                Theme.FillRound(g, new RectangleF(1, 1, Width - 3, Height - 3), Theme.D(8),
                    DangerHover ? Theme.Alpha(Theme.Danger, (int)(hover * 190)) : Color.FromArgb((int)(hover * 30), 255, 255, 255));
            Theme.TextCenter(g, Glyph, Theme.Icons(9f), Theme.Mix(Theme.Sub, Color.White, hover), ClientRectangle);
        }
    }

    // Recording indicator: a calm green point with a slow ring; amber while waiting for an app.
    class RecDot : UiControl
    {
        bool recording;
        public bool Waiting;
        float t;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 50 };

        public RecDot() { timer.Tick += delegate { t += 0.025f; Invalidate(); }; }

        public bool Recording
        {
            get { return recording; }
            set { if (recording != value) { recording = value; Sync(); Invalidate(); } }
        }

        void Sync()
        {
            bool run = recording && Visible && Theme.Animations;
            if (run && !timer.Enabled) timer.Start();
            if (!run && timer.Enabled) timer.Stop();
        }

        protected override void OnVisibleChanged(EventArgs e) { Sync(); base.OnVisibleChanged(e); }
        protected override void Dispose(bool d) { timer.Dispose(); base.Dispose(d); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            Color c = recording ? Theme.Good : Waiting ? Theme.Warn : Theme.Dim;
            float cx = Width / 2f, cy = Height / 2f;
            float bg = Theme.D(40);
            RectangleF well = new RectangleF(cx - bg / 2, cy - bg / 2, bg, bg);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(20, 255, 255, 255))) g.FillEllipse(b, well);
            using (Pen p = new Pen(Color.FromArgb(34, 255, 255, 255))) g.DrawEllipse(p, well);
            if (recording)
            {
                float k = t % 1f;
                float rr = Theme.D(7) + k * Theme.D(12);
                using (Pen p = new Pen(Theme.Alpha(c, (int)(110 * (1 - k))), Theme.D(1.5f)))
                    g.DrawEllipse(p, cx - rr, cy - rr, rr * 2, rr * 2);
            }
            float d = Theme.D(12);
            using (SolidBrush b = new SolidBrush(c)) g.FillEllipse(b, cx - d / 2, cy - d / 2, d, d);
        }
    }
}
