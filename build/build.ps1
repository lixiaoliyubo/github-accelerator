# -*- coding: utf-8 -*-
# 编译 GitHub 加速器（桌面版）：输出单文件自包含 exe，双击即可运行，目标机器无需装 .NET
# 依赖 .NET SDK 8 及以上（dotnet 命令）
$ErrorActionPreference = 'Stop'

$root    = Split-Path -Parent $PSScriptRoot
$projDir = Join-Path $root 'app\Adb.GitHubAccelerator'
$proj    = Join-Path $projDir 'Adb.GitHubAccelerator.csproj'
$outDir  = Join-Path $root 'dist\publish'
$distExe = Join-Path $root 'dist\GitHub加速器.exe'

$dotnet = 'dotnet'
if (-not (Get-Command $dotnet -ErrorAction SilentlyContinue)) {
    $fallback = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    if (Test-Path $fallback) { $dotnet = $fallback } else { throw '未找到 dotnet 命令，需要 .NET SDK 8 及以上' }
}

if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }

# 编译前先做仓库洁净检查：改名/重构后的旧名空壳、旧产物、旧路径引用一律挡在这里
$check = Join-Path $PSScriptRoot 'check-clean.ps1'
if (Test-Path $check) {
    Write-Host '仓库洁净检查（旧名残留/空壳目录/历史形态）...' -ForegroundColor Cyan
    & powershell -NoProfile -ExecutionPolicy Bypass -File $check
    if ($LASTEXITCODE -ne 0) { throw '仓库洁净检查未通过：先清掉旧名残留再编译' }
}

Write-Host '开始编译（自包含单文件，首次会下载运行时包，耗时取决于网速）...' -ForegroundColor Cyan
& $dotnet publish $proj -c Release -r win-x64 --self-contained true -o $outDir
if ($LASTEXITCODE -ne 0) { throw ('编译失败，退出码 ' + $LASTEXITCODE) }

$single = Join-Path $outDir 'GitHubAccelerator.exe'
if (-not (Test-Path $single)) { throw '编译产物缺失：' + $single }

# 发行目录统一放两份：中文名给用户双击，ASCII 名给平台下载与脚本引用
Copy-Item -LiteralPath $single -Destination $distExe -Force
Copy-Item -LiteralPath $single -Destination (Join-Path $root 'dist\GitHubAccelerator.exe') -Force
Copy-Item (Join-Path $root 'assets\app.ico') (Join-Path $root 'dist\app.ico') -Force

Write-Host ('编译完成：' + $distExe) -ForegroundColor Green
Write-Host ('体积：' + [math]::Round((Get-Item $distExe).Length / 1MB, 1) + ' MB（自包含，含 .NET 运行时）') -ForegroundColor DarkGray
