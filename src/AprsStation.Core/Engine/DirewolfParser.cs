using System.Text;
using System.Text.RegularExpressions;
using AprsStation.Core.Tx;

namespace AprsStation.Core.Engine;

public enum ParseKind { Ignored, Frame, Invalid, Duplicate }

public sealed record ParseResult(ParseKind Kind, RfPacket? Packet, string? Reason);

/// <summary>Interprete de la CONSOLA de Dire Wolf 1.8 (solo RX). Cada recepcion se imprime asi:
/// <code>
/// Digipeater WIDE1 (probably W0DIG-2) audio level = 27(7/5)    ||||||||_      ← quien se oyo + nivel (+ «[SINGLE]» si se corrigieron bits)
/// [0.3 10:00:01] ORIGEN&gt;DESTINO,DIGI1*,DIGI2:informacion                         ← la trama TNC2 (canal.rebanador hora)
/// ------                                                                         ┐ solo con «-d p»: volcado de los BYTES EXACTOS de la trama AX.25
/// U frame UI: p/f=0, No layer 3 protocol implemented., length = 97               │ (sin FCS): direcciones con sus bits H, control, PID e informacion
///   000:  66 a8 6a 64 …                                                          │
/// ------                                                                         ┘
/// MIC-E, House, …                                                                ← lineas descriptivas: se ignoran
/// (linea en blanco)
/// </code>
/// <b>La linea de la trama NO basta para reenviar a APRS-IS</b>: <c>ax25_safe_print</c> escribe <c>&lt;0xNN&gt;</c> para 0x00-0x1f, 0x7f, 0xfe, 0xff y un espacio final, pero NO escapa «&lt;»: un texto literal «&lt;0x1d&gt;» es
/// indistinguible de un byte 0x1d; los bytes 0x80-0xfd salen en bruto (y dependen de como se capture la consola); y no dice si la trama es UI/PID 0xF0. Con <paramref name="requireHexDump"/> la trama solo se
/// entrega cuando llega SU volcado hexadecimal, se decodifica desde los bytes y se comprueba que coincide con la linea impresa; entonces <see cref="RfPacket.Exact"/> lleva los bytes exactos. Sin volcado, o si no
/// coincide, se rechaza: nada se reconstruye ni se inventa. Solo se aceptan lineas «[canal.rebanador …]»: «[0L]» (lo que TRANSMITE esta estacion), «[ig]» y «[ig&gt;tx]» (APRS-IS) no son recepciones RF.</summary>
public sealed class DirewolfConsoleParser
{
    private static readonly Regex FrameRx = new(@"^\[(?<ch>\d+)\.(?<sl>\d+)(?: (?<t>\d{1,2}:\d{2}:\d{2}))?\] (?<f>.+)$", RegexOptions.Compiled);
    private static readonly Regex LevelRx = new(@"^(?<who>.+?) audio level = (?<lvl>\d+(?:\(\d+/\d+\))?)(?<rest>.*)$", RegexOptions.Compiled);
    private static readonly Regex FixRx = new(@"\[(?<fix>[A-Z]+)\]", RegexOptions.Compiled);
    private static readonly Regex Csi = new("\u001b\\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
    private static readonly Regex AddrRx = new("^[A-Z0-9]{1,6}(-([0-9]|1[0-5]))?$", RegexOptions.Compiled);
    private static readonly Regex LengthRx = new(@"length = (?<n>\d+)", RegexOptions.Compiled);
    private static readonly Regex DumpLineRx = new(@"^ {2}(?<off>[0-9a-f]{3}): ", RegexOptions.Compiled);
    public const int MaxFrameChars = 700;
    public const int MaxFrameBytes = 330;

    private sealed class Pending
    {
        public string F = ""; public string? T; public string Channel = ""; public (string who, string lvl, string? fix)? Lvl; public DateTimeOffset Now;
        public bool Dumping; public int Expected = -1; public readonly List<byte> Bytes = new();
    }

    private (string who, string lvl, string? fix)? _lvl; private Pending? _pf;
    // Con «-d p -d o» Dire Wolf imprime el volcado y los avisos «DCD n = m» desde hilos distintos y SIN sincronizarlos: cuando la consola no esta redirigida (ConPTY, como en produccion) el aviso puede caer en
    // MEDIO de una fila del volcado («  050: DCD 0 = 0» y despues « 3a 32 33…»). Antes esa fila quedaba incompleta y la trama se rechazaba entera en silencio (caso real: 167 de 771 tramas de QX1KWO-11, 15/11/2026).
    private static readonly Regex DumpDcdRx = new(@"^(?<pre> {2}[0-9a-f]{3}:[ 0-9a-f]*?)DCD\s+\d+\s*=\s*[01]\s*$", RegexOptions.Compiled);
    private static readonly Regex LoneDcdRx = new(@"^\s*DCD\s+\d+\s*=\s*[01]\s*$", RegexOptions.Compiled);
    private string? _carry;
    private readonly Queue<(string key, DateTimeOffset at, bool timed)> _recent = new(); private readonly List<ParseResult> _extra = new();

    /// <summary>true = una trama solo se entrega con su volcado hexadecimal (<c>-d p</c>) verificado.</summary>
    public bool RequireHexDump { get; }
    public DirewolfConsoleParser(bool requireHexDump = false) { RequireHexDump = requireHexDump; }

    /// <summary>Resultados adicionales (p. ej. una trama anterior que se quedo sin volcado) generados por la ultima linea.</summary>
    public IReadOnlyList<ParseResult> TakeExtra() { var r = _extra.ToList(); _extra.Clear(); return r; }

    public ParseResult Feed(string? line, DateTimeOffset now)
    {
        if (line == null) return Ign();
        line = Csi.Replace(line.TrimStart('﻿'), "").TrimEnd('\r', '\n');

        if (_pf != null)
        {
            var d = FeedDump(line);
            if (d != null) return d;
        }
        if (line.Length == 0) { _lvl = null; return Ign(); }

        var m = FrameRx.Match(line);
        if (m.Success)
        {
            var lvl = _lvl; _lvl = null;
            return Frame(m, lvl, now);
        }
        if (LoneDcdRx.IsMatch(line)) return Ign();                                   // aviso de otro hilo: no separa la linea de nivel de su trama
        // La linea de nivel se reconoce sin esperar una linea vacia: la consola de produccion (ConPTY) no las entrega. Solo vale para la trama que la sigue.
        var l = LevelRx.Match(line);
        if (l.Success && !line.StartsWith("ADEVICE", StringComparison.Ordinal))
        {
            var fix = FixRx.Match(l.Groups["rest"].Value);
            _lvl = (l.Groups["who"].Value, l.Groups["lvl"].Value, fix.Success && fix.Groups["fix"].Value != "NONE" ? fix.Groups["fix"].Value : null);
            return Ign();
        }
        _lvl = null;
        return Ign();
    }

    private ParseResult Frame(Match m, (string who, string lvl, string? fix)? lvl, DateTimeOffset now)
    {
        var f = m.Groups["f"].Value;
        // Dire Wolf marca asi una trama con CRC valido que NO es AX.25 (sin direcciones): motivo propio, antes de cualquier otra comprobacion (el contenido varia y daba motivos distintos).
        if (f.Contains("(Not AX.25)", StringComparison.OrdinalIgnoreCase)) return Bad("no es AX.25: Dire Wolf recibio una trama con CRC valido sin direcciones AX.25" + (lvl?.lvl != null ? " (nivel de audio " + lvl.Value.lvl + ")" : ""));
        if (f.Length > MaxFrameChars) return Bad("trama demasiado larga");
        if (f.Any(c => c < 0x20 || c == 0x7f)) return Bad("la trama contiene caracteres de control");
        int gt = f.IndexOf('>'), colon = f.IndexOf(':');
        if (gt <= 0) return Bad("falta «>» (trama incompleta)");
        if (colon < gt) return Bad("falta «:» (trama incompleta o cortada)");
        if (colon == f.Length - 1) return Bad("trama sin informacion");
        var src = f.Substring(0, gt); var path = f.Substring(gt + 1, colon - gt - 1).Split(',');
        if (!AddrRx.IsMatch(src)) return Bad("origen invalido: «" + src + "»");
        if (!AddrRx.IsMatch(path[0])) return Bad("destino invalido: «" + path[0] + "»");
        if (path.Length - 1 > 8) return Bad("mas de 8 digipetidores");
        foreach (var h in path.Skip(1)) if (!AddrRx.IsMatch(h.EndsWith('*') ? h.Substring(0, h.Length - 1) : h)) return Bad("digipetidor invalido: «" + h + "»");

        var t = m.Groups["t"].Success ? m.Groups["t"].Value : null;
        var key = f + "|" + (t ?? ""); bool timed = t != null;
        while (_recent.Count > 0 && now - _recent.Peek().at > TimeSpan.FromMinutes(2)) _recent.Dequeue();
        if (_recent.Any(r => r.key == key && (r.timed || now - r.at <= TimeSpan.FromSeconds(1)))) return new ParseResult(ParseKind.Duplicate, null, "misma trama y misma hora de la consola");
        _recent.Enqueue((key, now, timed)); if (_recent.Count > 256) _recent.Dequeue();

        var ch = $"{m.Groups["ch"].Value}.{m.Groups["sl"].Value}";
        if (RequireHexDump) { _pf = new Pending { F = f, T = t, Channel = ch, Lvl = lvl, Now = now }; return Ign(); }

        var pk = RfPacket.TryParse(f, now, "RF");
        if (pk == null) return Bad("trama no interpretable");
        return new ParseResult(ParseKind.Frame, pk with { Meta = new RfMeta(ch, t, lvl?.lvl, lvl?.who, lvl?.fix, f) }, null);
    }

    /// <summary>Procesa las lineas que siguen a una trama cuando se exige el volcado. Devuelve null si la linea no pertenece al volcado (se procesa normalmente).</summary>
    private ParseResult? FeedDump(string line)
    {
        var p = _pf!;
        if (!p.Dumping)
        {
            if (line == "------") { p.Dumping = true; return Ign(); }
            _pf = null;                                                              // la trama no viene seguida de su volcado
            if (FrameRx.IsMatch(line)) { _extra.Add(Bad("falta el volcado hexadecimal (-d p): la trama no se puede verificar")); return null; }
            if (line.Length == 0) _lvl = null;
            return Bad("falta el volcado hexadecimal (-d p): la trama no se puede verificar");
        }
        if (_carry != null)                                                           // la fila del volcado se partio por un «DCD n = m» intercalado: la continuacion es la linea siguiente
        {
            var c = _carry; _carry = null;
            if (line.StartsWith(' ') && !DumpLineRx.IsMatch(line) && line != "------" && !FrameRx.IsMatch(line)) line = c + line;
            else { var r0 = FeedDump(c); if (r0 != null && r0.Kind != ParseKind.Ignored) return r0; if (_pf == null) return null; }
        }
        var dd = DumpDcdRx.Match(line);
        if (dd.Success) { _carry = dd.Groups["pre"].Value; return Ign(); }
        if (FrameRx.IsMatch(line)) { _pf = null; _extra.Add(Bad("volcado hexadecimal incompleto: se interrumpio antes de terminar")); return null; }
        if (line == "------") return Finish(p);
        var len = LengthRx.Match(line);
        if (len.Success && p.Expected < 0 && !DumpLineRx.IsMatch(line)) { p.Expected = int.Parse(len.Groups["n"].Value); return Ign(); }
        var d = DumpLineRx.Match(line);
        if (d.Success)
        {
            for (int i = 0; i < 16; i++)
            {
                int c = 8 + 3 * i;
                if (c + 2 > line.Length) break;
                var tok = line.Substring(c, 2);
                if (!Uri.IsHexDigit(tok[0]) || !Uri.IsHexDigit(tok[1])) break;
                if (p.Bytes.Count > MaxFrameBytes) { _pf = null; return Bad("volcado demasiado largo"); }
                p.Bytes.Add(Convert.ToByte(tok, 16));
            }
        }
        return Ign();                                                                // direcciones decodificadas y demas lineas del volcado
    }

    private ParseResult Finish(Pending p)
    {
        _pf = null;
        if (p.Expected < 0 || p.Bytes.Count != p.Expected) return Bad($"volcado incompleto o corrupto ({p.Bytes.Count} de {p.Expected} bytes)");
        var ax = Ax25Frame.TryParse(p.Bytes.ToArray(), out var why);
        if (ax == null) return Bad("volcado no decodificable: " + why);
        if (!ax.IsAprsUi) return Bad("no es una trama APRS (UI con PID 0xF0)");
        if (!ax.UsedPrefixOnly) return Bad("digipetidores marcados como usados de forma no consecutiva: no representable");
        var expect = ax.Source + ">" + ax.Destination + (ax.Digis.Count > 0 ? "," + ax.PathText() : "") + ":" + ax.InfoAsConsole();
        if (!SameText(expect, p.F)) return Bad("el volcado hexadecimal no coincide con la linea de la trama impresa");
        var path = ax.Digis.Count == 0 ? new List<string>() : ax.PathText().Split(',').ToList();
        var raw = ax.Source + ">" + ax.Destination + (path.Count > 0 ? "," + string.Join(",", path) : "") + ":" + ax.InfoLatin1();
        var pk = new RfPacket(raw, ax.Source, ax.Destination, path, ax.InfoLatin1(), p.Now, "RF") { Meta = new RfMeta(p.Channel, p.T, p.Lvl?.lvl, p.Lvl?.who, p.Lvl?.fix, p.F), Exact = ax };
        return new ParseResult(ParseKind.Frame, pk, null);
    }

    /// <summary>Igualdad de la linea impresa con la derivada de los bytes. Si hay bytes ≥ 0x80 (que la consola imprime en bruto y la captura puede alterar, p. ej. sustituyendolos por «?» o U+FFFD) se comparan solo
    /// los caracteres ASCII distintos de «?». Es la UNICA relajacion; los bytes de la trama salen siempre del volcado.</summary>
    private static bool SameText(string expected, string printed)
    {
        if (expected == printed) return true;
        static string Ascii(string s) => new(s.Where(c => c < 0x80 && c != '?').ToArray());
        return expected.Any(c => c >= 0x80) && Ascii(expected) == Ascii(printed);
    }

    private static ParseResult Bad(string why) => new(ParseKind.Invalid, null, why);
    private static ParseResult Ign() => new(ParseKind.Ignored, null, null);
}

public sealed record RxAdapterStats(long Lines, long Frames, long Invalid, long Duplicates, long Ignored, long DeliverErrors, string? LastInvalid);

/// <summary>Adaptador RX de Dire Wolf: recibe lineas de su consola, las interpreta y entrega cada trama como <see cref="RfPacket"/> a <c>EngineHost.OnRfPacket</c>. No abre puertos ni
/// reenvia nada: Dire Wolf sigue siendo solo RX (sin KISS/AGW) y el adaptador no tiene ninguna via hacia TX.</summary>
public sealed class DirewolfRxAdapter
{
    private readonly Action<RfPacket> _deliver; private readonly IClock _clock; private readonly DirewolfConsoleParser _p; private readonly object _lk = new();
    private long _lines, _frames, _invalid, _dups, _ign, _errs; private string? _lastInvalid;
    public event Action<string, string>? Rejected;
    /// <summary>Transicion DCD de Dire Wolf (<c>-d o</c> imprime «DCD canal = 0|1»: bloqueo del DPLL AFSK). No interrumpe el analisis de tramas.</summary>
    public event Action<int, bool>? Dcd;
    private static readonly System.Text.RegularExpressions.Regex DcdRx = new(@"^(?: {2}[0-9a-f]{3}:[ 0-9a-f]*?)?\s*DCD\s+(\d+)\s*=\s*([01])\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <param name="requireHexDump">true: solo se entregan tramas con su volcado hexadecimal verificado (<c>RfPacket.Exact</c>), como exige el reenvio a APRS-IS.</param>
    public DirewolfRxAdapter(Action<RfPacket> deliver, IClock? clock = null, bool requireHexDump = false) { _deliver = deliver; _clock = clock ?? new SystemClock(); _p = new DirewolfConsoleParser(requireHexDump); }

    public ParseResult Feed(string? line)
    {
        if (line != null) { var dm = DcdRx.Match(line); if (dm.Success) { try { Dcd?.Invoke(int.Parse(dm.Groups[1].Value), dm.Groups[2].Value == "1"); } catch (Exception) { } } }
        ParseResult r; List<ParseResult> extra;
        lock (_lk)
        {
            _lines++; r = _p.Feed(line, _clock.UtcNow); extra = _p.TakeExtra().ToList();
            foreach (var x in extra.Append(r)) Count(x);
        }
        foreach (var x in extra) if (x.Kind == ParseKind.Invalid) Reject(line, x);
        if (r.Kind == ParseKind.Frame) { try { _deliver(r.Packet!); } catch (Exception) { lock (_lk) _errs++; } }
        else if (r.Kind == ParseKind.Invalid) Reject(line, r);
        return r;
    }

    private void Count(ParseResult r)
    {
        switch (r.Kind) { case ParseKind.Frame: _frames++; break; case ParseKind.Invalid: _invalid++; _lastInvalid = r.Reason; break; case ParseKind.Duplicate: _dups++; break; default: _ign++; break; }
    }

    private void Reject(string? line, ParseResult r) { try { Rejected?.Invoke(line ?? "", r.Reason ?? ""); } catch (Exception) { } }

    public RxAdapterStats Stats() { lock (_lk) return new RxAdapterStats(_lines, _frames, _invalid, _dups, _ign, _errs, _lastInvalid); }
}

