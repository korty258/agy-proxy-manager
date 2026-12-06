#requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$Upstream,
    [switch]$Mihomo,
    [switch]$Geo,
    [string]$UpstreamTag = '',
    [string]$MihomoTag = '',
    [string]$Proxy = '',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

$Root = $PSScriptRoot
$RepoRoot = Split-Path -Parent $Root
$MihomoDir = Join-Path $Root 'mihomo'
$LockPath = Join-Path $RepoRoot 'upstream-lock.json'

if (-not $Upstream -and -not $Mihomo -and -not $Geo) {
    $Upstream = $true
}

function Write-Step([string]$Message) { Write-Host ('[fetch-deps] ' + $Message) }
function Write-Ok([string]$Message)   { Write-Host ('[fetch-deps] [OK] ' + $Message) -ForegroundColor Green }
function Write-Warn([string]$Message) { Write-Host ('[fetch-deps] 注意: ' + $Message) -ForegroundColor Yellow }

function Get-UpstreamLock {
    if (-not (Test-Path -LiteralPath $LockPath -PathType Leaf)) {
        throw ('找不到上游版本锁定文件: ' + $LockPath)
    }
    try {
        return (Get-Content -LiteralPath $LockPath -Raw -Encoding UTF8 | ConvertFrom-Json)
    } catch {
        throw ('解析 upstream-lock.json 失败: ' + $_.Exception.Message)
    }
}

function Get-WebHeaders {
    $headers = @{ 'User-Agent' = 'agy-proxy-manager-fetch-deps' }
    if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_TOKEN)) {
        $headers['Authorization'] = 'Bearer ' + $env:GITHUB_TOKEN
    }
    return $headers
}

function Invoke-ApiJson([string]$Url) {
    $params = @{
        Uri = $Url
        Headers = (Get-WebHeaders)
        UseBasicParsing = $true
        TimeoutSec = 30
    }
    if (-not [string]::IsNullOrWhiteSpace($Proxy)) { $params['Proxy'] = $Proxy }
    $resp = Invoke-WebRequest @params
    $text = [Text.Encoding]::UTF8.GetString($resp.RawContentStream.ToArray())
    return ($text | ConvertFrom-Json)
}

function Invoke-DownloadFile([string]$Url, [string]$OutFile) {
    $params = @{
        Uri = $Url
        OutFile = $OutFile
        Headers = (Get-WebHeaders)
        UseBasicParsing = $true
        TimeoutSec = 120
    }
    if (-not [string]::IsNullOrWhiteSpace($Proxy)) { $params['Proxy'] = $Proxy }
    Invoke-WebRequest @params | Out-Null
}

function Resolve-Sha256FromSums([string]$SumsPath, [string]$AssetName) {
    foreach ($line in @(Get-Content -LiteralPath $SumsPath -Encoding UTF8)) {
        if ($line -match '^\s*([0-9a-fA-F]{64})\s+\*?(.+?)\s*$') {
            if ($Matches[2].Trim() -ieq $AssetName) {
                return $Matches[1].ToLowerInvariant()
            }
        }
    }
    return ''
}

function Install-UpstreamAntigravityProxy {
    $lock = $null
    if (Test-Path -LiteralPath $LockPath -PathType Leaf) {
        $lock = Get-UpstreamLock
    } elseif ([string]::IsNullOrWhiteSpace($UpstreamTag)) {
        throw ('找不到上游版本锁定文件: ' + $LockPath + '（若需强制指定版本，请附加 -UpstreamTag）')
    }

    $usePinned = ($null -ne $lock -and $null -ne $lock.antigravityProxy -and
        ([string]::IsNullOrWhiteSpace($UpstreamTag) -or $UpstreamTag -eq [string]$lock.antigravityProxy.tag))

    $repo = if ($lock -and $lock.antigravityProxy -and $lock.antigravityProxy.repo) {
        [string]$lock.antigravityProxy.repo
    } else {
        'yuaotian/antigravity-proxy'
    }

    $tag = ''
    $assetName = ''
    $downloadUrl = ''
    $expectedHash = ''
    $sumsUrl = ''

    if ($usePinned) {
        $tag = [string]$lock.antigravityProxy.tag
        $assetName = [string]$lock.antigravityProxy.asset
        $expectedHash = ([string]$lock.antigravityProxy.sha256).ToLowerInvariant()
        if ([string]::IsNullOrWhiteSpace($tag) -or [string]::IsNullOrWhiteSpace($assetName) -or $expectedHash -notmatch '^[0-9a-f]{64}$') {
            throw 'upstream-lock.json 中的 antigravityProxy 字段不完整或 SHA-256 格式无效'
        }
        $downloadUrl = 'https://github.com/' + $repo + '/releases/download/' + $tag + '/' + $assetName
        Write-Step ('使用锁定上游版本: ' + $repo + ' ' + $tag + ' (' + $assetName + ')')
    } else {
        Write-Warn ('当前正在覆盖 upstream-lock.json 锁定版本，改用自定义 -UpstreamTag=' + $UpstreamTag)
        $apiUrl = if ($UpstreamTag -eq 'latest') {
            'https://api.github.com/repos/' + $repo + '/releases/latest'
        } else {
            'https://api.github.com/repos/' + $repo + '/releases/tags/' + $UpstreamTag
        }
        Write-Step ('正在查询上游 ' + $repo + ' Release (' + $UpstreamTag + ') ...')
        $rel = Invoke-ApiJson $apiUrl
        $tag = [string]$rel.tag_name
        $zipAsset = @($rel.assets | Where-Object { $_.name -match '^antigravity-proxy-.*-ide-lite-win-x64\.zip$' }) | Select-Object -First 1
        if (-not $zipAsset) {
            $zipAsset = @($rel.assets | Where-Object { $_.name -match '^antigravity-proxy-.*-ide-win-x64\.zip$' }) | Select-Object -First 1
        }
        if (-not $zipAsset) {
            throw ('上游 Release ' + $tag + ' 中未找到 *-ide-lite-win-x64.zip 或 *-ide-win-x64.zip 发行包')
        }
        $assetName = [string]$zipAsset.name
        $downloadUrl = [string]$zipAsset.browser_download_url
        $sumsAsset = @($rel.assets | Where-Object { $_.name -ieq 'SHA256SUMS.txt' }) | Select-Object -First 1
        if ($sumsAsset) { $sumsUrl = [string]$sumsAsset.browser_download_url }
    }

    $tmpDir = Join-Path $env:TEMP ('agy-fetch-upstream-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmpDir -Force | Out-Null
    try {
        $zipPath = Join-Path $tmpDir $assetName
        Write-Step ('下载上游包: ' + $assetName + ' ...')
        Invoke-DownloadFile $downloadUrl $zipPath

        $actualHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($usePinned) {
            if ($actualHash -ne $expectedHash) {
                throw ('锁定 SHA256 校验失败! 预期=' + $expectedHash + ' 实际=' + $actualHash)
            }
            Write-Ok ('锁定 SHA256 校验通过: ' + $actualHash)
        } elseif (-not [string]::IsNullOrWhiteSpace($sumsUrl)) {
            $sumsPath = Join-Path $tmpDir 'SHA256SUMS.txt'
            Invoke-DownloadFile $sumsUrl $sumsPath
            $expectedHash = Resolve-Sha256FromSums $sumsPath $assetName
            if (-not $expectedHash) {
                throw ('SHA256SUMS.txt 中未找到 ' + $assetName + ' 的校验项')
            }
            if ($actualHash -ne $expectedHash) {
                throw ('SHA256 校验失败! 预期=' + $expectedHash + ' 实际=' + $actualHash)
            }
            Write-Ok ('SHA256 校验通过: ' + $actualHash)
        } else {
            Write-Step ('上游未提供 SHA256SUMS.txt，文件 SHA256: ' + $actualHash)
        }

        $extractDir = Join-Path $tmpDir 'extracted'
        Expand-Archive -LiteralPath $zipPath -DestinationPath $extractDir -Force

        $srcRoot = $extractDir
        $topItems = @(Get-ChildItem -LiteralPath $extractDir -Force)
        if ($topItems.Count -eq 1 -and $topItems[0].PSIsContainer) {
            $srcRoot = $topItems[0].FullName
        }

        $protected = @('agy-proxy', 'uninstall.bat', 'README.md', 'README.en.md', 'LICENSE', 'upstream-lock.json', 'THIRD_PARTY_LICENSES', '.git', '.github', '.gitignore', '.gitattributes')
        foreach ($item in @(Get-ChildItem -LiteralPath $srcRoot -Force)) {
            if ($protected -contains $item.Name) { continue }
            $dst = Join-Path $RepoRoot $item.Name
            if ((Test-Path -LiteralPath $dst) -and -not $Force) {
                if ($item.PSIsContainer) {
                    Copy-Item -LiteralPath $item.FullName -Destination $RepoRoot -Recurse -Force
                } else {
                    Copy-Item -LiteralPath $item.FullName -Destination $dst -Force
                }
            } else {
                Copy-Item -LiteralPath $item.FullName -Destination $RepoRoot -Recurse -Force
            }
        }

        $metaText = @(
            ('Upstream: https://github.com/' + $repo),
            ('Tag: ' + $tag),
            ('Asset: ' + $assetName),
            ('SHA256: ' + $actualHash),
            ('Pinned: ' + $(if ($usePinned) { 'true' } else { 'false' })),
            ('FetchedAtUTC: ' + (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'))
        ) -join "`r`n"
        [IO.File]::WriteAllText((Join-Path $RepoRoot 'UPSTREAM_VERSION.txt'), $metaText + "`r`n", (New-Object System.Text.UTF8Encoding($false)))
        Write-Ok ('已集成上游 ' + $repo + ' ' + $tag + ' 到: ' + $RepoRoot)
    } finally {
        Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Install-MihomoCore {
    if (-not (Test-Path -LiteralPath $MihomoDir -PathType Container)) {
        New-Item -ItemType Directory -Path $MihomoDir -Force | Out-Null
    }
    $targetExe = Join-Path $MihomoDir 'mihomo-windows-amd64-v3.exe'
    if ((Test-Path -LiteralPath $targetExe -PathType Leaf) -and -not $Force) {
        Write-Step ('已存在 Mihomo 内核，跳过下载（附加 -Force 可覆盖）: ' + $targetExe)
        return
    }

    $repo = 'MetaCubeX/mihomo'
    $effectiveTag = $MihomoTag
    if ([string]::IsNullOrWhiteSpace($effectiveTag)) {
        if (Test-Path -LiteralPath $LockPath -PathType Leaf) {
            $lock = Get-UpstreamLock
            if ($lock -and $lock.mihomo -and -not [string]::IsNullOrWhiteSpace([string]$lock.mihomo.tag)) {
                $effectiveTag = [string]$lock.mihomo.tag
            }
            if ($lock -and $lock.mihomo -and -not [string]::IsNullOrWhiteSpace([string]$lock.mihomo.repo)) {
                $repo = [string]$lock.mihomo.repo
            }
        }
        if ([string]::IsNullOrWhiteSpace($effectiveTag)) { $effectiveTag = 'latest' }
    }

    $tmpDir = Join-Path $env:TEMP ('agy-fetch-mihomo-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmpDir -Force | Out-Null
    try {
        $zipPath = ''
        $tag = $effectiveTag

        if ($effectiveTag -ne 'latest') {
            $directAsset = 'mihomo-windows-amd64-v3-' + $effectiveTag + '.zip'
            $directUrl = 'https://github.com/' + $repo + '/releases/download/' + $effectiveTag + '/' + $directAsset
            $zipPath = Join-Path $tmpDir $directAsset
            try {
                Write-Step ('使用锁定 Mihomo 版本: ' + $effectiveTag + ' (' + $directAsset + ') ...')
                Invoke-DownloadFile $directUrl $zipPath
            } catch {
                $zipPath = ''
            }
        }

        if (-not $zipPath -or -not (Test-Path -LiteralPath $zipPath -PathType Leaf)) {
            $apiUrl = if ($effectiveTag -eq 'latest') {
                'https://api.github.com/repos/' + $repo + '/releases/latest'
            } else {
                'https://api.github.com/repos/' + $repo + '/releases/tags/' + $effectiveTag
            }
            Write-Step ('正在查询官方 ' + $repo + ' Release (' + $effectiveTag + ') ...')
            $rel = Invoke-ApiJson $apiUrl
            $tag = [string]$rel.tag_name
            $asset = @($rel.assets | Where-Object { $_.name -match '^mihomo-windows-amd64-v3-v[0-9].*\.zip$' }) | Select-Object -First 1
            if (-not $asset) {
                $asset = @($rel.assets | Where-Object { $_.name -match '^mihomo-windows-amd64-v[0-9].*\.zip$' }) | Select-Object -First 1
            }
            if (-not $asset) {
                throw ('未在 ' + $repo + ' ' + $tag + ' 中找到 Windows amd64 zip 资产')
            }
            $zipPath = Join-Path $tmpDir $asset.name
            Write-Step ('下载 Mihomo 内核: ' + $asset.name + ' ...')
            Invoke-DownloadFile $asset.browser_download_url $zipPath
        }

        $extractDir = Join-Path $tmpDir 'extracted'
        Expand-Archive -LiteralPath $zipPath -DestinationPath $extractDir -Force
        $exe = @(Get-ChildItem -LiteralPath $extractDir -Filter 'mihomo*.exe' -File -Recurse) | Select-Object -First 1
        if (-not $exe) { throw '压缩包内未找到 mihomo*.exe' }
        Copy-Item -LiteralPath $exe.FullName -Destination $targetExe -Force
        Write-Ok ('已下载 Mihomo ' + $tag + ' -> ' + $targetExe)
    } finally {
        Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Install-GeoDatabases {
    if (-not (Test-Path -LiteralPath $MihomoDir -PathType Container)) {
        New-Item -ItemType Directory -Path $MihomoDir -Force | Out-Null
    }
    $urls = @{
        'geoip.dat'   = 'https://github.com/MetaCubeX/meta-rules-dat/releases/latest/download/geoip.dat'
        'geosite.dat' = 'https://github.com/MetaCubeX/meta-rules-dat/releases/latest/download/geosite.dat'
    }
    foreach ($name in $urls.Keys) {
        $dst = Join-Path $MihomoDir $name
        if ((Test-Path -LiteralPath $dst -PathType Leaf) -and -not $Force) {
            Write-Step ('已存在 ' + $name + '，跳过下载（附加 -Force 可覆盖）')
            continue
        }
        Write-Step ('下载 ' + $name + ' ...')
        Invoke-DownloadFile $urls[$name] $dst
        Write-Ok ('已保存: ' + $dst)
    }
}

if ($Upstream) { Install-UpstreamAntigravityProxy }
if ($Mihomo)   { Install-MihomoCore }
if ($Geo)      { Install-GeoDatabases }

Write-Step '完成。若尚未配置代理节点，请复制 agy-proxy\mihomo\config.example.yaml 为 config.yaml 后填入你的节点。'
