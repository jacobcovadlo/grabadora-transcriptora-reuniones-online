using System.Text.Json;

namespace Grabadora.Base;

public sealed class Ajustes
{
    /// <summary>Cómo aparece en las transcripciones la persona que usa el PC (canal del micrófono).</summary>
    public string MiNombre { get; set; } = "";
    /// <summary>Si ya se pasó por el asistente de configuración inicial.</summary>
    public bool AsistenteHecho { get; set; } = false;

    public string NombreVisible => string.IsNullOrWhiteSpace(MiNombre) ? "Yo" : MiNombre.Trim();

    /// <summary>Id del micrófono; vacío = el predeterminado de Windows.</summary>
    public string MicrofonoId { get; set; } = "";
    public string Modelo { get; set; } = "openai/whisper-large-v3";
    /// <summary>"es", "en" o "auto".</summary>
    public string Idioma { get; set; } = "es";
    public string Atajo { get; set; } = "Ctrl+Alt+R";
    public bool AvisoConsentimiento { get; set; } = true;
    public bool PedirTitulo { get; set; } = true;
    /// <summary>Proponer el título con las reuniones de Google Calendar (permiso opcional).</summary>
    public bool UsarCalendario { get; set; } = true;
    /// <summary>Borrar el audio del ordenador pasados <see cref="DiasRetencion"/> días. Por defecto no se borra nunca.</summary>
    public bool BorrarAudio { get; set; } = false;
    public int DiasRetencion { get; set; } = 30;
    public string CarpetaDrive { get; set; } = "Reuniones";
    /// <summary>Preparado para más adelante: resumen con la API de Claude.</summary>
    public bool EnableSummary { get; set; } = false;

    /// <summary>Ids de carpetas de Drive ya creadas ("Reuniones/2026/12" → id).</summary>
    public Dictionary<string, string> CarpetasDrive { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly object Cerrojo = new();

    public static Ajustes Cargar()
    {
        try
        {
            if (File.Exists(Rutas.Ajustes))
                return JsonSerializer.Deserialize<Ajustes>(File.ReadAllText(Rutas.Ajustes)) ?? new Ajustes();
        }
        catch (Exception e)
        {
            Registro.Error("No se pudieron leer los ajustes; se usan los de por defecto", e);
        }
        return new Ajustes();
    }

    public void Guardar()
    {
        lock (Cerrojo)
        {
            var tmp = Rutas.Ajustes + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, Rutas.Ajustes, overwrite: true);
        }
    }
}
