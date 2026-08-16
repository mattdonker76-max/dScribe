# ---------------------------------------------------------------------------
# make-brand-art.ps1
#
# Renders every app icon, tile, and splash asset from the DCW mark's geometry,
# replacing the Visual Studio template placeholders in src/.../Assets.
#
# The source of truth is the emblem from the Donker Cyber Works logo: a broken
# circular arc around a shield containing an eye. The geometry here is lifted
# verbatim from the site's inline SVG (viewBox 1400x1240): arc = circle centre
# (665,640) r225, 312-degree sweep starting at -30 degrees; shield and eyelid
# are the SVG's cubic beziers; iris r36, pupil r13.
#
# Per the agreed design (STATUS.md 3.9-3.11):
#  - eye-only at small sizes (tray, 16-32 ico, Square44, 71, lock screen) --
#    the full emblem is mush at those sizes;
#  - full emblem where there is room (48+ ico, 150/310 tiles, store logo);
#  - lockup (emblem + dScribe wordmark in Tektur) on the wide tile and splash.
#
# Icon sizes get a black disc behind the art: the ico is shown on white
# Explorer backgrounds where white-on-transparent would vanish. Tiles and
# splash stay transparent -- the manifest's BackgroundColor (#000000) is the
# plate there. The wordmark uses Tektur from brand/fonts, which is exactly
# where the brand faces are allowed to appear (rendered art, not UI text).
#
# Rendering is GDI+ (System.Drawing) supersampled 8x and downscaled, so the
# output is deterministic and needs no external tools. Run from anywhere:
#   powershell -ExecutionPolicy Bypass -File tools\make-brand-art.ps1
# ---------------------------------------------------------------------------

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$assets = Join-Path $PSScriptRoot "..\src\RadioTranscriber.App\Assets"
$tekturPath = Join-Path $PSScriptRoot "..\brand\fonts\Tektur-Regular.ttf"

# --- The mark's geometry, in the logo's own coordinate space ----------------

$EmblemCx = 665.0; $EmblemCy = 640.0     # arc circle centre
$EyeCy = 648.0                            # the eye sits slightly below centre

function Draw-Emblem([System.Drawing.Graphics]$g) {
    # Broken arc: black underlay then white over it = white arc, black outline.
    foreach ($layer in @(@{W = 132; C = "Black"}, @{W = 88; C = "White"})) {
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::$($layer.C)), ([float]$layer.W)
        $pen.StartCap = "Round"; $pen.EndCap = "Round"
        $g.DrawArc($pen, [float]($EmblemCx - 225), [float]($EmblemCy - 225), 450.0, 450.0, -30.0, 312.0)
        $pen.Dispose()
    }

    # Shield: black fill, white stroke.
    $shield = New-Object System.Drawing.Drawing2D.GraphicsPath
    $shield.AddBezier(665, 496, 618, 522, 576, 531, 545, 529)
    $shield.AddBezier(545, 529, 540, 606, 553, 686, 593, 744)
    $shield.AddBezier(593, 744, 619, 782, 645, 805, 665, 813)
    $shield.AddBezier(665, 813, 685, 805, 711, 782, 737, 744)
    $shield.AddBezier(737, 744, 777, 686, 790, 606, 785, 529)
    $shield.AddBezier(785, 529, 754, 531, 712, 522, 665, 496)
    $shield.CloseFigure()
    $g.FillPath([System.Drawing.Brushes]::Black, $shield)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), 17.0
    $pen.LineJoin = "Round"
    $g.DrawPath($pen, $shield)
    $pen.Dispose(); $shield.Dispose()

    Draw-Eye $g 14.0
}

function Draw-Eye([System.Drawing.Graphics]$g, [float]$strokeWidth) {
    # Eyelid outline, iris, pupil. An extra black underlay stroke keeps the
    # eye readable on light backgrounds when it is drawn without the shield.
    $lid = New-Object System.Drawing.Drawing2D.GraphicsPath
    $lid.AddBezier(575, 648, 607, 606, 723, 606, 755, 648)
    $lid.AddBezier(755, 648, 723, 690, 607, 690, 575, 648)
    $lid.CloseFigure()

    $under = New-Object System.Drawing.Pen ([System.Drawing.Color]::Black), ([float]($strokeWidth * 2.2))
    $under.LineJoin = "Round"
    $g.DrawPath($under, $lid)
    $g.FillEllipse([System.Drawing.Brushes]::Black, [float](665 - 36 - $strokeWidth * 0.6), [float]($EyeCy - 36 - $strokeWidth * 0.6), [float](72 + $strokeWidth * 1.2), [float](72 + $strokeWidth * 1.2))
    $under.Dispose()

    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $strokeWidth
    $pen.LineJoin = "Round"
    $g.DrawPath($pen, $lid)
    $pen.Dispose(); $lid.Dispose()

    $g.FillEllipse([System.Drawing.Brushes]::White, 629.0, [float]($EyeCy - 36), 72.0, 72.0)
    $g.FillEllipse([System.Drawing.Brushes]::Black, 652.0, [float]($EyeCy - 13), 26.0, 26.0)
}

# --- Rendering --------------------------------------------------------------

$Super = 8   # supersample factor; everything is drawn 8x and downscaled

# Draws $draw (a scriptblock taking Graphics) mapped so that the square of
# half-size $extent centred on ($cx,$cy) in mark-space fills $fraction of the
# target box, then returns the finished Bitmap at exactly $w x $h.
function Render([int]$w, [int]$h, [double]$cx, [double]$cy, [double]$extent, [double]$fraction, [scriptblock]$draw, [bool]$disc) {
    $big = New-Object System.Drawing.Bitmap ($w * $Super), ($h * $Super)
    $g = [System.Drawing.Graphics]::FromImage($big)
    $g.SmoothingMode = "AntiAlias"
    $g.PixelOffsetMode = "HighQuality"

    if ($disc) {
        $d = [float]([Math]::Min($w, $h) * $Super)
        $g.FillEllipse([System.Drawing.Brushes]::Black,
            [float](($w * $Super - $d) / 2), [float](($h * $Super - $d) / 2), $d, $d)
    }

    $scale = [float]([Math]::Min($w, $h) * $Super * $fraction / (2.0 * $extent))
    $g.TranslateTransform([float]($w * $Super / 2.0), [float]($h * $Super / 2.0))
    $g.ScaleTransform($scale, $scale)
    $g.TranslateTransform([float](-$cx), [float](-$cy))
    & $draw $g
    $g.Dispose()

    $out = New-Object System.Drawing.Bitmap $w, $h
    $go = [System.Drawing.Graphics]::FromImage($out)
    $go.InterpolationMode = "HighQualityBicubic"
    $go.PixelOffsetMode = "HighQuality"
    $go.DrawImage($big, 0, 0, $w, $h)
    $go.Dispose(); $big.Dispose()
    return $out
}

# The eye alone, simplified for small sizes: a solid white almond with a
# punched pupil. The full eyelid-iris-pupil detail turns into three blobs
# under 32 pixels; two shapes stay an eye.
function Draw-EyeSimple([System.Drawing.Graphics]$g) {
    $lid = New-Object System.Drawing.Drawing2D.GraphicsPath
    $lid.AddBezier(575, 648, 607, 598, 723, 598, 755, 648)
    $lid.AddBezier(755, 648, 723, 698, 607, 698, 575, 648)
    $lid.CloseFigure()

    # Thin dark edge so the mark survives a light background unplated.
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::Black), 10.0
    $pen.LineJoin = "Round"
    $g.DrawPath($pen, $lid)
    $pen.Dispose()

    $g.FillPath([System.Drawing.Brushes]::White, $lid)
    $lid.Dispose()
    $g.FillEllipse([System.Drawing.Brushes]::Black, 635.0, [float]($EyeCy - 30), 60.0, 60.0)
}

function Render-EyeOnly([int]$px, [bool]$disc) {
    Render $px $px $EmblemCx $EyeCy 100.0 0.82 { param($g) Draw-EyeSimple $g } $disc
}

function Render-Emblem([int]$w, [int]$h, [bool]$disc) {
    Render $w $h $EmblemCx $EmblemCy 300.0 0.88 { param($g) Draw-Emblem $g } $disc
}

$fonts = New-Object System.Drawing.Text.PrivateFontCollection
$fonts.AddFontFile($tekturPath)

# Emblem above (or beside) the dScribe wordmark, on transparency.
function Render-Lockup([int]$w, [int]$h, [bool]$horizontal) {
    $big = New-Object System.Drawing.Bitmap ($w * 4), ($h * 4)
    $g = [System.Drawing.Graphics]::FromImage($big)
    $g.SmoothingMode = "AntiAlias"
    $g.TextRenderingHint = "AntiAlias"

    if ($horizontal) {
        $emblemPx = [int]($h * 4 * 0.72)
        $font = New-Object System.Drawing.Font $fonts.Families[0], ([float]($h * 4 * 0.30)), "Regular", "Pixel"
        $text = $g.MeasureString("dScribe", $font)
        $gap = $h * 4 * 0.10
        $left = ($w * 4 - $emblemPx - $gap - $text.Width) / 2
        $emblem = Render-Emblem ([int]($emblemPx / 4)) ([int]($emblemPx / 4)) $false
        $g.DrawImage($emblem, [float]$left, [float](($h * 4 - $emblemPx) / 2), [float]$emblemPx, [float]$emblemPx)
        $g.DrawString("dScribe", $font, [System.Drawing.Brushes]::White,
            [float]($left + $emblemPx + $gap), [float](($h * 4 - $text.Height) / 2))
    }
    else {
        $emblemPx = [int]($h * 4 * 0.60)
        $font = New-Object System.Drawing.Font $fonts.Families[0], ([float]($h * 4 * 0.155)), "Regular", "Pixel"
        $text = $g.MeasureString("dScribe", $font)
        $blockH = $emblemPx + $h * 4 * 0.04 + $text.Height
        $top = ($h * 4 - $blockH) / 2
        $emblem = Render-Emblem ([int]($emblemPx / 4)) ([int]($emblemPx / 4)) $false
        $g.DrawImage($emblem, [float](($w * 4 - $emblemPx) / 2), [float]$top, [float]$emblemPx, [float]$emblemPx)
        $g.DrawString("dScribe", $font, [System.Drawing.Brushes]::White,
            [float](($w * 4 - $text.Width) / 2), [float]($top + $emblemPx + $h * 4 * 0.04))
    }
    $font.Dispose(); $emblem.Dispose(); $g.Dispose()

    $out = New-Object System.Drawing.Bitmap $w, $h
    $go = [System.Drawing.Graphics]::FromImage($out)
    $go.InterpolationMode = "HighQualityBicubic"
    $go.DrawImage($big, 0, 0, $w, $h)
    $go.Dispose(); $big.Dispose()
    return $out
}

function Save-Png([System.Drawing.Bitmap]$bmp, [string]$name) {
    $path = Join-Path $assets $name
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    Write-Host ("  {0,-55} written" -f $name)
}

# --- ICO packing ------------------------------------------------------------
# BMP entries for the small sizes (universally supported), PNG for 256.

function Get-BmpEntry([System.Drawing.Bitmap]$bmp) {
    $s = $bmp.Width
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ms
    $bw.Write([int]40); $bw.Write([int]$s); $bw.Write([int]($s * 2))   # header, w, 2*h
    $bw.Write([int16]1); $bw.Write([int16]32); $bw.Write([int]0)       # planes, bpp, BI_RGB
    $bw.Write([int]($s * $s * 4)); $bw.Write([int]0); $bw.Write([int]0)
    $bw.Write([int]0); $bw.Write([int]0)

    $rect = New-Object System.Drawing.Rectangle 0, 0, $s, $s
    $data = $bmp.LockBits($rect, "ReadOnly", "Format32bppArgb")
    $row = New-Object byte[] ($s * 4)
    for ($y = $s - 1; $y -ge 0; $y--) {                                 # bottom-up
        [System.Runtime.InteropServices.Marshal]::Copy(
            [IntPtr]($data.Scan0.ToInt64() + $y * $data.Stride), $row, 0, $s * 4)
        $bw.Write($row)
    }
    $bmp.UnlockBits($data)

    $maskRow = New-Object byte[] ([int][Math]::Ceiling($s / 32.0) * 4)  # AND mask, all opaque
    for ($y = 0; $y -lt $s; $y++) { $bw.Write($maskRow) }
    $bw.Flush()
    # The comma stops PowerShell unrolling the byte array into loose objects,
    # which once produced a 125-byte ICO of pure header.
    return ,$ms.ToArray()
}

function Get-PngEntry([System.Drawing.Bitmap]$bmp) {
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    return ,$ms.ToArray()
}

function Save-Ico([hashtable[]]$images, [string]$name) {
    $path = Join-Path $assets $name
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ms
    $bw.Write([int16]0); $bw.Write([int16]1); $bw.Write([int16]$images.Count)

    $offset = 6 + 16 * $images.Count
    foreach ($img in $images) {
        $s = $img.Size
        $bw.Write([byte]$(if ($s -ge 256) { 0 } else { $s }))
        $bw.Write([byte]$(if ($s -ge 256) { 0 } else { $s }))
        $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([int16]1); $bw.Write([int16]32)
        $bw.Write([int]$img.Bytes.Length); $bw.Write([int]$offset)
        $offset += $img.Bytes.Length
    }
    foreach ($img in $images) { $bw.Write([byte[]]$img.Bytes) }
    $bw.Flush()
    [System.IO.File]::WriteAllBytes($path, $ms.ToArray())
    Write-Host ("  {0,-55} written ({1} sizes)" -f $name, $images.Count)
}

# --- Produce everything -----------------------------------------------------

Write-Host "Rendering into $((Resolve-Path $assets).Path)"

# The application icon: eye-only where pixels are scarce, emblem where not.
$icoImages = @()
foreach ($s in 16, 20, 24, 32) { $b = Render-EyeOnly $s $true;      $icoImages += @{Size = $s; Bytes = (Get-BmpEntry $b)}; $b.Dispose() }
foreach ($s in 48, 64)         { $b = Render-Emblem $s $s $true;    $icoImages += @{Size = $s; Bytes = (Get-BmpEntry $b)}; $b.Dispose() }
$b = Render-Emblem 256 256 $true; $icoImages += @{Size = 256; Bytes = (Get-PngEntry $b)}; $b.Dispose()
Save-Ico $icoImages "AppIcon.ico"

# Tiles and logos: transparent, the manifest's black is the plate.
Save-Png (Render-EyeOnly 44 $false)  "Square44x44Logo.png"
Save-Png (Render-EyeOnly 88 $false)  "Square44x44Logo.scale-200.png"
Save-Png (Render-EyeOnly 24 $false)  "Square44x44Logo.targetsize-24_altform-unplated.png"
Save-Png (Render-EyeOnly 71 $false)  "Square71x71Logo.png"
Save-Png (Render-EyeOnly 24 $false)  "LockScreenLogo.png"
Save-Png (Render-Emblem 150 150 $false) "Square150x150Logo.png"
Save-Png (Render-Emblem 300 300 $false) "Square150x150Logo.scale-200.png"
Save-Png (Render-Emblem 310 310 $false) "Square310x310Logo.png"
Save-Png (Render-Emblem 50 50 $false)   "StoreLogo.png"
Save-Png (Render-Emblem 100 100 $false) "StoreLogo.scale-200.png"
Save-Png (Render-Lockup 310 150 $true)  "Wide310x150Logo.png"

# Splash: vertical lockup, transparent, composed on the manifest's black.
Save-Png (Render-Lockup 620 300 $false)  "SplashScreen.png"
Save-Png (Render-Lockup 1240 600 $false) "SplashScreen.scale-200.png"

# Nav-pane mark for the in-app header, at 2x for crisp scaling.
Save-Png (Render-EyeOnly 96 $false) "NavMark.png"

$fonts.Dispose()
Write-Host "Done."
