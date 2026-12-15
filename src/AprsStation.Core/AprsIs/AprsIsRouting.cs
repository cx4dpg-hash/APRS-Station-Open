using System.Globalization;
using AprsStation.Core.Messaging;

namespace AprsStation.Core.AprsIs;

/// <summary>Filtros de servidor de APRS-IS («filter …» en el inicio de sesion). Solo construye y valida texto; no hay logica de iGate.</summary>
public static class AprsIsFilter
{
    public const int MaxLength = 512;

    /// <summary>Mensajes dirigidos a la propia estacion: <c>g/INDICATIVO</c> (grupo de mensajes).</summary>
    public static string ForMessaging(string callsign) => "g/" + callsign.ToUpperInvariant();

    /// <summary>Filtro del iGate bidireccional: mensajes dirigidos a la propia estacion y a las estaciones OIDAS RECIENTEMENTE POR RF (<c>g/PROPIO/OIDA1/OIDA2…</c>, grupo de mensajes). Sin esto el servidor
    /// nunca envia mensajes para estaciones locales y APRS-IS → RF no recibiria nada elegible. Se recorta a <paramref name="max"/> estaciones y a <see cref="MaxLength"/> caracteres.</summary>
    public static string ForIgate(string callsign, IEnumerable<string> heardOnRf, int max = 20)
    {
        var own = callsign.ToUpperInvariant(); var parts = new List<string> { own };
        foreach (var c in heardOnRf.Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0 && x != own && x.All(ch => char.IsLetterOrDigit(ch) || ch == '-')).Distinct().Take(max))
        { if (("g/" + string.Join("/", parts) + "/" + c).Length > MaxLength) break; parts.Add(c); }
        return "g/" + string.Join("/", parts);
    }

    /// <summary>Suma <c>b/INDICATIVO</c> (paquetes de la propia estacion subidos por otros iGates) a un filtro ya construido, sin tocar lo que ya tenia. Idempotente; respeta el limite de longitud (si no cabe, devuelve el filtro tal cual).</summary>
    public static string WithOwnPackets(string filter, string callsign, bool on)
    {
        if (!on || string.IsNullOrWhiteSpace(callsign)) return filter; var tok = "b/" + callsign.Trim().ToUpperInvariant();
        if (filter.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(tok, StringComparer.Ordinal)) return filter;
        var f = Combine(filter, tok); return f.Length > MaxLength ? filter : f;
    }

    /// <summary>Paquetes en un radio de <paramref name="km"/> alrededor del punto (futuro iGate bidireccional): <c>r/lat/lon/km</c>.</summary>
    public static string Range(double lat, double lon, int km) => string.Create(CultureInfo.InvariantCulture, $"r/{lat:0.##}/{lon:0.##}/{km}");

    /// <summary>Tope de la zona pedida al servidor (grados de latitud / longitud): un mapa alejado al maximo no debe pedir medio mundo de trafico.</summary>
    public const double MaxAreaLatSpan = 6, MaxAreaLonSpan = 8;

    /// <summary>Filtro de area del servidor <c>a/latN/lonO/latS/lonE</c> (esquina noroeste y sureste). Normaliza el orden, recorta a lo valido y a <see cref="MaxAreaLatSpan"/> × <see cref="MaxAreaLonSpan"/>
    /// (centrado en la zona pedida). null si la zona no es valida.</summary>
    public static string? Area(double north, double west, double south, double east)
    {
        var sum = north + west + south + east; if (double.IsNaN(sum) || double.IsInfinity(sum)) return null;
        if (north < south) (north, south) = (south, north);
        north = Math.Min(north, 90); south = Math.Max(south, -90); west = Math.Max(west, -180); east = Math.Min(east, 180);
        if (north <= south || east <= west) return null;
        if (north - south > MaxAreaLatSpan) { var c = (north + south) / 2; north = c + MaxAreaLatSpan / 2; south = c - MaxAreaLatSpan / 2; }
        if (east - west > MaxAreaLonSpan) { var c = (east + west) / 2; east = c + MaxAreaLonSpan / 2; west = c - MaxAreaLonSpan / 2; }
        return string.Create(CultureInfo.InvariantCulture, $"a/{north:0.##}/{west:0.##}/{south:0.##}/{east:0.##}");
    }

    /// <summary>Radio alrededor de la ultima posicion propia conocida por el servidor: <c>m/km</c>.</summary>

    public static string MyRange(int km) => string.Create(CultureInfo.InvariantCulture, $"m/{km}");

    public static string Combine(params string[] parts) => string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()));

    public static string? Validate(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return "filtro vacio";
        if (filter.Length > MaxLength) return $"filtro de mas de {MaxLength} caracteres";
        if (filter.Any(c => c < 0x20 || c > 0x7E)) return "el filtro solo admite ASCII imprimible";
        return null;
    }
}

public enum AprsIsPacketClass { Message, Position, Other }

/// <summary>Clasificacion de paquetes recibidos. Las clases «Position» y «Other» son los candidatos del futuro iGate; hoy solo se cuentan.</summary>
public static class AprsIsRouting
{
    public static AprsIsPacketClass Classify(AprsIsPacket p)
    {
        if (p.Info.Length == 0) return AprsIsPacketClass.Other;
        return p.Info[0] switch
        {
            ':' => AprsIsPacketClass.Message,
            '!' or '=' or '/' or '@' or '`' or '\'' or ';' => AprsIsPacketClass.Position,
            _ => AprsIsPacketClass.Other,
        };
    }
}

/// <summary>Entrega los paquetes de APRS-IS a quien corresponde: los mensajes al <see cref="MessageManager"/> (que solo atiende los dirigidos a esta estacion), el resto se cuenta y se
/// ofrece por <see cref="Unhandled"/> (aqui conectara mas adelante el iGate). <b>Este enrutador no transmite nada</b>: el reenvio IS→RF es <see cref="AprsStation.Core.Engine.IsToRfGate"/>, que solo alcanza RF a traves de TxEngine/TxController.</summary>
public sealed class AprsIsRouter
{
    private readonly string _own; private readonly MessageManager? _messages; private long _msg, _pos, _other, _own2;
    public event Action<AprsIsPacket, AprsIsPacketClass>? Unhandled;

    public AprsIsRouter(string ownCallsign, MessageManager? messages) { _own = ownCallsign.ToUpperInvariant(); _messages = messages; }

    public long Messages => Interlocked.Read(ref _msg);
    public long Positions => Interlocked.Read(ref _pos);
    public long Others => Interlocked.Read(ref _other);
    public long OwnEchoes => Interlocked.Read(ref _own2);

    public void Attach(AprsIsClient client) => client.PacketReceived += OnPacket;
    public void Detach(AprsIsClient client) => client.PacketReceived -= OnPacket;

    public void OnPacket(AprsIsPacket p)
    {
        if (string.Equals(p.Source, _own, StringComparison.OrdinalIgnoreCase)) { Interlocked.Increment(ref _own2); return; }
        var c = AprsIsRouting.Classify(p);
        switch (c)
        {
            case AprsIsPacketClass.Message: Interlocked.Increment(ref _msg); _messages?.Receive(p.Source, p.Info, MessageTransport.AprsIs); break;
            case AprsIsPacketClass.Position: Interlocked.Increment(ref _pos); Unhandled?.Invoke(p, c); break;
            default: Interlocked.Increment(ref _other); Unhandled?.Invoke(p, c); break;
        }
    }
}
