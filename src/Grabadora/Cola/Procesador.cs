using System.Text.Json;
using Grabadora.Base;
using Grabadora.Drive;
using Grabadora.Transcripcion;

namespace Grabadora.Cola;

/// <summary>
/// Trabaja en segundo plano: coge las grabaciones pendientes, las transcribe, sube el
/// Google Doc y reintenta sola si algo falla (sin internet, Google caído…). Guarda la
/// transcripción en disco antes de subirla para no pagar dos veces si falla Drive.
/// </summary>
public sealed class Procesador : IDisposable
{
    private static readonly int[] EsperaMinutos = [1, 5, 15, 30, 60, 120, 240];
    private const int MaxReintentosAutomaticos = 12;

    private readonly Ajustes _ajustes;
    private readonly DriveCliente _drive;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _despertar = new(0);
    private Task? _bucle;

    /// <summary>Algo ha cambiado en el historial (para refrescar ventanas e icono).</summary>
    public event Action? Cambio;
    /// <summary>Mensaje para el usuario (título, texto, es error).</summary>
    public event Action<string, string, bool>? Aviso;
    /// <summary>Texto de progreso de la grabación en curso de procesar.</summary>
    public event Action<string>? Progreso;

    public Procesador(Ajustes ajustes)
    {
        _ajustes = ajustes;
        _drive = new DriveCliente(ajustes);
    }

    public bool Ocupado { get; private set; }

    public void Iniciar()
    {
        // Lo que se quedó a medias al cerrarse la app vuelve a la cola.
        foreach (var g in BaseDatos.ConEstado(Estado.Transcribiendo, Estado.Subiendo))
        {
            g.Estado = Estado.Pendiente;
            BaseDatos.Guardar(g);
        }
        _bucle = Task.Run(() => BucleAsync(_cts.Token));
    }

    /// <summary>Avisa de que hay trabajo nuevo (para no esperar a la siguiente vuelta).</summary>
    public void Despertar() => _despertar.Release();

    public void Reintentar(string id)
    {
        var g = BaseDatos.Obtener(id);
        if (g is null || g.Estado is Estado.Grabando or Estado.Transcribiendo or Estado.Subiendo) return;
        g.Estado = Estado.Pendiente;
        g.Error = null;
        g.ProximoIntento = null;
        BaseDatos.Guardar(g);
        Cambio?.Invoke();
        Despertar();
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _bucle?.Wait(TimeSpan.FromSeconds(5)); } catch { /* cancelado */ }
    }

    private async Task BucleAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var siguiente = BaseDatos.ConEstado(Estado.Pendiente, Estado.Error)
                    .FirstOrDefault(g => g.Estado == Estado.Pendiente
                        || (g.ProximoIntento is { } p && p <= DateTime.Now));
                if (siguiente is not null)
                {
                    await ProcesarAsync(siguiente, ct);
                    continue;
                }
                Limpiar();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e) { Registro.Error("Fallo inesperado en la cola", e); }

            try { await _despertar.WaitAsync(TimeSpan.FromSeconds(30), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ProcesarAsync(Grabacion g, CancellationToken ct)
    {
        Ocupado = true;
        try
        {
            var rutaTranscripcion = Path.Combine(g.Carpeta, "transcripcion.json");
            Transcripcion.Transcripcion t;

            if (File.Exists(rutaTranscripcion))
                t = JsonSerializer.Deserialize<Transcripcion.Transcripcion>(await File.ReadAllTextAsync(rutaTranscripcion, ct))!;
            else
            {
                var clave = Secretos.ClaveOpenRouter
                    ?? throw new ErrorDefinitivo("Falta la clave de OpenRouter. Añádela en Ajustes.");
                Cambiar(g, Estado.Transcribiendo);
                var transcriptor = new Transcriptor(new OpenRouterProvider(clave, _ajustes.Modelo),
                    _ajustes.Idioma == "auto" ? null : _ajustes.Idioma, _ajustes.NombreVisible);
                t = await transcriptor.TranscribirAsync(g.Carpeta, new Progress<string>(p => Progreso?.Invoke(p)), ct);
                await File.WriteAllTextAsync(rutaTranscripcion, JsonSerializer.Serialize(t), ct);
            }
            g.Modelo = t.Modelo;
            g.Coste = t.Coste;
            g.Idioma = t.Idioma;

            Cambiar(g, Estado.Subiendo);
            Progreso?.Invoke("Subiendo a Drive…");
            var (id, url) = await _drive.SubirDocumentoAsync(Documento.Nombre(g), Documento.Html(g, t), g.Inicio, ct);
            g.DriveId = id;
            g.DriveUrl = url;
            g.Error = null;
            g.ProximoIntento = null;
            Cambiar(g, Estado.Hecho);
            Registro.Info($"Hecho: {Documento.Nombre(g)} ({t.Lineas.Count} frases, {t.Coste:F4} $) → {url}");
            Aviso?.Invoke("Transcripción en Drive", Documento.Nombre(g), false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Cambiar(g, Estado.Pendiente);
            throw;
        }
        catch (Exception e)
        {
            bool definitivo = e is ErrorDefinitivo or InvalidOperationException
                || e is Google.Apis.Auth.OAuth2.Responses.TokenResponseException;
            g.Error = e is Google.Apis.Auth.OAuth2.Responses.TokenResponseException
                ? "Google ha retirado el permiso. Vuelve a conectar Google en Ajustes."
                : e.Message;
            g.Reintentos++;
            g.ProximoIntento = definitivo || g.Reintentos > MaxReintentosAutomaticos
                ? null
                : DateTime.Now.AddMinutes(EsperaMinutos[Math.Min(g.Reintentos - 1, EsperaMinutos.Length - 1)]);
            Cambiar(g, Estado.Error);
            Registro.Error($"Error procesando {g.Id} (intento {g.Reintentos})", e);
            if (definitivo || g.Reintentos == 1)
                Aviso?.Invoke("No se pudo procesar la grabación",
                    g.Error + (g.ProximoIntento is null ? "" : " Se reintentará sola."), true);
        }
        finally
        {
            Ocupado = false;
            Progreso?.Invoke("");
        }
    }

    /// <summary>Si así se ha elegido en Ajustes, borra el audio local de las grabaciones ya subidas hace más de N días.</summary>
    private void Limpiar()
    {
        if (!_ajustes.BorrarAudio) return;
        var limite = DateTime.Now.AddDays(-Math.Max(1, _ajustes.DiasRetencion));
        foreach (var g in BaseDatos.ConEstado(Estado.Hecho).Where(g => !g.AudioBorrado && g.Inicio < limite))
        {
            try
            {
                foreach (var f in Directory.Exists(g.Carpeta) ? Directory.GetFiles(g.Carpeta, "trozo_*.wav") : [])
                    File.Delete(f);
                g.AudioBorrado = true;
                BaseDatos.Guardar(g);
                Registro.Info($"Audio local borrado (más de {_ajustes.DiasRetencion} días): {g.Id}");
            }
            catch (Exception e) { Registro.Error($"No se pudo borrar el audio de {g.Id}", e); }
        }
    }

    private void Cambiar(Grabacion g, string estado)
    {
        g.Estado = estado;
        BaseDatos.Guardar(g);
        Cambio?.Invoke();
    }
}
