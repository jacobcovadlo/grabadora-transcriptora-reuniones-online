using Grabadora.Base;
using Grabadora.Captura;
using Grabadora.Cola;
using Grabadora.Drive;
using Grabadora.Transcripcion;

namespace Grabadora.Interfaz;

/// <summary>La app: icono en la bandeja, atajo global, grabar/parar y la cola en segundo plano.</summary>
public sealed class AppBandeja : ApplicationContext
{
    private readonly Ajustes _ajustes = Ajustes.Cargar();
    private readonly NotifyIcon _icono = new() { Visible = true };
    private readonly ToolStripMenuItem _menuGrabar = new();
    private readonly AtajoGlobal _atajo = new();
    private readonly Procesador _procesador;
    /// <summary>Conexión con Google para leer el calendario al empezar a grabar.</summary>
    private readonly DriveCliente _google;
    private readonly System.Windows.Forms.Timer _reloj = new() { Interval = 1000 };
    private readonly Control _ui = new();
    private readonly Actualizaciones _actualizaciones = new();
    private readonly System.Windows.Forms.Timer _relojActualizar = new() { Interval = 6 * 60 * 60 * 1000 };
    private VentanaAsistente? _asistente;
    private VentanaPrincipal? _principal;

    internal bool Grabando => _grabador is not null;
    internal TimeSpan Duracion => _grabador?.Duracion ?? TimeSpan.Zero;
    internal bool Procesando => _procesador.Ocupado;

    private Grabador? _grabador;
    private Grabacion? _actual;
    private VentanaTitulo? _ventanaTitulo;
    private VentanaHistorial? _historial;
    private VentanaAjustes? _ventanaAjustes;
    private string _progreso = "";

    public AppBandeja(bool mostrarVentana)
    {
        _ui.CreateControl(); // para volver al hilo de la interfaz desde otros hilos
        BaseDatos.Inicializar();

        var menu = new ContextMenuStrip();
        _menuGrabar.Click += (_, _) => Alternar();
        var abrir = new ToolStripMenuItem("Abrir la grabadora", null, (_, _) => MostrarPrincipal()) { Font = new Font(menu.Font, FontStyle.Bold) };
        menu.Items.Add(abrir);
        menu.Items.Add(_menuGrabar);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Historial…", null, (_, _) => MostrarHistorial());
        menu.Items.Add("Ajustes…", null, (_, _) => MostrarAjustes());
        menu.Items.Add("Asistente de configuración…", null, (_, _) => MostrarAsistente());
        menu.Items.Add("Ayuda y descargas", null, (_, _) => AbrirRuta(Actualizaciones.Web));
        menu.Items.Add("Abrir registro", null, (_, _) => AbrirRuta(Rutas.Log));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Salir", null, (_, _) => Salir());
        _icono.ContextMenuStrip = menu;
        _icono.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Alternar(); };
        _icono.BalloonTipClicked += (_, _) => MostrarHistorial();

        _atajo.Pulsado += Alternar;
        AplicarAtajo(avisarSiFalla: true);

        _procesador = new Procesador(_ajustes);
        _google = new DriveCliente(_ajustes);
        _procesador.Cambio += () => EnUi(ActualizarIcono);
        _procesador.Progreso += p => EnUi(() => { _progreso = p; ActualizarIcono(); });
        _procesador.Aviso += (titulo, texto, error) => EnUi(() =>
            _icono.ShowBalloonTip(5000, titulo, texto, error ? ToolTipIcon.Warning : ToolTipIcon.Info));

        _reloj.Tick += (_, _) => ActualizarIcono();
        _reloj.Start();

        RecuperarInterrumpidas();
        _procesador.Iniciar();
        ActualizarIcono();
        Registro.Info("Grabadora iniciada");

        EscucharOtraInstancia();
        bool falta = Secretos.ClaveOpenRouter is null || !DriveCliente.EstaConectado;
        if (!_ajustes.AsistenteHecho && (falta || string.IsNullOrWhiteSpace(_ajustes.MiNombre)))
            _ui.BeginInvoke(MostrarAsistente); // primera vez: asistente paso a paso
        else if (mostrarVentana)
            _ui.BeginInvoke(MostrarPrincipal); // abierta a mano (icono del escritorio o menú Inicio)
        else if (falta)
            _icono.ShowBalloonTip(8000, "Grabadora de reuniones",
                "Falta terminar la configuración. Haz clic derecho en este icono → Abrir la grabadora.", ToolTipIcon.Info);

        _relojActualizar.Tick += async (_, _) => await BuscarActualizacion();
        _relojActualizar.Start();
        _ = BuscarActualizacion();
    }

    internal void Alternar()
    {
        if (_grabador is null) Empezar();
        else Parar();
    }

    private void Empezar()
    {
        var inicio = DateTime.Now;
        var id = inicio.ToString("yyyyMMdd_HHmmss");
        var g = new Grabacion
        {
            Id = id,
            Inicio = inicio,
            Estado = Estado.Grabando,
            Carpeta = Path.Combine(Rutas.Grabaciones, id),
            Modelo = _ajustes.Modelo,
        };
        try
        {
            var grabador = new Grabador(g.Carpeta, _ajustes.MicrofonoId);
            grabador.Silencio += m => EnUi(() => _icono.ShowBalloonTip(6000, "Ojo con el audio", m, ToolTipIcon.Warning));
            grabador.Iniciar();
            g.Microfono = grabador.DispositivoMicro;
            g.Sistema = grabador.DispositivoSistema;
            BaseDatos.Guardar(g);
            _grabador = grabador;
            _actual = g;
        }
        catch (Exception e)
        {
            Registro.Error("No se pudo empezar a grabar", e);
            MessageBox.Show("No se pudo empezar a grabar.\n\n" + e.Message, "Grabadora", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        Registro.Info($"Grabación {id} iniciada (micro «{g.Microfono}», sistema «{g.Sistema}»)");
        ActualizarIcono();

        var reuniones = _ajustes.UsarCalendario && DriveCliente.TieneCalendario
            ? _google.ReunionesCercanasAsync(CancellationToken.None)
            : null;
        if (!_ajustes.PedirTitulo && reuniones is not null)
            _ = TituloDelCalendario(g, reuniones);

        if (_ajustes.PedirTitulo)
        {
            _ventanaTitulo = new VentanaTitulo(_ajustes.AvisoConsentimiento, reuniones);
            _ventanaTitulo.Aceptado += GuardarTitulo;
            _ventanaTitulo.FormClosed += (_, _) => _ventanaTitulo = null;
            _ventanaTitulo.Show();
        }
        else if (_ajustes.AvisoConsentimiento)
            _icono.ShowBalloonTip(4000, "Grabando", "Recuerda avisar de que estás grabando.", ToolTipIcon.Info);
    }

    /// <summary>Sin ventanita de título: se pone sola la reunión que está en curso, si la hay.</summary>
    private async Task TituloDelCalendario(Grabacion g, Task<List<Reunion>> reuniones)
    {
        var lista = await reuniones;
        if (lista is [{ Probable: true } r, ..] && string.IsNullOrEmpty(g.Titulo))
        {
            g.Titulo = r.Titulo;
            if (ReferenceEquals(_actual, g)) BaseDatos.Guardar(g);
        }
    }

    private void GuardarTitulo(string titulo)
    {
        if (_actual is null || string.IsNullOrWhiteSpace(titulo)) return;
        _actual.Titulo = titulo;
        BaseDatos.Guardar(_actual);
    }

    private void Parar()
    {
        if (_grabador is null || _actual is null) return;
        var g = _actual;

        // Si la ventanita del título sigue abierta, se usa lo que haya escrito.
        if (_ventanaTitulo is { IsDisposed: false } v)
        {
            if (v.TextoActual.Length > 0) g.Titulo = v.TextoActual;
            v.Close();
        }
        // El título puede haberse cambiado desde el historial mientras se grababa.
        if (BaseDatos.Obtener(g.Id) is { Titulo.Length: > 0 } guardada && string.IsNullOrEmpty(g.Titulo))
            g.Titulo = guardada.Titulo;

        try { _grabador.Dispose(); }
        catch (Exception e) { Registro.Error("Error al cerrar la grabación", e); }

        g.Fin = DateTime.Now;
        g.DuracionS = _grabador.Duracion.TotalSeconds;
        g.Estado = Estado.Pendiente;
        BaseDatos.Guardar(g);
        _grabador = null;
        _actual = null;
        Registro.Info($"Grabación {g.Id} terminada ({g.DuracionS:F0} s)");

        _procesador.Despertar();
        ActualizarIcono();
        _icono.ShowBalloonTip(3000, "Grabación terminada", "Se está transcribiendo. Te aviso cuando esté en Drive.", ToolTipIcon.Info);
    }

    /// <summary>Si la app o el PC se cayeron grabando, ofrece recuperar lo que quedó en disco.</summary>
    private void RecuperarInterrumpidas()
    {
        foreach (var g in BaseDatos.ConEstado(Estado.Grabando))
        {
            double duracion = Directory.Exists(g.Carpeta) ? Audio.Duracion(g.Carpeta) : 0;
            if (duracion < 2)
            {
                g.Estado = Estado.Error;
                g.Error = "Grabación interrumpida sin audio.";
                BaseDatos.Guardar(g);
                continue;
            }
            var respuesta = MessageBox.Show(
                $"Hay una grabación que no se cerró bien:\n\n{Documento.TituloVisible(g)}\n{g.Inicio:dd/MM/yyyy HH:mm} · {Documento.Duracion(duracion)}\n\n¿Recuperarla y transcribirla?",
                "Grabadora — grabación interrumpida", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            g.DuracionS = duracion;
            g.Fin = g.Inicio.AddSeconds(duracion);
            if (respuesta == DialogResult.Yes) g.Estado = Estado.Pendiente;
            else
            {
                g.Estado = Estado.Error;
                g.Error = "Grabación interrumpida. No se recuperó; pulsa Reintentar si la quieres.";
            }
            BaseDatos.Guardar(g);
        }
    }

    private void ActualizarIcono()
    {
        string texto;
        if (_grabador is not null)
        {
            _icono.Icon = Iconos.Grabando;
            texto = $"Grabando {Documento.MmSs(_grabador.Duracion.TotalSeconds)} — {_ajustes.Atajo} para parar";
            _menuGrabar.Text = $"Parar grabación ({_ajustes.Atajo})";
        }
        else
        {
            bool trabajando = _procesador.Ocupado;
            _icono.Icon = trabajando ? Iconos.Procesando : Iconos.Reposo;
            texto = trabajando && _progreso.Length > 0 ? _progreso : $"Grabadora — {_ajustes.Atajo} para grabar";
            _menuGrabar.Text = $"Empezar a grabar ({_ajustes.Atajo})";
        }
        _icono.Text = texto.Length > 63 ? texto[..63] : texto; // límite de Windows
    }

    private void AplicarAtajo(bool avisarSiFalla)
    {
        if (!_atajo.Registrar(_ajustes.Atajo) && avisarSiFalla)
            _icono.ShowBalloonTip(6000, "Atajo no disponible",
                $"No se pudo registrar {_ajustes.Atajo} (¿lo usa otra app?). Cámbialo en Ajustes.", ToolTipIcon.Warning);
    }

    /// <summary>Abre (o trae al frente) la ventana principal.</summary>
    internal void MostrarPrincipal()
    {
        if (_principal is { IsDisposed: false })
        {
            if (_principal.WindowState == FormWindowState.Minimized) _principal.WindowState = FormWindowState.Normal;
            ShowWindow(_principal.Handle, 1);
            _principal.Activate();
            return;
        }
        _principal = new VentanaPrincipal(this, _ajustes);
        _principal.FormClosed += (_, _) => _principal = null;
        _principal.Show();
        ShowWindow(_principal.Handle, 1 /* SW_SHOWNORMAL: ver MostrarAsistente */);
        _principal.Activate();
    }

    /// <summary>
    /// Escucha la señal que manda una segunda copia de la app (al abrir el icono del
    /// escritorio con la grabadora ya en marcha) para mostrar la ventana principal.
    /// </summary>
    private void EscucharOtraInstancia()
    {
        var senal = new EventWaitHandle(false, EventResetMode.AutoReset, Program.SenalMostrar);
        var hilo = new Thread(() =>
        {
            while (senal.WaitOne())
                EnUi(MostrarPrincipal);
        }) { IsBackground = true, Name = "Señal de otra instancia" };
        hilo.Start();
    }

    internal void MostrarHistorial()
    {
        if (_historial is { IsDisposed: false }) { _historial.Activate(); return; }
        _historial = new VentanaHistorial(_procesador);
        _historial.Show();
    }

    internal void MostrarAsistente()
    {
        if (_asistente is { IsDisposed: false }) { _asistente.Activate(); return; }
        var asistente = new VentanaAsistente(_ajustes);
        _asistente = asistente;
        asistente.FormClosed += (_, _) =>
        {
            _asistente = null;
            _procesador.Despertar();
            ActualizarIcono();
            if (asistente.DialogResult == DialogResult.OK)
                _icono.ShowBalloonTip(8000, "¡Todo listo!",
                    $"Pulsa {_ajustes.Atajo} o haz clic en este icono para grabar una reunión.", ToolTipIcon.Info);
        };
        asistente.Show();
        // Tras instalar, el instalador abre la app pidiendo "ventana oculta" y Windows aplica
        // eso a la primera ventana que se muestra; un segundo ShowWindow la muestra de verdad.
        ShowWindow(asistente.Handle, 1 /* SW_SHOWNORMAL */);
        asistente.Activate();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr ventana, int modo);

    private async Task BuscarActualizacion()
    {
        var version = await _actualizaciones.BuscarAsync();
        if (version is not null)
            _icono.ShowBalloonTip(6000, "Nueva versión descargada",
                $"La versión {version} se instalará sola la próxima vez que se abra la grabadora.", ToolTipIcon.Info);
    }

    internal void MostrarAjustes()
    {
        if (_ventanaAjustes is { IsDisposed: false }) { _ventanaAjustes.Activate(); return; }
        _ventanaAjustes = new VentanaAjustes(_ajustes);
        _ventanaAjustes.Guardado += () => { AplicarAtajo(avisarSiFalla: true); ActualizarIcono(); _procesador.Despertar(); };
        _ventanaAjustes.Show();
    }

    private void Salir()
    {
        if (_grabador is not null)
        {
            var r = MessageBox.Show("Estás grabando. ¿Parar la grabación y salir?\nSe transcribirá la próxima vez que abras la app.",
                "Grabadora", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return;
            Parar();
        }
        _reloj.Stop();
        _relojActualizar.Stop();
        _actualizaciones.AplicarAlSalir();
        _procesador.Dispose();
        _atajo.Dispose();
        _icono.Visible = false;
        _icono.Dispose();
        Registro.Info("Grabadora cerrada");
        ExitThread();
    }

    private void EnUi(Action accion)
    {
        if (_ui.IsDisposed) return;
        if (_ui.InvokeRequired) _ui.BeginInvoke(accion);
        else accion();
    }

    private static void AbrirRuta(string ruta)
    {
        if (File.Exists(ruta) || ruta.StartsWith("https://"))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ruta) { UseShellExecute = true });
    }
}
