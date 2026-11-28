using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AgyProxyManager
{
    public sealed class MainForm : Form
    {
        private readonly ProxyPaths _paths;
        private StatusSnapshot _lastSnapshot;
        private bool _initializing = true;
        private bool _isBusy;
        private bool _isRefreshing;
        private bool _reallyExiting;

        private NotifyIcon _trayIcon;
        private Icon _currentAppIcon;
        private Color _lastBadgeColor = Color.Empty;
        private Timer _pollTimer;

        private CardPanel _bannerCard;
        private Label _lblBannerTitle;
        private Label _lblBannerDetail;

        private Label _lblMihomoValue;
        private Label _lblMihomoSub;
        private Label _lblPatchValue;
        private Label _lblPatchSub;
        private Label _lblTunValue;
        private Label _lblTunSub;
        private Label _lblOutletValue;
        private Label _lblOutletSub;

        private ModernSelect _cmbOutlet;
        private ModernSelect _cmbMode;
        private ModernButton _btnHotSwitch;

        private ModernButton _btnStartLaunch;
        private ModernButton _btnUninstallTun;
        private ModernButton _btnStopMihomo;
        private ModernButton _btnShortcuts;
        private ModernButton _btnDoctor;
        private ModernButton _btnRefresh;

        private ModernLogBox _txtLog;
        private Label _lblFooter;

        private ToolStripMenuItem _trayStatusItem;
        private ToolStripMenuItem _trayStartItem;
        private ToolStripMenuItem _trayUninstallItem;

        public MainForm(ProxyPaths paths) : this(paths, true) { }

        public MainForm(ProxyPaths paths, bool enableTray)
        {
            _paths = paths;
            _lastSnapshot = new StatusSnapshot();

            SuspendLayout();
            InitializeWindow();
            InitializeLayout();
            if (enableTray)
            {
                InitializeTray();
            }
            LoadInitialPreferencesAndOutlets();
            _initializing = false;
            ResumeLayout(true);

            _pollTimer = new Timer();
            _pollTimer.Interval = 5000;
            _pollTimer.Tick += delegate(object s, EventArgs e) { TriggerRefresh(false); };

            Load += delegate(object s, EventArgs e)
            {
                Theme.ApplyDarkTitleBar(Handle);
                TriggerRefresh(true);
                _pollTimer.Start();
            };
        }

        private void InitializeWindow()
        {
            Text = "Antigravity 独立代理控制台 (agy-proxy)";
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(780, 640);
            MinimumSize = new Size(740, 600);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.BgWindow;
            ForeColor = Theme.TextPrimary;
            Font = Theme.FontBody;
            _currentAppIcon = Theme.CreateShieldIcon(Theme.AccentCyan);
            Icon = _currentAppIcon;
        }

        private void InitializeLayout()
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(18, 14, 18, 12);
            root.ColumnCount = 1;
            root.RowCount = 6;
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Header
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Status Banner
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 200));  // 2x2 Status Cards
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));   // Outlet / Mode bar
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));   // Action buttons
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // Log box + footer
            Controls.Add(root);

            // 1. Header
            TableLayoutPanel header = new TableLayoutPanel();
            header.Dock = DockStyle.Fill;
            header.AutoSize = true;
            header.ColumnCount = 2;
            header.RowCount = 2;
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.Margin = new Padding(0, 0, 0, 6);

            Label lblTitle = new Label();
            lblTitle.Text = "Antigravity 独立代理控制台";
            lblTitle.Font = Theme.FontTitle;
            lblTitle.ForeColor = Theme.TextPrimary;
            lblTitle.AutoSize = true;
            lblTitle.Margin = new Padding(0, 0, 0, 2);

            Label lblSub = new Label();
            lblSub.Text = "平时独立走 agy-proxy (127.0.0.1:17897) · 特殊情况一键卸载切回宿主机 TUN";
            lblSub.Font = Theme.FontSubtitle;
            lblSub.ForeColor = Theme.TextSecondary;
            lblSub.AutoSize = true;
            lblSub.Margin = new Padding(0, 0, 0, 2);

            _btnRefresh = new ModernButton();
            _btnRefresh.Text = "刷新状态";
            _btnRefresh.Size = new Size(96, 34);
            _btnRefresh.Anchor = AnchorStyles.Right;
            _btnRefresh.Margin = new Padding(8, 4, 0, 0);
            _btnRefresh.Click += delegate(object s, EventArgs e) { TriggerRefresh(true); };

            header.Controls.Add(lblTitle, 0, 0);
            header.Controls.Add(lblSub, 0, 1);
            header.Controls.Add(_btnRefresh, 1, 0);
            header.SetRowSpan(_btnRefresh, 2);
            root.Controls.Add(header, 0, 0);

            // 2. Overall Status / Conflict Alert Banner
            _bannerCard = new CardPanel();
            _bannerCard.Dock = DockStyle.Fill;
            _bannerCard.AutoSize = true;
            _bannerCard.Margin = new Padding(0, 2, 0, 8);
            _bannerCard.Padding = new Padding(14, 10, 14, 10);

            TableLayoutPanel bannerInner = new TableLayoutPanel();
            bannerInner.Dock = DockStyle.Fill;
            bannerInner.AutoSize = true;
            bannerInner.BackColor = Color.Transparent;
            bannerInner.ColumnCount = 1;
            bannerInner.RowCount = 2;

            _lblBannerTitle = new Label();
            _lblBannerTitle.Text = "正在检测运行状态...";
            _lblBannerTitle.Font = Theme.FontCardValue;
            _lblBannerTitle.ForeColor = Theme.TextPrimary;
            _lblBannerTitle.AutoSize = true;
            _lblBannerTitle.BackColor = Color.Transparent;
            _lblBannerTitle.Margin = new Padding(0, 0, 0, 4);

            _lblBannerDetail = new Label();
            _lblBannerDetail.Text = "请稍候...";
            _lblBannerDetail.Font = Theme.FontBody;
            _lblBannerDetail.ForeColor = Theme.TextSecondary;
            _lblBannerDetail.AutoSize = true;
            _lblBannerDetail.BackColor = Color.Transparent;
            _lblBannerDetail.Margin = new Padding(0);

            bannerInner.Controls.Add(_lblBannerTitle, 0, 0);
            bannerInner.Controls.Add(_lblBannerDetail, 0, 1);
            _bannerCard.Controls.Add(bannerInner);
            root.Controls.Add(_bannerCard, 0, 1);

            // 3. 2x2 Status Cards Grid
            TableLayoutPanel grid = new TableLayoutPanel();
            grid.Dock = DockStyle.Fill;
            grid.Margin = new Padding(0, 0, 0, 8);
            grid.ColumnCount = 2;
            grid.RowCount = 2;
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

            grid.Controls.Add(CreateMetricCard("独立 Mihomo 内核", out _lblMihomoValue, out _lblMihomoSub, new Padding(0, 0, 6, 6)), 0, 0);
            grid.Controls.Add(CreateMetricCard("上游补丁与进程注入", out _lblPatchValue, out _lblPatchSub, new Padding(6, 0, 0, 6)), 1, 0);
            grid.Controls.Add(CreateMetricCard("宿主机 TUN 防套娃监测", out _lblTunValue, out _lblTunSub, new Padding(0, 6, 6, 0)), 0, 1);
            grid.Controls.Add(CreateMetricCard("当前出口节点与快捷方式", out _lblOutletValue, out _lblOutletSub, new Padding(6, 6, 0, 0)), 1, 1);
            root.Controls.Add(grid, 0, 2);

            // 4. Outlet & Mode Selector Card
            CardPanel selCard = new CardPanel();
            selCard.Dock = DockStyle.Fill;
            selCard.Margin = new Padding(0, 0, 0, 8);
            selCard.Padding = new Padding(12, 8, 12, 8);

            TableLayoutPanel selBar = new TableLayoutPanel();
            selBar.Dock = DockStyle.Fill;
            selBar.BackColor = Theme.BgCard;
            selBar.ColumnCount = 5;
            selBar.RowCount = 1;
            selBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            selBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
            selBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            selBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
            selBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));
            selBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168));

            Label lblOutCap = new Label();
            lblOutCap.Text = "出口节点:";
            lblOutCap.ForeColor = Theme.TextSecondary;
            lblOutCap.BackColor = Theme.BgCard;
            lblOutCap.Dock = DockStyle.Fill;
            lblOutCap.TextAlign = ContentAlignment.MiddleLeft;
            lblOutCap.Margin = new Padding(0);

            _cmbOutlet = new ModernSelect();
            _cmbOutlet.Dock = DockStyle.Fill;
            _cmbOutlet.Margin = new Padding(4, 1, 14, 1);
            _cmbOutlet.SelectedIndexChanged += delegate(object s, EventArgs e)
            {
                if (!_initializing)
                {
                    _paths.SavePreferences(GetSelectedOutlet(), GetSelectedMode());
                }
                if (_lblOutletValue != null && (_lastSnapshot == null || !_lastSnapshot.MihomoRunning))
                {
                    string sel = GetSelectedOutlet();
                    _lblOutletValue.Text = string.IsNullOrEmpty(sel) ? "未配置 config.yaml" : ("已选: " + sel);
                }
            };

            Label lblModeCap = new Label();
            lblModeCap.Text = "模式:";
            lblModeCap.ForeColor = Theme.TextSecondary;
            lblModeCap.BackColor = Theme.BgCard;
            lblModeCap.Dock = DockStyle.Fill;
            lblModeCap.TextAlign = ContentAlignment.MiddleLeft;
            lblModeCap.Margin = new Padding(0);

            _cmbMode = new ModernSelect();
            _cmbMode.Dock = DockStyle.Fill;
            _cmbMode.Margin = new Padding(4, 1, 14, 1);
            _cmbMode.SetItems(new string[] { "global", "rule" }, "global");
            _cmbMode.SelectedIndexChanged += delegate(object s, EventArgs e)
            {
                if (!_initializing)
                {
                    _paths.SavePreferences(GetSelectedOutlet(), GetSelectedMode());
                }
            };

            _btnHotSwitch = new ModernButton();
            _btnHotSwitch.Text = "运行中热切换出口";
            _btnHotSwitch.Dock = DockStyle.Fill;
            _btnHotSwitch.Margin = new Padding(0, 1, 0, 1);
            _btnHotSwitch.Click += OnHotSwitchClick;

            selBar.Controls.Add(lblOutCap, 0, 0);
            selBar.Controls.Add(_cmbOutlet, 1, 0);
            selBar.Controls.Add(lblModeCap, 2, 0);
            selBar.Controls.Add(_cmbMode, 3, 0);
            selBar.Controls.Add(_btnHotSwitch, 4, 0);
            selCard.Controls.Add(selBar);
            root.Controls.Add(selCard, 0, 3);

            // 5. Action Buttons Area (2 rows)
            TableLayoutPanel actions = new TableLayoutPanel();
            actions.Dock = DockStyle.Fill;
            actions.Margin = new Padding(0, 0, 0, 8);
            actions.ColumnCount = 4;
            actions.RowCount = 2;
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            actions.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            actions.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));

            _btnStartLaunch = new ModernButton();
            _btnStartLaunch.Text = "启动独立代理并打开 Antigravity";
            _btnStartLaunch.NormalColor = Theme.AccentBlue;
            _btnStartLaunch.HoverColor = Theme.AccentBlueHover;
            _btnStartLaunch.Dock = DockStyle.Fill;
            _btnStartLaunch.Margin = new Padding(0, 0, 6, 6);
            _btnStartLaunch.Click += OnStartLaunchClick;
            actions.Controls.Add(_btnStartLaunch, 0, 0);
            actions.SetColumnSpan(_btnStartLaunch, 2);

            _btnUninstallTun = new ModernButton();
            _btnUninstallTun.Text = "一键卸载（切回宿主机 TUN）";
            _btnUninstallTun.NormalColor = Theme.AccentRed;
            _btnUninstallTun.HoverColor = Theme.AccentRedHover;
            _btnUninstallTun.Dock = DockStyle.Fill;
            _btnUninstallTun.Margin = new Padding(6, 0, 0, 6);
            _btnUninstallTun.Click += OnUninstallClick;
            actions.Controls.Add(_btnUninstallTun, 2, 0);
            actions.SetColumnSpan(_btnUninstallTun, 2);

            _btnStopMihomo = new ModernButton();
            _btnStopMihomo.Text = "停止独立 Mihomo";
            _btnStopMihomo.Dock = DockStyle.Fill;
            _btnStopMihomo.Margin = new Padding(0, 2, 4, 0);
            _btnStopMihomo.Click += OnStopMihomoClick;
            actions.Controls.Add(_btnStopMihomo, 0, 1);

            _btnShortcuts = new ModernButton();
            _btnShortcuts.Text = "创建/恢复快捷方式";
            _btnShortcuts.Dock = DockStyle.Fill;
            _btnShortcuts.Margin = new Padding(4, 2, 4, 0);
            _btnShortcuts.Click += OnInstallShortcutsClick;
            actions.Controls.Add(_btnShortcuts, 1, 1);

            _btnDoctor = new ModernButton();
            _btnDoctor.Text = "运行上游 Doctor 体检";
            _btnDoctor.Dock = DockStyle.Fill;
            _btnDoctor.Margin = new Padding(4, 2, 4, 0);
            _btnDoctor.Click += OnDoctorClick;
            actions.Controls.Add(_btnDoctor, 2, 1);

            ModernButton btnClearLog = new ModernButton();
            btnClearLog.Text = "清空输出日志";
            btnClearLog.Dock = DockStyle.Fill;
            btnClearLog.Margin = new Padding(4, 2, 0, 0);
            btnClearLog.Click += delegate(object s, EventArgs e) { _txtLog.Clear(); };
            actions.Controls.Add(btnClearLog, 3, 1);

            root.Controls.Add(actions, 0, 4);

            // 6. Log Panel + Footer
            TableLayoutPanel bottom = new TableLayoutPanel();
            bottom.Dock = DockStyle.Fill;
            bottom.ColumnCount = 1;
            bottom.RowCount = 2;
            bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));

            CardPanel logCard = new CardPanel();
            logCard.Dock = DockStyle.Fill;
            logCard.Padding = new Padding(8);

            _txtLog = new ModernLogBox();
            _txtLog.Dock = DockStyle.Fill;
            logCard.BackColor = Theme.BgInput;
            logCard.Controls.Add(_txtLog);
            bottom.Controls.Add(logCard, 0, 0);

            _lblFooter = new Label();
            _lblFooter.Dock = DockStyle.Fill;
            _lblFooter.ForeColor = Theme.TextMuted;
            _lblFooter.Font = new Font("Microsoft YaHei UI", 8.2f);
            _lblFooter.TextAlign = ContentAlignment.BottomLeft;
            _lblFooter.Text = "工作目录: " + _paths.AgyProxyDir;
            bottom.Controls.Add(_lblFooter, 0, 1);

            root.Controls.Add(bottom, 0, 5);
        }

        private CardPanel CreateMetricCard(string title, out Label valueLabel, out Label subLabel, Padding margin)
        {
            CardPanel card = new CardPanel();
            card.Dock = DockStyle.Fill;
            card.Margin = margin;
            card.Padding = new Padding(14, 10, 14, 10);

            TableLayoutPanel inner = new TableLayoutPanel();
            inner.Dock = DockStyle.Fill;
            inner.BackColor = Color.Transparent;
            inner.ColumnCount = 1;
            inner.RowCount = 3;
            inner.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            inner.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            inner.RowStyles.Add(new RowStyle(SizeType.Percent, 45));

            Label lblCap = new Label();
            lblCap.Text = title;
            lblCap.Font = Theme.FontCardTitle;
            lblCap.ForeColor = Theme.TextSecondary;
            lblCap.BackColor = Color.Transparent;
            lblCap.AutoSize = true;
            lblCap.Margin = new Padding(0, 0, 0, 2);

            valueLabel = new Label();
            valueLabel.Text = "-";
            valueLabel.Font = Theme.FontCardValue;
            valueLabel.ForeColor = Theme.TextPrimary;
            valueLabel.BackColor = Color.Transparent;
            valueLabel.Dock = DockStyle.Fill;
            valueLabel.AutoEllipsis = true;
            valueLabel.TextAlign = ContentAlignment.MiddleLeft;
            valueLabel.Margin = new Padding(0);

            subLabel = new Label();
            subLabel.Text = "-";
            subLabel.Font = new Font("Microsoft YaHei UI", 8.5f);
            subLabel.ForeColor = Theme.TextSecondary;
            subLabel.BackColor = Color.Transparent;
            subLabel.Dock = DockStyle.Fill;
            subLabel.AutoEllipsis = true;
            subLabel.TextAlign = ContentAlignment.MiddleLeft;
            subLabel.Margin = new Padding(0);

            inner.Controls.Add(lblCap, 0, 0);
            inner.Controls.Add(valueLabel, 0, 1);
            inner.Controls.Add(subLabel, 0, 2);
            card.Controls.Add(inner);
            return card;
        }

        private void InitializeTray()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new DarkMenuRenderer();
            menu.ShowImageMargin = false;
            menu.BackColor = Theme.BgCard;
            menu.ForeColor = Theme.TextPrimary;
            _trayStatusItem = new ToolStripMenuItem("状态: 检测中...");
            _trayStatusItem.Enabled = false;
            menu.Items.Add(_trayStatusItem);
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem showItem = new ToolStripMenuItem("显示控制台");
            showItem.Click += delegate(object s, EventArgs e) { ShowMainWindow(); };
            menu.Items.Add(showItem);

            _trayStartItem = new ToolStripMenuItem("启动独立代理并打开 Antigravity");
            _trayStartItem.Click += delegate(object s, EventArgs e)
            {
                ShowMainWindow();
                OnStartLaunchClick(s, e);
            };
            menu.Items.Add(_trayStartItem);

            _trayUninstallItem = new ToolStripMenuItem("一键卸载（切回宿主机 TUN）");
            _trayUninstallItem.Click += delegate(object s, EventArgs e)
            {
                ShowMainWindow();
                OnUninstallClick(s, e);
            };
            menu.Items.Add(_trayUninstallItem);

            ToolStripMenuItem refreshItem = new ToolStripMenuItem("刷新状态");
            refreshItem.Click += delegate(object s, EventArgs e) { TriggerRefresh(true); };
            menu.Items.Add(refreshItem);

            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem exitItem = new ToolStripMenuItem("完全退出控制台");
            exitItem.Click += delegate(object s, EventArgs e)
            {
                _reallyExiting = true;
                Close();
            };
            menu.Items.Add(exitItem);

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = _currentAppIcon;
            _trayIcon.Text = "Antigravity 独立代理控制台";
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate(object s, EventArgs e) { ShowMainWindow(); };
        }

        private void LoadInitialPreferencesAndOutlets()
        {
            UserPreferences prefs = _paths.LoadPreferences();
            _cmbMode.SetItems(new string[] { "global", "rule" }, prefs.Mode);
            List<string> outlets = _paths.ReadAvailableOutlets();
            _cmbOutlet.SetItems(outlets, prefs.Outlet);
        }

        private void PopulateOutlets()
        {
            bool prevInit = _initializing;
            _initializing = true;
            try
            {
                string prev = _cmbOutlet.SelectedItem;
                if (string.IsNullOrEmpty(prev))
                {
                    prev = _paths.LoadPreferences().Outlet;
                }
                List<string> outlets = _paths.ReadAvailableOutlets();
                _cmbOutlet.SetItems(outlets, prev);
            }
            finally
            {
                _initializing = prevInit;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Program.WmShowMain && Program.WmShowMain != 0)
            {
                ShowMainWindow();
                return;
            }
            base.WndProc(ref m);
        }

        private void SafeUiInvoke(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                if (InvokeRequired)
                {
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        if (!IsDisposed) action();
                    });
                }
                else
                {
                    action();
                }
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        public string VerifySelectorLayout()
        {
            return string.Format("Outlet={0}x{1}, Mode={2}x{3}, HotBtn={4}x{5}",
                _cmbOutlet.Width, _cmbOutlet.Height,
                _cmbMode.Width, _cmbMode.Height,
                _btnHotSwitch.Width, _btnHotSwitch.Height);
        }

        public void ShowMainWindow()
        {
            if (IsDisposed) return;
            Show();
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            Activate();
            if (_txtLog != null) _txtLog.ScrollToBottom();
            TriggerRefresh(false);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_reallyExiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            if (_pollTimer != null) _pollTimer.Stop();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_pollTimer != null)
                {
                    _pollTimer.Stop();
                    _pollTimer.Dispose();
                    _pollTimer = null;
                }
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }
                if (_currentAppIcon != null)
                {
                    _currentAppIcon.Dispose();
                    _currentAppIcon = null;
                }
            }
            base.Dispose(disposing);
        }

        private void TriggerRefresh(bool logStamp)
        {
            if (_isRefreshing || IsDisposed) return;
            _isRefreshing = true;
            if (logStamp)
            {
                PopulateOutlets();
            }

            Task.Factory.StartNew(delegate()
            {
                return StatusMonitor.Collect(_paths);
            }).ContinueWith(delegate(Task<StatusSnapshot> t)
            {
                SafeUiInvoke(delegate()
                {
                    _isRefreshing = false;
                    if (!t.IsFaulted && t.Result != null)
                    {
                        ApplySnapshot(t.Result);
                        if (logStamp)
                        {
                            AppendLog("[状态] " + t.Result.OverallTitle + " | TUN=" + t.Result.HostTunSummary +
                                " | Mihomo=" + (t.Result.MihomoRunning ? ("PID " + t.Result.MihomoPid) : "未运行") +
                                " | 注入=" + t.Result.AppInjectedCount + "/" + t.Result.AppRunningCount);
                        }
                    }
                });
            });
        }

        public void ApplySnapshot(StatusSnapshot s)
        {
            _lastSnapshot = s;

            Color badgeColor = Theme.AccentCyan;
            Color bannerBg = Theme.BgCard;
            Color bannerBorder = Theme.BorderSubtle;

            switch (s.Overall)
            {
                case OverallState.StandaloneHealthy:
                    badgeColor = Theme.AccentGreen;
                    bannerBg = Theme.AccentGreenBg;
                    bannerBorder = Theme.AccentGreen;
                    break;
                case OverallState.CleanClashTun:
                    badgeColor = Theme.AccentCyan;
                    bannerBg = Theme.AccentCyanBg;
                    bannerBorder = Theme.AccentCyan;
                    break;
                case OverallState.ConflictDoubleProxy:
                    badgeColor = Theme.AccentRed;
                    bannerBg = Theme.AccentRedBg;
                    bannerBorder = Theme.AccentRed;
                    break;
                case OverallState.WarningPartial:
                    badgeColor = Theme.AccentAmber;
                    bannerBg = Theme.AccentAmberBg;
                    bannerBorder = Theme.AccentAmber;
                    break;
                default:
                    badgeColor = Theme.TextSecondary;
                    bannerBg = Theme.BgCard;
                    bannerBorder = Theme.BorderSubtle;
                    break;
            }

            _bannerCard.BackColor = bannerBg;
            _bannerCard.BorderColor = bannerBorder;
            _bannerCard.Invalidate();
            _lblBannerTitle.Text = s.OverallTitle;
            _lblBannerDetail.Text = s.OverallDetail;

            _lblMihomoValue.Text = s.MihomoRunning
                ? ("运行中 (PID " + s.MihomoPid + ")")
                : (s.PortListening ? "17897 被外部进程占用" : "未运行");
            _lblMihomoValue.ForeColor = s.MihomoRunning ? Theme.AccentGreen : (s.PortListening ? Theme.AccentAmber : Theme.TextSecondary);
            _lblMihomoSub.Text = s.MihomoRunning
                ? ("内核 " + s.MihomoVersion + " · 模式 " + s.MihomoMode + " · 127.0.0.1:17897")
                : (File.Exists(_paths.MihomoExe) ? "内核路径: agy-proxy\\mihomo" : "未检测到 mihomo 内核，请放入 agy-proxy\\mihomo");

            _lblPatchValue.Text = s.VersionDllExists
                ? ("已部署 · 注入 " + s.AppInjectedCount + "/" + s.AppRunningCount)
                : ("未部署 · 运行中 " + s.AppRunningCount + " 进程");
            _lblPatchValue.ForeColor = s.VersionDllExists
                ? ((s.AppRunningCount == 0 || s.AppInjectedCount > 0) ? Theme.AccentGreen : Theme.AccentAmber)
                : Theme.TextSecondary;
            _lblPatchSub.Text = "config.json: " + s.ConfigProxyDisplay;

            _lblTunValue.Text = s.HostTunActive ? "已开启 (宿主机 TUN)" : "未开启（安全）";
            _lblTunValue.ForeColor = s.HostTunActive
                ? (s.Overall == OverallState.ConflictDoubleProxy ? Theme.AccentRed : Theme.AccentCyan)
                : Theme.AccentGreen;
            _lblTunSub.Text = s.HostTunSummary;

            string selectedOutlet = GetSelectedOutlet();
            _lblOutletValue.Text = s.MihomoRunning
                ? s.CurrentGlobalOutlet
                : (string.IsNullOrEmpty(selectedOutlet) ? "未配置 config.yaml" : ("已选: " + selectedOutlet));
            _lblOutletValue.ForeColor = Theme.TextPrimary;
            _lblOutletSub.Text = "代理快捷方式: " + (s.ShortcutsInstalled ? "已创建" : "未创建");

            _btnHotSwitch.Enabled = !_isBusy && s.MihomoRunning && !string.IsNullOrEmpty(selectedOutlet);
            if (!_isBusy)
            {
                _lblFooter.Text = "上次刷新: " + s.CollectedAt.ToString("HH:mm:ss") + "  |  安装目录: " + _paths.AppDir;
            }

            UpdateTrayState(s, badgeColor);
        }

        private void UpdateTrayState(StatusSnapshot s, Color badgeColor)
        {
            if (_trayIcon == null) return;
            _trayStatusItem.Text = "状态: " + s.OverallTitle;
            string tip = "agy-proxy: " + s.OverallTitle;
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            if (!string.Equals(_trayIcon.Text, tip, StringComparison.Ordinal))
            {
                _trayIcon.Text = tip;
            }

            if (badgeColor != _lastBadgeColor)
            {
                _lastBadgeColor = badgeColor;
                Icon nextIcon = Theme.CreateShieldIcon(badgeColor);
                Icon oldIcon = _currentAppIcon;
                _currentAppIcon = nextIcon;
                _trayIcon.Icon = nextIcon;
                Icon = nextIcon;
                if (oldIcon != null) oldIcon.Dispose();
            }
        }

        private string GetSelectedOutlet()
        {
            if (_cmbOutlet.SelectedItem != null)
            {
                return _cmbOutlet.SelectedItem.ToString();
            }
            return "";
        }

        private string GetSelectedMode()
        {
            if (_cmbMode.SelectedItem != null)
            {
                return _cmbMode.SelectedItem.ToString();
            }
            return "global";
        }

        private void SetBusy(bool busy, string statusText)
        {
            _isBusy = busy;
            _btnStartLaunch.Enabled = !busy;
            _btnUninstallTun.Enabled = !busy;
            _btnStopMihomo.Enabled = !busy;
            _btnShortcuts.Enabled = !busy;
            _btnDoctor.Enabled = !busy;
            _btnRefresh.Enabled = !busy;
            _btnHotSwitch.Enabled = !busy && _lastSnapshot.MihomoRunning && !string.IsNullOrEmpty(GetSelectedOutlet());
            if (_trayStartItem != null) _trayStartItem.Enabled = !busy;
            if (_trayUninstallItem != null) _trayUninstallItem.Enabled = !busy;
            if (!string.IsNullOrEmpty(statusText))
            {
                _lblFooter.Text = statusText;
            }
        }

        private void AppendLog(string line)
        {
            SafeUiInvoke(delegate()
            {
                string stamped = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + line + Environment.NewLine;
                _txtLog.AppendLogLine(stamped);
            });
        }

        private void RunScriptAction(string actionTitle, string scriptPath, string args, string workDir)
        {
            if (_isBusy) return;
            SetBusy(true, "正在执行: " + actionTitle + " ...");
            AppendLog("==== " + actionTitle + " ====");

            ScriptRunner.RunPowerShellFileAsync(scriptPath, args, workDir, delegate(string line)
            {
                AppendLog(line);
            }).ContinueWith(delegate(Task<ScriptRunResult> t)
            {
                SafeUiInvoke(delegate()
                {
                    SetBusy(false, "");
                    if (t.IsFaulted)
                    {
                        AppendLog("[异常] " + (t.Exception != null ? t.Exception.GetBaseException().Message : "未知错误"));
                    }
                    else
                    {
                        AppendLog("==== 完成（退出码 " + t.Result.ExitCode + "）====");
                    }
                    TriggerRefresh(false);
                });
            });
        }

        private void OnStartLaunchClick(object sender, EventArgs e)
        {
            if (!File.Exists(_paths.MihomoExe) || !File.Exists(_paths.BaseConfig))
            {
                string missing = "";
                if (!File.Exists(_paths.MihomoExe)) missing += "\r\n• 缺少 mihomo 内核: " + _paths.MihomoExe;
                if (!File.Exists(_paths.BaseConfig)) missing += "\r\n• 缺少基础配置: " + _paths.BaseConfig + "（可复制 config.example.yaml 修改）";
                MessageBox.Show(
                    this,
                    "首次使用前请先准备独立 mihomo 文件：" + missing + "\r\n\r\n放置完成后点击「刷新状态」即可自动加载节点列表。",
                    "缺少 Mihomo 运行文件",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                AppendLog("[提示] " + missing.Replace("\r\n", " "));
                return;
            }

            string outlet = GetSelectedOutlet();
            string mode = GetSelectedMode();
            _paths.SavePreferences(outlet, mode);

            string outletArg = string.IsNullOrEmpty(outlet) ? "" : (" -Outlet " + ScriptRunner.QuoteArg(outlet));

            string tunSummary;
            bool tunActiveNow = StatusMonitor.DetectHostTunNow(out tunSummary);
            if (tunActiveNow)
            {
                DialogResult dr = MessageBox.Show(
                    this,
                    "检测到宿主机当前已开启 TUN 虚拟网卡 (" + tunSummary + ")。\r\n\r\n" +
                    "继续启动独立代理会导致双层代理套娃！建议先关闭宿主机 TUN 模式后再点启动。\r\n\r\n" +
                    "是否取消本次启动？（点「是」取消，点「否」将强制附带 -AllowHostTun 启动）",
                    "防套娃提醒",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (dr == DialogResult.Yes) return;

                string forceArgs = "-Action start -Launch -NoMessageBox -AllowHostTun -Mode " + mode + outletArg;
                RunScriptAction("强制启动独立代理（共存模式）", _paths.AgyMihomoScript, forceArgs, _paths.AgyProxyDir);
                return;
            }

            string args = "-Action start -Launch -NoMessageBox -Mode " + mode + outletArg;
            RunScriptAction("启动独立代理并打开 Antigravity", _paths.AgyMihomoScript, args, _paths.AgyProxyDir);
        }

        private void OnUninstallClick(object sender, EventArgs e)
        {
            DialogResult dr = MessageBox.Show(
                this,
                "将执行一键卸载：\r\n" +
                "• 自动关闭运行中的 Antigravity（解除 version.dll 占用）\r\n" +
                "• 停止独立 agy-proxy mihomo 实例（不影响宿主机代理客户端）\r\n" +
                "• 清理安装目录补丁文件与代理快捷方式（保留官方快捷方式与 mihomo 母本）\r\n\r\n" +
                "卸载完成后可直接开启宿主机 TUN 并从官方入口启动。是否继续？",
                "一键卸载（切回宿主机 TUN）",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (dr != DialogResult.Yes) return;

            RunScriptAction("一键卸载还原纯净状态", _paths.UninstallScript, "-Yes -KillApp -NoPause", _paths.RepoRoot);
        }

        private void OnStopMihomoClick(object sender, EventArgs e)
        {
            RunScriptAction("停止独立 Mihomo", _paths.AgyMihomoScript, "-Action stop", _paths.AgyProxyDir);
        }

        private void OnInstallShortcutsClick(object sender, EventArgs e)
        {
            RunScriptAction("创建/恢复代理快捷方式", _paths.AgyMihomoScript, "-Action install-shortcuts", _paths.AgyProxyDir);
        }

        private void OnDoctorClick(object sender, EventArgs e)
        {
            if (!File.Exists(_paths.DoctorScript))
            {
                MessageBox.Show(
                    this,
                    "未找到上游体检脚本：\r\n" + _paths.DoctorScript + "\r\n\r\n请将本套件放置在上游 antigravity-proxy 发行包根目录中使用。",
                    "未找到 doctor.ps1",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }
            RunScriptAction("上游 Doctor 只读体检", _paths.DoctorScript, "-Action Diagnose", _paths.RepoRoot);
        }

        private void OnHotSwitchClick(object sender, EventArgs e)
        {
            if (_isBusy || !_lastSnapshot.MihomoRunning) return;
            string target = GetSelectedOutlet();
            if (string.IsNullOrEmpty(target)) return;
            string mode = _lastSnapshot.MihomoMode;
            string secret = _lastSnapshot.ControllerSecret;
            _paths.SavePreferences(target, GetSelectedMode());
            SetBusy(true, "正在热切换出口到 " + target + " ...");
            AppendLog("[热切换] 请求切换出口 -> " + target);

            Task.Factory.StartNew(delegate()
            {
                return StatusMonitor.HotSwitchOutlet(secret, mode, target);
            }).ContinueWith(delegate(Task<string> t)
            {
                SafeUiInvoke(delegate()
                {
                    SetBusy(false, "");
                    if (t.IsFaulted)
                    {
                        AppendLog("[热切换失败] " + (t.Exception != null ? t.Exception.GetBaseException().Message : "未知错误"));
                    }
                    else
                    {
                        AppendLog("[热切换成功] " + t.Result);
                    }
                    TriggerRefresh(false);
                });
            });
        }
    }
}
