// Ficha del QSO del libro de guardia: se abre con «Registrar QSO» (Mensajes) o desde el Libro de guardia. Dos acciones SEPARADAS: «Guardar» escribe solo en el libro local (nunca publica); «Subir a QRZ…» pide una
// confirmacion explicita (QrzConfirmForm) y solo entonces envia. La ficha muestra la clasificacion del intercambio por medios (recepcion, transmision, ACK), las evidencias asociables (mensajes, ACK/REJ, reintentos),
// y la procedencia de la frecuencia (declarada, configurada en el perfil, predeterminada, indicada por el operador). Nada que no se pueda inferir se inventa.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using AprsStation.Core.Logbook;

namespace AprsStation.App
{
    internal static class QsoMap
    {
        /// <summary>Mensaje de la bandeja (en vivo o historico) → evidencia del libro. La hora es la del mensaje en UTC (CreatedMs ya es UTC); el medio es el observado para ESE mensaje.</summary>
        public static QsoMessage From(MsgRow r, string own)
            => new QsoMessage(r.Id, r.Dir, (r.Peer ?? "").ToUpperInvariant(), (own ?? "").ToUpperInvariant(), r.Text ?? "", r.MsgNo, r.Transport == "RF" ? "RF" : "IS", r.CreatedMs, r.State ?? "");
    }

    internal sealed class QsoForm : Form
    {
        private readonly LogbookService _svc; private Qso _q; private IReadOnlyList<QsoMessage> _candidates; private IReadOnlyList<QsoEvidence> _evCands; private readonly Dictionary<string, long> _owner; private readonly HashSet<string> _pre;
        internal readonly TextBox TbOwnFull = Box(true), TbOwnBase = Box(false), TbPeerFull = Box(true), TbPeerBase = Box(false), TbDate = Box(false), TbTime = Box(false), TbFreqDecl = Box(false), TbFreqObs = Box(false), TbFreq = Box(false), TbMode = Box(true), TbMedia = Box(true), TbQsl = Box(false), TbComment = Box(false), TbNotes = Box(false);
        internal readonly ThemedChoice ChBand = new ThemedChoice();
        /// <summary>«BtnSaveUp» es la accion de SUBIR a QRZ (conserva el nombre por las pruebas); «BtnSave» guarda solo en local.</summary>
        internal readonly Button BtnSave = Btn("Guardar", false), BtnSaveUp = Btn("Subir a QRZ…", true), BtnVerify = Btn("Verificar en QRZ", false), BtnClose = Btn("Cerrar", false), BtnUseQsl = Btn("Usar la hora de la QSL", false), BtnOpenQsl = Btn("Abrir enlace", false), BtnCopyQsl = Btn("Copiar enlace", false);
        internal readonly DataGridView GMsgs = Ui.Grid();
        private readonly Banner _status = new Banner { ForeColor = T.Muted }, _review = new Banner { ForeColor = T.Warn }, _notice = new Banner { ForeColor = T.Accent };
        private readonly Label
            _local = new Label { ForeColor = T.Muted, AutoSize = false }, _media = new Label { ForeColor = T.Muted, AutoSize = false }, _qslTime = new Label { ForeColor = T.Muted, AutoSize = false }, _class = new Label { ForeColor = T.Text, Font = T.UiB, AutoSize = false }, _prov = new Label { ForeColor = T.Muted, AutoSize = false }, _upNote = new Label { ForeColor = T.Muted, AutoSize = false };
        private readonly ToolTip _tt = new ToolTip { AutoPopDelay = 20000 };
        private bool _busy, _loading, _bandAuto = true, _dirty; private string _lastAutoBand = "";
        /// <summary>Se dispara cuando el QSO cambio en el libro (para refrescar las listas).</summary>
        public event Action Changed;
        public Qso Current { get { return _q; } }
        public string StatusText { get { return _status.Text; } }
        public string LocalText { get { return _local.Text; } }
        public string ReviewText { get { return _review.Text; } }
        public string NoticeText { get { return _notice.Text; } }
        public string ClassText { get { return _class.Text; } }
        public string ProvenanceText { get { return _prov.Text; } }
        public string MediaDetailText { get { return _media.Text; } }
        public string UpNote { get { return _upNote.Text; } }
        public bool Busy { get { return _busy; } }
        public bool Dirty { get { return _dirty; } }
        public IReadOnlyList<QsoMessage> Candidates { get { return _candidates; } }

        private static TextBox Box(bool ro) { return new TextBox { ReadOnly = ro, BackColor = ro ? T.Panel : T.Head, ForeColor = T.Text, BorderStyle = BorderStyle.FixedSingle, Font = T.Ui, Dock = DockStyle.Fill, Margin = new Padding(3, 3, 3, 3) }; }
        private static Button Btn(string t, bool primary) { var b = new Button { Text = t, FlatStyle = FlatStyle.Flat, BackColor = primary ? T.Accent : T.Head, ForeColor = primary ? T.Bg : T.Text, AutoSize = true, MinimumSize = new Size(T.S(92), T.S(30)), Margin = new Padding(6, 6, 0, 6), UseVisualStyleBackColor = false }; b.FlatAppearance.BorderColor = primary ? T.Accent : T.Line; return b; }
        private Label Lab(string t, string tip = null, bool required = false) { var l = new Label { Text = t + (required ? " *" : ""), ForeColor = required ? T.Text : T.Muted, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 6, 3) }; if (tip != null) _tt.SetToolTip(l, tip); return l; }

        /// <param name="candidates">Otros mensajes del MISMO corresponsal (indicativo completo, SSID incluido) que se pueden sumar al QSO (sin marcar).</param>
        /// <param name="preselect">Identificadores de candidatos que se marcan de entrada (los mensajes elegidos por el usuario que aun no tienen QSO).</param>
        /// <param name="owner">Mensaje → QSO al que ya pertenece (los de otro QSO no se pueden sumar).</param>
        /// <param name="evidence">ACK/REJ y reintentos hallados en el Registro para esos mensajes (evidencia del protocolo; no son mensajes).</param>
        public QsoForm(LogbookService svc, Qso q, IReadOnlyList<QsoMessage> candidates, Dictionary<string, long> owner, string notice, IEnumerable<string> preselect = null, IReadOnlyList<QsoEvidence> evidence = null)
        {
            T.Ensure(); _pre = new HashSet<string>(preselect ?? new string[0]); _svc = svc; _q = q.Clone(); _candidates = candidates ?? new List<QsoMessage>(); _evCands = evidence ?? new List<QsoEvidence>(); _owner = owner ?? new Dictionary<string, long>();
            Text = "Registrar QSO"; BackColor = T.Panel; ForeColor = T.Text; Font = T.Ui; FormBorderStyle = FormBorderStyle.Sizable; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; MinimizeBox = false;
            var wa = Screen.PrimaryScreen.WorkingArea; ClientSize = new Size(Math.Min(T.S(940), wa.Width - T.S(40)), Math.Min(T.S(800), wa.Height - T.S(80))); MinimumSize = new Size(Math.Min(T.S(760), wa.Width), Math.Min(T.S(560), wa.Height));
            ChBand.SetItems(BandItems.ToArray()); ChBand.Dock = DockStyle.Fill; ChBand.Margin = new Padding(3, 3, 3, 3);
            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(T.S(14), T.S(6), T.S(14), T.S(8)), BackColor = T.Panel };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, T.S(190))); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, T.S(190))); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            Action<Control, int> span = (c, n) => { t.Controls.Add(c); t.SetColumnSpan(c, n); };
            Action<string, string> section = (s, tip) => { var l = new Label { Text = s.ToUpperInvariant(), ForeColor = T.Muted, Font = T.SmallB, AutoSize = true, Margin = new Padding(3, 14, 3, 2) }; if (tip != null) _tt.SetToolTip(l, tip); span(l, 4); var ln = new Panel { Height = 1, BackColor = T.Line, Dock = DockStyle.Fill, Margin = new Padding(3, 0, 3, 4) }; span(ln, 4); };
            Action<Label, Control, Label, Control> row = (a, ca, b, cb) => { t.Controls.Add(a); t.Controls.Add(ca); if (b != null) { t.Controls.Add(b); t.Controls.Add(cb); } else t.SetColumnSpan(ca, 3); };
            int wide = T.S(880); foreach (var l in new[] { _notice, _status, _review, _local, _media, _qslTime, _prov, _upNote, _class }) { l.AutoSize = true; l.MaximumSize = new Size(wide, 0); l.Margin = new Padding(3, 2, 3, 2); }
            _status.Font = T.UiB; span(_notice, 4); span(_status, 4); span(_review, 4);
            section("Contacto", "El SSID completo se conserva como evidencia APRS; el indicativo base es el que va al log y a QRZ.");
            row(Lab("Mi indicativo (base)", "Indicativo base propio que se exporta y sube.", true), TbOwnBase, Lab("Mi indicativo APRS", "Indicativo completo con SSID tal como transmitió esta estación."), TbOwnFull);
            row(Lab("Corresponsal (base)", "Indicativo base del corresponsal que se exporta y sube.", true), TbPeerBase, Lab("Corresponsal APRS", "Indicativo completo con SSID tal como lo recibió esta estación."), TbPeerFull);
            section("Fecha y hora (UTC)", "El QSO se registra en UTC. La hora elegida puede diferir del inicio y del fin del intercambio.");
            row(Lab("Fecha UTC (AAAA-MM-DD)", null, true), TbDate, Lab("Hora UTC (HH:MM:SS)", null, true), TbTime);
            span(_local, 4);
            section("Intercambio", "Clasificación de los MEDIOS que observó esta estación. No demuestra el recorrido completo ni que la otra estación operara por RF.");
            span(_class, 4); span(_media, 4);
            section("Frecuencia, banda y modo", "Frecuencia configurada ≠ medida: esta aplicación no mide frecuencia. La declarada sale del texto de los mensajes.");
            row(Lab("Frecuencia del QSO (MHz)", "Frecuencia que se registra. Si no hay evidencia se propone 144.390 MHz y exige confirmación expresa.", true), TbFreq, Lab("Banda", null, true), ChBand);
            span(_prov, 4);
            row(Lab("Declarada en mensajes (MHz)", "Frecuencia que dice el texto de los mensajes (QSY, QRG, MHz)."), TbFreqDecl, Lab("Configurada en perfil (MHz)", "Frecuencia del equipo configurada en el perfil. NO es una medición."), TbFreqObs);
            row(Lab("Modo", null, true), TbMode, Lab("Medios observados", "Medios por los que se observaron los mensajes."), TbMedia);
            section("Evidencias del intercambio", "Marque lo que forma parte de este QSO: mensajes, ACK/REJ y reintentos con su hora y medio. Los ACK/REJ son evidencia del protocolo, no mensajes de la conversación.");
            GMsgs.ReadOnly = false; GMsgs.Height = T.S(230); GMsgs.Dock = DockStyle.None; GMsgs.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top; GMsgs.Width = wide; GMsgs.Margin = new Padding(3, 3, 3, 3);
            BuildGrid(); span(GMsgs, 4);
            section("QSL", null);
            row(Lab("Enlace a la QSL"), TbQsl, null, null);
            var qrow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) }; _qslTime.MaximumSize = new Size(T.S(700), 0); qrow.Controls.Add(_qslTime); qrow.Controls.Add(BtnUseQsl); qrow.Controls.Add(BtnOpenQsl); qrow.Controls.Add(BtnCopyQsl); span(qrow, 4);
            section("Comentario y notas", "Van al ADIF (COMMENT y NOTES).");
            row(Lab("Comentario"), TbComment, null, null); row(Lab("Notas"), TbNotes, null, null);
            var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = T.Panel }; body.Controls.Add(t);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = T.Head, Padding = new Padding(T.S(10), T.S(4), T.S(10), T.S(4)) };
            _upNote.AutoSize = true; _upNote.MaximumSize = new Size(T.S(420), 0); _upNote.Margin = new Padding(8, 12, 8, 0);
            bar.Controls.AddRange(new Control[] { BtnClose, BtnSaveUp, BtnSave, BtnVerify, _upNote });
            Controls.Add(body); Controls.Add(bar); AcceptButton = null; CancelButton = BtnClose;
            BtnClose.Click += (s, e) => Close(); BtnSave.Click += (s, e) => DoSave(); BtnSaveUp.Click += async (s, e) => await DoUploadAsync(); BtnVerify.Click += async (s, e) => await DoVerifyAsync(); BtnUseQsl.Click += (s, e) => UseQslTime(); BtnOpenQsl.Click += (s, e) => LinkSafe.Open(this, TbQsl.Text.Trim()); BtnCopyQsl.Click += (s, e) => LinkSafe.Copy(TbQsl.Text.Trim());
            TbQsl.TextChanged += (s, e) => { bool has = TbQsl.Text.Trim().Length > 0; BtnOpenQsl.Enabled = has; BtnCopyQsl.Enabled = has; };
            foreach (var ftb in new[] { TbFreqDecl, TbFreqObs, TbFreq }) { var tbx = ftb; tbx.Leave += (s, e) => { var v = ParseMhz(tbx.Text, out bool bad); if (bad || !v.HasValue) return; string t2 = Adif.Mhz(v.Value); if (tbx.Text != t2) { bool l0 = _loading; _loading = true; try { tbx.Text = t2; } finally { _loading = l0; } } }; }      // las frecuencias se muestran siempre con tres decimales (144.390)
            TbFreq.TextChanged += (s, e) => { if (_loading) return; ProposeBand(); }; ChBand.SelectedIndexChanged += (s, e) => { if (_loading) return; _bandAuto = (ChBand.SelectedItem as string ?? "") == _lastAutoBand; MarkDirty(); };
            EventHandler refresh = (s, e) => { if (!_loading) RefreshReview(); }; TbDate.TextChanged += refresh; TbTime.TextChanged += refresh;
            foreach (var tb in new[] { TbOwnBase, TbPeerBase, TbDate, TbTime, TbFreqDecl, TbFreqObs, TbFreq, TbQsl, TbComment, TbNotes }) tb.TextChanged += (s, e) => MarkDirty();
            GMsgs.CellValueChanged += (s, e) => { if (!_loading) MarkDirty(); };
            BtnOpenQsl.Enabled = BtnCopyQsl.Enabled = false;
            LoadQso(_q, notice); Shown += (s, e) => ActiveControl = BtnClose;           // el foco inicial no desplaza la ficha: se abre desde arriba
            DarkDialog.Apply(this);
            GMsgs.DefaultCellStyle.WrapMode = DataGridViewTriState.True; GMsgs.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;          // DarkDialog repinta las rejillas: el ajuste de texto se reafirma despues
        }

        private void MarkDirty() { if (_loading || !_q.Editable) return; _dirty = true; ApplyEditable(); }

        // ------------------------------------------------------------------ rejilla de evidencias
        private void BuildGrid()
        {
            var chk = new DataGridViewCheckBoxColumn { HeaderText = "Incluir", Width = T.S(58), SortMode = DataGridViewColumnSortMode.NotSortable, ToolTipText = "Lo marcado forma parte de este QSO" }; GMsgs.Columns.Add(chk);
            Action<string, int> col = (h, w) => GMsgs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, Width = T.S(w), ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
            col("Hora UTC", 138); col("Tipo", 72); col("Medio", 78); col("Sentido", 76); col("Corresponsal", 100); col("Texto o detalle", 260); col("QSO", 60);
            GMsgs.Columns[7].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            // el texto completo (y las URL largas) se ve: las celdas ajustan el texto a varias lineas en vez de recortarlo; clic derecho: abrir o copiar enlaces y el texto
            GMsgs.DefaultCellStyle.WrapMode = DataGridViewTriState.True; GMsgs.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells; GMsgs.Columns[7].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            GMsgs.CellMouseDown += (s, e) => { if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && e.ColumnIndex >= 0) { GMsgs.CurrentCell = GMsgs.Rows[e.RowIndex].Cells[e.ColumnIndex]; var mn = new ContextMenuStrip { BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, ShowImageMargin = false }; LinkSafe.AddMenu(mn, this, RowText(GMsgs.Rows[e.RowIndex])); mn.Show(Cursor.Position); } };
            GMsgs.CellDoubleClick += (s, e) => { if (e.RowIndex < 0) return; var u = RichText.Urls(RowText(GMsgs.Rows[e.RowIndex])); if (u.Count == 1) LinkSafe.Open(this, u[0]); };
            GMsgs.CellContentClick += (s, e) => { if (e.ColumnIndex == 0 && e.RowIndex >= 0) GMsgs.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            GMsgs.CurrentCellDirtyStateChanged += (s, e) => { if (GMsgs.IsCurrentCellDirty) GMsgs.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        }

        /// <summary>Texto completo de una fila de evidencias (mensaje o detalle del protocolo), sin recortes.</summary>
        internal static string RowText(DataGridViewRow r) { return r.Tag is QsoMessage m ? m.Text : r.Tag is QsoEvidence ev ? ev.Detail : ""; }

        private void FillGrid(Qso q)
        {
            GMsgs.Rows.Clear();
            var have = q.Messages.Select(m => m.MessageId).ToHashSet(); var haveEv = q.Evidence.Select(e => e.Id).ToHashSet();
            var items = new List<(long At, int Order, Action Add)>();
            foreach (var m in q.Messages) { var mm = m; items.Add((m.AtMs, 0, () => AddMsgRow(mm, true, q.Id, !q.Editable))); }
            foreach (var e in q.Evidence) { var ee = e; items.Add((e.AtMs, 1, () => AddEvRow(ee, true, !q.Editable))); }
            if (q.Editable)
            {
                foreach (var m in _candidates.Where(c => !have.Contains(c.MessageId))) { var mm = m; items.Add((m.AtMs, 0, () => AddMsgRow(mm, _pre.Contains(mm.MessageId), 0, false))); }
                foreach (var e in _evCands.Where(c => !haveEv.Contains(c.Id))) { var ee = e; items.Add((e.AtMs, 1, () => AddEvRow(ee, ee.Peer == q.PeerFull || ee.Peer.Length == 0, false))); }
            }
            foreach (var it in items.OrderBy(x => x.At).ThenBy(x => x.Order)) it.Add();
        }

        private int AddMsgRow(QsoMessage m, bool included, long ownQso, bool lockRow)
        {
            long other = _owner.TryGetValue(m.MessageId, out var o) ? o : 0; bool blocked = other > 0 && other != _q.Id;
            int i = GMsgs.Rows.Add(included && !blocked, m.AtUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "Z", "Mensaje", m.MediumText, m.Inbound ? "Recibido" : "Enviado", m.Peer, m.Text, blocked ? "#" + other : (included ? (_q.Id > 0 ? "#" + _q.Id : "nuevo") : ""));
            var row = GMsgs.Rows[i]; row.Tag = m; row.Cells[0].ReadOnly = blocked || lockRow;
            row.DefaultCellStyle.ForeColor = blocked ? T.Off : T.Text; row.Cells[7].ToolTipText = blocked ? "Este mensaje ya pertenece al QSO #" + other + "; no se puede sumar a otro." : "";
            return i;
        }

        private int AddEvRow(QsoEvidence e, bool included, bool lockRow)
        {
            int i = GMsgs.Rows.Add(included, e.AtUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "Z", e.KindText, e.MediumText, e.Inbound ? "Recibido" : "Enviado", e.Peer, e.Detail, included && _q.Id > 0 ? "#" + _q.Id : "");
            var row = GMsgs.Rows[i]; row.Tag = e; row.Cells[0].ReadOnly = lockRow; row.DefaultCellStyle.ForeColor = Color.FromArgb(0xB4, 0xB4, 0xB4); row.DefaultCellStyle.Font = T.Small;
            return i;
        }

        private List<QsoMessage> CheckedMessages() { return GMsgs.Rows.Cast<DataGridViewRow>().Where(r => r.Tag is QsoMessage && Convert.ToBoolean(r.Cells[0].Value ?? false)).Select(r => (QsoMessage)r.Tag).ToList(); }
        private List<QsoEvidence> CheckedEvidence() { return GMsgs.Rows.Cast<DataGridViewRow>().Where(r => r.Tag is QsoEvidence && Convert.ToBoolean(r.Cells[0].Value ?? false)).Select(r => (QsoEvidence)r.Tag).ToList(); }

        /// <summary>Para la autoprueba: marca o desmarca un mensaje o una evidencia de la rejilla como lo haria el usuario.</summary>
        public bool SetIncluded(string messageId, bool on) { foreach (DataGridViewRow r in GMsgs.Rows) if ((r.Tag is QsoMessage m && m.MessageId == messageId || r.Tag is QsoEvidence ev && ev.Id == messageId) && !r.Cells[0].ReadOnly) { r.Cells[0].Value = on; return true; } return false; }
        public int RowCount { get { return GMsgs.Rows.Count; } }
        public int EvidenceRowCount { get { return GMsgs.Rows.Cast<DataGridViewRow>().Count(r => r.Tag is QsoEvidence); } }

        // ------------------------------------------------------------------ cargar y recoger
        private static readonly List<string> BandItems = new[] { "" }.Concat(AdifBand.Names).ToList();
        private void SetBand(string band) { int i = BandItems.FindIndex(b => string.Equals(b, band ?? "", StringComparison.OrdinalIgnoreCase)); ChBand.SelectedIndex = i < 0 ? 0 : i; }

        private static string F(double? v) { return v.HasValue ? Adif.Mhz(v.Value) : ""; }

        private void LoadQso(Qso q, string notice)
        {
            _loading = true; _q = q.Clone();
            try
            {
                var u = q.StartUtc;
                Text = q.Id > 0 ? "QSO #" + q.Id + " · " + q.PeerBase : "Registrar QSO"; _notice.Text = notice ?? ""; _notice.Visible = !string.IsNullOrEmpty(notice);
                TbOwnFull.Text = q.StationFull; TbOwnBase.Text = q.StationBase; TbPeerFull.Text = q.PeerFull; TbPeerBase.Text = q.PeerBase;
                TbDate.Text = u.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); TbTime.Text = u.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                var loc = u.ToLocalTime(); var off = TimeZoneInfo.Local.GetUtcOffset(loc); var x = q.Exchange;
                string span = x.FirstMs > 0 ? "Intercambio: " + DateTimeOffset.FromUnixTimeMilliseconds(x.FirstMs).UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "Z → " + DateTimeOffset.FromUnixTimeMilliseconds(x.LastMs).UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "Z · " : "";
                _local.Text = span + "hora registrada: " + u.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "Z (local " + loc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + ", UTC" + (off < TimeSpan.Zero ? "-" : "+") + off.ToString("hh\\:mm", CultureInfo.InvariantCulture) + ")";
                TbFreqDecl.Text = F(q.FreqDeclaredMhz); TbFreqObs.Text = F(q.FreqObservedMhz); TbFreq.Text = F(q.FreqMhz); SetBand(q.Band);
                _lastAutoBand = AdifBand.FromMhz(q.FreqMhz) ?? ""; _bandAuto = q.Band == _lastAutoBand || q.Band.Length == 0;
                TbMode.Text = q.Mode; TbMedia.Text = q.MediaText; TbQsl.Text = q.QslUrl; TbComment.Text = q.Comment; TbNotes.Text = q.Notes;
                _qslTime.Text = q.QslDeclaredText.Length > 0 ? "Hora declarada por la QSL: " + q.QslDeclaredText + (q.QslDeclaredMs is long ms ? " = " + DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "Z" : " (no convertible a UTC)") : "La QSL no declara una hora distinta.";
                FillGrid(q); ApplyEditable(); ShowExchange(q);
            }
            finally { _loading = false; }
            _dirty = false; ApplyEditable(); RefreshReview(); RefreshStatus();
        }

        private void ShowExchange(Qso q)
        {
            var x = q.Exchange;
            _class.Text = "Clasificación: " + x.Label + (x.Class == ExchangeClass.Indeterminate ? "" : " · " + x.Pair);
            _class.ForeColor = x.Class == ExchangeClass.Indeterminate ? T.Warn : T.Text;
            _media.Text = "Recepción de mensajes: " + (x.Rx.Length > 0 ? x.Rx : "sin datos") + " · Transmisión de respuestas: " + (x.Tx.Length > 0 ? x.Tx : "sin datos") + " · ACK recibidos: " + (x.AckMedia.Length > 0 ? x.AckMedia : "sin evidencia") + "\nEnvíos: intentos " + x.Attempts + " · entregados al transporte local " + x.Delivered + " · confirmados por ACK/REJ " + x.Confirmed;
            _tt.SetToolTip(_class, "Describe los medios que observó ESTA estación. " + x.Why + (x.Inferences.Count > 0 ? "\r\n" + string.Join("\r\n", x.Inferences.Select(s => "• " + s)) : ""));
            ShowProvenance(q);
        }

        private void ShowProvenance(Qso q)
        {
            _prov.Text = q.FreqMhz.HasValue ? "Procedencia de la frecuencia: " + q.FreqSourceText + (q.FreqSourceKind == FreqSource.Default ? " · requiere su confirmación expresa al subir" : "") : "Sin frecuencia: complétela solo si la conoce (no se inventa).";
            _prov.ForeColor = q.FreqSourceKind == FreqSource.Default || !q.FreqMhz.HasValue ? T.Warn : T.Muted;
        }

        private void ApplyEditable()
        {
            bool ed = _q.Editable && !_busy; foreach (var tb in new[] { TbOwnBase, TbPeerBase, TbDate, TbTime, TbFreqDecl, TbFreqObs, TbFreq, TbQsl, TbComment, TbNotes }) { tb.ReadOnly = !ed; tb.BackColor = ed ? T.Head : T.Panel; }
            ChBand.Enabled = ed; GMsgs.Enabled = true;
            BtnSave.Visible = _q.State == QsoState.Local; BtnSave.Enabled = ed && (_dirty || _q.Id == 0);
            // «Subir a QRZ…»: solo con el QSO guardado y sin cambios pendientes (guardar es otra accion), nunca si ya esta en QRZ; el motivo de un bloqueo se dice.
            bool canState = _q.State == QsoState.Local || _q.State == QsoState.Uncertain; string block = _q.State == QsoState.Local ? _q.QrzBlockReason : ""; var miss = _q.Missing();
            BtnSaveUp.Visible = canState; BtnSaveUp.Enabled = !_busy && canState && _q.Id > 0 && !_dirty && block.Length == 0 && miss.Count == 0 && _svc.QrzConfigured;
            BtnSaveUp.Text = _q.State == QsoState.Uncertain ? "Reintentar subida…" : "Subir a QRZ…";
            _upNote.Text = _q.OnQrz ? "Ya está en QRZ" + (_q.QrzLogId != null ? " (ID " + _q.QrzLogId + "): no se puede volver a publicar." : ": no se puede volver a publicar.")
                : !canState ? ""
                : _q.Id == 0 ? "Guarde primero: guardar no publica nada."
                : _dirty ? "Hay cambios sin guardar: guárdelos antes de subir."
                : block.Length > 0 ? "No se publica en QRZ: " + block + "."
                : miss.Count > 0 ? "Faltan datos para QRZ: " + string.Join(", ", miss) + "."
                : !_svc.QrzConfigured ? "Configure la API Key de QRZ (Libro de guardia → Configurar QRZ)."
                : "Guardado solo en este equipo. Subir pide su confirmación.";
            BtnVerify.Visible = _q.State == QsoState.Uncertain || _q.State == QsoState.Local && _q.Id > 0 && _q.QrzDetail.Length > 0; BtnVerify.Enabled = !_busy;
            BtnUseQsl.Visible = ed && _q.QslDeclaredMs is long m && Math.Abs(m - _q.StartMs) >= 60000;
        }

        private void RefreshReview()
        {
            var tmp = Collect(out _, false) ?? _q; var l = LogbookService.Review(tmp);
            _review.Text = l.Count == 0 ? "" : "• " + string.Join(Environment.NewLine + "• ", l); _review.ForeColor = T.Warn; _review.Visible = l.Count > 0;
            ShowProvenance(tmp);
        }

        private void RefreshStatus()
        {
            var k = QrzStatus.Of(_q);
            _status.Text = (_q.Id > 0 ? "Libro local: guardado (#" + _q.Id + ") · QRZ: " + k.Label + (_q.QrzLogId != null && _q.OnQrz ? " · ID " + _q.QrzLogId : "") : "Aún no guardado en el libro de guardia.") + (_q.Id > 0 ? " · " + _q.Messages.Count + " mensaje(s) · " + _q.Exchange.Label : "");
            _status.ForeColor = _q.State == QsoState.Confirmed ? T.Ok : _q.State == QsoState.Uploaded ? T.Ok : _q.State == QsoState.Uncertain ? T.Warn : T.Text;
            if (_q.Id > 0 && _q.State == QsoState.Local && _q.QrzDetail.Length > 0) _status.Text += " · " + _q.QrzDetail;
        }

        private void ProposeBand()
        {
            if (!_bandAuto || !_q.Editable) return;
            double? f = ParseMhz(TbFreq.Text, out _); string nb = AdifBand.FromMhz(f) ?? ""; _lastAutoBand = nb; _loading = true; try { SetBand(nb); } finally { _loading = false; }
            RefreshReview(); MarkDirty();
        }

        private static double? ParseMhz(string s, out bool bad)
        {
            bad = false; s = (s ?? "").Trim().Replace(',', '.'); if (s.Length == 0) return null;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 && v < 300000) return v; bad = true; return null;
        }

        /// <summary>Lee los campos de la ficha a un QSO. Devuelve null y el motivo en <paramref name="error"/> si algun dato escrito no es valido (no se inventa nada).</summary>
        private Qso Collect(out string error, bool strict)
        {
            error = ""; var q = _q.Clone();
            q.StationBase = LogCall.Normalize(TbOwnBase.Text); q.PeerBase = LogCall.Normalize(TbPeerBase.Text);
            if (!DateTime.TryParseExact((TbDate.Text.Trim() + " " + TbTime.Text.Trim()), new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) { error = "La fecha y hora UTC no son validas (use AAAA-MM-DD y HH:MM:SS)."; if (strict) return null; }
            else q.StartUtc = DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            bool b1, b2, b3; q.FreqDeclaredMhz = ParseMhz(TbFreqDecl.Text, out b1); q.FreqObservedMhz = ParseMhz(TbFreqObs.Text, out b2); q.FreqMhz = ParseMhz(TbFreq.Text, out b3);
            if ((b1 || b2 || b3) && error.Length == 0) { error = "Una frecuencia no es un numero valido en MHz."; if (strict) return null; }
            q.Band = (ChBand.SelectedItem as string) ?? ""; q.Mode = "PKT"; q.QslUrl = TbQsl.Text.Trim(); q.Comment = TbComment.Text.Trim(); q.Notes = TbNotes.Text.Trim();
            var msgs = CheckedMessages(); if (msgs.Count == 0) { if (error.Length == 0) error = "Marque al menos un mensaje del intercambio."; if (strict) return null; } else q.Messages = msgs;
            q.Evidence = CheckedEvidence();
            if (q.QslUrl.Length > 0 && !(q.QslUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || q.QslUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) { if (error.Length == 0) error = "El enlace a la QSL debe empezar por http:// o https://."; if (strict) return null; }
            return q;
        }

        private void UseQslTime()
        {
            if (!(_q.QslDeclaredMs is long ms)) return; var u = DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime; TbDate.Text = u.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); TbTime.Text = u.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------ acciones
        private void Fail(string msg) { _status.Text = msg; _status.ForeColor = T.Bad; }

        /// <summary>Guarda en el libro LOCAL. NUNCA publica. Si alguno de los mensajes ya pertenece a un QSO, abre ese QSO (no crea otro).</summary>
        internal bool DoSave()
        {
            if (_busy || !_q.Editable) return false;
            var q = Collect(out var err, true); if (q == null) { Fail(err); return false; }
            try
            {
                if (q.Id == 0)
                {
                    var r = _svc.Register(q);
                    if (r.Existed) { LoadQso(r.Qso, "Estos mensajes ya estaban asociados al QSO #" + r.Qso.Id + ": se abrió el existente y no se creó otro."); Changed?.Invoke(); return true; }
                    LoadQso(r.Qso, "QSO #" + r.Qso.Id + " guardado en este equipo. No se publicó nada."); Changed?.Invoke(); return true;
                }
                LoadQso(_svc.Save(q), "QSO #" + q.Id + " actualizado en este equipo. No se publicó nada."); Changed?.Invoke(); return true;
            }
            catch (InvalidOperationException e) { Fail(e.Message); return false; }
            catch (Exception e) { Fail("No se pudo guardar: " + e.Message); return false; }
        }

        private void SetBusy(bool b, string text) { _busy = b; ApplyEditable(); if (text != null) { _status.Text = text; _status.ForeColor = T.Warn; } }

        /// <summary>Subida a QRZ: solo de un QSO ya guardado y sin cambios, y SOLO tras la confirmacion explicita del operador (QrzConfirmForm; la accion predeterminada es cancelar). El boton se bloquea antes de preguntar:
        /// una pulsacion doble no abre dos dialogos ni envia dos veces.</summary>
        internal async System.Threading.Tasks.Task DoUploadAsync()
        {
            if (_busy || _q.Id == 0 || _dirty || !BtnSaveUp.Enabled) return;
            var cur = _svc.Store.Get(_q.Id); if (cur == null) return;
            SetBusy(true, "Esperando su confirmación para subir a QRZ…");
            QrzConfirmForm.Choice ch; try { ch = QrzConfirmForm.Ask(new[] { cur }); } catch (Exception) { ch = null; }
            if (ch == null || ch.Items.Count == 0) { _busy = false; ApplyEditable(); LoadQso(_svc.Store.Get(_q.Id) ?? _q, "Subida cancelada: no se envió nada a QRZ. El QSO sigue guardado en este equipo."); return; }
            var consent = _svc.IssueConsent(cur, ch.Items[0].FreqOk, ch.Items[0].NetOk); long id = cur.Id; SetBusy(true, "Subiendo a QRZ… (el QSO ya está guardado en este equipo)");
            UploadResult r; try { r = await _svc.UploadAsync(id, consent); } catch (Exception e) { r = new UploadResult(QsoState.Uncertain, false, "Error inesperado: " + e.Message); }
            _busy = false; if (IsDisposed) return;
            var after = _svc.Store.Get(id); LoadQso(after ?? _q, r.Message); Changed?.Invoke();
        }

        internal async System.Threading.Tasks.Task DoVerifyAsync()
        {
            if (_busy || _q.Id == 0) return;
            long id = _q.Id; SetBusy(true, "Consultando a QRZ (FETCH, solo lectura)…");
            UploadResult r; try { r = await _svc.VerifyAsync(id); } catch (Exception e) { r = new UploadResult(_q.State, false, "Error inesperado: " + e.Message); }
            _busy = false; if (IsDisposed) return;
            LoadQso(_svc.Store.Get(id) ?? _q, r.Message); Changed?.Invoke();
        }
    }
}
