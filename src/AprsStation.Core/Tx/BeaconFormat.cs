using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AprsStation.Core.Model;
using AprsStation.Core.Position;

namespace AprsStation.Core.Tx;

public enum BeaconChannel { Rf, AprsIs }

public sealed record BeaconBuild(string? Text, string? Error);

/// <summary>Formatos APRS (especificacion 1.0.1) de las balizas de posicion, estado y objeto, y la trama TNC2 / linea de APRS-IS que las lleva.
/// Solo genera texto: no transmite ni se conecta a nada.</summary>
public static class BeaconFormat
{
    /// <summary>Destino de las tramas generadas: «APZ…» esta reservado a software experimental (no hay TOCALL registrado para esta aplicacion).</summary>
    public const string ToCall = "APZAS1";
    public const int MaxStatusChars = 62;
    public const int MaxCommentChars = 43;
    private static readonly Regex ObjRx = new("^[A-Za-z0-9][A-Za-z0-9 -]{0,8}$", RegexOptions.Compiled);
    private static readonly Regex ViaRx = new("^[A-Z0-9]{1,6}(-([0-9]|1[0-5]))?$", RegexOptions.Compiled);

    /// <summary>Texto de la baliza para el canal indicado: RF = «ORIGEN&gt;APZAS1[,VIA]:info» (TNC2, para <see cref="TxEngine"/>); APRS-IS = «ORIGEN&gt;APZAS1,TCPIP*:info».</summary>
    public static BeaconBuild Build(Profile p, Beacon b, BeaconChannel channel, DateTimeOffset utcNow, PositionResult? gps = null)
    {
        var (info, err) = Info(p, b, utcNow, gps);
        if (info == null) return new BeaconBuild(null, err);
        var call = p.Station.FullCallsign.ToUpperInvariant();
        string path;
        if (channel == BeaconChannel.AprsIs) path = ",TCPIP*";
        else
        {
            var via = (b.Via ?? "").Trim().ToUpperInvariant();
            var hops = via.Length == 0 ? new string[0] : via.Split(',', StringSplitOptions.TrimEntries);
            if (hops.Length > 8 || hops.Any(h => !ViaRx.IsMatch(h))) return new BeaconBuild(null, "Ruta de la baliza invalida.");
            path = hops.Length == 0 ? "" : "," + string.Join(",", hops);
        }
        return new BeaconBuild($"{call}>{ToCall}{path}:{info}", null);
    }

    /// <param name="gps">Posicion de la fuente configurada; solo se usa con ubicacion GPS y SOLO si es actual (<see cref="PositionResult.IsCurrent"/>): sin posicion, vencida o invalida la baliza se rechaza, jamas se transmite la ultima conocida.</param>
    public static (string? Info, string? Error) Info(Profile p, Beacon b, DateTimeOffset utcNow, PositionResult? gps = null)
    {
        var st = p.Station;
        var comment = !string.IsNullOrEmpty(b.Comment) ? b.Comment : st.Comment ?? "";
        if (comment.Any(c => c < 0x20 || c > 0x7E)) return (null, "El comentario solo admite ASCII imprimible.");
        if (comment.Contains("<0x")) return (null, "El comentario no puede contener «<0x».");
        var sym = b.Symbol ?? st.Symbol;
        switch (b.Kind)
        {
            case BeaconKind.Status:
                {
                    if (comment.Length == 0) return (null, "Baliza de estado sin texto.");
                    if (comment.Length > MaxStatusChars) return (null, $"El estado supera {MaxStatusChars} caracteres.");
                    if (comment.IndexOfAny(new[] { '|', '~' }) >= 0) return (null, "El estado no puede contener «|» ni «~».");
                    return (">" + comment, null);
                }
            case BeaconKind.Position:
                {
                    var l = st.Location;
                    string ext = "";
                    if (l.Mode == LocationMode.Gps)
                    {
                        if (gps == null) return (null, "La ubicacion por GPS no tiene fuente de posicion.");
                        if (!gps.IsCurrent) return (null, $"Posicion GPS no actual ({gps.State}): {gps.Reason}. No se transmite.");
                        var f = gps.Fix!;
                        if (!NmeaParser.ValidCoordinates(f.Latitude, f.Longitude)) return (null, "Posicion GPS fuera de rango. No se transmite.");
                        if (f.SpeedKnots is double kn && f.CourseDegrees is double crs && kn >= 1 && kn <= 999 && crs >= 0 && crs <= 360)          // extension «ccc/sss» (APRS101 cap. 7): solo en movimiento y con rumbo conocido
                            ext = string.Create(CultureInfo.InvariantCulture, $"{(Math.Round(crs) <= 0 ? 360 : (int)Math.Round(crs)):000}/{(int)Math.Round(kn):000}");
                        l = new LocationInfo { Mode = LocationMode.Fixed, Latitude = f.Latitude, Longitude = f.Longitude, AltitudeMeters = f.AltitudeMeters, Ambiguity = l.Ambiguity };
                    }
                    else if (l.Mode != LocationMode.Fixed) return (null, "Baliza de posicion sin ubicacion fija.");
                    if (comment.Length > MaxCommentChars) return (null, $"El comentario supera {MaxCommentChars} caracteres.");
                    var pos = Position(l, sym, out var e1); if (pos == null) return (null, e1);
                    return ("!" + pos + ext + Altitude(l.AltitudeMeters) + comment, null);
                }
            case BeaconKind.Object:
                {
                    var name = b.ObjectName ?? "";
                    if (!ObjRx.IsMatch(name)) return (null, "Nombre de objeto invalido (1-9 caracteres A-Z, a-z, 0-9, espacio o guion).");
                    var l = b.ObjectLocation;
                    if (l == null || l.Mode != LocationMode.Fixed) return (null, "Baliza de objeto sin posicion fija.");
                    if (comment.Length > MaxCommentChars) return (null, $"El comentario supera {MaxCommentChars} caracteres.");
                    var pos = Position(l, sym, out var e2); if (pos == null) return (null, e2);
                    var t = utcNow.ToUniversalTime();
                    return (";" + name.PadRight(9) + (b.ObjectKilled ? "_" : "*") + string.Create(CultureInfo.InvariantCulture, $"{t.Day:00}{t.Hour:00}{t.Minute:00}z") + pos + Altitude(l.AltitudeMeters) + comment, null);
                }
            default: return (null, "Tipo de baliza desconocido.");
        }
    }

    /// <summary>«DDMM.hhN» + tabla + «DDDMM.hhW» + codigo, con ambiguedad (cifras ocultas con espacios).</summary>
    private static string? Position(LocationInfo l, SymbolInfo sym, out string? error)
    {
        error = null;
        if (double.IsNaN(l.Latitude) || double.IsNaN(l.Longitude) || Math.Abs(l.Latitude) > 90 || Math.Abs(l.Longitude) > 180) { error = "Posicion fuera de rango."; return null; }
        if (l.Ambiguity < 0 || l.Ambiguity > 4) { error = "Ambiguedad fuera de 0-4."; return null; }
        var t = sym?.Table ?? ""; var c = sym?.Code ?? "";
        if (!(t.Length == 1 && (t == "/" || t == "\\" || Regex.IsMatch(t, "^[0-9A-Z]$")))) { error = "Tabla de simbolos invalida."; return null; }
        if (!(c.Length == 1 && c[0] >= 33 && c[0] <= 126)) { error = "Codigo de simbolo invalido."; return null; }
        var lat = Dm(l.Latitude, 2, 'N', 'S', l.Ambiguity, new[] { 0, 1, 2, 3, 5, 6 });
        var lon = Dm(l.Longitude, 3, 'E', 'W', l.Ambiguity, new[] { 0, 1, 2, 3, 4, 6, 7 });
        return lat + t + lon + c;
    }

    /// <summary>Grados decimales a grados y minutos con centesimas (con acarreo) y ambiguedad: nivel n oculta las n ultimas cifras (centesimas, decimas, unidades y decenas de minuto).</summary>
    public static string Dm(double deg, int degDigits, char pos, char neg, int ambiguity, int[] digitIdx)
    {
        long total = (long)Math.Round(Math.Abs(deg) * 6000.0, MidpointRounding.AwayFromZero);   // centesimas de minuto
        long d = total / 6000, rem = total % 6000;
        var sb = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"{d.ToString().PadLeft(degDigits, '0')}{rem / 100:00}.{rem % 100:00}"));
        sb.Append(deg < 0 ? neg : pos);
        // posiciones (de derecha a izquierda): centesimas, decimas, unidad de minuto, decena de minuto
        for (int i = 0; i < ambiguity; i++) sb[digitIdx[digitIdx.Length - 1 - i]] = ' ';
        return sb.ToString();
    }

    private static string Altitude(double? meters)
    {
        if (meters is not double m) return "";
        int ft = (int)Math.Clamp(Math.Round(m * 3.280839895), -99999, 999999);
        return ft < 0 ? string.Create(CultureInfo.InvariantCulture, $"/A=-{-ft:00000}") : string.Create(CultureInfo.InvariantCulture, $"/A={ft:000000}");
    }
}
