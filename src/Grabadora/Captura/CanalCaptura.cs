using Grabadora.Base;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Grabadora.Captura;

/// <summary>
/// Una fuente de audio (micrófono o sonido del sistema) convertida a mono 16 kHz.
/// Recibe el audio del dispositivo en su formato original, lo pasa a mono y lo deja
/// en un búfer; el mezclador lo lee ya remuestreado. Se puede reiniciar con otro
/// dispositivo a mitad de grabación sin perder lo ya grabado.
/// </summary>
public sealed class CanalCaptura : IDisposable
{
    public const int Frecuencia = 16_000;

    private readonly string _nombre;
    private readonly Func<(IWaveIn Captura, string Dispositivo)> _crearCaptura;
    private readonly object _cerrojo = new();
    private IWaveIn? _captura;
    private BuferMono? _bufer;
    private ISampleProvider? _remuestreado;
    private volatile bool _detenido;

    public CanalCaptura(string nombre, Func<(IWaveIn Captura, string Dispositivo)> crearCaptura)
    {
        _nombre = nombre;
        _crearCaptura = crearCaptura;
    }

    public string Dispositivo { get; private set; } = "";

    public void Iniciar()
    {
        lock (_cerrojo)
        {
            _detenido = false;
            var (captura, dispositivo) = _crearCaptura();
            var formato = captura.WaveFormat;
            _bufer = new BuferMono(formato.SampleRate);
            _remuestreado = formato.SampleRate == Frecuencia
                ? _bufer
                : new WdlResamplingSampleProvider(_bufer, Frecuencia);
            captura.DataAvailable += AlRecibir;
            captura.RecordingStopped += AlDetenerse;
            captura.StartRecording();
            _captura = captura;
            Dispositivo = dispositivo;
            Registro.Info($"{_nombre}: capturando de «{Dispositivo}» ({formato.SampleRate} Hz, {formato.Channels} canales, {formato.Encoding})");
        }
    }

    /// <summary>Cambia de dispositivo (p. ej. al conectar unos cascos Bluetooth).</summary>
    public void Reiniciar()
    {
        Registro.Info($"{_nombre}: reiniciando captura por cambio de dispositivo");
        Detener();
        try { Iniciar(); }
        catch (Exception e) { Registro.Error($"{_nombre}: no se pudo reiniciar la captura", e); }
    }

    /// <summary>Lee hasta <paramref name="destino"/>.Length muestras a 16 kHz; devuelve cuántas había.</summary>
    public int Leer(Span<float> destino)
    {
        lock (_cerrojo)
        {
            if (_remuestreado is null) return 0;
            int total = 0;
            while (total < destino.Length)
            {
                int n = _remuestreado.Read(destino[total..]);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }
    }

    /// <summary>
    /// Corrige la deriva de reloj: si el dispositivo ha acumulado más audio del que
    /// el mezclador consume (relojes distintos), se descarta el sobrante.
    /// </summary>
    public void RecortarExceso(double maxSegundos = 0.3, double dejarSegundos = 0.1)
    {
        lock (_cerrojo) _bufer?.Recortar(maxSegundos, dejarSegundos);
    }

    public void Detener()
    {
        lock (_cerrojo)
        {
            _detenido = true;
            if (_captura is null) return;
            _captura.DataAvailable -= AlRecibir;
            _captura.RecordingStopped -= AlDetenerse;
            try { _captura.StopRecording(); } catch { /* ya parado */ }
            _captura.Dispose();
            _captura = null;
        }
    }

    public void Dispose() => Detener();

    private void AlRecibir(object? sender, WaveInEventArgs e)
    {
        if (sender is IWaveIn captura)
            _bufer?.Escribir(e.Buffer.AsSpan(0, e.BytesRecorded), captura.WaveFormat);
    }

    private void AlDetenerse(object? sender, StoppedEventArgs e)
    {
        if (_detenido) return;
        // Se ha parado sola: normalmente el dispositivo ha desaparecido.
        Registro.Error($"{_nombre}: la captura se ha detenido sola", e.Exception);
        ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(500); if (!_detenido) Reiniciar(); });
    }

    /// <summary>Búfer circular de muestras mono a la frecuencia del dispositivo.</summary>
    private sealed class BuferMono : ISampleProvider
    {
        private readonly float[] _datos;
        private int _inicio, _cantidad;
        private readonly object _cerrojo = new();

        public BuferMono(int frecuencia)
        {
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(frecuencia, 1);
            _datos = new float[frecuencia * 10]; // 10 s de margen
        }

        public WaveFormat WaveFormat { get; }

        public void Escribir(ReadOnlySpan<byte> bytes, WaveFormat formato)
        {
            int canales = formato.Channels;
            int bytesMuestra = formato.BitsPerSample / 8;
            if (canales <= 0 || bytesMuestra <= 0) return;
            bool flotante = EsFlotante(formato);
            int marcos = bytes.Length / (bytesMuestra * canales);
            lock (_cerrojo)
            {
                for (int i = 0; i < marcos; i++)
                {
                    float suma = 0;
                    for (int c = 0; c < canales; c++)
                        suma += LeerMuestra(bytes, (i * canales + c) * bytesMuestra, formato.BitsPerSample, flotante);
                    Poner(suma / canales);
                }
            }
        }

        public int Read(Span<float> destino)
        {
            lock (_cerrojo)
            {
                int n = Math.Min(destino.Length, _cantidad);
                for (int i = 0; i < n; i++)
                    destino[i] = _datos[(_inicio + i) % _datos.Length];
                _inicio = (_inicio + n) % _datos.Length;
                _cantidad -= n;
                return n;
            }
        }

        public void Recortar(double maxSegundos, double dejarSegundos)
        {
            lock (_cerrojo)
            {
                int max = (int)(maxSegundos * WaveFormat.SampleRate);
                if (_cantidad <= max) return;
                int quitar = _cantidad - (int)(dejarSegundos * WaveFormat.SampleRate);
                _inicio = (_inicio + quitar) % _datos.Length;
                _cantidad -= quitar;
            }
        }

        private void Poner(float muestra)
        {
            int fin = (_inicio + _cantidad) % _datos.Length;
            _datos[fin] = muestra;
            if (_cantidad < _datos.Length) _cantidad++;
            else _inicio = (_inicio + 1) % _datos.Length; // lleno: se pierde lo más antiguo
        }

        private static bool EsFlotante(WaveFormat f) =>
            f.Encoding == WaveFormatEncoding.IeeeFloat
            || (f is WaveFormatExtensible ext && ext.SubFormat == AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);

        private static float LeerMuestra(ReadOnlySpan<byte> b, int pos, int bits, bool flotante) => bits switch
        {
            32 when flotante => BitConverter.ToSingle(b.Slice(pos, 4)),
            32 => BitConverter.ToInt32(b.Slice(pos, 4)) / 2147483648f,
            24 => ((b[pos] << 8 | b[pos + 1] << 16 | b[pos + 2] << 24) >> 8) / 8388608f,
            16 => BitConverter.ToInt16(b.Slice(pos, 2)) / 32768f,
            _ => 0f,
        };
    }
}
