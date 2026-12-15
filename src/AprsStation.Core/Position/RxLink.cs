using System.Text.Json;

namespace AprsStation.Core.Position;

/// <summary>Una estacion que figura en la EVIDENCIA de una observacion como parte de su recorrido hasta nosotros. <see cref="Kind"/>:
/// «digi» = salto por digipeater (indicativo con «*» o anterior a el en la ruta declarada); «igate» = iGate que la ruta de APRS-IS documenta con «qAR»/«qAO» (reenvio a APRS-IS; el codigo q NO prueba por si solo una recepcion RF);
/// «inet» = el paquete entro por Internet sin iGate documentado (otros codigos q: qAC, qAS, qAX…; <see cref="Call"/> es el servidor o cliente que figura). La recepcion RF de ESTA estacion no se guarda aqui: sale de la procedencia
/// de la observacion («RF» o «RF+IS»). <see cref="Lat"/>/<see cref="Lon"/> solo si la posicion del receptor es VERIFICABLE (<see cref="PosSource"/> dice de donde sale); sin ella no se dibuja enlace. <see cref="PosKind"/> y <see cref="PosAtMs"/>
/// (<see cref="ReceiverFix"/>) conservan la calidad y la fecha de la posicion: una posicion historica no se confunde con una referencia anterior o posterior a la observacion.</summary>
public sealed record RxLink(string Kind, string Call, string Evidence, double? Lat = null, double? Lon = null, string PosSource = "", string PosKind = "", long? PosAtMs = null)
{
    public const string Digi = "digi", Igate = "igate", Inet = "inet";
    public bool HasPos => Lat.HasValue && Lon.HasValue;

    private static readonly JsonSerializerOptions J = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public static string ToJson(IReadOnlyList<RxLink>? l) => l == null || l.Count == 0 ? "" : JsonSerializer.Serialize(l, J);

    public static IReadOnlyList<RxLink> FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<RxLink>();
        try { return JsonSerializer.Deserialize<List<RxLink>>(json, J) ?? new List<RxLink>(); } catch (JsonException) { return Array.Empty<RxLink>(); }
    }

    /// <summary>Receptores documentados por UNA ruta (de RF o de APRS-IS): los digipeaters usados y, si es de APRS-IS, el iGate («qAR»/«qAO») o el origen de Internet (otros «q»). Solo lo que la ruta dice; nada se infiere.</summary>
    public static IEnumerable<(string Kind, string Call, string Evidence)> FromPath(string? path, bool internet)
    {
        var tokens = (path ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int q = Array.FindIndex(tokens, t => t.Length == 3 && t[0] == 'q' && char.IsLetter(t[1]) && char.IsLetter(t[2]));
        var rf = q >= 0 ? string.Join(",", tokens.Take(q)) : string.Join(",", tokens);
        foreach (var h in RfRoute.Parse(rf).Hops) if (h.Call != null) yield return (Digi, h.Call, "salto por digipeater declarado en la ruta «" + rf + "»");
        if (!internet || q < 0 || q + 1 >= tokens.Length) yield break;
        string code = tokens[q], who = tokens[q + 1].TrimEnd('*').Trim().ToUpperInvariant();
        if (who.Length == 0) yield break;
        if (code is "qAR" or "qAr" or "qAO" or "qAo") yield return (Igate, who, "iGate documentado por «" + code + "» (reenvío a APRS-IS)");
        else yield return (Inet, who, "ingresó a APRS-IS por «" + code + "» (sin iGate documentado)");
    }

    /// <summary>Receptores de un punto GUARDADO antes de que se guardaran los enlaces: se derivan de su ruta y del iGate (con la posicion) que ya traia. Los digipeaters no tienen posicion (no se guardo).</summary>
    public static IReadOnlyList<RxLink> Derive(string? path, string? igate, double? lat, double? lon, string? medium)
    {
        var l = new List<RxLink>(); bool net = (medium ?? "").Contains("IS");
        foreach (var (k, c, e) in FromPath(path, net)) if (k != Igate || !string.Equals(c, igate, StringComparison.OrdinalIgnoreCase)) l.Add(new RxLink(k, c, e));
        if (!string.IsNullOrEmpty(igate)) l.Insert(0, new RxLink(Igate, igate!, "iGate documentado por «qAR»/«qAO» (reenvío a APRS-IS)", lat, lon, lat.HasValue ? "guardado con el punto" : ""));
        return l;
    }
}
