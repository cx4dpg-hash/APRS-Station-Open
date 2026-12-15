using System.Globalization;

namespace AprsStation.Core.Position;

public enum NmeaKind { Unknown, Rmc, Gga, Gll, Vtg }

/// <summary>Resultado de interpretar UNA sentencia. <see cref="Error"/> != null: la sentencia es invalida (suma de verificacion, formato...) y se descarta. <see cref="Valid"/>: la sentencia afirma un fix valido;
/// false con <see cref="Error"/> nulo = el receptor dice que NO tiene fix (RMC «V», GGA calidad 0...).</summary>
public sealed record NmeaSentence(NmeaKind Kind, string? Error, bool Valid, double? Lat, double? Lon, string? TimeText, DateTimeOffset? TimeUtc, double? SpeedKnots, double? CourseDegrees,
                                  double? AltitudeMeters, int? Satellites, double? Hdop, string? Quality, string? DateText = null);

/// <summary>NMEA 0183: RMC, GGA, GLL y VTG de cualquier «talker» (GP, GN, GL, GA, BD...). Exige suma de verificacion, rechaza coordenadas imposibles y (0,0), campos fuera de rango y modos de fix no fiables
/// (estimado/manual/simulado). Sin dependencias; no abre nada.</summary>
public static class NmeaParser
{
    public const int MaxLength = 120;       // NMEA 0183: 82; margen para extensiones

    public static bool ValidCoordinates(double lat, double lon) =>
        !double.IsNaN(lat) && !double.IsNaN(lon) && Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180 && !(lat == 0 && lon == 0);        // (0,0) es el valor de relleno de muchos receptores sin fix

    public static string Checksum(string body) { int x = 0; foreach (char c in body) x ^= c; return x.ToString("X2", CultureInfo.InvariantCulture); }

    private static NmeaSentence Bad(string why) => new(NmeaKind.Unknown, why, false, null, null, null, null, null, null, null, null, null, null);

    public static NmeaSentence Parse(string? line)
    {
        if (string.IsNullOrEmpty(line)) return Bad("vacia");
        line = line.Trim('\r', '\n', ' ');
        if (line.Length > MaxLength) return Bad("demasiado larga");
        if (line.Length < 9 || line[0] != '$') return Bad("no es una sentencia NMEA ($)");
        if (line.Any(c => c < 0x20 || c > 0x7E)) return Bad("caracteres no validos");
        int star = line.IndexOf('*');
        if (star < 0 || star != line.Length - 3) return Bad("sin suma de verificacion");
        var body = line.Substring(1, star - 1);
        if (!string.Equals(Checksum(body), line.Substring(star + 1), StringComparison.OrdinalIgnoreCase)) return Bad("suma de verificacion incorrecta");
        var f = body.Split(',');
        if (f[0].Length != 5 || !f[0].All(char.IsAsciiLetterOrDigit)) return Bad("identificador de sentencia invalido");
        try
        {
            return f[0].Substring(2) switch
            {
                "RMC" => Rmc(f),
                "GGA" => Gga(f),
                "GLL" => Gll(f),
                "VTG" => Vtg(f),
                _ => new NmeaSentence(NmeaKind.Unknown, null, false, null, null, null, null, null, null, null, null, null, null),
            };
        }
        catch (FormatException e) { return Bad(e.Message); }
    }

    private static string F(string[] f, int i) => i < f.Length ? f[i] : "";

    private static double? Num(string s, double min, double max, string what)
    {
        if (s.Length == 0) return null;
        if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || double.IsNaN(v) || double.IsInfinity(v)) throw new FormatException(what + " no numerico");
        if (v < min || v > max) throw new FormatException(what + " fuera de rango");
        return v;
    }

    /// <summary>ddmm.mmmm / dddmm.mmmm + hemisferio. Vacio = sin dato (null).</summary>
    private static double? Coord(string v, string h, int degDigits, double maxDeg, string what)
    {
        if (v.Length == 0 && h.Length == 0) return null;
        if (v.Length < degDigits + 2 || h.Length != 1) throw new FormatException(what + " con formato invalido");
        var dp = v.IndexOf('.'); if (dp >= 0 && dp != degDigits + 2) throw new FormatException(what + " con formato invalido");
        if (!int.TryParse(v.AsSpan(0, degDigits), NumberStyles.None, CultureInfo.InvariantCulture, out var deg)) throw new FormatException(what + " con grados invalidos");
        if (!double.TryParse(v.AsSpan(degDigits), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var min) || min < 0 || min >= 60) throw new FormatException(what + " con minutos invalidos");
        double r = deg + min / 60.0; if (r > maxDeg) throw new FormatException(what + " fuera de rango");
        return h switch { "N" or "E" => r, "S" or "W" => -r, _ => throw new FormatException(what + " con hemisferio invalido") };
    }

    private static (string? text, TimeSpan? tod) Time(string s)
    {
        if (s.Length == 0) return (null, null);
        if (s.Length < 6 || !s.Take(6).All(char.IsAsciiDigit)) throw new FormatException("hora invalida");
        int h = int.Parse(s.AsSpan(0, 2), CultureInfo.InvariantCulture), m = int.Parse(s.AsSpan(2, 2), CultureInfo.InvariantCulture); double sec = double.Parse(s.AsSpan(4), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        if (h > 23 || m > 59 || sec >= 61) throw new FormatException("hora fuera de rango");
        return (s, new TimeSpan(0, h, m, 0) + TimeSpan.FromSeconds(Math.Min(sec, 59.999)));
    }

    private static DateTimeOffset? DateTimeUtc(string date, TimeSpan? tod)
    {
        if (date.Length == 0 || tod == null) return null;
        if (date.Length != 6 || !date.All(char.IsAsciiDigit)) throw new FormatException("fecha invalida");
        int d = int.Parse(date.AsSpan(0, 2), CultureInfo.InvariantCulture), mo = int.Parse(date.AsSpan(2, 2), CultureInfo.InvariantCulture), y = int.Parse(date.AsSpan(4, 2), CultureInfo.InvariantCulture); y += y >= 80 ? 1900 : 2000;                 // ddmmyy: la epoca GPS empieza en 1980
        if (mo < 1 || mo > 12 || d < 1 || d > DateTime.DaysInMonth(y, mo)) throw new FormatException("fecha fuera de rango");
        return new DateTimeOffset(y, mo, d, 0, 0, 0, TimeSpan.Zero) + tod.Value;
    }

    private static NmeaSentence Rmc(string[] f)
    {
        var (tt, tod) = Time(F(f, 1)); var status = F(f, 2); var mode = F(f, 12);
        if (status != "A" && status != "V") throw new FormatException("estado RMC invalido");
        double? lat = Coord(F(f, 3), F(f, 4), 2, 90, "latitud"), lon = Coord(F(f, 5), F(f, 6), 3, 180, "longitud");
        double? kn = Num(F(f, 7), 0, 2000, "velocidad"), crs = Num(F(f, 8), 0, 360, "rumbo");
        var when = DateTimeUtc(F(f, 9), tod);
        bool valid = status == "A" && (mode.Length == 0 || mode is "A" or "D" or "P" or "F" or "R");        // N/E/M/S = no valido, estimado, manual o simulado
        if (valid && (lat == null || lon == null || !ValidCoordinates(lat.Value, lon.Value))) throw new FormatException("posicion RMC imposible con fix valido");
        return new NmeaSentence(NmeaKind.Rmc, null, valid, lat, lon, tt, when, kn, crs, null, null, null, mode.Length == 0 ? "A" : mode, F(f, 9));
    }

    private static NmeaSentence Gga(string[] f)
    {
        var (tt, _) = Time(F(f, 1)); var q = F(f, 6);
        if (q.Length == 0 || !int.TryParse(q, NumberStyles.None, CultureInfo.InvariantCulture, out var quality) || quality > 8) throw new FormatException("calidad GGA invalida");
        double? lat = Coord(F(f, 2), F(f, 3), 2, 90, "latitud"), lon = Coord(F(f, 4), F(f, 5), 3, 180, "longitud");
        int? sats = Num(F(f, 7), 0, 99, "satelites") is double s ? (int)s : null; double? hdop = Num(F(f, 8), 0, 99.9, "HDOP"), alt = Num(F(f, 9), -1000, 100000, "altitud");
        if (alt != null && F(f, 10).Length > 0 && F(f, 10) != "M") alt = null;                       // otra unidad: no se interpreta
        bool valid = quality is 1 or 2 or 3 or 4 or 5;                                             // 0 sin fix; 6 estimado, 7 manual, 8 simulado: no fiables
        if (valid && (lat == null || lon == null || !ValidCoordinates(lat.Value, lon.Value))) throw new FormatException("posicion GGA imposible con fix valido");
        var qn = quality switch { 1 => "GPS", 2 => "DGPS", 3 => "PPS", 4 => "RTK", 5 => "RTK flotante", 0 => "sin fix", _ => "no fiable" };
        return new NmeaSentence(NmeaKind.Gga, null, valid, lat, lon, tt, null, null, null, alt, sats, hdop, qn);
    }

    private static NmeaSentence Gll(string[] f)
    {
        var (tt, _) = Time(F(f, 5)); var status = F(f, 6); var mode = F(f, 7);
        if (status != "A" && status != "V") throw new FormatException("estado GLL invalido");
        double? lat = Coord(F(f, 1), F(f, 2), 2, 90, "latitud"), lon = Coord(F(f, 3), F(f, 4), 3, 180, "longitud");
        bool valid = status == "A" && (mode.Length == 0 || mode is "A" or "D" or "P" or "F" or "R");
        if (valid && (lat == null || lon == null || !ValidCoordinates(lat.Value, lon.Value))) throw new FormatException("posicion GLL imposible con fix valido");
        return new NmeaSentence(NmeaKind.Gll, null, valid, lat, lon, tt, null, null, null, null, null, null, mode.Length == 0 ? "A" : mode);
    }

    private static NmeaSentence Vtg(string[] f)
    {
        double? crs = Num(F(f, 1), 0, 360, "rumbo"), kn = Num(F(f, 5), 0, 2000, "velocidad"); var mode = F(f, 9);
        bool valid = mode.Length == 0 || mode is "A" or "D" or "P" or "F" or "R";
        return new NmeaSentence(NmeaKind.Vtg, null, valid, null, null, null, null, kn, crs, null, null, null, mode);
    }
}
