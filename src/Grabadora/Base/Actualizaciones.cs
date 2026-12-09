using Velopack;
using Velopack.Sources;

namespace Grabadora.Base;

/// <summary>
/// Actualizaciones automáticas desde las versiones publicadas en GitHub. La versión nueva
/// se descarga en segundo plano y se instala al cerrar la app (o al volver a abrirla).
/// Nunca se instala a mitad de una grabación.
/// </summary>
public sealed class Actualizaciones
{
    public const string Repositorio = "https://github.com/jacobcovadlo/grabadora-transcriptora-reuniones-online";
    public const string Web = "https://jacobcovadlo.github.io/grabadora-transcriptora-reuniones-online/";

    private readonly UpdateManager _gestor = new(new GithubSource(Repositorio, null, false));
    private UpdateInfo? _descargada;

    /// <summary>Falso cuando se ejecuta sin instalar (desde el código o una carpeta suelta).</summary>
    public bool Instalada => _gestor.IsInstalled;

    public string Version => _gestor.CurrentVersion?.ToString() ?? "desarrollo";

    /// <summary>Si quedó una versión descargada de la última vez, la instala y reabre la app.</summary>
    public static void AplicarPendiente()
    {
        try
        {
            var gestor = new UpdateManager(new GithubSource(Repositorio, null, false));
            if (gestor.IsInstalled && gestor.UpdatePendingRestart is { } pendiente)
                gestor.ApplyUpdatesAndRestart(pendiente);
        }
        catch (Exception e) { Registro.Error("No se pudo aplicar la actualización pendiente", e); }
    }

    /// <summary>Busca y descarga una versión nueva. Devuelve su número, o null si no hay.</summary>
    public async Task<string?> BuscarAsync()
    {
        if (!Instalada || _descargada is not null) return null;
        try
        {
            var info = await _gestor.CheckForUpdatesAsync();
            if (info is null) return null;
            await _gestor.DownloadUpdatesAsync(info);
            _descargada = info;
            Registro.Info($"Actualización {info.TargetFullRelease.Version} descargada");
            return info.TargetFullRelease.Version.ToString();
        }
        catch (Exception e)
        {
            Registro.Error("No se pudo buscar actualizaciones", e);
            return null;
        }
    }

    /// <summary>Al salir: deja preparada la instalación para cuando la app se haya cerrado.</summary>
    public void AplicarAlSalir()
    {
        if (_descargada is null) return;
        try { _gestor.WaitExitThenApplyUpdates(_descargada.TargetFullRelease, silent: true, restart: false); }
        catch (Exception e) { Registro.Error("No se pudo preparar la actualización", e); }
    }

    /// <summary>Instala ya y vuelve a abrir la app (solo cuando no se está grabando).</summary>
    public void AplicarAhora()
    {
        if (_descargada is not null) _gestor.ApplyUpdatesAndRestart(_descargada.TargetFullRelease);
    }

    public bool HayDescargada => _descargada is not null;
}
