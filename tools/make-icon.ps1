param(
  [string]$Source = 'L (logo).jpg',
  [string]$OutDir = 'assets'
)

Add-Type -AssemblyName System.Drawing

$src = [System.Drawing.Bitmap]::FromFile((Resolve-Path $Source).Path)
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

function New-GlyphCanvas([int]$Size, [bool]$DarkInk) {
  $canvas = New-Object System.Drawing.Bitmap($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($canvas)
  $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
  $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
  $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
  $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality

  $margin = [int][Math]::Round($Size * 0.06)
  $avail = $Size - 2 * $margin
  $scale = [Math]::Min($avail / $script:src.Width, $avail / $script:src.Height)
  $w = [int][Math]::Round($script:src.Width * $scale)
  $h = [int][Math]::Round($script:src.Height * $scale)
  $x = [int][Math]::Round(($Size - $w) / 2)
  $y = [int][Math]::Round(($Size - $h) / 2)

  # Luminance -> alpha: black background disappears, white calligraphy stays.
  $ink = New-Object System.Drawing.Bitmap($script:src.Width, $script:src.Height, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $sData = $script:src.LockBits((New-Object System.Drawing.Rectangle(0, 0, $script:src.Width, $script:src.Height)),
    [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
  $iData = $ink.LockBits((New-Object System.Drawing.Rectangle(0, 0, $script:src.Width, $script:src.Height)),
    [System.Drawing.Imaging.ImageLockMode]::WriteOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $row = [byte[]]::new($sData.Stride)
  $out = [byte[]]::new($iData.Stride)
  for ($yy = 0; $yy -lt $script:src.Height; $yy++) {
    $srcPtr = [IntPtr]::Add($sData.Scan0, $sData.Stride * $yy)
    $dstPtr = [IntPtr]::Add($iData.Scan0, $iData.Stride * $yy)
    [Runtime.InteropServices.Marshal]::Copy($srcPtr, $row, 0, $sData.Stride)
    for ($xx = 0; $xx -lt $script:src.Width; $xx++) {
      $o = $xx * 3
      $lum = [int](0.299 * $row[$o + 2] + 0.587 * $row[$o + 1] + 0.114 * $row[$o])
      $p = $xx * 4
      if ($DarkInk) {
        $out[$p] = 12; $out[$p + 1] = 12; $out[$p + 2] = 16
      } else {
        $out[$p] = 255; $out[$p + 1] = 255; $out[$p + 2] = 255
      }
      $out[$p + 3] = [byte]$lum
    }
    [Runtime.InteropServices.Marshal]::Copy($out, 0, $dstPtr, $iData.Stride)
  }
  $script:src.UnlockBits($sData)
  $ink.UnlockBits($iData)

  $g.DrawImage($ink, (New-Object System.Drawing.Rectangle($x, $y, $w, $h)))
  $g.Dispose()
  $ink.Dispose()
  return $canvas
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$frames = @{}
foreach ($s in $sizes) { $frames[$s] = New-GlyphCanvas $s $false }

# PNG assets (transparent white glyph + dark-ink variant for light surfaces)
$logo = New-GlyphCanvas 256 $false
$logo.Save((Join-Path $OutDir 'kira-logo.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$logo.Dispose()
$dark = New-GlyphCanvas 256 $true
$dark.Save((Join-Path $OutDir 'kira-logo-dark.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$dark.Dispose()

# Multi-size PNG-framed ICO (ICONDIR + ICONDIRENTRY + PNG payloads)
$ms = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter($ms)
$w.Write([uint16]0)          # reserved
$w.Write([uint16]1)          # type = icon
$w.Write([uint16]$sizes.Count)
$payloads = @()
$offset = [uint32](6 + 16 * $sizes.Count)
foreach ($s in $sizes) {
  $p = New-Object System.IO.MemoryStream
  $frames[$s].Save($p, [System.Drawing.Imaging.ImageFormat]::Png)
  $payloads += ,($p.ToArray())
  $p.Dispose()
  $dim = if ($s -eq 256) { [byte]0 } else { [byte]$s }
  $w.Write($dim); $w.Write($dim)
  $w.Write([byte]0); $w.Write([byte]0)
  $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$payloads[-1].Length)
  $w.Write($offset)
  $offset += [uint32]$payloads[-1].Length
}
foreach ($payload in $payloads) { $w.Write($payload) }
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $OutDir 'kira-icon.ico'), $ms.ToArray())
$w.Dispose(); $ms.Dispose()
foreach ($s in $sizes) { $frames[$s].Dispose() }
$src.Dispose()

Get-ChildItem $OutDir | Select-Object Name,Length
