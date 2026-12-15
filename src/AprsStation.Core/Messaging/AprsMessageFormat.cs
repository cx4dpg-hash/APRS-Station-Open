using System.Text.RegularExpressions;

namespace AprsStation.Core.Messaging;

public enum AprsMessageKind { Message, Ack, Rej, Bulletin, Invalid }

/// <summary>Mensaje APRS interpretado. <see cref="Addressee"/> sin los espacios de relleno; <see cref="MsgNo"/> es el identificador del mensaje (en Ack/Rej, el
/// identificador confirmado); <see cref="ReplyAck"/> es la confirmacion «de respuesta» (formato «texto{id}ackid»).</summary>
public sealed record AprsMessage(AprsMessageKind Kind, string Addressee, string Text, string? MsgNo, string? ReplyAck);

/// <summary>Formato de mensajes APRS (especificacion 1.0.1, cap. 14): «:DESTINATARIO:texto{id», destinatario de 9 caracteres con relleno de espacios,
/// texto de hasta 67 caracteres sin «|», «~» ni «{», identificador de 1 a 5 caracteres alfanumericos; ACK/REJ = «:DEST     :ackID» / «:DEST     :rejID».</summary>
public static class AprsMessageFormat
{
    public const int MaxTextChars = 67;
    private static readonly Regex AddrRx = new("^[A-Z0-9]{1,6}(-([0-9]|1[0-5]))?$", RegexOptions.Compiled);
    private static readonly Regex IdRx = new("^[A-Za-z0-9]{1,5}$", RegexOptions.Compiled);

    public static string? ValidateAddressee(string? to, string own)
    {
        if (string.IsNullOrEmpty(to) || !AddrRx.IsMatch(to)) return "Destinatario invalido: indicativo con SSID opcional en mayusculas (p. ej. N0CALL-9).";
        if (string.Equals(to, own, StringComparison.OrdinalIgnoreCase)) return "El destinatario no puede ser la propia estacion.";
        return null;
    }

    public static string? ValidateText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "El mensaje esta vacio.";
        if (text.Length > MaxTextChars) return $"El mensaje supera {MaxTextChars} caracteres.";
        if (text.Any(c => c < 0x20 || c > 0x7E)) return "El mensaje solo admite ASCII imprimible.";
        if (text.IndexOfAny(new[] { '|', '~', '{' }) >= 0) return "El mensaje no puede contener «|», «~» ni «{».";
        if (text.Contains("<0x")) return "El mensaje no puede contener «<0x».";
        return null;
    }

    public static string? ValidateId(string? id) => id != null && IdRx.IsMatch(id) ? null : "Identificador de mensaje invalido (1-5 caracteres alfanumericos).";

    private static string Pad(string addressee) => addressee.PadRight(9);

    public static string Compose(string addressee, string text, string msgNo) => ":" + Pad(addressee) + ":" + text + "{" + msgNo;
    /// <summary>Boletin APRS (cap. 14): «:BLNn     :texto» SIN identificador (no hay ACK). El nombre es BLN + una cifra o letra (+ hasta 5 caracteres de grupo): 9 caracteres como maximo.</summary>
    public static string ComposeBulletin(string name, string text) => ":" + Pad(name) + ":" + text;
    private static readonly Regex BlnRx = new("^BLN[0-9A-Z][A-Z0-9]{0,5}$", RegexOptions.Compiled);
    public static string? ValidateBulletinName(string? name) => name != null && BlnRx.IsMatch(name) ? null : "Nombre de boletín inválido: BLN seguido de una cifra o letra (BLN0–BLN9, BLNA–BLNZ), con grupo opcional de hasta 5 letras o cifras.";
    public static string ComposeAck(string addressee, string msgNo) => ":" + Pad(addressee) + ":ack" + msgNo;
    public static string ComposeRej(string addressee, string msgNo) => ":" + Pad(addressee) + ":rej" + msgNo;

    public static AprsMessage Parse(string? info)
    {
        var bad = new AprsMessage(AprsMessageKind.Invalid, "", "", null, null);
        if (info == null || info.Length < 11 || info[0] != ':' || info[10] != ':') return bad;
        var addr = info.Substring(1, 9).TrimEnd(); var text = info.Substring(11);
        if (addr.Length == 0) return bad;
        if (addr.StartsWith("BLN", StringComparison.Ordinal) || addr.StartsWith("NWS", StringComparison.Ordinal)) return new AprsMessage(AprsMessageKind.Bulletin, addr, text, null, null);
        if (text.Length > 3 && (text.StartsWith("ack", StringComparison.Ordinal) || text.StartsWith("rej", StringComparison.Ordinal)))
        {
            var id = text.Substring(3);
            if (IdRx.IsMatch(id)) return new AprsMessage(text[0] == 'a' ? AprsMessageKind.Ack : AprsMessageKind.Rej, addr, "", id, null);
        }
        int b = text.LastIndexOf('{');
        if (b < 0) return new AprsMessage(AprsMessageKind.Message, addr, text, null, null);
        var body = text.Substring(0, b); var idPart = text.Substring(b + 1); string? reply = null;
        int close = idPart.IndexOf('}');
        if (close >= 0) { reply = idPart.Substring(close + 1); idPart = idPart.Substring(0, close); }
        if (!IdRx.IsMatch(idPart)) return bad;
        if (reply != null && reply.Length > 0 && !IdRx.IsMatch(reply)) reply = null;
        return new AprsMessage(AprsMessageKind.Message, addr, body, idPart, string.IsNullOrEmpty(reply) ? null : reply);
    }
}
