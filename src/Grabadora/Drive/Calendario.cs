using Google.Apis.Auth.OAuth2;
using Google.Apis.Calendar.v3;
using Google.Apis.Services;

namespace Grabadora.Drive;

/// <summary>Una reunión del calendario que puede corresponder a la grabación.</summary>
public sealed record Reunion(string Titulo, DateTime Inicio, DateTime Fin, bool Probable)
{
    public override string ToString() => $"{Inicio:HH:mm}–{Fin:HH:mm}   {Titulo}";
}

/// <summary>
/// Lee de Google Calendar (solo lectura) las reuniones cercanas al momento de grabar, para
/// proponer el título. No guarda nada: solo se usa el título que se elija.
/// </summary>
public static class Calendario
{
    private static readonly TimeSpan Antes = TimeSpan.FromHours(3), Despues = TimeSpan.FromHours(3);
    /// <summary>Margen para dar por buena una reunión que está a punto de empezar.</summary>
    private static readonly TimeSpan Margen = TimeSpan.FromMinutes(15);
    private static readonly string[] TiposIgnorados = ["workingLocation", "outOfOffice", "focusTime", "birthday"];

    /// <summary>
    /// Hasta 6 reuniones ordenadas de más a menos probable: primero las que están en curso
    /// (o empiezan en menos de 15 min), y después por cercanía a <paramref name="ahora"/>.
    /// </summary>
    public static async Task<List<Reunion>> CercanasAsync(UserCredential credencial, DateTime ahora, CancellationToken ct)
    {
        using var servicio = new CalendarService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credencial,
            ApplicationName = "Grabadora de reuniones",
        });
        var peticion = servicio.Events.List("primary");
        peticion.TimeMinDateTimeOffset = ahora - Antes;
        peticion.TimeMaxDateTimeOffset = ahora + Despues;
        peticion.SingleEvents = true;
        peticion.OrderBy = EventsResource.ListRequest.OrderByEnum.StartTime;
        peticion.MaxResults = 50;
        peticion.Fields = "items(summary,status,eventType,start(dateTime),end(dateTime),attendees(self,responseStatus))";
        var eventos = await peticion.ExecuteAsync(ct);

        return (eventos.Items ?? [])
            .Where(e => e.Status != "cancelled"
                        && e.Start?.DateTimeDateTimeOffset is not null && e.End?.DateTimeDateTimeOffset is not null // sin «todo el día»
                        && !TiposIgnorados.Contains(e.EventType)
                        && e.Attendees?.Any(a => a.Self == true && a.ResponseStatus == "declined") != true)
            .Select(e =>
            {
                var inicio = e.Start.DateTimeDateTimeOffset!.Value.LocalDateTime;
                var fin = e.End.DateTimeDateTimeOffset!.Value.LocalDateTime;
                var titulo = string.IsNullOrWhiteSpace(e.Summary) ? "(Reunión sin título)" : e.Summary.Trim();
                return new Reunion(titulo, inicio, fin, inicio - Margen <= ahora && ahora < fin);
            })
            .OrderBy(r => r.Probable ? 0 : 1)
            .ThenBy(r => Math.Abs((r.Inicio - ahora).TotalMinutes))
            .Take(6)
            .ToList();
    }
}
