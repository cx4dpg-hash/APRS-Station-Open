using System.Text.RegularExpressions;

namespace AprsStation.Core.Position;

/// <summary>Datos adicionales de un paquete Mic-E (APRS101 cap. 10): tipo de mensaje (bits A/B/C del destino), altitud («xxx}») e identificador de equipo al principio y al final del texto.
/// <see cref="Device"/> solo se informa cuando el identificador coincide EXACTAMENTE con la base oficial «aprs-deviceid» (secciones «mice» y «micelegacy», OH7LZB, CC BY-SA 2.0). <see cref="Text"/> es el comentario sin lo ya interpretado.</summary>
public sealed record MicEInfo(string? Message, string? Device, string? DeviceId, double? AltitudeM, string Text)
{
    private static readonly string[] Standard = { "Emergencia", "Prioritario", "Especial", "Comprometido", "Regresando", "En servicio", "En camino", "Fuera de servicio" };

    // sufijo de 2 caracteres (equipos actuales): el primer caracter del comentario es «`» o «'»
    private static readonly Dictionary<string, string> Modern = new(StringComparer.Ordinal)
    {
        ["_ "] = "Yaesu VX-8", ["_\""] = "Yaesu FTM-350", ["_#"] = "Yaesu VX-8G", ["_$"] = "Yaesu FT1D", ["_("] = "Yaesu FT2D", ["_0"] = "Yaesu FT3D", ["_3"] = "Yaesu FT5D", ["_1"] = "Yaesu FTM-300D",
        ["_2"] = "Yaesu FTM-200D", ["_4"] = "Yaesu FTM-500D", ["_5"] = "Yaesu FTM-510D", ["_6"] = "Yaesu FTX-1", ["_7"] = "Yaesu FTM-310D", ["_)"] = "Yaesu FTM-100D", ["_%"] = "Yaesu FTM-400DR",
        ["(5"] = "Anytone D578UV", ["(8"] = "Anytone D878UV", ["|3"] = "Byonics TinyTrak3", ["|4"] = "Byonics TinyTrak4", ["^A"] = "AxelStack APRS Connect", ["^L"] = "F4MLV ESP32 LoRa Tracker", ["^v"] = "HinzTec anyfrog",
        ["*v"] = "KissOZ Tracker", ["*9"] = "NOR AVRT9", [":2"] = "SQ8L VP-Tracker", [" X"] = "SainSonic AP510", ["[1"] = "APRSdroid"
    };

    private static readonly Regex Base91Telemetry = new(@"\|(?:[!-{]{2}){2,7}\|", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsMicE(string? info) => info is { Length: >= 9 } && (info[0] == '`' || info[0] == '\'' || info[0] == (char)0x1c || info[0] == (char)0x1d);

    /// <summary>null si no es Mic-E o su destino/informacion no permiten decodificar la posicion.</summary>
    public static MicEInfo? Parse(string destination, string info)
    {
        if (!IsMicE(info) || AprsPositionParser.Parse(destination, info) == null) return null;
        string c = info.Substring(9).TrimEnd('\r', '\n'); string? device = null, id = null; double? alt = null;
        if (c.Length > 0 && (c[0] == '>' || c[0] == ']'))                      // equipos Kenwood: prefijo y, en algunos modelos, un sufijo
        {
            char p = c[0]; c = c.Substring(1); char s = c.Length > 0 ? c[c.Length - 1] : '\0';
            string? model = p == '>' ? s switch { '=' => "TH-D72", '^' => "TH-D74", '&' => "TH-D75", _ => null } : s switch { '=' => "TM-D710", '&' => "TM-D750", _ => null };
            if (model != null) { c = c.Substring(0, c.Length - 1); id = p + "…" + s; } else { model = p == '>' ? "TH-D7" : "TM-D700"; id = p.ToString(); }
            device = "Kenwood " + model;
        }
        else if (c.Length > 0 && (c[0] == '`' || c[0] == '\''))
        {
            char p = c[0]; c = c.Substring(1);
            if (c.Length >= 2 && Modern.TryGetValue(c.Substring(c.Length - 2), out var m)) { device = m; id = p + "…" + c.Substring(c.Length - 2); c = c.Substring(0, c.Length - 2); }
        }
        if (c.Length >= 4 && c[3] == '}' && Digit(c[0]) && Digit(c[1]) && Digit(c[2])) { alt = (c[0] - 33) * 8281 + (c[1] - 33) * 91 + (c[2] - 33) - 10000; c = c.Substring(4); }
        c = Base91Telemetry.Replace(c, "");
        return new MicEInfo(MessageOf(destination), device, id, alt, c.Trim());
    }

    private static bool Digit(char ch) => ch >= '!' && ch <= '{';

    /// <summary>Tipo de mensaje Mic-E; null si el destino no lo permite determinar (mezcla de bits estandar y personalizados).</summary>
    public static string? MessageOf(string destination)
    {
        if (destination == null || destination.Length < 3) return null;
        int bits = 0; bool std = false, custom = false;
        for (int i = 0; i < 3; i++)
        {
            char ch = destination[i]; bits <<= 1;
            if (ch >= 'P' && ch <= 'Z') { std = true; bits |= 1; }
            else if (ch >= 'A' && ch <= 'K') { custom = true; bits |= 1; }
            else if (!((ch >= '0' && ch <= '9') || ch == 'L')) return null;
        }
        if (std && custom) return null;
        if (bits == 0) return Standard[0];
        return custom ? "Personalizado C" + (7 - bits) : Standard[bits];
    }
}
