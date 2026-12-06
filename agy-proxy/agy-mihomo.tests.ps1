#requires -Version 5.1
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'agy-mihomo.ps1')
$defaultMihomoExe = $MihomoExe
$defaultBaseConfig = $BaseConfig
$defaultOutlet = $Outlet

$tempRoot = Join-Path $env:TEMP ('agy-mihomo-tests-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
$tempRoot = (Get-Item -LiteralPath $tempRoot).FullName
$script:failed = 0
$script:passed = 0

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

function Write-Fixture([string]$Path, [string]$Text) {
    [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding($false)))
}

function Set-Fixture([string]$Name) {
    $fixture = Join-Path $tempRoot $Name
    $script:Root = $fixture
    $script:DataDir = Join-Path $fixture 'data'
    $script:LogDir = Join-Path $DataDir 'logs'
    $script:RuntimeConfig = Join-Path $DataDir 'config.yaml'
    $script:StatePath = Join-Path $DataDir 'state.json'
    $script:PreferencesPath = Join-Path $DataDir 'preferences.json'
    $script:PidPath = Join-Path $DataDir 'mihomo.pid'
    $script:OutLog = Join-Path $LogDir 'mihomo.out.log'
    $script:ErrLog = Join-Path $LogDir 'mihomo.err.log'
    $script:AntigravityDir = Join-Path $fixture 'app'
    $script:BaseConfig = Join-Path $fixture 'base.yaml'
    $script:MihomoExe = Join-Path $fixture 'mihomo-test.exe'
    $script:Port = 17897
    $script:ControlPort = 19188
    $script:DnsPort = 17875
    $script:Mode = 'global'
    $script:Outlet = ''
    $script:Secret = ''
    New-Item -ItemType Directory -Path $DataDir,$LogDir,$AntigravityDir -Force | Out-Null
    return $fixture
}

function Read-Json([string]$Path) {
    return (Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json)
}

function Invoke-Test([string]$Name, [scriptblock]$Body) {
    try {
        & $Body
        $script:passed++
        Write-Host ('[PASS] ' + $Name)
    } catch {
        $script:failed++
        Write-Host ('[FAIL] ' + $Name + ': ' + $_.Exception.Message) -ForegroundColor Red
    }
}

try {
    Invoke-Test '原 proxy 字段缺失时可恢复为缺失' {
        Set-Fixture 'missing-proxy' | Out-Null
        $path = Resolve-AgyConfig
        Write-Fixture $path '{"child_injection":true}'
        Update-AgyConfig $false
        $changed = Read-Json $path
        Assert-True ($changed.proxy.port -eq 17897) '未写入独立代理端口'
        Assert-True ([bool](Read-Json $StatePath).configManaged) '未记录配置管理状态'
        Update-AgyConfig $true
        $restored = Read-Json $path
        Assert-True (-not $restored.PSObject.Properties['proxy']) '停止后仍残留 proxy 字段'
        Assert-True ($restored.child_injection) '其他配置字段未保留'
        Assert-True (-not [bool](Read-Json $StatePath).configManaged) '停止后配置管理状态未清除'
    }

    Invoke-Test '原 proxy 为 null 时可恢复为 null' {
        Set-Fixture 'null-proxy' | Out-Null
        $path = Resolve-AgyConfig
        Write-Fixture $path '{"proxy":null,"other":42}'
        Update-AgyConfig $false
        Update-AgyConfig $true
        $restored = Read-Json $path
        Assert-True ([bool]$restored.PSObject.Properties['proxy']) '停止后 proxy 字段被错误删除'
        Assert-True ($null -eq $restored.proxy) '停止后 proxy 不是 null'
        Assert-True ($restored.other -eq 42) '其他配置字段未保留'
    }

    Invoke-Test '同端口不同 host/type 及认证字段可完整恢复，且托管期间清除认证字段' {
        Set-Fixture 'same-port' | Out-Null
        $path = Resolve-AgyConfig
        Write-Fixture $path '{"proxy":{"host":"192.168.1.20","port":17897,"type":"http","username":"user","password":"secret"},"other":"keep"}'
        Update-AgyConfig $false
        $managedProxy = (Read-Json $path).proxy
        Assert-True (-not $managedProxy.PSObject.Properties['username']) '托管期间未清除 username'
        Assert-True (-not $managedProxy.PSObject.Properties['password']) '托管期间未清除 password'
        Update-AgyConfig $false
        $state = Read-Json $StatePath
        Assert-True ($state.originalProxy.host -eq '192.168.1.20') '重复启动覆盖了原始 host'
        Update-AgyConfig $true
        $proxy = (Read-Json $path).proxy
        Assert-True ($proxy.host -eq '192.168.1.20') 'host 未恢复'
        Assert-True ($proxy.port -eq 17897) 'port 未恢复'
        Assert-True ($proxy.type -eq 'http') 'type 未恢复'
        Assert-True ($proxy.username -eq 'user' -and $proxy.password -eq 'secret') '认证字段未恢复'
        Assert-True ((Read-Json $path).other -eq 'keep') '其他配置字段未保留'
    }

    Invoke-Test '拒绝带额外 listeners 的基础配置' {
        Set-Fixture 'listeners' | Out-Null
        Write-Fixture $BaseConfig "mixed-port: 7890`nlisteners:`n  - name: public`n    type: http`n    listen: 0.0.0.0"
        $thrown = $false
        try { New-RuntimeConfig 'test-secret' } catch { $thrown = $_.Exception.Message -match 'listeners' }
        Assert-True $thrown 'listeners 未被拒绝'
        Assert-True (-not (Test-Path -LiteralPath $RuntimeConfig)) '拒绝后仍生成运行配置'
    }

    Invoke-Test '生成配置强制回环、关闭 FakeIP 并消除 DNS 自回环' {
        Set-Fixture 'loopback' | Out-Null
        Write-Fixture $BaseConfig "mixed-port: 7890`nallow-lan: true`nmode: rule`ntun: # comment`n  enable: true`ndns:`n  enable: true`n  listen: 0.0.0.0:53`n  proxy-server-nameserver:`n    - udp://127.0.0.1:53`n  enhanced-mode: fake-ip"
        New-RuntimeConfig 'test-secret'
        $text = Get-Content -LiteralPath $RuntimeConfig -Raw -Encoding UTF8
        Assert-True ($text -match '(?m)^mixed-port: 17897\r?$') 'mixed-port 不正确'
        Assert-True ($text -match '(?m)^bind-address: 127.0.0.1\r?$') 'bind-address 不正确'
        Assert-True ($text -match '(?m)^allow-lan: false\r?$') 'allow-lan 未关闭'
        Assert-True ($text -match '(?m)^keep-alive-idle: 15\r?$') 'keep-alive-idle 未配置'
        Assert-True ($text -match '(?m)^keep-alive-interval: 15\r?$') 'keep-alive-interval 未配置'
        Assert-True ($text -match '(?m)^external-controller: 127.0.0.1:19188\r?$') '控制口不是回环地址'
        Assert-True ($text -match '(?m)^  enable: false\r?$') 'tun 未关闭'
        Assert-True ($text -match '(?m)^  listen: 127.0.0.1:17875\r?$') 'DNS 监听地址不正确'
        Assert-True ($text -match '(?m)^  enhanced-mode: redir-host\r?$') 'enhanced-mode 未切为 redir-host'
        Assert-True ($text -match '223\.5\.5\.5') 'proxy-server-nameserver 未替换为直连 DNS'
        Assert-True ($text -notmatch 'udp://127\.0\.0\.1:') '仍残留 DNS 自回环'
    }

    Invoke-Test '拒绝无法安全改写的行内 tun 配置' {
        Set-Fixture 'flow-tun' | Out-Null
        Write-Fixture $BaseConfig "mixed-port: 7890`ntun: { enable: true }"
        $thrown = $false
        try { New-RuntimeConfig 'test-secret' } catch { $thrown = $_.Exception.Message -match '行内写法' }
        Assert-True $thrown '行内 tun 未被拒绝'
    }

    Invoke-Test '进程归属同时校验 exe 路径和运行配置' {
        Set-Fixture 'process-owner' | Out-Null
        Write-Fixture $RuntimeConfig 'mixed-port: 17897'
        Write-Fixture $MihomoExe ''
        $script:MockProcess = $null
        function Get-CimInstance {
            param([string]$ClassName, [string]$Filter, [string]$ErrorAction)
            return $script:MockProcess
        }
        try {
            $script:MockProcess = [pscustomobject]@{ Name = 'mihomo-test.exe'; ExecutablePath = $MihomoExe; CommandLine = '-f "' + $RuntimeConfig + '"' }
            Assert-True (Test-OwnMihomoProcess 1234) '本实例进程未被识别'
            $script:MockProcess = [pscustomobject]@{ Name = 'mihomo-test.exe'; ExecutablePath = 'C:\other\mihomo.exe'; CommandLine = '-f "' + $RuntimeConfig + '"' }
            Assert-True (-not (Test-OwnMihomoProcess 1234)) '错误 exe 路径被接受'
            $script:MockProcess = [pscustomobject]@{ Name = 'mihomo-test.exe'; ExecutablePath = $MihomoExe; CommandLine = '-f "C:\other\config.yaml"' }
            Assert-True (-not (Test-OwnMihomoProcess 1234)) '错误运行配置被接受'
            $script:MockProcess = [pscustomobject]@{ Name = 'other.exe'; ExecutablePath = $MihomoExe; CommandLine = '-f "' + $RuntimeConfig + '"' }
            Assert-True (-not (Test-OwnMihomoProcess 1234)) '错误进程名被接受'
        } finally {
            Remove-Item Function:Get-CimInstance -ErrorAction SilentlyContinue
        }
    }

    Invoke-Test '配置被删除时可从会话快照和原备份恢复' {
        Set-Fixture 'config-recovery' | Out-Null
        $path = Resolve-AgyConfig
        Write-Fixture $path '{"proxy":{"host":"127.0.0.1","port":7897,"type":"socks5"},"custom":"keep"}'
        Update-AgyConfig $false
        Remove-Item -LiteralPath $path -Force
        Update-AgyConfig $false
        $managed = Read-Json $path
        Assert-True ($managed.proxy.port -eq 17897 -and $managed.custom -eq 'keep') '受管配置删除后未正确恢复'
        Remove-Item -LiteralPath $path -Force
        Update-AgyConfig $true
        $restored = Read-Json $path
        Assert-True ($restored.proxy.port -eq 7897 -and $restored.custom -eq 'keep') '停止时未从原备份恢复'
    }

    Invoke-Test '配置和状态写入不遗留临时文件' {
        Set-Fixture 'atomic' | Out-Null
        $path = Resolve-AgyConfig
        Write-Fixture $path '{"proxy":{"host":"127.0.0.1","port":7897,"type":"socks5"}}'
        Update-AgyConfig $false
        Update-AgyConfig $true
        Assert-True (@(Get-ChildItem -LiteralPath $DataDir,$AntigravityDir -Filter '*.tmp-*' -File -ErrorAction SilentlyContinue).Count -eq 0) '发现未清理的原子写入临时文件'
    }

    Invoke-Test '默认内核与基础配置路径指向本地 agy-proxy\mihomo 且示例模板存在' {
        $expectedExe = Join-Path $PSScriptRoot 'mihomo\mihomo-windows-amd64-v3.exe'
        $expectedConfig = Join-Path $PSScriptRoot 'mihomo\config.yaml'
        $exampleConfig = Join-Path $PSScriptRoot 'mihomo\config.example.yaml'
        Assert-True ($defaultMihomoExe -eq $expectedExe) ('默认 MihomoExe 不匹配: ' + $defaultMihomoExe)
        Assert-True ($defaultBaseConfig -eq $expectedConfig) ('默认 BaseConfig 不匹配: ' + $defaultBaseConfig)
        Assert-True (Test-Path -LiteralPath $exampleConfig -PathType Leaf) ('示例模板不存在: ' + $exampleConfig)
    }

    Invoke-Test '通过 -File 直接调用脚本时不触发参数绑定异常' {
        $f = Set-Fixture 'file-invoke'
        Write-Fixture $MihomoExe ''
        $scriptPath = Join-Path $PSScriptRoot 'agy-mihomo.ps1'
        $output = (& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $scriptPath -Action start -MihomoExe $MihomoExe -Port 59897 -ControlPort 59897 -DnsPort 59899 2>&1 | Out-String)
        Assert-True ($output -notmatch 'Join-Path|Cannot bind argument') ('参数绑定异常: ' + $output)
        Assert-True ($output -match 'Port、ControlPort、DnsPort 必须是三个不同的端口') ('未进入预期业务校验: ' + $output)
    }

    Invoke-Test '冷启动无 config.json 时优先从上游模板恢复，停止后回到上游部署状态' {
        $f = Set-Fixture 'cold-start-template'
        $repo = Join-Path $f 'repo'
        $ideDir = Join-Path $repo 'ide'
        $script:Root = Join-Path $repo 'agy-proxy'
        New-Item -ItemType Directory -Path $ideDir,$script:Root -Force | Out-Null
        Write-Fixture (Join-Path $ideDir 'config.json') '{"proxy":{"host":"127.0.0.1","port":7897,"type":"socks5"},"from":"template"}'
        Write-Fixture (Join-Path $DataDir 'antigravity-config.bak.json') '{"proxy":{"host":"127.0.0.1","port":9999,"type":"http"},"from":"stale-bak"}'
        $path = Resolve-AgyConfig
        Update-AgyConfig $false
        $cfg = Read-Json $path
        Assert-True ($cfg.from -eq 'template') '未优先使用上游模板'
        Assert-True ($cfg.proxy.port -eq 17897) '未写入托管端口'
        Update-AgyConfig $true
        Assert-True (Test-Path -LiteralPath $path) '停止后 config.json 不应被删除，需回到上游部署状态'
        $restored = Read-Json $path
        Assert-True ($restored.from -eq 'template' -and $restored.proxy.port -eq 7897 -and $restored.proxy.type -eq 'socks5') '停止后未恢复到上游默认代理配置'
        Assert-True (-not [bool](Read-Json $StatePath).configManaged) '停止后 configManaged 未清零'
    }

    Invoke-Test 'Sync-PatchDllIfMissing 可在缺失时原子补齐 version.dll' {
        $f = Set-Fixture 'sync-dll'
        $repo = Join-Path $f 'repo'
        $ideDir = Join-Path $repo 'ide'
        $script:Root = Join-Path $repo 'agy-proxy'
        New-Item -ItemType Directory -Path $ideDir,$script:Root -Force | Out-Null
        $srcDll = Join-Path $ideDir 'version.dll'
        Write-Fixture $srcDll 'MOCK-VERSION-DLL-CONTENT'
        $copied = Sync-PatchDllIfMissing
        Assert-True $copied '首次缺失未执行复制'
        $dstDll = Join-Path $AntigravityDir 'version.dll'
        Assert-True (Test-Path -LiteralPath $dstDll -PathType Leaf) '目标 version.dll 不存在'
        Assert-True (((Get-FileHash -LiteralPath $srcDll -Algorithm SHA256).Hash) -eq ((Get-FileHash -LiteralPath $dstDll -Algorithm SHA256).Hash)) 'SHA256 不一致'
        Assert-True (-not (Sync-PatchDllIfMissing)) '已存在时重复复制'
    }

    Invoke-Test 'Test-CanReuseRunningSession 仅在配置和补丁均健康时复用会话' {
        Set-Fixture 'reuse-session' | Out-Null
        $script:Launch = $true
        $script:SkipConfig = $false
        $path = Resolve-AgyConfig
        Write-Fixture $path '{"proxy":{"host":"127.0.0.1","port":17897,"type":"socks5"}}'
        $script:MockPatchHealthy = $true
        $script:MockRunningPid = 4321
        function Get-RunningPid { return $script:MockRunningPid }
        function Get-NetTCPConnection {
            param([int]$LocalPort, [string]$State, [string]$ErrorAction)
            return @([pscustomobject]@{ OwningProcess = 4321; LocalAddress = '127.0.0.1' })
        }
        function Get-AgyPatchStatus {
            return [pscustomobject]@{ FileExists = $true; Loaded = $(if ($script:MockPatchHealthy) { 2 } else { 0 }) }
        }
        try {
            Assert-True (Test-CanReuseRunningSession) '健康会话未被复用'
            $script:MockPatchHealthy = $false
            Assert-True (-not (Test-CanReuseRunningSession)) '补丁未加载时误判可复用'
            $script:MockPatchHealthy = $true
            Write-Fixture $path '{"proxy":{"host":"127.0.0.1","port":17897,"type":"socks5","username":"u"}}'
            Assert-True (-not (Test-CanReuseRunningSession)) '存在认证字段时误判可复用'
        } finally {
            $script:Launch = $false
            Remove-Item Function:Get-RunningPid,Function:Get-NetTCPConnection,Function:Get-AgyPatchStatus -ErrorAction SilentlyContinue
        }
    }

    Invoke-Test 'uninstall-proxy 可精准清理补丁与代理快捷方式并保留官方入口与 mihomo 母本' {
        $f = Set-Fixture 'uninstall-sandbox'
        $mockApp = Join-Path $f 'MockApp'
        $mockLogs = Join-Path $mockApp 'logs'
        $mockRepo = Join-Path $f 'MockRepo'
        $mockAgyRoot = Join-Path $mockRepo 'agy-proxy'
        $mockData = Join-Path $mockAgyRoot 'data'
        $mockMihomo = Join-Path $mockAgyRoot 'mihomo'
        $mockDesktop = Join-Path $f 'MockDesktop'
        $mockStart = Join-Path $f 'MockStart'
        New-Item -ItemType Directory -Path $mockApp,$mockLogs,$mockData,$mockMihomo,$mockDesktop,$mockStart -Force | Out-Null

        Write-Fixture (Join-Path $mockApp 'Antigravity.exe') 'MZ'
        Write-Fixture (Join-Path $mockApp 'version.dll') 'DLL'
        Write-Fixture (Join-Path $mockApp 'config.json') '{}'
        Write-Fixture (Join-Path $mockApp 'antigravity-proxy.vsix') 'VSIX'
        Write-Fixture (Join-Path $mockLogs 'proxy-20261125.log') 'log'
        Write-Fixture (Join-Path $mockLogs 'language_server.log') 'keep'
        Write-Fixture (Join-Path $mockMihomo 'config.yaml') 'keep-base'
        Write-Fixture (Join-Path $mockData 'state.json') '{"controllerSecret":"abc","configManaged":true,"originalProxy":{"port":7897},"originalProxyExists":true}'
        Write-Fixture (Join-Path $mockData 'antigravity-config.bak.json') '{}'
        Write-Fixture (Join-Path $mockData 'antigravity-config.managed.json') '{}'
        Write-Fixture (Join-Path $mockData 'mihomo.pid') '999999'

        $wsh = New-Object -ComObject WScript.Shell
        try {
            $s1 = $wsh.CreateShortcut((Join-Path $mockDesktop 'Antigravity (AgyProxy).lnk'))
            $s1.TargetPath = 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe'
            $s1.Arguments = '-File "C:\dummy\agy-mihomo.ps1" -Action start -Launch'
            $s1.Save()
            [void][Runtime.InteropServices.Marshal]::ReleaseComObject($s1)

            $s2 = $wsh.CreateShortcut((Join-Path $mockStart 'Antigravity (Proxy).lnk'))
            $s2.TargetPath = 'C:\dummy\AntigravityLauncher.exe'
            $s2.Save()
            [void][Runtime.InteropServices.Marshal]::ReleaseComObject($s2)

            $s3 = $wsh.CreateShortcut((Join-Path $mockDesktop 'Antigravity.lnk'))
            $s3.TargetPath = (Join-Path $mockApp 'Antigravity.exe')
            $s3.Save()
            [void][Runtime.InteropServices.Marshal]::ReleaseComObject($s3)
        } finally {
            [void][Runtime.InteropServices.Marshal]::ReleaseComObject($wsh)
        }

        try {
            . (Join-Path $PSScriptRoot 'uninstall-proxy.ps1') -LibraryOnly -AntigravityDir $mockApp -Yes
            $Root = $mockAgyRoot
            $RepoRoot = $mockRepo
            $DataDir = $mockData
            $StatePath = Join-Path $mockData 'state.json'
            $PidPath = Join-Path $mockData 'mihomo.pid'
            $RuntimeConfig = Join-Path $mockData 'config.yaml'
            $MihomoDir = $mockMihomo
            $AntigravityDir = $mockApp
            $Yes = $true

            Assert-True (Test-IsProxyShortcut (Join-Path $mockDesktop 'Antigravity (AgyProxy).lnk')) '未识别 agy-mihomo 快捷方式'
            Assert-True (Test-IsProxyShortcut (Join-Path $mockStart 'Antigravity (Proxy).lnk')) '未识别 Launcher 快捷方式'
            Assert-True (-not (Test-IsProxyShortcut (Join-Path $mockDesktop 'Antigravity.lnk'))) '误判官方快捷方式'

            function Get-TargetAppProcesses([string]$AppDir) { return @() }
            function Find-AgyMihomoProcesses([string]$RuntimeConfigPath, [string]$PidFile) { return @() }
            function Get-ShortcutDirectories { return @($mockDesktop, $mockStart) }

            Invoke-UninstallProxy

            Assert-True (-not (Test-Path -LiteralPath (Join-Path $mockApp 'version.dll'))) 'version.dll 未删除'
            Assert-True (-not (Test-Path -LiteralPath (Join-Path $mockApp 'config.json'))) 'config.json 未删除'
            Assert-True (-not (Test-Path -LiteralPath (Join-Path $mockApp 'antigravity-proxy.vsix'))) 'vsix 未删除'
            Assert-True (-not (Test-Path -LiteralPath (Join-Path $mockLogs 'proxy-20261125.log'))) 'proxy 日志未删除'
            Assert-True (Test-Path -LiteralPath (Join-Path $mockLogs 'language_server.log')) '误删应用日志'
            Assert-True (Test-Path -LiteralPath (Join-Path $mockMihomo 'config.yaml')) '误删 mihomo 母本'
            Assert-True (-not (Test-Path -LiteralPath (Join-Path $mockDesktop 'Antigravity (AgyProxy).lnk'))) '桌面代理快捷方式未删除'
            Assert-True (-not (Test-Path -LiteralPath (Join-Path $mockStart 'Antigravity (Proxy).lnk'))) '开始菜单代理快捷方式未删除'
            Assert-True (Test-Path -LiteralPath (Join-Path $mockDesktop 'Antigravity.lnk')) '误删官方快捷方式'
            $st = Read-Json (Join-Path $mockData 'state.json')
            Assert-True (-not [bool]$st.configManaged) '卸载后 configManaged 未清零'
            Assert-True ($st.controllerSecret -eq 'abc') '卸载后丢失 controllerSecret'
        } finally {
            Remove-Item Function:Get-TargetAppProcesses,Function:Find-AgyMihomoProcesses,Function:Get-ShortcutDirectories -ErrorAction SilentlyContinue
        }
    }

    Invoke-Test '出口节点默认无硬编码，支持 preferences.json 持久化与自动选择' {
        Assert-True ([string]::IsNullOrEmpty($defaultOutlet)) ('默认 Outlet 应为空以支持自动识别: ' + $defaultOutlet)
        Set-Fixture 'outlet-prefs' | Out-Null
        Assert-True ([string]::IsNullOrEmpty((Resolve-PreferredOutlet))) '无参数无偏好时应返回空字符串'
        $emojiNode = '🇯🇵 Sample | 01'
        Write-Fixture $PreferencesPath ((@{ outlet = $emojiNode; mode = 'global' } | ConvertTo-Json -Compress))
        Assert-True ((Resolve-PreferredOutlet) -eq $emojiNode) '未从 preferences.json 读取保存的节点'
        $script:Outlet = 'Explicit-Node'
        Assert-True ((Resolve-PreferredOutlet) -eq 'Explicit-Node') '显式 -Outlet 未优先于 preferences.json'
        $autoPick = Select-AutoOutlet @('DIRECT', 'REJECT', 'Sample-Node-01', 'Sample-Node-02')
        Assert-True ($autoPick -eq 'Sample-Node-01') ('自动选择跳过了非内置节点: ' + $autoPick)
    }

    Invoke-Test '宿主机存在活跃 TUN 网卡时默认阻断启动以防套娃' {
        Set-Fixture 'host-tun-guard' | Out-Null
        Write-Fixture $MihomoExe ''
        $script:AllowHostTun = $false
        function Get-ActiveHostTunAdapters {
            return @([pscustomobject]@{ Name = 'Meta'; Description = 'Meta Tunnel' })
        }
        try {
            $blocked = $false
            try { Invoke-Start } catch { $blocked = ($_.Exception.Message -match 'TUN 虚拟网卡.*Meta Tunnel') }
            Assert-True $blocked '宿主机活跃 TUN 未触发阻断'
        } finally {
            Remove-Item Function:Get-ActiveHostTunAdapters -ErrorAction SilentlyContinue
        }
    }

    Invoke-Test '批处理脚本均采用 CRLF 换行且无 UTF-8 BOM' {
        $repoRoot = Split-Path -Parent $PSScriptRoot
        foreach ($batPath in @((Join-Path $PSScriptRoot 'agy-mihomo.bat'), (Join-Path $repoRoot 'uninstall.bat'))) {
            $bytes = [IO.File]::ReadAllBytes($batPath)
            $hasBom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
            Assert-True (-not $hasBom) ('存在 UTF-8 BOM: ' + $batPath)
            $bareLf = 0
            for ($i = 0; $i -lt $bytes.Length; $i++) {
                if ($bytes[$i] -eq 0x0A -and ($i -eq 0 -or $bytes[$i - 1] -ne 0x0D)) { $bareLf++ }
            }
            Assert-True ($bareLf -eq 0) ('存在 bare LF 换行: ' + $batPath)
        }
    }

    Invoke-Test 'fetch-deps.ps1 语法与 UTF-8 BOM 及上游 BSD-2-Clause 声明文件完整' {
        $repoRoot = Split-Path -Parent $PSScriptRoot
        $fetchScript = Join-Path $PSScriptRoot 'fetch-deps.ps1'
        $licenseFile = Join-Path $repoRoot 'THIRD_PARTY_LICENSES\antigravity-proxy-LICENSE.txt'
        Assert-True (Test-Path -LiteralPath $fetchScript -PathType Leaf) ('缺少脚本: ' + $fetchScript)
        Assert-True (Test-Path -LiteralPath $licenseFile -PathType Leaf) ('缺少上游许可声明: ' + $licenseFile)
        $bytes = [IO.File]::ReadAllBytes($fetchScript)
        $hasBom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
        Assert-True $hasBom 'fetch-deps.ps1 缺少 UTF-8 BOM'
        $tokens = $null
        $errors = $null
        $null = [System.Management.Automation.Language.Parser]::ParseFile($fetchScript, [ref]$tokens, [ref]$errors)
        Assert-True (@($errors).Count -eq 0) ('fetch-deps.ps1 存在语法错误: ' + (($errors | ForEach-Object { $_.Message }) -join '; '))
    }

    Invoke-Test 'upstream-lock.json 严格绑定具体上游版本与 SHA-256 哈希' {
        $repoRoot = Split-Path -Parent $PSScriptRoot
        $lockFile = Join-Path $repoRoot 'upstream-lock.json'
        Assert-True (Test-Path -LiteralPath $lockFile -PathType Leaf) ('缺少版本锁定文件: ' + $lockFile)
        $lock = Read-Json $lockFile
        Assert-True ($null -ne $lock.antigravityProxy) '缺少 antigravityProxy 节点'
        Assert-True ([string]$lock.antigravityProxy.tag -match '^v\d+\.\d+\.\d+$') ('上游版本应绑定具体 tag 而非 latest: ' + $lock.antigravityProxy.tag)
        Assert-True ([string]$lock.antigravityProxy.asset -match '\.zip$') ('缺少上游 zip 文件名: ' + $lock.antigravityProxy.asset)
        Assert-True ([string]$lock.antigravityProxy.sha256 -match '^[0-9a-fA-F]{64}$') ('SHA-256 哈希格式无效: ' + $lock.antigravityProxy.sha256)
        Assert-True ($null -ne $lock.mihomo -and [string]$lock.mihomo.tag -match '^v\d+\.\d+\.\d+') ('mihomo 版本应绑定具体 tag: ' + $lock.mihomo.tag)
    }

    Invoke-Test '检测到已启用的 agy-powertools 时自动透传调试端口参数并识别内置代理冲突' {
        $f = Set-Fixture 'powertools-compat'
        $mockHome = Join-Path $f 'home'
        $pluginDir = Join-Path $mockHome '.gemini\config\plugins\agy-powertools'
        $configDir = Join-Path $mockHome '.gemini\config'
        $dataDirPt = Join-Path $mockHome '.gemini\antigravity\plugin_data\agy-powertools'
        New-Item -ItemType Directory -Path $mockHome -Force | Out-Null

        Assert-True (@(Get-UpstreamLaunchArgs -UserHome $mockHome -ExtraArgs @()).Count -eq 0) '未安装 Powertools 时不应附加调试参数'

        New-Item -ItemType Directory -Path $pluginDir,$configDir,$dataDirPt -Force | Out-Null
        Write-Fixture (Join-Path $pluginDir 'plugin.json') '{"name":"agy-powertools"}'
        Write-Fixture (Join-Path $dataDirPt 'settings.json') '{"enabled":true,"proxyEnabled":true,"proxyUrl":"http://127.0.0.1:7897"}'

        $state = Get-PowertoolsState $mockHome
        Assert-True ($state.Installed -and $state.Enabled -and $state.ProxyEnabled -and $state.ProxyUrl -eq 'http://127.0.0.1:7897') '未正确识别 Powertools 启用与代理状态'
        $args1 = @(Get-UpstreamLaunchArgs -UserHome $mockHome -ExtraArgs @())
        Assert-True ($args1.Count -eq 1 -and $args1[0] -eq '--remote-debugging-port=0') ('未自动附加 --remote-debugging-port=0: ' + ($args1 -join ' '))
        $args2 = @(Get-UpstreamLaunchArgs -UserHome $mockHome -ExtraArgs @('--remote-debugging-port=9222', '--foo'))
        Assert-True ($args2.Count -eq 2 -and $args2[0] -eq '--remote-debugging-port=9222') '已有调试端口参数时不应重复附加'

        Write-Fixture (Join-Path $dataDirPt 'settings.json') '{"enabled":false,"proxyEnabled":false}'
        Assert-True (@(Get-UpstreamLaunchArgs -UserHome $mockHome -ExtraArgs @()).Count -eq 0) 'Powertools 禁用时不应附加调试参数'

        Write-Fixture (Join-Path $dataDirPt 'settings.json') '{"enabled":true,"proxyEnabled":false}'
        Write-Fixture (Join-Path $configDir 'config.json') '{"plugins":{"agy-powertools":{"enabled":false}}}'
        Assert-True (@(Get-UpstreamLaunchArgs -UserHome $mockHome -ExtraArgs @()).Count -eq 0) '全局配置禁用 Powertools 时不应附加调试参数'
    }
} finally {
    Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ('Tests: ' + $script:passed + ' passed, ' + $script:failed + ' failed')
if ($script:failed) { exit 1 }
