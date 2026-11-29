using System.Runtime.InteropServices;
using System.Text;
using AgyProxyManager.Models;
using AgyProxyManager.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace AgyProxyManager;

public sealed partial class MainWindow : Window
{
    private const int MinLogicalWidth = 760;
    private const int MinLogicalHeight = 620;

    private readonly ProxyPaths _paths;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _pollTimer;
    private readonly TrayIconService _tray;
    private readonly StringBuilder _logBuffer = new();
    private readonly SemaphoreSlim _dialogGate = new(1, 1);

    private StatusSnapshot _lastSnapshot = new();
    private bool _initializing = true;
    private bool _updatingUi;
    private bool _isBusy;
    private bool _isRefreshing;
    private bool _reallyExiting;

    private IntPtr _hwnd;
    private AppWindow? _appWindow;
    private WndProcDelegate? _subclassProc;
    private IntPtr _prevWndProc;

    public MainWindow(ProxyPaths paths)
    {
        _paths = paths;
        _dispatcher = DispatcherQueue.GetForCurrentThread();

        InitializeComponent();
        ConfigureWindowAndTitleBar();

        _tray = new TrayIconService();
        _tray.ShowRequested += () => _dispatcher.TryEnqueue(ShowMainWindow);
        _tray.StartLaunchRequested += () => _dispatcher.TryEnqueue(() => _ = HandleStartLaunchAsync());
        _tray.UninstallRequested += () => _dispatcher.TryEnqueue(() => _ = HandleUninstallAsync());
        _tray.RefreshRequested += () => _dispatcher.TryEnqueue(() => TriggerRefresh(true));
        _tray.ExitRequested += () => _dispatcher.TryEnqueue(ExitApplication);

        LoadInitialPreferencesAndOutlets();
        TxtFooter.Text = "工作目录: " + _paths.AgyProxyDir;
        _initializing = false;

        _pollTimer = _dispatcher.CreateTimer();
        _pollTimer.Interval = TimeSpan.FromSeconds(5);
        _pollTimer.Tick += (_, _) => TriggerRefresh(false);

        TriggerRefresh(true);
        _pollTimer.Start();
    }

    private void ConfigureWindowAndTitleBar()
    {
        _hwnd = WindowNative.GetWindowHandle(this);
        WindowId winId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(winId);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        if (_appWindow is not null)
        {
            _appWindow.Title = "Antigravity 独立代理控制台 (agy-proxy)";

            string icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(icoPath))
            {
                try { _appWindow.SetIcon(icoPath); } catch { }
            }

            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                AppWindowTitleBar tb = _appWindow.TitleBar;
                tb.ButtonBackgroundColor = Colors.Transparent;
                tb.ButtonInactiveBackgroundColor = Colors.Transparent;
                tb.ButtonForegroundColor = Color.FromArgb(255, 241, 245, 249);
                tb.ButtonHoverBackgroundColor = Color.FromArgb(40, 255, 255, 255);
                tb.ButtonHoverForegroundColor = Colors.White;
                tb.ButtonPressedBackgroundColor = Color.FromArgb(65, 255, 255, 255);
            }

            uint dpi = GetDpiForWindowSafe(_hwnd);
            double scale = dpi / 96.0;
            int w = (int)Math.Round(900 * scale);
            int h = (int)Math.Round(740 * scale);
            _appWindow.Resize(new SizeInt32(w, h));

            DisplayArea display = DisplayArea.GetFromWindowId(winId, DisplayAreaFallback.Primary);
            RectInt32 work = display.WorkArea;
            int x = work.X + Math.Max(0, (work.Width - w) / 2);
            int y = work.Y + Math.Max(0, (work.Height - h) / 2);
            _appWindow.Move(new PointInt32(x, y));

            _appWindow.Closing += OnAppWindowClosing;
        }

        InstallWindowSubclass();
    }

    private void InstallWindowSubclass()
    {
        _subclassProc = WindowProc;
        _prevWndProc = SetWindowLongPtrW(_hwnd, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_subclassProc));
    }

    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (TrayIconService.WmShowMain != 0 && msg == TrayIconService.WmShowMain)
        {
            _dispatcher.TryEnqueue(ShowMainWindow);
            return IntPtr.Zero;
        }

        if (msg == WM_GETMINMAXINFO && lParam != IntPtr.Zero)
        {
            uint dpi = GetDpiForWindowSafe(hWnd);
            double scale = dpi / 96.0;
            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            mmi.ptMinTrackSize.X = (int)Math.Round(MinLogicalWidth * scale);
            mmi.ptMinTrackSize.Y = (int)Math.Round(MinLogicalHeight * scale);
            Marshal.StructureToPtr(mmi, lParam, true);
            return IntPtr.Zero;
        }

        return CallWindowProcW(_prevWndProc, hWnd, msg, wParam, lParam);
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_reallyExiting)
        {
            // Silent minimize to tray — never emit Windows toast/balloon notifications.
            args.Cancel = true;
            sender.Hide();
            return;
        }

        _pollTimer.Stop();
        _tray.Dispose();
    }

    public void ShowMainWindow()
    {
        if (_appWindow is not null)
        {
            if (_appWindow.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Minimized)
            {
                op.Restore();
            }
            _appWindow.Show();
        }
        SetForegroundWindow(_hwnd);
        Activate();
        ScrollLogToBottom();
        TriggerRefresh(false);
    }

    private void ExitApplication()
    {
        _reallyExiting = true;
        _pollTimer.Stop();
        _tray.Dispose();
        Close();
    }

    private void LoadInitialPreferencesAndOutlets()
    {
        _updatingUi = true;
        try
        {
            UserPreferences prefs = _paths.LoadPreferences();
            CmbMode.ItemsSource = new[] { "global", "rule" };
            CmbMode.SelectedItem = string.Equals(prefs.Mode, "rule", StringComparison.OrdinalIgnoreCase) ? "rule" : "global";

            List<string> outlets = _paths.ReadAvailableOutlets();
            ApplyOutletList(outlets, prefs.Outlet);
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void PopulateOutlets()
    {
        _updatingUi = true;
        try
        {
            string prev = GetSelectedOutlet();
            if (string.IsNullOrEmpty(prev))
            {
                prev = _paths.LoadPreferences().Outlet;
            }
            List<string> outlets = _paths.ReadAvailableOutlets();
            ApplyOutletList(outlets, prev);
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void ApplyOutletList(List<string> outlets, string preferred)
    {
        CmbOutlet.ItemsSource = outlets;
        if (outlets.Count == 0)
        {
            CmbOutlet.SelectedIndex = -1;
            CmbOutlet.IsEnabled = false;
            return;
        }

        CmbOutlet.IsEnabled = true;
        int matchIdx = -1;
        if (!string.IsNullOrEmpty(preferred))
        {
            for (int i = 0; i < outlets.Count; i++)
            {
                if (string.Equals(outlets[i], preferred, StringComparison.Ordinal))
                {
                    matchIdx = i;
                    break;
                }
            }
        }
        CmbOutlet.SelectedIndex = matchIdx >= 0 ? matchIdx : 0;
    }

    private void TriggerRefresh(bool logStamp)
    {
        if (_isRefreshing) return;
        _isRefreshing = true;
        if (logStamp)
        {
            PopulateOutlets();
        }

        _ = Task.Run(() => StatusMonitor.Collect(_paths)).ContinueWith(t =>
        {
            _dispatcher.TryEnqueue(() =>
            {
                _isRefreshing = false;
                if (!t.IsFaulted && t.Result is not null)
                {
                    ApplySnapshot(t.Result);
                    if (logStamp)
                    {
                        StatusSnapshot s = t.Result;
                        AppendLog($"[状态] {s.OverallTitle} | TUN={s.HostTunSummary} | Mihomo={(s.MihomoRunning ? $"PID {s.MihomoPid}" : "未运行")} | 注入={s.AppInjectedCount}/{s.AppRunningCount}");
                    }
                }
            });
        });
    }

    private void ApplySnapshot(StatusSnapshot s)
    {
        _lastSnapshot = s;

        uint badgeColor;
        InfoBarSeverity severity;
        switch (s.Overall)
        {
            case OverallState.StandaloneHealthy:
                badgeColor = 0xFF10B981;
                severity = InfoBarSeverity.Success;
                break;
            case OverallState.CleanClashTun:
                badgeColor = 0xFF0EA5E9;
                severity = InfoBarSeverity.Informational;
                break;
            case OverallState.ConflictDoubleProxy:
                badgeColor = 0xFFEF4444;
                severity = InfoBarSeverity.Error;
                break;
            case OverallState.WarningPartial:
                badgeColor = 0xFFF59E0B;
                severity = InfoBarSeverity.Warning;
                break;
            default:
                badgeColor = 0xFF94A3B8;
                severity = InfoBarSeverity.Informational;
                break;
        }

        StatusBanner.Severity = severity;
        StatusBanner.Title = s.OverallTitle;
        StatusBanner.Message = s.OverallDetail;

        TxtMihomoValue.Text = s.MihomoRunning
            ? $"运行中 (PID {s.MihomoPid})"
            : (s.PortListening ? "17897 被外部进程占用" : "未运行");
        TxtMihomoValue.Foreground = new SolidColorBrush(s.MihomoRunning
            ? Color.FromArgb(255, 52, 211, 153)
            : (s.PortListening ? Color.FromArgb(255, 251, 191, 36) : Color.FromArgb(255, 148, 163, 184)));
        TxtMihomoSub.Text = s.MihomoRunning
            ? $"内核 {s.MihomoVersion} · 模式 {s.MihomoMode} · 127.0.0.1:17897"
            : (File.Exists(_paths.MihomoExe) ? @"内核路径: agy-proxy\mihomo" : @"未检测到 mihomo 内核，请放入 agy-proxy\mihomo");

        TxtPatchValue.Text = s.VersionDllExists
            ? $"已部署 · 注入 {s.AppInjectedCount}/{s.AppRunningCount}"
            : $"未部署 · 运行中 {s.AppRunningCount} 进程";
        TxtPatchValue.Foreground = new SolidColorBrush(s.VersionDllExists
            ? ((s.AppRunningCount == 0 || s.AppInjectedCount > 0)
                ? Color.FromArgb(255, 52, 211, 153)
                : Color.FromArgb(255, 251, 191, 36))
            : Color.FromArgb(255, 148, 163, 184));
        TxtPatchSub.Text = "config.json: " + s.ConfigProxyDisplay;

        TxtTunValue.Text = s.HostTunActive ? "已开启 (宿主机 TUN)" : "未开启（安全）";
        TxtTunValue.Foreground = new SolidColorBrush(s.HostTunActive
            ? (s.Overall == OverallState.ConflictDoubleProxy
                ? Color.FromArgb(255, 248, 113, 113)
                : Color.FromArgb(255, 56, 189, 248))
            : Color.FromArgb(255, 52, 211, 153));
        TxtTunSub.Text = s.HostTunSummary;

        string selectedOutlet = GetSelectedOutlet();
        TxtOutletValue.Text = s.MihomoRunning
            ? s.CurrentGlobalOutlet
            : (string.IsNullOrEmpty(selectedOutlet) ? "未配置 config.yaml" : ("已选: " + selectedOutlet));
        TxtOutletSub.Text = "代理快捷方式: " + (s.ShortcutsInstalled ? "已创建" : "未创建");

        BtnHotSwitch.IsEnabled = !_isBusy && s.MihomoRunning && !string.IsNullOrEmpty(selectedOutlet);
        if (!_isBusy)
        {
            TxtFooter.Text = $"上次刷新: {s.CollectedAt:HH:mm:ss}  |  安装目录: {_paths.AppDir}";
        }

        string tip = "agy-proxy: " + s.OverallTitle;
        _tray.UpdateBadge(badgeColor, "状态: " + s.OverallTitle, tip);
    }

    private string GetSelectedOutlet() => CmbOutlet.SelectedItem as string ?? string.Empty;

    private string GetSelectedMode() => CmbMode.SelectedItem as string ?? "global";

    private void SetBusy(bool busy, string statusText)
    {
        _isBusy = busy;
        BtnStartLaunch.IsEnabled = !busy;
        BtnUninstallTun.IsEnabled = !busy;
        BtnStopMihomo.IsEnabled = !busy;
        BtnShortcuts.IsEnabled = !busy;
        BtnDoctor.IsEnabled = !busy;
        BtnRefresh.IsEnabled = !busy;
        BtnHotSwitch.IsEnabled = !busy && _lastSnapshot.MihomoRunning && !string.IsNullOrEmpty(GetSelectedOutlet());
        _tray.SetActionsEnabled(!busy);
        if (!string.IsNullOrEmpty(statusText))
        {
            TxtFooter.Text = statusText;
        }
    }

    private void AppendLog(string line)
    {
        _dispatcher.TryEnqueue(() =>
        {
            string stamped = $"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}";
            _logBuffer.Append(stamped);
            if (_logBuffer.Length > 80000)
            {
                string full = _logBuffer.ToString();
                int cut = full.Length - 40000;
                int nl = full.IndexOf('\n', cut);
                string trimmed = (nl >= 0 && nl + 1 < full.Length) ? full[(nl + 1)..] : full[cut..];
                _logBuffer.Clear();
                _logBuffer.Append(trimmed);
            }
            TxtLog.Text = _logBuffer.ToString();
            ScrollLogToBottom();
        });
    }

    private void ScrollLogToBottom()
    {
        _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            LogScrollViewer.UpdateLayout();
            LogScrollViewer.ChangeView(null, LogScrollViewer.ScrollableHeight, null, true);
        });
    }

    private async Task<ContentDialogResult> ShowDialogAsync(string title, string content, string primaryText, string? closeText = null)
    {
        await _dialogGate.WaitAsync();
        try
        {
            var dlg = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                Title = title,
                Content = content,
                PrimaryButtonText = primaryText,
                DefaultButton = string.IsNullOrEmpty(closeText) ? ContentDialogButton.Primary : ContentDialogButton.Close
            };
            if (!string.IsNullOrEmpty(closeText))
            {
                dlg.CloseButtonText = closeText;
            }
            return await dlg.ShowAsync();
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    private void RunScriptAction(string actionTitle, string scriptPath, string args, string workDir)
    {
        if (_isBusy) return;
        SetBusy(true, $"正在执行: {actionTitle} ...");
        AppendLog($"==== {actionTitle} ====");

        _ = ScriptRunner.RunPowerShellFileAsync(scriptPath, args, workDir, AppendLog).ContinueWith(t =>
        {
            _dispatcher.TryEnqueue(() =>
            {
                SetBusy(false, string.Empty);
                if (t.IsFaulted)
                {
                    AppendLog("[异常] " + (t.Exception?.GetBaseException().Message ?? "未知错误"));
                }
                else
                {
                    AppendLog($"==== 完成（退出码 {t.Result.ExitCode}）====");
                }
                TriggerRefresh(false);
            });
        });
    }

    private void OnOutletSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || _updatingUi) return;
        string sel = GetSelectedOutlet();
        _paths.SavePreferences(sel, GetSelectedMode());
        if (!_lastSnapshot.MihomoRunning)
        {
            TxtOutletValue.Text = string.IsNullOrEmpty(sel) ? "未配置 config.yaml" : ("已选: " + sel);
        }
    }

    private void OnModeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || _updatingUi) return;
        _paths.SavePreferences(GetSelectedOutlet(), GetSelectedMode());
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => TriggerRefresh(true);

    private void OnStartLaunchClick(object sender, RoutedEventArgs e) => _ = HandleStartLaunchAsync();

    private void OnUninstallClick(object sender, RoutedEventArgs e) => _ = HandleUninstallAsync();

    private void OnStopMihomoClick(object sender, RoutedEventArgs e)
        => RunScriptAction("停止独立 Mihomo", _paths.AgyMihomoScript, "-Action stop", _paths.AgyProxyDir);

    private void OnInstallShortcutsClick(object sender, RoutedEventArgs e)
        => RunScriptAction("创建/恢复代理快捷方式", _paths.AgyMihomoScript, "-Action install-shortcuts", _paths.AgyProxyDir);

    private void OnDoctorClick(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(_paths.DoctorScript))
        {
            _ = ShowDialogAsync("未找到 doctor.ps1",
                $"未找到上游体检脚本：\n{_paths.DoctorScript}\n\n请将本套件放置在上游 antigravity-proxy 发行包根目录中使用。",
                "确定");
            return;
        }
        RunScriptAction("上游 Doctor 只读体检", _paths.DoctorScript, "-Action Diagnose", _paths.RepoRoot);
    }

    private void OnClearLogClick(object sender, RoutedEventArgs e)
    {
        _logBuffer.Clear();
        TxtLog.Text = string.Empty;
    }

    private async Task HandleStartLaunchAsync()
    {
        if (_isBusy) return;

        if (!File.Exists(_paths.MihomoExe) || !File.Exists(_paths.BaseConfig))
        {
            var sb = new StringBuilder();
            if (!File.Exists(_paths.MihomoExe)) sb.AppendLine("• 缺少 mihomo 内核: " + _paths.MihomoExe);
            if (!File.Exists(_paths.BaseConfig)) sb.AppendLine("• 缺少基础配置: " + _paths.BaseConfig + "（可复制 config.example.yaml 修改）");
            string missing = sb.ToString().TrimEnd();
            AppendLog("[提示] " + missing.Replace("\r\n", " ").Replace("\n", " "));
            await ShowDialogAsync("缺少 Mihomo 运行文件",
                $"首次使用前请先准备独立 mihomo 文件：\n{missing}\n\n放置完成后点击「刷新状态」即可自动加载节点列表。",
                "确定");
            return;
        }

        string outlet = GetSelectedOutlet();
        string mode = GetSelectedMode();
        _paths.SavePreferences(outlet, mode);
        string outletArg = string.IsNullOrEmpty(outlet) ? string.Empty : (" -Outlet " + ScriptRunner.QuoteArg(outlet));

        if (StatusMonitor.DetectHostTunNow(out string tunSummary))
        {
            ContentDialogResult dr = await ShowDialogAsync(
                "防套娃提醒",
                $"检测到宿主机当前已开启 TUN 虚拟网卡 ({tunSummary})。\n\n继续启动独立代理会导致双层代理套娃！建议先关闭宿主机 TUN 模式后再点启动。\n\n是否强制附带 -AllowHostTun 共存启动？",
                "强制共存启动",
                "取消启动");
            if (dr != ContentDialogResult.Primary) return;

            string forceArgs = $"-Action start -Launch -NoMessageBox -AllowHostTun -Mode {mode}{outletArg}";
            RunScriptAction("强制启动独立代理（共存模式）", _paths.AgyMihomoScript, forceArgs, _paths.AgyProxyDir);
            return;
        }

        string args = $"-Action start -Launch -NoMessageBox -Mode {mode}{outletArg}";
        RunScriptAction("启动独立代理并打开 Antigravity", _paths.AgyMihomoScript, args, _paths.AgyProxyDir);
    }

    private async Task HandleUninstallAsync()
    {
        if (_isBusy) return;
        ContentDialogResult dr = await ShowDialogAsync(
            "一键卸载（切回宿主机 TUN）",
            "将执行一键卸载：\n" +
            "• 自动关闭运行中的 Antigravity（解除 version.dll 占用）\n" +
            "• 停止独立 agy-proxy mihomo 实例（不影响宿主机代理客户端）\n" +
            "• 清理安装目录补丁文件与代理快捷方式（保留官方快捷方式与 mihomo 母本）\n\n" +
            "卸载完成后可直接开启宿主机 TUN 并从官方入口启动。是否继续？",
            "确认卸载",
            "取消");
        if (dr != ContentDialogResult.Primary) return;

        RunScriptAction("一键卸载还原纯净状态", _paths.UninstallScript, "-Yes -KillApp -NoPause", _paths.RepoRoot);
    }

    private void OnHotSwitchClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || !_lastSnapshot.MihomoRunning) return;
        string target = GetSelectedOutlet();
        if (string.IsNullOrEmpty(target)) return;
        string mode = _lastSnapshot.MihomoMode;
        string secret = _lastSnapshot.ControllerSecret;
        _paths.SavePreferences(target, GetSelectedMode());

        SetBusy(true, $"正在热切换出口到 {target} ...");
        AppendLog($"[热切换] 请求切换出口 -> {target}");

        _ = StatusMonitor.HotSwitchOutletAsync(secret, mode, target).ContinueWith(t =>
        {
            _dispatcher.TryEnqueue(() =>
            {
                SetBusy(false, string.Empty);
                if (t.IsFaulted)
                {
                    AppendLog("[热切换失败] " + (t.Exception?.GetBaseException().Message ?? "未知错误"));
                }
                else
                {
                    AppendLog("[热切换成功] " + t.Result);
                }
                TriggerRefresh(false);
            });
        });
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    private const int GWLP_WNDPROC = -4;
    private const uint WM_GETMINMAXINFO = 0x0024;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    private static uint GetDpiForWindowSafe(IntPtr hwnd)
    {
        try
        {
            uint dpi = GetDpiForWindow(hwnd);
            return dpi > 0 ? dpi : 96u;
        }
        catch
        {
            return 96u;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern IntPtr CallWindowProcW(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
