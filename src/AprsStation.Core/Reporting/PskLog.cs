using System.Globalization;
using System.Text.Json;

namespace AprsStation.Core.Reporting;

/// <summary>Una estacion dentro de un envio y la recepcion RF que la acredita (hora exacta, origen, destino y ruta de la trama oida).</summary>
public sealed record PskLogSpot(string Call, long HeardMs, string Source, string Dest, string Path, bool ViaDigipeater, string Locator = "");

/// <summary>Un envio a PSK Reporter, o un error, tal como se conserva en la base (evento de clase <see cref="Kind"/>) y se muestra en el Registro. «Enviado por UDP» significa entregado al socket:
/// UDP no confirma, asi que aqui no existe «aceptado» ni «publicado». No es una transmision de radio.</summary>
public sealed record PskLogEntry
{
    public const string Kind = "Psk", SentText = "Enviado por UDP", ErrorText = "Error";
    /// <summary>Tope del evento guardado: un datagrama admite hasta 50 estaciones.</summary>
    public const int MaxStoredLength = 24000;

    /// <summary>Vacio = entregado al socket; con texto, el error.</summary>
    public string Error { get; init; } = "";
    /// <summary>true = servicio real; false = prueba local en la propia maquina.</summary>
    public bool Service { get; init; }
    public string Receiver { get; init; } = "";
    public string Locator { get; init; } = "";
    public uint FrequencyHz { get; init; }
    public string Software { get; init; } = "";
    public string Destination { get; init; } = "";
    public int Datagram { get; init; }
    public uint Sequence { get; init; }
    public uint Observation { get; init; }
    public int SourcePort { get; init; }
    public int Bytes { get; init; }
    public bool Descriptors { get; init; }
    public List<PskLogSpot> Spots { get; init; } = new();

    [System.Text.Json.Serialization.JsonIgnore] public bool Failed => Error.Length > 0;
    [System.Text.Json.Serialization.JsonIgnore] public string Result => Failed ? ErrorText : SentText;
    [System.Text.Json.Serialization.JsonIgnore] public string Calls => string.Join(", ", Spots.Select(x => x.Call));
    [System.Text.Json.Serialization.JsonIgnore] public string FrequencyText => FrequencyHz == 0 ? "" : (FrequencyHz / 1e6).ToString("0.000", CultureInfo.InvariantCulture) + " MHz";

    public static PskLogSpot SpotOf(PskSpot s) => new(s.Callsign, s.HeardAt.ToUnixTimeMilliseconds(), s.Source, s.Destination, s.Path, s.ViaDigipeater, s.Locator);

    public static PskLogEntry For(PskReceiver? r, bool service) => r == null ? new PskLogEntry { Service = service }
        : new PskLogEntry { Service = service, Receiver = r.Callsign, Locator = r.Locator, FrequencyHz = r.FrequencyHz, Software = r.Software };

    /// <summary>La linea que ve el Registro.</summary>
    public string Summary()
    {
        var test = Service ? "" : " (prueba local)";
        if (Failed) return "PSK Reporter" + test + ": " + Error + (Spots.Count > 0 ? " · no se reintenta: " + Calls : "");
        return "PSK Reporter" + test + ": " + Spots.Count + (Spots.Count == 1 ? " estación" : " estaciones") + " en el datagrama " + Datagram + " · " + Calls + " → receptor " + Receiver + " · " + FrequencyText
            + " · UDP no confirma recepción ni publicación";
    }

    public string ToJson() => JsonSerializer.Serialize(this);

    public static PskLogEntry? FromJson(string? json)
    {
        if (string.IsNullOrEmpty(json) || json[0] != '{') return null;
        try { var e = JsonSerializer.Deserialize<PskLogEntry>(json); return e?.Spots == null ? null : e; }
        catch (JsonException) { return null; }
    }
}
