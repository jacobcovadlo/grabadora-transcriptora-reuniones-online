using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Grabadora.Base;

namespace Grabadora.Transcripcion;

public sealed record Linea(double Inicio, string Hablante, string Texto);

public sealed record Transcripcion(List<Linea> Lineas, double Coste, string? Idioma, string Modelo, string? Yo = null);

/// <summary>
/// Transcribe una grabación: separa los dos canales, quita silencios, envía los
/// paquetes al servicio y junta el resultado en orden con el nombre del usuario y "Otros".
/// </summary>
public sealed partial class Transcriptor(ITranscriptionProvider proveedor, string? idioma, string yo = "Yo")
{
    public const string Otros = "Otros";
    private const double SegundosPorPaquete = 240; // OpenRouter corta cada petición a los ~60 s de proceso
    private const int PeticionesEnParalelo = 4;

    // Frases que Whisper se inventa en tramos sin voz (vienen de subtítulos de YouTube).
    [GeneratedRegex(@"subt[ií]tulos? (realizados|creados|hechos) por|amara\.org|gracias por ver( el v[ií]deo)?|suscr[ií]bete|no olvides suscribirte|thanks? for watching|^\W*(m[uú]sica|aplausos|risas)\W*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex Alucinacion();

    public async Task<Transcripcion> TranscribirAsync(string carpeta, IProgress<string>? progreso, CancellationToken ct)
    {
        // 1. Prepara los paquetes de cada canal (trozo a trozo, para no cargar horas de audio en memoria).
        var trabajos = new List<(string Hablante, Paquete Paquete)>();
        double voz = 0, total = 0;
        foreach (var (inicio, micro, sistema) in Audio.LeerTrozos(carpeta))
        {
            foreach (var (hablante, senal) in new[] { (yo, micro), (Otros, sistema) })
            {
                var tramos = Audio.TramosConVoz(senal, inicio);
                voz += tramos.Sum(t => t.Muestras.Length) / (double)Audio.Frecuencia;
                trabajos.AddRange(Audio.Empaquetar(tramos, SegundosPorPaquete).Select(p => (hablante, p)));
            }
            total += micro.Length / (double)Audio.Frecuencia;
        }
        Registro.Info($"Transcribiendo {Path.GetFileName(carpeta)}: {total / 60:F1} min, {voz / 60:F1} min con voz (sumando canales), {trabajos.Count} peticiones a {proveedor.Nombre}");

        // 2. Envía en paralelo.
        var lineas = new List<Linea>();
        double coste = 0;
        string? idiomaDetectado = null;
        int hechas = 0;
        using var limite = new SemaphoreSlim(PeticionesEnParalelo);
        var tareas = trabajos.Select(async trabajo =>
        {
            await limite.WaitAsync(ct);
            try
            {
                var r = await proveedor.TranscribirAsync(Audio.AWav(trabajo.Paquete.Audio), idioma, ct);
                lock (lineas)
                {
                    coste += r.Coste;
                    idiomaDetectado ??= r.Idioma;
                    lineas.AddRange(r.Segmentos
                        .Where(s => !Alucinacion().IsMatch(s.Texto))
                        .Select(s => new Linea(trabajo.Paquete.ATiempoReal(s.Inicio), trabajo.Hablante, s.Texto)));
                    hechas++;
                    progreso?.Report($"Transcribiendo… {hechas}/{trabajos.Count}");
                }
            }
            finally { limite.Release(); }
        });
        await Task.WhenAll(tareas);

        // 3. Ordena, quita repeticiones y el eco de los altavoces que entra por el micrófono.
        var ordenadas = lineas.OrderBy(l => l.Inicio).ToList();
        var limpias = QuitarRepeticiones(QuitarEco(ordenadas, yo));
        return new Transcripcion(limpias, coste, idioma ?? idiomaDetectado, proveedor.Nombre, yo);
    }

    /// <summary>
    /// Sin cascos, el micrófono también capta a los demás por los altavoces. Si una frase de
    /// quien graba se parece mucho a una de "Otros" dicha a la vez, es eco y se descarta.
    /// </summary>
    public static List<Linea> QuitarEco(List<Linea> lineas, string yo)
    {
        var otros = lineas.Where(l => l.Hablante == Otros).ToList();
        return lineas.Where(l =>
        {
            if (l.Hablante != yo) return true;
            var mias = Palabras(l.Texto);
            if (mias.Count == 0) return false;
            return !otros.Any(o =>
            {
                double dt = Math.Abs(o.Inicio - l.Inicio);
                var suyas = Palabras(o.Texto);
                // Frases cortas ("Sí", "Vale, perfecto"): solo es eco si son idénticas y casi a la vez.
                if (mias.Count < 3) return dt < 2 && mias.SetEquals(suyas);
                return dt < 5 && Contenido(mias, suyas) >= 0.6;
            });
        }).ToList();
    }

    private static List<Linea> QuitarRepeticiones(List<Linea> lineas)
    {
        var salida = new List<Linea>();
        foreach (var l in lineas)
        {
            var anterior = salida.LastOrDefault(x => x.Hablante == l.Hablante);
            if (anterior is not null && anterior.Texto == l.Texto && l.Inicio - anterior.Inicio < 30) continue;
            salida.Add(l);
        }
        return salida;
    }

    /// <summary>Qué parte de las palabras de <paramref name="mias"/> aparece en <paramref name="suyas"/> (0 a 1).</summary>
    private static double Contenido(HashSet<string> mias, HashSet<string> suyas) =>
        mias.Count == 0 ? 0 : mias.Count(suyas.Contains) / (double)mias.Count;

    private static HashSet<string> Palabras(string texto)
    {
        var sinTildes = new StringBuilder();
        foreach (var c in texto.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sinTildes.Append(char.IsLetterOrDigit(c) ? c : ' ');
        return sinTildes.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    }
}
