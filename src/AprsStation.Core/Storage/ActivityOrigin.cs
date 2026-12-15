using AprsStation.Core.Position;

namespace AprsStation.Core.Storage;

/// <summary>De donde nos llego una RECEPCION, segun la evidencia de SU ruta. Sin evidencia queda <see cref="Unknown"/>.</summary>
public enum OriginClass { Unknown = 0, RfDirect = 1, RfDigi = 2, ExternalRf = 3, IsDirect = 4, OwnGateCopy = 5 }

/// <summary>Clasificacion UNICA por origen que usan el Registro, el mapa, las estadisticas y los records. Solo mira el medio, la ruta guardada y el indicativo propio.
/// «RF propia»: la oyo ESTA estacion por radio (directa: ningun salto usado; por digipeater: la ruta marca saltos usados). «RF externa»: llego por APRS-IS y la ruta documenta que un iGate AJENO la subio desde radio
/// («qAR»/«qAO» con indicativo, sin marcas de Internet). «APRS-IS directo»: la ruta declara que nacio en Internet («TCPIP»/«TCPXX»). «Copia de mi iGate»: lo que esta estacion misma subio.
/// Todo lo demas (sin construccion «q», servidores, saltos descontados sin rastro…) es de origen desconocido.</summary>
public static class ActivityOrigin
{
    public const string RfDirectText = "RF propia directa", RfDigiText = "RF propia por digipeater", ExternalText = "RF externa (vía APRS-IS)", IsDirectText = "APRS-IS directo", OwnGateText = "Copia de mi iGate", UnknownText = "Origen desconocido",
        OwnTxText = "TX propia", RepeatText = "Retransmisiones mías", SystemText = "Eventos del sistema";

    /// <summary>Opciones del filtro «Origen» del Registro.</summary>
    public static readonly string[] Filters = { RfDirectText, RfDigiText, ExternalText, IsDirectText, OwnGateText, UnknownText, OwnTxText, RepeatText, SystemText };

    public static string Text(OriginClass c) => c switch { OriginClass.RfDirect => RfDirectText, OriginClass.RfDigi => RfDigiText, OriginClass.ExternalRf => ExternalText, OriginClass.IsDirect => IsDirectText, OriginClass.OwnGateCopy => OwnGateText, _ => UnknownText };

    public static OriginClass? Parse(string text) { foreach (var c in Enum.GetValues<OriginClass>()) if (Text(c) == text) return c; return null; }

    public static OriginClass Classify(string medium, string? path, string? ownCall)
    {
        if (medium == "RF")
        {
            var r = RfRoute.Parse(path);
            if (r.Kind == RouteKind.Indeterminate) return OriginClass.Unknown;
            if (r.Kind != RouteKind.Direct) return OriginClass.RfDigi;
            // «WIDE2-1» sin ningun salto marcado: llego con saltos ya descontados; no se puede afirmar que fuera directa
            return PacketInsight.Route(path ?? "", PacketMedium.Rf).Any(x => x.Key == "Recorrido inferido") ? OriginClass.Unknown : OriginClass.RfDirect;
        }
        var (known, q, igate) = TxTracking.ParsePath(path ?? "");
        var before = known.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => t.TrimEnd('*').ToUpperInvariant()).ToArray();
        if (before.Any(t => t is "TCPIP" or "TCPXX")) return OriginClass.IsDirect;
        igate = igate.TrimEnd('*');
        if (q is not ("qAR" or "qAr" or "qAO" or "qAo") || !TxObservation.LooksLikeStation(igate)) return OriginClass.Unknown;
        if (before.Any(t => t is "NOGATE" or "RFONLY")) return OriginClass.Unknown;
        return string.Equals(igate, (ownCall ?? "").Trim(), StringComparison.OrdinalIgnoreCase) ? OriginClass.OwnGateCopy : OriginClass.ExternalRf;
    }
}
