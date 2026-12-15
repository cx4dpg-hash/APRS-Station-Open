// APRS Station 2.0: marco unico de la ventana. Barra superior delgada (nombre, cuatro espacios, estado, hora, alertas, Configuracion y controles de ventana propios),
// sin barra lateral ni barra inferior. Los cuatro espacios son Mapa, Registro, Comunicaciones y Visor 3D; Estado, Alertas, Diagnostico y Configuracion son herramientas
// transversales (paneles desplegables o vistas con «Cerrar» que devuelven al espacio y contexto anteriores). Las paginas internas (Pg.*) y su estado se conservan intactos.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using AprsStation.Runtime;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        internal enum Space { Map = 0, Log = 1, Comms = 2, View3D = 3 }
        internal static class PgX { public const int Config = 9, Cq = 10; }

        private TabBar _tabs; private StatusButton _stBtn; private TxChip _txChip; private Label _clock, _title; private IconBtn _btnBell, _btnCfg, _btnMin, _btnMax, _btnClose;
        private Popover _popStatus; private Label _stHead; private FlatBtn _stLinkDiag, _stLinkAlerts;
        private Panel _toolHead; private Label _toolTitle; private FlatBtn _toolClose; private int _toolReturn;
        private Panel _commsBar; private FlatBtn _cbMsg, _cbCq, _cbLib; private int _commsPage = Pg.Messages; private bool _want3d;
        private bool _chrome = true, _full; private Rectangle _preFull; private FormBorderStyle _preBorder; private FormWindowState _preState;
        private string _clockText = ""; private Font _titleFont;

        internal static bool IsToolPage(int p) { return p == Pg.Stations || p == Pg.Alerts || p == Pg.Tx || p == Pg.Monitor || p == PgX.Config; }
        private static string ToolTitle(int p) { return p == Pg.Stations ? "Lista de estaciones" : p == Pg.Alerts ? "Centro de alertas" : p == Pg.Tx ? "Transmisión APRS" : p == Pg.Monitor ? "Diagnóstico avanzado" : p == PgX.Config ? "Configuración" : ""; }

        /// <summary>Espacio principal al que pertenece la pagina actual (-1: una herramienta transversal abierta).</summary>
        internal int CurrentSpace
        {
            get { return IsToolPage(_page) ? -1 : _page == Pg.Summary ? (_sum3d || _want3d ? (int)Space.View3D : (int)Space.Map) : _page == Pg.Activity ? (int)Space.Log : (int)Space.Comms; }
        }

        private void BuildShell()
        {
            Text = "APRS Station 2.0"; MinimumSize = new Size(Math.Min(T.S(1000), Screen.PrimaryScreen.WorkingArea.Width), Math.Min(T.S(620), Screen.PrimaryScreen.WorkingArea.Height));
            _top.SuspendLayout(); _top.Controls.Clear(); _top.Height = T.S(30); _top.BackColor = T.Bg;
            _titleFont = new Font("Segoe UI Semibold", T.Ui.Size * 9.5f / 9f); _title = new Label { Text = "APRS Station 2.0", Font = _titleFont, ForeColor = T.Text, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, BackColor = T.Bg };
            _tabs = new TabBar { Height = _top.Height };
            _tabs.Tabs.Add(new TabBar.Tab { Text = "Mapa", Icon = "map" }); _tabs.Tabs.Add(new TabBar.Tab { Text = "Registro", Icon = "list" }); _tabs.Tabs.Add(new TabBar.Tab { Text = "Comunicaciones", Icon = "chat" }); _tabs.Tabs.Add(new TabBar.Tab { Text = "Visor 3D", Icon = "cube" });
            _tabs.Chosen = i => SetSpace((Space)i);
            _txChip = new TxChip(); _txChip.Click += (s, e) => ShowTool(Pg.Tx);
            _stBtn = new StatusButton(); _stBtn.Click += (s, e) => ToggleStatus();
            _clock = new Label { ForeColor = T.Muted, Font = T.Small, AutoSize = false, TextAlign = ContentAlignment.MiddleRight, BackColor = T.Bg };
            _btnBell = new IconBtn("bell", "Alertas") { Chrome = true }; _btnBell.Click += (s, e) => ToggleAlerts();
            _btnCfg = new IconBtn("gear", "Configuración") { Chrome = true }; _btnCfg.Click += (s, e) => ShowTool(PgX.Config);
            _btnMin = new IconBtn("minimize", "Minimizar") { Chrome = true }; _btnMin.Click += (s, e) => WindowState = FormWindowState.Minimized;
            _btnMax = new IconBtn("maximize", "Maximizar") { Chrome = true }; _btnMax.Click += (s, e) => { if (_full) ToggleFullscreen(); else WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; };
            _btnClose = new IconBtn("close", "Cerrar") { Chrome = true }; _btnClose.Click += (s, e) => Close();
            _top.Controls.AddRange(new Control[] { _title, _tabs, _txChip, _stBtn, _clock, _btnBell, _btnCfg, _btnMin, _btnMax, _btnClose });
            _topSepX = 0; _top.ResumeLayout();
            BuildRegistry(); BuildStatusPopover(); BuildToolHead(); BuildCommsBar(); BuildConfigView(); BuildAlertsPopover(); BuildMapOverlays();
            _pAct.Title = "Registro · recibido (RF y APRS-IS) y transmitido"; _pMon.Title = "Diagnóstico avanzado · monitor del motor";
            _content.Controls.AddRange(new Control[] { _toolHead, _commsBar, _cfg });
            Resize += (s, e) => { _btnMax.Icon = WindowState == FormWindowState.Maximized || _full ? "restore" : "maximize"; _btnMax.Invalidate(); Popover.CloseAny(); };
            KeyDown += OnShellKey; UpdateTabs(); LayoutTop(); InstallChrome();
        }

        // ------------------------------------------------------------------ barra superior
        /// <summary>Una sola barra: nombre, los cuatro espacios, TX, estado, hora, alertas, Configuracion y controles de ventana. Todo se mide con la fuente real (100, 125 y 150 %).</summary>
        private void LayoutTop()
        {
            if (_title == null || _top.Width < T.S(300)) return; int h = _top.Height, x = T.S(12), bw = T.S(40);
            { int tw = TextRenderer.MeasureText(_title.Text, _titleFont).Width + T.S(8); _title.SetBounds(x, 0, tw, h); x += tw + T.S(14); }
            int tabsX = x;
            int right = _top.Width;
            _btnClose.SetBounds(right - bw, 0, bw, h); _btnMax.SetBounds(right - 2 * bw, 0, bw, h); _btnMin.SetBounds(right - 3 * bw, 0, bw, h); right -= 3 * bw + T.S(6);
            _btnCfg.SetBounds(right - T.S(32), 0, T.S(32), h); right -= T.S(32); _btnBell.SetBounds(right - T.S(32), 0, T.S(32), h); right -= T.S(32) + T.S(6);
            int cw = TextRenderer.MeasureText("00 mmm 0000  00:00:00 UTC-0:00", T.Small).Width + T.S(10); bool showClock = right - cw - _tabs.Right - T.S(220) > 0;
            _clock.Visible = showClock; if (showClock) { _clock.SetBounds(right - cw, 0, cw, h); right -= cw + T.S(6); }
            _stBtn.SetBounds(right - _stBtn.Measure(), 0, _stBtn.Measure(), h); right = _stBtn.Left - T.S(4);
            _txChip.SetBounds(right - _txChip.Measure(), 0, _txChip.Measure(), h);
            { int avail = _txChip.Left - T.S(10) - tabsX; _tabs.Pad = _tabs.Measure(52) <= avail ? 52 : 34; _tabs.SetBounds(tabsX, 0, _tabs.Measure(), h); _tabs.Invalidate(); }      // ventana estrecha: pestanas mas compactas, nunca solapadas con el indicador TX
            _top.Invalidate();
        }

        private RegistryView _reg;
        /// <summary>Espacio Registro (Encargo 02): la vista nueva ocupa toda la pagina; la lista anterior de Actividad queda oculta (la usan las autopruebas heredadas).</summary>
        private void BuildRegistry()
        {
            _pAct.Flat = true; _act.Visible = false; _reg = new RegistryView { Dock = DockStyle.Fill }; _reg.DbPath = DbPath; _pAct.Controls.Add(_reg); _reg.BringToFront();
            _reg.OwnCall = () => _ownProf != null ? _ownProf.Station.FullCallsign : _ownPt.HasValue ? _ownPt.Value.Call : "";
            _reg.Insights.Own = OwnRef; _reg.Insights.ShowOnMap = ShowRecordOnMap;
            WireRegistryComms(); _reg.LocateRequested = (c, la, lo) => { SetSpace(Space.Map); _mapR.CenterAt(la, lo, 13); SelectSummaryTrack(c); }; _reg.Locate3DRequested = (c, t) => LocateIn3D(c, t);
            if (_set != null) _reg.Prefs = _set.RegistryPrefs; _reg.Notify = m => AddAlert("info", m); _reg.PrefsChanged = p => { if (_set == null) return; _set.RegistryPrefs = p; try { _set.Save(UiFile()); } catch (Exception) { } };
        }
        internal RegistryView RegistryViewForTest { get { return _reg; } }

        private ThemedChoice _stProfile; private readonly List<ThemedChoice> _profMirrors = new List<ThemedChoice>(); private bool _profSync;
        /// <summary>Selector de perfil con el aspecto del resto de la interfaz. Refleja al ComboBox del perfil (que sigue siendo la fuente de verdad) y le transmite la eleccion.</summary>
        private ThemedChoice MakeProfileChoice()
        {
            var c = new ThemedChoice { Font = T.Ui, AccessibleName = "Perfil activo" };
            c.SelectedIndexChanged += (s, e) => { if (_profSync) return; if (c.SelectedIndex >= 0 && c.SelectedIndex != _profiles.SelectedIndex) _profiles.SelectedIndex = c.SelectedIndex; };
            _profMirrors.Add(c); SyncProfileMirrors(); return c;
        }
        private void SyncProfileMirrors()
        {
            _profSync = true;
            try { var items = _profiles.Items.Cast<object>().Select(o => Convert.ToString(o)).ToArray(); foreach (var c in _profMirrors) { if (!c.Items.SequenceEqual(items)) c.SetItems(items); if (c.SelectedIndex != _profiles.SelectedIndex) c.SelectedIndex = _profiles.SelectedIndex; if (c.Enabled != _profiles.Enabled) c.Enabled = _profiles.Enabled; } }
            finally { _profSync = false; }
        }

        private void ToggleStatus() { if (_popStatus.IsOpen) { _popStatus.Close(); return; } LayoutStatusPopover(); _popStatus.ShowBelow(_stBtn, this); }

        /// <summary>Panel desplegable del estado: orden de inicio/parada, perfil, niveles RX/TX y el estado de cada servicio (con su detalle, desde la misma instantanea del motor).</summary>
        private void BuildStatusPopover()
        {
            _popStatus = new Popover { Width = T.S(440) }; _popStatus.Closed += () => { _stBtn.Open = false; _stBtn.Invalidate(); }; _popStatus.Opened += () => { _stBtn.Open = true; _stBtn.Invalidate(); };
            _stHead = new Label { ForeColor = T.Text, Font = T.UiB, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, BackColor = T.Panel };
            foreach (var b in new[] { _bStart, _bStop }) { b.Plain = true; b.Font = T.Ui; b.MinW = 90; }
            _stProfile = MakeProfileChoice(); _stProfile.Height = T.S(28);
            _stLinkDiag = new FlatBtn { Plain = true, Text = "Diagnóstico avanzado…", Font = T.Small, MinW = 90 }; _stLinkDiag.Click += (s, e) => ShowTool(Pg.Monitor);
            _stLinkAlerts = new FlatBtn { Plain = true, Text = "Alertas…", Font = T.Small, MinW = 90 }; _stLinkAlerts.Click += (s, e) => ToggleAlerts();
            var rx = _audio.Rx; var tx = _audio.Tx; _top.Controls.Remove(rx); _top.Controls.Remove(tx);
            _popStatus.Controls.AddRange(new Control[] { _stHead, _bStart, _bStop, _stProfile, rx, tx, _grid, _stLinkDiag, _stLinkAlerts });
            _grid.Dock = DockStyle.None; _grid.Navigate = p => ShowTool(p);
        }

        private void LayoutStatusPopover()
        {
            int m = T.S(10), w = _popStatus.Width - 2 * m, y = m, rh = T.S(30); var rx = _audio.Rx; var tx = _audio.Tx;
            var s = _rt.Snapshot(); _stHead.Text = (_badge.Label.Length > 0 ? _badge.Label : "—") + (s.Running && !string.IsNullOrEmpty(s.ProfileId) ? " · perfil " + s.ProfileId : ""); _stHead.SetBounds(m, y, w, T.S(22)); y += T.S(26);
            int bh = T.S(28); _bStart.SetBounds(m, y, T.S(90), bh); _bStop.SetBounds(m + T.S(96), y, T.S(90), bh); SyncProfileMirrors(); _stProfile.SetBounds(m + T.S(196), y, w - T.S(196), bh); y += bh + T.S(10);
            int mh = T.S(26), mw = (w - T.S(12)) / 2; rx.Visible = tx.Visible = true; rx.SetBounds(m, y, mw, mh); tx.SetBounds(m + mw + T.S(12), y, mw, mh); y += mh + T.S(8);
            int rows = Math.Max(6, _grid.Rows().Count); _grid.SetBounds(m, y, w, rows * rh); y += rows * rh + T.S(8);
            int lw = (w - T.S(6)) / 2; _stLinkDiag.SetBounds(m, y, lw, T.S(26)); _stLinkAlerts.SetBounds(m + lw + T.S(6), y, w - lw - T.S(6), T.S(26)); y += T.S(26) + m;
            _popStatus.Height = y;
        }

        private void UpdateShellStatus(RxSnapshot s)
        {
            string lbl = _badge.Label, shown = lbl == "En marcha" ? "Operativa" : lbl == "En marcha · con avisos" ? "Con avisos" : lbl == "Detenido" ? "Detenida" : lbl.Length == 0 ? "—" : lbl;
            _stBtn.Set(_badge.Led, shown); var tx = EngineStatus.Tx(s); _txChip.Set(tx.Led, "TX · " + tx.Short, "Transmisión: " + tx.Value + " (clic: abrir Transmisión APRS)");
            string c = DateTime.Now.ToString("dd MMM yyyy  HH:mm:ss", CultureInfo.GetCultureInfo("es")) + " UTC" + OffsetText(TimeZoneInfo.Local.GetUtcOffset(DateTime.Now));
            if (c != _clockText) { _clockText = c; _clock.Text = c; }
            LayoutTop(); if (_popStatus != null && _popStatus.IsOpen) { LayoutStatusPopover(); }
        }
        private static string OffsetText(TimeSpan o) { string sg = o < TimeSpan.Zero ? "-" : "+"; o = o.Duration(); return sg + o.Hours + (o.Minutes != 0 ? ":" + o.Minutes.ToString("00") : ""); }

        // ------------------------------------------------------------------ espacios y herramientas
        private void SetSpace(Space sp)
        {
            Popover.CloseAny();
            switch (sp)
            {
                case Space.Map: if (_want3d && _vwMsg.Text.StartsWith("Visor 3D:")) SetVwMsg(""); _want3d = false; if (_sum3d) Close3DSummary(); SetPage(Pg.Summary); break;
                case Space.Log: SetPage(Pg.Activity); break;
                case Space.Comms: SetPage(_commsPage); break;
                case Space.View3D: SetPage(Pg.Summary); if (!_sum3d) OpenSegmentIn3D(); break;      // el visor se abre siempre: sin recorrido ofrece los guardados y la estacion seleccionada, sin perder la seleccion del mapa
            }
            UpdateTabs();
        }

        private void UpdateTabs() { if (_tabs == null) return; _tabs.Selected = CurrentSpace; if (_tabs.Tabs.Count > 3) _tabs.Tabs[2].Badge = _comms != null ? _comms.UnreadTotal : 0; _tabs.Invalidate(); }
        private void SetUnread(int n) { if (_tabs != null && _tabs.Tabs.Count > 2) { _tabs.Tabs[2].Badge = n; _tabs.Invalidate(); } }

        internal void ShowTool(int page) { Popover.CloseAny(); SetPage(page); }
        private void CloseTool() { SetPage(_toolReturn == 0 && !_sum3d ? Pg.Summary : _toolReturn); }

        private void BuildToolHead()
        {
            _toolHead = new Panel { BackColor = T.Head, Visible = false, Height = T.S(30) };
            _toolTitle = new Label { Dock = DockStyle.Fill, ForeColor = T.Text, Font = T.UiB, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(T.S(12), 0, 0, 0), BackColor = T.Head };
            _toolClose = new FlatBtn { Plain = true, Text = "Cerrar ✕", Font = T.Small, MinW = 80, Dock = DockStyle.Right }; _toolClose.Click += (s, e) => CloseTool();
            _toolHead.Controls.Add(_toolTitle); _toolHead.Controls.Add(_toolClose); _toolClose.Width = T.S(96);
            _toolHead.Paint += (s, e) => { using (var p = new Pen(T.Line)) e.Graphics.DrawLine(p, 0, _toolHead.Height - 1, _toolHead.Width, _toolHead.Height - 1); };
        }

        private void BuildCommsBar()
        {
            _commsBar = new Panel { BackColor = T.Bg, Visible = false, Height = T.S(32) };
            _cbMsg = new FlatBtn { Plain = true, Text = "Mensajes", Font = T.Ui, MinW = 100 }; _cbCq = new FlatBtn { Plain = true, Text = "CQ", Font = T.Ui, MinW = 70 }; _cbLib = new FlatBtn { Plain = true, Text = "Libro de guardia", Font = T.Ui, MinW = 120 };
            _cbMsg.Click += (s, e) => { _commsPage = Pg.Messages; SetPage(_commsPage); }; _cbCq.Click += (s, e) => { _commsPage = PgX.Cq; SetPage(_commsPage); }; _cbLib.Click += (s, e) => { _commsPage = Pg.Logbook; SetPage(_commsPage); };
            _commsBar.Controls.AddRange(new Control[] { _cbMsg, _cbCq, _cbLib });
            _commsBar.Resize += (s, e) => LayoutCommsBar();
        }
        private void LayoutCommsBar()
        {
            int x = 0; foreach (var b in new[] { _cbMsg, _cbCq, _cbLib }) { int w = Math.Max(T.S(b == _cbCq ? 70 : 110), TextRenderer.MeasureText(b.Text, T.Ui).Width + T.S(28)); b.SetBounds(x, T.S(3), w, T.S(26)); x += w + T.S(4); }
        }

        private void OnShellKey(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F11) { ToggleFullscreen(); e.Handled = true; }
            else if (e.KeyCode == Keys.Escape) { if (Popover.AnyOpen) { Popover.CloseAny(); e.Handled = true; } else if (_mapR.MeasureMode) { SetMeasure(false); e.Handled = true; } else if (_full) { ToggleFullscreen(); e.Handled = true; } else if (IsToolPage(_page)) { CloseTool(); e.Handled = true; } }
            else if (e.Control && e.KeyCode >= Keys.D1 && e.KeyCode <= Keys.D4) { SetSpace((Space)(e.KeyCode - Keys.D1)); e.Handled = true; }
        }

        /// <summary>Pantalla completa del mapa: ventana sin borde sobre todo el monitor; la barra superior se oculta en el Mapa (F11 o Esc para salir).</summary>
        internal void ToggleFullscreen()
        {
            if (!_full) { _preState = WindowState; _preBorder = FormBorderStyle; _preFull = _preState == FormWindowState.Normal ? Bounds : RestoreBounds; _full = true; _chrome = false; WindowState = FormWindowState.Normal; FormBorderStyle = FormBorderStyle.None; Bounds = Screen.FromControl(this).Bounds; }
            else { _full = false; _chrome = true; FormBorderStyle = _preBorder; WindowState = _preState; if (_preState == FormWindowState.Normal) Bounds = _preFull; }
            _top.Visible = !(_full && _page == Pg.Summary); PlaceMapOverlays(); LayoutPanels();
        }
        internal bool FullScreen { get { return _full; } }

        // ------------------------------------------------------------------ ventana sin barra de titulo del sistema (la barra superior hace de titulo, con arrastre, ajuste y bordes de redimensionado)
        private const int WM_NCCALCSIZE = 0x83, WM_NCHITTEST = 0x84; [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct NCCALC { public RECT R0, R1, R2; public IntPtr Pos; }
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);
        protected override void WndProc(ref Message m)
        {
            if (_chrome && FormBorderStyle == FormBorderStyle.Sizable)
            {
                if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
                {
                    var p = (NCCALC)Marshal.PtrToStructure(m.LParam, typeof(NCCALC)); int top = p.R0.Top, bottom = p.R0.Bottom; base.WndProc(ref m);
                    p = (NCCALC)Marshal.PtrToStructure(m.LParam, typeof(NCCALC)); p.R0.Top = top;
                    // Maximizada, Windows saca los bordes fuera de la pantalla: arriba hay que descontar el mismo grosor que descontó abajo. Se pregunta a Windows (IsZoomed) y no a WindowState,
                    // que mientras llega este mensaje todavía indica el estado anterior: la barra quedaba cortada al maximizar y con una franja de más al restaurar.
                    if (IsZoomed(m.HWnd)) p.R0.Top += Math.Max(0, bottom - p.R0.Bottom);
                    Marshal.StructureToPtr(p, m.LParam, false); m.Result = IntPtr.Zero; return;
                }
                if (m.Msg == WM_NCHITTEST)
                {
                    base.WndProc(ref m); if ((int)m.Result != 1) return;
                    var screen = PointOf(m.LParam); var pt = PointToClient(screen); int b = ResizeBand, w = ClientSize.Width;
                    if (WindowState == FormWindowState.Normal && pt.Y >= 0 && pt.Y < b) { m.Result = (IntPtr)(pt.X < b ? 13 : pt.X >= w - b ? 14 : 12); return; }
                    if (_top.Visible && pt.Y >= 0 && pt.Y < _top.Height) { var c = _top.GetChildAtPoint(_top.PointToClient(screen), GetChildAtPointSkip.Invisible) ?? _top; if (IsDragArea(c, screen)) m.Result = (IntPtr)2; }
                    return;
                }
            }
            base.WndProc(ref m);
        }
    }
}
