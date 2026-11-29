namespace AgyProxyManager.Models;

public enum OverallState
{
    StandaloneHealthy,
    CleanClashTun,
    ConflictDoubleProxy,
    IdleClean,
    WarningPartial
}

public sealed class UserPreferences
{
    public string Outlet { get; set; } = string.Empty;
    public string Mode { get; set; } = "global";
}

public sealed class StatusSnapshot
{
    public DateTime CollectedAt { get; set; } = DateTime.Now;
    public OverallState Overall { get; set; } = OverallState.IdleClean;
    public string OverallTitle { get; set; } = "检测中...";
    public string OverallDetail { get; set; } = string.Empty;

    public bool HostTunActive { get; set; }
    public string HostTunSummary { get; set; } = "未开启";

    public bool MihomoRunning { get; set; }
    public int MihomoPid { get; set; }
    public bool PortListening { get; set; }
    public string MihomoVersion { get; set; } = "-";
    public string MihomoMode { get; set; } = "-";
    public string CurrentGlobalOutlet { get; set; } = "-";
    public string ControllerSecret { get; set; } = string.Empty;

    public bool VersionDllExists { get; set; }
    public bool ConfigJsonExists { get; set; }
    public string ConfigProxyDisplay { get; set; } = "未配置";
    public bool ConfigPointsToLocal { get; set; }

    public int AppRunningCount { get; set; }
    public int AppInjectedCount { get; set; }
    public bool ShortcutsInstalled { get; set; }
}
