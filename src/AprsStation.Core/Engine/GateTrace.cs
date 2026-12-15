using System.Text;
using AprsStation.Core.AprsIs;

namespace AprsStation.Core.Engine;

/// <summary>Etapa de un paquete RF dentro del reenvio RF→APRS-IS. Solo se afirma lo que el motor SABE:
/// <list type="bullet">
/// <item><b>Queued</b>: aceptado en la cola de la conexion, aun sin escribir.</item>
/// <item><b>Written</b>: escrito en el socket de la conexion APRS-IS. APRS-IS no devuelve acuse por paquete: NO hay confirmacion externa de que el servidor lo acepto o lo difundio.</item>
/// <item><b>NotWritten</b>: estuvo en cola y no se escribio (caduco, se paro la conexion o fallo la escritura).</item>
/// <item><b>Rejected</b> / <b>Duplicate</b>: la pasarela no lo reenvio (regla / duplicado de 30 s).</item>
/// <item><b>Undetermined</b>: no se puede saber (p. ej. la aplicacion se cerro con el paquete en cola, o la salida no informa el resultado).</item>
/// </list></summary>
public enum GateStage { Rejected, Duplicate, Queued, Written, NotWritten, Undetermined }

/// <summary>Un paquete RF y su recorrido por el reenvio. <see cref="Run"/>+<see cref="Seq"/> identifican la recepcion (una fila por decision, nunca una copia del paquete: la informacion solo viaja hasta el almacen,
/// que la enlaza con su paquete unico). Cada cambio de etapa produce una nueva instantanea del MISMO (Run, Seq).</summary>
public sealed record GateEntry(long Run, long Seq, long RfMs, string Source, string Dest, string Route, byte[] Info, GateStage Stage, string Reason, long? QueuedMs, long? WrittenMs, long? EndedMs);

/// <summary>Contadores separados del reenvio en esta ejecucion. Invariantes: <c>Evaluated = Unique + Duplicates</c> y <c>Unique = Rejected + Pending + Written + NotWritten + Undetermined</c>.</summary>
public sealed record GateCounters(long Evaluated, long Unique, long Duplicates, long Rejected, long Pending, long Written, long NotWritten, long Undetermined = 0);

public static class GateText
{
    public static string Name(GateStage s) => s switch { GateStage.Rejected => "rejected", GateStage.Duplicate => "duplicate", GateStage.Queued => "queued", GateStage.Written => "written", GateStage.NotWritten => "notwritten", _ => "undetermined" };
    public static GateStage Parse(string? s) => s switch { "rejected" => GateStage.Rejected, "duplicate" => GateStage.Duplicate, "queued" => GateStage.Queued, "written" => GateStage.Written, "notwritten" => GateStage.NotWritten, _ => GateStage.Undetermined };

    /// <summary>Texto completo de la etapa. «Escrito en conexión» no es «confirmado»: la confirmacion externa es otra cosa y siempre se dice.</summary>
    public static string Label(GateStage s) => s switch
    {
        GateStage.Queued => "En cola (aceptado, aún no escrito)",
        GateStage.Written => "Escrito en conexión (sin confirmación externa)",
        GateStage.NotWritten => "No escrito (descartado antes de escribirse)",
        GateStage.Rejected => "Rechazado (no se reenvía)",
        GateStage.Duplicate => "Duplicado descartado (ya reenviado hace menos de 30 s)",
        _ => "No determinado",
    };

    /// <summary>Texto corto para la columna de la tabla.</summary>
    public static string Short(GateStage s) => s switch
    {
        GateStage.Queued => "En cola", GateStage.Written => "Escrito en conexión", GateStage.NotWritten => "No escrito", GateStage.Rejected => "Rechazado", GateStage.Duplicate => "Duplicado", _ => "No determinado",
    };

    public const string ExternalNone = "Sin confirmación externa: APRS-IS no devuelve acuse por paquete (el servidor puede descartarlo, p. ej. por duplicado).";

    private static string Time(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("HH:mm:ss.fff");
    private static string Date(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    /// <summary>Detalle de un paquete: indicativo, hora, ruta RF, motivo de rechazo y hora de escritura en APRS-IS cuando corresponde. <paramref name="entry"/> null = sin dato (No determinado).</summary>
    public static string Describe(string source, GateStage? stage, string? reason, long? rfMs, string? route, long? queuedMs, long? writtenMs, long? endedMs, int duplicates)
    {
        var sb = new StringBuilder();
        if (stage == null)
        {
            sb.AppendLine("Reenvío RF → APRS-IS: No determinado");
            sb.AppendLine("  No hay registro del reenvío de este paquete (anterior a la trazabilidad, otro perfil o reenvío desactivado). No se supone ningún resultado.");
            return sb.ToString();
        }
        sb.AppendLine("Reenvío RF → APRS-IS: " + Label(stage.Value));
        sb.AppendLine("  Indicativo: " + source + (rfMs != null ? " · recibido por RF: " + Date(rfMs.Value) : "") + " · ruta RF: " + (string.IsNullOrEmpty(route) ? "directo" : route));
        if (queuedMs != null) sb.AppendLine("  Puesto en cola: " + Time(queuedMs.Value));
        if (stage == GateStage.Written && writtenMs != null) sb.AppendLine("  Escrito en la conexión APRS-IS: " + Time(writtenMs.Value));
        if (stage == GateStage.NotWritten && endedMs != null) sb.AppendLine("  Descartado: " + Time(endedMs.Value));
        if (stage == GateStage.Written) sb.AppendLine("  " + ExternalNone);
        if (stage == GateStage.Queued) sb.AppendLine("  Aún no se ha escrito en la conexión: no hay hora de escritura.");
        if (stage is GateStage.Rejected or GateStage.Duplicate or GateStage.NotWritten or GateStage.Undetermined && !string.IsNullOrEmpty(reason))
            sb.AppendLine("  " + (stage == GateStage.NotWritten ? "Motivo: " : stage == GateStage.Undetermined ? "Por qué no se sabe: " : "Motivo de rechazo: ") + reason);
        if (duplicates > 0) sb.AppendLine("  Copias duplicadas descartadas: " + duplicates);
        return sb.ToString();
    }
}

/// <summary>Sigue cada paquete RF desde la decision de la pasarela hasta el resultado de su escritura en la conexion APRS-IS, y lleva los contadores. Es el UNICO que une la decision (<see cref="GateDecision"/>)
/// con el resultado posterior (<see cref="GateLineOutcome"/>) por el ticket de la cola; si el resultado llega antes que la decision (hilos distintos) lo guarda hasta que llegue. Los eventos <see cref="Changed"/> se
/// emiten fuera del cerrojo y en orden por entrada.</summary>
public sealed class GateTracker
{
    private static long _lastRun;
    private readonly object _lk = new(); private readonly Func<DateTimeOffset> _now;
    private readonly Dictionary<long, GateEntry> _pending = new(); private readonly Dictionary<long, GateLineOutcome> _early = new();
    private long _seq, _eval, _dups, _rej, _written, _notWritten, _undet;
    public long Run { get; }
    public event Action<GateEntry>? Changed;

    public GateTracker(Func<DateTimeOffset>? now = null)
    {
        _now = now ?? (() => DateTimeOffset.UtcNow);
        long r = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); while (true) { long l = Interlocked.Read(ref _lastRun); long n = Math.Max(r, l + 1); if (Interlocked.CompareExchange(ref _lastRun, n, l) == l) { Run = n; break; } }
    }

    public GateCounters Counters() { lock (_lk) return Make(); }
    private GateCounters Make() => new(_eval, _eval - _dups, _dups, _rej, _pending.Count, _written, _notWritten, _undet);

    public void OnDecision(GateDecision d)
    {
        var p = d.Packet; var emit = new List<GateEntry>();
        lock (_lk)
        {
            _seq++; _eval++; long now = _now().ToUnixTimeMilliseconds(); long rfMs = p.At.ToUnixTimeMilliseconds();
            var info = p.Exact?.Info ?? Encoding.Latin1.GetBytes(p.Info); var route = string.Join(",", p.Path);
            GateStage st; string reason = d.Reason; long? qMs = null;
            if (d.Verdict == GateVerdict.Forwarded)
            {
                if (d.Ticket == 0) { st = GateStage.Undetermined; reason = "la salida de APRS-IS no informa si se escribió"; _undet++; }
                else { st = GateStage.Queued; qMs = now; }
            }
            else if (d.Duplicate) { st = GateStage.Duplicate; _dups++; }
            else { st = GateStage.Rejected; _rej++; }
            var e = new GateEntry(Run, _seq, rfMs, p.Source, p.Destination, route, info, st, reason, qMs, null, null);
            emit.Add(e);
            if (st == GateStage.Queued)
            {
                _pending[d.Ticket] = e;
                if (_early.Remove(d.Ticket, out var o)) { var f = Apply(d.Ticket, o); if (f != null) emit.Add(f); }
            }
        }
        Raise(emit);
    }

    public void OnOutcome(GateLineOutcome o)
    {
        GateEntry? f;
        lock (_lk)
        {
            if (!_pending.ContainsKey(o.Ticket)) { if (_early.Count >= 256) _early.Clear(); _early[o.Ticket] = o; return; }       // llego antes que su decision
            f = Apply(o.Ticket, o);
        }
        if (f != null) Raise(new[] { f });
    }

    /// <summary>Al parar el motor: lo que siga en cola ya no se escribira.</summary>
    public void FlushPending(string why)
    {
        var emit = new List<GateEntry>();
        lock (_lk) foreach (var t in _pending.Keys.ToList()) { var f = Apply(t, new GateLineOutcome(t, GateLineResult.Discarded, _now(), why)); if (f != null) emit.Add(f); }
        Raise(emit);
    }

    private GateEntry? Apply(long ticket, GateLineOutcome o)       // con el cerrojo tomado
    {
        if (!_pending.Remove(ticket, out var e)) return null;
        long ms = o.At.ToUnixTimeMilliseconds();
        if (o.Result == GateLineResult.Written) { _written++; return e with { Stage = GateStage.Written, Reason = "escrito en la conexión", WrittenMs = ms, EndedMs = ms }; }
        _notWritten++; return e with { Stage = GateStage.NotWritten, Reason = o.Detail, EndedMs = ms };
    }

    private void Raise(IEnumerable<GateEntry> l)
    {
        var h = Changed; if (h == null) return;
        foreach (var e in l) { try { h(e); } catch (Exception) { } }
    }
}
