# -*- coding: utf-8 -*-
# 仓库洁净检查：改名/重构后容易漏掉的旧名残留，一律在编译前查出来
# 检查对象：目录名、文件名（含 bin/obj 缓存）、源码引用、根目录残壳、git 历史形态
# 用法：powershell -NoProfile -ExecutionPolicy Bypass -File .\build\check-clean.ps1
# 退出码：0 全部通过；1 有失败项
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
$fail = 0
$okCount = 0

function Pass { param([string]$Text) Write-Host ('[OK]   ' + $Text) -ForegroundColor Green; $script:okCount++ }
function Fail { param([string]$Text) Write-Host ('[FAIL] ' + $Text) -ForegroundColor Red; $script:fail++ }
function Warn2 { param([string]$Text) Write-Host ('[WARN] ' + $Text) -ForegroundColor Yellow }

try {
    # 1) 目录名里不许带技术栈后缀（只剩 bin/obj 的空壳最容易漏，这里连隐藏目录一起查）
    $badDirs = Get-ChildItem -Recurse -Directory -Force |
        Where-Object { $_.FullName -notmatch '\\\.git\\' -and $_.Name -match '(^|[.])Wpf($|[.])' }
    if ($badDirs) { Fail ('目录名带 .Wpf：' + (($badDirs | ForEach-Object { $_.FullName.Replace($root + '\', '') }) -join ' | ')) }
    else { Pass '目录名无 .Wpf 后缀残留' }

    # 2) 旧项目名的空壳目录（改名后只剩 bin/obj 的那种）
    $shellDirs = Get-ChildItem -Recurse -Directory -Force |
        Where-Object { $_.FullName -notmatch '\\\.git\\' -and $_.Name -match '^GitHubAccelerator(\.Tests|\.Wpf)$' }
    if ($shellDirs) { Fail ('旧项目名空壳目录：' + (($shellDirs | ForEach-Object { $_.FullName.Replace($root + '\', '') }) -join ' | ')) }
    else { Pass '无旧项目名空壳目录' }

    # 3) bin/obj 里混进的旧项目名产物
    $badFiles = Get-ChildItem -Recurse -File -Force |
        Where-Object { $_.FullName -notmatch '\\\.git\\' -and $_.Name -match '^(GitHubAccelerator\.Tests|GitHubAccelerator\.Wpf)' }
    if ($badFiles) { Fail ('旧项目名产物：' + (($badFiles | ForEach-Object { $_.FullName.Replace($root + '\', '') }) -join ' | ')) }
    else { Pass '无旧项目名产物' }

    # 4) 源码/脚本/文档里的旧路径引用
    $refFiles = Get-ChildItem -Recurse -File -Include *.cs, *.xaml, *.csproj, *.ps1, *.yml, *.md, *.props, *.sln, *.json, *.manifest, *.gitignore |
        Where-Object { $_.FullName -notmatch '\\(bin|obj|dist|\.git)\\' -and $_.Name -ne 'check-clean.ps1' }
    $needle = 'Adb\.GitHubAccelerator\.Wpf|Github加速器\.sln' + '|wpf' + '-publish'
    $refs = $refFiles | Select-String -Pattern $needle
    if ($refs) { Fail ('旧路径引用：' + (($refs | ForEach-Object { $_.Filename + ':' + $_.LineNumber }) -join ' | ')) }
    else { Pass '源码与脚本无旧路径引用' }

    # 5) 根目录不许出现 bin/obj 空壳（项目文件必须分层，不能摊在根上）
    $rootShell = @('bin', 'obj') | Where-Object { Test-Path (Join-Path $root $_) }
    if ($rootShell) { Fail ('根目录残留：' + ($rootShell -join ', ')) }
    else { Pass '根目录无 bin/obj 残壳' }

    # 6) 解决方案里只允许 Adb. 开头的项目
    $sln = Get-ChildItem -Filter '*.sln' | Select-Object -First 1
    if (-not $sln) { Fail '仓库根缺少解决方案文件' }
    else {
        $projs = Select-String -Path $sln.FullName -Pattern 'Project\("\{FAE04EC0' |
            ForEach-Object { [regex]::Match($_.Line, '= "([^"]+)"').Groups[1].Value }
        $nonAdb = $projs | Where-Object { $_ -notmatch '^Adb\.' }
        if ($nonAdb) { Fail ('解决方案里含非 Adb. 前缀项目：' + ($nonAdb -join ', ')) }
        else { Pass ('解决方案项目均 Adb. 前缀（' + ($projs -join ', ') + '）') }
    }

    # 7) 磁盘上不允许有未被解决方案引用的独立 csproj（防止改了名还留旧工程）
    $allProj = Get-ChildItem -Recurse -File -Filter '*.csproj' |
        Where-Object { $_.FullName -notmatch '\\(bin|obj|dist|\.git)\\' }
    if ($allProj.Count -ne $projs.Count) { Fail ('磁盘 csproj 数 ' + $allProj.Count + ' 与解决方案引用数 ' + $projs.Count + ' 不一致：' + (($allProj | ForEach-Object { $_.FullName.Replace($root + '\', '') }) -join ' | ')) }
    else { Pass ('磁盘 csproj 与解决方案一致（' + $allProj.Count + ' 个）') }

    # 8) 仓库形态：不保留历史 = 单提交 + 单 tag
    if (Test-Path (Join-Path $root '.git')) {
        $commits = [int](& git rev-list --count HEAD)
        $tags = @(& git tag)
        if ($commits -ne 1) { Fail ('提交数 ' + $commits + '，按「不保留历史」应为 1') } else { Pass '提交数为 1' }
        if ($tags.Count -ne 1) { Fail ('tag 数 ' + $tags.Count + '，应为 1：' + ($tags -join ',')) } else { Pass ('tag 只有 ' + $tags[0]) }
    }
    else { Warn2 '当前目录不是 git 仓库，跳过历史形态检查' }
}
finally {
    Pop-Location
}

Write-Host ''
if ($fail -gt 0) {
    Write-Host ('洁净检查未通过：' + $fail + ' 项失败，' + $okCount + ' 项通过') -ForegroundColor Red
    exit 1
}
Write-Host ('洁净检查全部通过（' + $okCount + ' 项）') -ForegroundColor Green
exit 0
