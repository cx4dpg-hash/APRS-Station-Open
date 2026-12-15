// Vista «Graficos» de la ventana Detalles: una magnitud de UN indicativo (SSID exacto) en las ultimas 24 horas o 7 dias del historial conservado. Dibujo propio, sin librerias. No interpola ni promedia:
// cada punto es una observacion real y se puede abrir. Solo lectura; se carga al abrir la pestana y no se actualiza en vivo.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using AprsStation.Runtime;

namespace AprsStation.App
{
    internal sealed class ChartsView : Panel
    {
        private const long Day = 86_400_000L;
        private readonly Panel _top = new Panel { BackColor = T.Panel, Dock = DockStyle.Top }, _bottom = new Panel { BackColor = T.Panel, Dock = DockStyle.Bottom };
        private readonly ThemedChoice _choice = new ThemedChoice();
        private readonly FlatBtn _both = new FlatBtn { Plain = true, Text = "Ambas", Font = T.Ui, MinW = 60, Visible = false }, _first = new FlatBtn { Plain = true, Text = "Viento", Font = T.Ui, MinW = 60, Visible = false }, _second = new FlatBtn { Plain = true, Text = "Ráfaga", Font = T.Ui, MinW = 60, Visible = false };
        private int _only = -1; private bool _several;
        private readonly FlatBtn _day = new FlatBtn { Plain = true, Text = "24 h", Font = T.Ui, MinW = 60 }, _week = new FlatBtn { Plain = true, Text = "7 días", Font = T.Ui, MinW = 70 };
        private readonly FlatBtn _open = new FlatBtn { Plain = true, Text = "Abrir observación", Font = T.Ui, MinW = 130 };
        private readonly Label _detail = new Label { BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
        private readonly Label _note = new Label { BackColor = T.Panel, ForeColor = T.Muted, Font = T.Small, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
        private readonly SeriesChart _chart = new SeriesChart { Dock = DockStyle.Fill };
        private (List<SeriesInput> Inputs, List<SeriesDefinition> Definitions)? _data; private StationSeriesSet _set; private long _toMs; private bool _week7, _utc, _filling; private string _key = "";

        /// <summary>Se pide mostrar la observacion original del punto elegido.</summary>
        public event Action<RegRow> ObservationRequested;

        public ChartsView()
        {
            BackColor = T.Panel; _top.Height = T.S(38); _bottom.Height = T.S(58);
            _top.Controls.AddRange(new Control[] { _choice, _both, _first, _second, _day, _week });
            _both.Click += (s, e) => SelectSeries(-1); _first.Click += (s, e) => SelectSeries(0); _second.Click += (s, e) => SelectSeries(1); _bottom.Controls.AddRange(new Control[] { _detail, _open, _note });
            Controls.Add(_chart); Controls.Add(_bottom); Controls.Add(_top);
            _top.Resize += (s, e) => LayoutBars(); _bottom.Resize += (s, e) => LayoutBars();
            _day.Click += (s, e) => SetPeriod(false); _week.Click += (s, e) => SetPeriod(true);
            _choice.SelectedIndexChanged += (s, e) => { if (!_filling && _set != null && _choice.SelectedIndex >= 0 && _choice.SelectedIndex < _set.Quantities.Count) { _key = _set.Quantities[_choice.SelectedIndex].Key; _only = -1; ShowQuantity(); } };
            _chart.SelectionChanged += ShowSelection; _chart.OpenRequested += Open; _open.Click += (s, e) => Open();
        }

        public SeriesChart Chart { get { return _chart; } }
        public StationSeriesSet Set { get { return _set; } }
        public bool Week { get { return _week7; } }
        public string DetailText { get { return _detail.Text; } }
        public string NoteText { get { return _note.Text; } }
        public IReadOnlyList<string> Choices { get { return _choice.Items; } }
        public FlatBtn OpenButton { get { return _open; } }
        public FlatBtn WeekButton { get { return _week; } }
        public FlatBtn BothButton { get { return _both; } }
        public FlatBtn FirstSeriesButton { get { return _first; } }
        public FlatBtn SecondSeriesButton { get { return _second; } }
        /// <summary>Serie a la vista cuando la magnitud trae dos: 0 viento, 1 rafaga, -1 ambas.</summary>
        public int SeriesShown { get { return _only; } }

        /// <summary>Muestra una sola de las dos series o ambas; la seleccion queda en el punto mas cercano en el tiempo al que estaba elegido.</summary>
        public void SelectSeries(int serie)
        {
            if (!_several) return; var at = _chart.Selected?.Point.AtMs; _only = serie; ShowQuantity(); if (at.HasValue) _chart.SelectNear(at.Value);
        }
        public long LoadMillis { get; private set; }
        public int RequiredHeight { get { return T.S(300); } }
        public bool Fits { get { return _chart.Height >= T.S(140) && _open.Right <= _bottom.Width && _week.Right <= _top.Width && (!_several || (_choice.Right <= _both.Left && _second.Right <= _day.Left && _choice.Width >= T.S(180))); } }
        public bool SelectQuantity(string key) { if (_set == null) return false; int i = _set.Quantities.ToList().FindIndex(q => q.Key == key || q.Title == key); if (i < 0) return false; _choice.SelectedIndex = i; if (_key != _set.Quantities[i].Key) _only = -1; _key = _set.Quantities[i].Key; ShowQuantity(); return true; }

        public void Load(string dbPath, string call, bool utc, long nowMs)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            _utc = utc; _toMs = nowMs; _week7 = false; _key = ""; _only = -1; _data = RegistryReader.SeriesData(dbPath, call, nowMs - 7 * Day, nowMs);
            SetPeriod(false); LoadMillis = clock.ElapsedMilliseconds;
        }

        public void SetPeriod(bool week)
        {
            _week7 = week; _day.Fill = week ? Color.Empty : T.Sel; _week.Fill = week ? T.Sel : Color.Empty; _day.Invalidate(); _week.Invalidate();
            _set = _data is { } d ? StationSeriesBuilder.Build(d.Inputs, d.Definitions, _toMs - (week ? 7 : 1) * Day, _toMs) : null;
            _filling = true;
            try
            {
                var list = _set == null ? new List<StationQuantity>() : _set.Quantities.ToList();
                _choice.SetItems(list.Select(q => q.Title + " (" + q.Unit + ")").ToArray()); _choice.Enabled = list.Count > 0;
                int i = list.FindIndex(q => q.Key == _key); if (i > 0) _choice.SelectedIndex = i;
            }
            finally { _filling = false; }
            ShowQuantity();
        }

        private void ShowQuantity()
        {
            var q = _set != null && _choice.SelectedIndex >= 0 && _choice.SelectedIndex < _set.Quantities.Count ? _set.Quantities[_choice.SelectedIndex] : null;
            if (q != null && _key.Length == 0) _key = q.Key;
            string period = _week7 ? "los últimos 7 días" : "las últimas 24 horas";
            string empty = _set == null ? "No se pudo leer el historial local." : "Sin magnitudes con unidad en " + period + " para este SSID.";
            var note = new List<string> { "Hasta " + When(_toMs) };
            if (_set != null && (_set.BareChannels > 0 || _set.DigitalChannels > 0))
            {
                var o = new List<string>(); if (_set.BareChannels > 0) o.Add(_set.BareChannels + (_set.BareChannels == 1 ? " canal analógico" : " canales analógicos") + " sin unidad publicada");
                if (_set.DigitalChannels > 0) o.Add(_set.DigitalChannels + " canales digitales"); note.Add("fuera del gráfico: " + string.Join(" y ", o));
            }
            if (q != null) note.Add(q.PointsOnly ? "solo puntos" : "los huecos no se interpolan");
            if (q != null && q.Series.Any(s => s.Points.Any(p => p.Later))) note.Add("punto hueco: definición posterior");
            _note.Text = string.Join(" · ", note);
            _several = q != null && q.Series.Count > 1;
            if (_several) { _first.Text = q.Series[0].Name; _second.Text = q.Series[1].Name; foreach (var (b, n) in new[] { (_both, -1), (_first, 0), (_second, 1) }) { b.Fill = _only == n ? T.Sel : Color.Empty; b.Invalidate(); } }
            _both.Visible = _first.Visible = _second.Visible = _several; LayoutBars();
            _chart.Show_(q, _set?.FromMs ?? _toMs - Day, _toMs, _week7, _utc, empty, _several ? _only : -1); ShowSelection();
        }

        private string When(long ms) { var d = DateTimeOffset.FromUnixTimeMilliseconds(ms); return (_utc ? d.UtcDateTime : d.LocalDateTime).ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture) + (_utc ? " UTC" : ""); }

        private void ShowSelection()
        {
            var sel = _chart.Selected; _open.Enabled = sel != null; _open.Invalidate();
            if (sel == null) { _detail.Text = ""; return; }
            var (name, p, unit) = sel.Value;
            // las conversiones meteorologicas se muestran con la misma precision que la ficha
            string format = _chart.Quantity.Key is "wx:temp" or "wx:wind" or "wx:pres" ? "0.0" : "0.###";
            string mark = _chart.Quantity.Series.Count > 1 ? SeriesChart.Symbol(_chart.SelectedSerie) + " " : "";
            _detail.Text = mark + name + ": " + p.Value.ToString(format, CultureInfo.InvariantCulture) + (unit == "°" ? "" : " ") + unit + " · Recibido " + When(p.AtMs) + " · " + p.Media + (p.Notes.Length > 0 ? " · " + p.Notes : "")
                + (p.Break == SeriesBreak.EquationChange ? " · cambió la ecuación" : "");
        }

        private void Open() { var sel = _chart.Selected; if (sel != null) ObservationRequested?.Invoke(sel.Value.Point.Row); }

        private void LayoutBars()
        {
            int w = _top.Width, right = w - T.S(10);
            _week.SetBounds(right - T.S(76), T.S(6), T.S(76), T.S(26)); _day.SetBounds(right - T.S(144), T.S(6), T.S(64), T.S(26));
            int free = _day.Left - T.S(10);
            if (_several) { _second.SetBounds(free - T.S(68), T.S(6), T.S(68), T.S(26)); _first.SetBounds(_second.Left - T.S(68), T.S(6), T.S(64), T.S(26)); _both.SetBounds(_first.Left - T.S(68), T.S(6), T.S(64), T.S(26)); free = _both.Left - T.S(10); }
            _choice.SetBounds(T.S(10), T.S(7), Math.Max(T.S(120), Math.Min(T.S(440), free - T.S(10))), T.S(24));
            int bw = _bottom.Width;
            _open.SetBounds(bw - T.S(160), T.S(4), T.S(150), T.S(26)); _detail.SetBounds(T.S(10), T.S(3), Math.Max(20, bw - T.S(178)), T.S(28)); _note.SetBounds(T.S(10), T.S(34), Math.Max(20, bw - T.S(20)), T.S(20));
        }
    }

    internal sealed class SeriesChart : Control
    {
        private StationQuantity _q; private long _from, _to; private bool _week, _utc; private string _empty = ""; private int _only = -1;
        private readonly List<(int Serie, int Index)> _order = new List<(int, int)>(); private int _sel = -1;
        public event Action SelectionChanged;
        public event Action OpenRequested;

        public SeriesChart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = T.Panel; TabStop = true; AccessibleName = "Gráfico: flechas para recorrer los puntos, Intro para abrir la observación";
        }

        public StationQuantity Quantity { get { return _q; } }
        public int PointCount { get { return _order.Count; } }
        /// <summary>Orden de la serie del punto elegido (0 = primera); -1 sin seleccion.</summary>
        public int SelectedSerie { get { return _q == null || _sel < 0 || _sel >= _order.Count ? -1 : _order[_sel].Serie; } }
        /// <summary>Con dos series, cada una tiene su trazo y su marcador: continuo y circulo la primera (viento), discontinuo y rombo la segunda (rafaga).</summary>
        public static string Symbol(int serie) { return serie == 1 ? "◆" : "●"; }
        private static Color SerieColor(int s) { return s == 0 ? T.Info : T.Warn; }
        private static Pen SerieLine(int s) { var p = new Pen(SerieColor(s), 1.4f) { LineJoin = LineJoin.Round }; if (s == 1) p.DashPattern = new[] { 5f, 3f }; return p; }
        private static void Marker(Graphics g, int serie, Brush fill, Pen outline, float x, float y, float r)
        {
            if (serie == 1) { r *= 1.35f; var d = new[] { new PointF(x, y - r), new PointF(x + r, y), new PointF(x, y + r), new PointF(x - r, y) }; if (fill != null) g.FillPolygon(fill, d); if (outline != null) g.DrawPolygon(outline, d); }
            else { if (fill != null) g.FillEllipse(fill, x - r, y - r, r * 2, r * 2); if (outline != null) g.DrawEllipse(outline, x - r, y - r, r * 2, r * 2); }
        }
        public (string Name, SeriesPoint Point, string Unit)? Selected
        {
            get { if (_q == null || _sel < 0 || _sel >= _order.Count) return null; var (s, i) = _order[_sel]; return (_q.Series[s].Name, _q.Series[s].Points[i], _q.Unit); }
        }

        private bool Shown(int serie) { return _only < 0 || _only == serie; }

        public void Show_(StationQuantity q, long from, long to, bool week, bool utc, string empty, int only = -1)
        {
            _q = q; _from = from; _to = to; _week = week; _utc = utc; _empty = empty; _only = only; _order.Clear();
            if (q != null) for (int s = 0; s < q.Series.Count; s++) if (Shown(s)) for (int i = 0; i < q.Series[s].Points.Count; i++) _order.Add((s, i));
            if (q != null) _order.Sort((a, b) => { int c = q.Series[a.Serie].Points[a.Index].AtMs.CompareTo(q.Series[b.Serie].Points[b.Index].AtMs); return c != 0 ? c : a.Serie.CompareTo(b.Serie); });
            _sel = _order.Count - 1; Invalidate();
        }

        /// <summary>Elige un punto por su orden cronologico (teclado y pruebas).</summary>
        public void SelectAt(int index) { if (_order.Count == 0) return; _sel = Math.Max(0, Math.Min(_order.Count - 1, index)); Invalidate(); SelectionChanged?.Invoke(); }

        public void SelectNear(long atMs)
        {
            if (_order.Count == 0) return; int best = 0; long d = long.MaxValue;
            for (int i = 0; i < _order.Count; i++) { var (s, k) = _order[i]; long x = Math.Abs(_q.Series[s].Points[k].AtMs - atMs); if (x < d) { d = x; best = i; } }
            SelectAt(best);
        }

        /// <summary>Posicion en pantalla del punto de ese orden (pruebas de la seleccion con el raton).</summary>
        public Point LocationOf(int index) { var a = Plot(); var (lo, hi, _) = Range(); var (s, i) = _order[index]; var p = _q.Series[s].Points[i]; return Point.Round(new PointF(X(a, p.AtMs), Y(a, p.Value, lo, hi))); }
        public void ClickAtForTest(Point p) { Pick(p); }

        private Rectangle Plot() { return new Rectangle(T.S(62), T.S(22), Math.Max(10, Width - T.S(76)), Math.Max(10, Height - T.S(46))); }
        private float X(Rectangle a, long ms) { return a.Left + (float)((ms - _from) / (double)Math.Max(1, _to - _from) * a.Width); }
        private static float Y(Rectangle a, double v, double lo, double hi) { return a.Bottom - (float)((v - lo) / (hi - lo) * a.Height); }

        private (double Lo, double Hi, double Step) Range()
        {
            if (_q.Key == "wx:dir") return (0, 360, 90);
            double lo = double.MaxValue, hi = double.MinValue;
            foreach (var (s, k) in _order) { var p = _q.Series[s].Points[k]; lo = Math.Min(lo, p.Value); hi = Math.Max(hi, p.Value); }
            if (hi - lo < 1e-9) { double d = Math.Max(1, Math.Abs(hi) * 0.01); lo -= d; hi += d; } else { double d = (hi - lo) * 0.08; lo -= d; hi += d; }
            if (_q.Key is "wx:wind" or "wx:hum") lo = Math.Max(0, lo); if (_q.Key == "wx:hum") hi = Math.Min(100, hi); if (hi <= lo) hi = lo + 1;
            double raw = (hi - lo) / 4, pow = Math.Pow(10, Math.Floor(Math.Log10(raw))), m = raw / pow;
            double step = (m <= 1 ? 1 : m <= 2 ? 2 : m <= 5 ? 5 : 10) * pow;
            return (lo, hi, step);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel);
            if (_q == null || _order.Count == 0) { TextRenderer.DrawText(g, _empty, T.Ui, ClientRectangle, T.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak); return; }
            var a = Plot(); var (lo, hi, step) = Range();
            using (var grid = new Pen(Color.FromArgb(0x3A, 0x3A, 0x3A)))
            {
                for (double v = Math.Ceiling(lo / step - 1e-9) * step; v <= hi + step * 1e-6; v += step)
                {
                    float y = Y(a, v, lo, hi); g.DrawLine(grid, a.Left, y, a.Right, y);
                    TextRenderer.DrawText(g, (Math.Abs(v) < step * 1e-6 ? 0 : v).ToString("0.######", CultureInfo.InvariantCulture), T.Small, new Rectangle(0, (int)y - T.S(9), a.Left - T.S(6), T.S(18)), T.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                }
                DateTime ShownAt(long ms) { var d = DateTimeOffset.FromUnixTimeMilliseconds(ms); return _utc ? d.UtcDateTime : d.LocalDateTime; }
                var start = ShownAt(_from); var tick = start.Date; var every = _week ? TimeSpan.FromDays(1) : TimeSpan.FromHours(4);
                float lastRight = float.MinValue;
                for (; ; tick += every)
                {
                    long ms = new DateTimeOffset(DateTime.SpecifyKind(tick, _utc ? DateTimeKind.Utc : DateTimeKind.Local)).ToUnixTimeMilliseconds();
                    if (ms > _to) break; if (ms < _from) continue;
                    float x = X(a, ms); g.DrawLine(grid, x, a.Top, x, a.Bottom);
                    string label = tick.ToString(_week || tick.Hour == 0 ? "dd/MM" : "HH:mm", CultureInfo.InvariantCulture); int w = TextRenderer.MeasureText(label, T.Small).Width; float left = Math.Min(x - w / 2f, Width - w);
                    if (left > lastRight + T.S(4)) { TextRenderer.DrawText(g, label, T.Small, new Point((int)left, a.Bottom + T.S(4)), T.Muted); lastRight = left + w; }
                }
            }
            using (var axis = new Pen(T.Line)) { g.DrawLine(axis, a.Left, a.Top, a.Left, a.Bottom); g.DrawLine(axis, a.Left, a.Bottom, a.Right, a.Bottom); }
            TextRenderer.DrawText(g, _q.Unit, T.SmallB, new Point(T.S(8), T.S(3)), T.Muted);

            int legend = a.Left + T.S(8); bool several = _q.Series.Count > 1;
            for (int s = 0; s < _q.Series.Count; s++)
            {
                if (!Shown(s)) continue;
                var serie = _q.Series[s]; var color = SerieColor(s); var pts = serie.Points;
                using var line = SerieLine(s); using var solid = new Pen(color, 1.4f); using var fill = new SolidBrush(color); using var mark = new Pen(T.Muted) { DashStyle = DashStyle.Dash };
                if (several)
                {
                    g.DrawLine(line, legend, T.S(11), legend + T.S(30), T.S(11)); Marker(g, s, fill, null, legend + T.S(15), T.S(11), T.S(3.5f));
                    string text = serie.Name + (s == 1 ? " · discontinua ◆" : " · continua ●");
                    TextRenderer.DrawText(g, text, T.Small, new Point(legend + T.S(34), T.S(3)), T.Text); legend += T.S(52) + TextRenderer.MeasureText(text, T.Small).Width;
                }
                bool dense = pts.Count > a.Width / Math.Max(1, T.S(6)); var at = pts.Select(p => new PointF(X(a, p.AtMs), Y(a, p.Value, lo, hi))).ToArray();
                // cada tramo unido se traza de una vez para que el discontinuo no se reinicie en cada punto
                for (int i = 0, from = 0; i <= pts.Count; i++)
                    if (i == pts.Count || _q.PointsOnly || pts[i].Break != SeriesBreak.None) { if (i - from > 1) { var run = new PointF[i - from]; Array.Copy(at, from, run, 0, run.Length); g.DrawLines(line, run); } from = i; }
                float marked = float.MinValue;
                for (int i = 0; i < pts.Count; i++)
                {
                    var p = pts[i]; float x = at[i].X, y = at[i].Y;
                    bool alone = _q.PointsOnly || (p.Break != SeriesBreak.None && (i + 1 >= pts.Count || pts[i + 1].Break != SeriesBreak.None));
                    if (p.Break == SeriesBreak.EquationChange) { g.DrawLine(mark, x, a.Top, x, a.Bottom); TextRenderer.DrawText(g, "cambio de ecuación", T.Small, new Point((int)Math.Min(x + 2, a.Right - T.S(112)), a.Top), T.Muted); }
                    if (p.Later) Marker(g, s, null, solid, x, y, T.S(4));
                    else if (alone) Marker(g, s, fill, null, x, y, T.S(3));
                    else if (!dense) Marker(g, s, fill, null, x, y, several ? T.S(3) : T.S(2));
                    else if (several && x - marked >= T.S(22) + s) { Marker(g, s, fill, null, x, y, T.S(3)); marked = x; }       // con muchos puntos, un marcador cada tanto basta para reconocer la linea
                }
            }
            if (Selected is { } sel)
            {
                float x = X(a, sel.Point.AtMs), y = Y(a, sel.Point.Value, lo, hi);
                using var cross = new Pen(Color.FromArgb(0x70, 0xEA, 0xEA, 0xEA)); using var ring = new Pen(Color.White, 1.6f); using var core = new SolidBrush(SerieColor(SelectedSerie));
                g.DrawLine(cross, x, a.Top, x, a.Bottom); if (!sel.Point.Later) Marker(g, SelectedSerie, core, null, x, y, T.S(3.5f)); Marker(g, SelectedSerie, null, ring, x, y, T.S(6));
            }
            if (Focused) using (var f = new Pen(T.Line) { DashStyle = DashStyle.Dot }) g.DrawRectangle(f, 1, 1, Width - 3, Height - 3);
        }

        private void Pick(Point at)
        {
            if (_q == null || _order.Count == 0) return; var a = Plot(); var (lo, hi, _) = Range(); int best = -1; double d = double.MaxValue;
            for (int i = 0; i < _order.Count; i++)
            {
                var (s, k) = _order[i]; var p = _q.Series[s].Points[k]; double dx = X(a, p.AtMs) - at.X, dy = (Y(a, p.Value, lo, hi) - at.Y) * 0.5;     // manda la hora; la altura desempata
                if (dx * dx + dy * dy < d) { d = dx * dx + dy * dy; best = i; }
            }
            SelectAt(best);
        }

        protected override void OnMouseDown(MouseEventArgs e) { Focus(); if (e.Button == MouseButtons.Left) Pick(e.Location); base.OnMouseDown(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || k == Keys.Home || k == Keys.End || k == Keys.Enter || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) SelectAt(_sel - 1); else if (e.KeyCode == Keys.Right) SelectAt(_sel + 1); else if (e.KeyCode == Keys.Home) SelectAt(0); else if (e.KeyCode == Keys.End) SelectAt(_order.Count - 1);
            else if (e.KeyCode == Keys.Enter) OpenRequested?.Invoke(); else { base.OnKeyDown(e); return; }
            e.Handled = true;
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    }
}
