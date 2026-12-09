# Crea el instalador (Setup.exe) y, con -Subir, publica la versión en GitHub.
#
#   .\tools\publicar.ps1 -Version 1.0.1            → solo crea Releases\ (para probar)
#   .\tools\publicar.ps1 -Version 1.0.1 -Subir     → además la publica; las apps instaladas se actualizan solas
#
# Requisitos: .NET 10 SDK, `dotnet tool install -g vpk`, privado\google_client.json
# y, para -Subir, `gh` con sesión en una cuenta que pueda publicar en el repositorio.
param(
    [Parameter(Mandatory)][string]$Version,
    [switch]$Subir
)
$ErrorActionPreference = 'Stop'
$raiz = Split-Path $PSScriptRoot -Parent
$repo = 'https://github.com/jacobcovadlo/grabadora-transcriptora-reuniones-online'
$publicado = Join-Path $raiz 'dist\publicado'
$releases = Join-Path $raiz 'Releases'

if (-not (Test-Path (Join-Path $raiz 'privado\google_client.json'))) {
    throw 'Falta privado\google_client.json (cliente OAuth de Google). Sin él la app no podría conectar con Drive.'
}

# 1. Compilar la app con todo incluido (no hace falta tener .NET instalado en el PC de destino).
Remove-Item $publicado -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish (Join-Path $raiz 'src\Grabadora') -c Release -r win-x64 --self-contained true `
    -p:Version=$Version -o $publicado -v q -nologo
if ($LASTEXITCODE) { throw 'Falló la compilación' }

# 2. Traer las versiones ya publicadas, para que el instalador genere actualizaciones pequeñas (deltas).
if ($Subir) {
    vpk download github --repoUrl $repo -o $releases 2>$null
}

# 3. Empaquetar: Setup.exe + paquetes de actualización.
vpk pack --packId GrabadoraReuniones --packVersion $Version --packDir $publicado `
    --mainExe Grabadora.exe --packTitle 'Grabadora transcriptora reuniones online' `
    --packAuthors 'Jacob Covadlo' --icon (Join-Path $raiz 'src\Grabadora\icono.ico') `
    --shortcuts 'Desktop,StartMenuRoot' -o $releases
if ($LASTEXITCODE) { throw 'Falló el empaquetado' }

# 4. Publicar en GitHub Releases.
if ($Subir) {
    vpk upload github --repoUrl $repo -o $releases --publish --releaseName "Versión $Version" --tag "v$Version" `
        --token (gh auth token --user jacobcovadlo)
    if ($LASTEXITCODE) { throw 'Falló la subida a GitHub' }
    "Publicada la versión $Version en $repo/releases"
} else {
    "Instalador listo en $releases"
}
