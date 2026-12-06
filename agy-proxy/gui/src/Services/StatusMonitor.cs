using System.Diagnostics;
using System.Management;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgyProxyManager.Models;

namespace AgyProxyManager.Services;

public static partial class StatusMonitor
{
    private static readonly HttpClient LoopbackHttp = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromMilliseconds(2500)
    };

    public static StatusSnapshot Collect(ProxyPaths paths)
    {
        var s = new StatusSnapshot { CollectedAt = DateTime.Now };

        DetectHostTun(s);
        s.ControllerSecret = ReadControllerSecret(paths.StatePath);
        DetectMihomo(paths, s);
        DetectPatchAndConfig(paths, s);
        DetectAppProcesses(paths, s);
        DetectShortcuts(s);
        ComputeOverall(s);
        return s;
    }

    public static bool DetectHostTunNow(out string summary)
    {
        try
        {
            var found = new List<string>();
            NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
            foreach (NetworkInterface nic in nics)
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                bool nameMatch = TunNameRegex().IsMatch(nic.Name ?? string.Empty);
                bool descMatch = TunDescRegex().IsMatch(nic.Description ?? string.Empty);
                if (nameMatch || descMatch)
                {
                    found.Add($"{nic.Name} ({nic.Description})");
                }
            }
            if (found.Count > 0)
            {
                summary = string.Join(", ", found);
                return true;
            }
            summary = "未开启";
            return false;
        }
        catch
        {
            summary = "检测不可用";
            return false;
        }
    }

    private static void DetectHostTun(StatusSnapshot s)
    {
        s.HostTunActive = DetectHostTunNow(out string summary);
        s.HostTunSummary = summary;
    }

    private static string ReadControllerSecret(string statePath)
    {
        if (!File.Exists(statePath)) return string.Empty;
        try
        {
            string raw = File.ReadAllText(statePath, Encoding.UTF8);
            using JsonDocument doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("controllerSecret", out JsonElement val) &&
                val.ValueKind == JsonValueKind.String)
            {
                return val.GetString() ?? string.Empty;
            }
        }
        catch { }
        return string.Empty;
    }

    private static void DetectMihomo(ProxyPaths paths, StatusSnapshot s)
    {
        s.PortListening = IsPortListening(ProxyPaths.DefaultPort);

        int pid = FindOwnMihomoPid(paths);
        if (pid > 0)
        {
            s.MihomoRunning = true;
            s.MihomoPid = pid;
            QueryMihomoApi(s);
        }
    }

    private static bool IsPortListening(int port)
    {
        try
        {
            IPEndPoint[] endpoints = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            foreach (IPEndPoint ep in endpoints)
            {
                if (ep.Port == port) return true;
            }
        }
        catch { }
        return false;
    }

    private static int FindOwnMihomoPid(ProxyPaths paths)
    {
        string expectedExe = string.Empty;
        string expectedCfg = string.Empty;
        try { expectedExe = Path.GetFullPath(paths.MihomoExe); } catch { }
        try { expectedCfg = Path.GetFullPath(paths.RuntimeConfig); } catch { }

        if (File.Exists(paths.PidPath))
        {
            try
            {
                string raw = File.ReadAllText(paths.PidPath, Encoding.UTF8).Trim();
                if (int.TryParse(raw, out int parsed) && parsed > 0 && VerifyOwnMihomoPid(parsed, expectedExe, expectedCfg))
                {
                    return parsed;
                }
            }
            catch { }
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, Name, ExecutablePath, CommandLine FROM Win32_Process WHERE Name LIKE 'mihomo%'");
            foreach (ManagementObject obj in searcher.Get())
            {
                try
                {
                    string exe = Convert.ToString(obj["ExecutablePath"]) ?? string.Empty;
                    string cmd = Convert.ToString(obj["CommandLine"]) ?? string.Empty;
                    int id = Convert.ToInt32(obj["ProcessId"]);
                    if (!string.IsNullOrEmpty(exe))
                    {
                        try { exe = Path.GetFullPath(exe); } catch { }
                    }
                    if (string.Equals(exe, expectedExe, StringComparison.OrdinalIgnoreCase) &&
                        cmd.Contains(expectedCfg, StringComparison.OrdinalIgnoreCase))
                    {
                        return id;
                    }
                }
                catch { }
            }
        }
        catch { }

        return 0;
    }

    private static bool VerifyOwnMihomoPid(int pid, string expectedExe, string expectedCfg)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            if (p.HasExited) return false;
            if (!p.ProcessName.StartsWith("mihomo", StringComparison.OrdinalIgnoreCase)) return false;
        }
        catch
        {
            return false;
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(
                $"SELECT ExecutablePath, CommandLine FROM Win32_Process WHERE ProcessId={pid}");
            foreach (ManagementObject obj in searcher.Get())
            {
                string exe = Convert.ToString(obj["ExecutablePath"]) ?? string.Empty;
                string cmd = Convert.ToString(obj["CommandLine"]) ?? string.Empty;
                if (!string.IsNullOrEmpty(exe))
                {
                    try { exe = Path.GetFullPath(exe); } catch { }
                }
                return string.Equals(exe, expectedExe, StringComparison.OrdinalIgnoreCase) &&
                       cmd.Contains(expectedCfg, StringComparison.OrdinalIgnoreCase);
            }
        }
        catch
        {
            return true;
        }
        return false;
    }

    private static void QueryMihomoApi(StatusSnapshot s)
    {
        try
        {
            string verJson = HttpGetLoopback($"http://127.0.0.1:{ProxyPaths.DefaultControlPort}/version", s.ControllerSecret);
            if (!string.IsNullOrEmpty(verJson))
            {
                using JsonDocument doc = JsonDocument.Parse(verJson);
                if (doc.RootElement.TryGetProperty("version", out JsonElement v) && v.ValueKind == JsonValueKind.String)
                {
                    s.MihomoVersion = v.GetString() ?? "-";
                }
            }

            string cfgJson = HttpGetLoopback($"http://127.0.0.1:{ProxyPaths.DefaultControlPort}/configs", s.ControllerSecret);
            if (!string.IsNullOrEmpty(cfgJson))
            {
                using JsonDocument doc = JsonDocument.Parse(cfgJson);
                if (doc.RootElement.TryGetProperty("mode", out JsonElement m) && m.ValueKind == JsonValueKind.String)
                {
                    s.MihomoMode = m.GetString() ?? "-";
                }
            }

            string groupPath = string.Equals(s.MihomoMode, "rule", StringComparison.OrdinalIgnoreCase)
                ? "/proxies/Proxies"
                : "/proxies/GLOBAL";
            string proxyJson = HttpGetLoopback($"http://127.0.0.1:{ProxyPaths.DefaultControlPort}{groupPath}", s.ControllerSecret);
            if (!string.IsNullOrEmpty(proxyJson))
            {
                using JsonDocument doc = JsonDocument.Parse(proxyJson);
                if (doc.RootElement.TryGetProperty("now", out JsonElement now) && now.ValueKind == JsonValueKind.String)
                {
                    s.CurrentGlobalOutlet = now.GetString() ?? "-";
                }
            }
        }
        catch { }
    }

    private static string HttpGetLoopback(string url, string secret)
    {
        using var cts = new CancellationTokenSource(1200);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(secret))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        }
        using HttpResponseMessage resp = LoopbackHttp.SendAsync(req, cts.Token).GetAwaiter().GetResult();
        resp.EnsureSuccessStatusCode();
        return resp.Content.ReadAsStringAsync(cts.Token).GetAwaiter().GetResult();
    }

    public static async Task<string> HotSwitchOutletAsync(string secret, string mode, string targetOutlet)
    {
        string group = string.Equals(mode, "rule", StringComparison.OrdinalIgnoreCase) ? "Proxies" : "GLOBAL";
        string url = $"http://127.0.0.1:{ProxyPaths.DefaultControlPort}/proxies/{Uri.EscapeDataString(group)}";
        string json = JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = targetOutlet });

        using var cts = new CancellationTokenSource(4000);
        using var req = new HttpRequestMessage(HttpMethod.Put, url);
        if (!string.IsNullOrEmpty(secret))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        }
        req.Content = new StringContent(json, Encoding.UTF8, "application/json");

        using HttpResponseMessage resp = await LoopbackHttp.SendAsync(req, cts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            string body = (await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false)).Trim();
            string detail = $"HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})";
            if (!string.IsNullOrEmpty(body))
            {
                detail += " | " + body;
            }
            throw new InvalidOperationException(detail);
        }

        bool closedOld = await CloseAllConnectionsAsync(secret).ConfigureAwait(false);
        string suffix = closedOld ? "，已重置旧连接" : string.Empty;
        return $"{group} -> {targetOutlet} (HTTP {(int)resp.StatusCode}{suffix})";
    }

    public static async Task<bool> CloseAllConnectionsAsync(string secret)
    {
        try
        {
            string url = $"http://127.0.0.1:{ProxyPaths.DefaultControlPort}/connections";
            using var cts = new CancellationTokenSource(2000);
            using var req = new HttpRequestMessage(HttpMethod.Delete, url);
            if (!string.IsNullOrEmpty(secret))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            }
            using HttpResponseMessage resp = await LoopbackHttp.SendAsync(req, cts.Token).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private static void DetectPatchAndConfig(ProxyPaths paths, StatusSnapshot s)
    {
        if (string.IsNullOrEmpty(paths.AppDir)) return;
        s.VersionDllExists = File.Exists(Path.Combine(paths.AppDir, "version.dll"));
        string cfgPath = Path.Combine(paths.AppDir, "config.json");
        s.ConfigJsonExists = File.Exists(cfgPath);
        if (!s.ConfigJsonExists)
        {
            s.ConfigProxyDisplay = "无（官方纯净）";
            return;
        }
        try
        {
            string raw = File.ReadAllText(cfgPath, Encoding.UTF8);
            using JsonDocument doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("proxy", out JsonElement proxyEl))
            {
                if (proxyEl.ValueKind == JsonValueKind.Object)
                {
                    string host = proxyEl.TryGetProperty("host", out JsonElement hEl) && hEl.ValueKind == JsonValueKind.String
                        ? (hEl.GetString() ?? string.Empty)
                        : string.Empty;
                    string type = proxyEl.TryGetProperty("type", out JsonElement tEl) && tEl.ValueKind == JsonValueKind.String
                        ? (tEl.GetString() ?? string.Empty)
                        : string.Empty;
                    int portNum = 0;
                    string portStr = string.Empty;
                    if (proxyEl.TryGetProperty("port", out JsonElement pEl))
                    {
                        if (pEl.ValueKind == JsonValueKind.Number && pEl.TryGetInt32(out int num))
                        {
                            portNum = num;
                            portStr = num.ToString();
                        }
                        else if (pEl.ValueKind == JsonValueKind.String)
                        {
                            portStr = pEl.GetString() ?? string.Empty;
                            int.TryParse(portStr, out portNum);
                        }
                    }

                    s.ConfigProxyDisplay = $"{type}://{host}:{portStr}";
                    s.ConfigPointsToLocal = string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
                                            portNum == ProxyPaths.DefaultPort &&
                                            string.Equals(type, "socks5", StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    s.ConfigProxyDisplay = "null";
                }
            }
        }
        catch
        {
            s.ConfigProxyDisplay = "解析失败";
        }
    }

    private static void DetectAppProcesses(ProxyPaths paths, StatusSnapshot s)
    {
        string appDirPrefix;
        string dllFullPath;
        try
        {
            appDirPrefix = Path.GetFullPath(paths.AppDir).TrimEnd('\\') + "\\";
            dllFullPath = Path.GetFullPath(Path.Combine(paths.AppDir, "version.dll"));
        }
        catch { return; }

        string geminiPrefix = string.Empty;
        try
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            geminiPrefix = Path.GetFullPath(Path.Combine(profile, ".gemini")).TrimEnd('\\') + "\\";
        }
        catch { }

        string[] names = ["Antigravity", "Antigravity IDE", "language_server", "language_server_windows_x64", "agy", "node"];
        int running = 0;
        int injected = 0;

        foreach (string name in names)
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(name); }
            catch { continue; }

            foreach (Process p in procs)
            {
                using (p)
                {
                    string exePath = string.Empty;
                    try { exePath = p.MainModule?.FileName ?? string.Empty; } catch { }
                    if (string.IsNullOrEmpty(exePath)) continue;

                    bool inApp = exePath.StartsWith(appDirPrefix, StringComparison.OrdinalIgnoreCase);
                    bool inGemini = string.Equals(p.ProcessName, "agy", StringComparison.OrdinalIgnoreCase) &&
                                    !string.IsNullOrEmpty(geminiPrefix) &&
                                    exePath.StartsWith(geminiPrefix, StringComparison.OrdinalIgnoreCase);
                    if (!inApp && !inGemini) continue;

                    running++;
                    try
                    {
                        foreach (ProcessModule mod in p.Modules)
                        {
                            if (string.Equals(mod.FileName, dllFullPath, StringComparison.OrdinalIgnoreCase))
                            {
                                injected++;
                                break;
                            }
                        }
                    }
                    catch { }
                }
            }
        }

        s.AppRunningCount = running;
        s.AppInjectedCount = injected;
    }

    private static void DetectShortcuts(StatusSnapshot s)
    {
        try
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            bool d = !string.IsNullOrEmpty(desktop) && (
                File.Exists(Path.Combine(desktop, "Antigravity (代理).lnk")) ||
                File.Exists(Path.Combine(desktop, "Antigravity (Proxy).lnk")));
            bool p = !string.IsNullOrEmpty(programs) && (
                File.Exists(Path.Combine(programs, "Antigravity (代理).lnk")) ||
                File.Exists(Path.Combine(programs, "Antigravity (Proxy).lnk")));
            s.ShortcutsInstalled = d || p;
        }
        catch
        {
            s.ShortcutsInstalled = false;
        }
    }

    private static void ComputeOverall(StatusSnapshot s)
    {
        bool agyActive = s.MihomoRunning || s.VersionDllExists;

        if (s.HostTunActive && agyActive)
        {
            s.Overall = OverallState.ConflictDoubleProxy;
            s.OverallTitle = "警告：宿主机 TUN 与独立代理同时存在（可能套娃）";
            s.OverallDetail = "建议关闭宿主机 TUN 后继续用独立代理，或点击「一键卸载」切回纯宿主机 TUN 模式。";
            return;
        }

        if (s.HostTunActive && !agyActive)
        {
            s.Overall = OverallState.CleanClashTun;
            s.OverallTitle = "宿主机 TUN 纯净模式";
            s.OverallDetail = "未部署上游补丁、独立 mihomo 未运行，Antigravity 直接走宿主机 TUN。";
            return;
        }

        if (s.MihomoRunning && s.PortListening && s.VersionDllExists && s.ConfigPointsToLocal)
        {
            if (s.AppRunningCount == 0)
            {
                s.Overall = OverallState.StandaloneHealthy;
                s.OverallTitle = "独立代理就绪（待启动 Antigravity）";
                s.OverallDetail = "独立 mihomo 与补丁均已就绪，点击「启动独立代理并打开 Antigravity」即可使用。";
            }
            else if (s.AppInjectedCount > 0)
            {
                s.Overall = OverallState.StandaloneHealthy;
                s.OverallTitle = "独立 agy-proxy 运行健康";
                s.OverallDetail = $"出口 {s.CurrentGlobalOutlet}，补丁已注入 {s.AppInjectedCount}/{s.AppRunningCount} 个进程，宿主机无 TUN 冲突。";
            }
            else
            {
                s.Overall = OverallState.WarningPartial;
                s.OverallTitle = "补丁未注入运行中的 Antigravity";
                s.OverallDetail = "检测到 Antigravity 已运行但未加载 version.dll，请退出后通过本工具或「Antigravity (代理)」重启。";
            }
            return;
        }

        if (s.VersionDllExists && !s.MihomoRunning)
        {
            if (s.ConfigJsonExists && !s.ConfigPointsToLocal)
            {
                s.Overall = OverallState.IdleClean;
                s.OverallTitle = "已回退至上游部署状态（独立 mihomo 未运行）";
                s.OverallDetail = $"已恢复上游 config.json ({s.ConfigProxyDisplay}) 并保留 version.dll。需独立代理可点启动，需切宿主机 TUN 请点「一键卸载」。";
                return;
            }
            s.Overall = OverallState.WarningPartial;
            s.OverallTitle = "补丁残留：mihomo 未运行";
            s.OverallDetail = "安装目录仍存在 version.dll 且指向 17897（或缺少配置），但独立 mihomo 未运行；请启动独立代理或点击「一键卸载」。";
            return;
        }

        if (s.MihomoRunning)
        {
            s.Overall = OverallState.WarningPartial;
            s.OverallTitle = "独立 mihomo 运行中，但未完成代理绑定";
            s.OverallDetail = "独立 mihomo (127.0.0.1:17897) 正在运行，但缺少 version.dll、端口未就绪或 config.json 未指向 17897；请重新点击启动或停止独立 Mihomo。";
            return;
        }

        s.Overall = OverallState.IdleClean;
        s.OverallTitle = "已停止（官方纯净状态）";
        s.OverallDetail = "宿主机未开 TUN，独立代理未启动。点击「启动独立代理并打开 Antigravity」即可启用。";
    }

    [GeneratedRegex(@"^(Meta|Mihomo|Clash|utun\d*|tun\d*|sing-tun|FlClash)$", RegexOptions.IgnoreCase)]
    private static partial Regex TunNameRegex();

    [GeneratedRegex(@"(Meta Tunnel|Wintun|Clash.*Tunnel|Mihomo.*Tunnel|Sing-box.*Tunnel)", RegexOptions.IgnoreCase)]
    private static partial Regex TunDescRegex();
}
