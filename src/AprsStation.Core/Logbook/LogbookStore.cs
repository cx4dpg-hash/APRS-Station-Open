using System.Globalization;
using AprsStation.Core.Storage;

namespace AprsStation.Core.Logbook;

/// <summary>Libro de guardia local (<c>libro.db</c>, junto a la base operativa). Es una base APARTE de <c>station.db</c>: la retencion y la limpieza del historial (<see cref="StationStore.Prune"/>) no la tocan. Un QSO se
/// guarda aqui ANTES de enviarse a QRZ y conserva copia de los mensajes del intercambio como evidencia. Un mensaje pertenece a un solo QSO (clave primaria del identificador del mensaje): registrar de nuevo un mensaje ya
/// asociado devuelve el QSO existente, y la restriccion la impone la propia base, no solo la interfaz.</summary>
public sealed class LogbookStore : IDisposable
{
    public const int SchemaVersion = 1;
    private const string Schema = @"
CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS qso(id INTEGER PRIMARY KEY, station_full TEXT NOT NULL, station_base TEXT NOT NULL, peer_full TEXT NOT NULL, peer_base TEXT NOT NULL, start_ms INTEGER NOT NULL,
  band TEXT NOT NULL, mode TEXT NOT NULL, freq_declared REAL, freq_observed REAL, freq REAL, comment TEXT NOT NULL, notes TEXT NOT NULL, qsl_url TEXT NOT NULL, qsl_declared_text TEXT NOT NULL, qsl_declared_ms INTEGER,
  state INTEGER NOT NULL, qrz_logid TEXT, qrz_detail TEXT NOT NULL, created_ms INTEGER NOT NULL, updated_ms INTEGER NOT NULL, uploaded_ms INTEGER NOT NULL DEFAULT 0, confirmed_ms INTEGER NOT NULL DEFAULT 0);
CREATE INDEX IF NOT EXISTS ix_qso_start ON qso(start_ms);
CREATE INDEX IF NOT EXISTS ix_qso_state ON qso(state, start_ms);
CREATE TABLE IF NOT EXISTS qso_message(message_id TEXT PRIMARY KEY, qso_id INTEGER NOT NULL, direction TEXT NOT NULL, peer TEXT NOT NULL, own TEXT NOT NULL, text TEXT NOT NULL, msgno TEXT, medium TEXT NOT NULL, at_ms INTEGER NOT NULL, detail TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS ix_qso_message_qso ON qso_message(qso_id, at_ms);
CREATE TABLE IF NOT EXISTS qso_evidence(qso_id INTEGER NOT NULL, ev_id TEXT NOT NULL, kind TEXT NOT NULL, direction TEXT NOT NULL, peer TEXT NOT NULL, medium TEXT NOT NULL, at_ms INTEGER NOT NULL, ref TEXT NOT NULL, detail TEXT NOT NULL, PRIMARY KEY(qso_id, ev_id));";
    private const string Cols = "id,station_full,station_base,peer_full,peer_base,start_ms,band,mode,freq_declared,freq_observed,freq,comment,notes,qsl_url,qsl_declared_text,qsl_declared_ms,state,qrz_logid,qrz_detail,created_ms,updated_ms,uploaded_ms,confirmed_ms";

    private readonly SqliteDb _db; private readonly object _lk = new();
    public string Path { get; }
    /// <summary>QSO que estaban «Subiendo» cuando se abrio el libro (la aplicacion se cerro en medio de un envio): pasan a «subida incierta». Ya se verifican contra QRZ antes de reintentar.</summary>
    public int RecoveredUploads { get; }

    public static string PathFor(string stationDbPath) => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(stationDbPath)) ?? ".", "libro.db");

    public LogbookStore(string path)
    {
        Path = path; var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)); if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _db = SqliteDb.Open(path); _db.Script(Schema);
        _db.Execute("INSERT INTO meta(key,value) VALUES('schema_version',?) ON CONFLICT(key) DO UPDATE SET value=excluded.value", SchemaVersion.ToString(CultureInfo.InvariantCulture));
        RecoveredUploads = _db.Execute("UPDATE qso SET state=?, qrz_detail='el envio quedo interrumpido (la aplicacion se cerro): verificar en QRZ antes de reintentar', updated_ms=? WHERE state=?", (long)QsoState.Uncertain, Now(), (long)QsoState.Uploading);
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static double? DN(object? o) => o == null ? null : Convert.ToDouble(o, CultureInfo.InvariantCulture);

    private Qso Map(object?[] r) => new()
    {
        Id = (long)r[0]!, StationFull = (string)r[1]!, StationBase = (string)r[2]!, PeerFull = (string)r[3]!, PeerBase = (string)r[4]!, StartMs = (long)r[5]!, Band = (string)r[6]!, Mode = (string)r[7]!,
        FreqDeclaredMhz = DN(r[8]), FreqObservedMhz = DN(r[9]), FreqMhz = DN(r[10]), Comment = (string)r[11]!, Notes = (string)r[12]!, QslUrl = (string)r[13]!, QslDeclaredText = (string)r[14]!, QslDeclaredMs = r[15] as long?,
        State = (QsoState)(long)r[16]!, QrzLogId = r[17] as string, QrzDetail = (string)r[18]!, CreatedMs = (long)r[19]!, UpdatedMs = (long)r[20]!, UploadedMs = (long)r[21]!, ConfirmedMs = (long)r[22]!,
    };

    private List<QsoMessage> Messages(long qsoId)
        => _db.Query("SELECT message_id,direction,peer,own,text,msgno,medium,at_ms,detail FROM qso_message WHERE qso_id=? ORDER BY at_ms, message_id", qsoId)
              .Select(r => new QsoMessage((string)r[0]!, (string)r[1]!, (string)r[2]!, (string)r[3]!, (string)r[4]!, r[5] as string, (string)r[6]!, (long)r[7]!, (string)r[8]!)).ToList();

    private List<QsoEvidence> Evidence(long qsoId)
        => _db.Query("SELECT kind,direction,peer,medium,at_ms,ref,detail FROM qso_evidence WHERE qso_id=? ORDER BY at_ms, ev_id", qsoId)
              .Select(r => new QsoEvidence((string)r[0]!, (string)r[1]!, (string)r[2]!, (string)r[3]!, (long)r[4]!, (string)r[5]!, (string)r[6]!)).ToList();

    private void SaveEvidence(long qsoId, IEnumerable<QsoEvidence> ev)
    {
        _db.Execute("DELETE FROM qso_evidence WHERE qso_id=?", qsoId);
        foreach (var e in ev.GroupBy(x => x.Id).Select(g => g.First())) _db.Execute("INSERT INTO qso_evidence(qso_id,ev_id,kind,direction,peer,medium,at_ms,ref,detail) VALUES(?,?,?,?,?,?,?,?,?)", qsoId, e.Id, e.Kind, e.Direction, e.Peer, e.Medium, e.AtMs, e.Ref, e.Detail);
    }

    public Qso? Get(long id)
    {
        lock (_lk) { var r = _db.Query("SELECT " + Cols + " FROM qso WHERE id=?", id); if (r.Count == 0) return null; var q = Map(r[0]); q.Messages = Messages(id); q.Evidence = Evidence(id); return q; }
    }

    /// <summary>QSO guardados, del mas reciente al mas antiguo, con sus mensajes. <paramref name="states"/> filtra por estado (null = todos).</summary>
    public List<Qso> List(IReadOnlyCollection<QsoState>? states = null, int limit = 5000)
    {
        lock (_lk)
        {
            var rows = _db.Query("SELECT " + Cols + " FROM qso ORDER BY start_ms DESC, id DESC LIMIT ?", Math.Clamp(limit, 1, 50000)); var l = new List<Qso>();
            foreach (var r in rows) { var q = Map(r); if (states != null && !states.Contains(q.State)) continue; q.Messages = Messages(q.Id); q.Evidence = Evidence(q.Id); l.Add(q); }
            return l;
        }
    }

    public int Count() { lock (_lk) return (int)(_db.ScalarLong("SELECT count(*) FROM qso") ?? 0); }

    /// <summary>Identificadores de QSO a los que ya pertenecen los mensajes dados (id de mensaje → id de QSO).</summary>
    public Dictionary<string, long> QsoOfMessages(IEnumerable<string> messageIds)
    {
        var res = new Dictionary<string, long>();
        lock (_lk) foreach (var id in messageIds.Distinct()) { var r = _db.Query("SELECT qso_id FROM qso_message WHERE message_id=?", id); if (r.Count > 0) res[id] = (long)r[0][0]!; }
        return res;
    }

    private void InsertMessage(long qsoId, QsoMessage m)
        => _db.Execute("INSERT INTO qso_message(message_id,qso_id,direction,peer,own,text,msgno,medium,at_ms,detail) VALUES(?,?,?,?,?,?,?,?,?,?)", m.MessageId, qsoId, m.Direction, m.Peer, m.Own, m.Text, m.MsgNo, m.Medium, m.AtMs, m.Detail);

    /// <summary>Crea el QSO con sus mensajes en UNA transaccion. Si alguno de los mensajes ya esta asociado a un QSO, NO crea nada y devuelve ese QSO (<c>Existed</c> = true): repetir la accion conserva un solo QSO.</summary>
    public (Qso Qso, bool Existed) CreateOrGetExisting(Qso draft)
    {
        if (draft.Messages.Count == 0) throw new ArgumentException("Un QSO necesita al menos un mensaje.", nameof(draft));
        lock (_lk)
        {
            _db.Execute("BEGIN IMMEDIATE");
            try
            {
                foreach (var m in draft.Messages)
                {
                    var r = _db.Query("SELECT qso_id FROM qso_message WHERE message_id=?", m.MessageId);
                    if (r.Count > 0) { _db.Execute("ROLLBACK"); var id = (long)r[0][0]!; var q = Get2(id)!; return (q, true); }
                }
                long now = Now();
                _db.Execute("INSERT INTO qso(station_full,station_base,peer_full,peer_base,start_ms,band,mode,freq_declared,freq_observed,freq,comment,notes,qsl_url,qsl_declared_text,qsl_declared_ms,state,qrz_logid,qrz_detail,created_ms,updated_ms) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)",
                    draft.StationFull, draft.StationBase, draft.PeerFull, draft.PeerBase, draft.StartMs, draft.Band, draft.Mode, draft.FreqDeclaredMhz, draft.FreqObservedMhz, draft.FreqMhz, draft.Comment, draft.Notes, draft.QslUrl, draft.QslDeclaredText, draft.QslDeclaredMs,
                    (long)QsoState.Local, null, "", now, now);
                long qid = _db.ScalarLong("SELECT last_insert_rowid()") ?? throw new InvalidOperationException("No se obtuvo el id del QSO.");
                foreach (var m in draft.Messages) InsertMessage(qid, m);
                SaveEvidence(qid, draft.Evidence);
                _db.Execute("COMMIT");
                return (Get2(qid)!, false);
            }
            catch { try { _db.Execute("ROLLBACK"); } catch (SqliteException) { } throw; }
        }
    }

    private Qso? Get2(long id) { var r = _db.Query("SELECT " + Cols + " FROM qso WHERE id=?", id); if (r.Count == 0) return null; var q = Map(r[0]); q.Messages = Messages(id); q.Evidence = Evidence(id); return q; }

    /// <summary>Guarda los cambios de un QSO PENDIENTE (estado Guardado), incluida la lista de mensajes asociados (se pueden sumar los de un mismo intercambio o quitar alguno, dejando al menos uno). Un mensaje que ya
    /// pertenece a OTRO QSO no se puede sumar. Un QSO enviado, en envio o incierto no se edita: lanza <see cref="InvalidOperationException"/>.</summary>
    public Qso Update(Qso q)
    {
        if (q.Messages.Count == 0) throw new ArgumentException("Un QSO necesita al menos un mensaje.", nameof(q));
        lock (_lk)
        {
            _db.Execute("BEGIN IMMEDIATE");
            try
            {
                var cur = _db.ScalarLong("SELECT state FROM qso WHERE id=?", q.Id); if (cur == null) throw new InvalidOperationException("El QSO ya no existe.");
                if (cur != (long)QsoState.Local) throw new InvalidOperationException("El QSO ya se envio a QRZ o esta en envio: no se edita.");
                var have = Messages(q.Id).Select(m => m.MessageId).ToHashSet();
                foreach (var m in q.Messages)
                {
                    if (have.Contains(m.MessageId)) continue;
                    var r = _db.Query("SELECT qso_id FROM qso_message WHERE message_id=?", m.MessageId);
                    if (r.Count > 0) throw new InvalidOperationException("Un mensaje ya pertenece al QSO #" + (long)r[0][0]! + ".");
                    InsertMessage(q.Id, m);
                }
                var keep = q.Messages.Select(m => m.MessageId).ToHashSet();
                foreach (var id in have) if (!keep.Contains(id)) _db.Execute("DELETE FROM qso_message WHERE message_id=?", id);
                _db.Execute("UPDATE qso SET station_full=?,station_base=?,peer_full=?,peer_base=?,start_ms=?,band=?,mode=?,freq_declared=?,freq_observed=?,freq=?,comment=?,notes=?,qsl_url=?,qsl_declared_text=?,qsl_declared_ms=?,updated_ms=? WHERE id=?",
                    q.StationFull, q.StationBase, q.PeerFull, q.PeerBase, q.StartMs, q.Band, q.Mode, q.FreqDeclaredMhz, q.FreqObservedMhz, q.FreqMhz, q.Comment, q.Notes, q.QslUrl, q.QslDeclaredText, q.QslDeclaredMs, Now(), q.Id);
                SaveEvidence(q.Id, q.Evidence);
                _db.Execute("COMMIT");
                return Get2(q.Id)!;
            }
            catch { try { _db.Execute("ROLLBACK"); } catch (SqliteException) { } throw; }
        }
    }

    /// <summary>Transicion de estado atomica (compara y cambia): solo se aplica si el QSO esta en alguno de los estados <paramref name="from"/>. Devuelve false si otro proceso o una pulsacion doble ya lo movio.</summary>
    public bool TryTransition(long id, QsoState[] from, QsoState to, string? logId, string detail)
    {
        lock (_lk)
        {
            long now = Now(); string inList = string.Join(",", from.Select(s => ((long)s).ToString(CultureInfo.InvariantCulture)));
            long up = to == QsoState.Uploaded ? now : 0, cf = to == QsoState.Confirmed ? now : 0;
            int n = _db.Execute("UPDATE qso SET state=?, qrz_logid=COALESCE(?,qrz_logid), qrz_detail=?, updated_ms=?, uploaded_ms=CASE WHEN ?>0 THEN ? ELSE uploaded_ms END, confirmed_ms=CASE WHEN ?>0 THEN ? ELSE confirmed_ms END WHERE id=? AND state IN (" + inList + ")",
                (long)to, logId, detail, now, up, up, cf, cf, id);
            return n == 1;
        }
    }

    public void Dispose() { lock (_lk) _db.Dispose(); }
}
