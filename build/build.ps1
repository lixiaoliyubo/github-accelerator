# -*- coding: utf-8 -*-
# 编译 GitHub 加速器.exe（依赖 .NET Framework 4.x 自带的 csc.exe，无需装 SDK）
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$csc  = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw '未找到 csc.exe，需要 .NET Framework 4.x' }

$out    = Join-Path $root 'dist\GitHub加速器.exe'
$outDir = Split-Path -Parent $out
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }

$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path $fw)) { $fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }

$args = @(
    '/nologo',
    '/target:winexe',
    '/platform:anycpu',
    '/optimize+',
    '/codepage:65001',
    ('/win32icon:' + (Join-Path $root 'assets\app.ico')),
    ('/win32manifest:' + (Join-Path $root 'src\app.manifest')),
    ('/resource:' + (Join-Path $root 'src\GitHubAccelerator.ps1') + ',GitHubAccelerator.ps1'),
    ('/r:' + (Join-Path $fw 'System.Windows.Forms.dll')),
    ('/out:' + $out),
    (Join-Path $root 'src\Launcher.cs')
)

& $csc $args
if ($LASTEXITCODE -ne 0) { throw ('编译失败，退出码 ' + $LASTEXITCODE) }

Write-Host ('编译完成：' + $out) -ForegroundColor Green
Write-Host ('体积：' + [math]::Round((Get-Item $out).Length / 1KB, 1) + ' KB') -ForegroundColor DarkGray
