using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AgyProxyManager
{
    public static class Theme
    {
        public static readonly Color BgWindow = Color.FromArgb(15, 23, 42);        // #0F172A
        public static readonly Color BgCard = Color.FromArgb(30, 41, 59);          // #1E293B
        public static readonly Color BgInput = Color.FromArgb(17, 24, 39);         // #111827
        public static readonly Color BorderSubtle = Color.FromArgb(51, 65, 85);    // #334155

        public static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);  // #F1F5F9
        public static readonly Color TextSecondary = Color.FromArgb(148, 163, 184);// #94A3B8
        public static readonly Color TextMuted = Color.FromArgb(100, 116, 139);    // #64748B

        public static readonly Color AccentBlue = Color.FromArgb(37, 99, 235);     // #2563EB
        public static readonly Color AccentBlueHover = Color.FromArgb(59, 130, 246);
        public static readonly Color AccentGreen = Color.FromArgb(16, 185, 129);   // #10B981
        public static readonly Color AccentGreenBg = Color.FromArgb(6, 78, 59);
        public static readonly Color AccentAmber = Color.FromArgb(245, 158, 11);   // #F59E0B
        public static readonly Color AccentAmberBg = Color.FromArgb(120, 53, 15);
        public static readonly Color AccentRed = Color.FromArgb(220, 38, 38);      // #DC2626
        public static readonly Color AccentRedHover = Color.FromArgb(239, 68, 68);
        public static readonly Color AccentRedBg = Color.FromArgb(127, 29, 29);
        public static readonly Color AccentCyan = Color.FromArgb(14, 165, 233);    // #0EA5E9
        public static readonly Color AccentCyanBg = Color.FromArgb(12, 74, 110);

        public static readonly Color BtnSecondary = Color.FromArgb(51, 65, 85);
        public static readonly Color BtnSecondaryHover = Color.FromArgb(71, 85, 105);

        public static readonly Font FontTitle = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Bold);
        public static readonly Font FontSubtitle = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Regular);
        public static readonly Font FontCardTitle = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Bold);
        public static readonly Font FontCardValue = new Font("Microsoft YaHei UI", 11.0f, FontStyle.Bold);
        public static readonly Font FontBody = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Regular);
        public static readonly Font FontButton = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
        public static readonly Font FontMono = new Font("Consolas", 9.0f, FontStyle.Regular);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        public static void ApplyDarkTitleBar(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;
            try
            {
                int useDark = 1;
                if (DwmSetWindowAttribute(handle, 20, ref useDark, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(handle, 19, ref useDark, sizeof(int));
                }
            }
            catch { }
        }

        public static Icon CreateShieldIcon(Color badgeColor)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                PointF[] shield = new PointF[]
                {
                    new PointF(16f, 2f),
                    new PointF(28f, 6.5f),
                    new PointF(27f, 17.5f),
                    new PointF(16f, 30f),
                    new PointF(5f, 17.5f),
                    new PointF(4f, 6.5f)
                };

                using (SolidBrush fill = new SolidBrush(Color.FromArgb(30, 41, 59)))
                using (Pen border = new Pen(badgeColor, 2.4f))
                {
                    g.FillPolygon(fill, shield);
                    g.DrawPolygon(border, shield);
                }

                using (SolidBrush dot = new SolidBrush(badgeColor))
                {
                    g.FillEllipse(dot, 11f, 11f, 10f, 10f);
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)tmp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }
    }

    public sealed class CardPanel : Panel
    {
        public Color BorderColor { get; set; }
        public int CornerRadius { get; set; }

        public CardPanel()
        {
            BorderColor = Theme.BorderSubtle;
            CornerRadius = 10;
            BackColor = Theme.BgCard;
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color outerBg = Parent != null ? Parent.BackColor : Theme.BgWindow;
            if (outerBg.A < 255) outerBg = Theme.BgWindow;
            e.Graphics.Clear(outerBg);
            if (Width <= 1 || Height <= 1) return;

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = CreateRoundedRect(rect, CornerRadius))
            using (SolidBrush bg = new SolidBrush(BackColor))
            using (Pen pen = new Pen(BorderColor, 1f))
            {
                e.Graphics.FillPath(bg, path);
                e.Graphics.DrawPath(pen, path);
            }
        }

        public static GraphicsPath CreateRoundedRect(Rectangle r, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            if (r.Width <= 0 || r.Height <= 0)
            {
                return path;
            }
            int maxR = Math.Min(r.Width, r.Height) / 2;
            int rad = Math.Min(radius, maxR);
            if (rad <= 0)
            {
                path.AddRectangle(r);
                return path;
            }
            int d = rad * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    public sealed class ModernButton : Button
    {
        public Color NormalColor { get; set; }
        public Color HoverColor { get; set; }
        public int CornerRadius { get; set; }
        private bool _hovering;

        public ModernButton()
        {
            NormalColor = Theme.BtnSecondary;
            HoverColor = Theme.BtnSecondaryHover;
            CornerRadius = 8;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            ForeColor = Theme.TextPrimary;
            Font = Theme.FontButton;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.DoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hovering = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hovering = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color outerBg = Parent != null ? Parent.BackColor : Theme.BgWindow;
            if (outerBg.A < 255) outerBg = Theme.BgWindow;
            e.Graphics.Clear(outerBg);
            if (Width <= 1 || Height <= 1) return;

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            Color fill = !Enabled
                ? Color.FromArgb(45, 55, 72)
                : (_hovering ? HoverColor : NormalColor);
            Color textColor = Enabled ? ForeColor : Theme.TextSecondary;

            using (GraphicsPath path = CardPanel.CreateRoundedRect(rect, CornerRadius))
            using (SolidBrush br = new SolidBrush(fill))
            {
                e.Graphics.FillPath(br, path);
            }

            TextRenderer.DrawText(
                e.Graphics,
                Text,
                Font,
                rect,
                textColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }
}
