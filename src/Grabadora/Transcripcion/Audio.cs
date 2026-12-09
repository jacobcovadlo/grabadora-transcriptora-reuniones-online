using NAudio.Wave;

namespace Grabadora.Transcripcion;

/// <summary>Un tramo con voz: en qué segundo real empieza y sus muestras (mono, 16 kHz).</summary>
public sealed record Tramo(double Inicio, float[] Muestras);

/// <summary>Lo que se manda en una petición: tramos pegados y cómo volver al tiempo real.</summary>
public sealed record Paquete(float[] Audio, List<(double EnPaquete, double Real, double Duracion)> Mapa)
{
    public double ATiempoReal(double t)
    {
        for (int i = Mapa.Count - 1; i >= 0; i--)
        {
            var (enPaquete, real, duracion) = Mapa[i];
            if (t >= enPaquete) return real + Math.Min(t - enPaquete, duracion);
        }
        return Mapa.Count > 0 ? Mapa[0].Real : 0;
    }
}

/// <summary>Lectura de los trozos grabados, detección de voz y preparación de peticiones.</summary>
public static class Audio
{
    public const int Frecuencia = 16_000;

    /// <summary>Los trozos de una grabación, en orden, con su segundo de inicio y los dos canales.</summary>
    public static IEnumerable<(double Inicio, float[] Micro, float[] Sistema)> LeerTrozos(string carpeta)
    {
        double inicio = 0;
        foreach (var ruta in Directory.GetFiles(carpeta, "trozo_*.wav").Order(StringComparer.Ordinal))
        {
            float[] micro, sistema;
            try
            {
                using var lector = new WaveFileReader(ruta);
                var bytes = new byte[lector.Length];
                int leidos = lector.Read(bytes, 0, bytes.Length);
                int marcos = leidos / 4; // estéreo, 16 bits
                micro = new float[marcos];
                sistema = new float[marcos];
                for (int i = 0; i < marcos; i++)
                {
                    micro[i] = BitConverter.ToInt16(bytes, i * 4) / 32768f;
                    sistema[i] = BitConverter.ToInt16(bytes, i * 4 + 2) / 32768f;
                }
            }
            catch (Exception e)
            {
                Base.Registro.Error($"No se pudo leer {Path.GetFileName(ruta)}; se salta", e);
                continue;
            }
            yield return (inicio, micro, sistema);
            inicio += (double)micro.Length / Frecuencia;
        }
    }

    /// <summary>Segundos totales grabados en la carpeta (sin leer el audio entero).</summary>
    public static double Duracion(string carpeta) =>
        Directory.GetFiles(carpeta, "trozo_*.wav").Sum(r =>
        {
            try { using var l = new WaveFileReader(r); return l.TotalTime.TotalSeconds; }
            catch { return 0; }
        });

    /// <summary>
    /// Detección de voz por energía: quita los silencios para que Whisper no se invente
    /// texto ("Gracias por ver el vídeo"…) y para no pagar por segundos vacíos.
    /// </summary>
    public static List<Tramo> TramosConVoz(float[] senal, double desfase,
        double margenS = 0.3, double huecoMaxS = 1.0, double minS = 0.4)
    {
        const double marcoS = 0.03;
        int marco = (int)(marcoS * Frecuencia);
        int n = senal.Length / marco;
        var tramos = new List<Tramo>();
        if (n == 0) return tramos;

        var db = new double[n];
        for (int i = 0; i < n; i++)
        {
            double suma = 0;
            for (int j = i * marco; j < (i + 1) * marco; j++) suma += senal[j] * senal[j];
            db[i] = 20 * Math.Log10(Math.Sqrt(suma / marco) + 1e-9);
        }
        var ordenados = (double[])db.Clone();
        Array.Sort(ordenados);
        double suelo = ordenados[(int)(n * 0.1)];
        double umbral = Math.Max(suelo + 12, -50);

        int hueco = (int)(huecoMaxS / marcoS), margen = (int)(margenS / marcoS);
        int? ini = null;
        int fin = 0;
        void Cerrar()
        {
            if (ini is null) return;
            int a = Math.Max(0, ini.Value - margen), b = Math.Min(n, fin + 1 + margen);
            if ((b - a) * marcoS >= minS)
                tramos.Add(new Tramo(desfase + (double)a * marco / Frecuencia, senal[(a * marco)..(b * marco)]));
            ini = null;
        }
        for (int i = 0; i < n; i++)
        {
            if (db[i] <= umbral) continue;
            if (ini is not null && i - fin > hueco) Cerrar();
            ini ??= i;
            fin = i;
        }
        Cerrar();
        return tramos;
    }

    /// <summary>Junta tramos en paquetes de hasta <paramref name="maxS"/> segundos, con 0,5 s de silencio entre medias.</summary>
    public static List<Paquete> Empaquetar(IEnumerable<Tramo> tramos, double maxS)
    {
        int max = (int)(maxS * Frecuencia);
        int pausa = Frecuencia / 2;
        var paquetes = new List<Paquete>();
        var actual = new List<float>();
        var mapa = new List<(double, double, double)>();

        void Cerrar()
        {
            if (actual.Count > 0) paquetes.Add(new Paquete(actual.ToArray(), mapa));
            actual = new List<float>();
            mapa = new List<(double, double, double)>();
        }

        foreach (var tramo in tramos)
        {
            for (int desde = 0; desde < tramo.Muestras.Length; desde += max)
            {
                int largo = Math.Min(max, tramo.Muestras.Length - desde);
                if (actual.Count + largo > max) Cerrar();
                mapa.Add(((double)actual.Count / Frecuencia, tramo.Inicio + (double)desde / Frecuencia, (double)largo / Frecuencia));
                actual.AddRange(tramo.Muestras.AsSpan(desde, largo));
                actual.AddRange(new float[pausa]);
            }
        }
        Cerrar();
        return paquetes;
    }

    /// <summary>WAV mono 16 kHz de 16 bits en memoria.</summary>
    public static byte[] AWav(float[] audio)
    {
        using var ms = new MemoryStream();
        using (var w = new WaveFileWriter(ms, new WaveFormat(Frecuencia, 16, 1)))
        {
            var s = new short[audio.Length];
            for (int i = 0; i < audio.Length; i++) s[i] = (short)(Math.Clamp(audio[i], -1f, 1f) * 32767);
            w.WriteSamples(s, 0, s.Length);
        }
        return ms.ToArray();
    }
}
