using System.Text;
using System.Text.RegularExpressions;

namespace AprsStation.Core.Engine;

public sealed record Ax25Digi(string Call, bool Used);

/// <summary>Trama AX.25 recibida, decodificada A PARTIR DE SUS BYTES EXACTOS (el volcado hexadecimal de Dire Wolf, sin FCS): direcciones con sus bits H, control, PID e informacion en bytes.
/// No interpreta nada mas: no corrige, no completa y no inventa. Una trama que no es decodificable devuelve null con el motivo.</summary>
public sealed class Ax25Frame
{
    private static readonly Regex CallRx = new("^[A-Z0-9]{1,6}$", RegexOptions.Compiled);

    public byte[] Bytes { get; }
    public string Source { get; }
    public string Destination { get; }
    public IReadOnlyList<Ax25Digi> Digis { get; }
    public byte Control { get; }
    public byte? Pid { get; }
    public byte[] Info { get; }

    private Ax25Frame(byte[] bytes, string src, string dst, List<Ax25Digi> digis, byte control, byte? pid, byte[] info)
    { Bytes = bytes; Source = src; Destination = dst; Digis = digis; Control = control; Pid = pid; Info = info; }

    /// <summary>Trama UI (control 0x03, con o sin bit P/F) con PID 0xF0 «sin capa 3»: la unica que es un paquete APRS.</summary>
    public bool IsAprsUi => (Control & 0xEF) == 0x03 && Pid == 0xF0;

    /// <summary>true si los digipetidores usados forman un prefijo (usado, usado, …, no usado, …): la unica forma que la notacion TNC2 («*» tras el ultimo usado) puede representar sin perder informacion.</summary>
    public bool UsedPrefixOnly { get { bool seenUnused = false; foreach (var d in Digis) { if (!d.Used) seenUnused = true; else if (seenUnused) return false; } return true; } }

    /// <summary>Ruta en notacion TNC2/APRS-IS: digipetidores separados por coma con «*» en el ultimo usado (como hace Dire Wolf).</summary>
    public string PathText()
    {
        int last = -1; for (int i = 0; i < Digis.Count; i++) if (Digis[i].Used) last = i;
        return string.Join(",", Digis.Select((d, i) => d.Call + (i == last ? "*" : "")));
    }

    /// <summary>Informacion como cadena Latin-1 (1 byte = 1 caracter, sin escapes).</summary>
    public string InfoLatin1() => Encoding.Latin1.GetString(Info);

    /// <summary>Informacion tal como la imprime la consola de Dire Wolf para tramas APRS (<c>ax25_safe_print</c> con ascii_only = 0): 0x00-0x1f, 0x7f, 0xfe, 0xff y un espacio final salen como «&lt;0xNN&gt;».</summary>
    public string InfoAsConsole()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < Info.Length; i++)
        {
            byte c = Info[i];
            if (c == 0x20 && i == Info.Length - 1) sb.Append("<0x20>");
            else if (c < 0x20 || c == 0x7f || c == 0xfe || c == 0xff) sb.Append("<0x").Append(c.ToString("x2")).Append('>');
            else sb.Append((char)c);
        }
        return sb.ToString();
    }

    public static Ax25Frame? TryParse(byte[]? b, out string? why)
    {
        why = null;
        if (b == null || b.Length < 16) { why = "trama AX.25 demasiado corta"; return null; }
        var addrs = new List<(string call, bool h)>(); int pos = 0; bool end = false;
        while (!end)
        {
            if (pos + 7 > b.Length || addrs.Count >= 10) { why = "campo de direcciones sin terminar o con mas de 8 digipetidores"; return null; }
            var sb = new StringBuilder();
            for (int i = 0; i < 6; i++)
            {
                if ((b[pos + i] & 1) != 0) { why = "bit de fin de direccion dentro de un indicativo"; return null; }
                sb.Append((char)(b[pos + i] >> 1));
            }
            var call = sb.ToString().TrimEnd(' ');
            if (!CallRx.IsMatch(call)) { why = "indicativo invalido en el campo de direcciones"; return null; }
            int ssid = (b[pos + 6] >> 1) & 0x0f;
            addrs.Add((call + (ssid > 0 ? "-" + ssid : ""), (b[pos + 6] & 0x80) != 0));
            end = (b[pos + 6] & 1) != 0; pos += 7;
        }
        if (addrs.Count < 2) { why = "faltan origen o destino"; return null; }
        if (pos >= b.Length) { why = "falta el campo de control"; return null; }
        byte control = b[pos++]; byte? pid = null;
        if ((control & 0xEF) == 0x03 || (control & 1) == 0)       // UI o trama I: llevan PID
        {
            if (pos >= b.Length) { why = "falta el PID"; return null; }
            pid = b[pos++];
        }
        var info = b.AsSpan(pos).ToArray();
        return new Ax25Frame((byte[])b.Clone(), addrs[1].call, addrs[0].call, addrs.Skip(2).Select(a => new Ax25Digi(a.call, a.h)).ToList(), control, pid, info);
    }

    /// <summary>Codifica una trama UI (para pruebas y para el futuro codificador de TX).</summary>
    public static byte[] Encode(string src, string dst, IEnumerable<(string call, bool used)> digis, byte[] info, byte control = 0x03, byte pid = 0xF0)
    {
        var list = new List<(string, bool)> { (dst, false), (src, false) }; list.AddRange(digis.Select(d => (d.call, d.used)));
        var o = new List<byte>();
        for (int i = 0; i < list.Count; i++)
        {
            var (call, h) = list[i]; int ssid = 0; var name = call; int dash = call.IndexOf('-');
            if (dash > 0) { name = call.Substring(0, dash); ssid = int.Parse(call.Substring(dash + 1)); }
            for (int k = 0; k < 6; k++) o.Add((byte)((k < name.Length ? name[k] : ' ') << 1));
            o.Add((byte)(0x60 | (ssid << 1) | (h && i >= 2 ? 0x80 : 0) | (i == list.Count - 1 ? 1 : 0)));
        }
        o.Add(control); o.Add(pid); o.AddRange(info);
        return o.ToArray();
    }
}
