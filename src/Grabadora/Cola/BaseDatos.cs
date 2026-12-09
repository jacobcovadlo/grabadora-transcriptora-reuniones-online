using System.Globalization;
using Grabadora.Base;
using Microsoft.Data.Sqlite;

namespace Grabadora.Cola;

public static class Estado
{
    public const string Grabando = "grabando";
    public const string Pendiente = "pendiente";
    public const string Transcribiendo = "transcribiendo";
    public const string Subiendo = "subiendo";
    public const string Hecho = "hecho";
    public const string Error = "error";

    public static string Texto(string estado) => estado switch
    {
        Grabando => "Grabando",
        Pendiente => "En cola",
        Transcribiendo => "Transcribiendo",
        Subiendo => "Subiendo a Drive",
        Hecho => "Hecho",
        Error => "Error",
        _ => estado,
    };
}

public sealed class Grabacion
{
    public string Id { get; set; } = "";
    public string Titulo { get; set; } = "";
    public DateTime Inicio { get; set; }
    public DateTime? Fin { get; set; }
    public double DuracionS { get; set; }
    public string Estado { get; set; } = Cola.Estado.Grabando;
    public string Carpeta { get; set; } = "";
    public string Modelo { get; set; } = "";
    public double Coste { get; set; }
    public string? Idioma { get; set; }
    public string? DriveId { get; set; }
    public string? DriveUrl { get; set; }
    public string? Error { get; set; }
    public int Reintentos { get; set; }
    public DateTime? ProximoIntento { get; set; }
    public string Microfono { get; set; } = "";
    public string Sistema { get; set; } = "";
    public bool AudioBorrado { get; set; }
}

/// <summary>Historial y cola de grabaciones en SQLite (%LOCALAPPDATA%\Grabadora\grabadora.db).</summary>
public static class BaseDatos
{
    private static readonly object Cerrojo = new();
    private static string Conexion => new SqliteConnectionStringBuilder { DataSource = Rutas.BaseDatos }.ToString();

    public static void Inicializar() => Ejecutar("""
        CREATE TABLE IF NOT EXISTS grabaciones (
            id TEXT PRIMARY KEY, titulo TEXT NOT NULL DEFAULT '', inicio TEXT NOT NULL, fin TEXT,
            duracion_s REAL NOT NULL DEFAULT 0, estado TEXT NOT NULL, carpeta TEXT NOT NULL,
            modelo TEXT NOT NULL DEFAULT '', coste REAL NOT NULL DEFAULT 0, idioma TEXT,
            drive_id TEXT, drive_url TEXT, error TEXT, reintentos INTEGER NOT NULL DEFAULT 0,
            proximo_intento TEXT, microfono TEXT NOT NULL DEFAULT '', sistema TEXT NOT NULL DEFAULT '',
            audio_borrado INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX IF NOT EXISTS ix_estado ON grabaciones(estado);
        """);

    public static void Guardar(Grabacion g) => Ejecutar("""
        INSERT INTO grabaciones (id, titulo, inicio, fin, duracion_s, estado, carpeta, modelo, coste, idioma,
            drive_id, drive_url, error, reintentos, proximo_intento, microfono, sistema, audio_borrado)
        VALUES ($id, $titulo, $inicio, $fin, $duracion, $estado, $carpeta, $modelo, $coste, $idioma,
            $drive_id, $drive_url, $error, $reintentos, $proximo, $microfono, $sistema, $borrado)
        ON CONFLICT(id) DO UPDATE SET titulo=$titulo, inicio=$inicio, fin=$fin, duracion_s=$duracion,
            estado=$estado, carpeta=$carpeta, modelo=$modelo, coste=$coste, idioma=$idioma, drive_id=$drive_id,
            drive_url=$drive_url, error=$error, reintentos=$reintentos, proximo_intento=$proximo,
            microfono=$microfono, sistema=$sistema, audio_borrado=$borrado
        """, c =>
    {
        c.Parameters.AddWithValue("$id", g.Id);
        c.Parameters.AddWithValue("$titulo", g.Titulo);
        c.Parameters.AddWithValue("$inicio", Fecha(g.Inicio));
        c.Parameters.AddWithValue("$fin", g.Fin is null ? DBNull.Value : Fecha(g.Fin.Value));
        c.Parameters.AddWithValue("$duracion", g.DuracionS);
        c.Parameters.AddWithValue("$estado", g.Estado);
        c.Parameters.AddWithValue("$carpeta", g.Carpeta);
        c.Parameters.AddWithValue("$modelo", g.Modelo);
        c.Parameters.AddWithValue("$coste", g.Coste);
        c.Parameters.AddWithValue("$idioma", (object?)g.Idioma ?? DBNull.Value);
        c.Parameters.AddWithValue("$drive_id", (object?)g.DriveId ?? DBNull.Value);
        c.Parameters.AddWithValue("$drive_url", (object?)g.DriveUrl ?? DBNull.Value);
        c.Parameters.AddWithValue("$error", (object?)g.Error ?? DBNull.Value);
        c.Parameters.AddWithValue("$reintentos", g.Reintentos);
        c.Parameters.AddWithValue("$proximo", g.ProximoIntento is null ? DBNull.Value : Fecha(g.ProximoIntento.Value));
        c.Parameters.AddWithValue("$microfono", g.Microfono);
        c.Parameters.AddWithValue("$sistema", g.Sistema);
        c.Parameters.AddWithValue("$borrado", g.AudioBorrado ? 1 : 0);
    });

    public static List<Grabacion> Ultimas(int cuantas = 200) =>
        Consultar("SELECT * FROM grabaciones ORDER BY inicio DESC LIMIT $n", c => c.Parameters.AddWithValue("$n", cuantas));

    public static List<Grabacion> ConEstado(params string[] estados) =>
        Consultar($"SELECT * FROM grabaciones WHERE estado IN ({string.Join(',', estados.Select((_, i) => "$e" + i))}) ORDER BY inicio",
            c => { for (int i = 0; i < estados.Length; i++) c.Parameters.AddWithValue("$e" + i, estados[i]); });

    public static Grabacion? Obtener(string id) =>
        Consultar("SELECT * FROM grabaciones WHERE id = $id", c => c.Parameters.AddWithValue("$id", id)).FirstOrDefault();

    private static string Fecha(DateTime d) => d.ToString("O", CultureInfo.InvariantCulture);
    private static DateTime LeerFecha(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static void Ejecutar(string sql, Action<SqliteCommand>? parametros = null)
    {
        lock (Cerrojo)
        {
            using var con = new SqliteConnection(Conexion);
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = sql;
            parametros?.Invoke(cmd);
            cmd.ExecuteNonQuery();
        }
    }

    private static List<Grabacion> Consultar(string sql, Action<SqliteCommand> parametros)
    {
        lock (Cerrojo)
        {
            using var con = new SqliteConnection(Conexion);
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = sql;
            parametros(cmd);
            using var r = cmd.ExecuteReader();
            var lista = new List<Grabacion>();
            while (r.Read())
            {
                string? Texto(string col) => r[col] is DBNull ? null : (string)r[col];
                lista.Add(new Grabacion
                {
                    Id = (string)r["id"],
                    Titulo = (string)r["titulo"],
                    Inicio = LeerFecha((string)r["inicio"]),
                    Fin = Texto("fin") is { } fin ? LeerFecha(fin) : null,
                    DuracionS = Convert.ToDouble(r["duracion_s"]),
                    Estado = (string)r["estado"],
                    Carpeta = (string)r["carpeta"],
                    Modelo = (string)r["modelo"],
                    Coste = Convert.ToDouble(r["coste"]),
                    Idioma = Texto("idioma"),
                    DriveId = Texto("drive_id"),
                    DriveUrl = Texto("drive_url"),
                    Error = Texto("error"),
                    Reintentos = Convert.ToInt32(r["reintentos"]),
                    ProximoIntento = Texto("proximo_intento") is { } p ? LeerFecha(p) : null,
                    Microfono = (string)r["microfono"],
                    Sistema = (string)r["sistema"],
                    AudioBorrado = Convert.ToInt32(r["audio_borrado"]) == 1,
                });
            }
            return lista;
        }
    }
}
