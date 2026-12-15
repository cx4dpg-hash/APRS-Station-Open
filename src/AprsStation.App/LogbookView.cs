// Pagina «Libro de guardia»: consulta de los QSO guardados (libro.db), edicion de los pendientes (ficha), exportacion ADIF, subida a QRZ y consulta de confirmaciones. No abre conexiones por su cuenta:
// todo pasa por el LogbookService (que guarda primero en local y solo despues habla con QRZ).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using AprsStation.Core.Logbook;
using AprsStation.Core.Storage;

namespace AprsStation.App
{
    internal sealed class LogbookView
    {
        public readonly PanelBox Panel = new PanelBox { Title = "Libro de guardia" };
        public Func<LogbookService> Service = () => null;
        public Action<Qso> OpenQso = q => { }; public Action ExportAdif = () => { }, ConfigureQrz = () => { }, UploadPending = () => { }, CheckConfirmations = () => { }; public Action<Qso> VerifyQso = q => { }; public Action<string> OpenConversation = c => { }; public Action<string> PrefsChanged;
        private readonly DataGridView _g = Ui.Grid(); private readonly Label _empty = Ui.Message("Sin QSO guardados. En Mensajes, clic derecho sobre un mensaje → «Registrar QSO».");
        private readonly ThemedChoice _filter = new ThemedChoice();
        private readonly Label _count = new Label { ForeColor = T.Muted, Font = T.Small, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft }, _info = new Label { ForeColor = T.Muted, Font = T.Ui, AutoSize = false, Dock = DockStyle.Bottom, Padding = new Padding(T.S(10), T.S(4), T.S(10), T.S(4)) };
        internal readonly FlatBtn BOpen = new FlatBtn { Plain = true, Text = "Abrir / editar", MinW = 100 }, BExport = new FlatBtn { Plain = true, Text = "Exportar ADIF…", MinW = 110 }, BUpload = new FlatBtn { Plain = true, Text = "Subir pendientes…", MinW = 120, Fill = T.Primary },
            BConfirm = new FlatBtn { Plain = true, Text = "Consultar confirmaciones", MinW = 150 }, BQrz = new FlatBtn { Plain = true, Text = "Configurar QRZ…", MinW = 120 }, BVerify = new FlatBtn { Plain = true, Text = "Verificar en QRZ", MinW = 110 };
        private readonly Panel _bar = new Panel { Dock = DockStyle.Top, Height = T.S(68), BackColor = T.Panel };
        private readonly TextBox _search = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = T.Bg, ForeColor = T.Text, Font = T.Ui, AccessibleName = "Buscar en el libro de guardia" };
        private readonly IconBtn _bDet = new IconBtn("info", "Mostrar u ocultar el detalle del QSO"); internal readonly FlatBtn BConv = new FlatBtn { Plain = true, Text = "Abrir conversación", MinW = 130 };
        private readonly KvView _detail = new KvView { Dock = DockStyle.Right, Width = T.S(360), AccessibleName = "Detalle del QSO" }; private readonly Splitter _split = new Splitter { Dock = DockStyle.Right, Width = 5, BackColor = T.Bg, MinSize = T.S(240), MinExtra = T.S(320) };
        private bool _detOpen = true; private int _sortCol = -1; private bool _sortAsc = true;
        public bool DetailOpen { get { return _detOpen; } } public string DetailText { get { return _detail.AsText(); } } public string SearchText { get { return _search.Text; } set { _search.Text = value; } } public void SetDetailOpen(bool open) { _detOpen = open; _detail.Visible = _split.Visible = open; _bDet.Active = open; _bDet.Invalidate(); PrefsChanged?.Invoke(open ? "1" : "0"); }
        private List<Qso> _rows = new List<Qso>(); private long _sel;
        public IReadOnlyList<Qso> Rows { get { return _rows; } }
        public string InfoText { get { return _info.Text; } }

        public LogbookView()
        {
            string[] heads = { "Nº", "Fecha y hora UTC", "Corresponsal", "Banda", "Frecuencia (MHz)", "Intercambio", "Estado", "ID de QRZ" }; int[] w = { 44, 135, 150, 50, 100, 120, 200, 90 };
            for (int i = 0; i < heads.Length; i++)
            {
                int need = TextRenderer.MeasureText(heads[i], _g.ColumnHeadersDefaultCellStyle.Font ?? _g.Font).Width + T.S(14);
                _g.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = heads[i], Width = Math.Max(T.S(w[i]), need), SortMode = DataGridViewColumnSortMode.NotSortable, ToolTipText = i == 2 ? "Indicativo base (el del log y de QRZ) y, si difiere, el indicativo APRS completo con SSID" : i == 5 ? "Clasificación por los medios que observó esta estación: RF, Mixto RF/APRS-IS, Internet o Indeterminado. No demuestra el recorrido completo." : "" });
            }
            _g.Columns[6].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; _g.Columns[6].MinimumWidth = T.S(200);
            _filter.SetItems("Todos", "Pendientes de subir", "Subidos a QRZ", "Confirmados en QRZ"); _filter.SelectedIndexChanged += (s, e) => Reload();
            _filter.Left = T.S(8); _filter.Top = T.S(6); _filter.Width = T.S(170);
            _filter.Left = T.S(8); _filter.Top = T.S(6); _filter.Width = T.S(170); _search.SetBounds(T.S(188), T.S(7), T.S(230), T.S(24)); _bar.Controls.AddRange(new Control[] { _filter, _search, _bDet });
            int x = T.S(8); foreach (var b in new[] { BOpen, BConv, BVerify, BUpload, BConfirm, BExport, BQrz }) { b.Fit(); b.Left = x; b.Top = T.S(36); x += b.Width + T.S(6); _bar.Controls.Add(b); }
            _count.Left = T.S(428); _count.Top = 0; _count.Height = T.S(34); _count.Width = T.S(520); _bar.Controls.Add(_count);
            _bar.Resize += (s2, e2) => { _bDet.SetBounds(_bar.Width - T.S(38), T.S(3), T.S(30), T.S(30)); _count.Width = Math.Max(T.S(100), _bDet.Left - _count.Left - T.S(8)); }; _bDet.Click += (s2, e2) => SetDetailOpen(!_detOpen); _bDet.Active = true;
            _search.TextChanged += (s2, e2) => Reload(); BConv.Click += (s2, e2) => { var q = Selected; if (q != null) OpenConversation(q.PeerFull); };
            _g.ColumnHeaderMouseClick += (s2, e2) => SortBy(e2.ColumnIndex);
            BOpen.Click += (s, e) => { var q = Selected; if (q != null) OpenQso(q); }; BVerify.Click += (s, e) => { var q = Selected; if (q != null) VerifyQso(q); }; BExport.Click += (s, e) => ExportAdif(); BUpload.Click += (s, e) => UploadPending(); BConfirm.Click += (s, e) => CheckConfirmations(); BQrz.Click += (s, e) => ConfigureQrz();
            _g.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) { var q = Selected; if (q != null) OpenQso(q); } };
            _g.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; var q = Selected; if (q != null) OpenQso(q); } };
            _g.SelectionChanged += (s, e) => { _sel = Selected?.Id ?? _sel; UpdateButtons(); ShowDetail(Selected); };
            _g.CellMouseDown += (s, e) => { if (e.Button == MouseButtons.Right && e.RowIndex >= 0) { _g.ClearSelection(); _g.Rows[e.RowIndex].Selected = true; _g.CurrentCell = _g.Rows[e.RowIndex].Cells[0]; } };
            var menu = new ContextMenuStrip { BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, ShowImageMargin = false };
            menu.Items.Add("Abrir / editar", null, (s, e) => { var q = Selected; if (q != null) OpenQso(q); }); menu.Items.Add("Verificar en QRZ", null, (s, e) => { var q = Selected; if (q != null) VerifyQso(q); }); _g.ContextMenuStrip = menu;
            Panel.Controls.Add(_g); Panel.Controls.Add(_empty); Panel.Controls.Add(_split); Panel.Controls.Add(_detail); Panel.Controls.Add(_info); Panel.Controls.Add(_bar); _g.BringToFront(); _empty.BringToFront(); Ui.DarkScroll(_search);
            UpdateButtons();
        }

        /// <summary>Texto de una celda del listado (para pruebas): columna 4 = frecuencia, 5 = intercambio, 6 = estado.</summary>
        public string CellOf(long id, int col) { foreach (DataGridViewRow r in _g.Rows) if (r.Tag is long l && l == id) return Convert.ToString(r.Cells[col].Value) ?? ""; return null; }
        public Qso Selected { get { if (_g.SelectedRows.Count == 0) return null; long id = _g.SelectedRows[0].Tag is long l ? l : 0; return _rows.FirstOrDefault(q => q.Id == id); } }
        public void Say(string text, Color c) { _info.Text = text; _info.ForeColor = c; _info.Height = Math.Max(T.S(26), TextRenderer.MeasureText(text, _info.Font, new Size(Math.Max(T.S(300), _info.Width - T.S(20)), 0), TextFormatFlags.WordBreak).Height + T.S(10)); }
        public void Select(long id) { foreach (DataGridViewRow r in _g.Rows) if (r.Tag is long l && l == id) { _g.ClearSelection(); r.Selected = true; _g.CurrentCell = r.Cells[0]; return; } }

        private void UpdateButtons() { var q = Selected; BOpen.Enabled = q != null; BConv.Enabled = q != null && q.PeerFull.Length > 0; BVerify.Enabled = q != null && (q.State == QsoState.Uncertain || q.State == QsoState.Local); }

        public void Reload()
        {
            var svc = Service(); if (svc == null) { _empty.Visible = true; return; }
            long keep = _sel; var all = svc.Store.List(); string f = (string)_filter.SelectedItem ?? "Todos";
            _rows = all.Where(q => f == "Pendientes de subir" ? q.State == QsoState.Local || q.State == QsoState.Uncertain || q.State == QsoState.Uploading : f == "Subidos a QRZ" ? q.State == QsoState.Uploaded : f == "Confirmados en QRZ" ? q.State == QsoState.Confirmed : true).Where(Match).ToList(); if (_sortCol >= 0) _rows = (_sortAsc ? _rows.OrderBy(SortKey) : _rows.OrderByDescending(SortKey)).ThenBy(q => q.Id).ToList();
            _g.SuspendLayout(); _g.Rows.Clear();
            foreach (var q in _rows)
            {
                var u = q.StartUtc;
                int i = _g.Rows.Add(q.Id, u.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "Z", q.PeerBase + (q.PeerFull.Length > 0 && !string.Equals(q.PeerFull, q.PeerBase, StringComparison.OrdinalIgnoreCase) ? " · " + q.PeerFull : ""), q.Band, q.FreqMhz.HasValue ? Adif.Mhz(q.FreqMhz.Value) : "", q.Exchange.Label, QrzStatus.Short(q), q.QrzLogId ?? "");
                var row = _g.Rows[i]; row.Tag = q.Id; row.DefaultCellStyle.ForeColor = KindColor(QrzStatus.Of(q).Kind);
                if (q.Id == keep) { row.Selected = true; _g.CurrentCell = row.Cells[0]; }
            }
            _g.ResumeLayout(); _empty.Visible = _rows.Count == 0;
            _count.Text = all.Count + " QSO · " + all.Count(q => q.State == QsoState.Local || q.State == QsoState.Uncertain) + " pendientes · " + all.Count(q => q.State == QsoState.Uploaded) + " subidos · " + all.Count(q => q.State == QsoState.Confirmed) + " confirmados";
            UpdateButtons(); ShowDetail(Selected);
        }

        /// <summary>Orden por columna: la misma columna alterna ascendente/descendente (lo que hace el clic en el encabezado).</summary>
        public void SortBy(int col) { if (col == _sortCol) _sortAsc = !_sortAsc; else { _sortCol = col; _sortAsc = true; } Reload(); }
        private static Color KindColor(QrzKind k) { return k == QrzKind.Ok || k == QrzKind.Confirmed ? T.Ok : k == QrzKind.Auth || k == QrzKind.Validation || k == QrzKind.Communication ? T.Bad : k == QrzKind.Unknown || k == QrzKind.Duplicate || k == QrzKind.InProgress ? T.Warn : T.Text; }
        private bool Match(Qso q) { string t = _search.Text.Trim(); return t.Length == 0 || q.PeerFull.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0 || q.PeerBase.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0 || q.Band.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0 || q.Mode.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0 || q.Notes.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0 || q.Comment.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0 || q.Id.ToString(CultureInfo.InvariantCulture) == t; }
        private object SortKey(Qso q) { switch (_sortCol) { case 0: return q.Id; case 1: return q.StartMs; case 2: return q.PeerBase; case 3: return q.Band; case 4: return q.FreqMhz ?? 0; case 5: return q.Exchange.Label; case 6: return QrzStatus.Short(q); default: return q.QrzLogId ?? ""; } }

        /// <summary>Detalle del QSO seleccionado: lo registrado, la evidencia (mensajes y medio) y el estado local y de QRZ con su motivo.</summary>
        private void ShowDetail(Qso q)
        {
            _detail.Clear(); if (q == null) { _detail.Add("", "Seleccione un QSO para ver su detalle, la evidencia y el estado en QRZ.", 2); return; }
            var u = q.StartUtc; var st = QrzStatus.Of(q);
            _detail.Section("Contacto"); _detail.Add("Corresponsal", q.PeerBase); _detail.Add("Indicativo APRS", q.PeerFull); _detail.Add("Estación propia", q.StationBase + (q.StationFull.Length > 0 && q.StationFull != q.StationBase ? " (" + q.StationFull + ")" : ""));
            _detail.Add("Fecha y hora UTC", u.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " Z"); _detail.Add("Banda", q.Band.Length > 0 ? q.Band : "—", q.Band.Length > 0 ? 0 : 2);
            _detail.Add("Frecuencia", q.FreqMhz.HasValue ? Adif.Mhz(q.FreqMhz.Value) + " MHz · " + q.FreqSourceText : "—", q.FreqSourceKind == FreqSource.Default ? 3 : 0);
            _detail.Add("Modo", q.Mode.Length > 0 ? q.Mode : "—");
            var ex = q.Exchange; _detail.Section("Intercambio"); _detail.Add("Clasificación", ex.Label + (ex.Class == ExchangeClass.Indeterminate ? "" : " · " + ex.Pair), ex.Class == ExchangeClass.Indeterminate ? 3 : 0);
            _detail.Add("Recepción de mensajes", ex.Rx.Length > 0 ? ex.Rx : "sin datos"); _detail.Add("Transmisión de respuestas", ex.Tx.Length > 0 ? ex.Tx : "sin datos"); _detail.Add("ACK recibidos", ex.AckMedia.Length > 0 ? ex.AckMedia : "sin evidencia");
            _detail.Add("Intentos de envío", ex.Attempts.Length > 0 ? ex.Attempts : "ninguno", 2); _detail.Add("Entrega local", ex.Delivered.Length > 0 ? ex.Delivered : "ninguna", 2); _detail.Add("Confirmados (ACK/REJ)", ex.Confirmed.Length > 0 ? ex.Confirmed : "ninguno", 2);
            if (ex.FirstMs > 0) _detail.Add("Intercambio (UTC)", DateTimeOffset.FromUnixTimeMilliseconds(ex.FirstMs).UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "Z → " + DateTimeOffset.FromUnixTimeMilliseconds(ex.LastMs).UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "Z");
            foreach (var inf in ex.Inferences) _detail.Add("Inferencia", inf, 2);
            if (q.State == QsoState.Local && q.QrzBlockReason.Length > 0) _detail.Add("QRZ", "No se publica: " + q.QrzBlockReason, 3);
            else if (!q.OnQrz && q.InternetAssisted) _detail.Add("QRZ", "Sin par completo por radio: se enviaría con PROP_MODE=INTERNET, previa confirmación aparte. No está comprobado que QRZ lo muestre.", 3);
            if (q.Comment.Length > 0 || q.Notes.Length > 0 || q.QslUrl.Length > 0) { _detail.Section("Observaciones"); if (q.Comment.Length > 0) _detail.Add("Comentario", q.Comment); if (q.Notes.Length > 0) _detail.Add("Notas", q.Notes); if (q.QslUrl.Length > 0) _detail.Add("QSL", q.QslUrl); }
            _detail.Section("Evidencia · mensajes APRS (" + q.Messages.Count + ")"); foreach (var m in q.Messages.OrderBy(x => x.AtMs)) _detail.Add(m.AtUtc.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "Z · " + (m.Inbound ? "recibido" : "enviado") + " · " + m.MediumText, m.Text, 0);
            if (q.Evidence.Count > 0) { _detail.Section("Evidencia · protocolo (" + q.Evidence.Count + ")"); foreach (var e in q.Evidence.OrderBy(x => x.AtMs)) _detail.Add(e.AtUtc.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "Z · " + e.KindText + " · " + e.MediumText, e.Detail, 2); }
            _detail.Section("Estado"); _detail.Add("Local", q.Editable ? "Guardado · editable" : "Guardado · ya enviado a QRZ: no se edita"); _detail.Add("QRZ", st.Label, st.Kind == QrzKind.Ok || st.Kind == QrzKind.Confirmed ? 0 : st.Kind == QrzKind.Local || st.Kind == QrzKind.Pending ? 2 : 3); _detail.Add("", st.Hint, 2);
            if (q.QrzLogId != null) _detail.Add("ID en QRZ", q.QrzLogId);
        }
    }

    /// <summary>Configuracion › Comunicaciones. La API Key de QRZ se guarda CIFRADA con DPAPI (usuario de Windows) en el almacen de secretos existente (nombre «qrz-api-key»); nunca en el perfil, en registros ni en exportaciones.
    /// «Verificar libro» consulta STATUS y compara el libro con el indicativo base propio.</summary>
    internal sealed class QrzConfigForm : SettingsPanelForm
    {
        public const string SecretName = "qrz-api-key";
        private readonly DpapiSecretStore _secrets; private readonly LogbookService _svc; private readonly string _ownBase;
        internal readonly ThemedInput TbKey = SettingsUi.Input(300, 40);
        internal readonly FlatBtn BSave = SettingsUi.Button("Guardar clave", 120), BDel = SettingsUi.Button("Quitar clave", 120), BCheck = SettingsUi.Button("Verificar libro", 130);
        private readonly Label _state = SettingsUi.Value();
        private readonly Banner _result = new Banner { ForeColor = T.Muted, AutoSize = true, MaximumSize = new Size(SettingsUi.Width - SettingsUi.LabelW, 0), Margin = new Padding(SettingsUi.LabelW, T.S(6), 0, 0) };
        private readonly Label _auth = SettingsUi.Value("Autenticación: sin comprobar"), _avail = SettingsUi.Value("Disponibilidad de QRZ: sin comprobar");
        public string AuthText { get { return _auth.Text; } } public string AvailText { get { return _avail.Text; } }
        public string StateText { get { return _state.Text; } }
        public string ResultText { get { return _result.Text; } }

        public QrzConfigForm(DpapiSecretStore secrets, LogbookService svc, string ownBase, Action openMessages = null, Action openLogbook = null) : base("Comunicaciones")
        {
            _secrets = secrets; _svc = svc; _ownBase = ownBase ?? ""; TbKey.UseSystemPasswordChar = true;
            Add(SettingsUi.Header("QRZ Logbook"));
            Add(new SettingRow("API Key", _state, BDel));
            Add(new SettingRow("Nueva clave", TbKey, BSave));
            Add(SettingsUi.Hint("Se obtiene en qrz.com › Logbook › Settings › API Key (requiere suscripción). Formato XXXX-XXXX-XXXX-XXXX. Se guarda cifrada en este equipo."));
            Add(SettingsUi.Header("Libro de destino"));
            Add(new SettingRow("Indicativo propio", SettingsUi.Value(_ownBase.Length > 0 ? _ownBase : "Sin perfil activo")));
            Add(new SettingRow("Comprobación", BCheck)); Add(new SettingRow("", _auth)); Add(new SettingRow("", _avail)); Add(_result);
            Add(SettingsUi.Header("Publicación"));
            Add(SettingsUi.Hint("Guardar un contacto no lo publica. Cada subida pide su confirmación, y lo publicado no se puede borrar desde esta aplicación.", false));
            if (openMessages != null || openLogbook != null)
            {
                Add(SettingsUi.Header("Mensajes y libro de guardia"));
                var m = SettingsUi.Button("Abrir mensajes", 140); m.Click += (s, e) => openMessages?.Invoke(); var l = SettingsUi.Button("Abrir libro de guardia", 160); l.Click += (s, e) => openLogbook?.Invoke();
                Add(SettingsUi.Hint("Se usan en «Comunicaciones»; no tienen otros ajustes.", false)); var acts = SettingsUi.Actions(m, l); acts.Margin = new Padding(0, T.S(4), 0, 0); Add(acts);
            }
            BSave.Click += (s, e) => Save(); BDel.Click += (s, e) => Remove(); BCheck.Click += async (s, e) => await CheckAsync();
            DarkDialog.Apply(this); RefreshState();
        }

        private void RefreshState()
        {
            string t;
            try
            {
                var r = _secrets.Read(SecretName);
                t = r.Status == SecretStatus.Ok ? "Guardada de forma protegida."
                  : r.Status == SecretStatus.Missing ? "Aún no hay API Key guardada."
                  : "La clave guardada no se puede usar (" + r.Status + "): vuelva a introducirla.";
            }
            catch (Exception e) { t = "No se pudo comprobar la API Key: " + e.Message; }
            _state.Text = t; BDel.Visible = BCheck.Enabled = _secrets.Exists(SecretName); BCheck.Invalidate(); _auth.Text = "Autenticación: sin comprobar"; _auth.ForeColor = T.Muted; _avail.Text = "Disponibilidad de QRZ: sin comprobar"; _avail.ForeColor = T.Muted;
        }

        internal bool Save()
        {
            string k = TbKey.Text.Trim().ToUpperInvariant();
            if (!QrzClient.KeyLooksValid(k)) { _result.Text = "La API Key debe tener el formato XXXX-XXXX-XXXX-XXXX."; _result.ForeColor = T.Bad; return false; }
            try { _secrets.Set(SecretName, k); TbKey.Text = ""; RefreshState(); _result.Text = "API Key guardada de forma protegida. Use «Verificar libro» para comprobar a qué libro da acceso."; _result.ForeColor = T.Ok; return true; }
            catch (Exception e) { _result.Text = "No se pudo guardar la API Key: " + e.Message; _result.ForeColor = T.Bad; return false; }
        }

        internal void Remove()
        {
            try { _secrets.Delete(SecretName); RefreshState(); _result.Text = "API Key eliminada del almacén protegido."; _result.ForeColor = T.Muted; }
            catch (Exception e) { _result.Text = "No se pudo quitar la API Key: " + e.Message; _result.ForeColor = T.Bad; }
        }

        internal async System.Threading.Tasks.Task CheckAsync()
        {
            BCheck.Enabled = false; _result.Text = "Consultando a QRZ (STATUS)…"; _result.ForeColor = T.Warn;
            QrzBook b; try { b = await _svc.CheckBookAsync(); } catch (Exception e) { b = new QrzBook(false, "error inesperado: " + e.Message, "", "", "", "", "", ""); }
            if (IsDisposed) return; BCheck.Enabled = _secrets.Exists(SecretName);
            if (!b.Ok)
            {
                bool authFail = b.Reason.StartsWith("QRZ no acepta", StringComparison.OrdinalIgnoreCase);
                _auth.Text = authFail ? "Autenticación: QRZ rechazó la API Key" : "Autenticación: sin comprobar (QRZ no respondió)"; _auth.ForeColor = authFail ? T.Bad : T.Warn;
                _avail.Text = authFail ? "Disponibilidad de QRZ: respondió" : "Disponibilidad de QRZ: sin respuesta"; _avail.ForeColor = authFail ? T.Ok : T.Bad;
                _result.Text = "No se pudo verificar el libro: " + b.Reason; _result.ForeColor = T.Bad; return;
            }
            _auth.Text = "Autenticación: API Key aceptada por QRZ"; _auth.ForeColor = T.Ok; _avail.Text = "Disponibilidad de QRZ: respondió"; _avail.ForeColor = T.Ok;
            bool same = _ownBase.Length > 0 && string.Equals(b.BookCall, _ownBase, StringComparison.OrdinalIgnoreCase);
            _result.Text = "Libro de QRZ: " + (b.Name.Length > 0 ? b.Name + " · " : "") + "indicativo " + (b.BookCall.Length > 0 ? b.BookCall : "(no informado)") + " · " + (b.Count.Length > 0 ? b.Count + " QSO" : "") + (b.Confirmed.Length > 0 ? " · " + b.Confirmed + " confirmados" : "") + "\r\n"
                + (b.BookCall.Length == 0 ? "QRZ no informó el indicativo del libro: no se podrá comprobar que sea el correcto." : _ownBase.Length == 0 ? "Sin perfil activo: no se pudo comparar con su indicativo." : same ? "Coincide con su indicativo base (" + _ownBase + ")." : "NO coincide con su indicativo base (" + _ownBase + "): QRZ rechazaría los QSO de otro indicativo.");
            _result.ForeColor = same ? T.Ok : T.Warn;
        }
    }
}
