using System.Globalization;
using System.Text.RegularExpressions;

namespace AprsStation.Core.Position;

/// <summary>Informe de telemetria: secuencia, hasta 5 canales analogicos (texto tal como vino; null = vacio) y 8 bits digitales (vacio si no vinieron).</summary>
public sealed record TelemetryReport(string Sequence, IReadOnlyList<string?> Analog, string Bits, string Comment, string Format);

/// <summary>Definiciones que la PROPIA estacion publico (mensajes PARM., UNIT., EQNS. y BITS.). Lo que falta queda vacio: no se inventa ningun nombre, unidad ni ecuacion.</summary>
public sealed record TelemetryDefinitions(IReadOnlyList<string> Names, IReadOnlyList<string> Units, IReadOnlyList<(double A, double B, double C)?> Equations, string? SenseBits, string? Project)
{
    public static readonly TelemetryDefinitions None = new(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<(double, double, double)?>(), null, null);
    public bool IsEmpty => Names.Count == 0 && Units.Count == 0 && Equations.Count == 0 && SenseBits == null;

    /// <summary>Aplica un texto «PARM.…», «UNIT.…», «EQNS.…» o «BITS.…»; devuelve las definiciones sin cambios si no es ninguno.</summary>
    public TelemetryDefinitions With(string text)
    {
        var t = (text ?? "").TrimEnd('\r', '\n'); if (t.Length < 5) return this;
        var parts = t.Substring(5).Split(',');
        switch (t.Substring(0, 5))
        {
            case "PARM.": return this with { Names = parts.Select(p => p.Trim()).ToList() };
            case "UNIT.": return this with { Units = parts.Select(p => p.Trim()).ToList() };
            case "EQNS.":
                var eq = new List<(double, double, double)?>();
                for (int i = 0; i + 2 < parts.Length && eq.Count < 5; i += 3) eq.Add(Num(parts[i], out var a) && Num(parts[i + 1], out var b) && Num(parts[i + 2], out var c) ? (a, b, c) : null);
                return this with { Equations = eq };
            case "BITS.":
                var bits = parts[0].Trim(); if (!Regex.IsMatch(bits, "^[01]{8}$")) return this;
                return this with { SenseBits = bits, Project = parts.Length > 1 ? string.Join(",", parts.Skip(1)).Trim() : null };
            default: return this;
        }
    }

    internal static bool Num(string s, out double v) => double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsInfinity(v) && !double.IsNaN(v);
}

/// <summary>Telemetria APRS documentada: informe «T#» (APRS101 cap. 13) y telemetria base-91 en el comentario («|ss11…|», APRS 1.2).</summary>
public static class AprsTelemetry
{
    private static readonly Regex Base91 = new(@"\|(?<v>(?:[!-{]{2}){2,7})\|", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static TelemetryReport? FromInfo(string? info)
    {
        if (info == null || !info.StartsWith("T#", StringComparison.Ordinal)) return null;
        var s = info.Substring(2).TrimEnd('\r', '\n'); string seq;
        if (s.StartsWith("MIC", StringComparison.Ordinal)) { seq = "MIC"; s = s.Substring(3); if (s.StartsWith(',')) s = s.Substring(1); }
        else { int c = s.IndexOf(','); if (c <= 0 || c > 5) return null; seq = s.Substring(0, c); s = s.Substring(c + 1); }
        var f = s.Split(','); var analog = new List<string?>(); string bits = "", comment = "";
        for (int i = 0; i < f.Length; i++)
        {
            if (i < 5) { var a = f[i].Trim(); if (a.Length > 0 && !TelemetryDefinitions.Num(a, out _)) { comment = string.Join(",", f.Skip(i)); break; } analog.Add(a.Length == 0 ? null : a); continue; }
            var rest = string.Join(",", f.Skip(5)); var m = Regex.Match(rest, "^[01]{8}");
            if (m.Success) { bits = m.Value; comment = rest.Substring(8).TrimStart(','); } else comment = rest;
            break;
        }
        return analog.Count == 0 ? null : new TelemetryReport(seq, analog, bits, comment.Trim(), "T#");
    }

    public static TelemetryReport? FromComment(string? comment)
    {
        var m = Base91.Match(comment ?? ""); if (!m.Success) return null;
        var t = m.Groups["v"].Value; var v = new List<int>();
        for (int i = 0; i + 1 < t.Length; i += 2) v.Add((t[i] - 33) * 91 + (t[i + 1] - 33));
        var analog = v.Skip(1).Take(5).Select(x => (string?)x.ToString(CultureInfo.InvariantCulture)).ToList();
        string bits = "";
        if (v.Count == 7) { var c = new char[8]; for (int i = 0; i < 8; i++) c[i] = (v[6] & (1 << i)) != 0 ? '1' : '0'; bits = new string(c); }      // B1 = bit menos significativo
        return new TelemetryReport(v[0].ToString(CultureInfo.InvariantCulture), analog, bits, "", "base-91 en el comentario");
    }

    /// <summary>Lo que la ficha muestra primero: las mediciones con la ecuacion (a·x² + b·x + c) y la unidad publicadas, los canales digitales agrupados y, en notas aparte, lo que queda sin confirmar.
    /// No se interpretan abreviaturas: cada canal conserva la etiqueta de la estacion. Solo una palabra completa («Voltage») se escribe en castellano, con la original al lado.</summary>
    public static List<(string Name, string Value, bool Muted)> Summary(TelemetryReport r, TelemetryDefinitions d)
    {
        var l = new List<(string, string, bool)>(); var unconfirmed = new List<string>(); var bare = new List<string>(); bool translated = false;
        for (int i = 0; i < r.Analog.Count; i++)
        {
            string? raw = r.Analog[i]; string name = At(d.Names, i), unit = Unit(At(d.Units, i));
            var eq = i < d.Equations.Count ? d.Equations[i] : null;
            if (raw == null) continue;
            if (name.Length == 0 && unit.Length == 0 && eq == null) { bare.Add("analógico " + (i + 1) + " = " + raw); continue; }
            string suffix = unit.Length > 0 ? " " + unit : "", value; bool nil = eq is { A: 0, B: 0, C: 0 };
            if (eq is { } e && TelemetryDefinitions.Num(raw, out var x)) value = (e.A * x * x + e.B * x + e.C).ToString("0.###", CultureInfo.InvariantCulture) + suffix;
            else value = raw + suffix + " · sin ecuación publicada: valor tal como llegó";
            // una ecuacion nula no prueba que el canal no se use: se dice solo lo que se ve
            if (nil) value += (unit.Length == 0 ? " · sin unidad publicada" : "") + " · la ecuación publicada da siempre 0";
            string? word = Translation(name); string key = word ?? (name.Length > 0 ? name : "Analógico " + (i + 1));
            if (word != null && !word.Equals(name, StringComparison.OrdinalIgnoreCase)) { value += "  (" + name + ")"; translated = true; }
            else if (word == null && name.Length > 0) unconfirmed.Add(name);
            l.Add((key, value, nil));
        }
        if (r.Bits.Length > 0)
        {
            var named = new List<(string Name, string Label, int Index)>(); var anonymous = new List<int>();
            for (int i = 0; i < r.Bits.Length; i++)
            {
                string name = At(d.Names, 5 + i), label = Unit(At(d.Units, 5 + i), false);
                if (name.Length == 0 && label.Length == 0) { anonymous.Add(i); continue; }
                named.Add((name.Length > 0 ? name : "digital " + (i + 1), label, i)); if (name.Length > 0 && Translation(name) == null) unconfirmed.Add(name);
            }
            bool? On(int i) => d.SenseBits == null ? null : r.Bits[i] == d.SenseBits[i];      // BITS indica con que valor se cumple la etiqueta del canal
            if (named.Count == 0)
            {
                if (d.SenseBits == null) l.Add(("Canales digitales", r.Bits.Length + " bits sin nombres publicados (ver detalle técnico)", true));
                else { var on = anonymous.Where(i => On(i) == true).Select(i => (i + 1).ToString(CultureInfo.InvariantCulture)).ToList(); l.Add(("Canales digitales", "sin nombres publicados · " + (on.Count == 0 ? "ninguno activo" : "activos: " + string.Join(", ", on)), false)); }
            }
            else if (d.SenseBits == null)
                l.Add(("Canales digitales", string.Join(" · ", named.Select(c => c.Name + " = " + r.Bits[c.Index])) + " · sin BITS: no se sabe qué valor activa cada uno", false));
            else
                foreach (var g in named.GroupBy(c => c.Label))
                {
                    var yes = g.Where(c => On(c.Index) == true).Select(c => c.Name).ToList(); var no = g.Where(c => On(c.Index) == false).Select(c => c.Name).ToList();
                    string value = yes.Count == 0 ? "ninguno (" + string.Join(", ", no) + ")" : no.Count == 0 ? "todos (" + string.Join(", ", yes) + ")" : "sí: " + string.Join(", ", yes) + " · no: " + string.Join(", ", no);
                    l.Add((g.Key.Length > 0 ? "En estado «" + g.Key + "»" : "Canales activos", value, false));
                }
            if (named.Count > 0) bare.AddRange(anonymous.Select(i => "digital " + (i + 1) + " = bit " + r.Bits[i]));
        }
        if (bare.Count > 0) l.Add(("Sin definición", string.Join(" · ", bare), !d.IsEmpty));
        if (unconfirmed.Count > 0) l.Add(("Sin confirmar", "qué significan " + string.Join(", ", unconfirmed) + ": la estación no lo explica; se muestran sus etiquetas", true));
        if (translated) l.Add(("Nombres", "en castellano la palabra que publica la estación; entre paréntesis, la original", true));
        if (d.IsEmpty) l.Add(("Definiciones", "la estación no publicó nombres, unidades ni ecuaciones: son valores sin escala", true));
        return l;
    }

    /// <summary>Todo lo recibido, sin interpretar: secuencia, valor bruto y coeficientes de cada canal, bits y definiciones tal como se publicaron.</summary>
    public static List<(string Name, string Value)> Technical(TelemetryReport r, TelemetryDefinitions d)
    {
        var l = new List<(string, string)> { ("Secuencia", r.Sequence + " · formato " + r.Format) };
        string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
        for (int i = 0; i < r.Analog.Count; i++)
        {
            string name = At(d.Names, i), unit = At(d.Units, i);
            string eq = i < d.Equations.Count && d.Equations[i] is { } e ? "a = " + F(e.A) + ", b = " + F(e.B) + ", c = " + F(e.C) : "sin ecuación";
            l.Add(("Analógico " + (i + 1) + (name.Length > 0 ? " · " + name : ""), "bruto " + (r.Analog[i] ?? "(vacío)") + " · " + eq + (unit.Length > 0 ? " · unidad publicada «" + unit + "»" : "")));
        }
        if (r.Bits.Length > 0) { l.Add(("Bits recibidos", r.Bits + " (del digital 1 al 8)")); l.Add(("Sentido (BITS)", d.SenseBits ?? "no publicado")); }
        l.Add(("Nombres (PARM)", d.Names.Count > 0 ? string.Join(", ", d.Names) : "no publicados"));
        l.Add(("Unidades (UNIT)", d.Units.Count > 0 ? string.Join(", ", d.Units) : "no publicadas"));
        return l;
    }

    /// <summary>Unidad analogica publicada, escrita como en la ficha; vacia si no hay unidad.</summary>
    public static string AnalogUnit(string? published) => Unit((published ?? "").Trim());

    private static string At(IReadOnlyList<string> list, int i) => i < list.Count ? list[i].Trim() : "";
    /// <summary>«None» no es una unidad. Las abreviaturas habituales de unidades analogicas se escriben claras; las etiquetas de estado digital se dejan como vienen.</summary>
    private static string Unit(string u, bool analog = true)
    {
        string k = u.ToLowerInvariant();
        if (k is "" or "none" or "n/a" or "-") return "";
        if (!analog) return u;
        return k switch { "v" or "volt" or "volts" or "vdc" => "V", "pkt" or "pkts" or "packets" => "paquetes", "pcnt" or "pct" or "percent" or "%" => "%", "c" or "degc" or "deg.c" or "celsius" or "°c" => "°C", "degf" or "deg.f" or "°f" => "°F", _ => u };
    }
    /// <summary>Solo palabras completas cuyo significado esta en la propia etiqueta; las abreviaturas («Vin», «Dg1h», «Temp») no se interpretan.</summary>
    private static string? Translation(string name) => name.ToLowerInvariant() switch
    {
        "voltage" or "voltaje" => "Tensión",
        "temperature" or "temperatura" => "Temperatura",
        "battery" or "bateria" or "batería" => "Batería",
        _ => null,
    };
}
