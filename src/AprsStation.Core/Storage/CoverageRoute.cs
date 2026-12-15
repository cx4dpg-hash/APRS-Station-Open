using System.Text.RegularExpressions;
using AprsStation.Core.Position;

namespace AprsStation.Core.Storage;

/// <summary>Un tramo SUSTENTADO de un record: dos nodos consecutivos con indicativo. <see cref="TouchesOwn"/> = el tramo que toca a esta estacion (en TX, el primero; en RX, el ultimo): se dibuja continuo; los demas, discontinuos.</summary>
public sealed record CoverageSegment(string From, string To, bool TouchesOwn, bool ToIgate);

/// <summary>Recorrido de UN record de cobertura segun su propia evidencia. La distancia del record es entre sus extremos; eso NO es un enlace de radio entre ellos: solo se unen nodos consecutivos que la ruta declara.</summary>
public static class CoverageRoute
{
    /// <summary>Nodo que representa a esta estacion.</summary>
    public const string Own = "";
    private static readonly Regex PathInEvidence = new("ruta «([^»]*)»", RegexOptions.Compiled);

    /// <summary>Nodos en el ORDEN DEL PAQUETE: RX = origen → digipeaters → esta estacion; TX = esta estacion → digipeaters → receptor del record. null = salto que la evidencia no identifica.</summary>
    public static IReadOnlyList<string?> Chain(CoverageRecord r, string own)
    {
        var call = r.Call.ToUpperInvariant();
        if (r.Kind == CoverageRecord.RxDirect) return new[] { call, Own };
        if (r.Kind == CoverageRecord.TxDirect) return new[] { Own, call };
        if (r.Kind == CoverageRecord.RxDigi)
        {
            int gt = r.Frame.IndexOf('>'), co = r.Frame.IndexOf(':'); var head = gt > 0 && co > gt ? r.Frame.Substring(gt + 1, co - gt - 1) : "";
            int c = head.IndexOf(','); var hops = Calls(c < 0 ? "" : head.Substring(c + 1), own);
            if (hops.Count == 0) hops.Add(null);          // se sabe que hubo digipeater, no cual
            hops.Insert(0, call); hops.Add(Own); return hops;
        }
        var m = PathInEvidence.Match(r.Evidence); var path = m.Success ? m.Groups[1].Value : "";
        if (r.Evidence.StartsWith("retransmisión mía", StringComparison.Ordinal))          // el recorrido empieza en esta estacion: lo anterior es la recepcion del paquete ajeno
        {
            var all = path.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            int me = all.FindIndex(t => own.Length > 0 && TxObservation.SameStation(t.TrimEnd('*'), own));
            path = me < 0 ? "" : string.Join(",", all.Skip(me + 1));
        }
        var tx = Calls(path, own); int at = tx.FindLastIndex(h => h != null && TxObservation.SameStation(h, call));
        if (at >= 0) tx.RemoveRange(at + 1, tx.Count - at - 1);
        else { if (tx.Count == 0) tx.Add(null); tx.Add(call); }
        tx.Insert(0, Own); return tx;
    }

    private static List<string?> Calls(string path, string own) => RfRoute.Parse(path).Hops.Where(h => h.Call == null || own.Length == 0 || !TxObservation.SameStation(h.Call, own)).Select(h => h.Call).ToList();

    /// <summary>Solo los pares consecutivos con indicativo en ambos extremos: un salto desconocido nunca se puentea.</summary>
    public static IEnumerable<CoverageSegment> Segments(CoverageRecord r, string own)
    {
        var chain = Chain(r, own); bool igate = r.IsTx && r.Evidence.Contains("iGate «", StringComparison.Ordinal);
        for (int i = 0; i + 1 < chain.Count; i++)
        {
            if (chain[i] is not { } a || chain[i + 1] is not { } b) continue;
            yield return new CoverageSegment(a, b, r.IsTx ? i == 0 : i + 2 == chain.Count, igate && i + 2 == chain.Count);
        }
    }

    /// <summary>Texto del recorrido para la ficha del mapa; «?» es un salto desconocido.</summary>
    public static string Describe(CoverageRecord r, string own) => string.Join(" → ", Chain(r, own).Select(n => n == null ? "?" : n.Length == 0 ? "mi estación" : n));
}
