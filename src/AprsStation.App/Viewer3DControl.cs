using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AprsStation.App
{
    /// <summary>Visor 3D integrado: aloja la pagina <c>viewer3d/index.html</c> (CesiumJS, escena, terreno, camara y reproduccion tomados de PICHON-IV-3D) en un WebView2 dentro de la ventana de APRS Station.
    /// La pagina se sirve desde la carpeta local de la aplicacion con un nombre de host virtual (sin servidor); las posiciones llegan por mensajes y no se envia ningun dato de la estacion fuera del equipo salvo
    /// las teselas/relieve que Cesium pide a Cesium Ion y OpenStreetMap (coordenadas de teselas, no el recorrido).</summary>
    internal sealed class Viewer3DControl : Panel
    {
        public const string HostName = "viewer3d.aprsstation.local";
        private WebView2 _wv = NewWebView();
        private static WebView2 NewWebView() { return new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(0x0F, 0x13, 0x18) }; }
        private readonly Label _msg = new Label { Dock = DockStyle.Fill, ForeColor = T.Muted, BackColor = T.Panel, Font = T.Ui, TextAlign = ContentAlignment.MiddleCenter };
        private readonly string _userData; private bool _ready, _starting, _failed, _initialized; private readonly Queue<string> _queue = new Queue<string>();
        private static readonly JsonSerializerOptions J = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
        public event Action<string, JsonElement> MessageFromPage;
        public string LastError { get; private set; } = "";
        public bool IsReady { get { return _ready; } }
        public int MessagesReceived { get; private set; } public int BlockedRequests { get; private set; }

        /// <summary>Teselas de la cache local (solo con aislamiento): se sirven desde «tiles.aprsstation.local» y el visor las usa en lugar de OpenStreetMap.</summary>
        public string Imagery { get; private set; } = "";
        /// <summary>Relieve 3D de Cesium Ion (Configuracion › Cartografia).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool Terrain { get; set; } = true;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public string Base { get; set; } = "sat";
        public const string TilesHost = "tiles.aprsstation.local";
        /// <summary>Carpeta de los mapas meteorologicos derivados (cache); la pagina los lee por «meteo.aprsstation.local». Vacio = sin meteorologia.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public string WeatherDir { get; set; } = "";
        public const string WeatherHost = "meteo.aprsstation.local";
        /// <summary>Entrega a la pagina los mapas obtenidos o el motivo por el que no hay meteorologia.</summary>
        public void SendWeather(IEnumerable<AprsStation.Core.Weather.WeatherResult> results)
        {
            var list = results.Select(r => new { t = new DateTimeOffset(DateTime.SpecifyKind(r.SlotUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds(), state = r.State == AprsStation.Core.Weather.WeatherState.Ready ? "ready" : r.State.ToString().ToLowerInvariant(), reason = r.Reason,
                url = r.Map == null ? null : "https://" + WeatherHost + "/" + Path.GetFileName(r.Map.File), latMin = r.Map?.Region.LatMin, lonMin = r.Map?.Region.LonMin, span = r.Map?.Region.Span, sat = r.Map?.Satellite, stats = r.Map?.Stats, cached = r.FromCache }).ToList();
            Send(JsonSerializer.Serialize(new { type = "meteo", results = list }, J));
        }
        /// <summary>Verificacion cartografica restringida (solo con aislamiento y <c>APRSSTATION_CARTO_TEST=1</c>): ademas de los hosts locales se admiten SOLO los servicios cartograficos de Cesium Ion y el proveedor de imagenes que Ion enlaza. Se registran los hosts permitidos y se cuenta lo bloqueado.</summary>
        public static readonly string[] CartoSuffixes = { ".cesium.com", ".virtualearth.net" };
        public readonly System.Collections.Generic.SortedSet<string> AllowedHosts = new System.Collections.Generic.SortedSet<string>(), BlockedHosts = new System.Collections.Generic.SortedSet<string>();

        private readonly string _page = "index.html";
        private System.Windows.Forms.Timer _watch; private bool _shown = true;
        /// <summary>El visor 3D dibuja de forma continua: con la ventana oculta en la bandeja o minimizada se detiene (la placa grafica queda libre) y al volver se reanuda.</summary>
        private void WatchShown()
        {
            if (_page != "index.html" || _watch != null) return;
            _watch = new System.Windows.Forms.Timer { Interval = 500 };
            _watch.Tick += (s, e) => { var f = FindForm(); bool shown = f != null && f.Visible && f.WindowState != FormWindowState.Minimized; if (shown != _shown) { _shown = shown; Post(shown ? "{\"type\":\"shown\",\"on\":true}" : "{\"type\":\"shown\",\"on\":false}"); } };
            _watch.Start();
        }
        public Viewer3DControl(string userDataFolder, string page = "index.html")
        {
            _page = page; _userData = userDataFolder; BackColor = T.Panel; _msg.Text = "Iniciando " + (page == "map2d.html" ? "el mapa" : "el visor 3D") + "…"; Controls.Add(_wv); Controls.Add(_msg); _msg.BringToFront(); _wv.Visible = false;
        }

        /// <summary>Carpeta de la pagina del visor junto al ejecutable.</summary>
        public static string AssetsDir { get { return Path.Combine(AppContext.BaseDirectory, "viewer3d"); } }

        /// <summary>Token de Cesium Ion (relieve y satelite): variable de entorno <c>APRS_CESIUM_ION_TOKEN</c> o archivo <c>cesium-ion.token</c> en la carpeta de datos. Nunca se guarda en el repositorio ni se muestra.</summary>
        public static string Token(string dataDir, DpapiSecretStore store = null)
        {
            try { string p = store?.Get(CesiumConfigForm.SecretName); if (!string.IsNullOrWhiteSpace(p)) return p.Trim(); } catch (Exception) { }      // 1.º el token protegido con DPAPI (Configuracion)
            string e = Environment.GetEnvironmentVariable("APRS_CESIUM_ION_TOKEN"); if (!string.IsNullOrWhiteSpace(e)) return e.Trim();
            try { string f = Path.Combine(dataDir, "cesium-ion.token"); if (File.Exists(f)) return File.ReadAllText(f).Trim(); } catch (Exception) { }
            return "";
        }

        public static bool RuntimeAvailable()
        {
            try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); } catch (Exception) { return false; }
        }

        /// <summary>Nombre de lo que aloja este control, para los mensajes (el mapa principal no es «el visor 3D»).</summary>
        public string Title { get { return _page == "map2d.html" ? "Mapa" : _page == "biblioteca.html" ? "Biblioteca de modelos" : "Visor 3D"; } }
        /// <summary>Fallo definitivo (no una interrupcion reintentable).</summary>
        public event Action Failed;
        /// <summary>Intentos de creacion de WebView2 realizados.</summary>
        public int Attempts { get; private set; }
        /// <summary>Solo pruebas: cantidad de interrupciones E_ABORT a simular.</summary>
        internal static int SimulateAborts;
        /// <summary>E_ABORT (0x80004004): Windows interrumpe la creacion de WebView2 si la ventana contenedora se recrea o se oculta mientras se crea (p. ej. arranque minimizado en la bandeja). Es transitorio.</summary>
        internal static bool IsAbort(Exception e) { return e != null && (e.HResult == unchecked((int)0x80004004) || e is OperationCanceledException); }
        private const int MaxAttempts = 5;

        private void ResetWebView() { try { Controls.Remove(_wv); _wv.Dispose(); } catch (Exception) { } _wv = NewWebView(); _wv.Visible = false; Controls.Add(_wv); _msg.BringToFront(); }

        /// <summary>Si la interrupcion persiste (ventana oculta), se vuelve a intentar cuando la ventana se muestre; mientras tanto no es un error.</summary>
        private void RetryWhenShown()
        {
            _msg.Text = Title + ": se iniciará al mostrar la ventana…"; var t = new System.Windows.Forms.Timer { Interval = 1000 };
            t.Tick += (s, e) => { if (IsDisposed) { t.Dispose(); return; } var f = FindForm(); if (Visible && f != null && f.Visible && f.WindowState != FormWindowState.Minimized && f.Opacity > 0) { t.Dispose(); var again = StartAsync(); } };
            t.Start();
        }

        /// <summary>Arranca el WebView2 la primera vez que se muestra.</summary>
        public async Task StartAsync()
        {
            if (_ready || _starting || _failed || _initialized) return; _starting = true;      // _initialized: reabrir el visor antes de que la pagina avise «ready» no crea otro entorno de WebView2
            try
            {
                if (!RuntimeAvailable()) throw new InvalidOperationException("Falta el componente WebView2 de Windows (Microsoft Edge WebView2 Runtime).");
                if (!Directory.Exists(AssetsDir)) throw new DirectoryNotFoundException("No se encuentra la carpeta del visor 3D: " + AssetsDir);
                Directory.CreateDirectory(_userData);
                CoreWebView2Environment env = null; bool deferred = false;
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        Attempts++; if (SimulateAborts > 0) { SimulateAborts--; throw new System.Runtime.InteropServices.COMException("Operación anulada (simulada)", unchecked((int)0x80004004)); }
                        env = await CoreWebView2Environment.CreateAsync(null, _userData); await _wv.EnsureCoreWebView2Async(env); break;
                    }
                    catch (Exception ex) when (IsAbort(ex) && !IsDisposed)
                    {
                        await Task.Delay(400 * attempt);   // PRIMERO ceder el turno: la interrupcion llega durante una recreacion de la ventana y no se puede quitar ni crear controles en ese momento
                        if (IsDisposed) return; ResetWebView(); if (attempt >= MaxAttempts) { deferred = true; break; }
                    }
                }
                if (deferred) { RetryWhenShown(); return; }
                _initialized = true;
                var c = _wv.CoreWebView2; c.SetVirtualHostNameToFolderMapping(HostName, AssetsDir, CoreWebView2HostResourceAccessKind.Allow);
                // Los enlaces de la pagina (atribuciones de OpenStreetMap y Cesium) no abren ventanas propias de WebView2: pasan por la apertura segura (direccion completa y confirmacion del operador)
                c.NewWindowRequested += (s2, e2) => { e2.Handled = true; string uri = e2.Uri; try { BeginInvoke(new Action(() => LinkSafe.Open(this, uri))); } catch (Exception) { } };
                if (WeatherDir.Length > 0) { try { Directory.CreateDirectory(WeatherDir); c.SetVirtualHostNameToFolderMapping(WeatherHost, WeatherDir, CoreWebView2HostResourceAccessKind.Allow); } catch (IOException) { } }
                bool iso = AprsStation.Core.Safety.Isolation.Active; string tilesDir = Environment.GetEnvironmentVariable("APRSSTATION_TILES_DIR") ?? ""; bool carto = iso && Environment.GetEnvironmentVariable("APRSSTATION_CARTO_TEST") == "1";
                if (iso)
                {
                    // AISLAMIENTO: el WebView no sale a Internet. Las teselas salen de una cache local (APRSSTATION_TILES_DIR) y toda otra solicitud se bloquea; unica excepcion, la verificacion cartografica explicita (CartoSuffixes).
                    if (tilesDir.Length > 0 && Directory.Exists(tilesDir)) { c.SetVirtualHostNameToFolderMapping(TilesHost, tilesDir, CoreWebView2HostResourceAccessKind.Allow); if (!carto) Imagery = "https://" + TilesHost + "/{z}/{x}/{y}.png"; }
                    c.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                    c.WebResourceRequested += (s2, e2) =>
                    {
                        try
                        {
                            var u = new Uri(e2.Request.Uri); if (u.Scheme == "data" || u.Scheme == "blob" || u.Host.EndsWith(".aprsstation.local", StringComparison.OrdinalIgnoreCase)) return;
                            if (carto && CartoSuffixes.Any(x => u.Host.EndsWith(x, StringComparison.OrdinalIgnoreCase)) && (e2.Request.Method == "GET" || e2.Request.Method == "OPTIONS" || e2.Request.Method == "HEAD")) { lock (AllowedHosts) AllowedHosts.Add(u.Host); return; }
                            BlockedRequests++; lock (BlockedHosts) { if (BlockedHosts.Count < 40) BlockedHosts.Add(u.Host); } e2.Response = env.CreateWebResourceResponse(null, 403, "Bloqueado por el aislamiento", "");
                        }
                        catch (Exception) { }
                    };
                }
                c.Settings.AreDevToolsEnabled = false; c.Settings.AreDefaultContextMenusEnabled = false; c.Settings.IsStatusBarEnabled = false; c.Settings.IsZoomControlEnabled = false;
                c.WebMessageReceived += (s, e) =>
                {
                    try
                    {
                        MessagesReceived++; using var d = JsonDocument.Parse(e.WebMessageAsJson); var root = d.RootElement.Clone(); string type = root.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                        if (type == "ready") { _ready = true; _msg.Visible = false; _wv.Visible = true; _shown = true; WatchShown(); if (_pendingMsg != null) { Post(BuildInit()); } while (_queue.Count > 0) Post(_queue.Dequeue()); }
                        else if (type == "error") { Fail("no se pudo cargar CesiumJS (falta la carpeta viewer3d/cesium de la instalación)."); }
                        MessageFromPage?.Invoke(type, root);
                    }
                    catch (Exception) { }
                };
                int navRetries = 0;
                c.NavigationCompleted += (s, e) =>
                {
                    if (e.IsSuccess || _ready) return;
                    if ((e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled || e.WebErrorStatus == CoreWebView2WebErrorStatus.ConnectionAborted) && navRetries++ < 3) { c.Navigate("https://" + HostName + "/" + _page); return; }
                    Fail("no se pudo abrir la página (" + e.WebErrorStatus + ").");
                };
                c.Navigate("https://" + HostName + "/" + _page);
            }
            catch (Exception ex) { Fail(ex.Message); }
            finally { _starting = false; }
        }

        private void Fail(string text) { _failed = true; LastError = text; _msg.Text = Title + " no disponible: " + text; _msg.Visible = true; _msg.BringToFront(); try { Failed?.Invoke(); } catch (Exception) { } }

        private void Post(string json) { try { _wv.CoreWebView2.PostWebMessageAsJson(json); } catch (Exception) { } }
        public void Send(string json) { if (_ready) Post(json); else _queue.Enqueue(json); }

        internal static object SampleOf(TrackSample s)
        {
            var t = CommentTelemetry.Parse(s.Comment); double? alt = s.AltitudeM ?? t?.AltitudeM; string altSrc = s.AltitudeM.HasValue ? "campo A= del paquete" : t?.AltitudeM != null ? "campo Alt: del comentario" : "";
            string raw = t != null && (t.RawP != null || t.RawS != null || t.RawC != null) ? string.Join(" ", new[] { t.RawP != null ? "P" + t.RawP : null, t.RawS != null ? "S" + t.RawS : null, t.RawC != null ? "C" + t.RawC : null }.Where(x => x != null)) : "";
            var links = (s.Links ?? Array.Empty<RxLink>()).Select(l => new { kind = l.Kind, call = l.Call, evidence = l.Evidence, lat = l.Lat, lon = l.Lon, posSource = l.PosSource, posKind = l.PosKind, posAtMs = l.PosAtMs }).ToList();
            return new { t = new DateTimeOffset(DateTime.SpecifyKind(s.Utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds(), lat = s.Lat, lon = s.Lon, alt, altSrc, med = s.Medium ?? "", spd = s.SpeedKnots, crs = s.CourseDeg, tel = TelemetryView.Summary(s), vs = t?.VerticalSpeedMs, ti = t?.TemperatureC, bat = t?.BatteryMv, raw, origin = s.Origin, path = s.Path ?? "", ig = s.Igate ?? "", igLat = s.HasIgateLink ? s.IgateLat : null, igLon = s.HasIgateLink ? s.IgateLon : null, ev = s.Evidence ?? "", links };
        }

        /// <summary>Carga la estacion y sus lecturas (cronologicas). <paramref name="mode"/>: «inmediato», «fluido», «reproduccion» o vacio (el visor elige segun la frescura de la ultima posicion).</summary>
        /// <summary>Lo ultimo que se le pidio mostrar (indicativo y puntos), para comprobar que el visor recibe el mismo tramo que el mapa 2D.</summary>
        public sealed record Meta(string Title, string Source, long Id, string Key, string SegText, string FilterText, string Note, string Symbol = "");
        public sealed record OwnStation(string Call, double? Lat, double? Lon);
        public sealed record TrackItem(string Key, string Kind, long Id, string Call, string Title, string Sub);
        /// <summary>Contexto que acompana a las posiciones: de donde viene el recorrido, la estacion propia (receptor RF), la lista de recorridos y el camino de cámara pedido.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Meta Context { get; set; } [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public OwnStation Own { get; set; } [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public IReadOnlyList<TrackItem> Tracks { get; set; } = Array.Empty<TrackItem>(); [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public string Camera { get; set; } = "";
        public void SetTracks(IReadOnlyList<TrackItem> tracks) { Tracks = tracks ?? Array.Empty<TrackItem>(); Send(JsonSerializer.Serialize(new { type = "tracks", tracks = Tracks }, J)); }
        /// <summary>Pide al visor ubicar una observacion por su instante (Registro → Visor 3D).</summary>
        public void SelectObservation(long unixMs) { Send(JsonSerializer.Serialize(new { type = "select", t = unixMs }, J)); }
        public string LastCall { get; private set; } = ""; public IReadOnlyList<TrackSample> LastSamples { get; private set; } = new List<TrackSample>(); public int LoadCount { get; private set; }
        public void Load(string call, IEnumerable<TrackSample> readings, string token, string mode = "", string kind = "auto", int delayS = 15)
        {
            var list = readings.ToList(); LastCall = call; LastSamples = list; LoadCount++; readings = list;
            var msg = new Dictionary<string, object> { ["type"] = "init", ["call"] = call, ["samples"] = readings.Select(SampleOf).ToList(), ["token"] = token ?? "", ["kind"] = kind, ["terrain"] = Terrain, ["base"] = Base, ["delayS"] = delayS, ["meta"] = Context, ["own"] = Own, ["tracks"] = Tracks };
            if (!string.IsNullOrEmpty(Camera)) msg["camera"] = Camera;
            if (!string.IsNullOrEmpty(mode)) msg["mode"] = mode;
            _pendingMsg = msg; if (_ready) Post(BuildInit());
        }

        private Dictionary<string, object> _pendingMsg;
        private string BuildInit() { if (Imagery.Length > 0) _pendingMsg["imagery"] = Imagery; return JsonSerializer.Serialize(_pendingMsg, J); }

        /// <summary>Posicion nueva recibida en vivo.</summary>
        public void Append(TrackSample s) { Send(JsonSerializer.Serialize(new { type = "append", sample = SampleOf(s) }, J)); }

        /// <summary>Procesos de WebView2 que dibujan esta pagina (mediciones).</summary>
        internal List<int> ProcessIds() { try { return _wv.CoreWebView2.Environment.GetProcessInfos().Select(p => p.ProcessId).ToList(); } catch (Exception) { return new List<int>(); } }

        /// <summary>Ejecuta JavaScript en la pagina y devuelve el resultado serializado en JSON (autopruebas).</summary>
        public async Task<string> EvalAsync(string js) { if (!_ready) return null; try { return await _wv.CoreWebView2.ExecuteScriptAsync(js); } catch (Exception) { return null; } }

        /// <summary>Guarda una captura PNG del contenido del visor (el contenido de WebView2 no sale en DrawToBitmap).</summary>
        public async Task<bool> CaptureAsync(string path)
        {
            if (!_ready) return false;
            try { using var fs = File.Create(path); await _wv.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs); return true; } catch (Exception) { return false; }
        }

        /// <summary>Grabacion de evidencia: cuadros JPEG del contenido de ESTE componente (protocolo de depuracion de WebView2) con su marca de tiempo. Devuelve la funcion que la detiene.</summary>
        public async Task<Func<Task>> ScreencastAsync(Action<byte[], double> frame)
        {
            if (!_ready) return null; var core = _wv.CoreWebView2; var receiver = core.GetDevToolsProtocolEventReceiver("Page.screencastFrame");
            EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> on = async (s, e) =>
            {
                try
                {
                    using var d = JsonDocument.Parse(e.ParameterObjectAsJson); var r = d.RootElement; int session = r.GetProperty("sessionId").GetInt32();
                    frame(Convert.FromBase64String(r.GetProperty("data").GetString()), r.GetProperty("metadata").GetProperty("timestamp").GetDouble());
                    await core.CallDevToolsProtocolMethodAsync("Page.screencastFrameAck", "{\"sessionId\":" + session + "}");
                }
                catch (Exception) { }
            };
            receiver.DevToolsProtocolEventReceived += on; await core.CallDevToolsProtocolMethodAsync("Page.startScreencast", "{\"format\":\"jpeg\",\"quality\":92,\"everyNthFrame\":1}");
            return async () => { try { await core.CallDevToolsProtocolMethodAsync("Page.stopScreencast", "{}"); } catch (Exception) { } receiver.DevToolsProtocolEventReceived -= on; };
        }

        protected override void Dispose(bool disposing) { if (disposing) { _watch?.Dispose(); _watch = null; try { _wv.Dispose(); } catch (Exception) { } } base.Dispose(disposing); }
    }
}
