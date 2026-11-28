#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$AntigravityDir = '',
    [switch]$KillApp,
    [switch]$KeepShortcuts,
    [switch]$Yes,
    [switch]$NoPause,
    [switch]$LibraryOnly
)

$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

$Root = $PSScriptRoot
$RepoRoot = Split-Path -Parent $Root
$DataDir = Join-Path $Root 'data'
$StatePath = Join-Path $DataDir 'state.json'
$PidPath = Join-Path $DataDir 'mihomo.pid'
$RuntimeConfig = Join-Path $DataDir 'config.yaml'
$MihomoDir = Join-Path $Root 'mihomo'

function Write-Step([string]$Message) { Write-Host ('[uninstall] ' + $Message) }
function Write-Ok([string]$Message)   { Write-Host ('[uninstall] [OK] ' + $Message) -ForegroundColor Green }
function Write-Warn([string]$Message) { Write-Host ('[uninstall] 注意: ' + $Message) -ForegroundColor Yellow }

function Write-TextAtomic([string]$Path, [string]$Text) {
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $dir -PathType Container)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    $tempPath = $Path + '.tmp-' + [guid]::NewGuid().ToString('N')
    $replaceBackup = $Path + '.replace-' + [guid]::NewGuid().ToString('N')
    try {
        [IO.File]::WriteAllText($tempPath, $Text, (New-Object System.Text.UTF8Encoding($false)))
        if ([IO.File]::Exists($Path)) {
            [IO.File]::Replace($tempPath, $Path, $replaceBackup)
        } else {
            [IO.File]::Move($tempPath, $Path)
        }
    } finally {
        if (Test-Path -LiteralPath $tempPath) { Remove-Item -LiteralPath $tempPath -Force -ErrorAction SilentlyContinue }
        if (Test-Path -LiteralPath $replaceBackup) { Remove-Item -LiteralPath $replaceBackup -Force -ErrorAction SilentlyContinue }
    }
}

function Test-PathInside([string]$Path, [string]$BaseDir) {
    if ([string]::IsNullOrWhiteSpace($Path) -or [string]::IsNullOrWhiteSpace($BaseDir)) { return $false }
    try {
        $fullPath = [IO.Path]::GetFullPath($Path)
        $prefix = [IO.Path]::GetFullPath($BaseDir).TrimEnd('\') + '\'
        return $fullPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)
    } catch {
        return $false
    }
}

function Resolve-TargetAppDir {
    if (-not [string]::IsNullOrWhiteSpace($AntigravityDir)) {
        return $AntigravityDir.Trim()
    }
    $appPathFile = Join-Path $RepoRoot 'app_path.txt'
    if (Test-Path -LiteralPath $appPathFile -PathType Leaf) {
        $saved = (Get-Content -LiteralPath $appPathFile -Raw -Encoding UTF8).Trim().TrimStart([char]0xFEFF)
        if (-not [string]::IsNullOrWhiteSpace($saved)) { return $saved }
    }
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Antigravity'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Antigravity IDE'),
        (Join-Path $env:ProgramFiles 'Antigravity IDE')
    )
    foreach ($candidate in $candidates) {
        if ((Test-Path -LiteralPath (Join-Path $candidate 'Antigravity.exe')) -or
            (Test-Path -LiteralPath (Join-Path $candidate 'Antigravity IDE.exe'))) {
            return $candidate
        }
    }
    return (Join-Path $env:LOCALAPPDATA 'Programs\Antigravity')
}

function Get-TargetAppProcesses([string]$AppDir) {
    $geminiDir = Join-Path $env:USERPROFILE '.gemini'
    $names = @('Antigravity', 'Antigravity IDE', 'language_server', 'language_server_windows_x64', 'agy', 'node')
    $result = @()
    foreach ($proc in @(Get-Process -Name $names -ErrorAction SilentlyContinue)) {
        $path = ''
        try { $path = [string]$proc.Path } catch { }
        if ((Test-PathInside $path $AppDir) -or ($proc.ProcessName -eq 'agy' -and (Test-PathInside $path $geminiDir))) {
            $result += $proc
        }
    }
    return $result
}

function Test-IsProxyShortcut([string]$LnkPath) {
    if ([string]::IsNullOrWhiteSpace($LnkPath) -or -not (Test-Path -LiteralPath $LnkPath -PathType Leaf)) {
        return $false
    }
    $wsh = $null
    $sc = $null
    try {
        $wsh = New-Object -ComObject WScript.Shell
        $sc = $wsh.CreateShortcut($LnkPath)
        $combined = ([string]$sc.TargetPath) + ' ' + ([string]$sc.Arguments)
        return ($combined -match '(?i)(AntigravityLauncher\.exe|agy-mihomo\.ps1|agy-mihomo\.bat)')
    } catch {
        return $false
    } finally {
        if ($sc) { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($sc) }
        if ($wsh) { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($wsh) }
    }
}

function Find-AgyMihomoProcesses([string]$RuntimeConfigPath, [string]$PidFile) {
    $expectedConfig = [IO.Path]::GetFullPath($RuntimeConfigPath)
    $found = @{}
    try {
        $procs = @(Get-CimInstance Win32_Process -Filter "Name like 'mihomo%'" -ErrorAction Stop)
        foreach ($proc in $procs) {
            $cmd = [string]$proc.CommandLine
            if ($cmd -and $cmd.IndexOf($expectedConfig, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                $found[[int]$proc.ProcessId] = $proc
            }
        }
    } catch {
        Write-Warn ('查询 CIM 进程列表失败，将仅核对 PID 文件: ' + $_.Exception.Message)
    }

    if (Test-Path -LiteralPath $PidFile -PathType Leaf) {
        $raw = (Get-Content -LiteralPath $PidFile -Raw -Encoding UTF8 -ErrorAction SilentlyContinue).Trim()
        $parsed = 0
        if ([int]::TryParse($raw, [ref]$parsed) -and -not $found.ContainsKey($parsed)) {
            try {
                $proc = Get-CimInstance Win32_Process -Filter ('ProcessId=' + $parsed) -ErrorAction Stop
                if ($proc -and $proc.Name -like 'mihomo*') {
                    $cmd = [string]$proc.CommandLine
                    if ($cmd -and $cmd.IndexOf($expectedConfig, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                        $found[$parsed] = $proc
                    }
                }
            } catch { }
        }
    }
    return @($found.Keys | Sort-Object)
}

function Stop-TargetAppProcesses([string]$AppDir) {
    $procs = @(Get-TargetAppProcesses $AppDir)
    if ($procs.Count -eq 0) { return }

    $labels = ($procs | ForEach-Object { $_.ProcessName + ' (PID ' + $_.Id + ')' }) -join ', '
    if (-not $KillApp) {
        if (-not [Environment]::UserInteractive -or $Yes) {
            throw ('检测到 Antigravity 相关进程仍在运行，请先关闭或附加 -KillApp 参数: ' + $labels)
        }
        $ans = Read-Host ('检测到运行中的 Antigravity 进程 (' + $procs.Count + ' 个)，是否自动关闭以解除 version.dll 占用？[y/N]')
        if ($ans -notmatch '^\s*[yY]') {
            throw '用户取消：请先手动完全退出 Antigravity 后重试'
        }
    }

    Write-Step '正在请求关闭 Antigravity 窗口...'
    foreach ($p in $procs) {
        try {
            if ($p.MainWindowHandle -ne [IntPtr]::Zero) {
                [void]$p.CloseMainWindow()
            }
        } catch { }
    }
    $deadline = (Get-Date).AddSeconds(3)
    while ((Get-Date) -lt $deadline -and @(Get-TargetAppProcesses $AppDir).Count -gt 0) {
        Start-Sleep -Milliseconds 200
    }
    foreach ($p in @(Get-TargetAppProcesses $AppDir)) {
        try { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue } catch { }
    }
    $deadline2 = (Get-Date).AddSeconds(3)
    while ((Get-Date) -lt $deadline2 -and @(Get-TargetAppProcesses $AppDir).Count -gt 0) {
        Start-Sleep -Milliseconds 200
    }
    $remaining = @(Get-TargetAppProcesses $AppDir)
    if ($remaining.Count -gt 0) {
        $remLabels = ($remaining | ForEach-Object { $_.ProcessName + ' (PID ' + $_.Id + ')' }) -join ', '
        throw ('无法完全关闭以下进程: ' + $remLabels)
    }
    Write-Ok 'Antigravity 相关进程已全部退出'
}

function Reset-AgyProxyState {
    $stateObj = $null
    if (Test-Path -LiteralPath $StatePath -PathType Leaf) {
        try {
            $stateObj = Get-Content -LiteralPath $StatePath -Raw -Encoding UTF8 | ConvertFrom-Json
        } catch {
            $stateObj = $null
        }
    }
    if ($null -eq $stateObj) { $stateObj = [pscustomobject]@{} }
    if (-not $stateObj.PSObject.Properties['controllerSecret'] -or -not $stateObj.controllerSecret) {
        $stateObj | Add-Member -NotePropertyName controllerSecret -NotePropertyValue ([guid]::NewGuid().ToString('N')) -Force
    }
    $stateObj | Add-Member -NotePropertyName originalProxy -NotePropertyValue $null -Force
    $stateObj | Add-Member -NotePropertyName configManaged -NotePropertyValue $false -Force
    $stateObj | Add-Member -NotePropertyName originalProxyExists -NotePropertyValue $false -Force
    Write-TextAtomic $StatePath ($stateObj | ConvertTo-Json -Depth 20)

    foreach ($staleName in @('antigravity-config.bak.json', 'antigravity-config.managed.json', 'antigravity-config.last.json')) {
        $stalePath = Join-Path $DataDir $staleName
        if (Test-Path -LiteralPath $stalePath -PathType Leaf) {
            Remove-Item -LiteralPath $stalePath -Force -ErrorAction SilentlyContinue
        }
    }
    Write-Ok '已重置 agy-proxy 状态并清理过期配置快照（保留 agy-proxy\mihomo）'
}

function Get-ShortcutDirectories {
    return @(
        [Environment]::GetFolderPath('Desktop'),
        [Environment]::GetFolderPath('Programs'),
        (Join-Path $env:APPDATA 'Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar')
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and (Test-Path -LiteralPath $_ -PathType Container) }
}

function Invoke-UninstallProxy {
    $appDir = Resolve-TargetAppDir
    Write-Step ('目标安装目录: ' + $appDir)

    if (-not $Yes -and [Environment]::UserInteractive) {
        $confirm = Read-Host '确认一键卸载上游代理补丁、停止独立 mihomo 并清理代理快捷方式（官方快捷方式不受影响）？[Y/n]'
        if (-not [string]::IsNullOrWhiteSpace($confirm) -and $confirm -notmatch '^\s*[yY]') {
            Write-Step '已取消卸载'
            return
        }
    }

    Stop-TargetAppProcesses $appDir

    $mihomoPids = @(Find-AgyMihomoProcesses -RuntimeConfigPath $RuntimeConfig -PidFile $PidPath)
    foreach ($mpid in $mihomoPids) {
        Stop-Process -Id $mpid -Force -ErrorAction SilentlyContinue
        $waitEnd = (Get-Date).AddSeconds(5)
        while ((Get-Date) -lt $waitEnd -and (Get-Process -Id $mpid -ErrorAction SilentlyContinue)) {
            Start-Sleep -Milliseconds 150
        }
        if (Get-Process -Id $mpid -ErrorAction SilentlyContinue) {
            throw ('无法停止 agy-proxy 的 mihomo 进程 (PID ' + $mpid + ')')
        }
        Write-Ok ('已停止 agy-proxy mihomo 实例 (PID ' + $mpid + ')')
    }
    if (Test-Path -LiteralPath $PidPath -PathType Leaf) {
        Remove-Item -LiteralPath $PidPath -Force -ErrorAction SilentlyContinue
    }
    if ($mihomoPids.Count -eq 0) {
        Write-Step '未发现运行中的 agy-proxy mihomo 实例'
    }

    Reset-AgyProxyState

    $removedFiles = 0
    if (Test-Path -LiteralPath $appDir -PathType Container) {
        foreach ($name in @('version.dll', 'config.json', 'antigravity-proxy.vsix')) {
            $p = Join-Path $appDir $name
            if (Test-Path -LiteralPath $p -PathType Leaf) {
                Remove-Item -LiteralPath $p -Force
                $removedFiles++
                Write-Ok ('已删除: ' + $p)
            }
        }
        $logsDir = Join-Path $appDir 'logs'
        if (Test-Path -LiteralPath $logsDir -PathType Container) {
            foreach ($logItem in @(Get-ChildItem -LiteralPath $logsDir -Filter 'proxy*.log' -File -ErrorAction SilentlyContinue)) {
                Remove-Item -LiteralPath $logItem.FullName -Force -ErrorAction SilentlyContinue
                $removedFiles++
            }
        }
        $dllStillExists = Test-Path -LiteralPath (Join-Path $appDir 'version.dll') -PathType Leaf
        if ($dllStillExists) {
            throw ('version.dll 仍然存在（可能被其他进程占用）: ' + (Join-Path $appDir 'version.dll'))
        }
    } else {
        Write-Warn ('安装目录不存在，跳过文件清理: ' + $appDir)
    }
    if ($removedFiles -eq 0) {
        Write-Step '安装目录中无上游补丁残留文件'
    }

    $removedShortcuts = 0
    $preservedOfficial = 0
    if (-not $KeepShortcuts) {
        $shortcutDirs = @(Get-ShortcutDirectories)

        foreach ($sDir in $shortcutDirs) {
            foreach ($lnk in @(Get-ChildItem -LiteralPath $sDir -Filter '*Antigravity*.lnk' -File -ErrorAction SilentlyContinue)) {
                if (Test-IsProxyShortcut $lnk.FullName) {
                    Remove-Item -LiteralPath $lnk.FullName -Force
                    $removedShortcuts++
                    Write-Ok ('已清理代理快捷方式: ' + $lnk.FullName)
                } else {
                    $preservedOfficial++
                }
            }
        }
    }

    Write-Host ''
    Write-Host '================ 卸载自检结果 ================' -ForegroundColor Cyan
    Write-Ok ('version.dll 已移除: ' + (-not (Test-Path -LiteralPath (Join-Path $appDir 'version.dll'))))
    Write-Ok ('agy-proxy mihomo 已停止: ' + (@(Find-AgyMihomoProcesses -RuntimeConfigPath $RuntimeConfig -PidFile $PidPath).Count -eq 0))
    Write-Ok ('已清理代理快捷方式: ' + $removedShortcuts + ' 个（保留官方快捷方式 ' + $preservedOfficial + ' 个）')
    Write-Step '现在可开启宿主机 TUN（如 Clash Verge TUN），并通过官方「Antigravity」入口启动纯净客户端。'
    Write-Step '之后若需切回独立代理，可运行 agy-proxy\agy-mihomo.bat install-shortcuts 与 start -Launch。'
}

if ($LibraryOnly) { return }

try {
    Invoke-UninstallProxy
} catch {
    Write-Host ('[uninstall] 失败: ' + $_.Exception.Message) -ForegroundColor Red
    if (-not $NoPause -and -not $Yes -and [Environment]::UserInteractive) {
        Read-Host '按回车键退出'
    }
    exit 1
}
