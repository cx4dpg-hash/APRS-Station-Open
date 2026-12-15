using System.Globalization;
using System.Text.RegularExpressions;

namespace AprsStation.Core.Logbook;

/// <summary>Estado de un QSO del libro. «Guardado» (<see cref="Local"/>) solo existe en este equipo; «Subiendo» y «Subida incierta» son estados intermedios que impiden una segunda subida a ciegas.</summary>
public enum QsoState { Local = 0, Uploading = 1, Uncertain = 2, Uploaded = 3, Confirmed = 4 }

/// <summary>Un mensaje APRS del intercambio, copiado al libro como EVIDENCIA (la base operativa descarta mensajes con la retencion): indicativos con su SSID completo, texto, hora UTC y el medio por el que se
/// observo ESE mensaje («RF» o «IS»).</summary>
public sealed record QsoMessage(string MessageId, string Direction, string Peer, string Own, string Text, string? MsgNo, string Medium, long AtMs, string Detail = "")
{
    public DateTime AtUtc => DateTimeOffset.FromUnixTimeMilliseconds(AtMs).UtcDateTime;
    public bool Inbound => Direction == "IN";
    public string MediumText => Medium == "RF" ? "RF" : "APRS-IS";
}

/// <summary>QSO del libro de guardia. Los indicativos «Full» son la evidencia APRS (con SSID); los «Base» son los que se exportan y suben, propuestos por <see cref="LogCall.Base"/> y editables.</summary>
public sealed class Qso
{
    public long Id;
    public string StationFull = "", StationBase = "", PeerFull = "", PeerBase = "";
    /// <summary>Instante del QSO (TIME_ON) en UTC, milisegundos Unix.</summary>
    public long StartMs;
    public string Band = "", Mode = "PKT";
    /// <summary>Frecuencia DECLARADA por los corresponsales en el texto de los mensajes, OBSERVADA (la configurada para el equipo cuando el mensaje entro por RF) y la que se usa en el registro (editable).</summary>
    public double? FreqDeclaredMhz, FreqObservedMhz, FreqMhz;
    /// <summary>La frecuencia del QSO es SOLO la predeterminada: ningun mensaje la declara y no hay observacion por RF. Subir a QRZ exige confirmacion explicita; guardar en local, no.</summary>
    public bool FreqIsDefaultOnly => FreqMhz is double f && Math.Abs(f - LogbookService.DefaultMhz) < 0.0000005 && FreqDeclaredMhz == null && FreqObservedMhz == null;
    public string Comment = "", Notes = "", QslUrl = "";
    /// <summary>Hora que declara la QSL (texto tal cual, para revisar) y, si se pudo interpretar como UTC, su instante.</summary>
    public string QslDeclaredText = ""; public long? QslDeclaredMs;
    public QsoState State = QsoState.Local; public string? QrzLogId; public string QrzDetail = "";
    public long CreatedMs, UpdatedMs, UploadedMs, ConfirmedMs;
    public List<QsoMessage> Messages = new();
    /// <summary>Observaciones del protocolo asociadas al intercambio (ACK, REJ, reintentos). Los QSO historicos no las tienen y no se completan retrospectivamente.</summary>
    public List<QsoEvidence> Evidence = new();
    /// <summary>La «observada» historica es en realidad la frecuencia CONFIGURADA en el perfil del equipo; nunca se midio.</summary>
    public double? FreqProfileMhz => FreqObservedMhz;
    /// <summary>Clasificacion del intercambio. Un QSO ya publicado en QRZ conserva el criterio con el que se registro (nunca se reclasifica); se informa aparte que diria el criterio actual.</summary>
    public ExchangeInfo Exchange
    {
        get
        {
            if (!OnQrz) return AprsStation.Core.Logbook.Exchange.Analyze(Messages, Evidence);
            var old = AprsStation.Core.Logbook.Exchange.Analyze(Messages, Evidence, legacy: true); var now = AprsStation.Core.Logbook.Exchange.Analyze(Messages, Evidence);
            if (now.Class == old.Class) return old with { Legacy = false };
            return old with { Inferences = old.Inferences.Concat(new[] { "Ya publicado en QRZ: se conserva la clasificación con que se registró. Con el criterio actual (un envío por RF sin ACK no cuenta) sería «" + now.Label + "»." }).ToList() };
        }
    }
    /// <summary>El QSO se exporta y se publica como «asistido por Internet» (ADIF PROP_MODE=INTERNET): no hay un par completo por radio (recepcion Y transmision por RF) entre los medios que cuentan.
    /// Un QSO ya publicado en QRZ conserva lo que se envio: solo lo lleva si fue solo Internet.</summary>
    public bool InternetAssisted
    {
        get
        {
            var x = Exchange;
            if (x.Class == ExchangeClass.Internet) return true;
            return !OnQrz && x.Class == ExchangeClass.Mixed && !(x.Rx.Contains("RF") && x.Tx.Contains("RF"));
        }
    }
    /// <summary>Se puede publicar, pero NO acredita un contacto por radio (sin par completo): subirlo exige que el operador lo reconozca aparte. No esta comprobado que QRZ muestre o tenga en cuenta PROP_MODE=INTERNET.</summary>
    public bool NeedsInternetAck => !OnQrz && InternetAssisted && QrzBlockReason.Length == 0;
    public FreqSource FreqSourceKind
    {
        get
        {
            if (FreqMhz is not double f) return FreqSource.None;
            static bool Eq(double a, double? b) => b is double x && Math.Abs(a - x) < 0.0000005;
            if (Eq(f, FreqDeclaredMhz)) return FreqSource.Declared;
            if (Eq(f, FreqObservedMhz)) return FreqSource.Profile;
            if (FreqIsDefaultOnly) return FreqSource.Default;
            return FreqSource.Manual;
        }
    }
    public string FreqSourceText => FreqSourceKind switch
    {
        FreqSource.Declared => "declarada en los mensajes",
        FreqSource.Profile => "configurada en el perfil del equipo (no medida)",
        FreqSource.Default => "propuesta predeterminada (sin evidencia)",
        FreqSource.Manual => "indicada por el operador",
        _ => "sin frecuencia",
    };
    /// <summary>Motivo por el que este QSO NO se puede publicar en QRZ aunque se conserve localmente; vacio si puede publicarse (tras confirmacion). QRZ no recibe frecuencias, bandas ni medios inventados.</summary>
    public string QrzBlockReason
    {
        get
        {
            var x = Exchange;
            if (x.Class == ExchangeClass.Indeterminate) return "evidencia insuficiente: " + x.Why;
            if (x.Class == ExchangeClass.Internet) return "el intercambio se observó solo por APRS-IS (Internet): no hay frecuencia ni banda reales para registrarlo como contacto de radio";
            return "";
        }
    }

    public DateTime StartUtc { get => DateTimeOffset.FromUnixTimeMilliseconds(StartMs).UtcDateTime; set => StartMs = new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)).ToUnixTimeMilliseconds(); }
    /// <summary>Se puede editar mientras no se haya enviado a QRZ ni haya un envio en curso o incierto (QRZ no se modifica: el INSERT no reemplaza).</summary>
    public bool Editable => State == QsoState.Local;
    public bool OnQrz => State == QsoState.Uploaded || State == QsoState.Confirmed;
    /// <summary>Medios observados en los mensajes: «RF», «APRS-IS» o «RF + APRS-IS».</summary>
    public string MediaText { get { bool rf = Messages.Any(m => m.Medium == "RF"), ip = Messages.Any(m => m.Medium != "RF"); return rf && ip ? "RF + APRS-IS" : rf ? "RF" : ip ? "APRS-IS" : ""; } }

    public Qso Clone()
    {
        var c = (Qso)MemberwiseClone(); c.Messages = new List<QsoMessage>(Messages); return c;
    }

    /// <summary>Texto de estado para el operador: «Guardado», «Subido a QRZ» o «Confirmado en QRZ»; los intermedios se dicen tal cual.</summary>
    public string StatusText => State switch
    {
        QsoState.Local => "Guardado" + (QrzDetail.Length > 0 ? " · último intento: " + QrzDetail : ""),
        QsoState.Uploading => "Subiendo a QRZ…",
        QsoState.Uncertain => "Guardado · subida incierta (verificar en QRZ)" + (QrzDetail.Length > 0 ? " · " + QrzDetail : ""),
        QsoState.Uploaded => "Subido a QRZ" + (QrzLogId != null ? " · ID " + QrzLogId : ""),
        _ => "Confirmado en QRZ" + (QrzLogId != null ? " · ID " + QrzLogId : ""),
    };

    /// <summary>Datos que faltan para exportar o subir (QRZ exige: indicativo propio y del corresponsal, fecha y hora, banda y modo).</summary>
    public List<string> Missing()
    {
        var l = new List<string>();
        if (StationBase.Length == 0) l.Add("indicativo propio"); if (PeerBase.Length == 0) l.Add("indicativo del corresponsal");
        if (!AdifBand.IsValid(Band)) l.Add("banda");
        if (Mode.Length == 0) l.Add("modo"); if (StartMs <= 0) l.Add("fecha y hora");
        return l;
    }
}

/// <summary>Pistas que se extraen del texto de los mensajes para PROPONER datos: enlace a la QSL, hora que declara la QSL y frecuencia declarada. Son solo propuestas revisables; nada se aplica sin que el operador lo vea.</summary>
public sealed record QslTime(string Raw, int Hour, int Minute, string Zone, DateTime? Date)
{
    /// <summary>Instante UTC si la hora declarada es UTC (zona «UTC»); null si es local o no dice zona (no se adivina). Sin fecha, se toma el dia mas cercano a <paramref name="reference"/>.</summary>
    public DateTime? ToUtc(DateTime reference)
    {
        if (Zone != "UTC") return null;
        var t = new TimeSpan(Hour, Minute, 0);
        if (Date.HasValue) return DateTime.SpecifyKind(Date.Value.Date + t, DateTimeKind.Utc);
        DateTime best = default; double bd = double.MaxValue;
        for (int d = -1; d <= 1; d++) { var c = DateTime.SpecifyKind(reference.Date.AddDays(d) + t, DateTimeKind.Utc); var diff = Math.Abs((c - reference).TotalMinutes); if (diff < bd) { bd = diff; best = c; } }
        return best;
    }
}

public static class QsoHints
{
    private static readonly Regex UrlRx = new(@"https?://[^\s<>""']+", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TimeZRx = new(@"(?<![\d:])(?<h>[01]\d|2[0-3])\s*[:.h]?\s*(?<m>[0-5]\d)(?::[0-5]\d)?\s*(?<z>z|utc|gmt|uyt|hl|local)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TimeColonRx = new(@"(?<![\d:])(?<h>[01]?\d|2[0-3]):(?<m>[0-5]\d)(?![\d:])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex IsoDateRx = new(@"(?<![\d])(?<y>20\d\d)-(?<mo>0[1-9]|1[0-2])-(?<d>0[1-9]|[12]\d|3[01])(?![\d])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex DmyRx = new(@"(?<![\d/])(?<d>0?[1-9]|[12]\d|3[01])/(?<mo>0?[1-9]|1[0-2])(?:/(?<y>20\d\d|\d\d))?(?![\d/])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex FreqRx = new(@"(?:(?:qsy|qrg|freq(?:uencia)?|f)\s*[:=]?\s*(?<f1>\d{1,3}[.,]\d{1,4})|(?<f2>\d{1,3}[.,]\d{1,4})\s*mhz)", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Primer enlace http(s) en un mensaje que habla de QSL (o, si ninguno la menciona, en cualquiera). Se recorta la puntuacion final.</summary>
    public static string QslLink(IEnumerable<string> texts)
    {
        var list = texts.ToList();
        foreach (var pass in new[] { true, false })
            foreach (var t in list)
            {
                if (pass && t.IndexOf("qsl", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var m = UrlRx.Match(t); if (m.Success) return m.Value.TrimEnd('.', ',', ';', ')', ']');
            }
        return "";
    }

    /// <summary>Hora que declara un mensaje con «QSL»: «QSL 2350z», «QSL 23:50 UTC», «QSL 23:50 hl»… Con zona «UTC»/«Z»/«GMT» es UTC; con «hl»/«local»/«UYT» es local; sin zona, desconocida.</summary>
    public static QslTime? QslDeclared(IEnumerable<string> texts)
    {
        foreach (var t in texts)
        {
            if (t.IndexOf("qsl", StringComparison.OrdinalIgnoreCase) < 0) continue;
            int h, mi; string zone, raw;
            var m = TimeZRx.Match(t);
            if (m.Success) { h = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture); mi = int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture); var z = m.Groups["z"].Value.ToLowerInvariant(); zone = z is "z" or "utc" or "gmt" ? "UTC" : "LOCAL"; raw = m.Value.Trim(); }
            else
            {
                m = TimeColonRx.Match(t); if (!m.Success) continue;
                h = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture); mi = int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture); zone = "?"; raw = m.Value;
            }
            DateTime? date = null;
            var di = IsoDateRx.Match(t);
            if (di.Success) date = new DateTime(int.Parse(di.Groups["y"].Value, CultureInfo.InvariantCulture), int.Parse(di.Groups["mo"].Value, CultureInfo.InvariantCulture), int.Parse(di.Groups["d"].Value, CultureInfo.InvariantCulture));
            else
            {
                var dm = DmyRx.Match(t);
                if (dm.Success && dm.Groups["y"].Success)
                {
                    int y = int.Parse(dm.Groups["y"].Value, CultureInfo.InvariantCulture); if (y < 100) y += 2000;
                    try { date = new DateTime(y, int.Parse(dm.Groups["mo"].Value, CultureInfo.InvariantCulture), int.Parse(dm.Groups["d"].Value, CultureInfo.InvariantCulture)); } catch (ArgumentException) { date = null; }
                }
            }
            return new QslTime(raw, h, mi, zone, date);
        }
        return null;
    }

    /// <summary>Frecuencia (MHz) que un mensaje declara explicitamente («QSY 145.570», «QRG: 144.390», «145,570 MHz»). Una cifra suelta no se interpreta como frecuencia. Solo se acepta si cae en una banda de ADIF.</summary>
    public static double? DeclaredFreq(IEnumerable<string> texts)
    {
        foreach (var t in texts)
            foreach (Match m in FreqRx.Matches(t))
            {
                var s = (m.Groups["f1"].Success ? m.Groups["f1"].Value : m.Groups["f2"].Value).Replace(',', '.');
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && AdifBand.FromMhz(f) != null) return f;
            }
        return null;
    }
}
