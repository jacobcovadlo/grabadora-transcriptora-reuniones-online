using System.Diagnostics;
using Grabadora.Cola;
using Grabadora.Drive;

namespace Grabadora.Interfaz;

/// <summary>Últimas grabaciones con su estado y el enlace al Doc de Drive.</summary>
public sealed class VentanaHistorial : Form
{
    private readonly Procesador _procesador;
    private readonly DataGridView _tabla = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = SystemColors.Window,
        BorderStyle = BorderStyle.None,
    };
    private readonly Label _detalle = new() { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(6), AutoEllipsis = true };
    private readonly Button _abrir = new() { Text = "Abrir Doc", Width = 100 };
    private readonly Button _reintentar = new() { Text = "Reintentar", Width = 100 };
    private readonly Button _titulo = new() { Text = "Cambiar título", Width = 110 };
    private readonly Button _carpeta = new() { Text = "Abrir carpeta", Width = 110 };
    private List<Grabacion> _filas = [];

    public VentanaHistorial(Procesador procesador)
    {
        _procesador = procesador;
        Text = "Grabadora — historial";
        Width = 900;
        Height = 500;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9);
        Icon = Iconos.Reposo;

        _tabla.Columns.Add("fecha", "Fecha");
        _tabla.Columns.Add("titulo", "Título");
        _tabla.Columns.Add("duracion", "Duración");
        _tabla.Columns.Add("estado", "Estado");
        _tabla.Columns.Add("coste", "Coste");
        _tabla.Columns["fecha"]!.FillWeight = 22;
        _tabla.Columns["titulo"]!.FillWeight = 48;
        _tabla.Columns["duracion"]!.FillWeight = 12;
        _tabla.Columns["estado"]!.FillWeight = 18;
        _tabla.Columns["coste"]!.FillWeight = 10;

        var botones = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(4) };
        botones.Controls.AddRange([_abrir, _reintentar, _titulo, _carpeta]);

        Controls.Add(_tabla);
        Controls.Add(_detalle);
        Controls.Add(botones);

        _tabla.SelectionChanged += (_, _) => ActualizarBotones();
        _tabla.CellDoubleClick += (_, _) => AbrirDoc();
        _abrir.Click += (_, _) => AbrirDoc();
        _reintentar.Click += (_, _) => { if (Seleccionada is { } g) _procesador.Reintentar(g.Id); };
        _titulo.Click += (_, _) => CambiarTitulo();
        _carpeta.Click += (_, _) =>
        {
            if (Seleccionada is { } g && Directory.Exists(g.Carpeta))
                Process.Start(new ProcessStartInfo("explorer.exe", g.Carpeta) { UseShellExecute = true });
        };

        _procesador.Cambio += AlCambiar;
        FormClosed += (_, _) => _procesador.Cambio -= AlCambiar;
        Refrescar();
    }

    private Grabacion? Seleccionada =>
        _tabla.SelectedRows.Count == 1 && _tabla.SelectedRows[0].Index < _filas.Count ? _filas[_tabla.SelectedRows[0].Index] : null;

    private void AlCambiar()
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(Refrescar);
    }

    public void Refrescar()
    {
        var idSeleccionado = Seleccionada?.Id;
        _filas = BaseDatos.Ultimas();
        _tabla.Rows.Clear();
        foreach (var g in _filas)
        {
            int i = _tabla.Rows.Add(
                g.Inicio.ToString("dd/MM/yyyy HH:mm"),
                Documento.TituloVisible(g),
                g.DuracionS > 0 ? Documento.Duracion(g.DuracionS) : "",
                Estado.Texto(g.Estado),
                g.Coste <= 0 ? "" : g.Coste < 0.01 ? "< 0,01 $" : $"{g.Coste:F2} $");
            if (g.Estado == Estado.Error) _tabla.Rows[i].DefaultCellStyle.ForeColor = Color.Firebrick;
            if (g.Id == idSeleccionado) _tabla.Rows[i].Selected = true;
        }
        ActualizarBotones();
    }

    private void ActualizarBotones()
    {
        var g = Seleccionada;
        _abrir.Enabled = g?.DriveUrl is not null;
        _reintentar.Enabled = g?.Estado == Estado.Error;
        _titulo.Enabled = g is not null && g.Estado is Estado.Grabando or Estado.Pendiente or Estado.Error;
        _carpeta.Enabled = g is not null && Directory.Exists(g.Carpeta);
        _detalle.Text = g switch
        {
            null => "",
            { Estado: Estado.Error } => $"Error: {g.Error}" + (g.ProximoIntento is { } p ? $"  ·  Próximo intento: {p:HH:mm}" : "  ·  Pulsa Reintentar."),
            { DriveUrl: not null } => g.DriveUrl,
            _ => $"Micrófono: {g.Microfono}  ·  Sistema: {g.Sistema}",
        };
    }

    private void AbrirDoc()
    {
        if (Seleccionada?.DriveUrl is { } url)
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void CambiarTitulo()
    {
        if (Seleccionada is not { } g) return;
        var nuevo = Microsoft.VisualBasic.Interaction.InputBox("Título de la reunión:", "Cambiar título", g.Titulo);
        if (string.IsNullOrWhiteSpace(nuevo)) return;
        var actual = BaseDatos.Obtener(g.Id);
        if (actual is null) return;
        actual.Titulo = nuevo.Trim();
        BaseDatos.Guardar(actual);
        Refrescar();
    }
}
