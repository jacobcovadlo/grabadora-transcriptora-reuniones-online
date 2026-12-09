using Grabadora.Base;
using Grabadora.Captura;

namespace Grabadora;

internal static class Program
{
    private static List<Drive.Reunion> EjemploReuniones()
    {
        var h = DateTime.Today.AddHours(DateTime.Now.Hour);
        return
        [
            new("Comité de inversión — Calle Mayor 12", h, h.AddHours(1), true),
            new("Llamada con Jaime (Savills)", h.AddHours(1), h.AddHours(1.5), false),
            new("Revisión semanal de equipo", h.AddHours(-1), h.AddMinutes(-15), false),
        ];
    }

    /// <summary>Señal con la que una segunda copia pide a la primera que muestre su ventana.</summary>
    public const string SenalMostrar = @"Local\GrabadoraReuniones.Mostrar";

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int proceso);

    [STAThread]
    private static int Main(string[] args)
    {
        // Velopack: atiende la instalación/desinstalación/actualización y sale si era eso.
        Velopack.VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ => { try { Arranque.Cambiar(false); } catch { } })
            .Run();

        // Modos de prueba por línea de comandos (sin interfaz).
        if (args.Length >= 1 && args[0] == "--prueba-grabar")
            return PruebaGrabar(args.Length > 1 ? int.Parse(args[1]) : 10, args.Length > 2 ? args[2] : null);

        if (args.Length >= 1 && args[0] == "--conectar-google")
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            new Drive.DriveCliente(Ajustes.Cargar()).ConectarAsync(cts.Token, pedirDeNuevo: true).GetAwaiter().GetResult();
            Console.WriteLine("Google conectado.");
            return 0;
        }

        if (args.Length >= 2 && args[0] == "--prueba-ventanas")
        {
            ApplicationConfiguration.Initialize();
            Cola.BaseDatos.Inicializar();
            using var p = new Cola.Procesador(Ajustes.Cargar());
            Form[] ventanas = [new Interfaz.VentanaAjustes(Ajustes.Cargar()), new Interfaz.VentanaHistorial(p),
                new Interfaz.VentanaTitulo(true, Task.FromResult(EjemploReuniones()))];
            foreach (var v in ventanas) Capturar(v, args[1], v.GetType().Name);

            // El asistente, página a página (los botones Siguiente se pulsan por código).
            var asistente = new Interfaz.VentanaAsistente(new Ajustes { MiNombre = "Ana" });
            for (int i = 0; i < 4; i++)
                Capturar(asistente, args[1], $"Asistente{i + 1}", cerrar: false, pagina: i);
            asistente.Close();
            return 0;
        }

        if (args.Length >= 1 && args[0] == "--prueba-calendario")
        {
            var reuniones = new Drive.DriveCliente(Ajustes.Cargar()).ReunionesCercanasAsync(CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine($"Calendario conectado: {Drive.DriveCliente.TieneCalendario}. Reuniones cercanas: {reuniones.Count}");
            foreach (var r in reuniones) Console.WriteLine($"  {(r.Probable ? "*" : " ")} {r}");
            return 0;
        }

        if (args.Length >= 2 && args[0] == "--prueba-documento")
            return PruebaDocumento(args[1], args.Length > 2 ? args[2] : null);

        if (args.Length >= 2 && args[0] == "--prueba-transcribir")
            return PruebaTranscribir(args[1]).GetAwaiter().GetResult();

        // Una sola instancia: dos grabadoras a la vez pelearían por el atajo y la cola.
        using var mutex = new Mutex(true, @"Local\GrabadoraReuniones", out bool primera);
        if (!primera)
        {
            // Ya está abierta: se le pide que enseñe su ventana principal y esta copia termina.
            AllowSetForegroundWindow(-1 /* ASFW_ANY */);
            try
            {
                using var senal = EventWaitHandle.OpenExisting(SenalMostrar);
                senal.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                MessageBox.Show("La grabadora ya está abierta: búscala junto al reloj.", "Grabadora",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return 0;
        }

        // Al arrancar con Windows (--inicio) se queda callada junto al reloj; abierta a mano, enseña la ventana.
        bool mostrarVentana = !args.Contains(Arranque.ArgumentoInicio);

        Actualizaciones.AplicarPendiente();
        try { Accesos.AsegurarMenuInicio(); } catch (Exception e) { Registro.Error("No se pudo crear el icono del menú Inicio", e); }
        try { Arranque.Reparar(); } catch (Exception e) { Registro.Error("No se pudo revisar el arranque con Windows", e); }
        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => Registro.Error("Error no controlado en la interfaz", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Registro.Error("Error no controlado", e.ExceptionObject as Exception);
        Application.Run(new Interfaz.AppBandeja(mostrarVentana));
        return 0;
    }

    private static void Capturar(Form v, string carpeta, string nombre, bool cerrar = true, int pagina = -1)
    {
        v.Show();
        if (pagina >= 0 && v is Interfaz.VentanaAsistente a) a.IrA(pagina);
        Application.DoEvents();
        using var bmp = new Bitmap(v.Width, v.Height);
        v.DrawToBitmap(bmp, new Rectangle(0, 0, v.Width, v.Height));
        bmp.Save(Path.Combine(carpeta, nombre + ".png"));
        if (cerrar) v.Close();
    }

    /// <summary>Mete la carpeta en la cola como una grabación terminada, la procesa y guarda el HTML del Doc.</summary>
    private static int PruebaDocumento(string carpeta, string? titulo)
    {
        Cola.BaseDatos.Inicializar();
        var g = new Cola.Grabacion
        {
            Id = "prueba_" + DateTime.Now.ToString("HHmmss"), Titulo = titulo ?? "", Carpeta = carpeta,
            Inicio = Directory.GetCreationTime(carpeta), DuracionS = Transcripcion.Audio.Duracion(carpeta),
            Estado = Cola.Estado.Pendiente,
        };
        g.Fin = g.Inicio.AddSeconds(g.DuracionS);
        Cola.BaseDatos.Guardar(g);

        using var p = new Cola.Procesador(Ajustes.Cargar());
        p.Progreso += m => { if (m.Length > 0) Console.WriteLine(m); };
        p.Aviso += (t, m, _) => Console.WriteLine($"AVISO: {t} — {m}");
        p.Iniciar();
        while (Cola.BaseDatos.Obtener(g.Id) is { Estado: not (Cola.Estado.Hecho or Cola.Estado.Error) }) Thread.Sleep(500);

        var final = Cola.BaseDatos.Obtener(g.Id)!;
        Console.WriteLine($"Estado final: {final.Estado} · {final.Error ?? final.DriveUrl}");
        var json = Path.Combine(carpeta, "transcripcion.json");
        if (File.Exists(json))
        {
            var t = System.Text.Json.JsonSerializer.Deserialize<Transcripcion.Transcripcion>(File.ReadAllText(json))!;
            var html = Path.Combine(carpeta, "documento.html");
            File.WriteAllText(html, Drive.Documento.Html(final, t));
            Console.WriteLine($"Nombre del Doc: {Drive.Documento.Nombre(final)}\nHTML: {html}");
        }
        return 0;
    }

    private static async Task<int> PruebaTranscribir(string carpeta)
    {
        var ajustes = Ajustes.Cargar();
        var clave = Secretos.ClaveOpenRouter ?? throw new InvalidOperationException("Falta la clave de OpenRouter");
        var t = new Transcripcion.Transcriptor(new Transcripcion.OpenRouterProvider(clave, ajustes.Modelo),
            ajustes.Idioma == "auto" ? null : ajustes.Idioma, ajustes.NombreVisible);
        var r = await t.TranscribirAsync(carpeta, new Progress<string>(Console.WriteLine), CancellationToken.None);
        foreach (var l in r.Lineas)
            Console.WriteLine($"[{TimeSpan.FromSeconds(l.Inicio):mm\\:ss}] {l.Hablante}: {l.Texto}");
        Console.WriteLine($"Coste: {r.Coste:F5} $ · modelo {r.Modelo} · idioma {r.Idioma}");
        return 0;
    }

    private static int PruebaGrabar(int segundos, string? carpeta)
    {
        carpeta ??= Path.Combine(Rutas.Grabaciones, "prueba_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        using var g = new Grabador(carpeta, Ajustes.Cargar().MicrofonoId);
        g.Silencio += m => Console.WriteLine("AVISO: " + m);
        g.Iniciar();
        Console.WriteLine($"Grabando {segundos} s… micro=«{g.DispositivoMicro}» sistema=«{g.DispositivoSistema}»");
        Thread.Sleep(segundos * 1000);
        g.Detener();
        Console.WriteLine($"Hecho: {g.Duracion.TotalSeconds:F1} s en {carpeta}");
        return 0;
    }
}
