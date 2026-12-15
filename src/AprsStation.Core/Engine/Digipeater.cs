using System.Text;
using System.Text.RegularExpressions;
using AprsStation.Core.Model;
using AprsStation.Core.Tx;

namespace AprsStation.Core.Engine;

/// <summary>Que paso con un paquete. <see cref="NoRequest"/> y <see cref="NotActive"/> no se registran (no son eventos de esta estacion); <see cref="TxRefused"/> ya queda en el historial de TX o no se pudo intentar.</summary>
public enum DigiOutcome { Accepted, Duplicate, Excluded, RouteRejected, RateLimited, Unusable, TxRefused, NoRequest, NotActive }

public sealed record DigipeaterOptions
{
    /// <summary>Deshabilitado por defecto: solo el anfitrion lo activa, y solo con un perfil con TX y digipetidor activos.</summary>
    public bool Enabled { get; init; } = false;
    /// <summary>Alias del perfil. «WIDEn-N» (n y N de 1 a 7): atiende los saltos WIDEn-k con 1 ≤ k ≤ N (p. ej. «WIDE1-1» = relleno; «WIDE2-2» = WIDE2-1 y WIDE2-2). Cualquier otro: alias de sustitucion exacto.</summary>
    public IReadOnlyList<string> Aliases { get; init; } = Array.Empty<string>();
    /// <summary>Un paquete con el mismo origen, destino e informacion (la ruta no cuenta) repetido hace menos de esto se descarta.</summary>
    public TimeSpan DedupeWindow { get; init; } = TimeSpan.FromSeconds(30);
    public int MaxPerMinute { get; init; } = DigipeaterSettings.DefaultPerMinute;
    public int History { get; init; } = 1024;
    public DigipeaterMode Mode { get; init; } = DigipeaterMode.Regional;
    /// <summary>Indicativos de origen que nunca se retransmiten («QX1HH» = todos sus SSID; «QX1HH-2» = solo ese).</summary>
    public IReadOnlyList<string> Excluded { get; init; } = Array.Empty<string>();
    /// <summary>Saltos pendientes que como maximo puede pedir la ruta completa.</summary>
    public int MaxHops { get; init; } = 7;

    public static DigipeaterOptions From(DigipeaterSettings s) => new()
    { Enabled = s.Enabled, Mode = s.EffectiveMode(), Aliases = s.EffectiveAliases(), Excluded = s.EffectiveExcluded(), MaxPerMinute = s.MaxPerMinute, MaxHops = s.EffectiveMaxHops() };
}

public sealed record DigiDecision(bool Repeated, string Reason, string? Frame, RfPacket Packet, int Ax25Bytes = 0)
{
    public DigiOutcome Outcome { get; init; } = Repeated ? DigiOutcome.Accepted : DigiOutcome.NoRequest;
}

public sealed record DigiStats(long Received, long Repeated, long Discarded, IReadOnlyDictionary<string, long> Reasons)
{
    public IReadOnlyDictionary<DigiOutcome, long> Outcomes { get; init; } = new Dictionary<DigiOutcome, long>();
}

/// <summary>Digipeater APRS (NUCLEO). Entrada: <see cref="RfPacket"/> con su <see cref="RfPacket.Exact"/> (bytes AX.25 reales del volcado <c>-d p</c>): sin ellos no hay forma de conservar el contenido y se descarta.
/// Salida UNICA: el delegado <c>submit</c> = <see cref="TxEngine.SubmitDigipeat"/> (autorizacion → validacion → canal → modulacion → limites → <see cref="TxController"/>). No conoce audio, PTT ni transporte; lo que
/// el motor de TX no acepta se pierde (sin cola ni reintento).
/// <para>Reglas (algoritmo del digipetidor de Dire Wolf, <c>digipeater.c</c>, y practica del «New-N paradigm»; la pagina aprs.org/fix14439.html no se pudo leer, por lo que NO se implementa nada que solo ella defina):</para>
/// <list type="number">
/// <item>solo paquetes recibidos por RF por el decodificador de la aplicacion; nunca trafico de APRS-IS ni «third party» con TCPIP/TCPXX; origenes excluidos por el operador; limite de saltos pedidos por la ruta completa;</item>
/// <item>solo tramas APRS UI/PID 0xF0, sin correccion de bits, con bits H consecutivos; se mira UNICAMENTE el primer digipetidor sin usar;</item>
/// <item>nunca el origen propio, ni una trama que ya lleve esta estacion entre los digipetidores usados; nunca rutas con TCPIP/TCPXX/q/I (no existen en RF);</item>
/// <item>duplicados (origen, destino e informacion) de 30 s; limite por minuto; hasta 8 digipetidores;</item>
/// <item>el salto se atiende solo si coincide con el indicativo propio (se marca usado), un alias exacto del perfil (se sustituye por el propio, usado) o <c>WIDEn-k</c> configurado: k = 1 sustituye el salto por el propio
/// (usado); k &gt; 1 inserta el propio (usado) delante y baja el salto a k-1 (si la ruta ya tiene 8 digipetidores solo se baja); k mayor que el configurado o sin configurar: se descarta;</item>
/// <item>se conserva el origen, destino, control, PID y los bytes de la informacion; solo cambia la ruta. La informacion se transmite como texto TNC2 con <c>&lt;0xNN&gt;</c> para bytes no imprimibles o ≥ 0x80 y espacios finales;
/// si contiene literalmente un <c>&lt;0xNN&gt;</c> (ambiguo) o un NUL se descarta. Los bits C/R y reservados los regenera el modulador (APRS no los usa).</item>
/// </list></summary>
public sealed class Digipeater
{
    private static readonly Regex WideRx = new("^WIDE([1-7])-([1-7])$", RegexOptions.Compiled);
    private static readonly Regex HopRx = new("^WIDE([1-7])(?:-([0-9]|1[0-5]))?$", RegexOptions.Compiled);
    private static readonly Regex EscRx = new("<0x[0-9A-Fa-f]{2}>", RegexOptions.Compiled);
    private static readonly Regex GenericRx = new("^(WIDE|TRACE|RELAY|ECHO)[0-9]?(?:-[0-9]{1,2})?$", RegexOptions.Compiled);
    private static readonly Regex ThirdRx = new("^\\}(?<src>[A-Za-z0-9-]{1,9})>(?<path>[^:]*):", RegexOptions.Compiled);
    private static readonly Regex ExclRx = new("^[A-Z0-9]{1,6}(-([0-9]|1[0-5]))?$", RegexOptions.Compiled);

    /// <summary>true si el texto sirve como indicativo excluido.</summary>
    public static bool IsExclusion(string? s) => s != null && ExclRx.IsMatch(s.Trim().ToUpperInvariant()) && s.Any(char.IsLetter);

    /// <summary>«QX1HH» coincide con cualquier SSID; «QX1HH-2» solo con ese; «QX1HH-0» solo sin SSID.</summary>
    public static bool Matches(string exclusion, string call)
    {
        var e = exclusion.Trim().ToUpperInvariant(); var c = call.Trim().ToUpperInvariant();
        if (e.EndsWith("-0")) return c == e.Substring(0, e.Length - 2);
        return e.Contains('-') ? c == e : c == e || c.StartsWith(e + "-");
    }

    private readonly Func<string, string, SubmitResult> _submit; private readonly Func<string> _own; private readonly IClock _clock; private readonly DigipeaterOptions _o;
    private readonly object _lk = new();
    private readonly Dictionary<string, DateTimeOffset> _seen = new(); private readonly Queue<DateTimeOffset> _times = new();
    private readonly Dictionary<string, long> _reasons = new(); private readonly Dictionary<DigiOutcome, long> _outcomes = new(); private long _rx, _ok, _no;
    public event Action<DigiDecision>? Decided;

    public Digipeater(Func<string, string, SubmitResult> submit, Func<string> ownCallsign, IClock? clock = null, DigipeaterOptions? options = null)
    { _submit = submit; _own = ownCallsign; _clock = clock ?? new SystemClock(); _o = options ?? new DigipeaterOptions(); }

    public bool Enabled => _o.Enabled;
    /// <summary>Indica si hay autorizacion de TX: sin ella no se evalua el envio (ni se registra nada). null = siempre.</summary>
    public Func<bool>? TxReady { get; init; }
    public DigipeaterOptions Options => _o;
    /// <summary>Recuerda lo ya retransmitido y los limites al cambiar los ajustes: apagar y encender no repite lo mismo.</summary>
    public void CopyMemoryFrom(Digipeater old)
    {
        List<KeyValuePair<string, DateTimeOffset>> seen; List<DateTimeOffset> times; lock (old._lk) { seen = old._seen.ToList(); times = old._times.ToList(); }
        lock (_lk) { foreach (var kv in seen) _seen[kv.Key] = kv.Value; foreach (var t in times) _times.Enqueue(t); }
    }
    public DigiStats Stats() { lock (_lk) return new DigiStats(_rx, _ok, _no, new Dictionary<string, long>(_reasons)) { Outcomes = new Dictionary<DigiOutcome, long>(_outcomes) }; }

    private static string NoSsid(string h) { h = h.TrimEnd('*'); int d = h.IndexOf('-'); return d > 0 ? h.Substring(0, d) : h; }

    public DigiDecision Offer(RfPacket p)
    {
        DigiDecision d;
        try { d = Evaluate(p); } catch (Exception e) { d = new DigiDecision(false, "error interno del digipeater: " + e.GetType().Name, null, p) { Outcome = DigiOutcome.Unusable }; }
        lock (_lk) { _outcomes[d.Outcome] = _outcomes.GetValueOrDefault(d.Outcome) + 1; _rx++; if (d.Repeated) _ok++; else { _no++; _reasons[d.Reason] = _reasons.GetValueOrDefault(d.Reason) + 1; } }
        try { Decided?.Invoke(d); } catch (Exception) { }
        return d;
    }

    /// <summary>Texto TNC2 de la informacion: imprimible tal cual; el resto (y los espacios finales) como «&lt;0xNN&gt;».</summary>
    internal static string InfoText(byte[] info)
    {
        int end = info.Length; while (end > 0 && info[end - 1] == 0x20) end--;
        var sb = new StringBuilder();
        for (int i = 0; i < info.Length; i++)
            if (info[i] >= 0x21 && info[i] <= 0x7E || (info[i] == 0x20 && i < end)) sb.Append((char)info[i]); else sb.Append("<0x").Append(info[i].ToString("x2")).Append('>');
        return sb.ToString();
    }

    private DigiDecision Evaluate(RfPacket p)
    {
        DigiDecision No(string why, DigiOutcome o = DigiOutcome.NoRequest) => new(false, why, null, p) { Outcome = o };
        if (!_o.Enabled) return No("digipeater deshabilitado", DigiOutcome.NotActive);
        if (p.Origin != "RF") return No(p.Origin == "KISS" ? "recibido por TNC KISS: sin detección de canal ocupado no se retransmite" : "solo se retransmiten paquetes recibidos por RF (origen " + p.Origin + ")", DigiOutcome.NotActive);
        var ax = p.Exact;
        if (ax == null) return No("sin trama exacta (falta el volcado -d p): no se puede conservar el contenido");
        if (!ax.IsAprsUi) return No("no es una trama APRS UI con PID 0xF0");
        if (p.Meta?.FixBits != null) return No("trama reparada por correccion de bits (" + p.Meta.FixBits + ")");
        if (!ax.UsedPrefixOnly) return No("digipetidores usados no consecutivos");
        var own = (_own() ?? "").ToUpperInvariant(); if (own.Length == 0) return No("indicativo propio no valido");
        if (string.Equals(ax.Source, own, StringComparison.OrdinalIgnoreCase)) return No("el origen es esta estacion (bucle)");
        if (ax.Digis.Any(h => h.Used && string.Equals(h.Call, own, StringComparison.OrdinalIgnoreCase))) return No("ya repetido por esta estacion (bucle)");
        int r = ax.Digis.ToList().FindIndex(h => !h.Used);
        if (r < 0) return No("sin digipetidor pendiente (la ruta ya esta agotada)");
        var infoLatin = ax.InfoLatin1();

        // --- que hace esta estacion con el primer salto sin usar
        var hop = ax.Digis[r].Call; var digis = ax.Digis.Select(h => (call: h.Call, used: h.Used)).ToList(); string how;
        var m = HopRx.Match(hop); WideSpecMatch w = default;
        if (string.Equals(hop, own, StringComparison.OrdinalIgnoreCase)) { digis[r] = (own, true); how = "indicativo propio explicito"; }
        else if (m.Success && (w = MatchWide(hop, m)).Known)
        {
            if (!w.Allowed) return No(w.Why!, DigiOutcome.RouteRejected);
            int k = w.Remaining;
            if (k == 1) { digis[r] = (own, true); how = $"{hop}: ultimo salto, sustituido por el indicativo propio"; }
            else
            {
                var dec = (m.Groups[0].Value.Substring(0, 5) + "-" + (k - 1), false);
                if (digis.Count < 8) { digis[r] = dec; digis.Insert(r, (own, true)); } else digis[r] = dec;
                how = $"{hop}: se inserta el indicativo propio y baja a {dec.Item1}";
            }
        }
        else if (_o.Aliases.Any(a => string.Equals(a, hop, StringComparison.OrdinalIgnoreCase) && !WideRx.IsMatch(a))) { digis[r] = (own, true); how = $"alias {hop} sustituido por el indicativo propio"; }
        else return No($"ninguna regla configurada atiende el salto {hop}", _o.Mode == DigipeaterMode.Regional && GenericRx.IsMatch(hop) ? DigiOutcome.RouteRejected : DigiOutcome.NoRequest);

        // --- a partir de aqui el paquete SI pide una retransmision a esta estacion: cada descarte se explica
        foreach (var h in ax.Digis)
        {
            var n = NoSsid(h.Call);
            if (n is "TCPIP" or "TCPXX" || Regex.IsMatch(n, "^q[A-Za-z]{2}$") || n.Length == 1 && n == "I") return No("la ruta lleva " + n + " (no existe en RF)", DigiOutcome.RouteRejected);
        }
        var third = ThirdRx.Match(infoLatin);
        if (third.Success && third.Groups["path"].Value.Split(',').Any(h => h.TrimEnd('*') is "TCPIP" or "TCPXX")) return No("paquete de APRS-IS (third party con TCPIP): no se retransmite", DigiOutcome.RouteRejected);
        foreach (var x in _o.Excluded)
            if (Matches(x, ax.Source) || (third.Success && Matches(x, third.Groups["src"].Value))) return No($"indicativo excluido ({x})", DigiOutcome.Excluded);
        int asked = ax.Digis.Skip(r).Sum(h => Requested(h.Call));
        if (asked > _o.MaxHops) return No($"la ruta pide {asked} saltos, mas de los {_o.MaxHops} admitidos", DigiOutcome.RouteRejected);
        if (ax.Info.Contains((byte)0)) return No("la informacion contiene NUL (no se puede retransmitir)", DigiOutcome.Unusable);
        if (EscRx.IsMatch(infoLatin)) return No("la informacion contiene un «<0xNN>» literal: ambiguo en la trama de texto, no se altera", DigiOutcome.Unusable);

        var now = _clock.UtcNow; var key = ax.Source + ">" + ax.Destination + ":" + infoLatin;
        lock (_lk)
        {
            if (_seen.TryGetValue(key, out var t0) && now - t0 <= _o.DedupeWindow) return No("duplicado de los ultimos " + (int)_o.DedupeWindow.TotalSeconds + " s", DigiOutcome.Duplicate);
            while (_times.Count > 0 && now - _times.Peek() > TimeSpan.FromMinutes(1)) _times.Dequeue();
            if (_times.Count >= _o.MaxPerMinute) return No("limite de " + _o.MaxPerMinute + " repeticiones por minuto", DigiOutcome.RateLimited);
        }
        if (TxReady != null && !TxReady()) return No("la transmisión no está habilitada", DigiOutcome.TxRefused);

        int last = digis.FindLastIndex(x => x.used);                                  // «*» en el ultimo usado (los anteriores tienen H tambien)
        var text = ax.Source + ">" + ax.Destination + string.Concat(digis.Select((x, i) => "," + x.call + (i == last ? "*" : ""))) + ":" + InfoText(ax.Info);
        var v = TncFrameValidator.ValidateRepeat(text);                               // el MISMO validador estricto del motor de TX: tamano real, sin truncar
        if (v.Frame == null) return No("trama no valida o demasiado grande para TX: " + string.Join(" ", v.Issues.Select(i => i.Message)), DigiOutcome.Unusable);
        var res = _submit(text, $"digipeat {ax.Source} · recibida por {ax.PathText()} · {how}");                      // UNICA via: TxEngine.SubmitDigipeat → TxController
        if (!res.Accepted) return No($"el motor de TX no lo acepto ({res.Stage}): {res.Message}", DigiOutcome.TxRefused);
        lock (_lk) { _seen[key] = now; _times.Enqueue(now); if (_seen.Count > _o.History) foreach (var k2 in _seen.Keys.Take(_seen.Count - _o.History + 64).ToList()) _seen.Remove(k2); }
        return new DigiDecision(true, how, text, p, v.Frame.Ax25Bytes);
    }

    /// <summary>Saltos que pide un elemento pendiente: WIDEn-k pide k; un indicativo o alias concreto, 1.</summary>
    private static int Requested(string call)
    {
        var m = HopRx.Match(call); if (!m.Success) return 1;
        return m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
    }

    private readonly record struct WideSpecMatch(bool Known, bool Allowed, int Remaining, string? Why);

    private WideSpecMatch MatchWide(string hop, Match m)
    {
        int n = int.Parse(m.Groups[1].Value); var name = "WIDE" + n;
        if (!m.Groups[2].Success) return new(true, false, 0, $"{hop} sin SSID: no hay saltos pendientes");
        int k = int.Parse(m.Groups[2].Value);
        int max = -1;
        foreach (var a in _o.Aliases) { var wm = WideRx.Match(a.ToUpperInvariant()); if (wm.Success && wm.Groups[1].Value == m.Groups[1].Value) max = Math.Max(max, int.Parse(wm.Groups[2].Value)); }
        if (max < 0) return new(false, false, 0, null);                               // no es un alias configurado: se evalua como alias exacto o se descarta
        if (k < 1) return new(true, false, 0, $"{hop} con SSID 0: no hay saltos pendientes");
        if (k > max) return new(true, false, 0, $"{hop}: {k} saltos, mas de los configurados ({name}-{max})");
        if (k > n) return new(true, false, 0, $"{hop}: pide mas saltos que su nivel");
        return new(true, true, k, null);
    }
}
