// APRS Station 2.0 · Encargo 02: espacio Registro. Tabla protagonista (virtualizada, paginada contra SQLite: nunca se carga la base en memoria), filtros combinables en un panel plegable, y un detalle
// contextual con tres areas (Detalle · Trama original · Eventos relacionados). Fuente unica: AprsStation.Runtime.RegistryReader (solo lectura).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;
using AprsStation.Runtime;

namespace AprsStation.App
{
    /// <summary>Lista de pares «rotulo · valor» con secciones y valores que se ajustan a varias lineas (el detalle del evento). Solo lectura, con desplazamiento.</summary>
    internal sealed class KvView : Control
    {
        public sealed class Item { public string K = "", V = "", Shown = ""; public int Style; public Action Go; }      // Style: 0 normal, 1 seccion, 2 valor atenuado, 3 aviso, 4 seccion plegable
        private readonly List<Item> _items = new List<Item>(); private int _scroll, _total;
        private readonly List<(Rectangle R, string Url)> _links = new List<(Rectangle, string)>();
        /// <summary>Enlace bajo el punto (coordenadas del control), de lo ultimo dibujado.</summary>
        public string LinkAt(Point p) { foreach (var l in _links) if (l.R.Contains(p)) return l.Url; return ""; }
        private readonly List<(Rectangle R, Action Go)> _actions = new List<(Rectangle, Action)>();
        /// <summary>Accion del valor bajo el punto (de lo ultimo dibujado), o null.</summary>
        private static Font _actionFont;          // los valores que abren algo van subrayados (la paleta no distingue enlaces por color)
        public bool ActivateForTest(string key, string section = null) { string s = null; foreach (var i in _items) { if (i.Style == 1) s = i.K; if (i.K == key && i.Go != null && (section == null || s == section)) { i.Go(); return true; } } return false; }
        public int ActionsDrawn { get { return _actions.Count; } }
        public Action ActionAt(Point p) { foreach (var a in _actions) if (a.R.Contains(p)) return a.Go; return null; }
        public IReadOnlyList<(Rectangle R, string Url)> Links { get { return _links; } }
        /// <summary>Rotulos largos que se ajustaron a varias lineas en el ultimo dibujo (para las autopruebas: nada se recorta).</summary>
        public int WrappedKeys;
        protected override void OnMouseMove(MouseEventArgs e) { Cursor = LinkAt(e.Location).Length > 0 || ActionAt(e.Location) != null || _foldRect.Contains(e.Location) ? Cursors.Hand : Cursors.Default; base.OnMouseMove(e); }
        private Rectangle _foldRect; private bool _expanded;
        /// <summary>Se desplego o plego la seccion plegable (cambia el alto necesario).</summary>
        public event Action Toggled;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Expanded { get { return _expanded; } set { if (_expanded == value) return; _expanded = value; _heights.Clear(); Invalidate(); Toggled?.Invoke(); } }
        public bool Foldable { get { return _items.Exists(i => i.Style == 4); } }
        public Rectangle FoldHeader { get { return _foldRect; } }
        public void Fold(string title) { _items.Add(new Item { K = title, Style = 4 }); _heights.Clear(); Invalidate(); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _foldRect.Contains(e.Location)) { Expanded = !Expanded; }
            else if (e.Button == MouseButtons.Left && ActionAt(e.Location) is { } go) { go(); return; }
            else if (e.Button == MouseButtons.Left) { string u = LinkAt(e.Location); if (u.Length > 0) { LinkSafe.Open(FindForm(), u); return; } }
            else if (e.Button == MouseButtons.Right)
            {
                var mn = new ContextMenuStrip { BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, ShowImageMargin = false }; LinkSafe.AddMenu(mn, FindForm(), AllText()); mn.Items[mn.Items.Count - 1].Text = "Copiar todo el detalle"; mn.Show(this, e.Location);
            }
            base.OnMouseClick(e);
        }
        private string AllText() { var sb = new StringBuilder(); foreach (var i in _items) sb.AppendLine(i.Style == 1 || i.Style == 4 ? "— " + i.K : i.K.Length > 0 ? i.K + ": " + i.V : i.V); return sb.ToString(); }
        public KvView() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = T.Panel; TabStop = false; }
        public IReadOnlyList<Item> Items { get { return _items; } }
        public void Clear() { _items.Clear(); _heights.Clear(); _scroll = 0; Invalidate(); }
        public void Add(string k, string v, int style = 0, Action go = null) { _items.Add(new Item { K = k, V = v, Style = style, Go = go }); _heights.Clear(); Invalidate(); }
        public void Section(string title) { _items.Add(new Item { K = title, Style = 1 }); _heights.Clear(); Invalidate(); }
        public string AsText(bool shownOnly = false) { var sb = new StringBuilder(); bool hidden = false; foreach (var i in _items) { bool head = i.Style == 1 || i.Style == 4; if (head) hidden = false; if (!hidden) sb.AppendLine(head ? "— " + i.K : i.K + ": " + i.V); if (i.Style == 4) hidden = shownOnly && !_expanded; } return sb.ToString(); }
        protected override void OnMouseWheel(MouseEventArgs e) { int max = Math.Max(0, _total - Height); int n = Math.Max(0, Math.Min(max, _scroll - Math.Sign(e.Delta) * T.S(40))); if (n != _scroll) { _scroll = n; Invalidate(); } base.OnMouseWheel(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel); _links.Clear(); _actions.Clear(); WrappedKeys = 0; _foldRect = Rectangle.Empty;
            _total = Flow(g, Width, T.S(6) - _scroll) + _scroll + T.S(6);
        }
        /// <summary>Alto que necesita todo el contenido con ese ancho (texto multilinea y escala incluidos): la misma disposicion que se dibuja, sin dibujar.</summary>
        public int NeededHeight(int width) { if (!_heights.TryGetValue(width, out var h)) _heights[width] = h = Flow(null, width, T.S(6)) + T.S(6); return h; }
        private readonly Dictionary<int, int> _heights = new Dictionary<int, int>();      // medir el texto es lo caro y la ventana lo pide varias veces con el mismo ancho; se vacia al cambiar el contenido
        private int Flow(Graphics g, int width, int y)
        {
            int m = T.S(10), lw = Math.Min(T.S(150), width * 2 / 5), vw = Math.Max(T.S(60), width - lw - m * 2);
            bool hidden = false;
            foreach (var it in _items)
            {
                if (it.Style == 4)
                {
                    hidden = !_expanded; y += T.S(4);
                    if (g != null) { _foldRect = new Rectangle(m, y, width - 2 * m, T.S(22)); TextRenderer.DrawText(g, (_expanded ? "▾  " : "▸  ") + it.K.ToUpperInvariant(), T.SmallB, new Rectangle(m, y, width - 2 * m, T.S(18)), ChatPane.LinkColor, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis); using (var p = new Pen(T.Line)) g.DrawLine(p, m, y + T.S(19), width - m, y + T.S(19)); }
                    y += T.S(24); continue;
                }
                if (it.Style == 1) hidden = false; else if (hidden) continue;
                if (it.Style == 1) { y += T.S(4); if (g != null) { using (var b = new SolidBrush(T.Muted)) g.DrawString(it.K.ToUpperInvariant(), T.SmallB, b, new RectangleF(m, y, width - 2 * m, T.S(16)), T.Fmt()); using (var p = new Pen(T.Line)) g.DrawLine(p, m, y + T.S(17), width - m, y + T.S(17)); } y += T.S(22); continue; }
                // un rotulo largo no se recorta: pasa a su propia linea (varias si hace falta) y el valor ocupa todo el ancho debajo
                bool longKey = TextRenderer.MeasureText(it.K, T.Small, new Size(int.MaxValue, 0), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width > lw - T.S(6);
                int kh = 0, vx = m + lw, wv = vw; if (longKey) { kh = TextRenderer.MeasureText(it.K, T.Small, new Size(width - 2 * m, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height + T.S(2); vx = m; wv = Math.Max(T.S(60), width - 2 * m); }
                int th; var runs = RichText.Layout(it.V.Length == 0 ? " " : it.V, T.Ui, wv, out th); int rh = Math.Max(T.S(20), th + T.S(3));
                if (g == null) { y += kh + rh; continue; }
                if (longKey) { WrappedKeys++; TextRenderer.DrawText(g, it.K, T.Small, new Rectangle(m, y, width - 2 * m, kh), T.Muted, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding); }
                else TextRenderer.DrawText(g, it.K, T.Small, new Rectangle(m, y, lw - T.S(6), T.S(20)), T.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                var origin = new Point(vx, y + kh + (th + T.S(3) < T.S(20) ? (T.S(20) - th) / 2 : 0)); RichText.Draw(g, runs, origin, it.Go != null ? (_actionFont ??= new Font(T.Ui, FontStyle.Underline)) : T.Ui, it.Go != null ? ChatPane.LinkColor : it.Style == 2 ? T.Muted : it.Style == 3 ? T.Warn : T.Text, ChatPane.LinkColor);
                if (it.Go != null) _actions.Add((new Rectangle(vx, y + kh, wv, rh), it.Go));
                foreach (var run in runs) if (run.Url.Length > 0) _links.Add((new Rectangle(origin.X + run.R.X, origin.Y + run.R.Y, run.R.Width, run.R.Height), run.Url));
                it.Shown = it.V; y += kh + rh;
            }
            return y;
        }
    }

    /// <summary>Contadores definidos con alcance y fuente: consulta actual, sesion, hoy e historial almacenado. Se calculan bajo demanda contra la misma fuente que la tabla.</summary>
    internal sealed class CountersView : Control
    {
        public sealed class Line { public string Name = "", Def = ""; public string[] V = new string[4]; public bool Head; }
        public readonly List<Line> Lines = new List<Line>(); public string Footer = "";
        public static readonly string[] Cols = { "Consulta", "Sesión", "Hoy", "Historial" };
        public CountersView() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = T.Panel; }
        public int NeededHeight { get { return T.S(36) + Lines.Count * T.S(22) + T.S(14) + TextRenderer.MeasureText(Footer, T.Small, new Size(Width - T.S(24), 0), TextFormatFlags.WordBreak).Height; } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel); int m = T.S(12), nw = T.S(330), cw = (Width - 2 * m - nw) / 4, y = T.S(8);
            for (int i = 0; i < 4; i++) using (var b = new SolidBrush(T.Muted)) g.DrawString(Cols[i], T.SmallB, b, new RectangleF(m + nw + i * cw, y, cw - T.S(6), T.S(18)), T.Fmt(StringAlignment.Far));
            y += T.S(24); using (var p = new Pen(T.Line)) g.DrawLine(p, m, y - 3, Width - m, y - 3);
            foreach (var l in Lines)
            {
                using (var b = new SolidBrush(l.Head ? T.Muted : T.Text)) g.DrawString(l.Head ? l.Name.ToUpperInvariant() : l.Name, l.Head ? T.SmallB : T.Ui, b, new RectangleF(m, y, nw, T.S(22)), T.Fmt());
                if (!l.Head) for (int i = 0; i < 4; i++) using (var b = new SolidBrush(l.V[i] == "—" ? T.Muted : Color.White)) g.DrawString(l.V[i] ?? "", T.Ui, b, new RectangleF(m + nw + i * cw, y, cw - T.S(6), T.S(22)), T.Fmt(StringAlignment.Far));
                y += T.S(22);
            }
            y += T.S(6); TextRenderer.DrawText(g, Footer, T.Small, new Rectangle(m, y, Width - 2 * m, Height - y), T.Muted, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        }
    }

    internal sealed class RegistryView : Control
    {
        // ---- dependencias (las entrega la ventana principal)
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string> DbPath { get; set; } = () => "";
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string> OwnCall { get; set; } = () => "";
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<string, double, double> LocateRequested { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<string, long> Locate3DRequested { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<string> CommsRequested { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<string> Notify { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Action<string> PrefsChanged { get; set; }

        private enum Mode { Live, Historic, Paused }
        private static readonly string[] Periods = { "Hoy", "Últimas 24 h", "Últimos 7 días", "Todo el historial", "Personalizado" };
        private const int PageSize = 100;

        // ---- controles
        private readonly Panel _head = new Panel { BackColor = T.Panel }, _filters = new Panel { BackColor = T.Panel, AutoScroll = true }, _main = new Panel { BackColor = T.Panel }, _body = new Panel { BackColor = T.Panel }, _detailWrap = new Panel { BackColor = T.Panel };
        private readonly PacketInspector _insp = new PacketInspector();
        private readonly Splitter _splitV = new Splitter { Dock = DockStyle.Left, Width = 5, BackColor = T.Bg, MinSize = 200, MinExtra = 300 }, _splitH = new Splitter { Dock = DockStyle.Bottom, Height = 5, BackColor = T.Bg, MinSize = 120, MinExtra = 120 };
        private readonly DataGridView _grid = Ui.Grid();
        private readonly Label _title = new Label { Text = "Registro", Font = T.UiB, ForeColor = Color.White, BackColor = T.Panel, TextAlign = ContentAlignment.MiddleLeft }, _count = new Label { Font = T.Ui, ForeColor = T.Muted, BackColor = T.Panel, TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.Hand }, _state = new Label { Font = T.Small, ForeColor = T.Muted, BackColor = T.Panel, TextAlign = ContentAlignment.MiddleLeft }, _empty = Ui.Message("");
        private readonly FlatBtn _bLive = new FlatBtn { Plain = true, Text = "En vivo", Font = T.Small, MinW = 70 }, _bHist = new FlatBtn { Plain = true, Text = "Histórico", Font = T.Small, MinW = 70 }, _bOwn = new FlatBtn { Plain = true, Check = 2, Text = "Actividad propia", Font = T.Ui }, _bAll = new FlatBtn { Plain = true, Check = 2, Text = "Todo", Font = T.Ui }, _bClear = new FlatBtn { Plain = true, Text = "Limpiar filtros", Font = T.Small, MinW = 90 };
        private readonly IconBtn _bPause = new IconBtn("pause", "Pausar la actualización visual (la captura y el almacenamiento siguen)"), _bFilter = new IconBtn("filter", "Mostrar u ocultar los filtros"), _bDetail = new IconBtn("info", "Mostrar u ocultar el panel de detalle"), _bExport = new IconBtn("download", "Exportar el conjunto consultado (CSV)"), _bMore = new IconBtn("more", "Más opciones"), _bPrev = new IconBtn("chevup", "Evento anterior (más reciente)"), _bNext = new IconBtn("chevron", "Evento siguiente (más antiguo)"), _bCopy = new IconBtn("copy", "Copiar la trama APRS (línea TNC2)"), _bLoc = new IconBtn("map", "Localizar en el mapa (solo si el evento trae una posición)"), _bLoc3 = new IconBtn("cube", "Localizar esta observación en el Visor 3D (solo si el evento trae una posición)"), _bMsg = new IconBtn("send", "Abrir la conversación en Comunicaciones (solo mensajes dirigidos a esta estación o enviados por ella)");
        private readonly TextBox _search = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = T.Bg, ForeColor = T.Text, Font = T.Ui, AccessibleName = "Buscar por indicativo, destino o contenido" }, _tCall = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = T.Bg, ForeColor = T.Text, Font = T.Ui, AccessibleName = "Filtrar por indicativo" }, _tDest = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = T.Bg, ForeColor = T.Text, Font = T.Ui, AccessibleName = "Filtrar por destino" }, _tFrom = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = T.Bg, ForeColor = T.Text, Font = T.Ui, AccessibleName = "Fecha y hora inicial (hora local)" }, _tTo = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = T.Bg, ForeColor = T.Text, Font = T.Ui, AccessibleName = "Fecha y hora final (hora local)" };
        private readonly ThemedChoice _period = new ThemedChoice { Font = T.Ui }, _type = new ThemedChoice { Font = T.Ui }, _origin = new ThemedChoice { Font = T.Ui }, _status = new ThemedChoice { Font = T.Ui };
        private readonly ThemedChoice _cls = new ThemedChoice { Font = T.Ui, AccessibleName = "Filtrar por origen según la evidencia" };
        private readonly FlatBtn _bSta = new FlatBtn { Plain = true, Text = "Estación", Font = T.Small, MinW = 60, AccessibleName = "Estación" };
        private readonly FlatBtn _bInsights = new FlatBtn { Plain = true, Text = "Estadísticas", Font = T.Small, MinW = 90 };
        internal readonly RegistryInsights Insights = new RegistryInsights { Dock = DockStyle.Fill, Visible = false };
        private readonly FlatBtn[] _kinds = new FlatBtn[7];
        private readonly CountersView _counters = new CountersView(); private readonly Popover _popCounters = new Popover();
        private readonly Label[] _lbls = new Label[11]; private readonly Timer _debounce = new Timer { Interval = 280 };
        private static readonly string[] KindNames = { "RX RF", "TX RF", "RX APRS-IS", "TX APRS-IS", "Reenvío iGate", "Sistema", "PSK Reporter" };
        private static readonly RegKind[] KindOrder = { RegKind.RxRf, RegKind.TxRf, RegKind.RxIs, RegKind.TxIs, RegKind.Gate, RegKind.System, RegKind.Psk };
        private static readonly Color[] KindColor = { MapView.RxColor, MapView.TxColor, TrackRangeBar.IsColor, TrackRangeBar.IsColor, T.Accent, T.Muted, Color.FromArgb(186, 140, 255) };

        // ---- estado
        private Mode _mode = Mode.Live; private bool _own = true, _utc, _filtersOpen = true, _loading, _suspend; private long _total; private RegCounts _counts; private string _stamp = "";
        private long? _ceiling; private readonly Dictionary<int, List<RegRow>> _cache = new Dictionary<int, List<RegRow>>(); private RegRow _sel; private RegRaw _selRaw; private int _selIndex = -1; private string _orderBy = "t"; private bool _desc = true;
        private DateTime _lastLive = DateTime.MinValue; private RegBounds _bounds; private DateTime _boundsAt = DateTime.MinValue; private long _newSince; private RegFilter _f = new RegFilter();

        public RegistryView()
        {
            BackColor = T.Panel; DoubleBuffered = true; Padding = Padding.Empty;
            _kinds[0] = Kind("RX RF", 0); _kinds[1] = Kind("TX RF", 1); _kinds[2] = Kind("RX APRS-IS", 2); _kinds[3] = Kind("TX APRS-IS", 3); _kinds[4] = Kind("Reenvío iGate", 4); _kinds[5] = Kind("Sistema", 5); _kinds[6] = Kind("PSK Reporter", 6); _kinds[5].Fill = Color.Empty;      // como en la referencia aprobada: los eventos del sistema son opcionales
           
            _period.SetItems(Periods); _period.SelectedIndex = 0; _type.SetItems(new[] { "Todos" }.Concat(RegistryReader.Types).ToArray()); _origin.SetItems(new[] { "Todas" }.Concat(RegistryReader.Origins).ToArray()); _status.SetItems(new[] { "Todos" }.Concat(RegistryReader.Statuses).ToArray());
            for (int i = 0; i < _lbls.Length; i++) _lbls[i] = new Label { ForeColor = T.Muted, Font = T.SmallB, BackColor = T.Panel, AutoSize = false };
            string[] ln = { "VISTA", "PERÍODO", "DESDE · HASTA (hora local)", "", "EVENTO", "TIPO", "PROCEDENCIA", "ESTADO", "INDICATIVO · DESTINO", "", "ORIGEN (según la evidencia)" }; for (int i = 0; i < ln.Length; i++) _lbls[i].Text = ln[i]; _lbls[3].Visible = _lbls[9].Visible = false;
            _note.Text = "Son filtros de consulta sobre lo almacenado: no cambian lo que se captura, la suscripción de APRS-IS, el mapa ni la política de almacenamiento."; _note.ForeColor = T.Muted; _note.Font = T.Small; _note.BackColor = T.Panel; _note.AutoSize = false;
            _cls.SetItems(new[] { "Todos" }.Concat(ActivityOrigin.Filters).ToArray()); _cls.SelectedIndex = 0; _filters.Controls.Add(_cls);
            _filters.Controls.AddRange(new Control[] { _bOwn, _bAll, _period, _tFrom, _tTo, _type, _origin, _status, _tCall, _tDest, _bClear, _note }); foreach (var l in _lbls) _filters.Controls.Add(l); foreach (var k in _kinds) _filters.Controls.Add(k);
            _head.Controls.AddRange(new Control[] { _title, _count, _state, _bInsights, _bLive, _bHist, _bPause, _search, _bFilter, _bDetail, _bExport, _bMore });
            _insp.TabRow.Controls.AddRange(new Control[] { _bSta, _bPrev, _bNext, _bCopy, _bLoc, _bLoc3, _bMsg, _pos }); _insp.DbPath = () => DbPath(); _insp.Utc = () => _utc; _insp.RelatedActivated += JumpTo; _insp.HeightNeedChanged += FitDetail;
            _detailWrap.Controls.Add(_insp); _insp.Dock = DockStyle.Fill;
            _main.Controls.Add(_grid); _main.Controls.Add(_empty); _main.Controls.Add(_splitH); _main.Controls.Add(_detailWrap); _grid.Dock = DockStyle.Fill; _empty.Dock = DockStyle.Fill; _detailWrap.Dock = DockStyle.Bottom; _detailWrap.Height = T.S(280); _grid.BringToFront(); _empty.BringToFront();
            _body.Controls.Add(_main); _body.Controls.Add(_splitV); _body.Controls.Add(_filters); _main.Dock = DockStyle.Fill; _filters.Dock = DockStyle.Left; _filters.Width = T.S(250); _main.BringToFront();
            _head.Dock = DockStyle.Top; _head.Height = T.S(42); _body.Dock = DockStyle.Fill; Controls.Add(_body); Controls.Add(_head); _body.BringToFront();
            Controls.Add(Insights); Insights.DbPath = () => DbPath(); Insights.Period = () => { var f = BuildFilter(); return (f.FromMs, f.ToMs, Periods[_period.SelectedIndex].ToLowerInvariant()); };
            Insights.Closed = () => ShowInsights(false); _bInsights.Click += (s, e) => ShowInsights(true);
            _popCounters.Controls.Add(_counters); _popCounters.Width = T.S(640); _counters.Dock = DockStyle.Fill;
            foreach (var c in new Control[] { _grid, _filters }) Ui.DarkScroll(c);
            BuildGrid(); WireEvents(); LayoutHead(); LayoutFilters(); ApplyModeUi(); SetTab(0); ShowDetail(null);
            _debounce.Tick += (s, e) => { _debounce.Stop(); Requery(); };
        }

        private readonly Label _note = new Label(), _pos = new Label { Font = T.Small, ForeColor = T.Muted, BackColor = T.Panel, TextAlign = ContentAlignment.MiddleRight };
        private FlatBtn Kind(string text, int i) { var b = new FlatBtn { Plain = true, Check = 3, Text = text, Font = T.Ui, Fill = T.Sel, Dot = KindColor[i] }; b.Click += (s, e) => { b.Fill = b.On ? Color.Empty : T.Sel; b.Invalidate(); QueryChanged(false); }; return b; }

        // ------------------------------------------------------------------ tabla
        private void BuildGrid()
        {
            _grid.VirtualMode = true; _grid.ReadOnly = true; _grid.AutoGenerateColumns = false; _grid.AllowUserToResizeColumns = true; _grid.MultiSelect = false; _grid.ColumnHeadersHeight = T.S(28); _grid.RowTemplate.Height = T.S(25);
            void C(string key, string title, int w, bool fill = false) { var c = new DataGridViewTextBoxColumn { Name = key, HeaderText = title, Width = T.S(w), SortMode = DataGridViewColumnSortMode.Programmatic, MinimumWidth = T.S(60) }; if (fill) { c.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; c.FillWeight = 100; } _grid.Columns.Add(c); }
            C("t", "Fecha / Hora", 160); C("kind", "Evento", 130); C("call", "Indicativo", 110); C("dest", "Destino / para", 135); C("type", "Tipo", 90); C("route", "Ruta / vía", 190, true); C("origin", "Procedencia", 120); C("status", "Resultado", 170);
            _grid.Columns["dest"].ToolTipText = "En un mensaje APRS: el DESTINATARIO real del mensaje. En el resto de paquetes: el destino AX.25 tal como se recibió (no es el destinatario de un mensaje)."; _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None; _grid.Columns["route"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            _grid.CellValueNeeded += (s, e) => { var r = RowAt(e.RowIndex); e.Value = r == null ? "" : Cell(r, e.ColumnIndex); };
            _grid.CellPainting += PaintCell; _grid.SelectionChanged += (s, e) => { if (_suspend) return; int i = _grid.CurrentRow == null ? -1 : _grid.CurrentRow.Index; if (i < 0 || !_grid.Rows[i].Selected) return; var r = RowAt(i); if (r != null && (_sel == null || _sel.Key != r.Key)) { _selIndex = i; Select(r); } };
            _grid.ColumnHeaderMouseClick += (s, e) => { string[] by = { "t", "kind", "call", "dest", "type", "route", "origin", "status" }; string c = by[e.ColumnIndex]; if (c == _orderBy) _desc = !_desc; else { _orderBy = c; _desc = c == "t"; } Requery(); };
            _grid.KeyDown += (s, e) => { if (e.Control && e.KeyCode == Keys.C && _sel != null) { try { Clipboard.SetText(RowText(_sel)); } catch (Exception) { } e.Handled = true; } };
            _grid.Scroll += (s, e) => { };
        }

        private string TimeText(long ms) { var d = DateTimeOffset.FromUnixTimeMilliseconds(ms); return (_utc ? d.UtcDateTime : d.LocalDateTime).ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture); }
        private string Cell(RegRow r, int c)
        {
            switch (c) { case 0: return TimeText(r.TimeMs); case 1: return r.EventText; case 2: return r.Call; case 3: return r.Dest; case 4: return r.Type; case 5: return r.Route; case 6: return r.Origin; default: return r.Status; }
        }
        private string RowText(RegRow r) { return string.Join("\t", Enumerable.Range(0, 8).Select(i => Cell(r, i))) + "\t" + r.Content; }

        private void PaintCell(object s, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || (e.ColumnIndex != 1 && e.ColumnIndex != 7)) return; var r = RowAt(e.RowIndex); if (r == null) return;
            e.Paint(e.ClipBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground | DataGridViewPaintParts.Border); var g = e.Graphics; T.Crisp(g); var b = e.CellBounds; bool sel = (e.State & DataGridViewElementStates.Selected) != 0;
            if (e.ColumnIndex == 1)
            {
                using (var br = new SolidBrush(KindColor[Array.IndexOf(KindOrder, r.Kind)])) g.FillRectangle(br, b.X + T.S(5), b.Y + T.S(5), T.S(3), b.Height - T.S(10));
                TextRenderer.DrawText(g, r.EventText, T.Ui, new Rectangle(b.X + T.S(14), b.Y, b.Width - T.S(16), b.Height), sel ? Color.White : T.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
            else
            {
                Color c = r.Level == 0 ? T.Ok : r.Level == 1 ? T.Warn : r.Level == 2 ? T.Bad : T.Off; using (var br = new SolidBrush(c)) g.FillEllipse(br, b.X + T.S(6), b.Y + (b.Height - T.S(8)) / 2, T.S(8), T.S(8));
                TextRenderer.DrawText(g, r.Status, T.Ui, new Rectangle(b.X + T.S(20), b.Y, b.Width - T.S(22), b.Height), sel ? Color.White : T.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
            e.Handled = true;
        }

        private RegRow RowAt(int i)
        {
            if (i < 0 || i >= _total) return null; int p = i / PageSize; List<RegRow> page;
            if (!_cache.TryGetValue(p, out page))
            {
                if (_cache.Count > 40) _cache.Clear(); page = RegistryReader.Page(DbPath(), _f, p * PageSize, PageSize) ?? new List<RegRow>(); _cache[p] = page;
            }
            int k = i - p * PageSize; return k < page.Count ? page[k] : null;
        }

        // ------------------------------------------------------------------ filtros -> consulta
        /// <summary>Reloj local que decide donde empieza «Hoy»; las autopruebas lo fijan para no depender de la hora en que se ejecutan.</summary>
        internal Func<DateTime> LocalNow = () => DateTime.Now;
        private RegFilter BuildFilter()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); long? from = null, to = null; var ld = LocalNow().Date;
            switch (_period.SelectedIndex)
            {
                case 0: from = new DateTimeOffset(ld).ToUnixTimeMilliseconds(); break;
                case 1: from = now - 86400000L; break;
                case 2: from = now - 7 * 86400000L; break;
                case 4: from = ParseLocal(_tFrom.Text); to = ParseLocal(_tTo.Text, true); break;
            }
            var kinds = new List<RegKind>(); for (int i = 0; i < _kinds.Length; i++) if (_kinds[i].On) kinds.Add(KindOrder[i]);
            return new RegFilter
            {
                FromMs = from, ToMs = to, CeilingMs = _ceiling, Kinds = kinds.Count == _kinds.Length ? null : kinds, OwnOnly = _own, OwnCall = OwnCall() ?? "", Call = _tCall.Text.Trim(), Dest = _tDest.Text.Trim(), Type = _type.SelectedIndex > 0 ? (string)_type.SelectedItem : "",
                Origin = _origin.SelectedIndex > 0 ? (string)_origin.SelectedItem : "", Status = _status.SelectedIndex > 0 ? (string)_status.SelectedItem : "", Class = _cls.SelectedIndex > 0 ? (string)_cls.SelectedItem : "", Text = _search.Text.Trim(), OrderBy = _orderBy, Descending = _desc
            };
        }
        private static long? ParseLocal(string s, bool end = false)
        {
            DateTime d; if (!DateTime.TryParseExact((s ?? "").Trim(), new[] { "dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return null;
            if (end && d.TimeOfDay == TimeSpan.Zero && s.Trim().Length <= 10) d = d.AddDays(1).AddMilliseconds(-1); return new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Local)).ToUnixTimeMilliseconds();
        }

        /// <summary>Un criterio cambio. Los textos se aplican tras una pausa breve para no consultar en cada tecla.</summary>
        private void QueryChanged(bool delayed)
        {
            if (_suspend) return; UpdateOwnUi(); SavePrefs(); if (delayed) { _debounce.Stop(); _debounce.Start(); } else Requery();
        }

        /// <summary>Vuelve a leer el conjunto (total, desglose) y reinicia la tabla en la primera fila. La seleccion se conserva si el evento sigue en el conjunto.</summary>
        public void Requery()
        {
            if (_loading) return; _loading = true;
            try
            {
                var keep = _sel; _f = BuildFilter(); if (_mode != Mode.Live && !_ceiling.HasValue) { _ceiling = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); _f = _f with { CeilingMs = _ceiling }; }
                var c = RegistryReader.Count(DbPath(), _f, false); _counts = c; _total = c?.Total ?? 0; _cache.Clear(); _suspend = true;
                _grid.RowCount = 0; _grid.RowCount = (int)Math.Min(_total, int.MaxValue); _grid.ClearSelection(); _selIndex = -1; _suspend = false;
                _stamp = RegistryReader.Stamp(DbPath()) ?? ""; _newSince = 0;
                if (keep != null)
                {
                    bool member = RegistryReader.IsMember(DbPath(), _f, keep);
                    if (!member) { _sel = null; _selRaw = null; _selIndex = -1; ShowDetail(null, "El evento que estaba seleccionado ya no pertenece al conjunto filtrado: seleccione otro en la tabla."); }
                    else if (_orderBy == "t" && _desc) { var idx = RegistryReader.IndexOf(DbPath(), _f, keep); if (idx.HasValue && idx.Value < _total) SelectIndex((int)idx.Value, false); }
                }
                UpdateHeader(); UpdateEmpty();
                if (_grid.RowCount > 0 && _sel == null && keep == null) { SelectIndex(0, false); var r0 = RowAt(0); if (r0 != null) Select(r0); }      // al abrir se muestra el detalle del evento mas reciente
            }
            finally { _loading = false; }
        }

        private void SelectIndex(int i, bool scroll)
        {
            if (i < 0 || i >= _grid.RowCount) return; _suspend = true; try { _grid.ClearSelection(); _grid.Rows[i].Selected = true; _grid.CurrentCell = _grid.Rows[i].Cells[0]; _selIndex = i; if (scroll) { int first = Math.Max(0, i - 3); _grid.FirstDisplayedScrollingRowIndex = first; } } catch (Exception) { } finally { _suspend = false; }
        }

        // ------------------------------------------------------------------ en vivo / historico / pausa
        /// <summary>Lo llama la ventana cada segundo mientras el Registro esta visible: si la fuente cambio, en vivo actualiza SIN mover la vista ni la seleccion; en historico o pausa solo informa cuantos eventos nuevos hay.</summary>
        public void Poll()
        {
            if (!Visible || _loading) return; string st = RegistryReader.Stamp(DbPath()) ?? ""; if (st == _stamp) return;
            if (_mode == Mode.Live)
            {
                if (_total > 20000 && DateTime.UtcNow - _lastLive < TimeSpan.FromSeconds(4)) return;      // conjuntos muy grandes: se relee cada pocos segundos para no recargar la ventana
                _lastLive = DateTime.UtcNow; _loading = true;
                try
                {
                    long old = _total; _f = BuildFilter(); var c = RegistryReader.Count(DbPath(), _f, false); if (c == null) return; _counts = c; long delta = c.Total - old; int first = _grid.RowCount > 0 ? _grid.FirstDisplayedScrollingRowIndex : 0; bool atTop = first <= 0; int selIdx = _selIndex;
                    _stamp = st; if (delta == 0 && !(old == 0 && c.Total == 0)) { _cache.Clear(); _grid.Invalidate(); UpdateHeader(); return; }
                    _suspend = true; _total = c.Total; _cache.Clear(); _grid.RowCount = (int)_total;
                    bool timeDesc = _orderBy == "t" && _desc;
                    if (timeDesc && delta > 0 && !atTop) { try { _grid.FirstDisplayedScrollingRowIndex = (int)Math.Min(_total - 1, first + delta); } catch (Exception) { } }
                    _suspend = false;
                    if (selIdx >= 0 && timeDesc && delta > 0) SelectIndex((int)Math.Min(_total - 1, selIdx + delta), false);
                    UpdateHeader(); UpdateEmpty();
                }
                finally { _suspend = false; _loading = false; }
            }
            else { _stamp = st; _newSince = RegistryReader.CountSince(DbPath(), BuildFilter() with { CeilingMs = null }, _ceiling ?? 0) ?? 0; UpdateHeader(); }
        }

        private void SetMode(Mode m)
        {
            if (m == _mode) return; _mode = m; _ceiling = m == Mode.Live ? (long?)null : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); ApplyModeUi(); SavePrefs(); Requery();
        }
        private void ApplyModeUi()
        {
            _bLive.Fill = _mode == Mode.Live ? T.Sel : Color.Empty; _bHist.Fill = _mode == Mode.Historic ? T.Sel : Color.Empty; _bLive.Invalidate(); _bHist.Invalidate();
            _bPause.Icon = _mode == Mode.Paused ? "play" : "pause"; _bPause.Active = _mode == Mode.Paused; _bPause.SetTip(_mode == Mode.Paused ? "Reanudar el seguimiento en vivo" : "Pausar la actualización visual (la captura y el almacenamiento siguen)"); _bPause.Invalidate(); UpdateHeader();
        }

        // ------------------------------------------------------------------ cabecera y estado
        private string FilterSummary()
        {
            var p = new List<string>(); p.Add(_own ? "actividad propia" : "todo"); p.Add(Periods[_period.SelectedIndex].ToLowerInvariant());
            int n = _kinds.Count(k => !k.On); if (n == 1 && !_kinds[5].On) p.Add("sin eventos del sistema"); else if (n > 0) p.Add(string.Join("+", Enumerable.Range(0, _kinds.Length).Where(i => _kinds[i].On).Select(i => KindNames[i])));
            if (_tCall.Text.Trim().Length > 0) p.Add("indicativo «" + _tCall.Text.Trim() + "»"); if (_tDest.Text.Trim().Length > 0) p.Add("destino «" + _tDest.Text.Trim() + "»"); if (_cls.SelectedIndex > 0) p.Add((string)_cls.SelectedItem); if (_type.SelectedIndex > 0) p.Add((string)_type.SelectedItem); if (_origin.SelectedIndex > 0) p.Add((string)_origin.SelectedItem); if (_status.SelectedIndex > 0) p.Add((string)_status.SelectedItem); if (_search.Text.Trim().Length > 0) p.Add("«" + _search.Text.Trim() + "»");
            return string.Join(" · ", p);
        }
        private void UpdateHeader()
        {
            var es = CultureInfo.GetCultureInfo("es"); _count.Text = _total.ToString("N0", es) + (_total == 1 ? " evento" : " eventos") + " · " + FilterSummary();
            _state.Text = _mode == Mode.Live ? "● seguimiento en vivo" : _mode == Mode.Paused ? "❚❚ pausado · " + _newSince.ToString("N0", es) + (_newSince == 1 ? " nuevo sin mostrar" : " nuevos sin mostrar") : "consulta histórica hasta " + TimeText(_ceiling ?? 0) + (_newSince > 0 ? " · " + _newSince.ToString("N0", es) + (_newSince == 1 ? " nuevo" : " nuevos") : "");
            _state.ForeColor = _mode == Mode.Live ? T.Ok : _mode == Mode.Paused ? T.Warn : T.Muted; _grid.Columns[0].HeaderText = "Fecha / Hora (" + (_utc ? "UTC" : OffsetText()) + ")"; LayoutHead();
            _pos.Text = _selIndex >= 0 ? "Evento " + (_selIndex + 1).ToString("N0", es) + " de " + _total.ToString("N0", es) : "";
        }
        private static string OffsetText() { var o = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now); return "UTC" + (o < TimeSpan.Zero ? "-" : "+") + o.Duration().Hours + (o.Minutes != 0 ? ":" + o.Duration().Minutes.ToString("00") : ""); }

        /// <summary>Mensaje de tabla vacia: distingue «nada recibido en ese periodo», «periodo anterior a lo almacenado» y «retencion».</summary>
        private void UpdateEmpty()
        {
            _empty.Visible = _total == 0; _grid.Visible = _total > 0; if (_total > 0) return;
            if (DateTime.UtcNow - _boundsAt > TimeSpan.FromSeconds(20)) { _bounds = RegistryReader.Bounds(DbPath()); _boundsAt = DateTime.UtcNow; }
            string msg;
            if (_bounds == null || _bounds.Receptions + _bounds.Events + _bounds.Tx == 0) msg = "Todavía no hay actividad almacenada.";
            else
            {
                var f = _f; var old = _bounds.OldestMs; string since = old.HasValue ? "El historial almacenado empieza el " + TimeText(old.Value) + " (retención vigente: " + _bounds.RetainPacketDays + " días de paquetes y " + _bounds.RetainEventDays + " de eventos, tope " + (_bounds.MaxBytes / 1048576) + " MB)." : "";
                if (f.FromMs.HasValue && old.HasValue && (f.ToMs ?? long.MaxValue) < old.Value) msg = "El período pedido es anterior a lo almacenado: no hay datos guardados de esas fechas (vencido por retención o nunca almacenado).\n" + since;
                else msg = "Ningún evento almacenado coincide con los filtros (no se recibió o no se registró en este período).\n" + since;
            }
            _empty.Text = msg;
        }

        // ------------------------------------------------------------------ detalle
        private void Select(RegRow r) { _sel = r; ShowDetail(r); }

        private void ShowDetail(RegRow r, string emptyText = null)
        {
            _bSta.Enabled = StationCallOf(r).Length > 0; _bSta.Invalidate();
            _bLoc.Enabled = false; _bLoc3.Enabled = false; _bMsg.Enabled = false; _commsPeer = ""; _bCopy.Enabled = false; _bPrev.Enabled = _bNext.Enabled = r != null; _locPos = null;
            _insp.Show(r, emptyText); _selRaw = _insp.Raw;
            if (r != null && _insp.Raw != null)
            {
                _bCopy.Enabled = _insp.FrameText.Length > 0; var k = _insp.Packet;
                if (k != null && k.HasValidPos && LocateRequested != null && !string.IsNullOrEmpty(r.Call)) { _bLoc.Enabled = true; _bLoc3.Enabled = Locate3DRequested != null; _locPos = (k.Lat.Value, k.Lon.Value); }
                _commsPeer = CommsPeerOf(r); _bMsg.Enabled = _commsPeer.Length > 0 && CommsRequested != null;
            }
            UpdateHeader();
        }

        private static string StationCallOf(RegRow r) { return r == null || r.Kind == RegKind.System || r.Call == null || r.Call.IndexOf('(') >= 0 || r.Call.IndexOf(',') >= 0 ? "" : r.Call.Trim().ToUpperInvariant(); }
        /// <summary>La ficha de la estacion del evento elegido (indicativo exacto), con la carga en marcha; null si el evento no es de una estacion.</summary>
        internal PacketDetailForm BuildStationForm()
        {
            string call = StationCallOf(_sel); if (call.Length == 0) return null;
            var f = new PacketDetailForm(); f.LoadStation(DbPath(), call, null, OwnCall() ?? "", _utc); return f;
        }
        private void OpenStation()
        {
            using (var f = BuildStationForm()) { if (f != null) f.ShowDialog(FindForm()); }
        }
        internal FlatBtn ButtonStation { get { return _bSta; } }
        private string _commsPeer = "";
        /// <summary>Corresponsal de la conversacion a la que pertenece un evento de mensaje: solo si fue dirigido a esta estacion o enviado por ella. El trafico de terceros NO abre conversaciones (sigue en el Registro).</summary>
        private string CommsPeerOf(RegRow r)
        {
            if (r == null || r.Type != "Mensaje") return ""; string own = (OwnCall() ?? "").Trim().ToUpperInvariant(); if (own.Length == 0) return "";
            if (r.Kind == RegKind.TxIs || r.Kind == RegKind.TxRf) return string.Equals(r.Call, own, StringComparison.OrdinalIgnoreCase) ? (r.Dest ?? "").Trim().ToUpperInvariant() : "";
            if (r.Kind == RegKind.RxRf || r.Kind == RegKind.RxIs) return string.Equals((r.Dest ?? "").Trim(), own, StringComparison.OrdinalIgnoreCase) ? (r.Call ?? "").Trim().ToUpperInvariant() : "";
            return "";
        }
        private (double Lat, double Lon)? _locPos;
        /// <summary>Salta a un evento relacionado dentro de la tabla actual (si pertenece al conjunto filtrado).</summary>
        private void JumpTo(RegRow row, string text)
        {
            if (row == null) return; var idx = _orderBy == "t" && _desc ? RegistryReader.IndexOf(DbPath(), _f, row) : null;
            if (!idx.HasValue) { _state.Text = "Ese evento no está en el conjunto filtrado actual: amplíe los filtros para verlo."; _state.ForeColor = T.Warn; return; }
            SelectIndex((int)idx.Value, true); var r = RowAt((int)idx.Value); if (r != null) Select(r);
        }

        private void SetTab(int t) { _insp.Tab = t; }

        // ------------------------------------------------------------------ estadisticas, cobertura y records
        public void ShowInsights(bool on, int tab = 0)
        {
            if (Insights.Visible == on && !on) return; Insights.Visible = on; _head.Visible = !on; _body.Visible = !on; if (on) { Insights.BringToFront(); Insights.Open(tab); } else Requery();
        }
        public void SetClassForTest(string cls) { _cls.SelectedIndex = cls.Length == 0 ? 0 : 1 + Array.IndexOf(ActivityOrigin.Filters, cls); }

        // ------------------------------------------------------------------ disposicion y eventos
        private void LayoutHead()
        {
            if (_head.Width < 100) return; int h = _head.Height, m = T.S(10), x = m; _title.SetBounds(x, 0, T.S(70), h); x += T.S(74);
            int right = _head.Width - m; foreach (var b in new Control[] { _bMore, _bExport, _bDetail, _bFilter }) { b.SetBounds(right - T.S(30), (h - T.S(30)) / 2, T.S(30), T.S(30)); right -= T.S(34); }
            _search.SetBounds(right - T.S(190), (h - _search.Height) / 2, T.S(190), _search.Height); right -= T.S(196);
            _bPause.SetBounds(right - T.S(30), (h - T.S(30)) / 2, T.S(30), T.S(30)); right -= T.S(36); _bHist.SetBounds(right - T.S(76), (h - T.S(26)) / 2, T.S(76), T.S(26)); right -= T.S(78); _bLive.SetBounds(right - T.S(70), (h - T.S(26)) / 2, T.S(70), T.S(26)); right -= T.S(76); _bInsights.SetBounds(right - T.S(94), (h - T.S(26)) / 2, T.S(94), T.S(26)); right -= T.S(100);
            int w = Math.Max(T.S(80), right - x); _count.SetBounds(x, 0, w * 62 / 100, h); _state.SetBounds(x + w * 62 / 100, 0, w - w * 62 / 100, h);
        }
        private void LayoutFilters()
        {
            int m = T.S(10), w = _filters.ClientSize.Width - 2 * m - (_filters.VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0), y = T.S(8); if (w < T.S(100)) return; int rh = T.S(26);
            Action<int> L = i => { _lbls[i].SetBounds(m, y, w, T.S(16)); y += T.S(18); };
            L(0); _bOwn.SetBounds(m, y, w, rh); y += rh; _bAll.SetBounds(m, y, w, rh); y += rh + T.S(8);
            int hw = (w - T.S(6)) / 2; L(1); _period.SetBounds(m, y, w, T.S(26)); y += T.S(30); L(2); _tFrom.SetBounds(m, y, hw, T.S(24)); _tTo.SetBounds(m + hw + T.S(6), y, w - hw - T.S(6), T.S(24)); y += T.S(32);
            L(4); foreach (var k in _kinds) { k.SetBounds(m, y, w, rh); y += rh; } y += T.S(8);
            L(10); _cls.SetBounds(m, y, w, T.S(26)); y += T.S(32); L(5); _type.SetBounds(m, y, w, T.S(26)); y += T.S(32); L(6); _origin.SetBounds(m, y, w, T.S(26)); y += T.S(32); L(7); _status.SetBounds(m, y, w, T.S(26)); y += T.S(32);
            L(8); _tCall.SetBounds(m, y, hw, T.S(24)); _tDest.SetBounds(m + hw + T.S(6), y, w - hw - T.S(6), T.S(24)); y += T.S(34);
            _bClear.SetBounds(m, y, w, T.S(26)); y += T.S(32); _note.SetBounds(m, y, w, T.S(80)); y += T.S(84); _filters.AutoScrollMinSize = new Size(0, y);
        }
        private void LayoutTabRow()
        {
            var row = _insp.TabRow; int h = row.Height, m = T.S(8); _insp.LayoutTabs();
            int right = row.Width - m; foreach (var b in new Control[] { _bMsg, _bLoc3, _bLoc, _bCopy, _bNext, _bPrev }) { b.SetBounds(right - T.S(28), (h - T.S(28)) / 2, T.S(28), T.S(28)); right -= T.S(30); }
            _bSta.SetBounds(right - T.S(78), (h - T.S(26)) / 2, T.S(74), T.S(26)); right -= T.S(80);
            int pw = Math.Max(0, Math.Min(T.S(186), right - _insp.TabsRight - T.S(6))); _pos.SetBounds(right - pw - T.S(4), 0, pw, h);
        }

        private void WireEvents()
        {
            Resize += (s, e) => LayoutHead(); _head.Resize += (s, e) => LayoutHead(); _filters.Resize += (s, e) => LayoutFilters(); _insp.TabRow.Resize += (s, e) => LayoutTabRow(); _insp.TabChanged += SavePrefs;
            _bLive.Click += (s, e) => SetMode(Mode.Live); _bHist.Click += (s, e) => SetMode(Mode.Historic); _bPause.Click += (s, e) => SetMode(_mode == Mode.Paused ? Mode.Live : Mode.Paused);
            _bFilter.Click += (s, e) => SetFiltersOpen(!_filtersOpen); _bDetail.Click += (s, e) => SetDetailOpen(!_detailOpen); _bOwn.Click += (s, e) => { _own = true; QueryChanged(false); }; _bAll.Click += (s, e) => { _own = false; QueryChanged(false); }; _bClear.Click += (s, e) => ClearFilters();
            _period.SelectedIndexChanged += (s, e) => { if (_period.SelectedIndex == 4 && _tFrom.Text.Length == 0) { _tFrom.Text = DateTime.Now.Date.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture); _tTo.Text = DateTime.Now.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture); } QueryChanged(false); };
            foreach (var c in new[] { _type, _origin, _status, _cls }) c.SelectedIndexChanged += (s, e) => QueryChanged(false);
            foreach (var t in new[] { _search, _tCall, _tDest }) t.TextChanged += (s, e) => QueryChanged(true);
            foreach (var t in new[] { _tFrom, _tTo }) { t.TextChanged += (s, e) => { if (_suspend) return; if (_period.SelectedIndex != 4) { _suspend = true; _period.SelectedIndex = 4; _suspend = false; } QueryChanged(true); }; }
            _bExport.Click += (s, e) => Export(); _bMore.Click += (s, e) => ShowMore(); _count.Click += (s, e) => ShowCounters(); _state.Click += (s, e) => { if (_mode != Mode.Live && _newSince > 0) { _newSince = 0; Requery(); } };
            _bPrev.Click += (s, e) => Step(-1); _bNext.Click += (s, e) => Step(1); _bCopy.Click += (s, e) => { try { if (_insp.FrameText.Length > 0) { Clipboard.SetText(_insp.FrameText); if (Notify != null) Notify("Trama copiada al portapapeles."); } } catch (Exception) { } };
            _bSta.Click += (s, e) => OpenStation();
            _bMsg.Click += (s, e) => { if (_commsPeer.Length > 0 && CommsRequested != null) CommsRequested(_commsPeer); };
            _bLoc3.Click += (s, e) => { if (_locPos.HasValue && _sel != null && Locate3DRequested != null) Locate3DRequested(_sel.Call, _sel.TimeMs); };
            _bLoc.Click += (s, e) => { if (_locPos.HasValue && _sel != null && LocateRequested != null) LocateRequested(_sel.Call, _locPos.Value.Lat, _locPos.Value.Lon); };
            _splitV.SplitterMoved += (s, e) => SavePrefs(); _splitH.SplitterMoved += (s, e) => { _detailSized = true; _userDetailH = _detailWrap.Height; FitDetail(); SavePrefs(); }; _main.Resize += (s, e) => FitDetail();
            _grid.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) SetTab(0); };
            var tt = new ToolTip(); tt.SetToolTip(_bLive, "Seguimiento en vivo: la tabla se actualiza sola sin mover la selección ni el desplazamiento"); tt.SetToolTip(_bHist, "Consulta histórica: el listado queda fijo aunque lleguen eventos nuevos"); tt.SetToolTip(_count, "Clic: contadores con su definición y alcance"); tt.SetToolTip(_bOwn, "Todo lo de la operación local; del tráfico de APRS-IS solo lo de su indicativo o dirigido a la estación"); tt.SetToolTip(_bAll, "Incluye todo el tráfico de APRS-IS almacenado");
        }

        private void Step(int d) { if (_selIndex < 0) return; int i = Math.Max(0, Math.Min((int)_total - 1, _selIndex + d)); SelectIndex(i, true); var r = RowAt(i); if (r != null) { _selIndex = i; Select(r); } }
        private bool _detailOpen = true, _detailSized;      // _detailSized: el operador (o la preferencia guardada) ya eligio la altura: no se vuelve a calcular
        /// <summary>El panel de detalle se pliega por completo (no reserva espacio cerrado); se redimensiona arrastrando el separador.</summary>
        private void SetDetailOpen(bool open) { _detailOpen = open; _detailWrap.Visible = open; _splitH.Visible = open; _bDetail.Active = open; _bDetail.Invalidate(); if (open) { LayoutTabRow(); FitDetail(); } SavePrefs(); }
        private int _userDetailH; private bool _fitting;      // _userDetailH: altura elegida por el operador (la que se guarda); la efectiva nunca queda por debajo de lo que pide la ficha
        private const int ListMin = 128;      // alto que conserva siempre la lista, para poder seguir eligiendo filas
        /// <summary>El panel de detalle no baja del alto que necesita la ficha elegida y crece solo si la siguiente pide mas. El limite es el espacio disponible (la lista conserva un minimo): solo si la ficha no cabe, se desplaza.</summary>
        private void FitDetail()
        {
            if (_fitting || !_detailOpen || _main.ClientSize.Height < T.S(ListMin)) return;
            _fitting = true;
            try
            {
                int max = Math.Max(T.S(80), _main.ClientSize.Height - _splitH.Height - T.S(ListMin)), min = Math.Min(max, _insp.RequiredHeight(_main.ClientSize.Width));
                int user = _userDetailH > 0 ? _userDetailH : _detailWrap.Height, h = Math.Max(min, Math.Min(max, user));
                _splitH.MinExtra = T.S(ListMin); _splitH.MinSize = min;
                if (_detailWrap.Height != h) { _detailWrap.Height = h; _main.PerformLayout(); KeepSelectionVisible(); }
            }
            finally { _fitting = false; }
        }
        private void KeepSelectionVisible()
        {
            var row = _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0] : null; if (row == null || row.Displayed) return;
            try { _grid.FirstDisplayedScrollingRowIndex = Math.Max(0, row.Index - Math.Max(0, _grid.DisplayedRowCount(false) - 1)); } catch (InvalidOperationException) { }
        }
        public int DetailMinHeight { get { return _splitH.MinSize; } } public int DetailHeight { get { return _detailWrap.Height; } } public int DetailMaxHeight { get { return _main.ClientSize.Height - _splitH.Height - T.S(ListMin); } }
        public PacketInspector Inspector { get { return _insp; } }
        /// <summary>Autoprueba: lo mismo que soltar el separador pidiendo esa altura (el separador de Windows no baja de su minimo).</summary>
        public void DragDetailForTest(int h) { _userDetailH = Math.Max(_splitH.MinSize, h); _detailSized = true; _detailWrap.Height = _userDetailH; FitDetail(); }
        private void SetFiltersOpen(bool open) { _filtersOpen = open; _filters.Visible = open; _splitV.Visible = open; _bFilter.Active = open; _bFilter.Invalidate(); SavePrefs(); }
        private void ClearFilters()
        {
            _suspend = true; _own = true; _period.SelectedIndex = 0; for (int i = 0; i < _kinds.Length; i++) { _kinds[i].Fill = i == 5 ? Color.Empty : T.Sel; _kinds[i].Invalidate(); } _type.SelectedIndex = 0; _origin.SelectedIndex = 0; _status.SelectedIndex = 0; _cls.SelectedIndex = 0; _tCall.Text = _tDest.Text = _search.Text = _tFrom.Text = _tTo.Text = ""; _suspend = false; QueryChanged(false);
        }
        private void UpdateOwnUi() { _bOwn.Fill = _own ? T.Sel : Color.Empty; _bAll.Fill = _own ? Color.Empty : T.Sel; _bOwn.Invalidate(); _bAll.Invalidate(); _tFrom.Enabled = _tTo.Enabled = true; }

        private void ShowMore()
        {
            var m = new ContextMenuStrip { BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, ShowImageMargin = false, Renderer = new ToolStripProfessionalRenderer(new MenuColors()) { RoundedEdges = false } };
            m.Items.Add(_utc ? "Mostrar la hora local" : "Mostrar la hora en UTC", null, (s, e) => { _utc = !_utc; _cache.Clear(); _grid.Invalidate(); UpdateHeader(); if (_sel != null) ShowDetail(_sel); SavePrefs(); });
            m.Items.Add("Contadores…", null, (s, e) => ShowCounters()); m.Items.Add("Definiciones de los contadores…", null, (s, e) => { if (_counterDefs.Length == 0) { try { ShowCounters(); _popCounters.Close(); } catch (Exception) { } } Ui.Info(FindForm(), "Definiciones de los contadores", _counterDefs); }); m.Items.Add("Copiar la fila seleccionada", null, (s, e) => { if (_sel != null) try { Clipboard.SetText(RowText(_sel)); } catch (Exception) { } });
            m.Items.Add("Política de almacenamiento…", null, (s, e) => ShowPolicy()); m.Show(_bMore, new Point(0, _bMore.Height));
        }
        private sealed class MenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return T.Panel; } } public override Color MenuBorder { get { return T.Line; } } public override Color MenuItemSelected { get { return T.Sel; } }
            public override Color MenuItemSelectedGradientBegin { get { return T.Sel; } } public override Color MenuItemSelectedGradientEnd { get { return T.Sel; } } public override Color MenuItemBorder { get { return T.Sel; } } public override Color ImageMarginGradientBegin { get { return T.Panel; } } public override Color ImageMarginGradientMiddle { get { return T.Panel; } } public override Color ImageMarginGradientEnd { get { return T.Panel; } }
        }

        // ------------------------------------------------------------------ contadores y politica
        /// <summary>Definiciones: EVENTO = fila del Registro; RECEPCION/OBSERVACION = fila de «receptions» (una trama puede tener varias); PAQUETE UNICO = origen, destino e información distintos; ESTACION = indicativo distinto.</summary>
        private void ShowCounters()
        {
            Cursor = Cursors.WaitCursor;
            try
            {
                string db = DbPath(); var f = BuildFilter() with { CeilingMs = _ceiling }; long today = new DateTimeOffset(LocalNow().Date).ToUnixTimeMilliseconds(); long sess = new DateTimeOffset(System.Diagnostics.Process.GetCurrentProcess().StartTime).ToUnixTimeMilliseconds(); string own = OwnCall() ?? "";
                var sets = new[] { f, new RegFilter { FromMs = sess, OwnCall = own }, new RegFilter { FromMs = today, OwnCall = own }, new RegFilter { OwnCall = own } }; var es = CultureInfo.GetCultureInfo("es");
                var cs = sets.Select(x => RegistryReader.Count(db, x)).ToArray(); Func<RegFilter, RegKind, string, long> S = (x, k, st) => RegistryReader.Count(db, x with { Kinds = new[] { k }, Status = st })?.Total ?? 0; Func<int, Func<RegCounts, long>, string> V = (i, fn) => cs[i] == null ? "—" : fn(cs[i]).ToString("N0", es);
                _counters.Lines.Clear(); _counterDefs = "Evento = una fila de este Registro. Recepción (observación) = cada vez que una trama llegó, por RF o por APRS-IS: una misma trama con varias recepciones cuenta varias veces como recepción y una vez como paquete único. «Consulta» aplica los filtros actuales; «Sesión» = desde que se abrió la aplicación; «Hoy» = día local; «Historial» = todo lo almacenado (retención: " + (_bounds?.RetainPacketDays ?? 30) + " días de paquetes, " + (_bounds?.RetainEventDays ?? 90) + " de eventos, tope 256 MB; la política de 7 días aprobada aún no se aplica). Fuente: SQLite (receptions, packets, tx_log, gate_log, messages, events)."; _counters.Footer = "«Hoy»: día local en el Registro y día UTC en las estadísticas. Definiciones y alcances completos: menú «…» › Definiciones de los contadores.";
                Action<string, Func<RegCounts, long>> A = (n, fn) => _counters.Lines.Add(new CountersView.Line { Name = n, V = Enumerable.Range(0, 4).Select(i => V(i, fn)).ToArray() });
                _counters.Lines.Add(new CountersView.Line { Name = "Eventos y observaciones", Head = true }); A("Eventos (filas del Registro)", c => c.Total); A("Recepciones RF", c => c.ByKind[0]); A("Recepciones APRS-IS (incluye CWOP)", c => c.ByKind[1]); A("· de ellas CWOP (ruta con «CWOP»)", c => c.Cwop); A("· sin CWOP", c => c.ByKind[1] - c.Cwop); A("Paquetes únicos recibidos", c => c.Packets); A("Estaciones distintas oídas", c => c.Calls);
                _counters.Lines.Add(new CountersView.Line { Name = "Transmisión y reenvío", Head = true }); A("Transmisiones RF", c => c.ByKind[2]); A("Envíos propios por APRS-IS (mensajes, balizas, ACK)", c => c.ByKind[3]); A("PSK Reporter: envíos por UDP y errores (no son TX de radio)", c => c.ByKind[6]); A("Reenvíos iGate evaluados", c => c.ByKind[4]);
                _counters.Lines.Add(new CountersView.Line { Name = "· escritos en APRS-IS", V = sets.Select(x => (x.OwnOnly && false ? 0 : S(x, RegKind.Gate, "Escrito en APRS-IS")).ToString("N0", es)).ToArray() });
                _counters.Lines.Add(new CountersView.Line { Name = "· duplicados descartados", V = sets.Select(x => S(x, RegKind.Gate, "Duplicado").ToString("N0", es)).ToArray() });
                _counters.Lines.Add(new CountersView.Line { Name = "Descartes y eventos del sistema", Head = true });
                _counters.Lines.Add(new CountersView.Line { Name = "Descartes registrados (rechazos y errores)", V = sets.Select(x => (S(x, RegKind.Gate, "Rechazado") + S(x, RegKind.System, "Rechazado") + S(x, RegKind.System, "Error")).ToString("N0", es)).ToArray() }); A("Eventos del sistema (todos)", c => c.ByKind[5]);
                StatsBlock(db, es);
                _popCounters.Width = Math.Min(T.S(780), Width - T.S(40)); _counters.Width = _popCounters.Width; _popCounters.Height = _counters.NeededHeight + T.S(8); _popCounters.ShowBelow(_count, FindForm(), false); _counters.Invalidate();
            }
            finally { Cursor = Cursors.Default; }
        }

        /// <summary>Estadisticas operativas (tabla stats): OTRA fuente, por dia UTC y con definiciones propias. Se concilian con el Registro sin reescribir nada.</summary>
        private string _counterDefs = "";
        private void StatsBlock(string db, CultureInfo es)
        {
            var today = RegistryReader.StatsTotals(db, DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); var all = RegistryReader.StatsTotals(db, null); if (all == null) return;
            Func<Dictionary<string, long>, string, string> G = (d, k) => d != null && d.ContainsKey(k) ? d[k].ToString("N0", es) : "0";
            _counters.Lines.Add(new CountersView.Line { Name = "Estadísticas operativas (tabla stats · «Hoy» = día UTC)", Head = true });
            Action<string, string> L = (name, key) => _counters.Lines.Add(new CountersView.Line { Name = name, V = new[] { "—", "—", G(today, key), G(all, key) } });
            L("rx_rf · recepciones RF", "rx_rf"); L("rx_is · APRS-IS SIN CWOP", "rx_is"); L("rx_cwop · observaciones CWOP", "rx_cwop"); L("rf_to_is_forwarded · reenviados", "rf_to_is_forwarded"); L("rf_to_is_duplicate · duplicados (desde alpha4)", "rf_to_is_duplicate");
            L("rf_to_is_rejected · rechazos (hasta alpha3 + duplicados)", "rf_to_is_rejected"); L("is_to_rf_rejected · IS→RF rechazados", "is_to_rf_rejected"); L("rx_rf_invalid · RX inválidos", "rx_rf_invalid");
            long Gv(string k) { return all.ContainsKey(k) ? all[k] : 0; }
            var rg = RegistryReader.Count(db, new RegFilter { OwnCall = OwnCall() ?? "" }); if (rg != null)
            {
                string D(long a, long b) { return a == b ? "= (coincide)" : "difiere en " + Math.Abs(a - b).ToString("N0", es); }
                _counters.Lines.Add(new CountersView.Line { Name = "Conciliación: RX RF (Registro vs stats)", V = new[] { "—", "—", "—", D(rg.ByKind[0], Gv("rx_rf")) } });
                _counters.Lines.Add(new CountersView.Line { Name = "Conciliación: APRS-IS (Registro vs rx_is + rx_cwop)", V = new[] { "—", "—", "—", D(rg.ByKind[1], Gv("rx_is") + Gv("rx_cwop")) } });
                _counters.Lines.Add(new CountersView.Line { Name = "Conciliación: reenvíos (gate_log vs stats)", V = new[] { "—", "—", "—", D(rg.ByKind[4], Gv("rf_to_is_forwarded") + Gv("rf_to_is_rejected") + Gv("rf_to_is_duplicate")) } });
            }
            _counterDefs += " Estadísticas: se cuentan por día UTC desde que existe cada clave y NO se reescriben; «rx_is» excluye CWOP (se cuenta aparte en «rx_cwop»: APRS-IS del Registro = rx_is + rx_cwop); «rf_to_is_rejected» incluyó duplicados hasta alpha3 (desde alpha4 los duplicados van en «rf_to_is_duplicate»); el reenvío del Registro sale de «gate_log» (existe desde el esquema v2: las recepciones RF anteriores no tienen traza y por eso la conciliación puede diferir).";
        }

        private void ShowPolicy()
        {
            _bounds = RegistryReader.Bounds(DbPath()); _boundsAt = DateTime.UtcNow; var b = _bounds; var es = CultureInfo.GetCultureInfo("es");
            string txt = b == null ? "No se pudo leer la base." : "Qué hay almacenado (real):\n  · Recepciones " + b.Receptions.ToString("N0", es) + " · paquetes únicos " + b.Packets.ToString("N0", es) + " · transmisiones " + b.Tx.ToString("N0", es) + " · reenvíos " + b.Gate.ToString("N0", es) + " · eventos " + b.Events.ToString("N0", es) + " · mensajes " + b.Messages.ToString("N0", es) + "\n  · Desde " + (b.OldestMs.HasValue ? TimeText(b.OldestMs.Value) : "—") + " hasta " + (b.NewestMs.HasValue ? TimeText(b.NewestMs.Value) : "—") +
                "\n\nPolítica vigente en el código: paquetes y recepciones " + b.RetainPacketDays + " días, eventos " + b.RetainEventDays + " días, mensajes 365 días, tope " + (b.MaxBytes / 1048576) + " MB (lo que ocurra primero).\nPolítica aprobada (17/11/2026): 7 días y 256 MB, selección por país o continente, «guardar también las zonas que exploro», recorridos guardados sin vencimiento aparte.\n\nEstado real:\n  · Implementado: tope de 256 MB, retención por antigüedad, recorridos guardados sin vencimiento en guardados.db (no los toca la retención).\n  · NO implementado: reducir a 7 días (no se hace automáticamente porque purgaría datos existentes: requiere autorización expresa), selección por país/continente y guardado de zonas exploradas.\n\nCómo leer una tabla vacía: «no recibido» = no hay eventos en el período aunque sí datos almacenados; «no almacenado» = el período es anterior al primer dato guardado; «vencido» = fue anterior a la retención y ya se purgó. La aplicación no puede distinguir estos dos últimos casos para fechas anteriores al primer dato.";
            Ui.Info(FindForm(), "Política de almacenamiento e historial", txt);
        }

        // ------------------------------------------------------------------ exportacion
        private void Export()
        {
            if (_total == 0) { if (Notify != null) Notify("No hay eventos que exportar con los filtros actuales."); return; }
            string name = "registro-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv";
            using (var dlg = new SaveFileDialog { Title = "Exportar el Registro (conjunto consultado)", FileName = name, Filter = "CSV (UTF-8, Excel)|*.csv" })
            {
                if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return; string path = dlg.FileName, db = DbPath(); var f = _f; long expected = _total; var form = FindForm();
                System.Threading.Tasks.Task.Run(() =>
                {
                    long n = 0; string err = null; try { n = ExportTo(path, db, f); } catch (Exception ex) { err = ex.Message; }
                    try { form.BeginInvoke(new Action(() => { if (Notify != null) Notify(err != null ? "No se pudo exportar: " + err : "Registro exportado: " + n.ToString("N0", CultureInfo.GetCultureInfo("es")) + " eventos (de " + expected.ToString("N0", CultureInfo.GetCultureInfo("es")) + " consultados) en " + path); })); } catch (Exception) { }
                });
                if (Notify != null) Notify("Exportando " + expected.ToString("N0", CultureInfo.GetCultureInfo("es")) + " eventos…");
            }
        }
        /// <summary>Escribe TODO el conjunto consultado (sin tope) en CSV UTF-8 con BOM: hora UTC y local, evento, indicativo, destino, tipo, ruta, procedencia, resultado, contenido y trama original disponible.</summary>
        private static long ExportTo(string path, string db, RegFilter f)
        {
            long n = 0;
            using (var w = new StreamWriter(path, false, new UTF8Encoding(true)))
            {
                w.WriteLine("fecha_hora_utc;fecha_hora_local;evento;indicativo;destino;tipo;ruta;procedencia;resultado;contenido;trama_aprs;tipo_de_trama;id");
                n = RegistryReader.Export(db, f, (r, raw) => w.WriteLine(string.Join(";", new[] { r.TimeUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture), r.TimeUtc.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture), r.EventText, r.Call, r.Dest, r.Type, r.Route, r.Origin, r.Status, r.Content, raw, r.Src == "msg" ? "solo texto del mensaje" : r.Kind == RegKind.RxRf || r.Kind == RegKind.RxIs || r.Kind == RegKind.Gate ? "reconstruida (TNC2)" : r.Kind == RegKind.System ? "no aplica" : "conservada", r.Key }.Select(Csv))));
            }
            return n;
        }
        private static string Csv(string s) { s = s ?? ""; s = s.Replace("\r", " ").Replace("\n", " "); if (s.StartsWith("=") || s.StartsWith("+") || s.StartsWith("@") || s.StartsWith("-")) s = "'" + s; return s.IndexOfAny(new[] { ';', '"' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s; }

        // ------------------------------------------------------------------ preferencias y accesos
        private bool _loadingPrefs;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public string Prefs
        {
            get { return string.Join(";", "own=" + (_own ? 1 : 0), "period=" + _period.SelectedIndex, "kinds=" + string.Join("", _kinds.Select(k => k.On ? "1" : "0")), "filters=" + (_filtersOpen ? 1 : 0), "detail=" + (_detailOpen ? 1 : 0), "utc=" + (_utc ? 1 : 0), "tab=" + _insp.Tab, "detailh=" + (_userDetailH > 0 ? _userDetailH : _detailWrap.Height), "filterw=" + _filters.Width, "mode=" + (_mode == Mode.Live ? "live" : "hist")); }
            set
            {
                if (string.IsNullOrEmpty(value)) return; _loadingPrefs = true; _suspend = true;
                try
                {
                    foreach (var kv in value.Split(';')) { var p = kv.Split('='); if (p.Length != 2) continue; int n; int.TryParse(p[1], out n);
                        switch (p[0]) { case "own": _own = n == 1; break; case "period": if (n >= 0 && n < 4) _period.SelectedIndex = n; break; case "kinds": for (int i = 0; i < _kinds.Length && i < p[1].Length; i++) { _kinds[i].Fill = p[1][i] == '1' ? T.Sel : Color.Empty; _kinds[i].Invalidate(); } break; case "filters": SetFiltersOpen(n == 1); break; case "detail": SetDetailOpen(n == 1); break; case "utc": _utc = n == 1; break; case "tab": if (n >= 0 && n < 3) SetTab(n); break; case "detailh": if (n >= T.S(120) && n < T.S(900)) { _detailWrap.Height = n; _userDetailH = n; _detailSized = true; } break; case "filterw": if (n >= T.S(200) && n < T.S(500)) _filters.Width = n; break; case "mode": _mode = Mode.Live; break; } }
                }
                finally { _suspend = false; _loadingPrefs = false; }
                UpdateOwnUi(); ApplyModeUi();
            }
        }
        private void SavePrefs() { if (_loadingPrefs || _suspend || PrefsChanged == null) return; PrefsChanged(Prefs); }

        /// <summary>Se llama al entrar en el espacio: relee el conjunto con el periodo vigente.</summary>
        /// <summary>Visor 3D → Registro: muestra todo el historial (sin periodo) filtrado por el indicativo de la observacion; el filtro queda visible y se limpia con «Limpiar».</summary>
        public void ClearFilterForTest() { ClearFilters(); }
        public void FocusStation(string call, long timeMs) { _own = false; _period.SelectedIndex = 3; _tCall.Text = call ?? ""; SetFiltersOpen(true); QueryChanged(false); }

        public void OnShown() { if (!_detailSized && Height > 200) { _detailWrap.Height = Math.Max(T.S(250), Math.Min(Height * 45 / 100, T.S(420))); _userDetailH = _detailWrap.Height; _detailSized = true; } if (_mode == Mode.Live) _ceiling = null; UpdateOwnUi(); ApplyModeUi(); Requery(); LayoutFilters(); LayoutTabRow(); FitDetail(); }

        /// <summary>«Ver en el Registro» desde el mapa o desde una estacion: todo el historial de esa estacion, todas las clases de evento.</summary>
        public void ShowStation(string call)
        {
            _suspend = true; _own = false; _period.SelectedIndex = 3; foreach (var k in _kinds) { k.Fill = T.Sel; k.Invalidate(); } _type.SelectedIndex = 0; _origin.SelectedIndex = 0; _status.SelectedIndex = 0; _cls.SelectedIndex = 0; _tDest.Text = ""; _search.Text = ""; _tCall.Text = call ?? ""; ShowInsights(false); _suspend = false; UpdateOwnUi(); SetFiltersOpen(true); _mode = Mode.Live; _ceiling = null; ApplyModeUi(); Requery();
        }

        /// <summary>Autoprueba de disposicion: controles de la cabecera y de la fila de pestanas dentro de su contenedor y sin solaparse. Vacio = correcto.</summary>
        public string LayoutIssues()
        {
            var bad = new List<string>();
            foreach (var (name, host) in new[] { ("cabecera", _head), ("pestañas", _insp.TabRow) })
            {
                var kids = host.Controls.Cast<Control>().Where(c => c.Visible && c.Width > 0).OrderBy(c => c.Left).ToList();
                foreach (var c in kids) if (c.Left < 0 || c.Right > host.Width || c.Top < 0 || c.Bottom > host.Height) bad.Add(name + ": " + (string.IsNullOrEmpty(c.AccessibleName) ? c.GetType().Name : c.AccessibleName) + " fuera");
                for (int i = 1; i < kids.Count; i++) if (kids[i].Left < kids[i - 1].Right - 1 && !(kids[i - 1] is Label && kids[i] is Label)) bad.Add(name + ": solape " + kids[i - 1].GetType().Name + "/" + kids[i].GetType().Name);
            }
            if (_filters.Visible) foreach (var c in _filters.Controls.Cast<Control>().Where(c => c.Visible)) if (c.Right > _filters.ClientSize.Width + 1) bad.Add("filtros: " + c.GetType().Name + " se sale");
            return string.Join("; ", bad);
        }
        public long ExportForTest(string path) { return ExportTo(path, DbPath(), _f); } public string CommsPeerForTest { get { return _commsPeer; } } public bool CommsEnabledForTest { get { return _bMsg.Enabled; } } public void OpenCommsForTest() { if (_commsPeer.Length > 0 && CommsRequested != null) CommsRequested(_commsPeer); } public void LocateForTest() { if (_locPos.HasValue && _sel != null && LocateRequested != null) LocateRequested(_sel.Call, _locPos.Value.Lat, _locPos.Value.Lon); }

        // ---- ganchos para las autopruebas
        public long Total { get { return _total; } } public RegCounts Counts { get { return _counts; } } public RegRow Selected { get { return _sel; } } public int SelectedIndex { get { return _selIndex; } } public string StateText { get { return _state.Text; } } public string CountText { get { return _count.Text; } } public string EmptyText { get { return _empty.Visible ? _empty.Text : ""; } }
        public string RawText { get { return _insp.RawText; } } public string DetailText { get { return _insp.DetailText; } } public int RelatedCount { get { return _insp.RelatedCount; } } public IEnumerable<string> RelatedTexts { get { return _insp.RelatedTexts; } } public bool FiltersOpen { get { return _filtersOpen; } } public bool LocateEnabled { get { return _bLoc.Enabled; } } public bool IsLive { get { return _mode == Mode.Live; } } public bool IsPaused { get { return _mode == Mode.Paused; } }
        public int GridRowCount { get { return _grid.RowCount; } } public int GridFirstRow { get { return _grid.RowCount > 0 ? _grid.FirstDisplayedScrollingRowIndex : 0; } } public RegFilter CurrentFilter { get { return _f; } }
        public RegRow RowAtIndex(int i) { return RowAt(i); } public void SelectAt(int i) { SelectIndex(i, true); var r = RowAt(i); if (r != null) { _selIndex = i; Select(r); } }
        public void SetOwn(bool own) { _own = own; QueryChanged(false); } public void SetPeriod(int i) { _period.SelectedIndex = i; } public void SetTabForTest(int t) { SetTab(t); } public void SetCall(string c) { _tCall.Text = c; Requery(); } public void SetKindOn(int i, bool on) { _kinds[i].Fill = on ? T.Sel : Color.Empty; QueryChanged(false); }
        public void SetModeForTest(int m) { SetMode((Mode)m); } public void Collapse(bool filters, bool detail) { SetFiltersOpen(!filters); SetDetailOpen(!detail); }
        public IEnumerable<Control> Controls2 { get { return new Control[] { _head, _filters, _grid, _detailWrap, _insp.TabRow, _insp }; } }
        public Rectangle GridBounds { get { return _grid.RectangleToScreen(_grid.ClientRectangle); } } public Rectangle FiltersBounds { get { return _filters.Visible ? _filters.Bounds : Rectangle.Empty; } } public Rectangle DetailBounds { get { return _detailWrap.Visible ? _detailWrap.Bounds : Rectangle.Empty; } }
        public void ShowCountersForTest() { ShowCounters(); } public string CountersText() { return string.Join("\n", _counters.Lines.Select(l => l.Name + "|" + string.Join("|", l.V.Select(v => v ?? "")))); } public void CloseCounters() { _popCounters.Close(); }
    }
}
