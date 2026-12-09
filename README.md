# Grabadora transcriptora reuniones online

App para Windows que graba tus reuniones online (Teams, Zoom, Meet o cualquier llamada) desde el ordenador, las transcribe con [OpenRouter](https://openrouter.ai) y guarda cada una como un Google Doc en tu Drive, en `Reuniones/AAAA/MM/`.

**Descarga e instrucciones:** https://jacobcovadlo.github.io/grabadora-transcriptora-reuniones-online/

- **Canal izquierdo = tu micrófono → tu nombre.** **Canal derecho = sonido del PC → «Otros».**
- Cada persona usa su propia cuenta de OpenRouter (unos 0,05 $ por hora de reunión con Whisper large-v3) y su propio Google Drive (Gmail o de empresa).
- Sin servidor: todo pasa en el ordenador de cada persona. [Política de privacidad](https://jacobcovadlo.github.io/grabadora-transcriptora-reuniones-online/privacidad.html).

## Usarla

1. Descarga `GrabadoraReuniones-win-Setup.exe` desde la [última versión](https://github.com/jacobcovadlo/grabadora-transcriptora-reuniones-online/releases/latest) y ábrelo. Si Windows avisa con «Windows protegió su PC», pulsa **Más información → Ejecutar de todas formas** (la app aún no tiene firma digital).
2. Se abre el **asistente de configuración**: tu nombre, tu clave de OpenRouter (te lleva a crearla y la comprueba), conectar con Google y elegir micrófono.
3. Para grabar: `Ctrl+Alt+R` o clic en el micrófono junto al reloj, al empezar y al terminar.

| Icono | Significa |
|---|---|
| Gris | En reposo |
| Rojo | Grabando |
| Azul | Transcribiendo o subiendo a Drive |

- **Clic derecho → Historial:** últimas grabaciones, estado, enlace al Doc y *Reintentar* si algo falló.
- **Clic derecho → Ajustes / Asistente de configuración:** cambiar nombre, micrófono, modelo, idioma, atajo, clave y cuenta de Google.
- Si la app o el PC se caen a mitad, al volver a abrirla ofrece recuperar la grabación (se guarda en disco cada segundo). Sin internet, se queda en cola y lo reintenta sola.
- Se actualiza sola desde GitHub Releases.

## Dónde guarda las cosas

| Qué | Dónde |
|---|---|
| Programa | `%LOCALAPPDATA%\GrabadoraReuniones\` |
| Audio (WAV por trozos de 5 min) y transcripción | `%LOCALAPPDATA%\Grabadora\grabaciones\<fecha>\` |
| Historial y registro de errores | `%LOCALAPPDATA%\Grabadora\` |
| Ajustes y secretos (cifrados con DPAPI, solo tu usuario de Windows los lee) | `%APPDATA%\Grabadora\` |

El audio local no se borra nunca, salvo que en Ajustes se active «Borrar el audio del ordenador a los N días» (y solo si ya está en Drive).

## Para desarrollar

- .NET 10 (WinForms) + NAudio 3 + SQLite + Google.Apis.Drive.v3 + Velopack. Código en `src\Grabadora\`.
- Compilar: `dotnet build src\Grabadora`.
- **Cliente OAuth de Google:** la app lleva dentro el cliente de escritorio del proyecto de Google Cloud `grabadora-reuniones`. El JSON está en `privado\google_client.json`, **fuera de git**, y se incrusta al compilar. Sin él la app compila pero no puede conectar con Google. (Opción avanzada: un `client_secret.json` propio en `%APPDATA%\Grabadora\` tiene prioridad.)
- **Publicar una versión** (instalador + actualización automática para quien ya la tiene):

  ```powershell
  dotnet tool install -g vpk   # una vez
  .\tools\publicar.ps1 -Version 1.0.1 -Subir
  ```

  Sin `-Subir` solo crea el instalador en `Releases\` para probarlo. Con `-Subir` necesita `gh` con sesión en una cuenta que pueda publicar en `jacobcovadlo/grabadora-transcriptora-reuniones-online`.
- La web (`docs/`) se publica con GitHub Pages desde la rama `main`, carpeta `/docs`.
- Modos de prueba sin interfaz: `Grabadora.exe --prueba-grabar 20 <carpeta>`, `--prueba-transcribir <carpeta>`, `--prueba-documento <carpeta> "título"`, `--prueba-ventanas <carpeta>` (guarda capturas de todas las ventanas, asistente incluido).

### Elegir otro modelo de transcripción

```powershell
python -m venv .venv; .\.venv\Scripts\pip install -r tools\requirements.txt
.\.venv\Scripts\python.exe tools\comparar_transcripcion.py "<ruta>\trozo_0001.wav" --estereo
```

Prueba `openai/whisper-large-v3`, `openai/whisper-large-v3-turbo`, `elevenlabs/scribe-v2` y `nvidia/nemotron-3.5-transcribe`, con resultados en `pruebas\`. Cohere y Grok no tienen proveedores sin retención de datos, así que no funcionan con esta app.

Pendiente: título automático desde Google Calendar, versión para Mac y móvil.
