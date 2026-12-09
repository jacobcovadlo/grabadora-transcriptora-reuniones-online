using System.Text;
using System.Text.Json;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Drive.v3;
using Google.Apis.Services;
using Google.Apis.Util.Store;
using Grabadora.Base;
using DriveFile = Google.Apis.Drive.v3.Data.File;

namespace Grabadora.Drive;

/// <summary>
/// Sube las transcripciones a Google Drive como Google Docs. Usa el ámbito mínimo
/// (drive.file): la app solo ve y toca los archivos y carpetas que ha creado ella.
/// </summary>
public sealed class DriveCliente
{
    private const string Usuario = "usuario";
    private const string UsuarioAntiguo = "jacob"; // clave de las primeras versiones
    /// <summary>Cliente OAuth de la app, metido en el .exe al compilar (no va en el repositorio).</summary>
    private const string RecursoCliente = "google_client.json";
    private const string TipoDoc = "application/vnd.google-apps.document";
    private const string TipoCarpeta = "application/vnd.google-apps.folder";
    /// <summary>Permiso opcional para leer el calendario y proponer el título de la reunión.</summary>
    public static readonly string AmbitoCalendario = Google.Apis.Calendar.v3.CalendarService.Scope.CalendarEventsReadonly;

    private readonly Ajustes _ajustes;
    private DriveService? _servicio;
    private UserCredential? _credencial;

    public DriveCliente(Ajustes ajustes) => _ajustes = ajustes;

    /// <summary>
    /// Hay cliente si viene dentro de la app o si alguien ha puesto el suyo propio
    /// en %APPDATA%\Grabadora\client_secret.json (opción avanzada, tiene prioridad).
    /// </summary>
    public static bool TieneCliente => File.Exists(Rutas.ClienteGoogle) ||
        typeof(DriveCliente).Assembly.GetManifestResourceInfo(RecursoCliente) is not null;
    public static bool EstaConectado => File.Exists(Rutas.TokenGoogle);
    /// <summary>Si el permiso guardado incluye leer el calendario.</summary>
    public static bool TieneCalendario => EstaConectado && AlmacenTokenCifrado.Contiene(AmbitoCalendario);

    private static Stream? AbrirClienteIncluido() =>
        typeof(DriveCliente).Assembly.GetManifestResourceStream(RecursoCliente);

    /// <summary>Correo de la cuenta conectada, para enseñarlo en el asistente y en ajustes.</summary>
    public async Task<string?> CorreoAsync(CancellationToken ct)
    {
        var servicio = await ConectarAsync(ct);
        var about = servicio.About.Get();
        about.Fields = "user(emailAddress)";
        return (await about.ExecuteAsync(ct)).User?.EmailAddress;
    }

    /// <summary>Reuniones de Google Calendar cercanas a este momento (vacío si no hay permiso o falla).</summary>
    public async Task<List<Reunion>> ReunionesCercanasAsync(CancellationToken ct)
    {
        // Nunca se abre el navegador desde aquí: solo con un permiso ya guardado.
        if (!_ajustes.UsarCalendario || !TieneCalendario) return [];
        try
        {
            await ConectarAsync(ct);
            return await Calendario.CercanasAsync(_credencial!, DateTime.Now, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Registro.Error("No se pudo leer el calendario", e);
            return [];
        }
    }

    /// <summary>
    /// Abre el navegador para autorizar (solo la primera vez) y devuelve el servicio.
    /// Con <paramref name="pedirDeNuevo"/> se vuelve a pedir el permiso aunque ya haya uno
    /// (para cambiar de cuenta o añadir el calendario); el anterior se conserva si se cancela.
    /// </summary>
    public async Task<DriveService> ConectarAsync(CancellationToken ct, bool pedirDeNuevo = false)
    {
        if (_servicio is not null && !pedirDeNuevo) return _servicio;

        GoogleClientSecrets secretos;
        await using (var f = File.Exists(Rutas.ClienteGoogle) ? File.OpenRead(Rutas.ClienteGoogle) : AbrirClienteIncluido()
                     ?? throw new InvalidOperationException("Esta copia de la app no trae la conexión con Google. Descarga la versión oficial."))
            secretos = await GoogleClientSecrets.FromStreamAsync(f, ct);

        string[] ambitos = _ajustes.UsarCalendario
            ? [DriveService.Scope.DriveFile, AmbitoCalendario]
            : [DriveService.Scope.DriveFile];
        var flujo = new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = secretos.Secrets,
            Scopes = ambitos,
            DataStore = new AlmacenTokenCifrado(ignorarGuardado: pedirDeNuevo),
            // Al volver a pedirlo: elegir cuenta y que Google entregue un permiso nuevo completo.
            Prompt = pedirDeNuevo ? "select_account consent" : null,
        });
        _credencial = await new AuthorizationCodeInstalledApp(flujo, new LocalServerCodeReceiver())
            .AuthorizeAsync(Usuario, ct);

        _servicio = new DriveService(new BaseClientService.Initializer
        {
            HttpClientInitializer = _credencial,
            ApplicationName = "Grabadora de reuniones",
        });
        return _servicio;
    }

    public static async Task DesconectarAsync() => await new AlmacenTokenCifrado().ClearAsync();

    /// <summary>Crea el Google Doc en Reuniones/AAAA/MM y devuelve (id, enlace).</summary>
    public async Task<(string Id, string Url)> SubirDocumentoAsync(string nombre, string html, DateTime fecha, CancellationToken ct)
    {
        var servicio = await ConectarAsync(ct);
        var carpeta = await AsegurarCarpetaAsync(servicio,
            [_ajustes.CarpetaDrive, fecha.ToString("yyyy"), fecha.ToString("MM")], ct);

        var metadatos = new DriveFile { Name = nombre, MimeType = TipoDoc, Parents = [carpeta] };
        using var contenido = new MemoryStream(Encoding.UTF8.GetBytes(html));
        var subida = servicio.Files.Create(metadatos, contenido, "text/html");
        subida.Fields = "id, webViewLink";
        var progreso = await subida.UploadAsync(ct);
        if (progreso.Exception is not null) throw progreso.Exception;
        var doc = subida.ResponseBody;
        return (doc.Id, doc.WebViewLink);
    }

    private async Task<string> AsegurarCarpetaAsync(DriveService servicio, string[] partes, CancellationToken ct)
    {
        string? padre = null;
        for (int i = 0; i < partes.Length; i++)
        {
            var clave = string.Join('/', partes[..(i + 1)]);
            if (_ajustes.CarpetasDrive.TryGetValue(clave, out var id) && await ExisteAsync(servicio, id, ct))
            {
                padre = id;
                continue;
            }
            padre = await BuscarOCrearAsync(servicio, partes[i], padre, ct);
            _ajustes.CarpetasDrive[clave] = padre;
            _ajustes.Guardar();
        }
        return padre!;
    }

    private static async Task<bool> ExisteAsync(DriveService servicio, string id, CancellationToken ct)
    {
        try
        {
            var get = servicio.Files.Get(id);
            get.Fields = "id, trashed";
            var f = await get.ExecuteAsync(ct);
            return f.Trashed != true;
        }
        catch (Google.GoogleApiException) { return false; }
    }

    private static async Task<string> BuscarOCrearAsync(DriveService servicio, string nombre, string? padre, CancellationToken ct)
    {
        var lista = servicio.Files.List();
        var nombreEscapado = nombre.Replace("\\", "\\\\").Replace("'", "\\'");
        lista.Q = $"mimeType = '{TipoCarpeta}' and name = '{nombreEscapado}' and trashed = false and '{padre ?? "root"}' in parents";
        lista.Fields = "files(id)";
        var encontrados = await lista.ExecuteAsync(ct);
        if (encontrados.Files.Count > 0) return encontrados.Files[0].Id;

        var crear = servicio.Files.Create(new DriveFile
        {
            Name = nombre,
            MimeType = TipoCarpeta,
            Parents = padre is null ? null : [padre],
        });
        crear.Fields = "id";
        var carpeta = await crear.ExecuteAsync(ct);
        Registro.Info($"Drive: carpeta «{nombre}» creada");
        return carpeta.Id;
    }

    /// <summary>Guarda el token de Google cifrado con DPAPI en vez de en texto plano.</summary>
    /// <param name="ignorarGuardado">Hace como si no hubiera permiso guardado, para volver a pedirlo.</param>
    private sealed class AlmacenTokenCifrado(bool ignorarGuardado = false) : IDataStore
    {
        private static readonly SemaphoreSlim Cerrojo = new(1, 1);

        public static bool Contiene(string ambito) => Leer().Values.Any(v => v.Contains(ambito));

        public async Task StoreAsync<T>(string key, T value) => await Cambiar(d => d[key] = JsonSerializer.Serialize(value));
        public async Task DeleteAsync<T>(string key) => await Cambiar(d => d.Remove(key));

        public Task<T> GetAsync<T>(string key)
        {
            if (ignorarGuardado) return Task.FromResult(default(T)!);
            var d = Leer();
            // Las primeras versiones guardaban el permiso con otro nombre de usuario.
            if (!d.TryGetValue(key, out var json) && key.EndsWith(Usuario))
                d.TryGetValue(key[..^Usuario.Length] + UsuarioAntiguo, out json);
            return Task.FromResult(json is not null ? JsonSerializer.Deserialize<T>(json)! : default!);
        }

        public Task ClearAsync()
        {
            if (File.Exists(Rutas.TokenGoogle)) File.Delete(Rutas.TokenGoogle);
            return Task.CompletedTask;
        }

        private static Dictionary<string, string> Leer() =>
            Secretos.Leer(Rutas.TokenGoogle) is { } json
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new()
                : new();

        private static async Task Cambiar(Action<Dictionary<string, string>> cambio)
        {
            await Cerrojo.WaitAsync();
            try
            {
                var d = Leer();
                cambio(d);
                Secretos.Guardar(Rutas.TokenGoogle, JsonSerializer.Serialize(d));
            }
            finally { Cerrojo.Release(); }
        }
    }
}
