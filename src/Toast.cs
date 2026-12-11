using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Clipador
{
    // Small floating "clip saved" card in the top-right corner. Per-pixel alpha layered window
    // (real soft glow, rounded edges), never takes focus, click-through, fades in/out.
    class Toast : Form
    {
        [StructLayout(LayoutKind.Sequential)] struct PT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct SZ { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte op, flags, alpha, format; }

        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref PT dst, ref SZ size, IntPtr hdcSrc, ref PT src, int key, ref BLEND blend, int flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);

        Bitmap frame;
        readonly Timer timer = new Timer();
        int phase; // 0 in, 1 hold, 2 out
        float alpha;
        DateTime holdUntil;
        float slide;

        public Toast()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            timer.Interval = 16;
            timer.Tick += Tick;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80000 | 0x8 | 0x80 | 0x08000000 | 0x20; // LAYERED | TOPMOST | TOOLWINDOW | NOACTIVATE | TRANSPARENT
                return cp;
            }
        }

        public void Pop(string title, string sub, bool error)
        {
            Render(title, sub, error);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - frame.Width - Theme.D(8), wa.Top + Theme.D(8));
            Size = frame.Size;
            if (!Visible) { alpha = 0; slide = 1; Show(); }
            phase = 0;
            holdUntil = DateTime.UtcNow.AddMilliseconds(error ? 4500 : 2600);
            Push();
            timer.Start();
        }

        void Tick(object s, EventArgs e)
        {
            if (phase == 0)
            {
                alpha = Math.Min(1f, alpha + 0.12f);
                slide = Math.Max(0f, slide - 0.12f);
                if (alpha >= 1f && slide <= 0f) phase = 1;
            }
            else if (phase == 1)
            {
                if (DateTime.UtcNow >= holdUntil) phase = 2;
                else return; // nothing to redraw while holding
            }
            else
            {
                alpha = Math.Max(0f, alpha - 0.06f);
                if (alpha <= 0f)
                {
                    timer.Stop();
                    Hide();
                    if (frame != null) { frame.Dispose(); frame = null; }
                    return;
                }
            }
            Push();
        }

        void Render(string title, string sub, bool error)
        {
            int m = Theme.D(22); // glow margin
            int w = Theme.D(340), h = Theme.D(74);
            if (frame != null) frame.Dispose();
            frame = new Bitmap(w + m * 2, h + m * 2, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(frame))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                RectangleF r = new RectangleF(m, m, w, h);
                float rad = Theme.D(16);
                // soft neutral shadow, slightly offset down (light comes from above)
                for (int i = m; i >= 1; i -= Math.Max(1, Theme.D(2)))
                {
                    int a = (int)(Math.Pow(1f - (float)i / m, 2.4) * 60);
                    RectangleF sr = RectangleF.Inflate(r, i * 0.8f, i * 0.8f);
                    sr.Offset(0, Theme.D(4));
                    using (GraphicsPath p = Theme.Round(sr, rad + i))
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(a, 0, 0, 0)))
                        g.FillPath(b, p);
                }
                using (GraphicsPath p = Theme.Round(r, rad))
                {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(238, 24, 28, 35))) g.FillPath(b, p);
                    using (LinearGradientBrush lb = new LinearGradientBrush(new PointF(0, r.Top), new PointF(0, r.Bottom), Color.FromArgb(22, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)))
                        g.FillPath(lb, p);
                    using (Pen pen = new Pen(Color.FromArgb(40, 255, 255, 255), 1f)) g.DrawPath(pen, p);
                }
                Theme.Specular(g, r, rad, 120);
                float d = Theme.D(34);
                RectangleF ic = new RectangleF(r.X + Theme.D(18), r.Y + (h - d) / 2, d, d);
                Color mark = error ? Theme.Danger : Theme.Good;
                using (SolidBrush b = new SolidBrush(Theme.Alpha(mark, 40))) g.FillEllipse(b, ic);
                using (Pen pen = new Pen(Theme.Alpha(mark, 120), 1f)) g.DrawEllipse(pen, ic);
                using (SolidBrush b = new SolidBrush(mark))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(error ? Theme.IcWarn : Theme.IcCheck, Theme.Icons(12f), b, ic, sf);
                float tx = ic.Right + Theme.D(14);
                using (SolidBrush b = new SolidBrush(Theme.Text))
                    g.DrawString(title, Theme.F(11.5f, FontStyle.Bold), b, new RectangleF(tx, r.Y + Theme.D(14), r.Right - tx - Theme.D(12), Theme.D(24)));
                using (SolidBrush b = new SolidBrush(Theme.Sub))
                using (StringFormat sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    g.DrawString(sub, Theme.F(9f), b, new RectangleF(tx, r.Y + Theme.D(40), r.Right - tx - Theme.D(14), Theme.D(20)), sf);
            }
        }

        void Push()
        {
            if (frame == null || !IsHandleCreated) return;
            IntPtr screen = GetDC(IntPtr.Zero);
            IntPtr mem = CreateCompatibleDC(screen);
            IntPtr hbmp = frame.GetHbitmap(Color.FromArgb(0));
            IntPtr old = SelectObject(mem, hbmp);
            try
            {
                float ease = 1f - (float)Math.Pow(1f - (1f - slide), 3);
                PT dst = new PT { x = Left + (int)(Theme.D(24) * (1f - ease)), y = Top };
                SZ size = new SZ { cx = frame.Width, cy = frame.Height };
                PT src = new PT();
                BLEND bl = new BLEND { op = 0, flags = 0, alpha = (byte)(255 * alpha), format = 1 };
                UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref bl, 2);
            }
            finally
            {
                SelectObject(mem, old);
                DeleteObject(hbmp);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }
    }
}
