# Renders the original mzry mark (vector) into a multi-size PNG-compressed .ico. No third-party artwork.
param([string]$Out = "$PSScriptRoot\..\src\mzry\Assets\mzry.ico")
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
  $dv = New-Object System.Windows.Media.DrawingVisual
  $dc = $dv.RenderOpen()
  $r = $s * 0.24
  $bg = New-Object System.Windows.Media.LinearGradientBrush ([System.Windows.Media.Color]::FromRgb(0x20,0x22,0x2A)), ([System.Windows.Media.Color]::FromRgb(0x08,0x09,0x0C)), 90
  $rimBrush = New-Object System.Windows.Media.LinearGradientBrush ([System.Windows.Media.Color]::FromArgb(0x70,255,255,255)), ([System.Windows.Media.Color]::FromArgb(0x14,255,255,255)), 90
  $rim = New-Object System.Windows.Media.Pen $rimBrush, ([Math]::Max(1, $s / 40))
  $inset = [Math]::Max(0.5, $s / 80)
  $dc.DrawRoundedRectangle($bg, $rim, (New-Object System.Windows.Rect $inset, $inset, ($s - 2*$inset), ($s - 2*$inset)), $r, $r)
  $geo = [System.Windows.Media.Geometry]::Parse("M5,17.5 V10.6 A3.05,3.05 0 0 1 11.1,10.6 V17.5 M11.1,10.6 A3.05,3.05 0 0 1 17.2,10.6 V17.5")
  $dc.PushTransform((New-Object System.Windows.Media.ScaleTransform ($s/22.0), ($s/22.0)))
  $glyph = New-Object System.Windows.Media.LinearGradientBrush ([System.Windows.Media.Color]::FromRgb(0xF4,0xF5,0xF7)), ([System.Windows.Media.Color]::FromRgb(0xB9,0xBE,0xF0)), 90
  $pen = New-Object System.Windows.Media.Pen $glyph, ($(if ($s -le 24) { 2.6 } else { 2.2 }))
  $pen.StartLineCap = 'Round'; $pen.EndLineCap = 'Round'; $pen.LineJoin = 'Round'
  $dc.DrawGeometry($null, $pen, $geo)
  $dc.Pop()
  $accent = New-Object System.Windows.Media.SolidColorBrush ([System.Windows.Media.Color]::FromRgb(0x5E,0x6A,0xD2))
  $dc.DrawEllipse($accent, $null, (New-Object System.Windows.Point ($s*0.76), ($s*0.26)), ($s*0.065), ($s*0.065))
  $dc.Close()
  $bmp = New-Object System.Windows.Media.Imaging.RenderTargetBitmap $s, $s, 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
  $bmp.Render($dv)
  $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
  $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bmp))
  $ms = New-Object System.IO.MemoryStream
  $enc.Save($ms)
  $pngs += ,$ms.ToArray()
  if ($s -eq 256) { [IO.File]::WriteAllBytes("$PSScriptRoot\..\src\mzry\Assets\mzry-256.png", $ms.ToArray()) }
}
$fs = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $s = $sizes[$i]; $d = $pngs[$i]
  $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
  $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([UInt16]1); $bw.Write([UInt16]32)
  $bw.Write([UInt32]$d.Length); $bw.Write([UInt32]$offset); $offset += $d.Length
}
foreach ($d in $pngs) { $bw.Write($d) }
$bw.Flush()
[IO.File]::WriteAllBytes((Resolve-Path -LiteralPath (Split-Path $Out)).Path + "\" + (Split-Path $Out -Leaf), $fs.ToArray())
"wrote $Out"
