<#
  一键发版脚本（v2 图形界面版）
  流程：改版本号（Directory.Build.props 的 AppVersion，唯一真源） → 编译 exe
        → 单测 + 端到端冒烟（失败即中止） → 提交 → 打 tag
        → 推 GitHub/Gitee（带 tag）→ 等 GitHub Actions 建 Release → 建 Gitee 发行版并上传 exe

  用法：
    .\build\release.ps1 -Version 2.3.2
    .\build\release.ps1 -Version 2.3.2 -Notes "修复 xxx"
    .\build\release.ps1 -Version 2.3.2 -SkipTests      # 紧急发版，跳过单测与冒烟
    .\build\release.ps1 -Version 2.3.2 -SkipPush       # 只改版本、编译、打 tag，不推送

  令牌来源：优先环境变量 GITHUB_TOKEN / GITEE_TOKEN，
           否则从 E:\KnowledgeBase\kb\profile\accounts.md 读取。

  推送通道：若本机 GitHub 加速器正在运行（本地代理端口可连），
           自动把 git 推送走本地代理，解决 github.com 被墙无法直推的问题。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Notes = '',
    [switch]$SkipPush,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Continue'
try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch { }

$Root = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
$Owner = 'lixiaoliyubo'
$Repo = 'github-accelerator'
$Tag = 'v' + $Version
$Git = 'C:\Program Files\Git\cmd\git.exe'
if (-not (Test-Path -LiteralPath $Git)) { $Git = 'git' }

function Write-Step { param([string]$Text) Write-Host ('>> ' + $Text) -ForegroundColor Cyan }
function Write-Ok { param([string]$Text) Write-Host ('   ' + $Text) -ForegroundColor Green }
function Write-Warn2 { param([string]$Text) Write-Host ('   ' + $Text) -ForegroundColor Yellow }

# ---------- 推送通道探测 ----------
function Get-LocalProxyPort {
    # 必须真的能取到 PAC 才算可用（避免僵尸端口误判）
    foreach ($p in 8848..8868) {
        try {
            $r = Invoke-WebRequest -Uri ('http://127.0.0.1:' + $p + '/pac.js') -TimeoutSec 2 -UseBasicParsing -ErrorAction Stop
            if ($r.StatusCode -eq 200) { return $p }
        } catch { }
    }
    return 0
}

$proxyPort = Get-LocalProxyPort
$NetArgs = @()
if ($proxyPort -gt 0) {
    $NetArgs += @('-c', ('http.proxy=http://127.0.0.1:' + $proxyPort))
    $caPem = Join-Path $env:LOCALAPPDATA 'GitHubAccelerator\proxy.pfx'
    # 本地代理使用自签证书，git(OpenSSL) 需要能校验；拿不到 bundle 时退化为不校验
    $bundlePath = Join-Path $env:LOCALAPPDATA 'GitHubAccelerator\git-ca-bundle.crt'
    if (Test-Path -LiteralPath $bundlePath) { $NetArgs += @('-c', ('http.sslCAInfo=' + $bundlePath)) }
    else { $NetArgs += @('-c', 'http.sslVerify=false') }
    Write-Ok ('检测到本地加速器，git 推送走本地代理端口 ' + $proxyPort)
} else {
    Write-Warn2 '未检测到本地加速器，git 将直连推送（github.com 被墙时可能失败）'
}

function Push-WithRetry {
    param([string]$Url, [string]$Ref, [int]$Retries = 3)
    for ($i = 1; $i -le $Retries; $i++) {
        & $Git @NetArgs push -f $Url $Ref 2>&1 | Out-Null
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

# ---------- 1. 改版本号（单一真源在 Directory.Build.props） ----------
Write-Step ('版本号改为 ' + $Version)
$propsFile = Join-Path $Root 'Directory.Build.props'
$pt = [IO.File]::ReadAllText($propsFile)
if ($pt -notmatch '<AppVersion>[^<]+</AppVersion>') { throw 'Directory.Build.props 里找不到 <AppVersion>' }
$pt = [regex]::Replace($pt, '<AppVersion>[^<]+</AppVersion>', ('<AppVersion>' + $Version + '</AppVersion>'))
[IO.File]::WriteAllText($propsFile, $pt, (New-Object System.Text.UTF8Encoding($false)))
Write-Ok ('版本单一真源：' + $Version)

# ---------- 2. 编译 ----------
Write-Step '编译 exe（自包含单文件）'
& (Join-Path $Root 'build\build.ps1')
$exe = Join-Path $Root 'dist\GitHub加速器.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw '编译产物不存在' }
Write-Ok ('exe 大小 ' + [math]::Round((Get-Item -LiteralPath $exe).Length / 1MB, 1) + ' MB')
# 发行资产用 ASCII 文件名，避免平台对中文名的编码差异
$exeAscii = Join-Path $Root 'dist\GitHubAccelerator.exe'
Copy-Item -LiteralPath $exe -Destination $exeAscii -Force

# ---------- 2.5 发版闸门：单测 + 端到端冒烟 ----------
if (-not $SkipTests) {
    Write-Step '跑单元测试'
    Push-Location $Root
    try {
        & dotnet test 'tests\Adb.GitHubAccelerator.Tests\Adb.GitHubAccelerator.Tests.csproj' -c Release --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw '单元测试未通过，终止发版' }
    } finally { Pop-Location }
    Write-Ok '单元测试通过'

    Write-Step '跑端到端冒烟测试'
    $smoke = Join-Path $Root 'build\smoke.ps1'
    if (Test-Path -LiteralPath $smoke) {
        & powershell -NoProfile -ExecutionPolicy Bypass -File $smoke
        if ($LASTEXITCODE -ne 0) { throw '冒烟测试未通过，终止发版' }
        Write-Ok '冒烟测试通过'
    } else { Write-Warn2 '未找到 build\smoke.ps1，跳过冒烟测试' }
}

# ---------- 3. 提交 + 打 tag ----------
# 仓库按「不保留历史」维护：main 上只留一个提交，发版时把本次改动 amend 进去，不再堆提交；
# tag 也只保留当前版本一个，旧 tag 一并删掉（check-clean.ps1 会校验这两个形态）
Write-Step '提交并打 tag'
Push-Location $Root
try {
    & $Git add -A
    $msg = 'release: ' + $Tag
    if (-not [string]::IsNullOrWhiteSpace($Notes)) { $msg = $msg + ' - ' + ($Notes -replace "`r?`n", ' ') }
    $commits = [int](& $Git rev-list --count HEAD)
    if ($commits -le 1) {
        & $Git -c user.name="源动力" -c user.email="127341626@qq.com" commit --amend -m $msg 2>&1 | Out-Null
        Write-Ok '已并入唯一提交（提交数保持 1）'
    } else {
        & $Git -c user.name="源动力" -c user.email="127341626@qq.com" commit -m $msg 2>&1 | Out-Null
        Write-Warn2 ('提交数 ' + ($commits + 1) + '，与「单提交」约定不符，请检查仓库形态')
    }
    foreach ($t in @(& $Git tag)) { if ($t -ne $Tag) { & $Git tag -d $t 2>&1 | Out-Null } }
    & $Git tag -d $Tag 2>&1 | Out-Null
    & $Git tag -a $Tag -m $msg
    Write-Ok ('tag ' + $Tag + ' 已创建（旧 tag 已清理）')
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
        & $Git remote -v | Out-Null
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
    $curlArgs = @('-s', '-X', 'POST', $up, '-H', ('Authorization: Bearer ' + $ghToken), '-H', 'Content-Type: application/octet-stream', '--data-binary', ('@' + $exeAscii))
    if ($proxyPort -gt 0) { $curlArgs += @('-x', ('http://127.0.0.1:' + $proxyPort), '-k') }
    & curl.exe @curlArgs | Out-Null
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
    # 附件统一用 ASCII 文件名 $exeAscii（与 GitHub 一致），避免中文名编码差异导致文章里的下载链接 404
    $out = & curl.exe -s -X POST $att -F ('access_token=' + $gtToken) -F ('file=@' + $exeAscii)
    if ($out -match 'browser_download_url') { Write-Ok 'exe 已上传' } else { Write-Warn2 ('上传返回：' + $out) }
}

Write-Host ''
Write-Host ('发版完成：' + $Tag) -ForegroundColor Green
Write-Host ('  GitHub: https://github.com/' + $Owner + '/' + $Repo + '/releases/tag/' + $Tag) -ForegroundColor Green
Write-Host ('  Gitee : https://gitee.com/' + $Owner + '/' + $Repo + '/releases/tag/' + $Tag) -ForegroundColor Green
