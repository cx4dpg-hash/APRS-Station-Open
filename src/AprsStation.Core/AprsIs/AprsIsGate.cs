using System.Text.RegularExpressions;
using AprsStation.Core.Tx;

namespace AprsStation.Core.AprsIs;

/// <summary>Salida de APRS-IS para paquetes de TERCEROS recibidos por RF (reenvio RF→IS). Es un canal DISTINTO del de balizas y mensajes propios (<see cref="IAprsIsBeaconSink"/>,
/// <see cref="IAprsIsMessageSink"/>, que solo aceptan lineas con origen propio): sus lineas llevan origen ajeno y la construccion <c>qAO</c>/<c>qAR</c> con el indicativo de la sesion.
/// Comparte la UNICA conexion del cliente, pero tiene su propia cola, limite de envio y validacion. Solo escribe con sesion verificada: no acumula informacion atrasada.</summary>
public interface IAprsIsGateSink
{
    bool IsConnected { get; }
    /// <summary>Indicativo con el que se inicio la sesion (el de la construccion <c>,qAO,INDICATIVO</c>).</summary>
    string LoginCallsign { get; }
    AprsIsSendResult SendGated(string line);
}

/// <summary>Que le paso a una linea de reenvio RF→IS despues de aceptarse en cola. «Written» = se escribio en el socket de la conexion; APRS-IS NO devuelve acuse por paquete, asi que no hay confirmacion externa.</summary>
public enum GateLineResult { Written, Expired, Discarded, WriteFailed }

public sealed record GateLineOutcome(long Ticket, GateLineResult Result, DateTimeOffset At, string Detail);

/// <summary>Validacion de una linea de reenvio RF→IS: <c>ORIGEN&gt;DESTINO[,DIGI…],qAO|qAR,SESION:informacion</c>. La informacion puede llevar cualquier byte (0x01-0xFF) salvo NUL, CR y LF.</summary>
public static class AprsIsGateLine
{
    public const int MaxLength = 510;
    private static readonly Regex Call = new("^[A-Z0-9]{1,6}(-([0-9]|1[0-5]))?$", RegexOptions.Compiled);
    private static readonly Regex Digi = new("^[A-Z0-9]{1,9}(-([0-9]|1[0-5]))?\\*?$", RegexOptions.Compiled);
    public static readonly string[] ForbiddenPath = { "TCPIP", "TCPXX", "NOGATE", "RFONLY" };

    public static string? Validate(string? line, string login)
    {
        if (string.IsNullOrEmpty(line)) return "linea vacia";
        if (line.Length > MaxLength) return $"linea de mas de {MaxLength} caracteres";
        if (line.Any(c => c > 0xFF || c == '\0' || c == '\r' || c == '\n')) return "la linea contiene NUL, CR, LF o caracteres fuera de un byte";
        int colon = line.IndexOf(':'), gt = line.IndexOf('>');
        if (gt <= 0 || colon < gt) return "formato ORIGEN>DESTINO,RUTA:informacion";
        if (colon == line.Length - 1) return "sin informacion";
        var head = line.Substring(0, colon).Split(',');
        var src = head[0].Substring(0, head[0].IndexOf('>')); var dst = head[0].Substring(head[0].IndexOf('>') + 1);
        if (!Call.IsMatch(src)) return "origen invalido";
        if (!Call.IsMatch(dst) && !Regex.IsMatch(dst, "^[A-Z0-9]{1,9}(-([0-9]|1[0-5]))?$")) return "destino invalido";
        if (head.Length < 3) return "falta la construccion q";
        if (head[^2] != "qAO" && head[^2] != "qAR") return "la construccion q debe ser qAO o qAR";
        if (!string.Equals(head[^1], login, StringComparison.OrdinalIgnoreCase)) return "la construccion q debe terminar en el indicativo de la sesion";
        foreach (var h in head.Skip(1).Take(head.Length - 3))
        {
            if (!Digi.IsMatch(h)) return "digipetidor invalido: " + h;
            var name = h.TrimEnd('*'); int dash = name.IndexOf('-'); if (dash > 0) name = name.Substring(0, dash);
            if (ForbiddenPath.Contains(name)) return "ruta con " + name + " (trafico de Internet o marcado para no reenviar)";
            if (Regex.IsMatch(name, "^q[A-Za-z]{2}$")) return "ruta con una construccion q ya presente";
        }
        return null;
    }
}
