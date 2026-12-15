using System.Globalization;
using System.Text.RegularExpressions;

namespace AprsStation.Core.Position;

public enum WeatherFormat { Positionless, Uncompressed, Compressed }

/// <summary>Informe meteorologico APRS decodificado de UN paquete (APRS101 caps. 6, 7, 9 y 12), funcion pura. Los valores se guardan en las unidades transmitidas; null = el campo no vino o vino como desconocido
/// (puntos o espacios), que NO es cero. Cubre posiciones con simbolo meteorologico («_», sin comprimir o comprimidas) e informes sin posicion; no cubre objetos, items, terceros, Mic-E ni formatos propietarios.
/// Velocidad del viento en un informe con posicion sin comprimir: el cap. 7 dice «nudos» y el cap. 12 que ese campo reemplaza al de los informes sin posicion, en mph. Se interpreta en mph (decision del
/// propietario, 03/12/2026; coincide con la guia de CWOP) y la ficha lo declara.</summary>
public sealed record AprsWeather(WeatherFormat Format, string? DeclaredTime, int? DirectionRaw, double? WindSpeed, bool WindInKnots, bool ZeroPair,
    int? GustMph, int? TempF, int? HumidityPct, int? PressureTenths, string Data, string Rest)
{
    private const double KmhPerMph = 1.609344, KmhPerKnot = 1.852;
    private static readonly Regex Wind = new(@"^(?<d>\d{3}|\.{3}| {3})/(?<s>\d{3}|\.{3}| {3})", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Direccion 001-360. «000» queda en <see cref="DirectionRaw"/> y no se afirma que sea norte.</summary>
    public int? DirectionDeg => DirectionRaw is >= 1 and <= 360 ? DirectionRaw : null;
    public double? WindKmh => WindSpeed * (WindInKnots ? KmhPerKnot : KmhPerMph);
    public double? GustKmh => GustMph * KmhPerMph;
    public double? TempC => (TempF - 32) * 5.0 / 9.0;
    public double? PressureHpa => PressureTenths / 10.0;

    /// <summary>Trae al menos una de las magnitudes que la ficha muestra.</summary>
    public bool HasData => DirectionDeg.HasValue || WindSpeed.HasValue || GustMph.HasValue || TempF.HasValue || HumidityPct.HasValue || PressureTenths.HasValue;

    public static AprsWeather? Parse(string destination, string info)
    {
        if (string.IsNullOrEmpty(info)) return null;
        if (info[0] == '_')
        {
            if (info.Length < 10 || !info.AsSpan(1, 8).ToString().All(char.IsAsciiDigit)) return null;       // sin MDHM no es el formato sin posicion
            var f = Fields.Read(info, 9, true);
            if (f.Count == 0) return null;
            return new(WeatherFormat.Positionless, info.Substring(1, 8), f.Direction, f.Speed, false, false, f.Gust, f.Temp, f.Humidity, f.Pressure, info.Substring(9, f.End - 9), info.Substring(f.End));
        }
        if ("!=/@".IndexOf(info[0]) < 0) return null;
        var p = AprsPositionParser.Parse(destination, info);
        if (p == null || p.SymbolCode != '_' || p.ObjectName != null) return null;
        string? time = info[0] is '/' or '@' ? info.Substring(1, 7) : null; string c = p.Comment ?? "";
        if (p.Format == AprsPositionFormat.Uncompressed)
        {
            var m = Wind.Match(c); if (!m.Success) return null;
            int? dir = Number(m.Groups["d"].Value), spd = Number(m.Groups["s"].Value);
            bool zero = dir == 0 && spd == 0;                                       // cap. 7: «000/000» puede significar «desconocido»; no se afirma calma
            var f = Fields.Read(c, 7, false);
            return new(WeatherFormat.Uncompressed, time, zero || dir > 360 ? null : dir, zero ? null : spd, false, zero, f.Gust, f.Temp, f.Humidity, f.Pressure, c.Substring(0, f.End), c.Substring(f.End));
        }
        if (p.Format != AprsPositionFormat.Compressed) return null;
        int at = time == null ? 1 : 8; char cc = info[at + 10], cs = info[at + 11]; int type = info[at + 12] - 33;
        int? d = null; double? s = null;
        if (cc is >= '!' and <= 'z' && cs is >= '!' and <= '{' && (type < 0 || (type & 0x18) != 0x10))       // c = espacio: sin datos; «{»: alcance; origen GGA: los dos bytes son altitud
        { d = (cc - 33) * 4; s = Math.Pow(1.08, cs - 33) - 1; }
        var g = Fields.Read(c, 0, false);
        return new(WeatherFormat.Compressed, time, d, s, true, false, g.Gust, g.Temp, g.Humidity, g.Pressure, c.Substring(0, g.End), c.Substring(g.End));
    }

    private static int? Number(string s) => int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>Campos consecutivos «letra + ancho fijo». Se detiene en lo primero que no encaja (software, equipo o comentario): el resto no se interpreta.</summary>
    private sealed class Fields
    {
        public int? Direction, Speed, Gust, Temp, Humidity, Pressure; public int End, Count;

        public static Fields Read(string text, int from, bool positionless)
        {
            var f = new Fields(); var seen = new HashSet<char>(); int i = from;
            while (i < text.Length)
            {
                char k = text[i];
                if (k == '#') { int j = i + 1; while (j < text.Length && char.IsAsciiDigit(text[j])) j++; if (j == i + 1) break; i = j; f.Count++; continue; }
                bool snow = k == 's' && (!positionless || seen.Contains('s'));
                int width = k switch { 'c' => positionless ? 3 : 0, 's' or 'g' or 't' or 'r' or 'p' or 'P' or 'L' or 'l' => 3, 'h' => 2, 'b' => 5, _ => 0 };
                if (width == 0 || i + 1 + width > text.Length || (!snow && seen.Contains(k))) break;
                string v = text.Substring(i + 1, width);
                bool unknown = v.All(ch => ch == '.') || v.All(ch => ch == ' ');
                bool number = v.All(char.IsAsciiDigit) || (k == 't' && v[0] == '-' && v.Skip(1).All(char.IsAsciiDigit)) || (snow && v.All(ch => char.IsAsciiDigit(ch) || ch == '.'));
                if (!unknown && !number) break;
                if (!snow)
                {
                    seen.Add(k); int? n = unknown ? null : Number(v);
                    if (k == 'c') f.Direction = n > 360 ? null : n; else if (k == 's') f.Speed = n; else if (k == 'g') f.Gust = n; else if (k == 't') f.Temp = n;
                    else if (k == 'h') f.Humidity = n == 0 ? 100 : n; else if (k == 'b') f.Pressure = n;
                }
                i += 1 + width; f.Count++;
            }
            f.End = i; return f;
        }
    }

    // ------------------------------------------------------------------ textos de la ficha
    private static string N(double v, string format = "0.0") => v.ToString(format, CultureInfo.InvariantCulture);

    public string? TemperatureText => TempC is double v ? N(v) + " °C" : null;
    public string? HumidityText => HumidityPct is int v ? v.ToString(CultureInfo.InvariantCulture) + " %" : null;
    public string? PressureText => PressureHpa is double v ? N(v) + " hPa · el paquete no declara a qué altura está referida" : null;

    public string? WindText
    {
        get
        {
            string gust = GustKmh is double g ? "ráfaga " + N(g) + " km/h" : "ráfaga no informada";
            if (ZeroPair) return "000/000: calma o sin dato (la especificación no los distingue) · " + gust;
            if (DirectionRaw == null && WindSpeed == null && GustMph == null) return null;
            string dir = DirectionDeg is int d ? d.ToString(CultureInfo.InvariantCulture) + "°" : DirectionRaw == 0 ? "dirección 000 (no confirma norte)" : "dirección no informada";
            return dir + " · " + (WindKmh is double w ? N(w) + " km/h" : "velocidad no informada") + " · " + gust;
        }
    }

    public string FormatText => Format == WeatherFormat.Positionless ? "informe sin posición" : Format == WeatherFormat.Compressed ? "posición comprimida" : "posición sin comprimir";

    public string UnitText => Format switch
    {
        WeatherFormat.Positionless => "viento y ráfaga transmitidos en mph (APRS101, cap. 12)",
        WeatherFormat.Compressed => "velocidad transmitida en nudos (APRS101, cap. 9); ráfaga en mph",
        _ => "viento y ráfaga interpretados en mph; para esta velocidad el cap. 7 de APRS101 dice nudos y el cap. 12, mph"
    };

    /// <summary>La hora que escribe la estacion, tal como llego y su lectura. No es la hora de recepcion.</summary>
    public string? DeclaredTimeText
    {
        get
        {
            string? t = DeclaredTime; if (t == null) return null;
            if (Format == WeatherFormat.Positionless) return t + " · mes " + t[..2] + ", día " + t.Substring(2, 2) + ", " + t.Substring(4, 2) + ":" + t.Substring(6, 2) + " UTC";
            return t[6] == 'h' ? t + " · " + t[..2] + ":" + t.Substring(2, 2) + ":" + t.Substring(4, 2) + " UTC"
                : t + " · día " + t[..2] + ", " + t.Substring(2, 2) + ":" + t.Substring(4, 2) + (t[6] == 'z' ? " UTC" : " hora local de la estación");
        }
    }

    /// <summary>Servidor CWOP que la ruta de APRS-IS declara como entrada («qAX,CWOP-n»). null sin esa evidencia: el indicativo o el simbolo no bastan.</summary>
    public static string? CwopEntry(string? path)
    {
        var t = (path ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int i = 0; i + 1 < t.Length; i++)
            if (t[i].Length == 3 && t[i].StartsWith("qA", StringComparison.Ordinal) && Regex.IsMatch(t[i + 1].TrimEnd('*'), @"^CWOP-\d+$", RegexOptions.IgnoreCase)) return t[i + 1].TrimEnd('*') + " (" + t[i] + ")";
        return null;
    }

    public static string CwopText(string entry) => "la ruta declara entrada por " + entry + "; no verifica el origen ni indica la calidad del dato";

    /// <summary>Firma de un informe sin comprimir en un comentario ya guardado (viento, rafaga y temperatura obligatorios): sirve para no leer como movimiento puntos guardados por versiones anteriores.</summary>
    public static bool IsWeatherComment(string? comment) => comment != null && Regex.IsMatch(comment, @"^(\d{3}|\.{3}| {3})/(\d{3}|\.{3}| {3})g(\d{3}|\.{3}| {3})t(-\d\d|\d{3}|\.{3}| {3})");
}
