using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AgyProxyManager
{
    internal static class NativeUi
    {
        public const int EM_GETLINECOUNT = 0x00BA;
        public const int EM_GETFIRSTVISIBLELINE = 0x00CE;
        public const int EM_LINESCROLL = 0x00B6;

        [DllImport("uxtheme.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        public static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(Point pt);

        public static void ApplyDarkExplorerTheme(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;
            try
            {
                SetWindowTheme(handle, "DarkMode_Explorer", null);
            }
            catch { }
        }
    }

    public sealed class ModernSelect : Control
    {
        private readonly List<string> _items = new List<string>();
        private int _selectedIndex = -1;
        private bool _hovering;
        private bool _dropdownOpen;
        private DateTime _lastClosedUtc = DateTime.MinValue;
        private ToolStripDropDown _dropDown;
        private ListBox _listBox;
        private int _hoverIndex = -1;

        public event EventHandler SelectedIndexChanged;

        public int CornerRadius { get; set; }

        public ModernSelect()
        {
            CornerRadius = 8;
            BackColor = Theme.BgInput;
            ForeColor = Theme.TextPrimary;
            Font = Theme.FontBody;
            Cursor = Cursors.Hand;
            Height = 32;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.DoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        }

        public int ItemCount
        {
            get { return _items.Count; }
        }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                int next = (value >= 0 && value < _items.Count) ? value : -1;
                if (next != _selectedIndex)
                {
                    _selectedIndex = next;
                    Invalidate();
                    OnSelectedIndexChanged();
                }
            }
        }

        public string SelectedItem
        {
            get
            {
                if (_selectedIndex >= 0 && _selectedIndex < _items.Count)
                    return _items[_selectedIndex];
                return null;
            }
        }

        public void SetItems(IEnumerable<string> items, string preferredSelection)
        {
            string prev = !string.IsNullOrEmpty(preferredSelection) ? preferredSelection : SelectedItem;
            _items.Clear();
            if (items != null)
            {
                foreach (string item in items)
                {
                    if (item != null) _items.Add(item);
                }
            }

            int nextIdx = -1;
            if (!string.IsNullOrEmpty(prev))
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    if (string.Equals(_items[i], prev, StringComparison.Ordinal))
                    {
                        nextIdx = i;
                        break;
                    }
                }
            }
            if (nextIdx < 0 && _items.Count > 0)
            {
                nextIdx = 0;
            }

            bool changed = (nextIdx != _selectedIndex);
            _selectedIndex = nextIdx;
            Invalidate();
            if (changed) OnSelectedIndexChanged();
        }

        private void OnSelectedIndexChanged()
        {
            EventHandler h = SelectedIndexChanged;
            if (h != null) h(this, EventArgs.Empty);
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

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Enabled || _items.Count == 0) return;
            Focus();
            if (_dropdownOpen)
            {
                CloseDropDown();
            }
            else
            {
                if ((DateTime.UtcNow - _lastClosedUtc).TotalMilliseconds < 180) return;
                OpenDropDown();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_items.Count == 0) return;
            if (e.KeyCode == Keys.Down)
            {
                SelectedIndex = Math.Min(_items.Count - 1, _selectedIndex + 1);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Up)
            {
                SelectedIndex = Math.Max(0, _selectedIndex - 1);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                OpenDropDown();
                e.Handled = true;
            }
        }

        private void OpenDropDown()
        {
            CloseDropDown();
            if (_items.Count == 0) return;

            _hoverIndex = _selectedIndex;
            _listBox = new ListBox();
            _listBox.BorderStyle = BorderStyle.None;
            _listBox.BackColor = Theme.BgInput;
            _listBox.ForeColor = Theme.TextPrimary;
            _listBox.Font = Font;
            _listBox.DrawMode = DrawMode.OwnerDrawFixed;
            _listBox.ItemHeight = Math.Max(28, Font.Height + 10);
            _listBox.IntegralHeight = false;
            _listBox.HorizontalScrollbar = false;

            for (int i = 0; i < _items.Count; i++)
            {
                _listBox.Items.Add(_items[i]);
            }
            if (_selectedIndex >= 0 && _selectedIndex < _listBox.Items.Count)
            {
                _listBox.SelectedIndex = _selectedIndex;
            }

            _listBox.HandleCreated += delegate(object s, EventArgs e)
            {
                NativeUi.ApplyDarkExplorerTheme(_listBox.Handle);
            };
            _listBox.DrawItem += OnListDrawItem;
            _listBox.SelectedIndexChanged += delegate(object s, EventArgs e)
            {
                _hoverIndex = -1;
                if (_listBox != null) _listBox.Invalidate();
            };
            _listBox.MouseMove += delegate(object s, MouseEventArgs e)
            {
                int idx = _listBox.IndexFromPoint(e.Location);
                if (idx != _hoverIndex)
                {
                    _hoverIndex = idx;
                    _listBox.Invalidate();
                }
            };
            _listBox.MouseClick += delegate(object s, MouseEventArgs e)
            {
                int idx = _listBox.IndexFromPoint(e.Location);
                if (idx >= 0 && idx < _items.Count)
                {
                    SelectedIndex = idx;
                    CloseDropDown();
                }
            };
            _listBox.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    if (_listBox.SelectedIndex >= 0) SelectedIndex = _listBox.SelectedIndex;
                    CloseDropDown();
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    CloseDropDown();
                    e.Handled = true;
                }
            };

            int visibleCount = Math.Min(_items.Count, 10);
            int dropWidth = Math.Max(Width, 120);
            int dropHeight = visibleCount * _listBox.ItemHeight + 4;
            _listBox.Size = new Size(dropWidth - 2, dropHeight);

            ToolStripControlHost host = new ToolStripControlHost(_listBox);
            host.AutoSize = false;
            host.Margin = Padding.Empty;
            host.Padding = Padding.Empty;
            host.Size = _listBox.Size;

            ToolStripDropDown dd = new ToolStripDropDown();
            dd.Padding = new Padding(1);
            dd.BackColor = Theme.BorderSubtle;
            dd.DropShadowEnabled = true;
            dd.Items.Add(host);
            dd.Closed += delegate(object s, ToolStripDropDownClosedEventArgs e)
            {
                _dropdownOpen = false;
                _lastClosedUtc = DateTime.UtcNow;
                if (_dropDown == dd)
                {
                    _dropDown = null;
                    _listBox = null;
                }
                Invalidate();
                if (IsHandleCreated && !IsDisposed)
                {
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate()
                        {
                            try { dd.Dispose(); } catch { }
                        });
                    }
                    catch { }
                }
            };
            _dropDown = dd;

            _dropdownOpen = true;
            Invalidate();

            Point showOffset = new Point(0, Height + 2);
            try
            {
                Rectangle workArea = Screen.FromControl(this).WorkingArea;
                Point screenBelow = PointToScreen(showOffset);
                if (screenBelow.Y + dropHeight + 4 > workArea.Bottom)
                {
                    Point screenAbove = PointToScreen(new Point(0, -dropHeight - 4));
                    if (screenAbove.Y >= workArea.Top)
                    {
                        showOffset = new Point(0, -dropHeight - 4);
                    }
                }
            }
            catch { }

            _dropDown.Show(this, showOffset);
            if (_listBox != null) _listBox.Focus();
        }

        private void CloseDropDown()
        {
            ToolStripDropDown dd = _dropDown;
            _dropDown = null;
            _listBox = null;
            _dropdownOpen = false;
            if (dd != null)
            {
                try
                {
                    if (dd.Visible) dd.Close();
                    else dd.Dispose();
                }
                catch { }
            }
        }

        private void OnListDrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _items.Count) return;
            bool isFocused = (_listBox != null) ? (e.Index == _listBox.SelectedIndex) : (e.Index == _selectedIndex);
            bool isHovered = (e.Index == _hoverIndex);

            Color bg = isFocused ? Theme.AccentBlue : (isHovered ? Theme.BgCard : Theme.BgInput);
            Color fg = Theme.TextPrimary;

            using (SolidBrush br = new SolidBrush(bg))
            {
                e.Graphics.FillRectangle(br, e.Bounds);
            }

            Rectangle textRect = new Rectangle(e.Bounds.X + 10, e.Bounds.Y, Math.Max(10, e.Bounds.Width - 16), e.Bounds.Height);
            TextRenderer.DrawText(
                e.Graphics,
                _items[e.Index],
                Font,
                textRect,
                fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color outerBg = Parent != null ? Parent.BackColor : Theme.BgCard;
            if (outerBg.A < 255) outerBg = Theme.BgCard;
            e.Graphics.Clear(outerBg);
            if (Width <= 1 || Height <= 1) return;

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            Color border = _dropdownOpen
                ? Theme.AccentBlueHover
                : (_hovering ? Color.FromArgb(100, 116, 139) : Theme.BorderSubtle);
            Color fill = Enabled ? Theme.BgInput : Color.FromArgb(24, 32, 48);

            using (GraphicsPath path = CardPanel.CreateRoundedRect(rect, CornerRadius))
            using (SolidBrush bg = new SolidBrush(fill))
            using (Pen pen = new Pen(border, 1f))
            {
                e.Graphics.FillPath(bg, path);
                e.Graphics.DrawPath(pen, path);
            }

            string text = SelectedItem ?? "未检测到 config.yaml";
            Color textColor = SelectedItem != null ? (Enabled ? Theme.TextPrimary : Theme.TextMuted) : Theme.TextMuted;
            Rectangle textRect = new Rectangle(10, 0, Math.Max(10, Width - 34), Height);
            TextRenderer.DrawText(
                e.Graphics,
                text,
                Font,
                textRect,
                textColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            int cx = Width - 16;
            int cy = Height / 2;
            PointF[] chevron = _dropdownOpen
                ? new PointF[] { new PointF(cx - 4f, cy + 2f), new PointF(cx, cy - 2.5f), new PointF(cx + 4f, cy + 2f) }
                : new PointF[] { new PointF(cx - 4f, cy - 2f), new PointF(cx, cy + 2.5f), new PointF(cx + 4f, cy - 2f) };
            using (Pen arrowPen = new Pen(_hovering || _dropdownOpen ? Theme.TextPrimary : Theme.TextSecondary, 1.6f))
            {
                arrowPen.StartCap = LineCap.Round;
                arrowPen.EndCap = LineCap.Round;
                arrowPen.LineJoin = LineJoin.Round;
                e.Graphics.DrawLines(arrowPen, chevron);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CloseDropDown();
            }
            base.Dispose(disposing);
        }
    }

    public sealed class ModernLogBox : Panel
    {
        private sealed class WheelMessageFilter : IMessageFilter
        {
            private const int WM_MOUSEWHEEL = 0x020A;
            private readonly ModernLogBox _owner;

            public WheelMessageFilter(ModernLogBox owner)
            {
                _owner = owner;
            }

            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != WM_MOUSEWHEEL) return false;
                return _owner.TryHandleHoveredWheel(m.WParam);
            }
        }

        private readonly TextBox _textBox;
        private readonly Panel _scrollTrack;
        private readonly WheelMessageFilter _wheelFilter;
        private bool _filterRegistered;
        private bool _thumbHover;
        private bool _dragging;
        private int _dragStartY;
        private int _dragStartLine;
        private Rectangle _thumbRect = Rectangle.Empty;

        public ModernLogBox()
        {
            BackColor = Theme.BgInput;
            DoubleBuffered = true;
            _wheelFilter = new WheelMessageFilter(this);

            _scrollTrack = new Panel();
            _scrollTrack.Dock = DockStyle.Right;
            _scrollTrack.Width = 12;
            _scrollTrack.BackColor = Theme.BgInput;
            typeof(Panel).InvokeMember("DoubleBuffered",
                System.Reflection.BindingFlags.SetProperty | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, _scrollTrack, new object[] { true });

            _scrollTrack.Paint += OnScrollTrackPaint;
            _scrollTrack.MouseMove += OnScrollMouseMove;
            _scrollTrack.MouseLeave += delegate(object s, EventArgs e)
            {
                if (!_dragging) { _thumbHover = false; _scrollTrack.Invalidate(); }
            };
            _scrollTrack.MouseDown += OnScrollMouseDown;
            _scrollTrack.MouseUp += delegate(object s, MouseEventArgs e)
            {
                _dragging = false;
                _scrollTrack.Invalidate();
            };

            _textBox = new TextBox();
            _textBox.Dock = DockStyle.Fill;
            _textBox.Multiline = true;
            _textBox.ReadOnly = true;
            _textBox.MaxLength = 0;
            _textBox.ScrollBars = ScrollBars.None;
            _textBox.BorderStyle = BorderStyle.None;
            _textBox.BackColor = Theme.BgInput;
            _textBox.ForeColor = Theme.TextPrimary;
            _textBox.Font = Theme.FontMono;
            _textBox.WordWrap = true;

            _textBox.TextChanged += delegate(object s, EventArgs e) { _scrollTrack.Invalidate(); };
            _textBox.SizeChanged += delegate(object s, EventArgs e) { _scrollTrack.Invalidate(); };
            _textBox.KeyUp += delegate(object s, KeyEventArgs e) { _scrollTrack.Invalidate(); };
            _textBox.MouseMove += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) _scrollTrack.Invalidate();
            };
            _textBox.MouseUp += delegate(object s, MouseEventArgs e) { _scrollTrack.Invalidate(); };

            Controls.Add(_textBox);
            Controls.Add(_scrollTrack);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!_filterRegistered)
            {
                Application.AddMessageFilter(_wheelFilter);
                _filterRegistered = true;
            }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (_filterRegistered)
            {
                Application.RemoveMessageFilter(_wheelFilter);
                _filterRegistered = false;
            }
            base.OnHandleDestroyed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _filterRegistered)
            {
                Application.RemoveMessageFilter(_wheelFilter);
                _filterRegistered = false;
            }
            base.Dispose(disposing);
        }

        private bool TryHandleHoveredWheel(IntPtr wParam)
        {
            if (IsDisposed || !Visible || !IsHandleCreated || !_textBox.IsHandleCreated) return false;
            Form topForm = FindForm();
            if (topForm == null || !topForm.Enabled) return false;
            Point pt = Control.MousePosition;
            IntPtr hovered = NativeUi.WindowFromPoint(pt);
            if (hovered != Handle && hovered != _textBox.Handle && hovered != _scrollTrack.Handle)
            {
                return false;
            }
            int wheelDelta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
            if (wheelDelta == 0) return false;
            int deltaLines = wheelDelta > 0 ? -3 : 3;
            NativeUi.SendMessage(_textBox.Handle, NativeUi.EM_LINESCROLL, IntPtr.Zero, (IntPtr)deltaLines);
            _scrollTrack.Invalidate();
            return true;
        }

        public void Clear()
        {
            _textBox.Clear();
            _scrollTrack.Invalidate();
        }

        public void AppendLogLine(string stampedLine)
        {
            if (_textBox.TextLength > 80000)
            {
                string existing = _textBox.Text;
                int cut = existing.Length - 40000;
                int nl = existing.IndexOf('\n', cut);
                _textBox.Text = (nl >= 0 && nl + 1 < existing.Length) ? existing.Substring(nl + 1) : existing.Substring(cut);
            }
            _textBox.AppendText(stampedLine);
            ScrollToBottom();
        }

        public void ScrollToBottom()
        {
            if (!_textBox.IsHandleCreated) return;
            int total = GetLineCount();
            int first = GetFirstVisibleLine();
            int visible = GetVisibleLines();
            int targetFirst = Math.Max(0, total - visible);
            int delta = targetFirst - first;
            if (delta != 0)
            {
                NativeUi.SendMessage(_textBox.Handle, NativeUi.EM_LINESCROLL, IntPtr.Zero, (IntPtr)delta);
            }
            _scrollTrack.Invalidate();
        }

        private int GetLineCount()
        {
            if (!_textBox.IsHandleCreated) return 1;
            return Math.Max(1, NativeUi.SendMessage(_textBox.Handle, NativeUi.EM_GETLINECOUNT, IntPtr.Zero, IntPtr.Zero).ToInt32());
        }

        private int GetFirstVisibleLine()
        {
            if (!_textBox.IsHandleCreated) return 0;
            return Math.Max(0, NativeUi.SendMessage(_textBox.Handle, NativeUi.EM_GETFIRSTVISIBLELINE, IntPtr.Zero, IntPtr.Zero).ToInt32());
        }

        private int GetVisibleLines()
        {
            int lh = Math.Max(1, _textBox.Font.Height);
            return Math.Max(1, _textBox.ClientSize.Height / lh);
        }

        private void OnScrollTrackPaint(object sender, PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int total = GetLineCount();
            int visible = GetVisibleLines();
            if (total <= visible)
            {
                _thumbRect = Rectangle.Empty;
                return;
            }

            int first = GetFirstVisibleLine();
            int maxFirst = Math.Max(1, total - visible);
            int trackH = Math.Max(1, _scrollTrack.Height - 8);
            int thumbH = Math.Max(28, (int)((double)visible / total * trackH));
            if (thumbH > trackH) thumbH = trackH;
            int maxTop = Math.Max(1, trackH - thumbH);
            int top = 4 + (int)((double)Math.Min(first, maxFirst) / maxFirst * maxTop);

            _thumbRect = new Rectangle(3, top, 6, thumbH);
            Color color = _dragging
                ? Color.FromArgb(148, 163, 184)
                : (_thumbHover ? Color.FromArgb(100, 116, 139) : Color.FromArgb(71, 85, 105));

            using (GraphicsPath path = CardPanel.CreateRoundedRect(_thumbRect, 3))
            using (SolidBrush br = new SolidBrush(color))
            {
                e.Graphics.FillPath(br, path);
            }
        }

        private void OnScrollMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || _thumbRect.IsEmpty) return;
            if (_thumbRect.Contains(e.Location))
            {
                _dragging = true;
                _dragStartY = e.Y;
                _dragStartLine = GetFirstVisibleLine();
                _scrollTrack.Invalidate();
            }
            else
            {
                int visible = GetVisibleLines();
                int delta = e.Y < _thumbRect.Top ? -visible : visible;
                NativeUi.SendMessage(_textBox.Handle, NativeUi.EM_LINESCROLL, IntPtr.Zero, (IntPtr)delta);
                _scrollTrack.Invalidate();
            }
        }

        private void OnScrollMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragging && !_thumbRect.IsEmpty)
            {
                int total = GetLineCount();
                int visible = GetVisibleLines();
                int maxFirst = Math.Max(1, total - visible);
                int trackH = Math.Max(1, _scrollTrack.Height - 8);
                int maxTop = Math.Max(1, trackH - _thumbRect.Height);
                int dy = e.Y - _dragStartY;
                int targetLine = _dragStartLine + (int)Math.Round((double)dy / maxTop * maxFirst);
                targetLine = Math.Max(0, Math.Min(maxFirst, targetLine));
                int cur = GetFirstVisibleLine();
                if (targetLine != cur)
                {
                    NativeUi.SendMessage(_textBox.Handle, NativeUi.EM_LINESCROLL, IntPtr.Zero, (IntPtr)(targetLine - cur));
                    _scrollTrack.Invalidate();
                }
                return;
            }

            bool over = !_thumbRect.IsEmpty && _thumbRect.Contains(e.Location);
            if (over != _thumbHover)
            {
                _thumbHover = over;
                _scrollTrack.Invalidate();
            }
        }
    }

    public sealed class DarkMenuColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.BgCard; } }
        public override Color MenuBorder { get { return Theme.BorderSubtle; } }
        public override Color MenuItemBorder { get { return Theme.AccentBlue; } }
        public override Color MenuItemSelected { get { return Theme.AccentBlue; } }
        public override Color ImageMarginGradientBegin { get { return Theme.BgCard; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.BgCard; } }
        public override Color ImageMarginGradientEnd { get { return Theme.BgCard; } }
        public override Color SeparatorDark { get { return Theme.BorderSubtle; } }
        public override Color SeparatorLight { get { return Theme.BgCard; } }
    }

    public sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkMenuColorTable())
        {
            RoundedEdges = true;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.TextPrimary : Theme.TextSecondary;
            base.OnRenderItemText(e);
        }
    }
}
