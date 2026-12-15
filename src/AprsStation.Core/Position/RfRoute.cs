using System.Text.RegularExpressions;

namespace AprsStation.Core.Position;

/// <summary>Tipo de recepcion segun el camino guardado del paquete.</summary>
public enum RouteKind
{
    /// <summary>Sin digipetidores usados: camino vacio, o solo alias pedidos y sin usar (sin indicadores de repeticion).</summary>
    Direct,
    /// <summary>Repetida por digipetidores y todos los saltos usados tienen indicativo.</summary>
    Repeated,
    /// <summary>Repetida, pero algun salto usado es un alias sin indicativo: solo se conocen tramos parciales.</summary>
    Partial,
    /// <summary>No es un camino de RF interpretable (marcas de APRS-IS: q-construcciones, TCPIP, TCPXX).</summary>
    Indeterminate
}

/// <summary>Un salto USADO del camino. <see cref="Call"/> es null cuando solo se sabe el alias (p. ej. «WIDE1») y no quien lo repitio.</summary>
public sealed record RouteHop(string? Call, string Token);

/// <summary>Interpretacion de un camino AX.25/APRS segun sus indicadores de repeticion: un digipetidor esta USADO si es el que lleva «*» o esta antes de el. Los alias pedidos y sin usar («WIDE2-1» tras el «*») no cuentan.
/// Un alias usado inmediatamente despues del indicativo que lo repitio es el MISMO salto (la traza «QX1HH-2,WIDE1*»); un alias usado sin indicativo delante es un salto desconocido. Nada se inventa.</summary>
public sealed record RfRoute(RouteKind Kind, IReadOnlyList<RouteHop> Hops)
{
    private static readonly Regex Alias = new(@"^(WIDE\d|TRACE\d|RELAY|ECHO|GATE|HOP\d|TEMP\d|SS\d|NCA\d?|RFONLY|NOGATE)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Station = new(@"^[A-Z0-9]{1,3}[0-9][A-Z0-9]{0,3}[A-Z](-\d{1,2})?$", RegexOptions.Compiled);
    private static readonly Regex QRx = new("^q[A-Z]{2}$", RegexOptions.Compiled);

    public static bool IsAlias(string token) => Alias.IsMatch(token.TrimEnd('*').Trim());
    public static bool IsStation(string token) { var t = token.TrimEnd('*').Trim().ToUpperInvariant(); return t.Length > 0 && !Alias.IsMatch(t) && Station.IsMatch(t); }

    /// <summary>Ultimo salto con indicativo (el digipetidor que nos entrego el paquete), o null.</summary>
    public string? LastHop { get { for (int i = Hops.Count - 1; i >= 0; i--) if (Hops[i].Call != null) return Hops[i].Call; return null; } }

    public string KindText => Kind switch { RouteKind.Direct => "directa", RouteKind.Repeated => "repetida", RouteKind.Partial => "repetida (ruta parcial)", _ => "indeterminada" };

    public static RfRoute Parse(string? path)
    {
        var tokens = (path ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Any(t => QRx.IsMatch(t) || t.TrimEnd('*').Equals("TCPIP", StringComparison.OrdinalIgnoreCase) || t.TrimEnd('*').Equals("TCPXX", StringComparison.OrdinalIgnoreCase))) return new RfRoute(RouteKind.Indeterminate, Array.Empty<RouteHop>());
        int last = Array.FindLastIndex(tokens, t => t.EndsWith("*"));
        if (tokens.Length == 0 || last < 0) return new RfRoute(RouteKind.Direct, Array.Empty<RouteHop>());          // sin «*»: nada se repitio (lo listado es solo lo pedido)
        var hops = new List<RouteHop>(); bool prevWasCall = false;
        for (int i = 0; i <= last; i++)
        {
            var t = tokens[i].TrimEnd('*').Trim();
            if (IsStation(t)) { hops.Add(new RouteHop(t.ToUpperInvariant(), t)); prevWasCall = true; }
            else if (prevWasCall && IsAlias(t)) prevWasCall = false;                    // alias consumido por el digipetidor anterior: mismo salto
            else { hops.Add(new RouteHop(null, t)); prevWasCall = false; }              // alias o texto usado sin indicativo: salto desconocido
        }
        return new RfRoute(hops.Any(h => h.Call == null) ? RouteKind.Partial : RouteKind.Repeated, hops);
    }
}
