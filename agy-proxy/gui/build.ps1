#requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$RunSelfTest
)

$ErrorActionPreference = 'Stop'
$GuiDir = $PSScriptRoot
$SrcDir = Join-Path $GuiDir 'src'
$OutExe = Join-Path $GuiDir 'AgyProxyManager.exe'

$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) {
    throw ('找不到 .NET Framework 编译器: ' + $csc)
}

$sources = @(
    (Join-Path $SrcDir 'Program.cs'),
    (Join-Path $SrcDir 'ProxyPaths.cs'),
    (Join-Path $SrcDir 'StatusMonitor.cs'),
    (Join-Path $SrcDir 'ScriptRunner.cs'),
    (Join-Path $SrcDir 'Theme.cs'),
    (Join-Path $SrcDir 'ModernControls.cs'),
    (Join-Path $SrcDir 'MainForm.cs')
)

foreach ($s in $sources) {
    if (-not (Test-Path -LiteralPath $s -PathType Leaf)) { throw ('缺少源码文件: ' + $s) }
}

$iconPath = Join-Path $GuiDir 'app.ico'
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

$argsList = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    '/codepage:65001',
    '/utf8output',
    '/warn:4',
    '/warnaserror-',
    ('/out:' + $OutExe),
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Web.Extensions.dll',
    '/r:System.Management.dll'
)
if (Test-Path -LiteralPath $iconPath -PathType Leaf) {
    $argsList += ('/win32icon:' + $iconPath)
}
$argsList += $sources

Write-Host '[build] 正在编译 AgyProxyManager.exe ...'
$output = & $csc @argsList 2>&1
if ($output) { $output | ForEach-Object { Write-Host $_ } }
if ($LASTEXITCODE -ne 0) {
    throw ('编译失败，退出码 ' + $LASTEXITCODE)
}

$item = Get-Item -LiteralPath $OutExe
Write-Host ('[build] 编译成功: ' + $OutExe + ' (' + [math]::Round($item.Length / 1KB, 1) + ' KB)')

if ($RunSelfTest) {
    Write-Host '[build] 正在执行 --self-test 自检 ...'
    $proc = Start-Process -FilePath $OutExe -ArgumentList '--self-test' -NoNewWindow -PassThru -Wait
    if ($proc.ExitCode -ne 0) {
        throw ('自检失败，退出码 ' + $proc.ExitCode)
    }
    Write-Host '[build] --self-test 自检通过 (ExitCode=0)'
}
