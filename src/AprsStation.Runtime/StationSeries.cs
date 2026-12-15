using System.Globalization;
using System.Text;
using AprsStation.Core.Position;

namespace AprsStation.Runtime;

/// <summary>Por que un punto NO se une con el anterior de su serie.</summary>
public enum SeriesBreak { None, Start, MissingField, TimeGap, EquationChange, LaterDefinition }

/// <summary>Un valor de UNA transmision. <see cref="Row"/> es su primera recepcion dentro del periodo (la observacion que se abre); <see cref="Media"/>: «RF», «APRS-IS» o ambas. <see cref="Notes"/>: avisos del dato, vacio si no hay.</summary>
public sealed record SeriesPoint(long AtMs, double Value, RegRow Row, string Media, SeriesBreak Break, bool Later, string Notes);

/// <summary>Una linea: una magnitud de una sola etiqueta y unidad. Dos series distintas no se unen ni se convierten entre si.</summary>
public sealed record StationSerie(string Name, IReadOnlyList<SeriesPoint> Points);

/// <summary>Lo que se elige en el selector: una magnitud con su unidad; solo «viento y rafaga» trae dos series. <see cref="PointsOnly"/>: no se traza linea (direccion).</summary>
public sealed record StationQuantity(string Key, string Title, string Unit, bool PointsOnly, IReadOnlyList<StationSerie> Series)
{
    public int Count => Series.Sum(s => s.Points.Count);
}

/// <summary>Series de UN indicativo (SSID exacto) en un periodo. <see cref="BareChannels"/> y <see cref="DigitalChannels"/>: canales de telemetria que quedan fuera (analogicos sin unidad publicada y bits).</summary>
public sealed record StationSeriesSet(long FromMs, long ToMs, IReadOnlyList<StationQuantity> Quantities, int BareChannels, int DigitalChannels);

/// <summary>Una transmision leida del historial: <see cref="AtMs"/> y <see cref="Row"/> de su primera recepcion en el periodo.</summary>
public sealed record SeriesInput(long AtMs, string Dest, string Info, string Media, RegRow Row);

/// <summary>Definicion de telemetria publicada por la estacion: texto «PARM.…» y primera vez que se recibio.</summary>
public sealed record SeriesDefinition(long FirstMs, string Text);

public static class StationSeriesBuilder
{
    public const long MinGapMs = 15 * 60_000L, MaxGapMs = 3 * 3_600_000L;

    private sealed class Acc
    {
        public string Quantity = "", Title = "", Unit = "", Name = ""; public int Order; public bool PointsOnly;
        public readonly List<(SeriesPoint P, int Index, string Equation)> Points = new();
    }

    /// <summary>Funcion pura. No interpola ni promedia: cada punto es un valor de una observacion; lo ausente no genera punto y corta la linea.</summary>
    public static StationSeriesSet Build(IEnumerable<SeriesInput> inputs, IEnumerable<SeriesDefinition> definitions, long fromMs, long toMs)
    {
        var defs = definitions.Where(d => d.Text.Length >= 5).GroupBy(d => d.Text.Substring(0, 5)).ToDictionary(g => g.Key, g => g.OrderBy(d => d.FirstMs).ToList());
        var acc = new Dictionary<string, Acc>(StringComparer.Ordinal); var stream = new Dictionary<string, int>(StringComparer.Ordinal);
        var bare = new HashSet<string>(StringComparer.Ordinal); int digital = 0;

        int Next(string s) { stream[s] = stream.TryGetValue(s, out var n) ? n + 1 : 0; return stream[s]; }
        void Add(SeriesInput i, int index, string quantity, int order, string title, string unit, string name, double value, bool later = false, string equation = "", string notes = "", bool pointsOnly = false)
        {
            string key = quantity + "\u0001" + name;
            if (!acc.TryGetValue(key, out var a)) acc[key] = a = new Acc { Quantity = quantity, Order = order, Title = title, Unit = unit, Name = name, PointsOnly = pointsOnly };
            a.Points.Add((new SeriesPoint(i.AtMs, value, i.Row, i.Media, SeriesBreak.None, later, notes), index, equation));
        }

        foreach (var i in inputs.Where(x => x.AtMs >= fromMs && x.AtMs <= toMs).OrderBy(x => x.AtMs).ThenBy(x => x.Row.Id))
        {
            string info = i.Info; if (info.Length == 0 || info[0] is ';' or ')' or '}' or ':') continue;     // objeto, item, terceros y mensajes no describen una medicion del emisor
            var pos = AprsPositionParser.Parse(i.Dest, info); if (pos?.ObjectName != null) continue;

            if (AprsWeather.Parse(i.Dest, info) is { } wx)
            {
                int n = Next("wx");
                if (wx.TempC is double t) Add(i, n, "wx:temp", 0, "Temperatura", "°C", "Temperatura", t);
                if (wx.WindKmh is double w) Add(i, n, "wx:wind", 1, "Viento y ráfaga", "km/h", "Viento", w);
                if (wx.GustKmh is double g) Add(i, n, "wx:wind", 1, "Viento y ráfaga", "km/h", "Ráfaga", g);
                if (wx.DirectionDeg is int d) Add(i, n, "wx:dir", 2, "Dirección del viento", "°", "Dirección", d, pointsOnly: true);
                if (wx.HumidityPct is int h) Add(i, n, "wx:hum", 3, "Humedad", "%", "Humedad", h);
                if (wx.PressureHpa is double p) Add(i, n, "wx:pres", 4, "Presión informada", "hPa", "Presión informada", p, notes: "el paquete no declara a qué altura está referida");
            }

            var tel = AprsTelemetry.FromInfo(info) ?? AprsTelemetry.FromComment(pos?.Comment);
            if (tel != null)
            {
                int n = Next("tm:" + tel.Format); digital = Math.Max(digital, tel.Bits.Length);
                var applied = TelemetryDefinitions.None; var later = new HashSet<string>();
                foreach (var kind in defs.Keys)
                {
                    var list = defs[kind]; var chosen = list.LastOrDefault(d => d.FirstMs <= i.AtMs) ?? list[0];     // la misma eleccion que la ficha: la ultima anterior o, si no hay, la mas cercana posterior
                    applied = applied.With(chosen.Text); if (chosen.FirstMs > i.AtMs) later.Add(kind);
                }
                for (int c = 0; c < tel.Analog.Count; c++)
                {
                    string? raw = tel.Analog[c]; if (raw == null || !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) || !double.IsFinite(x)) continue;
                    string unit = c < applied.Units.Count ? AprsTelemetry.AnalogUnit(applied.Units[c]) : "";
                    if (unit.Length == 0) { bare.Add(tel.Format + c); continue; }
                    string label = c < applied.Names.Count ? applied.Names[c].Trim() : ""; if (label.Length == 0) label = "analógico " + (c + 1);
                    var eq = c < applied.Equations.Count ? applied.Equations[c] : null; string signature; var notes = new List<string>(); double value = x;
                    if (eq is { } e)
                    {
                        value = e.A * x * x + e.B * x + e.C; signature = string.Join("/", new[] { e.A, e.B, e.C }.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
                        if (e is { A: 0, B: 0, C: 0 }) notes.Add("la ecuación publicada da siempre 0");
                    }
                    else { signature = "-"; notes.Add("sin ecuación publicada: valor tal como llegó"); }
                    if (!double.IsFinite(value)) continue;
                    bool after = later.Contains("UNIT.") || (eq != null && later.Contains("EQNS.")) || (c < applied.Names.Count && later.Contains("PARM."));
                    if (after) notes.Add("definición recibida después del dato");
                    string source = tel.Format == "T#" ? "T#" : "base-91";
                    Add(i, n, "tm:" + source + ":" + c + ":" + label + ":" + unit, 10 + c, "Telemetría " + source + " · canal " + (c + 1) + " · " + label, unit, label, value, after, signature, string.Join(" · ", notes));
                }
            }

            if (CommentTelemetry.Parse(pos?.Comment) is { } ct && (ct.AltitudeM.HasValue || ct.VerticalSpeedMs.HasValue || ct.TemperatureC.HasValue || ct.BatteryMv.HasValue))
            {
                int n = Next("cm");
                if (ct.AltitudeM is double a) Add(i, n, "cm:alt", 20, "Altitud (comentario)", "m", "Altitud", a);
                if (ct.VerticalSpeedMs is double v) Add(i, n, "cm:vs", 21, "Velocidad vertical (comentario)", "m/s", "Velocidad vertical", v);
                if (ct.TemperatureC is double t2) Add(i, n, "cm:ti", 22, "Temperatura interna (comentario)", "°C", "Temperatura interna", t2);
                if (ct.BatteryMv is double mv) Add(i, n, "cm:bat", 23, "Batería (comentario)", "V", "Batería", mv / 1000.0);
            }
        }

        var quantities = acc.Values.GroupBy(a => a.Quantity).OrderBy(g => g.First().Order).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new StationQuantity(g.Key, g.First().Title, g.First().Unit, g.First().PointsOnly, g.OrderBy(a => a.Name == "Ráfaga" ? 1 : 0).Select(Finish).ToList())).ToList();
        return new StationSeriesSet(fromMs, toMs, quantities, bare.Count, digital);
    }

    private const int Neighbours = 5;

    /// <summary>Intervalo maximo que se une antes de cada punto (el del primero no se usa). Es tres veces la cadencia OBSERVADA alrededor de ese intervalo, con un 10 % de tolerancia para sus pequenas variaciones, entre 15 minutos
    /// y 3 horas. La cadencia es la de los intervalos vecinos de antes o de despues, la mayor de las dos que sea coherente (asi un cambio de 5 a 15 minutos no corta); sin ninguna coherente, la mediana de toda la serie.</summary>
    public static long[] GapLimits(IReadOnlyList<long> times)
    {
        var limits = new long[times.Count]; if (times.Count == 0) return limits;
        var d = new long[times.Count - 1]; for (int i = 0; i < d.Length; i++) d[i] = times[i + 1] - times[i];
        long overall = d.Length == 0 ? 0 : Median(d);
        for (int i = 0; i < d.Length; i++)
        {
            long? before = Cadence(d, Math.Max(0, i - Neighbours), i), after = Cadence(d, i + 1, Math.Min(d.Length, i + 1 + Neighbours));
            long cadence = before == null && after == null ? overall : Math.Max(before ?? 0, after ?? 0);
            limits[i + 1] = Math.Clamp(cadence * 33 / 10, MinGapMs, MaxGapMs);
        }
        limits[0] = MinGapMs; return limits;
    }

    /// <summary>Mediana de los intervalos [from, to) (como mucho <see cref="Neighbours"/>) si es una cadencia: al menos tres, y tres de ellos a menos de un 20 % de ella.</summary>
    private static long? Cadence(long[] d, int from, int to)
    {
        int n = to - from; if (n < 3) return null;
        Span<long> part = stackalloc long[n]; d.AsSpan(from, n).CopyTo(part); part.Sort();          // sin reservas: se llama dos veces por punto
        long m = n % 2 == 1 ? part[n / 2] : (part[n / 2 - 1] + part[n / 2]) / 2; int close = 0;
        foreach (var x in part) if (Math.Abs(x - m) * 5 <= m) close++;
        return close >= 3 ? m : null;
    }

    private static long Median(long[] values)
    {
        var s = (long[])values.Clone(); Array.Sort(s);
        return s.Length % 2 == 1 ? s[s.Length / 2] : (s[s.Length / 2 - 1] + s[s.Length / 2]) / 2;
    }

    private static StationSerie Finish(Acc a)
    {
        var limits = GapLimits(a.Points.Select(p => p.P.AtMs).ToList()); var l = new List<SeriesPoint>(a.Points.Count);
        for (int i = 0; i < a.Points.Count; i++)
        {
            var (p, index, equation) = a.Points[i]; var why = SeriesBreak.None;
            if (i == 0) why = SeriesBreak.Start;
            else
            {
                var prev = a.Points[i - 1];
                if (p.Later || prev.P.Later) why = SeriesBreak.LaterDefinition;
                else if (equation != prev.Equation) why = SeriesBreak.EquationChange;
                else if (index != prev.Index + 1) why = SeriesBreak.MissingField;
                else if (p.AtMs - prev.P.AtMs > limits[i]) why = SeriesBreak.TimeGap;
            }
            l.Add(p with { Break = why });
        }
        return new StationSerie(a.Name, l);
    }
}

public static partial class RegistryReader
{
    /// <summary>Transmisiones y definiciones de UN indicativo exacto en [fromMs, toMs]. Solo lectura. Una transmision recibida por varias vias es una sola entrada. null si la base no se puede leer.</summary>
    public static (List<SeriesInput> Inputs, List<SeriesDefinition> Definitions)? SeriesData(string dbPath, string call, long fromMs, long toMs)
    {
        call = (call ?? "").Trim().ToUpperInvariant(); if (call.Length == 0) return null;
        var data = WithN(dbPath, db =>
        {
            var byPacket = new Dictionary<long, (RegRow Row, bool Rf, bool Is)>();
            foreach (var r in db.Query("SELECT r.id,r.at_ms,r.medium,p.source,p.dest," + TypeSql("p.info") + ",r.path,p.info,p.id FROM packets p JOIN receptions r ON r.packet_id=p.id WHERE p.source=? AND p.last_ms>=? AND r.at_ms BETWEEN ? AND ? ORDER BY r.at_ms,r.id", call, fromMs, fromMs, toMs))
            {
                long pid = (long)r[8]!; bool rf = (string)r[2]! == "RF";
                if (byPacket.TryGetValue(pid, out var v)) byPacket[pid] = (v.Row, v.Rf || rf, v.Is || !rf);
                else byPacket[pid] = (RxRow((long)r[0]!, (long)r[1]!, (string)r[2]!, (string)r[3]!, (string)r[4]!, (string)r[5]!, (string)r[6]!, Encoding.Latin1.GetString((byte[])r[7]!)), rf, !rf);
            }
            var inputs = byPacket.Values.Select(v => new SeriesInput(v.Row.TimeMs, v.Row.Dest, v.Row.Content, v.Rf && v.Is ? "RF y APRS-IS" : v.Rf ? "RF" : "APRS-IS", v.Row)).ToList();
            string head = ":" + call.PadRight(9) + ":";
            var definitions = new List<SeriesDefinition>();
            foreach (var r in db.Query("SELECT CAST(info AS TEXT),first_ms FROM packets WHERE source=? AND substr(CAST(info AS TEXT),1,16) IN (?,?,?,?)", call, head + "PARM.", head + "UNIT.", head + "EQNS.", head + "BITS."))
            {
                var text = (string)r[0]!; int id = text.IndexOf('{', head.Length);
                definitions.Add(new SeriesDefinition((long)r[1]!, id > 0 ? text.Substring(head.Length, id - head.Length) : text.Substring(head.Length)));
            }
            return new Tuple<List<SeriesInput>, List<SeriesDefinition>>(inputs, definitions);
        });
        return data == null ? null : (data.Item1, data.Item2);
    }
}
