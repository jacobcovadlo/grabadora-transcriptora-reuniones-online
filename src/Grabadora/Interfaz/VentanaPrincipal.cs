using System.Diagnostics;
using Grabadora.Base;
using Grabadora.Drive;

namespace Grabadora.Interfaz;

/// <summary>
/// Ventana principal: se abre desde el icono del escritorio o del menú Inicio (o con doble
/// clic en el icono del reloj). Muestra el estado, el botón de grabar y la configuración.
/// Cerrarla no cierra la grabadora: sigue junto al reloj.
/// </summary>
public sealed class VentanaPrincipal : Form
{
    private static readonly Color Azul = Color.FromArgb(37, 99, 235);
    private static readonly Color Rojo = Color.FromArgb(220, 38, 38);
    private static readonly Color Verde = Color.FromArgb(22, 128, 61);
    private const int Ancho = 440;

    private readonly AppBandeja _app;
    private readonly Ajustes _ajustes;
    private readonly Label _estado = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 12) };
    private readonly Label _detalle = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(Ancho, 0) };
    private readonly Button _grabar = new() { Height = 48, Width = Ancho, FlatStyle = FlatStyle.Flat, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 11) };
    private readonly Label _nombre = Linea();
    private readonly Label _openRouter = Linea();
    private readonly Label _google = Linea();
    private readonly System.Windows.Forms.Timer _reloj = new() { Interval = 1000 };

    public VentanaPrincipal(AppBandeja app, Ajustes ajustes)
    {
        _app = app;
        _ajustes = ajustes;
        Text = "Grabadora transcriptora reuniones online";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);
        Icon = Iconos.Procesando;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Color.White;

        _grabar.FlatAppearance.BorderSize = 0;
        _grabar.Click += (_, _) => { _app.Alternar(); Actualizar(); };

        var configurar = Boton("Configurar paso a paso", () => _app.MostrarAsistente(), destacado: true);
        var ajustesBtn = Boton("Ajustes", () => _app.MostrarAjustes());
        var historial = Boton("Historial de grabaciones", () => _app.MostrarHistorial());
        var drive = Boton("Abrir mis reuniones en Drive", AbrirDrive);
        var ayuda = Boton("Ayuda", () => Abrir(Actualizaciones.Web));
        var icono = Boton("Poner icono en el escritorio", () => { });
        icono.Click += (_, _) =>
        {
            try { Accesos.CrearEnEscritorio(); icono.Visible = false; }
            catch (Exception e) { MessageBox.Show(this, "No se pudo crear el icono.\n\n" + e.Message, "Grabadora"); }
        };
        icono.Visible = !Accesos.HayEnEscritorio;

        var panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
            Padding = new Padding(24, 20, 24, 16),
        };
        panel.Controls.AddRange(
        [
            _estado, _detalle, Espacio(10), _grabar, Espacio(18),
            Titulo("Configuración"), _nombre, _openRouter, _google, Espacio(6),
            Fila(configurar, ajustesBtn), Espacio(14),
            Titulo("Tus reuniones"), Fila(historial, drive), Espacio(14),
            Nota($"Para grabar sin abrir esta ventana: pulsa {_ajustes.Atajo} o haz clic en el micrófono junto al reloj " +
                 "(puede estar dentro de la flechita ^). Puedes cerrar esta ventana: la grabadora sigue funcionando."),
            Fila(ayuda, icono),
        ]);
        Controls.Add(panel);

        _reloj.Tick += (_, _) => Actualizar();
        _reloj.Start();
        Activated += (_, _) => Actualizar();
        FormClosed += (_, _) => _reloj.Dispose();
        Actualizar();
    }

    private void Actualizar()
    {
        if (_app.Grabando)
        {
            _estado.Text = $"● Grabando  {Documento.MmSs(_app.Duracion.TotalSeconds)}";
            _estado.ForeColor = Rojo;
            _detalle.Text = "Recuerda avisar a los demás de que estás grabando.";
            _grabar.Text = $"Parar grabación   ({_ajustes.Atajo})";
            _grabar.BackColor = Rojo;
        }
        else
        {
            bool listo = Secretos.ClaveOpenRouter is not null && DriveCliente.EstaConectado;
            _estado.Text = _app.Procesando ? "Transcribiendo y guardando en Drive…" : listo ? "Lista para grabar" : "Falta terminar la configuración";
            _estado.ForeColor = _app.Procesando ? Azul : listo ? Color.FromArgb(31, 41, 55) : Rojo;
            _detalle.Text = _app.Procesando ? "Puedes empezar otra grabación mientras tanto."
                : listo ? "Pulsa el botón al empezar la reunión y otra vez al terminar."
                : "Pulsa «Configurar paso a paso» y sigue las instrucciones (unos 5 minutos).";
            _grabar.Text = $"Empezar a grabar   ({_ajustes.Atajo})";
            _grabar.BackColor = Azul;
        }

        Marcar(_nombre, !string.IsNullOrWhiteSpace(_ajustes.MiNombre),
            $"Tu nombre: {_ajustes.MiNombre}", "Tu nombre: sin poner");
        Marcar(_openRouter, Secretos.ClaveOpenRouter is not null,
            "OpenRouter (transcripción): clave guardada", "OpenRouter (transcripción): falta la clave");
        Marcar(_google, DriveCliente.EstaConectado,
            "Google Drive: conectado", "Google Drive: sin conectar");
    }

    private void AbrirDrive()
    {
        Abrir(_ajustes.CarpetasDrive.TryGetValue(_ajustes.CarpetaDrive, out var id)
            ? $"https://drive.google.com/drive/folders/{id}"
            : "https://drive.google.com/drive/my-drive");
    }

    private static void Abrir(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    private static void Marcar(Label l, bool ok, string si, string no)
    {
        l.Text = (ok ? "✓  " : "✗  ") + (ok ? si : no);
        l.ForeColor = ok ? Verde : Rojo;
    }

    private static Label Linea() => new() { AutoSize = true, Margin = new Padding(0, 0, 0, 4) };

    private static Label Titulo(string texto) => new()
    {
        Text = texto, AutoSize = true, Font = new Font("Segoe UI Semibold", 10.5f), Margin = new Padding(0, 0, 0, 6),
    };

    private static Label Nota(string texto) => new()
    {
        Text = texto, AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(Ancho, 0), Margin = new Padding(0, 0, 0, 8),
    };

    private static Control Espacio(int alto) => new Panel { Height = alto, Width = 1, Margin = new Padding(0) };

    private static Button Boton(string texto, Action accion, bool destacado = false)
    {
        var b = new Button { Text = texto, Width = (Ancho - 10) / 2, Height = 34, Margin = new Padding(0, 0, 10, 0) };
        if (destacado)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Azul;
            b.ForeColor = Azul;
            b.Font = new Font("Segoe UI Semibold", 9.5f);
        }
        b.Click += (_, _) => accion();
        return b;
    }

    private static Control Fila(params Control[] controles)
    {
        var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        f.Controls.AddRange(controles);
        return f;
    }
}
