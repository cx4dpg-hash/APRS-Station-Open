using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AprsStation.Core.Position;

/// <summary>Una linea de la ficha de un paquete. <see cref="Muted"/> = dato ausente, no disponible o nota. <see cref="Technical"/> = detalle de protocolo, que la ficha muestra plegado.</summary>
public sealed record InsightRow(string Section, string Key, string Value, bool Muted = false, bool Technical = false);

/// <summary>Por donde se observo el paquete que se describe.</summary>
public enum PacketMedium { Rf, Internet, OwnTransmission }

/// <summary>Interpretacion UNICA de un paquete para la ficha comun (Registro y Mapa): funcion pura sobre lo conservado (destino, ruta, informacion). Nada se infiere sin decirlo.</summary>
public static class PacketInsight
{
    private static readonly Regex Pending = new(@"^(WIDE|TRACE)(?<n>[1-7])-(?<left>[1-7])$", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Que puede decirse del campo destino AX.25 en ESTE paquete. Solo se afirma lo verificable: la codificacion Mic-E y el prefijo «AP» que APRS reserva; de cualquier otro valor no se dice que sea software ni que no sea una estacion.</summary>
    public static string DestinationNote(string destination, string info)
    {
        if (MicEInfo.IsMicE(info)) return "en Mic-E codifica latitud, tipo de mensaje, hemisferios y parte de la longitud: no es una estación ni identifica el software";
        string what = destination.StartsWith("AP", StringComparison.OrdinalIgnoreCase) && !destination.Contains('-')
            ? "prefijo «AP», que APRS reserva para identificar el software o equipo emisor; esta aplicación no identifica cuál"
            : "campo destino tal como se recibió; sin identificación verificable";
        return info.Length > 0 && info[0] == ':' ? what + " · no es el destinatario del mensaje" : what;
    }

    /// <summary>Recorrido segun la ruta: digipeaters identificados, alias usados sin indicativo y saltos solo inferidos.</summary>
    public static List<InsightRow> Route(string path, PacketMedium medium)
    {
        const string S = "Recorrido"; var l = new List<InsightRow>(); string rf = path ?? "";
        if (medium == PacketMedium.Internet)
        {
            var t = rf.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); int q = Array.FindIndex(t, x => x.Length == 3 && x[0] == 'q');
            var before = q >= 0 ? t.Take(q).ToArray() : t;
            if (q >= 0 && q + 1 < t.Length) l.Add(new(S, "Entrada a APRS-IS", t[q + 1].TrimEnd('*') + " (" + t[q] + ")"));
            if (before.Any(x => x.TrimEnd('*').StartsWith("TCPIP", StringComparison.OrdinalIgnoreCase) || x.TrimEnd('*').StartsWith("TCPXX", StringComparison.OrdinalIgnoreCase))) { l.Add(new(S, "Origen", "paquete originado en Internet: sin digipeaters")); if (AprsWeather.CwopEntry(path) is { } wxIn) l.Add(new(S, "Red CWOP", AprsWeather.CwopText(wxIn))); return l; }
            rf = string.Join(",", before);
        }
        if (medium == PacketMedium.Internet && AprsWeather.CwopEntry(path) is { } cwop) l.Add(new(S, "Red CWOP", AprsWeather.CwopText(cwop)));
        var r = RfRoute.Parse(rf);
        if (r.Kind == RouteKind.Indeterminate) { l.Add(new(S, "Digipeaters", "la ruta no permite determinarlos", true)); return l; }
        var known = r.Hops.Where(h => h.Call != null).Select(h => h.Call!).ToList(); var alias = r.Hops.Where(h => h.Call == null).Select(h => h.Token).ToList();
        l.Add(new(S, "Digipeaters identificados", known.Count == 0 ? "ninguno" : known.Count + ": " + string.Join(" → ", known), known.Count == 0));
        if (alias.Count > 0) l.Add(new(S, "Saltos por alias", alias.Count + " sin indicativo: " + string.Join(", ", alias)));
        var tokens = rf.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); int last = Array.FindLastIndex(tokens, x => x.EndsWith('*'));
        int used = 0; var hints = new List<string>();
        for (int i = last + 1; i < tokens.Length; i++)
        {
            var m = Pending.Match(tokens[i]); if (!m.Success) continue;
            int n = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture), left = int.Parse(m.Groups["left"].Value, CultureInfo.InvariantCulture);
            if (left < n) { used += n - left; hints.Add(tokens[i]); }
        }
        int unexplained = used - r.Hops.Count;
        if (unexplained > 0) l.Add(new(S, "Recorrido inferido", "posible(s) " + unexplained + " salto(s) sin rastro: " + string.Join(", ", hints) + " llegó con saltos ya descontados (no confirmado)"));
        else if (r.Hops.Count == 0) l.Add(new(S, "Recepción", medium == PacketMedium.Internet ? "la ruta no declara saltos" : "directa según la ruta"));
        return l;
    }

    /// <summary>«27(7/5)» → nivel y tonos mark/space, tal como los informa Dire Wolf.</summary>
    public static string AudioLevel(string level)
    {
        var m = Regex.Match(level ?? "", @"^(\d+)\((\d+)/(\d+)\)$");
        return m.Success ? m.Groups[1].Value + " · tonos mark/space " + m.Groups[2].Value + "/" + m.Groups[3].Value : level ?? "";
    }

    /// <summary>Contenido del paquete: tipo, posicion y su procedencia, simbolo, Mic-E, movimiento, telemetria y comentario.</summary>
    public static List<InsightRow> Content(string destination, string info, PacketMedium medium, TelemetryDefinitions? defs = null, bool laterDefinitions = false)
    {
        var l = new List<InsightRow>(); var technical = new List<InsightRow>(); const string C = "Contenido", P = "Posición", M = "Mic-E", T = "Telemetría", X = "Detalle técnico de telemetría";
        if (string.IsNullOrEmpty(info)) { l.Add(new(C, "Información", "vacía", true)); return l; }
        var pos = AprsPositionParser.Parse(destination, info); var mic = MicEInfo.Parse(destination, info);
        if (pos != null)
        {
            l.Add(new(P, "Coordenadas", pos.Latitude.ToString("0.00000", CultureInfo.InvariantCulture) + ", " + pos.Longitude.ToString("0.00000", CultureInfo.InvariantCulture)));
            string how = pos.Format == AprsPositionFormat.MicE ? "Mic-E: latitud en el destino AX.25 y longitud en la información" : pos.Format == AprsPositionFormat.Compressed ? "formato comprimido" : "formato sin comprimir";
            string from = medium == PacketMedium.Rf ? "esta recepción por RF" : medium == PacketMedium.Internet ? "esta observación de APRS-IS" : "la trama transmitida por esta estación";
            l.Add(new(P, "Procedencia", "decodificada de " + from + " · " + how));
            if (pos.ObjectName != null) l.Add(new(P, "Corresponde a", "objeto/ítem «" + pos.ObjectName + "»" + (pos.Killed ? " (eliminado)" : "") + ", no al emisor"));
            if (pos.Ambiguity > 0) l.Add(new(P, "Precisión", "ambigüedad declarada: " + pos.Ambiguity + " cifra(s) oculta(s)"));
            var s = StationTrack.FromPacket(DateTime.UnixEpoch, destination, info, "");
            if (s?.SpeedKnots != null) l.Add(new(P, "Velocidad", s.SpeedKnots.Value.ToString("0", CultureInfo.InvariantCulture) + " kn · " + (s.SpeedKnots.Value * 1.852).ToString("0.0", CultureInfo.InvariantCulture) + " km/h"));
            if (s?.CourseDeg != null) l.Add(new(P, "Rumbo", s.CourseDeg.Value.ToString("0", CultureInfo.InvariantCulture) + "°"));
            if (s?.AltitudeM != null) l.Add(new(P, "Altitud", CommentTelemetry.FormatAltitude(s.AltitudeM.Value)));
            var sym = AprsSymbol.Of(pos.SymbolTable, pos.SymbolCode);
            l.Add(new(P, "Símbolo", sym.Valid ? sym.Describe() + " · código " + sym.Raw : "no válido: " + pos.SymbolTable + pos.SymbolCode, !sym.Valid));
        }
        else if (info[0] is '!' or '=' or '/' or '@' or '`' or '\'') l.Add(new(P, "Coordenadas", "el paquete no contiene una posición válida", true));

        string comment = pos?.Comment ?? "";
        if (mic != null)
        {
            if (mic.Message != null) l.Add(new(M, "Tipo de mensaje", mic.Message));
            if (mic.Device != null) l.Add(new(M, "Equipo", mic.Device + " (identificador «" + mic.DeviceId + "»)"));
            else l.Add(new(M, "Equipo", "sin identificador reconocido", true));
            comment = mic.Text;
        }
        var wx = AprsWeather.Parse(destination, info);
        if (wx != null)
        {
            const string W = "Meteorología", WX = "Detalle técnico meteorológico";
            void Row(string key, string? value, string none) => l.Add(new(W, key, value ?? none, value == null));
            Row("Temperatura", wx.TemperatureText, "no informada"); Row("Viento", wx.WindText, "no informado"); Row("Humedad", wx.HumidityText, "no informada"); Row("Presión informada", wx.PressureText, "no informada");
            if (wx.DeclaredTimeText is { } declared) l.Add(new(W, "Hora declarada", declared, true));
            technical.Add(new(WX, "Formato", wx.FormatText, false, true)); technical.Add(new(WX, "Texto recibido", Clean(wx.Data), false, true)); technical.Add(new(WX, "Unidades del viento", wx.UnitText, true, true));
            comment = wx.Rest;
        }
        var tel = AprsTelemetry.FromInfo(info) ?? AprsTelemetry.FromComment(pos?.Comment);
        if (tel != null)
        {
            var d = defs ?? TelemetryDefinitions.None;
            if (!string.IsNullOrEmpty(d.Project)) l.Add(new(T, "Proyecto", d.Project!));
            foreach (var (n, v, muted) in AprsTelemetry.Summary(tel, d)) l.Add(new(T, n, v, muted));
            if (laterDefinitions && !d.IsEmpty) l.Add(new(T, "Aviso", "alguna definición aplicada se recibió después de esta observación"));
            foreach (var (n, v) in AprsTelemetry.Technical(tel, d)) technical.Add(new(X, n, v, false, true));
            if (tel.Format == "T#") comment = tel.Comment; else comment = Regex.Replace(comment, @"\|(?:[!-{]{2}){2,7}\|", "").Trim();
        }
        var ct = CommentTelemetry.Parse(pos?.Comment);
        if (ct != null)
        {
            if (ct.AltitudeM.HasValue) l.Add(new(T, "Altitud (comentario)", CommentTelemetry.FormatAltitude(ct.AltitudeM.Value)));
            if (ct.VerticalSpeedMs.HasValue) l.Add(new(T, "Velocidad vertical", CommentTelemetry.FormatVerticalSpeed(ct.VerticalSpeedMs.Value)));
            if (ct.TemperatureC.HasValue) l.Add(new(T, "Temperatura interna", CommentTelemetry.FormatTemperature(ct.TemperatureC.Value)));
            if (ct.BatteryMv.HasValue) l.Add(new(T, "Batería", CommentTelemetry.FormatBattery(ct.BatteryMv.Value)));
            var raw = new StringBuilder(); if (ct.RawP != null) raw.Append("P ").Append(ct.RawP).Append(" · "); if (ct.RawS != null) raw.Append("S ").Append(ct.RawS).Append(" · "); if (ct.RawC != null) raw.Append("C ").Append(ct.RawC);
            if (raw.Length > 0) technical.Add(new(X, "Valores brutos", raw.ToString().TrimEnd(' ', '·') + " (significado no documentado)", true, true));
        }
        if (info[0] == ':' && info.Length >= 11 && info[10] == ':') l.Add(new(C, "Mensaje", Clean(info.Substring(11))));
        else if (pos != null || mic != null || tel != null || wx != null) { if (comment.Trim().Length > 0) l.Add(new(C, "Comentario", Clean(comment))); }
        else l.Add(new(C, info[0] == '>' ? "Estado" : "Información", Clean(info[0] == '>' ? info.Substring(1) : info)));
        l.AddRange(technical);
        return l;
    }

    private static string Clean(string s) { var sb = new StringBuilder(); foreach (char c in s) sb.Append(c < 32 || c == 127 ? '·' : c); return sb.ToString().Trim(); }
}
