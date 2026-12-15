using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AprsStation.Core.Storage;
using AprsStation.Runtime;

namespace AprsStation.App
{
    /// <summary>Elemento de la actividad unificada: una recepcion (RF, APRS-IS o ambos) o una transmision local. Solo es una proyeccion de los datos existentes (lista RX en memoria + tx_log de SQLite).</summary>
    internal sealed class ActItem
    {
        public DateTime Time; public bool IsTx; public string Medium = "RF", Call = "", Type = "", Via = "", Level = "", Status = "", Content = "", Key = ""; public Color StatusColor = T.Muted; public int Receptions = 1;
        public string Error = "", Symbol = ""; public Func<string> Detail = () => ""; public object Tag;
    }

    /// <summary>«Actividad»: vista UNICA de lo recibido (RF y APRS-IS) y lo transmitido por radio. Cronologica general (predeterminada) o agrupada por indicativo/SSID (expandible); filtros Todas/RX/TX, periodo, tipo, medio y resultado de TX.
    /// Lo recibido llega de la lista de actividad existente; lo transmitido se lee SOLO de SQLite (<c>tx_log</c>, solo lectura). «Completada» = ESTA aplicacion entrego el audio y libero el PTT; nunca que otra estacion lo recibiera.</summary>
    internal sealed class ActivityView : Control
    {
        private readonly DataGridView _grid = Ui.Grid();
        private readonly TextBox _detail = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = T.Panel, ForeColor = T.Text, BorderStyle = BorderStyle.None, Font = T.Mono };
        private readonly Panel _bar = new Panel { BackColor = T.Panel }, _bar2 = new Panel { BackColor = T.Panel }, _detailWrap = new Panel { BackColor = T.Panel };
        private readonly FlatBtn[] _kind = new FlatBtn[3], _mode = new FlatBtn[3];
        private readonly Label _lbl = new Label { Text = "Buscar", ForeColor = T.Muted, Font = T.Small, BackColor = Color.Transparent, TextAlign = ContentAlignment.MiddleLeft };
        private readonly TextBox _search = new TextBox { MaxLength = 40, BackColor = T.Panel, ForeColor = T.Text, BorderStyle = BorderStyle.FixedSingle, Font = T.Mono };
        private readonly ThemedChoice _period = new ThemedChoice(), _type = new ThemedChoice(), _medium = new ThemedChoice(), _result = new ThemedChoice();
        private readonly Label _info = new Label { ForeColor = T.Muted, Font = T.Small, BackColor = Color.Transparent, TextAlign = ContentAlignment.MiddleRight };
        private readonly Label _empty = Ui.Message("Aún no hay actividad.");
        private static readonly string[] Types = { "Todos los tipos", "Posición", "Estado", "Mensaje", "Objeto", "Ítem", "Mic-E", "Telemetría", "Clima", "Tercero", "Otro" };
        private List<TxRow> _txRows = new List<TxRow>(); private Dictionary<string, List<TxObservation>> _obs = new Dictionary<string, List<TxObservation>>();
        private (long Count, long Updated)? _stamp; private long _rxVer = -1; private bool _loading, _dirty = true;
        private readonly HashSet<string> _open = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private int _kindSel, _modeSel;                  // 0 Todas / 1 RX / 2 TX ; 0 cronologica / 1 agrupada

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string> DbPath { get; set; } = () => "";
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<List<ActItem>> RxSource { get; set; } = () => new List<ActItem>();
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<long> RxVersion { get; set; } = () => 0;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<string> OpenStation { get; set; }

        private bool _compact;
        /// <summary>Selecciona una fila (solo en compacto: la lista del Resumen) / abre una fila en la vista completa de Actividad (doble clic o Intro).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<ActItem> ItemSelected { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<ActItem> ItemOpened { get; set; }
        /// <summary>Modo compacto del Resumen: solo la tabla cronologica reciente (RX + TX), sin barras de filtros ni panel de detalle; el detalle esta en Actividad.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool Compact
        {
            get { return _compact; }
            set { _compact = value; _bar.Visible = _bar2.Visible = _detailWrap.Visible = !value; _grid.Columns[5].Visible = _grid.Columns[6].Visible = !value; if (value) { _kindSel = 0; _modeSel = 0; } Reload(); }
        }
        public ActItem SelectedItem { get { return _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0].Tag as ActItem : null; } }

        public ActivityView()
        {
            BackColor = T.Panel;
            string[] kn = { "Todas", "RX", "TX" }, mn = { "Cronológica", "Por indicativo", "Por medio y tipo" };
            for (int i = 0; i < 3; i++) { int k = i; _kind[i] = Seg(kn[i], () => SetKind(k)); }
            for (int i = 0; i < 3; i++) { int k = i; _mode[i] = Seg(mn[i], () => SetMode(k)); }
            new ToolTip().SetToolTip(_kind[0], "Vista general: lo recibido (RF y APRS-IS) y lo transmitido por radio, en orden cronológico");
            _period.SetItems("Todo el historial", "Última hora", "Hoy", "Últimas 24 h", "Últimos 7 días"); _type.SetItems(Types);
            _medium.SetItems("Todos los medios", "RF", "APRS-IS", "Transmisión local"); _result.SetItems("Todos los resultados TX", "Completadas", "Canceladas", "Fallidas", "Rechazadas", "En curso");
            _period.SelectedIndex = 0; _type.SelectedIndex = 0; _medium.SelectedIndex = 0; _result.SelectedIndex = 0;
            Col("Hora local", 132); Col("Dir.", 44); Col("Medio", 92); Col("Indicativo", 118); Col("Tipo", 78); Col("Oído / ruta", 130); Col("Nivel / PTT", 66); Col("Estado", 200); Col("Contenido", 200, true);
            _grid.Columns[1].ToolTipText = "RX = recibido · TX = transmitido por este equipo"; _grid.Columns[2].ToolTipText = "RF = recibido por radio · APRS-IS = recibido por Internet · TX local = transmitido por la radio de esta estación";
            _grid.Columns[7].ToolTipText = "RX: recorrido RF → APRS-IS. TX: completada = el audio se entregó y el PTT se liberó EN ESTE EQUIPO; NO significa que otra estación lo recibiera";
            _grid.SelectionChanged += (s, e) => { ShowDetail(); if (!_loading && ItemSelected != null && SelectedItem != null) ItemSelected(SelectedItem); }; _grid.CellClick += (s, e) => { if (e.RowIndex >= 0) ToggleIfGroup(e.RowIndex); };
            _grid.CellDoubleClick += (s, e) => { if (e.RowIndex < 0 || !(_grid.Rows[e.RowIndex].Tag is ActItem a)) return; if (_compact) { if (ItemOpened != null) ItemOpened(a); } else if (!a.IsTx && OpenStation != null) OpenStation(a.Call); };
            _grid.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter && _compact && SelectedItem != null && ItemOpened != null) { ItemOpened(SelectedItem); e.Handled = true; } else if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) && _grid.CurrentRow != null && _modeSel >= 1) { ToggleIfGroup(_grid.CurrentRow.Index); e.Handled = true; } };
            _bar.Controls.AddRange(new Control[] { _kind[0], _kind[1], _kind[2], _mode[0], _mode[1], _lbl, _search, _info });
            _bar2.Controls.AddRange(new Control[] { _period, _type, _medium, _result });
            _detailWrap.Padding = new Padding(T.S(8), T.S(6), 0, 0); _detailWrap.Controls.Add(_detail); _detail.Dock = DockStyle.Fill;
            _bar.Dock = DockStyle.Top; _bar.Height = T.S(36); _bar2.Dock = DockStyle.Top; _bar2.Height = T.S(32); _detailWrap.Dock = DockStyle.Bottom; _detailWrap.Height = T.S(240);
            Controls.Add(_grid); Controls.Add(_empty); Controls.Add(_detailWrap); Controls.Add(_bar2); Controls.Add(_bar);
            _grid.BringToFront(); _empty.BringToFront();
            _bar.Resize += (s, e) => LayoutBars(); _bar2.Resize += (s, e) => LayoutBars();
            Resize += (s, e) => _detailWrap.Height = Math.Max(T.S(170), Math.Min(T.S(300), Height * 36 / 100));
            _search.TextChanged += (s, e) => Reload(); EventHandler ch = (s, e) => { UpdateFilterState(); Reload(); }; _period.SelectedIndexChanged += ch; _type.SelectedIndexChanged += ch; _medium.SelectedIndexChanged += ch; _result.SelectedIndexChanged += ch;
            Paint2(); UpdateFilterState(); LayoutBars(); ShowDetail();
        }

        private FlatBtn Seg(string text, Action a) { var b = new FlatBtn { Plain = true, Text = text, MinW = 56, Font = T.Small }; b.Click += (s, e) => a(); return b; }
        private void Col(string title, int w, bool fill = false)
        {
            int need = TextRenderer.MeasureText(title, _grid.ColumnHeadersDefaultCellStyle.Font ?? _grid.Font).Width + T.S(14); int cw = Math.Max(T.S(w), need);
            var c = new DataGridViewTextBoxColumn { HeaderText = title, Width = cw, SortMode = DataGridViewColumnSortMode.NotSortable };
            if (fill) { c.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; c.MinimumWidth = cw; }
            _grid.Columns.Add(c);
        }

        private void Paint2() { for (int i = 0; i < 3; i++) { _kind[i].Fill = i == _kindSel ? T.Sel : Color.Empty; _kind[i].Invalidate(); } for (int i = 0; i < 3; i++) { _mode[i].Fill = i == _modeSel ? T.Sel : Color.Empty; _mode[i].Invalidate(); } }

        private void LayoutBars()
        {
            int w = _bar.Width, m = T.S(6), h = T.S(24), y = T.S(6), x = m;
            foreach (var b in _kind) { b.SetBounds(x, y, Math.Max(T.S(56), b.Width), h); x += b.Width + T.S(2); }
            x += T.S(10); foreach (var b in _mode) { b.SetBounds(x, y, Math.Max(T.S(96), b.Width), h); x += b.Width + T.S(2); }
            x += T.S(10); _lbl.SetBounds(x, y + 1, T.S(48), h - 2); _search.SetBounds(x + T.S(48), y, T.S(150), h - 2); x += T.S(48 + 150) + m;
            _info.SetBounds(x, y, Math.Max(T.S(60), w - x - m), h);
            int w2 = _bar2.Width, cw = Math.Max(T.S(120), (w2 - m * 5) / 4), y2 = T.S(5), x2 = m;
            foreach (var c in new Control[] { _period, _type, _medium, _result }) { c.SetBounds(x2, y2, cw, T.S(22)); x2 += cw + m; }
        }

        private void UpdateFilterState() { _result.Enabled = _kindSel != 1; _result.Invalidate(); }

        public void SetKind(int k) { if (k == _kindSel) return; _kindSel = k; Paint2(); UpdateFilterState(); Reload(); }
        public void SetMode(int m) { if (m == _modeSel) return; _modeSel = m; Paint2(); Reload(); }
        public int Kind => _kindSel;
        public int ModeSel => _modeSel;

        private DateTime? SinceLocal()
        {
            var now = DateTime.Now; switch (_period.SelectedIndex) { case 1: return now.AddHours(-1); case 2: return now.Date; case 3: return now.AddHours(-24); case 4: return now.AddDays(-7); default: return null; }
        }

        private TxQuery Query()
        {
            var now = DateTime.UtcNow; long? from = _period.SelectedIndex switch
            {
                1 => new DateTimeOffset(now.AddHours(-1)).ToUnixTimeMilliseconds(),
                2 => new DateTimeOffset(DateTime.Today.ToUniversalTime()).ToUnixTimeMilliseconds(),
                3 => new DateTimeOffset(now.AddHours(-24)).ToUnixTimeMilliseconds(),
                4 => new DateTimeOffset(now.AddDays(-7)).ToUnixTimeMilliseconds(),
                _ => (long?)null
            };
            string kind = _type.SelectedIndex <= 0 ? null : _type.SelectedIndex == Types.Length - 1 ? null : Types[_type.SelectedIndex];
            string res = _result.SelectedIndex switch { 1 => "completada", 2 => "cancelada", 3 => "fallida", 4 => "rechazada", 5 => "en curso", _ => null };
            return new TxQuery(FromMs: from, Kind: kind, Result: res, Text: _search.Text.Trim().Length == 0 ? null : _search.Text.Trim(), Limit: 500);
        }

        private bool Filtered => _search.Text.Trim().Length > 0 || _period.SelectedIndex > 0 || _type.SelectedIndex > 0 || _medium.SelectedIndex > 0 || _result.SelectedIndex > 0;

        /// <summary>Vuelve a leer TX de la base con los filtros actuales y reconstruye la lista (conserva la seleccion por clave).</summary>
        public void Reload() { if (_loading) return; _dirty = true; Rebuild(true); }

        /// <summary>Refresco automatico: solo reconstruye si cambio la lista RX en memoria o la marca de cambios de tx_log.</summary>
        public bool PollChanges()
        {
            var st = HistoryReader.TxStamp(DbPath()); long v = RxVersion();
            if (!_dirty && st.Equals(_stamp) && v == _rxVer) return false; Rebuild(!st.Equals(_stamp) || _dirty); return true;
        }

        private static string MediumOf(ActItem a) => a.IsTx ? "TX local" : a.Medium;

        private void Rebuild(bool readTx)
        {
            if (_loading) return; _loading = true;
            try
            {
                string db = DbPath(); string selected = SelectedKey();
                if (readTx || _dirty)
                {
                    var rows = _kindSel == 1 ? new List<TxRow>() : HistoryReader.Tx(db, Query()); _stamp = HistoryReader.TxStamp(db);
                    if (rows != null && _type.SelectedIndex == Types.Length - 1) rows = rows.Where(r => r.PacketType.StartsWith("Otro")).ToList();
                    _txRows = rows ?? new List<TxRow>(); _obs = _kindSel == 1 ? new Dictionary<string, List<TxObservation>>() : HistoryReader.TxObservations(db, _txRows) ?? new Dictionary<string, List<TxObservation>>();
                    _txNull = rows == null && _kindSel != 1;
                }
                _rxVer = RxVersion(); _dirty = false;
                var items = Gather(); _items = items;
                _grid.SuspendLayout(); _grid.Rows.Clear();
                if (_modeSel == 0) foreach (var a in items) AddRow(a, false);
                else if (_modeSel == 1) foreach (var g in Groups(items)) { AddGroupRow(g); if (_open.Contains(g.Key)) foreach (var a in g.Items) AddRow(a, true); }
                else AddTree(items);
                _grid.ResumeLayout();
                int rx = items.Count(a => !a.IsTx), tx = items.Count - rx;
                _info.Text = items.Count + (items.Count == 1 ? " elemento" : " elementos") + " · RX " + rx + " · TX " + tx + (_modeSel == 1 ? " · " + _groups + " indicativos" : _modeSel == 2 ? " · " + string.Join(" · ", TreeSummary(items)) : "");
                _empty.Text = _txNull && _kindSel == 2 ? "No se puede leer el historial de TX (base ausente o anterior a esta versión)." : Filtered ? "Nada coincide con los filtros." : _kindSel == 2 ? "Aún no se ha transmitido ningún paquete por radio." : _kindSel == 1 ? "Aún no se ha recibido ningún paquete." : "Aún no hay actividad.";
                _empty.Visible = _grid.Rows.Count == 0; _grid.Visible = !_empty.Visible;
                if (!SelectByKey(selected) && _grid.Rows.Count > 0) { _grid.ClearSelection(); _grid.Rows[0].Selected = true; }
                ShowDetail();
            }
            finally { _loading = false; }
        }

        private bool _txNull; private List<ActItem> _items = new List<ActItem>(); private int _groups;

        private List<ActItem> Gather()
        {
            var list = new List<ActItem>(); string txt = _search.Text.Trim(); var since = SinceLocal();
            if (_kindSel != 2 && _result.SelectedIndex == 0)
                foreach (var a in RxSource())
                {
                    if (since.HasValue && a.Time < since.Value) continue; if (txt.Length > 0 && a.Call.IndexOf(txt, StringComparison.OrdinalIgnoreCase) < 0 && a.Content.IndexOf(txt, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (_type.SelectedIndex > 0 && !(_type.SelectedIndex == Types.Length - 1 ? !Types.Take(Types.Length - 1).Contains(a.Type) : a.Type == Types[_type.SelectedIndex])) continue;
                    list.Add(a);
                }
            if (_kindSel != 1)
                foreach (var r in _txRows)
                {
                    var ob = ObsOf(r);
                    list.Add(new ActItem
                    {
                        IsTx = true, Medium = r.Kind == "Digipeat" ? "Digipeater" : "TX local", Time = Local(r.RequestedMs ?? r.UpdatedMs), Call = r.Source, Type = r.PacketType, Via = r.Dest + (r.Via.Length > 0 ? "," + r.Via : ""), Level = r.KeyedSeconds is double k ? k.ToString("0.0", CultureInfo.InvariantCulture) + " s" : "—",
                        Status = StageGlyph(r) + (r.Kind != "Digipeat" ? r.Result : r.Stage == "finished" ? "retransmitida" : r.Detail.Contains("caducada") ? "caducada" : r.Result) + (r.Stage == "finished" && ob.Any(o => o.External) ? " · ✔ " + TxText.Confirmations(r, ob) : "") + (r.IsHistorical ? " (histórico)" : r.Simulated ? " (simulado)" : ""),
                        StatusColor = StateColor(r), Content = r.Content, Key = "tx:" + r.OpId, Tag = r, Detail = () => TxText.Describe(r, ob)
                    });
                }
            int m = _medium.SelectedIndex;
            if (m > 0) list = list.Where(a => m == 3 ? a.IsTx : !a.IsTx && (m == 1 ? a.Medium.Contains("RF") : a.Medium.Contains("APRS-IS"))).ToList();
            list.Sort((a, b) => b.Time.CompareTo(a.Time)); int cap = _compact ? 120 : 1000; if (list.Count > cap) list.RemoveRange(cap, list.Count - cap);
            return list;
        }

        private sealed class Grp { public string Key; public List<ActItem> Items = new List<ActItem>(); }
        private List<Grp> Groups(List<ActItem> items)
        {
            var d = new Dictionary<string, Grp>(StringComparer.OrdinalIgnoreCase); var order = new List<Grp>();
            foreach (var a in items) { if (!d.TryGetValue(a.Call, out var g)) { g = new Grp { Key = a.Call }; d[a.Call] = g; order.Add(g); } g.Items.Add(a); }
            _groups = order.Count; return order;                    // items ya vienen del mas reciente al mas antiguo: los grupos quedan por ultima actividad
        }

        private void AddGroupRow(Grp g)
        {
            int rx = g.Items.Count(a => !a.IsTx), tx = g.Items.Count - rx; var last = g.Items[0]; var media = g.Items.Select(MediumOf).Distinct().ToList();
            int i = _grid.Rows.Add(); var r = _grid.Rows[i]; r.Tag = new GroupTag { Key = g.Key, Items = g.Items }; var c = r.Cells;
            c[0].Value = last.Time.ToString("yyyy-MM-dd HH:mm:ss"); c[1].Value = ""; c[2].Value = string.Join(" · ", media); c[3].Value = (_open.Contains(g.Key) ? "▾ " : "▸ ") + g.Key; c[4].Value = last.Type; c[5].Value = "RX " + rx + " · TX " + tx; c[6].Value = ""; c[7].Value = ""; c[8].Value = last.Content;
            r.DefaultCellStyle.BackColor = T.Head; r.DefaultCellStyle.Font = T.UiB;
        }

        private sealed class GroupTag { public string Key; public List<ActItem> Items; }

        private void AddRow(ActItem a, bool child, int depth = 1)
        {
            int i = _grid.Rows.Add(); var r = _grid.Rows[i]; r.Tag = a; var c = r.Cells;
            c[0].Value = a.Time.ToString("yyyy-MM-dd HH:mm:ss"); c[1].Value = a.IsTx ? "TX" : "RX"; c[2].Value = MediumOf(a); c[3].Value = (child ? new string(' ', 4 + depth * 3) : "") + a.Call; c[4].Value = a.Type; c[5].Value = a.Via; c[6].Value = a.Level; c[7].Value = a.Status; c[8].Value = a.Content;
            c[7].Style.ForeColor = a.StatusColor; c[1].Style.ForeColor = a.IsTx ? T.Warn : T.Accent;
            c[2].Style.ForeColor = a.IsTx ? T.Warn : a.Medium == "APRS-IS" ? T.Muted : T.Text; if (a.Error.Length > 0) { c[7].Value = "⚠ " + a.Error; c[7].Style.ForeColor = T.Bad; }
        }

        private void ToggleIfGroup(int row)
        {
            if (_modeSel == 2 && row >= 0 && row < _grid.Rows.Count && _grid.Rows[row].Tag is TreeTag tt) { if (!_closedT.Remove(tt.Path)) _closedT.Add(tt.Path); string tk = "t:" + tt.Path; Rebuild(false); SelectByKey(tk); return; }
            if (_modeSel != 1 || row < 0 || row >= _grid.Rows.Count || !(_grid.Rows[row].Tag is GroupTag g)) return;
            if (!_open.Remove(g.Key)) _open.Add(g.Key); string key = "g:" + g.Key; Rebuild(false); SelectByKey(key);
        }


        // ---- «Por medio y tipo»: Radio (RF) y APRS-IS (cada uno con Posición, Otros reportes y Meteorología), lo transmitido por esta estación y, aparte, los errores de paquetes
        internal const string GRf = "Radio (RF)", GIs = "APRS-IS", GTx = "Transmitido (TX local)", GErr = "Errores de paquetes", GNone = "Procedencia no registrada", CPos = "Posición", COth = "Otros reportes", CWx = "Meteorología";
        private readonly HashSet<string> _closedT = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Categoria de un reporte: Meteorologia (DTI «_» o simbolo de estacion meteorologica «_»), Posicion (con posicion: sin comprimir, comprimida o Mic-E) y Otros reportes (mensajes, estado, objetos, telemetria, ...).</summary>
        internal static string Category(ActItem a)
        {
            if (a.Type == "Clima" || (a.Symbol.Length == 2 && a.Symbol[1] == '_')) return CWx;
            return a.Type == "Posición" || a.Type == "Mic-E" ? CPos : COth;
        }

        /// <summary>Grupos de PROCEDENCIA REGISTRADA de un elemento: RF y/o APRS-IS segun lo guardado de cada paquete (un paquete oido por ambos medios aparece en los dos), «Procedencia no registrada» si no consta, TX local para lo transmitido. Los errores van solo en su grupo propio.</summary>
        internal static IEnumerable<string> GroupsOf(ActItem a)
        {
            if (a.IsTx) { yield return GTx; yield break; }
            if (a.Error.Length > 0) { yield return GErr; yield break; }
            bool rf = a.Medium.Contains("RF"), isn = a.Medium.Contains("APRS-IS"); if (rf) yield return GRf; if (isn) yield return GIs; if (!rf && !isn) yield return GNone;
        }

        private sealed class TreeTag { public string Path = ""; public int Level; public List<ActItem> Items = new List<ActItem>(); }

        private void AddTree(List<ActItem> items)
        {
            string[] order = { GRf, GIs, GTx, GNone, GErr }; string[] cats = { CPos, COth, CWx };
            foreach (var g in order)
            {
                var gi = items.Where(a => GroupsOf(a).Contains(g)).ToList(); if (gi.Count == 0 && g != GRf && g != GIs) continue;
                AddTreeRow(g, 0, gi); if (_closedT.Contains(g)) continue;
                if (g == GRf || g == GIs || g == GNone)
                    foreach (var c in cats) { var ci = gi.Where(a => Category(a) == c).ToList(); string path = g + "/" + c; AddTreeRow(path, 1, ci); if (!_closedT.Contains(path)) foreach (var a in ci) AddRow(a, true, 2); }
                else foreach (var a in gi) AddRow(a, true, 1);
            }
        }

        private void AddTreeRow(string path, int level, List<ActItem> its)
        {
            int i = _grid.Rows.Add(); var r = _grid.Rows[i]; var tag = new TreeTag { Path = path, Level = level, Items = its }; r.Tag = tag; var c = r.Cells;
            string label = path.Contains('/') ? path.Substring(path.LastIndexOf('/') + 1) : path; bool open = !_closedT.Contains(path);
            c[0].Value = its.Count > 0 ? its[0].Time.ToString("yyyy-MM-dd HH:mm:ss") : ""; c[1].Value = ""; c[2].Value = ""; c[3].Value = new string(' ', level * 4) + (open ? "▾ " : "▸ ") + label; c[4].Value = "";
            c[5].Value = its.Count + (its.Count == 1 ? " elemento" : " elementos"); c[6].Value = ""; c[7].Value = ""; c[8].Value = path == GErr ? "paquetes reparados, vacíos o con posición ilegible" : "";
            r.DefaultCellStyle.BackColor = level == 0 ? T.Head : T.Panel; r.DefaultCellStyle.Font = level == 0 ? T.UiB : T.Ui; if (path == GErr) c[3].Style.ForeColor = T.Bad;
        }

        private static string TreeNote(TreeTag t)
        {
            switch (t.Path.Split('/')[0])
            {
                case GRf: return "Procedencia registrada de cada paquete: recibido por radio (Dire Wolf o TNC). Un paquete oído también por APRS-IS aparece en los dos grupos.";
                case GIs: return "Procedencia registrada de cada paquete: recibido de APRS-IS. Un paquete oído también por RF aparece en los dos grupos.";
                case GTx: return "Transmitido por la radio de esta estación (registro tx_log).";
                case GErr: return "Paquetes con error visible: bits reparados por FEC, paquetes vacíos o con un DTI de posición cuya posición no se pudo leer. No se repiten en los otros grupos.";
                default: return "Paquetes sin procedencia registrada (no se infiere ninguna).";
            }
        }

        private List<string> TreeSummary(List<ActItem> items)
        {
            var l = new List<string>(); foreach (var g in new[] { GRf, GIs, GTx, GErr }) { int n = items.Count(a => GroupsOf(a).Contains(g)); if (n > 0 || g == GRf || g == GIs) l.Add(g + " " + n); } return l;
        }

        private static DateTime Local(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        /// <summary>Estado de una emision: «▶ en curso» (al aire, rojo) frente a «✔ completada» (finalizada, verde), «✖ fallida», «■ cancelada», «⊘ rechazada». «Habilitada» (lista, sin emitir) es otro estado: indicador verde de la barra inferior.</summary>
        private static string StageGlyph(TxRow r) => r.Stage switch { "finished" => "✔ ", "cancelled" => "■ ", "failed" => "✖ ", "refused" => "⊘ ", _ => "▶ " };
        private static Color StateColor(TxRow r) => r.Stage switch { "finished" => T.Ok, "cancelled" => T.Warn, "failed" => T.Bad, "refused" => T.Muted, _ => T.Bad };
        private List<TxObservation> ObsOf(TxRow r) { List<TxObservation> l; return _obs.TryGetValue(r.OpId, out l) ? l : new List<TxObservation>(); }

        private string SelectedKey()
        {
            if (_grid.SelectedRows.Count == 0) return null; var t = _grid.SelectedRows[0].Tag; return t is ActItem a ? a.Key : t is GroupTag g ? "g:" + g.Key : t is TreeTag tt ? "t:" + tt.Path : null;
        }
        private bool SelectByKey(string key)
        {
            if (key == null) return false;
            foreach (DataGridViewRow r in _grid.Rows) { string k = r.Tag is ActItem a ? a.Key : r.Tag is GroupTag g ? "g:" + g.Key : r.Tag is TreeTag tt ? "t:" + tt.Path : null; if (k == key) { _grid.ClearSelection(); r.Selected = true; if (r.Index >= 0 && !_loading) _grid.CurrentCell = r.Cells[0]; return true; } }
            return false;
        }

        private void ShowDetail()
        {
            if (_grid.SelectedRows.Count == 0) { _detail.Text = "Seleccione un elemento para ver su detalle."; return; }
            var t = _grid.SelectedRows[0].Tag;
            if (t is ActItem a) _detail.Text = a.Detail();
            else if (t is GroupTag g)
            {
                int rx = g.Items.Count(x => !x.IsTx), tx = g.Items.Count - rx; var sb = new StringBuilder();
                sb.AppendLine(g.Key + " — " + g.Items.Count + " elementos: " + rx + " recibidos y " + tx + " transmitidos (de la lista mostrada)");
                foreach (var m in g.Items.GroupBy(MediumOf)) sb.AppendLine("  " + m.Key + ": " + m.Count());
                sb.AppendLine("Primero: " + g.Items.Last().Time.ToString("yyyy-MM-dd HH:mm:ss") + " · último: " + g.Items[0].Time.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.Append(_open.Contains(g.Key) ? "Pulse Intro o haga clic para contraer." : "Pulse Intro o haga clic para expandir.");
                _detail.Text = sb.ToString();
            }
            else if (t is TreeTag tr)
            {
                var sb = new StringBuilder(); sb.AppendLine(tr.Path.Replace("/", " › ") + " — " + tr.Items.Count + (tr.Items.Count == 1 ? " elemento" : " elementos") + " (de la lista mostrada)");
                if (tr.Level == 0) foreach (var c in tr.Items.GroupBy(Category)) sb.AppendLine("  " + c.Key + ": " + c.Count());
                if (tr.Items.Count > 0) sb.AppendLine("Primero: " + tr.Items.Last().Time.ToString("yyyy-MM-dd HH:mm:ss") + " · último: " + tr.Items[0].Time.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine(TreeNote(tr)); sb.Append(_closedT.Contains(tr.Path) ? "Pulse Intro o haga clic para expandir." : "Pulse Intro o haga clic para contraer.");
                _detail.Text = sb.ToString();
            }
            else return;
            _detail.SelectionStart = 0; _detail.SelectionLength = 0; _detail.ScrollToCaret();
        }

        // ---- ganchos para las autopruebas
        public int RowCount { get { return _grid.Rows.Count; } }
        public string DetailText { get { return _detail.Text; } }
        public string InfoText { get { return _info.Text; } }
        public string EmptyText { get { return _grid.Rows.Count == 0 ? _empty.Text : ""; } }
        public string RowText(int i) { var c = _grid.Rows[i].Cells; return string.Join(" | ", c.Cast<DataGridViewCell>().Select(x => Convert.ToString(x.Value))); }
        public void SelectRow(int i) { _grid.ClearSelection(); _grid.Rows[i].Selected = true; ShowDetail(); }
        public bool Select(string key) { return SelectByKey(key); }
        public void ToggleRow(int i) { ToggleIfGroup(i); }
        public string RowTextAll() { return string.Join("\n", Enumerable.Range(0, _grid.Rows.Count).Select(RowText)); }
        public bool RowIsTree(int i) { return _grid.Rows[i].Tag is TreeTag; }
        public void SetFilters(int period, int type, int result, string text) { _loading = true; _period.SelectedIndex = period; _type.SelectedIndex = type; _result.SelectedIndex = result; _search.Text = text ?? ""; _loading = false; Reload(); }
    }

    /// <summary>Textos del detalle de una transmision y de su seguimiento en APRS-IS. Los valores no registrados se rotulan «desconocido»: nada se inventa.</summary>
    internal static class TxText
    {
        private static DateTime Local(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        private static string T2(long? ms) => ms is long m ? DateTimeOffset.FromUnixTimeMilliseconds(m).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " UTC · " + Local(m).ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " local" : "desconocido";
        private static string U(object v, string suffix = "") => v == null ? "desconocido" : Convert.ToString(v, CultureInfo.InvariantCulture) + suffix;

        internal static string Describe(TxRow r, IReadOnlyList<TxObservation> obs = null)
        {
            var sb = new StringBuilder();
            sb.AppendLine(r.Frame.Length > 0 ? r.Frame : "(sin trama registrada)");
            sb.AppendLine("Resultado: " + r.Result.ToUpperInvariant() + " — " + (r.Stage == "finished" ? "el audio se entregó al dispositivo y el PTT se liberó (finalizada LOCALMENTE; no implica que otra estación la recibiera)"
                : r.Stage == "cancelled" ? "cancelada o abandonada antes de completarse" : r.Stage == "failed" ? "terminó con error" : r.Stage == "refused" ? "rechazada antes de emitir: NO se transmitió nada" : "en curso (última etapa: " + r.Stage + ")"));
            sb.AppendLine("Operación: " + r.OpId + " · registro " + (r.IsHistorical ? "HISTÓRICO (recuperado del registro de texto)" : r.Simulated ? "en vivo (transporte SIMULADO: no se emitió RF)" : "en vivo") + " · origen de la solicitud: " + (r.Kind.Length > 0 ? r.Kind : "desconocido") + (r.Description.Length > 0 ? " (" + r.Description + ")" : ""));
            sb.AppendLine("Origen > destino: " + r.Source + " > " + r.Dest + " · ruta/digipetidores: " + (r.Via.Length > 0 ? r.Via : "directa (ninguno)") + " · tipo: " + r.PacketType);
            sb.AppendLine("Contenido: " + r.Content);
            sb.AppendLine("Solicitada:        " + T2(r.RequestedMs));
            sb.AppendLine("Inicio (PTT):      " + T2(r.PttOnMs));
            sb.AppendLine("Audio entregado:   " + T2(r.AudioStartMs) + (r.AudioEndMs != null ? "  → fin del audio: " + T2(r.AudioEndMs) : ""));
            sb.AppendLine("Finalizada:        " + T2(r.EndedMs));
            sb.AppendLine("Duración: PTT activo " + (r.KeyedSeconds is double k ? k.ToString("0.00", CultureInfo.InvariantCulture) + " s" : "desconocida") + " · audio " + (r.AudioSeconds is double a ? a.ToString("0.00", CultureInfo.InvariantCulture) + " s" : "desconocida") + (r.PlannedMs is long p ? " · prevista " + (p / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " s" : ""));
            sb.AppendLine("Radio: " + U(r.FrequencyMhz == null ? null : (object)r.FrequencyMhz.Value.ToString("0.0000", CultureInfo.InvariantCulture), " MHz") + " · audio TX: " + U(r.AudioDevice) + (r.AudioChannel != null ? ", canal " + r.AudioChannel : "") + " · nivel AFSK: " + U(r.LevelPercent, r.LevelPercent == null ? "" : " %"));
            sb.AppendLine("PTT: " + (r.PttMethod == null ? "desconocido" : r.PttMethod + " en " + U(r.PttPort) + (r.PttInvert == true ? ", polaridad invertida" : r.PttInvert == false ? ", polaridad normal" : "")) + " · resultado del PTT: " + U(r.PttResult));
            sb.AppendLine("Resultado del audio: " + U(r.AudioResult));
            sb.AppendLine("Detalle / errores: " + (r.Detail.Length > 0 ? r.Detail : "ninguno"));
            if (r.Unknown.Length > 0) sb.AppendLine("Campos no recuperables de esta operación histórica: " + r.Unknown);
            sb.AppendLine(Tracking(r, obs));
            return sb.ToString().TrimEnd();
        }

        /// <summary>Resumen corto de la evidencia externa: en una emision propia, primero quien la repitio (oida por radio) y aparte los iGates de APRS-IS.</summary>
        internal static string Confirmations(TxRow r, IReadOnlyList<TxObservation> ob)
        {
            var ext = ob.Where(o => o.External).ToList();
            if (r.Kind == "Digipeat") return ext.Count + (ext.Count == 1 ? " receptor" : " receptores");
            var radio = ext.Where(o => o.ByRadio).Select(o => o.Igate).Distinct().ToList(); int ig = ext.Count(o => !o.ByRadio);
            return string.Join(" · ", new[] { radio.Count > 0 ? "repetida por " + string.Join(", ", radio) : "", ig > 0 ? ig + (ig == 1 ? " iGate" : " iGates") : "" }.Where(x => x.Length > 0));
        }

        internal static string Tracking(TxRow r, IReadOnlyList<TxObservation> obs)
        {
            if (r.Stage != "finished") return "Seguimiento en APRS-IS: no aplica (la emisión no se completó).";
            if (obs == null || obs.Count == 0) return "Seguimiento (radio y APRS-IS): SIN observaciones. Solo consta lo que esta estación oye repetido y lo que sus conexiones APRS-IS le entregan: no significa que nadie lo recibiera.";
            var sb = new StringBuilder("Seguimiento: " + obs.Count + (obs.Count == 1 ? " observación" : " observaciones") + " del mismo paquete (origen, destino e información idénticos):");
            foreach (var o in obs)
                sb.Append("\r\n  · " + o.AtUtc.LocalDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " (+" + o.DelaySeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s tras el fin) · "
                    + (o.ByRadio ? "oída de vuelta por radio: la repitió " + o.Igate : o.Igate.Length == 0 ? "sin estación tras la «q» (no es confirmación externa)" : (o.External ? "iGate receptor " : o.ViaRfIgate ? (TxObservation.SameStation(o.Igate, o.Own) ? "iGate PROPIO (no es confirmación externa) " : "observación AMBIGUA, no acredita recepción RF (ruta de Internet o nombre que no es una estación) ") : "servidor/cliente (NO iGate de RF) ") + o.Igate) + (o.QConstruct.Length > 0 ? " [" + o.QConstruct + "]" : "")
                    + (o.Via.Length > 0 ? " · visto por el " + o.Via : " · visto por la conexión del iGate") + " · ruta declarada: " + (o.KnownPath.Length > 0 ? o.KnownPath : "directa") + (o.Candidates > 1 ? " · asignada a la emisión más reciente de " + o.Candidates + " idénticas candidatas" : ""));
            var trace = r.Kind == "Digipeat" ? null : TxTrace.Build(obs);
            if (trace != null && !trace.Later.Any()) sb.Append("\r\n" + TxTrace.NoLaterText + ".");
            sb.Append("\r\nLa ruta es la que declara cada copia; no se reconstruye ningún digipetidor más allá de ella.");
            return sb.ToString();
        }
    }
}

