using System.Runtime.InteropServices;

namespace AgyProxyManager.Services;

public sealed class TrayIconService : IDisposable
{
    public const int WmTrayCallback = 0x8001; // WM_APP + 1
    public static readonly uint WmShowMain = RegisterWindowMessageW("AgyProxyManager_ShowMainWindow_v1");

    private const int NIM_ADD = 0x00000000;
    private const int NIM_MODIFY = 0x00000001;
    private const int NIM_DELETE = 0x00000002;
    private const int NIM_SETVERSION = 0x00000004;
    private const uint NOTIFYICON_VERSION_4 = 4;

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int NIN_SELECT = 0x0400;
    private const int NIN_KEYSELECT = 0x0401;

    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint MF_DISABLED = 0x00000002;
    private const uint MF_GRAYED = 0x00000001;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_RIGHTBUTTON = 0x0002;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint DI_NORMAL = 0x0003;

    private const int ID_SHOW = 1001;
    private const int ID_START = 1002;
    private const int ID_UNINSTALL = 1003;
    private const int ID_REFRESH = 1004;
    private const int ID_EXIT = 1005;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private readonly string? _baseIconPath;
    private readonly WndProcDelegate _wndProc;
    private readonly IntPtr _msgHwnd;
    private IntPtr _currentHIcon;
    private uint _lastBadgeBgra;
    private string _statusTitle = "状态: 检测中...";
    private string _tooltip = "Antigravity 独立代理控制台";
    private bool _actionsEnabled = true;
    private bool _added;
    private bool _disposed;

    public event Action? ShowRequested;
    public event Action? StartLaunchRequested;
    public event Action? UninstallRequested;
    public event Action? RefreshRequested;
    public event Action? ExitRequested;

    public TrayIconService(string? baseIconPath = null)
    {
        _baseIconPath = !string.IsNullOrEmpty(baseIconPath)
            ? baseIconPath
            : Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");

        try { SetPreferredAppMode(1); FlushMenuThemes(); } catch { }

        _wndProc = WindowProc;
        string className = "AgyProxyTrayMsgWnd_" + Environment.ProcessId;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = className
        };
        RegisterClassExW(ref wc);

        // Top-level hidden window (not HWND_MESSAGE) so HWND_BROADCAST single-instance messages reach it.
        _msgHwnd = CreateWindowExW(0, className, "AgyProxyTray", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        UpdateBadge(0xFF0EA5E9, _statusTitle, _tooltip);
    }

    public static void SignalExistingInstance()
    {
        if (WmShowMain != 0)
        {
            PostMessageW(new IntPtr(0xFFFF), WmShowMain, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public void SetActionsEnabled(bool enabled) => _actionsEnabled = enabled;

    public void UpdateBadge(uint argbColor, string statusLine, string tooltip)
    {
        if (_disposed || _msgHwnd == IntPtr.Zero) return;
        _statusTitle = string.IsNullOrEmpty(statusLine) ? "状态: 未知" : statusLine;
        _tooltip = string.IsNullOrEmpty(tooltip) ? "agy-proxy" : tooltip;
        if (_tooltip.Length > 120) _tooltip = _tooltip[..120];

        if (_currentHIcon == IntPtr.Zero || _lastBadgeBgra != argbColor)
        {
            IntPtr next = CreateTrayHIcon(argbColor, _baseIconPath);
            if (next != IntPtr.Zero)
            {
                IntPtr old = _currentHIcon;
                _currentHIcon = next;
                _lastBadgeBgra = argbColor;
                if (old != IntPtr.Zero) DestroyIcon(old);
            }
        }

        var nid = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _msgHwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WmTrayCallback,
            hIcon = _currentHIcon,
            szTip = _tooltip
        };

        if (!_added)
        {
            _added = Shell_NotifyIconW(NIM_ADD, ref nid);
            if (_added)
            {
                nid.uTimeoutOrVersion = NOTIFYICON_VERSION_4;
                Shell_NotifyIconW(NIM_SETVERSION, ref nid);
            }
        }
        else
        {
            Shell_NotifyIconW(NIM_MODIFY, ref nid);
        }
    }

    public static bool VerifyIconGeneration()
    {
        string candidate = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(candidate))
        {
            IntPtr custom = CreateTrayHIcon(0xFF10B981, candidate);
            if (custom == IntPtr.Zero) return false;
            DestroyIcon(custom);
        }

        IntPtr fallback = CreateShieldHIcon(0xFF10B981);
        if (fallback == IntPtr.Zero) return false;
        DestroyIcon(fallback);
        return true;
    }

    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (WmShowMain != 0 && msg == WmShowMain)
        {
            ShowRequested?.Invoke();
            return IntPtr.Zero;
        }

        if (msg == WmTrayCallback)
        {
            int evt = unchecked((short)(lParam.ToInt64() & 0xFFFF));
            if (evt == WM_LBUTTONDBLCLK || evt == NIN_SELECT || evt == NIN_KEYSELECT)
            {
                ShowRequested?.Invoke();
            }
            else if (evt == WM_RBUTTONUP || evt == WM_CONTEXTMENU)
            {
                ShowContextMenu();
            }
            return IntPtr.Zero;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        IntPtr hMenu = CreatePopupMenu();
        if (hMenu == IntPtr.Zero) return;

        try
        {
            AppendMenuW(hMenu, MF_STRING | MF_DISABLED | MF_GRAYED, 0, _statusTitle);
            AppendMenuW(hMenu, MF_SEPARATOR, 0, null);
            AppendMenuW(hMenu, MF_STRING, ID_SHOW, "显示控制台");

            uint actionFlags = MF_STRING | (_actionsEnabled ? 0u : (MF_DISABLED | MF_GRAYED));
            AppendMenuW(hMenu, actionFlags, ID_START, "启动独立代理并打开 Antigravity");
            AppendMenuW(hMenu, actionFlags, ID_UNINSTALL, "一键卸载（切回宿主机 TUN）");
            AppendMenuW(hMenu, MF_STRING, ID_REFRESH, "刷新状态");
            AppendMenuW(hMenu, MF_SEPARATOR, 0, null);
            AppendMenuW(hMenu, MF_STRING, ID_EXIT, "完全退出控制台");

            GetCursorPos(out POINT pt);
            SetForegroundWindow(_msgHwnd);
            int cmd = TrackPopupMenuEx(hMenu, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.X, pt.Y, _msgHwnd, IntPtr.Zero);
            PostMessageW(_msgHwnd, 0, IntPtr.Zero, IntPtr.Zero);

            switch (cmd)
            {
                case ID_SHOW:
                    ShowRequested?.Invoke();
                    break;
                case ID_START:
                    ShowRequested?.Invoke();
                    StartLaunchRequested?.Invoke();
                    break;
                case ID_UNINSTALL:
                    ShowRequested?.Invoke();
                    UninstallRequested?.Invoke();
                    break;
                case ID_REFRESH:
                    RefreshRequested?.Invoke();
                    break;
                case ID_EXIT:
                    ExitRequested?.Invoke();
                    break;
            }
        }
        finally
        {
            DestroyMenu(hMenu);
        }
    }

    private static unsafe IntPtr CreateTrayHIcon(uint badgeArgb, string? baseIconPath)
    {
        if (string.IsNullOrEmpty(baseIconPath) || !File.Exists(baseIconPath))
        {
            return CreateShieldHIcon(badgeArgb);
        }

        IntPtr baseIcon = LoadImageW(IntPtr.Zero, baseIconPath, IMAGE_ICON, 32, 32, LR_LOADFROMFILE);
        if (baseIcon == IntPtr.Zero)
        {
            return CreateShieldHIcon(badgeArgb);
        }

        const int size = 32;
        var bi = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = size,
            biHeight = -size,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };

        IntPtr hbmColor = CreateDIBSection(IntPtr.Zero, ref bi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
        IntPtr hbmMask = hbmColor != IntPtr.Zero ? CreateBitmap(size, size, 1, 1, IntPtr.Zero) : IntPtr.Zero;
        IntPtr hdc = hbmMask != IntPtr.Zero ? CreateCompatibleDC(IntPtr.Zero) : IntPtr.Zero;

        if (hbmColor == IntPtr.Zero || bitsPtr == IntPtr.Zero || hbmMask == IntPtr.Zero || hdc == IntPtr.Zero)
        {
            if (hdc != IntPtr.Zero) DeleteDC(hdc);
            if (hbmMask != IntPtr.Zero) DeleteObject(hbmMask);
            if (hbmColor != IntPtr.Zero) DeleteObject(hbmColor);
            DestroyIcon(baseIcon);
            return CreateShieldHIcon(badgeArgb);
        }

        IntPtr oldBmp = IntPtr.Zero;
        try
        {
            uint* px = (uint*)bitsPtr;
            for (int i = 0; i < size * size; i++) px[i] = 0;

            oldBmp = SelectObject(hdc, hbmColor);
            bool drawn = DrawIconEx(hdc, 0, 0, baseIcon, size, size, 0, IntPtr.Zero, DI_NORMAL);
            GdiFlush();
            SelectObject(hdc, oldBmp);
            oldBmp = IntPtr.Zero;

            if (!drawn)
            {
                return CreateShieldHIcon(badgeArgb);
            }

            // Overlay crisp status badge dot at bottom-right corner
            const float cx = 25.5f;
            const float cy = 25.5f;
            const float ringR = 5.8f;
            const float fillR = 4.2f;
            const uint ringRgb = 0x000F172Au;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f) - cx;
                    float dy = (y + 0.5f) - cy;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    if (dist <= fillR)
                    {
                        px[y * size + x] = 0xFF000000u | (badgeArgb & 0x00FFFFFFu);
                    }
                    else if (dist <= ringR)
                    {
                        float alphaFactor = Math.Clamp(ringR + 0.7f - dist, 0f, 1f);
                        uint existing = px[y * size + x];
                        px[y * size + x] = BlendPremul(existing, ringRgb, alphaFactor);
                    }
                }
            }

            var ii = new ICONINFO
            {
                fIcon = true,
                xHotspot = 0,
                yHotspot = 0,
                hbmMask = hbmMask,
                hbmColor = hbmColor
            };
            return CreateIconIndirect(ref ii);
        }
        finally
        {
            if (oldBmp != IntPtr.Zero) SelectObject(hdc, oldBmp);
            DeleteDC(hdc);
            DeleteObject(hbmMask);
            DeleteObject(hbmColor);
            DestroyIcon(baseIcon);
        }
    }

    private static uint BlendPremul(uint bgBgra, uint fgRgb, float coverage)
    {
        if (coverage >= 0.999f) return 0xFF000000u | (fgRgb & 0x00FFFFFFu);
        float bgA = ((bgBgra >> 24) & 0xFF) / 255f;
        float bgR = ((bgBgra >> 16) & 0xFF);
        float bgG = ((bgBgra >> 8) & 0xFF);
        float bgB = (bgBgra & 0xFF);

        float fgR = ((fgRgb >> 16) & 0xFF);
        float fgG = ((fgRgb >> 8) & 0xFF);
        float fgB = (fgRgb & 0xFF);

        float inv = 1f - coverage;
        byte outA = (byte)Math.Clamp((coverage + bgA * inv) * 255f, 0f, 255f);
        byte outR = (byte)Math.Clamp(fgR * coverage + bgR * inv, 0f, 255f);
        byte outG = (byte)Math.Clamp(fgG * coverage + bgG * inv, 0f, 255f);
        byte outB = (byte)Math.Clamp(fgB * coverage + bgB * inv, 0f, 255f);
        return ((uint)outA << 24) | ((uint)outR << 16) | ((uint)outG << 8) | outB;
    }

    private static unsafe IntPtr CreateShieldHIcon(uint badgeArgb)
    {
        const int size = 32;
        var bi = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = size,
            biHeight = -size,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };

        IntPtr hbmColor = CreateDIBSection(IntPtr.Zero, ref bi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
        if (hbmColor == IntPtr.Zero || bitsPtr == IntPtr.Zero) return IntPtr.Zero;

        IntPtr hbmMask = CreateBitmap(size, size, 1, 1, IntPtr.Zero);
        if (hbmMask == IntPtr.Zero)
        {
            DeleteObject(hbmColor);
            return IntPtr.Zero;
        }

        try
        {
            uint* px = (uint*)bitsPtr;
            const uint fillColor = 0xFF1E293B;

            (float x, float y)[] poly =
            [
                (16f, 2f), (28f, 6.5f), (27f, 17.5f), (16f, 30f), (5f, 17.5f), (4f, 6.5f)
            ];

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float fx = x + 0.5f;
                    float fy = y + 0.5f;
                    bool inside = IsPointInPolygon(fx, fy, poly);
                    float edgeDist = DistanceToPolygonEdges(fx, fy, poly);

                    if (!inside && edgeDist > 1.2f)
                    {
                        px[y * size + x] = 0;
                        continue;
                    }

                    uint c = fillColor;
                    if (edgeDist <= 2.2f)
                    {
                        c = badgeArgb;
                        if (!inside)
                        {
                            byte a = (byte)Math.Clamp((1.2f - edgeDist) * 255f, 0f, 255f);
                            c = ((uint)a << 24) | (badgeArgb & 0x00FFFFFF);
                        }
                    }
                    else
                    {
                        float dx = fx - 16f;
                        float dy = fy - 16f;
                        float r = MathF.Sqrt(dx * dx + dy * dy);
                        if (r <= 5.2f)
                        {
                            c = badgeArgb;
                        }
                    }
                    px[y * size + x] = c;
                }
            }

            var ii = new ICONINFO
            {
                fIcon = true,
                xHotspot = 0,
                yHotspot = 0,
                hbmMask = hbmMask,
                hbmColor = hbmColor
            };
            return CreateIconIndirect(ref ii);
        }
        finally
        {
            DeleteObject(hbmColor);
            DeleteObject(hbmMask);
        }
    }

    private static bool IsPointInPolygon(float px, float py, (float x, float y)[] poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
        {
            if (((poly[i].y > py) != (poly[j].y > py)) &&
                (px < (poly[j].x - poly[i].x) * (py - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x))
            {
                inside = !inside;
            }
        }
        return inside;
    }

    private static float DistanceToPolygonEdges(float px, float py, (float x, float y)[] poly)
    {
        float minDist = float.MaxValue;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
        {
            float ax = poly[j].x, ay = poly[j].y;
            float bx = poly[i].x, by = poly[i].y;
            float abx = bx - ax, aby = by - ay;
            float lenSq = abx * abx + aby * aby;
            float t = lenSq > 0 ? Math.Clamp(((px - ax) * abx + (py - ay) * aby) / lenSq, 0f, 1f) : 0f;
            float dx = px - (ax + t * abx);
            float dy = py - (ay + t * aby);
            float d = MathF.Sqrt(dx * dx + dy * dy);
            if (d < minDist) minDist = d;
        }
        return minDist;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added && _msgHwnd != IntPtr.Zero)
        {
            var nid = new NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                hWnd = _msgHwnd,
                uID = 1
            };
            Shell_NotifyIconW(NIM_DELETE, ref nid);
            _added = false;
        }
        if (_currentHIcon != IntPtr.Zero)
        {
            DestroyIcon(_currentHIcon);
            _currentHIcon = IntPtr.Zero;
        }
        if (_msgHwnd != IntPtr.Zero)
        {
            DestroyWindow(_msgHwnd);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(int dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    private static extern int SetPreferredAppMode(int preferredAppMode);

    [DllImport("uxtheme.dll", EntryPoint = "#136")]
    private static extern void FlushMenuThemes();

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, IntPtr lpBits);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GdiFlush();

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
