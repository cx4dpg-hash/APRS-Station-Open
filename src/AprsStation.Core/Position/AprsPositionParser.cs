using System.Globalization;
using System.Text.RegularExpressions;

namespace AprsStation.Core.Position;

public enum AprsPositionFormat { Uncompressed, Compressed, MicE }

/// <summary>Posicion APRS decodificada de un paquete recibido. <see cref="ObjectName"/> solo en objetos e items (la posicion es la del objeto, no la del emisor).</summary>
public sealed record AprsPosition(double Latitude, double Longitude, AprsPositionFormat Format, char SymbolTable, char SymbolCode, int Ambiguity, string? ObjectName, bool Killed, string Comment);

/// <summary>Decodificador de posiciones APRS (APRS101, cap. 6, 8, 9 y 10) de funcion pura: sin E/S ni estado. Interpreta posiciones sin comprimir, comprimidas y Mic-E, con o sin marca de hora, y las de
/// objetos e items. <b>Nunca inventa coordenadas</b>: un paquete sin posicion, con formato incorrecto, fuera de rango o en (0,0) devuelve <c>null</c>. Los paquetes de terceros (<c>}</c>) no se interpretan.
/// Verificado contra los ejemplos de la especificacion y contra la decodificacion de Dire Wolf de la grabacion de referencia.</summary>
public static class AprsPositionParser
{
    private static readonly Regex Plain = new(@"^(\d{2})([\d ]{2})\.([\d ]{2})([NS])(.)(\d{3})([\d ]{2})\.([\d ]{2})([EW])(.)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <param name="destination">Campo destino del paquete (en Mic-E contiene la latitud).</param>
    /// <param name="info">Campo de informacion en Latin-1 (1 byte = 1 caracter).</param>
    public static AprsPosition? Parse(string destination, string info)
    {
        if (string.IsNullOrEmpty(info)) return null;
        try
        {
            char dti = info[0];
            switch (dti)
            {
                case '!': case '=': return Body(info, 1, null, false);
                case '/': case '@': return info.Length > 8 && Timestamp(info.AsSpan(1, 7)) ? Body(info, 8, null, false) : null;
                case ';':                                                       // objeto: ;NNNNNNNNN*DDHHMMzPOS  (* = vivo, _ = eliminado)
                    if (info.Length < 18 || (info[10] != '*' && info[10] != '_') || !Timestamp(info.AsSpan(11, 7))) return null;
                    return Body(info, 18, info.Substring(1, 9).TrimEnd(), info[10] == '_');
                case ')':                                                       // item: )NNN!POS  o  )NNN_POS  (3-9 caracteres de nombre)
                    { int e = -1; for (int i = 4; i <= 10 && i < info.Length; i++) if (info[i] == '!' || info[i] == '_') { e = i; break; } if (e < 0) return null; return Body(info, e + 1, info.Substring(1, e - 1), info[e] == '_'); }
                case '`': case '\'': case (char)0x1c: case (char)0x1d: return MicE(destination, info);
                default: return null;
            }
        }
        catch (Exception e) when (e is FormatException or ArgumentOutOfRangeException or OverflowException) { return null; }
    }

    private static bool Timestamp(ReadOnlySpan<char> t)
    {
        if (t.Length != 7) return false;
        char z = t[6]; if (z != 'z' && z != '/' && z != 'h') return false;       // DDHHMMz / DDHHMM/ (local) / HHMMSSh
        for (int i = 0; i < 6; i++) if (!char.IsAsciiDigit(t[i])) return false;
        return true;
    }

    private static AprsPosition? Body(string info, int at, string? name, bool killed)
    {
        if (at >= info.Length) return null;
        char c = info[at];
        if (char.IsAsciiDigit(c) || c == ' ') return Uncompressed(info, at, name, killed);
        return Compressed(info, at, name, killed);
    }

    private static AprsPosition? Uncompressed(string info, int at, string? name, bool killed)
    {
        var m = Plain.Match(info.Substring(at));
        if (!m.Success) return null;
        string latMin = m.Groups[2].Value + "." + m.Groups[3].Value, lonMin = m.Groups[7].Value + "." + m.Groups[8].Value;
        string digits = m.Groups[2].Value + m.Groups[3].Value;
        if (!Regex.IsMatch(digits, "^[0-9]*[ ]*$")) return null;                    // las cifras ocultas son espacios finales
        int amb = digits.Count(ch => ch == ' ');
        double lat = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + Minutes(latMin) / 60.0; if (m.Groups[4].Value == "S") lat = -lat;
        double lon = int.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture) + Minutes(lonMin) / 60.0; if (m.Groups[9].Value == "W") lon = -lon;
        char table = m.Groups[5].Value[0], code = m.Groups[10].Value[0];
        return Make(lat, lon, AprsPositionFormat.Uncompressed, table, code, amb, name, killed, info.Substring(at + m.Length));
    }

    private static double Minutes(string s) => double.Parse(s.Replace(' ', '0'), CultureInfo.InvariantCulture);

    private static int B91(string s, int at, int n)
    {
        int v = 0; for (int i = 0; i < n; i++) { int d = s[at + i] - 33; if (d < 0 || d > 90) throw new FormatException(); v = v * 91 + d; }
        return v;
    }

    private static AprsPosition? Compressed(string info, int at, string? name, bool killed)
    {
        if (info.Length < at + 13) return null;
        char t = info[at]; char table = t;
        if (t >= 'a' && t <= 'j') table = (char)('0' + (t - 'a'));                  // sobreimpresion 0-9 codificada a-j
        else if (t != '/' && t != '\\' && !(t >= 'A' && t <= 'Z')) return null;
        int y = B91(info, at + 1, 4), x = B91(info, at + 5, 4); char code = info[at + 9];
        double lat = 90.0 - y / 380926.0, lon = -180.0 + x / 190463.0;
        return Make(lat, lon, AprsPositionFormat.Compressed, table, code, 0, name, killed, info.Substring(at + 13));
    }

    private static AprsPosition? MicE(string dest, string info)
    {
        if (string.IsNullOrEmpty(dest) || info.Length < 9) return null;
        int dash = dest.IndexOf('-'); if (dash >= 0) dest = dest.Substring(0, dash);
        if (dest.Length != 6) return null;
        var d = new int[6]; int amb = 0;
        for (int i = 0; i < 6; i++)
        {
            char c = dest[i];
            if (c >= '0' && c <= '9') d[i] = c - '0';
            else if (c >= 'A' && c <= 'J') d[i] = c - 'A';
            else if (c >= 'P' && c <= 'Y') d[i] = c - 'P';
            else if (c == 'K' || c == 'L' || c == 'Z') { d[i] = 0; amb++; }                       // espacio = cifra oculta
            else return null;
        }
        bool north = dest[3] >= 'P' && dest[3] <= 'Z', lonPlus100 = dest[4] >= 'P' && dest[4] <= 'Z', west = dest[5] >= 'P' && dest[5] <= 'Z';
        double lat = d[0] * 10 + d[1] + (d[2] * 10 + d[3] + (d[4] * 10 + d[5]) / 100.0) / 60.0; if (!north) lat = -lat;
        int deg = info[1] - 28; if (lonPlus100) deg += 100; if (deg >= 180 && deg <= 189) deg -= 80; else if (deg >= 190 && deg <= 199) deg -= 190;
        int min = info[2] - 28; if (min >= 60) min -= 60; int hun = info[3] - 28;
        if (deg < 0 || deg > 179 || min < 0 || min > 59 || hun < 0 || hun > 99) return null;
        double lon = deg + (min + hun / 100.0) / 60.0; if (west) lon = -lon;
        return Make(lat, lon, AprsPositionFormat.MicE, info[8], info[7], amb, null, false, info.Length > 9 ? info.Substring(9) : "");
    }

    private static AprsPosition? Make(double lat, double lon, AprsPositionFormat f, char table, char code, int amb, string? name, bool killed, string comment)
    {
        if (double.IsNaN(lat) || double.IsNaN(lon) || Math.Abs(lat) > 90 || Math.Abs(lon) > 180) return null;
        if (Math.Abs(lat) < 1e-9 && Math.Abs(lon) < 1e-9) return null;                      // (0,0) no es una posicion: suele ser un campo vacio
        return new AprsPosition(lat, lon, f, table, code, amb, name, killed, comment);
    }
}
