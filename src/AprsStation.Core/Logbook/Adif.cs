using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AprsStation.Core.Logbook;

/// <summary>Indicativos para el libro de guardia. El APRS identifica cada estacion con «INDICATIVO-SSID»; el libro de radioaficionado usa el indicativo BASE. El SSID completo se conserva siempre como evidencia
/// (nunca se pierde) y aqui solo se PROPONE la base. Un sufijo de operacion como «/P» o «/M» es significativo para QRZ (un libro por indicativo exacto) y NO se quita.</summary>
public static class LogCall
{
    private static readonly Regex SsidRx = new(@"^(?<base>[A-Z0-9/]+?)(-(?<ssid>[0-9]|1[0-5]))?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    // forma habitual de un indicativo de radioaficionado (prefijo con al menos un digito y sufijo con letras); solo sirve para AVISAR, nunca para rechazar
    private static readonly Regex HamRx = new(@"^([A-Z0-9]{1,3}/)?[A-Z0-9]{1,3}[0-9][A-Z0-9]{0,3}[A-Z](/[A-Z0-9]{1,4})?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string Normalize(string? call) => (call ?? "").Trim().ToUpperInvariant();

    /// <summary>«QX1HIJ-9» → «QX1HIJ»; «QX1HIJ» → «QX1HIJ»; «QX1HIJ/P-7» → «QX1HIJ/P». Cualquier otra cosa se devuelve en mayusculas, sin tocar.</summary>
    public static string Base(string? call)
    {
        var c = Normalize(call); var m = SsidRx.Match(c);
        return m.Success ? m.Groups["base"].Value : c;
    }

    /// <summary>SSID numerico del indicativo APRS («9» en «QX1HIJ-9»); vacio si no lleva.</summary>
    public static string Ssid(string? call) { var m = SsidRx.Match(Normalize(call)); return m.Success ? m.Groups["ssid"].Value : ""; }

    /// <summary>true si tiene la forma de un indicativo de radioaficionado. Estaciones como «WIDE1-1», «NOCALL» o puertas de enlace pueden no tenerla: se avisa.</summary>
    public static bool LooksLikeHam(string? baseCall) => HamRx.IsMatch(Normalize(baseCall));
}

/// <summary>Bandas de ADIF 3.1.8 (enumeracion «Band», con sus limites en MHz).</summary>
public static class AdifBand
{
    public static readonly (string Band, double Lo, double Hi)[] Table =
    {
        ("2190m", .1357, .1378), ("630m", .472, .479), ("560m", .501, .504), ("160m", 1.8, 2.0), ("80m", 3.5, 4.0), ("60m", 5.06, 5.45), ("40m", 7.0, 7.3), ("30m", 10.1, 10.15), ("20m", 14.0, 14.35),
        ("17m", 18.068, 18.168), ("15m", 21.0, 21.45), ("12m", 24.89, 24.99), ("10m", 28.0, 29.7), ("8m", 40, 45), ("6m", 50, 54), ("5m", 54.000001, 69.9), ("4m", 70, 71), ("2m", 144, 148),
        ("1.25m", 222, 225), ("70cm", 420, 450), ("33cm", 902, 928), ("23cm", 1240, 1300), ("13cm", 2300, 2450), ("9cm", 3300, 3500), ("6cm", 5650, 5925), ("3cm", 10000, 10500),
    };

    public static IReadOnlyList<string> Names => Table.Select(t => t.Band).ToList();

    /// <summary>Banda ADIF que contiene la frecuencia (MHz); null si no cae en ninguna.</summary>
    public static string? FromMhz(double? mhz)
    {
        if (mhz is not double f || f <= 0 || double.IsNaN(f)) return null;
        foreach (var t in Table) if (f >= t.Lo && f <= t.Hi) return t.Band;
        return null;
    }

    public static bool IsValid(string? band) => !string.IsNullOrEmpty(band) && Table.Any(t => string.Equals(t.Band, band, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Escritura y lectura de ADIF en formato ADI (ADIF 3.1.8). ADI solo admite ASCII (los campos internacionales son exclusivos de ADX), por lo que el texto se pliega a ASCII y los caracteres que no
/// tienen equivalente pasan a «?». Las longitudes se calculan sobre el texto ya plegado.</summary>
public static class Adif
{
    public const string Version = "3.1.8";

    /// <summary>Texto ASCII imprimible: quita tildes y diacriticos, convierte saltos de linea a CRLF (tipo MultilineString) y reemplaza el resto de caracteres no ASCII por «?».</summary>
    public static string Ascii(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var d = s.Normalize(NormalizationForm.FormD); var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch); if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (ch == '\r') continue;
            if (ch == '\n') sb.Append("\r\n");
            else if (ch == 'ñ' || ch == 'Ñ') sb.Append(ch == 'ñ' ? 'n' : 'N');
            else if (ch >= 32 && ch < 127) sb.Append(ch);
            else if (ch == '\t') sb.Append(' ');
            else sb.Append('?');
        }
        return sb.ToString();
    }

    public static string Field(string name, string? value)
    {
        var v = Ascii(value); return v.Length == 0 ? "" : "<" + name.ToUpperInvariant() + ":" + v.Length.ToString(CultureInfo.InvariantCulture) + ">" + v;
    }

    public static string Date(DateTime utc) => utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
    public static string Time(DateTime utc) => utc.ToString("HHmmss", CultureInfo.InvariantCulture);
    /// <summary>Frecuencia en MHz para mostrar y exportar: SIEMPRE al menos tres decimales («144.390», nunca «144.39»); mas solo si el dato los tiene realmente (hasta seis).</summary>
    public static string Mhz(double mhz) => mhz.ToString("0.000###", CultureInfo.InvariantCulture);

    public static string Header(string programVersion, DateTime nowUtc)
        => "ADIF export from APRS Station\r\n" + Field("ADIF_VER", Version) + Field("PROGRAMID", "AprsStation") + Field("PROGRAMVERSION", programVersion) + Field("CREATED_TIMESTAMP", nowUtc.ToString("yyyyMMdd HHmmss", CultureInfo.InvariantCulture)) + "\r\n<EOH>\r\n";

    /// <summary>Registros ADI: lista de campos (nombre en minusculas → valor). Tolera mayusculas, el tipo opcional («&lt;f:3:S&gt;»), el encabezado y saltos de linea dentro de los valores.</summary>
    public static List<Dictionary<string, string>> Parse(string? text)
    {
        var res = new List<Dictionary<string, string>>(); if (string.IsNullOrEmpty(text)) return res;
        int i = 0; var cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); bool header = text.IndexOf("<eoh>", StringComparison.OrdinalIgnoreCase) >= 0;
        while (i < text.Length)
        {
            int lt = text.IndexOf('<', i); if (lt < 0) break;
            int gt = text.IndexOf('>', lt + 1); if (gt < 0) break;
            var parts = text.Substring(lt + 1, gt - lt - 1).Split(':'); var name = parts[0].Trim().ToLowerInvariant(); i = gt + 1;
            if (name == "eoh") { cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); header = false; continue; }
            if (name == "eor") { if (!header && cur.Count > 0) res.Add(cur); cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); continue; }
            if (parts.Length < 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int len) || len < 0 || i + len > text.Length) continue;
            cur[name] = text.Substring(i, len); i += len;
        }
        return res;
    }
}
