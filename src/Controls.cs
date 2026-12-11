using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Clipador
{
    class UiControl : Control
    {
        protected float hover;
        protected bool isHover, isDown;

        public UiControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                   | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Theme.Changed += OnThemeChanged;
        }

        void OnThemeChanged() { if (!IsDisposed) Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            Theme.Changed -= OnThemeChanged;
            base.Dispose(disposing);
        }

        Func<bool> hoverJob;

        protected void AnimateHover()
        {
            if (hoverJob == null)
                hoverJob = delegate
                {
                    if (IsDisposed) return false;
                    bool more = Animator.Approach(ref hover, isHover ? 1f : 0f, 0.25f);
                    Invalidate();
                    return more;
                };
            Animator.Run(hoverJob);
        }

        protected override void OnMouseEnter(EventArgs e) { isHover = true; AnimateHover(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { isHover = false; isDown = false; AnimateHover(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { isDown = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { isDown = false; Invalidate(); base.OnMouseUp(e); }
    }

    // A container that shows the window backdrop under itself, optionally as a pane of glass.
    // Every page, the sidebar, cards and the editor are Surfaces, so transparent children
    // (labels, buttons) always get the right material behind them.
    class Surface : Panel
    {
        public bool Pane;          // draw a glass pane
        public bool Raised;        // a slightly brighter pane (floating panels)
        public float Radius = 14;
        public string Title;
        public bool DividerRight, DividerBottom;

        public Surface()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            Theme.Changed += Inv;
        }

        void Inv() { if (!IsDisposed) Invalidate(); }
        protected override void Dispose(bool d) { Theme.Changed -= Inv; base.Dispose(d); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Glass.PaintUnder(this, g);
            Theme.Hq(g);
            if (Pane)
            {
                RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                if (Raised)
                    using (GraphicsPath p = Theme.Round(r, Theme.D(Radius)))
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(150, 18, 21, 27))) g.FillPath(b, p);
                Theme.GlassPane(g, r, Theme.D(Radius), Raised ? 0.6f : 0f);
            }
            using (Pen p = new Pen(Theme.Line))
            {
                if (DividerRight) g.DrawLine(p, Width - 1, 0, Width - 1, Height);
                if (DividerBottom) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
            }
            if (!string.IsNullOrEmpty(Title))
                Theme.TextLeft(g, Title, Theme.F(9f, FontStyle.Bold), Theme.Sub, new Rectangle(Theme.D(18), Theme.D(12), Width - Theme.D(36), Theme.D(22)));
        }
    }

    // Card = glass pane with an optional title.
    class Card : Surface
    {
        public Card() { Pane = true; }
    }

    class GButton : UiControl
    {
        public bool Primary;
        public string Glyph;
        public string Hint; // keycap on the right (e.g. hotkey)
        public bool Danger;
        public bool Quiet;  // borderless icon-style button
        public Color GlyphColor = Color.Empty; // icon-only buttons: fixed icon color (e.g. a set favorite)

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f);
            float rad = Theme.D(Primary ? 11 : 9);
            Color fg;
            if (!Enabled)
            {
                Theme.FillRound(g, r, rad, Color.FromArgb(10, 255, 255, 255));
                Theme.StrokeRound(g, r, rad, Color.FromArgb(22, 255, 255, 255), 1f);
                fg = Theme.Dim;
            }
            else if (Primary)
            {
                Color a = Theme.Accent;
                Color top = Theme.Mix(a, Color.White, 0.10f + hover * 0.10f);
                Color bot = Theme.Mix(a, Color.Black, isDown ? 0.22f : 0.06f);
                using (GraphicsPath p = Theme.Round(r, rad))
                using (LinearGradientBrush b = new LinearGradientBrush(new PointF(0, r.Top), new PointF(0, r.Bottom), Theme.Alpha(top, 236), Theme.Alpha(bot, 236)))
                    g.FillPath(b, p);
                Theme.StrokeRound(g, r, rad, Color.FromArgb(60 + (int)(hover * 40), 255, 255, 255), 1f);
                Theme.Specular(g, r, rad, 150);
                fg = Theme.OnAccent;
            }
            else if (Quiet)
            {
                if (hover > 0.01f) Theme.FillRound(g, r, rad, Color.FromArgb((int)(hover * 26), 255, 255, 255));
                fg = Theme.Mix(Theme.Sub, Danger ? Theme.Danger : Theme.Text, hover);
            }
            else
            {
                Theme.GlassPane(g, r, rad, hover + (isDown ? -0.6f : 0f));
                fg = Danger ? Theme.Mix(Theme.Danger, Color.White, hover * 0.2f) : Theme.Mix(Theme.Sub, Theme.Text, 0.6f + hover * 0.4f);
            }
            Rectangle tr = Rectangle.Round(r);
            if (isDown) tr.Offset(0, 1);
            Font tf = BtnFont();
            int hintW = 0;
            if (Hint != null)
            {
                Font hf = Theme.F(8f, FontStyle.Bold);
                Size hs = TextRenderer.MeasureText(Hint, hf, Size.Empty, TextFormatFlags.NoPadding);
                hintW = hs.Width + Theme.D(14);
                RectangleF hr = new RectangleF(r.Right - hintW - Theme.D(10), r.Y + (r.Height - Theme.D(20)) / 2, hintW, Theme.D(20));
                Theme.FillRound(g, hr, Theme.D(5), Primary ? Color.FromArgb(34, 0, 0, 0) : Color.FromArgb(22, 255, 255, 255));
                Theme.StrokeRound(g, hr, Theme.D(5), Primary ? Color.FromArgb(40, 0, 0, 0) : Theme.Line, 1f);
                Theme.TextCenter(g, Hint, hf, fg, Rectangle.Round(hr));
                hintW += Theme.D(12);
            }
            if (string.IsNullOrEmpty(Text) && Glyph != null)
            {
                Theme.TextCenter(g, Glyph, Theme.Icons(10.5f), GlyphColor.IsEmpty ? fg : GlyphColor, tr);
                return;
            }
            if (Glyph != null)
            {
                Font gf = Theme.Icons(Primary ? 11f : 9.5f);
                Size gs = TextRenderer.MeasureText(Glyph, gf, Size.Empty, TextFormatFlags.NoPadding);
                Size ts = TextRenderer.MeasureText(Text, tf, Size.Empty, TextFormatFlags.NoPadding);
                int total = gs.Width + Theme.D(8) + ts.Width;
                int x0 = tr.X + (tr.Width - hintW - total) / 2;
                TextRenderer.DrawText(g, Glyph, gf, new Rectangle(x0, tr.Y, gs.Width, tr.Height), fg, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, Text, tf, new Rectangle(x0 + gs.Width + Theme.D(8), tr.Y, ts.Width + 4, tr.Height), fg, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            else Theme.TextCenter(g, Text, tf, fg, new Rectangle(tr.X, tr.Y, tr.Width - hintW, tr.Height));
        }

        Font BtnFont() { return Theme.F(Primary ? 10f : 9f, FontStyle.Bold); }
    }

    class Toggle : UiControl
    {
        bool on;
        float knob;
        public event Action Changed;

        public bool Checked
        {
            get { return on; }
            set
            {
                if (on == value) return;
                on = value;
                Animator.Run(delegate
                {
                    if (IsDisposed) return false;
                    bool more = Animator.Approach(ref knob, on ? 1f : 0f, 0.28f);
                    Invalidate();
                    return more;
                });
            }
        }

        public void SetSilently(bool v) { on = v; knob = v ? 1 : 0; Invalidate(); }

        public Toggle() { Size = new Size(Theme.D(44), Theme.D(26)); Cursor = Cursors.Hand; }

        protected override void OnClick(EventArgs e)
        {
            Checked = !Checked;
            Action h = Changed; if (h != null) h();
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            RectangleF r = new RectangleF(Theme.D(2), Theme.D(3), Width - Theme.D(4) - 1, Height - Theme.D(6) - 1);
            float rad = r.Height / 2;
            Theme.FillRound(g, r, rad, Theme.Mix(Color.FromArgb(40, 255, 255, 255), Theme.Alpha(Theme.Accent, 220), knob));
            Theme.StrokeRound(g, r, rad, Color.FromArgb(30 + (int)(hover * 30), 255, 255, 255), 1f);
            float d = r.Height - Theme.D(6);
            float x = r.X + Theme.D(3) + (r.Width - d - Theme.D(6)) * knob;
            RectangleF kr = new RectangleF(x, r.Y + Theme.D(3), d, d);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(50, 0, 0, 0))) g.FillEllipse(b, kr.X, kr.Y + 1, d, d);
            using (SolidBrush b = new SolidBrush(knob > 0.5f && Theme.OnAccent.R < 100 ? Color.FromArgb(255, 24, 28, 35) : Color.White)) g.FillEllipse(b, kr);
        }
    }

    class Slider : UiControl
    {
        public int Min, Max = 100, Step = 1;
        int val;
        public event Action Changed;

        public int Value
        {
            get { return val; }
            set { int v = Math.Max(Min, Math.Min(Max, value)); if (v != val) { val = v; Invalidate(); } }
        }

        public Slider() { Height = Theme.D(28); Cursor = Cursors.Hand; }

        float Frac { get { return Max == Min ? 0 : (float)(val - Min) / (Max - Min); } }

        void SetFromX(int x)
        {
            float t = (x - Theme.D(10)) / (float)Math.Max(1, Width - Theme.D(20));
            int v = Min + (int)Math.Round(t * (Max - Min) / Step) * Step;
            v = Math.Max(Min, Math.Min(Max, v));
            if (v != val) { val = v; Invalidate(); Action h = Changed; if (h != null) h(); }
        }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); SetFromX(e.X); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (isDown) SetFromX(e.X); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            float cy = Height / 2f;
            float x0 = Theme.D(10), x1 = Width - Theme.D(10);
            float th = Theme.D(4);
            Theme.FillRound(g, new RectangleF(x0, cy - th / 2, x1 - x0, th), th / 2, Color.FromArgb(34, 255, 255, 255));
            float xv = x0 + (x1 - x0) * Frac;
            Theme.FillRound(g, new RectangleF(x0, cy - th / 2, Math.Max(th, xv - x0), th), th / 2, Theme.Alpha(Theme.Accent, 230));
            float k = Theme.D(isDown ? 18 : 16 + hover);
            RectangleF kr = new RectangleF(xv - k / 2, cy - k / 2, k, k);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(60, 0, 0, 0))) g.FillEllipse(b, kr.X, kr.Y + 1.5f, k, k);
            using (SolidBrush b = new SolidBrush(Color.White)) g.FillEllipse(b, kr);
        }
    }

    // Segmented choice: a recessed glass track with a sliding raised pill.
    class Segmented : UiControl
    {
        public string[] Items = new string[0];
        int sel;
        float pos;
        public event Action Changed;

        public int SelectedIndex
        {
            get { return sel; }
            set
            {
                sel = Math.Max(0, Math.Min(Items.Length - 1, value));
                Animator.Run(delegate
                {
                    if (IsDisposed) return false;
                    bool more = Animator.Approach(ref pos, sel, 0.28f);
                    Invalidate();
                    return more;
                });
            }
        }

        public void SetSilently(int i) { sel = i; pos = i; Invalidate(); }

        public Segmented() { Height = Theme.D(34); Cursor = Cursors.Hand; }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (Items.Length == 0) return;
            int i = e.X * Items.Length / Math.Max(1, Width);
            if (i != sel) { SelectedIndex = i; Action h = Changed; if (h != null) h(); }
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            if (Items.Length == 0) return;
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Theme.FillRound(g, r, Theme.D(9), Color.FromArgb(70, 0, 0, 0));
            Theme.StrokeRound(g, r, Theme.D(9), Color.FromArgb(22, 255, 255, 255), 1f);
            float w = (r.Width - Theme.D(6)) / Items.Length;
            RectangleF pill = new RectangleF(r.X + Theme.D(3) + w * pos, r.Y + Theme.D(3), w, r.Height - Theme.D(6));
            Theme.FillRound(g, pill, Theme.D(7), Theme.Mix(Color.FromArgb(40, 255, 255, 255), Theme.Alpha(Theme.Accent, 70), 0.35f));
            Theme.StrokeRound(g, pill, Theme.D(7), Color.FromArgb(46, 255, 255, 255), 1f);
            Theme.Specular(g, pill, Theme.D(7), (int)(90 * Theme.Light));
            for (int i = 0; i < Items.Length; i++)
            {
                Rectangle tr = Rectangle.Round(new RectangleF(r.X + Theme.D(3) + w * i, r.Y, w, r.Height));
                float near = 1f - Math.Min(1f, Math.Abs(pos - i));
                Theme.TextCenter(g, Items[i], Theme.F(8.5f, FontStyle.Bold), Theme.Mix(Theme.Dim, Theme.Text, Math.Max(near, 0.35f)), tr);
            }
        }
    }

    class NavItem : UiControl
    {
        public string Glyph;
        bool selected;
        float sel;

        public bool Selected
        {
            get { return selected; }
            set
            {
                selected = value;
                Animator.Run(delegate
                {
                    if (IsDisposed) return false;
                    bool more = Animator.Approach(ref sel, selected ? 1f : 0f, 0.25f);
                    Invalidate();
                    return more;
                });
            }
        }

        public NavItem() { Height = Theme.D(40); Cursor = Cursors.Hand; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            RectangleF r = new RectangleF(Theme.D(12), Theme.D(2), Width - Theme.D(24), Height - Theme.D(4));
            float a = Math.Max(sel, hover * 0.45f);
            if (a > 0.01f)
            {
                using (GraphicsPath p = Theme.Round(r, Theme.D(9)))
                {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb((int)(30 * a), 255, 255, 255))) g.FillPath(b, p);
                    using (Pen pen = new Pen(Color.FromArgb((int)(36 * a), 255, 255, 255))) g.DrawPath(pen, p);
                }
                Theme.Specular(g, r, Theme.D(9), (int)(70 * sel * Theme.Light));
            }
            Color fg = Theme.Mix(Theme.Sub, Theme.Text, Math.Max(sel, hover));
            TextRenderer.DrawText(g, Glyph, Theme.Icons(11f), new Rectangle(Theme.D(26), 0, Theme.D(22), Height), fg, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            Theme.TextLeft(g, Text, Theme.F(9.5f, selected ? FontStyle.Bold : FontStyle.Regular), fg, new Rectangle(Theme.D(56), 0, Width - Theme.D(60), Height));
        }
    }

    // Text with tabular figures (see Theme.DrawNum): counters, timers and sizes that change in place.
    class NumLabel : UiControl
    {
        public int Align = -1;
        public NumLabel() { SetStyle(ControlStyles.Selectable, false); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void OnForeColorChanged(EventArgs e) { Invalidate(); base.OnForeColorChanged(e); }
        protected override void OnPaint(PaintEventArgs e) { Theme.DrawNum(e.Graphics, Text, Font, ForeColor, ClientRectangle, Align); }
    }

    // Filter chip.
    class Chip : UiControl
    {
        bool selected;
        public string Key;
        public event Action Picked;

        public bool Selected { get { return selected; } set { selected = value; Invalidate(); } }

        public Chip(string text)
        {
            Text = text;
            Cursor = Cursors.Hand;
            Size s = TextRenderer.MeasureText(text, Theme.F(9f), Size.Empty, TextFormatFlags.NoPadding);
            Size = new Size(s.Width + Theme.D(30), Theme.D(30));
        }

        protected override void OnClick(EventArgs e) { Action h = Picked; if (h != null) h(); base.OnClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
            float rad = r.Height / 2;
            if (selected)
            {
                Theme.FillRound(g, r, rad, Theme.Alpha(Theme.Mix(Color.White, Theme.Accent, 0.4f), 225));
                Theme.Specular(g, r, rad, 160);
                Theme.TextCenter(g, Text, Theme.F(9f, FontStyle.Bold), Theme.Hex("#12161C"), Rectangle.Round(r));
            }
            else
            {
                Theme.FillRound(g, r, rad, Color.FromArgb(12 + (int)(hover * 16), 255, 255, 255));
                Theme.StrokeRound(g, r, rad, Color.FromArgb(30 + (int)(hover * 24), 255, 255, 255), 1f);
                Theme.TextCenter(g, Text, Theme.F(9f), Theme.Mix(Theme.Sub, Theme.Text, hover), Rectangle.Round(r));
            }
        }
    }

    // Rounded search field. TextBox cannot be transparent, so the field is a solid, glass-tinted pill.
    class SearchBox : UiControl
    {
        public readonly TextBox Box;
        static readonly Color Fill = Theme.Hex("#1B2028");
        public event Action Changed;

        public SearchBox()
        {
            Box = new TextBox { BorderStyle = BorderStyle.None, BackColor = Fill, ForeColor = Theme.Text, Font = Theme.F(9.5f) };
            Box.TextChanged += delegate { Invalidate(); Action h = Changed; if (h != null) h(); };
            Box.GotFocus += delegate { Invalidate(); };
            Box.LostFocus += delegate { Invalidate(); };
            Controls.Add(Box);
            Box.HandleCreated += delegate { Native.SendMessage(Box.Handle, 0x1501, (IntPtr)1, System.Runtime.InteropServices.Marshal.StringToHGlobalUni("Buscar clipes")); }; // EM_SETCUEBANNER
            Cursor = Cursors.IBeam;
        }

        protected override void OnClick(EventArgs e) { Box.Focus(); base.OnClick(e); }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int h = Box.PreferredHeight;
            Box.SetBounds(Theme.D(34), (Height - h) / 2 + 1, Width - Theme.D(44), h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
            float rad = r.Height / 2;
            Theme.FillRound(g, r, rad, Fill);
            Theme.StrokeRound(g, r, rad, Box.Focused ? Color.FromArgb(90, 255, 255, 255) : Color.FromArgb(34 + (int)(hover * 20), 255, 255, 255), 1f);
            Theme.TextCenter(g, Theme.IcSearch, Theme.Icons(9f), Theme.Dim, new Rectangle(Theme.D(8), 0, Theme.D(24), Height));
        }
    }

    // Center of the title bar: buffer state at a glance.
    class StatusPill : UiControl
    {
        public Color DotColor = Theme.Dim;
        public string[] Parts = new string[0];
        public int Highlight = -1; // index painted in the dot color

        public StatusPill() { Height = Theme.D(32); }

        public void Set(Color dot, int highlight, params string[] parts)
        {
            bool same = DotColor == dot && Highlight == highlight && parts.Length == Parts.Length;
            if (same) for (int i = 0; i < parts.Length; i++) if (parts[i] != Parts[i]) { same = false; break; }
            if (same) return;
            DotColor = dot; Highlight = highlight; Parts = parts;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            Font f = Theme.F(9f);
            string sep = "  •  ";
            int sepW = TextRenderer.MeasureText(sep, f, Size.Empty, TextFormatFlags.NoPadding).Width;
            int total = Theme.D(22);
            int[] ws = new int[Parts.Length];
            for (int i = 0; i < Parts.Length; i++)
            {
                ws[i] = TextRenderer.MeasureText(Parts[i], i == Highlight ? Theme.F(9f, FontStyle.Bold) : f, Size.Empty, TextFormatFlags.NoPadding).Width;
                total += ws[i] + (i > 0 ? sepW : 0);
            }
            int pw = Math.Min(Width - 2, total + Theme.D(28));
            RectangleF r = new RectangleF((Width - pw) / 2f + 0.5f, 0.5f, pw - 1, Height - 2);
            float rad = r.Height / 2;
            Theme.FillRound(g, r, rad, Color.FromArgb(70, 0, 0, 0));
            Theme.GlassPane(g, r, rad, 0f);
            float x = r.X + Theme.D(14);
            float dd = Theme.D(8);
            using (SolidBrush b = new SolidBrush(Theme.Alpha(DotColor, 60))) g.FillEllipse(b, x - 2, Height / 2f - dd / 2 - 2, dd + 4, dd + 4);
            using (SolidBrush b = new SolidBrush(DotColor)) g.FillEllipse(b, x, Height / 2f - dd / 2 - 1, dd, dd);
            x += dd + Theme.D(10);
            for (int i = 0; i < Parts.Length; i++)
            {
                if (i > 0)
                {
                    TextRenderer.DrawText(g, sep, f, new Rectangle((int)x, 0, sepW, Height - 1), Theme.Dim, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    x += sepW;
                }
                bool hi = i == Highlight;
                TextRenderer.DrawText(g, Parts[i], hi ? Theme.F(9f, FontStyle.Bold) : f, new Rectangle((int)x, 0, ws[i] + 2, Height - 1),
                    hi ? DotColor : (i == 0 ? Theme.Text : Theme.Sub), TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                x += ws[i];
            }
        }
    }

    // Vertical list/grid without the Win32 scrollbar: children are positioned by Layout, the
    // wheel moves an offset, and a thin glass scrollbar is drawn in the right gutter.
    class ScrollArea : Surface
    {
        public int Offset;
        public int ContentHeight;
        public Action<int> Relayout; // called with the current offset
        bool dragging; int dragY0, dragOff0;

        public int Gutter { get { return Theme.D(12); } }

        public ScrollArea() { SetStyle(ControlStyles.Selectable, true); }

        int MaxOffset { get { return Math.Max(0, ContentHeight - Height); } }

        public void ScrollTo(int off)
        {
            off = Math.Max(0, Math.Min(MaxOffset, off));
            if (off == Offset) return;
            Offset = off;
            SuspendLayout();
            if (Relayout != null) Relayout(Offset);
            ResumeLayout(false);
            Invalidate(true);
            Update();
        }

        public void HandleWheel(int delta) { ScrollTo(Offset - delta * Theme.D(90) / 120); }

        protected override void OnMouseWheel(MouseEventArgs e) { HandleWheel(e.Delta); base.OnMouseWheel(e); }

        Rectangle ThumbRect()
        {
            if (ContentHeight <= Height) return Rectangle.Empty;
            int track = Height - Theme.D(8);
            int th = Math.Max(Theme.D(40), track * Height / ContentHeight);
            int y = Theme.D(4) + (int)((track - th) * (Offset / (float)Math.Max(1, MaxOffset)));
            return new Rectangle(Width - Theme.D(8), y, Theme.D(4), th);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.X >= Width - Gutter && ContentHeight > Height)
            {
                Rectangle t = ThumbRect();
                if (!t.Contains(e.X, Math.Max(t.Y, Math.Min(t.Bottom - 1, e.Y))) || e.Y < t.Y || e.Y > t.Bottom)
                    ScrollTo(Offset + (e.Y < t.Y ? -Height : Height) * 9 / 10);
                dragging = true; dragY0 = e.Y; dragOff0 = Offset;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging)
            {
                int track = Height - Theme.D(8) - ThumbRect().Height;
                ScrollTo(dragOff0 + (int)((e.Y - dragY0) * MaxOffset / (float)Math.Max(1, track)));
            }
        }

        protected override void OnMouseUp(MouseEventArgs e) { dragging = false; base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Rectangle t = ThumbRect();
            if (t.IsEmpty) return;
            Graphics g = e.Graphics;
            Theme.Hq(g);
            Theme.FillRound(g, t, t.Width / 2f, Color.FromArgb(70, 255, 255, 255));
        }
    }

    class Swatch : UiControl
    {
        public Color Col;
        public bool Selected;
        public Swatch() { Size = new Size(Theme.D(40), Theme.D(40)); Cursor = Cursors.Hand; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            float d = Theme.D(24) + hover * Theme.D(2);
            RectangleF r = new RectangleF((Width - d) / 2, (Height - d) / 2, d, d);
            using (SolidBrush b = new SolidBrush(Col)) g.FillEllipse(b, r);
            using (Pen p = new Pen(Color.FromArgb(60, 255, 255, 255), 1f)) g.DrawEllipse(p, r);
            if (Selected)
                using (Pen p = new Pen(Color.FromArgb(220, 255, 255, 255), Theme.D(1.6f))) g.DrawEllipse(p, RectangleF.Inflate(r, Theme.D(4), Theme.D(4)));
        }
    }

    // Click, then press the key combination.
    class HotkeyBox : UiControl
    {
        public string Value = "F8";
        bool listening;
        public event Action Changed;

        public HotkeyBox() { Size = new Size(Theme.D(170), Theme.D(34)); Cursor = Cursors.Hand; TabStop = true; }

        protected override void OnClick(EventArgs e) { listening = true; Focus(); Invalidate(); base.OnClick(e); }
        protected override void OnLostFocus(EventArgs e) { listening = false; Invalidate(); base.OnLostFocus(e); }
        protected override bool IsInputKey(Keys k) { return true; }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (!listening) return;
            Keys k = e.KeyCode;
            if (k == Keys.ControlKey || k == Keys.ShiftKey || k == Keys.Menu || k == Keys.LWin || k == Keys.RWin) return;
            if (k == Keys.Escape) { listening = false; Invalidate(); return; }
            Value = (e.Control ? "Ctrl+" : "") + (e.Alt ? "Alt+" : "") + (e.Shift ? "Shift+" : "") + k.ToString();
            listening = false;
            e.Handled = true; e.SuppressKeyPress = true;
            Invalidate();
            Action h = Changed; if (h != null) h();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Theme.FillRound(g, r, Theme.D(9), Color.FromArgb(70, 0, 0, 0));
            Theme.StrokeRound(g, r, Theme.D(9), listening ? Theme.Alpha(Theme.Accent, 200) : Color.FromArgb(28 + (int)(hover * 30), 255, 255, 255), 1f);
            Theme.TextCenter(g, listening ? "Pressione a tecla…" : Value, Theme.F(9.5f, FontStyle.Bold), listening ? Theme.Accent : Theme.Text, Rectangle.Round(r));
        }
    }

    // Dark menu renderer for context menus.
    class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Dim;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.Sub;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            Rectangle r = e.ImageRectangle;
            using (SolidBrush b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, r.X + r.Width / 2 - 3, r.Y + r.Height / 2 - 3, 7, 7);
        }

        class DarkColors : ProfessionalColorTable
        {
            static readonly Color Menu = Theme.Hex("#1A1E25");
            static readonly Color Sel = Theme.Hex("#2A303A");
            public override Color MenuItemSelected { get { return Sel; } }
            public override Color MenuItemSelectedGradientBegin { get { return Sel; } }
            public override Color MenuItemSelectedGradientEnd { get { return Sel; } }
            public override Color MenuItemBorder { get { return Sel; } }
            public override Color MenuBorder { get { return Theme.LineSolid; } }
            public override Color ToolStripDropDownBackground { get { return Menu; } }
            public override Color ImageMarginGradientBegin { get { return Menu; } }
            public override Color ImageMarginGradientMiddle { get { return Menu; } }
            public override Color ImageMarginGradientEnd { get { return Menu; } }
            public override Color SeparatorDark { get { return Theme.LineSolid; } }
            public override Color SeparatorLight { get { return Menu; } }
            public override Color CheckBackground { get { return Menu; } }
            public override Color CheckSelectedBackground { get { return Menu; } }
            public override Color CheckPressedBackground { get { return Menu; } }
        }
    }
}
