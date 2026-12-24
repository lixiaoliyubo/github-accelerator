# 生成应用图标：白底圆角方块 + GitHub Octocat 黑猫
# 输入：build\icon-source\GitHub-Mark.png（官方 GitHub mark，560x560，白底黑猫）
# 输出：app\Adb.GitHubAccelerator\Assets\app.ico（16/24/32/48/64/128/256 多尺寸）
#       app\Adb.GitHubAccelerator\Assets\github-mark.png（64x64 顶栏用，圆角外透明）

param(
    [string]$Source = "$PSScriptRoot\icon-source\GitHub-Mark.png",
    [string]$OutDir = "$PSScriptRoot\..\app\Adb.GitHubAccelerator\Assets"
)

Add-Type -AssemblyName System.Drawing

if (-not (Test-Path -LiteralPath $Source)) { throw "找不到源图：$Source" }

$src = [System.Drawing.Bitmap]::FromFile((Resolve-Path -LiteralPath $Source))
$w = $src.Width; $h = $src.Height

# 原件可能是索引色（8bpp），先拷成 32bpp 再取像素
$flat = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($flat)
$g.DrawImage($src, 0, 0, $w, $h)
$g.Dispose()

# 猫的掩码：灰度小于 140 视为猫（官方 mark 是纯黑白）
$mask = New-Object 'bool[,]' $w, $h
$minX = $w; $minY = $h; $maxX = -1; $maxY = -1
for ($y = 0; $y -lt $h; $y++) {
    for ($x = 0; $x -lt $w; $x++) {
        $p = $flat.GetPixel($x, $y)
        $lum = 0.299 * $p.R + 0.587 * $p.G + 0.114 * $p.B
        if ($p.A -gt 60 -and $lum -lt 140) {
            $mask[$x, $y] = $true
            if ($x -lt $minX) { $minX = $x }
            if ($x -gt $maxX) { $maxX = $x }
            if ($y -lt $minY) { $minY = $y }
            if ($y -gt $maxY) { $maxY = $y }
        }
    }
}
$flat.Dispose()
$src.Dispose()

if ($maxX -lt 0) { throw '源图里没找到猫形，检查图是不是反色了' }

$catW = $maxX - $minX + 1
$catH = $maxY - $minY + 1

function New-IconBitmap([int]$size, [bool]$invert) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # 白底圆角方块，圆角半径 22%
    $pad = [Math]::Max(0.5, $size * 0.005)
    $r = $size * 0.22
    $rect = New-Object System.Drawing.RectangleF ([single]$pad), ([single]$pad), ([single]($size - 2 * $pad)), ([single]($size - 2 * $pad))
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [single]($r * 2)
    $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
    $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
    $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    $white = New-Object System.Drawing.SolidBrush ($(if ($invert) { [System.Drawing.Color]::FromArgb(255, 13, 17, 23) } else { [System.Drawing.Color]::White }))
    $g.FillPath($white, $path)
    $white.Dispose()

    # 猫占方块 78%，按原始长宽比居中
    $box = $size * 0.78
    $scale = [Math]::Min($box / $catW, $box / $catH)
    $dw = $catW * $scale
    $dh = $catH * $scale
    $dx = ($size - $dw) / 2
    $dy = ($size - $dh) / 2

    # 高倍尺寸直接逐像素画猫，小尺寸交给 GDI+ 缩放
    $cat = New-Object System.Drawing.Bitmap ([int][Math]::Ceiling($dw)), ([int][Math]::Ceiling($dh)), ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $catColor = $(if ($invert) { [System.Drawing.Color]::White } else { [System.Drawing.Color]::Black })
    for ($y = 0; $y -lt $cat.Height; $y++) {
        for ($x = 0; $x -lt $cat.Width; $x++) {
            $sx = [int]($minX + $x / [double]$cat.Width * $catW)
            $sy = [int]($minY + $y / [double]$cat.Height * $catH)
            if ($sx -ge $w) { $sx = $w - 1 }
            if ($sy -ge $h) { $sy = $h - 1 }
            if ($mask[$sx, $sy]) { $cat.SetPixel($x, $y, $catColor) }
        }
    }
    $g.DrawImage($cat, [single]$dx, [single]$dy, [single]$dw, [single]$dh)
    $cat.Dispose()

    # 极细描边，浅色任务栏上也有边界
    $strokeColor = $(if ($invert) { [System.Drawing.Color]::FromArgb(255, 48, 54, 61) } else { [System.Drawing.Color]::FromArgb(255, 208, 215, 222) })
    $pen = New-Object System.Drawing.Pen $strokeColor, ([single][Math]::Max(0.6, $size / 256))
    $g.DrawPath($pen, $path)
    $pen.Dispose()
    $path.Dispose()
    $g.Dispose()
    return $bmp
}

# 顶栏用 64x64 PNG：明色是白底黑猫，暗色是黑底白猫
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$mark = New-IconBitmap 64 $false
$markPath = Join-Path $OutDir 'github-mark.png'
$mark.Save($markPath, [System.Drawing.Imaging.ImageFormat]::Png)
$mark.Dispose()

$markDark = New-IconBitmap 64 $true
$markDarkPath = Join-Path $OutDir 'github-mark-dark.png'
$markDark.Save($markDarkPath, [System.Drawing.Imaging.ImageFormat]::Png)
$markDark.Dispose()

# 多尺寸 ICO（Vista 起支持每项直接放 PNG）
$sizes = @(16, 24, 32, 48, 64, 128, 256)
$pngs = @()
foreach ($s in $sizes) {
    $b = New-IconBitmap $s $false
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    $ms.Dispose()
    $b.Dispose()
}

$icoPath = Join-Path $OutDir 'app.ico'
$fs = New-Object System.IO.FileStream $icoPath, ([System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0)            # reserved
$bw.Write([UInt16]1)            # type = icon
$bw.Write([UInt16]$sizes.Count) # count
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $bw.Write([Byte]$(if ($s -ge 256) { 0 } else { $s }))
    $bw.Write([Byte]$(if ($s -ge 256) { 0 } else { $s }))
    $bw.Write([Byte]0)
    $bw.Write([Byte]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]32)
    $bw.Write([UInt32]$pngs[$i].Length)
    $bw.Write([UInt32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Flush(); $bw.Dispose(); $fs.Dispose()

Write-Host ("图标已生成：" + $icoPath + "（" + $sizes.Count + " 个尺寸）；顶栏图：" + $markPath)
