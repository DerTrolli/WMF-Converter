// Windows 11 ("Fluent") look for the WinForms window: rounded cards, rounded buttons with the Windows 11
// accent blue, a Windows 11 style slider and a thin progress bar, the Windows 11 font and a title bar in the
// window color. Everything falls back gracefully on Windows 10 (square title bar, Segoe UI font).

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WmfConverter
{
    public static class Fluent
    {
        public static readonly Color Page = Color.FromArgb(243, 243, 243);      // window background
        public static readonly Color CardBack = Color.White;
        public static readonly Color CardBorder = Color.FromArgb(229, 229, 229);
        public static readonly Color Accent = Color.FromArgb(0, 95, 184);        // Windows 11 default accent
        public static readonly Color AccentHover = Color.FromArgb(25, 110, 191);
        public static readonly Color AccentPressed = Color.FromArgb(0, 78, 152);
        public static readonly Color Text = Color.FromArgb(26, 26, 26);
        public static readonly Color TextSecondary = Color.FromArgb(96, 96, 96);
        public static readonly Color Disabled = Color.FromArgb(160, 160, 160);
        public static readonly Color ControlBorder = Color.FromArgb(208, 208, 208);
        public static readonly Color ControlBorderBottom = Color.FromArgb(180, 180, 180);
        public static readonly Color ControlHover = Color.FromArgb(246, 246, 246);
        public static readonly Color ControlPressed = Color.FromArgb(238, 238, 238);

        // "Segoe UI Variable Text" is the Windows 11 UI font; Windows 10 has only Segoe UI.
        public static string FontName(bool display)
        {
            string want = display ? "Segoe UI Variable Display Semib" : "Segoe UI Variable Text";
            foreach (FontFamily f in FontFamily.Families) if (f.Name == want) return want;
            return display ? "Segoe UI Semibold" : "Segoe UI";
        }

        public static GraphicsPath Rounded(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Max(1f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        // Windows 11: rounded window corners and a title bar in the window background color.
        public static void StyleTitleBar(Form f)
        {
            try
            {
                int round = 2;                                                      // DWMWCP_ROUND
                DwmSetWindowAttribute(f.Handle, 33, ref round, 4);                  // DWMWA_WINDOW_CORNER_PREFERENCE
                int caption = Page.R | (Page.G << 8) | (Page.B << 16);              // COLORREF
                DwmSetWindowAttribute(f.Handle, 35, ref caption, 4);                // DWMWA_CAPTION_COLOR
                int border = CardBorder.R | (CardBorder.G << 8) | (CardBorder.B << 16);
                DwmSetWindowAttribute(f.Handle, 34, ref border, 4);                 // DWMWA_BORDER_COLOR
            }
            catch (Exception) { }   // older Windows: keep the normal title bar
        }
    }

    // White card with rounded corners and a title: the Windows 11 replacement for the old framed GroupBox.
    public class Card : Panel
    {
        readonly string title; readonly Font titleFont; readonly int pad, radius, titleHeight;
        Image badge, badgeScaled;

        // small picture at the right end of the title line (the company logo on the settings card)
        public Image Badge
        {
            get { return badge; }
            set { badge = value; if (badgeScaled != null) { badgeScaled.Dispose(); badgeScaled = null; } Invalidate(); }
        }

        public Card(string title, Font titleFont, int pad, int titleHeight)
        {
            this.title = title; this.titleFont = titleFont; this.pad = pad; this.titleHeight = titleHeight;
            radius = Math.Max(4, pad * 2 / 3);
            BackColor = Fluent.CardBack;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            Padding = new Padding(pad, string.IsNullOrEmpty(title) ? pad : titleHeight + pad / 2, pad, pad);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // corners show the window background, the card itself is white with a light border
            Color outside = Parent != null ? Parent.BackColor : Fluent.Page;
            e.Graphics.Clear(outside);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Fluent.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), radius))
            using (SolidBrush b = new SolidBrush(BackColor))
            using (Pen border = new Pen(Fluent.CardBorder))
            {
                e.Graphics.FillPath(b, p);
                e.Graphics.DrawPath(border, p);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!string.IsNullOrEmpty(title))
                TextRenderer.DrawText(e.Graphics, title, titleFont, new Point(pad - 2, pad - 3), Fluent.Text,
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            if (badge != null && !string.IsNullOrEmpty(title))
            {
                int h = Math.Max(8, titleHeight - pad / 3);
                int w = (int)Math.Round((double)badge.Width * h / badge.Height);
                int titleW = TextRenderer.MeasureText(title, titleFont).Width;
                if (Width - 2 * pad - titleW - pad >= w)   // only when it fits next to the title
                {
                    if (badgeScaled == null || badgeScaled.Height != h)
                    {
                        if (badgeScaled != null) badgeScaled.Dispose();
                        badgeScaled = new Bitmap(w, h);
                        using (Graphics g = Graphics.FromImage(badgeScaled))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawImage(badge, new Rectangle(0, 0, w, h));
                        }
                    }
                    e.Graphics.DrawImageUnscaled(badgeScaled, Width - pad - w + pad / 3, Math.Max(2, pad / 2 - 2));
                }
            }
        }
    }

    // Rounded Windows 11 button. Primary = filled with the accent blue (the main action).
    public class FluentButton : Button
    {
        bool primary, hover, pressed;

        public FluentButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
        }

        public bool Primary { get { return primary; } set { primary = value; Invalidate(); } }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Fluent.Page);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF r = new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f);
            float radius = Math.Max(3f, Font.Height / 4f);
            Color fill, text;
            if (primary)
            {
                fill = !Enabled ? Color.FromArgb(200, 200, 200) : pressed ? Fluent.AccentPressed : hover ? Fluent.AccentHover : Fluent.Accent;
                text = Color.White;
            }
            else
            {
                fill = !Enabled ? Color.FromArgb(250, 250, 250) : pressed ? Fluent.ControlPressed : hover ? Fluent.ControlHover : Color.White;
                text = Enabled ? Fluent.Text : Fluent.Disabled;
            }
            using (GraphicsPath p = Fluent.Rounded(r, radius))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                if (!primary)
                {
                    // Windows 11 buttons have a slightly darker bottom edge
                    using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2),
                        Fluent.ControlBorder, Enabled ? Fluent.ControlBorderBottom : Fluent.ControlBorder, 90f))
                    using (Pen pen = new Pen(lb)) g.DrawPath(pen, p);
                }
            }
            if (Focused && ShowFocusCues)
                using (GraphicsPath fp = Fluent.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), radius + 1))
                using (Pen fpen = new Pen(Fluent.Text, 1.5f)) g.DrawPath(fpen, fp);
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    // Windows 11 slider: thin rounded track, accent-colored part up to the value, round thumb with a white ring.
    public class FluentSlider : Control
    {
        int min = 0, max = 100, val = 50;
        bool dragging, hover;
        public int SmallChange = 1, LargeChange = 10, TickFrequency = 0;   // TickFrequency kept for compatibility
        public event EventHandler ValueChanged;

        public FluentSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
        }

        public int Minimum { get { return min; } set { min = value; if (max < min) max = min; Value = val; Invalidate(); } }
        public int Maximum { get { return max; } set { max = value; if (min > max) min = max; Value = val; Invalidate(); } }
        public int Value
        {
            get { return val; }
            set
            {
                int v = Math.Max(min, Math.Min(max, value));
                if (v == val) return;
                val = v;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        int ThumbRadius { get { return Math.Max(6, Height / 3); } }
        float Track0 { get { return ThumbRadius + 1; } }
        float Track1 { get { return Width - ThumbRadius - 2; } }

        float XOf(int v) { return max == min ? Track0 : Track0 + (Track1 - Track0) * (v - min) / (float)(max - min); }

        void SetFromX(int x)
        {
            if (Track1 <= Track0) return;
            float t = (x - Track0) / (Track1 - Track0);
            Value = (int)Math.Round(min + Math.Max(0, Math.Min(1, t)) * (max - min));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (!Enabled || e.Button != MouseButtons.Left) return;
            Focus(); dragging = true; Capture = true; SetFromX(e.X); base.OnMouseDown(e);
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (dragging) SetFromX(e.X); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { dragging = false; Capture = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override bool IsInputKey(Keys k)
        {
            Keys key = k & Keys.KeyCode;
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Left: case Keys.Down: Value -= SmallChange; break;
                case Keys.Right: case Keys.Up: Value += SmallChange; break;
                case Keys.PageDown: Value -= LargeChange; break;
                case Keys.PageUp: Value += LargeChange; break;
                case Keys.Home: Value = min; break;
                case Keys.End: Value = max; break;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Fluent.CardBack);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cy = Height / 2f, th = Math.Max(4f, Height / 8f), x = XOf(val);
            Color accent = Enabled ? Fluent.Accent : Fluent.Disabled;
            using (GraphicsPath p = Fluent.Rounded(new RectangleF(Track0, cy - th / 2, Track1 - Track0, th), th / 2))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(Enabled ? 140 : 200, 140, 140, 140))) g.FillPath(b, p);
            if (x > Track0)
                using (GraphicsPath p = Fluent.Rounded(new RectangleF(Track0, cy - th / 2, x - Track0, th), th / 2))
                using (SolidBrush b = new SolidBrush(accent)) g.FillPath(b, p);
            float R = ThumbRadius;
            using (SolidBrush white = new SolidBrush(Color.White))
            using (Pen ring = new Pen(Color.FromArgb(215, 215, 215)))
            {
                g.FillEllipse(white, x - R, cy - R, 2 * R, 2 * R);
                g.DrawEllipse(ring, x - R, cy - R, 2 * R, 2 * R);
            }
            float inner = R * (dragging ? 0.45f : hover ? 0.65f : 0.55f);
            using (SolidBrush b = new SolidBrush(accent)) g.FillEllipse(b, x - inner, cy - inner, 2 * inner, 2 * inner);
            if (Focused && ShowFocusCues)
                using (Pen fp = new Pen(Fluent.Text, 1.5f)) g.DrawEllipse(fp, x - R - 2, cy - R - 2, 2 * R + 4, 2 * R + 4);
        }
    }

    // Thin Windows 11 progress bar.
    public class FluentProgress : Control
    {
        int min = 0, max = 100, val = 0;

        public FluentProgress()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public int Minimum { get { return min; } set { min = value; Invalidate(); } }
        public int Maximum { get { return max; } set { max = value; Invalidate(); } }
        public int Value { get { return val; } set { val = Math.Max(min, Math.Min(max, value)); Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Fluent.Page);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float th = Math.Max(3f, Height / 8f), cy = Height / 2f;
            RectangleF track = new RectangleF(1, cy - th / 2, Width - 2, th);
            using (GraphicsPath p = Fluent.Rounded(track, th / 2))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(205, 205, 205))) g.FillPath(b, p);
            if (max > min && val > min)
            {
                float w = track.Width * (val - min) / (float)(max - min);
                using (GraphicsPath p = Fluent.Rounded(new RectangleF(track.X, track.Y, Math.Max(th, w), th), th / 2))
                using (SolidBrush b = new SolidBrush(Fluent.Accent)) g.FillPath(b, p);
            }
        }
    }
}
