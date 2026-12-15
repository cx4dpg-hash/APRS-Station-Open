using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace AprsStation.App
{
    /// <summary>Motor cartografico del mapa principal con CesiumJS en modo SCENE2D (viewer3d\map2d.html), el MISMO motor, token y capas del Visor 3D. MapView sigue siendo la fachada: conserva el estado (estaciones, flujos RF,
    /// recorrido, guardados, seleccion, capas) y su API; con <see cref="UseCesiumEngine"/> el dibujo lo hace la pagina y los eventos (clic, vista, historial) vuelven por mensajes. Sin WebView2, o con la variable
    /// <c>APRSSTATION_MAP_NATIVE=1</c>, se usa el dibujo nativo anterior (GDI+) con la misma API.</summary>
    internal sealed partial class MapView
    {
        /// <summary>Carpeta de datos de WebView2 (la misma del Visor 3D).</summary>
        internal static string CesiumUserData = "";
        /// <summary>true = el dibujo lo hace Cesium (SCENE2D). Lo fija la aplicacion antes de que el control tenga manejador.</summary>
        public bool UseCesiumEngine;
        /// <summary>Configuracion cartografica compartida con el Visor 3D (Configuracion › Cartografia): token de Cesium Ion («» = sin credenciales) y capa base (sat, satlabels, osm, dark).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public string CesiumToken { get { return _czToken; } set { if (_czToken == value) return; _czToken = value ?? ""; CzPush(); } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public string CesiumBase { get { return _czBase; } set { value = string.IsNullOrEmpty(value) ? "sat" : value; if (_czBase == value) return; _czBase = value; CzPush(); } }
        private string _czToken = "", _czBase = "sat";
        private Viewer3DControl _cz; private bool _czReady, _czStarted; private double _czZ = 3; private (double N, double W, double S, double E)? _czBounds;
        internal Viewer3DControl CesiumHost { get { return _cz; } }
        internal bool CzActive { get { return UseCesiumEngine && _cz != null; } }
        public bool CesiumReady { get { return _czReady; } }

        private static readonly JsonSerializerOptions CzJson = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); CzWaitForHost(); }

        // El WebView2 NO se crea mientras la ventana principal se esta armando: al mostrarse, Windows recrea los controles (p. ej. al fijar la barra de tareas en el arranque minimizado) y crear o desechar el
        // componente en medio de esa recreacion interrumpe la creacion (E_ABORT) o rompe el arranque. Se inicia cuando la aplicacion avisa que la ventana esta lista y el mapa se ve.
        private bool _hostReady; private System.Windows.Forms.Timer _czWait;
        /// <summary>La aplicacion lo llama cuando la ventana principal ya termino de mostrarse (u ocultarse a la bandeja).</summary>
        public void HostReady() { _hostReady = true; CzWaitForHost(); }
        private bool CzHostShown() { var f = FindForm(); return _hostReady && IsHandleCreated && Visible && f != null && f.Visible && f.Opacity > 0 && f.WindowState != FormWindowState.Minimized; }
        private void CzWaitForHost()
        {
            if (!UseCesiumEngine || _czStarted || _czWait != null) return;
            _czWait = new System.Windows.Forms.Timer { Interval = 250 };
            _czWait.Tick += (s, e) => { if (IsDisposed || _czStarted) { _czWait.Dispose(); _czWait = null; return; } if (!CzHostShown()) return; _czWait.Dispose(); _czWait = null; CzStart(); };
            _czWait.Start();
        }

        private void CzStart()
        {
            if (!UseCesiumEngine || _czStarted || string.IsNullOrEmpty(CesiumUserData) || !Viewer3DControl.RuntimeAvailable()) return; _czStarted = true;
            _cz = new Viewer3DControl(CesiumUserData, "map2d.html") { Dock = DockStyle.Fill }; _cz.MessageFromPage += CzMessage; _cz.Failed += CzFailed; Controls.Add(_cz); _cz.BringToFront(); var t = _cz.StartAsync(); _czTimer.Tick += (s, e) => CzTick(); _czTimer.Start();
        }

        /// <summary>El motor Cesium fallo de forma definitiva: el mapa no queda en blanco, vuelve al dibujo nativo con la misma API y avisa a la aplicacion.</summary>
        public event Action<string> EngineFailed;
        private void CzFailed()
        {
            if (_cz == null || !IsHandleCreated) return; var failed = _cz; string why = failed.LastError;
            BeginInvoke((Action)(() => { _czTimer.Stop(); _cz = null; _czReady = false; UseCesiumEngine = false; try { Controls.Remove(failed); failed.Dispose(); } catch (Exception) { } Invalidate(); EngineFailed?.Invoke(why); }));
        }

        // La aplicacion cambia el estado del mapa con sus metodos de siempre (SetData, SetFlows, SetTrack…): un temporizador compara referencias y banderas y envia SOLO lo que cambio.
        private readonly System.Windows.Forms.Timer _czTimer = new System.Windows.Forms.Timer { Interval = 120 };
        private object _kPts, _kFlows, _kTrack, _kSaved, _kPeriod; private string _kSel, _kNote, _kFlags, _kTrackSig; private int _kFlowN = -1, _kHalo = -1;
        private void CzTick()
        {
            if (!CzActive || !_czReady) return;
            string flags = string.Join("|", LayerRx, LayerPrior, LayerTx, LayerSaved, ShowLegend, HideButtons, _dark, _czBase, _czToken.Length, _home.HasValue ? _home.Value.Lat.ToString("R", CultureInfo.InvariantCulture) + "," + _home.Value.Lon.ToString("R", CultureInfo.InvariantCulture) : "", _homeLabel);
            if (!ReferenceEquals(_pts, _kPts) || _sel != _kSel || _note != _kNote || flags != _kFlags) { _kPts = _pts; _kSel = _sel; _kNote = _note; _kFlags = flags; CzPush(); }
            if (!ReferenceEquals(_flows, _kFlows) || _flows.Count != _kFlowN || _halos.Count != _kHalo) { _kFlows = _flows; _kFlowN = _flows.Count; _kHalo = _halos.Count; CzPushFlows(); }
            string ts = _trackLabel + "|" + _segFrom + "|" + _segTo + "|" + _track.Count; if (!ReferenceEquals(_track, _kTrack) || ts != _kTrackSig) { _kTrack = _track; _kTrackSig = ts; CzPushTrack(false); }
            if (!ReferenceEquals(_period, _kPeriod)) { _kPeriod = _period; CzPushPeriod(); }
            if (!ReferenceEquals(_saved, _kSaved) || _savedSel != _kSavedSel) { _kSaved = _saved; _kSavedSel = _savedSel; CzPushSaved(); }
        }
        private long _kSavedSel = -2;
        private string _lastState, _lastFlows;
        /// <summary>Estados enviados a la pagina (autopruebas).</summary>
        internal int StateSends { get; private set; }

        private void CzMessage(string type, JsonElement m)
        {
            try
            {
                switch (type)
                {
                    case "ready": _czReady = true; _lastState = _lastFlows = null; _kPts = _kFlows = _kTrack = _kSaved = _kPeriod = null; _lastPeriod = null; _kFlowN = -1; _kHalo = -1; _kSavedSel = -2; _kFlags = null; CzTick(); break;
                    case "view":
                        {
                            double la = m.GetProperty("lat").GetDouble(), lo = m.GetProperty("lon").GetDouble(), z = m.GetProperty("z").GetDouble(); _cLat = la; _cLon = lo; _czZ = z; _z = Math.Max(MinZ, Math.Min(MaxZ, (int)Math.Round(z))); _fitted = true; _userMoved = true;
                            _czBounds = (m.GetProperty("north").GetDouble(), m.GetProperty("west").GetDouble(), m.GetProperty("south").GetDouble(), m.GetProperty("east").GetDouble()); try { ViewChanged?.Invoke(); } catch (Exception) { }
                            break;
                        }
                    case "point": { string call = m.GetProperty("call").GetString() ?? ""; SetSelected(call); if (PointClicked != null) { try { PointClicked(call); } catch (Exception) { } } break; }
                    case "background": BackgroundClicked?.Invoke(); break;
                    case "saved": { long id = m.GetProperty("id").GetInt64(); _savedSel = id; if (SavedClicked != null) { try { SavedClicked(id); } catch (Exception) { } } CzPushSaved(); break; }
                    case "history": HistoryRequested?.Invoke(m.GetProperty("call").GetString() ?? ""); break;
                }
            }
            catch (Exception) { }
        }

        private static long EpochMs(DateTime d) { return new DateTimeOffset(DateTime.SpecifyKind(d, d.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : d.Kind)).ToUnixTimeMilliseconds(); }

        /// <summary>Envia el estado completo (estaciones, seleccion, capas, vista inicial, cartografia). Barato: la pagina redibuja solo lo que cambio.</summary>
        internal void CzPush(bool fit = false)
        {
            if (!CzActive || !_czReady) return;
            var pts = _pts.Select(p => new { call = p.Call, lat = p.Lat, lon = p.Lon, symbol = p.Symbol ?? "", info = string.Join("\n", (TipLines(p.Call) ?? new string[0]).Skip(1).Take(6)), own = p.Own, emph = p.Emph, origin = p.Origin ?? "" }).ToList();
            var msg = new Dictionary<string, object>
            {
                ["type"] = "state", ["pts"] = pts, ["sel"] = _sel, ["note"] = _note, ["layers"] = new { rx = LayerRx, prior = LayerPrior, tx = LayerTx, saved = LayerSaved }, ["legend"] = ShowLegend, ["hideButtons"] = HideButtons,
                ["home"] = _home.HasValue ? (object)new { lat = _home.Value.Lat, lon = _home.Value.Lon } : null, ["homeLabel"] = _homeLabel, ["dark"] = _dark, ["base"] = _czBase, ["token"] = _czToken,
            };
            if (!string.IsNullOrEmpty(_cz.Imagery) && _czToken.Length == 0) msg["imagery"] = _cz.Imagery;
            if (fit) msg["fit"] = false;
            string json = JsonSerializer.Serialize(msg, CzJson); if (json == _lastState) return; _lastState = json; StateSends++;      // sin cambios no se envia: la pagina no tiene nada que redibujar
            _cz.Send(json);
        }

        internal void CzPushFlows()
        {
            if (!CzActive || !_czReady) return;
            var fl = _flows.Select(f => new { call = f.Call, tx = f.Tx, partial = f.Partial, prior = f.Prior, repeat = f.Repeat, cover = f.Cover, digi = f.ViaDigi, later = f.Later, igate = f.Igate, animate = f.Animate, start = EpochMs(f.Start), legs = f.Legs.Select(l => l.Select(q => new[] { q.Lat, q.Lon }).ToList()).ToList() }).ToList();
            string json = JsonSerializer.Serialize(new { type = "flows", flows = fl, halos = _halos.Select(h => new { lat = h.Lat, lon = h.Lon, t = EpochMs(h.Start), repeat = h.Repeat }).ToList() }, CzJson); if (json == _lastFlows) return; _lastFlows = json; _cz.Send(json);
        }

        internal void CzPushHalo(double lat, double lon) { if (CzActive && _czReady) _cz.Send(JsonSerializer.Serialize(new { type = "halo", lat, lon, t = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, CzJson)); }

        private List<PeriodLine> _period = new List<PeriodLine>(); private string _lastPeriod;
        /// <summary>Recorridos del periodo de las estaciones con marcador (solo el mapa Cesium).</summary>
        public void SetPeriodLines(List<PeriodLine> lines) { _period = lines ?? new List<PeriodLine>(); }
        public IReadOnlyList<PeriodLine> PeriodLines { get { return _period; } }
        internal void CzPushPeriod()
        {
            if (!CzActive || !_czReady) return;
            string json = JsonSerializer.Serialize(new { type = "period", lines = _period.Select(l => new { call = l.Call, segs = l.Segments.Select(s => s.Select(q => new[] { q.Lat, q.Lon }).ToList()).ToList() }).ToList() }, CzJson);
            if (json == _lastPeriod) return; _lastPeriod = json; _cz.Send(json);
        }

        internal void CzPushTrack(bool fit)
        {
            if (!CzActive || !_czReady) return;
            _cz.Send(JsonSerializer.Serialize(new { type = "track", pts = _track.Select(q => new[] { q.Lat, q.Lon }).ToList(), label = _trackLabel, segFrom = _segFrom, segTo = _segTo, fit }, CzJson));
        }

        internal void CzPushSaved()
        {
            if (!CzActive || !_czReady) return;
            _cz.Send(JsonSerializer.Serialize(new { type = "saved", pins = _saved.Select(p => new { id = p.Id, call = p.Call, lat = p.Lat, lon = p.Lon, info = p.Info }).ToList(), sel = _savedSel, layer = LayerSaved }, CzJson));
        }

        internal void CzView(object cmd) { if (CzActive && _czReady) _cz.Send(JsonSerializer.Serialize(cmd, CzJson)); }

        /// <summary>Captura PNG del mapa (Cesium) para las autopruebas y la evidencia.</summary>
        public System.Threading.Tasks.Task<bool> CesiumCaptureAsync(string path) { return _cz != null ? _cz.CaptureAsync(path) : System.Threading.Tasks.Task.FromResult(false); }
        /// <summary>Estado de la pagina del mapa (JSON de <c>map2dApi.state()</c>) para las autopruebas.</summary>
        public async System.Threading.Tasks.Task<JsonElement?> CesiumStateAsync()
        {
            if (_cz == null || !_czReady) return null; string r = await _cz.EvalAsync("(()=>{try{return JSON.stringify(window.map2dApi.state())}catch(e){return '{\"error\":\"'+e.message+'\"}'}})()"); if (r == null) return null;
            try { string inner = JsonSerializer.Deserialize<string>(r); using var d = JsonDocument.Parse(inner); return d.RootElement.Clone(); } catch (Exception) { return null; }
        }
        public async System.Threading.Tasks.Task<string> CesiumEvalAsync(string js) { return _cz == null ? null : await _cz.EvalAsync(js); }
    }
}
