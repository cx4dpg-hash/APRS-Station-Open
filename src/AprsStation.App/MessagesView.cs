// Pagina «Mensajes»: bandeja de entrada y salida (historial persistente en SQLite + cambios en vivo del MessageManager del motor) y redaccion/envio SOLO por APRS-IS.
// No crea conexiones ni gestores: el envio lo hace el motor (RxRuntime.SendAprsIsMessage) por su unica conexion APRS-IS. No hay envio por RF (la transmisión por RF se gobierna en «Transmisión APRS»).
// «Enviado a la conexión» NO es «entregado»: solo un ACK del destinatario confirma; sin dato fiable se dice «sin seguimiento», nunca se inventa un resultado.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AprsStation.Core.Messaging;
using AprsStation.Core.Storage;
using AprsStation.Runtime;

namespace AprsStation.App
{
    /// <summary>Fila de la bandeja: lo persistido (SQLite) y, si el mensaje se sigue en esta sesion, la vista en vivo del gestor.</summary>
    internal sealed class MsgRow
    {
        public string Id = "", Dir = "IN", Peer = "", Text = "", MsgNo, Transport = "IS", State, Detail = "", Own = ""; public long CreatedMs, UpdatedMs; public int Attempts;
        public bool Live; public MessageView View;

        public bool Inbound => Dir == "IN";
        public static MsgRow From(MessageRow r) => new MsgRow { Id = r.Id, Dir = r.Direction, Peer = r.Peer, Text = r.Text, MsgNo = r.MsgNo, Transport = r.Transport, State = r.State, Detail = r.Detail ?? "", CreatedMs = r.CreatedMs, UpdatedMs = r.UpdatedMs, Attempts = r.Attempts, Own = r.Own ?? "" };
        public static MsgRow From(MessageView v) => new MsgRow
        {
            Id = v.Id.ToString(), Dir = v.Direction == MessageDirection.In ? "IN" : "OUT", Peer = v.Peer.ToUpperInvariant(), Text = v.Text, MsgNo = v.MsgNo, Transport = v.Transport == MessageTransport.Rf ? "RF" : "IS", State = v.State?.ToString(),
            Detail = v.Detail ?? "", CreatedMs = v.CreatedAt.ToUnixTimeMilliseconds(), UpdatedMs = v.UpdatedAt.ToUnixTimeMilliseconds(), Attempts = v.Attempts, Live = true, View = v,
        };
    }

    /// <summary>Textos de estado. Funciones puras: lo que se muestra sale solo de los datos persistidos o en vivo.</summary>
    internal static class MsgText
    {
        public static string Medium(MsgRow r) => r.Transport == "RF" ? "RF" : "APRS-IS";

        public static bool Orphan(MsgRow r) => !r.Inbound && !r.Live && (r.State == "Pending" || r.State == "SentToTransport");

        public static string State(MsgRow r)
        {
            if (r.Inbound)
            {
                if (r.MsgNo == null) return "Recibido · sin id: no se confirma";
                if (r.Live && r.View != null)
                    switch (r.View.AckReply)
                    {
                        case AckReplyState.Pending: return "Recibido · ACK pendiente";
                        case AckReplyState.Sent: return "Recibido · ACK enviado por " + Medium(r);
                        case AckReplyState.Dropped: return r.Transport == "RF" ? "Recibido · ACK no enviado (TX RF bloqueado)" : "Recibido · ACK no enviado";
                        default: return "Recibido";
                    }
                if (r.Detail.StartsWith("ACK enviado", StringComparison.Ordinal)) return "Recibido · ACK enviado por " + Medium(r);
                if (r.Detail.StartsWith("ACK no enviado", StringComparison.Ordinal) || r.Detail.StartsWith("ACK descartado", StringComparison.Ordinal)) return r.Transport == "RF" ? "Recibido · ACK no enviado (TX RF bloqueado)" : "Recibido · ACK no enviado";
                return "Recibido";
            }
            if (Orphan(r)) return "Sin seguimiento (motor detenido; no se sabe si hubo ACK)";
            switch (r.State)
            {
                case "Pending": return "Pendiente de escribir en la conexión";
                case "SentToTransport": return "Enviado a la conexión · falta el ACK" + (r.Attempts > 1 ? " (reintento " + (r.Attempts - 1) + ")" : "");
                case "Acked": return "ACK recibido · confirmado por el destinatario";
                case "Rejected": return "REJ · rechazado por el destinatario";
                case "Expired": return "Caducado sin ACK";
                case "Failed": return "No enviado";
                default: return "No determinado";
            }
        }

        public static string Time(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("dd/MM HH:mm:ss", CultureInfo.InvariantCulture);

        public static string Describe(MsgRow r, string own)
        {
            var sb = new StringBuilder(); string from = r.Inbound ? r.Peer : own, to = r.Inbound ? own : r.Peer;
            sb.AppendLine((r.Inbound ? "Recibido de " : "Enviado a ") + r.Peer + " · " + Medium(r));
            sb.AppendLine("De: " + (from.Length == 0 ? "esta estación" : from) + "   Para: " + (to.Length == 0 ? "esta estación" : to));
            sb.AppendLine("Fecha y hora local: " + DateTimeOffset.FromUnixTimeMilliseconds(r.CreatedMs).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " · última actualización " + Time(r.UpdatedMs));
            sb.AppendLine("Texto: " + r.Text);
            sb.AppendLine("Id del mensaje: " + (r.MsgNo ?? "sin id") + (r.Inbound ? "" : " · intentos de escritura: " + r.Attempts));
            sb.AppendLine("Estado: " + State(r));
            if (r.Detail.Length > 0 && !Orphan(r)) sb.AppendLine("Detalle: " + r.Detail);
            if (r.Live && r.View != null)
            {
                if (r.View.DuplicatesHeard > 0) sb.AppendLine("Copias duplicadas oídas (no se muestran como mensajes nuevos): " + r.View.DuplicatesHeard);
                if (r.View.ExpiresAt != null && !r.Inbound && (r.State == "Pending" || r.State == "SentToTransport")) sb.AppendLine("Caduca: " + Time(r.View.ExpiresAt.Value.ToUnixTimeMilliseconds()));
                sb.AppendLine(); sb.AppendLine("Historial de esta sesión:");
                foreach (var e in r.View.Events) sb.AppendLine("  " + e.At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + e.Text);
            }
            else sb.AppendLine("\r\nHistorial de eventos: solo se conserva durante la sesión en que se envió o recibió; aquí se muestra lo guardado en SQLite.");
            if (!r.Inbound) sb.AppendLine("\r\n«Enviado a la conexión» significa que APRS-IS aceptó la línea en la conexión: no prueba que llegue al destinatario. Solo un ACK lo confirma; un REJ lo rechaza.");
            return sb.ToString();
        }

        /// <summary>Fusion de lo persistido con lo visto en vivo (por Id): sin duplicados; lo que se sigue en vivo manda sobre la copia de SQLite.</summary>
        public static List<MsgRow> Merge(IEnumerable<MsgRow> live, IEnumerable<MessageRow> db, int max)
        {
            var d = new Dictionary<string, MsgRow>(); foreach (var r in db) d[r.Id] = MsgRow.From(r); foreach (var l in live) d[l.Id] = l;
            var all = d.Values.OrderBy(r => r.CreatedMs).ToList(); if (all.Count > max) all.RemoveRange(0, all.Count - max); return all;
        }
    }

    internal sealed class MessagesView
    {
        public readonly PanelBox PList = new PanelBox { Title = "Mensajes · bandeja de entrada y salida" }, PCompose = new PanelBox { Title = "Redactar · solo por APRS-IS" }, PDet = new PanelBox { Title = "Detalle del mensaje" };
        public Func<string, string, (bool Ok, string Error)> Send = (a, b) => (false, "Sin motor.");
        public Func<(bool Can, string Reason)> Availability = () => (false, "Motor detenido.");
        public Func<string, string, (bool Ok, string Error)> SendRf = (a, b) => (false, "Sin motor.");
        /// <summary>Boletin (nombre, texto, por RF, envios, minutos entre envios).</summary>
        public Func<string, string, bool, int, int, (bool Ok, string Error)> SendBulletin = (n, t, rf, r, g) => (false, "Sin motor.");
        public Func<(bool Can, string Reason)> AvailabilityRf = () => (false, "Motor detenido.");
        public Func<string> QueueInfo = () => "";
        public Action<int> UnreadChanged = n => { };
        public string Own = ""; public int Unread; public bool PageVisible;
        /// <summary>Menu «Registrar QSO» (libro de guardia). <see cref="RegisterQso"/> recibe la fila (en vivo o historica: ambas son <see cref="MsgRow"/>); <see cref="RegisteredQso"/> devuelve el numero del QSO al que ya pertenece el mensaje (0 = ninguno) para rotular «Abrir QSO #n».</summary>
        public Action<MsgRow> RegisterQso = r => { };
        public Func<MsgRow, long> RegisteredQso = r => 0;

        private const int Max = 500;
        private readonly DataGridView _g = Ui.Grid(); private readonly Label _empty = Ui.Message("Sin mensajes. Aquí aparecen los dirigidos a esta estación (por APRS-IS o RF) y los enviados por APRS-IS.");
        private readonly ThemedChoice _filter = new ThemedChoice();
        private readonly Label _count = new Label { ForeColor = T.Muted, Font = T.Small, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
        private readonly TextBox _det = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, BackColor = T.Panel, ForeColor = T.Text, BorderStyle = BorderStyle.None, Font = T.Mono, WordWrap = true };
        private readonly TextBox _to = new TextBox { CharacterCasing = CharacterCasing.Upper, MaxLength = 9, BackColor = T.Head, ForeColor = T.Text, BorderStyle = BorderStyle.FixedSingle, Font = T.Mono };
        private readonly TextBox _text = new TextBox { MaxLength = AprsMessageFormat.MaxTextChars, BackColor = T.Head, ForeColor = T.Text, BorderStyle = BorderStyle.FixedSingle, Font = T.Mono };
        private readonly Label _lTo = new Label { Text = "Para", ForeColor = T.Muted }, _lText = new Label { Text = "Texto", ForeColor = T.Muted }, _chars = new Label { ForeColor = T.Muted, Font = T.Small, TextAlign = ContentAlignment.MiddleRight };
        private readonly Label _info = new Label { ForeColor = T.Muted, AutoSize = false };
        private readonly Button _btnRf = new Button { Text = "Enviar por RF", FlatStyle = FlatStyle.Flat, BackColor = T.Head, ForeColor = T.Muted };
        private readonly Button _btn = new Button { Text = "Enviar por APRS-IS", FlatStyle = FlatStyle.Flat, BackColor = T.Primary, ForeColor = Color.White };
        private readonly Dictionary<string, MsgRow> _live = new Dictionary<string, MsgRow>(); private List<MessageRow> _db = new List<MessageRow>(); private List<MsgRow> _rows = new List<MsgRow>();
        private bool _dirty, _lastCan, _canInit; private string _sel = "", _lastReason = "", _result = ""; private Color _resultColor = T.Muted;

        private string Me => Own.Length > 0 ? Own : "esta estación";
        /// <summary>Prepara el destinatario y lleva el foco al texto (acceso contextual desde la ficha del mapa).</summary>
        public void ComposeTo(string call) { _to.Text = (call ?? "").Trim().ToUpperInvariant(); _text.Focus(); }
        public int RowCount => _rows.Count;
        public IReadOnlyList<MsgRow> Rows => _rows;
        public bool SendEnabled => _btn.Enabled;
        public string InfoText => _info.Text;

        public MessagesView()
        {
            Col("Fecha y hora", 100, false, "Hora local de creación o recepción"); Col("Dirección", 78, false, "Recibido (entrada) o Enviado (salida)"); Col("Origen", 90, false, ""); Col("Destino", 90, false, "");
            Col("Medio", 66, false, "Por donde se recibió o envió: APRS-IS o RF (por RF solo se reciben; no hay envío por radio)"); Col("Texto", 140, true, "");
            Col("Estado", 330, false, "Entrada: ACK enviado o no. Salida: Pendiente · Enviado a la conexión (NO es entregado) · ACK recibido · REJ · Caducado · No enviado · Sin seguimiento"); Col("Int.", 40, false, "Intentos de escritura en la conexión (el primero y los reintentos)"); Col("Id", 56, false, "Identificador del mensaje APRS (necesario para ACK/REJ)");
            _filter.SetItems("Todos", "Entrada", "Salida"); _filter.SelectedIndexChanged += (s, e) => { _dirty = true; Rebuild(); };
            var top = new Panel { Dock = DockStyle.Top, Height = T.S(30), BackColor = T.Panel }; _filter.Left = T.S(8); _filter.Top = T.S(4); _filter.Width = T.S(110); _count.Left = T.S(126); _count.Top = 0; _count.Height = T.S(30); _count.Width = T.S(700); top.Controls.AddRange(new Control[] { _filter, _count });
            PList.Controls.Add(_g); PList.Controls.Add(_empty); PList.Controls.Add(top); _g.SelectionChanged += (s, e) => OnSelected();
            PDet.Controls.Add(_det);
            foreach (var c in new Control[] { _lTo, _lText, _chars, _info }) c.Font = c == _chars ? T.Small : T.Ui;
            PCompose.Controls.AddRange(new Control[] { _lTo, _to, _lText, _text, _chars, _btn, _btnRf, _info }); _btn.FlatAppearance.BorderColor = T.Accent; _btnRf.FlatAppearance.BorderColor = T.Line; _btnRf.Click += (s, e) => DoSendRf();
            PCompose.Resize += (s, e) => LayoutCompose(); _text.TextChanged += (s, e) => UpdateChars(); _btn.Click += (s, e) => DoSend(); _text.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DoSend(); } };
            BuildMenu();
            UpdateChars(); LayoutCompose(); ApplyAvailability(true);
        }

        // ------------------------------------------------------------------ menu contextual: «Registrar QSO»
        private ContextMenuStrip _menu; private ToolStripMenuItem _miQso;

        private sealed class MenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return T.Panel; } }
            public override Color ImageMarginGradientBegin { get { return T.Panel; } }
            public override Color ImageMarginGradientMiddle { get { return T.Panel; } }
            public override Color ImageMarginGradientEnd { get { return T.Panel; } }
            public override Color MenuBorder { get { return T.Line; } }
            public override Color MenuItemBorder { get { return T.Accent; } }
            public override Color MenuItemSelected { get { return T.Sel; } }
            public override Color MenuItemSelectedGradientBegin { get { return T.Sel; } }
            public override Color MenuItemSelectedGradientEnd { get { return T.Sel; } }
        }

        private void BuildMenu()
        {
            _menu = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new MenuColors()), BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, ShowImageMargin = false };
            _miQso = new ToolStripMenuItem("Registrar QSO") { ForeColor = T.Text }; _miQso.Click += (s, e) => { var r = SelectedRow(); if (r != null) RegisterQso(r); };
            _menu.Items.Add(_miQso); _menu.Opening += (s, e) => { var r = SelectedRow(); if (r == null) { e.Cancel = true; return; } SetMenuText(r); };
            _g.ContextMenuStrip = _menu;
            _g.CellMouseDown += (s, e) => { if (e.Button == MouseButtons.Right && e.RowIndex >= 0) SelectRow(e.RowIndex); };       // el clic derecho selecciona la fila bajo el puntero, como el izquierdo
        }

        private void SetMenuText(MsgRow r) { long n = RegisteredQso(r); _miQso.Text = n > 0 ? "Abrir QSO #" + n + " (este mensaje ya está registrado)" : "Registrar QSO"; }
        private MsgRow SelectedRow() { return string.IsNullOrEmpty(_sel) ? null : _rows.FirstOrDefault(x => x.Id == _sel); }
        private void SelectRow(int i) { if (i < 0 || i >= _g.Rows.Count) return; _g.ClearSelection(); _g.Rows[i].Selected = true; _g.CurrentCell = _g.Rows[i].Cells[0]; OnSelected(); }

        // para la autoprueba: el mismo camino que el usuario (clic derecho en la fila → opcion del menu)
        public string MenuTextFor(string id) { var i = _g.Rows.Cast<DataGridViewRow>().ToList().FindIndex(x => (string)x.Tag == id); if (i < 0) return null; SelectRow(i); var r = SelectedRow(); if (r == null) return null; SetMenuText(r); return _miQso.Text; }
        public bool RightClickRegister(string id) { if (MenuTextFor(id) == null) return false; _miQso.PerformClick(); return true; }
        public bool MenuHasRegister => _menu != null && _menu.Items.Count == 1 && _g.ContextMenuStrip == _menu;

        private void Col(string title, int w, bool fill, string tip)
        {
            int need = TextRenderer.MeasureText(title, _g.ColumnHeadersDefaultCellStyle.Font ?? _g.Font).Width + T.S(14); int cw = Math.Max(T.S(w), need);
            var c = new DataGridViewTextBoxColumn { HeaderText = title, Width = cw, SortMode = DataGridViewColumnSortMode.NotSortable, ToolTipText = tip };
            if (fill) { c.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; c.MinimumWidth = cw; }
            _g.Columns.Add(c);
        }

        private void LayoutCompose()
        {
            int w = PCompose.ClientSize.Width, y = PanelBox.HeadH + T.S(12), lab = T.S(50), x = T.S(12), fh = T.S(24);
            _lTo.SetBounds(x, y + T.S(3), lab, fh); _to.SetBounds(x + lab, y, T.S(130), fh); y += fh + T.S(8);
            _lText.SetBounds(x, y + T.S(3), lab, fh); _text.SetBounds(x + lab, y, Math.Max(T.S(80), w - x * 2 - lab), fh); y += fh + T.S(4);
            _chars.SetBounds(w - x - T.S(120), y, T.S(120), T.S(18)); _btn.SetBounds(x + lab, y + T.S(2), T.S(170), T.S(30)); _btnRf.SetBounds(x + lab + T.S(180), y + T.S(2), T.S(130), T.S(30)); y += T.S(40);
            _info.SetBounds(x, y, Math.Max(T.S(80), w - 2 * x), Math.Max(T.S(20), PCompose.ClientSize.Height - y - T.S(6)));
        }

        private void UpdateChars() { int n = _text.Text.Length; _chars.Text = n + " / " + AprsMessageFormat.MaxTextChars; }

        // ------------------------------------------------------------------ datos
        /// <summary>Historial persistente (SQLite, solo lectura). Lo que se sigue en vivo conserva su vista.</summary>
        public void LoadHistory(List<MessageRow> rows) { _db = rows ?? new List<MessageRow>(); _dirty = true; Rebuild(); }

        /// <summary>Cambio en vivo de un mensaje (entrante nuevo, ACK enviado, REJ, reintento…). Se fusiona por Id: nunca duplica.</summary>
        public void Apply(MessageView v)
        {
            var id = v.Id.ToString(); bool isNew = !_live.ContainsKey(id) && !_db.Any(d => d.Id == id);
            var mr = MsgRow.From(v); mr.Own = Own ?? ""; _live[id] = mr; _dirty = true;
            if (isNew && v.Direction == MessageDirection.In && !PageVisible) { Unread++; UnreadChanged(Unread); }
        }

        /// <summary>El motor se detuvo: lo que se seguia pasa a «sin seguimiento» (ya no hay quien lo confirme).</summary>
        public void EngineStopped() { foreach (var r in _live.Values) r.Live = false; _dirty = true; }

        public void SetPageVisible(bool v) { PageVisible = v; if (v && Unread != 0) { Unread = 0; UnreadChanged(0); } if (v) { _dirty = true; Rebuild(); } }

        /// <summary>Llamar periodicamente (hilo de la interfaz): refresca la bandeja si hubo cambios y el estado del envio.</summary>
        public void Tick(bool paint) { if (paint) Rebuild(); ApplyAvailability(false); }

        private void Rebuild()
        {
            if (!_dirty) return; _dirty = false;
            string mode = (string)_filter.SelectedItem;
            _rows = MsgText.Merge(_live.Values, _db, Max); var shown = _rows.Where(r => mode == "Entrada" ? r.Inbound : mode == "Salida" ? !r.Inbound : true).OrderByDescending(r => r.CreatedMs).ToList();
            string keep = _sel; _building = true; _g.SuspendLayout(); _g.Rows.Clear();
            foreach (var r in shown)
            {
                int i = _g.Rows.Add(MsgText.Time(r.CreatedMs), r.Inbound ? "Recibido" : "Enviado", r.Inbound ? r.Peer : Me, r.Inbound ? Me : r.Peer, MsgText.Medium(r), r.Text, MsgText.State(r), r.Inbound ? "" : r.Attempts.ToString(CultureInfo.InvariantCulture), r.MsgNo ?? "");
                var row = _g.Rows[i]; row.Tag = r.Id; row.DefaultCellStyle.ForeColor = RowColor(r);
                if (r.Id == keep) { row.Selected = true; _g.CurrentCell = row.Cells[0]; }
            }
            _g.ResumeLayout(); _building = false; _sel = ""; OnSelected();                  // el detalle sigue a la fila realmente seleccionada (la primera, si no queda la anterior)
            _empty.Visible = shown.Count == 0;
            int inn = _rows.Count(r => r.Inbound), outt = _rows.Count - inn;
            _count.Text = inn + " recibidos · " + outt + " enviados · " + _rows.Count(r => !r.Inbound && r.State == "Acked" && !MsgText.Orphan(r)) + " con ACK · " + _rows.Count(r => !r.Inbound && r.State == "Rejected") + " con REJ" + (_rows.Count >= Max ? " (últimos " + Max + ")" : "");
            ShowDetail();
        }

        private static Color RowColor(MsgRow r)
        {
            if (r.Inbound) return T.Text;
            if (MsgText.Orphan(r)) return T.Muted;
            switch (r.State) { case "Acked": return T.Ok; case "Rejected": case "Failed": return T.Bad; case "Expired": return T.Warn; default: return T.Text; }
        }

        private bool _building;
        private void OnSelected() { if (_building) return; _sel = _g.SelectedRows.Count > 0 ? ((string)_g.SelectedRows[0].Tag ?? "") : ""; ShowDetail(); }

        private void ShowDetail()
        {
            var r = string.IsNullOrEmpty(_sel) ? null : _rows.FirstOrDefault(x => x.Id == _sel);
            _det.Text = r == null ? "Seleccione un mensaje para ver su estado, intentos y registro." : MsgText.Describe(r, Own);
        }

        // ------------------------------------------------------------------ envio (solo APRS-IS, por el motor)
        private void ApplyAvailability(bool force)
        {
            var a = Availability(); if (_canInit && _lastCan && !a.Can) _result = "";                  // el resultado del ultimo envio deja de ser vigente al perderse la conexion
            if (!force && _canInit && a.Can == _lastCan && a.Reason == _lastReason && _result == _infoSource) return;
            _canInit = true; _lastCan = a.Can; _lastReason = a.Reason; _btn.Enabled = a.Can; _to.Enabled = _text.Enabled = true;
            _btn.BackColor = a.Can ? T.Accent : T.Head; _btn.ForeColor = a.Can ? System.Drawing.Color.White : T.Muted;
            var rf = AvailabilityRf(); _btnRf.Enabled = rf.Can; _btnRf.BackColor = rf.Can ? T.Warn : T.Head; _btnRf.ForeColor = rf.Can ? System.Drawing.Color.Black : T.Muted;
            var qi = QueueInfo();
            string note = "APRS-IS: por la conexión única del motor. RF: mensaje con ACK por el gestor y la cola única de TX (espera el fin de actividad APRS y los segundos de silencio; respeta límites y PTT único)." + (rf.Can ? "" : " Envío por RF deshabilitado: " + rf.Reason) + (qi.Length > 0 ? Environment.NewLine + qi : "") + " «Registrado» o «en cola» NO es transmitido ni recibido: solo el ACK lo confirma.";
            _info.ForeColor = _result.Length > 0 ? _resultColor : (a.Can ? T.Muted : T.Warn);
            _info.Text = (_result.Length > 0 ? _result + "\r\n\r\n" : "") + (a.Can ? "" : "Envío deshabilitado: " + a.Reason + "\r\n\r\n") + note; _infoSource = _result;
        }
        private string _infoSource = "";

        private void DoSendRf()
        {
            var a = AvailabilityRf(); if (!a.Can) { _result = "No se envía por RF: " + a.Reason; _resultColor = T.Warn; ApplyAvailability(true); return; }
            string to = _to.Text.Trim(), text = _text.Text; var r = SendRf(to, text);
            if (r.Ok) { _result = "Registrado para " + to + " por RF. Entra en la cola única de TX; saldrá tras el silencio y quedará a la espera del ACK (no se da por transmitido ni entregado hasta verlo en Actividad TX / recibir el ACK)."; _resultColor = T.Ok; _text.Clear(); }
            else { _result = "No se envió por RF: " + r.Error; _resultColor = T.Bad; }
            ApplyAvailability(true);
        }

        private void DoSend()
        {
            var a = Availability(); if (!a.Can) { _result = "No se envía: " + a.Reason; _resultColor = T.Warn; ApplyAvailability(true); return; }
            string to = _to.Text.Trim(), text = _text.Text; var r = Send(to, text);
            if (r.Ok) { _result = "Registrado para " + to + ". Se escribe en la conexión APRS-IS y queda a la espera del ACK del destinatario (no se da por entregado hasta recibirlo)."; _resultColor = T.Ok; _text.Clear(); }
            else { _result = "No se envió: " + r.Error; _resultColor = T.Bad; }
            ApplyAvailability(true);
        }

        // ------------------------------------------------------------------ para la autoprueba
        public void TypeAndSend(string to, string text) { _to.Text = to; _text.Text = text; DoSend(); }
        public string DetailText => _det.Text;
        public void SelectFirst() { if (_g.Rows.Count > 0) { _g.ClearSelection(); _g.Rows[0].Selected = true; _g.CurrentCell = _g.Rows[0].Cells[0]; OnSelected(); } }
    }
}
