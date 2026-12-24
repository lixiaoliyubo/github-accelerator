# 端到端冒烟测试：验证「起代理 → 下发 PAC → 经代理真的能打开 github.com → 停代理 → 系统代理还原」
# 用法：powershell -NoProfile -ExecutionPolicy Bypass -File .\build\smoke.ps1
# 说明：会临时启动一个无界面代理实例（副本，不占用 dist 里的 exe），结束时还原系统代理设置。

[CmdletBinding()]
param(
    [string]$Exe = 'E:\GitHub加速器\dist\GitHub加速器.exe',
    [int]$PacTimeoutSec = 60
)

$ErrorActionPreference = 'Stop'
$reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
$before = Get-ItemProperty $reg
$exeCopy = Join-Path $env:TEMP ("ga-smoke-" + [guid]::NewGuid().ToString('N') + ".exe")
$proc = $null
$failed = @()

function Set-ProxyState {
    param([string]$AutoConfigUrl, [int]$Enable, [string]$Server)
    Set-ItemProperty -Path $reg -Name 'AutoConfigURL' -Value $AutoConfigUrl -Type String
    Set-ItemProperty -Path $reg -Name 'ProxyEnable' -Value $Enable -Type DWord
    Set-ItemProperty -Path $reg -Name 'ProxyServer' -Value $Server -Type String
}

try {
    if (-not (Test-Path -LiteralPath $Exe)) { throw "找不到 exe：$Exe（先跑 build\build.ps1）" }
    Copy-Item -LiteralPath $Exe -Destination $exeCopy -Force
    $proc = Start-Process -FilePath $exeCopy -ArgumentList '-serve' -PassThru

    # 1) 等 PAC 可读（第一次请求可能早于监听就绪，取到非空内容才算成功）
    $port = 0
    $pacText = ''
    $deadline = (Get-Date).AddSeconds($PacTimeoutSec)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 2
        foreach ($p in 8848..8868) {
            $code = & curl.exe -s -m 3 -o NUL -w '%{http_code}' ("http://127.0.0.1:$p/pac.js") 2>$null
            if ($code -eq '200') {
                $body = & curl.exe -s -m 3 ("http://127.0.0.1:$p/pac.js")
                if ($body -and ($body -join '').Length -gt 50) { $port = $p; $pacText = ($body -join "`n"); break }
            }
        }
        if ($port -gt 0) { break }
    }
    if ($port -eq 0) { throw "PAC 在 $PacTimeoutSec 秒内没起来" }
    Write-Host "[OK] 本地代理就绪：127.0.0.1:$port（PAC $($pacText.Length) 字节）" -ForegroundColor Green

    # 2) PAC 规则应只接管 GitHub 域名，其余直连
    if ($pacText -notmatch 'github\.com') { $failed += 'PAC 内容里没有 github.com' }
    else { Write-Host '[OK] PAC 规则包含 github.com' -ForegroundColor Green }
    if ($pacText -notmatch 'githubusercontent\.com') { $failed += 'PAC 没有覆盖 githubusercontent.com' }
    else { Write-Host '[OK] PAC 覆盖 raw/release 子域' -ForegroundColor Green }
    if ($pacText -notmatch "return 'DIRECT'") { $failed += 'PAC 缺少默认 DIRECT（会给全站走代理）' }
    else { Write-Host '[OK] PAC 默认直连，只定向接管' -ForegroundColor Green }

    # 3) 经代理真实访问 github.com
    $result = & curl.exe -s -x ("http://127.0.0.1:" + $port) -k -m 40 -o NUL -w '%{http_code} %{size_download}' https://github.com/
    $parts = $result -split ' '
    $status = $parts[0]; $size = [int]$parts[1]
    if ($status -ne '200') { $failed += "经代理访问 github.com 返回 $status" }
    elseif ($size -lt 100000) { $failed += "返回体积过小：$size 字节" }
    else { Write-Host "[OK] 经代理打开 github.com：200 / $size 字节" -ForegroundColor Green }
}
catch {
    $failed += $_.Exception.Message
}
finally {
    # 4) 停掉测试实例，还原系统代理
    if ($proc -and -not $proc.HasExited) {
        Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 3
    }
    try {
        $enable = 0
        if ($before.PSObject.Properties.Name -contains 'ProxyEnable' -and $before.ProxyEnable) { $enable = [int]$before.ProxyEnable }
        Set-ProxyState -AutoConfigUrl ([string]$before.AutoConfigURL) -Enable $enable -Server ([string]$before.ProxyServer)
        $now = Get-ItemProperty $reg
        if (([string]$now.AutoConfigURL) -ne ([string]$before.AutoConfigURL)) { $failed += '系统代理 AutoConfigURL 未还原' }
        else { Write-Host ('[OK] 系统代理已还原：AutoConfigURL=[' + [string]$now.AutoConfigURL + ']') -ForegroundColor Green }
    }
    catch { $failed += ('还原系统代理失败：' + $_.Exception.Message) }
    Remove-Item -LiteralPath $exeCopy -Force -ErrorAction SilentlyContinue
}

Write-Host ''
if ($failed.Count -gt 0) {
    Write-Host ('冒烟测试失败：' + ($failed -join '; ')) -ForegroundColor Red
    exit 1
}
Write-Host '冒烟测试全部通过' -ForegroundColor Green
exit 0
