#requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$RunSelfTest
)

$ErrorActionPreference = 'Stop'
$GuiDir = $PSScriptRoot
$SrcDir = Join-Path $GuiDir 'src'
$AssetsDir = Join-Path $SrcDir 'Assets'
$PublishDir = Join-Path $GuiDir 'publish'
$Csproj = Join-Path $SrcDir 'AgyProxyManager.csproj'
$OutExe = Join-Path $PublishDir 'AgyProxyManager.exe'

$candidates = New-Object System.Collections.Generic.List[string]
$cmdDotnet = (Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
if ($cmdDotnet) { $candidates.Add($cmdDotnet) }
$userDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
$sysDotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
foreach ($p in @($userDotnet, $sysDotnet)) {
    if ($p -and ($candidates -notcontains $p)) { $candidates.Add($p) }
}

$dotnet = ''
foreach ($cand in $candidates) {
    if (-not (Test-Path -LiteralPath $cand -PathType Leaf)) { continue }
    $sdks = & $cand --list-sdks 2>$null
    if ($LASTEXITCODE -eq 0 -and ($sdks | Where-Object { $_ -match '^10\.' })) {
        $dotnet = $cand
        break
    }
}
if (-not $dotnet) {
    throw '未检测到 .NET 10 SDK，请安装 .NET 10 SDK（系统级 winget install Microsoft.DotNet.SDK.10 或用户级 dotnet-install.ps1 -Channel 10.0）'
}
$env:DOTNET_ROOT = Split-Path -Parent $dotnet
$env:DOTNET_MULTILEVEL_LOOKUP = '0'

$iconPath = Join-Path $AssetsDir 'app.ico'
$pngPath = Join-Path $AssetsDir 'app-icon.png'
if (-not (Test-Path -LiteralPath $iconPath -PathType Leaf)) {
    throw ('缺少应用图标: ' + $iconPath)
}
if (-not (Test-Path -LiteralPath $pngPath -PathType Leaf)) {
    throw ('缺少标题栏图标: ' + $pngPath)
}

if (Test-Path -LiteralPath $PublishDir -PathType Container) {
    Remove-Item -LiteralPath $PublishDir -Recurse -Force
}

Write-Host '[build] 正在使用 .NET 10 + WinUI 3 (Windows App SDK Self-Contained) 发布 AgyProxyManager.exe ...'
& $dotnet publish $Csproj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:Platform=x64 `
    -p:WindowsAppSDKSelfContained=true `
    -o $PublishDir
if ($LASTEXITCODE -ne 0) {
    throw ('dotnet publish 失败，退出码 ' + $LASTEXITCODE)
}

if (-not (Test-Path -LiteralPath $OutExe -PathType Leaf)) {
    throw ('未找到发布产物: ' + $OutExe)
}

$totalBytes = (Get-ChildItem -LiteralPath $PublishDir -Recurse -File | Measure-Object -Property Length -Sum).Sum
Write-Host ('[build] 发布成功: ' + $OutExe + ' (完整自包含目录 ' + [math]::Round($totalBytes / 1MB, 1) + ' MB)')

if ($RunSelfTest) {
    Write-Host '[build] 正在执行 --self-test 自检 ...'
    $proc = Start-Process -FilePath $OutExe -ArgumentList '--self-test' -NoNewWindow -PassThru -Wait
    if ($proc.ExitCode -ne 0) {
        throw ('自检失败，退出码 ' + $proc.ExitCode)
    }
    Write-Host '[build] --self-test 自检通过 (ExitCode=0)'
}
