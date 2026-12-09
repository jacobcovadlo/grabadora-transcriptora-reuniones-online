using Microsoft.Win32;

namespace Grabadora.Base;

/// <summary>Arrancar la app al iniciar sesión en Windows (clave Run del usuario).</summary>
public static class Arranque
{
    private const string Clave = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Nombre = "GrabadoraReuniones";

    public static bool Activado => Registry.CurrentUser.OpenSubKey(Clave)?.GetValue(Nombre) is not null;

    public static void Cambiar(bool activar)
    {
        using var run = Registry.CurrentUser.CreateSubKey(Clave);
        if (activar) run.SetValue(Nombre, $"\"{Environment.ProcessPath ?? Application.ExecutablePath}\"");
        else run.DeleteValue(Nombre, false);
    }
}
