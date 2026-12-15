namespace AprsStation.Core.Logbook;

/// <summary>Clasificacion de los MEDIOS LOCALES observados por nuestra estacion en el intercambio. No demuestra el recorrido completo ni que la otra estacion operara por RF.</summary>
public enum ExchangeClass { Indeterminate = 0, Rf = 1, Mixed = 2, Internet = 3 }

/// <summary>Una observacion del intercambio que se conserva como evidencia: mensaje, ACK o REJ recibido, reintento. <see cref="Medium"/>: «RF», «IS» o «» (desconocido).
/// Los ACK/REJ son evidencia del protocolo, no mensajes: no se duplican en la conversacion y no convierten nada en un QSO.</summary>
public sealed record QsoEvidence(string Kind, string Direction, string Peer, string Medium, long AtMs, string Ref, string Detail = "")
{
    public const string Msg = "msg", Ack = "ack", Rej = "rej", Retry = "retry";
    public string Id => Kind + ":" + Direction + ":" + Peer + ":" + Ref + ":" + AtMs;
    public DateTime AtUtc => DateTimeOffset.FromUnixTimeMilliseconds(AtMs).UtcDateTime;
    public bool Inbound => Direction == "IN";
    public string MediumText => Medium == "RF" ? "RF" : Medium == "IS" ? "APRS-IS" : "desconocido";
    public string KindText => Kind switch { Ack => "ACK", Rej => "REJ", Retry => "Reintento", _ => "Mensaje" };
}

/// <summary>Resultado del analisis: medios de recepcion, de transmision y de los ACK por separado, la clase resumida y lo que es inferencia.</summary>
public sealed record ExchangeInfo(ExchangeClass Class, string Rx, string Tx, string AckMedia, string Why, long FirstMs, long LastMs, IReadOnlyList<string> Inferences, string Attempts = "", string Delivered = "", string Confirmed = "", bool Legacy = false)
{
    public string Label => Class switch { ExchangeClass.Rf => "RF", ExchangeClass.Mixed => "Mixto RF/APRS-IS", ExchangeClass.Internet => "Internet", _ => "Indeterminado" };
    /// <summary>Par comprensible: «RX RF / TX APRS-IS» (o «sin datos» si falta un lado).</summary>
    public string Pair => "RX " + (Rx.Length > 0 ? Rx : "—") + " / TX " + (Tx.Length > 0 ? Tx : "—");
}

public static class Exchange
{
    private static string Join(IEnumerable<string> media)
    {
        var s = media.Where(m => m == "RF" || m == "IS").Distinct().ToList(); bool rf = s.Contains("RF"), ip = s.Contains("IS");
        return rf && ip ? "RF + APRS-IS" : rf ? "RF" : ip ? "APRS-IS" : "";
    }

    /// <summary>Etapa de un mensaje que ESTA estacion envio: solo un <b>intento</b> (en cola, caducado, fallido o sin estado), entregado al <b>transporte local</b> (salio hacia la conexion o hacia el TX) o <b>confirmado</b> (llego un ACK o un REJ de la otra estacion).
    /// Entregar al transporte no demuestra que se emitiera por el aire ni que alguien lo oyera; solo la confirmacion de la otra estacion lo demuestra, y aun asi no dice por que medio llego.</summary>
    public enum OutStage { Attempt, Delivered, Confirmed }

    public static OutStage StageOf(QsoMessage m, IReadOnlyList<QsoEvidence>? evidence)
    {
        if (m.Inbound) return OutStage.Confirmed;
        var d = m.Detail ?? "";
        if (d is "Acked" or "Rejected") return OutStage.Confirmed;
        if (!string.IsNullOrEmpty(m.MsgNo) && evidence != null && evidence.Any(e => e.Inbound && (e.Kind == QsoEvidence.Ack || e.Kind == QsoEvidence.Rej) && e.Ref == m.MsgNo)) return OutStage.Confirmed;
        return d is "SentToTransport" or "Sent" ? OutStage.Delivered : OutStage.Attempt;
    }

    private static string Count(IEnumerable<string> media)
    {
        var l = media.GroupBy(x => x == "RF" ? "RF" : "APRS-IS").OrderBy(g => g.Key == "RF" ? 0 : 1).Select(g => g.Key + " " + g.Count()).ToList();
        return l.Count == 0 ? "ninguno" : string.Join(" · ", l);
    }

    /// <summary>Criterio ESTRICTO (por defecto): un envio cuenta como medio de transmision solo si esta confirmado, o si se entrego por APRS-IS (que nunca acredita radio). Un intento por RF sin confirmar no acredita un contacto por RF.
    /// <paramref name="legacy"/> reproduce el criterio anterior (todo mensaje enviado cuenta) y solo se usa para QSO ya publicados en QRZ, que se conservan tal como se registraron.</summary>
    public static ExchangeInfo Analyze(IReadOnlyList<QsoMessage> msgs, IReadOnlyList<QsoEvidence>? evidence, bool legacy = false)
    {
        evidence ??= Array.Empty<QsoEvidence>();
        var outs = msgs.Where(m => !m.Inbound).ToList(); var stages = outs.ToDictionary(m => m, m => StageOf(m, evidence));
        string attempts = Count(outs.Select(m => m.Medium)), delivered = Count(outs.Where(m => stages[m] != OutStage.Attempt).Select(m => m.Medium)), confirmed = Count(outs.Where(m => stages[m] == OutStage.Confirmed).Select(m => m.Medium));
        var counted = legacy ? outs : outs.Where(m => stages[m] == OutStage.Confirmed || m.Medium != "RF" && stages[m] == OutStage.Delivered).ToList();
        var info = AnalyzeCore(msgs, evidence, counted, outs.Count > 0 && !legacy && outs.Any(m => m.Medium == "RF" && !counted.Contains(m)));
        return info with { Attempts = attempts, Delivered = delivered, Confirmed = confirmed, Legacy = legacy };
    }

    private static ExchangeInfo AnalyzeCore(IReadOnlyList<QsoMessage> msgs, IReadOnlyList<QsoEvidence> evidence, List<QsoMessage> counted, bool unconfirmedRf)
    {
        string rx = Join(msgs.Where(m => m.Inbound).Select(m => m.Medium)), tx = Join(counted.Select(m => m.Medium));
        string ack = Join(evidence.Where(e => (e.Kind == QsoEvidence.Ack || e.Kind == QsoEvidence.Rej) && e.Inbound).Select(e => e.Medium));
        var inf = new List<string>(); ExchangeClass c; string why;
        if (rx.Length == 0 || tx.Length == 0)
        {
            c = ExchangeClass.Indeterminate; why = unconfirmedRf && tx.Length == 0 ? "El envío por RF es solo un intento sin confirmar (sin ACK ni REJ de la otra estación): no acredita por sí solo un contacto por RF." : rx.Length == 0 && tx.Length == 0 ? "No hay mensajes con medio conocido." : rx.Length == 0 ? "No hay mensajes recibidos con medio conocido: no se puede clasificar el intercambio." : "No hay mensajes enviados por esta estación en la evidencia: no se puede clasificar el intercambio.";
        }
        else
        {
            bool onlyRf = rx == "RF" && tx == "RF", onlyIs = rx == "APRS-IS" && tx == "APRS-IS";
            c = onlyRf ? ExchangeClass.Rf : onlyIs ? ExchangeClass.Internet : ExchangeClass.Mixed;
            why = c == ExchangeClass.Rf ? "Recibimos y respondimos por RF." : c == ExchangeClass.Internet ? "Recibimos y respondimos solo por APRS-IS (Internet)." : "Los medios locales de recepción y transmisión no son los mismos (o hubo más de uno).";
        }
        if (unconfirmedRf) inf.Add("Hay envíos por RF sin confirmar (intento o entrega local sin ACK/REJ): no cuentan como medio de transmisión del intercambio.");
        if (ack.Contains("APRS-IS") && !ack.Contains("RF")) inf.Add("Un ACK recibido por APRS-IS prueba que la otra estación recibió el mensaje, no que el recorrido fuera por RF.");
        if (ack.Length > 0 && tx.Length > 0 && ack != tx) inf.Add("Respondimos por " + tx + " y el ACK llegó por " + ack + ": el ACK demuestra que la otra estación recibió el mensaje, no por qué medio.");
        if (c == ExchangeClass.Rf) inf.Add("Ambos medios locales fueron RF; no se demuestra por sí mismo que la otra estación operara por RF.");
        if (c == ExchangeClass.Internet) inf.Add("Todo se observó por APRS-IS: no hay frecuencia ni banda observadas, ni prueba de ninguna comunicación por radio.");
        var times = msgs.Select(m => m.AtMs).Concat(evidence.Select(e => e.AtMs)).Where(t => t > 0).ToList();
        return new ExchangeInfo(c, rx, tx, ack, why, times.Count > 0 ? times.Min() : 0, times.Count > 0 ? times.Max() : 0, inf);
    }
}

/// <summary>De donde sale la frecuencia del QSO. «Configurada» NO es «medida»: ningun componente mide frecuencia, solo existe la del equipo en el perfil.</summary>
public enum FreqSource { None, Declared, Profile, Default, Manual }

/// <summary>Autorizacion de UNA subida a QRZ concreta, emitida tras la confirmacion explicita del operador. Es especifica de un QSO y de su contenido (huella), caduca y se consume al usarse.</summary>
public sealed class UploadConsent
{
    public const int MaxAgeSeconds = 300;
    public long QsoId { get; }
    public string Digest { get; }
    public bool FreqConfirmed { get; }
    /// <summary>El operador reconocio que el contacto no tiene un par completo por radio y que en QRZ puede verse como un contacto normal.</summary>
    public bool InternetAcknowledged { get; }
    public DateTime IssuedUtc { get; }
    public Guid Token { get; } = Guid.NewGuid();
    internal UploadConsent(long id, string digest, bool freqConfirmed, DateTime now, bool internetAcknowledged = false) { QsoId = id; Digest = digest; FreqConfirmed = freqConfirmed; IssuedUtc = now; InternetAcknowledged = internetAcknowledged; }

    /// <summary>Huella de lo que el operador vio y confirmo: si algo cambia despues, la autorizacion deja de valer.</summary>
    public static string DigestOf(Qso q)
    {
        var s = string.Join("|", q.Id, q.StationBase, q.PeerBase, q.StartMs, q.Band, q.FreqMhz?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "", q.Mode, (int)q.State, string.Join(",", q.Messages.Select(m => m.MessageId).OrderBy(x => x, StringComparer.Ordinal)));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s)));
    }
}
