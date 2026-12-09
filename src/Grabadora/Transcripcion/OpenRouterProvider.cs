using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Grabadora.Base;

namespace Grabadora.Transcripcion;

/// <summary>Una frase con el segundo (dentro del audio enviado) en que empieza.</summary>
public sealed record Segmento(double Inicio, string Texto);

public sealed record ResultadoPeticion(List<Segmento> Segmentos, double Coste, string? Idioma);

/// <summary>Cualquier servicio de transcripción: recibe un WAV mono y devuelve frases con tiempos.</summary>
public interface ITranscriptionProvider
{
    string Nombre { get; }
    Task<ResultadoPeticion> TranscribirAsync(byte[] wav, string? idioma, CancellationToken ct);
}

/// <summary>Error que no se arregla reintentando (clave mala, sin saldo, modelo inexistente…).</summary>
public sealed class ErrorDefinitivo(string mensaje) : Exception(mensaje);

/// <summary>
/// Transcripción a través de OpenRouter (/api/v1/audio/transcriptions). El modelo se
/// elige en ajustes; por defecto Whisper large-v3. Se exige que el proveedor no guarde
/// el audio (zdr) ni lo use para entrenar.
/// </summary>
public sealed class OpenRouterProvider : ITranscriptionProvider
{
    private const string Url = "https://openrouter.ai/api/v1/audio/transcriptions";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(180) };

    private readonly string _clave;
    private readonly string _modelo;

    public OpenRouterProvider(string clave, string modelo)
    {
        _clave = clave;
        _modelo = modelo;
    }

    public string Nombre => _modelo;

    /// <summary>
    /// Comprueba una clave de OpenRouter. Devuelve si vale y un mensaje para la persona
    /// (con el saldo que le queda, si se puede saber).
    /// </summary>
    public static async Task<(bool Valida, string Mensaje)> ComprobarClaveAsync(string clave, CancellationToken ct)
    {
        clave = clave.Trim();
        if (!clave.StartsWith("sk-or-"))
            return (false, "Eso no parece una clave de OpenRouter: empiezan por «sk-or-».");
        try
        {
            using var pide = new HttpRequestMessage(HttpMethod.Get, "https://openrouter.ai/api/v1/credits");
            pide.Headers.Authorization = new AuthenticationHeaderValue("Bearer", clave);
            using var r = await Http.SendAsync(pide, ct);
            if (r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return (false, "OpenRouter dice que esa clave no es válida. Cópiala otra vez completa.");
            if (!r.IsSuccessStatusCode)
                return (true, "Clave guardada (no se pudo consultar el saldo ahora mismo).");
            var datos = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct))?["data"];
            double saldo = (datos?["total_credits"]?.GetValue<double>() ?? 0) - (datos?["total_usage"]?.GetValue<double>() ?? 0);
            return saldo <= 0.01
                ? (true, "Clave correcta, pero no tienes saldo. Añade algo de saldo en OpenRouter (con 5 $ hay para unas 100 horas de reuniones).")
                : (true, $"Clave correcta. Saldo disponible: {saldo:0.00} $ (≈ {saldo / 0.06:0} horas de reuniones).");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return (false, "No se pudo contactar con OpenRouter. ¿Hay conexión a internet?");
        }
    }

    public async Task<ResultadoPeticion> TranscribirAsync(byte[] wav, string? idioma, CancellationToken ct)
    {
        var granularidad = new List<string> { "segment", "word" };
        bool conTiempos = true;
        string ultimoError = "";

        for (int intento = 0; intento < 5; intento++)
        {
            var cuerpo = new JsonObject
            {
                ["model"] = _modelo,
                ["input_audio"] = new JsonObject { ["data"] = Convert.ToBase64String(wav), ["format"] = "wav" },
                ["temperature"] = 0,
                ["provider"] = new JsonObject { ["zdr"] = true, ["data_collection"] = "deny" },
            };
            if (conTiempos)
            {
                cuerpo["response_format"] = "verbose_json";
                cuerpo["timestamp_granularities"] = new JsonArray(granularidad.Select(g => (JsonNode)g).ToArray());
            }
            if (idioma is not null) cuerpo["language"] = idioma;

            using var peticion = new HttpRequestMessage(HttpMethod.Post, Url)
            {
                Content = new StringContent(cuerpo.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            peticion.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _clave);
            peticion.Headers.Add("X-Title", "Grabadora de reuniones");

            try
            {
                using var respuesta = await Http.SendAsync(peticion, ct);
                var texto = await respuesta.Content.ReadAsStringAsync(ct);
                if (respuesta.IsSuccessStatusCode)
                    return Interpretar(JsonNode.Parse(texto)!);

                ultimoError = $"HTTP {(int)respuesta.StatusCode}: {Recortar(texto)}";
                var codigo = respuesta.StatusCode;

                // Algunos modelos no dan tiempos por palabra, o no dan tiempos en absoluto.
                if (codigo == HttpStatusCode.BadRequest && texto.Contains("word", StringComparison.OrdinalIgnoreCase) && granularidad.Contains("word"))
                { granularidad.Remove("word"); intento--; continue; }
                if (codigo == HttpStatusCode.BadRequest && texto.Contains("verbose_json") && conTiempos)
                { conTiempos = false; intento--; continue; }

                if (codigo is HttpStatusCode.Unauthorized or HttpStatusCode.PaymentRequired or HttpStatusCode.Forbidden
                    or HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
                    throw new ErrorDefinitivo(Explicar(codigo, texto));
            }
            catch (HttpRequestException e) { ultimoError = "Sin conexión: " + e.Message; }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { ultimoError = "Tiempo de espera agotado"; }

            Registro.Info($"OpenRouter ({_modelo}) intento {intento + 1} falló: {ultimoError}");
            await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, intento + 1)), ct);
        }
        throw new Exception(ultimoError);
    }

    private static ResultadoPeticion Interpretar(JsonNode r)
    {
        var segmentos = new List<Segmento>();
        var segs = r["segments"] as JsonArray ?? [];
        var palabras = r["words"] as JsonArray ?? [];

        // Algunos modelos (p. ej. ElevenLabs Scribe) dan un único bloque largo: se rehacen frases desde las palabras.
        bool usarPalabras = palabras.Count > 0 && (segs.Count <= 1
            || segs.Any(s => Num(s?["end"]) - Num(s?["start"]) > 20));

        if (usarPalabras)
            segmentos.AddRange(FrasesDesdePalabras(palabras));
        else
            foreach (var s in segs)
            {
                if (s is null) continue;
                // Whisper marca los tramos que probablemente no son voz.
                if (Num(s["no_speech_prob"]) > 0.6 && Num(s["avg_logprob"]) < -1) continue;
                var t = s["text"]?.GetValue<string>()?.Trim();
                if (!string.IsNullOrEmpty(t)) segmentos.Add(new Segmento(Num(s["start"]), t));
            }

        if (segmentos.Count == 0 && segs.Count == 0 && r["text"]?.GetValue<string>()?.Trim() is { Length: > 0 } todo)
            segmentos.Add(new Segmento(0, todo));

        double coste = Num(r["usage"]?["cost"]);
        return new ResultadoPeticion(segmentos, coste, r["language"]?.GetValue<string>());
    }

    private static IEnumerable<Segmento> FrasesDesdePalabras(JsonArray palabras)
    {
        var actual = new List<string>();
        double inicio = 0, finAnterior = -1;
        foreach (var p in palabras)
        {
            var texto = p?["word"]?.GetValue<string>()?.Trim();
            if (string.IsNullOrEmpty(texto)) continue;
            double ini = Num(p!["start"]);
            if (actual.Count > 0 && finAnterior >= 0 && ini - finAnterior > 1.0)
            {
                yield return new Segmento(inicio, string.Join(' ', actual));
                actual.Clear();
            }
            if (actual.Count == 0) inicio = ini;
            actual.Add(texto);
            finAnterior = p["end"] is null ? ini : Num(p["end"]);
            if (".?!…".Contains(texto[^1]))
            {
                yield return new Segmento(inicio, string.Join(' ', actual));
                actual.Clear();
            }
        }
        if (actual.Count > 0) yield return new Segmento(inicio, string.Join(' ', actual));
    }

    private static double Num(JsonNode? n)
    {
        if (n is null) return 0;
        try { return n.GetValue<double>(); }
        catch { return double.TryParse(n.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0; }
    }

    private static string Explicar(HttpStatusCode codigo, string texto) => codigo switch
    {
        HttpStatusCode.Unauthorized => "La clave de OpenRouter no es válida. Revísala en Ajustes.",
        HttpStatusCode.PaymentRequired => "No queda saldo en OpenRouter. Recarga en openrouter.ai/credits.",
        HttpStatusCode.NotFound when texto.Contains("data policy") =>
            "Este modelo no tiene ningún proveedor que se comprometa a no guardar el audio. Elige otro modelo en Ajustes.",
        HttpStatusCode.NotFound => "OpenRouter no encuentra el modelo. Revisa el nombre en Ajustes.",
        _ => $"OpenRouter rechazó la petición: {Recortar(texto)}",
    };

    private static string Recortar(string s) => s.Length > 300 ? s[..300] + "…" : s;
}
