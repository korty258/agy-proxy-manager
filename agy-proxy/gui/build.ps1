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

if (-not (Test-Path -LiteralPath $AssetsDir -PathType Container)) {
    New-Item -ItemType Directory -Path $AssetsDir -Force | Out-Null
}
$iconPath = Join-Path $AssetsDir 'app.ico'
try {
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object System.Drawing.Bitmap(48, 48)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)
    $pts = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF(24, 3)),
        (New-Object System.Drawing.PointF(42, 10)),
        (New-Object System.Drawing.PointF(40, 27)),
        (New-Object System.Drawing.PointF(24, 45)),
        (New-Object System.Drawing.PointF(8, 27)),
        (New-Object System.Drawing.PointF(6, 10))
    )
    $fill = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(15, 23, 42))
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(14, 165, 233), 3.5)
    $dot = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(16, 185, 129))
    $g.FillPolygon($fill, $pts)
    $g.DrawPolygon($pen, $pts)
    $g.FillEllipse($dot, 16, 16, 16, 16)
    $hIcon = $bmp.GetHicon()
    $ico = [System.Drawing.Icon]::FromHandle($hIcon)
    $fs = New-Object System.IO.FileStream($iconPath, [System.IO.FileMode]::Create)
    $ico.Save($fs)
    $fs.Close()
    $ico.Dispose()
    $dot.Dispose(); $pen.Dispose(); $fill.Dispose(); $g.Dispose(); $bmp.Dispose()
} catch { }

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
