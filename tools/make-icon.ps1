Add-Type -AssemblyName System.Drawing
$path = Join-Path $PSScriptRoot '..\src\RelayDeck\Meter.ico'
$sizes = @(16,24,32,48,64,128,256)
$writer = [System.IO.BinaryWriter]::new([System.IO.File]::Create($path))
$writer.Write([uint16]0)
$writer.Write([uint16]1)
$writer.Write([uint16]$sizes.Count)
$pos = 6 + 16*$sizes.Count
$chunks = [System.Collections.Generic.List[byte[]]]::new()
foreach($s in $sizes) {
    $bitmap = [System.Drawing.Bitmap]::new($s,$s)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = 'AntiAlias'
    $graphics.ScaleTransform(($s/64.0),($s/64.0))
    $shape = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $shape.AddArc(0,0,28,28,180,90)
    $shape.AddArc(36,0,28,28,270,90)
    $shape.AddArc(36,36,28,28,0,90)
    $shape.AddArc(0,36,28,28,90,90)
    $shape.CloseFigure()
    $blue=[System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#294FCE'))
    $mint=[System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#87F6D1'))
    $graphics.FillPath($blue,$shape)
    $pen=[System.Drawing.Pen]::new([System.Drawing.Brushes]::White,7.0)
    $pen.StartCap='Round'
    $pen.EndCap='Round'
    $graphics.DrawLine($pen,16,46,21,33)
    $graphics.DrawLine($pen,29,46,37,24)
    $pen.Brush=$mint
    $graphics.DrawLine($pen,42,46,53,16)
    $m=[System.IO.MemoryStream]::new()
    $bitmap.Save($m,[System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $m.ToArray()
    $writer.Write([byte]($s%256))
    $writer.Write([byte]($s%256))
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]32)
    $writer.Write([uint32]$bytes.Length)
    $writer.Write([uint32]$pos)
    $chunks.Add($bytes)
    $pos += $bytes.Length
    $pen.Dispose()
    $blue.Dispose()
    $mint.Dispose()
    $shape.Dispose()
    $graphics.Dispose()
    $bitmap.Dispose()
    $m.Dispose()
}
foreach($chunk in $chunks) { $writer.Write($chunk) }
$writer.Dispose()
