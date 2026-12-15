using System.Text.RegularExpressions;
using AprsStation.Core.Validation;

namespace AprsStation.Core.Tx;

/// <summary>Trama TNC2 que SUPERO la validacion estricta. Solo <see cref="TncFrameValidator"/> la construye (constructor interno), de modo que el
/// modulador nunca recibe texto sin validar.</summary>
public sealed class ValidatedFrame
{
    internal ValidatedFrame(string text, string source, string destination, IReadOnlyList<string> digipeaters, int infoLength)
    {
        Text = text; Source = source; Destination = destination; Digipeaters = digipeaters; InfoLength = infoLength;
        Ax25Bytes = 7 * (2 + digipeaters.Count) + 2 + infoLength + 2;          // direcciones + control/PID + informacion + FCS
    }

    public string Text { get; }
    public string Source { get; }
    public string Destination { get; }
    public IReadOnlyList<string> Digipeaters { get; }
    public int InfoLength { get; }
    public int Ax25Bytes { get; }

    // Duracion esperada del audio a 1200 baudios: 32 banderas de preambulo + trama + 2 de postambulo; el relleno de bits añade hasta ~25 %.
    public double ExpectedMinSeconds => (32 * 8 + 16 + Ax25Bytes * 8) / 1200.0 * 0.95;
    public double ExpectedMaxSeconds => (32 * 8 + 16 + Ax25Bytes * 8 * 1.25) / 1200.0 + 0.15;
}

/// <summary>Validacion ESTRICTA del texto de la trama antes de modulara: lo que gen_packets acepta con «exito» no es suficiente (una trama invalida
/// sale con codigo 0, el salto de linea entra en la informacion y las lineas de mas de 399 caracteres se parten).</summary>
public static class TncFrameValidator
{
    public const int MaxTextLength = 380;
    public const int MaxInfoBytes = 256;
    public const int MaxDigipeaters = 8;

    private static readonly Regex AddrRx = new("^[A-Z0-9]{1,6}(-([0-9]|1[0-5]))?$", RegexOptions.Compiled);
    private static readonly Regex EscRx = new("^<0x([0-9A-Fa-f]{2})>", RegexOptions.Compiled);

    /// <param name="text">Trama en formato TNC2 «ORIGEN&gt;DESTINO[,VIA...]:información», sin salto de línea.</param>
    /// <param name="expectedSource">Indicativo propio: solo se transmiten tramas originadas por esta estación.</param>
    public static (ValidatedFrame? Frame, IReadOnlyList<Issue> Issues) Validate(string? text, string expectedSource) => Core(text, expectedSource, repeat: false);

    /// <summary>Validacion de una trama que se RETRANSMITE (digipetidor): mismas reglas estrictas (ASCII con escapes, tamaños, sin NUL, ≤ 8 digipetidores) pero el origen es el de otra estacion y un digipetidor
    /// puede llevar «*» (el ultimo usado: los anteriores tambien tienen el bit H). Solo la usa <see cref="TxEngine.SubmitDigipeat"/>.</summary>
    public static (ValidatedFrame? Frame, IReadOnlyList<Issue> Issues) ValidateRepeat(string? text) => Core(text, "", repeat: true);

    private static (ValidatedFrame? Frame, IReadOnlyList<Issue> Issues) Core(string? text, string expectedSource, bool repeat)
    {
        var issues = new List<Issue>();
        void Err(string code, string msg) => issues.Add(new Issue(Severity.Error, "frame", code, msg));

        if (string.IsNullOrEmpty(text)) { Err("empty", "Trama vacía."); return (null, issues); }
        if (text.Length > MaxTextLength) Err("too-long", $"Trama de más de {MaxTextLength} caracteres.");
        if (text.Any(c => c < 0x20 || c > 0x7E)) { Err("charset", "La trama solo admite ASCII imprimible (sin saltos de línea, tabuladores ni caracteres no ASCII); los bytes binarios se escriben como <0xNN>."); return (null, issues); }

        int gt = text.IndexOf('>'), colon = text.IndexOf(':');
        if (gt <= 0 || colon < 0 || colon < gt) { Err("format", "Formato esperado: ORIGEN>DESTINO[,VIA...]:información."); return (null, issues); }
        var source = text.Substring(0, gt);
        var path = text.Substring(gt + 1, colon - gt - 1).Split(',');
        var dest = path[0]; var digis = path.Skip(1).ToList();
        if (!AddrRx.IsMatch(source)) Err("source", $"Origen inválido: «{source}» (A-Z/0-9 en mayúsculas, hasta 6 caracteres, SSID 0-15).");
        if (!AddrRx.IsMatch(dest)) Err("dest", $"Destino inválido: «{dest}».");
        if (digis.Count > MaxDigipeaters) Err("digis", $"Más de {MaxDigipeaters} digipetidores en la ruta.");
        if (repeat)
        {
            if (digis.Count(d => d.EndsWith('*')) > 1) Err("digi", "Más de una marca «*» en la ruta.");
            digis = digis.Select(d => d.TrimEnd('*')).ToList();
            foreach (var d in digis) if (!AddrRx.IsMatch(d)) Err("digi", $"Digipetidor inválido: «{d}».");
        }
        else
        {
            foreach (var d in digis) if (!AddrRx.IsMatch(d)) Err("digi", $"Digipetidor inválido: «{d}» (no se admiten marcas «*»: no se retransmite).");
            if (!string.Equals(source, (expectedSource ?? "").ToUpperInvariant(), StringComparison.Ordinal))
                Err("foreign-source", $"El origen debe ser la propia estación ({expectedSource}): no se transmiten tramas de otras estaciones.");
        }

        var info = text.Substring(colon + 1); int bytes = 0;
        for (int i = 0; i < info.Length;)
        {
            var m = EscRx.Match(info.Substring(i));
            if (m.Success) { if (Convert.ToInt32(m.Groups[1].Value, 16) == 0) { Err("nul", "El byte <0x00> no está permitido."); break; } bytes++; i += m.Length; }
            else { bytes++; i++; }
        }
        if (bytes == 0) Err("no-info", "La trama no lleva información.");
        if (bytes > MaxInfoBytes) Err("info-long", $"La información supera {MaxInfoBytes} bytes.");

        if (issues.Count > 0) return (null, issues);
        return (new ValidatedFrame(text, source, dest, digis, bytes), issues);
    }
}
