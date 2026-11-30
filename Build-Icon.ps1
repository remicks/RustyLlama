$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Join-Path $PSScriptRoot 'RustyLlama.App\Assets'
$source = [Drawing.Image]::FromFile((Join-Path $root 'RustyLlama.png'))
try {
    $frames = @()
    foreach ($size in @(16,24,32,48,64,128,256)) {
        $bitmap = [Drawing.Bitmap]::new($size,$size)
        $g = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $g.Clear([Drawing.Color]::Transparent)
            $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $factor = ($size-2) / [double][Math]::Max($source.Width,$source.Height)
            $w = [int]($source.Width*$factor); $h = [int]($source.Height*$factor)
            $g.DrawImage($source,[int](($size-$w)/2),[int](($size-$h)/2),$w,$h)
            $stream = [IO.MemoryStream]::new()
            try { $bitmap.Save($stream,[Drawing.Imaging.ImageFormat]::Png); $frames += [pscustomobject]@{Size=$size;Bytes=$stream.ToArray()} }
            finally { $stream.Dispose() }
        } finally { $g.Dispose(); $bitmap.Dispose() }
    }
    $file = [IO.File]::Create((Join-Path $root 'RustyLlama.ico'))
    $writer = [IO.BinaryWriter]::new($file)
    try {
        $writer.Write([uint16]0);$writer.Write([uint16]1);$writer.Write([uint16]$frames.Count)
        $offset=6+16*$frames.Count
        foreach($frame in $frames) {
            $width=if($frame.Size -eq 256){0}else{$frame.Size}
            $writer.Write([byte]$width);$writer.Write([byte]$width);$writer.Write([byte]0);$writer.Write([byte]0)
            $writer.Write([uint16]1);$writer.Write([uint16]32);$writer.Write([uint32]$frame.Bytes.Length);$writer.Write([uint32]$offset)
            $offset += $frame.Bytes.Length
        }
        foreach($frame in $frames){$writer.Write([byte[]]$frame.Bytes)}
    } finally { $writer.Dispose(); $file.Dispose() }
} finally { $source.Dispose() }
