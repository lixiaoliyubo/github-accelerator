<#
  一键发版脚本
  流程：改版本号 → 编译 exe → 提交 → 打 tag → 推 GitHub/Gitee（带 tag）
        → 等 GitHub Actions 建 Release → 建 Gitee 发行版并上传 exe

  用法：
    .\build\release.ps1 -Version 1.2.0
    .\build\release.ps1 -Version 1.2.1 -Notes "修复 xxx"

  令牌来源：优先环境变量 GITHUB_TOKEN / GITEE_TOKEN，
           否则从 E:\KnowledgeBase\kb\profile\accounts.md 读取。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Notes = '',
    [switch]$SkipPush
)

$ErrorActionPreference = 'Continue'
try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch { }

$Root = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
$Owner = 'lixiaoliyubo'
$Repo = 'github-accelerator'
$Tag = 'v' + $Version

function Write-Step { param([string]$Text) Write-Host ('>> ' + $Text) -ForegroundColor Cyan }
function Write-Ok { param([string]$Text) Write-Host ('   ' + $Text) -ForegroundColor Green }
function Write-Warn2 { param([string]$Text) Write-Host ('   ' + $Text) -ForegroundColor Yellow }

function Push-WithRetry {
    param([string]$Url, [string]$Ref, [int]$Retries = 3)
    for ($i = 1; $i -le $Retries; $i++) {
        git push -f $Url $Ref 2>&1 | Out-Null
        if ($LASTEXITCODE -eq 0) { return $true }
        Write-Warn2 ('推送失败（第 ' + $i + ' 次）：' + $Ref)
        Start-Sleep -Seconds 3
    }
    return $false
}

# ---------- 令牌 ----------
function Get-Token {
    param([ValidateSet('github', 'gitee')][string]$Kind)
    if ($Kind -eq 'github') {
        if ($env:GITHUB_TOKEN) { return $env:GITHUB_TOKEN }
    } else {
        if ($env:GITEE_TOKEN) { return $env:GITEE_TOKEN }
    }
    $kb = 'E:\KnowledgeBase\kb\profile\accounts.md'
    if (-not (Test-Path -LiteralPath $kb)) { return '' }
    $text = [IO.File]::ReadAllText($kb)
    if ($Kind -eq 'github') {
        $m = [regex]::Match($text, 'github_pat_[A-Za-z0-9_]+')
        if ($m.Success) { return $m.Value }
    } else {
        $m = [regex]::Match($text, '(?i)gitee[^\r\n]{0,80}?\b([0-9a-f]{32})\b')
        if ($m.Success) { return $m.Groups[1].Value }
    }
    return ''
}

$ghToken = Get-Token github
$gtToken = Get-Token gitee
if (-not $SkipPush -and ([string]::IsNullOrEmpty($ghToken) -or [string]::IsNullOrEmpty($gtToken))) {
    throw '缺少令牌：请设置 GITHUB_TOKEN / GITEE_TOKEN，或确认 accounts.md 存在。'
}

# ---------- 1. 改版本号 ----------
Write-Step ('版本号改为 ' + $Version)
$ps1 = Join-Path $Root 'src\GitHubAccelerator.ps1'
$cs = Join-Path $Root 'src\Launcher.cs'
$t = [IO.File]::ReadAllText($ps1)
$t = [regex]::Replace($t, "\`$script:Version\s*=\s*'\d+\.\d+\.\d+'", "`$script:Version = '$Version'")
[IO.File]::WriteAllText($ps1, $t, (New-Object System.Text.UTF8Encoding($true)))
$c = [IO.File]::ReadAllText($cs)
$c = [regex]::Replace($c, 'AssemblyVersion\("\d+\.\d+\.\d+\.\d+"\)', ('AssemblyVersion("' + $Version + '.0")'))
$c = [regex]::Replace($c, 'AssemblyFileVersion\("\d+\.\d+\.\d+\.\d+"\)', ('AssemblyFileVersion("' + $Version + '.0")'))
[IO.File]::WriteAllText($cs, $c, (New-Object System.Text.UTF8Encoding($true)))
Write-Ok ('脚本版本：' + (([regex]::Match([IO.File]::ReadAllText($ps1), "\`$script:Version = '([^']+)'" )).Groups[1].Value))

# ---------- 2. 编译 ----------
Write-Step '编译 exe'
& (Join-Path $Root 'build\build.ps1')
$exe = Join-Path $Root 'dist\GitHub加速器.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw '编译产物不存在' }
Write-Ok ('exe 大小 ' + [int]((Get-Item -LiteralPath $exe).Length / 1KB) + ' KB')
# 发行资产用 ASCII 文件名，避免平台对中文名的编码差异
$exeAscii = Join-Path $Root 'dist\GitHubAccelerator.exe'
Copy-Item -LiteralPath $exe -Destination $exeAscii -Force

# ---------- 3. 提交 + 打 tag ----------
Write-Step '提交并打 tag'
Push-Location $Root
try {
    git add -A
    $msg = 'release: ' + $Tag
    if (-not [string]::IsNullOrWhiteSpace($Notes)) { $msg = $msg + ' - ' + ($Notes -replace "`r?`n", ' ') }
    git -c user.name="源动力" -c user.email="127341626@qq.com" commit -m $msg 2>&1 | Out-Null
    git tag -d $Tag 2>&1 | Out-Null
    git tag -a $Tag -m $msg
    Write-Ok ('tag ' + $Tag + ' 已创建')
} finally {
    Pop-Location
}

# ---------- 4. 推送双端 ----------
if (-not $SkipPush) {
    Write-Step '推送代码与 tag'
    Push-Location $Root
    try {
        $ghUrl = 'https://' + $Owner + ':' + $ghToken + '@github.com/' + $Owner + '/' + $Repo + '.git'
        $gtUrl = 'https://' + $Owner + ':' + $gtToken + '@gitee.com/' + $Owner + '/' + $Repo + '.git'
        if (-not (Push-WithRetry $ghUrl 'main:main')) { throw 'GitHub 分支推送失败' }
        if (-not (Push-WithRetry $ghUrl ('refs/tags/' + $Tag))) { throw 'GitHub tag 推送失败' }
        Write-Ok 'GitHub 已推送'
        if (-not (Push-WithRetry $gtUrl 'main:main')) { throw 'Gitee 分支推送失败' }
        if (-not (Push-WithRetry $gtUrl ('refs/tags/' + $Tag))) { throw 'Gitee tag 推送失败' }
        Write-Ok 'Gitee 已推送'
        git remote -v | Out-Null
    } finally {
        Pop-Location
    }
}

# ---------- 5. 等 GitHub Actions 产出 Release ----------
Write-Step '等待 GitHub Actions 创建 Release'
$ghHeaders = @{ Authorization = 'Bearer ' + $ghToken; Accept = 'application/vnd.github+json'; 'User-Agent' = 'GitHubAccelerator-Release' }
$ghRelease = $null
for ($i = 0; $i -lt 90; $i++) {
    try {
        $r = Invoke-RestMethod -Uri ('https://api.github.com/repos/' + $Owner + '/' + $Repo + '/releases/tags/' + $Tag) -Headers $ghHeaders -TimeoutSec 20 -ErrorAction Stop
        if ($r -and $r.id) { $ghRelease = $r; break }
    } catch { }
    Start-Sleep -Seconds 2
}
if ($null -eq $ghRelease) {
    Write-Warn2 'Actions 未在 3 分钟内产出 Release，改为本地直接创建'
    $body = @{ tag_name = $Tag; name = ('GitHub 加速器 ' + $Tag); body = $Notes; draft = $false; prerelease = $false } | ConvertTo-Json
    $ghRelease = Invoke-RestMethod -Uri ('https://api.github.com/repos/' + $Owner + '/' + $Repo + '/releases') -Method Post -Headers $ghHeaders -Body $body -ContentType 'application/json' -TimeoutSec 30
}
Write-Ok ('GitHub Release: ' + $ghRelease.html_url)

$ghAssets = @()
foreach ($a in @($ghRelease.assets)) { if ($a -and $a.name) { $ghAssets += $a.name } }
if ($ghAssets -notcontains 'GitHubAccelerator.exe') {
    Write-Step '上传 exe 到 GitHub Release'
    $up = 'https://uploads.github.com/repos/' + $Owner + '/' + $Repo + '/releases/' + $ghRelease.id + '/assets?name=' + 'GitHubAccelerator.exe'
    curl.exe -s -X POST $up -H ('Authorization: Bearer ' + $ghToken) -H 'Content-Type: application/octet-stream' --data-binary ('@' + $exeAscii) | Out-Null
    Write-Ok 'exe 已上传'
}

# ---------- 6. Gitee 发行版 ----------
Write-Step '创建 Gitee 发行版'
$gtApi = 'https://gitee.com/api/v5/repos/' + $Owner + '/' + $Repo
$gtRelease = $null
try {
    $form = @{
        access_token       = $gtToken
        tag_name           = $Tag
        name               = 'GitHub 加速器 ' + $Tag
        body               = $Notes
        target_commitish   = 'main'
        prerelease         = 'false'
    }
    $gtRelease = Invoke-RestMethod -Uri ($gtApi + '/releases') -Method Post -Body $form -TimeoutSec 30
} catch {
    Write-Warn2 ('创建失败，尝试复用已存在的发行版：' + $_.Exception.Message)
    try {
        $list = Invoke-RestMethod -Uri ($gtApi + '/releases?access_token=' + $gtToken + '&per_page=20') -TimeoutSec 20
        foreach ($x in @($list)) { if ($x.tag_name -eq $Tag) { $gtRelease = $x; break } }
    } catch { }
}
if ($null -eq $gtRelease) { throw 'Gitee 发行版创建失败' }
Write-Ok ('Gitee Release: https://gitee.com/' + $Owner + '/' + $Repo + '/releases/tag/' + $Tag)

$hasExe = $false
foreach ($a in @($gtRelease.assets)) { if ($a -and ([string]$a.name) -match '\.exe$') { $hasExe = $true } }
if (-not $hasExe) {
    Write-Step '上传 exe 到 Gitee 发行版'
    $att = $gtApi + '/releases/' + $gtRelease.id + '/attach_files'
    $out = curl.exe -s -X POST $att -F ('access_token=' + $gtToken) -F ('file=@' + $exe)
    if ($out -match 'browser_download_url') { Write-Ok 'exe 已上传' } else { Write-Warn2 ('上传返回：' + $out) }
}

Write-Host ''
Write-Host ('发版完成：' + $Tag) -ForegroundColor Green
Write-Host ('  GitHub: https://github.com/' + $Owner + '/' + $Repo + '/releases/tag/' + $Tag) -ForegroundColor Green
Write-Host ('  Gitee : https://gitee.com/' + $Owner + '/' + $Repo + '/releases/tag/' + $Tag) -ForegroundColor Green
