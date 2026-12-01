<#
translate-ime：生成输入法的「中 / 英」图标（浅色简洁方案 A）。
  任务栏输入法图标、按 Shift 切中英文时的提示都用它们。
  输出到 rime-config\icons\，再复制到 Rime 用户目录，由 luna_pinyin_simp.custom.yaml 的
  schema/icon、schema/ascii_icon 引用。
  多尺寸 ICO（每个尺寸一张 PNG），Windows Vista 起都支持。
#>
param([string]$OutDir = (Join-Path $PSScriptRoot '..\rime-config\icons'))

Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null

function New-Glyph([int]$size, [string]$text, [System.Drawing.Color]$fill, [System.Drawing.Color]$ink) {
  $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'
  $g.TextRenderingHint = 'AntiAlias'
  $g.PixelOffsetMode = 'HighQuality'
  $g.Clear([System.Drawing.Color]::Transparent)
  # 圆角方块，留 1px 边距，避免小尺寸时被裁掉
  $inset = [Math]::Max(0.5, $size / 32.0)
  $w = $size - 2 * $inset
  $r = $w * 0.24
  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $path.AddArc($inset, $inset, 2 * $r, 2 * $r, 180, 90)
  $path.AddArc($inset + $w - 2 * $r, $inset, 2 * $r, 2 * $r, 270, 90)
  $path.AddArc($inset + $w - 2 * $r, $inset + $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
  $path.AddArc($inset, $inset + $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
  $path.CloseFigure()
  $brush = New-Object System.Drawing.SolidBrush($fill)
  $g.FillPath($brush, $path)
  # 字：微软雅黑粗体，按字形实际边界居中
  $font = New-Object System.Drawing.Font('Microsoft YaHei UI', [single]($size * 0.62), [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
  $gp = New-Object System.Drawing.Drawing2D.GraphicsPath
  $sf = [System.Drawing.StringFormat]::GenericTypographic
  $gp.AddString($text, $font.FontFamily, [int]$font.Style, $font.Size, (New-Object System.Drawing.PointF(0, 0)), $sf)
  $b = $gp.GetBounds()
  $m = New-Object System.Drawing.Drawing2D.Matrix
  $m.Translate(($size - $b.Width) / 2 - $b.X, ($size - $b.Height) / 2 - $b.Y)
  $gp.Transform($m)
  $inkBrush = New-Object System.Drawing.SolidBrush($ink)
  $g.FillPath($inkBrush, $gp)
  $g.Dispose()
  return $bmp
}

# 小尺寸用传统的 32 位 DIB（BITMAPINFOHEADER + 自下而上的 BGRA + 全 0 的 AND 掩码），
# 256 用 PNG：所有 Windows API（LoadImage、GDI+）都认。
function Get-IconImage([System.Drawing.Bitmap]$bmp) {
  $s = $bmp.Width
  $ms = New-Object System.IO.MemoryStream
  if ($s -ge 256) {
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    return , $ms.ToArray()
  }
  $bw = New-Object System.IO.BinaryWriter($ms)
  $maskStride = [int]([Math]::Ceiling($s / 32.0) * 4)
  $bw.Write([UInt32]40); $bw.Write([Int32]$s); $bw.Write([Int32]($s * 2))
  $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]0)
  $bw.Write([UInt32]($s * $s * 4 + $maskStride * $s))
  $bw.Write([Int32]0); $bw.Write([Int32]0); $bw.Write([UInt32]0); $bw.Write([UInt32]0)
  for ($y = $s - 1; $y -ge 0; $y--) {
    for ($x = 0; $x -lt $s; $x++) {
      $c = $bmp.GetPixel($x, $y)
      $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
    }
  }
  $bw.Write((New-Object byte[] ($maskStride * $s)))
  $bw.Flush()
  return , $ms.ToArray()
}

function Save-Ico([string]$file, [string]$text, [System.Drawing.Color]$fill, [System.Drawing.Color]$ink) {
  $sizes = 16, 20, 24, 32, 40, 48, 64, 256
  $images = foreach ($s in $sizes) {
    $bmp = New-Glyph $s $text $fill $ink
    $data = Get-IconImage $bmp
    $bmp.Dispose()
    , $data
  }
  $out = New-Object System.IO.MemoryStream
  $bw = New-Object System.IO.BinaryWriter($out)
  $bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
  $offset = 6 + 16 * $sizes.Count
  for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $data = $images[$i]
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$data.Length); $bw.Write([UInt32]$offset)
    $offset += $data.Length
  }
  foreach ($data in $images) { $bw.Write($data) }
  $bw.Flush()
  [IO.File]::WriteAllBytes($file, $out.ToArray())
  "已生成 $file"
}

$blue = [System.Drawing.Color]::FromArgb(255, 0x25, 0x63, 0xEB)
$gray = [System.Drawing.Color]::FromArgb(255, 0x6B, 0x72, 0x80)
$white = [System.Drawing.Color]::White
Save-Ico (Join-Path $OutDir 'ti-zh.ico') '中' $blue $white
Save-Ico (Join-Path $OutDir 'ti-en.ico') '英' $gray $white
