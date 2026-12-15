using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AprsStation.Core.Position;

/// <summary>Una recepcion por RF de la posicion de una estacion. <see cref="Utc"/> es la HORA DE RECEPCION (la que identifica la lectura), no la hora que el equipo escribe en su comentario.
/// <see cref="Comment"/> es el comentario tal como llego (sin tocar). Velocidad en nudos, altitud en metros; null = el campo no vino. <see cref="Origin"/>: «db» (historial local), «live» (en vivo) o «log» (log de Dire Wolf). <see cref="Medium"/> es la PROCEDENCIA de la recepcion: «RF», «IS» (APRS-IS), «RF+IS» (el mismo paquete llego por ambos) o vacio si no se conoce.</summary>
public sealed record TrackSample(DateTime Utc, double Lat, double Lon, double? SpeedKnots, double? CourseDeg, double? AltitudeM, string Comment, string Origin, string Medium = "",
    string Path = "", string Igate = "", double? IgateLat = null, double? IgateLon = null, string Evidence = "", IReadOnlyList<RxLink>? Links = null)
{
    /// <summary>true si hay un iGate documentado (por la ruta con «qAR»/«qAO») Y su posicion es verificable: solo entonces el visor 3D dibuja el enlace.</summary>
    public bool HasIgateLink => Igate.Length > 0 && IgateLat.HasValue && IgateLon.HasValue;

    /// <summary>Igualdad por VALOR, incluida la lista de receptores (una lista nula equivale a una vacia): el mismo recorrido leido dos veces es igual aunque las listas sean instancias distintas.</summary>
    public bool Equals(TrackSample? o) => o is not null && Utc == o.Utc && Lat == o.Lat && Lon == o.Lon && SpeedKnots == o.SpeedKnots && CourseDeg == o.CourseDeg && AltitudeM == o.AltitudeM && Comment == o.Comment && Origin == o.Origin && Medium == o.Medium
        && Path == o.Path && Igate == o.Igate && IgateLat == o.IgateLat && IgateLon == o.IgateLon && Evidence == o.Evidence && (Links ?? Array.Empty<RxLink>()).SequenceEqual(o.Links ?? Array.Empty<RxLink>());
    public override int GetHashCode() => HashCode.Combine(Utc, Lat, Lon, AltitudeM, Comment, Medium, Evidence, Links?.Count ?? 0);
}

/// <summary>Que recepciones componen un recorrido: <see cref="All"/> = union de RF y APRS-IS (una sola posicion por transmision, con prioridad a APRS-IS y la evidencia RF conservada), <see cref="Is"/> = solo lo que llego por APRS-IS,
/// <see cref="Rf"/> = solo lo que ESTA estacion decodifico por radio.</summary>
public enum TrackFilter { All, Is, Rf }

/// <summary>Campos que algunas estaciones (globos, radiosondas…) escriben en el COMENTARIO: <c>Alt:…m Vs:…m/s Ti:…C Bat:…mV</c>. Se reconoce por sus campos y no por el indicativo, asi que sirve para cualquier estacion con el mismo formato.
/// Cada campo es opcional (puede faltar) y admite negativos. <c>P</c>, <c>S</c> y <c>C</c> (token <c>/P902S9T38V3035C04</c>) NO tienen significado verificado: se conservan como TEXTO BRUTO y no se interpretan.</summary>
public sealed record CommentTelemetry(double? AltitudeM, double? VerticalSpeedMs, double? TemperatureC, double? BatteryMv, string? RawP, string? RawS, string? RawC, string? DeviceTime)
{
    public bool HasAny => AltitudeM.HasValue || VerticalSpeedMs.HasValue || TemperatureC.HasValue || BatteryMv.HasValue || RawP != null || RawS != null || RawC != null;

    private const string Num = @"[+\-−]?\d+(?:[.,]\d+)?";
    private static readonly Regex RAlt = new(@"(?<![A-Za-z0-9])Alt:(?<v>" + Num + @")m(?![A-Za-z0-9/])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex RVs = new(@"(?<![A-Za-z0-9])Vs:(?<v>" + Num + @")m/s(?![A-Za-z0-9])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex RTi = new(@"(?<![A-Za-z0-9])Ti:(?<v>" + Num + @")C(?![A-Za-z0-9])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex RBat = new(@"(?<![A-Za-z0-9])Bat:(?<v>" + Num + @")mV(?![A-Za-z0-9])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex RPsc = new(@"(?<![A-Za-z0-9])P(?<p>\d+)S(?<s>\d+)(?:T[+\-−]?\d+)?(?:V\d+)?C(?<c>\d+)(?![A-Za-z0-9])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex RTime = new(@"(?<![0-9])(?<t>\d{2}:\d{2}:\d{2}Z)(?![0-9])", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static double? Val(Regex r, string s)
    {
        var m = r.Match(s); if (!m.Success) return null;
        var t = m.Groups["v"].Value.Replace('−', '-').Replace(',', '.');
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    /// <summary>null si el comentario no trae ninguno de los campos (no es de este formato).</summary>
    public static CommentTelemetry? Parse(string? comment)
    {
        if (string.IsNullOrEmpty(comment)) return null;
        var psc = RPsc.Match(comment); var tm = RTime.Match(comment);
        var t = new CommentTelemetry(Val(RAlt, comment), Val(RVs, comment), Val(RTi, comment), Val(RBat, comment),
                                     psc.Success ? psc.Groups["p"].Value : null, psc.Success ? psc.Groups["s"].Value : null, psc.Success ? psc.Groups["c"].Value : null, tm.Success ? tm.Groups["t"].Value : null);
        return t.HasAny ? t : null;
    }

    // ---- texto para la interfaz (separador de miles «.», decimal «,»; menos tipografico)
    private static string Group(long n) { var s = Math.Abs(n).ToString(CultureInfo.InvariantCulture); var sb = new StringBuilder(); for (int i = 0; i < s.Length; i++) { if (i > 0 && (s.Length - i) % 3 == 0) sb.Append('.'); sb.Append(s[i]); } return (n < 0 ? "−" : "") + sb; }
    private static string Dec(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture).Replace('-', '−').Replace('.', ',');
    public static string FormatAltitude(double m) => (Math.Abs(m - Math.Round(m)) < 0.05 ? Group((long)Math.Round(m)) : Dec(Math.Round(m, 1), "0.0")) + " m";
    public static string FormatVerticalSpeed(double v) { var r = Math.Round(v, 1); string n = Math.Abs(r - Math.Round(r)) < 0.05 ? Math.Abs(Math.Round(r)).ToString(CultureInfo.InvariantCulture) : Dec(Math.Abs(r), "0.0"); return (r > 0 ? "+" : r < 0 ? "−" : "") + n + " m/s"; }
    public static string FormatTemperature(double c) { var r = Math.Round(c, 1); return (Math.Abs(r - Math.Round(r)) < 0.05 ? Group((long)Math.Round(r)) : Dec(r, "0.0")) + " °C"; }
    public static string FormatBattery(double mv) => Dec(mv / 1000.0, "0.000") + " V";
}

public static class StationTrack
{
    private static readonly Regex Ext = new(@"^(?<crs>\d{3}|\.{3}| {3})/(?<spd>\d{3}|\.{3}| {3})", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Alt = new(@"/A=(?<a>-\d{5}|\d{6})", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Paquete de posicion de la propia estacion (!, =, /, @, Mic-E) → lectura. null si no es de ese tipo o no trae una posicion valida (nunca se inventa). Los objetos e items (;, )) llevan la posicion de OTRA entidad y no cuentan.</summary>
    public static TrackSample? FromPacket(DateTime utc, string dest, string info, string origin)
    {
        if (string.IsNullOrEmpty(info)) return null;
        char dti = info[0]; if (dti == ';' || dti == ')') return null;
        var p = AprsPositionParser.Parse(dest, info); if (p == null || p.Killed) return null;
        double? spd = null, crs = null, alt = null; string c = p.Comment ?? "";
        if (p.Format == AprsPositionFormat.MicE && info.Length >= 7)
        {
            int sp = (info[4] - 28) * 10 + (info[5] - 28) / 10, dc = ((info[5] - 28) % 10) * 100 + (info[6] - 28); if (sp >= 800) sp -= 800; if (dc >= 400) dc -= 400;
            if (sp >= 0 && sp < 800) spd = sp; if (dc >= 0 && dc <= 360) crs = dc;
        }
        else if (p.Format == AprsPositionFormat.Uncompressed && p.SymbolCode != '_')          // con el simbolo meteorologico «ddd/sss» es viento (APRS101, cap. 7), no movimiento
        {
            var m = Ext.Match(c);
            if (m.Success) { if (int.TryParse(m.Groups["crs"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var cc) && cc <= 360) crs = cc; if (int.TryParse(m.Groups["spd"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var ss)) spd = ss; }
        }
        var am = Alt.Match(c); if (am.Success) alt = Math.Round(int.Parse(am.Groups["a"].Value, CultureInfo.InvariantCulture) * 0.3048, 1);
        alt ??= MicEInfo.Parse(dest, info)?.AltitudeM;
        return new TrackSample(utc, p.Latitude, p.Longitude, spd, crs, alt, c, origin);
    }

    public static double DistanceM(double la1, double lo1, double la2, double lo2) => Meters(la1, lo1, la2, lo2);

    private static double Meters(double la1, double lo1, double la2, double lo2)
    {
        double r = Math.PI / 180, dy = (la2 - la1) * r * 6371000, dx = (lo2 - lo1) * r * 6371000 * Math.Cos((la1 + la2) / 2 * r); return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>Une lecturas de varias fuentes (historial, vivo y log de Dire Wolf) en orden cronologico. Una misma recepcion vista por dos fuentes (hora a menos de 3 s y a menos de 30 m) cuenta UNA vez; manda la que llego primero en
    /// <paramref name="samples"/> (por eso se pasa antes el historial, que guarda el paquete completo). Lecturas de la MISMA fuente no se fusionan jamas.</summary>
    public static List<TrackSample> Merge(IEnumerable<TrackSample> samples)
    {
        var kept = new List<TrackSample>();
        foreach (var s in samples)      // por prioridad de fuente (orden de entrada): se descarta la lectura si ya hay una equivalente de OTRA fuente
        {
            bool dup = false;
            for (int i = 0; i < kept.Count; i++)
            {
                var k = kept[i];
                if (k.Origin != s.Origin && Math.Abs((k.Utc - s.Utc).TotalSeconds) <= 3 && Meters(k.Lat, k.Lon, s.Lat, s.Lon) < 30 && SameAlt(k, s)) { dup = true; if (s.Utc < k.Utc) kept[i] = k with { Utc = s.Utc }; break; }      // se queda el contenido de la primera fuente y la hora mas temprana (la mas cercana a la recepcion real)
            }
            if (!dup) kept.Add(s);
        }
        return kept.OrderBy(x => x.Utc).ToList();
    }

    /// <summary>Dos lecturas con altitud distinta (mas de 1 m) NO son la misma transmision: un globo en ascenso vertical repite casi la misma posicion con otra altitud.</summary>
    public static bool SameAlt(TrackSample a, TrackSample b) => !a.AltitudeM.HasValue || !b.AltitudeM.HasValue || Math.Abs(a.AltitudeM.Value - b.AltitudeM.Value) <= 1.0;

    /// <summary>true si <paramref name="s"/> es la misma recepcion que alguna de <paramref name="existing"/> (hora a menos de 3 s y a menos de 30 m), de cualquier fuente.</summary>
    public static bool Overlaps(IEnumerable<TrackSample> existing, TrackSample s)
    {
        foreach (var k in existing) if (Math.Abs((k.Utc - s.Utc).TotalSeconds) <= 3 && Meters(k.Lat, k.Lon, s.Lat, s.Lon) < 30 && SameAlt(k, s)) return true;
        return false;
    }

    /// <summary>Posiciones DISTINTAS en orden cronologico (la primera vez que aparece cada par de coordenadas): es lo que se dibuja como trayectoria.</summary>
    public static List<TrackSample> DistinctPositions(IEnumerable<TrackSample> readings)
    {
        var seen = new HashSet<(long, long)>(); var l = new List<TrackSample>();
        foreach (var s in readings.OrderBy(x => x.Utc)) if (seen.Add(((long)Math.Round(s.Lat * 1e6), (long)Math.Round(s.Lon * 1e6)))) l.Add(s);
        return l;
    }
}

/// <summary>Lee las posiciones de una estacion del log CSV de Dire Wolf (<c>generated\&lt;perfil&gt;\log\AAAA-MM-DD.log</c>): sirve para recuperar un vuelo que quedo solo ahi. Solo lectura, tolerante: el archivo puede estar abierto por Dire Wolf.</summary>
public static class DireWolfLog
{
    public const int MaxFiles = 60;

    public static List<TrackSample> Read(string logDir, string call, DateTime? sinceUtc = null)
    {
        var res = new List<TrackSample>(); if (string.IsNullOrWhiteSpace(logDir) || string.IsNullOrWhiteSpace(call) || !Directory.Exists(logDir)) return res;
        string[] files; try { files = Directory.GetFiles(logDir, "*.log").OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase).Take(MaxFiles).ToArray(); } catch (Exception) { return res; }
        foreach (var f in files) { try { ReadFile(f, call.Trim(), sinceUtc, res); } catch (Exception) { } }
        return res.OrderBy(x => x.Utc).ToList();
    }

    /// <summary>Ultima posicion de una estacion segun el CSV local de Dire Wolf (y cuantas posiciones suyas trae).</summary>
    public sealed record LogStation(string Call, double Lat, double Lon, DateTime Utc, int Positions);

    /// <summary>Estaciones con posicion que aparecen en el CSV local de Dire Wolf (solo ese archivo: no mira la base ni APRS-IS). La ultima posicion de cada indicativo; objetos e items se ignoran (su posicion no es la del emisor).</summary>
    public static Dictionary<string, LogStation> Stations(string logDir)
    {
        var res = new Dictionary<string, LogStation>(StringComparer.OrdinalIgnoreCase); if (string.IsNullOrWhiteSpace(logDir) || !Directory.Exists(logDir)) return res;
        string[] files; try { files = Directory.GetFiles(logDir, "*.log").OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase).Take(MaxFiles).ToArray(); } catch (Exception) { return res; }
        foreach (var path in files)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var rd = new StreamReader(fs, Encoding.Latin1);
                string? header = rd.ReadLine(); if (header == null) continue; var cols = Split(header); int Ix(string n) => cols.FindIndex(c => string.Equals(c.Trim(), n, StringComparison.OrdinalIgnoreCase));
                int iIso = Ix("isotime"), iSrc = Ix("source"), iDti = Ix("dti"), iLat = Ix("latitude"), iLon = Ix("longitude"); if (iIso < 0 || iSrc < 0 || iLat < 0 || iLon < 0) continue;
                string? line;
                while ((line = rd.ReadLine()) != null)
                {
                    var f = Split(line); if (f.Count <= Math.Max(iLon, Math.Max(iSrc, iIso))) continue;
                    if (iDti >= 0 && iDti < f.Count && (f[iDti] == ";" || f[iDti] == ")")) continue;
                    string call = f[iSrc].Trim(); if (call.Length == 0) continue;
                    if (!double.TryParse(f[iLat], NumberStyles.Float, CultureInfo.InvariantCulture, out var la) || !double.TryParse(f[iLon], NumberStyles.Float, CultureInfo.InvariantCulture, out var lo)) continue;
                    if (Math.Abs(la) > 90 || Math.Abs(lo) > 180 || (Math.Abs(la) < 1e-9 && Math.Abs(lo) < 1e-9)) continue;
                    if (!DateTime.TryParse(f[iIso], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc)) continue; utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
                    if (res.TryGetValue(call, out var old)) res[call] = utc >= old.Utc ? new LogStation(call, la, lo, utc, old.Positions + 1) : old with { Positions = old.Positions + 1 }; else res[call] = new LogStation(call, la, lo, utc, 1);
                }
            }
            catch (Exception) { }
        }
        return res;
    }

    private static void ReadFile(string path, string call, DateTime? since, List<TrackSample> res)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var rd = new StreamReader(fs, Encoding.Latin1);
        string? header = rd.ReadLine(); if (header == null) return; var cols = Split(header); int Ix(string n) => cols.FindIndex(c => string.Equals(c.Trim(), n, StringComparison.OrdinalIgnoreCase));
        int iIso = Ix("isotime"), iSrc = Ix("source"), iDti = Ix("dti"), iLat = Ix("latitude"), iLon = Ix("longitude"), iSpd = Ix("speed"), iCrs = Ix("course"), iAlt = Ix("altitude"), iCom = Ix("comment"), iSym = Ix("symbol");
        if (iIso < 0 || iSrc < 0 || iLat < 0 || iLon < 0) return;
        string? line;
        while ((line = rd.ReadLine()) != null)
        {
            if (line.IndexOf(call, StringComparison.OrdinalIgnoreCase) < 0) continue;
            var f = Split(line); if (f.Count <= Math.Max(iLon, Math.Max(iSrc, iIso))) continue;
            if (!string.Equals(f[iSrc].Trim(), call, StringComparison.OrdinalIgnoreCase)) continue;
            if (iDti >= 0 && iDti < f.Count && (f[iDti] == ";" || f[iDti] == ")")) continue;
            if (!DateTime.TryParse(f[iIso], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc)) continue;
            if (since.HasValue && utc < since.Value) continue;
            if (!double.TryParse(f[iLat], NumberStyles.Float, CultureInfo.InvariantCulture, out var la) || !double.TryParse(f[iLon], NumberStyles.Float, CultureInfo.InvariantCulture, out var lo)) continue;
            if (Math.Abs(la) > 90 || Math.Abs(lo) > 180 || (Math.Abs(la) < 1e-9 && Math.Abs(lo) < 1e-9)) continue;
            double? D(int i) => i >= 0 && i < f.Count && double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
            bool wx = iSym >= 0 && iSym < f.Count && f[iSym].Trim() is { Length: 2 } sym && sym[1] == '_' && iDti >= 0 && iDti < f.Count && f[iDti] is "!" or "=" or "/" or "@";      // viento, no movimiento
            res.Add(new TrackSample(DateTime.SpecifyKind(utc, DateTimeKind.Utc), la, lo, wx ? null : D(iSpd), wx ? null : D(iCrs), D(iAlt), iCom >= 0 && iCom < f.Count ? f[iCom] : "", "log"));
        }
    }

    /// <summary>Divide una linea CSV (campos entre comillas con «""» como comilla literal).</summary>
    internal static List<string> Split(string line)
    {
        var l = new List<string>(); var sb = new StringBuilder(); bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (q) { if (c == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else q = false; } else sb.Append(c); }
            else if (c == '"') q = true; else if (c == ',') { l.Add(sb.ToString()); sb.Clear(); } else sb.Append(c);
        }
        l.Add(sb.ToString()); return l;
    }
}
