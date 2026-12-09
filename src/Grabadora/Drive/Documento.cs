using System.Globalization;
using System.Net;
using System.Text;
using Grabadora.Cola;
using Grabadora.Transcripcion;

namespace Grabadora.Drive;

/// <summary>Construye el Google Doc (como HTML, que Drive convierte) y su nombre.</summary>
public static class Documento
{
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    public static string TituloVisible(Grabacion g) =>
        string.IsNullOrWhiteSpace(g.Titulo) ? "Reunión sin título" : g.Titulo.Trim();

    /// <summary>AAAA-MM-DD HHmm - Título</summary>
    public static string Nombre(Grabacion g)
    {
        var titulo = TituloVisible(g);
        foreach (var c in "/\\:*?\"<>|") titulo = titulo.Replace(c, '-');
        return $"{g.Inicio:yyyy-MM-dd HHmm} - {titulo}";
    }

    public static string Html(Grabacion g, Transcripcion.Transcripcion t)
    {
        var sb = new StringBuilder();
        sb.Append("<html><head><meta charset=\"utf-8\"></head><body style=\"font-family:Arial\">");
        sb.Append($"<h1>{E(TituloVisible(g))}</h1>");

        var fin = g.Fin ?? g.Inicio.AddSeconds(g.DuracionS);
        Fila(sb, "Fecha", g.Inicio.ToString("dddd, d 'de' MMMM 'de' yyyy", Es));
        Fila(sb, "Inicio", g.Inicio.ToString("HH:mm"));
        Fila(sb, "Fin", fin.ToString("HH:mm"));
        Fila(sb, "Duración", Duracion(g.DuracionS));
        Fila(sb, "Origen", $"Windows (micrófono = {t.Yo ?? "Yo"}, sonido del PC = Otros)");
        Fila(sb, "Idioma", string.IsNullOrEmpty(t.Idioma) ? "—" : t.Idioma);
        Fila(sb, "Transcripción", $"{t.Modelo} vía OpenRouter");
        sb.Append("<hr><h2>Transcripción</h2>");

        if (t.Lineas.Count == 0)
            sb.Append("<p><i>No se ha detectado voz en la grabación.</i></p>");

        // Une frases seguidas del mismo hablante en un párrafo (máx. ~1 min) para que se lea mejor.
        int i = 0;
        while (i < t.Lineas.Count)
        {
            var primera = t.Lineas[i];
            var textos = new List<string> { primera.Texto };
            int j = i + 1;
            while (j < t.Lineas.Count && t.Lineas[j].Hablante == primera.Hablante
                   && t.Lineas[j].Inicio - primera.Inicio < 60)
                textos.Add(t.Lineas[j++].Texto);
            sb.Append($"<p><span style=\"color:#888\">[{MmSs(primera.Inicio)}]</span> <b>{E(primera.Hablante)}:</b> {E(string.Join(' ', textos))}</p>");
            i = j;
        }

        sb.Append("</body></html>");
        return sb.ToString();
    }

    public static string MmSs(double s)
    {
        var t = TimeSpan.FromSeconds(s);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:D2}:{t.Seconds:D2}" : $"{t.Minutes:D2}:{t.Seconds:D2}";
    }

    public static string Duracion(double s)
    {
        var t = TimeSpan.FromSeconds(s);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{Math.Max(1, (int)Math.Round(t.TotalMinutes))} min";
    }

    private static void Fila(StringBuilder sb, string campo, string valor) =>
        sb.Append($"<p style=\"margin:0\"><b>{E(campo)}:</b> {E(valor)}</p>");

    private static string E(string s) => WebUtility.HtmlEncode(s);
}
