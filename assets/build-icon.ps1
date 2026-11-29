<#
.SYNOPSIS
  Builds assets\sweep.ico from two kinds of art:
    icon-16.svg / icon-24.svg / icon-32.svg  pixel-fitted, no outline (crisp on dark taskbars).
                                             Also used at exact 2x (48, 64 px), which stays sharp.
    icon.svg                                 full outlined scene for 96 px and up

.DESCRIPTION
  Renders every size natively with headless Chrome or Edge, so small sizes are crisp
  rather than downscaled, then packs them into a PNG-compressed .ico.
  Run it again whenever either SVG changes:  powershell -ExecutionPolicy Bypass -File assets\build-icon.ps1
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$assets = $PSScriptRoot
# Size -> art. Pixel-fitted art is only sharp at its native size; 20 px borrows the 24 px art.
$plan = @(
    @{ Size = 16;  Svg = 'icon-16.svg' }
    @{ Size = 20;  Svg = 'icon-24.svg' }
    @{ Size = 24;  Svg = 'icon-24.svg' }
    @{ Size = 32;  Svg = 'icon-32.svg' }
    @{ Size = 40;  Svg = 'icon-32.svg' }  # 1.25x: slightly soft, rarely used
    @{ Size = 48;  Svg = 'icon-24.svg' }  # exact 2x: stays pixel-sharp
    @{ Size = 64;  Svg = 'icon-32.svg' }  # exact 2x: stays pixel-sharp
    @{ Size = 96;  Svg = 'icon.svg' }
    @{ Size = 128; Svg = 'icon.svg' }
    @{ Size = 256; Svg = 'icon.svg' }
)

$browser = @(
    "$env:ProgramFiles\Google\Chrome\Application\chrome.exe",
    "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe",
    "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $browser) { throw 'Need Chrome or Edge to render the SVGs.' }

$work = Join-Path ([IO.Path]::GetTempPath()) ("sweep-icon-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
try {
    # Lay every size out in one row and take a single transparent screenshot.
    $gap = 8; $x = 0; $slots = @(); $imgs = ''
    foreach ($entry in $plan) {
        if (-not (Test-Path (Join-Path $assets $entry.Svg))) { throw "Missing $($entry.Svg)" }
        $svgUri = ([Uri](Join-Path $assets $entry.Svg)).AbsoluteUri
        $imgs += "<img src='$svgUri' style='position:absolute;left:${x}px;top:0;width:$($entry.Size)px;height:$($entry.Size)px'>`n"
        $slots += @{ X = $x; Size = $entry.Size }
        $x += $entry.Size + $gap
    }
    $html = Join-Path $work 'sheet.html'
    "<!doctype html><html><body style='margin:0;background:transparent'>$imgs</body></html>" | Set-Content $html -Encoding UTF8

    $sheet = Join-Path $work 'sheet.png'
    $chromeArgs = @(
        '--headless=new', '--disable-gpu', '--hide-scrollbars', '--allow-file-access-from-files',
        '--force-device-scale-factor=1', '--default-background-color=00000000',
        "--user-data-dir=$work\profile", "--window-size=$x,256", "--screenshot=$sheet", ([Uri]$html).AbsoluteUri
    )
    $p = Start-Process $browser -ArgumentList $chromeArgs -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit(60000) -or -not (Test-Path $sheet)) { throw 'Rendering failed.' }

    # Crop each size out of the sheet as a PNG.
    $bitmap = [Drawing.Bitmap]::FromFile($sheet)
    $pngs = foreach ($slot in $slots) {
        $rect = New-Object Drawing.Rectangle $slot.X, 0, $slot.Size, $slot.Size
        $crop = $bitmap.Clone($rect, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $ms = New-Object IO.MemoryStream
        $crop.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
        $crop.Dispose()
        @{ Size = $slot.Size; Bytes = $ms.ToArray() }
    }
    $bitmap.Dispose()

    # ICO = 6-byte header + 16-byte directory entry per image + PNG payloads.
    $out = New-Object IO.MemoryStream
    $w = New-Object IO.BinaryWriter $out
    $w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$pngs.Count)
    $offset = 6 + 16 * $pngs.Count
    foreach ($png in $pngs) {
        $dim = if ($png.Size -ge 256) { 0 } else { $png.Size }  # 0 means 256
        $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([UInt16]1); $w.Write([UInt16]32)
        $w.Write([UInt32]$png.Bytes.Length); $w.Write([UInt32]$offset)
        $offset += $png.Bytes.Length
    }
    foreach ($png in $pngs) { $w.Write($png.Bytes) }
    $w.Flush()

    $ico = Join-Path $assets 'sweep.ico'
    [IO.File]::WriteAllBytes($ico, $out.ToArray())
    "Wrote $ico ($($pngs.Count) sizes: $(($pngs | ForEach-Object Size) -join ', '))"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
