param([string]$Name = 'a', [string]$OutIco)
# Renders icons\<Name>.svg to a transparent 1024px PNG with headless Chrome, then packs a multi-size .ico.
Add-Type -AssemblyName System.Drawing
$d = $PSScriptRoot
$html = "$d\one.html"
"<!doctype html><style>html,body{margin:0;background:transparent}img{display:block;width:1024px;height:1024px}</style><img src='$Name.svg'>" | Set-Content $html -Encoding utf8
$png = "$d\$Name-1024.png"
Remove-Item $png -ErrorAction SilentlyContinue
$url = "file:///" + ($html -replace '\\', '/')
Start-Process -Wait -FilePath "C:\Program Files\Google\Chrome\Application\chrome.exe" -ArgumentList "--headless=new", "--disable-gpu", "--hide-scrollbars", "--default-background-color=00000000", "--user-data-dir=`"$d\prof`"", "--window-size=1024,1024", "--screenshot=`"$png`"", "`"$url`""
$master = [System.Drawing.Image]::FromFile($png)
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
    $b = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $g.DrawImage($master, 0, 0, $s, $s); $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    , $ms.ToArray()
}
$corner = (New-Object System.Drawing.Bitmap $master).GetPixel(2, 2).A
$master.Dispose()
$fs = [System.IO.File]::Create($OutIco)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $w.Write([byte]($s % 256)); $w.Write([byte]($s % 256)); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"icon '$Name' written: $((Get-Item $OutIco).Length) bytes, corner alpha = $corner (0 means transparent)"
