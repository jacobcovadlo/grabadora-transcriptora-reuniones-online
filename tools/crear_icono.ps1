# Dibuja el icono de la app (micrófono blanco sobre círculo azul) en varios tamaños
# y lo guarda como .ico con imágenes PNG dentro. Uso: .\crear_icono.ps1 <salida.ico>
param([Parameter(Mandatory)][string]$Salida)
Add-Type -AssemblyName System.Drawing

function Dibujar([int]$n) {
    $bmp = New-Object System.Drawing.Bitmap $n, $n
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $n / 32.0
    $azul = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(37, 99, 235))
    $blanco = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $trazo = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), (2.5 * $k)
    $g.FillEllipse($azul, 1 * $k, 1 * $k, 30 * $k, 30 * $k)
    $g.FillRectangle($blanco, 12 * $k, 6 * $k, 8 * $k, 12 * $k)
    $g.FillEllipse($blanco, 12 * $k, 3 * $k, 8 * $k, 7 * $k)
    $g.FillEllipse($blanco, 12 * $k, 14 * $k, 8 * $k, 7 * $k)
    $g.DrawArc($trazo, 8 * $k, 9 * $k, 16 * $k, 14 * $k, 0, 180)
    $g.DrawLine($trazo, 16 * $k, 23 * $k, 16 * $k, 27 * $k)
    $g.DrawLine($trazo, 12 * $k, 27 * $k, 20 * $k, 27 * $k)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $ms.ToArray()
}

$tamanos = 16, 24, 32, 48, 64, 128, 256
$imagenes = $tamanos | ForEach-Object { , (Dibujar $_) }
$f = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $f
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$tamanos.Count)
$desplazamiento = 6 + 16 * $tamanos.Count
for ($i = 0; $i -lt $tamanos.Count; $i++) {
    $t = $tamanos[$i]; $datos = $imagenes[$i]
    $w.Write([byte]($t % 256)); $w.Write([byte]($t % 256)); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$datos.Length); $w.Write([uint32]$desplazamiento)
    $desplazamiento += $datos.Length
}
foreach ($datos in $imagenes) { $w.Write($datos) }
[System.IO.File]::WriteAllBytes($Salida, $f.ToArray())
"Icono creado: $Salida"
