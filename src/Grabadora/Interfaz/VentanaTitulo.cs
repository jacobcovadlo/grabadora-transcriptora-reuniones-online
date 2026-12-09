namespace Grabadora.Interfaz;

/// <summary>Ventanita para poner título a la grabación. No bloquea: se graba desde el primer segundo.</summary>
public sealed class VentanaTitulo : Form
{
    private readonly TextBox _texto = new() { Font = new Font("Segoe UI", 11) };

    public event Action<string>? Aceptado;

    public VentanaTitulo(bool recordarConsentimiento)
    {
        Text = "Grabando — título de la reunión";
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        Font = new Font("Segoe UI", 9);
        ClientSize = new Size(420, recordarConsentimiento ? 128 : 104);

        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(area.Right - Width - 12, area.Bottom - Height - 12);

        var ayuda = new Label
        {
            Location = new Point(12, 10), AutoSize = true,
            Text = "Título (opcional). Enter para guardar, Esc para dejarlo sin título.",
        };
        _texto.SetBounds(12, 32, 396, 28);
        var boton = new Button { Text = "Guardar", Location = new Point(318, 68), Size = new Size(90, 28) };
        boton.Click += (_, _) => Aceptar();
        var aviso = new Label
        {
            Location = new Point(12, 102), AutoSize = true, ForeColor = Color.FromArgb(180, 83, 9),
            Text = "Recuerda avisar de que estás grabando.",
            Visible = recordarConsentimiento,
        };

        Controls.AddRange([ayuda, _texto, boton, aviso]);
        AcceptButton = boton;
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Shown += (_, _) => { Activate(); _texto.Focus(); };
    }

    public string TextoActual => _texto.Text.Trim();

    private void Aceptar()
    {
        Aceptado?.Invoke(TextoActual);
        Close();
    }
}
