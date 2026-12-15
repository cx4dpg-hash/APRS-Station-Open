using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AprsStation.Core.Storage;

/// <summary>Una recepción de APRS-IS documentada por una fuente EXTERNA (hoy: un texto exportado de aprs.fi). No es una recepción de esta estación: conserva quién la documentó (<see cref="Origin"/>), la ruta completa con la
/// cabecera «qAR/qAO,iGate» y la hora que da la fuente. Se guarda en <c>guardados.db</c>, nunca en <c>station.db</c>.</summary>
public sealed record ExternalRx(string Source, long AtMs, string Dest, string Path, byte[] Info, string Origin);

/// <summary>Lector del texto de aprs.fi: <c>2026-11-15 09:19:26 -03: QX1KWO-11&gt;APZ41N,WIDE2-1,qAO,QX7HJO-1:!3417.53S/…</c>, con una nota opcional al final entre corchetes («[Rate limited (&lt; 5 sec)]»).
/// La hora lleva su desfase. Lo que no tiene ese formato se cuenta como omitido: nada se interpreta a medias.</summary>
public static class AprsFiLog
{
    private static readonly Regex Line = new(@"^(?<d>\d{4}-\d\d-\d\d) (?<t>\d\d:\d\d:\d\d) (?<z>[+-]\d\d(?::?\d\d)?):\s*(?<src>[A-Z0-9]{1,6}(?:-\d{1,2})?)>(?<hdr>[^:]*):(?<info>.*)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Note = new(@"\s\[(?<n>[^\]]*)\]\s*$", RegexOptions.Compiled);
    public const string Name = "aprs.fi";

    public static List<ExternalRx> Parse(IEnumerable<string> lines, out int skipped)
    {
        var res = new List<ExternalRx>(); skipped = 0;
        foreach (var raw in lines)
        {
            var l = raw.Trim(); if (l.Length == 0) continue;
            var m = Line.Match(l); if (!m.Success) { skipped++; continue; }
            var z = m.Groups["z"].Value; int sign = z[0] == '-' ? -1 : 1; var digits = z[1..].Replace(":", ""); int hh = int.Parse(digits[..2], CultureInfo.InvariantCulture), mm = digits.Length >= 4 ? int.Parse(digits[2..4], CultureInfo.InvariantCulture) : 0;
            if (!DateTime.TryParseExact(m.Groups["d"].Value + " " + m.Groups["t"].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) { skipped++; continue; }
            var utc = new DateTimeOffset(local, new TimeSpan(sign * hh, sign * mm, 0)).ToUniversalTime();
            var hdr = m.Groups["hdr"].Value.Split(','); string dest = hdr[0], path = string.Join(",", hdr.Skip(1)); string info = m.Groups["info"].Value; string origin = Name;
            var n = Note.Match(info); if (n.Success) { origin += " [" + n.Groups["n"].Value + "]"; info = info[..n.Index]; }
            if (dest.Length == 0 || info.Length == 0) { skipped++; continue; }
            res.Add(new ExternalRx(m.Groups["src"].Value, utc.ToUnixTimeMilliseconds(), dest, path, Encoding.Latin1.GetBytes(info), origin));
        }
        return res;
    }
}
