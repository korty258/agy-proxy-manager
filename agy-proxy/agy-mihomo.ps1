#requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet('menu', 'start', 'stop', 'restart', 'status', 'install-shortcuts')]
    [string]$Action = 'menu',
    [ValidateRange(1, 65535)]
    [int]$Port = 17897,
    [ValidateRange(1, 65535)]
    [int]$ControlPort = 19188,
    [ValidateRange(1, 65535)]
    [int]$DnsPort = 17875,
    [ValidateSet('rule', 'global')]
    [string]$Mode = 'global',
    [string]$Outlet = '',
    [string]$MihomoExe = '',
    [string]$BaseConfig = '',
    [string]$AntigravityDir = '',
    [string[]]$LaunchArgs = @(),
    [switch]$SkipConfig,
    [switch]$Launch,
    [switch]$AllowHostTun,
    [switch]$NoMessageBox
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

$Root = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($MihomoExe)) { $MihomoExe = Join-Path $Root 'mihomo\mihomo-windows-amd64-v3.exe' }
if ([string]::IsNullOrWhiteSpace($BaseConfig)) { $BaseConfig = Join-Path $Root 'mihomo\config.yaml' }
$DataDir = Join-Path $Root 'data'
$LogDir = Join-Path $DataDir 'logs'
$RuntimeConfig = Join-Path $DataDir 'config.yaml'
$StatePath = Join-Path $DataDir 'state.json'
$PreferencesPath = Join-Path $DataDir 'preferences.json'
$PidPath = Join-Path $DataDir 'mihomo.pid'
$OutLog = Join-Path $LogDir 'mihomo.out.log'
$ErrLog = Join-Path $LogDir 'mihomo.err.log'
$script:Secret = ''

function Write-Step([string]$Message) { Write-Host ("[agy-mihomo] " + $Message) }
function Write-Warn([string]$Message) { Write-Host ("[agy-mihomo] 注意: " + $Message) -ForegroundColor Yellow }

function Ensure-Dirs {
    foreach ($d in @($DataDir, $LogDir)) {
        if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
    }
}

function Write-TextAtomic([string]$Path, [string]$Text) {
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

function New-State {
    $state = $null
    if (Test-Path -LiteralPath $StatePath) {
        try { $state = Get-Content -LiteralPath $StatePath -Raw -Encoding UTF8 | ConvertFrom-Json } catch {
            throw ('状态文件损坏，未覆盖原文件；请检查 ' + $StatePath + '。原始错误: ' + $_.Exception.Message)
        }
    }
    if ($null -eq $state) { $state = [pscustomobject]@{} }
    if (-not $state.PSObject.Properties['controllerSecret'] -or -not $state.controllerSecret) {
        $state | Add-Member -NotePropertyName controllerSecret -NotePropertyValue ([guid]::NewGuid().ToString('N')) -Force
    }
    if (-not $state.PSObject.Properties['originalProxy']) {
        $state | Add-Member -NotePropertyName originalProxy -NotePropertyValue $null -Force
    }
    if (-not $state.PSObject.Properties['configManaged']) {
        $state | Add-Member -NotePropertyName configManaged -NotePropertyValue ([bool]($null -ne $state.originalProxy)) -Force
    }
    if (-not $state.PSObject.Properties['originalProxyExists']) {
        $state | Add-Member -NotePropertyName originalProxyExists -NotePropertyValue ([bool]($null -ne $state.originalProxy)) -Force
    }
    return $state
}

function Save-State($State) {
    Write-TextAtomic $StatePath ($State | ConvertTo-Json -Depth 20)
}

function Resolve-PreferredOutlet {
    if (-not [string]::IsNullOrWhiteSpace($Outlet)) {
        return $Outlet.Trim()
    }
    if (Test-Path -LiteralPath $PreferencesPath -PathType Leaf) {
        try {
            $prefs = Get-Content -LiteralPath $PreferencesPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($prefs -and $prefs.PSObject.Properties['outlet'] -and -not [string]::IsNullOrWhiteSpace([string]$prefs.outlet)) {
                return ([string]$prefs.outlet).Trim()
            }
        } catch { }
    }
    return ''
}

function Select-AutoOutlet([object[]]$Candidates) {
    $skip = @('DIRECT', 'REJECT', 'REJECT-DROP', 'PASS', 'COMPATIBLE', 'GLOBAL')
    foreach ($item in @($Candidates)) {
        $name = [string]$item
        if (-not [string]::IsNullOrWhiteSpace($name) -and ($skip -notcontains $name)) {
            return $name
        }
    }
    if ($Candidates.Count -gt 0) { return [string]$Candidates[0] }
    return ''
}

function Set-TopValue {
    param([string]$Text, [string]$Key, [string]$Value)
    $pattern = '(?m)^' + [regex]::Escape($Key) + ':[^\r\n]*'
    if ([regex]::IsMatch($Text, $pattern)) {
        return [regex]::Replace($Text, $pattern, ($Key + ': ' + $Value))
    }
    if ([regex]::IsMatch($Text, '(?m)^mixed-port:[^\r\n]*')) {
        return [regex]::Replace($Text, '(?m)^mixed-port:[^\r\n]*', ('$0' + "`r`n" + $Key + ': ' + $Value))
    }
    return ($Key + ': ' + $Value + "`r`n" + $Text)
}

function Set-SectionValue {
    param([string]$Text, [string]$Section, [string]$Key, [string]$Value)
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.AddRange([string[]]($Text -split "`r?`n"))
    $start = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match ('^' + [regex]::Escape($Section) + ':\s*(?:#.*)?$')) { $start = $i; break }
    }
    if ($start -lt 0) {
        $lines.Add($Section + ':')
        $lines.Add('  ' + $Key + ': ' + $Value)
        return ($lines -join "`r`n")
    }
    $done = $false
    for ($i = $start + 1; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^\S') { break }
        if (-not $done -and $lines[$i] -match ('^(\s+)' + [regex]::Escape($Key) + ':')) {
            $indent = $Matches[1]
            $lines[$i] = $indent + $Key + ': ' + $Value
            $done = $true
            break
        }
    }
    if (-not $done) { $lines.Insert($start + 1, '  ' + $Key + ': ' + $Value) }
    return ($lines -join "`r`n")
}

function New-RuntimeConfig([string]$Secret) {
    if (-not (Test-Path -LiteralPath $BaseConfig)) {
        throw ('基础配置不存在: ' + $BaseConfig + '（请复制 agy-proxy\mihomo\config.example.yaml 为 config.yaml 并填入你的节点配置）')
    }
    $text = Get-Content -LiteralPath $BaseConfig -Raw -Encoding UTF8
    if ($text -match '(?m)^listeners\s*:') {
        throw '基础配置包含 listeners；为避免遗留额外监听，请先改用普通 mixed-port 配置'
    }
    foreach ($section in @('tun', 'dns')) {
        if ($text -match ('(?m)^' + [regex]::Escape($section) + ':[ \t]*[^\s#]')) {
            throw ('基础配置的 ' + $section + ' 使用行内写法，无法安全改写；请改为块式 YAML')
        }
    }
    $text = Set-TopValue $text 'mixed-port' ([string]$Port)
    $text = Set-TopValue $text 'bind-address' '127.0.0.1'
    $text = Set-TopValue $text 'allow-lan' 'false'
    $text = Set-TopValue $text 'mode' $Mode
    $text = Set-TopValue $text 'log-level' 'info'
    $text = Set-TopValue $text 'keep-alive-idle' '15'
    $text = Set-TopValue $text 'keep-alive-interval' '15'
    $text = Set-TopValue $text 'external-controller' ('127.0.0.1:' + $ControlPort)
    $text = Set-TopValue $text 'secret' $Secret
    foreach ($k in @('port', 'socks-port', 'http-port', 'redir-port', 'tproxy-port')) {
        if ($text -match ('(?m)^' + [regex]::Escape($k) + ':')) { $text = Set-TopValue $text $k '0' }
    }
    # 只允许本机、无 TUN：保证不接管系统流量；关闭 mihomo 侧 FakeIP 并消除 proxy-server-nameserver 自回环
    $text = Set-SectionValue $text 'tun' 'enable' 'false'
    $text = Set-SectionValue $text 'dns' 'listen' ('127.0.0.1:' + $DnsPort)
    $text = Set-SectionValue $text 'dns' 'enhanced-mode' 'redir-host'
    $text = [regex]::Replace($text, 'udp://127\.0\.0\.1:\d+', '223.5.5.5')
    if ($text -notmatch '(?m)^allow-lan:\s*false\s*$' -or
        $text -notmatch '(?m)^bind-address:\s*127\.0\.0\.1\s*$' -or
        $text -notmatch ('(?m)^external-controller:\s*127\.0\.0\.1:' + $ControlPort + '\s*$') -or
        $text -notmatch '(?m)^\s+enhanced-mode:\s*redir-host\s*$' -or
        $text -match 'udp://127\.0\.0\.1:') {
        throw '运行时配置的回环监听与 DNS 安全校验失败'
    }
    Write-TextAtomic $RuntimeConfig $text
}

function Update-GeoFiles {
    $srcDir = Split-Path -Parent $BaseConfig
    foreach ($name in @('geoip.dat', 'geosite.dat')) {
        $src = Join-Path $srcDir $name
        $dst = Join-Path $DataDir $name
        if (Test-Path -LiteralPath $src) {
            $needCopy = $true
            if (Test-Path -LiteralPath $dst) {
                $needCopy = (Get-Item -LiteralPath $src).LastWriteTimeUtc -gt (Get-Item -LiteralPath $dst).LastWriteTimeUtc
            }
            if ($needCopy) { Copy-Item -LiteralPath $src -Destination $dst -Force }
        }
    }
}

function Test-RuntimeConfig {
    $out = & $MihomoExe -t -d $DataDir -f $RuntimeConfig 2>&1
    if ($LASTEXITCODE -ne 0) { throw ('配置校验失败:' + [Environment]::NewLine + (($out | Out-String).Trim())) }
}

function Test-OwnMihomoProcess([int]$Id) {
    if ($Id -le 0) { return $false }
    try {
        $proc = Get-CimInstance Win32_Process -Filter ('ProcessId=' + $Id) -ErrorAction Stop
        if (-not $proc -or $proc.Name -notlike 'mihomo*') { return $false }
        $expectedExe = [IO.Path]::GetFullPath($MihomoExe)
        $expectedConfig = [IO.Path]::GetFullPath($RuntimeConfig)
        $actualExe = ''
        try { $actualExe = [IO.Path]::GetFullPath([string]$proc.ExecutablePath) } catch { $actualExe = [string]$proc.ExecutablePath }
        if ($actualExe -ine $expectedExe) { return $false }
        $commandLine = [string]$proc.CommandLine
        return ($commandLine.IndexOf($expectedConfig, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
                $commandLine.IndexOf($RuntimeConfig, [StringComparison]::OrdinalIgnoreCase) -ge 0)
    } catch {
        return $false
    }
}

function Get-RunningPid {
    if (Test-Path -LiteralPath $PidPath) {
        $raw = (Get-Content -LiteralPath $PidPath -Raw -ErrorAction SilentlyContinue).Trim()
        $parsed = 0
        if ([int]::TryParse($raw, [ref]$parsed) -and (Test-OwnMihomoProcess $parsed)) { return $parsed }
    }
    $listeners = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
    foreach ($listener in @($listeners)) {
        if (Test-OwnMihomoProcess ([int]$listener.OwningProcess)) { return [int]$listener.OwningProcess }
    }
    return 0
}

function Stop-Instance {
    $procId = Get-RunningPid
    if (-not $procId) {
        if (Test-Path -LiteralPath $PidPath) { Remove-Item -LiteralPath $PidPath -Force -ErrorAction SilentlyContinue }
        $other = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($other) { Write-Warn ('端口 ' + $Port + ' 由其他进程占用，未执行终止') }
        Write-Step '本实例 mihomo 未在运行'
        return $false
    }
    if (-not (Test-OwnMihomoProcess $procId)) { throw '进程归属已变化，拒绝终止' }
    Stop-Process -Id $procId -Force -ErrorAction Stop
    $deadline = (Get-Date).AddSeconds(5)
    while ((Get-Date) -lt $deadline -and (Test-OwnMihomoProcess $procId)) {
        Start-Sleep -Milliseconds 200
    }
    if (Test-OwnMihomoProcess $procId) { throw ('mihomo 进程仍未退出 (PID ' + $procId + ')') }
    if (Test-Path -LiteralPath $PidPath) { Remove-Item -LiteralPath $PidPath -Force -ErrorAction SilentlyContinue }
    Write-Step ('已停止本实例 mihomo (PID ' + $procId + ')')
    return $true
}

function Start-Instance {
    $old = Get-RunningPid
    if ($old) { Stop-Instance | Out-Null; Start-Sleep -Milliseconds 300 }
    foreach ($targetPort in @($Port, $ControlPort, $DnsPort) | Select-Object -Unique) {
        $listener = Get-NetTCPConnection -LocalPort $targetPort -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($listener) {
            $owner = Get-Process -Id $listener.OwningProcess -ErrorAction SilentlyContinue
            $name = if ($owner) { $owner.ProcessName + ' (PID ' + $owner.Id + ')' } else { 'PID ' + $listener.OwningProcess }
            throw ('TCP 端口 ' + $targetPort + ' 已被 ' + $name + ' 占用')
        }
    }
    if (Get-NetUDPEndpoint -LocalPort $DnsPort -ErrorAction SilentlyContinue) {
        throw ('UDP 端口 ' + $DnsPort + ' 已被占用')
    }
    $argString = '-d "{0}" -f "{1}"' -f $DataDir, $RuntimeConfig
    $proc = Start-Process -FilePath $MihomoExe -ArgumentList $argString -WorkingDirectory $DataDir -WindowStyle Hidden -RedirectStandardOutput $OutLog -RedirectStandardError $ErrLog -PassThru
    Write-TextAtomic $PidPath ([string]$proc.Id)
    $headers = @{ Authorization = 'Bearer ' + $script:Secret }
    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $deadline) {
        if ($proc.HasExited) { break }
        try {
            $null = Invoke-RestMethod -Uri ('http://127.0.0.1:' + $ControlPort + '/version') -Headers $headers -TimeoutSec 2
            if (-not $proc.HasExited) { return $proc }
            break
        } catch {
            Start-Sleep -Milliseconds 300
        }
    }
    $tail = ''
    if (Test-Path -LiteralPath $ErrLog) { $tail = (Get-Content -LiteralPath $ErrLog -Tail 20 -ErrorAction SilentlyContinue | Out-String).Trim() }
    if (Test-OwnMihomoProcess $proc.Id) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $PidPath) { Remove-Item -LiteralPath $PidPath -Force -ErrorAction SilentlyContinue }
    throw ('mihomo 启动失败。' + [Environment]::NewLine + $tail)
}

function Get-ApiJson([string]$Path) {
    $resp = Invoke-WebRequest -Uri ('http://127.0.0.1:' + $ControlPort + $Path) -Headers @{ Authorization = 'Bearer ' + $script:Secret } -UseBasicParsing -TimeoutSec 5
    $text = [Text.Encoding]::UTF8.GetString($resp.RawContentStream.ToArray())
    return ($text | ConvertFrom-Json)
}

function Set-Selection([string]$Group, [string]$Target) {
    $uri = 'http://127.0.0.1:' + $ControlPort + '/proxies/' + [Uri]::EscapeDataString($Group)
    $body = @{ name = $Target } | ConvertTo-Json -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($body)
    try {
        Invoke-RestMethod -Method Put -Uri $uri -Headers @{ Authorization = 'Bearer ' + $script:Secret } -ContentType 'application/json' -Body $bytes -TimeoutSec 5 | Out-Null
        Write-Step ('路由 ' + $Group + ' -> ' + $Target)
    } catch {
        throw ('设置路由 ' + $Group + ' -> ' + $Target + ' 失败: ' + $_.Exception.Message)
    }
}

function Apply-Selections {
    try {
        $map = Get-ApiJson '/proxies'
    } catch {
        throw ('读取代理组失败: ' + $_.Exception.Message)
    }
    $names = $map.proxies.PSObject.Properties.Name
    $desiredOutlet = Resolve-PreferredOutlet

    if ($Mode -eq 'global') {
        if ($names -notcontains 'GLOBAL') {
            throw '全局模式缺少 GLOBAL 代理组'
        }
        $allGlobal = @($map.proxies.GLOBAL.all)
        if ([string]::IsNullOrWhiteSpace($desiredOutlet)) {
            $desiredOutlet = Select-AutoOutlet $allGlobal
            if ([string]::IsNullOrWhiteSpace($desiredOutlet)) {
                throw 'GLOBAL 组内没有可用代理出口，请检查 agy-proxy\mihomo\config.yaml'
            }
            Write-Step ('未指定出口节点，已自动选择: ' + $desiredOutlet)
        } elseif ($allGlobal -notcontains $desiredOutlet) {
            throw ('全局模式需要在 GLOBAL 组内找到出口 "' + $desiredOutlet + '"，请检查 -Outlet 或 config.yaml')
        }
        Set-Selection 'GLOBAL' $desiredOutlet
        return
    }

    if ($names -notcontains 'Proxies') { throw '规则模式缺少 Proxies 代理组' }
    $allProxies = @($map.proxies.Proxies.all)
    if ([string]::IsNullOrWhiteSpace($desiredOutlet)) {
        $desiredOutlet = Select-AutoOutlet $allProxies
        if ([string]::IsNullOrWhiteSpace($desiredOutlet)) {
            throw 'Proxies 组内没有可用代理出口，请检查 agy-proxy\mihomo\config.yaml'
        }
        Write-Step ('未指定出口节点，已自动选择: ' + $desiredOutlet)
    } elseif ($allProxies -notcontains $desiredOutlet) {
        throw ('出口 "' + $desiredOutlet + '" 不在 Proxies 组内，请检查 -Outlet 或 config.yaml')
    }
    foreach ($g in @('Final', 'Google', 'OpenAI')) {
        if ($names -contains $g) { Set-Selection $g 'Proxies' }
    }
    Set-Selection 'Proxies' $desiredOutlet
}

function Test-Egress {
    $curl = Get-Command curl.exe -ErrorAction SilentlyContinue
    if ($curl) {
        $code = & $curl.Source '-sS' '--max-time' '20' '-x' ('socks5h://127.0.0.1:' + $Port) '-o' 'NUL' '-w' '%{http_code}' 'https://www.gstatic.com/generate_204' 2>$null
        return ([string]$code).Trim()
    }
    try {
        $r = Invoke-WebRequest -Uri 'https://www.gstatic.com/generate_204' -Proxy ('http://127.0.0.1:' + $Port) -UseBasicParsing -TimeoutSec 20
        return [string]$r.StatusCode
    } catch {
        return ''
    }
}

function Resolve-AgyConfig {
    $dir = $AntigravityDir
    if (-not $dir) {
        $appPathFile = Join-Path (Split-Path -Parent $Root) 'app_path.txt'
        if (Test-Path -LiteralPath $appPathFile) {
            $dir = (Get-Content -LiteralPath $appPathFile -Raw -Encoding UTF8).Trim().TrimStart([char]0xFEFF)
        }
    }
    if (-not $dir) {
        $candidates = @(
            (Join-Path $env:LOCALAPPDATA 'Programs\Antigravity'),
            (Join-Path $env:LOCALAPPDATA 'Programs\Antigravity IDE'),
            (Join-Path $env:ProgramFiles 'Antigravity IDE')
        )
        foreach ($candidate in $candidates) {
            if ((Test-Path -LiteralPath (Join-Path $candidate 'Antigravity.exe')) -or
                (Test-Path -LiteralPath (Join-Path $candidate 'Antigravity IDE.exe'))) {
                $dir = $candidate
                break
            }
        }
    }
    if (-not $dir) { $dir = Join-Path $env:LOCALAPPDATA 'Programs\Antigravity' }
    return (Join-Path $dir 'config.json')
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

function Get-AgyTargetProcesses {
    $appDir = Split-Path -Parent (Resolve-AgyConfig)
    $geminiDir = Join-Path $env:USERPROFILE '.gemini'
    $names = @('Antigravity', 'Antigravity IDE', 'language_server', 'language_server_windows_x64', 'agy', 'node')
    $result = @()
    foreach ($proc in @(Get-Process -Name $names -ErrorAction SilentlyContinue)) {
        $path = ''
        try { $path = [string]$proc.Path } catch { }
        if ((Test-PathInside $path $appDir) -or ($proc.ProcessName -eq 'agy' -and (Test-PathInside $path $geminiDir))) {
            $result += $proc
        }
    }
    return $result
}

function Assert-AgyNotRunning([string]$Operation) {
    $processes = @(Get-AgyTargetProcesses)
    if ($processes.Count) {
        $labels = ($processes | ForEach-Object { $_.ProcessName + ' (PID ' + $_.Id + ')' }) -join ', '
        throw ($Operation + '前请完全退出 Antigravity / IDE 及其后端进程: ' + $labels)
    }
}

function Get-AgyPatchStatus {
    $appDir = Split-Path -Parent (Resolve-AgyConfig)
    $dllPath = Join-Path $appDir 'version.dll'
    $processes = @(Get-AgyTargetProcesses)
    $loaded = 0
    $enumerationErrors = 0
    foreach ($proc in $processes) {
        try {
            $found = $false
            foreach ($module in $proc.Modules) {
                if ([string]$module.FileName -ieq $dllPath) { $found = $true; break }
            }
            if ($found) { $loaded++ }
        } catch {
            $enumerationErrors++
        }
    }
    return [pscustomobject]@{
        DllPath = $dllPath
        FileExists = [bool](Test-Path -LiteralPath $dllPath)
        Running = $processes.Count
        Loaded = $loaded
        EnumerationErrors = $enumerationErrors
    }
}

function Resolve-UpstreamLauncher {
    $path = Join-Path (Split-Path -Parent $Root) 'launcher\AntigravityLauncher.exe'
    if (-not (Test-Path -LiteralPath $path)) { throw ('找不到上游自愈启动器: ' + $path + '（请将本套件放入上游 antigravity-proxy 发行包根目录）') }
    return $path
}

function Get-PowertoolsState([string]$UserHome = '') {
    if ([string]::IsNullOrWhiteSpace($UserHome)) { $UserHome = $env:USERPROFILE }
    $installed = $false
    $enabled = $false
    $proxyEnabled = $false
    $proxyUrl = ''
    if (-not [string]::IsNullOrWhiteSpace($UserHome)) {
        $manifestPath = Join-Path $UserHome '.gemini\config\plugins\agy-powertools\plugin.json'
        $installed = [bool](Test-Path -LiteralPath $manifestPath -PathType Leaf)
        if ($installed) {
            $enabled = $true
            $globalConfigPath = Join-Path $UserHome '.gemini\config\config.json'
            if (Test-Path -LiteralPath $globalConfigPath -PathType Leaf) {
                try {
                    $gcfg = Get-Content -LiteralPath $globalConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
                    if ($gcfg -and $gcfg.PSObject.Properties['plugins'] -and $null -ne $gcfg.plugins -and
                        $gcfg.plugins.PSObject.Properties['agy-powertools'] -and $null -ne $gcfg.plugins.'agy-powertools') {
                        $ptPlugin = $gcfg.plugins.'agy-powertools'
                        if ($ptPlugin.PSObject.Properties['enabled'] -and $ptPlugin.enabled -eq $false) {
                            $enabled = $false
                        }
                    }
                } catch { }
            }
            $settingsPath = Join-Path $UserHome '.gemini\antigravity\plugin_data\agy-powertools\settings.json'
            if (Test-Path -LiteralPath $settingsPath -PathType Leaf) {
                try {
                    $ptSettings = Get-Content -LiteralPath $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
                    if ($ptSettings) {
                        if ($ptSettings.PSObject.Properties['enabled'] -and $ptSettings.enabled -eq $false) {
                            $enabled = $false
                        }
                        if ($ptSettings.PSObject.Properties['proxyEnabled'] -and $ptSettings.proxyEnabled -eq $true) {
                            $proxyEnabled = $true
                        }
                        if ($ptSettings.PSObject.Properties['proxyUrl'] -and -not [string]::IsNullOrWhiteSpace([string]$ptSettings.proxyUrl)) {
                            $proxyUrl = ([string]$ptSettings.proxyUrl).Trim()
                        }
                    }
                } catch { }
            }
        }
    }
    return [pscustomobject]@{
        Installed = $installed
        Enabled = $enabled
        ProxyEnabled = $proxyEnabled
        ProxyUrl = $proxyUrl
    }
}

function Get-UpstreamLaunchArgs([string]$UserHome = '', [string[]]$ExtraArgs = $null) {
    $result = New-Object System.Collections.Generic.List[string]
    $seedArgs = if ($null -ne $ExtraArgs) { @($ExtraArgs) } else { @($LaunchArgs) }
    foreach ($item in $seedArgs) {
        if (-not [string]::IsNullOrWhiteSpace([string]$item)) {
            $result.Add(([string]$item).Trim())
        }
    }
    $pt = Get-PowertoolsState $UserHome
    if ($pt.Installed -and $pt.Enabled) {
        $hasDebugArg = $false
        foreach ($arg in $result) {
            if ($arg -match '(?:^|\s)--remote-debugging-port(?:=|$|\s)') { $hasDebugArg = $true; break }
        }
        if (-not $hasDebugArg) {
            $result.Add('--remote-debugging-port=0')
        }
    }
    return @($result.ToArray())
}

function Start-UpstreamLauncher([string]$LauncherPath, [string[]]$ArgumentList = @()) {
    $workDir = Split-Path -Parent $LauncherPath
    $cleanArgs = @($ArgumentList | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
    if ($cleanArgs.Count -gt 0) {
        Start-Process -FilePath $LauncherPath -ArgumentList $cleanArgs -WorkingDirectory $workDir | Out-Null
    } else {
        Start-Process -FilePath $LauncherPath -WorkingDirectory $workDir | Out-Null
    }
}

function Warn-IfPowertoolsProxyEnabled([string]$UserHome = '') {
    $pt = Get-PowertoolsState $UserHome
    if ($pt.Installed -and $pt.Enabled -and $pt.ProxyEnabled) {
        $urlPart = if ($pt.ProxyUrl) { ' (' + $pt.ProxyUrl + ')' } else { '' }
        Write-Warn ('检测到 agy-powertools 内置独立代理已启用' + $urlPart + '，与 agy-proxy 同时开启会导致代理冲突或自动重启打断会话，建议在 Powertools 设置中关闭独立代理。')
    }
}

function Get-ActiveHostTunAdapters {
    try {
        return @([System.Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() | Where-Object {
            $_.OperationalStatus -eq 'Up' -and (
                $_.Name -match '(?i)^(Meta|Mihomo|Clash|utun\d*|tun\d*|sing-tun|FlClash)$' -or
                $_.Description -match '(?i)(Meta Tunnel|Wintun|Clash.*Tunnel|Mihomo.*Tunnel|Sing-box.*Tunnel)'
            )
        })
    } catch {
        return @()
    }
}

function Update-AgyConfig([bool]$Restore) {
    $path = Resolve-AgyConfig
    $state = New-State
    if ($Restore -and -not $state.configManaged) {
        Write-Step '没有需要恢复的 Antigravity 代理配置'
        return
    }
    if (-not (Test-Path -LiteralPath $path)) {
        $backupPath = Join-Path $DataDir 'antigravity-config.bak.json'
        $managedPath = Join-Path $DataDir 'antigravity-config.managed.json'
        $templatePath = Join-Path (Split-Path -Parent $Root) 'ide\config.json'
        $candidates = if ($Restore) {
            @($backupPath, $managedPath, $templatePath)
        } elseif ($state.configManaged) {
            @($managedPath, $backupPath, $templatePath)
        } else {
            @($templatePath, $backupPath)
        }
        $recoveryPath = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (-not $recoveryPath) { throw ('未找到 Antigravity config.json，且没有可用恢复副本: ' + $path) }
        Write-Warn ('Antigravity config.json 缺失，使用副本恢复: ' + $recoveryPath)
        Write-TextAtomic $path (Get-Content -LiteralPath $recoveryPath -Raw -Encoding UTF8)
    }
    $json = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($Restore) {
        Copy-Item -LiteralPath $path -Destination (Join-Path $DataDir 'antigravity-config.last.json') -Force
        if ($state.originalProxyExists) {
            $json | Add-Member -NotePropertyName proxy -NotePropertyValue $state.originalProxy -Force
        } else {
            if ($json.PSObject.Properties['proxy']) { [void]$json.PSObject.Properties.Remove('proxy') }
        }
        Write-TextAtomic $path ($json | ConvertTo-Json -Depth 100)
        if ($state.originalProxyExists -and $null -ne $state.originalProxy) {
            Write-Step ('已恢复 Antigravity 代理为 ' + $state.originalProxy.host + ':' + $state.originalProxy.port + ' (' + $state.originalProxy.type + ')')
        } elseif ($state.originalProxyExists) {
            Write-Step '已恢复 Antigravity proxy: null'
        } else {
            Write-Step '已移除由本脚本添加的 Antigravity proxy 配置'
        }
        $state.configManaged = $false
        $state.originalProxyExists = $false
        $state.originalProxy = $null
        Save-State $state
        return
    }
    if (-not $state.configManaged) {
        Copy-Item -LiteralPath $path -Destination (Join-Path $DataDir 'antigravity-config.bak.json') -Force
        $hasOriginal = [bool]$json.PSObject.Properties['proxy']
        $state.originalProxyExists = $hasOriginal
        $state.originalProxy = if ($hasOriginal) { $json.proxy | ConvertTo-Json -Depth 10 | ConvertFrom-Json } else { $null }
        $state.configManaged = $true
        Save-State $state
    }
    $json | Add-Member -NotePropertyName proxy -NotePropertyValue ([pscustomobject]@{ host = '127.0.0.1'; port = $Port; type = 'socks5' }) -Force
    $jsonText = $json | ConvertTo-Json -Depth 100
    Write-TextAtomic $path $jsonText
    Write-TextAtomic (Join-Path $DataDir 'antigravity-config.managed.json') $jsonText
    Write-Step ('已把 Antigravity 代理指向 127.0.0.1:' + $Port + ' (socks5)')
}

function Sync-PatchDllIfMissing {
    $appDir = Split-Path -Parent (Resolve-AgyConfig)
    $dstDll = Join-Path $appDir 'version.dll'
    if (Test-Path -LiteralPath $dstDll -PathType Leaf) { return $false }
    $srcDll = Join-Path (Split-Path -Parent $Root) 'ide\version.dll'
    if (-not (Test-Path -LiteralPath $srcDll -PathType Leaf)) {
        throw ('找不到上游补丁文件: ' + $srcDll)
    }
    if (-not (Test-Path -LiteralPath $appDir -PathType Container)) {
        throw ('找不到 Antigravity 安装目录: ' + $appDir)
    }
    $tempDll = Join-Path $appDir ('version.dll.tmp-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    try {
        Copy-Item -LiteralPath $srcDll -Destination $tempDll -Force
        $srcHash = (Get-FileHash -LiteralPath $srcDll -Algorithm SHA256).Hash
        $tmpHash = (Get-FileHash -LiteralPath $tempDll -Algorithm SHA256).Hash
        if ($srcHash -ne $tmpHash) { throw '复制 version.dll 后 SHA256 校验不一致' }
        Move-Item -LiteralPath $tempDll -Destination $dstDll -Force
    } finally {
        if (Test-Path -LiteralPath $tempDll) { Remove-Item -LiteralPath $tempDll -Force -ErrorAction SilentlyContinue }
    }
    Write-Step ('已部署补丁文件: ' + $dstDll)
    return $true
}

function Test-CanReuseRunningSession {
    if (-not $Launch -or $SkipConfig) { return $false }
    $runningPid = Get-RunningPid
    if (-not $runningPid) { return $false }
    $listeners = @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Where-Object {
        $_.OwningProcess -eq $runningPid -and $_.LocalAddress -eq '127.0.0.1'
    })
    if ($listeners.Count -eq 0) { return $false }
    $cfgPath = Resolve-AgyConfig
    if (-not (Test-Path -LiteralPath $cfgPath -PathType Leaf)) { return $false }
    try {
        $cfg = Get-Content -LiteralPath $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
    } catch {
        return $false
    }
    if (-not $cfg -or -not $cfg.PSObject.Properties['proxy'] -or $null -eq $cfg.proxy) { return $false }
    if ($cfg.proxy.host -ne '127.0.0.1' -or [int]$cfg.proxy.port -ne $Port -or $cfg.proxy.type -ne 'socks5') { return $false }
    foreach ($authField in @('username', 'password', 'user', 'pass')) {
        if ($cfg.proxy.PSObject.Properties.Name -contains $authField) { return $false }
    }
    $patch = Get-AgyPatchStatus
    return ($patch.FileExists -and $patch.Loaded -gt 0)
}

function Install-AgyShortcuts {
    $appDir = Split-Path -Parent (Resolve-AgyConfig)
    $iconExe = ''
    foreach ($name in @('Antigravity.exe', 'Antigravity IDE.exe')) {
        $candidate = Join-Path $appDir $name
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { $iconExe = $candidate; break }
    }
    $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $scriptPath = Join-Path $Root 'agy-mihomo.ps1'
    $args = '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $scriptPath + '" -Action start -Launch'
    $dirs = @(
        [Environment]::GetFolderPath('Desktop'),
        [Environment]::GetFolderPath('Programs')
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    $shortcutName = if ([Text.Encoding]::Default.GetString([Text.Encoding]::Default.GetBytes('代理')) -eq '代理') {
        'Antigravity (代理).lnk'
    } else {
        'Antigravity (Proxy).lnk'
    }
    $wsh = New-Object -ComObject WScript.Shell
    try {
        foreach ($dir in $dirs) {
            if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
            $lnkPath = Join-Path $dir $shortcutName
            $sc = $wsh.CreateShortcut($lnkPath)
            try {
                $sc.TargetPath = $psExe
                $sc.Arguments = $args
                $sc.WorkingDirectory = $Root
                $sc.Description = 'Antigravity (独立代理 mihomo 启动器)'
                if ($iconExe) { $sc.IconLocation = ($iconExe + ',0') }
                $sc.Save()
            } finally {
                [void][Runtime.InteropServices.Marshal]::ReleaseComObject($sc)
            }
            Write-Step ('已创建代理快捷方式: ' + $lnkPath)
        }
    } finally {
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($wsh)
    }
}

function Invoke-Start {
    if (-not (Test-Path -LiteralPath $MihomoExe)) {
        throw ('找不到 mihomo 内核: ' + $MihomoExe + '（请下载 mihomo 并放入 agy-proxy\mihomo\ 目录，或通过 -MihomoExe 指定）')
    }
    $uniquePorts = @($Port, $ControlPort, $DnsPort) | Select-Object -Unique
    if ($uniquePorts.Count -ne 3) {
        throw 'Port、ControlPort、DnsPort 必须是三个不同的端口'
    }
    if (-not $AllowHostTun) {
        $activeTuns = @(Get-ActiveHostTunAdapters)
        if ($activeTuns.Count -gt 0) {
            $tunDesc = ($activeTuns | ForEach-Object { $_.Name + ' (' + $_.Description + ')' }) -join ', '
            throw ('检测到宿主机已开启 TUN 虚拟网卡: ' + $tunDesc + '。继续启动 agy-proxy 会导致双层代理套娃，请先关闭宿主机 TUN 模式后重试（如确需共存请附加 -AllowHostTun）。')
        }
    }
    $launcher = if ($Launch) { Resolve-UpstreamLauncher } else { $null }
    Warn-IfPowertoolsProxyEnabled
    if ($Launch -and -not $SkipConfig -and @(Get-AgyTargetProcesses).Count -gt 0) {
        if (Test-CanReuseRunningSession) {
            Sync-PatchDllIfMissing | Out-Null
            $activeInfo = ''
            try {
                $st = New-State
                $script:Secret = $st.controllerSecret
                $c = Get-ApiJson '/configs'
                $grp = if ($c.mode -eq 'rule') { 'Proxies' } else { 'GLOBAL' }
                $p = Get-ApiJson ('/proxies/' + $grp)
                $activeInfo = '（当前模式 ' + $c.mode + '，出口 ' + $p.now + '）'
            } catch { }
            $launchArgs = @(Get-UpstreamLaunchArgs)
            Start-UpstreamLauncher -LauncherPath $launcher -ArgumentList $launchArgs
            $argSuffix = if ($launchArgs.Count -gt 0) { '（已透传参数: ' + ($launchArgs -join ' ') + '）' } else { '' }
            Write-Step ('检测到运行中的 Antigravity 与独立 mihomo 会话健康' + $activeInfo + '，已通过 Launcher 直接唤起' + $argSuffix)
            return
        }
        Assert-AgyNotRunning '启动'
    } elseif (-not $SkipConfig -or $Launch) {
        Assert-AgyNotRunning '启动'
    }
    $dllDeployed = $false
    $configUpdated = $false
    $configExistedBefore = $true
    if (-not $SkipConfig) {
        $configExistedBefore = Test-Path -LiteralPath (Resolve-AgyConfig) -PathType Leaf
    }
    try {
        $state = New-State
        $script:Secret = $state.controllerSecret
        Save-State $state
        New-RuntimeConfig $script:Secret
        Update-GeoFiles
        Test-RuntimeConfig
        $proc = Start-Instance
        Write-Step ('mihomo 已启动 (PID ' + $proc.Id + ', 混合端口 127.0.0.1:' + $Port + ', 模式 ' + $Mode + ')')
        Apply-Selections
        $code = Test-Egress
        if ($code -ne '204' -and $code -ne '200') {
            throw ('mihomo 出口连通性检查失败 (HTTP ' + $(if ($code) { $code } else { '无响应' }) + ')')
        }
        Write-Step ('mihomo 出口连通性检查通过 (HTTP ' + $code + ')')
        if (-not $SkipConfig) {
            Update-AgyConfig -Restore $false
            $configUpdated = $true
            $dllDeployed = Sync-PatchDllIfMissing
        }
        if ($Launch) {
            $launchArgs = @(Get-UpstreamLaunchArgs)
            Start-UpstreamLauncher -LauncherPath $launcher -ArgumentList $launchArgs
            $argSuffix = if ($launchArgs.Count -gt 0) { '（已透传参数: ' + ($launchArgs -join ' ') + '）' } else { '' }
            Write-Step ('已通过上游自愈 Launcher 启动 Antigravity' + $argSuffix)
        }
        Write-Step '完成。停止前请先完全退出 Antigravity，然后执行: agy-mihomo.bat stop'
    } catch {
        $startError = $_.Exception.Message
        if ($dllDeployed) {
            try {
                $deployedDll = Join-Path (Split-Path -Parent (Resolve-AgyConfig)) 'version.dll'
                if (Test-Path -LiteralPath $deployedDll -PathType Leaf) { Remove-Item -LiteralPath $deployedDll -Force -ErrorAction SilentlyContinue }
            } catch { }
        }
        if (-not $SkipConfig -and $configUpdated) {
            try { Update-AgyConfig -Restore $true } catch { Write-Warn ('回滚 Antigravity 配置失败: ' + $_.Exception.Message) }
            if (-not $configExistedBefore) {
                try {
                    $createdCfg = Resolve-AgyConfig
                    if (Test-Path -LiteralPath $createdCfg -PathType Leaf) { Remove-Item -LiteralPath $createdCfg -Force -ErrorAction SilentlyContinue }
                } catch { }
            }
        }
        try { Stop-Instance | Out-Null } catch { Write-Warn ('回滚停止 mihomo 失败: ' + $_.Exception.Message) }
        throw $startError
    }
}

function Invoke-Stop {
    Assert-AgyNotRunning '停止'
    $stopError = ''
    try { Stop-Instance | Out-Null } catch { $stopError = $_.Exception.Message }
    if (-not $stopError -and -not $SkipConfig) {
        try { Update-AgyConfig -Restore $true } catch { $stopError = $_.Exception.Message }
    }
    if ($stopError) { throw $stopError }
}

function Show-Status {
    param([switch]$Quick)
    $procId = Get-RunningPid
    if ($procId) { Write-Step ('本实例 mihomo 运行中 (PID ' + $procId + ')') } else { Write-Step '本实例 mihomo 未运行' }
    $listeners = @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue)
    $ownListeners = @($listeners | Where-Object { $_.OwningProcess -eq $procId -and $_.LocalAddress -eq '127.0.0.1' })
    $listening = [bool]($procId -and $ownListeners.Count)
    Write-Step ('本实例监听 127.0.0.1:' + $Port + ': ' + $(if ($listening) { '是' } else { '否' }))
    foreach ($listener in $listeners) {
        if ($listener.OwningProcess -ne $procId) {
            Write-Warn ('端口另有进程监听: ' + $listener.LocalAddress + ':' + $listener.LocalPort + ' (PID ' + $listener.OwningProcess + ')')
        } elseif ($listener.LocalAddress -ne '127.0.0.1') {
            Write-Warn ('本实例存在非回环监听: ' + $listener.LocalAddress + ':' + $listener.LocalPort)
        }
    }
    if ($listening) {
        $state = New-State
        $script:Secret = $state.controllerSecret
        try {
            $v = Get-ApiJson '/version'
            Write-Step ('内核: mihomo ' + $v.version)
            $cfg = Get-ApiJson '/configs'
            Write-Step ('运行模式: ' + $cfg.mode)
            try {
                $grp = if ($cfg.mode -eq 'rule') { 'Proxies' } else { 'GLOBAL' }
                $proxyInfo = Get-ApiJson ('/proxies/' + $grp)
                if ($proxyInfo -and $proxyInfo.now) {
                    Write-Step ('当前出口: ' + $grp + ' -> ' + $proxyInfo.now)
                }
            } catch { }
            if (-not $Quick) {
                $code = Test-Egress
                if ($code -eq '200' -or $code -eq '204') { Write-Step ('mihomo 出口测试: HTTP ' + $code) } else { Write-Warn 'mihomo 出口测试失败' }
            }
        } catch {
            Write-Warn ('控制接口不可达: ' + $_.Exception.Message)
        }
    } elseif (Test-Path -LiteralPath $RuntimeConfig) {
        $m = Select-String -LiteralPath $RuntimeConfig -Pattern '^mode:\s*(\S+)' | Select-Object -First 1
        if ($m) { Write-Step ('配置模式: ' + $m.Matches[0].Groups[1].Value) }
    }
    $agyPath = Resolve-AgyConfig
    if (Test-Path -LiteralPath $agyPath) {
        $json = Get-Content -LiteralPath $agyPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($json.PSObject.Properties['proxy'] -and $null -ne $json.proxy) {
            Write-Step ('Antigravity 当前代理: ' + $json.proxy.host + ':' + $json.proxy.port + ' (' + $json.proxy.type + ')')
        } elseif ($json.PSObject.Properties['proxy']) {
            Write-Step 'Antigravity 当前代理: null'
        } else {
            Write-Step 'Antigravity 当前代理: 未配置'
        }
    } else {
        Write-Warn ('Antigravity 配置不存在: ' + $agyPath)
    }
    $patch = Get-AgyPatchStatus
    Write-Step ('补丁文件 version.dll: ' + $(if ($patch.FileExists) { '存在' } else { '缺失' }))
    Write-Step ('补丁加载进程: ' + $patch.Loaded + '/' + $patch.Running)
    if ($patch.Running -gt $patch.Loaded) { Write-Warn '存在未加载本目录 version.dll 的相关进程' }
    if ($patch.EnumerationErrors) { Write-Warn ('有 ' + $patch.EnumerationErrors + ' 个进程无法检查模块') }
    $activeTuns = @(Get-ActiveHostTunAdapters)
    if ($activeTuns.Count -gt 0) {
        $tunDesc = ($activeTuns | ForEach-Object { $_.Name + ' (' + $_.Description + ')' }) -join ', '
        Write-Warn ('检测到宿主机 TUN 虚拟网卡处于启用状态: ' + $tunDesc + '（与独立 mihomo 共存会产生双层代理套娃）')
    }
    Warn-IfPowertoolsProxyEnabled
    Write-Step '本脚本不修改系统代理 / TUN / DNS 设置'
}

function Get-StatusSummary {
    $procId = Get-RunningPid
    if ($procId) {
        $mode = ''
        try {
            $state = New-State
            $script:Secret = $state.controllerSecret
            $cfg = Get-ApiJson '/configs'
            $mode = [string]$cfg.mode
        } catch { }
        if ($mode) { return ('状态: 运行中 (PID ' + $procId + ', 模式 ' + $mode + ')') }
        return ('状态: 运行中 (PID ' + $procId + ')')
    }
    $mode = ''
    if (Test-Path -LiteralPath $RuntimeConfig) {
        $m = Select-String -LiteralPath $RuntimeConfig -Pattern '^mode:\s*(\S+)' | Select-Object -First 1
        if ($m) { $mode = $m.Matches[0].Groups[1].Value }
    }
    if ($mode) { return ('状态: 未运行 (配置模式 ' + $mode + ')') }
    return '状态: 未运行'
}

function Show-Menu {
    while ($true) {
        $preferred = Resolve-PreferredOutlet
        $outletLabel = if ($preferred) { $preferred } else { '自动选择首个可用节点' }
        Write-Host ''
        Write-Host '  agy-mihomo 控制台' -ForegroundColor Cyan
        Write-Host '  ------------------------------------' -ForegroundColor DarkGray
        Write-Host ('  ' + (Get-StatusSummary))
        Write-Host ''
        Write-Host ('  [1] 启动（' + $Mode + ' / ' + $outletLabel + '，须先退出 Antigravity）')
        Write-Host '  [2] 停止并恢复原代理配置（须先退出 Antigravity）'
        Write-Host '  [3] 重启'
        Write-Host '  [4] 详细状态（含出口测试）'
        Write-Host '  [5] 创建/恢复代理快捷方式（桌面与开始菜单）'
        Write-Host '  [0] 退出'
        Write-Host ''
        $choice = Read-Host '请选择'
        try {
            switch ($choice) {
                '1' { Invoke-Start }
                '2' { Invoke-Stop }
                '3' { Invoke-Stop; Start-Sleep -Seconds 1; Invoke-Start }
                '4' { Show-Status }
                '5' { Install-AgyShortcuts }
                '0' { return }
                default { Write-Warn '无效选项，请输入 0-5'; continue }
            }
        } catch {
            Write-Host ('[agy-mihomo] 操作失败: ' + $_.Exception.Message) -ForegroundColor Red
        }
    }
}

if ($MyInvocation.InvocationName -eq '.') { return }

try {
    Ensure-Dirs
    switch ($Action) {
        'menu' { Show-Menu }
        'start' { Invoke-Start }
        'stop' { Invoke-Stop }
        'restart' { Invoke-Stop; Start-Sleep -Seconds 1; Invoke-Start }
        'status' { Show-Status }
        'install-shortcuts' { Install-AgyShortcuts }
    }
} catch {
    $message = $_.Exception.Message
    Write-Host ('[agy-mihomo] 失败: ' + $message) -ForegroundColor Red
    if ($Launch -and -not $NoMessageBox) {
        try {
            Add-Type -AssemblyName System.Windows.Forms
            [void][System.Windows.Forms.MessageBox]::Show($message, 'agy-mihomo 启动失败', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Error)
        } catch { }
    }
    exit 1
}
