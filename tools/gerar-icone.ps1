# Gera o ícone do Sinal IPTV Player com o mesmo desenho do App.xaml (as sete barras do sinal de
# teste recortadas por um play de cantos redondos, sobre o quadrado grafite).
#
#   powershell -ExecutionPolicy Bypass -File tools\gerar-icone.ps1
#
# Saída:
#   src\IptvPlayer.App\Assets\sinal.ico   16, 20, 24, 32, 40, 48, 64, 96, 128 e 256 px
#   docs\marca\sinal-icone-256.png e sinal-icone-512.png
# Roda no Windows PowerShell 5.1, que já traz o WPF para desenhar.

param([string]$Raiz = (Split-Path -Parent $PSScriptRoot))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

function New-Brush([string]$hex) {
    $brush = New-Object System.Windows.Media.SolidColorBrush ([System.Windows.Media.ColorConverter]::ConvertFromString($hex))
    $brush.Freeze()
    return $brush
}

$barColors = @('#EDEDED', '#FFD23F', '#22C4E0', '#3CCB6E', '#D946EF', '#FF4545', '#3D6BFF')
$playShape = [System.Windows.Media.Geometry]::Parse(
    'M18,16 A4,4 0 0 1 24.2188,12.6718 L48.2188,28.6718 A4,4 0 0 1 48.2188,35.3282 L24.2188,51.3282 A4,4 0 0 1 18,48 Z')

function New-IconPng([int]$size) {
    $visual = New-Object System.Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $dc.PushTransform((New-Object System.Windows.Media.ScaleTransform ($size / 64.0), ($size / 64.0)))

    $tile = New-Object System.Windows.Media.LinearGradientBrush
    $tile.StartPoint = New-Object System.Windows.Point 0.33, 0
    $tile.EndPoint = New-Object System.Windows.Point 0.67, 1
    $tile.GradientStops.Add((New-Object System.Windows.Media.GradientStop ([System.Windows.Media.ColorConverter]::ConvertFromString('#262B36')), 0))
    $tile.GradientStops.Add((New-Object System.Windows.Media.GradientStop ([System.Windows.Media.ColorConverter]::ConvertFromString('#0F1116')), 1))
    $dc.DrawRoundedRectangle($tile, $null, (New-Object System.Windows.Rect 0, 0, 64, 64), 14.4, 14.4)
    $edge = New-Object System.Windows.Media.Pen (New-Brush '#14FFFFFF'), 1
    $dc.DrawRoundedRectangle($null, $edge, (New-Object System.Windows.Rect 0.5, 0.5, 63, 63), 13.9, 13.9)

    $dc.PushTransform((New-Object System.Windows.Media.MatrixTransform 0.92, 0, 0, 0.92, 2.56, 2.56))
    $dc.PushClip($playShape)
    for ($i = 0; $i -lt $barColors.Count; $i++) {
        $dc.DrawRectangle((New-Brush $barColors[$i]), $null, (New-Object System.Windows.Rect (17 + 4.8 * $i), 10, 5.2, 44))
    }
    $dc.Pop()
    $dc.Pop()
    $dc.Pop()
    $dc.Close()

    $bitmap = New-Object System.Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = New-Object System.IO.MemoryStream
    $encoder.Save($stream)
    return , $stream.ToArray()
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
$images = New-Object 'System.Collections.Generic.List[byte[]]'
foreach ($size in $sizes) { $images.Add((New-IconPng $size)) }

# ICO with PNG entries (read by Windows since Vista, and by WPF).
$ico = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter $ico
$writer.Write([UInt16]0)
$writer.Write([UInt16]1)
$writer.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $writer.Write([byte]$dim)
    $writer.Write([byte]$dim)
    $writer.Write([byte]0)
    $writer.Write([byte]0)
    $writer.Write([UInt16]1)
    $writer.Write([UInt16]32)
    $writer.Write([UInt32]$images[$i].Length)
    $writer.Write([UInt32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write($image) }
$writer.Flush()

$assets = Join-Path $Raiz 'src\IptvPlayer.App\Assets'
$brand = Join-Path $Raiz 'docs\marca'
New-Item -ItemType Directory -Force $assets, $brand | Out-Null
[System.IO.File]::WriteAllBytes((Join-Path $assets 'sinal.ico'), $ico.ToArray())
[System.IO.File]::WriteAllBytes((Join-Path $brand 'sinal-icone-256.png'), $images[$sizes.Count - 1])
[System.IO.File]::WriteAllBytes((Join-Path $brand 'sinal-icone-512.png'), (New-IconPng 512))

Write-Output ("sinal.ico: {0} tamanhos, {1:N0} bytes" -f $sizes.Count, $ico.Length)
