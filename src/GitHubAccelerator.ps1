<#
  GitHub 一键加速工具 v1.1
  原理：通过 DoH(加密DNS) 解析 GitHub 相关域名的真实 IP，
        对候选 IP 做 443 端口多线路测速，取最快者写入系统 hosts，并刷新 DNS 缓存。
  说明：只改 hosts 中自己维护的区块，恢复时可一键还原，不影响原有内容。
#>
[CmdletBinding()]
param(
    [switch]$SpeedTestOnly,
    [switch]$Auto,
    [switch]$CheckUpdate,
    [switch]$Watchdog,
    [string]$HostsFile = '',
    [string]$ExePath = ''
)

$ErrorActionPreference = 'Continue'
try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch { }

$script:HostsPath = Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'
if ($HostsFile -ne '') { $script:HostsPath = $HostsFile }
$script:ToolDir   = Split-Path -Parent $PSCommandPath
if (-not $script:ToolDir) { $script:ToolDir = (Get-Location).Path }
$script:StartMark = '# === GitHub Accelerator START ==='
$script:EndMark   = '# === GitHub Accelerator END ==='

# 版本号（发版时由 build/release.ps1 自动改写，勿手改格式）
$script:Version = '1.3.0'
$script:RepoGh  = 'lixiaoliyubo/github-accelerator'
$script:RepoGt  = 'lixiaoliyubo/github-accelerator'

# 守护模式要用到的本机数据目录
$script:DataDir   = Join-Path $env:LOCALAPPDATA 'GitHubAccelerator'
$script:CacheFile = Join-Path $script:DataDir 'lastapply.txt'
$script:WatchLog  = Join-Path $script:DataDir 'watchdog.log'
$script:WatchTask = 'GitHubAcceleratorWatchdog'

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
    Write-Host ('          GitHub 一键加速工具   v' + $script:Version) -ForegroundColor Cyan
    Write-Host '          DoH 解析  +  多线程并行测速  +  hosts 加速' -ForegroundColor DarkGray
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
        # 阿里/腾讯两个国内端点已给出结果就直接返回，不再等 1.1.1.1 与 dns.google（常被墙，白等 4 秒）
        if ($set.Count -gt 0 -and $idx -ge 2) { break }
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

# ---------------- 并行执行框架 ----------------

# 每个工作线程需要自带一份工具函数（Runspace 之间不共享作用域）
$script:WorkerPrelude = @'
try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch { }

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

function Resolve-DohAddress {
    param([string]$Name)
    $set = New-Object 'System.Collections.Generic.HashSet[string]'
    $urls = @(
        ('https://dns.alidns.com/resolve?name=' + $Name + '&type=A'),
        ('https://doh.pub/dns-query?name=' + $Name + '&type=A'),
        ('https://1.1.1.1/dns-query?name=' + $Name + '&type=A'),
        ('https://dns.google/resolve?name=' + $Name + '&type=A')
    )
    $idx = 0
    foreach ($u in $urls) {
        $idx++
        try {
            $r = Invoke-RestMethod -Uri $u -Headers @{ Accept = 'application/dns-json' } -TimeoutSec 2 -ErrorAction Stop
            if ($null -ne $r.Answer) {
                foreach ($a in $r.Answer) {
                    if ($a.type -eq 1 -and $a.data -match '^\d{1,3}(\.\d{1,3}){3}$') { [void]$set.Add($a.data) }
                }
            }
        } catch { }
        # 阿里/腾讯两个国内端点已给出结果就直接返回，不再等 1.1.1.1 与 dns.google（常被墙，白等 4 秒）
        if ($set.Count -gt 0 -and $idx -ge 2) { break }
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

# 真·可访问校验：完成 TLS 后真的发一个 HTTP 请求，能拿到状态行才算通。
# 有些 IP 能完成握手、证书也对得上，但随后的请求会被中途重置/丢弃，
# 只凭「TLS 通」选 IP 就会出现「工具说写好了、浏览器还是打不开」。
function Test-HttpOverTls {
    param([string]$IP, [string]$ServerName, [int]$TimeoutMs = 4000)
    $client = New-Object Net.Sockets.TcpClient
    try {
        $task = $client.ConnectAsync($IP, 443)
        if (-not $task.Wait($TimeoutMs)) { return '' }
        $cb = [Net.Security.RemoteCertificateValidationCallback] { param($s, $c, $ch, $e) return $true }
        $ssl = New-Object Net.Security.SslStream($client.GetStream(), $false, $cb)
        try { $ssl.ReadTimeout = $TimeoutMs; $ssl.WriteTimeout = $TimeoutMs } catch { }
        $ssl.AuthenticateAsClient($ServerName)
        $cert = New-Object Security.Cryptography.X509Certificates.X509Certificate2($ssl.RemoteCertificate)
        if (-not (Test-CertMatch $cert $ServerName)) { try { $ssl.Dispose() } catch { }; return 'CERT' }
        $req = "GET / HTTP/1.1" + [char]13 + [char]10 + "Host: " + $ServerName + [char]13 + [char]10 + "User-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64)" + [char]13 + [char]10 + "Accept: */*" + [char]13 + [char]10 + "Connection: close" + [char]13 + [char]10 + [char]13 + [char]10
        $bytes = [Text.Encoding]::ASCII.GetBytes($req)
        $ssl.Write($bytes, 0, $bytes.Length)
        $ssl.Flush()
        $buf = New-Object byte[] 256
        $n = $ssl.Read($buf, 0, $buf.Length)
        $line = ''
        if ($n -gt 0) { $line = [Text.Encoding]::ASCII.GetString($buf, 0, $n) }
        try { $ssl.Dispose() } catch { }
        if ($line -match '^HTTP/1\.[01] (\d{3})') { return $Matches[1] }
        return ''
    } catch {
        return ''
    } finally {
        try { $client.Close() } catch { }
    }
}
'@

# 三类工作线程：解析 / 测速 / 证书 + 实测访问校验
$script:BodyDoh = 'param($Name)' + "`r`n" + $script:WorkerPrelude + "`r`n" + @'
$ips = @(Resolve-DohAddress $Name)
[pscustomobject]@{ Name = $Name; IPs = $ips }
'@

$script:BodyLat = 'param($IP)' + "`r`n" + $script:WorkerPrelude + "`r`n" + @'
$ms = Test-Latency $IP 900
[pscustomobject]@{ IP = $IP; Ms = $ms }
'@

$script:BodyTls = 'param($Pair)' + "`r`n" + $script:WorkerPrelude + "`r`n" + @'
$p = $Pair.Split('|')
$code = Test-HttpOverTls $p[1] $p[0] 4000
[pscustomobject]@{ Pair = $Pair; Code = $code }
'@

function New-WorkPool {
    param([int]$MaxThreads = 16)
    $iss = [System.Management.Automation.Runspaces.InitialSessionState]::CreateDefault()
    $pool = [runspacefactory]::CreateRunspacePool(1, [Math]::Max(1, $MaxThreads), $iss, $Host)
    $pool.Open()
    return $pool
}

function Invoke-WorkPool {
    param($Pool, [string]$Body, [object[]]$Items, [int]$TimeoutSec = 60)
    $jobs = New-Object 'System.Collections.Generic.List[object]'
    foreach ($a in $Items) {
        $ps = [powershell]::Create()
        $ps.RunspacePool = $Pool
        [void]$ps.AddScript($Body).AddArgument($a)
        $jobs.Add((New-Object psobject -Property @{ PS = $ps; H = $ps.BeginInvoke(); Done = $false }))
    }
    $out = New-Object 'System.Collections.Generic.List[object]'
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        $pending = 0
        foreach ($j in $jobs) {
            if ($j.Done) { continue }
            if ($j.H.IsCompleted) {
                try {
                    foreach ($r in $j.PS.EndInvoke($j.H)) { if ($null -ne $r) { $out.Add($r) } }
                } catch { }
                try { $j.PS.Dispose() } catch { }
                $j.Done = $true
            } else {
                $pending++
            }
        }
        if ($pending -eq 0) { break }
        if ($sw.Elapsed.TotalSeconds -gt $TimeoutSec) { break }
        Start-Sleep -Milliseconds 30
    }
    foreach ($j in $jobs) {
        if (-not $j.Done) { try { $j.PS.Stop() } catch { }; try { $j.PS.Dispose() } catch { } }
    }
    return $out
}

function Measure-Targets {
    $total = $script:Targets.Count
    $threads = [Math]::Min(16, [Math]::Max(4, $total))

    # --- 1) 并行 DoH 解析（14 个域名同时查） ---
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Write-Host ('  > 域名解析   （{0} 个域名 / {1} 线程）...' -f $total, $threads) -ForegroundColor DarkGray -NoNewline
    $pool = New-WorkPool $threads
    $doh = @(Invoke-WorkPool $pool $script:BodyDoh $script:Targets 30)
    try { $pool.Close(); $pool.Dispose() } catch { }
    Write-Host ('  完成 {0:N1}s' -f $sw.Elapsed.TotalSeconds) -ForegroundColor DarkGray

    # 合并 DoH 结果与官方兜底池
    $map = @{}
    foreach ($d in $script:Targets) { $map[$d] = New-Object 'System.Collections.Generic.List[string]' }
    foreach ($r in $doh) {
        if (-not $map.ContainsKey($r.Name)) { continue }
        foreach ($ip in $r.IPs) { if (-not $map[$r.Name].Contains($ip)) { $map[$r.Name].Add($ip) } }
    }
    foreach ($d in $script:Targets) {
        if ($script:Fallback.ContainsKey($d)) {
            foreach ($ip in $script:Fallback[$d]) { if (-not $map[$d].Contains($ip)) { $map[$d].Add($ip) } }
        }
    }

    # --- 2) 并行 TCP 443 测速（IP 去重后一次性测完） ---
    $allIps = New-Object 'System.Collections.Generic.List[string]'
    foreach ($d in $script:Targets) {
        foreach ($ip in $map[$d]) { if (-not $allIps.Contains($ip)) { $allIps.Add($ip) } }
    }
    $sw.Restart()
    Write-Host ('  > 线路测速   （{0} 个候选 IP / 去重后 {1} 个）...' -f ($total * 6), $allIps.Count) -ForegroundColor DarkGray -NoNewline
    $latPool = [Math]::Min(32, [Math]::Max(4, $allIps.Count))
    $pool = New-WorkPool $latPool
    $lat = @(Invoke-WorkPool $pool $script:BodyLat $allIps 60)
    try { $pool.Close(); $pool.Dispose() } catch { }
    $msMap = @{}
    foreach ($r in $lat) { $msMap[[string]$r.IP] = [int]$r.Ms }
    Write-Host ('  完成 {0:N1}s' -f $sw.Elapsed.TotalSeconds) -ForegroundColor DarkGray

    # --- 3) 并行「证书 + 实测访问」校验（每轮每域名试 2 个，最多 4 轮 = 8 次） ---
    $queues = @{}
    $picked = @{}
    $state = @{}
    foreach ($d in $script:Targets) {
        $cands = New-Object 'System.Collections.Generic.List[object]'
        foreach ($ip in $map[$d]) {
            if ($msMap.ContainsKey($ip) -and $msMap[$ip] -ge 0) {
                $cands.Add((New-Object psobject -Property @{ IP = $ip; Ms = $msMap[$ip] }))
            }
        }
        $queues[$d] = @($cands | Sort-Object -Property Ms)
        $picked[$d] = $null
        if ($map[$d].Count -eq 0) { $state[$d] = 'DNSFAIL' }
        elseif ($cands.Count -eq 0) { $state[$d] = 'UNREACH' }
        else { $state[$d] = 'PENDING' }
    }

    $sw.Restart()
    Write-Host ('  > 可用性校验 （证书 + 真实 HTTP 试访问，按域名并行）...') -ForegroundColor DarkGray -NoNewline
    for ($round = 1; $round -le 4; $round++) {
        $pairs = New-Object 'System.Collections.Generic.List[string]'
        foreach ($d in $script:Targets) {
            if ($state[$d] -ne 'PENDING') { continue }
            $q = @($queues[$d])
            if ($q.Count -eq 0) { $state[$d] = 'CERTFAIL'; continue }
            $take = [Math]::Min(2, $q.Count)
            for ($k = 0; $k -lt $take; $k++) { $pairs.Add($d + '|' + $q[$k].IP) }
            $queues[$d] = @($q | Select-Object -Skip $take)
        }
        if ($pairs.Count -eq 0) { break }
        $pool = New-WorkPool ([Math]::Min(28, $pairs.Count))
        $res = @(Invoke-WorkPool $pool $script:BodyTls $pairs 45)
        try { $pool.Close(); $pool.Dispose() } catch { }
        foreach ($r in $res) {
            if ([string]$r.Code -notmatch '^\d{3}$') { continue }
            $p = $r.Pair.Split('|')
            if ($state[$p[0]] -ne 'PENDING') { continue }
            $picked[$p[0]] = $p[1]
            $state[$p[0]] = 'OK'
        }
    }
    Write-Host ('  完成 {0:N1}s' -f $sw.Elapsed.TotalSeconds) -ForegroundColor DarkGray
    Write-Host ''

    # --- 4) 按域名原始顺序输出结果 ---
    $rows = New-Object 'System.Collections.Generic.List[object]'
    $i = 0
    foreach ($d in $script:Targets) {
        $i++
        Write-Host ('  [{0,2}/{1}] {2,-42}' -f $i, $total, $d) -NoNewline
        switch ($state[$d]) {
            'OK' {
                $ip = $picked[$d]
                $ms = $msMap[$ip]
                Write-Host ('{0,-16}{1,5} ms' -f $ip, $ms) -ForegroundColor Green
                $rows.Add((New-Object psobject -Property @{ Domain = $d; IP = $ip; Ms = $ms }))
            }
            'DNSFAIL' { Write-Host '解析失败，跳过' -ForegroundColor DarkYellow }
            'UNREACH' { Write-Host '全部不可达' -ForegroundColor DarkYellow }
            'CERTFAIL' { Write-Host '证书或访问校验未通过，跳过' -ForegroundColor DarkYellow }
            default { Write-Host '证书或访问校验未通过，跳过' -ForegroundColor DarkYellow }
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
    param($Rows, [switch]$NoBackup)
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
    # 记下本次生效的记录，守护模式据此恢复
    try {
        $cache = New-Object 'System.Collections.Generic.List[string]'
        foreach ($r in $Rows) { $cache.Add($r.IP + ' ' + $r.Domain) }
        if (-not (Test-Path -LiteralPath $script:DataDir)) { New-Item -ItemType Directory -Path $script:DataDir -Force | Out-Null }
        [IO.File]::WriteAllLines($script:CacheFile, $cache, (New-Object System.Text.UTF8Encoding($false)))
    } catch { }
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

# ---------------- 版本与自动升级 ----------------

# Gitee 的 JSON 响应不带 charset，PowerShell 5.1 会按 Latin-1 解码导致中文乱码，这里强制按 UTF-8 解
function Invoke-JsonUtf8 {
    param([string]$Url, [int]$TimeoutSec = 4)
    $resp = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec $TimeoutSec -ErrorAction Stop
    $json = ''
    if ($PSVersionTable.PSVersion.Major -ge 6) {
        $json = [string]$resp.Content
    } else {
        try { $json = [Text.Encoding]::UTF8.GetString($resp.RawContentStream.ToArray()) }
        catch { $json = [string]$resp.Content }
    }
    return ($json | ConvertFrom-Json)
}

# 取最新发行版信息：先问 Gitee（国内直连快），失败再问 GitHub
function Get-ReleaseInfo {
    param([int]$TimeoutSec = 4)
    try {
        $u = 'https://gitee.com/api/v5/repos/' + $script:RepoGt + '/releases/latest'
        $r = Invoke-JsonUtf8 $u $TimeoutSec
        $ver = ([string]$r.tag_name).Trim()
        if ($ver.StartsWith('v') -or $ver.StartsWith('V')) { $ver = $ver.Substring(1) }
        if ($ver -match '^\d+\.\d+') {
            $dl = ''
            foreach ($a in @($r.assets)) {
                if ($a -and $a.browser_download_url) { $dl = [string]$a.browser_download_url; break }
            }
            if ([string]::IsNullOrEmpty($dl)) { $dl = 'https://gitee.com/' + $script:RepoGt + '/releases' }
            return [pscustomobject]@{
                Version = $ver
                Url     = $dl
                Page    = 'https://gitee.com/' + $script:RepoGt + '/releases'
                Source  = 'Gitee'
                Notes   = [string]$r.body
            }
        }
    } catch { }
    try {
        $u = 'https://api.github.com/repos/' + $script:RepoGh + '/releases/latest'
        $h = @{ 'User-Agent' = 'GitHubAccelerator'; 'Accept' = 'application/vnd.github+json' }
        $r = Invoke-RestMethod -Uri $u -Headers $h -TimeoutSec $TimeoutSec -ErrorAction Stop
        $ver = ([string]$r.tag_name).Trim()
        if ($ver.StartsWith('v') -or $ver.StartsWith('V')) { $ver = $ver.Substring(1) }
        if ($ver -match '^\d+\.\d+') {
            $dl = ''
            foreach ($a in @($r.assets)) {
                if ($a -and $a.browser_download_url) { $dl = [string]$a.browser_download_url; break }
            }
            if ([string]::IsNullOrEmpty($dl)) { $dl = 'https://github.com/' + $script:RepoGh + '/releases' }
            return [pscustomobject]@{
                Version = $ver
                Url     = $dl
                Page    = 'https://github.com/' + $script:RepoGh + '/releases'
                Source  = 'GitHub'
                Notes   = [string]$r.body
            }
        }
    } catch { }
    return $null
}

function Test-NewerVersion {
    param($Info)
    if ($null -eq $Info) { return $false }
    try { return ([version]$Info.Version -gt [version]$script:Version) } catch { return $false }
}

# 自动升级：下载新 exe → 退出后由外部小脚本替换本体 → 重新启动
function Invoke-SelfUpdate {
    param($Info)
    $tmpDir = Join-Path $env:TEMP 'GitHubAcceleratorUpdate'
    if (-not (Test-Path -LiteralPath $tmpDir)) { New-Item -ItemType Directory -Path $tmpDir -Force | Out-Null }
    $tmpExe = Join-Path $tmpDir 'GitHubAccelerator_new.exe'
    Write-Host ('  正在下载 v' + $Info.Version + '（来源 ' + $Info.Source + '）...') -ForegroundColor DarkGray
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $Info.Url -OutFile $tmpExe -TimeoutSec 120 -UseBasicParsing -ErrorAction Stop
    } catch {
        Write-Host ('  下载失败：' + $_.Exception.Message) -ForegroundColor Red
        Write-Host ('  可手动前往发行页下载：' + $Info.Page) -ForegroundColor Yellow
        return
    }
    $len = 0
    try { $len = (Get-Item -LiteralPath $tmpExe).Length } catch { }
    if ($len -lt 50KB) {
        Write-Host '  下载内容不完整，已放弃升级，请到发行页手动下载。' -ForegroundColor Yellow
        Write-Host ('  ' + $Info.Page) -ForegroundColor DarkGray
        return
    }

    $target = $script:ExePath
    if ([string]::IsNullOrEmpty($target) -or -not (Test-Path -LiteralPath $target)) {
        Write-Host ('  新版本已下载到：' + $tmpExe) -ForegroundColor Green
        Write-Host '  当前是以脚本方式运行，请手动用该文件替换 exe。' -ForegroundColor Yellow
        return
    }

    $stub = Join-Path $tmpDir 'apply_update.ps1'
    $stubBody = @'
param([int]$TargetPid, [string]$Source, [string]$Dest)
Wait-Process -Id $TargetPid -Timeout 60 -ErrorAction SilentlyContinue
$ok = $false
for ($i = 0; $i -lt 40; $i++) {
    try {
        Copy-Item -LiteralPath $Source -Destination $Dest -Force -ErrorAction Stop
        $ok = $true
        break
    } catch {
        Start-Sleep -Milliseconds 500
    }
}
if ($ok) { Start-Process -FilePath $Dest }
'@
    [IO.File]::WriteAllText($stub, $stubBody, (New-Object System.Text.UTF8Encoding($true)))
    $args2 = '-NoProfile -ExecutionPolicy Bypass -File "' + $stub + '" -TargetPid ' + $PID + ' -Source "' + $tmpExe + '" -Dest "' + $target + '"'
    Start-Process -FilePath 'powershell.exe' -ArgumentList $args2 -WindowStyle Hidden | Out-Null
    Write-Host '  已下载完成，工具会关闭并自动替换为新版本，请稍等几秒。' -ForegroundColor Green
    Start-Sleep -Seconds 1
    exit
}

function Invoke-CheckUpdate {
    param([switch]$Interactive)
    Write-Step '检查更新（Gitee 优先，失败回退 GitHub）'
    $info = Get-ReleaseInfo 5
    if ($null -eq $info) {
        Write-Host '  查询失败：两个平台都没取到发行版信息，可能是网络问题。' -ForegroundColor Yellow
        Write-Host ('  手动查看：https://gitee.com/' + $script:RepoGt + '/releases') -ForegroundColor DarkGray
        return
    }
    Write-Host ('  当前版本 v' + $script:Version + '    最新版本 v' + $info.Version + '（来自 ' + $info.Source + '）') -ForegroundColor Cyan
    if (-not (Test-NewerVersion $info)) {
        Write-Host '  已是最新版本。' -ForegroundColor Green
        return
    }
    Write-Host ''
    if (-not [string]::IsNullOrWhiteSpace($info.Notes)) {
        $lines = @($info.Notes -split "`r?`n" | Select-Object -First 8)
        foreach ($l in $lines) { Write-Host ('  ' + $l) -ForegroundColor DarkGray }
        Write-Host ''
    }
    if (-not $Interactive) { return }
    $ans = Read-Host '  发现新版本，现在下载并升级？(y/N)'
    if ($ans -match '^(y|Y)') { Invoke-SelfUpdate $info }
}

function Show-UpdateHint {
    $info = $script:UpdateInfo
    if (Test-NewerVersion $info) {
        Write-Host ('  发现新版本 v' + $info.Version + '（当前 v' + $script:Version + '），按 [5] 可一键升级' + ' ') -ForegroundColor Yellow
        Write-Host ''
    }
}

# ---------------- 守护模式（hosts 被其他软件改写后自动恢复） ----------------

function Get-CachedRows {
    $rows = New-Object 'System.Collections.Generic.List[object]'
    if (-not (Test-Path -LiteralPath $script:CacheFile)) { return $rows }
    foreach ($line in [IO.File]::ReadAllLines($script:CacheFile)) {
        $p = $line.Trim() -split '\s+'
        if ($p.Count -ge 2) { $rows.Add((New-Object psobject -Property @{ IP = $p[0]; Domain = $p[1]; Ms = -1 })) }
    }
    return $rows
}

# 区块是否还在、内容是否与缓存一致
function Test-HostsBlockAlive {
    $rows = @(Get-CachedRows)
    if ($rows.Count -eq 0) { return $true }
    $text = Get-HostsText
    foreach ($r in $rows) {
        if ($text -notmatch [regex]::Escape($r.IP + ' ' + $r.Domain)) { return $false }
    }
    return $true
}

function Test-WatchdogRunning {
    try {
        $list = Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction Stop
        foreach ($pr in $list) {
            if ($pr.CommandLine -and $pr.CommandLine -match '(GitHubAccelerator|watchdog)\.ps1.+(-Watchdog|Watchdog)') { return $true }
        }
    } catch { }
    return $false
}

function Start-Watchdog {
    param([switch]$Quiet)
    if (Test-WatchdogRunning) {
        if (-not $Quiet) { Write-Host '  守护已在运行。' -ForegroundColor Green }
        return
    }
    if ((Get-CachedRows).Count -eq 0) {
        Write-Host '  还没有可守护的记录，请先执行一次 [1] 一键加速。' -ForegroundColor Yellow
        return
    }
    # 把脚本复制到纯英文目录+vbs/cmd 启动器，避免计划任务里的中文路径乱码
    try {
        if (-not (Test-Path -LiteralPath $script:DataDir)) { New-Item -ItemType Directory -Path $script:DataDir -Force | Out-Null }
        $wdPs1 = Join-Path $script:DataDir 'watchdog.ps1'
        $wdCmd = Join-Path $script:DataDir 'watchdog.cmd'
        [IO.File]::WriteAllText($wdPs1, [IO.File]::ReadAllText($PSCommandPath), (New-Object System.Text.UTF8Encoding($true)))
        $cmdBody = '@echo off' + "`r`n" + 'powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $wdPs1 + '" -Watchdog' + "`r`n"
        [IO.File]::WriteAllText($wdCmd, $cmdBody, (New-Object System.Text.ASCIIEncoding))
        # 1) 立刻拉起后台守护（直接调 powershell，避免部分环境 Start-Process 启动 .cmd 失败）
        $psArg = '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $wdPs1 + '" -Watchdog'
        Start-Process -FilePath 'powershell.exe' -ArgumentList $psArg -WindowStyle Hidden | Out-Null
        # 2) 注册登录自启，重启后也能守护
        try {
            schtasks.exe /Create /TN $script:WatchTask /TR ('"' + $wdCmd + '"') /SC ONLOGON /RL HIGHEST /F | Out-Null
            if ($LASTEXITCODE -eq 0) { Write-Host '  已注册登录自启（计划任务 GitHubAcceleratorWatchdog）。' -ForegroundColor DarkGray }
        } catch { }
    } catch {
        Write-Host ('  守护启动失败：' + $_.Exception.Message) -ForegroundColor Red
        return
    }
    if (-not $Quiet) {
        Write-Host '  守护已开启：每 15 秒检查一次，hosts 被改写会立即恢复。' -ForegroundColor Green
        Write-Host ('  日志：' + $script:WatchLog) -ForegroundColor DarkGray
    }
}

function Stop-Watchdog {
    $killed = 0
    try {
        $list = Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction Stop
        foreach ($pr in $list) {
            if ($pr.CommandLine -and $pr.CommandLine -match '(GitHubAccelerator|watchdog)\.ps1.+(-Watchdog|Watchdog)') {
                Stop-Process -Id $pr.ProcessId -Force -ErrorAction SilentlyContinue
                $killed++
            }
        }
    } catch { }
    try { schtasks.exe /Delete /TN $script:WatchTask /F | Out-Null } catch { }
    Write-Host ('  守护已关闭（结束进程 ' + $killed + ' 个，已删除登录自启）。') -ForegroundColor Yellow
}

function Invoke-Watchdog {
    $rows = @(Get-CachedRows)
    if ($rows.Count -eq 0) { return }
    while ($true) {
        try {
            if (-not (Test-HostsBlockAlive)) {
                Apply-Hosts $rows
                try {
                    Add-Content -LiteralPath $script:WatchLog -Encoding UTF8 -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + '  hosts 被改写，已恢复 ' + $rows.Count + ' 条记录')
                } catch { }
            }
        } catch {
            try {
                Add-Content -LiteralPath $script:WatchLog -Encoding UTF8 -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + '  恢复失败：' + $_.Exception.Message)
            } catch { }
        }
        Start-Sleep -Seconds 15
    }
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
    } catch {
        # 有些域名不支持 HEAD，退回 GET 再确认一次
        try {
            if ($PSVersionTable.PSVersion.Major -ge 6) {
                $r2 = Invoke-WebRequest -Uri $Url -Method Get -TimeoutSec $TimeoutSec -ErrorAction Stop
            } else {
                $r2 = Invoke-WebRequest -Uri $Url -Method Get -TimeoutSec $TimeoutSec -UseBasicParsing -ErrorAction Stop
            }
            return $r2.StatusCode
        } catch { return 0 }
    }
}

function Invoke-Accelerate {
    Write-Title
    if (-not (Test-Admin)) { Invoke-SelfElevate -AsAuto; return }
    Write-Step '开始解析并测速（每行一个域名，绿字为最优 IP 及延迟）'
    Write-Host ''
    $rows = @(Measure-Targets)
    # 本轮没测通的域名，沿用上次已验证可用的 IP，避免线路抖动导致这些域名突然失联
    $cached = @(Get-CachedRows)
    if ($cached.Count -gt 0 -and $rows.Count -gt 0) {
        $have = @{}
        foreach ($r in $rows) { $have[$r.Domain] = $true }
        $carry = 0
        foreach ($c in $cached) {
            if (-not $have.ContainsKey($c.Domain)) {
                $rows += (New-Object psobject -Property @{ Domain = $c.Domain; IP = $c.IP; Ms = -1 })
                $carry++
            }
        }
        if ($carry -gt 0) { Write-Host ('  本轮未测通的 ' + $carry + ' 个域名，沿用上次可用记录') -ForegroundColor DarkGray }
    }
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
    # 复查：有些 VPN / 加速器会立刻重写 hosts，把本工具的区块清掉
    Start-Sleep -Seconds 2
    if (-not (Test-HostsBlockAlive)) {
        Write-Host '  警告：刚写入的记录被其他程序改掉了（常见于 VPN / 加速器软件）。' -ForegroundColor Yellow
        Write-Host '        已自动开启守护模式，hosts 被改写会在 15 秒内恢复。' -ForegroundColor Yellow
        Start-Watchdog -Quiet
    }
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

if ($Watchdog) {
    Invoke-Watchdog
    exit
}

if ($CheckUpdate) {
    Write-Title
    Invoke-CheckUpdate
    Write-Host ''
    if (-not $Auto) { [void](Read-Host '  按回车键退出') }
    exit
}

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

# 启动时静默检查一次发行版（3 秒超时，不影响正常使用）
$script:UpdateInfo = $null
try { $script:UpdateInfo = Get-ReleaseInfo 3 } catch { }

while ($true) {
    Write-Title
    Show-UpdateHint
    Write-Host '   [1]  一键加速（推荐，写入 hosts 并刷新 DNS）' -ForegroundColor White
    Write-Host '   [2]  仅测速（不修改系统，先看效果）' -ForegroundColor White
    Write-Host '   [3]  恢复默认（清除本工具写入的记录）' -ForegroundColor White
    Write-Host '   [4]  查看当前加速状态' -ForegroundColor White
    Write-Host '   [5]  检查更新（发现新版本可一键升级）' -ForegroundColor White
    Write-Host '   [6]  守护模式（hosts 被 VPN 等软件改写后自动恢复）' -ForegroundColor White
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
        '5' {
            Write-Title
            Invoke-CheckUpdate -Interactive
            $script:UpdateInfo = Get-ReleaseInfo 3
            Write-Host ''
            [void](Read-Host '  按回车返回菜单')
        }
        '6' {
            Write-Title
            if (Test-WatchdogRunning) {
                Write-Host '  守护正在运行。' -ForegroundColor Green
                Write-Host ''
                Write-Host '   输入 [s] 关闭守护，其它任意键返回菜单' -ForegroundColor DarkGray
                $a = Read-Host '   请选择'
                if ($a -match '^(s|S)') { Stop-Watchdog }
            } else {
                Start-Watchdog
            }
            Write-Host ''
            [void](Read-Host '  按回车返回菜单')
        }
        '0' { exit }
        default { }
    }
}
