using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Runtime;

namespace AprsStation.App
{
    /// <summary>Ficha ampliada de una estacion (desde el Mapa o el Registro): vista «Estacion» (resumen del indicativo exacto), «Graficos» (sus ultimas 24 horas o 7 dias) e inspector comun sobre sus observaciones guardadas, de la mas reciente a la mas antigua. Solo lectura.</summary>
    internal sealed class PacketDetailForm : Form
    {
        private readonly PacketInspector _insp = new PacketInspector { Dock = DockStyle.Fill };
        private readonly StationView _station = new StationView { Dock = DockStyle.Fill };
        private readonly Panel _views = new Panel { BackColor = T.Panel, Dock = DockStyle.Top };
        private readonly FlatBtn _vStation = new FlatBtn { Plain = true, Text = "Estación", Font = T.Ui, MinW = 90 }, _vObs = new FlatBtn { Plain = true, Text = "Observaciones", Font = T.Ui, MinW = 110 };
        private readonly ChartsView _charts = new ChartsView { Dock = DockStyle.Fill, Visible = false };
        private readonly FlatBtn _vCharts = new FlatBtn { Plain = true, Text = "Gráficos", Font = T.Ui, MinW = 90 };
        private bool _onStation, _onCharts, _chartsLoaded; private string _db = ""; private bool _utc;
        private readonly LoadingPanel _wait = new LoadingPanel { Dock = DockStyle.Fill, Visible = false };
        private readonly System.Windows.Forms.Timer _poll = new System.Windows.Forms.Timer { Interval = 30 };
        private Task<(List<RegRow>, StationOverview)> _load; private bool _pendingFirst; private string _loadOwn = "";
        /// <summary>Solo autopruebas: demora la lectura en segundo plano para observar la carga.</summary>
        internal int TestLoadDelayMs;
        private readonly IconBtn _prev = new IconBtn("chevup", "Observación más reciente"), _next = new IconBtn("chevron", "Observación más antigua"), _copy = new IconBtn("copy", "Copiar la trama APRS (línea TNC2)");
        private readonly Label _pos = new Label { Font = T.Small, ForeColor = T.Muted, BackColor = T.Panel, TextAlign = ContentAlignment.MiddleRight };
        private List<RegRow> _rows = new List<RegRow>(); private int _index; private string _call = "";

        public PacketDetailForm()
        {
            AutoScaleMode = AutoScaleMode.None; BackColor = T.Panel; ForeColor = T.Text; Font = T.Ui; KeyPreview = true; ShowInTaskbar = false; StartPosition = FormStartPosition.CenterParent;
            Size = new Size(T.S(980), T.S(640)); MinimumSize = new Size(T.S(720), T.S(420));
            _insp.TabRow.Controls.AddRange(new Control[] { _prev, _next, _copy, _pos });
            _views.Height = T.S(36); _views.Controls.AddRange(new Control[] { _vStation, _vObs, _vCharts }); _vCharts.SetBounds(T.S(236), T.S(5), T.S(100), T.S(26)); _vStation.SetBounds(T.S(8), T.S(5), T.S(100), T.S(26)); _vObs.SetBounds(T.S(112), T.S(5), T.S(120), T.S(26));
            Controls.Add(_insp); Controls.Add(_station); Controls.Add(_charts); Controls.Add(_wait); Controls.Add(_views);
            _poll.Tick += (s, e) => Poll();
            _vStation.Click += (s, e) => ShowView(true); _vObs.Click += (s, e) => ShowView(false); _station.ObservationRequested += ShowObservation;
            _vCharts.Click += (s, e) => ShowCharts(); _charts.ObservationRequested += ShowObservation;
            _insp.TabRow.Resize += (s, e) => LayoutButtons(); _prev.Click += (s, e) => Go(_index - 1); _next.Click += (s, e) => Go(_index + 1);
            _copy.Click += (s, e) => { try { if (_insp.FrameText.Length > 0) Clipboard.SetText(_insp.FrameText); } catch (Exception) { } };
            _insp.RelatedActivated += (row, text) => { if (row != null) { _insp.Show(row); _copy.Enabled = _insp.FrameText.Length > 0; _pos.Text = "evento relacionado"; } };
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            _insp.HeightNeedChanged += () => Fit(true); Resize += (s, e) => Fit(false); ResizeEnd += (s, e) => _chosen = Height;
            DarkNative.TitleBar(this);
        }

        public PacketInspector Inspector { get { return _insp; } }
        public int Count { get { return _rows.Count; } }
        public StationView Station { get { return _station; } }
        public bool OnStation { get { return _onStation; } }
        public string PositionText { get { return _pos.Text; } }
        public FlatBtn StationTab { get { return _vStation; } }
        public FlatBtn ChartsTab { get { return _vCharts; } }
        public ChartsView Charts { get { return _charts; } }
        public bool OnCharts { get { return _onCharts; } }
        public bool Loading { get { return _load != null; } }
        public bool HasData { get; private set; }
        public string WaitText { get { return _wait.Visible ? _wait.Message : ""; } }

        public void ShowView(bool station) { if (HasData) Select_(station, false); }

        /// <summary>Pestana «Graficos»: el historial se lee la primera vez que se abre, no al abrir la ventana.</summary>
        public void ShowCharts()
        {
            if (!HasData) return;
            if (!_chartsLoaded) { _chartsLoaded = true; _charts.Load(_db, _call, _utc, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); }
            Select_(false, true);
        }

        private void Select_(bool station, bool charts)
        {
            _onStation = station; _onCharts = charts; if (!station && !charts && _pendingFirst) Go(_index); _station.Visible = station; _charts.Visible = charts; _insp.Visible = !station && !charts;
            _vStation.Fill = station ? T.Sel : Color.Empty; _vCharts.Fill = charts ? T.Sel : Color.Empty; _vObs.Fill = station || charts ? Color.Empty : T.Sel; _vStation.Invalidate(); _vObs.Invalidate(); _vCharts.Invalidate();
            if (station) _station.BringToFront(); else if (charts) _charts.BringToFront(); else { _insp.BringToFront(); LayoutButtons(); }
            Fit(true);
        }

        /// <summary>Muestra en el inspector la observacion original de un dato de la vista «Estacion» (aunque quede fuera del filtro de medio o de las ultimas listadas).</summary>
        public void ShowObservation(RegRow row)
        {
            if (row == null) return; int i = _rows.FindIndex(x => x.Key == row.Key);
            if (i >= 0) Go(i);
            else { _pendingFirst = false; _insp.Show(row); _copy.Enabled = _insp.FrameText.Length > 0; _pos.Text = "observación enlazada"; _prev.Enabled = _next.Enabled = _rows.Count > 0; }
            ShowView(false);
        }

        /// <summary>Carga en segundo plano la vista «Estacion» (historial completo de ese indicativo exacto) y sus observaciones; el filtro de medio solo limita la navegacion por observaciones. Vuelve enseguida: la ventana
        /// muestra un indicador hasta que llegan los datos. Una carga nueva o el cierre descartan la anterior.</summary>
        public void LoadStation(string dbPath, string call, string medium, string ownCall = "", bool utc = false)
        {
            _call = call; _db = dbPath; _utc = utc; _chartsLoaded = false; _insp.DbPath = () => dbPath; _insp.Utc = () => utc;
            Text = call + " · detalles" + (medium == null ? "" : medium == "RF" ? " · observaciones solo RF" : " · observaciones solo APRS-IS");
            _rows = new List<RegRow>(); _index = 0; _pendingFirst = false; HasData = false; _onStation = _onCharts = false;
            _station.Visible = _charts.Visible = _insp.Visible = false;
            foreach (var b in new[] { _vStation, _vObs, _vCharts }) { b.Fill = Color.Empty; b.Enabled = false; b.Invalidate(); }
            _prev.Enabled = _next.Enabled = _copy.Enabled = false; _pos.Text = "";
            _wait.Say("Cargando " + call + "…", true);
            int delay = TestLoadDelayMs;
            _load = Task.Run(() =>
            {
                if (delay > 0) System.Threading.Thread.Sleep(delay);
                return (RegistryReader.StationReceptions(dbPath, call, medium), RegistryReader.Overview(dbPath, call, ownCall));
            });
            _loadOwn = ownCall; _poll.Start();
        }

        /// <summary>Recoge en el hilo de la ventana la carga vigente. Solo existe la ultima pedida: un resultado atrasado no tiene donde llegar.</summary>
        private void Poll()
        {
            var t = _load; if (t == null || IsDisposed) { _poll.Stop(); return; }
            if (!t.IsCompleted) { _wait.Tick(); return; }
            _load = null; _poll.Stop();
            if (t.IsFaulted) { _ = t.Exception; _wait.Say("No se pudo leer el historial local de " + _call + ".", false); return; }
            var (rows, o) = t.Result;
            if (rows.Count == 0 && (o == null || o.IsEmpty)) { _wait.Say(o == null ? "No se pudo leer el historial local de " + _call + "." : "No hay datos conservados de " + _call + ".", false); return; }
            HasData = true; _wait.Visible = false; _rows = rows; _pendingFirst = rows.Count > 0;
            _vStation.Enabled = _vCharts.Enabled = o != null; _vObs.Enabled = rows.Count > 0;
            if (o != null) _station.Load(o, _loadOwn, _utc);
            ShowView(o != null);
        }

        /// <summary>Atiende la ventana hasta que termine la carga (autopruebas). true si hay datos a la vista.</summary>
        public bool WaitLoaded(int timeoutMs = 20000)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (_load != null && clock.ElapsedMilliseconds < timeoutMs) { Application.DoEvents(); System.Threading.Thread.Sleep(5); }
            return HasData;
        }

        protected override void OnFormClosed(FormClosedEventArgs e) { _load = null; _poll.Stop(); base.OnFormClosed(e); }
        protected override void Dispose(bool disposing) { if (disposing) { _load = null; _poll.Dispose(); } base.Dispose(disposing); }

        private void Go(int i)
        {
            if (_rows.Count == 0) return; _pendingFirst = false; _index = Math.Max(0, Math.Min(_rows.Count - 1, i)); _insp.Show(_rows[_index]);
            _prev.Enabled = _index > 0; _next.Enabled = _index < _rows.Count - 1; _copy.Enabled = _insp.FrameText.Length > 0;
            _pos.Text = "Observación " + (_index + 1).ToString(CultureInfo.InvariantCulture) + " de " + _rows.Count.ToString(CultureInfo.InvariantCulture);
        }

        private void LayoutButtons()
        {
            var row = _insp.TabRow; int h = row.Height, right = row.Width - T.S(8); _insp.LayoutTabs();
            foreach (var b in new Control[] { _copy, _next, _prev }) { b.SetBounds(right - T.S(28), (h - T.S(28)) / 2, T.S(28), T.S(28)); right -= T.S(30); }
            _pos.SetBounds(right - T.S(190), 0, T.S(186), h);
        }

        
        protected override void OnShown(EventArgs e) { base.OnShown(e); LayoutButtons(); Fit(false); }

        private bool _fitting; private int _chosen = T.S(640);      // alto elegido por el operador (o el inicial)
        /// <summary>La ventana no baja del alto que pide la ficha y crece si la siguiente pide mas, sin salirse del area de trabajo: si no cabe en la pantalla, la ficha se desplaza. Cuando la ficha vuelve a pedir menos (otra seleccion o una seccion plegada), recupera el alto elegido.</summary>
        private void Fit(bool needChanged)
        {
            if (_fitting || !HasData || !IsHandleCreated || WindowState != FormWindowState.Normal) return;
            _fitting = true;
            try
            {
                var wa = Screen.FromControl(this).WorkingArea; int content = _onStation ? _station.RequiredHeight(ClientSize.Width) : _onCharts ? _charts.RequiredHeight : _insp.RequiredHeight(ClientSize.Width);
                int need = Math.Min(wa.Height, Height - ClientSize.Height + _views.Height + content);
                MinimumSize = new Size(Math.Min(T.S(720), wa.Width), Math.Min(wa.Height, Math.Max(T.S(420), need)));
                int target = needChanged ? Math.Max(need, Math.Min(wa.Height, _chosen)) : Math.Max(need, Height); if (Height != target) Height = target;
                if (Visible && Bottom > wa.Bottom) Top = Math.Max(wa.Top, wa.Bottom - Height);
            }
            finally { _fitting = false; }
        }
    }

    /// <summary>Indicador de carga: mensaje y, mientras se lee, una barra sin porcentaje (no se conoce el avance).</summary>
    internal sealed class LoadingPanel : Control
    {
        private bool _busy; private int _phase;
        public string Message { get; private set; }
        public LoadingPanel() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = T.Panel; Message = ""; }
        public void Say(string message, bool busy) { Message = message; AccessibleName = message; _busy = busy; _phase = 0; Visible = true; BringToFront(); Invalidate(); }
        public void Tick() { _phase++; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel); int mid = Height / 2;
            TextRenderer.DrawText(g, Message, T.Ui, new Rectangle(T.S(10), mid - T.S(30), Math.Max(10, Width - T.S(20)), T.S(24)), T.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (!_busy) return;
            int w = Math.Min(T.S(260), Math.Max(20, Width - T.S(40))), x = (Width - w) / 2, block = w / 4, at = (_phase * T.S(7)) % (w + block) - block, from = Math.Max(0, at), to = Math.Min(w, at + block);
            using (var b = new SolidBrush(T.Track)) g.FillRectangle(b, x, mid + T.S(4), w, T.S(4));
            if (to > from) using (var b = new SolidBrush(T.Info)) g.FillRectangle(b, x + from, mid + T.S(4), to - from, T.S(4));
        }
    }
}
