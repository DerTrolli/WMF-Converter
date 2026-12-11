# Regression tests: converts generated sample images in every raster mode and checks the WMF files
# (header, size, colors, transparency, physical size) by playing them back through Windows GDI.
param([string]$Exe, [string]$Work)
if (-not $Exe) { $Exe = Join-Path (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)) 'dist\WmfConverter.exe' }
if (-not $Work) { $Work = Join-Path $env:TEMP 'WmfConverter-Tests' }
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Remove-Item -Recurse -Force $Work -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$Work\in" | Out-Null

# --- sample inputs ---
# 1) colored PNG with transparency, 301x157 (odd width to test row padding), 300 dpi
$b = New-Object System.Drawing.Bitmap 301, 157, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
for ($y=0; $y -lt 157; $y++) { for ($x=0; $x -lt 301; $x++) {
    if ($x -lt 100) { $c = [System.Drawing.Color]::FromArgb(255, 220, 30, 30) }
    elseif ($x -lt 200) { $c = [System.Drawing.Color]::FromArgb(255, 30, 160, 60) }
    elseif ($y -lt 80) { $c = [System.Drawing.Color]::FromArgb(0, 0, 0, 0) }   # transparent -> must become white
    else { $c = [System.Drawing.Color]::FromArgb(255, 20, 40, 200) }
    $b.SetPixel($x, $y, $c) } }
$b.SetResolution(300, 300)
$b.Save("$Work\in\logo.png", [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()

# 2) gradient JPG 640x480
$b = New-Object System.Drawing.Bitmap 640, 480
$g = [System.Drawing.Graphics]::FromImage($b)
$br = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Rectangle 0,0,640,480), ([System.Drawing.Color]::Black), ([System.Drawing.Color]::White), 0.0
$g.FillRectangle($br, 0, 0, 640, 480)
$g.DrawString("LABEL 123", (New-Object System.Drawing.Font 'Arial', 48), [System.Drawing.Brushes]::Red, 60, 180)
$g.Dispose()
$b.Save("$Work\in\photo.jpg", [System.Drawing.Imaging.ImageFormat]::Jpeg); $b.Dispose()

# 3) GIF and BMP and TIFF of the same small image
$b = New-Object System.Drawing.Bitmap 33, 17
for ($y=0; $y -lt 17; $y++) { for ($x=0; $x -lt 33; $x++) { $b.SetPixel($x,$y, $(if (($x+$y) % 2) {[System.Drawing.Color]::Black} else {[System.Drawing.Color]::Yellow})) } }
$b.Save("$Work\in\check.gif", [System.Drawing.Imaging.ImageFormat]::Gif)
$b.Save("$Work\in\check.bmp", [System.Drawing.Imaging.ImageFormat]::Bmp)
$b.Save("$Work\in\check.tif", [System.Drawing.Imaging.ImageFormat]::Tiff)
$b.Dispose()
Set-Content "$Work\in\notes.txt" "not an image"
[IO.File]::WriteAllBytes("$Work\in\broken.png", [byte[]](1..50))

Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System; using System.Drawing; using System.Runtime.InteropServices;
public static class GdiPlay {
  [DllImport("gdi32.dll")] static extern IntPtr SetMetaFileBitsEx(uint size, byte[] data);
  [DllImport("gdi32.dll")] static extern bool PlayMetaFile(IntPtr hdc, IntPtr hmf);
  [DllImport("gdi32.dll")] static extern bool DeleteMetaFile(IntPtr hmf);
  [DllImport("gdi32.dll")] static extern int SetMapMode(IntPtr hdc, int mode);
  [DllImport("gdi32.dll")] static extern bool SetViewportExtEx(IntPtr hdc, int x, int y, IntPtr old);
  public static Bitmap Play(byte[] file, int w, int h) {
    int off = (BitConverter.ToUInt32(file, 0) == 0x9AC6CDD7) ? 22 : 0;
    byte[] body = new byte[file.Length - off]; Array.Copy(file, off, body, 0, body.Length);
    IntPtr hmf = SetMetaFileBitsEx((uint)body.Length, body);
    if (hmf == IntPtr.Zero) throw new Exception("SetMetaFileBitsEx failed");
    Bitmap bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
    using (Graphics g = Graphics.FromImage(bmp)) {
      g.Clear(Color.Magenta);
      IntPtr hdc = g.GetHdc();
      SetMapMode(hdc, 8);
      SetViewportExtEx(hdc, w, h, IntPtr.Zero);
      bool ok = PlayMetaFile(hdc, hmf);
      g.ReleaseHdc(hdc);
      if (!ok) throw new Exception("PlayMetaFile failed");
    }
    DeleteMetaFile(hmf);
    return bmp;
  }
}
"@
function Render($wmfPath, $w, $h) { return @([GdiPlay]::Play([IO.File]::ReadAllBytes($wmfPath), $w, $h), 'gdi') }
function RenderGdiPlus($wmfPath, $w, $h) {
    $mf = New-Object System.Drawing.Imaging.Metafile $wmfPath
    $hdr = $mf.GetMetafileHeader()
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Magenta)
    $g.InterpolationMode = 'NearestNeighbor'
    $g.DrawImage($mf, (New-Object System.Drawing.Rectangle 0, 0, $w, $h))
    $g.Dispose()
    $info = "type=$($hdr.Type) dpi=$($hdr.DpiX) bounds=$($hdr.Bounds)"
    $mf.Dispose()
    return @($bmp, $info)
}
function Px($bmp, $x, $y) { $c = $bmp.GetPixel($x, $y); "{0},{1},{2}" -f $c.R, $c.G, $c.B }

$fail = 0
function Check($name, $cond) { if ($cond) { Write-Host "PASS $name" } else { Write-Host "FAIL $name"; $script:fail++ } }

foreach ($mode in 'color', 'gray', 'bw', 'dither') {
    $out = "$Work\out_$mode"
    $p = Start-Process -Wait -PassThru -WindowStyle Hidden -FilePath $Exe -ArgumentList @('-mode', $mode, '-out', "`"$out`"", "`"$Work\in`"")
    Check "$mode exit code 1 (one broken file)" ($p.ExitCode -eq 1)
    $files = Get-ChildItem "$out\*.wmf" | Sort-Object Name
    Check "$mode produced 5 wmf ($($files.Name -join ', '))" ($files.Count -eq 5)
    foreach ($f in $files) {
        $bytes = [IO.File]::ReadAllBytes($f.FullName)
        Check "$mode $($f.Name) magic" ($bytes[0] -eq 0xD7 -and $bytes[1] -eq 0xCD -and $bytes[2] -eq 0xC6 -and $bytes[3] -eq 0x9A)
        # file size field in words (offset 22+6)
        $words = [BitConverter]::ToUInt32($bytes, 28)
        Check "$mode $($f.Name) size field" (($words * 2 + 22) -eq $bytes.Length)
    }
    $r = Render "$out\logo.wmf" 301 157; $bmp = $r[0]
    Write-Host "   logo.wmf: $($r[1])"
    $red = Px $bmp 50 50; $grn = Px $bmp 150 50; $tr = Px $bmp 250 40; $blu = Px $bmp 250 120; $corner = Px $bmp 300 156
    Write-Host "   red=$red green=$grn transparent=$tr blue=$blu corner=$corner"
    switch ($mode) {
        'color' { Check "color red" ($red -eq '220,30,30'); Check "color green" ($grn -eq '30,160,60'); Check "color blue" ($blu -eq '20,40,200'); Check "color transparent->white" ($tr -eq '255,255,255') }
        'gray'  { $l = [int][Math]::Floor((220*299+30*587+30*114+500)/1000); Check "gray red=$l" ($red -eq "$l,$l,$l"); Check "gray transparent->white" ($tr -eq '255,255,255') }
        'bw'    { Check "bw red->black" ($red -eq '0,0,0'); Check "bw green->black" ($grn -eq '0,0,0'); Check "bw transparent->white" ($tr -eq '255,255,255'); Check "bw blue->black" ($blu -eq '0,0,0') }
        'dither' { Check "dither transparent->white" ($tr -eq '255,255,255') }
    }
    Check "$mode full coverage (no magenta corner)" ($corner -ne '255,0,255')
    $bmp.Save("$out\logo_render.png"); $bmp.Dispose()
    $r = Render "$out\photo.wmf" 640 480; $r[0].Save("$out\photo_render.png"); $r[0].Dispose()
    $r = Render "$out\check.wmf" 33 17; $bmp = $r[0]
    Check "$mode checker pixel(0,0)" ((Px $bmp 0 0) -ne (Px $bmp 1 0))
    $bmp.Dispose()
}

# physical size: logo is 301 px at 300 dpi -> placeable inch field must be 300
$bytes = [IO.File]::ReadAllBytes("$Work\out_color\logo.wmf")
Check "inch field 300 (image dpi)" ([BitConverter]::ToUInt16($bytes, 14) -eq 300)
Check "bbox right 301" ([BitConverter]::ToInt16($bytes, 10) -eq 301)
# checksum
$x = 0; for ($i=0; $i -lt 20; $i+=2) { $x = $x -bxor [BitConverter]::ToUInt16($bytes, $i) }
Check "placeable checksum" ($x -eq [BitConverter]::ToUInt16($bytes, 20))

# width in mm option
$p = Start-Process -Wait -PassThru -WindowStyle Hidden -FilePath $Exe -ArgumentList @('-widthmm', '25.4', '-noautocrop', '-out', "`"$Work\out_mm`"", "`"$Work\in\photo.jpg`"")
$bytes = [IO.File]::ReadAllBytes("$Work\out_mm\photo.wmf")
Check "widthmm 25.4 -> 640 units/inch" ([BitConverter]::ToUInt16($bytes, 14) -eq 640)
# invert
$p = Start-Process -Wait -PassThru -WindowStyle Hidden -FilePath $Exe -ArgumentList @('-mode','bw','-invert', '-out', "`"$Work\out_inv`"", "`"$Work\in\logo.png`"")
$r = Render "$Work\out_inv\logo.wmf" 301 157; $bmp = $r[0]
Check "invert: red->white, transparent->black" ((Px $bmp 50 50) -eq '255,255,255' -and (Px $bmp 250 40) -eq '0,0,0')
$bmp.Dispose()

# Farbbänder gerastert: a large uniform dark area once produced polygon records with more than 65535
# polygons (16-bit count overflow) -> blank/corrupt print. Every POLYPOLYGON record must be self-consistent.
$b = New-Object System.Drawing.Bitmap 700, 700
$g = [System.Drawing.Graphics]::FromImage($b); $g.Clear([System.Drawing.Color]::FromArgb(64, 64, 64)); $g.Dispose()
$b.SetResolution(300, 300); $b.Save("$Work\in_grau.png"); $b.Dispose()
$p = Start-Process -Wait -PassThru -WindowStyle Hidden -FilePath $Exe -ArgumentList @('-mode', 'spotdither', '-inks', 'schwarz', '-out', "`"$Work\out_spotdither`"", "`"$Work\in_grau.png`"")
Check "spotdither exit code 0" ($p.ExitCode -eq 0)
$bytes = [IO.File]::ReadAllBytes("$Work\out_spotdither\in_grau.wmf")
$pos = 22 + 18; $bad = 0; $polys = 0
while ($pos + 6 -le $bytes.Length) {
    $size = [BitConverter]::ToUInt32($bytes, $pos); $fn = [BitConverter]::ToUInt16($bytes, $pos + 4)
    if ($fn -eq 0x0538) {
        $polys++
        $cnt = [BitConverter]::ToUInt16($bytes, $pos + 6); $tot = 0
        for ($k = 0; $k -lt $cnt; $k++) { $tot += [BitConverter]::ToUInt16($bytes, $pos + 8 + 2 * $k) }
        if ((4 + $cnt + 2 * $tot) -ne $size) { $bad++ }
    }
    if ($size -lt 3) { break }
    $pos += 2 * $size
}
Check "spotdither: $polys polygon records, all consistent" ($polys -gt 0 -and $bad -eq 0)
$r = Render "$Work\out_spotdither\in_grau.wmf" 700 700; $bmp = $r[0]; $dark = 0
for ($y = 0; $y -lt 700; $y += 7) { for ($x = 0; $x -lt 700; $x++) { if ($bmp.GetPixel($x, $y).R -lt 128) { $dark++ } } }
$bmp.Dispose()
Check "spotdither: dark grey area prints dots ($dark of 70000 samples)" ($dark -gt 35000)

# Auto-crop: a 600 x 400 px picture (300 dpi) with a 200 x 100 px red block in a wide white border, plus JPEG-like
# near-white noise and a single dust speck - the output must be just the block (200 px = 16.93 mm wide).
$b = New-Object System.Drawing.Bitmap 600, 400
$g = [System.Drawing.Graphics]::FromImage($b); $g.Clear([System.Drawing.Color]::FromArgb(250, 252, 249))
$g.FillRectangle([System.Drawing.Brushes]::Red, 150, 120, 200, 100); $g.Dispose()
$b.SetPixel(20, 20, [System.Drawing.Color]::Black)   # single speck: ignored
$b.SetResolution(300, 300); $b.Save("$Work\in_rand.png"); $b.Dispose()
foreach ($m in 'color', 'spot') {
    $p = Start-Process -Wait -PassThru -WindowStyle Hidden -FilePath $Exe -ArgumentList @('-mode', $m, '-out', "`"$Work\out_crop_$m`"", "`"$Work\in_rand.png`"")
    $bytes = [IO.File]::ReadAllBytes("$Work\out_crop_$m\in_rand.wmf")
    $wmm = [BitConverter]::ToInt16($bytes, 10) / [BitConverter]::ToUInt16($bytes, 14) * 25.4
    $hmm = [BitConverter]::ToInt16($bytes, 12) / [BitConverter]::ToUInt16($bytes, 14) * 25.4
    Check ("autocrop $m -> {0:0.00} x {1:0.00} mm (expected 16.93 x 8.47)" -f $wmm, $hmm) ([Math]::Abs($wmm - 16.93) -lt 0.15 -and [Math]::Abs($hmm - 8.47) -lt 0.15)
}
$p = Start-Process -Wait -PassThru -WindowStyle Hidden -FilePath $Exe -ArgumentList @('-noautocrop', '-out', "`"$Work\out_nocrop`"", "`"$Work\in_rand.png`"")
$bytes = [IO.File]::ReadAllBytes("$Work\out_nocrop\in_rand.wmf")
Check "noautocrop keeps 600 px" ([BitConverter]::ToInt16($bytes, 10) -eq 600)

# White/black point: an orange picture with a slightly cream block and a dark grey block. Picked as white/black
# point, the cream block must be left unprinted (white) and the grey block solid black; the orange stays orange.
$b = New-Object System.Drawing.Bitmap 600, 400
$g = [System.Drawing.Graphics]::FromImage($b); $g.Clear([System.Drawing.Color]::FromArgb(240, 120, 40))
$g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(236, 220, 182))), 60, 100, 200, 200)
$g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(82, 74, 88))), 340, 100, 200, 200); $g.Dispose()
$b.SetResolution(300, 300); $b.Save("$Work\in_tone.png"); $b.Dispose()
foreach ($t in @(@{ n = 'ohne'; a = @() }, @{ n = 'punkte'; a = @('-whitepoint', 'ECDCB6', '-blackpoint', '524A58') })) {
    $o = "$Work\out_tone_$($t.n)"
    $p = Start-Process -Wait -PassThru -WindowStyle Hidden -FilePath $Exe -ArgumentList (@('-mode', 'spotdither', '-noautocrop', '-inks', 'schwarz,rot,gelb,orange', '-out', "`"$o`"") + $t.a + @("`"$Work\in_tone.png`""))
    $r = Render "$o\in_tone.wmf" 600 400; $bmp = $r[0]
    $cream = 0; $dark = 0; $orange = 0
    for ($y = 130; $y -lt 270; $y += 2) { for ($x = 90; $x -lt 230; $x += 2) { $c = Px $bmp $x $y; if ($c -ne '255,255,255' -and $c -ne '255,0,255') { $cream++ } }
                                         for ($x = 370; $x -lt 510; $x += 2) { if ((Px $bmp $x $y) -ne '0,0,0') { $dark++ } } }
    for ($y = 20; $y -lt 80; $y += 2) { for ($x = 20; $x -lt 580; $x += 4) { $c = Px $bmp $x $y; if ($c -eq '255,102,0' -or $c -eq '255,0,0') { $orange++ } } }
    $bmp.Dispose()
    if ($t.n -eq 'ohne') { Check "tone off: cream block gets dots ($cream) - so the test means something" ($cream -gt 0) }
    else {
        Check "whitepoint: cream block unprinted (non-white $cream)" ($cream -eq 0)
        Check "blackpoint: grey block solid black (non-black $dark)" ($dark -eq 0)
        Check "tone: orange background stays warm - orange/red dots, no black/foil ($orange of 4200)" ($orange -gt 3900)
    }
}

# Color mixing rules (V2.8 physical mixing): one 60 px patch per color, all ribbons, "Mit Abstufungen".
$rules = [ordered]@{ ral3001 = 0x9B2423; ral5005 = 0x005387; ral6032 = 0x237F52; rot = 0xFF0000; gruen = 0x00FF00; gelb = 0xFFFF00; hellblau = 0xADD8E6; cyan = 0x00FFFF; dunkelrot = 0x8B0000 }
$b = New-Object System.Drawing.Bitmap (60 * $rules.Count), 60
$g = [System.Drawing.Graphics]::FromImage($b); $ri = 0
foreach ($k in $rules.Keys) { $c = $rules[$k]; $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(($c -shr 16) -band 255, ($c -shr 8) -band 255, $c -band 255))), $ri * 60, 0, 60, 60); $ri++ }
$g.Dispose(); $b.SetResolution(300, 300); $b.Save("$Work\in_rules.png"); $b.Dispose()
$p = Start-Process -Wait -PassThru -WindowStyle Hidden -FilePath $Exe -ArgumentList @('-mode', 'spotdither', '-detail', '5', '-noautocrop', '-inks', 'schwarz,rot,gelb,blau,gruen,orange', '-out', "`"$Work\out_rules`"", "`"$Work\in_rules.png`"")
$r = Render "$Work\out_rules\in_rules.wmf" (60 * $rules.Count) 60; $bmp = $r[0]
$share = @{}; $ri = 0
foreach ($k in $rules.Keys) {
    $h = @{}
    for ($y = 10; $y -lt 50; $y += 2) { for ($x = $ri * 60 + 10; $x -lt $ri * 60 + 50; $x += 2) { $c = Px $bmp $x $y; $h[$c] = 1 + $h[$c] } }
    $share[$k] = $h; $ri++
}
$bmp.Dispose()
function Sh($k, $c) { $n = $share[$k][$c]; if (-not $n) { $n = 0 }; return $n / 400.0 }
foreach ($k in 'ral3001', 'rot') { Check "mix: $k prints solid red ($([int](100 * (Sh $k '255,0,0')))%)" ((Sh $k '255,0,0') -ge 0.99) }
Check "mix: ral5005 prints solid blue" ((Sh 'ral5005' '0,0,255') -ge 0.99)
foreach ($k in 'ral6032', 'gruen') { Check "mix: $k prints solid green ($([int](100 * (Sh $k '0,255,0')))%)" ((Sh $k '0,255,0') -ge 0.99) }
Check "mix: pure yellow prints solid yellow" ((Sh 'gelb' '255,255,0') -ge 0.99)
Check "mix: light blue = blue + foil, no green ($([int](100 * (Sh 'hellblau' '0,0,255')))% blue)" ((Sh 'hellblau' '0,255,0') -eq 0 -and (Sh 'hellblau' '0,0,255') -gt 0.3)
Check "mix: cyan = green + blue" ((Sh 'cyan' '0,255,0') -gt 0.2 -and (Sh 'cyan' '0,0,255') -gt 0.2)
Check "mix: dark red = red + black ($([int](100 * (Sh 'dunkelrot' '0,0,0')))% black)" ((Sh 'dunkelrot' '0,0,0') -gt 0.15 -and (Sh 'dunkelrot' '255,0,0') -gt 0.5)

# Vector input: an SVG (red box with a white hole and a blue circle on top) must come out as exact vector areas in
# ribbon colors, the white part unprinted; converting that WMF again (WMF -> Lighthouse WMF) must keep it.
@'
<svg xmlns="http://www.w3.org/2000/svg" width="60mm" height="30mm" viewBox="0 0 60 30">
  <rect x="0" y="0" width="40" height="30" fill="#e00000"/>
  <rect x="5" y="5" width="10" height="10" fill="#ffffff"/>
  <circle cx="45" cy="15" r="10" fill="#0040c0"/>
</svg>
'@ | Set-Content "$Work\in_vektor.svg" -Encoding UTF8
$p = Start-Process -Wait -PassThru -WindowStyle Hidden -FilePath $Exe -ArgumentList @('-mode', 'spot', '-inks', 'schwarz,rot,blau', '-out', "`"$Work\out_vektor`"", "`"$Work\in_vektor.svg`"")
Check "svg exit code 0" ($p.ExitCode -eq 0)
$bytes = [IO.File]::ReadAllBytes("$Work\out_vektor\in_vektor.wmf")
Check "svg -> 55 x 30 mm (trimmed to content)" ([Math]::Abs([BitConverter]::ToInt16($bytes, 10) / [BitConverter]::ToUInt16($bytes, 14) * 25.4 - 55) -lt 0.2)
foreach ($pass in 'svg', 'wmf->wmf') {
    $f = if ($pass -eq 'svg') { "$Work\out_vektor\in_vektor.wmf" } else { "$Work\out_vektor2\in_vektor.wmf" }
    if ($pass -ne 'svg') {
        Copy-Item "$Work\out_vektor\in_vektor.wmf" "$Work\in_vektor_wmf.wmf"
        $p = Start-Process -Wait -PassThru -WindowStyle Hidden -FilePath $Exe -ArgumentList @('-mode', 'spot', '-inks', 'schwarz,rot,blau', '-out', "`"$Work\out_vektor2`"", "`"$Work\in_vektor_wmf.wmf`"")
        Check "wmf->wmf exit code 0" ($p.ExitCode -eq 0)
        $f = "$Work\out_vektor2\in_vektor_wmf.wmf"
    }
    $r = Render $f 550 300; $bmp = $r[0]
    Check "$pass red box red" ((Px $bmp 300 200) -eq '255,0,0')
    Check "$pass white square unprinted" ((Px $bmp 100 100) -eq '255,0,255')
    Check "$pass blue circle blue" ((Px $bmp 450 150) -eq '0,0,255')
    Check "$pass circle cuts box (no red under blue)" ((Px $bmp 380 150) -eq '0,0,255')
    $bmp.Dispose()
}

Write-Host ""
Write-Host "FAILURES: $fail"

