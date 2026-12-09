using Grabadora.Base;
using Grabadora.Captura;
using Grabadora.Drive;

namespace Grabadora.Interfaz;

public sealed class VentanaAjustes : Form
{
    private static readonly string[] ModelosSugeridos =
    [
        "openai/whisper-large-v3",
        "openai/whisper-large-v3-turbo",
        "elevenlabs/scribe-v2",
        "nvidia/nemotron-3.5-transcribe",
        "mistralai/voxtral-mini-transcribe-3-0",
        "qwen/qwen3-asr-1.7b",
    ];

    private readonly Ajustes _ajustes;
    private readonly TextBox _nombre = new() { Width = 330 };
    private readonly ComboBox _micro = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    private readonly ComboBox _modelo = new() { Width = 330 };
    private readonly ComboBox _idioma = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    private readonly TextBox _clave = new() { Width = 330, UseSystemPasswordChar = true };
    private readonly TextBox _atajo = new() { Width = 330 };
    private readonly NumericUpDown _dias = new() { Minimum = 1, Maximum = 3650, Width = 70, Margin = new Padding(0, 0, 6, 0) };
    private readonly CheckBox _borrar = new() { Text = "Borrar el audio del ordenador a los", AutoSize = true, Margin = new Padding(0, 4, 4, 0) };
    private readonly CheckBox _consentimiento = new() { Text = "Recordarme que avise de que grabo", AutoSize = true };
    private readonly CheckBox _titulo = new() { Text = "Pedir título al empezar", AutoSize = true };
    private readonly CheckBox _calendario = new() { Text = "Proponer el título con mi Google Calendar", AutoSize = true };
    private readonly CheckBox _arranque = new() { Text = "Arrancar con Windows", AutoSize = true };
    private readonly Label _estadoGoogle = new() { AutoSize = true, MaximumSize = new Size(330, 0) };
    private readonly List<(string Id, string Nombre)> _microfonos;

    /// <summary>Se lanza al guardar, para que la app aplique el nuevo atajo.</summary>
    public event Action? Guardado;

    public VentanaAjustes(Ajustes ajustes)
    {
        _ajustes = ajustes;
        Text = "Grabadora — ajustes";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = new Font("Segoe UI", 9);
        Icon = Iconos.Reposo;

        _microfonos = [("", "Predeterminado de Windows"), .. Grabador.Microfonos()];
        _micro.Items.AddRange(_microfonos.Select(m => (object)m.Nombre).ToArray());
        _micro.SelectedIndex = Math.Max(0, _microfonos.FindIndex(m => m.Id == ajustes.MicrofonoId));

        _modelo.Items.AddRange(ModelosSugeridos.Cast<object>().ToArray());
        _modelo.Text = ajustes.Modelo;

        _idioma.Items.AddRange(["Español (es)", "Inglés (en)", "Detectar automáticamente"]);
        _idioma.SelectedIndex = ajustes.Idioma switch { "en" => 1, "auto" => 2, _ => 0 };

        _nombre.Text = ajustes.MiNombre;
        _clave.PlaceholderText = Secretos.ClaveOpenRouter is null ? "sk-or-…" : "Guardada (déjalo vacío para no cambiarla)";
        _atajo.Text = ajustes.Atajo;
        _dias.Value = Math.Clamp(ajustes.DiasRetencion, 1, 3650);
        _borrar.Checked = ajustes.BorrarAudio;
        _dias.Enabled = _borrar.Checked;
        _borrar.CheckedChanged += (_, _) => _dias.Enabled = _borrar.Checked;
        _consentimiento.Checked = ajustes.AvisoConsentimiento;
        _titulo.Checked = ajustes.PedirTitulo;
        _calendario.Checked = ajustes.UsarCalendario;
        _arranque.Checked = Arranque.Activado;

        var conectar = new Button { Text = "Conectar Google", AutoSize = true };
        _calendario.CheckedChanged += (_, _) => ActualizarGoogle();
        conectar.Click += async (_, _) => await ConectarGoogle(conectar);
        var desconectar = new Button { Text = "Desconectar", AutoSize = true };
        desconectar.Click += async (_, _) => { await DriveCliente.DesconectarAsync(); ActualizarGoogle(); };
        ActualizarGoogle();

        var tabla = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(12), Dock = DockStyle.Fill };
        void Fila(string etiqueta, Control control)
        {
            tabla.Controls.Add(new Label { Text = etiqueta, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 12, 3) });
            tabla.Controls.Add(control);
        }
        Fila("Tu nombre", _nombre);
        Fila("Micrófono", _micro);
        Fila("Modelo (OpenRouter)", _modelo);
        Fila("Idioma", _idioma);
        Fila("Clave de OpenRouter", _clave);
        Fila("Atajo de teclado", _atajo);
        var borrado = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        borrado.Controls.AddRange([_borrar, _dias,
            new Label { Text = "días (el Google Doc no se borra nunca)", AutoSize = true, Margin = new Padding(0, 4, 0, 0) }]);
        Fila("Audio de las grabaciones", borrado);
        Fila("", _titulo);
        Fila("", _consentimiento);
        Fila("", _arranque);
        var google = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var botonesGoogle = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        botonesGoogle.Controls.AddRange([conectar, desconectar]);
        google.Controls.AddRange([_calendario, _estadoGoogle, botonesGoogle]);
        Fila("Google Drive", google);

        var guardar = new Button { Text = "Guardar", AutoSize = true };
        var cancelar = new Button { Text = "Cancelar", AutoSize = true, DialogResult = DialogResult.Cancel };
        guardar.Click += (_, _) => Guardar();
        var pie = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
        pie.Controls.AddRange([cancelar, guardar]);
        tabla.Controls.Add(new Label());
        tabla.Controls.Add(pie);

        Controls.Add(tabla);
        AcceptButton = guardar;
        CancelButton = cancelar;
    }

    private void ActualizarGoogle()
    {
        _estadoGoogle.Text = !DriveCliente.TieneCliente
            ? "Esta copia de la app no trae la conexión con Google."
            : !DriveCliente.EstaConectado
                ? "Sin conectar. Pulsa «Conectar Google»."
                : _calendario.Checked && !DriveCliente.TieneCalendario
                    ? "Drive conectado, pero falta el permiso del calendario: pulsa «Conectar Google» y marca su casilla."
                    : $"Conectado{(_calendario.Checked ? " (Drive y calendario)" : "")}. Los Docs van a «{_ajustes.CarpetaDrive}/AAAA/MM».";
    }

    private async Task ConectarGoogle(Button boton)
    {
        boton.Enabled = false;
        boton.Text = "Esperando al navegador…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            _ajustes.UsarCalendario = _calendario.Checked; // para pedir (o no) el permiso del calendario
            await new DriveCliente(_ajustes).ConectarAsync(cts.Token, pedirDeNuevo: true);
        }
        catch (Exception e)
        {
            MessageBox.Show(this, "No se pudo conectar con Google.\n\n" + e.Message, "Google", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            boton.Enabled = true;
            boton.Text = "Conectar Google";
            ActualizarGoogle();
        }
    }

    private void Guardar()
    {
        if (!AtajoGlobal.Interpretar(_atajo.Text, out _, out _))
        {
            MessageBox.Show(this, "El atajo no es válido. Ejemplo: Ctrl+Alt+R", "Ajustes", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(_modelo.Text))
        {
            MessageBox.Show(this, "Escribe o elige un modelo.", "Ajustes", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _ajustes.MiNombre = _nombre.Text.Trim();
        _ajustes.MicrofonoId = _microfonos[Math.Max(0, _micro.SelectedIndex)].Id;
        _ajustes.Modelo = _modelo.Text.Trim();
        _ajustes.Idioma = _idioma.SelectedIndex switch { 1 => "en", 2 => "auto", _ => "es" };
        _ajustes.Atajo = _atajo.Text.Trim();
        _ajustes.DiasRetencion = (int)_dias.Value;
        _ajustes.BorrarAudio = _borrar.Checked;
        _ajustes.AvisoConsentimiento = _consentimiento.Checked;
        _ajustes.PedirTitulo = _titulo.Checked;
        _ajustes.UsarCalendario = _calendario.Checked;
        _ajustes.Guardar();

        if (!string.IsNullOrWhiteSpace(_clave.Text))
            Secretos.Guardar(Rutas.ClaveOpenRouter, _clave.Text.Trim());

        Arranque.Cambiar(_arranque.Checked);

        Guardado?.Invoke();
        DialogResult = DialogResult.OK;
        Close();
    }
}
