using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;
using AprsStation.Runtime;

namespace AprsStation.App
{
    /// <summary>Resumen: barra superior unica con medidores RX/TX, mapa casi a pantalla completa con la actividad reciente plegada, ficha lateral de la estacion seleccionada, eleccion de tramo del recorrido,
    /// apertura del mismo tramo en el visor 3D y «Guardar sin vencimiento» (recorridos guardados en <c>guardados.db</c>, que la limpieza del historial no toca).</summary>
    internal sealed partial class MainForm
    {
        // ------------------------------------------------------------------ barra superior unica
        private Label _logo; private int _topSepX;

        /// <summary>Los medidores RX/TX pasan a la barra superior (modo mini): se ven en todas las pantallas. El detalle del audio sigue en Audio y Radio y en el Monitor del motor.</summary>
        private void InitTopMeters()
        {
            var rx = _audio.Rx; var tx = _audio.Tx; _audio.Controls.Remove(rx); _audio.Controls.Remove(tx);
            rx.Mini = tx.Mini = true; rx.BackColor = tx.BackColor = T.Bg; rx.Title = "RX"; tx.Title = "TX";
            _top.Controls.Add(rx); _top.Controls.Add(tx);
            var tt = new ToolTip(); tt.SetToolTip(rx, "Nivel de audio de recepción (dBFS). El detalle está en Audio y Radio y en el Monitor del motor."); tt.SetToolTip(tx, "Nivel de audio de transmisión (dBFS). Solo se mueve cuando el motor emite.");
            rx.AccessibleName = "Medidor de recepción RX"; tx.AccessibleName = "Medidor de transmisión TX";
        }

        private static int TextW(Control c) { return TextRenderer.MeasureText(c.Text, c.Font).Width; }

        /// <summary>Hay espacio para los dos medidores (autopruebas).</summary>
        internal bool TopMetersVisible { get { return _audio.Rx.Visible && _audio.Tx.Visible; } }

        // ------------------------------------------------------------------ disposicion del Resumen: mapa protagonista, ficha lateral y actividad plegable
        private readonly SummaryCard _card = new SummaryCard { Dock = DockStyle.Fill }; private readonly PanelBox _pCard = new PanelBox { Title = "Ficha" };
        private FlatBtn _actToggle, _savedBtn, _v3dBack; private Panel _v3dBar; private Label _v3dBarText; private bool _prefsApplied;
        private Viewer3DControl _v3dR; private bool _sum3d;

        private void InitSummary()
        {
            _pCard.Controls.Add(_card); _pCard.Visible = false;
            _card.Open3D += OpenSegmentIn3D; _card.SaveClicked += SaveSegment; _card.DeleteClicked += DeleteOpenSaved; _card.CloseClicked += CloseCard; _card.ShowListClicked += ShowSavedList;
            _card.IsolateClicked += ToggleIsolate; _card.LayerToggled += ToggleSavedLayer; _card.BackClicked += CardBack; _card.SegmentChanged += ApplySegment; _card.FilterChanged += ReloadSummaryTrack; _card.ImportClicked += ImportAprsFi; _card.SavedChosen += OpenSaved; _mapR.SavedClicked = OpenSaved;
            _actToggle = new FlatBtn { Plain = true, Font = T.Small, MinW = 150, Text = "Mostrar actividad ▲", AccessibleName = "Mostrar u ocultar la actividad reciente" }; _pActR.Controls.Add(_actToggle); _actToggle.BringToFront();
            _actToggle.Click += (s, e) => ToggleActivity(); _pActR.Resize += (s, e) => PlaceActToggle(); new ToolTip().SetToolTip(_actToggle, "Despliega o pliega la tabla de actividad reciente (RX + TX). Plegada, el mapa ocupa casi toda la ventana");
            _savedBtn = new FlatBtn { Plain = true, Font = T.Small, MinW = 96, Text = "Guardados (0)", AccessibleName = "Recorridos guardados" }; _mapBar.Controls.Add(_savedBtn); _savedBtn.Click += (s, e) => ShowSavedList();
            new ToolTip().SetToolTip(_savedBtn, "Recorridos guardados sin vencimiento: lista, abrir en el mapa o en 3D, y eliminar");
            _mapBar.Resize += (s, e) => PlaceSavedBtn();
            _v3dBar = new Panel { Dock = DockStyle.Top, Height = T.S(30), BackColor = T.Head, Visible = false }; _v3dBarText = new Label { Dock = DockStyle.Fill, ForeColor = T.Text, Font = T.Small, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(T.S(8), 0, 0, 0) };
            _v3dBack = new FlatBtn { Plain = true, Font = T.Small, MinW = 130, Text = "Volver al mapa 2D", Dock = DockStyle.Right }; _v3dBack.Click += (s, e) => Close3DSummary(); _v3dBar.Controls.Add(_v3dBarText); _v3dBar.Controls.Add(_v3dBack); _pMapR.Controls.Add(_v3dBar);
            FormClosed += (s, e) => { try { _savedStore?.Dispose(); } catch (Exception) { } _savedStore = null; };
        }

        private void PlaceActToggle() { if (_actToggle == null) return; _actToggle.Text = _set != null && _set.SummaryActivityOpen ? "Ocultar actividad ▼" : "Mostrar actividad ▲"; _actToggle.SetBounds(_pActR.Width - _actToggle.Width - T.S(8), T.S(2), _actToggle.Width, PanelBox.HeadH - T.S(4)); }
        private void PlaceSavedBtn() { }

        internal bool ActivityOpen { get { return _set != null && _set.SummaryActivityOpen; } }
        internal void SetActivityOpen(bool open) { if (_set.SummaryActivityOpen == open) return; _set.SummaryActivityOpen = open; try { _set.Save(UiFile()); } catch (Exception) { } LayoutPanels(); PlaceActToggle(); }
        private void ToggleActivity() { SetActivityOpen(!ActivityOpen); }

        // ------------------------------------------------------------------ seleccion y recorrido de la estacion
        private const int TrackHorizonDays = 45;
        /// <summary>Instante de evaluacion del horizonte de lectura del recorrido: el actual, salvo en las pruebas históricas (<c>--resumen-ahora</c>, fecha controlada) para que no dependan de cuanto tiempo haya pasado.</summary>
        private DateTime NowForTracks() { DateTime t; return _args != null && !string.IsNullOrEmpty(_args.ResumenAhora) && DateTime.TryParse(_args.ResumenAhora, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out t) ? t : DateTime.UtcNow; }
        private List<TrackSample> _trkAll = new List<TrackSample>();      // posiciones distintas del recorrido: el mapa 2D, el visor 3D y el guardado usan EXACTAMENTE estas
        private long _savedOpen; private DateTime _cardInfoAt = DateTime.MinValue;

        private bool IsOwnCall(string call) { return _ownPt.HasValue && string.Equals(call, _ownPt.Value.Call, StringComparison.OrdinalIgnoreCase); }

        private void SelectSummaryTrack(string call, bool keep3d = false)
        {
            call = call ?? ""; _summaryTrackSelection++; if (!keep3d) Close3DSummary();
            if (_savedOpen != 0) { _savedOpen = 0; _mapR.SelectSaved(-1); }
            _mapR.SetSelected(call); _mapR.SetTrack(null, ""); _trkAll = new List<TrackSample>();
            if (call.Length == 0 || IsOwnCall(call)) { if (_card.Mode != CardMode.List && !keep3d) _card.ShowNone(); }
            else { _card.ShowStation(InfoFor(call), _savedCount); _card.SetTrack(_trkAll); }
            ReloadSummaryTrack(); LayoutPanels();
        }

        private void ReloadSummaryTrack() { _summaryTrackDue = _mapR.SelectedCall.Length > 0 ? DateTime.UtcNow : DateTime.MaxValue; }

        private static string OriginOf(string medium) { return medium == "RF" ? "RF" : medium == "IS" ? "APRS-IS" : medium == "RF+IS" ? "RF + APRS-IS" : ""; }      // procedencia por observacion; vacio = no registrada (no se supone)

        private CardInfo InfoFor(string call)
        {
            var st = _book.Get(call); var i = new CardInfo { Call = call };
            // la ultima posicion de ESTA estacion: del recorrido cargado si es la seleccionada; si no, del ultimo paquete con posicion que tenga en memoria. Lo que falta se muestra como «no informado».
            TrackSample last = string.Equals(call, _mapR.SelectedCall, StringComparison.OrdinalIgnoreCase) && _trkAll.Count > 0 ? _trkAll[_trkAll.Count - 1] : null;
            if (last == null && st != null) for (int k = st.Recent.Count - 1; k >= 0 && last == null; k--) { var p = st.Recent[k]; if (p.HasValidPos) last = StationTrack.FromPacket(p.Utc, p.Dest, p.Info, "live"); }
            i.LastUtc = st != null && st.LastUtc != default(DateTime) ? st.LastUtc : last?.Utc;
            i.Origin = st != null && st.OriginText != "n/d" ? st.OriginText : last != null ? OriginOf(last.Medium) : "";
            // posicion, hora, procedencia, velocidad, rumbo y altitud salen de UNA misma observacion: la mas reciente entre la de memoria y la del recorrido
            if (st != null && st.Lat.HasValue && (last == null || (st.PosUtc ?? st.LastUtc) > last.Utc))
            {
                TrackSample same = null; for (int k = st.Recent.Count - 1; k >= 0 && same == null; k--) { var p = st.Recent[k]; if (p.HasValidPos && p.Utc == st.PosUtc) same = StationTrack.FromPacket(p.Utc, p.Dest, p.Info, "live"); }
                last = same != null ? same with { Medium = st.PosOrigin == "IS" ? "IS" : st.PosOrigin ?? "" } : new TrackSample(st.PosUtc ?? st.LastUtc, st.Lat.Value, st.Lon.Value, null, null, null, "", "live", st.PosOrigin ?? "");
            }
            i.PosUtc = last?.Utc;
            i.Source = last != null ? OriginOf(last.Medium) : "";
            i.Position = last != null ? last.Lat.ToString("0.0000", CultureInfo.InvariantCulture) + ", " + last.Lon.ToString("0.0000", CultureInfo.InvariantCulture) : "";
            if (last != null) { i.SpeedKnots = last.SpeedKnots; i.CourseDeg = last.CourseDeg; i.AltitudeM = last.AltitudeM ?? CommentTelemetry.Parse(last.Comment)?.AltitudeM; }
            if (_card.Filter != TrackFilter.All && string.Equals(call, _mapR.SelectedCall, StringComparison.OrdinalIgnoreCase)) { i.LastUtc = last?.Utc; i.PosUtc = last?.Utc; i.Origin = last != null ? OriginOf(last.Medium) : ""; i.Source = i.Origin; if (last == null) { i.Position = ""; i.SpeedKnots = i.CourseDeg = i.AltitudeM = null; } }
            i.PosVia = i.Source; i.Filter = FilterText(_card.Filter);
            return i;
        }

        internal static string FilterText(TrackFilter f) { return SummaryCard.Filters[f == TrackFilter.Is ? 1 : f == TrackFilter.Rf ? 2 : 0]; }

        private async Task RefreshSummaryTrackAsync()
        {
            if (_loadingSummaryTrack) return;
            string call = _mapR.SelectedCall;
            if (call.Length == 0) { _summaryTrackDue = DateTime.MaxValue; return; }

            int selection = _summaryTrackSelection; string db = DbPath();
            var since = NowForTracks() - TimeSpan.FromDays(TrackHorizonDays);      // el recorrido NO depende del periodo de los marcadores: se carga todo lo disponible y el tramo se elige en la ficha
            var samples = new List<TrackSample>(); var station = _book.Get(call);
            if (station != null)
                foreach (var packet in station.Recent)
                {
                    if (!packet.HasValidPos || packet.Utc < since) continue;
                    var sample = StationTrack.FromPacket(packet.Utc, packet.Dest, packet.Info, "live"); if (sample != null) samples.Add(sample with { Medium = packet.Origin ?? "" });
                }

            // El log CSV de Dire Wolf se une SIEMPRE al historial (RF decodificado por Dire Wolf que la base no tiene), salvo con el filtro APRS-IS.
            string log = _logDirOverride ?? DwLogDir(); var filter = _card.Filter; var own = _ownPt;
            Func<string, (double Lat, double Lon)?> known = c => own.HasValue && string.Equals(c, own.Value.Call, StringComparison.OrdinalIgnoreCase) ? (own.Value.Lat, own.Value.Lon) : ((double, double)?)null;
            _loadingSummaryTrack = true; _summaryTrackDue = DateTime.UtcNow.AddSeconds(20);
            try
            {
                HistoryReader.TrackResult res = null;
                var track = await Task.Run(() =>
                {
                    res = HistoryReader.Track(db, log, call, since, null, filter, known);
                    var readings = res?.Samples ?? new List<TrackSample>();
                    // La base ya combina las copias de la misma transmision. La memoria solo cubre el lote todavia sin guardar.
                    var savedThrough = readings.Count == 0 ? DateTime.MinValue : readings[readings.Count - 1].Utc;
                    foreach (var m in samples.Where(x => x.Utc > savedThrough))
                    {
                        if (StationTrack.Overlaps(readings, m)) continue;          // el mismo paquete ya leido de la base (la hora de memoria y la de SQLite difieren en fracciones de milisegundo)
                        string o = m.Medium ?? ""; if (filter == TrackFilter.Rf && !o.Contains("RF")) continue; if (filter == TrackFilter.Is && !o.Contains("IS")) continue;
                        readings.Add(filter == TrackFilter.Rf ? m with { Medium = "RF" } : filter == TrackFilter.Is ? m with { Medium = "IS" } : m);
                    }
                    return readings.OrderBy(r => r.Utc).ToList();
                });
                if (res != null && res.Truncated) SetVwMsg("El recorrido llegó al tope de lectura (" + HistoryReader.MaxSummaryRows.ToString("N0", CultureInfo.CurrentCulture) + " recepciones): faltan las más antiguas.");
                if (IsDisposed || selection != _summaryTrackSelection || DbPath() != db || _savedOpen != 0) return;
                bool changed = track.Count != _trkAll.Count || (track.Count > 0 && (track[0] != _trkAll[0] || track[track.Count - 1] != _trkAll[_trkAll.Count - 1])); _trkAll = track; _card.SetTrack(track); ApplyTrackToViews(); _card.UpdateStation(InfoFor(call), _savedCount);
                if (_sum3d) { if (changed || _v3dR == null || _v3dR.LoadCount == 0 || _v3dR.LastCall != call) Load3DSummary(); } else if (_want3d && _trkAll.Count > 0) OpenSegmentIn3D();      // el 3D se recarga solo si el recorrido cambio (la actualizacion periodica no reinicia la reproduccion)
            }
            finally { _loadingSummaryTrack = false; }
        }

        /// <summary>El mapa 2D dibuja el recorrido completo y resalta el tramo elegido en la ficha. Dos posiciones distintas son el minimo para trazar movimiento.</summary>
        private void ApplyTrackToViews()
        {
            string call = _savedOpen != 0 ? _card.Header : _mapR.SelectedCall; int n = _trkAll.Count;
            _mapR.SetTrack(n >= 2 ? _trkAll.Select(x => (x.Lat, x.Lon)).ToList() : null, TrackLabel(call)); _mapR.SetTrackTimes(n >= 2 ? _trkAll.Select(x => x.Utc).ToList() : null);
            if (_savedOpen == 0) _mapR.SetTrackSegment(_card.SegFrom, _card.SegTo);
        }

        private string TrackLabel(string call)
        {
            int n = _trkAll.Count; if (_savedOpen != 0) { string nm = SavedList().FirstOrDefault(x => x.Id == _savedOpen)?.Note ?? ""; return "Guardado · " + (nm.Length > 0 ? nm + " (" + call + ")" : call) + " · " + n + " posiciones"; }
            bool partial = _card.SegCount > 0 && _card.SegCount < n;
            string f = _card.Filter == TrackFilter.All ? "" : " · " + FilterText(_card.Filter).ToLowerInvariant();
            return call + (partial ? " · tramo " + (_card.SegFrom + 1) + "–" + (_card.SegTo + 1) + " de " + n + " posiciones" : " · recorrido · " + n + " posiciones") + f;
        }

        private void ApplySegment()
        {
            if (_savedOpen != 0) return; _mapR.SetTrackLabel(TrackLabel(_mapR.SelectedCall)); _mapR.SetTrackSegment(_card.SegFrom, _card.SegTo); if (_sum3d) Load3DSummary();
        }

        /// <summary>Las posiciones del tramo elegido: lo que se dibuja resaltado en 2D, lo que recibe el visor 3D y lo que se guarda.</summary>
        internal List<TrackSample> SegmentSamples()
        {
            if (_savedOpen != 0) return new List<TrackSample>(_trkAll);
            int a = _card.SegFrom, b = _card.SegTo; if (_trkAll.Count == 0 || a < 0 || b < a || b >= _trkAll.Count) return new List<TrackSample>();
            return _trkAll.GetRange(a, b - a + 1);
        }

        private void SummaryCardTick()
        {
            if (!_prefsApplied && _set != null) { _prefsApplied = true; _mapR.LayerSaved = _set.MapShowSaved; }
            string path; try { path = SavedTrackStore.PathFor(DbPath()); } catch (Exception) { path = ""; }
            if (path != _pinsPath) RefreshSavedPins();
            var now = DateTime.UtcNow;
            if (_card.Mode == CardMode.Station) { _card.Tick(); if (now - _cardInfoAt > TimeSpan.FromSeconds(2)) { _cardInfoAt = now; _card.UpdateStation(InfoFor(_mapR.SelectedCall), _savedCount); } }
        }

        // ------------------------------------------------------------------ visor 3D: el mismo tramo
        private void EnsureV3dR()
        {
            if (_v3dR != null) return;
            _v3dR = new Viewer3DControl(Path.Combine(Paths().Root, "webview2")) { Dock = DockStyle.Fill, Visible = false, WeatherDir = MeteoDir() };
            _v3dR.MessageFromPage += OnViewerMessage;
            _pMapR.Controls.Add(_v3dR);
        }

        internal Viewer3DControl SummaryViewer { get { return _v3dR; } }
        internal bool SummaryIn3D { get { return _sum3d; } }

        private void OpenSegmentIn3D()
        {
            EnsureV3dR(); _sum3d = true; _want3d = false; _mapR.Visible = false; _v3dR.Visible = true; _v3dBar.Visible = false; _v3dR.BringToFront(); var t = _v3dR.StartAsync(); Load3DSummary(); LayoutPanels(); PlaceMapOverlays(); UpdateTabs();
        }

        /// <summary>Simbolo APRS (tabla + codigo) de la estacion segun lo ya recibido; vacio si no se conoce (el visor usa entonces un marcador neutro).</summary>
        private string SymbolOf(string call) { try { var st = _book.Get(call); if (st != null && st.Symbol.Length == 2) return st.Symbol; return AprsStation.Runtime.HistoryReader.SymbolOf(DbPath(), call); } catch (Exception) { return ""; } }

        private void Load3DSummary()
        {
            if (_v3dR == null) return; var seg = SegmentSamples(); string call = _savedOpen != 0 ? _card.Header : _mapR.SelectedCall;
            bool saved = _savedOpen != 0; var own = _ownPt; string ft = FilterText(_card.Filter).ToLowerInvariant();
            string note = saved ? (SavedList().FirstOrDefault(t => t.Id == _savedOpen)?.Note ?? "") : ""; string title = note.Length > 0 ? note : call;
            string seg3 = saved ? "recorrido guardado (no cambia con nuevas recepciones)" : _card.SegCount > 0 && _card.SegCount < _trkAll.Count ? "tramo " + (_card.SegFrom + 1) + "–" + (_card.SegTo + 1) + " de " + _trkAll.Count + " observaciones" : "recorrido completo disponible (lectura de los últimos " + TrackHorizonDays + " días, log de Dire Wolf incluido)";
            _v3dR.Context = new Viewer3DControl.Meta(title ?? "", saved ? "saved" : "live", saved ? _savedOpen : 0, saved ? "saved:" + _savedOpen : "live:" + call, seg3, saved ? "Todos" : FilterText(_card.Filter), ft, SymbolOf(call));
            _v3dR.Terrain = _set.Viewer3DTerrain != false; _v3dR.Base = _set.Viewer3DBase ?? "sat"; _v3dR.Own = _ownTestOverride ?? (own.HasValue ? new Viewer3DControl.OwnStation(own.Value.Call, own.Value.Lat, own.Value.Lon) : null); _v3dR.Tracks = ViewerTracks(call, saved);
            _v3dR.Load(seg.Count == 0 ? "" : call, seg, Viewer3DControl.Token(ViewerDataDir(), IonSecrets()), "", "auto", _set.Viewer3DDelayS);
            _v3dBarText.Text = "Visor 3D · " + call + " · " + seg.Count + (seg.Count == 1 ? " observación" : " observaciones") + (saved ? " del recorrido guardado" : " del tramo elegido · " + ft);
            if (_pendingLocateMs != 0) { _v3dR.SelectObservation(_pendingLocateMs); _pendingLocateMs = 0; }
        }

        private List<SavedTrack> SavedList() { var st = SavedDb(); return st == null ? new List<SavedTrack>() : SafeList(st); }

        /// <summary>Lista de recorridos que el visor ofrece: la estacion seleccionada en el mapa (recorrido en vivo, sin guardar) y todos los guardados.</summary>
        private List<Viewer3DControl.TrackItem> ViewerTracks(string call, bool saved)
        {
            var l = new List<Viewer3DControl.TrackItem>(); string sel = _mapR.SelectedCall;
            if (!string.IsNullOrEmpty(sel) && !IsOwnCall(sel)) l.Add(new Viewer3DControl.TrackItem("live:" + sel, "live", 0, sel, sel + " · estación seleccionada", (saved ? "" : _trkAll.Count + " observaciones · ") + "recorrido recibido, aún no guardado (se reconstruye con la base local, el log de Dire Wolf y lo importado)"));
            foreach (var t in SavedList()) l.Add(new Viewer3DControl.TrackItem("saved:" + t.Id, "saved", t.Id, t.Call, (t.Note.Length > 0 ? t.Note : t.Call) + " · " + t.Call, t.Points + " observaciones · " + t.StartUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) + "–" + t.EndUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) + " · RF " + t.RfPoints + " · APRS-IS " + t.IsPoints + " · ambas " + t.BothPoints));
            return l;
        }

        /// <summary>Mensajes del visor 3D hacia la aplicacion: cambiar de recorrido, volver al mapa, abrir el Registro, pantalla completa y el retraso en vivo.</summary>
        private void OnViewerMessage(string type, System.Text.Json.JsonElement e)
        {
            if (type == "base" && e.TryGetProperty("base", out var bs) && bs.GetString() is string bsv && (bsv == "sat" || bsv == "satlabels" || bsv == "osm" || bsv == "dark") && bsv != (_set.Viewer3DBase ?? "sat")) { _set.Viewer3DBase = bsv; try { _set.Save(UiFile()); } catch (Exception) { } }
            if (type == "delay" && e.TryGetProperty("seconds", out var sec) && sec.TryGetInt32(out int dly) && dly >= 5 && dly <= 300 && dly != _set.Viewer3DDelayS) { _set.Viewer3DDelayS = dly; try { _set.Save(UiFile()); } catch (Exception) { } }
            else if (type == "open-track") { string kind = e.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : ""; if (kind == "saved" && e.TryGetProperty("id", out var id) && id.TryGetInt64(out long sid)) OpenSaved(sid); else if (kind == "live" && e.TryGetProperty("call", out var c)) { _savedOpen = 0; _mapR.SelectSaved(-1); SelectSummaryTrack(c.GetString() ?? "", true); } }
            else if (type == "back-to-map") SetSpace(Space.Map);
            else if (type == "meteo-need") OnMeteoNeed(_v3dR, e);
            else if (type == "meteo-stop") CancelMeteo();
            else if (type == "meteo-bad") OnMeteoBad(e);
            else if (type == "fullscreen") ToggleFullscreen();
            else if (type == "locate-registry" && e.TryGetProperty("t", out var tt) && tt.TryGetInt64(out long ms)) LocateInRegistry(e.TryGetProperty("call", out var cc) ? cc.GetString() ?? "" : "", ms);
        }

        /// <summary>Registro → Visor 3D: abre el recorrido de la estacion en 3D y ubica la observacion (si el recorrido la contiene).</summary>
        internal void LocateIn3D(string call, long timeMs)
        {
            if (string.IsNullOrEmpty(call)) return; _pendingLocateMs = timeMs; SetSpace(Space.View3D);
            if (!string.Equals(_mapR.SelectedCall, call, StringComparison.OrdinalIgnoreCase) || _savedOpen != 0) { _savedOpen = 0; _mapR.SelectSaved(-1); SelectSummaryTrack(call, true); }
            else if (_v3dR != null) { _v3dR.SelectObservation(timeMs); _pendingLocateMs = 0; }      // ya esta ese recorrido en el visor: solo se ubica la observacion
        }
        private long _pendingLocateMs; private Viewer3DControl.OwnStation _ownTestOverride;

        /// <summary>Visor 3D → Registro: abre el Registro con el indicativo de la observacion.</summary>
        private void LocateInRegistry(string call, long timeMs)
        {
            SetSpace(Space.Log); try { _reg.FocusStation(call, timeMs); } catch (Exception) { }
        }

        private void Close3DSummary() { if (!_sum3d) return; CancelMeteo(); _sum3d = false; _want3d = false; if (_v3dR != null) _v3dR.Visible = false; _v3dBar.Visible = false; _mapR.Visible = true; LayoutPanels(); PlaceMapOverlays(); UpdateTabs(); }
        internal void CloseSummary3D() { Close3DSummary(); }

        // ------------------------------------------------------------------ evidencia de aprs.fi
        private void ImportAprsFi()
        {
            string call = _mapR.SelectedCall; if (call.Length == 0 || _savedOpen != 0) return;
            using (var dlg = new OpenFileDialog { Title = "Registro de aprs.fi de " + call, Filter = "Texto de aprs.fi (*.txt;*.log)|*.txt;*.log|Todos los archivos|*.*", CheckFileExists = true })
            { if (dlg.ShowDialog(this) != DialogResult.OK) return; ImportAprsFiFile(dlg.FileName, call); }
        }

        /// <summary>Lee un texto de aprs.fi, muestra que se va a incorporar y, con confirmacion, lo guarda en guardados.db (no en station.db). Devuelve lo agregado (-1 si se cancelo o fallo).</summary>
        internal int ImportAprsFiFile(string path, string call)
        {
            try
            {
                var rows = AprsFiLog.Parse(File.ReadAllLines(path, System.Text.Encoding.UTF8), out int skipped); var mine = rows.Where(r => string.Equals(r.Source, call, StringComparison.OrdinalIgnoreCase)).ToList();
                if (mine.Count == 0) { MessageBox.Show(this, "El archivo no tiene registros de " + call + " con el formato de aprs.fi (" + rows.Count + " líneas válidas de otras estaciones, " + skipped + " omitidas).", "Importar aprs.fi", MessageBoxButtons.OK, MessageBoxIcon.Information); return -1; }
                var igs = mine.Select(r => HistoryReader.IgateOf(r.Path)).Where(x => x.Length > 0).GroupBy(x => x).OrderByDescending(g => g.Count()).Take(5).Select(g => g.Key + " " + g.Count());
                string from = DateTimeOffset.FromUnixTimeMilliseconds(mine.Min(r => r.AtMs)).ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture), to = DateTimeOffset.FromUnixTimeMilliseconds(mine.Max(r => r.AtMs)).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                string msg = mine.Count + " registros de " + call + " (" + from + " → " + to + " local) documentados por aprs.fi. iGates de entrada: " + string.Join(", ", igs) + ". Se guardan en guardados.db marcados como aprs.fi, sin mezclarlos con lo que recibió esta estación y sin tocar station.db. No prueban que esta estación los recibiera.";
                if (!SelfTestNoConfirm && MessageBox.Show(this, msg, "Importar evidencia de aprs.fi", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return -1;
                var st = SavedDb(); if (st == null) return -1; var r2 = st.ImportExternal(rows, path, DateTime.UtcNow);
                SetVwMsg("aprs.fi: " + r2.Added + " registros agregados" + (r2.Existing > 0 ? ", " + r2.Existing + " ya estaban" : "") + ". Recorrido actualizado."); ReloadSummaryTrack(); return r2.Added;
            }
            catch (Exception ex) { SetVwMsg("No se pudo importar: " + ex.Message); AddAlert("warn", "No se pudo importar el registro de aprs.fi: " + ex.Message); return -1; }
        }

        // ------------------------------------------------------------------ Guardar sin vencimiento y Guardados
        private SavedTrackStore _savedStore; private string _savedStorePath = "", _pinsPath = "<sin cargar>"; private int _savedCount; private bool _savedWarned;
        internal bool SelfTestNoConfirm; internal long LastSavedId;

        private SavedTrackStore SavedDb()
        {
            try
            {
                string path = SavedTrackStore.PathFor(DbPath()); if (_savedStore != null && _savedStorePath == path) return _savedStore;
                try { _savedStore?.Dispose(); } catch (Exception) { } _savedStore = new SavedTrackStore(path); _savedStorePath = path; return _savedStore;
            }
            catch (Exception ex) { _savedStore = null; if (!_savedWarned) { _savedWarned = true; AddAlert("warn", "Recorridos guardados no disponibles: " + ex.Message); } return null; }
        }

        internal void RefreshSavedPins()
        {
            string path; try { path = SavedTrackStore.PathFor(DbPath()); } catch (Exception) { path = ""; } _pinsPath = path;
            var st = SavedDb(); var list = st == null ? new List<SavedTrack>() : SafeList(st); _savedCount = list.Count;
            _mapR.SetSaved(list.Select(t => new MapView.SavedPin { Id = t.Id, Call = t.Call, Name = t.Note, Lat = t.Lat, Lon = t.Lon, Info = t.Points + " posiciones" }));
            _savedBtn.Text = "Guardados (" + list.Count + ")"; UpdateSavedUi();
            if (_card.Mode == CardMode.Station) _card.UpdateStation(InfoFor(_mapR.SelectedCall), _savedCount);
        }

        private List<SavedTrack> SafeList(SavedTrackStore st) { try { return st.List(); } catch (Exception ex) { AddAlert("warn", "No se pudo leer Guardados: " + ex.Message); return new List<SavedTrack>(); } }

        internal bool SaveSegment_()
        {
            var seg = SegmentSamples(); string call = _mapR.SelectedCall; if (seg.Count < 2 || call.Length == 0 || _savedOpen != 0) return false;
            var st = SavedDb(); if (st == null) { SetVwMsg("No se pudo abrir la base de recorridos guardados."); return false; }
            try
            {
                long id = st.Save(call, seg, _card.SaveName, DateTime.UtcNow, out bool existed); LastSavedId = id; RefreshSavedPins(); _card.FlashSaved(existed);
                SetVwMsg(existed ? call + ": ese tramo ya estaba guardado." : "Guardado sin vencimiento: " + call + " · " + seg.Count + " posiciones. Está en Guardados y en el mapa.");
                return true;
            }
            catch (Exception ex) { SetVwMsg("No se pudo guardar: " + ex.Message); AddAlert("warn", "No se pudo guardar el recorrido: " + ex.Message); return false; }
        }
        private void SaveSegment() { SaveSegment_(); }

        private void OpenSaved(long id)
        {
            var st = SavedDb(); if (st == null) return; SavedTrack t; List<TrackSample> pts;
            try { t = st.Get(id); if (t == null) { RefreshSavedPins(); return; } var hints = RefreshSavedReceivers(st, id); pts = st.Points(id); _card.ReceiverHints = hints; } catch (Exception ex) { AddAlert("warn", "No se pudo abrir el guardado: " + ex.Message); return; }
            _summaryTrackSelection++; _summaryTrackDue = DateTime.MaxValue; _mapR.SetSelected(""); _savedOpen = id; _trkAll = pts; _mapR.SelectSaved(id);
            _card.ShowSaved(t, pts); ApplyTrackToViews(); _mapR.SetTrackSegment(-1, -1); _mapR.FitTrack(); LayoutPanels(); if (_sum3d) Load3DSummary(); else if (_want3d) OpenSegmentIn3D();
        }

        /// <summary>Al abrir un guardado: completa, SOLO con lo que el historial local o el monitor ya tengan, la posicion de los receptores que el guardado no conserva, y la guarda con su fecha y calidad (referencia anterior/posterior si no es de
        /// ese momento). Los puntos guardados no se modifican. Devuelve las pistas para los que siguen sin posicion. Sin base o con error no cambia nada.</summary>
        private Dictionary<string, string> RefreshSavedReceivers(SavedTrackStore st, long id)
        {
            var hints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var own = _ownPt; Func<string, (double Lat, double Lon)?> known = c => own.HasValue && string.Equals(c, own.Value.Call, StringComparison.OrdinalIgnoreCase) ? (own.Value.Lat, own.Value.Lon) : ((double, double)?)null;
                using var rr = AprsStation.Runtime.ReceiverResolver.Open(DbPath(), known); if (rr == null) return hints;
                int n = st.RefreshReceivers(id, rr.Resolve, DateTime.UtcNow);
                if (n > 0) AddAlert("info", "Guardado: se conservó la posición de " + n + (n == 1 ? " receptor" : " receptores") + " con su fecha y procedencia.");
                foreach (var r in AprsStation.Core.Position.ReceiverSummary.Of(st.Points(id))) if (!r.HasFix) { var h = rr.SiblingCalls(r.Call); if (h.Length > 0) hints[r.Call] = h; }
            }
            catch (Exception) { }
            return hints;
        }

        internal void OpenSavedById(long id) { OpenSaved(id); }

        private void ShowSavedList()
        {
            ResetIsolate(); var st = SavedDb(); var list = st == null ? new List<SavedTrack>() : SafeList(st); _card.ShowList(list, _savedOpen, _set.MapShowSaved); LayoutPanels();
        }

        private void ToggleSavedLayer()
        {
            _set.MapShowSaved = !_set.MapShowSaved; _mapR.LayerSaved = _set.MapShowSaved; try { _set.Save(UiFile()); } catch (Exception) { } if (_card.Mode == CardMode.List) ShowSavedList();
        }

        /// <summary>Aisla el recorrido abierto de la actividad actual del mapa (estaciones, enlaces, otros guardados) o vuelve a mostrarlo todo. No se conserva al cerrar la ficha.</summary>
        private void ToggleIsolate() { _mapR.Isolate = !_mapR.Isolate; _card.IsolateOn = _mapR.Isolate; _mapR.Invalidate(); }
        private void ResetIsolate() { _mapR.Isolate = false; _card.IsolateOn = false; }
        internal bool IsolateForTest { get { return _mapR.Isolate; } }
        private void CardBack() { if (_card.Mode == CardMode.Saved) ShowSavedList(); else CloseCard(); }

        private void CloseCard()
        {
            ResetIsolate(); Close3DSummary(); _savedOpen = 0; _mapR.SelectSaved(-1); _summaryTrackSelection++; _summaryTrackDue = DateTime.MaxValue; _mapR.SetSelected(""); _mapR.SetTrack(null, ""); _trkAll = new List<TrackSample>(); _card.ShowNone(); LayoutPanels();
        }

        private void DeleteOpenSaved()
        {
            if (_savedOpen == 0) return; var st = SavedDb(); if (st == null) return; var t = st.Get(_savedOpen); if (t == null) return;
            if (!SelfTestNoConfirm && !Ui.Confirm(this, "Eliminar guardado", "Se eliminará el recorrido guardado de " + t.Call + " (" + t.Points + " posiciones). No se puede deshacer.", "Eliminar")) return;
            try { st.Delete(_savedOpen); } catch (Exception ex) { AddAlert("warn", "No se pudo eliminar el guardado: " + ex.Message); return; }
            Close3DSummary(); _savedOpen = 0; _mapR.SelectSaved(-1); _mapR.SetTrack(null, ""); _trkAll = new List<TrackSample>(); RefreshSavedPins(); ShowSavedList();
        }

        // ------------------------------------------------------------------ acceso para las autopruebas
        internal SummaryCard Card { get { return _card; } }
        internal MapView SummaryMap { get { return _mapR; } }
        internal void SelectForTest(string call) { _mapR.SetSelected(call); SelectSummaryTrack(call); _card.TrackOpen = true; }
        internal bool ReloadTrackNow() { try { _loadingSummaryTrack = false; var t = RefreshSummaryTrackAsync(); return Pump(() => t.IsCompleted, 15000) && !t.IsFaulted; } catch (Exception) { return false; } }
        internal IReadOnlyList<TrackSample> TrackAll { get { return _trkAll; } }
        internal long SavedOpenId { get { return _savedOpen; } }
        internal int SavedCountNow { get { return _savedCount; } }
        internal void CloseCardForTest() { CloseCard(); }
        internal void OpenSegmentIn3DForTest() { OpenSegmentIn3D(); }
        internal string SavedButtonText { get { return _savedBtn.Text; } }
        internal void ClickSavedButton() { ShowSavedList(); }
        internal void DeleteSavedForTest() { DeleteOpenSaved(); }
        internal Panel TopBar { get { return _top; } }
        internal PanelBox ActivityPanel { get { return _pActR; } }
        internal PanelBox MapPanel { get { return _pMapR; } }
        internal PanelBox CardPanel { get { return _pCard; } }
        internal Control[] TopControls { get { return new Control[] { _bStart, _bStop, _profiles, _bNew, _bEdit, _bRadio, _bFolder, _call, _badge }; } }
        internal Control SearchBox { get { return _vwText; } }
        internal Control PeriodChoice { get { return _vwSel; } }
        internal Control[] LayerButtons { get { return _mapBtn.Concat<Control>(_rxBtn).Concat(_txBtn).ToArray(); } }
        internal Control ActivityToggle { get { return _actToggle; } }
        internal Control SavedButton { get { return _savedBtn; } }
        internal ActivityView RecentActivity { get { return _actR; } }
        internal void SetPageForTest(int page) { SetPage(page); }
        internal bool CardOverlapsNothing { get { return !_pCard.Visible || !_pCard.Bounds.IntersectsWith(_pMapR.Bounds); } }
        internal void ShotForTest(string name) { ShotTo(name); }
    }
}
