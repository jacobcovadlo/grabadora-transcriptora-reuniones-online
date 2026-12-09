using System.Runtime.InteropServices;

namespace Grabadora.Interfaz;

/// <summary>Atajo de teclado que funciona aunque la app no tenga el foco (p. ej. Ctrl+Alt+R).</summary>
public sealed class AtajoGlobal : NativeWindow, IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int Id = 0x5247;
    private bool _registrado;

    public event Action? Pulsado;

    public AtajoGlobal() => CreateHandle(new CreateParams());

    /// <summary>Registra el atajo. Devuelve false si el texto no es válido o lo usa otra app.</summary>
    public bool Registrar(string texto)
    {
        Quitar();
        if (!Interpretar(texto, out var mods, out var tecla)) return false;
        _registrado = RegisterHotKey(Handle, Id, mods | 0x4000 /* MOD_NOREPEAT */, (uint)tecla);
        return _registrado;
    }

    public static bool Interpretar(string texto, out uint modificadores, out Keys tecla)
    {
        modificadores = 0;
        tecla = Keys.None;
        foreach (var parte in texto.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (parte.ToLowerInvariant())
            {
                case "ctrl" or "control": modificadores |= 0x2; break;
                case "alt": modificadores |= 0x1; break;
                case "shift" or "mayús" or "mayus": modificadores |= 0x4; break;
                case "win": modificadores |= 0x8; break;
                default:
                    // "1" sería un valor numérico del enum (botón del ratón): se convierte a la tecla D1.
                    var nombre = parte.Length == 1 && char.IsDigit(parte[0]) ? "D" + parte : parte;
                    if (!Enum.TryParse(nombre, true, out tecla) || int.TryParse(nombre, out _)) return false;
                    break;
            }
        }
        return tecla != Keys.None && modificadores != 0;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey && m.WParam == Id) Pulsado?.Invoke();
        base.WndProc(ref m);
    }

    private void Quitar()
    {
        if (_registrado) UnregisterHotKey(Handle, Id);
        _registrado = false;
    }

    public void Dispose()
    {
        Quitar();
        DestroyHandle();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
