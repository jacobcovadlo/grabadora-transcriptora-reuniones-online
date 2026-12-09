using System.Security.Cryptography;
using System.Text;

namespace Grabadora.Base;

/// <summary>Guarda secretos cifrados con DPAPI: solo tu usuario de Windows puede leerlos.</summary>
public static class Secretos
{
    private static readonly byte[] Entropia = Encoding.UTF8.GetBytes("Grabadora.Reuniones.v1");

    public static void Guardar(string ruta, string valor)
    {
        var cifrado = ProtectedData.Protect(Encoding.UTF8.GetBytes(valor), Entropia, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(ruta, cifrado);
    }

    public static string? Leer(string ruta)
    {
        if (!File.Exists(ruta)) return null;
        try
        {
            var plano = ProtectedData.Unprotect(File.ReadAllBytes(ruta), Entropia, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plano);
        }
        catch (CryptographicException e)
        {
            Registro.Error($"No se pudo descifrar {Path.GetFileName(ruta)}", e);
            return null;
        }
    }

    /// <summary>La clave de OpenRouter: la guardada en la app o, si no hay, la variable de entorno.</summary>
    public static string? ClaveOpenRouter =>
        Leer(Rutas.ClaveOpenRouter) is { Length: > 0 } guardada
            ? guardada
            : Environment.GetEnvironmentVariable("OPENROUTER_API_KEY", EnvironmentVariableTarget.User)
              ?? Environment.GetEnvironmentVariable("OPENROUTER_API_KEY");
}
