namespace Grabadora.Base;

/// <summary>Registro sencillo en %LOCALAPPDATA%\Grabadora\grabadora.log.</summary>
public static class Registro
{
    private static readonly object Cerrojo = new();

    public static void Info(string mensaje) => Escribir("INFO ", mensaje);

    public static void Error(string mensaje, Exception? e = null) =>
        Escribir("ERROR", e is null ? mensaje : $"{mensaje}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");

    private static void Escribir(string nivel, string mensaje)
    {
        var linea = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {nivel} {mensaje}{Environment.NewLine}";
        lock (Cerrojo)
        {
            try
            {
                // Rota el fichero al pasar de 5 MB.
                var info = new FileInfo(Rutas.Log);
                if (info.Exists && info.Length > 5_000_000)
                    File.Move(Rutas.Log, Rutas.Log + ".1", overwrite: true);
                File.AppendAllText(Rutas.Log, linea);
            }
            catch { /* el registro nunca debe tumbar la app */ }
        }
        if (Environment.UserInteractive) Console.Write(linea);
    }
}
