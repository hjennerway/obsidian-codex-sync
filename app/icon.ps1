Add-Type -AssemblyName System.Drawing
$ico = [System.IO.MemoryStream]::new()
$writer = [System.IO.BinaryWriter]::new($ico)
$sizes = @(16,24,32,48,64,128,256)
$writer.Write([uint16]0)
$writer.Write([uint16]1)
$writer.Write([uint16]$sizes.Count)
$data = [System.IO.MemoryStream]::new()
foreach ($s in $sizes) {
    $bmp = [System.Drawing.Bitmap]::new($s,$s)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.ScaleTransform(($s/64.0),($s/64.0))
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    foreach ($arc in @(@(1,1,180),@(37,1,270),@(37,37,0),@(1,37,90))) {
        $path.AddArc($arc[0],$arc[1],26,26,$arc[2],90)
    }
    $path.CloseFigure()
    $g.FillPath([System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#113C3C')),$path)
    foreach ($layer in @(@(19,'#279A87'),@(10,'#58D1B0'),@(1,'#D4FFDC'))) {
        $y = $layer[0]
        $points = [System.Drawing.Point[]]@([System.Drawing.Point]::new(10,(21+$y)),[System.Drawing.Point]::new(32,(10+$y)),[System.Drawing.Point]::new(54,(21+$y)),[System.Drawing.Point]::new(32,(32+$y)))
        $g.FillPolygon([System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml($layer[1])),$points)
    }
    $offset = $data.Length
    $bmp.Save($data,[System.Drawing.Imaging.ImageFormat]::Png)
    $writer.Write([byte]($s % 256))
    $writer.Write([byte]($s % 256))
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]32)
    $writer.Write([uint32]($data.Length-$offset))
    $writer.Write([uint32](6+16*$sizes.Count+$offset))
    $bmp.Dispose()
    $g.Dispose()
}
$writer.Write($data.ToArray())
[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'vault.ico'),$ico.ToArray())
