// Libro de guardia en la ventana principal: «Registrar QSO» desde Mensajes, la pagina «Libro de guardia», exportacion ADIF y subida a QRZ. El servicio (LogbookService) guarda SIEMPRE primero en libro.db (junto a la base
// operativa) y solo despues habla con QRZ por HTTPS; la API Key sale del almacen DPAPI existente en cada llamada y no se escribe en ningun registro.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AprsStation.Core.Logbook;
using AprsStation.Core.Model;
using AprsStation.Core.Storage;
using AprsStation.Runtime;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        private readonly LogbookView _lb = new LogbookView();
        private LogbookService _lbSvc; private string _lbPath = "", _lbEp = ""; private QrzHttpTransport _lbHttp; private DpapiSecretStore _lbSecrets;
        /// <summary>Solo las autopruebas: recibe la ficha en vez de abrirla de forma modal (true = la gestiona quien llama).</summary>
        internal Func<Form, bool> FormHost;
        internal MessagesView MsgsView { get { return _msgs; } }
        internal LogbookView LogbookPage { get { return _lb; } }

        private void InitLogbook()
        {
            _lb.Service = Logbook; _lb.OpenQso = q => ShowQso(q, null, null); _lb.VerifyQso = q => { var _ = VerifyQsoAsync(q); };
            _lb.ExportAdif = ExportAdifDialog; _lb.ConfigureQrz = ConfigureQrz; _lb.UploadPending = () => { var _ = UploadPendingAsync(); }; _lb.CheckConfirmations = () => { var _ = CheckConfirmationsAsync(); };
            _msgs.RegisterQso = RegisterQsoFromMessage;
            _msgs.RegisteredQso = r => { var s = Logbook(); if (s == null) return 0; var m = s.Store.QsoOfMessages(new[] { r.Id }); return m.TryGetValue(r.Id, out var id) ? id : 0; };
            _content.Controls.Add(_lb.Panel);
        }

        private void LogLine(string text)
        {
            try
            {
                var dir = Paths().LogsDir; Directory.CreateDirectory(dir); var f = Path.Combine(dir, "libro.log");
                try { if (File.Exists(f) && new FileInfo(f).Length > 1_000_000) File.Move(f, f + ".1", true); } catch (IOException) { }
                File.AppendAllText(f, DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") + " " + text + Environment.NewLine, new UTF8Encoding(false));
            }
            catch (Exception) { }
        }

        /// <summary>Servicio del libro (abre libro.db y crea el cliente de QRZ una sola vez por base). null si no se pudo abrir (se avisa en Alertas).</summary>
        internal LogbookService Logbook()
        {
            string path = LogbookStore.PathFor(DbPath());
            // Autopruebas: sin la direccion simulada explicita, QRZ apunta a un puerto local cerrado (nunca al servicio real).
            Uri ep = (_args.SelfTestDir != null || AprsStation.Core.Safety.Isolation.Active) && Environment.GetEnvironmentVariable(QrzEndpoint.TestUrlEnvVar) == null ? new Uri("http://127.0.0.1:9/") : QrzEndpoint.Resolve();
            if (_lbSvc != null && _lbPath == path && _lbEp == ep.ToString()) return _lbSvc;
            DisposeLogbook();
            try
            {
                var store = new LogbookStore(path); _lbSecrets = new DpapiSecretStore(Paths()); _lbHttp = new QrzHttpTransport(ep, AprsStation.Core.AppVersion.Full);
                var client = new QrzClient(_lbHttp, () => { try { return _lbSecrets.Get(QrzConfigForm.SecretName); } catch (SecretException) { return null; } });
                _lbSvc = new LogbookService(store, client, AprsStation.Core.AppVersion.Full) { Log = LogLine }; _lbPath = path; _lbEp = ep.ToString();
                if (store.RecoveredUploads > 0) AddAlert("warn", store.RecoveredUploads + " QSO quedaron a medias en un envío a QRZ: están guardados y marcados «subida incierta»; verifíquelos en el Libro de guardia.");
            }
            catch (Exception e) { AddAlert("error", "No se pudo abrir el libro de guardia: " + e.Message); _lbSvc = null; }
            return _lbSvc;
        }

        private void DisposeLogbook()
        {
            try { _lbSvc?.Store.Dispose(); } catch (Exception) { }
            try { _lbHttp?.Dispose(); } catch (Exception) { }
            _lbSvc = null; _lbHttp = null; _lbSecrets = null; _lbPath = "";
        }

        // ------------------------------------------------------------------ perfil propio
        private (Profile Prof, string Full) LogProfile()
        {
            string id = _rt.Running ? _rt.Snapshot().ProfileId : (_profiles.SelectedItem as string ?? ""); Profile p = null;
            if (!string.IsNullOrEmpty(id)) { try { var l = new ProfileStore(Paths()).Load(id); p = l.IsUsable ? l.Profile : null; } catch (Exception) { p = null; } }
            return (p, p != null ? p.Station.FullCallsign : (_msgs.Own ?? ""));
        }

        // ------------------------------------------------------------------ registrar desde Mensajes
        private const long RelatedWindowMs = 12L * 3600 * 1000;

        /// <summary>Otros mensajes con el mismo corresponsal (indicativo base) a menos de 12 h del QSO: los de la bandeja y los del historial de SQLite (HistoryReader.Messages), sin repetir.</summary>
        private List<MsgRow> RelatedRows(string peerFull, long centerMs, string own, ISet<string> exclude)
        {
            var map = new Dictionary<string, MsgRow>();
            try { foreach (var r in HistoryReader.Messages(DbPath(), 2000) ?? new List<MessageRow>()) map[r.Id] = MsgRow.From(r); } catch (Exception) { }
            foreach (var r in _msgs.Rows) map[r.Id] = r;
            // MISMO indicativo completo (SSID incluido) y MISMA identidad local: compartir el indicativo base no basta para asociar mensajes a un QSO. Los historicos sin identidad local no se asocian.
            return map.Values.Where(r => !exclude.Contains(r.Id) && string.Equals(LogCall.Normalize(r.Peer), peerFull, StringComparison.OrdinalIgnoreCase) && string.Equals(r.Own, own, StringComparison.OrdinalIgnoreCase) && Math.Abs(r.CreatedMs - centerMs) <= RelatedWindowMs).OrderBy(r => r.CreatedMs).ToList();
        }

        /// <summary>ACK/REJ (recibidos de la estacion, con su medio) y reintentos de los mensajes que enviamos: evidencia del protocolo hallada en el Registro. No se duplican en la conversacion.</summary>
        internal List<QsoEvidence> EvidenceFor(IEnumerable<MsgRow> rows, string own)
        {
            var l = new List<QsoEvidence>(); string db = DbPath();
            // ACK PROPIOS: los que esta estacion emitio por mensajes recibidos (por APRS-IS o por RF); la aplicacion no emite REJ.
            foreach (var r in rows.Where(r => r.Inbound && !string.IsNullOrEmpty(r.MsgNo) && !string.IsNullOrEmpty(db)))
                foreach (var a in AprsStation.Runtime.RegistryReader.OwnAcks(db, LogCall.Normalize(r.Peer), r.MsgNo, r.CreatedMs - 60000, r.CreatedMs + 6L * 3600 * 1000))
                    l.Add(new QsoEvidence(QsoEvidence.Ack, "OUT", LogCall.Normalize(r.Peer), a.Medium, a.AtMs, r.MsgNo, "ACK propio del mensaje " + r.MsgNo + " (" + a.State + ")"));
            foreach (var r in rows.Where(r => !r.Inbound))
            {
                string peer = LogCall.Normalize(r.Peer);
                if (r.Attempts > 1) l.Add(new QsoEvidence(QsoEvidence.Retry, "OUT", peer, r.Transport == "RF" ? "RF" : "IS", r.UpdatedMs, r.Id, r.Attempts + " intentos de envío"));
                if (string.IsNullOrEmpty(r.MsgNo) || string.IsNullOrEmpty(db)) continue;
                foreach (var a in AprsStation.Runtime.RegistryReader.Acks(db, peer, own, r.MsgNo, r.CreatedMs, r.CreatedMs + 24L * 3600 * 1000))
                    l.Add(new QsoEvidence(a.Kind == "ack" ? QsoEvidence.Ack : QsoEvidence.Rej, "IN", peer, a.Medium, a.AtMs, r.MsgNo, (a.Kind == "ack" ? "ACK" : "REJ") + " del mensaje " + r.MsgNo + " (" + (r.Text.Length > 30 ? r.Text.Substring(0, 30) + "…" : r.Text) + ")"));
            }
            return l;
        }

        private void RegisterQsoFromMessage(MsgRow row)
        {
            var svc = Logbook(); if (svc == null) { if (_args.SelfTestDir == null) MessageBox.Show(this, "No se pudo abrir el libro de guardia (ver Alertas).", "Libro de guardia", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            var lp = LogProfile(); string own = lp.Full; double? mhz = lp.Prof != null && lp.Prof.Radio.FrequencyMhz > 0 ? lp.Prof.Radio.FrequencyMhz : (double?)null;
            var sel = QsoMap.From(row, own); var owner = svc.Store.QsoOfMessages(new[] { sel.MessageId });
            if (owner.TryGetValue(sel.MessageId, out long qid))
            {
                var ex = svc.Store.Get(qid); if (ex != null) { ShowQso(ex, "Este mensaje ya estaba registrado en el QSO #" + ex.Id + ": se abrió el existente y no se creó otro.", new[] { sel.MessageId }); return; }
            }
            // el intercambio completo: los demas mensajes del MISMO indicativo completo y la MISMA identidad local, y los ACK/REJ de lo que se envio (evidencia que se propone; el operador la revisa)
            var rel = RelatedRows(sel.Peer, row.CreatedMs, own, new HashSet<string> { sel.MessageId }).Where(r => Math.Abs(r.CreatedMs - row.CreatedMs) <= 30L * 60 * 1000).ToList(); var rows = new List<MsgRow> { row }; rows.AddRange(rel);
            var msgs = rows.Select(r => QsoMap.From(r, own)).ToList();
            ShowQso(LogbookService.Draft(msgs, own, mhz, EvidenceFor(rows, own)), null, null);
        }

        /// <summary>Abre la ficha. Los candidatos son los demas mensajes del mismo corresponsal; los que ya pertenecen a otro QSO se ven bloqueados.</summary>
        private void ShowQso(Qso q, string notice, IEnumerable<string> preselect)
        {
            var svc = Logbook(); if (svc == null) return;
            var lp = LogProfile(); string own = lp.Full;
            var have = new HashSet<string>(q.Messages.Select(m => m.MessageId));
            var candRows = RelatedRows(q.PeerFull, q.StartMs, own, have); var cands = candRows.Select(r => QsoMap.From(r, own)).ToList();
            var owner = svc.Store.QsoOfMessages(cands.Select(c => c.MessageId).Concat(have));
            var ev = EvidenceFor(candRows.Concat(_msgs.Rows.Where(r => have.Contains(r.Id))), own);
            var form = new QsoForm(svc, q, cands, owner, notice, preselect, ev); form.Changed += () => _lb.Reload();
            LastQsoForm = form;
            if (FormHost != null && FormHost(form)) return;
            form.ShowDialog(this); form.Dispose(); _lb.Reload();
        }
        internal QsoForm LastQsoForm; internal QrzConfigForm LastQrzForm;

        // ------------------------------------------------------------------ acciones de la pagina
        private void ConfigureQrz()
        {
            var svc = Logbook(); if (svc == null) return;
            if (FormHost != null) { var f = new QrzConfigForm(_lbSecrets, svc, LogCall.Base(LogProfile().Full)); LastQrzForm = f; if (FormHost(f)) return; f.Dispose(); }      // las autopruebas alojan el panel
            ShowConfig(Cfg.Comms);
        }

        private async System.Threading.Tasks.Task VerifyQsoAsync(Qso q)
        {
            var svc = Logbook(); if (svc == null) return; _lb.Say("Consultando a QRZ…", T.Warn);
            var r = await svc.VerifyAsync(q.Id); _lb.Reload(); _lb.Say(r.Message, r.Done ? T.Ok : T.Warn);
        }

        /// <summary>Subir varios QSO: se muestran TODOS los pendientes (con el motivo si alguno no puede publicarse), el operador revisa y marca cuales, y solo los marcados se envian, uno por uno, cada uno con su propia autorizacion.</summary>
        internal async System.Threading.Tasks.Task UploadPendingAsync()
        {
            var svc = Logbook(); if (svc == null) return;
            if (_uploadingMany) { _lb.Say("Ya hay una subida en curso.", T.Warn); return; }
            var pend = svc.Store.List(new[] { QsoState.Local }).OrderBy(q => q.StartMs).ToList();
            if (pend.Count == 0) { _lb.Say("No hay QSO guardados pendientes de subir.", T.Muted); return; }
            if (!svc.QrzConfigured) { _lb.Say("Configure la API Key de QRZ para subir.", T.Warn); return; }
            QrzConfirmForm.Choice ch; try { ch = QrzConfirmForm.Ask(pend); } catch (Exception) { ch = null; }
            if (ch == null || ch.Items.Count == 0) { _lb.Say("Subida cancelada: no se envió nada a QRZ.", T.Muted); return; }
            _uploadingMany = true; int ok = 0, tried = 0; string last = "";
            try
            {
                foreach (var it in ch.Items)
                {
                    var cur = svc.Store.Get(it.Qso.Id); if (cur == null) continue; tried++;
                    _lb.Say("Subiendo " + tried + " de " + ch.Items.Count + "…", T.Warn);
                    var r = await svc.UploadAsync(cur.Id, svc.IssueConsent(cur, it.FreqOk, it.NetOk));
                    last = r.Message; if (r.State == QsoState.Uploaded) ok++; else if (!r.Done) break;          // la misma causa afectaria a los demas: se detiene en el primer fallo
                }
            }
            finally { _uploadingMany = false; }
            _lb.Reload(); _lb.Say(ok + " de " + ch.Items.Count + " QSO subidos." + (ok < ch.Items.Count ? " " + last : ""), ok == ch.Items.Count ? T.Ok : T.Warn);
        }
        private bool _uploadingMany;

        private async System.Threading.Tasks.Task CheckConfirmationsAsync()
        {
            var svc = Logbook(); if (svc == null) return; _lb.Say("Consultando confirmaciones en QRZ (FETCH)…", T.Warn);
            var r = await svc.CheckConfirmationsAsync(); _lb.Reload(); _lb.Say(r.Message, r.Confirmed > 0 ? T.Ok : T.Muted);
        }

        private void ExportAdifDialog()
        {
            using (var d = new SaveFileDialog { Title = "Exportar libro de guardia (ADIF)", Filter = "ADIF (*.adi)|*.adi", FileName = "libro-de-guardia-" + DateTime.UtcNow.ToString("yyyyMMdd") + ".adi", DefaultExt = "adi" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return; ExportTo(d.FileName);
            }
        }

        /// <summary>Escribe el ADIF de todos los QSO completos. Los incompletos se omiten y se informan. Devuelve el resumen.</summary>
        internal string ExportTo(string path)
        {
            var svc = Logbook(); if (svc == null) return "";
            var text = svc.Export(svc.Store.List(), DateTime.UtcNow, out var skipped);
            try { File.WriteAllText(path, text, new UTF8Encoding(false)); }
            catch (Exception e) { _lb.Say("No se pudo escribir el archivo: " + e.Message, T.Bad); return ""; }
            int n = Adif.Parse(text).Count; string msg = n + " QSO exportados a " + path + "." + (skipped.Count > 0 ? " Omitidos por datos incompletos: " + string.Join("; ", skipped.Select(s => "#" + s.Id + " (" + s.Why + ")")) + "." : "");
            _lb.Say(msg, skipped.Count > 0 ? T.Warn : T.Ok); return msg;
        }
    }
}
