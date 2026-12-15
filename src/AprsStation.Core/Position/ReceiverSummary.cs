using System.Globalization;

namespace AprsStation.Core.Position;

/// <summary>Un receptor CONFIRMADO de un recorrido: estacion que la ruta de alguna observacion documenta (digipeater usado o iGate «qAR»/«qAO»). <see cref="Fix"/> = la mejor posicion que se conserva de ella (null = no hay ninguna).
/// Las distancias se calculan SOLO entre esa posicion y observaciones con coordenadas validas (<see cref="DistanceCount"/>): sin posicion no hay distancia ni enlace.</summary>
public sealed record ReceiverSummary(string Call, string Role, int Observations, ReceiverFix? Fix, int DistanceCount, double? MinKm, double? MaxKm, DateTime FirstUtc, DateTime LastUtc, int ObsBeforeFix = 0, int ObsAfterFix = 0)
{
    public bool HasFix => Fix != null;

    /// <summary>Clase de la posicion de un enlace (maneja guardados anteriores sin <see cref="RxLink.PosKind"/>, que solo traian el texto).</summary>
    public static string KindOf(RxLink l)
    {
        if (!string.IsNullOrEmpty(l.PosKind)) return l.PosKind;
        string t = l.PosSource ?? "";
        if (t.StartsWith("acreditada", StringComparison.Ordinal)) return t.Contains("perfil") ? ReceiverFix.Own : ReceiverFix.Historical;
        if (t.StartsWith("actual", StringComparison.Ordinal)) return ReceiverFix.After;
        return ReceiverFix.Approximate;          // texto sin clasificar de un guardado anterior: no se presenta como historica
    }

    public static IReadOnlyList<ReceiverSummary> Of(IReadOnlyList<TrackSample> samples)
    {
        var map = new Dictionary<string, (string Role, int N, ReceiverFix? Fix, int Dn, double Min, double Max, DateTime First, DateTime Last)>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in samples)
        {
            foreach (var l in s.Links is { Count: > 0 } ? s.Links : RxLink.Derive(s.Path, s.Igate, s.IgateLat, s.IgateLon, s.Medium))
            {
                if (l.Kind != RxLink.Digi && l.Kind != RxLink.Igate) continue;
                string call = l.Call.ToUpperInvariant();
                map.TryGetValue(call, out var e); if (e.N == 0) { e.Role = l.Kind == RxLink.Igate ? "iGate" : "digipeater"; e.First = s.Utc; e.Min = double.MaxValue; e.Max = 0; }
                else if (l.Kind == RxLink.Igate) e.Role = "iGate";          // si fue iGate en alguna observacion, el rol es iGate
                e.N++; e.Last = s.Utc; if (s.Utc < e.First) e.First = s.Utc;
                if (l.HasPos && ReceiverFix.Valid(l.Lat!.Value, l.Lon!.Value))
                {
                    var f = new ReceiverFix(l.Lat.Value, l.Lon.Value, KindOf(l), l.PosAtMs ?? 0, l.PosSource ?? "");
                    if (e.Fix == null || ReceiverFix.Rank(f.Kind) > ReceiverFix.Rank(e.Fix.Kind) || (ReceiverFix.Rank(f.Kind) == ReceiverFix.Rank(e.Fix.Kind) && f.AtMs > e.Fix.AtMs)) e.Fix = f;
                    if (ReceiverFix.Valid(s.Lat, s.Lon)) { double km = ReceiverFix.DistanceM(f.Lat, f.Lon, s.Lat, s.Lon) / 1000.0; e.Dn++; if (km < e.Min) e.Min = km; if (km > e.Max) e.Max = km; }
                }
                map[call] = e;
            }
        }
        // observaciones anteriores y posteriores a la hora de la posicion conservada (solo importa para las referencias)
        var before = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); var after = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in samples)
            foreach (var l in s.Links is { Count: > 0 } ? s.Links : RxLink.Derive(s.Path, s.Igate, s.IgateLat, s.IgateLon, s.Medium))
            {
                if ((l.Kind != RxLink.Digi && l.Kind != RxLink.Igate) || !map.TryGetValue(l.Call.ToUpperInvariant(), out var m) || m.Fix == null || m.Fix.AtMs <= 0) continue;
                long ms = new DateTimeOffset(DateTime.SpecifyKind(s.Utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds(); string c = l.Call.ToUpperInvariant();
                if (ms < m.Fix.AtMs) before[c] = before.GetValueOrDefault(c) + 1; else if (ms > m.Fix.AtMs) after[c] = after.GetValueOrDefault(c) + 1;
            }
        return map.Select(kv => new ReceiverSummary(kv.Key, kv.Value.Role, kv.Value.N, kv.Value.Fix, kv.Value.Dn, kv.Value.Dn > 0 ? kv.Value.Min : null, kv.Value.Dn > 0 ? kv.Value.Max : null, kv.Value.First, kv.Value.Last, before.GetValueOrDefault(kv.Key), after.GetValueOrDefault(kv.Key)))
                  .OrderByDescending(x => x.Observations).ThenBy(x => x.Call, StringComparer.Ordinal).ToList();
    }

    /// <summary>Calidad de la posicion respecto de ESTE recorrido: una referencia registrada en medio del recorrido es posterior a unas observaciones y anterior a otras; nunca se rotula como simultanea.</summary>
    public string FixLabel => Fix == null ? "sin posición" : Fix.Kind is ReceiverFix.Before or ReceiverFix.After
        ? (ObsBeforeFix > 0 && ObsAfterFix > 0 ? "referencia dentro del recorrido: posterior a " + ObsBeforeFix + " y anterior a " + ObsAfterFix + " observaciones" : ObsBeforeFix > 0 ? "referencia posterior" : "referencia anterior")
        : ReceiverFix.Label(Fix.Kind);

    /// <summary>Lineas de la ficha de este receptor (las usan la tarjeta y la prueba con datos reales): varias filas cortas, sin enlace ni distancia si no hay posicion.</summary>
    public IEnumerable<(string K, string V)> CardLines(string? hint = null)
    {
        yield return (Call, Role + " · " + Observations + (Observations == 1 ? " observación" : " observaciones"));
        if (Fix != null)
        {
            yield return ("", Fix.Lat.ToString("0.0000", CultureInfo.InvariantCulture) + ", " + Fix.Lon.ToString("0.0000", CultureInfo.InvariantCulture) + " · " + (FixLabel.StartsWith("referencia dentro") ? "referencia" : FixLabel));
            if (FixLabel.StartsWith("referencia dentro")) yield return ("", "posterior a " + ObsBeforeFix + " · anterior a " + ObsAfterFix + " obs.");
            yield return ("", Fix.AtMs > 0 ? "registrada " + ReceiverFix.DateText(Fix.AtMs) : "fecha no registrada");
            if (DistanceText.Length > 0) yield return ("", "distancia " + DistanceText);
        }
        else
        {
            yield return ("", "sin posición conocida: sin enlace ni distancia");
            if (!string.IsNullOrEmpty(hint)) yield return ("", "pista (no se usa): " + hint);
        }
    }

    public string FixText => Fix == null ? "sin posición conocida" : Fix.Lat.ToString("0.0000", CultureInfo.InvariantCulture) + ", " + Fix.Lon.ToString("0.0000", CultureInfo.InvariantCulture) + " · " + ReceiverFix.Label(Fix.Kind) + (Fix.AtMs > 0 ? " · " + ReceiverFix.DateText(Fix.AtMs) : "");

    public string DistanceText => MinKm == null ? "" : MinKm.Value.ToString("0.0", CultureInfo.InvariantCulture) + (MaxKm!.Value - MinKm.Value >= 0.05 ? " a " + MaxKm.Value.ToString("0.0", CultureInfo.InvariantCulture) : "") + " km";
}
