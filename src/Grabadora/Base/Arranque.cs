using Microsoft.Win32;

namespace Grabadora.Base;

/// <summary>Arrancar la app al iniciar sesión en Windows (clave Run del usuario).</summary>
public static class Arranque
{
    private const string Clave = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Nombre = "GrabadoraReuniones";

    /// <summary>Con este argumento la app arranca sin abrir ventanas (solo el icono del reloj).</summary>
    public const string ArgumentoInicio = "--inicio";

    public static bool Activado => Registry.CurrentUser.OpenSubKey(Clave)?.GetValue(Nombre) is not null;

    /// <summary>Rehace la entrada si existe pero es de una versión antigua (sin --inicio o en otra ruta).</summary>
    public static void Reparar()
    {
        if (Activado && Registry.CurrentUser.OpenSubKey(Clave)?.GetValue(Nombre) as string != Comando) Cambiar(true);
    }

    private static string Comando => $"\"{Environment.ProcessPath ?? Application.ExecutablePath}\" {ArgumentoInicio}";

    public static void Cambiar(bool activar)
    {
        using var run = Registry.CurrentUser.CreateSubKey(Clave);
        if (activar) run.SetValue(Nombre, Comando);
        else run.DeleteValue(Nombre, false);
    }
}
