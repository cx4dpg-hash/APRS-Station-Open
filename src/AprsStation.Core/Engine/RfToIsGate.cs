using System.Text;
using System.Text.RegularExpressions;
using AprsStation.Core.AprsIs;
using AprsStation.Core.Tx;

namespace AprsStation.Core.Engine;

public enum GateVerdict { Forwarded, Rejected }

public sealed record GateDecision(GateVerdict Verdict, string Reason, string? Line, RfPacket Packet)
{
    /// <summary>Ticket de la linea aceptada en la cola de APRS-IS (0 si no se encolo o la salida no lo informa).</summary>
    public long Ticket { get; init; }
    /// <summary>true si se rechazo por ser duplicado de un paquete reenviado hace menos de la ventana (no es un rechazo por regla).</summary>
    public bool Duplicate { get; init; }
}

public sealed record GateOptions
{
    /// <summary>false (siempre, hasta que exista IS→RF): <c>qAO</c> = iGate SOLO de recepcion. <c>qAR</c> afirma que el iGate puede transmitir, y esta aplicacion no reenvia APRS-IS a RF.</summary>
    public bool UseQar { get; init; } = false;
    /// <summary>Un paquete con el mismo origen, destino e informacion (sin CR/LF/espacios finales) reenviado hace menos de esto se descarta (30 s, como exige APRS-IS).</summary>
    public TimeSpan DedupeWindow { get; init; } = TimeSpan.FromSeconds(30);
    public int DedupeHistory { get; init; } = 512;
}

/// <summary>Reenvio RF→APRS-IS (iGate de solo recepcion). Entrada: <see cref="RfPacket"/> con su <see cref="RfPacket.Exact"/> (bytes AX.25 reales del volcado de Dire Wolf); sin ellos se RECHAZA: la linea de
/// consola sola no es lo bastante fiel (ver <see cref="DirewolfConsoleParser"/>). Reglas (APRS-IS «IGating» y el propio iGate de Dire Wolf):
/// <list type="number">
/// <item>solo tramas APRS UI/PID 0xF0, sin correccion de bits (FIX_BITS), con informacion no vacia;</item>
/// <item>nunca si la ruta lleva TCPIP, TCPXX, NOGATE o RFONLY (trafico de Internet o marcado para no reenviar), ni una construccion q (no existen en RF);</item>
/// <item>nunca consultas generales (tipo de dato «?»);</item>
/// <item>tercero «}»: si el encabezado externo lleva alguno de los anteriores se descarta; si no, se reenvia el paquete INTERNO (desenvuelto), que se vuelve a comprobar;</item>
/// <item>la informacion se corta en el primer CR o LF; NUL o linea de mas de 510 caracteres: se descarta (no se altera ni trunca);</item>
/// <item>no se reenvian paquetes cuyo origen es esta estacion (los propios salen por su canal) y se descartan duplicados de 30 s;</item>
/// <item>linea final: <c>ORIGEN&gt;DESTINO[,RUTA con *],qAO,SESION:informacion</c>, con origen, destino, ruta y bytes tal como se recibieron.</item>
/// </list>
/// Escribe SOLO por <see cref="IAprsIsGateSink"/> (la misma unica conexion, con su propia cola y limite). No conoce el transporte, el controlador ni el motor de TX: ningun paquete puede llegar a RF.</summary>
public sealed class RfToIsGate : IRfToIsGate
{
    private readonly IAprsIsGateSink _sink; private readonly Func<string> _own; private readonly IClock _clock; private readonly GateOptions _o;
    private readonly Queue<(string key, DateTimeOffset at)> _seen = new(); private readonly object _lk = new();
    private readonly Dictionary<string, long> _reasons = new(); private long _fwd, _rej;
    public event Action<GateDecision>? Decided;
    /// <summary>¿Se declara «qAR» (iGate capaz de entregar mensajes a RF) para los paquetes de ESTA estacion de origen? La pone el anfitrion; null = nunca. Si no, «qAO». Solo cuenta si ademas esta estacion la entregaria ahora (TX autorizado y dentro del alcance).</summary>
    public Func<string, bool>? QarFor { get; set; }

    public RfToIsGate(IAprsIsGateSink sink, Func<string> ownCallsign, IClock? clock = null, GateOptions? options = null)
    { _sink = sink; _own = ownCallsign; _clock = clock ?? new SystemClock(); _o = options ?? new GateOptions(); }

    public long Forwarded { get { lock (_lk) return _fwd; } }
    public long Rejected { get { lock (_lk) return _rej; } }
    public IReadOnlyDictionary<string, long> RejectionsByReason() { lock (_lk) return new Dictionary<string, long>(_reasons); }

    public RfToIsOutcome Offer(RfPacket p)
    {
        GateDecision d;
        try { d = Evaluate(p); } catch (Exception e) { d = new GateDecision(GateVerdict.Rejected, "error interno del reenvio: " + e.GetType().Name, null, p); }
        lock (_lk)
        {
            if (d.Verdict == GateVerdict.Forwarded) _fwd++; else { _rej++; var k = d.Reason; _reasons[k] = _reasons.GetValueOrDefault(k) + 1; }
        }
        try { Decided?.Invoke(d); } catch (Exception) { }
        return d.Verdict == GateVerdict.Forwarded ? RfToIsOutcome.Forwarded : RfToIsOutcome.Dropped;
    }

    private static readonly Regex CallRx = new("^[A-Z0-9]{1,6}(-([0-9]|1[0-5]))?$", RegexOptions.Compiled);
    private static readonly Regex DigiRx = new("^[A-Z0-9]{1,9}(-([0-9]|1[0-5]))?\\*?$", RegexOptions.Compiled);

    private static string NoSsid(string name) { name = name.TrimEnd('*'); int d = name.IndexOf('-'); return d > 0 ? name.Substring(0, d) : name; }
    private static bool Forbidden(IEnumerable<string> path, out string why)
    {
        foreach (var h in path)
        {
            var n = NoSsid(h);
            if (AprsIsGateLine.ForbiddenPath.Contains(n)) { why = "la ruta lleva " + n; return true; }
            if (Regex.IsMatch(n, "^q[A-Za-z]{2}$")) { why = "la ruta ya lleva una construccion q (" + n + ")"; return true; }
        }
        why = ""; return false;
    }

    private bool SafeQar(string src) { try { return QarFor?.Invoke(src) == true; } catch (Exception) { return false; } }

    private GateDecision Evaluate(RfPacket p)
    {
        GateDecision Rej(string why) => new(GateVerdict.Rejected, why, null, p);
        var ax = p.Exact;
        if (ax == null) return Rej("sin trama exacta (falta el volcado hexadecimal -d p de Dire Wolf)");
        if (!ax.IsAprsUi) return Rej("no es una trama APRS UI con PID 0xF0");
        if (p.Meta?.FixBits != null) return Rej("trama reparada por correccion de bits (" + p.Meta.FixBits + ")");
        if (!ax.UsedPrefixOnly) return Rej("digipetidores usados no consecutivos");

        string src = ax.Source, dst = ax.Destination; var path = ax.Digis.Count == 0 ? new List<string>() : ax.PathText().Split(',').ToList();
        string info = ax.InfoLatin1();

        for (int depth = 0; ; depth++)
        {
            if (Forbidden(path, out var why)) return Rej(why);
            if (info.Length > 0 && info[0] == '}')                              // tercero: se reenvia el paquete interno
            {
                if (depth >= 3) return Rej("paquetes de terceros anidados demasiado profundos");
                var inner = info.Substring(1); int gt = inner.IndexOf('>'), colon = inner.IndexOf(':');
                if (gt <= 0 || colon < gt) return Rej("paquete de tercero no interpretable");
                var parts = inner.Substring(gt + 1, colon - gt - 1).Split(',');
                src = inner.Substring(0, gt); dst = parts[0]; path = parts.Skip(1).ToList(); info = inner.Substring(colon + 1);
                if (!CallRx.IsMatch(src) || dst.Length == 0 || path.Any(h => !DigiRx.IsMatch(h))) return Rej("paquete de tercero con direcciones invalidas");
                continue;
            }
            break;
        }
        if (!CallRx.IsMatch(src)) return Rej("origen invalido");
        if (info.Length == 0) return Rej("informacion vacia");
        if (info[0] == '?') return Rej("consulta general (tipo de dato «?»)");
        int cut = info.IndexOfAny(new[] { '\r', '\n' }); if (cut >= 0) info = info.Substring(0, cut);
        if (info.Length == 0) return Rej("informacion vacia tras cortar en CR/LF");
        if (info.Contains('\0')) return Rej("la informacion contiene NUL (no admitido en APRS-IS)");

        var own = (_own() ?? "").ToUpperInvariant();
        if (own.Length > 0 && (string.Equals(src, own, StringComparison.OrdinalIgnoreCase) || string.Equals(src, _sink.LoginCallsign, StringComparison.OrdinalIgnoreCase)))
            return Rej("el origen es esta estacion (sus paquetes propios salen por su canal)");

        var now = _clock.UtcNow; var key = src + ">" + dst + ":" + info.TrimEnd('\r', '\n', ' ');
        lock (_lk)
        {
            while (_seen.Count > 0 && now - _seen.Peek().at > _o.DedupeWindow) _seen.Dequeue();
            if (_seen.Any(s => s.key == key)) return Rej("duplicado de los ultimos " + (int)_o.DedupeWindow.TotalSeconds + " s") with { Duplicate = true };
        }
        if (!_sink.IsConnected) return Rej("APRS-IS sin sesion verificada (no se acumulan paquetes atrasados)");

        var line = src + ">" + dst + (path.Count > 0 ? "," + string.Join(",", path) : "") + "," + (_o.UseQar || SafeQar(src) ? "qAR" : "qAO") + "," + _sink.LoginCallsign + ":" + info;
        var send = _sink.SendGated(line);
        if (!send.Ok) return Rej("APRS-IS no lo acepto: " + send.Detail);
        lock (_lk) { _seen.Enqueue((key, now)); while (_seen.Count > _o.DedupeHistory) _seen.Dequeue(); }
        return new GateDecision(GateVerdict.Forwarded, "reenviado", line, p) { Ticket = send.Ticket };
    }
}
