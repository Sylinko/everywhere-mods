# Generates the toast icon set (128x128 PNG) used by appLogoOverride images.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools\generate-icons.ps1
Add-Type -AssemblyName System.Drawing

$outDir = Join-Path (Split-Path -Parent $PSScriptRoot) "Assets\Icons"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$size = 128
$circleRect = New-Object System.Drawing.RectangleF(6, 6, 116, 116)

function New-Canvas {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    return @($bmp, $g)
}

function Save-Canvas($bmp, $g, [string]$name) {
    $path = Join-Path $outDir $name
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose()
    $bmp.Dispose()
    Write-Host "generated $path"
}

function Draw-Badge($g, [string]$color) {
    $brush = New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml($color))
    $g.FillEllipse($brush, $circleRect)
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(38, 255, 255, 255), 3)
    $g.DrawEllipse($pen, 10, 10, 108, 108)
    $pen.Dispose()
    $brush.Dispose()
}

function Draw-CenteredGlyph($g, [string]$text, [string]$family, [single]$emSize, [single]$offsetY) {
    $font = New-Object System.Drawing.Font($family, $emSize, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $fmt = New-Object System.Drawing.StringFormat
    $fmt.Alignment = [System.Drawing.StringAlignment]::Center
    $fmt.LineAlignment = [System.Drawing.StringAlignment]::Center
    $white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $rect = New-Object System.Drawing.RectangleF(0, $offsetY, $size, $size)
    $g.DrawString($text, $font, $white, $rect, $fmt)
    $white.Dispose()
    $fmt.Dispose()
    $font.Dispose()
}

function Draw-RoundLine($g, [single]$x1, [single]$y1, [single]$x2, [single]$y2, [single]$width) {
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, $width)
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawLine($pen, $x1, $y1, $x2, $y2)
    $pen.Dispose()
}

# information (default): blue circle + white "i"
$bmp, $g = New-Canvas
Draw-Badge $g "#0F6CBD"
Draw-CenteredGlyph $g "i" "Segoe UI" 84 0
Save-Canvas $bmp $g "info.png"

# warning: amber circle + white "!"
$bmp, $g = New-Canvas
Draw-Badge $g "#C97B00"
Draw-CenteredGlyph $g "!" "Segoe UI" 84 0
Save-Canvas $bmp $g "warning.png"

# error: red circle + white cross
$bmp, $g = New-Canvas
Draw-Badge $g "#C42B1C"
Draw-RoundLine $g 44 44 84 84 10
Draw-RoundLine $g 84 44 44 84 10
Save-Canvas $bmp $g "error.png"

# success: green circle + white check mark
$bmp, $g = New-Canvas
Draw-Badge $g "#0F7B0F"
$pen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, 10)
$pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
$points = [System.Drawing.PointF[]]@(
    (New-Object System.Drawing.PointF(40, 66)),
    (New-Object System.Drawing.PointF(57, 83)),
    (New-Object System.Drawing.PointF(89, 45))
)
$g.DrawLines($pen, $points)
$pen.Dispose()
Save-Canvas $bmp $g "success.png"

# question: purple circle + white "?"
$bmp, $g = New-Canvas
Draw-Badge $g "#8764B8"
Draw-CenteredGlyph $g "?" "Segoe UI" 80 2
Save-Canvas $bmp $g "question.png"

# shield: teal circle + white shield glyph (Segoe MDL2 Assets)
$bmp, $g = New-Canvas
Draw-Badge $g "#0E7A6B"
$font = New-Object System.Drawing.Font("Segoe MDL2 Assets", 62, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$fmt = New-Object System.Drawing.StringFormat
$fmt.Alignment = [System.Drawing.StringAlignment]::Center
$fmt.LineAlignment = [System.Drawing.StringAlignment]::Center
$white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
$rect = New-Object System.Drawing.RectangleF(0, 2, $size, $size)
$g.DrawString([string][char]0xEA18, $font, $white, $rect, $fmt)
$white.Dispose(); $fmt.Dispose(); $font.Dispose()
Save-Canvas $bmp $g "shield.png"

Write-Host "done."