using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Grabadora.Interfaz;

/// <summary>Iconos de la bandeja dibujados en código: gris en reposo, rojo grabando, azul procesando.</summary>
public static class Iconos
{
    public static readonly Icon Reposo = Crear(Color.FromArgb(120, 120, 120), false);
    public static readonly Icon Grabando = Crear(Color.FromArgb(220, 38, 38), true);
    public static readonly Icon Procesando = Crear(Color.FromArgb(37, 99, 235), false);

    private static Icon Crear(Color color, bool punto)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var relleno = new SolidBrush(color);
            g.FillEllipse(relleno, 1, 1, 30, 30);

            // Micrófono blanco.
            using var blanco = new SolidBrush(Color.White);
            using var trazo = new Pen(Color.White, 2.5f);
            g.FillRectangle(blanco, 12, 6, 8, 12);
            g.FillEllipse(blanco, 12, 3, 8, 7);
            g.FillEllipse(blanco, 12, 14, 8, 7);
            g.DrawArc(trazo, 8, 9, 16, 14, 0, 180);
            g.DrawLine(trazo, 16, 23, 16, 27);
            g.DrawLine(trazo, 12, 27, 20, 27);

            if (punto)
            {
                using var borde = new Pen(Color.White, 1.5f);
                g.FillEllipse(relleno, 21, 0, 10, 10);
                g.DrawEllipse(borde, 21, 0, 10, 10);
            }
        }
        var handle = bmp.GetHicon();
        var icono = (Icon)Icon.FromHandle(handle).Clone();
        DestroyIcon(handle);
        return icono;
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}
