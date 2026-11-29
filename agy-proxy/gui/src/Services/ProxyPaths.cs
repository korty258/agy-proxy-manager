using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgyProxyManager.Models;

namespace AgyProxyManager.Services;

public sealed partial class ProxyPaths
{
    public string GuiDir { get; private set; } = string.Empty;
    public string AgyProxyDir { get; private set; } = string.Empty;
    public string RepoRoot { get; private set; } = string.Empty;
    public string AgyMihomoScript { get; private set; } = string.Empty;
    public string UninstallScript { get; private set; } = string.Empty;
    public string DoctorScript { get; private set; } = string.Empty;
    public string MihomoExe { get; private set; } = string.Empty;
    public string BaseConfig { get; private set; } = string.Empty;
    public string ExampleConfig { get; private set; } = string.Empty;
    public string DataDir { get; private set; } = string.Empty;
    public string RuntimeConfig { get; private set; } = string.Empty;
    public string StatePath { get; private set; } = string.Empty;
    public string PreferencesPath { get; private set; } = string.Empty;
    public string PidPath { get; private set; } = string.Empty;
    public string OutLogPath { get; private set; } = string.Empty;
    public string AppDir { get; private set; } = string.Empty;

    public const int DefaultPort = 17897;
    public const int DefaultControlPort = 19188;
    public const int DefaultDnsPort = 17875;

    private ProxyPaths() { }

    public static ProxyPaths Resolve()
    {
        string baseDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        string agyDir = baseDir;
        string repoRoot = baseDir;

        if (Directory.Exists(Path.Combine(baseDir, "agy-proxy")) &&
            File.Exists(Path.Combine(baseDir, "agy-proxy", "agy-mihomo.ps1")))
        {
            repoRoot = baseDir;
            agyDir = Path.Combine(baseDir, "agy-proxy");
        }
        else
        {
            DirectoryInfo? cur = new DirectoryInfo(baseDir);
            for (int depth = 0; depth < 6 && cur is not null; depth++)
            {
                if (File.Exists(Path.Combine(cur.FullName, "agy-mihomo.ps1")))
                {
                    agyDir = cur.FullName;
                    repoRoot = cur.Parent?.FullName ?? cur.FullName;
                    break;
                }
                cur = cur.Parent;
            }
        }

        var p = new ProxyPaths
        {
            GuiDir = baseDir,
            AgyProxyDir = agyDir,
            RepoRoot = repoRoot,
            AgyMihomoScript = Path.Combine(agyDir, "agy-mihomo.ps1"),
            UninstallScript = Path.Combine(agyDir, "uninstall-proxy.ps1"),
            DoctorScript = Path.Combine(repoRoot, "doctor.ps1"),
            MihomoExe = Path.Combine(agyDir, "mihomo", "mihomo-windows-amd64-v3.exe"),
            BaseConfig = Path.Combine(agyDir, "mihomo", "config.yaml"),
            ExampleConfig = Path.Combine(agyDir, "mihomo", "config.example.yaml"),
            DataDir = Path.Combine(agyDir, "data"),
        };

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
        string[] candidates =
        [
            Path.Combine(localAppData, @"Programs\Antigravity"),
            Path.Combine(localAppData, @"Programs\Antigravity IDE"),
            Path.Combine(programFiles, @"Antigravity IDE")
        ];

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

    public UserPreferences LoadPreferences() => LoadPreferencesFrom(PreferencesPath);

    public static UserPreferences LoadPreferencesFrom(string path)
    {
        var prefs = new UserPreferences();
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return prefs;

        try
        {
            string raw = File.ReadAllText(path, Encoding.UTF8);
            using JsonDocument doc = JsonDocument.Parse(raw);
            JsonElement root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("outlet", out JsonElement outletEl) && outletEl.ValueKind == JsonValueKind.String)
                {
                    prefs.Outlet = (outletEl.GetString() ?? string.Empty).Trim();
                }
                if (root.TryGetProperty("mode", out JsonElement modeEl) && modeEl.ValueKind == JsonValueKind.String)
                {
                    string m = (modeEl.GetString() ?? string.Empty).Trim().ToLowerInvariant();
                    if (m is "global" or "rule")
                    {
                        prefs.Mode = m;
                    }
                }
            }
        }
        catch { }
        return prefs;
    }

    public void SavePreferences(string outlet, string mode) => SavePreferencesTo(PreferencesPath, outlet, mode);

    public static void SavePreferencesTo(string path, string outlet, string mode)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string normalizedMode = string.Equals(mode, "rule", StringComparison.OrdinalIgnoreCase) ? "rule" : "global";
            var payload = new Dictionary<string, string>
            {
                ["outlet"] = (outlet ?? string.Empty).Trim(),
                ["mode"] = normalizedMode
            };
            string json = JsonSerializer.Serialize(payload);
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }
        catch { }
    }

    public List<string> ReadAvailableOutlets() => ReadAvailableOutlets(BaseConfig);

    public static List<string> ReadAvailableOutlets(string yamlPath)
    {
        var results = new List<string>();
        if (string.IsNullOrEmpty(yamlPath) || !File.Exists(yamlPath))
        {
            return results;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            string[] lines = File.ReadAllLines(yamlPath, Encoding.UTF8);
            bool inProxies = false;
            bool inGroups = false;
            var nodes = new List<string>();
            var groups = new List<string>();

            Regex rxProxyName = ProxyNameRegex();
            Regex rxGroupName = GroupNameRegex();

            foreach (string line in lines)
            {
                if (ProxiesHeaderRegex().IsMatch(line))
                {
                    inProxies = true;
                    inGroups = false;
                    continue;
                }
                if (GroupsHeaderRegex().IsMatch(line))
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

    [GeneratedRegex(@"^proxies\s*:")]
    private static partial Regex ProxiesHeaderRegex();

    [GeneratedRegex(@"^proxy-groups\s*:")]
    private static partial Regex GroupsHeaderRegex();

    [GeneratedRegex(@"(?:^\s*-\s*name\s*:\s*|\{\s*name\s*:\s*|,\s*name\s*:\s*)""?([^"",}#\r\n]+)""?")]
    private static partial Regex ProxyNameRegex();

    [GeneratedRegex(@"^\s*-\s*name\s*:\s*""?([^""#\r\n]+)""?\s*$")]
    private static partial Regex GroupNameRegex();
}
