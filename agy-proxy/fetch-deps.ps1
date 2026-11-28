#requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$Upstream,
    [switch]$Mihomo,
    [switch]$Geo,
    [string]$UpstreamTag = 'latest',
    [string]$MihomoTag = 'latest',
    [string]$Proxy = '',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

$Root = $PSScriptRoot
$RepoRoot = Split-Path -Parent $Root
$MihomoDir = Join-Path $Root 'mihomo'

if (-not $Upstream -and -not $Mihomo -and -not $Geo) {
    $Upstream = $true
}

function Write-Step([string]$Message) { Write-Host ('[fetch-deps] ' + $Message) }
function Write-Ok([string]$Message)   { Write-Host ('[fetch-deps] [OK] ' + $Message) -ForegroundColor Green }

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
    $apiUrl = if ($UpstreamTag -eq 'latest' -or [string]::IsNullOrWhiteSpace($UpstreamTag)) {
        'https://api.github.com/repos/yuaotian/antigravity-proxy/releases/latest'
    } else {
        'https://api.github.com/repos/yuaotian/antigravity-proxy/releases/tags/' + $UpstreamTag
    }

    Write-Step ('正在查询上游 yuaotian/antigravity-proxy Release (' + $UpstreamTag + ') ...')
    $rel = Invoke-ApiJson $apiUrl
    $tag = [string]$rel.tag_name
    $zipAsset = @($rel.assets | Where-Object { $_.name -match '^antigravity-proxy-.*-ide-win-x64\.zip$' }) | Select-Object -First 1
    if (-not $zipAsset) {
        throw ('上游 Release ' + $tag + ' 中未找到 *-ide-win-x64.zip 发行包')
    }
    $sumsAsset = @($rel.assets | Where-Object { $_.name -ieq 'SHA256SUMS.txt' }) | Select-Object -First 1

    $tmpDir = Join-Path $env:TEMP ('agy-fetch-upstream-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmpDir -Force | Out-Null
    try {
        $zipPath = Join-Path $tmpDir $zipAsset.name
        Write-Step ('下载上游包: ' + $zipAsset.name + ' ...')
        Invoke-DownloadFile $zipAsset.browser_download_url $zipPath

        $actualHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($sumsAsset) {
            $sumsPath = Join-Path $tmpDir 'SHA256SUMS.txt'
            Invoke-DownloadFile $sumsAsset.browser_download_url $sumsPath
            $expectedHash = Resolve-Sha256FromSums $sumsPath $zipAsset.name
            if (-not $expectedHash) {
                throw ('SHA256SUMS.txt 中未找到 ' + $zipAsset.name + ' 的校验项')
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

        $protected = @('agy-proxy', 'uninstall.bat', 'README.md', 'README.en.md', 'LICENSE', 'THIRD_PARTY_LICENSES', '.git', '.github', '.gitignore', '.gitattributes')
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
            'Upstream: https://github.com/yuaotian/antigravity-proxy',
            ('Tag: ' + $tag),
            ('Asset: ' + $zipAsset.name),
            ('SHA256: ' + $actualHash),
            ('FetchedAtUTC: ' + (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'))
        ) -join "`r`n"
        [IO.File]::WriteAllText((Join-Path $RepoRoot 'UPSTREAM_VERSION.txt'), $metaText + "`r`n", (New-Object System.Text.UTF8Encoding($false)))
        Write-Ok ('已集成上游 antigravity-proxy ' + $tag + ' 到: ' + $RepoRoot)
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

    $apiUrl = if ($MihomoTag -eq 'latest' -or [string]::IsNullOrWhiteSpace($MihomoTag)) {
        'https://api.github.com/repos/MetaCubeX/mihomo/releases/latest'
    } else {
        'https://api.github.com/repos/MetaCubeX/mihomo/releases/tags/' + $MihomoTag
    }

    Write-Step ('正在查询官方 MetaCubeX/mihomo Release (' + $MihomoTag + ') ...')
    $rel = Invoke-ApiJson $apiUrl
    $tag = [string]$rel.tag_name
    $asset = @($rel.assets | Where-Object { $_.name -match '^mihomo-windows-amd64-v3-v[0-9].*\.zip$' }) | Select-Object -First 1
    if (-not $asset) {
        $asset = @($rel.assets | Where-Object { $_.name -match '^mihomo-windows-amd64-v[0-9].*\.zip$' }) | Select-Object -First 1
    }
    if (-not $asset) {
        throw ('未在 MetaCubeX/mihomo ' + $tag + ' 中找到 Windows amd64 zip 资产')
    }

    $tmpDir = Join-Path $env:TEMP ('agy-fetch-mihomo-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmpDir -Force | Out-Null
    try {
        $zipPath = Join-Path $tmpDir $asset.name
        Write-Step ('下载 Mihomo 内核: ' + $asset.name + ' ...')
        Invoke-DownloadFile $asset.browser_download_url $zipPath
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
