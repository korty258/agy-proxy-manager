using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace AgyProxyManager
{
    public sealed class UserPreferences
    {
        public string Outlet { get; set; }
        public string Mode { get; set; }

        public UserPreferences()
        {
            Outlet = "";
            Mode = "global";
        }
    }

    public sealed class ProxyPaths
    {
        public string GuiDir { get; private set; }
        public string AgyProxyDir { get; private set; }
        public string RepoRoot { get; private set; }
        public string AgyMihomoScript { get; private set; }
        public string UninstallScript { get; private set; }
        public string DoctorScript { get; private set; }
        public string MihomoExe { get; private set; }
        public string BaseConfig { get; private set; }
        public string ExampleConfig { get; private set; }
        public string DataDir { get; private set; }
        public string RuntimeConfig { get; private set; }
        public string StatePath { get; private set; }
        public string PreferencesPath { get; private set; }
        public string PidPath { get; private set; }
        public string OutLogPath { get; private set; }
        public string AppDir { get; private set; }

        public const int DefaultPort = 17897;
        public const int DefaultControlPort = 19188;
        public const int DefaultDnsPort = 17875;

        private ProxyPaths() { }

        public static ProxyPaths Resolve()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            string agyDir = exeDir;
            string repoRoot = exeDir;

            DirectoryInfo di = new DirectoryInfo(exeDir);
            if (File.Exists(Path.Combine(exeDir, "agy-mihomo.ps1")))
            {
                agyDir = exeDir;
                repoRoot = di.Parent != null ? di.Parent.FullName : exeDir;
            }
            else if (di.Parent != null && File.Exists(Path.Combine(di.Parent.FullName, "agy-mihomo.ps1")))
            {
                agyDir = di.Parent.FullName;
                repoRoot = di.Parent.Parent != null ? di.Parent.Parent.FullName : di.Parent.FullName;
            }
            else if (Directory.Exists(Path.Combine(exeDir, "agy-proxy")) &&
                     File.Exists(Path.Combine(exeDir, "agy-proxy", "agy-mihomo.ps1")))
            {
                repoRoot = exeDir;
                agyDir = Path.Combine(exeDir, "agy-proxy");
            }

            ProxyPaths p = new ProxyPaths();
            p.GuiDir = exeDir;
            p.AgyProxyDir = agyDir;
            p.RepoRoot = repoRoot;
            p.AgyMihomoScript = Path.Combine(agyDir, "agy-mihomo.ps1");
            p.UninstallScript = Path.Combine(agyDir, "uninstall-proxy.ps1");
            p.DoctorScript = Path.Combine(repoRoot, "doctor.ps1");
            p.MihomoExe = Path.Combine(agyDir, "mihomo", "mihomo-windows-amd64-v3.exe");
            p.BaseConfig = Path.Combine(agyDir, "mihomo", "config.yaml");
            p.ExampleConfig = Path.Combine(agyDir, "mihomo", "config.example.yaml");
            p.DataDir = Path.Combine(agyDir, "data");
            p.RuntimeConfig = Path.Combine(p.DataDir, "config.yaml");
            p.StatePath = Path.Combine(p.DataDir, "state.json");
            p.PreferencesPath = Path.Combine(p.DataDir, "preferences.json");
            p.PidPath = Path.Combine(p.DataDir, "mihomo.pid");
            p.OutLogPath = Path.Combine(p.DataDir, "logs", "mihomo.out.log");
            p.AppDir = ResolveAppDir(repoRoot);
            return p;
        }

        private static string ResolveAppDir(string repoRoot)
        {
            string appPathFile = Path.Combine(repoRoot, "app_path.txt");
            if (File.Exists(appPathFile))
            {
                try
                {
                    string raw = File.ReadAllText(appPathFile, Encoding.UTF8).Trim().TrimStart('\uFEFF');
                    if (!string.IsNullOrEmpty(raw))
                    {
                        return raw;
                    }
                }
                catch { }
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string[] candidates = new string[]
            {
                Path.Combine(localAppData, @"Programs\Antigravity"),
                Path.Combine(localAppData, @"Programs\Antigravity IDE"),
                Path.Combine(programFiles, @"Antigravity IDE")
            };

            foreach (string c in candidates)
            {
                if (File.Exists(Path.Combine(c, "Antigravity.exe")) ||
                    File.Exists(Path.Combine(c, "Antigravity IDE.exe")))
                {
                    return c;
                }
            }

            return Path.Combine(localAppData, @"Programs\Antigravity");
        }

        public UserPreferences LoadPreferences()
        {
            return LoadPreferencesFrom(PreferencesPath);
        }

        public static UserPreferences LoadPreferencesFrom(string path)
        {
            UserPreferences prefs = new UserPreferences();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return prefs;
            try
            {
                string raw = File.ReadAllText(path, Encoding.UTF8);
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                Dictionary<string, object> dict = serializer.Deserialize<Dictionary<string, object>>(raw);
                if (dict != null)
                {
                    object val;
                    if (dict.TryGetValue("outlet", out val) && val != null)
                    {
                        prefs.Outlet = val.ToString().Trim();
                    }
                    if (dict.TryGetValue("mode", out val) && val != null)
                    {
                        string m = val.ToString().Trim().ToLowerInvariant();
                        if (m == "global" || m == "rule")
                        {
                            prefs.Mode = m;
                        }
                    }
                }
            }
            catch { }
            return prefs;
        }

        public void SavePreferences(string outlet, string mode)
        {
            SavePreferencesTo(PreferencesPath, outlet, mode);
        }

        public static void SavePreferencesTo(string path, string outlet, string mode)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                string normalizedMode = string.Equals(mode, "rule", StringComparison.OrdinalIgnoreCase) ? "rule" : "global";
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["outlet"] = (outlet ?? "").Trim();
                payload["mode"] = normalizedMode;
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                string json = serializer.Serialize(payload);
                File.WriteAllText(path, json, new UTF8Encoding(false));
            }
            catch { }
        }

        public List<string> ReadAvailableOutlets()
        {
            return ReadAvailableOutlets(BaseConfig);
        }

        public static List<string> ReadAvailableOutlets(string yamlPath)
        {
            List<string> results = new List<string>();
            if (string.IsNullOrEmpty(yamlPath) || !File.Exists(yamlPath))
            {
                return results;
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                string[] lines = File.ReadAllLines(yamlPath, Encoding.UTF8);
                bool inProxies = false;
                bool inGroups = false;
                List<string> nodes = new List<string>();
                List<string> groups = new List<string>();

                Regex rxProxyName = new Regex(@"(?:^\s*-\s*name\s*:\s*|\{\s*name\s*:\s*|,\s*name\s*:\s*)""?([^"",}#\r\n]+)""?");
                Regex rxGroupName = new Regex(@"^\s*-\s*name\s*:\s*""?([^""#\r\n]+)""?\s*$");

                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (Regex.IsMatch(line, @"^proxies\s*:"))
                    {
                        inProxies = true;
                        inGroups = false;
                        continue;
                    }
                    if (Regex.IsMatch(line, @"^proxy-groups\s*:"))
                    {
                        inGroups = true;
                        inProxies = false;
                        continue;
                    }
                    if (line.Length > 0 && !char.IsWhiteSpace(line[0]) && line[0] != '#')
                    {
                        inProxies = false;
                        inGroups = false;
                        continue;
                    }

                    if (inProxies)
                    {
                        Match m = rxProxyName.Match(line);
                        if (m.Success)
                        {
                            string name = m.Groups[1].Value.Trim().Trim('\'', '"');
                            if (!string.IsNullOrEmpty(name) && seen.Add(name))
                            {
                                nodes.Add(name);
                            }
                        }
                    }
                    else if (inGroups)
                    {
                        Match m = rxGroupName.Match(line);
                        if (m.Success)
                        {
                            string name = m.Groups[1].Value.Trim().Trim('\'', '"');
                            if (!string.IsNullOrEmpty(name) && seen.Add(name))
                            {
                                groups.Add(name);
                            }
                        }
                    }
                }

                results.AddRange(nodes);
                results.AddRange(groups);
            }
            catch { }

            return results;
        }
    }
}
