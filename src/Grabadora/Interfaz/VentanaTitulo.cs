using Grabadora.Drive;

namespace Grabadora.Interfaz;

/// <summary>
/// Ventanita para poner título a la grabación. No bloquea: se graba desde el primer segundo.
/// Si el calendario está conectado, enseña las reuniones de ahora y rellena el título con
/// la más probable; un clic en otra la cambia.
/// </summary>
public sealed class VentanaTitulo : Form
{
    private const int Ancho = 440;
    private readonly TextBox _texto = new() { Font = new Font("Segoe UI", 11), Width = Ancho - 24 };
    private readonly ListBox _reuniones = new()
    {
        Width = Ancho - 24, Height = 4, IntegralHeight = false, Font = new Font("Segoe UI", 9.5f),
        BorderStyle = BorderStyle.FixedSingle, Visible = false,
    };
    private readonly Label _estadoCalendario = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(Ancho - 24, 0) };
    private bool _escritoAMano;
    private bool _rellenando;

    public event Action<string>? Aceptado;

    public VentanaTitulo(bool recordarConsentimiento, Task<List<Reunion>>? reuniones)
    {
        Text = "Grabando — título de la reunión";
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        Font = new Font("Segoe UI", 9);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var boton = new Button { Text = "Guardar", Size = new Size(90, 28), Margin = new Padding(0, 6, 0, 0) };
        boton.Click += (_, _) => Aceptar();
        var aviso = new Label
        {
            AutoSize = true, ForeColor = Color.FromArgb(180, 83, 9), Margin = new Padding(0, 6, 0, 0),
            Text = "Recuerda avisar de que estás grabando.", Visible = recordarConsentimiento,
        };
        var pie = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Width = Ancho - 24, Margin = new Padding(0) };
        pie.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pie.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pie.Controls.Add(aviso, 0, 0);
        pie.Controls.Add(boton, 1, 0);

        var panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(12, 10, 12, 10),
        };
        panel.Controls.AddRange(
        [
            new Label { AutoSize = true, Text = "Título (opcional). Enter para guardar, Esc para dejarlo sin título." },
            _texto, _estadoCalendario, _reuniones, pie,
        ]);
        Controls.Add(panel);

        _texto.TextChanged += (_, _) => { if (!_rellenando) _escritoAMano = true; };
        _reuniones.Click += (_, _) => Elegir(false);
        _reuniones.DoubleClick += (_, _) => Elegir(true);
        _reuniones.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { Elegir(true); e.Handled = true; } };

        AcceptButton = boton;
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Shown += (_, _) => { Colocar(); Activate(); _texto.Focus(); };
        SizeChanged += (_, _) => Colocar();

        if (reuniones is not null)
        {
            _estadoCalendario.Text = "Buscando tus reuniones en Google Calendar…";
            _ = MostrarReuniones(reuniones);
        }
        else _estadoCalendario.Visible = false;
    }

    public string TextoActual => _texto.Text.Trim();

    private async Task MostrarReuniones(Task<List<Reunion>> tarea)
    {
        List<Reunion> lista;
        try { lista = await tarea; }
        catch { lista = []; }
        if (IsDisposed) return;

        if (lista.Count == 0)
        {
            _estadoCalendario.Text = "No hay reuniones en tu calendario hoy ni en las próximas 24 horas.";
            return;
        }
        _estadoCalendario.Text = lista[0].Probable
            ? "Reuniones de tu calendario (haz clic en la que estás grabando):"
            : "Ahora no tienes ninguna reunión. Las más cercanas (haz clic para usar su nombre):";
        _reuniones.Items.AddRange(lista.Cast<object>().ToArray());
        _reuniones.Height = _reuniones.ItemHeight * Math.Min(lista.Count, 6) + 4;
        _reuniones.Visible = true;

        // Si hay una reunión en curso, se propone como título (sin pisar lo que ya se haya escrito).
        if (lista[0].Probable && !_escritoAMano)
        {
            _reuniones.SelectedIndex = 0;
            Rellenar(lista[0].Titulo);
        }
    }

    private void Elegir(bool guardar)
    {
        if (_reuniones.SelectedItem is not Reunion r) return;
        Rellenar(r.Titulo);
        _escritoAMano = false;
        if (guardar) Aceptar();
    }

    private void Rellenar(string titulo)
    {
        _rellenando = true;
        _texto.Text = titulo;
        _texto.SelectAll();
        _rellenando = false;
    }

    /// <summary>Esquina inferior derecha, encima del reloj.</summary>
    private void Colocar()
    {
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(area.Right - Width - 12, area.Bottom - Height - 12);
    }

    private void Aceptar()
    {
        Aceptado?.Invoke(TextoActual);
        Close();
    }
}
