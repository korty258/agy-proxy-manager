using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace AgyProxyManager
{
    public enum OverallState
    {
        StandaloneHealthy,
        CleanClashTun,
        ConflictDoubleProxy,
        IdleClean,
        WarningPartial
    }

    public sealed class StatusSnapshot
    {
        public DateTime CollectedAt { get; set; }
        public OverallState Overall { get; set; }
        public string OverallTitle { get; set; }
        public string OverallDetail { get; set; }

        public bool HostTunActive { get; set; }
        public string HostTunSummary { get; set; }

        public bool MihomoRunning { get; set; }
        public int MihomoPid { get; set; }
        public bool PortListening { get; set; }
        public string MihomoVersion { get; set; }
        public string MihomoMode { get; set; }
        public string CurrentGlobalOutlet { get; set; }
        public string ControllerSecret { get; set; }

        public bool VersionDllExists { get; set; }
        public bool ConfigJsonExists { get; set; }
        public string ConfigProxyDisplay { get; set; }
        public bool ConfigPointsToLocal { get; set; }

        public int AppRunningCount { get; set; }
        public int AppInjectedCount { get; set; }
        public bool ShortcutsInstalled { get; set; }

        public StatusSnapshot()
        {
            CollectedAt = DateTime.Now;
            Overall = OverallState.IdleClean;
            OverallTitle = "检测中...";
            OverallDetail = "";
            HostTunSummary = "未开启";
            MihomoVersion = "-";
            MihomoMode = "-";
            CurrentGlobalOutlet = "-";
            ControllerSecret = "";
            ConfigProxyDisplay = "未配置";
        }
    }

    public static class StatusMonitor
    {
        public static StatusSnapshot Collect(ProxyPaths paths)
        {
            StatusSnapshot s = new StatusSnapshot();
            s.CollectedAt = DateTime.Now;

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
                List<string> found = new List<string>();
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    bool nameMatch = Regex.IsMatch(nic.Name ?? "", @"^(Meta|Mihomo|Clash|utun\d*|tun\d*|sing-tun|FlClash)$", RegexOptions.IgnoreCase);
                    bool descMatch = Regex.IsMatch(nic.Description ?? "", @"(Meta Tunnel|Wintun|Clash.*Tunnel|Mihomo.*Tunnel|Sing-box.*Tunnel)", RegexOptions.IgnoreCase);
                    if (nameMatch || descMatch)
                    {
                        found.Add(nic.Name + " (" + nic.Description + ")");
                    }
                }
                if (found.Count > 0)
                {
                    summary = string.Join(", ", found.ToArray());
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
            string summary;
            s.HostTunActive = DetectHostTunNow(out summary);
            s.HostTunSummary = summary;
        }

        private static string ReadControllerSecret(string statePath)
        {
            if (!File.Exists(statePath)) return "";
            try
            {
                string raw = File.ReadAllText(statePath, Encoding.UTF8);
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                Dictionary<string, object> dict = serializer.Deserialize<Dictionary<string, object>>(raw);
                object val;
                if (dict != null && dict.TryGetValue("controllerSecret", out val) && val != null)
                {
                    return val.ToString();
                }
            }
            catch { }
            return "";
        }

        private static void DetectMihomo(ProxyPaths paths, StatusSnapshot s)
        {
            s.PortListening = IsPortListening(ProxyPaths.DefaultPort);

            int pid = FindOwnMihomoPid(paths);
            if (pid > 0)
            {
                s.MihomoRunning = true;
                s.MihomoPid = pid;
            }

            if (s.MihomoRunning)
            {
                QueryMihomoApi(s);
            }
        }

        private static bool IsPortListening(int port)
        {
            try
            {
                IPEndPoint[] endpoints = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
                for (int i = 0; i < endpoints.Length; i++)
                {
                    if (endpoints[i].Port == port)
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static int FindOwnMihomoPid(ProxyPaths paths)
        {
            string expectedExe = "";
            string expectedCfg = "";
            try { expectedExe = Path.GetFullPath(paths.MihomoExe); } catch { }
            try { expectedCfg = Path.GetFullPath(paths.RuntimeConfig); } catch { }

            if (File.Exists(paths.PidPath))
            {
                try
                {
                    string raw = File.ReadAllText(paths.PidPath, Encoding.UTF8).Trim();
                    int parsed;
                    if (int.TryParse(raw, out parsed) && parsed > 0)
                    {
                        if (VerifyOwnMihomoPid(parsed, expectedExe, expectedCfg))
                        {
                            return parsed;
                        }
                    }
                }
                catch { }
            }

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT ProcessId, Name, ExecutablePath, CommandLine FROM Win32_Process WHERE Name LIKE 'mihomo%'"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        try
                        {
                            string exe = Convert.ToString(obj["ExecutablePath"]) ?? "";
                            string cmd = Convert.ToString(obj["CommandLine"]) ?? "";
                            int id = Convert.ToInt32(obj["ProcessId"]);
                            if (string.Equals(exe, expectedExe, StringComparison.OrdinalIgnoreCase) &&
                                cmd.IndexOf(expectedCfg, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                return id;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            return 0;
        }

        private static bool VerifyOwnMihomoPid(int pid, string expectedExe, string expectedCfg)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    if (p.HasExited) return false;
                    if (!p.ProcessName.StartsWith("mihomo", StringComparison.OrdinalIgnoreCase)) return false;
                }
            }
            catch
            {
                return false;
            }

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT ExecutablePath, CommandLine FROM Win32_Process WHERE ProcessId=" + pid))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        string exe = Convert.ToString(obj["ExecutablePath"]) ?? "";
                        string cmd = Convert.ToString(obj["CommandLine"]) ?? "";
                        return string.Equals(exe, expectedExe, StringComparison.OrdinalIgnoreCase) &&
                               cmd.IndexOf(expectedCfg, StringComparison.OrdinalIgnoreCase) >= 0;
                    }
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
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                string verJson = HttpGetLoopback("http://127.0.0.1:" + ProxyPaths.DefaultControlPort + "/version", s.ControllerSecret, 1200);
                if (!string.IsNullOrEmpty(verJson))
                {
                    Dictionary<string, object> d = serializer.Deserialize<Dictionary<string, object>>(verJson);
                    object v;
                    if (d != null && d.TryGetValue("version", out v) && v != null)
                        s.MihomoVersion = v.ToString();
                }

                string cfgJson = HttpGetLoopback("http://127.0.0.1:" + ProxyPaths.DefaultControlPort + "/configs", s.ControllerSecret, 1200);
                if (!string.IsNullOrEmpty(cfgJson))
                {
                    Dictionary<string, object> d = serializer.Deserialize<Dictionary<string, object>>(cfgJson);
                    object m;
                    if (d != null && d.TryGetValue("mode", out m) && m != null)
                        s.MihomoMode = m.ToString();
                }

                string groupPath = string.Equals(s.MihomoMode, "rule", StringComparison.OrdinalIgnoreCase)
                    ? "/proxies/Proxies"
                    : "/proxies/GLOBAL";
                string proxyJson = HttpGetLoopback("http://127.0.0.1:" + ProxyPaths.DefaultControlPort + groupPath, s.ControllerSecret, 1200);
                if (!string.IsNullOrEmpty(proxyJson))
                {
                    Dictionary<string, object> d = serializer.Deserialize<Dictionary<string, object>>(proxyJson);
                    object now;
                    if (d != null && d.TryGetValue("now", out now) && now != null)
                        s.CurrentGlobalOutlet = now.ToString();
                }
            }
            catch { }
        }

        public static string HotSwitchOutlet(string secret, string mode, string targetOutlet)
        {
            string group = string.Equals(mode, "rule", StringComparison.OrdinalIgnoreCase) ? "Proxies" : "GLOBAL";
            string url = "http://127.0.0.1:" + ProxyPaths.DefaultControlPort + "/proxies/" + Uri.EscapeDataString(group);
            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["name"] = targetOutlet;
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            string json = serializer.Serialize(payload);
            byte[] bytes = Encoding.UTF8.GetBytes(json);

            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "PUT";
            req.Proxy = null;
            req.Timeout = 4000;
            req.ContentType = "application/json; charset=utf-8";
            if (!string.IsNullOrEmpty(secret))
            {
                req.Headers["Authorization"] = "Bearer " + secret;
            }
            req.ContentLength = bytes.Length;
            using (Stream st = req.GetRequestStream())
            {
                st.Write(bytes, 0, bytes.Length);
            }
            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    return group + " -> " + targetOutlet + " (HTTP " + (int)resp.StatusCode + ")";
                }
            }
            catch (WebException wex)
            {
                string detail = wex.Message;
                if (wex.Response != null)
                {
                    try
                    {
                        using (Stream respStream = wex.Response.GetResponseStream())
                        using (StreamReader sr = new StreamReader(respStream, Encoding.UTF8))
                        {
                            string body = sr.ReadToEnd().Trim();
                            if (!string.IsNullOrEmpty(body))
                            {
                                detail = detail + " | " + body;
                            }
                        }
                    }
                    catch { }
                }
                throw new InvalidOperationException(detail);
            }
        }

        private static string HttpGetLoopback(string url, string secret, int timeoutMs)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Proxy = null;
            req.Timeout = timeoutMs;
            if (!string.IsNullOrEmpty(secret))
            {
                req.Headers["Authorization"] = "Bearer " + secret;
            }
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                return sr.ReadToEnd();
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
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                Dictionary<string, object> root = serializer.Deserialize<Dictionary<string, object>>(raw);
                object proxyObj;
                if (root != null && root.TryGetValue("proxy", out proxyObj))
                {
                    Dictionary<string, object> p = proxyObj as Dictionary<string, object>;
                    if (p != null)
                    {
                        string host = p.ContainsKey("host") && p["host"] != null ? p["host"].ToString() : "";
                        string portStr = p.ContainsKey("port") && p["port"] != null ? p["port"].ToString() : "";
                        string type = p.ContainsKey("type") && p["type"] != null ? p["type"].ToString() : "";
                        s.ConfigProxyDisplay = type + "://" + host + ":" + portStr;
                        int portNum;
                        s.ConfigPointsToLocal = string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
                                                int.TryParse(portStr, out portNum) &&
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
            string appDirPrefix = "";
            string dllFullPath = "";
            try
            {
                appDirPrefix = Path.GetFullPath(paths.AppDir).TrimEnd('\\') + "\\";
                dllFullPath = Path.GetFullPath(Path.Combine(paths.AppDir, "version.dll"));
            }
            catch { return; }

            string geminiPrefix = "";
            try
            {
                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                geminiPrefix = Path.GetFullPath(Path.Combine(profile, ".gemini")).TrimEnd('\\') + "\\";
            }
            catch { }

            string[] names = new string[] { "Antigravity", "Antigravity IDE", "language_server", "language_server_windows_x64", "agy", "node" };
            int running = 0;
            int injected = 0;

            for (int n = 0; n < names.Length; n++)
            {
                Process[] procs;
                try { procs = Process.GetProcessesByName(names[n]); }
                catch { continue; }

                for (int i = 0; i < procs.Length; i++)
                {
                    Process p = procs[i];
                    try
                    {
                        string exePath = "";
                        try { exePath = p.MainModule != null ? p.MainModule.FileName : ""; } catch { }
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
                    finally
                    {
                        p.Dispose();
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
                    s.OverallDetail = string.Format("出口 {0}，补丁已注入 {1}/{2} 个进程，宿主机无 TUN 冲突。",
                        s.CurrentGlobalOutlet, s.AppInjectedCount, s.AppRunningCount);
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
                    s.OverallDetail = "已恢复上游 config.json (" + s.ConfigProxyDisplay + ") 并保留 version.dll。需独立代理可点启动，需切宿主机 TUN 请点「一键卸载」。";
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
    }
}
