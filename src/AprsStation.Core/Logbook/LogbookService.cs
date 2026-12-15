using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace AprsStation.Core.Logbook;

/// <summary>Resultado de una subida, verificacion o consulta. <see cref="State"/> es el estado en que QUEDA el QSO; <see cref="Message"/> se puede mostrar tal cual (sin clave).</summary>
/// <param name="NeedsFreqConfirmation">true: no se envio nada porque la frecuencia del QSO es solo la predeterminada y falta la confirmacion explicita del operador (el QSO sigue guardado).</param>
public sealed record UploadResult(QsoState State, bool Done, string Message, bool NeedsFreqConfirmation = false);

/// <summary>Reglas del libro de guardia: propone el QSO a partir de mensajes, lo guarda ANTES de enviarlo y lo sube a QRZ por INSERT (sin REPLACE). Un resultado incierto (corte durante el envio) nunca se reintenta a ciegas: primero
/// se pregunta a QRZ con FETCH si el registro ya esta y se adopta su ID. Los estados se cambian con transiciones atomicas en la base, de modo que una pulsacion doble o un cierre en medio no dupliquen ni pierdan nada.</summary>
public sealed class LogbookService
{
    public const string ProgramVersionFallback = "1.0";
    private readonly QrzClient? _qrz; private readonly string _version; private readonly ConcurrentDictionary<long, byte> _busy = new();
    public LogbookStore Store { get; }
    /// <summary>Registro de operaciones (sin clave, sin ADIF): «STATUS …», «INSERT qso #3 → …».</summary>
    public Action<string> Log { get; set; } = _ => { };

    public LogbookService(LogbookStore store, QrzClient? qrz, string version = ProgramVersionFallback) { Store = store; _qrz = qrz; _version = version; }

    public bool QrzConfigured => _qrz != null;
    private readonly ConcurrentDictionary<Guid, byte> _usedConsents = new();

    /// <summary>Emite la autorizacion de UNA subida. La emite quien muestra al operador el resumen y recibe su confirmacion explicita; nada mas la crea.</summary>
    public UploadConsent IssueConsent(Qso q, bool freqConfirmed, bool internetAcknowledged = false) => new(q.Id, UploadConsent.DigestOf(q), freqConfirmed, DateTime.UtcNow, internetAcknowledged);

    // ------------------------------------------------------------------ propuesta de QSO (nada se guarda)
    /// <summary>Borrador de QSO a partir de los mensajes del intercambio. Los indicativos con SSID se conservan como evidencia y la base se PROPONE; la hora es la del PRIMER mensaje en UTC; la frecuencia observada solo existe para
    /// mensajes recibidos por RF (la del equipo configurada en el perfil); la declarada sale del texto. Todo es editable: lo que no se puede inferir queda vacio.</summary>
    /// <summary>Frecuencia APRS predeterminada (MHz) que se PROPONE para el QSO cuando no hay una mejor documentada. Nunca se registra como declarada ni como observada.</summary>
    public const double DefaultMhz = 144.390;

    public static Qso Draft(IReadOnlyList<QsoMessage> messages, string ownFull, double? radioMhz, IReadOnlyList<QsoEvidence>? evidence = null)
    {
        if (messages.Count == 0) throw new ArgumentException("Sin mensajes.", nameof(messages));
        var ms = messages.OrderBy(m => m.AtMs).ThenBy(m => m.MessageId, StringComparer.Ordinal).ToList(); var texts = ms.Select(m => m.Text).ToList();
        string own = LogCall.Normalize(ownFull); if (own.Length == 0) own = LogCall.Normalize(ms.Select(m => m.Own).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)));
        string peer = ms.GroupBy(m => LogCall.Normalize(m.Peer)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
        var q = new Qso { StationFull = own, StationBase = LogCall.Base(own), PeerFull = peer, PeerBase = LogCall.Base(peer), StartMs = ms[0].AtMs, Mode = "PKT", Messages = ms.ToList(), Evidence = (evidence ?? Array.Empty<QsoEvidence>()).Where(e => e.Peer == peer || e.Peer.Length == 0).ToList() };
        if (ms.Any(m => m.Medium == "RF") && radioMhz is > 0) q.FreqObservedMhz = radioMhz;
        q.FreqDeclaredMhz = QsoHints.DeclaredFreq(texts);
        // prioridad: la que el mensaje declara > la observada por RF (equipo del perfil) > la PROPUESTA predeterminada (no es una observacion; el operador la confirma o la edita)
        q.FreqMhz = q.FreqDeclaredMhz ?? q.FreqObservedMhz ?? DefaultMhz; q.Band = AdifBand.FromMhz(q.FreqMhz) ?? "";
        q.QslUrl = QsoHints.QslLink(texts);
        var qt = QsoHints.QslDeclared(texts);
        if (qt != null)
        {
            q.QslDeclaredText = qt.Raw + (qt.Zone == "UTC" ? " (UTC)" : qt.Zone == "LOCAL" ? " (hora local)" : " (sin zona)");
            q.QslDeclaredMs = qt.ToUtc(q.StartUtc) is DateTime u ? new DateTimeOffset(u).ToUnixTimeMilliseconds() : null;
        }
        string joined = string.Join(" / ", ms.Select(m => (m.Inbound ? "< " : "> ") + m.Text)); if (joined.Length > 300) joined = joined.Substring(0, 300) + "…";
        q.Notes = "Intercambio de mensajes APRS (" + q.MediaText + "): " + joined;
        return q;
    }

    /// <summary>Puntos que el operador debe REVISAR antes de guardar o subir. Solo informa; no cambia nada.</summary>
    public static List<string> Review(Qso q)
    {
        var l = new List<string>();
        if (q.QslDeclaredText.Length > 0)
        {
            if (q.QslDeclaredMs is long ms)
            {
                long diff = Math.Abs(ms - q.StartMs);
                if (diff >= 60_000) l.Add("La QSL declara " + q.QslDeclaredText + " = " + DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "Z, y el mensaje es de " + q.StartUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "Z: revise la hora.");
            }
            else l.Add("La QSL declara una hora (" + q.QslDeclaredText + ") que no se pudo convertir a UTC: el QSO usa la hora UTC del mensaje (" + q.StartUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "Z). Revise.");
        }
        if (q.FreqDeclaredMhz is double d && q.FreqObservedMhz is double o && Math.Abs(d - o) > 0.0005) l.Add("La frecuencia declarada (" + Adif.Mhz(d) + " MHz) difiere de la configurada en el perfil (" + Adif.Mhz(o) + " MHz): elija la del QSO.");
        var x = q.Exchange;
        if (x.Class == ExchangeClass.Internet) l.Add("Intercambio solo por APRS-IS (Internet): se conserva en este equipo, pero no se publica en QRZ porque no hay frecuencia ni banda reales.");
        else if (x.Class == ExchangeClass.Indeterminate) l.Add("Evidencia insuficiente para clasificar el intercambio (" + x.Why + ") : se conserva en este equipo, pero no se publica en QRZ.");
        else if (x.Class == ExchangeClass.Mixed) l.Add("Intercambio mixto (" + x.Pair + "): describe los medios que observó esta estación, no el recorrido completo.");
        foreach (var s in x.Inferences) l.Add("Inferencia: " + s);
        if (q.FreqSourceKind == FreqSource.Default) l.Add("La frecuencia del QSO (" + Adif.Mhz(DefaultMhz) + " MHz) es la propuesta predeterminada: ningún mensaje la declara y no hay frecuencia configurada para RF. Confírmela o edítela.");
        if (q.FreqSourceKind == FreqSource.Profile) l.Add("La frecuencia es la configurada en el perfil del equipo: no fue medida.");
        var peers = q.Messages.Select(m => LogCall.Normalize(m.Peer)).Distinct().ToList(); if (peers.Count > 1) l.Add("Los mensajes vienen de varios indicativos/SSID del corresponsal: " + string.Join(", ", peers) + ".");
        if (q.PeerBase.Length > 0 && !LogCall.LooksLikeHam(q.PeerBase)) l.Add("«" + q.PeerBase + "» no parece un indicativo de radioaficionado: corrija el indicativo base si hace falta.");
        if (q.StationBase.Length > 0 && !LogCall.LooksLikeHam(q.StationBase)) l.Add("«" + q.StationBase + "» (propio) no parece un indicativo de radioaficionado.");
        return l;
    }

    // ------------------------------------------------------------------ guardar (local)
    /// <summary>Guarda el QSO en el libro local, o devuelve el que ya existe si alguno de los mensajes ya estaba asociado.</summary>
    public (Qso Qso, bool Existed) Register(Qso draft)
    {
        var r = Store.CreateOrGetExisting(draft); Log((r.Existed ? "QSO existente #" : "QSO guardado #") + r.Qso.Id + " (" + r.Qso.Messages.Count + " mensajes)"); return r;
    }

    public Qso Save(Qso q) { var r = Store.Update(q); Log("QSO actualizado #" + r.Id); return r; }

    // ------------------------------------------------------------------ ADIF
    public static string BuildAdif(Qso q, bool forFile)
    {
        var u = q.StartUtc; var sb = new StringBuilder();
        var ex = q.Exchange;
        // Solo en el archivo y sin publicar: sin par por radio confirmado, la frecuencia PREDETERMINADA (sin ninguna evidencia) no se exporta como si fuera la del contacto.
        bool unproven = forFile && !q.OnQrz && (ex.Class == ExchangeClass.Internet || ex.Class == ExchangeClass.Indeterminate) && q.FreqIsDefaultOnly;
        sb.Append(Adif.Field("STATION_CALLSIGN", q.StationBase)).Append(Adif.Field("CALL", q.PeerBase)).Append(Adif.Field("QSO_DATE", Adif.Date(u))).Append(Adif.Field("TIME_ON", Adif.Time(u)))
          .Append(Adif.Field("BAND", q.Band)).Append(q.FreqMhz is double f && !unproven ? Adif.Field("FREQ", Adif.Mhz(f)) : "").Append(Adif.Field("MODE", q.Mode.Length > 0 ? q.Mode : "PKT")).Append(Adif.Field("COMMENT", q.Comment));
        string notes = q.Notes + (q.QslUrl.Length > 0 ? (q.Notes.Length > 0 ? " | " : "") + "QSL: " + q.QslUrl : ""); sb.Append(Adif.Field("NOTES", notes));
        if (q.InternetAssisted) sb.Append(Adif.Field("PROP_MODE", "INTERNET"));        // el archivo y la subida a QRZ dicen lo mismo
        if (forFile)
        {
            if (!q.OnQrz && ex.Class == ExchangeClass.Indeterminate) sb.Append(Adif.Field("QSO_COMPLETE", "?"));        // ADIF: no consta que el intercambio se completara
            if (unproven) sb.Append(Adif.Field("APP_APRSSTATION_FREQ_PROPOSED", Adif.Mhz(q.FreqMhz!.Value)));
            if (!q.OnQrz && q.QrzBlockReason.Length > 0) sb.Append(Adif.Field("APP_APRSSTATION_QRZ_BLOCK", q.QrzBlockReason));
            if (q.OnQrz) { var now = Exchange.Analyze(q.Messages, q.Evidence); if (now.Class != ex.Class) sb.Append(Adif.Field("APP_APRSSTATION_CLASS_CURRENT", now.Label)); }
            sb.Append(Adif.Field("APP_APRSSTATION_TX_ATTEMPTS", ex.Attempts)).Append(Adif.Field("APP_APRSSTATION_TX_DELIVERED", ex.Delivered)).Append(Adif.Field("APP_APRSSTATION_TX_CONFIRMED", ex.Confirmed));
            sb.Append(Adif.Field("APP_APRSSTATION_CLASS", ex.Label)).Append(Adif.Field("APP_APRSSTATION_RX_MEDIA", ex.Rx)).Append(Adif.Field("APP_APRSSTATION_TX_MEDIA", ex.Tx)).Append(Adif.Field("APP_APRSSTATION_ACK_MEDIA", ex.AckMedia)).Append(Adif.Field("APP_APRSSTATION_FREQ_SOURCE", q.FreqSourceText));
            sb.Append(Adif.Field("APP_APRSSTATION_STATION_FULL", q.StationFull)).Append(Adif.Field("APP_APRSSTATION_PEER_FULL", q.PeerFull)).Append(Adif.Field("APP_APRSSTATION_MEDIA", q.MediaText))
              .Append(q.FreqDeclaredMhz is double fd ? Adif.Field("APP_APRSSTATION_FREQ_DECLARED", Adif.Mhz(fd)) : "").Append(q.FreqObservedMhz is double fo ? Adif.Field("APP_APRSSTATION_FREQ_OBSERVED", Adif.Mhz(fo)) : "")
              .Append(Adif.Field("APP_APRSSTATION_QSL_URL", q.QslUrl)).Append(Adif.Field("APP_APRSSTATION_QSL_TIME", q.QslDeclaredText)).Append(Adif.Field("APP_APRSSTATION_MESSAGES", q.Messages.Count.ToString(CultureInfo.InvariantCulture)));
            if (q.OnQrz) { sb.Append(Adif.Field("QRZCOM_QSO_UPLOAD_STATUS", "Y")).Append(q.UploadedMs > 0 ? Adif.Field("QRZCOM_QSO_UPLOAD_DATE", Adif.Date(DateTimeOffset.FromUnixTimeMilliseconds(q.UploadedMs).UtcDateTime)) : "").Append(Adif.Field("APP_QRZLOG_LOGID", q.QrzLogId)); }
        }
        return sb.Append("<EOR>\r\n").ToString();
    }

    /// <summary>Archivo ADIF (ADI) con los QSO dados, solo con los completos. Nunca contiene la API Key (no existe en el modelo del QSO). Devuelve el texto y los omitidos por datos incompletos.</summary>
    public string Export(IEnumerable<Qso> qsos, DateTime nowUtc, out List<(long Id, string Why)> skipped)
    {
        skipped = new List<(long, string)>(); var sb = new StringBuilder(Adif.Header(_version, nowUtc));
        foreach (var q in qsos.OrderBy(x => x.StartMs).ThenBy(x => x.Id))
        {
            var miss = q.Missing(); if (miss.Count > 0) { skipped.Add((q.Id, "faltan: " + string.Join(", ", miss))); continue; }
            sb.Append(BuildAdif(q, true));
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ QRZ
    public const string NeedsAckText = "No se subió: este contacto no tiene un par completo por radio y falta que lo reconozca en la confirmación (en QRZ puede verse como un contacto por radio normal). El QSO queda guardado.";
    private static bool SameCall(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>STATUS: libro al que da acceso la clave configurada.</summary>
    public async Task<QrzBook> CheckBookAsync(CancellationToken ct = default)
    {
        if (_qrz == null) return new QrzBook(false, "no hay API Key de QRZ configurada", "", "", "", "", "", "");
        var b = await _qrz.StatusAsync(ct).ConfigureAwait(false); Log("STATUS " + (b.Ok ? "ok · libro de " + b.BookCall : "fallo: " + _qrz.Redact(b.Reason))); return b;
    }

    private static bool LooksEmpty(string reason) => reason.IndexOf("no log", StringComparison.OrdinalIgnoreCase) >= 0 || reason.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0 || reason.IndexOf("no record", StringComparison.OrdinalIgnoreCase) >= 0
        || reason.IndexOf("no qso", StringComparison.OrdinalIgnoreCase) >= 0 || reason.IndexOf("no match", StringComparison.OrdinalIgnoreCase) >= 0 || reason.IndexOf("no entries", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>Busca el QSO en QRZ (FETCH por indicativo, banda y fecha UTC; el resto se compara aqui). Ok=false: no se pudo averiguar (NO se debe reenviar).</summary>
    private async Task<(bool Ok, string Reason, bool Found, string? LogId)> FindOnQrzAsync(Qso q, CancellationToken ct)
    {
        string d = q.StartUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var (reply, recs) = await _qrz!.FetchAsync(new[] { "TYPE:ADIF", "BETWEEN:" + d + "+" + d, "CALL:" + q.PeerBase, "BAND:" + q.Band }, ct).ConfigureAwait(false);
        if (!reply.Ok && !(reply.Outcome == QrzOutcome.Fail && LooksEmpty(reply.Reason))) return (false, reply.Outcome == QrzOutcome.Uncertain ? "no se pudo consultar QRZ (" + reply.Reason + ")" : "QRZ no permitio consultar: " + reply.Reason, false, null);
        var u = q.StartUtc; string date = Adif.Date(u), hhmm = u.ToString("HHmm", CultureInfo.InvariantCulture);
        foreach (var r in recs)
        {
            string Gt(string k) => r.TryGetValue(k, out var v) ? v.Trim() : "";
            if (!SameCall(Gt("call"), q.PeerBase) || Gt("qso_date") != date) continue;
            string t = Gt("time_on"); if (t.Length < 4 || t.Substring(0, 4) != hhmm) continue;
            string m = Gt("mode"); if (m.Length > 0 && !SameCall(m, q.Mode)) continue;
            string id = Gt("app_qrzlog_logid"); if (id.Length == 0 && recs.Count == 1) id = reply.Get("LOGIDS").Split(',')[0].Trim();
            return (true, "", true, id.Length > 0 ? id : null);
        }
        return (true, "", false, null);
    }

    private async Task<UploadResult> Guard(long id, Func<Task<UploadResult>> body)
    {
        if (!_busy.TryAdd(id, 0)) return new UploadResult(Store.Get(id)?.State ?? QsoState.Local, false, "Ya hay una operacion de QRZ en curso para este QSO.");
        try { return await body().ConfigureAwait(false); } finally { _busy.TryRemove(id, out _); }
    }

    /// <summary>Verifica contra QRZ un QSO «Subida incierta»: si esta, adopta su ID (queda «Subido a QRZ»); si no esta, vuelve a «Guardado» y se puede reenviar. Si no se puede consultar, no cambia nada.</summary>
    public Task<UploadResult> VerifyAsync(long id, CancellationToken ct = default) => Guard(id, async () =>
    {
        var q = Store.Get(id); if (q == null) return new UploadResult(QsoState.Local, false, "El QSO ya no existe.");
        if (_qrz == null) return new UploadResult(q.State, false, "Configure la API Key de QRZ.");
        if (q.State != QsoState.Uncertain && q.State != QsoState.Local) return new UploadResult(q.State, false, "Este QSO no necesita verificacion: " + q.StatusText);
        var book = await CheckBookAsync(ct).ConfigureAwait(false);
        if (!book.Ok) return new UploadResult(q.State, false, "No se pudo verificar el libro de QRZ: " + book.Reason);
        var f = await FindOnQrzAsync(q, ct).ConfigureAwait(false);
        if (!f.Ok) return new UploadResult(q.State, false, f.Reason);
        if (f.Found)
        {
            Store.TryTransition(id, new[] { QsoState.Uncertain, QsoState.Local }, QsoState.Uploaded, f.LogId, ""); Log("FETCH qso #" + id + " → ya estaba en QRZ (ID " + (f.LogId ?? "?") + ")");
            return new UploadResult(QsoState.Uploaded, true, "El QSO ya estaba en QRZ" + (f.LogId != null ? " (ID " + f.LogId + ")" : "") + ": no se reenvio.");
        }
        if (q.State == QsoState.Uncertain) Store.TryTransition(id, new[] { QsoState.Uncertain }, QsoState.Local, null, "se verifico en QRZ: no estaba; se puede reenviar");
        Log("FETCH qso #" + id + " → no esta en QRZ");
        return new UploadResult(QsoState.Local, true, "El QSO no esta en QRZ: queda «Guardado» y se puede subir.");
    });

    /// <summary>Texto para pedir al operador que confirme una frecuencia que es solo la predeterminada.</summary>
    public static string FreqConfirmText(Qso q)
        => "El QSO con " + q.PeerBase + " (" + q.StartUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "Z, " + (q.MediaText.Length > 0 ? q.MediaText : "sin medio") + ") usa " + Adif.Mhz(DefaultMhz) + " MHz, la frecuencia PREDETERMINADA: ningun mensaje la declara"
         + (q.Messages.Any(m => m.Medium == "RF") ? " y el perfil no tiene frecuencia de equipo para comprobarla por RF." : " y no se observo por RF (APRS-IS no mide frecuencia).")
         + "\n\n¿Confirma que " + Adif.Mhz(DefaultMhz) + " MHz es la frecuencia real del QSO para subirlo a QRZ? Puede cancelar y editarla; el QSO queda guardado en este equipo.";

    /// <summary>«Guardar y subir»: STATUS (libro de destino) → [si era incierto, FETCH] → INSERT sin REPLACE → guardar el ID. El registro local no se toca nunca; solo cambia su estado.</summary>
    /// <param name="freqConfirmed">El operador confirmo explicitamente la frecuencia predeterminada. Sin ella, un QSO cuya frecuencia es SOLO la predeterminada (sin declarada ni observada) no se envia.</param>
    public Task<UploadResult> UploadAsync(long id, UploadConsent? consent, CancellationToken ct = default) => Guard(id, async () =>
    {
        var q = Store.Get(id); if (q == null) return new UploadResult(QsoState.Local, false, "El QSO ya no existe.");
        bool freqConfirmed = consent?.FreqConfirmed ?? false;
        if (consent == null || consent.QsoId != id) return new UploadResult(q.State, false, "No se subió: falta la confirmación explícita del operador para este QSO. Queda guardado.");
        if ((DateTime.UtcNow - consent.IssuedUtc).TotalSeconds > UploadConsent.MaxAgeSeconds) return new UploadResult(q.State, false, "No se subió: la confirmación caducó. Vuelva a revisar y confirmar. Queda guardado.");
        if (consent.Digest != UploadConsent.DigestOf(q)) return new UploadResult(q.State, false, "No se subió: el QSO cambió después de la confirmación. Revíselo y confirme de nuevo. Queda guardado.");
        if (!_usedConsents.TryAdd(consent.Token, 0)) return new UploadResult(q.State, false, "No se subió: esta confirmación ya se usó (no se reenvía a ciegas). Queda guardado.");
        var block = q.QrzBlockReason; if (block.Length > 0 && q.State == QsoState.Local) return new UploadResult(q.State, false, "No se subió a QRZ: " + block + ". El QSO se conserva en este equipo.");
        if (q.State == QsoState.Uploaded || q.State == QsoState.Confirmed) return new UploadResult(q.State, false, "El QSO ya esta en QRZ (" + q.StatusText + "): no se vuelve a enviar.");
        if (q.State == QsoState.Uploading) return new UploadResult(q.State, false, "El envio de este QSO sigue en curso.");
        if (q.NeedsInternetAck && !consent.InternetAcknowledged && q.State == QsoState.Local) return new UploadResult(q.State, false, NeedsAckText);
        var miss = q.Missing(); if (miss.Count > 0) return new UploadResult(q.State, false, "Faltan datos para QRZ: " + string.Join(", ", miss) + ". El QSO queda guardado.");
        if (_qrz == null) return new UploadResult(q.State, false, "Configure la API Key de QRZ para subir. El QSO queda guardado.");
        if (q.FreqIsDefaultOnly && !freqConfirmed && q.State == QsoState.Local) return new UploadResult(q.State, false, "No se subio: falta confirmar la frecuencia " + Adif.Mhz(DefaultMhz) + " MHz (es la predeterminada, ningun mensaje la declara ni se observo por RF). El QSO queda guardado.", true);
        var book = await CheckBookAsync(ct).ConfigureAwait(false);
        if (!book.Ok) { if (q.State == QsoState.Local) Store.TryTransition(id, new[] { QsoState.Local }, QsoState.Local, null, book.Reason); return new UploadResult(q.State, false, "No se subio: " + book.Reason + ". El QSO queda guardado."); }          // el motivo queda en el QSO para distinguir autenticacion de comunicacion
        if (book.BookCall.Length == 0) return new UploadResult(q.State, false, "No se subio: QRZ no informo a que indicativo pertenece el libro; no se puede comprobar que sea el correcto. El QSO queda guardado.");
        if (!SameCall(book.BookCall, q.StationBase)) return new UploadResult(q.State, false, "No se subio: el libro de QRZ es de " + book.BookCall + " y el QSO es de " + q.StationBase + ". Corrija el indicativo propio o use la API Key de ese libro. El QSO queda guardado.");

        if (q.State == QsoState.Uncertain)
        {
            var f = await FindOnQrzAsync(q, ct).ConfigureAwait(false);
            if (!f.Ok) return new UploadResult(QsoState.Uncertain, false, "No se reenvio: no se pudo verificar si QRZ ya lo tiene (" + f.Reason + "). Reintente la verificacion.");
            if (f.Found) { Store.TryTransition(id, new[] { QsoState.Uncertain }, QsoState.Uploaded, f.LogId, ""); Log("FETCH qso #" + id + " → ya estaba en QRZ (ID " + (f.LogId ?? "?") + ")"); return new UploadResult(QsoState.Uploaded, true, "QRZ ya tenia el QSO" + (f.LogId != null ? " (ID " + f.LogId + ")" : "") + ": no se reenvio."); }
            Store.TryTransition(id, new[] { QsoState.Uncertain }, QsoState.Local, null, "se verifico en QRZ: no estaba");
        }

        // ultima comprobacion antes del INSERT: tambien vale para un envio incierto que se reenvia (los controles de arriba solo miran los «Guardado»)
        if (block.Length > 0) return new UploadResult(QsoState.Local, false, "No se subió a QRZ: " + block + ". El QSO se conserva en este equipo.");
        if (q.FreqIsDefaultOnly && !freqConfirmed) return new UploadResult(QsoState.Local, false, "No se subio: falta confirmar la frecuencia " + Adif.Mhz(DefaultMhz) + " MHz (es la predeterminada, ningun mensaje la declara ni se observo por RF). El QSO queda guardado.", true);
        if (q.InternetAssisted && !consent.InternetAcknowledged) return new UploadResult(QsoState.Local, false, NeedsAckText);

        if (!Store.TryTransition(id, new[] { QsoState.Local }, QsoState.Uploading, null, "enviando a QRZ")) return new UploadResult(Store.Get(id)?.State ?? QsoState.Local, false, "El QSO cambio de estado: actualice la lista.");
        var reply = await _qrz.InsertAsync(BuildAdif(q, false), ct).ConfigureAwait(false);
        Log("INSERT qso #" + id + " → " + reply.Outcome + (reply.Reason.Length > 0 ? " (" + reply.Reason + ")" : ""));
        switch (reply.Outcome)
        {
            case QrzOutcome.Ok:
            {
                string logId = reply.Get("LOGID").Trim(); if (logId.Length == 0) logId = reply.Get("LOGIDS").Split(',')[0].Trim();
                Store.TryTransition(id, new[] { QsoState.Uploading }, QsoState.Uploaded, logId.Length > 0 ? logId : null, "");
                return new UploadResult(QsoState.Uploaded, true, "Subido a QRZ" + (logId.Length > 0 ? " · ID " + logId : " (QRZ no devolvio el ID)") + ".");
            }
            case QrzOutcome.Uncertain:
                Store.TryTransition(id, new[] { QsoState.Uploading }, QsoState.Uncertain, null, reply.Reason);
                return new UploadResult(QsoState.Uncertain, false, "Se perdio la conexion durante el envio (" + reply.Reason + "). El QSO sigue guardado; no se sabe si QRZ lo recibio: use «Verificar en QRZ» antes de reintentar.");
            case QrzOutcome.NotSent:
                Store.TryTransition(id, new[] { QsoState.Uploading }, QsoState.Local, null, reply.Reason);
                return new UploadResult(QsoState.Local, false, "No se envio: " + reply.Reason + ".");
            default:
                bool dup = reply.Reason.IndexOf("duplicate", StringComparison.OrdinalIgnoreCase) >= 0;
                if (reply.Outcome == QrzOutcome.Fail)
                {
                    // La guia de QRZ no documenta el texto del motivo de un duplicado: ante CUALQUIER rechazo se busca el QSO con FETCH (por si ya existe)
                    // en vez de fiarse de una palabra. Si esta, se adopta su ID; nunca se reemplaza.
                    var f = await FindOnQrzAsync(q, ct).ConfigureAwait(false);
                    if (f.Ok && f.Found) { Store.TryTransition(id, new[] { QsoState.Uploading }, QsoState.Uploaded, f.LogId, ""); Log("INSERT qso #" + id + " rechazado pero ya estaba en QRZ (ID " + (f.LogId ?? "?") + ")"); return new UploadResult(QsoState.Uploaded, true, "QRZ ya tenia este QSO" + (f.LogId != null ? " (ID " + f.LogId + ")" : "") + ": no se reemplazo."); }
                    if (dup)
                    {
                        Store.TryTransition(id, new[] { QsoState.Uploading }, QsoState.Uncertain, null, "QRZ informa un duplicado y no se pudo localizar su ID");
                        return new UploadResult(QsoState.Uncertain, false, "QRZ informa que ya existe un QSO igual; no se pudo localizar su ID. Use «Verificar en QRZ».");
                    }
                }
                string why = reply.Outcome == QrzOutcome.Auth ? "QRZ no acepta la API Key" + (reply.Reason.Length > 0 ? " (" + reply.Reason + ")" : "") : "QRZ rechazo el QSO" + (reply.Reason.Length > 0 ? ": " + reply.Reason : "");
                Store.TryTransition(id, new[] { QsoState.Uploading }, QsoState.Local, null, why);
                return new UploadResult(QsoState.Local, false, why + ". El QSO queda guardado.");
        }
    });

    /// <summary>Consulta a QRZ cuales de los QSO ya subidos estan confirmados (FETCH con STATUS:CONFIRMED sobre sus ID) y los pasa a «Confirmado en QRZ». Devuelve cuantos se confirmaron.</summary>
    public async Task<(int Confirmed, int Checked, string Message)> CheckConfirmationsAsync(CancellationToken ct = default)
    {
        if (_qrz == null) return (0, 0, "Configure la API Key de QRZ.");
        var up = Store.List(new[] { QsoState.Uploaded }).Where(q => q.QrzLogId != null).ToList(); if (up.Count == 0) return (0, 0, "No hay QSO subidos pendientes de confirmacion.");
        int confirmed = 0;
        for (int i = 0; i < up.Count; i += 40)
        {
            var chunk = up.Skip(i).Take(40).ToList();
            var (reply, recs) = await _qrz.FetchAsync(new[] { "TYPE:ADIF", "STATUS:CONFIRMED", "LOGIDS:" + string.Join("+", chunk.Select(c => c.QrzLogId)) }, ct).ConfigureAwait(false);
            if (!reply.Ok && !(reply.Outcome == QrzOutcome.Fail && LooksEmpty(reply.Reason))) return (confirmed, up.Count, "No se pudo consultar QRZ: " + reply.Reason);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in recs) if (r.TryGetValue("app_qrzlog_logid", out var v) && v.Trim().Length > 0) ids.Add(v.Trim());
            if (recs.Count == 0) foreach (var s in reply.Get("LOGIDS").Split(',', StringSplitOptions.RemoveEmptyEntries)) ids.Add(s.Trim());
            foreach (var c in chunk) if (ids.Contains(c.QrzLogId!) && Store.TryTransition(c.Id, new[] { QsoState.Uploaded }, QsoState.Confirmed, null, "")) confirmed++;
        }
        Log("FETCH confirmaciones: " + confirmed + " de " + up.Count);
        return (confirmed, up.Count, confirmed == 0 ? "Ninguno de los " + up.Count + " QSO subidos esta confirmado todavia." : confirmed + " QSO confirmados en QRZ.");
    }
}
