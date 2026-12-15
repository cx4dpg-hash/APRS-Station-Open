using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;

namespace AprsStation.App
{
    /// <summary>Datos de la ficha de una estacion. Todo lo que falta queda en null y se muestra como «no informado»: nunca se inventa.</summary>
    internal sealed class CardInfo
    {
        public string Call = "", Origin = "", Symbol = "", Position = "", Source = "";      // Source: procedencia de la observacion que dio la posicion (RF, APRS-IS o ambas)
        public DateTime? LastUtc;
        public double? SpeedKnots, CourseDeg, AltitudeM;
        public DateTime? PosUtc; public string PosVia = "";      // hora y procedencia de la ULTIMA POSICION (distinta de la ultima recepcion de cualquier paquete)
        public string Filter = "";
    }

    internal enum CardMode { None, Station, Saved, List }

    /// <summary>Ficha lateral del Resumen. Tres vistas: una estacion seleccionada (ultima recepcion, antiguedad, origen, velocidad, rumbo y altitud, mas el selector de tramo del recorrido y las acciones «Abrir en 3D» y
    /// «Guardar sin vencimiento»), un recorrido guardado (con «Abrir en 3D» y «Eliminar guardado») y la lista de Guardados. No consulta nada por su cuenta: la ventana principal le entrega los datos.</summary>
    internal sealed class SummaryCard : Panel
    {
        public static readonly string[] Periods = { "Todo el recorrido", "Últimas 24 h", "Últimas 6 h", "Última 1 h", "Últimos 15 min", "Personalizado" };
        private static readonly TimeSpan?[] PeriodSpan = { null, TimeSpan.FromHours(24), TimeSpan.FromHours(6), TimeSpan.FromHours(1), TimeSpan.FromMinutes(15), null };
        private const int Custom = 5;
        public static readonly string[] Filters = { "Todos (RF + APRS-IS)", "Solo APRS-IS", "Solo RF" };
        private const string TimeFmt = "dd/MM/yyyy HH:mm:ss";
        private readonly ThemedChoice _filter = new ThemedChoice();
        private readonly TextBox _tFrom = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = T.Bg, ForeColor = T.Text, Font = T.Small, AccessibleName = "Fecha y hora inicial del tramo (día/mes/año hora:min:seg, hora local)" },
            _tTo = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = T.Bg, ForeColor = T.Text, Font = T.Small, AccessibleName = "Fecha y hora final del tramo (día/mes/año hora:min:seg, hora local)" },
            _name = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = T.Bg, ForeColor = T.Text, Font = T.Ui, MaxLength = 80, AccessibleName = "Nombre del recorrido (opcional)" };
        private readonly Label _nameLbl = new Label { Text = "Nombre del recorrido (opcional)", ForeColor = T.Muted, Font = T.Small, AutoSize = false, BackColor = T.Panel },
            _timeLbl = new Label { Text = "Desde · hasta (hora local, con segundos)", ForeColor = T.Muted, Font = T.Small, AutoSize = false, BackColor = T.Panel };

        private readonly ThemedChoice _period = new ThemedChoice(); private readonly TrackRangeBar _range = new TrackRangeBar();
        private readonly Label _segText = new Label { ForeColor = T.Text, Font = T.Small, AutoSize = false, BackColor = T.Panel };
        private readonly FlatBtn _b3d = new FlatBtn { Plain = true, Text = "Abrir en 3D", Font = T.Ui, MinW = 90 }, _bSave = new FlatBtn { Plain = true, Text = "Guardar sin vencimiento", Font = T.Ui, MinW = 90, Fill = T.Primary },
            _bDelete = new FlatBtn { Plain = true, Text = "Eliminar guardado", Font = T.Ui, MinW = 90, Fill = Color.FromArgb(0x9C, 0x2F, 0x33) }, _bSaved = new FlatBtn { Plain = true, Text = "Guardados", Font = T.Small, MinW = 90 },
            _bImport = new FlatBtn { Plain = true, Text = "Importar aprs.fi…", Font = T.Small, MinW = 90 }, _bDetail = new FlatBtn { Plain = true, Text = "Detalles", Font = T.Small, MinW = 60 }, _bClose = new FlatBtn { Plain = true, Text = "×", Font = T.Ui, MinW = 24 }, _bIso = new FlatBtn { Plain = true, Text = "Aislar este recorrido", Font = T.Ui, MinW = 90 }, _bTrack = new FlatBtn { Plain = true, Text = "Recorrido y tramo ▾", Font = T.Small, MinW = 60 }, _bFollow = new FlatBtn { Plain = true, Text = "Seguir", Font = T.Small, MinW = 60 }, _bMsg = new FlatBtn { Plain = true, Text = "Mensaje", Font = T.Small, MinW = 60 }, _bLog = new FlatBtn { Plain = true, Text = "Registro", Font = T.Small, MinW = 60 }, _bBack = new FlatBtn { Plain = true, Text = "Volver", Font = T.Small, MinW = 70 }, _bLayer = new FlatBtn { Plain = true, Text = "", Font = T.Small, MinW = 90 };
        private readonly ListBox _list = new ListBox { BorderStyle = BorderStyle.None, BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed };
        private readonly List<SavedTrack> _listItems = new List<SavedTrack>();
        private readonly List<(string K, string V)> _rows = new List<(string, string)>();
        private IList<TrackSample> _samples = new List<TrackSample>();
        private CardInfo _info = new CardInfo(); private SavedTrack _saved; private bool _quiet; private int _savedCount; private bool _layerOn = true; private string _head = "";

        public event Action FilterChanged, ImportClicked, FollowClicked, MessageClicked, LogClicked, DetailClicked; public event Action IsolateClicked; public event Action Open3D, SaveClicked, DeleteClicked, CloseClicked, ShowListClicked, LayerToggled, BackClicked, SegmentChanged; public event Action<long> SavedChosen;
        public CardMode Mode { get; private set; } = CardMode.None;
        private bool _trackOpen;
        /// <summary>Seccion «Recorrido y tramo» (filtro de procedencia, periodo, tramo exacto, guardado): plegada por defecto para que la ficha sea compacta; no reserva espacio mientras esta plegada.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool TrackOpen { get { return _trackOpen; } set { if (_trackOpen == value) return; _trackOpen = value; SetVisibility(); DoLayoutCard(); Invalidate(); var h = LayoutChanged; if (h != null) h(); } }
        public event Action LayoutChanged;
        /// <summary>Alto que necesita el contenido de la ficha (la ventana la dimensiona a ese alto, con desplazamiento si no cabe).</summary>
        public int ContentHeight { get { return Mode == CardMode.List ? 0 : AutoScrollMinSize.Height; } }
        public int SegFrom { get { return _range.From; } }
        public int SegTo { get { return _range.To; } }
        public int SegCount { get { return _samples.Count == 0 ? 0 : _range.To - _range.From + 1; } }
        public string SegmentSummary { get { return _segText.Text; } }
        public int PeriodIndex { get { return _period.SelectedIndex; } }
        public bool SaveEnabled { get { return _bSave.Enabled; } }
        public TrackFilter Filter { get { return _filter.SelectedIndex == 1 ? TrackFilter.Is : _filter.SelectedIndex == 2 ? TrackFilter.Rf : TrackFilter.All; } }
        /// <summary>Estado del boton «Seguir» (la ventana mantiene la vista centrada en la estacion).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool Following { set { _bFollow.Text = value ? "Siguiendo ✓" : "Seguir"; _bFollow.Fill = value ? T.Sel : Color.Empty; _bFollow.Invalidate(); } }
        public string SaveName { get { return _name.Text.Trim(); } }
        /// <summary>Pistas (NO evidencia) para receptores sin posicion: p. ej. otro SSID del mismo indicativo que si la tiene. La carga la ventana principal antes de mostrar un guardado.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public IDictionary<string, string> ReceiverHints { get; set; }
        public string FromText { get { return _tFrom.Text; } }
        public string ToText { get { return _tTo.Text; } }
        /// <summary>Elige el filtro por codigo (autopruebas) sin recargar: la ventana principal lo lee con <see cref="Filter"/>.</summary>
        public void ChooseFilter(TrackFilter f) { _filter.SelectedIndex = f == TrackFilter.Is ? 1 : f == TrackFilter.Rf ? 2 : 0; }
        /// <summary>Escribe las horas locales (autopruebas y teclado) y las aplica como si se hubiera pulsado Enter.</summary>
        public void TypeTimes(string from, string to) { _tFrom.Text = from; _tTo.Text = to; CommitTimes(); }
        internal TextBox FromBox { get { return _tFrom; } } internal TextBox ToBox { get { return _tTo; } } internal TextBox NameBox { get { return _name; } } internal ThemedChoice FilterChoice { get { return _filter; } }
        public int ListCount { get { return _listItems.Count; } }
        public IReadOnlyList<(string K, string V)> Rows { get { return _rows; } }
        public string Header { get { return _head; } }
        internal FlatBtn ButtonFollow { get { return _bFollow; } } internal FlatBtn ButtonMessage { get { return _bMsg; } } internal FlatBtn ButtonLog { get { return _bLog; } } internal FlatBtn ButtonDetail { get { return _bDetail; } }

        public SummaryCard()
        {
            DoubleBuffered = true; BackColor = T.Panel; AutoScroll = true; AccessibleName = "Ficha de la estación";
            _filter.SetItems(Filters); _filter.AccessibleName = "Procedencia de las posiciones del recorrido"; _filter.SelectedIndex = 0;
            _filter.SelectedIndexChanged += (s, e) => { if (_quiet) return; var h = FilterChanged; if (h != null) h(); };
            foreach (var tb in new[] { _tFrom, _tTo }) { tb.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitTimes(); } }; tb.Leave += (s, e) => CommitTimes(); }
            _period.SetItems(Periods); _period.AccessibleName = "Periodo del recorrido";
            _period.SelectedIndexChanged += (s, e) => { if (_quiet) return; ApplyPeriod(); };
            _range.Changed += () => { if (!_quiet) { _quiet = true; _period.SelectedIndex = Custom; _quiet = false; } UpdateSegText(); var h = SegmentChanged; if (h != null) h(); };
            _b3d.Click += (s, e) => { var h = Open3D; if (h != null) h(); }; _bSave.Click += (s, e) => { var h = SaveClicked; if (h != null) h(); }; _bDelete.Click += (s, e) => { var h = DeleteClicked; if (h != null) h(); };
            _bClose.Click += (s, e) => { var h = CloseClicked; if (h != null) h(); }; _bSaved.Click += (s, e) => { var h = ShowListClicked; if (h != null) h(); }; _bImport.Click += (s, e) => { var h = ImportClicked; if (h != null) h(); };
            _bTrack.Click += (s, e) => TrackOpen = !_trackOpen; _bFollow.Click += (s, e) => { var h = FollowClicked; if (h != null) h(); }; _bMsg.Click += (s, e) => { var h = MessageClicked; if (h != null) h(); }; _bDetail.Click += (s, e) => { var h = DetailClicked; if (h != null) h(); }; _bLog.Click += (s, e) => { var h = LogClicked; if (h != null) h(); };
            _bBack.Click += (s, e) => { var h = BackClicked; if (h != null) h(); }; _bIso.Click += (s, e) => { var h = IsolateClicked; if (h != null) h(); }; _bIso.AccessibleName = "Aislar el recorrido de la actividad actual del mapa"; _bLayer.Click += (s, e) => { var h = LayerToggled; if (h != null) h(); };
            _bFollow.Glyph = "target"; _bMsg.Glyph = "chat"; _bLog.Glyph = "list"; _bDetail.Glyph = "info"; _bTrack.Glyph = "route"; _bSaved.Glyph = "save"; _bImport.Glyph = "download";
            _bClose.AccessibleName = "Cerrar la ficha"; _b3d.AccessibleName = "Abrir el tramo en el visor 3D"; _bSave.AccessibleName = "Guardar el tramo sin vencimiento";
            _list.DrawMode = DrawMode.OwnerDrawVariable; _list.MeasureItem += MeasureListItem; _list.DrawItem += DrawListItem; _list.SelectedIndexChanged += (s, e) => { if (_quiet || _list.SelectedIndex < 0 || _list.SelectedIndex >= _listItems.Count) return; var h = SavedChosen; if (h != null) h(_listItems[_list.SelectedIndex].Id); };
            _list.ItemHeight = T.S(40);
            var tt = new ToolTip(); tt.SetToolTip(_bDetail, "Ficha ampliada: resumen de la estación y detalle de cada observación"); tt.SetToolTip(_bFollow, "Seguir: el mapa se centra en cada nueva posición de esta estación"); tt.SetToolTip(_bMsg, "Escribir un mensaje APRS a esta estación"); tt.SetToolTip(_bLog, "Ver los paquetes de esta estación en el Registro"); tt.SetToolTip(_bTrack, "Recorrido y tramo: procedencia, periodo, horas exactas y guardado"); tt.SetToolTip(_bClose, "Cerrar la ficha");
            tt.SetToolTip(_b3d, "Abre en el visor 3D exactamente el tramo elegido"); tt.SetToolTip(_bSave, "Guarda el tramo elegido (puntos, horas, altitud y procedencia). No vence: solo se elimina a mano");
            tt.SetToolTip(_bSaved, "Recorridos guardados sin vencimiento"); tt.SetToolTip(_bImport, "Incorpora un texto exportado de aprs.fi como evidencia de APRS-IS (iGate de entrada qAR/qAO). Se guarda en guardados.db, marcado como aprs.fi; no se mezcla con lo recibido por esta estacion"); tt.SetToolTip(_filter, "Todos: union de RF y APRS-IS (una posicion por transmision, prioridad APRS-IS). Solo APRS-IS o solo RF: unicamente esas recepciones. Afecta al mapa 2D, al visor 3D, a los contadores y a lo que se guarda");
            tt.SetToolTip(_tFrom, "Inicio del tramo. Formato dd/MM/aaaa HH:mm:ss, hora local. Enter aplica"); tt.SetToolTip(_tTo, "Fin del tramo (incluye ese segundo). Formato dd/MM/aaaa HH:mm:ss, hora local. Enter aplica"); tt.SetToolTip(_period, "Longitud del recorrido. No cambia el periodo de los marcadores del mapa");
            Controls.AddRange(new Control[] { _bTrack, _bFollow, _bMsg, _bLog, _bDetail, _bImport, _filter, _period, _range, _timeLbl, _tFrom, _tTo, _segText, _nameLbl, _name, _b3d, _bSave, _bDelete, _bSaved, _bClose, _bBack, _bLayer, _bIso, _list });
            SetVisibility(); Resize += (s, e) => DoLayoutCard();
        }

        // ------------------------------------------------------------------ vistas
        public void ShowNone() { Mode = CardMode.None; _saved = null; SetVisibility(); }

        public void ShowStation(CardInfo info, int savedCount)
        {
            Mode = CardMode.Station; _saved = null; _info = info ?? new CardInfo(); _savedCount = savedCount; _head = _info.Call; BuildStationRows(); SetVisibility(); DoLayoutCard(); Invalidate();
        }

        /// <summary>Actualiza solo los datos de la estacion (sin tocar el tramo elegido).</summary>
        public void UpdateStation(CardInfo info, int savedCount) { if (Mode != CardMode.Station) return; _info = info ?? new CardInfo(); _savedCount = savedCount; _head = _info.Call; BuildStationRows(); _bSaved.Text = SavedLabel(); DoLayoutCard(); Invalidate(); }

        /// <summary>Entrega los puntos del recorrido y conserva el tramo elegido: con un periodo fijo se recalcula respecto de la ultima posicion; con «Personalizado» se conservan las horas elegidas.</summary>
        public void SetTrack(IList<TrackSample> samples)
        {
            DateTime? f = null, t = null; bool atEnd = _range.Count > 0 && _range.To == _range.Count - 1;
            if (_range.Count > 0 && _period.SelectedIndex == Custom) { f = _range.TimeAt(_range.From); t = _range.TimeAt(_range.To); }
            _samples = samples ?? new List<TrackSample>(); _quiet = true; _range.SetSamples(_samples);
            if (_samples.Count > 0 && _period.SelectedIndex == Custom && f.HasValue)
            {
                int a = 0, b = _samples.Count - 1; for (int i = 0; i < _samples.Count; i++) if (_samples[i].Utc >= f.Value) { a = i; break; }
                if (!atEnd) for (int i = _samples.Count - 1; i >= 0; i--) if (_samples[i].Utc <= t.Value) { b = i; break; }
                _range.Select(a, Math.Max(a, b));
            }
            else if (_period.SelectedIndex != Custom) ApplyPeriodCore();
            _quiet = false; UpdateSegText(); UpdateEnabled();
        }

        private string _lastFrom = "", _lastTo = "";
        private static DateTime FloorSec(DateTime d) { return new DateTime(d.Ticks - d.Ticks % TimeSpan.TicksPerSecond, d.Kind); }
        private void UpdateTimeBoxes()
        {
            if (_samples.Count == 0 || _range.Count == 0) { _tFrom.Text = _tTo.Text = _lastFrom = _lastTo = ""; return; }
            _tFrom.Text = FloorSec(_range.TimeAt(_range.From)).ToLocalTime().ToString(TimeFmt, CultureInfo.InvariantCulture); _tTo.Text = FloorSec(_range.TimeAt(_range.To)).ToLocalTime().ToString(TimeFmt, CultureInfo.InvariantCulture); _lastFrom = _tFrom.Text; _lastTo = _tTo.Text;
        }

        /// <summary>Aplica las horas escritas: el tramo son TODAS las posiciones con hora desde el inicio (a partir de ese segundo) hasta el final (incluido ese segundo).</summary>
        private void CommitTimes()
        {
            if (_samples.Count == 0 || _quiet || (_tFrom.Text == _lastFrom && _tTo.Text == _lastTo)) return; var ci = CultureInfo.InvariantCulture;
            if (!DateTime.TryParseExact(_tFrom.Text.Trim(), TimeFmt, ci, DateTimeStyles.None, out var lf) || !DateTime.TryParseExact(_tTo.Text.Trim(), TimeFmt, ci, DateTimeStyles.None, out var lt)) { UpdateTimeBoxes(); _segText.Text = "Formato de hora: dd/MM/aaaa HH:mm:ss (hora local)."; return; }
            DateTime t0 = DateTime.SpecifyKind(lf, DateTimeKind.Local).ToUniversalTime(), t1 = DateTime.SpecifyKind(lt, DateTimeKind.Local).ToUniversalTime().AddMilliseconds(999);
            int a = -1, b = -1; for (int i = 0; i < _samples.Count; i++) if (_samples[i].Utc >= t0 && _samples[i].Utc <= t1) { if (a < 0) a = i; b = i; }
            if (a < 0) { UpdateTimeBoxes(); _segText.Text = "No hay posiciones entre esas dos horas."; return; }
            if (a == _range.From && b == _range.To) { UpdateTimeBoxes(); return; }
            _range.Select(a, b); _quiet = true; _period.SelectedIndex = Custom; _quiet = false; UpdateSegText(); var h = SegmentChanged; if (h != null) h();
        }

        private readonly Timer _flash = new Timer { Interval = 4000 };
        /// <summary>Confirmacion visible en el propio boton durante unos segundos («Guardado sin vencimiento» o «Ya estaba guardado»).</summary>
        public void FlashSaved(bool existed)
        {
            _name.Text = "";
            _bSave.Text = existed ? "Ya estaba guardado ✓" : "✓ Guardado sin vencimiento"; DoLayoutCard(); _flash.Stop(); _flash.Tick -= EndFlash; _flash.Tick += EndFlash; _flash.Start();
        }
        private void EndFlash(object s, EventArgs e) { _flash.Stop(); _bSave.Text = "Guardar sin vencimiento"; DoLayoutCard(); }
        public string SaveButtonText { get { return _bSave.Text; } }

        public void ShowSaved(SavedTrack t, IList<TrackSample> samples)
        {
            Mode = CardMode.Saved; _saved = t; _head = t.Call; _samples = samples; _info = new CardInfo { Call = t.Call };
            _rows.Clear(); var loc = (DateTimeOffset.FromUnixTimeMilliseconds(t.StartMs)).ToLocalTime(); var end = DateTimeOffset.FromUnixTimeMilliseconds(t.EndMs).ToLocalTime();
            _rows.Add(("Guardado", DateTimeOffset.FromUnixTimeMilliseconds(t.SavedMs).ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture)));
            _rows.Add(("Tramo", loc.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture) + " → " + end.ToString(loc.Date == end.Date ? "HH:mm:ss" : "dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture)));
            _rows.Add(("Posiciones", t.Points.ToString(CultureInfo.InvariantCulture)));
            _rows.Add(("Procedencia", Provenance(t.RfPoints, t.IsPoints, t.BothPoints, t.Points)));
            _rows.Add(("Altitud", t.MinAltM.HasValue ? CommentTelemetry.FormatAltitude(t.MinAltM.Value) + (t.MaxAltM.HasValue && Math.Abs(t.MaxAltM.Value - t.MinAltM.Value) > 0.5 ? " a " + CommentTelemetry.FormatAltitude(t.MaxAltM.Value) : "") : "no informada"));
            int igd = 0, igk = 0; foreach (var q in samples) { if (q.Igate.Length > 0) { igd++; if (q.HasIgateLink) igk++; } }
            _rows.Add(("iGate documentado", igd == 0 ? "ninguno" : igd + " posiciones (con posición verificable: " + igk + ")"));
            var rxs = ReceiverSummary.Of(samples.ToList());
            _rows.Add(("Receptores", rxs.Count == 0 ? "ninguno documentado en las rutas" : rxs.Count + " confirmados · " + rxs.Count(x => x.HasFix) + " con posición"));
            foreach (var r in rxs.Take(6))
            {      // varias filas cortas por receptor: la ficha no parte el texto
                string hint = null; if (!r.HasFix && ReceiverHints != null) ReceiverHints.TryGetValue(r.Call, out hint);
                foreach (var ln in r.CardLines(hint)) _rows.Add(ln);
            }
            if (rxs.Count > 6) _rows.Add(("", "(+" + (rxs.Count - 6) + " receptores más)"));
            _rows.Add(("Vence", "nunca · solo se elimina a mano"));
            SetVisibility(); DoLayoutCard(); Invalidate();
        }

        public void ShowList(IList<SavedTrack> items, long selectedId, bool layerOn)
        {
            Mode = CardMode.List; _saved = null; _head = "Guardados"; _layerOn = layerOn; _quiet = true; _listItems.Clear(); _listItems.AddRange(items); _list.Items.Clear();
            foreach (var t in items) _list.Items.Add(t.Call + (t.Note.Length > 0 ? " · " + t.Note : "")); int sel = _listItems.FindIndex(x => x.Id == selectedId); _list.SelectedIndex = sel; _quiet = false; _savedCount = items.Count;
            SetVisibility(); DoLayoutCard(); Invalidate();
        }

        public static string Provenance(int rf, int ip, int both, int total)
        {
            var parts = new List<string>(); if (rf > 0) parts.Add("RF " + rf); if (ip > 0) parts.Add("APRS-IS " + ip); if (both > 0) parts.Add("RF + APRS-IS " + both);
            return parts.Count == 0 ? "no registrada" : string.Join(" · ", parts) + (rf + ip + both < total ? " · " + (total - rf - ip - both) + " sin dato" : "");
        }

        public static string Age(TimeSpan a)
        {
            if (a < TimeSpan.Zero) a = TimeSpan.Zero;
            if (a.TotalSeconds < 60) return "hace " + (int)a.TotalSeconds + " s"; if (a.TotalMinutes < 60) return "hace " + (int)a.TotalMinutes + " min";
            if (a.TotalHours < 48) return "hace " + (int)a.TotalHours + " h " + a.Minutes + " min"; return "hace " + (int)a.TotalDays + " d " + a.Hours + " h";
        }

        private void BuildStationRows()
        {
            _rows.Clear(); var i = _info; var ci = CultureInfo.InvariantCulture;
            _rows.Add(("Últ. recepción", i.LastUtc.HasValue ? i.LastUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", ci) + " (local)" : "no registrada"));
            _rows.Add(("", i.LastUtc.HasValue ? i.LastUtc.Value.ToString("dd/MM/yyyy HH:mm:ss", ci) + " UTC" : ""));
            _rows.Add(("Antigüedad", i.LastUtc.HasValue ? Age(DateTime.UtcNow - i.LastUtc.Value) : "—"));
            _rows.Add(("Origen", i.Origin.Length > 0 ? i.Origin : "no informado"));
            _rows.Add(("Velocidad", i.SpeedKnots.HasValue ? Num(i.SpeedKnots.Value, "0") + " kn · " + Num(i.SpeedKnots.Value * 1.852, "0.0") + " km/h" : "no informada"));
            _rows.Add(("Rumbo", i.CourseDeg.HasValue ? Num(i.CourseDeg.Value, "0") + "°" : "no informado"));
            _rows.Add(("Altitud", i.AltitudeM.HasValue ? CommentTelemetry.FormatAltitude(i.AltitudeM.Value) : "no informada"));
            if (i.PosUtc.HasValue) _rows.Add(("Últ. posición", i.PosUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", ci) + " (local)" + (i.PosVia.Length > 0 ? " · vía " + i.PosVia : "")));
            if (i.Source.Length > 0) _rows.Add(("Posición vía", i.Source));
            if (i.Filter.Length > 0) _rows.Add(("Recorrido", i.Filter));
        }
        private static string Num(double v, string f) { return v.ToString(f, CultureInfo.InvariantCulture).Replace('.', ','); }
        private string SavedLabel() { return "Guardados (" + _savedCount + ")"; }

        // ------------------------------------------------------------------ tramo
        private void ApplyPeriod() { ApplyPeriodCore(); UpdateSegText(); var h = SegmentChanged; if (h != null) h(); }
        private void ApplyPeriodCore()
        {
            if (_samples.Count == 0) return; int idx = _period.SelectedIndex; if (idx < 0 || idx == Custom) return; var span = PeriodSpan[idx];
            bool was = _quiet; _quiet = true;
            if (span == null) _range.Select(0, _samples.Count - 1);
            else { var cut = _samples[_samples.Count - 1].Utc - span.Value; int a = 0; for (int i = 0; i < _samples.Count; i++) if (_samples[i].Utc >= cut) { a = i; break; } _range.Select(a, _samples.Count - 1); }
            _quiet = was;
        }

        /// <summary>Elige un periodo por indice (autopruebas y teclado).</summary>
        public void ChoosePeriod(int index) { _period.SelectedIndex = index; }
        /// <summary>Elige un tramo por indices (autopruebas): pasa a «Personalizado».</summary>
        public void ChooseSegment(int from, int to) { _range.Select(from, to); _quiet = true; _period.SelectedIndex = Custom; _quiet = false; UpdateSegText(); var h = SegmentChanged; if (h != null) h(); }
        internal TrackRangeBar RangeBar { get { return _range; } }
        internal FlatBtn Button3D { get { return _b3d; } }
        internal FlatBtn ButtonTrack { get { return _bTrack; } }
        internal FlatBtn ButtonSave { get { return _bSave; } }
        internal FlatBtn ButtonDelete { get { return _bDelete; } }
        internal FlatBtn ButtonSaved { get { return _bSaved; } }
        internal FlatBtn ButtonImport { get { return _bImport; } }
        internal FlatBtn ButtonClose { get { return _bClose; } }
        internal FlatBtn ButtonIsolate { get { return _bIso; } } internal FlatBtn ButtonBack { get { return _bBack; } }
        /// <summary>Estado del boton «Aislar»: con el recorrido aislado, el mapa solo muestra el recorrido abierto (sin las demas estaciones, enlaces ni guardados).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool IsolateOn { get { return _isoOn; } set { _isoOn = value; _bIso.Text = value ? "Mostrar toda la actividad" : "Aislar este recorrido"; _bIso.Fill = value ? T.Sel : Color.Empty; DoLayoutCard(); _bIso.Invalidate(); } }
        private bool _isoOn;
        internal ListBox SavedList { get { return _list; } }

        private void UpdateSegText()
        {
            if (_samples.Count == 0) { _segText.Text = "Todavía no hay dos posiciones para trazar un recorrido."; return; }
            int a = _range.From, b = _range.To, n = b - a + 1, rf = 0, ip = 0, both = 0; double? lo = null, hi = null;
            for (int i = a; i <= b; i++) { var m = _samples[i].Medium; if (m == "RF") rf++; else if (m == "IS") ip++; else if (m == "RF+IS") both++; if (_samples[i].AltitudeM is double al) { lo = lo.HasValue ? Math.Min(lo.Value, al) : al; hi = hi.HasValue ? Math.Max(hi.Value, al) : al; } }
            string alt = lo.HasValue ? "altitud " + (Math.Abs(hi.Value - lo.Value) < 0.5 ? CommentTelemetry.FormatAltitude(lo.Value) : CommentTelemetry.FormatAltitude(lo.Value) + " a " + CommentTelemetry.FormatAltitude(hi.Value)) : "sin altitud informada";
            int ig = 0, igKnown = 0; for (int i = a; i <= b; i++) { if (_samples[i].Igate.Length > 0) { ig++; if (_samples[i].HasIgateLink) igKnown++; } }
            _segText.Text = n + (n == 1 ? " posición" : " posiciones") + " en el tramo de " + _samples.Count + " · " + Provenance(rf, ip, both, n) + " · " + alt + " · iGate documentado en " + ig + (ig > 0 ? " (con posición verificable: " + igKnown + ")" : "") + RxSegText(a, b); UpdateTimeBoxes();
        }

        private string RxSegText(int a, int b)
        {
            var seg = new List<TrackSample>(); for (int i = a; i <= b && i < _samples.Count; i++) seg.Add(_samples[i]);
            var rxs = ReceiverSummary.Of(seg); return rxs.Count == 0 ? "" : " · receptores confirmados " + rxs.Count + " (con posición " + rxs.Count(x => x.HasFix) + ")";
        }

        private void UpdateEnabled() { bool ok = _samples.Count > 1 && Mode == CardMode.Station; _bSave.Enabled = ok; _b3d.Enabled = _samples.Count > 0; }

        // ------------------------------------------------------------------ disposicion y dibujo
        private void SetVisibility()
        {
            bool st = Mode == CardMode.Station, sv = Mode == CardMode.Saved, ls = Mode == CardMode.List;
            _bDetail.Visible = _bFollow.Visible = _bMsg.Visible = _bLog.Visible = _bTrack.Visible = st; _bTrack.Text = "Recorrido y tramo"; _bTrack.Fill = _trackOpen ? T.Sel : Color.Empty; _b3d.Glyph = st ? "cube" : ""; _bSaved.SetBadge(st ? _savedCount : 0, MapView.SavedColor); _filter.Visible = _period.Visible = _range.Visible = _segText.Visible = _bSave.Visible = _tFrom.Visible = _tTo.Visible = _timeLbl.Visible = _name.Visible = _nameLbl.Visible = st && _trackOpen; _b3d.Visible = st || sv; _bDelete.Visible = sv; _bSaved.Visible = _bImport.Visible = st; _bClose.Visible = st || sv || ls;
            _bBack.Visible = sv; _bIso.Visible = sv || (st && _trackOpen && _samples.Count > 1); _list.Visible = _bLayer.Visible = ls; _bSaved.Text = SavedLabel(); _bLayer.Text = _layerOn ? "Ocultar en el mapa" : "Mostrar en el mapa"; _bBack.Text = ls ? "Cerrar lista" : "Ver lista"; UpdateEnabled();
        }

        /// <summary>Alto del bloque de datos de la estacion (cabecera, procedencia, ultima recepcion, ultima posicion, velocidad/rumbo/altitud y recorrido).</summary>
        private int InfoHeight { get { return T.S(70 + 54 + 54 + 10 + 46 + 24); } }
        /// <summary>Alto del nombre de un guardado en la cabecera: una o dos lineas (el nombre completo, sin cortar).</summary>
        internal int SavedHeadLinesForTest { get { return SavedHeadH / T.S(26); } }
        private int SavedHeadH
        {
            get
            {
                string nm = _saved != null && _saved.Note.Length > 0 ? _saved.Note : _head; int avail = Math.Max(T.S(60), ClientSize.Width - 2 * T.S(10) - T.S(30));
                using (var g = CreateGraphics()) { var sz = g.MeasureString(nm, T.MonoB, avail); return Math.Min(T.S(26) * 3, Math.Max(T.S(26), (int)Math.Ceiling(sz.Height) + T.S(2))); }
            }
        }
        private void DoLayoutCard()
        {
            if (Width < 50) return; int m = T.S(10), w = ClientSize.Width - 2 * m, y = m;
            _bClose.SetBounds(ClientSize.Width - m - T.S(26), m, T.S(26), T.S(26)); y = m + T.S(46);
            if (Mode == CardMode.Saved) { y = m + SavedHeadH + T.S(20); y += _rows.Count * T.S(18) + T.S(4); }
            if (Mode == CardMode.Station)
            {
                y = m + InfoHeight; int bs = T.S(32), g1 = T.S(6), bigGap = T.S(14); var row1 = new[] { _bFollow, _bMsg, _bLog, _bDetail }; var row2 = new[] { _bTrack, _b3d, _bSaved, _bImport };
                int total = 8 * bs + 5 * g1 + bigGap, x = m + Math.Max(0, (w - total) / 2); foreach (var c in row1) { c.SetBounds(x, y, bs, bs); x += bs + g1; } x += bigGap - g1; foreach (var c in row2) { c.SetBounds(x, y, bs, bs); x += bs + g1; } y += bs + T.S(8);
                if (_trackOpen)
                {
                    _filter.SetBounds(m, y, w, T.S(24)); y += T.S(28); _period.SetBounds(m, y, w, T.S(24)); y += T.S(28); _range.SetBounds(m, y, w, T.S(54)); y += T.S(56);
                    _timeLbl.SetBounds(m, y, w, T.S(15)); y += T.S(16); int hw = (w - T.S(6)) / 2; _tFrom.SetBounds(m, y, hw, T.S(22)); _tTo.SetBounds(m + hw + T.S(6), y, hw, T.S(22)); y += T.S(26);
                    _segText.SetBounds(m, y, w, T.S(72)); y += T.S(74); _nameLbl.SetBounds(m, y, w, T.S(15)); y += T.S(16); _name.SetBounds(m, y, w, T.S(24)); y += T.S(30);
                    _bSave.SetBounds(m, y, w, T.S(30)); y += T.S(34); _bIso.SetBounds(m, y, w, T.S(28)); y += T.S(32);
                }
            }
            else if (Mode == CardMode.Saved) { _b3d.SetBounds(m, y, w, T.S(30)); y += T.S(36); _bIso.SetBounds(m, y, w, T.S(30)); y += T.S(36); _bDelete.SetBounds(m, y, w, T.S(30)); y += T.S(36); _bBack.SetBounds(m, y, w, T.S(26)); y += T.S(32); }
            else if (Mode == CardMode.List)
            {
                int bh = T.S(26); _bLayer.SetBounds(m, ClientSize.Height - m - bh, w, bh);          // el cierre de la lista es la × de la ficha: un solo cierre
                _list.SetBounds(m, y, w, Math.Max(T.S(60), ClientSize.Height - y - bh - 2 * m));
            }
            AutoScrollMinSize = new Size(0, Mode == CardMode.List ? 0 : y + m);
        }

        // Nombre COMPLETO del guardado (se parte en varias lineas, nunca se corta con «…»); debajo, indicativo, fecha y cantidad de posiciones.
        private static string ListTitle(SavedTrack t) { return t.Note.Length > 0 ? t.Note : t.Call; }
        private static string ListSub(SavedTrack t)
        {
            var s = DateTimeOffset.FromUnixTimeMilliseconds(t.StartMs).ToLocalTime(); var en = DateTimeOffset.FromUnixTimeMilliseconds(t.EndMs).ToLocalTime();
            return (t.Note.Length > 0 ? t.Call + " · " : "") + s.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture) + " – " + en.ToString("HH:mm", CultureInfo.InvariantCulture) + " · " + t.Points + " pos.";
        }
        private int ListTextWidth { get { return Math.Max(T.S(80), _list.ClientSize.Width - T.S(14)); } }
        private int ListItemHeight(Graphics g, SavedTrack t)
        {
            var tsz = g.MeasureString(ListTitle(t), T.UiB, ListTextWidth); var ssz = g.MeasureString(ListSub(t), T.Small, ListTextWidth);
            return T.S(8) + (int)Math.Ceiling(tsz.Height) + (int)Math.Ceiling(ssz.Height);
        }
        private void MeasureListItem(object sender, MeasureItemEventArgs e) { if (e.Index >= 0 && e.Index < _listItems.Count) e.ItemHeight = ListItemHeight(e.Graphics, _listItems[e.Index]); }
        /// <summary>Alto que pide la lista de guardados: cabecera, todos los guardados con su nombre completo y el boton inferior (la ventana lo acota al espacio disponible).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public int ListWantedHeight
        {
            get { using (var g = CreateGraphics()) { int h = T.S(10) + T.S(46) + T.S(8); foreach (var t in _listItems) h += ListItemHeight(g, t); return h + T.S(26) + T.S(20); } }
        }
        private void DrawListItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _listItems.Count) return; var t = _listItems[e.Index]; bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(sel ? T.Sel : T.Panel)) e.Graphics.FillRectangle(b, e.Bounds);
            var tsz = e.Graphics.MeasureString(ListTitle(t), T.UiB, ListTextWidth);
            using (var b = new SolidBrush(T.Text)) e.Graphics.DrawString(ListTitle(t), T.UiB, b, new RectangleF(e.Bounds.X + T.S(6), e.Bounds.Y + T.S(3), ListTextWidth, tsz.Height));
            using (var b = new SolidBrush(T.Muted)) e.Graphics.DrawString(ListSub(t), T.Small, b, new RectangleF(e.Bounds.X + T.S(6), e.Bounds.Y + T.S(3) + tsz.Height, ListTextWidth, e.Bounds.Height));
            using (var p = new Pen(T.Line)) e.Graphics.DrawLine(p, e.Bounds.X, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        }

        /// <summary>Se llama a cada refresco: la antiguedad avanza sola.</summary>
        public void Tick() { if (Mode == CardMode.Station && _info.LastUtc.HasValue) { var a = Age(DateTime.UtcNow - _info.LastUtc.Value); if (_rows.Count > 2 && _rows[2].V != a) { _rows[2] = ("Antigüedad", a); Invalidate(); } } }

        private static Color ViaColor(string v) { return v.Contains("+") ? TrackRangeBar.BothColor : v.Contains("APRS-IS") ? TrackRangeBar.IsColor : v.StartsWith("RF") ? TrackRangeBar.RfColor : T.Off; }
        private void Field(Graphics g, string icon, string label, string value, string sub, int y, int m, int w)
        {
            Icons.Draw(g, icon, new RectangleF(m, y + T.S(4), T.S(16), T.S(16)), T.Muted, 1.5f); int x = m + T.S(26);
            using (var b = new SolidBrush(T.Muted)) g.DrawString(label, T.Small, b, new RectangleF(x, y, w - T.S(26), T.S(15)), T.Fmt());
            bool none = value.StartsWith("no ") || value == "—"; using (var b = new SolidBrush(none ? T.Muted : Color.White)) g.DrawString(value, T.UiB, b, new RectangleF(x, y + T.S(15), w - T.S(26), T.S(19)), T.Fmt());
            if (sub.Length > 0) using (var b = new SolidBrush(T.Muted)) g.DrawString(sub, T.Small, b, new RectangleF(x, y + T.S(34), w - T.S(26), T.S(15)), T.Fmt());
        }
        private void Tile(Graphics g, string icon, string label, string value, string sub, int x, int y, int w)
        {
            Icons.Draw(g, icon, new RectangleF(x, y + T.S(1), T.S(14), T.S(14)), T.Muted, 1.4f);
            using (var b = new SolidBrush(T.Muted)) g.DrawString(label, T.Small, b, new RectangleF(x + T.S(19), y, w - T.S(19), T.S(16)), T.Fmt());
            bool none = value == "—"; using (var b = new SolidBrush(none ? T.Muted : Color.White)) g.DrawString(value, T.UiB, b, new RectangleF(x, y + T.S(17), w, T.S(19)), T.Fmt());
            if (sub.Length > 0) using (var b = new SolidBrush(T.Muted)) g.DrawString(sub, T.Small, b, new RectangleF(x + T.S(0), y + T.S(34), w, T.S(14)), T.Fmt());
        }
        private void PaintStation(Graphics g, int m)
        {
            var i = _info; var ci = CultureInfo.InvariantCulture; int w = ClientSize.Width - 2 * m, y = m + T.S(44);
            string via = i.Origin.Length > 0 ? i.Origin : "origen no informado"; using (var b = new SolidBrush(ViaColor(via))) g.FillEllipse(b, m, y + T.S(5), T.S(9), T.S(9));
            using (var b = new SolidBrush(T.Text)) g.DrawString(via, T.SmallB, b, new RectangleF(m + T.S(16), y, w * 0.62f, T.S(19)), T.Fmt());
            using (var b = new SolidBrush(T.Muted)) g.DrawString(i.LastUtc.HasValue ? Age(DateTime.UtcNow - i.LastUtc.Value) : "—", T.Small, b, new RectangleF(m + w * 0.5f, y, w * 0.5f, T.S(19)), T.Fmt(StringAlignment.Far));
            y = m + T.S(70);
            if (i.LastUtc.HasValue) Field(g, "clock", "Última recepción (cualquier paquete)", i.LastUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", ci) + " local", i.LastUtc.Value.ToString("HH:mm:ss", ci) + " UTC", y, m, w); else Field(g, "clock", "Última recepción (cualquier paquete)", "no registrada", "", y, m, w);
            y += T.S(54);
            if (i.PosUtc.HasValue) Field(g, "pin", "Última posición recibida", i.PosUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", ci) + " local", (i.PosVia.Length > 0 ? "vía " + i.PosVia + " · " : "") + i.PosUtc.Value.ToString("HH:mm:ss", ci) + " UTC", y, m, w); else Field(g, "pin", "Última posición recibida", "no registrada", "", y, m, w);
            y += T.S(54);
            using (var p = new Pen(T.Line)) g.DrawLine(p, m, y - T.S(2), m + w, y - T.S(2)); y += T.S(6);
            string sp = "—", spSub = "", cr = "—", al = "—"; foreach (var r in _rows) { if (r.K == "Velocidad" && !r.V.StartsWith("no ")) { var pt = r.V.Split(new[] { " · " }, StringSplitOptions.None); sp = pt.Length > 1 ? pt[1] : pt[0]; spSub = pt.Length > 1 ? pt[0] : ""; } else if (r.K == "Rumbo" && !r.V.StartsWith("no ")) cr = r.V; else if (r.K == "Altitud" && !r.V.StartsWith("no ")) al = r.V; }
            int tw = w / 3; Tile(g, "speed", "Velocidad", sp, spSub, m, y, tw - T.S(4)); Tile(g, "compass", "Rumbo", cr, "", m + tw, y, tw - T.S(4)); Tile(g, "mountain", "Altitud", al, "", m + 2 * tw, y, tw - T.S(4));
            y += T.S(50); if (i.Filter.Length > 0) using (var b = new SolidBrush(T.Muted)) g.DrawString("Recorrido: " + i.Filter, T.Small, b, new RectangleF(m, y, w, T.S(16)), T.Fmt());
            y = m + InfoHeight - T.S(3); using (var p = new Pen(T.Line)) g.DrawLine(p, m, y, m + w, y);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.TranslateTransform(AutoScrollPosition.X, AutoScrollPosition.Y); int m = T.S(10);
            if (Mode == CardMode.None) { using (var b = new SolidBrush(T.Muted)) g.DrawString("Seleccione una estación en el mapa.", T.Ui, b, new RectangleF(m, m, ClientSize.Width - 2 * m, T.S(40))); return; }
            if (Mode == CardMode.Saved)
            {      // el NOMBRE completo (hasta dos lineas) y debajo el indicativo
                string nm = _saved != null && _saved.Note.Length > 0 ? _saved.Note : _head; using (var b = new SolidBrush(MapView.SavedColor)) g.DrawString(nm, T.MonoB, b, new RectangleF(m, m, ClientSize.Width - 2 * m - T.S(30), SavedHeadH));
                string cs = _saved != null && _saved.Note.Length > 0 ? _head + " · recorrido guardado" : "Recorrido guardado"; using (var b = new SolidBrush(T.Muted)) g.DrawString(cs, T.Small, b, new RectangleF(m, m + SavedHeadH, ClientSize.Width - 2 * m, T.S(16)), T.Fmt());
                int ys = m + SavedHeadH + T.S(20), lws = T.S(92);
                foreach (var r in _rows) { using (var b = new SolidBrush(T.Muted)) g.DrawString(r.K, T.Small, b, new RectangleF(m, ys, lws, T.S(18)), T.Fmt()); bool none = r.V.StartsWith("no ") && r.V.Length < 16 || r.V == "—"; using (var b = new SolidBrush(none ? T.Muted : T.Text)) g.DrawString(r.V, T.Ui, b, new RectangleF(m + lws, ys, ClientSize.Width - 2 * m - lws, T.S(18)), T.Fmt()); ys += T.S(18); }
                return;
            }
            using (var b = new SolidBrush(T.Accent)) g.DrawString(_head, Mode == CardMode.Station ? T.Big2 : T.MonoB, b, new RectangleF(m, m, ClientSize.Width - 2 * m - T.S(30), T.S(26)), T.Fmt());
            if (Mode == CardMode.List) { using (var b = new SolidBrush(T.Muted)) g.DrawString(_listItems.Count == 0 ? "Aún no guardó ningún recorrido. Elija una estación y use «Guardar sin vencimiento»." : _listItems.Count + (_listItems.Count == 1 ? " recorrido guardado" : " recorridos guardados") + " · sin vencimiento", T.Small, b, new RectangleF(m, m + T.S(26), ClientSize.Width - 2 * m, T.S(30))); return; }
            string sub = Mode == CardMode.Saved ? (_saved != null && _saved.Note.Length > 0 ? _saved.Note : "Recorrido guardado") : _info.Position.Length > 0 ? _info.Position : "sin posición";
            using (var b = new SolidBrush(T.Muted)) g.DrawString(sub, T.Small, b, new RectangleF(m, m + T.S(24), ClientSize.Width - 2 * m, T.S(16)), T.Fmt());
            if (Mode == CardMode.Station) { PaintStation(g, m); return; }
            int y = m + T.S(46), lw = T.S(92);
            foreach (var r in _rows)
            {
                using (var b = new SolidBrush(T.Muted)) g.DrawString(r.K, T.Small, b, new RectangleF(m, y, lw, T.S(18)), T.Fmt());
                bool none = r.V.StartsWith("no ") && r.V.Length < 16 || r.V == "—"; using (var b = new SolidBrush(none ? T.Muted : T.Text)) g.DrawString(r.V, T.Ui, b, new RectangleF(m + lw, y, ClientSize.Width - 2 * m - lw, T.S(18)), T.Fmt()); y += T.S(18);
            }
            if (Mode == CardMode.Station) { y += T.S(4); using (var p = new Pen(T.Line)) g.DrawLine(p, m, y, ClientSize.Width - m, y); }
        }
    }
}
