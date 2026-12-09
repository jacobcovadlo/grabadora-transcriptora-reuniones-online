using System.Diagnostics;
using Grabadora.Base;
using Grabadora.Captura;
using Grabadora.Drive;
using Grabadora.Transcripcion;

namespace Grabadora.Interfaz;

/// <summary>
/// Asistente de la primera vez: nombre, clave de OpenRouter, conexión con Google Drive y
/// micrófono. Pensado para que cualquiera lo complete solo, sin ayuda.
/// </summary>
public sealed class VentanaAsistente : Form
{
    private const int Ancho = 520;
    private static readonly Color Azul = Color.FromArgb(37, 99, 235);
    private static readonly Color Verde = Color.FromArgb(22, 128, 61);
    private static readonly Color Rojo = Color.FromArgb(185, 28, 28);

    private readonly Ajustes _ajustes;
    private readonly Label _paso = new() { AutoSize = true, ForeColor = Color.DimGray };
    private readonly Label _titulo = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 14) };
    private readonly Panel _contenido = new() { Width = Ancho, Height = 330 };
    private readonly Button _atras = new() { Text = "Atrás", AutoSize = true, MinimumSize = new Size(90, 30) };
    private readonly Button _siguiente = new() { Text = "Siguiente", AutoSize = true, MinimumSize = new Size(110, 30) };
    private readonly List<(string Titulo, Control Pagina, Func<bool> PuedeSeguir)> _paginas = [];
    private int _actual;

    // Paso 1
    private readonly TextBox _nombre = new() { Width = 300, Font = new Font("Segoe UI", 11) };
    // Paso 2
    private readonly TextBox _clave = new() { Width = 360, UseSystemPasswordChar = true };
    private readonly Button _comprobar = new() { Text = "Comprobar", AutoSize = true };
    private readonly Label _estadoClave = Texto("");
    private bool _claveValida;
    // Paso 3
    private readonly Button _conectar = new() { Text = "Conectar con Google", AutoSize = true, MinimumSize = new Size(200, 34) };
    private readonly Label _estadoGoogle = Texto("");
    private readonly CheckBox _calendario = new()
    {
        Text = "Usar también mi Google Calendar (recomendado)",
        AutoSize = true, Checked = true,
    };
    // Paso 4
    private readonly ComboBox _micro = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360 };
    private readonly ComboBox _idioma = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360 };
    private readonly CheckBox _escritorio = new()
    {
        Text = "Poner un icono en el escritorio para abrir la grabadora", AutoSize = true, Checked = true,
    };
    private readonly CheckBox _arranque = new() { Text = "Abrir la grabadora al encender el ordenador (recomendado)", AutoSize = true, Checked = true };
    private readonly List<(string Id, string Nombre)> _microfonos;

    public VentanaAsistente(Ajustes ajustes)
    {
        _ajustes = ajustes;
        Text = "Grabadora de reuniones — configuración";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);
        Icon = Iconos.Procesando;
        ClientSize = new Size(Ancho + 48, 470);

        _microfonos = [("", "El predeterminado de Windows"), .. Grabador.Microfonos()];

        _paginas.Add(("Bienvenido", PaginaBienvenida(), () => _nombre.Text.Trim().Length > 0));
        _paginas.Add(("Transcripción con OpenRouter", PaginaOpenRouter(), () => _claveValida));
        _paginas.Add(("Conectar tu Google: Drive y Calendar", PaginaGoogle(), () => DriveCliente.EstaConectado));
        _paginas.Add(("Últimos detalles", PaginaFinal(), () => true));

        _paso.Location = new Point(24, 16);
        _titulo.Location = new Point(22, 36);
        _contenido.Location = new Point(24, 80);
        var linea = new Label { BorderStyle = BorderStyle.Fixed3D, Height = 2, Width = Ancho + 48, Location = new Point(0, 418) };
        _siguiente.Location = new Point(Ancho + 24 - 110, 428);
        _atras.Location = new Point(Ancho + 24 - 110 - 100, 428);
        _siguiente.BackColor = Azul;
        _siguiente.ForeColor = Color.White;
        _siguiente.FlatStyle = FlatStyle.Flat;
        Controls.AddRange([_paso, _titulo, _contenido, linea, _atras, _siguiente]);

        _atras.Click += (_, _) => Mostrar(_actual - 1);
        _siguiente.Click += (_, _) => Siguiente();
        _nombre.TextChanged += (_, _) => ActualizarBotones();
        AcceptButton = _siguiente;

        Mostrar(0);
    }

    // ───────────────────────── páginas ─────────────────────────

    private Control PaginaBienvenida()
    {
        _nombre.Text = _ajustes.MiNombre;
        return Columna(
            Texto("Esta app graba tus reuniones online (Teams, Zoom, Meet…) desde el ordenador, las transcribe y guarda el texto como un Google Doc en tu Drive."),
            Texto("La configuración se hace una sola vez y lleva unos 5 minutos. Necesitas:\n" +
                  "  •  Una cuenta de OpenRouter (el servicio que convierte la voz en texto; cuesta unos 5 céntimos por hora de reunión).\n" +
                  "  •  Tu cuenta de Google (Gmail o de empresa)."),
            Espacio(6),
            Negrita("¿Cómo te llamas?"),
            Texto("En las transcripciones aparecerás con este nombre. A los demás participantes se les llama «Otros»."),
            _nombre);
    }

    private Control PaginaOpenRouter()
    {
        if (Secretos.ClaveOpenRouter is { } guardada)
        {
            _clave.Text = guardada;
            _claveValida = true;
            Estado(_estadoClave, "Ya hay una clave guardada. Puedes seguir, o pegar otra y pulsar Comprobar.", Verde);
        }
        _comprobar.Click += async (_, _) => await ComprobarClave();
        _clave.TextChanged += (_, _) => { _claveValida = false; ActualizarBotones(); };

        var fila = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        fila.Controls.AddRange([_clave, _comprobar]);

        return Columna(
            Texto("OpenRouter es el servicio que convierte el audio en texto. Pagas solo lo que usas, directamente a ellos: una reunión de una hora cuesta unos 0,05 $."),
            Paso("1", "Crea una cuenta gratis (puedes entrar con Google).", "Abrir OpenRouter", "https://openrouter.ai/sign-up"),
            Paso("2", "Añade saldo con tarjeta. Con 5 $ tienes para unas 100 horas.", "Añadir saldo", "https://openrouter.ai/settings/credits"),
            Paso("3", "Crea una clave: pulsa «Create API Key», ponle un nombre (por ejemplo «Grabadora») y copia la clave que empieza por sk-or-.", "Crear clave", "https://openrouter.ai/settings/keys"),
            Negrita("4  Pega aquí la clave y pulsa Comprobar:"),
            fila,
            _estadoClave);
    }

    private Control PaginaGoogle()
    {
        _conectar.Click += async (_, _) => await ConectarGoogle();
        if (DriveCliente.EstaConectado)
            Estado(_estadoGoogle, "Google ya está conectado. Puedes seguir.", Verde);

        _calendario.Checked = _ajustes.UsarCalendario;
        _calendario.CheckedChanged += (_, _) => { _ajustes.UsarCalendario = _calendario.Checked; _ajustes.Guardar(); };

        return Columna(
            Texto("Cada transcripción se guarda como un Google Doc en tu Drive, dentro de la carpeta «Reuniones», ordenada por año y mes. " +
                  "La app solo puede ver y modificar los documentos que crea ella, no el resto de tu Drive."),
            _calendario,
            Texto("Con el calendario, al grabar verás tus reuniones de ese momento y el título se pondrá solo. La app solo lee tus citas; nunca las cambia."),
            Texto("Al pulsar el botón se abre tu navegador:\n" +
                  "  1.  Elige tu cuenta de Google.\n" +
                  "  2.  Si sale «Google no ha verificado esta app», pulsa «Configuración avanzada» y después «Ir a Grabadora…».\n" +
                  "  3.  Marca las casillas de permiso y pulsa «Continuar».\n" +
                  "  4.  Cuando veas que ya puedes cerrar la pestaña, vuelve aquí."),
            Espacio(4),
            _conectar,
            _estadoGoogle);
    }

    private Control PaginaFinal()
    {
        _micro.Items.AddRange(_microfonos.Select(m => (object)m.Nombre).ToArray());
        _micro.SelectedIndex = Math.Max(0, _microfonos.FindIndex(m => m.Id == _ajustes.MicrofonoId));
        _idioma.Items.AddRange(["Español", "Inglés", "Detectar automáticamente (si mezclas idiomas)"]);
        _idioma.SelectedIndex = _ajustes.Idioma switch { "en" => 1, "auto" => 2, _ => 0 };

        return Columna(
            Negrita("Micrófono que usas en las reuniones"),
            _micro,
            Negrita("Idioma de las reuniones"),
            _idioma,
            Espacio(4),
            _escritorio,
            _arranque,
            Espacio(8),
            Negrita("Cómo se usa"),
            Texto($"La grabadora vive junto al reloj de Windows (icono del micrófono; puede estar dentro de la flechita ^).\n" +
                  $"  •  Pulsa {_ajustes.Atajo} (o haz clic en el icono) al empezar la reunión, y otra vez al terminar.\n" +
                  "  •  Unos minutos después tendrás el Google Doc en tu Drive.\n" +
                  "  •  Avisa siempre a los demás de que estás grabando."));
    }

    // ───────────────────────── acciones ─────────────────────────

    private async Task ComprobarClave()
    {
        _comprobar.Enabled = false;
        Estado(_estadoClave, "Comprobando…", Color.DimGray);
        var (valida, mensaje) = await OpenRouterProvider.ComprobarClaveAsync(_clave.Text, CancellationToken.None);
        if (valida) Secretos.Guardar(Rutas.ClaveOpenRouter, _clave.Text.Trim());
        _claveValida = valida;
        Estado(_estadoClave, mensaje, valida ? Verde : Rojo);
        _comprobar.Enabled = true;
        ActualizarBotones();
    }

    private async Task ConectarGoogle()
    {
        _conectar.Enabled = false;
        _conectar.Text = "Esperando al navegador…";
        Estado(_estadoGoogle, "Completa el permiso en el navegador que se ha abierto.", Color.DimGray);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var cliente = new DriveCliente(_ajustes);
            await cliente.ConectarAsync(cts.Token, pedirDeNuevo: true);
            var correo = await cliente.CorreoAsync(cts.Token);
            var texto = $"Conectado como {correo ?? "tu cuenta de Google"}.";
            if (_ajustes.UsarCalendario)
                texto += DriveCliente.TieneCalendario
                    ? " El calendario también."
                    : " El calendario no (no se marcó su casilla en Google); el título lo pondrás tú.";
            Estado(_estadoGoogle, texto, Verde);
        }
        catch (Exception e)
        {
            Registro.Error("Asistente: no se pudo conectar con Google", e);
            Estado(_estadoGoogle, e is OperationCanceledException
                ? "Se acabó el tiempo de espera. Pulsa el botón otra vez."
                : "No se pudo conectar: " + e.Message, Rojo);
        }
        finally
        {
            _conectar.Enabled = true;
            _conectar.Text = DriveCliente.EstaConectado ? "Conectar otra cuenta" : "Conectar con Google";
            if (DriveCliente.EstaConectado) Activate();
            ActualizarBotones();
        }
    }

    private void Siguiente()
    {
        if (!_paginas[_actual].PuedeSeguir()) return;
        if (_actual == 0)
        {
            _ajustes.MiNombre = _nombre.Text.Trim();
            _ajustes.Guardar();
        }
        if (_actual < _paginas.Count - 1) { Mostrar(_actual + 1); return; }

        _ajustes.MicrofonoId = _microfonos[Math.Max(0, _micro.SelectedIndex)].Id;
        _ajustes.Idioma = _idioma.SelectedIndex switch { 1 => "en", 2 => "auto", _ => "es" };
        _ajustes.AsistenteHecho = true;
        _ajustes.Guardar();
        try { if (_escritorio.Checked && !Accesos.HayEnEscritorio) Accesos.CrearEnEscritorio(); }
        catch (Exception e) { Registro.Error("No se pudo crear el icono del escritorio", e); }
        try { Arranque.Cambiar(_arranque.Checked); }
        catch (Exception e) { Registro.Error("No se pudo cambiar el arranque con Windows", e); }
        DialogResult = DialogResult.OK;
        Close();
    }

    /// <summary>Solo para las capturas de prueba.</summary>
    internal void IrA(int indice) => Mostrar(indice);

    private void Mostrar(int indice)
    {
        _actual = Math.Clamp(indice, 0, _paginas.Count - 1);
        var (titulo, pagina, _) = _paginas[_actual];
        _paso.Text = $"Paso {_actual + 1} de {_paginas.Count}";
        _titulo.Text = titulo;
        _contenido.Controls.Clear();
        _contenido.Controls.Add(pagina);
        _atras.Visible = _actual > 0;
        _siguiente.Text = _actual == _paginas.Count - 1 ? "Terminar" : "Siguiente";
        ActualizarBotones();
        if (_actual == 0) _nombre.Focus();
    }

    private void ActualizarBotones()
    {
        bool puede = _paginas[_actual].PuedeSeguir();
        _siguiente.Enabled = puede;
        _siguiente.BackColor = puede ? Azul : Color.LightGray;
    }

    // ───────────────────────── piezas de interfaz ─────────────────────────

    private static Label Texto(string texto) =>
        new() { Text = texto, AutoSize = true, MaximumSize = new Size(Ancho, 0), Margin = new Padding(0, 0, 0, 8) };

    private static Label Negrita(string texto)
    {
        var l = Texto(texto);
        l.Font = new Font("Segoe UI Semibold", 9.5f);
        l.Margin = new Padding(0, 2, 0, 4);
        return l;
    }

    private static Control Espacio(int alto) => new Panel { Height = alto, Width = 1, Margin = new Padding(0) };

    private static void Estado(Label l, string texto, Color color)
    {
        l.Text = texto;
        l.ForeColor = color;
    }

    /// <summary>Un paso numerado con un botón que abre la página de OpenRouter.</summary>
    private static Control Paso(string numero, string texto, string boton, string url)
    {
        var tabla = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
        tabla.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 22));
        tabla.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ancho - 22 - 130));
        tabla.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        var n = Negrita(numero);
        var t = Texto(texto);
        t.MaximumSize = new Size(Ancho - 22 - 136, 0);
        var b = new Button { Text = boton, AutoSize = true, MinimumSize = new Size(124, 28), Anchor = AnchorStyles.Right };
        b.Click += (_, _) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        tabla.Controls.Add(n, 0, 0);
        tabla.Controls.Add(t, 1, 0);
        tabla.Controls.Add(b, 2, 0);
        return tabla;
    }

    private static Control Columna(params Control[] controles)
    {
        var panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = false,
            Dock = DockStyle.Fill, Padding = new Padding(0),
        };
        panel.Controls.AddRange(controles);
        return panel;
    }
}
