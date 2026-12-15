// APRS Station 2.0: espacio Mapa. El mapa ocupa toda el area cliente bajo la barra superior (sin columnas laterales ni espacio reservado); las herramientas son paneles flotantes
// compactos: barra de iconos a la izquierda (busqueda, capas, filtros, centrar, zoom, ajuste, medicion, recorridos guardados, mas), franja inferior con las capas y la leyenda
// desplegable, aviso contextual arriba al centro y la ficha unica de la estacion a la derecha (solo mientras hay una seleccion; cerrada no reserva espacio).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace AprsStation.App
{
    internal sealed class MenuRow : Control
    {
        public string Icon = ""; private bool _hot;
        public MenuRow(string icon, string text) { Icon = icon; Text = text; SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true); Cursor = Cursors.Hand; TabStop = true; Height = T.S(28); Font = T.Ui; AccessibleRole = AccessibleRole.PushButton; }
        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; } base.OnKeyDown(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Enter || base.IsInputKey(k); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(_hot ? T.Head : T.Panel); int ico = T.S(15); Icons.Draw(g, Icon, new RectangleF(T.S(10), (Height - ico) / 2f, ico, ico), T.Muted);
            using (var b = new SolidBrush(Enabled ? T.Text : T.Off)) g.DrawString(Text, T.Ui, b, new RectangleF(T.S(34), 0, Width - T.S(40), Height), T.Fmt());
            if (Focused) using (var p = new Pen(T.Muted) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
        }
    }

    /// <summary>Franja inferior del mapa: capas RF/TX/APRS-IS (clic = mostrar u ocultar, con el color de codificacion acordado) y acceso a la leyenda desplegable.</summary>
    internal sealed class MapStrip : Control
    {
        public bool Rx, Tx, Is; public Action<int> Toggle; public Action LegendClicked; private readonly Rectangle[] _r = new Rectangle[4]; private int _hot = -1; private static readonly ToolTip Tips = new ToolTip();
        public MapStrip() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); Cursor = Cursors.Hand; Font = T.Small; BackColor = T.Panel; AccessibleName = "Capas y leyenda del mapa"; }
        private static readonly string[] Labels = { "RX RF", "TX RF", "APRS-IS", "Leyenda" };
        public int Measure() { int w = T.S(6); for (int i = 0; i < 4; i++) w += TextRenderer.MeasureText(Labels[i], T.Small).Width + T.S(i < 3 ? 34 : 38); return w + T.S(4); }
        private int At(Point p) { for (int i = 0; i < 4; i++) if (_r[i].Contains(p)) return i; return -1; }
        protected override void OnMouseMove(MouseEventArgs e) { int h = At(e.Location); if (h != _hot) { _hot = h; Invalidate(); Tips.SetToolTip(this, h == 0 ? "Recepciones RF (tramo final) · clic: mostrar u ocultar" : h == 1 ? "Transmisión propia (halo y receptores externos) · clic: mostrar u ocultar" : h == 2 ? "Estaciones recibidas por APRS-IS · clic: mostrar u ocultar" : h == 3 ? "Leyenda del mapa" : ""); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e) { int h = At(e.Location); if (h < 0) return; if (h == 3) LegendClicked?.Invoke(); else Toggle?.Invoke(h); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel); using (var p = new Pen(T.Line)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1); int x = T.S(6); bool[] on = { Rx, Tx, Is }; Color[] cl = { MapView.RxColor, MapView.TxColor, TrackRangeBar.IsColor };
            for (int i = 0; i < 4; i++)
            {
                int w = TextRenderer.MeasureText(Labels[i], T.Small).Width + T.S(i < 3 ? 34 : 38); _r[i] = new Rectangle(x, 0, w, Height); if (i == _hot) using (var b = new SolidBrush(T.Head)) g.FillRectangle(b, _r[i]);
                if (i < 3)
                {
                    int d = T.S(10), dy = (Height - d) / 2; if (on[i]) using (var b = new SolidBrush(cl[i])) g.FillEllipse(b, x + T.S(10), dy, d, d); else using (var p = new Pen(T.Off, 1.4f)) g.DrawEllipse(p, x + T.S(10), dy, d - 1, d - 1);
                    using (var b = new SolidBrush(on[i] ? T.Text : T.Muted)) g.DrawString(Labels[i], T.Small, b, new RectangleF(x + T.S(26), 0, w - T.S(26), Height), T.Fmt());
                }
                else
                {
                    using (var p = new Pen(T.Line)) g.DrawLine(p, x, T.S(6), x, Height - T.S(6)); Icons.Draw(g, "legend", new RectangleF(x + T.S(8), (Height - T.S(13)) / 2f, T.S(13), T.S(13)), T.Muted);
                    using (var b = new SolidBrush(T.Text)) g.DrawString(Labels[i], T.Small, b, new RectangleF(x + T.S(25), 0, w - T.S(25), Height), T.Fmt());
                }
                x += w;
            }
        }
    }

    /// <summary>Leyenda desplegable: la codificacion de color y de linea del mapa (RF, TX, recorridos, procedencias). Solo describe lo que el mapa realmente dibuja.</summary>
    internal sealed class LegendView : Control
    {
        public bool Rx, Prior, Tx;
        public LegendView() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = T.Panel; }
        public static int RowH { get { return T.S(22); } }
        public int Rows { get { return 11; } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel); int y = 0, rh = RowH, x0 = T.S(8), tx = T.S(50);
            Action<string, Action<float, float>> row = (text, draw) => { draw(x0, y + rh / 2f); using (var b = new SolidBrush(T.Text)) g.DrawString(text, T.Small, b, new RectangleF(tx, y, Width - tx, rh), T.Fmt()); y += rh; };
            row("RX por RF (tramo final hasta mi estación)", (x, cy) => { using (var p = new Pen(MapView.RxColor, T.S(2.4f))) g.DrawLine(p, x, cy, x + T.S(34), cy); });
            row("Saltos previos por digipetidor (ruta completa)", (x, cy) => { using (var p = new Pen(MapView.PriorColor, T.S(1.6f)) { DashStyle = DashStyle.Dash }) g.DrawLine(p, x, cy, x + T.S(34), cy); });
            row("Emisión TX propia (halo omnidireccional)", (x, cy) => { using (var p = new Pen(MapView.TxColor, T.S(1.8f))) { g.DrawEllipse(p, x + T.S(10), cy - T.S(6), T.S(12), T.S(12)); g.DrawEllipse(p, x + T.S(14), cy - T.S(2), T.S(4), T.S(4)); } });
            row("TX recibida: primer receptor confirmado", (x, cy) => { using (var p = new Pen(MapView.TxColor, T.S(2.4f))) g.DrawLine(p, x, cy, x + T.S(34), cy); });
            row("TX propia: tramo posterior hasta un digipeater", (x, cy) => { using (var p = new Pen(MapView.TxColor, T.S(1.8f)) { DashStyle = DashStyle.Dash }) g.DrawLine(p, x, cy, x + T.S(34), cy); });
            row("TX propia: tramo posterior hasta el iGate", (x, cy) => { using (var p = new Pen(MapView.TxColor, T.S(1.8f)) { DashStyle = DashStyle.DashDot }) g.DrawLine(p, x, cy, x + T.S(34), cy); });
            row("Retransmisión mía (paquete ajeno) recibida", (x, cy) => { using (var p = new Pen(MapView.RepeatColor, T.S(2.4f))) g.DrawLine(p, x, cy, x + T.S(34), cy); });
            row("Recorrido de la estación seleccionada", (x, cy) => { using (var p = new Pen(MapView.TrackColor, T.S(2.2f))) g.DrawLine(p, x, cy, x + T.S(34), cy); });
            row("Recorrido guardado sin vencimiento", (x, cy) => { using (var b = new SolidBrush(MapView.SavedColor)) g.FillEllipse(b, x + T.S(11), cy - T.S(5), T.S(10), T.S(10)); });
            row("Procedencia de una posición: RF · APRS-IS · ambas", (x, cy) => { Color[] c = { TrackRangeBar.RfColor, TrackRangeBar.IsColor, TrackRangeBar.BothColor }; for (int i = 0; i < 3; i++) using (var b = new SolidBrush(c[i])) g.FillRectangle(b, x + i * T.S(12), cy - T.S(4), T.S(10), T.S(8)); });
            row("Símbolo APRS de cada estación (tabla estándar)", (x, cy) => { using (var p = new Pen(T.Muted, 1.4f)) g.DrawEllipse(p, x + T.S(10), cy - T.S(7), T.S(14), T.S(14)); });
        }
    }

    internal sealed partial class MainForm
    {
        private FloatPanel _mapTools, _hintPanel; private IconBtn[] _mt; private MapStrip _mapStrip; private LegendView _legend; private IconBtn _btnExitFull;
        private FlatBtn _bTrackW; private Popover _popSearch, _popLayers, _popFilters, _popMore, _popLegend, _popAlerts; private FlatBtn _bLayerSaved, _bDark; private Label _lbVis, _lbRx, _lbTx, _lbBase; private string _followMap = "";
        private static readonly string[] MtNames = { "search", "layers", "filter", "target", "plus", "minus", "fit", "ruler", "route", "more" };
        private static readonly string[] MtTips = { "Buscar indicativo", "Capas del mapa", "Filtros: antigüedad, origen y cobertura observada", "Centrar en mi estación", "Acercar", "Alejar", "Ajustar la vista a todas las estaciones", "Medir distancias (clics sucesivos; Esc termina)", "Recorridos guardados", "Más herramientas" };

        private void BuildMapOverlays()
        {
            _pMapR.Flat = true; _pMapR.Controls.Remove(_mapBar); _mapR.HideButtons = true; _mapR.ShowLegend = false;
            _mapTools = new FloatPanel { Name = "mapTools" }; _mt = new IconBtn[MtNames.Length];
            for (int i = 0; i < MtNames.Length; i++) { int k = i; _mt[i] = new IconBtn(MtNames[i], MtTips[i]); _mt[i].Click += (s, e) => OnMapTool(k); _mapTools.Controls.Add(_mt[i]); }
            _mapStrip = new MapStrip { Height = T.S(28) }; _mapStrip.Toggle = k => ToggleMapSource(k == 0 ? 1 : k == 1 ? 2 : 0); _mapStrip.LegendClicked = ToggleLegend; _mapStrip.Width = _mapStrip.Measure();
            _hintPanel = new FloatPanel { Visible = false }; _vwMsg.Dock = DockStyle.Fill; _vwMsg.BackColor = T.Panel; _vwMsg.Padding = new Padding(T.S(8), 0, T.S(8), 0); _hintPanel.Controls.Add(_vwMsg);
            _btnExitFull = new IconBtn("expand", "Salir de pantalla completa (F11)") { Visible = false }; _btnExitFull.Click += (s, e) => ToggleFullscreen();
            _pMapR.Controls.Add(_mapTools); _pMapR.Controls.Add(_mapStrip); _pMapR.Controls.Add(_hintPanel); _pMapR.Controls.Add(_btnExitFull);
            _mapTools.BringToFront(); _mapStrip.BringToFront(); _hintPanel.BringToFront(); _btnExitFull.BringToFront(); _pMapR.Resize += (s, e) => PlaceMapOverlays();
            BuildMapPopovers(); _card.LayoutChanged += () => LayoutPanels(); _card.FollowClicked += ToggleFollow; _card.MessageClicked += CardMessage; _card.DetailClicked += CardDetail; _card.LogClicked += CardLog;
            _stFloat();
        }
        private void _stFloat() { _pCard.Flat = true; }

        private void BuildMapPopovers()
        {
            int m = T.S(10);
            // ---- Buscar
            _popSearch = new Popover { Width = T.S(300) }; var lbS = new Label { Text = "Buscar indicativo (con o sin SSID)", ForeColor = T.Muted, Font = T.Small, AutoSize = false, BackColor = T.Panel };
            _vwText.Font = T.Mono; _vwFind.Plain = true; _vwFind.Text = "Buscar"; _popSearch.Controls.AddRange(new Control[] { lbS, _vwText, _vwFind });
            lbS.SetBounds(m, m, _popSearch.Width - 2 * m, T.S(16)); _vwText.SetBounds(m, m + T.S(22), T.S(170), T.S(24)); _vwFind.SetBounds(m + T.S(178), m + T.S(21), _popSearch.Width - 2 * m - T.S(178), T.S(26)); _popSearch.Height = m + T.S(54) + m / 2;
            _popSearch.Opened += () => { _vwText.Focus(); _vwText.SelectAll(); }; _vwFind.Click += (s, e) => _popSearch.Close();
            // ---- Capas: visualizacion (interruptores), recepcion RF (opciones exclusivas) y mapa base. Filtros y acciones tienen su propio panel/boton.
            _popLayers = new Popover { Width = T.S(262) };
            _lbVis = new Label { Text = "VISUALIZACIÓN", ForeColor = T.Muted, Font = T.SmallB, AutoSize = false, BackColor = T.Panel }; _lbRx = new Label { Text = "RECEPCIÓN RF", ForeColor = T.Muted, Font = T.SmallB, AutoSize = false, BackColor = T.Panel }; _lbTx = new Label { Text = "TRANSMISIÓN PROPIA", ForeColor = T.Muted, Font = T.SmallB, AutoSize = false, BackColor = T.Panel }; _lbBase = new Label { Text = "MAPA BASE", ForeColor = T.Muted, Font = T.SmallB, AutoSize = false, BackColor = T.Panel };
            _popLayers.Controls.AddRange(new Control[] { _lbVis, _lbRx, _lbTx, _lbBase });
            Color[] dots = { TrackRangeBar.IsColor, MapView.RxColor, MapView.TxColor, T.Muted };
            for (int i = 0; i < _mapBtn.Length; i++) { var b = _mapBtn[i]; b.Plain = true; b.Check = 1; b.Dot = dots[i]; _popLayers.Controls.Add(b); }
            _bLayerSaved = new FlatBtn { Plain = true, Check = 1, Dot = MapView.SavedColor, Text = "Recorridos guardados", Font = T.Small, MinW = 90 }; _bLayerSaved.Click += (s, e) => ToggleSavedLayer(); _popLayers.Controls.Add(_bLayerSaved);
            foreach (var b in _rxBtn.Concat(_txBtn)) { b.Plain = true; b.Check = 2; _popLayers.Controls.Add(b); }
            _bDark = new FlatBtn { Plain = true, Check = 1, Text = "Mapa oscuro", Font = T.Small, MinW = 90 }; _bDark.Click += (s, e) => { _set.MapDark = !_set.MapDark; _mapR.DarkTiles = _set.MapDark; try { _set.Save(UiFile()); } catch (Exception) { } UpdateSavedUi(); }; _popLayers.Controls.Add(_bDark);
            _bTrackW = new FlatBtn { Plain = true, Font = T.Small, MinW = 90 }; _bTrackW.Click += (s, e) => { _set.MapTrackWidth = (_set.MapTrackWidth + 1) % 4; _mapR.TrackWidthIndex = _set.MapTrackWidth; try { _set.Save(UiFile()); } catch (Exception) { } UpdateSavedUi(); _mapR.Invalidate(); }; _popLayers.Controls.Add(_bTrackW);
            _popLayers.Tag = _lbRx; LayoutLayers();
            // ---- Filtros
            _popFilters = new Popover { Width = T.S(270) }; var lbF = new Label { Text = "Mostrar estaciones vistas en los últimos…", ForeColor = T.Text, Font = T.Ui, AutoSize = false, BackColor = T.Panel };
            var nf = new Label { Text = "Solo oculta lo antiguo en el mapa y en el contador: no borra ni purga datos. RF y APRS-IS se muestran u ocultan en Capas.", ForeColor = T.Muted, Font = T.Small, AutoSize = false, BackColor = T.Panel };
            _popFilters.Controls.AddRange(new Control[] { lbF, _vwSel, nf, _vwRefresh }); lbF.SetBounds(m, m, _popFilters.Width - 2 * m, T.S(20)); _vwSel.SetBounds(m, m + T.S(26), T.S(120), T.S(24)); nf.SetBounds(m, m + T.S(58), _popFilters.Width - 2 * m, T.S(46)); _vwRefresh.Plain = true; _vwRefresh.SetBounds(m, m + T.S(108), _popFilters.Width - 2 * m, T.S(26)); _popFilters.Height = m + T.S(144);
            BuildCoverageLayers();          // origen y cobertura observada: van con los filtros
            // ---- Mas
            _popMore = new Popover { Width = T.S(250) }; int ym = T.S(4);
            Action<string, string, Action> add = (ic, tx, a) => { var r = new MenuRow(ic, tx) { Width = _popMore.Width - 2 }; r.Click += (s, e) => { _popMore.Close(); a(); }; r.Location = new Point(1, ym); _popMore.Controls.Add(r); ym += r.Height; };
            add("list", "Lista de estaciones…", () => ShowTool(Pg.Stations)); add("route", "Recorridos guardados", ShowSavedList); add("legend", "Leyenda", () => ToggleLegend()); add("expand", "Pantalla completa (F11)", ToggleFullscreen); add("ruler", "Borrar medición", () => _mapR.ClearMeasure()); _popMore.Height = ym + T.S(4);
            // ---- Leyenda
            _popLegend = new Popover { Width = T.S(340) }; _legend = new LegendView { Location = new Point(T.S(4), T.S(6)), Size = new Size(_popLegend.Width - T.S(8), LegendView.RowH * 9) }; _popLegend.Controls.Add(_legend); _popLegend.Height = _legend.Height + T.S(12);
        }

        /// <summary>Distribucion del panel de capas (sin huecos: los grupos «Recepcion RF» y «Transmision propia» solo ocupan lugar mientras su capa esta activa).</summary>
        private void LayoutLayers()
        {
            if (_popLayers == null || _lbVis == null) return; int m = T.S(6), w = _popLayers.Width - 2 * m, rh = T.S(26), y = T.S(8);
            _lbVis.SetBounds(m + T.S(4), y, w, T.S(16)); y += T.S(18);
            foreach (var b in _mapBtn) { b.SetBounds(m, y, w, rh); y += rh; }
            _bLayerSaved.SetBounds(m, y, w, rh); y += rh + T.S(6);
            bool rx = _set != null && _set.MapShowRf; _lbRx.Visible = rx;
            if (rx) { _lbRx.SetBounds(m + T.S(4), y, w, T.S(16)); y += T.S(18); foreach (var b in _rxBtn) { b.SetBounds(m, y, w, rh); y += rh; } y += T.S(6); }
            bool tx = _set != null && _set.MapShowTx; _lbTx.Visible = tx;
            if (tx) { _lbTx.SetBounds(m + T.S(4), y, w, T.S(16)); y += T.S(18); foreach (var b in _txBtn) { b.SetBounds(m, y, w, rh); y += rh; } y += T.S(6); }
            _lbBase.SetBounds(m + T.S(4), y, w, T.S(16)); y += T.S(18); _bDark.SetBounds(m, y, w, rh); y += rh + T.S(6);
            _bTrackW.SetBounds(m, y, w, rh); y += rh + T.S(6);
            _popLayers.Height = y;
        }

        private void OnMapTool(int k)
        {
            switch (k)
            {
                case 0: TogglePop(_popSearch, _mt[0]); break; case 1: ApplyMapPrefs(); LayoutLayers(); TogglePop(_popLayers, _mt[1]); break; case 2: UpdateCoverageUi(); TogglePop(_popFilters, _mt[2]); break;
                case 3: Popover.CloseAny(); if (!_mapR.GoHome()) SetVwMsg("Sin posición propia válida: configúrela en el perfil (Estación)."); break;
                case 4: _mapR.Press("in"); break; case 5: _mapR.Press("out"); break; case 6: _mapR.Press("fit"); break;
                case 7: SetMeasure(!_mapR.MeasureMode); break; case 8: Popover.CloseAny(); ShowSavedList(); break; case 9: TogglePop(_popMore, _mt[9]); break;
            }
        }
        private void TogglePop(Popover p, Control anchor) { if (p.IsOpen) { p.Close(); return; } p.ShowBeside(anchor, this); }
        private void ToggleLegend() { if (_popLegend.IsOpen) { _popLegend.Close(); return; } _popLegend.ShowAbove(_mapStrip, this); }
        private void SetMeasure(bool on) { Popover.CloseAny(); _mapR.MeasureMode = on; _mt[7].Active = on; _mt[7].Invalidate(); SetVwMsg(on ? "Medición: haga clic en el mapa para marcar puntos; Esc termina." : ""); }

        /// <summary>Posiciona los paneles flotantes sobre el mapa. Con el visor 3D abierto se ocultan (el visor lleva sus propios controles flotantes).</summary>
        private void PlaceMapOverlays()
        {
            if (_mapTools == null) return; bool on = _page == Pg.Summary && !_sum3d; int g = T.S(12), bs = T.S(30), pad = T.S(3);
            _mapTools.Visible = on; _mapStrip.Visible = on; _btnExitFull.Visible = _full && _page == Pg.Summary;
            int n = _mt.Length; _mapTools.SetBounds(g, g, bs + 2 * pad, n * bs + (n - 1) * T.S(2) + 2 * pad);
            for (int i = 0; i < n; i++) _mt[i].SetBounds(pad, pad + i * (bs + T.S(2)), bs, bs);
            _mapStrip.Width = _mapStrip.Measure(); _mapStrip.Location = new Point(Math.Max(g, (_pMapR.ClientSize.Width - _mapStrip.Width) / 2), _pMapR.ClientSize.Height - _mapStrip.Height - T.S(10));
            _btnExitFull.SetBounds(_pMapR.ClientSize.Width - bs - g, g, bs, bs);
            bool hint = on && !string.IsNullOrEmpty(_vwMsg.Text); _hintPanel.Visible = hint;
            if (hint) { int tw = Math.Min(_pMapR.ClientSize.Width - 2 * (bs + 2 * g) - T.S(60), TextRenderer.MeasureText(_vwMsg.Text, _vwMsg.Font).Width + T.S(24)); int h = T.S(24); _hintPanel.SetBounds(Math.Max(bs + 2 * g, (_pMapR.ClientSize.Width - tw) / 2), T.S(40), Math.Max(T.S(120), tw), h); }
            _mapTools.BringToFront(); _mapStrip.BringToFront(); _hintPanel.BringToFront(); _btnExitFull.BringToFront();
        }

        /// <summary>La ficha flota sobre el mapa, a la derecha: solo ocupa lugar mientras hay una estacion, un guardado o la lista de guardados abiertos.</summary>
        private void LayoutSummary(Rectangle r, int m)
        {
            _pMapR.Flat = true; _pMapR.Bounds = r; _pMapR.Visible = true; _pActR.Visible = false; _split.Visible = false; bool card = _card.Mode != CardMode.None && !_sum3d;
            if (card)
            {
                int w = Math.Min(T.S(360), Math.Max(T.S(300), r.Width * 28 / 100)), g = T.S(12), maxH = r.Height - 2 * g - T.S(40), want = _card.Mode == CardMode.List ? Math.Max(T.S(200), _card.ListWantedHeight) : Math.Max(T.S(200), _card.ContentHeight + T.S(2));
                _pCard.Bounds = new Rectangle(r.Right - w - g, r.Y + g, w, Math.Max(T.S(200), Math.Min(want, maxH))); _pCard.Visible = true; _pCard.BringToFront();
            }
            else _pCard.Visible = false;
            _actR.Visible = false; PlaceMapOverlays();
            if (!_prefsApplied && _set != null) { _prefsApplied = true; _mapR.LayerSaved = _set.MapShowSaved; }
        }

        private void UpdateSavedUi()
        {
            if (_mt == null) return; _mt[8].SetTip("Recorridos guardados (" + _savedCount + ")"); _mt[8].Count = 0; _mt[8].Dot = _savedCount > 0; _mt[8].DotColor = MapView.SavedColor; _mt[8].Invalidate();
            if (_bTrackW != null && _set != null) { _bTrackW.Text = "Grosor del recorrido: " + new[] { "fino", "normal", "grueso", "muy grueso" }[_set.MapTrackWidth]; _mapR.TrackWidthIndex = _set.MapTrackWidth; _bTrackW.Invalidate(); }
            if (_bDark != null && _set != null) { _bDark.Fill = _set.MapDark ? T.Sel : Color.Empty; _bDark.Invalidate(); }
            if (_bLayerSaved != null) { _bLayerSaved.Fill = _set != null && _set.MapShowSaved ? T.Sel : Color.Empty; _bLayerSaved.Invalidate(); }
        }

        private void UpdateMapChrome()
        {
            if (_mapStrip == null) return; bool rx = _set.MapShowRf, tx = _set.MapShowTx, isl = _set.MapShowIs;
            if (_mapStrip.Rx != rx || _mapStrip.Tx != tx || _mapStrip.Is != isl) { _mapStrip.Rx = rx; _mapStrip.Tx = tx; _mapStrip.Is = isl; _mapStrip.Invalidate(); }
            LayoutLayers(); UpdateCoverageUi();
        }

        // ------------------------------------------------------------------ acciones contextuales de la ficha: seguir, mensaje, registro (el contexto de la estacion se conserva)
        private void ToggleFollow()
        {
            string c = _mapR.SelectedCall; if (c.Length == 0) return;
            if (string.Equals(_followMap, c, StringComparison.OrdinalIgnoreCase)) { _followMap = ""; SetVwMsg("Seguimiento de " + c + " desactivado."); } else { _followMap = c; SetVwMsg("Siguiendo a " + c + ": el mapa se centra en cada nueva posición recibida."); FollowMapTick(true); }
            _card.Following = _followMap.Length > 0;
        }

        private DateTime _followPosAt = DateTime.MinValue;
        private void FollowMapTick(bool force)
        {
            if (_followMap.Length == 0) return; var st = _book.Get(_followMap); if (st == null || !st.Lat.HasValue || !st.Lon.HasValue) return;
            var at = st.PosUtc ?? st.LastUtc; if (!force && at <= _followPosAt) return; _followPosAt = at; _mapR.CenterAt(st.Lat.Value, st.Lon.Value, 11);
        }

        private void CardMessage() { string c = _mapR.SelectedCall; if (c.Length == 0 && _savedOpen == 0) return; OpenCommsConversation(c); }
        /// <summary>Mapa → conversacion con ese indicativo completo (la crea vacia si no existe). NO envia nada.</summary>
        internal void OpenCommsConversation(string c) { _commsPage = Pg.Messages; SetSpace(Space.Comms); SetPage(Pg.Messages); _comms.ComposeTo(c); }
        private void CardDetail()
        {
            string c = _mapR.SelectedCall; if (c.Length == 0) return;
            using (var f = new PacketDetailForm()) { f.LoadStation(DbPath(), c, _card.Filter == AprsStation.Core.Position.TrackFilter.Rf ? "RF" : _card.Filter == AprsStation.Core.Position.TrackFilter.Is ? "IS" : null, _reg.OwnCall() ?? ""); f.ShowDialog(this); }
        }

        private void CardLog() { string c = _mapR.SelectedCall; if (c.Length == 0) return; SetPage(Pg.Activity); _reg.ShowStation(c); }
    }
}
