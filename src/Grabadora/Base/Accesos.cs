namespace Grabadora.Base;

/// <summary>
/// Iconos para abrir la grabadora: en el escritorio (opcional) y en el menú Inicio (siempre).
/// El instalador ya los crea, pero no siempre sobreviven a las actualizaciones.
/// </summary>
public static class Accesos
{
    private const string Nombre = "Grabadora transcriptora reuniones online.lnk";

    private static string Escritorio => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Nombre);
    private static string MenuInicio => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Nombre);

    public static bool HayEnEscritorio => File.Exists(Escritorio);

    public static void CrearEnEscritorio() => Crear(Escritorio);

    /// <summary>Pone el icono del menú Inicio si falta (solo en la app instalada).</summary>
    public static void AsegurarMenuInicio()
    {
        if (EsInstalada && !File.Exists(MenuInicio)) Crear(MenuInicio);
    }

    /// <summary>La app instalada vive en ...\GrabadoraReuniones\current; las copias de desarrollo no.</summary>
    public static bool EsInstalada => Path.GetFileName(Path.GetDirectoryName(Exe)) == "current";

    private static string Exe => Environment.ProcessPath ?? Application.ExecutablePath;

    private static void Crear(string ruta)
    {
        var tipo = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell no disponible");
        dynamic shell = Activator.CreateInstance(tipo)!;
        dynamic acceso = shell.CreateShortcut(ruta);
        acceso.TargetPath = Exe;
        acceso.WorkingDirectory = Path.GetDirectoryName(Exe);
        acceso.IconLocation = Exe + ",0";
        acceso.Description = "Grabadora transcriptora reuniones online";
        acceso.Save();
        Registro.Info($"Icono creado: {ruta}");
    }
}
