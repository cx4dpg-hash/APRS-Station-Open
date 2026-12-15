// Comunicaciones · CQ. Recibidos: mensajes generales dirigidos a CQ/ALL/QST y boletines (BLNn, NWS…), con el medio por el que se oyeron. Envio: SOLO por CQSRVR (formato verificado en la guia de su autor, ver CqSrvr):
// un mensaje numerado a CQSRVR con «CQ GRUPO texto», por APRS-IS, a traves del mismo gestor de mensajes (misma validacion, seguimiento de ACK y politicas). Cada CQ lo pide el operador y lo confirma; nunca hay llamados
// automaticos ni periodicos. CQSRVR es un servicio externo: se implementa el formato, no se puede garantizar que este operativo. Los boletines (BLN) no se envian: exigen tramas sin numerar y repeticion programada.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using AprsStation.Core.Messaging;
using AprsStation.Runtime;

namespace AprsStation.App
{
    internal sealed class CqView : Control
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string> DbPath { get; set; } = () => "";
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string> Own { get; set; } = () => "";
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<string> Reply { get; set; } = c => { };
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<string> OpenRegistry { get; set; } = c => { };
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<string> OpenMap { get; set; } = c => { };
        /// <summary>Envia «CQ GRUPO texto» a CQSRVR por el gestor de mensajes (APRS-IS). Lo entrega la ventana principal.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string, (bool Ok, string Error)> SendCq { get; set; } = t => (false, "Sin motor.");
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<(bool Can, string Reason)> Avail { get; set; } = () => (false, "Motor detenido.");
        /// <summary>Confirmacion explicita antes de transmitir (la predeterminada es NO). Las pruebas lo sustituyen.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string, bool> ConfirmSend { get; set; }
        /// <summary>Disponibilidad del medio (true = RF, false = APRS-IS) para los boletines.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<bool, (bool Can, string Reason)> AvailVia { get; set; } = rf => (false, "Motor detenido.");
        /// <summary>Boletin (nombre, texto, por RF, envios, minutos entre envios): lo registra el gestor de mensajes (misma cola y politicas de TX).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string, string, bool, int, int, (bool Ok, string Error)> SendBulletin { get; set; } = (n, t, rf, r, g) => (false, "Sin motor.");
        /// <summary>Estado local de los grupos de CQSRVR (a partir de lo enviado); el servidor no se consulta.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<IReadOnlyList<CqSrvr.GroupInfo>> KnownGroups { get; set; } = () => new List<CqSrvr.GroupInfo>();
        private readonly ThemedChoice _mode = new ThemedChoice { Font = T.Ui, AccessibleName = "Tipo de envío" }, _bln = new ThemedChoice { Font = T.Ui, AccessibleName = "Nombre del boletín" }, _via = new ThemedChoice { Font = T.Ui, AccessibleName = "Medio del boletín" };
        private readonly NumericUpDown _rep = new NumericUpDown { Minimum = 1, Maximum = 5, Value = 1, BackColor = T.Bg, ForeColor = T.Text, BorderStyle = BorderStyle.FixedSingle, Font = T.Ui, AccessibleName = "Cantidad de envíos del boletín" }, _gap = new NumericUpDown { Minimum = 10, Maximum = 120, Value = 30, Increment = 5, BackColor = T.Bg, ForeColor = T.Text, BorderStyle = BorderStyle.FixedSingle, Font = T.Ui, AccessibleName = "Minutos entre envíos del boletín" };
        private readonly Label _lRep = new Label { Font = T.Small, ForeColor = T.Muted, BackColor = T.Panel, AutoSize = false, Text = "envíos", TextAlign = ContentAlignment.MiddleLeft }, _lGap = new Label { Font = T.Small, ForeColor = T.Muted, BackColor = T.Panel, AutoSize = false, Text = "cada (min)", TextAlign = ContentAlignment.MiddleLeft };
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public int Mode { get { return Math.Max(0, _mode.SelectedIndex); } set { _mode.SelectedIndex = Math.Max(0, Math.Min(2, value)); UpdatePrep(); LayoutAll(); } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public string BulletinNameText { get { return BlnNames[Math.Max(0, _bln.SelectedIndex)]; } set { int i = Array.IndexOf(BlnNames, value); if (i >= 0) _bln.SelectedIndex = i; UpdatePrep(); } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public int BulletinRepeats { get { return (int)_rep.Value; } set { _rep.Value = Math.Max(1, Math.Min(5, value)); } } [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public int BulletinGapMin { get { return (int)_gap.Value; } set { _gap.Value = Math.Max(10, Math.Min(120, value)); } } [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool BulletinViaRf { get { return _via.SelectedIndex == 0; } set { _via.SelectedIndex = value ? 0 : 1; UpdatePrep(); } }
        private static readonly string[] BlnNames = { "BLN0", "BLN1", "BLN2", "BLN3", "BLN4", "BLN5", "BLN6", "BLN7", "BLN8", "BLN9" };
        private readonly Dictionary<string, DateTime> _lastCq = new Dictionary<string, DateTime>();
        private readonly TextBox _group = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = T.Bg, ForeColor = T.Text, Font = T.Ui, MaxLength = 16, AccessibleName = "Grupo de CQSRVR" };
        private readonly Label _prev = new Label { Font = T.Small, ForeColor = T.Text, BackColor = T.Panel, AutoSize = false };

        private readonly DataGridView _g = Ui.Grid(); private readonly Label _empty = Ui.Message("Sin mensajes generales ni boletines recibidos todavía.\nAparecen aquí los mensajes dirigidos a CQ, ALL o QST y los boletines (BLN, NWS) que recibe esta estación.");
        private readonly Panel _top = new Panel { BackColor = T.Panel }, _prep = new Panel { BackColor = T.Panel };
        private readonly Label _count = new Label { Font = T.Small, ForeColor = T.Muted, BackColor = T.Panel, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft }, _note = new Label { Font = T.Small, ForeColor = T.Muted, BackColor = T.Panel, AutoSize = false }, _chars = new Label { Font = T.Small, ForeColor = T.Muted, BackColor = T.Panel, AutoSize = false, TextAlign = ContentAlignment.MiddleRight }, _head = new Label { Font = T.SmallB, ForeColor = T.Muted, BackColor = T.Panel, AutoSize = false, Text = "LLAMAR CQ POR CQSRVR (GRUPO + MENSAJE · APRS-IS)" };
        private readonly ThemedChoice _filter = new ThemedChoice { Font = T.Ui, AccessibleName = "Filtro de mensajes generales" };
        private readonly TextBox _text = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = T.Bg, ForeColor = T.Text, Font = T.Ui, MaxLength = AprsMessageFormat.MaxTextChars, AccessibleName = "Texto del mensaje general a preparar" };
        private readonly FlatBtn _bReply = new FlatBtn { Plain = true, Text = "Responder", Font = T.Ui, MinW = 80, Fill = T.Primary }, _bReg = new FlatBtn { Plain = true, Text = "Ver en el Registro", Font = T.Ui, MinW = 90 }, _bMap = new FlatBtn { Plain = true, Text = "Ver en el mapa", Font = T.Ui, MinW = 90 }, _bCopy = new FlatBtn { Plain = true, Text = "Copiar texto", Font = T.Ui, MinW = 90 }, _bSend = new FlatBtn { Plain = true, Text = "Enviar CQ", Font = T.Ui, MinW = 90, Fill = T.Primary }, _bRefresh = new FlatBtn { Plain = true, Text = "Actualizar", Font = T.Ui, MinW = 80 };
        private List<RegistryReader.BulletinRow> _rows = new List<RegistryReader.BulletinRow>(); private long _stamp = -1; private DateTime _next = DateTime.MinValue; private bool _visible;
        public const string Disclaimer = "CQSRVR es un servicio externo de APRS-IS: esta aplicación implementa su formato pero no puede comprobar que esté operativo. Un CQ por grupo cada 30 min. Los boletines (BLN) no tienen ACK y solo se emiten cuando usted lo pide.";

        public CqView()
        {
            BackColor = T.Panel; DoubleBuffered = true; _filter.SetItems("Todos", "CQ / ALL / QST", "Boletines (BLN)", "Avisos (NWS)", "Solo RF", "Solo APRS-IS"); _filter.SelectedIndex = 0;
            Col("Fecha y hora", 140, ""); Col("Medio", 70, "Medio por el que se recibió esta observación: RF o APRS-IS"); Col("Origen", 100, ""); Col("Dirigido a", 90, "CQ, ALL, QST o el boletín (BLNn, NWS…)"); Col("Texto", 360, ""); Col("Ruta", 200, "");
            _g.Columns[4].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; _g.Columns[4].MinimumWidth = T.S(160);
            _top.Controls.AddRange(new Control[] { _filter, _count, _bReply, _bReg, _bMap, _bRefresh }); _top.Dock = DockStyle.Top; _top.Height = T.S(40);
            _mode.SetItems("Llamado CQ (CQSRVR)", "Baja de un grupo (U GRUPO)", "Boletín (BLN)"); _mode.SelectedIndex = 0; _bln.SetItems(BlnNames); _bln.SelectedIndex = 1; _via.SetItems("RF", "APRS-IS"); _via.SelectedIndex = 1;
            _prep.Controls.AddRange(new Control[] { _head, _mode, _group, _bln, _rep, _lRep, _gap, _lGap, _via, _text, _chars, _prev, _bCopy, _bSend, _note }); _prep.Dock = DockStyle.Bottom; _prep.Height = T.S(150);
            _mode.SelectedIndexChanged += (s, e) => { _resultNote = ""; UpdatePrep(); LayoutAll(); }; _bln.SelectedIndexChanged += (s, e) => UpdatePrep(); _via.SelectedIndexChanged += (s, e) => UpdatePrep(); _rep.ValueChanged += (s, e) => UpdatePrep(); _gap.ValueChanged += (s, e) => UpdatePrep();
            Controls.Add(_g); Controls.Add(_empty); Controls.Add(_prep); Controls.Add(_top); _g.BringToFront(); _empty.BringToFront();
            _prep.Paint += (s, e) => { using (var p = new Pen(T.Line)) e.Graphics.DrawLine(p, 0, 0, _prep.Width, 0); };
            _filter.SelectedIndexChanged += (s, e) => Fill(); _g.SelectionChanged += (s, e) => UpdateButtons(); _bRefresh.Click += (s, e) => Reload(true);
            _bReply.Click += (s, e) => { var r = Sel(); if (r != null) Reply(r.Source); }; _bReg.Click += (s, e) => { var r = Sel(); if (r != null) OpenRegistry(r.Source); }; _bMap.Click += (s, e) => { var r = Sel(); if (r != null) OpenMap(r.Source); };
            _bCopy.Click += (s, e) => { try { string f = CqSrvr.Compose(_group.Text, _text.Text, out var _); if (f != null) Clipboard.SetText(f); else if (_text.Text.Length > 0) Clipboard.SetText(_text.Text); } catch (Exception) { } }; _bSend.Click += (s, e) => DoSend(); _group.TextChanged += (s, e) => UpdatePrep();
            _text.TextChanged += (s, e) => UpdatePrep(); UpdatePrep();
            _g.CellDoubleClick += (s, e) => { if (e.RowIndex < 0 || LinkInCell(e.RowIndex, e.ColumnIndex, _g.PointToClient(Cursor.Position)).Length > 0) return; var r = Sel(); if (r != null) Reply(r.Source); };
            WireText();
            var tt = new ToolTip { AutoPopDelay = 20000 }; tt.SetToolTip(_bSend, Disclaimer); tt.SetToolTip(_group, "Una sola palabra (letras y cifras). El CQ registra su estación en el grupo; para salir, mensaje «U GRUPO» a CQSRVR."); Ui.DarkScroll(_text); Resize += (s, e) => LayoutAll(); _top.Resize += (s, e) => LayoutAll(); _prep.Resize += (s, e) => LayoutAll(); LayoutAll(); UpdateButtons();
        }

        private string _resultNote = "", _lastPrepKey = "";
        private void UpdatePrep()
        {
            if (_resultNote.Length > 0 && _lastPrepKey != _group.Text + "|" + _text.Text && _text.Text.Length > 0) _resultNote = "";             // al empezar otro envio se retira el resultado del anterior
            _lastPrepKey = _group.Text + "|" + _text.Text; int mode = Mode; var a = mode == 2 ? AvailVia(BulletinViaRf) : Avail();
            _head.Text = mode == 0 ? "LLAMAR CQ POR CQSRVR (GRUPO + MENSAJE · APRS-IS)" : mode == 1 ? "DARSE DE BAJA DE UN GRUPO DE CQSRVR (U GRUPO · APRS-IS)" : "BOLETÍN APRS (BLN · SIN ACK · CADA ENVÍO LO PIDE USTED)";
            _group.Visible = mode != 2; _text.Visible = mode != 1; _bln.Visible = _rep.Visible = _lRep.Visible = _gap.Visible = _lGap.Visible = _via.Visible = mode == 2; _gap.Enabled = _rep.Value > 1;
            if (mode == 0)
            {
                string g = CqSrvr.NormalizeGroup(_group.Text); _text.MaxLength = Math.Max(1, CqSrvr.MaxMessageChars(g)); int max = CqSrvr.MaxMessageChars(g);
                _chars.Text = _text.Text.Length + " / " + max; string full = CqSrvr.Compose(g, _text.Text, out var err);
                _prev.Text = full != null ? "Se enviará a " + CqSrvr.Addressee + " por APRS-IS: «" + full + "»" : "Complete el grupo y el mensaje: " + (err ?? "");
                int wait = CqSrvr.WaitMinutes(_lastCq.TryGetValue(g, out var t) ? t : (DateTime?)null, DateTime.UtcNow);
                _bSend.Text = "Enviar CQ"; _bSend.Enabled = full != null && a.Can && wait == 0; _bSend.Invalidate(); _note.ForeColor = !a.Can ? T.Warn : T.Muted;
                _note.Text = _resultNote.Length > 0 ? _resultNote : !a.Can ? "No se puede enviar: " + a.Reason : wait > 0 ? "Ya envió un CQ al grupo " + g + ": puede repetirlo en " + wait + " min (límite de CQSRVR)." : Disclaimer;
            }
            else if (mode == 1)
            {
                string g = CqSrvr.NormalizeGroup(_group.Text); string full = CqSrvr.ComposeLeave(g, out var err); _chars.Text = "";
                _prev.Text = full != null ? "Se enviará a " + CqSrvr.Addressee + " por APRS-IS: «" + full + "» (CQSRVR lo confirma con un ACK)." : "Indique el grupo: " + (err ?? "");
                _bSend.Text = "Dar de baja"; _bSend.Enabled = full != null && a.Can; _bSend.Invalidate(); _note.ForeColor = !a.Can ? T.Warn : T.Muted;
                string known = GroupsText(); _note.Text = _resultNote.Length > 0 ? _resultNote : !a.Can ? "No se puede enviar: " + a.Reason : known;
            }
            else
            {
                string name = BlnNames[Math.Max(0, _bln.SelectedIndex)]; _text.MaxLength = AprsMessageFormat.MaxTextChars; _chars.Text = _text.Text.Length + " / " + AprsMessageFormat.MaxTextChars; string err = AprsMessageFormat.ValidateText(_text.Text); bool rf = BulletinViaRf; int rep = (int)_rep.Value;
                _prev.Text = err == null ? "Se emitirá por " + (rf ? "RF" : "APRS-IS") + ": «" + AprsMessageFormat.ComposeBulletin(name, _text.Text) + "» · " + rep + (rep == 1 ? " envío" : " envíos cada " + (int)_gap.Value + " min") + " · sin ACK" : "Escriba el boletín: " + err;
                _bSend.Text = "Emitir boletín"; _bSend.Enabled = err == null && a.Can; _bSend.Invalidate(); _note.ForeColor = !a.Can ? T.Warn : T.Muted;
                _note.Text = _resultNote.Length > 0 ? _resultNote : !a.Can ? "No se puede emitir: " + a.Reason : "Un boletín es una trama general SIN identificador ni ACK que oye cualquier estación; la repetición solo ocurre si usted la pide (envíos y separación). Por RF cada envío pasa por la cola de TX y sus límites.";
            }
        }

        private string GroupsText()
        {
            try
            {
                var gs = KnownGroups(); if (gs.Count == 0) return "Aún no consta ningún grupo enviado desde esta estación. CQSRVR no puede consultarse: solo se conoce lo que se le envió.";
                return "Grupos conocidos localmente (lo enviado a CQSRVR, no una consulta al servidor): " + string.Join(" · ", gs.Take(6).Select(g => g.Group + (g.Left ? " (baja " + g.LastLeave?.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture) + ")" : " (último CQ " + g.LastCq?.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture) + ")")));
            }
            catch (Exception) { return ""; }
        }
        public void RefreshAvail() { if (_resultNote.Length > 0 && (DateTime.UtcNow - _resultAt).TotalSeconds > 20) _resultNote = ""; UpdatePrep(); }
        private DateTime _resultAt = DateTime.MinValue;

        /// <summary>Un CQ: valida, comprueba el limite, pide la confirmacion explicita (por defecto NO) y entrega el mensaje al gestor. Nada se envia sin ese paso.</summary>
        private void DoSend()
        {
            int mode = Mode; string g = CqSrvr.NormalizeGroup(_group.Text); string full; string title, confirm; bool bulletin = mode == 2;
            if (mode == 0) { full = CqSrvr.Compose(g, _text.Text, out var err0); if (full == null) { Note(err0 ?? ""); return; } }
            else if (mode == 1) { full = CqSrvr.ComposeLeave(g, out var err1); if (full == null) { Note(err1 ?? ""); return; } }
            else { string e2 = AprsMessageFormat.ValidateText(_text.Text); if (e2 != null) { Note(e2); return; } full = AprsMessageFormat.ComposeBulletin(BlnNames[Math.Max(0, _bln.SelectedIndex)], _text.Text); }
            var a = bulletin ? AvailVia(BulletinViaRf) : Avail(); if (!a.Can) { Note("No se puede enviar: " + a.Reason); return; }
            if (mode == 0) { int wait = CqSrvr.WaitMinutes(_lastCq.TryGetValue(g, out var t) ? t : (DateTime?)null, DateTime.UtcNow); if (wait > 0) { UpdatePrep(); return; } }
            string own = Own().Length > 0 ? Own() : "esta estación";
            if (mode == 0) { title = "Enviar CQ por CQSRVR"; confirm = "Va a TRANSMITIR por APRS-IS, desde " + own + ", este mensaje a CQSRVR:\n\n«" + full + "»\n\nCQSRVR lo reenviará a los miembros del grupo " + g + " y lo registrará a usted como miembro. Un CQ por grupo cada 30 min. ¿Enviarlo?"; }
            else if (mode == 1) { title = "Baja de un grupo de CQSRVR"; confirm = "Va a TRANSMITIR por APRS-IS, desde " + own + ", este mensaje a CQSRVR:\n\n«" + full + "»\n\nCQSRVR le dará de baja del grupo " + g + " (confirma con un ACK). ¿Enviarlo?"; }
            else { bool rf = BulletinViaRf; int rep = (int)_rep.Value; title = "Emitir boletín"; confirm = "Va a TRANSMITIR por " + (rf ? "RF" : "APRS-IS") + ", desde " + own + ", este boletín:\n\n«" + full + "»\n\n" + (rep == 1 ? "Se emite una sola vez." : "Se emitirá " + rep + " veces, cada " + (int)_gap.Value + " min.") + " Los boletines no tienen ACK y los oye cualquier estación" + (rf ? "; por RF cada emisión pasa por la cola de TX y sus límites" : "") + ". ¿Emitirlo?"; }
            bool ok; try { ok = ConfirmSend != null ? ConfirmSend(confirm) : Ui.Confirm(FindForm(), title, confirm, mode == 2 ? "Emitir" : "Enviar"); } catch (Exception) { ok = false; }
            if (!ok) { Note("Envío cancelado: no se transmitió nada."); return; }
            (bool Ok, string Error) r = bulletin ? SendBulletin(BlnNames[Math.Max(0, _bln.SelectedIndex)], _text.Text, BulletinViaRf, (int)_rep.Value, (int)_gap.Value) : SendCq(full);
            if (r.Ok)
            {
                if (mode == 0) _lastCq[g] = DateTime.UtcNow; if (mode != 1) _text.Clear();
                _resultNote = mode == 0 ? "Registrado para CQSRVR: «" + full + "». Queda a la espera del ACK de CQSRVR (no se da por entregado hasta recibirlo); las respuestas llegan a Mensajes."
                            : mode == 1 ? "Baja solicitada: «" + full + "». Queda a la espera del ACK de CQSRVR; hasta recibirlo no se da por efectuada." : "Boletín registrado: «" + full + "». Su estado (entregado al transporte; sin ACK) figura en Mensajes y en el Registro.";
            }
            else _resultNote = "No se envió: " + r.Error;
            _resultAt = DateTime.UtcNow; UpdatePrep();
        }

        private void Note(string t) { _resultNote = t; _resultAt = DateTime.UtcNow; UpdatePrep(); }

        private const int TextCol = 4;
        private readonly Dictionary<int, List<RichRun>> _runs = new Dictionary<int, List<RichRun>>(); private bool _sizing;
        private static int PadX { get { return T.S(4); } }
        private static int PadY { get { return T.S(3); } }

        /// <summary>Columna «Texto»: el mensaje completo en varias lineas (sin recortes), enlaces http/https clicables con la misma apertura confirmada de Mensajes, y menu de copia.</summary>
        private void WireText()
        {
            _g.CellPainting += (s, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex != TextCol) return;
                e.Paint(e.CellBounds, DataGridViewPaintParts.All & ~DataGridViewPaintParts.ContentForeground);
                var runs = RunsFor(e.RowIndex, out _); bool sel = (e.State & DataGridViewElementStates.Selected) != 0; var color = sel ? e.CellStyle.SelectionForeColor : e.CellStyle.ForeColor;
                var state = e.Graphics.Save(); e.Graphics.SetClip(e.CellBounds);
                RichText.Draw(e.Graphics, runs, TextOrigin(e.CellBounds, runs), T.Ui, color, color);
                e.Graphics.Restore(state); e.Handled = true;
            };
            _g.ColumnWidthChanged += (s, e) => SizeRows();
            _g.CellMouseMove += (s, e) => _g.Cursor = LinkInCell(e.RowIndex, e.ColumnIndex, _g.PointToClient(Cursor.Position)).Length > 0 ? Cursors.Hand : Cursors.Default;
            _g.CellMouseLeave += (s, e) => _g.Cursor = Cursors.Default;
            _g.CellMouseClick += (s, e) => { if (e.Button != MouseButtons.Left) return; var u = LinkInCell(e.RowIndex, e.ColumnIndex, _g.PointToClient(Cursor.Position)); if (u.Length > 0) LinkSafe.Open(FindForm(), u); };
            _g.CellMouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.ColumnIndex < 0) return;
                _g.CurrentCell = _g.Rows[e.RowIndex].Cells[e.ColumnIndex]; UpdateButtons();
                var mn = new ContextMenuStrip { BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, ShowImageMargin = false }; LinkSafe.AddMenu(mn, FindForm(), CellText(e.RowIndex)); mn.Show(Cursor.Position);
            };
        }
        private static Point TextOrigin(Rectangle cell, List<RichRun> runs) { int h = runs.Count == 0 ? 0 : runs.Max(r => r.R.Bottom); return new Point(cell.X + PadX, cell.Y + Math.Max(PadY, (cell.Height - h) / 2)); }
        private string CellText(int row) { return Convert.ToString(_g.Rows[row].Cells[TextCol].Value) ?? ""; }
        private List<RichRun> RunsFor(int row, out int height)
        {
            var runs = RichText.Layout(CellText(row), T.Ui, _g.Columns[TextCol].Width - 2 * PadX - 2, out height); _runs[row] = runs; return runs;
        }
        private void SizeRows()
        {
            if (_sizing) return; _sizing = true;
            try { _runs.Clear(); for (int i = 0; i < _g.Rows.Count; i++) { RunsFor(i, out int h); int want = Math.Max(_g.RowTemplate.Height, h + 2 * PadY); if (_g.Rows[i].Height != want) _g.Rows[i].Height = want; } }
            finally { _sizing = false; }
        }
        private string LinkInCell(int row, int col, Point p)
        {
            if (row < 0 || col != TextCol || !_runs.TryGetValue(row, out var runs)) return "";
            var rc = _g.GetCellDisplayRectangle(col, row, false); return RichText.UrlAt(runs, TextOrigin(rc, runs), p);
        }
        // Pruebas: alto de una fila frente al normal, su texto completo y apertura por el primer enlace pintado.
        public int RowHeightOf(int row) { return _g.Rows[row].Height; }
        public int NormalRowHeight { get { return _g.RowTemplate.Height; } }
        public int RowOfText(string part) { for (int i = 0; i < _g.Rows.Count; i++) if (CellText(i).Contains(part)) return i; return -1; }
        public string ClickFirstLinkForTest(int row)
        {
            _g.FirstDisplayedScrollingRowIndex = row; _g.Refresh(); if (!_runs.TryGetValue(row, out var runs)) return ""; var r = runs.FirstOrDefault(x => x.Url.Length > 0); if (r == null) return "";
            var rc = _g.GetCellDisplayRectangle(TextCol, row, false); var o = TextOrigin(rc, _runs[row]); var u = LinkInCell(row, TextCol, new Point(o.X + r.R.X + 2, o.Y + r.R.Y + 2)); if (u.Length > 0) LinkSafe.Open(FindForm(), u); return u;
        }

        private void Col(string name, int w, string tip) { var c = new DataGridViewTextBoxColumn { HeaderText = name, Width = T.S(w), SortMode = DataGridViewColumnSortMode.NotSortable, ToolTipText = tip }; _g.Columns.Add(c); }
        private RegistryReader.BulletinRow Sel() { if (_g.CurrentRow == null || _g.CurrentRow.Tag == null) return null; long id = (long)_g.CurrentRow.Tag; return _rows.FirstOrDefault(x => x.Id == id); }
        private void UpdateButtons() { bool has = Sel() != null; _bReply.Enabled = _bReg.Enabled = _bMap.Enabled = has; foreach (var b in new[] { _bReply, _bReg, _bMap }) b.Invalidate(); }
        public void SetVisibleState(bool v) { _visible = v; if (v) { Reload(true); RefreshAvail(); } }
        public int RowCount { get { return _g.Rows.Count; } } public string SendReason { get { return _note.Text; } } public string Preview { get { return _prev.Text; } } public bool SendEnabled { get { return _bSend.Enabled; } } public string ResultText { get { return _note.Text; } } public void SendForTest() { DoSend(); } [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public string GroupText { get { return _group.Text; } set { _group.Text = value; } } [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public string PrepText { get { return _text.Text; } set { _text.Text = value; } }
        public void SelectFirst() { if (_g.Rows.Count > 0) { _g.ClearSelection(); _g.Rows[0].Selected = true; _g.CurrentCell = _g.Rows[0].Cells[0]; UpdateButtons(); } }
        public string ReplyTargetForTest() { var r = Sel(); return r == null ? "" : r.Source; }
        public void ReplyForTest() { _bReply.InvokeOnClick(); }

        /// <summary>Consulta SOLO LECTURA a las mismas tablas del Registro (receptions/packets); no crea otra fuente de eventos.</summary>
        public void Reload(bool force)
        {
            if (!_visible && !force) return; if (!force && DateTime.UtcNow < _next) return; _next = DateTime.UtcNow.AddSeconds(5);
            string db = DbPath(); if (string.IsNullOrEmpty(db)) return; long? n = null; List<RegistryReader.BulletinRow> rows = null;
            try { n = RegistryReader.BulletinCount(db); if (!force && n == _stamp) return; rows = RegistryReader.Bulletins(db, 0, 500); } catch (Exception) { }
            if (rows == null) { _count.Text = "No se pudo leer el historial local."; return; }
            _stamp = n ?? -1; _rows = rows; Fill();
        }

        private void Fill()
        {
            int f = Math.Max(0, _filter.SelectedIndex); IEnumerable<RegistryReader.BulletinRow> q = _rows;
            switch (f) { case 1: q = q.Where(r => r.Addressee == "CQ" || r.Addressee == "ALL" || r.Addressee == "QST"); break; case 2: q = q.Where(r => r.Addressee.StartsWith("BLN", StringComparison.Ordinal)); break; case 3: q = q.Where(r => r.Addressee.StartsWith("NWS", StringComparison.Ordinal)); break; case 4: q = q.Where(r => r.Medium == "RF"); break; case 5: q = q.Where(r => r.Medium != "RF"); break; }
            var list = q.ToList(); long keep = _g.CurrentRow != null && _g.CurrentRow.Tag != null ? (long)_g.CurrentRow.Tag : -1;
            _g.SuspendLayout(); _g.Rows.Clear();
            foreach (var r in list) { int i = _g.Rows.Add(DateTimeOffset.FromUnixTimeMilliseconds(r.AtMs).ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture), r.Medium == "RF" ? "RF" : "APRS-IS", r.Source, r.Addressee, r.Text, r.Path); _g.Rows[i].Tag = r.Id; if (r.Id == keep) { _g.Rows[i].Selected = true; _g.CurrentCell = _g.Rows[i].Cells[0]; } }
            SizeRows(); _g.ResumeLayout(); _empty.Visible = list.Count == 0; _count.Text = list.Count + (list.Count == 1 ? " mensaje general" : " mensajes generales") + (_rows.Count >= 500 ? " (últimos 500)" : "") + " · cada fila es una observación con su medio"; UpdateButtons();
        }

        private void LayoutAll()
        {
            int m = T.S(8), h = _top.Height; if (_top.Width < 100) return; _filter.SetBounds(m, (h - T.S(28)) / 2, T.S(150), T.S(28)); int x = _top.Width - m; foreach (var b in new[] { _bRefresh, _bMap, _bReg, _bReply }) { int w = Math.Max(T.S(80), TextRenderer.MeasureText(b.Text, T.Ui).Width + T.S(28)); x -= w; b.SetBounds(x, (h - T.S(28)) / 2, w, T.S(28)); x -= T.S(6); }
            _count.SetBounds(_filter.Right + m, 0, Math.Max(T.S(60), x - _filter.Right - m), h);
            int pw = _prep.Width; _head.SetBounds(m + T.S(4), T.S(8), Math.Max(T.S(100), pw - 2 * m - T.S(250)), T.S(16)); int bw = T.S(100); _bSend.SetBounds(pw - m - bw, T.S(30), bw, T.S(28)); _bCopy.SetBounds(_bSend.Left - T.S(6) - bw, T.S(30), bw, T.S(28)); _mode.SetBounds(pw - m - T.S(240), T.S(2), T.S(240), T.S(26)); _group.SetBounds(m, T.S(30), T.S(110), T.S(28)); int bx = m; _bln.SetBounds(bx, T.S(30), T.S(90), T.S(28)); bx = _bln.Right + T.S(6); _rep.SetBounds(bx, T.S(30), T.S(50), T.S(28)); _lRep.SetBounds(_rep.Right + T.S(3), T.S(30), T.S(40), T.S(28)); bx = _lRep.Right + T.S(4); _gap.SetBounds(bx, T.S(30), T.S(56), T.S(28)); _lGap.SetBounds(_gap.Right + T.S(3), T.S(30), T.S(64), T.S(28)); _via.SetBounds(_lGap.Right + T.S(6), T.S(30), T.S(100), T.S(28)); int tx0 = Mode == 2 ? _via.Right + T.S(6) : _group.Right + T.S(6); _text.SetBounds(tx0, T.S(30), Math.Max(T.S(100), _bCopy.Left - T.S(8) - tx0), T.S(28)); _chars.SetBounds(pw - m - T.S(90), T.S(62), T.S(90), T.S(14)); _prev.SetBounds(m + T.S(4), T.S(62), pw - 2 * m - T.S(100), T.S(16)); _note.SetBounds(m + T.S(4), T.S(82), pw - 2 * m, _prep.Height - T.S(86));
        }
        public string LayoutIssues() { var bad = new List<string>(); foreach (var (n, host) in new[] { ("barra", _top), ("preparar", _prep) }) foreach (Control c in host.Controls) if (c.Visible && (c.Left < 0 || c.Right > host.Width + 1 || c.Bottom > host.Height + 1)) bad.Add(n + ": " + c.GetType().Name + " fuera"); return string.Join("; ", bad); }
    }
}
