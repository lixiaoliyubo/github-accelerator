<#
  GitHub 一键加速工具 v1.0
  原理：通过 DoH(加密DNS) 解析 GitHub 相关域名的真实 IP，
        对候选 IP 做 443 端口多线路测速，取最快者写入系统 hosts，并刷新 DNS 缓存。
  说明：只改 hosts 中自己维护的区块，恢复时可一键还原，不影响原有内容。
#>
[CmdletBinding()]
param(
    [switch]$SpeedTestOnly,
    [switch]$Auto,
    [string]$HostsFile = ''
)

$ErrorActionPreference = 'Continue'
try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch { }

$script:HostsPath = Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'
if ($HostsFile -ne '') { $script:HostsPath = $HostsFile }
$script:ToolDir   = Split-Path -Parent $PSCommandPath
if (-not $script:ToolDir) { $script:ToolDir = (Get-Location).Path }
$script:StartMark = '# === GitHub Accelerator START ==='
$script:EndMark   = '# === GitHub Accelerator END ==='

# 需要加速的域名（github.com 只影响主站，子域各写各的）
$script:Targets = @(
    'github.com',
    'api.github.com',
    'codeload.github.com',
    'raw.githubusercontent.com',
    'objects.githubusercontent.com',
    'release-assets.githubusercontent.com',
    'media.githubusercontent.com',
    'gist.github.com',
    'gist.githubusercontent.com',
    'avatars.githubusercontent.com',
    'user-images.githubusercontent.com',
    'private-user-images.githubusercontent.com',
    'camo.githubusercontent.com',
    'github.githubassets.com'
)

# 兜底 IP 池：DoH 只给就近节点，国内 DNS 常返回不可达的加速节点，
# 这里补上 GitHub 官方公布的段内地址，仍会逐个过延迟 + 证书校验，不合格照样丢弃。
$script:Fallback = @{
    'github.com'                            = @('20.27.177.113', '20.200.245.247', '140.82.112.3', '140.82.113.3', '140.82.114.3', '140.82.121.3')
    'api.github.com'                        = @('20.205.243.168', '20.200.245.245', '140.82.112.6', '140.82.113.6', '140.82.121.6')
    'codeload.github.com'                   = @('20.205.243.165', '140.82.112.9', '140.82.113.9', '140.82.121.9')
    'raw.githubusercontent.com'             = @('185.199.108.133', '185.199.109.133', '185.199.110.133', '185.199.111.133')
    'objects.githubusercontent.com'         = @('185.199.108.133', '185.199.110.133')
    'release-assets.githubusercontent.com'  = @('185.199.108.133', '185.199.110.133')
    'media.githubusercontent.com'           = @('185.199.108.133', '185.199.110.133')
    'gist.github.com'                       = @('20.27.177.113', '140.82.112.3', '140.82.114.3')
    'gist.githubusercontent.com'            = @('185.199.108.133', '185.199.110.133')
    'avatars.githubusercontent.com'         = @('185.199.108.133', '185.199.110.133')
    'user-images.githubusercontent.com'     = @('185.199.108.133', '185.199.110.133')
    'private-user-images.githubusercontent.com' = @('185.199.108.133', '185.199.110.133')
    'camo.githubusercontent.com'            = @('185.199.108.133', '185.199.110.133')
    'github.githubassets.com'               = @('185.199.108.215', '185.199.110.215')
}

# ---------------- 基础工具 ----------------

function Write-Title {
    Clear-Host
    Write-Host ''
    Write-Host '  ==============================================================' -ForegroundColor DarkCyan
    Write-Host '          GitHub 一键加速工具   v1.0' -ForegroundColor Cyan
    Write-Host '          DoH 解析  +  多线路测速  +  hosts 加速' -ForegroundColor DarkGray
    Write-Host '  ==============================================================' -ForegroundColor DarkCyan
    Write-Host ''
}

function Write-Step {
    param([string]$Text)
    Write-Host ('  > ' + $Text) -ForegroundColor DarkGray
}

function Test-Admin {
    try {
        $id = [Security.Principal.WindowsIdentity]::GetCurrent()
        return (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    } catch { return $false }
}

function Invoke-SelfElevate {
    param([switch]$AsAuto)
    Write-Host '  需要管理员权限才能修改 hosts，正在申请提权...' -ForegroundColor Yellow
    $argLine = '-NoProfile -ExecutionPolicy Bypass -File "' + $PSCommandPath + '"'
    if ($SpeedTestOnly) { $argLine = $argLine + ' -SpeedTestOnly' }
    if ($Auto -or $AsAuto) { $argLine = $argLine + ' -Auto' }
    try {
        Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList $argLine | Out-Null
    } catch {
        Write-Host '  提权被取消，工具退出。' -ForegroundColor Red
        Start-Sleep -Seconds 2
    }
    exit
}

# ---------------- 解析与测速 ----------------

function Resolve-DohAddress {
    param([string]$Name)
    $set = New-Object 'System.Collections.Generic.HashSet[string]'
    $urls = @(
        ('https://dns.alidns.com/resolve?name=' + $Name + '&type=A'),
        ('https://doh.pub/dns-query?name=' + $Name + '&type=A'),
        ('https://1.1.1.1/dns-query?name=' + $Name + '&type=A'),
        ('https://dns.google/resolve?name=' + $Name + '&type=A')
    )
    foreach ($u in $urls) {
        try {
            $r = Invoke-RestMethod -Uri $u -Headers @{ Accept = 'application/dns-json' } -TimeoutSec 4 -ErrorAction Stop
            if ($null -ne $r.Answer) {
                foreach ($a in $r.Answer) {
                    if ($a.type -eq 1 -and $a.data -match '^\d{1,3}(\.\d{1,3}){3}$') { [void]$set.Add($a.data) }
                }
            }
        } catch { }
    }
    if ($set.Count -eq 0) {
        try {
            [Net.Dns]::GetHostAddresses($Name) | Where-Object { $_.AddressFamily -eq 'InterNetwork' } | ForEach-Object {
                [void]$set.Add($_.IPAddressToString)
            }
        } catch { }
    }
    return @($set)
}

function Test-Latency {
    param([string]$IP, [int]$TimeoutMs = 900)
    $client = New-Object Net.Sockets.TcpClient
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
        $task = $client.ConnectAsync($IP, 443)
        if (-not $task.Wait($TimeoutMs)) { return -1 }
        if (-not $client.Connected) { return -1 }
        $sw.Stop()
        return [int]$sw.ElapsedMilliseconds
    } catch {
        return -1
    } finally {
        try { $client.Close() } catch { }
    }
}

function Test-CertMatch {
    param($Cert, [string]$HostName)
    $san = ''
    foreach ($e in $Cert.Extensions) {
        if ($e.Oid.Value -eq '2.5.29.17') { $san = $e.Format($false) }
    }
    if ([string]::IsNullOrEmpty($san)) { return $false }
    foreach ($m in [regex]::Matches($san, 'DNS Name=([^,\s]+)')) {
        $n = $m.Groups[1].Value
        if ($n -eq $HostName) { return $true }
        if ($n.StartsWith('*.')) {
            $suffix = $n.Substring(1)
            if ($HostName.EndsWith($suffix, [StringComparison]::OrdinalIgnoreCase)) {
                $prefix = $HostName.Substring(0, $HostName.Length - $suffix.Length)
                if ($prefix.Length -gt 0 -and $prefix -notmatch '\.') { return $true }
            }
        }
    }
    return $false
}

# 校验该 IP 是否真的能以目标域名完成 TLS 握手（证书需匹配域名），避免写入无效/劫持 IP
function Test-TlsName {
    param([string]$IP, [string]$ServerName, [int]$TimeoutMs = 3500)
    $client = New-Object Net.Sockets.TcpClient
    try {
        $task = $client.ConnectAsync($IP, 443)
        if (-not $task.Wait($TimeoutMs)) { return $false }
        $callback = [Net.Security.RemoteCertificateValidationCallback] { param($sender, $cert, $chain, $errors) return $true }
        $ssl = New-Object Net.Security.SslStream($client.GetStream(), $false, $callback)
        $ssl.AuthenticateAsClient($ServerName)
        $remote = New-Object Security.Cryptography.X509Certificates.X509Certificate2($ssl.RemoteCertificate)
        $ok = Test-CertMatch $remote $ServerName
        $ssl.Dispose()
        return $ok
    } catch {
        return $false
    } finally {
        try { $client.Close() } catch { }
    }
}

function Measure-Targets {
    $rows = New-Object 'System.Collections.Generic.List[object]'
    $memo = @{}
    $i = 0
    foreach ($d in $script:Targets) {
        $i++
        Write-Host ('  [{0,2}/{1}] {2,-42}' -f $i, $script:Targets.Count, $d) -NoNewline
        $ips = @(Resolve-DohAddress $d)
        if ($script:Fallback.ContainsKey($d)) {
            $ips = @($ips + $script:Fallback[$d] | Select-Object -Unique)
        }
        if ($ips.Count -eq 0) {
            Write-Host '解析失败，跳过' -ForegroundColor DarkYellow
            continue
        }
        $cands = New-Object 'System.Collections.Generic.List[object]'
        foreach ($ip in $ips) {
            if ($memo.ContainsKey($ip)) {
                $ms = $memo[$ip]
            } else {
                $ms = Test-Latency $ip
                $memo[$ip] = $ms
            }
            if ($ms -ge 0) {
                $o = New-Object psobject -Property @{ IP = $ip; Ms = $ms }
                $cands.Add($o)
            }
        }
        if ($cands.Count -eq 0) {
            Write-Host '全部不可达' -ForegroundColor DarkYellow
            continue
        }
        $sorted = @($cands | Sort-Object -Property Ms)
        $picked = $null
        $tries = 0
        foreach ($c in $sorted) {
            $tries++
            if (Test-TlsName $c.IP $d) { $picked = $c; break }
            if ($tries -ge 6) { break }
        }
        if ($null -ne $picked) {
            Write-Host ('{0,-16}{1,5} ms' -f $picked.IP, $picked.Ms) -ForegroundColor Green
            $row = New-Object psobject -Property @{ Domain = $d; IP = $picked.IP; Ms = $picked.Ms }
            $rows.Add($row)
        } else {
            Write-Host '证书校验未通过，跳过' -ForegroundColor DarkYellow
        }
    }
    return $rows
}

# ---------------- hosts 读写 ----------------

function Get-HostsText {
    if (Test-Path -LiteralPath $script:HostsPath) { return [IO.File]::ReadAllText($script:HostsPath) }
    return ''
}

function Remove-HostsBlock {
    param([string]$Text)
    if ([string]::IsNullOrEmpty($Text)) { return '' }
    $pattern = '(?s)\r?\n?' + [regex]::Escape($script:StartMark) + '.*?' + [regex]::Escape($script:EndMark) + '\r?\n?'
    return [regex]::Replace($Text, $pattern, "`r`n")
}

function Backup-HostsFile {
    $bak = Join-Path $script:ToolDir ('hosts_backup_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.bak')
    Copy-Item -LiteralPath $script:HostsPath -Destination $bak -Force
    return $bak
}

function Save-HostsText {
    param([string]$Text)
    [IO.File]::WriteAllText($script:HostsPath, $Text, (New-Object System.Text.UTF8Encoding($false)))
    try { ipconfig /flushdns | Out-Null } catch { }
}

function Apply-Hosts {
    param($Rows)
    if (-not (Test-Admin)) { throw '需要管理员权限' }
    $text = Remove-HostsBlock (Get-HostsText)
    $chars = [char[]]@("`r", "`n")
    $text = $text.TrimEnd($chars) + "`r`n"
    $lines = New-Object 'System.Collections.Generic.List[string]'
    $lines.Add($script:StartMark)
    $lines.Add('# Generated by GitHub Accelerator @ ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
    foreach ($r in $Rows) { $lines.Add(($r.IP + ' ' + $r.Domain)) }
    $lines.Add($script:EndMark)
    Save-HostsText ($text + ($lines -join "`r`n") + "`r`n")
}

function Restore-Hosts {
    if (-not (Test-Admin)) { throw '需要管理员权限' }
    $text = Get-HostsText
    $new = Remove-HostsBlock $text
    $chars = [char[]]@("`r", "`n")
    $new = $new.TrimEnd($chars) + "`r`n"
    Save-HostsText $new
}

function Get-CurrentRows {
    $rows = New-Object 'System.Collections.Generic.List[object]'
    $text = Get-HostsText
    if (-not $text.Contains($script:StartMark)) { return $rows }
    $start = $text.IndexOf($script:StartMark)
    $end = $text.IndexOf($script:EndMark)
    if ($end -lt $start) { return $rows }
    $block = $text.Substring($start, $end - $start)
    foreach ($line in ($block -split "`r?`n")) {
        $t = $line.Trim()
        if ($t -eq '' -or $t.StartsWith('#')) { continue }
        $parts = $t -split '\s+'
        if ($parts.Count -ge 2) {
            $row = New-Object psobject -Property @{ Domain = $parts[1]; IP = $parts[0]; Ms = -1 }
            $rows.Add($row)
        }
    }
    return $rows
}

# ---------------- 动作 ----------------

function Test-Access {
    param([string]$Url, [int]$TimeoutSec = 8)
    try {
        if ($PSVersionTable.PSVersion.Major -ge 6) {
            $r = Invoke-WebRequest -Uri $Url -Method Head -TimeoutSec $TimeoutSec -ErrorAction Stop
        } else {
            $r = Invoke-WebRequest -Uri $Url -Method Head -TimeoutSec $TimeoutSec -UseBasicParsing -ErrorAction Stop
        }
        return $r.StatusCode
    } catch { return 0 }
}

function Invoke-Accelerate {
    Write-Title
    if (-not (Test-Admin)) { Invoke-SelfElevate -AsAuto; return }
    Write-Step '开始解析并测速（每行一个域名，绿字为最优 IP 及延迟）'
    Write-Host ''
    $rows = @(Measure-Targets)
    Write-Host ''
    if ($rows.Count -eq 0) {
        Write-Host '  所有域名都没测通，可能是当前网络无法访问 DoH，请检查网络后重试。' -ForegroundColor Red
        return
    }

    Write-Step '写入 hosts（原文件已自动备份到本工具目录）'
    $bak = Backup-HostsFile
    Apply-Hosts $rows
    Write-Host ('  已写入 {0} 条记录，备份：{1}' -f $rows.Count, (Split-Path -Leaf $bak)) -ForegroundColor Green

    Write-Step '验证访问（github.com / raw.githubusercontent.com）'
    $c1 = Test-Access 'https://github.com/'
    $c2 = Test-Access 'https://raw.githubusercontent.com/github/gitignore/main/Node.gitignore'
    Write-Host ('  github.com                 -> ' + $(if ($c1 -gt 0) { 'HTTP ' + $c1 + '  正常' } else { '失败' })) -ForegroundColor $(if ($c1 -gt 0) { 'Green' } else { 'Yellow' })
    Write-Host ('  raw.githubusercontent.com  -> ' + $(if ($c2 -gt 0) { 'HTTP ' + $c2 + '  正常' } else { '失败' })) -ForegroundColor $(if ($c2 -gt 0) { 'Green' } else { 'Yellow' })
    Write-Host ''
    Write-Host '  提示：浏览器或 Git 客户端若仍慢，请完全关闭后重开（DNS 有缓存）。' -ForegroundColor DarkGray
    Write-Host '  效果不佳时重跑本工具可换更快的 IP，或选 [3] 恢复默认。' -ForegroundColor DarkGray
}

function Invoke-SpeedTestOnly {
    Write-Title
    Write-Step '仅测速，不修改系统（可作为体检）'
    Write-Host ''
    $rows = @(Measure-Targets)
    Write-Host ''
    if ($rows.Count -gt 0) {
        $avg = [int](($rows | Measure-Object -Property Ms -Average).Average)
        Write-Host ('  合计 {0} 个域名可用，平均延迟 {1} ms' -f $rows.Count, $avg) -ForegroundColor Cyan
    } else {
        Write-Host '  没有测通的域名。' -ForegroundColor Yellow
    }
}

function Show-Status {
    Write-Title
    $rows = @(Get-CurrentRows)
    if ($rows.Count -eq 0) {
        Write-Host '  当前未启用加速（hosts 中没有本工具的记录）。' -ForegroundColor Yellow
    } else {
        Write-Host ('  当前 hosts 中已生效 {0} 条：' -f $rows.Count) -ForegroundColor Cyan
        Write-Host ''
        foreach ($r in $rows) {
            $ms = Test-Latency $r.IP 800
            $s = if ($ms -ge 0) { ('{0,5} ms' -f $ms) } else { '  不可达' }
            $color = if ($ms -ge 0) { 'Green' } else { 'DarkYellow' }
            Write-Host ('  {0,-16}{1}  {2}' -f $r.IP, $s, $r.Domain) -ForegroundColor $color
        }
    }
    Write-Host ''
    Write-Host ('  hosts 路径：' + $script:HostsPath) -ForegroundColor DarkGray
}

# ---------------- 入口 ----------------

if ($SpeedTestOnly) {
    Invoke-SpeedTestOnly
    Write-Host ''
    Write-Host '  按回车键退出...' -ForegroundColor DarkGray
    [void](Read-Host)
    exit
}

if (-not (Test-Admin) -and $Auto) { Invoke-SelfElevate }

if ($Auto) {
    Invoke-Accelerate
    Write-Host ''
    Write-Host '  按回车键退出...' -ForegroundColor DarkGray
    [void](Read-Host)
    exit
}

while ($true) {
    Write-Title
    Write-Host '   [1]  一键加速（推荐，写入 hosts 并刷新 DNS）' -ForegroundColor White
    Write-Host '   [2]  仅测速（不修改系统，先看效果）' -ForegroundColor White
    Write-Host '   [3]  恢复默认（清除本工具写入的记录）' -ForegroundColor White
    Write-Host '   [4]  查看当前加速状态' -ForegroundColor White
    Write-Host '   [0]  退出' -ForegroundColor DarkGray
    Write-Host ''
    $choice = Read-Host '   请输入序号'
    switch ($choice.Trim()) {
        '1' { Invoke-Accelerate; Write-Host ''; [void](Read-Host '  按回车返回菜单') }
        '2' { Invoke-SpeedTestOnly; Write-Host ''; [void](Read-Host '  按回车返回菜单') }
        '3' {
            Write-Title
            if (-not (Test-Admin)) {
                Write-Host '  恢复 hosts 需要管理员权限：请关闭窗口，右键「一键加速.bat」选择以管理员身份运行。' -ForegroundColor Yellow
            } else {
                try {
                    $bak = Backup-HostsFile
                    Restore-Hosts
                    Write-Host '  已清除加速记录并刷新 DNS，hosts 恢复为系统默认。' -ForegroundColor Green
                    Write-Host ('  备份：' + (Split-Path -Leaf $bak)) -ForegroundColor DarkGray
                } catch {
                    Write-Host ('  恢复失败：' + $_.Exception.Message) -ForegroundColor Red
                }
            }
            Write-Host ''
            [void](Read-Host '  按回车返回菜单')
        }
        '4' { Show-Status; Write-Host ''; [void](Read-Host '  按回车返回菜单') }
        '0' { exit }
        default { }
    }
}
