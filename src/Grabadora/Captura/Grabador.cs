using System.Diagnostics;
using Grabadora.Base;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Grabadora.Captura;

/// <summary>
/// Graba a la vez el micrófono (canal izquierdo) y el sonido del PC (canal derecho)
/// en WAV estéreo de 16 kHz, en trozos de 5 minutos que se van escribiendo a disco
/// para no perder nada si la app o el PC se caen.
/// </summary>
public sealed class Grabador : IDisposable
{
    public const int SegundosPorTrozo = 300;
    private const double UmbralSilencioDb = -55;
    private const int SegundosAvisoSilencio = 60;

    private readonly string _carpeta;
    private readonly CanalCaptura _micro;
    private readonly CanalCaptura _sistema;
    private readonly MMDeviceEnumerator _enumerador = new();
    private readonly MMDeviceNotificationClient _avisos;
    private readonly Thread _hilo;
    private readonly Stopwatch _reloj = new();
    private volatile bool _parar;
    private WaveFileWriter? _trozo;
    private int _numeroTrozo;
    private long _marcosEscritos;
    private long _marcosEnTrozo;
    private readonly bool _microPredeterminado;

    // Aviso de silencio: momento (en marcos) en que se oyó algo por última vez en cada canal.
    private long _ultimoSonidoMicro, _ultimoSonidoSistema;
    private bool _avisadoMicro, _avisadoSistema;

    /// <summary>Se lanza una vez por canal si lleva 60 s sin oírse nada. El texto va para el usuario.</summary>
    public event Action<string>? Silencio;

    public Grabador(string carpeta, string microfonoId)
    {
        _carpeta = carpeta;
        Directory.CreateDirectory(carpeta);
        _microPredeterminado = string.IsNullOrEmpty(microfonoId);

        _micro = new CanalCaptura("Micrófono", () =>
        {
            var dispositivo = ObtenerMicro(microfonoId);
            return (new WasapiCapture(dispositivo, true, 50), dispositivo.FriendlyName);
        });
        _sistema = new CanalCaptura("Sistema", () =>
        {
            var dispositivo = _enumerador.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return (new WasapiLoopbackCapture(dispositivo), dispositivo.FriendlyName);
        });

        _avisos = _enumerador.CreateNotificationClient(false);
        _avisos.DefaultDeviceChanged += AlCambiarDispositivo;

        _hilo = new Thread(Bucle) { IsBackground = true, Name = "Mezclador", Priority = ThreadPriority.AboveNormal };
    }

    public TimeSpan Duracion => TimeSpan.FromSeconds((double)Interlocked.Read(ref _marcosEscritos) / CanalCaptura.Frecuencia);
    public string DispositivoMicro => _micro.Dispositivo;
    public string DispositivoSistema => _sistema.Dispositivo;

    public void Iniciar()
    {
        _micro.Iniciar();
        _sistema.Iniciar();
        _reloj.Start();
        _hilo.Start();
    }

    public void Detener()
    {
        _parar = true;
        _hilo.Join(TimeSpan.FromSeconds(5));
        _micro.Detener();
        _sistema.Detener();
        CerrarTrozo();
    }

    public void Dispose()
    {
        if (!_parar) Detener();
        _avisos.Dispose();
        _micro.Dispose();
        _sistema.Dispose();
        _enumerador.Dispose();
    }

    /// <summary>Lista de micrófonos activos (id, nombre) para los ajustes.</summary>
    public static List<(string Id, string Nombre)> Microfonos()
    {
        using var e = new MMDeviceEnumerator();
        return e.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
            .Select(d => (d.ID, d.FriendlyName)).ToList();
    }

    private MMDevice ObtenerMicro(string id)
    {
        if (!string.IsNullOrEmpty(id))
        {
            try
            {
                var d = _enumerador.GetDevice(id);
                if (d.State == DeviceState.Active) return d;
            }
            catch { /* ya no existe: se usa el predeterminado */ }
            Registro.Info("El micrófono elegido no está disponible; se usa el predeterminado");
        }
        return _enumerador.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
    }

    private void AlCambiarDispositivo(object? sender, DefaultDeviceChangedEventArgs e)
    {
        if (_parar || e.Role != Role.Multimedia && e.Role != Role.Communications) return;
        // Se reinicia fuera del hilo de notificaciones de Windows (no se puede crear captura desde ahí).
        if (e.Flow == DataFlow.Render && e.Role == Role.Multimedia)
            ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(300); if (!_parar) _sistema.Reiniciar(); });
        else if (e.Flow == DataFlow.Capture && e.Role == Role.Communications && _microPredeterminado)
            ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(300); if (!_parar) _micro.Reiniciar(); });
    }

    /// <summary>
    /// Cada 100 ms calcula cuántas muestras deberían haberse grabado según el reloj
    /// real y lee exactamente esas de cada canal (rellenando con silencio si falta
    /// algo). Así los dos canales quedan alineados aunque los dispositivos tengan
    /// relojes distintos o el sonido del PC no emita nada.
    /// </summary>
    private void Bucle()
    {
        var micro = new float[CanalCaptura.Frecuencia];
        var sistema = new float[CanalCaptura.Frecuencia];
        var intercalado = new short[CanalCaptura.Frecuencia * 2];
        var ultimoVolcado = Stopwatch.StartNew();
        AbrirTrozo();

        while (true)
        {
            bool ultimaVuelta = _parar;
            long objetivo = (long)(_reloj.Elapsed.TotalSeconds * CanalCaptura.Frecuencia);
            int necesarios = (int)Math.Min(objetivo - _marcosEscritos, micro.Length);

            if (necesarios > 0)
            {
                var m = micro.AsSpan(0, necesarios);
                var s = sistema.AsSpan(0, necesarios);
                m[_micro.Leer(m)..].Clear();
                s[_sistema.Leer(s)..].Clear();
                _micro.RecortarExceso();
                _sistema.RecortarExceso();

                ComprobarSilencio(m, s);
                Escribir(m, s, intercalado);
            }

            if (ultimoVolcado.ElapsedMilliseconds >= 1000)
            {
                _trozo?.Flush(); // actualiza la cabecera: el WAV es válido aunque se corte la luz
                ultimoVolcado.Restart();
            }

            if (ultimaVuelta) break;
            Thread.Sleep(100);
        }
    }

    private void Escribir(Span<float> micro, Span<float> sistema, short[] intercalado)
    {
        int pos = 0;
        while (pos < micro.Length)
        {
            if (_marcosEnTrozo >= SegundosPorTrozo * CanalCaptura.Frecuencia)
            {
                CerrarTrozo();
                AbrirTrozo();
            }
            int n = (int)Math.Min(micro.Length - pos, SegundosPorTrozo * CanalCaptura.Frecuencia - _marcosEnTrozo);
            for (int i = 0; i < n; i++)
            {
                intercalado[2 * i] = AShort(micro[pos + i]);
                intercalado[2 * i + 1] = AShort(sistema[pos + i]);
            }
            _trozo!.WriteSamples(intercalado, 0, n * 2);
            _marcosEnTrozo += n;
            Interlocked.Add(ref _marcosEscritos, n);
            pos += n;
        }
    }

    private void ComprobarSilencio(Span<float> micro, Span<float> sistema)
    {
        if (Db(micro) > UmbralSilencioDb) _ultimoSonidoMicro = _marcosEscritos;
        if (Db(sistema) > UmbralSilencioDb) _ultimoSonidoSistema = _marcosEscritos;
        long limite = SegundosAvisoSilencio * CanalCaptura.Frecuencia;

        if (!_avisadoMicro && _marcosEscritos - _ultimoSonidoMicro > limite)
        {
            _avisadoMicro = true;
            Registro.Info("Aviso: el micrófono lleva 60 s en silencio");
            Silencio?.Invoke("No se oye el micrófono. ¿Está silenciado o es el que toca?");
        }
        if (!_avisadoSistema && _marcosEscritos - _ultimoSonidoSistema > limite)
        {
            _avisadoSistema = true;
            Registro.Info("Aviso: el sonido del sistema lleva 60 s en silencio");
            Silencio?.Invoke("No se oye el audio del sistema. ¿La llamada suena por este PC?");
        }
    }

    private void AbrirTrozo()
    {
        _numeroTrozo++;
        var ruta = Path.Combine(_carpeta, $"trozo_{_numeroTrozo:D4}.wav");
        _trozo = new WaveFileWriter(ruta, new WaveFormat(CanalCaptura.Frecuencia, 16, 2));
        _marcosEnTrozo = 0;
    }

    private void CerrarTrozo()
    {
        _trozo?.Dispose();
        _trozo = null;
    }

    private static short AShort(float v) => (short)(Math.Clamp(v, -1f, 1f) * 32767);

    private static double Db(Span<float> muestras)
    {
        if (muestras.Length == 0) return -120;
        double suma = 0;
        foreach (var v in muestras) suma += v * v;
        return 10 * Math.Log10(suma / muestras.Length + 1e-12);
    }
}
