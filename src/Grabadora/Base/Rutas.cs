namespace Grabadora.Base;

/// <summary>Dónde guarda la app sus cosas. Nada de esto va dentro del proyecto.</summary>
public static class Rutas
{
    /// <summary>Ajustes y secretos (se sincroniza con el perfil de Windows).</summary>
    public static string Config { get; } = Crear(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Grabadora");

    /// <summary>Audio, base de datos y registros (solo en este PC).</summary>
    public static string Datos { get; } = Crear(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grabadora");

    public static string Grabaciones { get; } = Crear(Datos, "grabaciones");
    public static string BaseDatos => Path.Combine(Datos, "grabadora.db");
    public static string Log => Path.Combine(Datos, "grabadora.log");
    public static string Ajustes => Path.Combine(Config, "ajustes.json");
    public static string ClienteGoogle => Path.Combine(Config, "client_secret.json");
    public static string TokenGoogle => Path.Combine(Config, "google.token");
    public static string ClaveOpenRouter => Path.Combine(Config, "openrouter.key");

    private static string Crear(params string[] partes)
    {
        var ruta = Path.Combine(partes);
        Directory.CreateDirectory(ruta);
        return ruta;
    }
}
