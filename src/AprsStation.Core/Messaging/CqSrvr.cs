using System.Text.RegularExpressions;

namespace AprsStation.Core.Messaging;

/// <summary>Llamado CQ por CQSRVR, el servicio de grupos de APRS-IS (guia del operador de su autor, AE5PL: aprs-is.net/CQSrvr.aspx). Formato VERIFICADO en esa fuente: mensaje APRS NUMERADO dirigido a «CQSRVR» cuyo texto es
/// «CQ GRUPO mensaje»; el servidor responde con un ACK y «Message has been sent to GRUPO»; los miembros reciben un mensaje sin numerar con el texto original y responden directamente al remitente. Un CQ registra al
/// remitente en el grupo; se permite UN CQ por grupo cada 30 minutos; la baja es «U GRUPO». Exige indicativo-SSID unico. Es un servicio EXTERNO en Internet (APRS-IS): esta aplicacion implementa el formato, no puede
/// comprobar que el servidor este operativo. No hay envio automatico ni periodico: cada CQ lo pide el operador. Los boletines (BLN) quedan fuera: exigen tramas sin numerar y repeticion programada, que el gestor de
/// mensajes no emite.</summary>
public static class CqSrvr
{
    public const string Addressee = "CQSRVR";
    public const int MinIntervalMinutes = 30;
    public const string Source = "aprs-is.net/CQSrvr.aspx (guía del operador de CQSRVR, AE5PL)";
    private static readonly Regex GroupRx = new("^[A-Z0-9]{1,16}$", RegexOptions.Compiled);

    /// <summary>Grupo en mayusculas (la fuente no limita el nombre; se admite una palabra de letras y cifras, hasta 16: restriccion propia y prudente).</summary>
    public static string NormalizeGroup(string? g) => (g ?? "").Trim().ToUpperInvariant();

    /// <summary>Texto del mensaje: «CQ GRUPO mensaje». Devuelve null y el motivo si no es valido.</summary>
    public static string? Compose(string? group, string? text, out string? error)
    {
        error = null; var g = NormalizeGroup(group); var t = (text ?? "").Trim();
        if (!GroupRx.IsMatch(g)) { error = "El grupo debe ser una sola palabra de letras y cifras (hasta 16), sin espacios."; return null; }
        if (t.Length == 0) { error = "Escriba el mensaje del llamado."; return null; }
        var full = "CQ " + g + " " + t; error = AprsMessageFormat.ValidateText(full); return error == null ? full : null;
    }

    /// <summary>Texto de la baja de un grupo (mecanismo documentado por el autor de CQSRVR): «U GRUPO», como mensaje numerado a CQSRVR. Devuelve null y el motivo si el grupo no es valido.</summary>
    public static string? ComposeLeave(string? group, out string? error)
    {
        error = null; var g = NormalizeGroup(group); if (!GroupRx.IsMatch(g)) { error = "El grupo debe ser una sola palabra de letras y cifras (hasta 16), sin espacios."; return null; }
        var full = "U " + g; error = AprsMessageFormat.ValidateText(full); return error == null ? full : null;
    }

    /// <summary>Grupo de un mensaje saliente a CQSRVR: «CQ GRUPO …» (alta/llamado) o «U GRUPO» (baja). null si no es ninguno de los dos.</summary>
    public static (string Group, bool Leave)? ParseOutgoing(string? text)
    {
        var t = (text ?? "").Trim(); var p = t.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (p.Length >= 2 && p[0].Equals("CQ", StringComparison.OrdinalIgnoreCase) && GroupRx.IsMatch(NormalizeGroup(p[1]))) return (NormalizeGroup(p[1]), false);
        if (p.Length == 2 && p[0].Equals("U", StringComparison.OrdinalIgnoreCase) && GroupRx.IsMatch(NormalizeGroup(p[1]))) return (NormalizeGroup(p[1]), true);
        return null;
    }

    /// <summary>Estado local de los grupos a partir de lo que ESTA estacion envio a CQSRVR (lista de (instante, texto) en cualquier orden): ultimo CQ, si la ultima accion fue una baja y cuantas veces se uso. No hay forma de consultar al servidor: es lo que se sabe localmente.</summary>
    public static IReadOnlyList<GroupInfo> GroupsFrom(IEnumerable<(DateTime Utc, string Text)> sent)
    {
        var map = new Dictionary<string, GroupInfo>();
        foreach (var (t, text) in sent.OrderBy(x => x.Utc)) { var p = ParseOutgoing(text); if (p == null) continue; var (g, leave) = p.Value; map.TryGetValue(g, out var cur); map[g] = new GroupInfo(g, leave ? (cur?.LastCq) : t, leave ? t : (cur?.LastLeave), leave, (cur?.Uses ?? 0) + (leave ? 0 : 1)); }
        return map.Values.OrderByDescending(x => x.LastCq ?? x.LastLeave ?? DateTime.MinValue).ToList();
    }

    public sealed record GroupInfo(string Group, DateTime? LastCq, DateTime? LastLeave, bool Left, int Uses);

    /// <summary>Largo maximo del mensaje del llamado para un grupo dado (el total «CQ GRUPO mensaje» no supera los 67 caracteres de APRS).</summary>
    public static int MaxMessageChars(string? group) => Math.Max(0, AprsMessageFormat.MaxTextChars - ("CQ " + NormalizeGroup(group) + " ").Length);

    /// <summary>Espera restante (minutos, redondeado hacia arriba) hasta poder repetir un CQ al mismo grupo; 0 si ya se puede. El servidor lo exige; aqui se respeta antes de transmitir.</summary>
    public static int WaitMinutes(DateTime? lastSentUtc, DateTime nowUtc)
    {
        if (lastSentUtc == null) return 0; var left = TimeSpan.FromMinutes(MinIntervalMinutes) - (nowUtc - lastSentUtc.Value);
        return left <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(left.TotalMinutes);
    }
}
