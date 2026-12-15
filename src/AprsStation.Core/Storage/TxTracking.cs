using System.Text;
using System.Text.RegularExpressions;

namespace AprsStation.Core.Storage;

/// <summary>Una observacion de un paquete que ESTA estacion transmitio por RF: el mismo origen, destino e informacion llego por la conexion APRS-IS de la aplicacion (o el monitor), o se oyo de vuelta por radio (<see cref="ByRadio"/>).
/// <see cref="Igate"/> es la estacion que aparece tras la construccion «q» del camino (el iGate que lo subio, si la construccion es qAR/qAO); <see cref="KnownPath"/> es la ruta anterior a la «q»
/// (digipetidores, con «*» los usados). Solo es evidencia de que ALGUIEN lo recibio y lo subio: no hay reconstruccion de la ruta real mas alla de lo que el propio camino declara.</summary>
public sealed record TxObservation(long AtMs, string Igate, string QConstruct, string KnownPath, string RawPath, double DelaySeconds, int Candidates, string Own = "", string Via = "")
{
    /// <summary>true si la construccion «q» indica que el paquete entro por RF en un iGate (qAR verificado, qAO solo-recepcion); con otras (qAC, qAS, qAX…) la estacion nombrada es un servidor o cliente, no un iGate RF.</summary>
    public bool ViaRfIgate => QConstruct is "qAR" or "qAO";

    /// <summary>Misma estacion (indicativo base, ignorando el SSID): «QX0TST-1» y «QX0TST-10» son la misma estacion.</summary>
    public static bool SameStation(string a, string b)
    {
        static string B(string s) { s = (s ?? "").Trim().ToUpperInvariant(); int i = s.IndexOf('-'); return i < 0 ? s : s.Substring(0, i); }
        return B(a).Length > 0 && B(a) == B(b);
    }

    /// <summary>Evidencia de RECEPCION EXTERNA: el mismo paquete (ya exigido por el correlador: origen, destino e informacion exactos dentro de la ventana de la TX local) llego a APRS-IS por RF a traves de un iGate
    /// NOMBRADO (qAR o qAO con indicativo) que NO es una estacion propia. Un iGate propio reenviando una copia oida por RF, un servidor/cliente (qAC, qAS…) o una «q» sin indicativo no son confirmacion externa.</summary>
    public bool External => ByRadio ? !SameStation(Igate, Own) && LooksLikeStation(Igate)
        : ViaRfIgate && Igate.Length > 0 && !SameStation(Igate, Own) && LooksLikeStation(Igate) && RfPathCoherent;

    /// <summary>ESTA estacion oyo por radio como un digipeater (<see cref="Igate"/>: el primero con indicativo; en una retransmision, el posterior a esta estacion) volvia a emitir lo que ella habia transmitido. No depende de APRS-IS.</summary>
    public bool ByRadio => Via == RadioVia;
    public const string RadioVia = "radio";

    /// <summary>true si el camino ANTERIOR a la «q» no lleva marcas de origen en Internet (TCPIP, TCPXX) ni de «no pasar a RF» (NOGATE, RFONLY): un paquete con TCPIP en la ruta nacio en Internet, aunque lo lleve un qAR/qAO.</summary>
    public bool RfPathCoherent
    {
        get
        {
            foreach (var t in (KnownPath ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) { var u = t.TrimEnd('*').ToUpperInvariant(); if (u is "TCPIP" or "TCPXX" or "NOGATE" or "RFONLY") return false; }
            return true;
        }
    }

    /// <summary>El iGate nombrado tiene forma de indicativo (p. ej. «QX2KHQ-1»), no de nombre de servidor (p. ej. «T2CHILE») ni de texto libre. Un qAO/qAR con un nombre que no es una estacion no acredita recepcion por un iGate.</summary>
    public static bool LooksLikeStation(string s) => System.Text.RegularExpressions.Regex.IsMatch((s ?? "").Trim().ToUpperInvariant(), @"^[A-Z0-9]{1,3}[0-9][A-Z0-9]{0,3}[A-Z](-\d{1,2})?$");
    public DateTimeOffset AtUtc => DateTimeOffset.FromUnixTimeMilliseconds(AtMs);
}

/// <summary>Correlacion VERIFICABLE entre el historial de TX y lo que la aplicacion ya recibe (tabla <c>receptions</c>: APRS-IS y copias RF repetidas). Criterio: mismo origen, destino e informacion EXACTOS, recibido
/// desde el inicio efectivo de la emision hasta <see cref="WindowSeconds"/> despues de su fin. Si varias emisiones identicas son candidatas, la observacion se asigna a la MAS RECIENTE y se informa de cuantas eran.
/// No usa fuentes externas ni infiere digipetidores (solo los que la ruta de la copia declara): sin observacion no significa que no se recibiera (la conexion APRS-IS de la aplicacion solo ve lo que su filtro le entrega).</summary>
public static class TxTracking
{
    public const int WindowSeconds = 180, SkewSeconds = 3;
    private static readonly Regex QRx = new("^q[A-Z]{2}$", RegexOptions.Compiled);

    /// <summary>Interpreta el camino tal como lo entrego APRS-IS: «digi1,digi2*,qAR,IGATE».</summary>
    public static (string Known, string Q, string Igate) ParsePath(string path)
    {
        var t = (path ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); int q = Array.FindIndex(t, x => QRx.IsMatch(x));
        if (q < 0) return (string.Join(",", t), "", "");
        return (string.Join(",", t.Take(q)), t[q], q + 1 < t.Length ? t[q + 1] : "");
    }

    /// <summary>Emisiones que cuentan como «transmitidas localmente» (finalizadas); las canceladas, fallidas y rechazadas no se correlacionan.</summary>
    private static bool Eligible(TxRow r) => r.Stage == "finished" && r.Frame.Length > 0 && (r.PttOnMs ?? r.RequestedMs) != null;

    /// <summary>Indicativo que esta estacion puso en la ruta de una retransmision: el ultimo marcado como usado de la trama entregada.</summary>
    public static string RepeaterOf(string frame)
    {
        int colon = (frame ?? "").IndexOf(':'); if (colon < 0) return "";
        return frame!.Substring(0, colon).Split(',').Skip(1).LastOrDefault(h => h.EndsWith('*'))?.TrimEnd('*') ?? "";
    }

    /// <summary>El primer indicativo usado DESPUES de <paramref name="call"/> en la ruta (el digipeater que la oyo y la repitio), o vacio. Los alias sin indicativo (WIDE2*) no identifican a nadie.</summary>
    public static string NextRepeater(string path, string call)
    {
        if (call.Length == 0 || !UsedIn(path, call)) return "";
        var t = (path ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); int last = Array.FindLastIndex(t, x => x.EndsWith('*'));
        int mine = Array.FindIndex(t, x => string.Equals(x.TrimEnd('*'), call, StringComparison.OrdinalIgnoreCase));
        for (int i = mine + 1; i <= last; i++)
        {
            var h = t[i].TrimEnd('*').ToUpperInvariant();
            if (!h.StartsWith("WIDE") && !h.StartsWith("TRACE") && h != "RELAY" && TxObservation.LooksLikeStation(h) && !TxObservation.SameStation(h, call)) return h;
        }
        return "";
    }

    /// <summary>El primer digipeater CON INDICATIVO que la ruta declara usado, sin contar la propia estacion; vacio si ninguno (directa, solo alias o ruta de Internet).</summary>
    public static string FirstNamedHop(string path, string own)
        => AprsStation.Core.Position.RfRoute.Parse(path).Hops.Select(h => h.Call).FirstOrDefault(c => c != null && !TxObservation.SameStation(c, own)) ?? "";

    /// <summary>true si <paramref name="call"/> figura en la ruta como digipeater YA usado (lleva «*» o hay uno posterior con «*»).</summary>
    public static bool UsedIn(string path, string call)
    {
        var t = (path ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); int last = Array.FindLastIndex(t, x => x.EndsWith('*'));
        for (int i = 0; i <= last; i++) if (string.Equals(t[i].TrimEnd('*'), call, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Operaciones → observaciones (mas antiguas primero, una por iGate). Las operaciones sin observacion no aparecen en el resultado.</summary>
    public static Dictionary<string, List<TxObservation>> Correlate(SqliteDb db, IReadOnlyList<TxRow> rows, SqliteDb? monitor = null)
    {
        var res = new Dictionary<string, List<TxObservation>>(); var ops = rows.Where(Eligible).ToList(); if (ops.Count == 0) return res;
        long Start(TxRow r) => r.PttOnMs ?? r.RequestedMs!.Value; long End(TxRow r) => Math.Max(Start(r), r.EndedMs ?? Start(r));
        long from = ops.Min(Start) - SkewSeconds * 1000L, to = ops.Max(End) + WindowSeconds * 1000L;
        var sources = ops.Select(o => o.Source.ToUpperInvariant()).Distinct().ToList(); if (sources.Count == 0 || sources.Count > 50) return res;
        string inList = string.Join(",", sources.Select(_ => "?"));
        var args = new List<object?> { from, to }; args.AddRange(sources);
        var rx = db.Query("SELECT p.source,p.dest,p.info,r.at_ms,r.path FROM receptions r JOIN packets p ON p.id=r.packet_id WHERE r.medium='IS' AND r.at_ms>=? AND r.at_ms<=? AND UPPER(p.source) IN (" + inList + ") ORDER BY r.at_ms", args.ToArray());
        var all = rx.Select(r => (Src: (string)r[0]!, Dst: (string)r[1]!, Info: Encoding.Latin1.GetString((byte[])r[2]!), At: (long)r[3]!, Path: r[4] as string ?? "", Via: "")).ToList();
        if (monitor != null)       // copias vistas por el monitor de seguimiento (base aparte): mismas reglas de correlacion
        {
            try
            {
                var margs = new List<object?> { from, to }; margs.AddRange(sources);
                foreach (var r in monitor.Query("SELECT source,dest,info,at_ms,path,server FROM own_reports WHERE at_ms>=? AND at_ms<=? AND UPPER(source) IN (" + inList + ") ORDER BY at_ms", margs.ToArray()))
                    all.Add((Src: (string)r[0]!, Dst: (string)r[1]!, Info: Encoding.Latin1.GetString((byte[])r[2]!), At: (long)r[3]!, Path: r[4] as string ?? "", Via: "monitor " + (r[5] as string ?? "")));
            }
            catch (Exception) { }
            all.Sort((a, b) => a.At.CompareTo(b.At));
        }
        // Copias oidas de vuelta POR RADIO: otro digipeater volvio a emitir lo que esta estacion transmitio. Es evidencia directa y no depende de APRS-IS (que ademas descarta las copias repetidas sin mirar la ruta).
        {
            foreach (var r in db.Query("SELECT p.source,p.dest,p.info,r.at_ms,r.path FROM receptions r JOIN packets p ON p.id=r.packet_id WHERE r.medium='RF' AND r.at_ms>=? AND r.at_ms<=? AND UPPER(p.source) IN (" + inList + ") ORDER BY r.at_ms", args.Take(2 + sources.Count).ToArray()))
            {
                string src = (string)r[0]!, dst = (string)r[1]!, info = Encoding.Latin1.GetString((byte[])r[2]!), path = r[4] as string ?? ""; long at = (long)r[3]!;
                var cand = ops.Where(o => string.Equals(o.Source, src, StringComparison.OrdinalIgnoreCase) && string.Equals(o.Dest, dst, StringComparison.OrdinalIgnoreCase) && o.Content == info
                                          && at >= Start(o) && at <= End(o) + WindowSeconds * 1000L).ToList();
                if (cand.Count == 0) continue; var op = cand.OrderByDescending(Start).First(); bool repeat = op.Kind == "Digipeat";
                // retransmision: cuenta quien la repitio DESPUES de esta estacion; transmision propia: el primer digipeater con indicativo que la ruta declara usado
                var own = repeat ? RepeaterOf(op.Frame) : op.Source; var next = repeat ? NextRepeater(path, own) : FirstNamedHop(path, own); if (next.Length == 0) continue;
                if (!res.TryGetValue(op.OpId, out var list)) res[op.OpId] = list = new List<TxObservation>();
                if (!list.Any(x => repeat ? string.Equals(x.Igate, next, StringComparison.OrdinalIgnoreCase) : string.Equals(x.RawPath, path, StringComparison.OrdinalIgnoreCase)))      // propia: cada ruta distinta documenta sus tramos
                    list.Add(new TxObservation(at, next, "", path, path, Math.Max(0, (at - End(op)) / 1000.0), cand.Count, own, TxObservation.RadioVia));
            }
        }
        foreach (var r in all)
        {
            string src = r.Src, dst = r.Dst, info = r.Info; long at = r.At; string path = r.Path;
            var cand = ops.Where(o => string.Equals(o.Source, src, StringComparison.OrdinalIgnoreCase) && string.Equals(o.Dest, dst, StringComparison.OrdinalIgnoreCase) && o.Content == info
                                      && at >= Start(o) - SkewSeconds * 1000L && at <= End(o) + WindowSeconds * 1000L).ToList();
            if (cand.Count == 0) continue;
            var op = cand.OrderByDescending(Start).First(); var (known, q, igate) = ParsePath(path);
            // Retransmision del digipeater: el paquete es de OTRA estacion y llega a APRS-IS tambien sin pasar por aqui. Solo es evidencia si la copia declara que paso por ESTA estacion.
            string own = op.Source;
            if (op.Kind == "Digipeat") { own = RepeaterOf(op.Frame); if (own.Length == 0 || !UsedIn(known, own)) continue; }
            if (!res.TryGetValue(op.OpId, out var list)) res[op.OpId] = list = new List<TxObservation>();
            if (igate.Length > 0 && list.Any(x => !x.ByRadio && string.Equals(x.Igate, igate, StringComparison.OrdinalIgnoreCase))) continue;          // un iGate, una observacion (la mas antigua)
            list.Add(new TxObservation(at, igate, q, known, path, Math.Max(0, (at - End(op)) / 1000.0), cand.Count, own, r.Via));
        }
        return res;
    }
}
