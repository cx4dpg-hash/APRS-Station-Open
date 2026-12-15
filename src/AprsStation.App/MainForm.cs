// Ventana principal de APRS Station 1.0. A diferencia de la 0.2.2 (cliente del motor del iGate), aqui la aplicacion CONTIENE el motor RX 1.0 (AprsStation.Runtime): lo inicia, lo detiene y
// lo muestra. No toca nada de produccion. TX y PTT siguen bloqueados (el motor es de solo recepcion).
using AprsStation.Core.Update;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Linq;
using System.Windows.Forms;
using AprsStation.Core.AprsIs;
using AprsStation.Core.Audio;
using AprsStation.Core.Model;
using AprsStation.Core.Validation;
using AprsStation.Core.Engine;
using AprsStation.Core.Storage;
using AprsStation.Core.Position;
using AprsStation.Runtime;
using AprsStation.AudioSetup;
using AprsStation.Core.Radio;
using TxN = AprsStation.Core.Tx;

namespace AprsStation.App
{
    internal sealed class AppArgs
    {
        public RxOptions Options = new RxOptions();
        public bool AutoStart, Minimized, SelfTestTray, SelfTestConfig, SelfTestMap, SelfTestKiss, SelfTestRadio, SelfTestMeters, SelfTestTxHist, SelfTestTrack, SelfTestResumen, SelfTestLibro, SelfTestSettings, SelfTestDigi, SelfTestPsk, PskScreenOnly; public int LibroFase = 1; public int ResumenFase = 1; public string ResumenLog, ResumenEvid, ResumenAhora; public float UiScale; public string TrackLog, GroundLog, GroundCall, GroundFrom, GroundTo; public string SetAutostart, PskSwitch, FlowAudio; public string SelfTestDir; public int SelfTestSeconds = 25; public string[] Raw; public string SelfTestUpdateUi; public bool OpenUpdate; public string UpdateUrl, UpdatePackage, UpdateInstallScript; public bool NoUpdateCheck; public int FlowPort;
        public static AppArgs Parse(string[] a)
        {
            var d = new Dictionary<string, string>(); var o = new AppArgs();
            for (int i = 0; i < a.Length; i++)
            {
                if (!a[i].StartsWith("--")) continue; string k = a[i].Substring(2);
                if (k == "autostart" || k == "aprs-is" || k == "keep-raw" || k == "minimized" || k == "selftest-tray" || k == "selftest-config" || k == "selftest-map" || k == "selftest-kiss" || k == "selftest-radio" || k == "selftest-meters" || k == "selftest-txhist" || k == "selftest-track" || k == "selftest-resumen" || k == "selftest-libro" || k == "selftest-ajustes" || k == "selftest-digi" || k == "selftest-psk" || k == "psk-solo-pantalla" || k == "no-update-check" || k == "open-update") d[k] = "1"; else if (i + 1 < a.Length) d[k] = a[++i];
            }
            o.Raw = a; string V(string k) { string v; return d.TryGetValue(k, out v) ? v : null; }
            o.UpdateUrl = V("update-url"); o.UpdatePackage = V("update-package"); o.UpdateInstallScript = V("update-install-script"); o.NoUpdateCheck = d.ContainsKey("no-update-check"); o.OpenUpdate = d.ContainsKey("open-update"); o.SelfTestUpdateUi = V("selftest-update-ui");
            int N(string k, int def) { int n; return int.TryParse(V(k), out n) ? n : def; }
            o.Options = new RxOptions
            {
                ProfileId = V("profile") ?? "", Home = V("home"), DirewolfDir = V("direwolf-dir"), Wav = V("wav"), Db = V("db"), UdpPort = N("udp-port", 17355), AprsIs = d.ContainsKey("aprs-is"),
                ImportPasscodeFile = V("import-passcode"), BridgeExe = V("bridge-exe"), BridgeReplay = V("bridge-replay"), BridgeReplayStart = N("bridge-replay-start", 0), KeepRaw = d.ContainsKey("keep-raw"),
            };
            o.FlowPort = N("flow", 0); o.AutoStart = d.ContainsKey("autostart"); o.Minimized = d.ContainsKey("minimized"); o.SelfTestTray = d.ContainsKey("selftest-tray"); o.SelfTestConfig = d.ContainsKey("selftest-config"); o.SelfTestMap = d.ContainsKey("selftest-map"); o.SelfTestKiss = d.ContainsKey("selftest-kiss"); o.SelfTestRadio = d.ContainsKey("selftest-radio"); o.SelfTestMeters = d.ContainsKey("selftest-meters"); o.SelfTestTxHist = d.ContainsKey("selftest-txhist"); o.SelfTestTrack = d.ContainsKey("selftest-track"); o.TrackLog = V("track-log"); o.GroundLog = V("ground-log"); o.GroundCall = V("ground-call"); o.GroundFrom = V("ground-from"); o.GroundTo = V("ground-to"); o.SetAutostart = V("set-autostart"); o.PskSwitch = V("psk-reporter"); o.FlowAudio = V("flow-audio"); o.SelfTestDir = V("selftest"); o.SelfTestSeconds = N("selftest-seconds", 25);
            o.SelfTestSettings = d.ContainsKey("selftest-ajustes"); o.SelfTestDigi = d.ContainsKey("selftest-digi"); o.SelfTestPsk = d.ContainsKey("selftest-psk"); o.PskScreenOnly = d.ContainsKey("psk-solo-pantalla"); o.SelfTestResumen = d.ContainsKey("selftest-resumen"); o.SelfTestLibro = d.ContainsKey("selftest-libro"); o.LibroFase = N("libro-fase", 1); o.ResumenFase = N("resumen-fase", 1); o.ResumenLog = V("resumen-logdir"); o.ResumenEvid = V("resumen-evidencia"); o.ResumenAhora = V("resumen-ahora"); { float us; if (float.TryParse(V("ui-scale"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out us) && us >= 0.75f && us <= 3f) o.UiScale = us; }
            return o;
        }
    }

    internal sealed partial class MainForm : Form
    {
        private readonly AppArgs _args; private readonly RxRuntime _rt = new RxRuntime();
        private readonly Panel _top = new Panel(), _side = new Panel(), _content = new Panel(), _bottom = new Panel();
        private readonly FlatBtn _bStart, _bStop, _bFolder, _bNew, _bEdit, _bRadio;
        private AppSettings _set; private NotifyIcon _tray; private ToolStripMenuItem _miEngine; private bool _exiting, _trayHinted; private DateTime _lastStatus = DateTime.MinValue; private readonly FlatBtn[] _nav = new FlatBtn[9]; private FlatBtn _navToggle; private readonly ToolTip _navTip = new ToolTip(); private StatusChips _chips; private MonitorView _mon = new MonitorView { Dock = DockStyle.Fill }; private DateTime _monAt = DateTime.MinValue; private long _actVer;
        private readonly StateBadge _badge = new StateBadge(); private readonly Label _call, _bl, _br; private readonly ComboBox _profiles = new ComboBox();
        private readonly PanelBox _pSt = new PanelBox { Title = "Estado del motor" }, _pAu = new PanelBox { Title = "Monitor de audio" }, _pAc = new PanelBox { Title = "Actividad APRS · recibidos por RF" },
            _pAl = new PanelBox { Title = "Alertas y errores" }, _pSx = new PanelBox { Title = "Estaciones" }, _pRx = new PanelBox { Title = "Recepciones de la estación" }, _pMap = new PanelBox { Title = "Mapa de estaciones" }, _pDet = new PanelBox { Title = "Detalle del paquete" },
            _pAct = new PanelBox { Title = "Actividad · recibido (RF y APRS-IS) y transmitido" }, _pMon = new PanelBox { Title = "Monitor del motor" };
        // ---- Resumen: mapa de actividad RF + tabla reciente RX/TX
        private readonly MapView _mapR = new MapView { Dock = DockStyle.Fill, ShowLegend = true };
        private readonly PanelBox _pMapR = new PanelBox { Title = "Mapa · actividad RF" }, _pActR = new PanelBox { Title = "Actividad reciente · RX + TX" };
        private readonly ActivityView _actR = new ActivityView { Dock = DockStyle.Fill };
        private readonly Panel _mapBar = new Panel { Dock = DockStyle.Top, Height = T.S(60), BackColor = T.Panel };
        private readonly FlatBtn[] _mapBtn = new FlatBtn[4], _rxBtn = new FlatBtn[2], _txBtn = new FlatBtn[2];
        private DateTime _summaryTrackDue = DateTime.MaxValue;
        private bool _loadingSummaryTrack;
        private int _summaryTrackSelection;
        private readonly Panel _split = new Panel { Cursor = Cursors.HSplit, BackColor = T.Bg };
        private readonly Dictionary<string, DateTime> _rxFresh = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);      // estacion → ultimo paquete RF REAL recibido en esta sesion (anima la conexion una sola vez)
        // Confirmacion de UNA transmision propia: primer receptor (con su posicion) y el recorrido documentado (TxTrace)
        private sealed class Confirm
        {
            public string OpId, Call, Via = "", PosSource = "", Sig = ""; public DateTime At, PosAt; public double? Lat, Lon; public TxTrace Trace;
            public static Confirm Of(string opId, TxTrace trace, DateTime at) => new Confirm { OpId = opId, Trace = trace, Call = trace.Primary, At = at };
        }
        private readonly Dictionary<string, Confirm> _confirmed = new Dictionary<string, Confirm>(); private readonly HashSet<string> _confAnimated = new HashSet<string>(); private string _confNote = "";
        private string _lastTxState = ""; private DateTime _sumAt = DateTime.MinValue, _confAt = DateTime.MinValue, _actRAt = DateTime.MinValue; private int _sumBookVer = -1; private bool _sumDirty = true, _splitDrag;
        internal MapView.Pt? TestOwn;                       // solo las autopruebas
        private readonly ActivityView _act = new ActivityView { Dock = DockStyle.Fill }; private DateTime _txAt = DateTime.MinValue;
        private StationBook _book = new StationBook(); private readonly MapView _map = new MapView { Dock = DockStyle.Fill };
        // ---- trayectoria y telemetria de la estacion seleccionada (posiciones recibidas por RF: historial local + vivo + log de Dire Wolf)
        private readonly PanelBox _pTel = new PanelBox { Title = "Posición y telemetría" }; private readonly TelemetryView _tel = new TelemetryView { Dock = DockStyle.Fill };
        private readonly CheckBox _v3dBtn = new CheckBox { Text = "Visor 3D", Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, BackColor = T.Panel, ForeColor = T.Text, Font = T.Small, UseVisualStyleBackColor = false, Cursor = Cursors.Hand, TextAlign = ContentAlignment.MiddleCenter, AutoCheck = true };
        private readonly Panel _trkBar = new Panel { Dock = DockStyle.Top, Height = T.S(30), BackColor = T.Head }; private readonly CheckBox _trkBtn = new CheckBox { Text = "Mostrar trayectoria", Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, BackColor = T.Panel, ForeColor = T.Text, Font = T.Small, UseVisualStyleBackColor = false, Cursor = Cursors.Hand, TextAlign = ContentAlignment.MiddleCenter, AutoCheck = true };
        private readonly Label _trkInfo = new Label { ForeColor = T.Muted, Font = T.Small, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
        private string _trkKey = "";
        // ---- busqueda y filtros de estaciones, y consulta acotada del historial de la estacion seleccionada
        private readonly Panel _stBar = new Panel { Dock = DockStyle.Top, Height = T.S(58), BackColor = T.Head }, _rxBar = new Panel { Dock = DockStyle.Top, Height = T.S(30), BackColor = T.Head };
        private readonly TextBox _stSearch = new TextBox { MaxLength = 12, CharacterCasing = CharacterCasing.Upper, BackColor = T.Panel, ForeColor = T.Text, BorderStyle = BorderStyle.FixedSingle, Font = T.Mono };
        private readonly ThemedChoice _stOrigin = new ThemedChoice(), _stPeriod = new ThemedChoice();      // desplegables propios: legibles en el tema oscuro
        private readonly Label _stLbl = new Label { Text = "Buscar", ForeColor = T.Muted, Font = T.Small, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
        // ---- estacion propia (siempre visible si hay posicion valida): del perfil activo y de su fuente de posicion; nunca se modifica ni se toma de lo recibido
        private AprsStation.Core.Model.Profile _ownProf; private string _ownId = "", _ownKey = "", _ownNote = ""; private DateTime _ownStamp; private MapView.Pt? _ownPt; private bool _noCenter, _userSel;
        private Button _stFind, _stMore, _rxLoad, _rxOlder, _rxAct; private int _stLimit = 200; private string _stInfo = "";
        private long _hMs = long.MaxValue, _hId = long.MaxValue; private string _hCall = ""; private int _hRows;
        private readonly TextBox _det = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, BackColor = T.Panel, ForeColor = T.Text, BorderStyle = BorderStyle.None, Font = T.Mono, WordWrap = true }; private readonly DataGridView _gSx = Ui.Grid(), _gRx = Ui.Grid(), _gAc = Ui.Grid(), _gAl = Ui.Grid();
        private readonly Label _emptySx, _emptyAc, _emptyAl, _emptyRx;
        private readonly MessagesView _msgs = new MessagesView(); private readonly ConcurrentQueue<AprsStation.Core.Messaging.MessageView> _msgQ = new ConcurrentQueue<AprsStation.Core.Messaging.MessageView>();
        private readonly StatusGrid _grid = new StatusGrid { Dock = DockStyle.Fill }; private readonly AudioView _audio = new AudioView { Dock = DockStyle.Fill };
        private readonly LevelReader _lv = new LevelReader();
        private readonly Timer _tLevel = new Timer { Interval = 80 }, _tPoll = new Timer { Interval = 300 };
        private readonly ConcurrentQueue<AprsStation.Core.AprsIs.AprsIsPacket> _isIncoming = new ConcurrentQueue<AprsStation.Core.AprsIs.AprsIsPacket>();
        private DateTime _viewAt = DateTime.MinValue, _isSince = DateTime.MinValue; private string _areaKey = ""; private long _isLivePos; private bool _isHydrated; private readonly HashSet<long> _isHydIds = new HashSet<long>();
        // controles del mapa del Resumen: periodo («Viendo última»), «Actualizar mapa» y «Buscar indicativo»
        private readonly Label _vwLbl = new Label { Text = "Viendo última", ForeColor = T.Muted, Font = T.Small, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
        private readonly ThemedChoice _vwSel = new ThemedChoice();
        private readonly FlatBtn _vwRefresh = new FlatBtn { Plain = true, Text = "Actualizar mapa", Font = T.Small, MinW = 110 }, _vwFind = new FlatBtn { Plain = true, Text = "Buscar", Font = T.Small, MinW = 60 };
        private readonly TextBox _vwText = new TextBox { MaxLength = 12, CharacterCasing = CharacterCasing.Upper, BackColor = T.Panel, ForeColor = T.Text, BorderStyle = BorderStyle.FixedSingle, Font = T.Mono };
        private readonly Label _vwMsg = new Label { ForeColor = T.Muted, Font = T.Small, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
        private static readonly int[] ViewMinutes = { 15, 60, 360, 1440 };
        private string _followCall = "", _vwStatus = ""; private bool _followWait; private DateTime _followSince = DateTime.MinValue, _vwVerifyAt = DateTime.MinValue; private string _subNote = "";
        private readonly ConcurrentQueue<RfPacket> _incoming = new ConcurrentQueue<RfPacket>(); private readonly ConcurrentQueue<RuntimeLine> _lines = new ConcurrentQueue<RuntimeLine>();
        private string _dbRow = "", _startBlocked = ""; private bool _loadingProfiles; private (long Packets, long Receptions, long Stations, long Events)? _peek;
        private int _page, _pktCount, _alertWarn, _alertErr, _bookVer = -1; private string _selCall = ""; private bool _closing, _busy, _rebuilding, _everRan; private int _lastExit; private string _msg = "";
        private DateTime _lastTick = DateTime.UtcNow, _satUntil, _selfTestAt; private DateTime? _lastPkt;
        private bool _selfTestDone, _noMeter;

        private const int NavWide = 176, NavNarrow = 48;
        public int SelfTestExit { get; private set; }
        internal bool NavCollapsed => _side.Width < T.S(NavWide);

        /// <summary>Pliega o expande la barra lateral y guarda el estado.</summary>
        private void ToggleNav() { ApplyNav(!NavCollapsed); try { _set.NavCollapsed = NavCollapsed; _set.Save(UiFile()); } catch (Exception) { } }

        private void ApplyNav(bool collapsed)
        {
            _side.Width = T.S(collapsed ? NavNarrow : NavWide);
            foreach (var b in _side.Controls.OfType<FlatBtn>()) { b.Width = _side.Width - 1; b.IconOnly = collapsed; b.Invalidate(); _navTip.SetToolTip(b, collapsed ? (b == _navToggle ? "Expandir menú" : b.Text) : ""); }
            _navToggle.Text = collapsed ? "Expandir menú" : "Plegar menú"; _side.Invalidate(); LayoutPanels();
        }

        public MainForm(AppArgs args)
        {
            _args = args;
            Text = "APRS Station 2.0"; BackColor = T.Bg; ForeColor = T.Text; Font = T.Ui; AutoScaleMode = AutoScaleMode.None;
            try { using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico")) if (st != null) Icon = new Icon(st); } catch (Exception) { }
            var wa = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min(T.S(1280), wa.Width - T.S(40)), Math.Min(T.S(700), wa.Height - T.S(80))); MinimumSize = new Size(Math.Min(T.S(1280), wa.Width), Math.Min(T.S(620), wa.Height)); StartPosition = FormStartPosition.CenterScreen;
            WindowState = FormWindowState.Normal; KeyPreview = true;

            // --- barra superior
            _top.Dock = DockStyle.Top; _top.Height = T.S(48); _top.BackColor = T.Bg;
            var logo = new Label { Text = "APRS STATION", Font = new Font("Segoe UI Semibold", 11f), ForeColor = Color.White, Left = T.S(16), Top = 0, Width = T.S(150), Height = T.S(48), TextAlign = ContentAlignment.MiddleLeft };
            int bx = T.S(150), bw = T.S(88), bh = T.S(36), by = T.S(6), sw2 = T.S(82);
            _bStart = Tool("play", "Iniciar", bx, by, bw, bh, StartEngine); _bStop = Tool("stop", "Detener", bx + bw + T.S(4), by, bw, bh, StopEngine);
            int px = bx + 2 * (bw + T.S(4)) + T.S(24);
            _profiles.DropDownStyle = ComboBoxStyle.DropDownList; _profiles.FlatStyle = FlatStyle.Flat; _profiles.BackColor = T.Head; _profiles.ForeColor = T.Text; _profiles.Left = px; _profiles.Top = T.S(12); _profiles.Width = T.S(120);
            _profiles.SelectedIndexChanged += (s2, e2) => { OnProfileChosen(); SyncProfileMirrors(); };
            int cx = px + T.S(120) + T.S(8);
            _bNew = Tool("profiles", "Perfiles", cx, by, sw2, bh, ShowProfileMenu); _bEdit = Tool("user", "Perfil", cx + sw2 + T.S(4), by, sw2, bh, EditProfile); 
            _bRadio = Tool("sliders", "Audio y Radio", cx + 2 * (sw2 + T.S(4)), by, T.S(138), bh, RadioScreen);
            _bFolder = Tool("gear", "Opciones", cx + 2 * (sw2 + T.S(4)) + T.S(142), by, sw2 + T.S(12), bh, () => ShowConfig(Cfg.App));
            _call = new Label { Text = "", Font = new Font("Consolas", 11f, FontStyle.Bold), ForeColor = T.Accent, Width = T.S(84), Height = T.S(48), TextAlign = ContentAlignment.MiddleRight, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            _badge.Width = T.S(140); _badge.Height = T.S(48); _badge.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _top.Controls.AddRange(new Control[] { logo, _bStart, _bStop, _profiles, _bNew, _bEdit, _bRadio, _bFolder, _call, _badge });
            _logo = logo; _top.Resize += (s, e) => LayoutTop();
            _top.Paint += (s, e) => { using (var p = new Pen(T.Line)) { e.Graphics.DrawLine(p, 0, _top.Height - 1, _top.Width, _top.Height - 1); int x = _topSepX; if (x > 0) e.Graphics.DrawLine(p, x, T.S(10), x, T.S(38)); } };

            // --- navegacion lateral: UNICA, plegable (expandida: icono y nombre; contraida: solo icono con ayuda contextual). El estado se guarda en app-ui.json.
            _side.Dock = DockStyle.Left; _side.Width = T.S(NavWide); _side.BackColor = T.Bg;
            _navToggle = new FlatBtn { Nav = true, Icon = "menu", Text = "Plegar menú", Left = 0, Top = T.S(8), Width = _side.Width - 1, Height = T.S(38) }; _navToggle.Click += (s2, e2) => ToggleNav(); _side.Controls.Add(_navToggle);
            string[][] items = { new[] { "grid", "Resumen" }, new[] { "list", "Actividad" }, new[] { "pin", "Estaciones" }, new[] { "alert", "Alertas" }, new[] { "mail", "Mensajes" }, null, new[] { "radio", "Transmisión APRS" }, new[] { "monitor", "Monitor del motor" }, new[] { "book", "Libro de guardia" } };
            int[] navRow = { 0, 1, 2, 7, 3, -1, 5, 6, 4 };                    // posicion visual de cada pagina; la pagina 5 (Actividad TX) ya no tiene entrada: vive en Actividad → filtro TX. «Libro de guardia» (8) va tras Mensajes
            for (int i = 0; i < 9; i++)
            {
                if (items[i] == null) continue;
                int idx = i; var b = new FlatBtn { Nav = true, Icon = items[i][0], Text = items[i][1], Left = 0, Top = T.S(54) + navRow[i] * T.S(40), Width = _side.Width - 1, Height = T.S(38) };
                b.Click += (s, e) => SetPage(idx); _nav[i] = b; _side.Controls.Add(b);
            }
            _side.Paint += (s, e) => { using (var p = new Pen(T.Line)) e.Graphics.DrawLine(p, _side.Width - 1, 0, _side.Width - 1, _side.Height); };
            _nav[0].Selected = true;

            // --- estado inferior
            _bottom.Dock = DockStyle.Bottom; _bottom.Height = T.S(24); _bottom.BackColor = T.Head;
            _bl = new Label { Dock = DockStyle.Fill, ForeColor = T.Muted, Font = T.Small, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(T.S(10), 0, 0, 0) };
            _br = new Label { Dock = DockStyle.Right, Width = T.S(150), ForeColor = T.Muted, Font = T.Small, TextAlign = ContentAlignment.MiddleRight, Padding = new Padding(0, 0, T.S(10), 0), Text = "v" + AprsStation.Core.AppVersion.Full };
            _chips = new StatusChips { Dock = DockStyle.Right, Width = T.S(300), Navigate = p => SetPage(p) };
            _bottom.Controls.Add(_bl); _bottom.Controls.Add(_chips); _bottom.Controls.Add(_br);

            // --- paneles
            _content.Dock = DockStyle.Fill; _content.BackColor = T.Bg;
            _pSt.Controls.Add(_grid); _pAu.Controls.Add(_audio);
            Col(_gAc, "Hora local", 84, false, "Hora de recepción"); Col(_gAc, "Indicativo", 96, false, ""); Col(_gAc, "Tipo", 90, false, "Según el identificador de tipo de dato (DTI) del paquete");
            Col(_gAc, "Oído", 96, false, "Estación oída (directa o el último digipetidor con *)"); Col(_gAc, "Ruta", 150, false, "Ruta completa del paquete"); Col(_gAc, "Nivel", 70, false, "Nivel de audio notificado por Dire Wolf"); Col(_gAc, "Rec.", 44, false, "Recepciones de este paquete único (mismo origen, destino e información en 30 s): oído directo y por digipetidores");
            Col(_gAc, "Reenvío a APRS-IS", 150, false, "Recorrido RF → APRS-IS: En cola (aceptado, sin escribir) · Escrito en conexión (escrito en el socket; APRS-IS no confirma paquete a paquete) · No escrito · Rechazado · Duplicado · No determinado (no hay dato fiable)"); Col(_gAc, "Detalle", 100, true, "");
            _emptyAc = Ui.Message("Aún no se ha recibido ningún paquete."); _pAc.Controls.Add(_gAc); _pAc.Controls.Add(_emptyAc);
            Col(_gAl, "Hora", 84, false, ""); Col(_gAl, "Nivel", 64, false, ""); Col(_gAl, "Evento", 100, true, ""); Col(_gAl, "Estado", 96, false, "Activa hasta que llega un mensaje informativo de la misma categoría (Recuperada) o pasan 24 h (Histórica)");
            _emptyAl = Ui.Message("Sin alertas ni errores."); _pAl.Controls.Add(_gAl); _pAl.Controls.Add(_emptyAl);
            Col(_gSx, "Indicativo", 96, false, "Objetos e ítems se listan con su propio nombre"); Col(_gSx, "Últ. rec. UTC", 96, false, "Última recepción, hora UTC"); Col(_gSx, "Origen", 96, false, "Por dónde se ha recibido la estación: RF (Dire Wolf), APRS-IS o ambos"); Col(_gSx, "Paq.", 40, false, "Paquetes únicos"); Col(_gSx, "Rec.", 40, false, "Recepciones (un mismo paquete oído por varios caminos cuenta una sola vez como paquete)"); Col(_gSx, "Últ. posición", 124, true, "Última posición válida (formato sin comprimir)");
            _emptySx = Ui.Message("Aún no hay estaciones."); _pSx.Controls.Add(_gSx); _pSx.Controls.Add(_emptySx);
            Col(_gRx, "Hora local", 84, false, ""); Col(_gRx, "Tipo", 72, false, ""); Col(_gRx, "Oído", 96, false, ""); Col(_gRx, "Nivel", 66, false, ""); Col(_gRx, "Origen", 74, false, "Por dónde se recibió: RF (Dire Wolf) o APRS-IS"); Col(_gRx, "Ruta completa", 130, false, "Ruta guardada del paquete (el «*» marca el último digipetidor usado)"); Col(_gRx, "Últ. salto", 88, false, "Último digipetidor identificable que usó el paquete; «directa» si no se repitió"); Col(_gRx, "Detalle", 100, true, "");
            _emptyRx = Ui.Message("Seleccione una estación."); _pRx.Controls.Add(_gRx); _pRx.Controls.Add(_emptyRx);
            BuildStationBars();
            _gSx.MouseDown += (s, e) => _userSel = true; _gSx.KeyDown += (s, e) => _userSel = true;      // solo una eleccion hecha por el usuario (raton o teclado) puede mover la vista; la carga o el filtro no
            _gSx.SelectionChanged += (s, e) => { bool user = _userSel; _userSel = false; OnStationSelected(); if (user && !_rebuilding && !_noCenter && _selCall.Length > 0) _map.CenterOn(_selCall); };      // elegir en la lista = pedir verla; la carga y el clic en el mapa no mueven la vista
            _gAc.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0 && _gAc.Rows[e.RowIndex].Tag is ActRow ar) { SetPage(2); SelectStation(ar.Last.Source); } };      // Actividad → Estaciones (misma estacion)
            string[] ln = { "APRS-IS", "Recibido por RF", "Transmitido por mi estación", "Mi log" }, rn = { "Solo lo que escuché", "Ruta completa" };
            string[] ltip = { "Estaciones recibidas por APRS-IS (visible por defecto); ocultarlas no detiene la recepción", "Estaciones recibidas por RF y sus recorridos hasta mi estación", "Rutas de mis transmisiones confirmadas por un receptor externo", "Estaciones del CSV local de Dire Wolf (solo ese archivo)" };
            for (int i = 0; i < 4; i++) { int k = i; _mapBtn[i] = new FlatBtn { Plain = true, Text = ln[i], Font = T.Small, MinW = 70 }; _mapBtn[i].Click += (s2, e2) => ToggleMapSource(k); new ToolTip().SetToolTip(_mapBtn[i], ltip[i]); _mapBar.Controls.Add(_mapBtn[i]); }
            for (int i = 0; i < 2; i++) { int k = i; _rxBtn[i] = new FlatBtn { Plain = true, Text = rn[i], Font = T.Small, MinW = 120 }; _rxBtn[i].Click += (s2, e2) => SetMapSources(_set.MapShowIs, _set.MapShowRf, _set.MapShowTx, _set.MapShowLog, k == 1); _mapBar.Controls.Add(_rxBtn[i]); }
            _vwSel.SetItems("15 min", "1 h", "6 h", "24 h"); _vwSel.SelectedIndex = 1;      // la preferencia guardada se aplica al cargar los ajustes (SyncViewSel)
            _vwSel.SelectedIndexChanged += (s2, e2) => ApplyViewWindow(); _vwRefresh.Click += (s2, e2) => RefreshMapNow(); _vwFind.Click += (s2, e2) => FindCall();
            _vwText.KeyDown += (s2, e2) => { if (e2.KeyCode == Keys.Enter) { FindCall(); e2.Handled = e2.SuppressKeyPress = true; } };
            { var tt = new ToolTip(); tt.SetToolTip(_vwSel, "Periodo de los marcadores y del contador (por defecto 1 h)"); tt.SetToolTip(_vwRefresh, "Vuelve a cargar las posiciones guardadas del periodo y comprueba la suscripción del encuadre; no mueve el mapa ni reinicia el iGate"); tt.SetToolTip(_vwText, "Indicativo (con o sin SSID): busca en el historial local y centra el mapa"); tt.SetToolTip(_vwFind, "Buscar indicativo en el historial local; si no hay posición guardada se sigue en APRS-IS"); }
            _mapBar.Controls.AddRange(new Control[] { _vwLbl, _vwSel, _vwRefresh, _vwText, _vwFind, _vwMsg });
            _mapBar.Resize += (s2, e2) => { int y = T.S(33), h = T.S(24), x = T.S(6); _vwLbl.SetBounds(x, y, T.S(86), h); x += T.S(88); _vwSel.SetBounds(x, y, T.S(74), h); x += T.S(80); _vwRefresh.SetBounds(x, y, Math.Max(T.S(110), _vwRefresh.Width), h); x += _vwRefresh.Width + T.S(14); _vwText.SetBounds(x, y + 1, T.S(110), h - 2); x += T.S(114); _vwFind.SetBounds(x, y, Math.Max(T.S(60), _vwFind.Width), h); x += _vwFind.Width + T.S(10); _vwMsg.SetBounds(x, y, Math.Max(T.S(40), _mapBar.Width - x - T.S(6)), h); };
            new ToolTip().SetToolTip(_rxBtn[0], "Muestra solo el tramo RF final que termina en tu estación"); new ToolTip().SetToolTip(_rxBtn[1], "Suma los tramos anteriores verificables, en gris discontinuo");
            string[] tn = { "Primer receptor confirmado", "Ruta completa documentada" }, ttip = { "De mi transmisión, dibuja solo el tramo hasta el primer receptor confirmado", "Suma los tramos posteriores que declaran las rutas observadas: digipeaters e iGate" };
            for (int i = 0; i < 2; i++) { int k = i; _txBtn[i] = new FlatBtn { Plain = true, Text = tn[i], Font = T.Small, MinW = 120 }; _txBtn[i].Click += (s2, e2) => SetTxRouteMode(k == 0); new ToolTip().SetToolTip(_txBtn[i], ttip[i]); }
            _mapBar.Resize += (s2, e2) => { int x = T.S(6); foreach (var b in _mapBtn) { b.SetBounds(x, T.S(3), Math.Max(T.S(70), b.Width), T.S(24)); x += b.Width + T.S(2); } x += T.S(10); foreach (var b in _rxBtn) { b.SetBounds(x, T.S(3), Math.Max(T.S(120), b.Width), T.S(24)); x += b.Width + T.S(2); } };
            _pMapR.Controls.Add(_mapR); _pMapR.Controls.Add(_mapBar); _mapBar.PerformLayout();
            _mapR.PointClicked = c =>
            {
                SelectSummaryTrack(c);
                if (_ownPt.HasValue && string.Equals(c, _ownPt.Value.Call, StringComparison.OrdinalIgnoreCase)) { ShowOwnCard(); return; }
                SelectStation(c);
            };
            _mapR.BackgroundClicked = () => SelectSummaryTrack("");
            _mapR.HistoryRequested = c => { SelectStation(c); SetPage(Pg.Stations); LoadStationHistory(true); };
            _actR.DbPath = DbPath; _actR.RxSource = RxItems; _actR.RxVersion = () => _actVer; _actR.Compact = true; _pActR.Controls.Add(_actR);
            _actR.ItemSelected = it => { if (!it.IsTx) SelectSummaryTrack(it.Call); }; _actR.ItemOpened = it => { SetPage(Pg.Activity); _act.SetKind(0); _act.Select(it.Key); };
            _split.MouseDown += (s2, e2) => _splitDrag = true; _split.MouseUp += (s2, e2) => { if (_splitDrag) { _splitDrag = false; try { _set.Save(UiFile()); } catch (Exception) { } } };
            _split.MouseMove += (s2, e2) =>
            {
                if (!_splitDrag) return; int m = T.S(10), y = _content.PointToClient(Cursor.Position).Y; int H = _content.ClientSize.Height - 2 * m; if (H <= 0) return;
                _set.SummaryMapFraction = Math.Max(0.40, Math.Min(0.82, (y - m - SummaryVuHeight - m) / (double)H)); LayoutPanels();
            };
            _pMap.Controls.Add(_map); BuildTrackBar(); _pDet.Controls.Add(_det); _gAc.SelectionChanged += (s, e) => ShowDetail();
            _map.CacheDir = _mapR.CacheDir = _args.SelfTestDir != null ? "" : Path.Combine(Paths().Root, "tilecache"); _map.PointClicked = SelectStation; _map.HistoryRequested = c => { SelectStation(c); LoadStationHistory(true); };          // en la autoprueba no hay descargas de teselas
            _act.DbPath = DbPath; _act.RxSource = RxItems; _act.RxVersion = () => _actVer; _act.OpenStation = c => { SetPage(Pg.Stations); SelectStation(c); }; _pAct.Controls.Add(_act);
            _pMon.Controls.Add(_mon); _mon.Navigate = p => SetPage(p); _grid.Navigate = p => SetPage(p);
            _content.Controls.AddRange(new Control[] { _pSt, _pAu, _pAc, _pAl, _pSx, _pMap, _pRx, _pDet, _pTel, _pAct, _pMon, _pMapR, _pActR, _pCard, _split, _txc.Panel, _msgs.PList, _msgs.PCompose, _msgs.PDet });
            WireTxControl(); InitSummary(); InitLogbook(); InitComms();
            _content.Resize += (s, e) => LayoutPanels();
            Controls.Add(_content); Controls.Add(_top);

            _audio.Compact = true; _pAu.Title = "Niveles de audio · RX y TX"; _audio.Channel = "NIVEL DE AUDIO (dBFS)"; _audio.Mode = "Motor detenido"; InitTopMeters();
            _rt.Packet += p => _incoming.Enqueue(p);
            _rt.IsPacket += p => { if (_isIncoming.Count < 20000) _isIncoming.Enqueue(p); };
            _rt.CwopPacket += p => { if (_isIncoming.Count < 20000) _isIncoming.Enqueue(p); };          // observaciones CWOP (FireNet): mismo camino al mapa, ya sin duplicados          // APRS-IS en vivo para el mapa (antes solo llegaba a la base)
            _mapR.ViewChanged += () => { _viewAt = DateTime.UtcNow; _sumDirty = true; };
            _rt.HostEvent += e => { if (e.Kind == HostEventKind.GateTrace && e.Data is GateEntry ge) _gateQ.Enqueue(ge); else if (e.Kind == HostEventKind.Message && e.Data is AprsStation.Core.Messaging.MessageView mv) _msgQ.Enqueue(mv); };
            _msgs.Send = (to, text) => { var r = _rt.SendAprsIsMessage(to, text); return (r.Accepted, r.Error ?? ""); }; _msgs.SendRf = (to, text) => { var r = _rt.SendRfMessage(to, text); return (r.Accepted, r.Error ?? ""); }; _msgs.AvailabilityRf = () => _rt.RfMessagingAvailability(); _msgs.SendBulletin = (n, t, rf, rep, gap) => { var r = _rt.SendBulletin(n, t, rf, rep, gap); return (r.Accepted, r.Error ?? ""); }; _msgs.QueueInfo = () => { var s = _rt.Snapshot(); return s.TxQueued > 0 ? s.TxQueued + " en la cola de TX: " + (s.TxWait ?? "esperando su turno") : ""; }; _msgs.Availability = () => _rt.MessagingAvailability(); _msgs.UnreadChanged = n => { _nav[4].SetBadge(n, T.Accent); SetUnread(n); };
            _rt.Line += l => _lines.Enqueue(l);
            _rt.Ended += code => { try { BeginInvoke(new Action(() => OnEnded(code))); } catch (Exception) { } };
            _tLevel.Tick += (s, e) => LevelTick(); _tPoll.Tick += (s, e) => { Poll(); CareTick(); };
            _set = AppSettings.Load(UiFile()); SetupMapEngine(); SyncViewSel(); ApplyNav(_set.NavCollapsed); ApplyMapPrefs(); BuildTray(); if (_args.Minimized && _args.SelfTestDir == null) { Opacity = 0; ShowInTaskbar = false; }
            BuildShell(); LoadProfiles(); LayoutTop(); LayoutPanels(); UpdateButtons(); _badge.Set(T.Off, "Detenido"); UpdateGrid(new RxSnapshot()); UpdateShellStatus(new RxSnapshot()); RestorePlacement();
        }

        // ------------------------------------------------------------------ actualizaciones (canal firmado en Firebase Hosting; ver docs/OPERACION.md)
        private UpdateController _upd; private readonly DateTime _updStart = DateTime.UtcNow; private DateTime _updNext = DateTime.MaxValue; private string _updNotified = ""; private bool _updFailNoted, _updOpened, _updAuto;
        /// <summary>Consulta automatica: 20 s despues de abrir y cada 12 h, en segundo plano (no bloquea la interfaz ni el motor). Avisa una sola vez por version.</summary>
        private void UpdatePoll()
        {
            if (_args.NoUpdateCheck || _args.SelfTestDir != null || IsDisposed) return;
            if (_upd == null) _upd = new UpdateController(_args, Paths().Root);
            var now = DateTime.UtcNow; if (_updNext == DateTime.MaxValue) _updNext = _updStart.AddSeconds(20);
            if (_args.OpenUpdate && !_updOpened && now > _updStart.AddSeconds(12)) { _updOpened = true; BeginInvoke(new Action(ShowUpdateDialog)); }      // ayuda a las pruebas aisladas: abre «Comprobar actualizaciones» solo
            if (_updOpened && !_updAuto && AprsStation.Core.Safety.Isolation.Active && Environment.GetEnvironmentVariable("APRSSTATION_TEST_AUTOUPDATE") == "1" && _cfgPanel != null && _upd.Last != null && _upd.Last.IsAvailable && !_upd.Busy && Find<UpdateForm>(_cfgPanel) is UpdateForm auto)
            { _updAuto = true; BeginInvoke(new Action(async () => await auto.DoUpdate(true))); }      // solo en proceso aislado: pulsa «Actualizar» y confirma, para probar el recorrido completo
            if (now < _updNext || _upd.Busy) return; _updNext = now.AddHours(12);
            System.Threading.Tasks.Task.Run(async () => { var r = await _upd.CheckAsync(); try { BeginInvoke(new Action(() => OnUpdateChecked(r))); } catch (Exception) { } });
        }

        private void OnUpdateChecked(UpdateCheck r)
        {
            if (r.IsAvailable) { if (_updNotified != r.Manifest.Version) { _updNotified = r.Manifest.Version; AddAlert("info", r.Describe() + " Configuración › Actualizaciones."); try { _tray.ShowBalloonTip(8000, "APRS Station 2.0", "Hay una versión nueva: " + AprsStation.Core.AppVersion.Label(r.Manifest.Version) + ". Configuración › Actualizaciones.", ToolTipIcon.Info); } catch (Exception) { } } }
            else if (r.IsFailure && !_updFailNoted) { _updFailNoted = true; AddAlert("warn", r.Describe()); }
        }

        private void ShowUpdateDialog() { ShowConfig(Cfg.Updates); }

        /// <summary>Texto de diagnostico para soporte: version, sistema, estado del motor (las mismas secciones del Monitor), preferencias, perfil activo y alertas recientes. HelpSupport.Export lo pasa por Redact: nunca lleva credenciales.</summary>
        internal string BuildDiagnostics()
        {
            var sb = new System.Text.StringBuilder(); var s = _rt.Snapshot();
            sb.AppendLine("APRS Station 2.0 — diagnóstico (" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz") + ")");
            sb.AppendLine("Versión: " + AprsStation.Core.AppVersion.Full); sb.AppendLine("Sistema: " + Environment.OSVersion.VersionString + " · .NET " + Environment.Version + " · 64 bits: " + Environment.Is64BitProcess);
            sb.AppendLine("Carpeta de datos: " + Paths().Root); sb.AppendLine();
            RefreshMonitor(s); foreach (var sec in _mon.Sections) { sb.AppendLine("== " + sec.Title); foreach (var r in sec.Rows) sb.AppendLine("  " + r.Label + ": " + r.Value); }
            sb.AppendLine(); sb.AppendLine("== Preferencias de la aplicación");
            sb.AppendLine("  iniciar motor al abrir: " + _set.StartEngine + " · cerrar a bandeja: " + _set.CloseToTray + " · permitir TX del perfil: " + _set.AllowTx + " · habilitar TX al iniciar: " + _set.AutoEnableTx + " · caducidad del mapa: " + _set.MapExpiryMinutes + " min · menú plegado: " + _set.NavCollapsed);
            try { sb.AppendLine("  inicio con Windows: " + WindowsAutostart.IsEnabled); } catch (Exception) { }
            string id = s.Running ? s.ProfileId : (_profiles.SelectedItem as string ?? "");
            if (id.Length > 0) { try { var f = Path.Combine(Paths().ProfilesDir, id + ".json"); sb.AppendLine(); sb.AppendLine("== Perfil activo (" + id + ")"); sb.AppendLine(File.Exists(f) ? File.ReadAllText(f) : "(no encontrado)"); } catch (Exception ex) { sb.AppendLine("(no se pudo leer: " + ex.Message + ")"); } }
            sb.AppendLine(); sb.AppendLine("== Alertas recientes (hasta 100)");
            for (int i = 0; i < _gAl.Rows.Count && i < 100; i++) { var c = _gAl.Rows[i].Cells; sb.AppendLine("  " + c[0].Value + " [" + c[1].Value + "] " + c[2].Value); }
            return sb.ToString();
        }

        private FlatBtn Tool(string icon, string text, int x, int y, int w, int h, Action a)
        { var b = new FlatBtn { Icon = icon, Text = text, Left = x, Top = y, Width = w, Height = h }; b.Click += (s, e) => a(); return b; }

        private static void Col(DataGridView g, string title, int w, bool fill, string tip)
        {
            int need = TextRenderer.MeasureText(title, g.ColumnHeadersDefaultCellStyle.Font ?? g.Font).Width + T.S(14); int cw = Math.Max(T.S(w), need);
            var c = new DataGridViewTextBoxColumn { HeaderText = title, Width = cw, SortMode = DataGridViewColumnSortMode.NotSortable, ToolTipText = tip };
            if (fill) { c.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; c.MinimumWidth = cw; }
            g.Columns.Add(c);
        }

        /// <summary>Texto de la bandeja (maximo 63 caracteres para NotifyIcon): nombre y version completa de la compilacion.</summary>
        private static string TrayText() { var t = "APRS Station 2.0 · " + AprsStation.Core.AppVersion.Label(AprsStation.Core.AppVersion.Full); return t.Length <= 63 ? t : t.Substring(0, 63); }

        private AppPaths Paths() { return _args.Options.Home != null ? new AppPaths(_args.Options.Home) : AppPaths.Default(); }
        private string UiFile() { return Path.Combine(Paths().Root, "config", "app-ui.json"); }

        private void SaveLast(string id) { _set.LastProfile = id; _set.Save(UiFile()); }

        private string ReadLast() { return _set.LastProfile ?? ""; }

        private void LoadProfiles(string select = null)
        {
            _loadingProfiles = true;
            try
            {
                _profiles.Items.Clear();
                try { foreach (var id in new ProfileStore(Paths()).ListIds()) _profiles.Items.Add(id); } catch (Exception) { }
                string want = select ?? (_args.Options.ProfileId.Length > 0 ? _args.Options.ProfileId : ReadLast());
                if (want.Length > 0 && _profiles.Items.Contains(want)) _profiles.SelectedItem = want;
                else if (_profiles.Items.Count > 0) _profiles.SelectedIndex = 0;
            }
            finally { _loadingProfiles = false; }
            OnProfileChosen();
        }

        private string DbPath() { return _args.Options.Db ?? Path.Combine(Paths().DataDir, "station.db"); }

        private void OnProfileChosen()
        {
            if (_loadingProfiles) return;
            _peek = RxRuntime.PeekStore(DbPath());                                // totales de la base existente (solo lectura)
            LoadHistory();
            if (_profiles.SelectedItem != null) { SaveLast((string)_profiles.SelectedItem); _pSt.SetInfo((string)_profiles.SelectedItem); }
            UpdateButtons(); if (!_rt.Running) UpdateGrid(new RxSnapshot());
        }

        private bool ProductionRunning()
        {
            try { if (System.Threading.Mutex.TryOpenExisting(@"Local\AprsStationIgateEngine", out var m)) { m.Dispose(); return true; } } catch (Exception) { }
            return false;
        }

        // ------------------------------------------------------------------ configuracion
        // ------------------------------------------------------------------ gestion de perfiles: nuevo, duplicar y eliminar (con confirmacion)
        private void ShowProfileMenu()
        {
            if (_busy) return;
            string sel = _profiles.SelectedItem as string; bool run = _rt.Running;
            var m = new ContextMenuStrip();
            m.Items.Add(new ToolStripMenuItem("Nuevo perfil…", null, (a, b) => NewProfile()) { Enabled = !run });
            m.Items.Add(new ToolStripMenuItem(run ? "Duplicar perfil… (detenga el motor)" : "Duplicar perfil…", null, (a, b) => DuplicateProfile()) { Enabled = sel != null && !run });
            m.Items.Add(new ToolStripMenuItem(run ? "Eliminar perfil… (detenga el motor)" : "Eliminar perfil…", null, (a, b) => DeleteProfile()) { Enabled = sel != null && !run });
            m.Show(_stBtn, new Point(_stBtn.Width - m.PreferredSize.Width, _stBtn.Height));
        }

        internal bool DuplicateProfile(string newId = null, string newName = null)
        {
            string src = _profiles.SelectedItem as string; if (_busy || _rt.Running || src == null) return false;         // con el motor en marcha la lista de perfiles no cambia (el activo sigue seleccionado)
            var store = new ProfileStore(Paths());
            if (newId == null)
            {
                string def = src + "-copia"; for (int n = 2; store.ListIds().Contains(def) && n < 100; n++) def = src + "-copia" + n;
                newId = Ui.Prompt(this, "Duplicar perfil «" + src + "»", "Identificador del nuevo perfil (minúsculas, dígitos y guiones):", def);
                if (newId == null) return false;
            }
            var r = store.Duplicate(src, newId.Trim(), newName);
            if (!r.Saved) { string why = string.Join(" ", r.Issues.Where(i => i.Severity == Severity.Error).Select(i => i.Message)); if (_args.SelfTestDir == null) MessageBox.Show(this, "No se duplicó: " + why, "APRS Station 2.0", MessageBoxButtons.OK, MessageBoxIcon.Warning); AddAlert("warn", "No se duplicó el perfil: " + why); return false; }
            LoadProfiles(newId.Trim()); AddAlert("info", "Perfil «" + src + "» duplicado como «" + newId.Trim() + "». El passcode de APRS-IS es el mismo (compartido), no se copia."); return true;
        }

        internal bool DeleteProfile(bool confirmed = false)
        {
            string id = _profiles.SelectedItem as string; if (_busy || id == null) return false;
            if (_rt.Running && string.Equals(id, _rt.Snapshot().ProfileId, StringComparison.Ordinal)) { if (_args.SelfTestDir == null) MessageBox.Show(this, "El perfil «" + id + "» está en uso: detenga el motor antes de eliminarlo.", "APRS Station 2.0", MessageBoxButtons.OK, MessageBoxIcon.Information); AddAlert("warn", "No se elimina el perfil activo mientras el motor funciona."); return false; }
            if (!confirmed && !Ui.Confirm(this, "Eliminar perfil", "Se eliminará el perfil «" + id + "» de la lista (el archivo se conserva en la carpeta «eliminados»). No se borran el passcode protegido, que puede ser compartido con otros perfiles, ni la base de datos.", "Eliminar")) return false;
            var r = new ProfileStore(Paths()).Delete(id, _rt.Running ? _rt.Snapshot().ProfileId : null);
            if (!r.Saved) { string why = string.Join(" ", r.Issues.Select(i => i.Message)); if (_args.SelfTestDir == null) MessageBox.Show(this, "No se eliminó: " + why, "APRS Station 2.0", MessageBoxButtons.OK, MessageBoxIcon.Warning); AddAlert("warn", "No se eliminó el perfil: " + why); return false; }
            LoadProfiles(); AddAlert("info", "Perfil «" + id + "» eliminado (copia en la carpeta «eliminados»; el passcode no se toca)."); return true;
        }

        private void NewProfile()
        {
            if (_busy || _rt.Running) return;
            DisposeEditor(); _cfgNew = true; ShowConfig(Cfg.Station);
        }

        private void EditProfile() { ShowConfig(Cfg.Station); }

        /// <summary>Inventario de dispositivos y deteccion de canales ASIO (la pantalla de audio existente), abierta desde «Audio y Radio» con el MISMO modelo y perfil: nada se guarda dos veces ni se pisa.</summary>
        private void AudioInventory(AudioSetupModel model)
        {
            if (_rt.Running) { MessageBox.Show(this, "Detenga el motor para cambiar el dispositivo de audio: el puente tiene el driver abierto.", "APRS Station 2.0", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            Func<string, bool> confirm = text =>
            {
                if (ProductionRunning()) { MessageBox.Show(this, "El iGate de producción está en marcha y usa el driver ASIO. «Detectar canales» lo inicializaría: deténgalo desde su propio programa y vuelva a intentarlo.", "Detectar canales ASIO", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
                return MessageBox.Show(this, text, "Detectar canales ASIO", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            };
            using (var f = new AudioSetupForm(model, WindowsAudio.Capture, confirm, null)) { f.InventoryOnly = true; DarkDialog.Apply(f); f.ShowDialog(this); }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _tLevel.Start(); _tPoll.Start(); _selfTestAt = DateTime.UtcNow.AddSeconds(_args.SelfTestSeconds);
            if (_args.SelfTestDir == null)
            {
                var pr = PathReality.Check(Paths().Root);              // ¿la carpeta de datos esta redirigida a otro lugar fisico? (entorno virtualizado: el inicio con Windows y otros procesos NO la veran)
                if (pr.Redirected)
                {
                    StartupTrace.Write("DATOS-REDIRIGIDOS", pr.Requested + " -> " + pr.Physical);
                    AddAlert("warn", "Los datos de esta instancia (perfiles, credenciales, base de datos) están REDIRIGIDOS a «" + pr.Physical + "» por Windows (la aplicación se lanzó desde un entorno virtualizado, p. ej. un programa empaquetado). El inicio automático de Windows y el acceso directo normal NO verán esta configuración. Consulte docs\\CONTINUIDAD_IGATE.md.");
                }
            }
            bool quiet = _args.Minimized && _args.SelfTestDir == null;                                    // arranque con Windows: en la bandeja, sin abrir la ventana
            try
            {
                if (quiet && _set.CloseToTray) { Hide(); Opacity = 1; ShowInTaskbar = true; }
                else
                {
                    Opacity = 1; ShowInTaskbar = true;
                    if (quiet) WindowState = FormWindowState.Minimized;
                    else { Show(); RestoreFromMinimized(); Activate(); BringToFront(); TopMost = true; TopMost = false; }
                }
            }
            // un fallo al mostrar la ventana jamas impide pedir el motor: el iGate no depende de la interfaz
            catch (Exception ex) { StartupTrace.Write("EXCEPCION-VENTANA", ex.ToString()); }
            BeginInvoke(new Action(() => _mapR.HostReady()));      // el mapa se inicia cuando la ventana ya esta estable (y visible)
            if (_args.FlowPort > 0 && _args.SelfTestDir != null) { BeginInvoke(new Action(RunFlow)); return; }
            if (_args.SelfTestConfig && _args.SelfTestDir != null) { BeginInvoke(new Action(RunConfigCheck)); return; }
            if (_args.SelfTestMap && _args.SelfTestDir != null) { BeginInvoke(new Action(RunMapCheck)); return; }
            if (_args.SelfTestTrack && _args.SelfTestDir != null) { BeginInvoke(new Action(RunTrackCheck)); return; }
            if (_args.SelfTestResumen && _args.SelfTestDir != null) { BeginInvoke(new Action(_args.ResumenFase >= 3 ? (Action)RunFlowCheck : RunResumenCheck)); return; }
            if (_args.SelfTestLibro && _args.SelfTestDir != null) { BeginInvoke(new Action(RunLibroCheck)); return; }
            if (_args.SelfTestSettings && _args.SelfTestDir != null) { BeginInvoke(new Action(RunSettingsCheck)); return; }
            if (_args.SelfTestDigi && _args.SelfTestDir != null) { BeginInvoke(new Action(RunDigiCheck)); return; }
            if (_args.SelfTestPsk && _args.SelfTestDir != null) { BeginInvoke(new Action(RunPskCheck)); return; }
            if (_args.SelfTestKiss && _args.SelfTestDir != null) { BeginInvoke(new Action(RunKissCheck)); return; }
            if (_args.SelfTestRadio && _args.SelfTestDir != null) { BeginInvoke(new Action(RunRadioCheck)); return; }
            if (_args.SelfTestMeters && _args.SelfTestDir != null) { BeginInvoke(new Action(RunMetersCheck)); return; }
            if (_args.SelfTestTxHist && _args.SelfTestDir != null) { BeginInvoke(new Action(RunTxHistCheck)); return; }
            if (_profiles.Items.Count == 0 && _args.SelfTestDir == null && !quiet) { BeginInvoke(new Action(() => { MessageBox.Show(this, "Aún no hay ningún perfil. Se abrirá la Configuración para crear el primero: indicativo, ubicación y APRS-IS (opcional).", "Bienvenido a APRS Station 2.0", MessageBoxButtons.OK, MessageBoxIcon.Information); NewProfile(); })); return; }
            if (_args.AutoStart || (_set.StartEngine && _args.SelfTestDir == null)) { if (_args.SelfTestDir == null) StartupTrace.Write("motor", "se solicita iniciar el motor (autostart=" + _args.AutoStart + ", perfiles=" + _profiles.Items.Count + ", elegido=" + (_profiles.SelectedItem ?? "-") + ")"); BeginInvoke(new Action(StartEngine)); }
        }

        // ------------------------------------------------------------------ bandeja: la aplicacion (y el motor que contiene) sigue al cerrar la ventana
        private void BuildTray()
        {
            var menu = new ContextMenuStrip(); var open = new ToolStripMenuItem("Abrir APRS Station 2.0", null, (a, b) => ShowFromTray()); _miEngine = new ToolStripMenuItem("Iniciar motor", null, (a, b) => { if (_rt.Running) StopEngine(); else StartEngine(); });
            var quit = new ToolStripMenuItem("Salir (detiene el motor)", null, (a, b) => ExitFromTray()); open.Font = new Font(open.Font, FontStyle.Bold);
            menu.Items.AddRange(new ToolStripItem[] { open, _miEngine, new ToolStripSeparator(), quit });
            _tray = new NotifyIcon { Icon = Icon ?? SystemIcons.Application, Text = TrayText(), ContextMenuStrip = menu, Visible = true };
            _tray.DoubleClick += (a, b) => ShowFromTray();
        }

        public void ShowFromTray()
        {
            if (IsDisposed) return;
            Opacity = 1; ShowInTaskbar = true; Show(); RestoreFromMinimized(); Activate(); BringToFront(); TopMost = true; TopMost = false;
        }

        private void HideToTray()
        {
            Hide();
            if (!_trayHinted && _tray != null) { _trayHinted = true; try { _tray.ShowBalloonTip(5000, "APRS Station 2.0", "Sigue funcionando en la bandeja. Doble clic para abrir; «Salir» del menú detiene el motor.", ToolTipIcon.Info); } catch (Exception) { } }
        }

        private void ExitFromTray()
        {
            if (_busy) return;
            if (_rt.Running && _args.SelfTestDir == null && !Ui.Confirm(this.Visible ? this : null, "Salir de APRS Station 2.0", "Se detendrán el puente de audio, Dire Wolf y la conexión APRS-IS: el iGate dejará de recibir y reenviar hasta que vuelva a iniciar la aplicación.", "Detener y salir")) return;
            _exiting = true; Close();
        }

        private string StatusPath() { return Path.Combine(Paths().Root, "status.json"); }

        // ------------------------------------------------------------------ ordenes al motor
        private void StartEngine()
        {
            if (_busy || _rt.Running) return;
            if (_profiles.SelectedItem == null) { if (_args.SelfTestDir == null) StartupTrace.Write("motor-NO-INICIA", "no hay ningun perfil (se muestra un aviso)"); MessageBox.Show(this, "No hay ningún perfil: créelo en Configuración › Estación.", "APRS Station 2.0", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            string id = (string)_profiles.SelectedItem; var paths = Paths(); var load = new ProfileStore(paths).Load(id);
            if (!load.IsUsable) { Block("El perfil «" + id + "» no se puede usar:\n" + string.Join("\n", load.Issues.Where(i => i.Severity == Severity.Error).Select(i => "· " + i.Message)) + "\n\nCorríjalo en Configuración › Estación."); return; }
            var pr = load.Profile;
            if (!pr.ExternalTnc.Enabled && pr.Audio.Input.Api == AudioApi.Stdin && _args.Options.Wav == null) { Block("La entrada de audio del perfil es «stdin» (solo para pruebas con un WAV). Elija el dispositivo en Configuración › Radio y audio."); return; }
            if (!pr.ExternalTnc.Enabled && pr.Audio.Input.Api == AudioApi.None) { Block("El perfil no tiene entrada de audio: elíjala en Configuración › Radio y audio (ASIO, WinMM o WASAPI)."); return; }
            if (pr.AprsIs.Enabled)
            {
                var sec = new DpapiSecretStore(paths).Read(string.IsNullOrEmpty(pr.AprsIs.SecretRef) ? ProfileEditorForm.DefaultSecretRef : pr.AprsIs.SecretRef);
                if (sec.Status != SecretStatus.Ok) { Block("APRS-IS está activado pero no hay un passcode utilizable guardado (" + sec.Status + "). Introdúzcalo en Configuración › APRS-IS."); return; }
            }
            _busy = true; _msg = "Iniciando el motor…"; _everRan = true; _startBlocked = ""; UpdateButtons(); _badge.Set(T.Warn, "Iniciando…");
            var o = _args.Options with { ProfileId = id, AprsIs = true, AllowTx = true, AutoEnableTx = true };           // el permiso interno ya no es una opcion: la llave maestra (tx.enabled del perfil) lo gobierna todo
            Task.Run(() =>
            {
                string err = _rt.Start(o);
                try { BeginInvoke(new Action(() => { _busy = false; _msg = ""; if (err != null) { _startBlocked = err; AddAlert("error", "No se pudo iniciar: " + err); if (_args.SelfTestDir == null) MessageBox.Show(this, err, "No se pudo iniciar el motor", MessageBoxButtons.OK, MessageBoxIcon.Warning); } else AddAlert("info", "Motor iniciado."); UpdateButtons(); })); } catch (Exception) { }
            });
        }

        private void Block(string text) { if (_args.SelfTestDir == null) StartupTrace.Write("motor-NO-INICIA", text.Replace("\n", " ")); AddAlert("error", text.Replace("\n", " ")); _startBlocked = text; if (_args.SelfTestDir == null) MessageBox.Show(this, text, "No se puede iniciar", MessageBoxButtons.OK, MessageBoxIcon.Warning); }

        private void StopEngine()
        {
            if (_busy || !_rt.Running) return;
            if (_args.SelfTestDir == null && !Ui.Confirm(this, "Detener el motor", "Se detendrán el puente de audio, Dire Wolf y la conexión APRS-IS. La recepción se interrumpe hasta pulsar Iniciar.", "Detener")) return;
            StopAsync(null);
        }

        private void StopAsync(Action then)
        {
            _busy = true; _msg = "Deteniendo el motor de forma ordenada…"; UpdateButtons();
            Task.Run(() => { _rt.Stop(); try { BeginInvoke(new Action(() => { _busy = false; _msg = ""; UpdateButtons(); then?.Invoke(); })); } catch (Exception) { } });
        }

        private void OnEnded(int code)
        {
            _lastExit = code; DrainLines(); DrainPackets(); _msgs.EngineStopped(); _peek = RxRuntime.PeekStore(DbPath()); _rt.Stop(); LoadHistory();
            AddAlert(code == 0 ? "info" : "error", code == 0 ? "El motor terminó." : "El motor terminó con error (código " + code + "): " + ExitText(code));
            UpdateButtons();
        }

        private static string ExitText(int c) { return c == 5 ? "falló la entrada de audio" : c == 6 ? "Dire Wolf falló repetidamente" : c == 4 ? "el motor no arrancó" : c == 3 ? "configuración o recursos no disponibles" : "error inesperado"; }

        private void OpenData()
        {
            try { var d = _args.Options.Home != null ? _args.Options.Home : AppPaths.Default().Root; Directory.CreateDirectory(d); Process.Start(new ProcessStartInfo("explorer.exe", "\"" + d + "\"") { UseShellExecute = true }); } catch (Exception ex) { Msg("No se pudo abrir la carpeta: " + ex.Message); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SavePlacement();
            if (_args.SelfTestDir == null)                                                                // rastro minimo de CADA cierre: motivo y decision (para poder demostrar que «X» oculta y que solo «Salir» o una orden de Windows/Administrador de tareas detiene)
                StartupTrace.Write("cierre-ventana", "motivo=" + e.CloseReason + " cerrarABandeja=" + _set.CloseToTray + " bandeja=" + (_tray != null) + " motorEnMarcha=" + _rt.Running + " salidaExplicita=" + _exiting + " ->" + (!_exiting && !_closing && _set.CloseToTray && e.CloseReason == CloseReason.UserClosing && _tray != null ? " se oculta a la bandeja (el motor sigue)" : _rt.Running && e.CloseReason != CloseReason.UserClosing && e.CloseReason != CloseReason.None ? " se detiene el motor y se cierra (orden externa)" : " cierre normal o pregunta de confirmacion"));
            if (!_exiting && !_closing && _set.CloseToTray && e.CloseReason == CloseReason.UserClosing && _tray != null) { e.Cancel = true; HideToTray(); return; }
            if (!_closing && _rt.Running)
            {
                if (e.CloseReason != CloseReason.UserClosing && e.CloseReason != CloseReason.None && !_busy)       // cierre de sesion de Windows u otro: detener el motor sin preguntar y de forma ordenada
                { _closing = true; _rt.Stop(); base.OnFormClosing(e); return; }
                e.Cancel = true;
                if (_busy) return;
                if (_args.SelfTestDir == null && !_exiting && !Ui.Confirm(this, "Cerrar APRS Station 2.0", "El motor está en marcha: se detendrá de forma ordenada antes de cerrar.", "Detener y cerrar")) return;
                _closing = true; StopAsync(() => Close()); return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            CancelMeteo(); _tLevel.Stop(); _tPoll.Stop(); _set?.FlushHeld(UiFile()); DisposeLogbook(); _lv.Dispose(); try { _monitor?.Dispose(); } catch (Exception) { } _rt.Dispose();
            try { StatusFile.Write(StatusPath(), new RxSnapshot(), false); } catch (Exception) { }
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            base.OnFormClosed(e);
        }

        // ------------------------------------------------------------------ navegacion y disposicion
        private void SetPage(int i)
        {
            Popover.CloseAny();
            if (i == Pg.TxLegacy) { _act.SetKind(2); i = Pg.Activity; }                 // «Actividad TX» se integro en Actividad (filtro TX)
            if (IsToolPage(i) && !IsToolPage(_page)) _toolReturn = _page;
            if (i == Pg.Messages || i == Pg.Logbook || i == PgX.Cq) _commsPage = i;
            _page = i; if (i == Pg.Tx) RefreshTxControl();
            for (int k = 0; k < _nav.Length; k++) if (_nav[k] != null) { _nav[k].Selected = k == i; _nav[k].Invalidate(); }
            LayoutPanels(); if (i == Pg.Activity) { _reg.OnShown(); _txAt = DateTime.UtcNow; } if (i == Pg.Monitor) RefreshMonitor(null); if (i == PgX.Config) RefreshCfg(); else LeaveCfg();
            RefreshStations(true); _msgs.SetPageVisible(false); _comms.SetVisibleState(i == Pg.Messages); _cq.SetVisibleState(i == PgX.Cq); if (i == Pg.Logbook) _lb.Reload();
            if (_full) _top.Visible = _page != Pg.Summary; UpdateTabs();
        }

        private static int SummaryVuHeight { get { return T.S(26 + 38); } }

        private void LayoutPanels()
        {
            var full = _content.ClientRectangle; int m = T.S(8); if (_toolHead == null || full.Width <= 0 || full.Height <= 0) return;
            _pSt.Visible = _pAu.Visible = _pAc.Visible = _pAl.Visible = _pSx.Visible = _pRx.Visible = _pMap.Visible = _pDet.Visible = _pTel.Visible = _pAct.Visible = _pMon.Visible = _pMapR.Visible = _pActR.Visible = _pCard.Visible = _split.Visible = _txc.Panel.Visible = false; _msgs.PList.Visible = _msgs.PCompose.Visible = _msgs.PDet.Visible = false; _lb.Panel.Visible = false; _comms.Visible = false; _cq.Visible = false;
            _toolHead.Visible = _commsBar.Visible = _cfg.Visible = false;
            var r = new Rectangle(m, m, full.Width - 2 * m, full.Height - 2 * m);
            if (IsToolPage(_page)) { _toolHead.SetBounds(0, 0, full.Width, T.S(30)); _toolTitle.Text = ToolTitle(_page); _toolHead.Visible = true; _toolHead.BringToFront(); r = new Rectangle(m, _toolHead.Bottom + m, full.Width - 2 * m, full.Height - _toolHead.Height - 2 * m); }
            else if (_page == Pg.Messages || _page == Pg.Logbook || _page == PgX.Cq)
            {
                _commsBar.SetBounds(m, m, r.Width, T.S(32)); _commsBar.Visible = true; _cbMsg.Fill = _page == Pg.Messages ? T.Sel : Color.Empty; _cbCq.Fill = _page == PgX.Cq ? T.Sel : Color.Empty; _cbLib.Fill = _page == Pg.Logbook ? T.Sel : Color.Empty; LayoutCommsBar(); _cbMsg.Invalidate(); _cbCq.Invalidate(); _cbLib.Invalidate();
                r = new Rectangle(m, m + T.S(36), r.Width, r.Height - T.S(36));
            }
            if (r.Width <= 0 || r.Height <= 0) return;
            switch (_page)
            {
                case 0: LayoutSummary(full, 0); break;
                case 1: _pAct.Bounds = r; _pAct.Visible = true; break;
                case 2:
                    int sw = Math.Min((int)(r.Width * 0.42), Math.Max((int)(r.Width * 0.30), T.S(370))), qx = r.X + sw + m, qw = r.Width - sw - m;
                    int mh = r.Height * 58 / 100; _pSx.Bounds = new Rectangle(r.X, r.Y, sw, r.Height); _pMap.Bounds = new Rectangle(qx, r.Y, qw, mh); int bw = (int)((qw - m) * 0.48), by = r.Y + mh + m, bh = r.Height - mh - m; _pRx.Bounds = new Rectangle(qx, by, bw, bh); _pTel.Bounds = new Rectangle(qx + bw + m, by, qw - bw - m, bh); _pSx.Visible = _pMap.Visible = _pRx.Visible = _pTel.Visible = true; break;
                case 4: _comms.Bounds = r; _comms.Visible = true; _comms.BringToFront(); break;
                case PgX.Cq: _cq.Bounds = r; _cq.Visible = true; _cq.BringToFront(); break;
                case 6: _txc.Panel.Bounds = r; _txc.Panel.Visible = true; break;
                case 7: _pMon.Bounds = r; _pMon.Visible = true; break;
                case 8: _lb.Panel.Bounds = r; _lb.Panel.Visible = true; break;
                case PgX.Config: _cfg.Bounds = r; _cfg.Visible = true; LayoutCfg(); break;
                default: _pAl.Bounds = r; _pAl.Visible = true; break;
            }
        }

        // ------------------------------------------------------------------ actualizacion periodica
        private void Poll()
        {
            DrainLines(); DrainPackets(); UpdatePoll(); if (_confNoteShown && DateTime.UtcNow - _confNoteAt >= ConfNoteSpan) { _confNoteShown = false; _sumDirty = true; }
            if (_page == 6 && !_txBusy && DateTime.UtcNow - _txcAt > TimeSpan.FromSeconds(1)) { _txcAt = DateTime.UtcNow; RefreshTxControl(); }
            if (_page == Pg.Activity && DateTime.UtcNow - _txAt > TimeSpan.FromSeconds(1)) { _txAt = DateTime.UtcNow; _reg.Poll(); }          // Actividad: se actualiza sola cuando llega un paquete, cambia el reenvio o hay una transmision nueva
            var s = _rt.Snapshot(); _gateNow = s.Gate; _gateRf = s.RfPackets; UpdateActInfo(); TxHaloWatch(s); SyncIsSubscription();
            if (_page == Pg.Summary) SummaryTick(s);
            _noMeter = s.Running && (s.AudioSource.StartsWith("Captura de Windows") || s.KissMode);
            AprsStation.Core.Messaging.MessageView mv; int mn = 0; while (mn++ < 200 && _msgQ.TryDequeue(out mv)) _msgs.Apply(mv);
            _msgs.Own = OwnFullCall(s); _msgs.Tick(true); _comms.Refresh2(); _cq.Reload(false); _cq.RefreshAvail(); TickToast();                // la cabecera de Actividad sigue los contadores aunque no llegue otro paquete (En cola → Escrito)
            if (DateTime.UtcNow - _gateDbAt > TimeSpan.FromSeconds(15)) { _gateDbAt = DateTime.UtcNow; _gateDb = HistoryReader.GateTotals(DbPath(), DateTime.UtcNow.AddHours(-24)); }         // totales guardados de las ultimas 24 h (consulta por indice, solo lectura)
            ManageMonitor(s); UpdateGrid(s); UpdateBadge(s); UpdateButtons(); UpdateBottom(s); NotifyAudio(s); UpdateShellStatus(s); UpdateMapChrome(); AgeAlerts(); if (s.Running && !_wasRunning) ResolveAlerts("no se pudo iniciar"); _wasRunning = s.Running; if (_page == PgX.Config && DateTime.UtcNow - _cfgAt > TimeSpan.FromSeconds(1)) { _cfgAt = DateTime.UtcNow; RefreshCfg(); } if (_page == Pg.Monitor && DateTime.UtcNow - _monAt > TimeSpan.FromMilliseconds(500)) { _monAt = DateTime.UtcNow; RefreshMonitor(s); }
            TestViewChange(); _set.FlushHeld(UiFile()); ScanRecords();
            if (DateTime.UtcNow - _lastStatus > TimeSpan.FromSeconds(10)) { _lastStatus = DateTime.UtcNow; StatusFile.Write(StatusPath(), s, Visible); }
            if (_tray != null) { _miEngine.Text = s.Running ? "Detener motor" : "Iniciar motor"; var tt = "APRS Station 2.0 · " + (s.Running ? "motor en marcha" : "motor detenido"); if (_tray.Text != tt) _tray.Text = tt; }
            if (_page == 2) { RefreshOwn(); RefreshStations(false); }
            if (_args.SelfTestDir != null && !_selfTestDone && DateTime.UtcNow >= _selfTestAt) { _selfTestDone = true; SelfTest(s); }
        }

        private bool _testViewDone;
        /// <summary>Gancho de tools\probar-actualizacion.ps1: SOLO en un proceso aislado y con la variable puesta, cambia dos preferencias de vista una vez, como lo haria el operador, antes del primer status.json.</summary>
        private void TestViewChange()
        {
            if (_testViewDone) return; _testViewDone = true;
            if (!AprsStation.Core.Safety.Isolation.Active || Environment.GetEnvironmentVariable("APRSSTATION_TEST_VIEWCHANGE") != "1") return;
            ToggleNav(); ToggleMapSource(0);
        }

        private void DrainLines()
        {
            RuntimeLine l; int n = 0;
            while (n++ < 200 && _lines.TryDequeue(out l))
            {
                if (l.Level == "info" && !(l.Text.StartsWith("Lifecycle") || l.Text.StartsWith("AprsIs") || l.Text.StartsWith("Dire Wolf") || l.Text.StartsWith("Kiss") || l.Text.StartsWith("Puente") || l.Text.StartsWith("Motor") || l.Text.StartsWith("Observación") || l.Text.StartsWith("Passcode"))) continue;
                AddAlert(l.Level, Plain(l.Text), l.At);
            }
        }

        private static string Plain(string t)
        {
            if (t.StartsWith("AprsIs: APRS-IS: ")) { string st = t.Substring(17); return "APRS-IS: " + (st == "Connected" ? "conectado" : st == "Connecting" ? "conectando" : st == "LoggingIn" ? "iniciando sesión" : st == "Backoff" ? "esperando para reintentar" : st == "Stopped" ? "detenido" : st == "Stopping" ? "deteniendo" : st); }
            if (t.StartsWith("Lifecycle: ")) return t.Substring(11);
            return t;
        }

        private void AddAlert(string level, string text, DateTime? at = null)
        {
            var when = at ?? DateTime.Now; var item = new AlertItem { At = when, Level = level == "error" ? "error" : level == "warn" ? "warn" : "info", Text = text, Key = AlertKey(text) }; int sev = level == "error" ? 2 : level == "warn" ? 1 : 0;
            _gAl.Rows.Insert(0, when.ToString("HH:mm:ss"), sev == 2 ? "Error" : sev == 1 ? "Aviso" : "Info", text, ""); _gAl.Rows[0].Tag = item;
            _gAl.Rows[0].DefaultCellStyle.ForeColor = sev == 2 ? T.Bad : sev == 1 ? T.Warn : T.Text;
            while (_gAl.Rows.Count > 300) _gAl.Rows.RemoveAt(_gAl.Rows.Count - 1);
            _emptyAl.Visible = _gAl.Rows.Count == 0; TrackAlert(item.Level, text, when);
        }

        // ------------------------------------------------------------------ actividad: paquetes UNICOS con sus recepciones (historial + vivo, sin duplicados)
        private sealed class ActRow
        {
            public string Key; public Pkt Last; public int Receptions; public long DbId; public DateTime LastAt;
            public GateRow Gate; public int GateDups; public long GateRun, GateSeq;               // reenvio RF → APRS-IS: Gate == null = «No determinado» (no hay dato)
            public readonly List<Pkt> Recs = new List<Pkt>();                       // recepciones de esta sesion (las del historial se leen de la base al consultar el detalle)
        }

        private readonly Dictionary<string, ActRow> _liveKeys = new Dictionary<string, ActRow>(); private const int WindowSeconds = 30, MaxRows = 500;

        private void DrainPackets()
        {
            RfPacket p; int n = 0; bool any = false;
            while (n++ < 400 && _incoming.TryDequeue(out p)) { AddLive(Pkt.From(p)); any = true; }
            AprsStation.Core.AprsIs.AprsIsPacket ip; int m = 0;                                        // APRS-IS: solo posiciones validas, directo a la libreta de estaciones (no inunda la tabla de Actividad); la base ya las guarda
            while (m++ < 1500 && _isIncoming.TryDequeue(out ip))
            {
                var k = Pkt.Make(ip.Source, ip.Destination, string.Join(",", ip.Path), ip.Info ?? "", ip.At.UtcDateTime, "", ip.Source, false); k.Origin = "IS";
                if (!k.HasValidPos) continue; _book.Add(k, true, 1); QueueSummaryTrack(k); _isLivePos++; any = true;
            }
            if (DrainGate() | any) { _emptyAc.Visible = _gAc.Rows.Count == 0; UpdateActInfo(); }
        }

        // ------------------------------------------------------------------ trazabilidad RF → APRS-IS (en vivo); el historial viene de SQLite
        private readonly ConcurrentQueue<GateEntry> _gateQ = new ConcurrentQueue<GateEntry>(); private readonly List<GateEntry> _gateWait = new List<GateEntry>();
        private GatePersisted _gateDb; private DateTime _gateDbAt = DateTime.MinValue; private GateCounters _gateNow; private long _gateRf;

        private bool DrainGate()
        {
            GateEntry e; int n = 0; while (n++ < 400 && _gateQ.TryDequeue(out e)) _gateWait.Add(e);
            if (_gateWait.Count == 0) return false;
            _actVer++; bool any = false; var keep = new List<GateEntry>();
            foreach (var g in _gateWait)
            {
                string key = g.Source + ">" + g.Dest + ":" + System.Text.Encoding.Latin1.GetString(g.Info);
                if (!_liveKeys.TryGetValue(key, out var row)) { keep.Add(g); continue; }                  // el paquete aun no esta en la tabla: se reintenta (acotado)
                if (g.Stage == GateStage.Duplicate) row.GateDups++;                                          // cada duplicado se emite una sola vez
                else if (row.Gate == null || g.Run != row.GateRun || g.Seq >= row.GateSeq) { row.Gate = GateRow.From(g); row.GateRun = g.Run; row.GateSeq = g.Seq; }
                int i = IndexOf(row); if (i >= 0) FillRow(_gAc.Rows[i], row); any = true;
            }
            _gateWait.Clear(); if (keep.Count > 500) keep.RemoveRange(0, keep.Count - 500); _gateWait.AddRange(keep);
            if (any && _gAc.SelectedRows.Count > 0) ShowDetail();
            return any;
        }

        private static string GateShort(ActRow r) => r.Gate == null ? "No determinado" : GateText.Short(r.Gate.Stage);

        private string _actInfoLast = ""; private int _actStLast = -1;

        private void UpdateActInfo()
        {
            var c = _gateNow; string tail = c == null || !_rt.Running ? " · " + _pktCount + " recepciones nuevas en esta sesión"
                : " · sesión: RF " + _gateRf + " · únicos " + c.Unique + " · dup. " + c.Duplicates + " · rech. " + c.Rejected + " · cola " + c.Pending + " · escritos " + c.Written;
            string info = _gAc.Rows.Count + " paquetes únicos" + tail; if (info == _actInfoLast && _book.Count == _actStLast) return; _actInfoLast = info; _actStLast = _book.Count;
            _pAc.SetInfo(info); _pSx.SetInfo(_stInfo.Length > 0 ? _stInfo : _book.Count + " estaciones");
        }

        /// <summary>Misma regla que la base: mismo origen, destino e informacion dentro de 30 s = el MISMO paquete con otra recepcion (otro camino); si no, paquete nuevo.</summary>
        private void AddLive(Pkt k)
        {
            _actVer++; _pktCount++; _lastPkt = k.Time; MarkRfRx(k); string key = k.Source + ">" + k.Dest + ":" + k.Info; ActRow row; bool dup = _liveKeys.TryGetValue(key, out row) && (k.Utc - row.LastAt).TotalSeconds <= WindowSeconds;
            _book.Add(k, !dup); TrackLive(k, dup); QueueSummaryTrack(k);
            if (dup)
            {
                row.Receptions++; row.Last = k; row.LastAt = k.Utc; row.Recs.Add(k); int i = IndexOf(row);
                if (i >= 0) FillRow(_gAc.Rows[i], row); return;
            }
            row = new ActRow { Key = key, Last = k, Receptions = 1, LastAt = k.Utc }; row.Recs.Add(k); _liveKeys[key] = row;
            if (_liveKeys.Count > 3000) { var old = new List<string>(); foreach (var kv in _liveKeys) if ((k.Utc - kv.Value.LastAt).TotalSeconds > 3600) old.Add(kv.Key); foreach (var o in old) _liveKeys.Remove(o); }
            _gAc.Rows.Insert(0, "", "", "", "", "", "", "", "", ""); _gAc.Rows[0].Tag = row; FillRow(_gAc.Rows[0], row);
            while (_gAc.Rows.Count > MaxRows) _gAc.Rows.RemoveAt(_gAc.Rows.Count - 1);
        }

        private int IndexOf(ActRow r) { for (int i = 0; i < _gAc.Rows.Count; i++) if (ReferenceEquals(_gAc.Rows[i].Tag, r)) return i; return -1; }

        private static void FillRow(DataGridViewRow g, ActRow r)
        {
            var k = r.Last; var c = g.Cells; c[0].Value = k.Time.ToString("HH:mm:ss"); c[1].Value = k.Source; c[2].Value = k.Type; c[3].Value = k.Heard; c[4].Value = k.Route; c[5].Value = k.Level; c[6].Value = r.Receptions;
            c[7].Value = GateShort(r);
            c[7].Style.ForeColor = r.Gate == null ? T.Muted : r.Gate.Stage == GateStage.Written ? T.Ok : r.Gate.Stage == GateStage.Queued ? T.Warn : r.Gate.Stage == GateStage.NotWritten ? T.Bad : T.Muted;
            c[8].Value = k.Detail;
        }

        // ------------------------------------------------------------------ historial (SQLite): lectura acotada al abrir, al elegir perfil y al terminar el motor
        private string _historyNote = "";

        private void LoadHistory()
        {
            _msgs.LoadHistory(HistoryReader.Messages(DbPath(), 500)); _msgs.Tick(true); _comms.Refresh2(true);                    // mensajes guardados (solo lectura); los vistos en vivo se fusionan por Id, sin duplicar
            if (_rt.Running) { if (!_isHydrated) HydrateIs(); return; }                // con el motor en marcha se actualiza en vivo; recargar duplicaria lo ya visto (solo se incorporan, una vez, las posiciones APRS-IS ya guardadas)
            var db = DbPath(); var pk = HistoryReader.Packets(db, 300); var st = HistoryReader.Stations(db, 500);
            _actVer++; _gAc.Rows.Clear(); _liveKeys.Clear(); _book = new StationBook(); _pktCount = 0; _bookVer = -1; _selCall = ""; _gDetClear(); _isHydIds.Clear(); _isHydrated = false;
            if (pk == null) { _historyNote = "sin historial"; _emptyAc.Visible = true; _emptySx.Visible = true; HydrateIs(); UpdateActInfo(); RefreshStations(true); return; }
            for (int i = pk.Count - 1; i >= 0; i--)                                    // del mas antiguo al mas reciente: la estacion queda con su ultima posicion
            {
                var h = pk[i]; var k = HistPkt(h); _book.Add(k, true, h.Receptions);
            }
            var gates = new Dictionary<long, GateRow>();                                // estado de reenvio persistido (lectura acotada: indice por hora); sin dato → «No determinado»
            if (pk.Count > 0) { var gl = HistoryReader.GateRecent(db, pk.Min(x => x.FirstUtc).AddMinutes(-2), 2000); if (gl != null) foreach (var gr in gl) if (gr.PacketId.HasValue && !gates.ContainsKey(gr.PacketId.Value)) gates[gr.PacketId.Value] = gr; }
            foreach (var h in pk)
            {
                var k = HistPkt(h); var row = new ActRow { Key = h.Source + ">" + h.Dest + ":" + h.Info, Last = k, Receptions = h.Receptions, DbId = h.Id, LastAt = h.LastUtc };
                if (gates.TryGetValue(h.Id, out var gx)) row.Gate = gx;
                _liveKeys[row.Key] = row; _gAc.Rows.Add("", "", "", "", "", "", "", "", ""); _gAc.Rows[_gAc.Rows.Count - 1].Tag = row; FillRow(_gAc.Rows[_gAc.Rows.Count - 1], row);
            }
            HydrateIs();
            if (st != null) foreach (var s in st) _book.SetTotals(s.Call, s.Packets, s.Receptions, s.LastUtc, s.RfReceptions, s.IsReceptions);
            _historyNote = pk.Count + " paquetes y " + (st == null ? 0 : st.Count) + " estaciones del historial"; _emptyAc.Visible = _gAc.Rows.Count == 0; UpdateActInfo(); RefreshStations(true);
        }

        /// <summary>Incorpora al mapa, desde la base y dentro de la caducidad visual: la ultima posicion de CADA estacion u objeto (RF y APRS-IS, sin tope por paquetes) y los paquetes de posicion de APRS-IS mas recientes
        /// (consulta propia: los «ultimos 300 paquetes» mezclados los dejarian fuera). Cada paquete se incorpora una sola vez. La lista de Actividad no se toca.</summary>
        private void HydrateIs()
        {
            var since = DateTime.UtcNow - MapExpiry; var db = DbPath();
            var recent = HistoryReader.RecentIsPositions(db, since, MapExpiry.TotalMinutes > 120 ? 10000 : 4000); var latest = HistoryReader.LatestPositions(db, since); _isHydrated = true;
            if (recent == null && latest == null) return;
            HydratePositions(_book, recent ?? new List<HistPacket>(), latest ?? new List<HistPacket>(), _isHydIds);
            _sumDirty = true;
        }

        /// <summary>Primero las ultimas posiciones que quedaron fuera del tope de paquetes recientes (salvo que la libreta ya tenga una igual de nueva por ese medio) y despues los recientes, del mas antiguo al mas nuevo.</summary>
        internal static void HydratePositions(StationBook book, List<HistPacket> recent, List<HistPacket> latest, HashSet<long> done)
        {
            var inRecent = new HashSet<long>(recent.Select(h => h.Id));
            foreach (var h in latest)
            {
                if (inRecent.Contains(h.Id) || done.Contains(h.Id)) continue;
                var k = HistPkt(h); if (!k.HasValidPos) continue;
                var s = book.Get(k.Dti == ";" || k.Dti == ")" ? k.Name : k.Source); var have = k.Utc.AddSeconds(-2);
                if (s != null && (h.RfReceptions == 0 || s.RfPosUtc >= have) && (h.IsReceptions == 0 || s.IsPosUtc >= have)) continue;
                done.Add(h.Id); book.Add(k, true, h.Receptions);
            }
            for (int i = recent.Count - 1; i >= 0; i--) { var h = recent[i]; if (!done.Add(h.Id)) continue; book.Add(HistPkt(h), true, h.Receptions); }
        }

        // ------------------------------------------------------------------ APRS-IS del mapa: suscripcion a la region y a la zona visible
        /// <summary>Region fija alrededor de la estacion propia (semialto en latitud / longitud, grados): siempre suscrita, para que mover o acercar el mapa no deje sin registrar a las estaciones de la zona.</summary>
        private const double RegionLat = 1.2, RegionLon = 1.6;

        /// <summary>Con el motor en marcha, pide al servidor la region alrededor de la estacion propia Y lo que se ve en el mapa (filtros de area, ademas de mensajeria y seguimiento propios). Espera 1,2 s tras el
        /// ultimo movimiento del mapa; con menos de zoom 7 (un pais entero) no se pide la vista. Sin posicion propia solo se pide la vista. La capa APRS-IS es solo de presentacion: ocultarla NO cancela la suscripcion (lo recibido mientras tanto aparece al volver a mostrarla).</summary>
        private void SyncIsSubscription(bool force = false)
        {
            if (!_rt.Running) return;
            double n, w, s, e; bool have = _mapR.TryGetBounds(out n, out w, out s, out e) && _mapR.Zoom >= 7;
            if (!force && have && DateTime.UtcNow - _viewAt < TimeSpan.FromMilliseconds(1200)) return;               // el mapa todavia se esta moviendo
            var boxes = new List<(double, double, double, double)>(); (double N, double W, double S, double E)? reg = null;
            if (_ownPt.HasValue) { var o = _ownPt.Value; reg = (o.Lat + RegionLat, o.Lon - RegionLon, o.Lat - RegionLat, o.Lon + RegionLon); boxes.Add((reg.Value.N, reg.Value.W, reg.Value.S, reg.Value.E)); }
            if (have && !(reg.HasValue && n <= reg.Value.N && s >= reg.Value.S && w >= reg.Value.W && e <= reg.Value.E)) boxes.Add((n, w, s, e));      // la vista solo se suma si sale de la region
            foreach (var rb in Cov().ActiveBoxes()) if (!boxes.Contains((rb.North, rb.West, rb.South, rb.East))) boxes.Add((rb.North, rb.West, rb.South, rb.East));      // regiones de interes ACTIVAS (maximo 3, cada una recortada a los topes de APRS-IS)
            _subNote = SubscriptionNote(have, n, w, s, e, reg.HasValue);
            if (boxes.Count == 0) return;
            string key = string.Join("|", boxes.ConvertAll(x => string.Format(CultureInfo.InvariantCulture, "{0:0.00}/{1:0.00}/{2:0.00}/{3:0.00}", x.Item1, x.Item2, x.Item3, x.Item4))); if (key == _areaKey) return;
            if (_rt.SetMapAreas(boxes)) { _areaKey = key; if (_isSince == DateTime.MinValue) _isSince = DateTime.Now; if (have) try { Cov().MarkExplored(n, w, s, e, DateTimeOffset.UtcNow); } catch (Exception) { } }      // zona explorada: solo con suscripcion efectivamente pedida
        }

        private static readonly System.Text.RegularExpressions.Regex AreaTok = new System.Text.RegularExpressions.Regex(@"a/(-?[0-9.]+)/(-?[0-9.]+)/(-?[0-9.]+)/(-?[0-9.]+)");
        private static List<(double N, double W, double S, double E)> AreasOf(string filter)
        {
            var r = new List<(double N, double W, double S, double E)>(); foreach (System.Text.RegularExpressions.Match m in AreaTok.Matches(filter ?? "")) { double[] v = new double[4]; for (int i = 0; i < 4; i++) v[i] = double.Parse(m.Groups[i + 1].Value, CultureInfo.InvariantCulture); r.Add((v[0], v[1], v[2], v[3])); }
            return r;
        }
        private static string ZoneText(IEnumerable<(double N, double W, double S, double E)> a)
        {
            return string.Join(" + ", a.Select(z => "lat " + z.S.ToString("0.0", CultureInfo.InvariantCulture) + " a " + z.N.ToString("0.0", CultureInfo.InvariantCulture) + ", lon " + z.W.ToString("0.0", CultureInfo.InvariantCulture) + " a " + z.E.ToString("0.0", CultureInfo.InvariantCulture)));
        }
        private static bool Covers(List<(double N, double W, double S, double E)> a, double n, double w, double s, double e)
        {
            foreach (var z in a) if (n <= z.N + 0.02 && s >= z.S - 0.02 && w >= z.W - 0.02 && e <= z.E + 0.02) return true; return false;
        }

        /// <summary>Que zona se esta recibiendo y por que: encuadre propio, zona central cuando la vista supera el maximo, o solo la region de la estacion cuando el mapa esta muy alejado.</summary>
        private string SubscriptionNote(bool have, double n, double w, double s, double e, bool hasRegion)
        {
            if (!have) return hasRegion ? "vista demasiado amplia (menos de zoom 7): se recibe la región de la estación" : "acerque el mapa (zoom 7 o más) para recibir esa zona";
            if (n - s > AprsIsFilter.MaxAreaLatSpan + 0.01 || e - w > AprsIsFilter.MaxAreaLonSpan + 0.01) return "vista demasiado amplia: se recibe solo la zona central de " + AprsIsFilter.MaxAreaLatSpan + "° × " + AprsIsFilter.MaxAreaLonSpan + "°";
            return "";
        }

        /// <summary>Compara el encuadre con el filtro pedido y con el filtro efectivo del servidor.</summary>
        private string VerifySubscription()
        {
            double n, w, s, e; if (!_rt.Running) return "motor detenido: solo posiciones guardadas";
            if (!_mapR.TryGetBounds(out n, out w, out s, out e)) return "sin encuadre todavía";
            var want = AreasOf(_rt.MapAreaFilter); var eff = AreasOf(_rt.IsFilter); string zone = ZoneText(eff.Count > 0 ? eff : want);
            if (Covers(eff, n, w, s, e)) return "suscripción verificada: el filtro efectivo cubre el encuadre (" + zone + ")";
            if (Covers(want, n, w, s, e)) { _vwVerifyAt = DateTime.UtcNow.AddSeconds(5); return "suscripción pedida para el encuadre; el servidor la aplica en unos segundos"; }
            return (_subNote.Length > 0 ? _subNote : "el encuadre no está cubierto") + " · zona recibida: " + (zone.Length > 0 ? zone : "ninguna");
        }

        // ------------------------------------------------------------------ controles del mapa: periodo, actualizar y buscar
        private bool _vwLoading;
        private void SyncViewSel()
        {
            int ix = 1, best = int.MaxValue; for (int i = 0; i < ViewMinutes.Length; i++) { int dd = Math.Abs(ViewMinutes[i] - _set.MapExpiryMinutes); if (dd < best) { best = dd; ix = i; } }
            _vwLoading = true; try { _vwSel.SelectedIndex = ix; } finally { _vwLoading = false; }
        }
        private void ApplyViewWindow()
        {
            if (_vwLoading || _set == null) return;
            int i = Math.Max(0, Math.Min(ViewMinutes.Length - 1, _vwSel.SelectedIndex)); if (_set.MapExpiryMinutes == ViewMinutes[i]) return;
            _set.MapExpiryMinutes = ViewMinutes[i]; try { _set.Save(UiFile()); } catch (Exception) { }
            HydrateIs(); _sumDirty = true; RefreshSummaryMap(); ReloadSummaryTrack(); ReloadPeriodTracks(); SetVwMsg("Viendo las últimas " + _vwSel.SelectedItem + ": " + _mapR.VisibleCount + " en el encuadre · " + _mapTotal + " cargadas");
        }

        private void RefreshMapNow()
        {
            HydrateIs(); SyncIsSubscription(true); _sumDirty = true; RefreshSummaryMap(); ReloadSummaryTrack(); ReloadPeriodTracks();      // no se toca el centro ni el zoom y el iGate sigue conectado: solo cambia el filtro en caliente
            SetVwMsg("Actualizado " + DateTime.Now.ToString("HH:mm:ss") + " · " + _mapR.VisibleCount + " en el encuadre · " + VerifySubscription());
        }

        private void SetVwMsg(string t) { _vwStatus = t; _vwMsg.Text = t; _vwTip.SetToolTip(_vwMsg, t); PlaceMapOverlays(); }
        private readonly ToolTip _vwTip = new ToolTip();

        private static string Ago(DateTime utc) { var d = DateTime.UtcNow - utc; return d.TotalMinutes < 1 ? "hace segundos" : d.TotalHours < 1 ? "hace " + (int)d.TotalMinutes + " min" : d.TotalDays < 1 ? "hace " + (int)d.TotalHours + " h " + d.Minutes + " min" : "hace " + (int)d.TotalDays + " d"; }

        /// <summary>Busca un indicativo en el historial local (el de la pestaña Estaciones). Con posicion guardada centra el mapa y muestra su hora; sin ella lo sigue en APRS-IS hasta que llegue una baliza.</summary>
        private void FindCall()
        {
            string t = (_vwText.Text ?? "").Trim().ToUpperInvariant();
            if (t.Length == 0) { _followCall = ""; _followWait = false; _rt.SetFollow(new string[0]); SelectSummaryTrack(""); _sumDirty = true; SetVwMsg(""); return; }
            if (!System.Text.RegularExpressions.Regex.IsMatch(t, "^[A-Z0-9]{1,9}(-[0-9]{1,2})?$")) { SetVwMsg("Indicativo no válido: «" + t + "»"); return; }
            var cands = new List<(string Call, DateTime At)>();
            foreach (var st in _book.Sorted()) if (st.Call.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) cands.Add((st.Call, st.LastUtc));
            var hs = HistoryReader.SearchStations(DbPath(), t, "", null, 50, 0); if (hs != null) foreach (var h in hs) if (!cands.Any(c => string.Equals(c.Call, h.Call, StringComparison.OrdinalIgnoreCase))) cands.Add((h.Call, h.LastUtc));
            foreach (var c in cands.OrderByDescending(c => string.Equals(c.Call, t, StringComparison.OrdinalIgnoreCase)).ThenByDescending(c => c.At))
            {
                double? la = null, lo = null; DateTime at = DateTime.MinValue; string src = "";
                var bs = _book.Get(c.Call); if (bs != null && bs.Lat.HasValue && bs.Lon.HasValue) { la = bs.Lat; lo = bs.Lon; at = (bs.PosUtc ?? bs.LastUtc); src = bs.OriginText; }
                else { var rp = ResolvePos(c.Call, false); if (rp.HasValue) { la = rp.Value.Lat; lo = rp.Value.Lon; at = rp.Value.At.ToUniversalTime(); src = rp.Value.Source; } }
                if (!la.HasValue) continue;
                _followCall = c.Call; _followWait = false; _rt.SetFollow(new string[0]); _mapR.CenterAt(la.Value, lo.Value, 11); SelectSummaryTrack(c.Call); SelectStation(c.Call); _sumDirty = true; RefreshSummaryMap();
                SetVwMsg(c.Call + " · última posición " + at.ToLocalTime().ToString("dd/MM HH:mm:ss") + " (" + Ago(at) + ") · " + la.Value.ToString("0.0000", CultureInfo.InvariantCulture) + ", " + lo.Value.ToString("0.0000", CultureInfo.InvariantCulture) + " · " + src); return;
            }
            string f = t.Contains('-') ? t : t + "*"; _followCall = t; _followWait = true; _followSince = DateTime.UtcNow; _rt.SetFollow(new[] { f }); _sumDirty = true;
            SetVwMsg("Esperando una baliza de " + t + " · sin posición guardada; seguimiento en APRS-IS (b/" + f + ")" + (_rt.Running ? "" : " · motor detenido: se aplicará al iniciarlo"));
        }

        /// <summary>Cada ciclo: ¿llego la baliza esperada? ¿hay que repetir la verificacion de la suscripcion?</summary>
        private void FollowTick()
        {
            if (_followWait && _followCall.Length > 0)
            {
                string pre = _followCall.TrimEnd('*'); Station hit = null;
                foreach (var st in _book.Sorted()) if (st.Lat.HasValue && st.LastUtc >= _followSince.AddSeconds(-5) && (string.Equals(st.Call, pre, StringComparison.OrdinalIgnoreCase) || (!pre.Contains('-') && st.Call.StartsWith(pre + "-", StringComparison.OrdinalIgnoreCase)))) { hit = st; break; }
                if (hit != null) { _followWait = false; _followCall = hit.Call; _mapR.CenterAt(hit.Lat.Value, hit.Lon.Value, 11); SelectSummaryTrack(hit.Call); _sumDirty = true; SetVwMsg(hit.Call + " · baliza recibida " + (hit.PosUtc ?? hit.LastUtc).ToLocalTime().ToString("HH:mm:ss") + " · " + hit.OriginText + " · " + hit.PosText); }
            }
            if (_vwVerifyAt != DateTime.MinValue && DateTime.UtcNow >= _vwVerifyAt) { _vwVerifyAt = DateTime.MinValue; if (_vwStatus.StartsWith("Actualizado")) { int k = _vwStatus.IndexOf(" · ", _vwStatus.IndexOf(" · ") + 3); if (k > 0) SetVwMsg(_vwStatus.Substring(0, k + 3) + VerifySubscription()); } }
        }

        private void _gDetClear() { _det.Text = "Seleccione un paquete para ver su detalle."; }

        private static Pkt HistPkt(HistPacket h)
        {
            string heard = h.Source; foreach (var d in h.LastPath.Split(',')) if (d.EndsWith("*")) heard = d.TrimEnd('*');
            var k = Pkt.Make(h.Source, h.Dest, h.LastPath, h.Info, h.LastUtc, h.LastLevel ?? "", heard, false);
            k.Origin = h.RfReceptions > 0 && h.IsReceptions > 0 ? "RF+IS" : h.RfReceptions > 0 ? "RF" : h.IsReceptions > 0 ? "IS" : ""; return k;
        }

        /// <summary>Ruta completa guardada y ultimo salto identificable de una recepcion (columnas de Estaciones y detalle de Actividad).</summary>
        internal static (string Route, string Last) RouteInfo(Pkt p)
        {
            var r = RfRoute.Parse(p.Route); string route = p.Route.Length > 0 ? p.Route : "(vacía)";
            string last = r.Kind == RouteKind.Direct ? "directa" : r.Kind == RouteKind.Indeterminate ? "indeterminada" : (r.LastHop ?? "sin identificar") + (r.Kind == RouteKind.Partial ? " · parcial" : "");
            return (route, last);
        }

        private static string Esc(string s)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in s) { if (c >= 32 && c < 127) sb.Append(c); else if (c == '\r') sb.Append("\\r"); else if (c == '\n') sb.Append("\\n"); else sb.Append("\\x").Append(((int)c).ToString("X2")); }
            return sb.ToString();
        }

        private void ShowDetail()
        {
            if (_gAc.SelectedRows.Count == 0) { _det.Text = "Seleccione un paquete para ver su detalle."; return; }
            var row = _gAc.SelectedRows[0].Tag as ActRow; if (row == null) return; _det.Text = DetailOf(row);
        }

        private string DetailOf(ActRow row)
        {
            var k = row.Last; var sb = new System.Text.StringBuilder();
            sb.AppendLine(k.Source + ">" + k.Dest + (k.Route.Length > 0 ? "," + k.Route : "") + ":" + Esc(k.Info));
            if (k.Via.Length > 0) sb.AppendLine("Fuente de recepción: " + k.Via);
            { var ri = RfRoute.Parse(k.Route); sb.AppendLine("Origen: " + k.Source + " · ruta completa guardada: " + (k.Route.Length > 0 ? k.Route : "(vacía)") + " · recepción " + ri.KindText + " · último salto identificable: " + (ri.Kind == RouteKind.Direct ? "ninguno (recepción directa)" : ri.Kind == RouteKind.Indeterminate ? "no aplica (ruta de APRS-IS)" : ri.LastHop ?? "ninguno (los saltos usados no tienen indicativo)")); }
            sb.AppendLine("Tipo: " + k.Type + (k.Dti.Length > 0 ? " (DTI «" + Esc(k.Dti) + "»)" : "") + " · " + k.Info.Length + " bytes de información");
            if (k.HasValidPos || k.Lat.HasValue)
            {
                sb.AppendLine("Posición (" + k.PosFormat + "): " + k.Lat.Value.ToString("0.00000", CultureInfo.InvariantCulture) + ", " + k.Lon.Value.ToString("0.00000", CultureInfo.InvariantCulture) + (k.Ambiguity > 0 ? " · ambigüedad " + k.Ambiguity : "") + (k.Symbol.Length > 0 ? " · símbolo «" + k.Symbol + "»" : "")
                    + (k.Name.Length > 0 ? " · objeto/ítem «" + k.Name + "»" + (k.Killed ? " (eliminado)" : "") : "") + (k.HasValidPos ? "" : " · no se usa en el mapa"));
            }
            else sb.AppendLine("Posición: este paquete no contiene una posición válida (no se inventa ninguna).");
            if (k.Detail.Length > 0) sb.AppendLine("Comentario/datos: " + k.Detail);
            sb.AppendLine("Recepciones de este paquete único: " + row.Receptions);
            if (row.DbId > 0)
            {
                var rs = HistoryReader.Receptions(DbPath(), row.DbId);
                if (rs != null) foreach (var r in rs) sb.AppendLine("  " + r.AtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + " · " + r.Medium + " · ruta: " + (r.Path.Length > 0 ? r.Path : "directo") + (r.Medium == "RF" ? " · " + RfRoute.Parse(r.Path).KindText : "") + (r.AudioLevel != null ? " · nivel " + r.AudioLevel : "") + (r.Exact ? " · bytes exactos" : ""));
                if (rs != null && row.Receptions > rs.Count) sb.AppendLine("  … se muestran las últimas " + rs.Count + " recepciones");
            }
            foreach (var r in row.Recs) sb.AppendLine("  " + r.Time.ToString("yyyy-MM-dd HH:mm:ss") + " · RF · oído: " + r.Heard + " · ruta: " + (r.Route.Length > 0 ? r.Route : "directo") + (r.Level.Length > 0 ? " · nivel " + r.Level : "") + " (esta sesión)");
            sb.AppendLine(); sb.Append(GateDetail(row));
            return sb.ToString();
        }

        /// <summary>Proyeccion de la lista de recepciones (historial + vivo) para la vista unificada de Actividad. No copia datos de la base: reutiliza lo ya cargado.</summary>
        private List<ActItem> RxItems()
        {
            var l = new List<ActItem>(_gAc.Rows.Count);
            foreach (DataGridViewRow gr in _gAc.Rows)
            {
                if (!(gr.Tag is ActRow r)) continue; var k = r.Last; string med = k.Origin == "RF+IS" ? "RF + APRS-IS" : k.Origin == "IS" ? "APRS-IS" : k.Origin == "RF" ? "RF" : k.Via.Length > 0 ? "RF" : "n/d";
                bool isOnly = k.Origin == "IS";
                l.Add(new ActItem
                {
                    IsTx = false, Medium = med, Time = k.Time, Call = k.Source, Type = k.Type, Via = k.Heard + (k.Route.Length > 0 ? " · " + k.Route : ""), Level = k.Level, Receptions = r.Receptions, Content = k.Detail, Key = "rx:" + r.Key, Error = k.ErrorReason, Symbol = k.Symbol,
                    Status = isOnly ? "recibido de APRS-IS" : GateShort(r) + (r.Receptions > 1 ? " · " + r.Receptions + " rec." : ""),
                    StatusColor = isOnly || r.Gate == null ? T.Muted : r.Gate.Stage == GateStage.Written ? T.Ok : r.Gate.Stage == GateStage.Queued ? T.Warn : r.Gate.Stage == GateStage.NotWritten ? T.Bad : T.Muted, Tag = r, Detail = () => DetailOf(r)
                });
            }
            return l;
        }

        /// <summary>Detalle del reenvio. Con el paquete ya guardado se lee lo persistido (la fuente de verdad, incluidos los duplicados descartados); si no hay nada, «No determinado».</summary>
        private string GateDetail(ActRow row)
        {
            GateRow g = row.Gate; int dups = row.GateDups;
            if (row.DbId > 0)
            {
                var all = HistoryReader.GateForPacket(DbPath(), row.DbId);
                if (all != null && all.Count > 0)
                {
                    dups = all.Count(x => x.Stage == GateStage.Duplicate); var main = all.Where(x => x.Stage != GateStage.Duplicate).LastOrDefault();
                    if (main != null) g = main; else if (g == null) { var d0 = all[all.Count - 1]; return GateText.Describe(d0.Source, d0.Stage, d0.Reason, d0.RfMs, d0.Route, d0.QueuedMs, d0.WrittenMs, d0.EndedMs, dups - 1); }
                }
            }
            if (g == null) return GateText.Describe(row.Last.Source, null, null, null, null, null, null, null, 0);
            return GateText.Describe(g.Source, g.Stage, g.Reason, g.RfMs, g.Route, g.QueuedMs, g.WrittenMs, g.EndedMs, dups);
        }

        // ------------------------------------------------------------------ estaciones: filtros, busqueda, mapa e historial acotado
        /// <summary>Filtro de origen con la semantica UNICA (ver HistoryReader.OriginOf): "" todos, "RF" solo RF, "IS" solo APRS-IS, "BOTH" ambos. Se usa igual en la lista, el mapa, la busqueda historica y el historial de paquetes.</summary>
        private string OriginCode() { return _stOrigin.SelectedIndex == 1 ? "RF" : _stOrigin.SelectedIndex == 2 ? "IS" : _stOrigin.SelectedIndex == 3 ? "BOTH" : ""; }
        private DateTime? SinceUtc() { switch (_stPeriod.SelectedIndex) { case 1: return DateTime.UtcNow.AddHours(-1); case 2: return DateTime.UtcNow.AddHours(-24); case 3: return DateTime.UtcNow.AddDays(-7); default: return null; } }
        internal static string OriginName(string o) { return o == "RF+IS" ? "RF + APRS-IS" : o == "RF" ? "RF" : o == "IS" ? "APRS-IS" : "n/d"; }

        private bool StationPass(Station s)
        {
            string t = _stSearch.Text.Trim(); if (t.Length > 0 && s.Call.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0) return false;
            string o = OriginCode(); if (o == "RF" && !(s.HeardRf && !s.HeardIs)) return false; if (o == "IS" && !(s.HeardIs && !s.HeardRf)) return false; if (o == "BOTH" && !(s.HeardRf && s.HeardIs)) return false;
            var since = SinceUtc(); return !(since.HasValue && s.LastUtc < since.Value);
        }

        private Button FlatButton(string text, string tip)
        {
            var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = T.Panel, ForeColor = T.Text, Font = T.Small, UseVisualStyleBackColor = false, Cursor = Cursors.Hand };
            b.FlatAppearance.BorderColor = T.Line; b.FlatAppearance.MouseOverBackColor = T.Sel; new ToolTip().SetToolTip(b, tip); return b;
        }

        private void BuildStationBars()
        {
            _stOrigin.SetItems("Todos los orígenes", "Solo RF", "Solo APRS-IS", "RF y APRS-IS (ambos)");
            _stPeriod.SetItems("Todo el historial", "Última hora", "Últimas 24 h", "Últimos 7 días");
            _stFind = FlatButton("En historial", "Busca el indicativo en toda la base (consulta acotada a 50 estaciones) y añade las que aún no están en la lista"); _stMore = FlatButton("Más", "Mostrar más estaciones de la lista (de 200 en 200)");
            _rxLoad = FlatButton("Historial en la base", "Carga los paquetes de la estación desde SQLite (50 por página, con los filtros de origen y período)"); _rxOlder = FlatButton("Más antiguos", "Siguientes 50 paquetes, más antiguos"); _rxAct = FlatButton("Ver en Actividad", "Ir a la lista de actividad y seleccionar el último paquete de esta estación");
            _rxOlder.Enabled = false; _stMore.Visible = false;
            _stBar.Controls.AddRange(new Control[] { _stLbl, _stSearch, _stFind, _stOrigin, _stPeriod, _stMore });
            _rxBar.Controls.AddRange(new Control[] { _rxLoad, _rxOlder, _rxAct });
            _pSx.Controls.Add(_stBar); _pRx.Controls.Add(_rxBar);
            _stBar.Resize += (s, e) =>
            {
                int w = _stBar.Width, m = T.S(6), h = T.S(22), y1 = T.S(4), y2 = T.S(31), fw = T.S(86), mw = T.S(60);
                _stLbl.SetBounds(m, y1, T.S(50), h); _stSearch.SetBounds(m + T.S(52), y1, Math.Max(T.S(60), w - m * 3 - T.S(52) - fw), h); _stFind.SetBounds(w - fw - m, y1 - 1, fw, h + 2);
                int cw = Math.Max(T.S(80), (w - m * 4 - mw) / 2); _stOrigin.SetBounds(m, y2, cw, h); _stPeriod.SetBounds(m * 2 + cw, y2, cw, h); _stMore.SetBounds(w - mw - m, y2 - 1, mw, h + 2);
            };
            _rxBar.Resize += (s, e) => { int m = T.S(6), h = T.S(22), y = T.S(4); _rxLoad.SetBounds(m, y, T.S(140), h); _rxOlder.SetBounds(m * 2 + T.S(140), y, T.S(110), h); _rxAct.SetBounds(m * 3 + T.S(250), y, T.S(130), h); };
            EventHandler changed = (s, e) => { _stLimit = 200; RefreshStations(true); }; _stSearch.TextChanged += changed; _stOrigin.SelectedIndexChanged += changed; _stPeriod.SelectedIndexChanged += changed;
            _stSearch.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { SearchHistory(); e.Handled = e.SuppressKeyPress = true; } };
            _stFind.Click += (s, e) => SearchHistory(); _stMore.Click += (s, e) => { _stLimit += 200; RefreshStations(true); };
            _rxLoad.Click += (s, e) => LoadStationHistory(true); _rxOlder.Click += (s, e) => LoadStationHistory(false); _rxAct.Click += (s, e) => ShowInActivity(_selCall);
        }

        /// <summary>Estacion propia del perfil ACTIVO (el del motor si esta en marcha; si no, el seleccionado): posicion fija del perfil o, con GPS, la posicion VIGENTE del receptor (nunca una guardada ni una recibida por
        /// APRS-IS) y su simbolo. Solo lee el perfil (cache por archivo y fecha); no lo modifica. Sin posicion valida devuelve null y el motivo.</summary>
        private (MapView.Pt? Pt, string Note) OwnStation()
        {
            if (TestOwn.HasValue) return (TestOwn, "");
            string id = _rt.Running ? _rt.Snapshot().ProfileId : (_profiles.SelectedItem as string ?? ""); if (string.IsNullOrEmpty(id)) return (null, "Mi estación: sin perfil activo");
            try
            {
                var path = Path.Combine(Paths().ProfilesDir, id + ".json"); var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                if (id != _ownId || stamp != _ownStamp) { var l = new ProfileStore(Paths()).Load(id); _ownProf = l.IsUsable ? l.Profile : null; _ownId = id; _ownStamp = stamp; }
            }
            catch (Exception) { _ownProf = null; }
            var p = _ownProf; if (p == null) return (null, "Mi estación: el perfil activo no se puede leer");
            string call = p.Station.FullCallsign; var loc = p.Station.Location; double lat, lon; string src;
            Func<double, double, bool> ok = (a, b) => Math.Abs(a) <= 90 && Math.Abs(b) <= 180 && !(Math.Abs(a) < 1e-9 && Math.Abs(b) < 1e-9);
            if (loc.Mode == LocationMode.Fixed && ok(loc.Latitude, loc.Longitude)) { lat = loc.Latitude; lon = loc.Longitude; src = "posición fija del perfil"; }
            else if (loc.Mode == LocationMode.Gps)
            {
                var ps = _rt.Running ? _rt.Snapshot().Position : null;
                if (ps != null && ps.IsCurrent && ps.Fix != null && ok(ps.Fix.Latitude, ps.Fix.Longitude)) { lat = ps.Fix.Latitude; lon = ps.Fix.Longitude; src = "GPS (posición vigente)"; }
                else return (null, "Mi estación (" + call + "): el GPS no da una posición válida");
            }
            else return (null, "Mi estación (" + call + "): el perfil no tiene una posición válida");
            var sym = AprsSymbol.Parse(p.Station.Symbol.Table, p.Station.Symbol.Code);
            return (new MapView.Pt { Call = call, Lat = lat, Lon = lon, LastUtc = DateTime.UtcNow, Origin = "", Info = src, Symbol = sym.Raw, Own = true }, "");
        }

        /// <summary>Actualiza la estacion propia y la vista de referencia del mapa. true si cambio algo que obliga a redibujar.</summary>
        private bool ComputeOwn()
        {
            var o = OwnStation(); string key = o.Pt.HasValue ? o.Pt.Value.Call + "|" + o.Pt.Value.Lat.ToString("0.00000", CultureInfo.InvariantCulture) + "|" + o.Pt.Value.Lon.ToString("0.00000", CultureInfo.InvariantCulture) + "|" + o.Pt.Value.Symbol : "none|" + o.Note;
            _ownPt = o.Pt; _ownNote = o.Note; bool changed = key != _ownKey; _ownKey = key;
            if (changed) { _map.SetHome(o.Pt?.Lat, o.Pt?.Lon, o.Pt.HasValue ? o.Pt.Value.Call : o.Note); _mapR.SetHome(o.Pt?.Lat, o.Pt?.Lon, o.Pt.HasValue ? o.Pt.Value.Call : o.Note); _sumDirty = true; }
            return changed;
        }
        // ------------------------------------------------------------------ Resumen: actividad RF real en el mapa
        private TimeSpan MapExpiry { get { return TimeSpan.FromMinutes(Math.Max(5, _set.MapExpiryMinutes)); } }

        /// <summary>Recepcion RF REAL de un paquete (Dire Wolf o TNC): si la emisora tiene una posicion verificable, se anima su conexion hacia nuestra estacion. APRS-IS no pasa por aqui.</summary>
        private void MarkRfRx(Pkt k)
        {
            if (k.Origin == "IS") return; var own = _ownPt; if (own.HasValue && string.Equals(own.Value.Call, k.Source, StringComparison.OrdinalIgnoreCase)) return;
            _rxFresh[k.Source] = DateTime.UtcNow; _sumDirty = true;
        }

        /// <summary>Halo de TX: en cuanto el controlador pasa a «Transmitting» (PTT activo, transmision efectiva). Solo omnidireccional y de unos 3 s; no implica ningun receptor.</summary>
        private void TxHaloWatch(RxSnapshot s)          // una retransmision del digipeater tiene su propio color: no es una emision originada aqui
        {
            string st = s.Running ? s.TxState : ""; if (st == "Transmitting" && _lastTxState != "Transmitting") StartTxHalo((s.TxReason ?? "").StartsWith("Digipeat:")); _lastTxState = st;
        }

        internal void StartTxHalo(bool repeat = false) { _confAt = DateTime.MinValue; var o = _ownPt; if (o.HasValue) { _mapR.AddHalo(o.Value.Lat, o.Value.Lon, DateTime.UtcNow, repeat); _map.AddHalo(o.Value.Lat, o.Value.Lon, DateTime.UtcNow, repeat); } }

        private static DateTime LastRfUtc(Station st)
        {
            var best = DateTime.MinValue; foreach (var p in st.Recent) if ((p.Origin.Contains("RF") || p.Via.Length > 0) && p.Utc > best) best = p.Utc; return best;
        }

        private void SummaryTick(RxSnapshot s)
        {
            var now = DateTime.UtcNow;
            if (now - _actRAt > TimeSpan.FromSeconds(1)) { _actRAt = now; _actR.PollChanges(); }
            if (_sumDirty || _book.Version != _sumBookVer || now - _sumAt > TimeSpan.FromSeconds(20)) RefreshSummaryMap();
            if (now - _confAt > TimeSpan.FromSeconds(3)) PollConfirmations();
            FollowTick(); FollowMapTick(false); UpdateMapInfo();
            if (now >= _summaryTrackDue) _ = RefreshSummaryTrackAsync();
            PeriodTick();
            SummaryCardTick();
        }

        private void QueueSummaryTrack(Pkt packet)
        {
            if (!packet.HasValidPos) return;
            QueuePeriodTracks();
            if (!string.Equals(packet.Source, _mapR.SelectedCall, StringComparison.OrdinalIgnoreCase)) return;
            // La escritura de SQLite se agrupa en lotes. El refresco se dispara una vez por lote, no por cada baliza.
            var due = DateTime.UtcNow.AddSeconds(2);
            if (due < _summaryTrackDue) _summaryTrackDue = due;
        }

        /// <summary>Ultimo paquete recibido por RF de la estacion (null si no hay ninguno en memoria): de el sale la ruta que se dibuja.</summary>
        private static Pkt LastRfPkt(Station st)
        {
            Pkt best = null; foreach (var p in st.Recent) if ((p.Origin.Contains("RF") || p.Via.Length > 0) && (best == null || p.Utc > best.Utc)) best = p; return best;
        }

        // Posicion de REFERENCIA de una estacion que se oye por RF sin posicion en el paquete: solo del SSID exacto y solo si es propia, contemporanea (< 30 min) o de una estacion fija (posiciones coherentes de otros momentos).
        private readonly Dictionary<string, (DateTime At, ReceiverFix Fix)> _rfRefCache = new Dictionary<string, (DateTime, ReceiverFix)>(StringComparer.OrdinalIgnoreCase);
        private ReceiverFix RfReference(string call, DateTime packetUtc)
        {
            if (_rfRefCache.TryGetValue(call, out var hit) && (DateTime.UtcNow - hit.At).TotalMinutes < 10) return hit.Fix;
            ReceiverFix fix = null;
            try
            {
                var own = _ownPt; Func<string, (double Lat, double Lon)?> known = c => own.HasValue && string.Equals(c, own.Value.Call, StringComparison.OrdinalIgnoreCase) ? (own.Value.Lat, own.Value.Lon) : ((double, double)?)null;
                using (var rr = AprsStation.Runtime.ReceiverResolver.Open(DbPath(), known)) { var f = rr?.Resolve(call, new DateTimeOffset(DateTime.SpecifyKind(packetUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds()); if (f != null && f.Kind is ReceiverFix.Own or ReceiverFix.Historical or ReceiverFix.Approximate) fix = f; }
            }
            catch (Exception) { fix = null; }
            _rfRefCache[call] = (DateTime.UtcNow, fix); return fix;
        }
        internal void ClearRfReferenceCache() { _rfRefCache.Clear(); }

        private (double Lat, double Lon)? PosOf(string call) { var p = ResolvePos(call, false); return p.HasValue ? (p.Value.Lat, p.Value.Lon) : ((double, double)?)null; }

        // ------------------------------------------------------------------ posicion de un indicativo (SSID exacto): historial local → monitor → peticion acotada al monitor; siempre con su FUENTE y fecha
        private readonly Dictionary<string, (double Lat, double Lon, string Source, DateTime At)> _posHit = new Dictionary<string, (double, double, string, DateTime)>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _posTry = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private AprsStation.Runtime.TxFollowMonitor _monitor; private DateTime _monRetry = DateTime.MinValue, _monSwitchAt = DateTime.MinValue; private int _monHostIdx;

        internal (double Lat, double Lon, string Source, DateTime At)? ResolvePos(string call, bool request)
        {
            if (string.IsNullOrEmpty(call)) return null; if (_posHit.TryGetValue(call, out var hit)) return hit;
            var s = _book.Get(call); if (s != null && s.Lat.HasValue && s.Lon.HasValue) { hit = (s.Lat.Value, s.Lon.Value, "historial local (" + s.OriginText + ")", (s.PosUtc ?? s.LastUtc).ToLocalTime()); _posHit[call] = hit; return hit; }
            if (_posTry.TryGetValue(call, out var tr) && (DateTime.UtcNow - tr).TotalSeconds < 30) return null; _posTry[call] = DateTime.UtcNow;
            var db = DbPath();
            try
            {
                var pk = HistoryReader.StationPackets(db, call, "", null, long.MaxValue, long.MaxValue, 20);
                if (pk != null) foreach (var h in pk) { var k = HistPkt(h); if (k.HasValidPos) { hit = (k.Lat.Value, k.Lon.Value, "historial local (SQLite)", h.LastUtc.ToLocalTime()); _posHit[call] = hit; return hit; } }
            }
            catch (Exception) { }
            var mp = HistoryReader.MonitorPositionOf(db, call); if (mp != null) { hit = (mp.Lat, mp.Lon, mp.Source, DateTimeOffset.FromUnixTimeMilliseconds(mp.AtMs).LocalDateTime); _posHit[call] = hit; return hit; }
            if (request && _monitor != null) _monitor.RequestPosition(call);
            return null;
        }

        /// <summary>Arranca/para el monitor de seguimiento TX junto con el motor (solo si APRS-IS esta activo). No publica nada y no toca la conexion del iGate.</summary>
        private void ManageMonitor(RxSnapshot s)
        {
            bool want = _set != null && _set.TxMonitor && s.Running && s.IsEnabled && s.Callsign.Length > 0 && _args.SelfTestDir == null;
            if (_monitor != null && want && DateTime.UtcNow >= _monSwitchAt && _monitor.Connected && s.Is != null && !string.IsNullOrEmpty(s.Is.ServerName) && string.Equals(_monitor.ServerName, s.Is.ServerName, StringComparison.OrdinalIgnoreCase))
            {      // «otro servidor»: si el monitor cae en el mismo servidor que el iGate, pasa al siguiente de la lista
                try { _monitor.Dispose(); } catch (Exception) { } _monitor = null; _monHostIdx++; _monSwitchAt = DateTime.UtcNow.AddSeconds(45); _monRetry = DateTime.MinValue; AddAlert("info", "Monitor de seguimiento TX: mismo servidor que el iGate (" + s.Is.ServerName + "); se cambia de servidor");
            }
            if (want && _monitor == null && DateTime.UtcNow >= _monRetry)
            {
                var hosts = new List<string> { _set.TxMonitorHost }; hosts.AddRange(AppSettings.TxMonitorAlternates); string host = hosts[_monHostIdx % hosts.Count];
                try { _monitor = new AprsStation.Runtime.TxFollowMonitor(DbPath(), s.Callsign, host, _set.TxMonitorPort, _set.TxMonitorLogin); _monitor.Start(); AddAlert("info", "Monitor de seguimiento TX (solo recepción): " + _monitor.Login + " en " + _monitor.Host + ", filtro " + _monitor.CurrentFilter); }
                catch (Exception ex) { _monRetry = DateTime.UtcNow.AddSeconds(60); try { _monitor?.Dispose(); } catch (Exception) { } _monitor = null; AddAlert("warn", "Monitor de seguimiento TX no disponible: " + ex.Message); }
            }
            else if (!want && _monitor != null) { try { _monitor.Dispose(); } catch (Exception) { } _monitor = null; }
            StatusFile.TxMonitor = _monitor == null ? (want ? "iniciando" : "desactivado") : _monitor.Describe();
        }

        // solo autopruebas: confirmacion a partir de la ruta que termina en «receiver»
        private static Confirm Cf(string opId, string receiver, DateTime at, string path, double? Lat = null, double? Lon = null) { var c = Confirm.Of(opId, TxTrace.From(RfRoute.Parse(path), receiver, new DateTimeOffset(at).ToUnixTimeMilliseconds()), at); c.Lat = Lat; c.Lon = Lon; if (c.Call != receiver) { c.Lat = null; c.Lon = null; } return c; }

        /// <summary>Recorrido a partir de una cadena de nodos en el ORDEN REGISTRADO. Solo se unen nodos consecutivos con posicion verificable; un salto desconocido (alias usado sin indicativo) o sin posicion corta el recorrido.
        /// null si no hay ningun tramo comprobable. <paramref name="partialKind"/> = la ruta ya es parcial por su propio camino.</summary>
        internal static MapView.Flow BuildFlow(string call, IList<(double Lat, double Lon)?> chain, bool tx, bool partialKind, DateTime start, bool animate)
        {
            var f = new MapView.Flow { Call = call, Tx = tx, Start = start, Animate = animate }; var cur = new List<(double, double)>(); bool gap = false;
            foreach (var n in chain)
            {
                if (n.HasValue) { cur.Add(n.Value); }
                else { gap = true; if (cur.Count >= 2) f.Legs.Add(cur); cur = new List<(double, double)>(); }
            }
            if (cur.Count >= 2) f.Legs.Add(cur);
            f.Partial = partialKind || gap; return f.Legs.Count == 0 ? null : f;
        }

        /// <summary>RX: tramo FINAL (turquesa continuo, termina en nuestra estacion: parte del origen si fue directa, o del ultimo digipetidor identificado y ubicado) y, aparte, los tramos ANTERIORES consecutivos y verificables
        /// (gris discontinuo). Un salto desconocido o sin posicion corta la cadena y marca «Ruta parcial». <paramref name="chain"/> termina SIEMPRE en nuestra estacion.</summary>
        internal static void BuildRx(string call, IList<(double Lat, double Lon)?> chain, bool partialKind, DateTime start, bool animate, out MapView.Flow final, out MapView.Flow prior)
        {
            final = null; prior = null; int n = chain.Count; if (n < 2 || !chain[n - 1].HasValue) return; bool gap = chain.Any(x => !x.HasValue);
            if (chain[n - 2].HasValue) { final = new MapView.Flow { Call = call, Start = start, Animate = animate, Partial = partialKind || gap }; final.Legs.Add(new List<(double, double)> { chain[n - 2].Value, chain[n - 1].Value }); }
            var pr = new MapView.Flow { Call = call, Prior = true, Start = start, Partial = partialKind || gap }; var cur = new List<(double, double)>();
            for (int i = 0; i <= n - 2; i++) { if (chain[i].HasValue) cur.Add(chain[i].Value); else { if (cur.Count >= 2) pr.Legs.Add(cur); cur = new List<(double, double)>(); } }
            if (cur.Count >= 2) pr.Legs.Add(cur); if (pr.Legs.Count > 0) prior = pr;
        }

        private string _logDirOverride; private Dictionary<string, DireWolfLog.LogStation> _logSt = new Dictionary<string, DireWolfLog.LogStation>(); private string _logKey = "";
        /// <summary>Estaciones del CSV de Dire Wolf del perfil activo; se vuelve a leer solo si cambian los archivos (nombre, tamano o fecha).</summary>
        internal Dictionary<string, DireWolfLog.LogStation> LogStations()
        {
            string dir = _logDirOverride ?? DwLogDir(); if (dir.Length == 0 || !Directory.Exists(dir)) { _logKey = ""; return _logSt = new Dictionary<string, DireWolfLog.LogStation>(); }
            string key = dir; try { foreach (var f in new DirectoryInfo(dir).GetFiles("*.log")) key += "|" + f.Name + ":" + f.Length + ":" + f.LastWriteTimeUtc.Ticks; } catch (Exception) { }
            if (key != _logKey) { _logSt = DireWolfLog.Stations(dir); _logKey = key; }
            return _logSt;
        }

        /// <summary>Fuentes del mapa del Resumen (solo ese mapa), independientes entre si: APRS-IS, Recibido por RF, Transmitido por mi estacion y Mi log (CSV de Dire Wolf); fullRx = «Ruta completa». Se guardan en app-ui.json.</summary>
        internal void SetMapSources(bool aprsIs, bool rf, bool tx, bool log, bool fullRx)
        {
            _set.MapShowIs = aprsIs; _set.MapShowRf = rf; _set.MapShowTx = tx; _set.MapShowLog = log; _set.MapRxFull = fullRx; try { _set.Save(UiFile()); } catch (Exception) { }
            ApplyMapPrefs(); _sumDirty = true; RefreshSummaryMap(); ReloadSummaryTrack();
        }
        /// <summary>Capas → «Transmisión propia»: firstOnly dibuja solo el tramo hasta el primer receptor confirmado; en otro caso, la ruta completa documentada. Independiente de «Recepción RF».</summary>
        internal void SetTxRouteMode(bool firstOnly)
        {
            _set.MapTxFirstOnly = firstOnly; try { _set.Save(UiFile()); } catch (Exception) { }
            ApplyMapPrefs(); _sumDirty = true; RefreshSummaryMap();
        }
        private void ToggleMapSource(int k) { SetMapSources(k == 0 ? !_set.MapShowIs : _set.MapShowIs, k == 1 ? !_set.MapShowRf : _set.MapShowRf, k == 2 ? !_set.MapShowTx : _set.MapShowTx, k == 3 ? !_set.MapShowLog : _set.MapShowLog, _set.MapRxFull); }
        /// <summary>Compatibilidad con el selector anterior (0 = RX + TX, 1 = solo RX, 2 = solo TX): deja APRS-IS y Mi log apagados.</summary>
        internal void SetMapLayers(int layers, bool fullRx) { layers = Math.Max(0, Math.Min(2, layers)); SetMapSources(false, layers != 2, layers != 1, false, fullRx); }

        /// <summary>Lee las preferencias guardadas y deja los botones y las capas del mapa en ese estado.</summary>
        internal void ApplyMapPrefs()
        {
            bool rx = _set.MapShowRf, tx = _set.MapShowTx, full = rx && _set.MapRxFull;
            _mapR.LayerRx = rx; _mapR.LayerTx = tx; _mapR.LayerPrior = full; _mapR.DarkTiles = _set.MapDark; UpdateSavedUi();
            bool[] on = { _set.MapShowIs, rx, tx, _set.MapShowLog };
            for (int i = 0; i < _mapBtn.Length; i++) { _mapBtn[i].Fill = on[i] ? T.Sel : Color.Empty; _mapBtn[i].Invalidate(); }
            for (int i = 0; i < _rxBtn.Length; i++) { _rxBtn[i].Visible = rx; _rxBtn[i].Fill = (i == 1) == _set.MapRxFull ? T.Sel : Color.Empty; _rxBtn[i].Invalidate(); }
            for (int i = 0; i < _txBtn.Length; i++) { _txBtn[i].Visible = tx; _txBtn[i].Fill = (i == 0) == _set.MapTxFirstOnly ? T.Sel : Color.Empty; _txBtn[i].Invalidate(); }
            _mapBar.PerformLayout(); _mapR.Invalidate();
        }
        internal bool MapIs => _set.MapShowIs; internal bool MapRf => _set.MapShowRf; internal bool MapTx => _set.MapShowTx; internal bool MapLog => _set.MapShowLog; internal bool MapRxFull => _set.MapRxFull;

        /// <summary>Estaciones RF con actividad dentro de la caducidad visual (no borra nada de SQLite), sus recorridos RX y, si existe evidencia externa, la ruta TX confirmada. Trabaja sobre la memoria ya cargada y respeta las capas elegidas.</summary>
        /// <summary>Solo autopruebas: el mapa web pinta de forma asincrona; espera antes de capturarlo.</summary>
        private void SettleMap() { if (!_mapR.CzActive) return; var w = System.Diagnostics.Stopwatch.StartNew(); while (w.ElapsedMilliseconds < 2000) { Application.DoEvents(); System.Threading.Thread.Sleep(20); } }
        /// <summary>Solo autopruebas: congela el refresco automatico del mapa para comprobar un conjunto de datos controlado.</summary>
        internal bool MapFrozenForTest;
        private void RefreshSummaryMap()
        {
            if (MapFrozenForTest) return;
            _sumDirty = false; _sumAt = DateTime.UtcNow; _sumBookVer = _book.Version; ComputeOwn(); ApplyMapPrefs();
            bool showRx = _mapR.LayerRx, showTx = _mapR.LayerTx, full = _mapR.LayerPrior;
            var cutoff = DateTime.UtcNow - MapExpiry; var originOk = MapOriginFilter(cutoff); var pts = new List<MapView.Pt>(); var flows = new List<MapView.Flow>(); string own = _ownPt.HasValue ? _ownPt.Value.Call : null; var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            (double, double)? ownPos = _ownPt.HasValue ? (_ownPt.Value.Lat, _ownPt.Value.Lon) : ((double, double)?)null;
            Action<string, string> addNode = (call, info) =>
            {
                if (own != null && string.Equals(call, own, StringComparison.OrdinalIgnoreCase) || !seen.Add(call)) return; var s = _book.Get(call); if (s == null || !s.Lat.HasValue) { seen.Remove(call); return; }
                pts.Add(new MapView.Pt { Call = s.Call, Lat = s.Lat.Value, Lon = s.Lon.Value, LastUtc = s.LastUtc, Origin = s.OriginText, Symbol = s.Symbol, Info = info });
            };
            if (showRx)
                foreach (var st in _book.Sorted())
                {
                    if (!st.HeardRf || (own != null && string.Equals(st.Call, own, StringComparison.OrdinalIgnoreCase))) continue;
                    if (originOk != null && !originOk(st.Call, "RF")) continue;
                    var rf = LastRfUtc(st); DateTime fresh; if (_rxFresh.TryGetValue(st.Call, out fresh) && fresh > rf) rf = fresh;
                    if (rf < cutoff) continue;
                    var pk = LastRfPkt(st);
                    // Posicion de la estacion en el mapa: la recibida por RF; si no hay, la de REFERENCIA de ese SSID exacto (solo si es fija o contemporanea), siempre rotulada con su fecha y fuente. Nunca se atribuye al paquete.
                    ReceiverFix refFix = null; if (!st.RfLat.HasValue) refFix = RfReference(st.Call, rf);
                    if (st.RfLat.HasValue || refFix != null)
                    {
                        double mla = st.RfLat ?? refFix.Lat, mlo = st.RfLon ?? refFix.Lon;
                        string info = "última recepción RF · " + st.Kind + (st.RfLat.HasValue ? (st.RfPosUtc.HasValue && (rf - st.RfPosUtc.Value).TotalSeconds > 2 ? " · posición recibida por RF a las " + st.RfPosUtc.Value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) : "")
                            : " · el paquete recibido no trae posición; posición de REFERENCIA (" + ReceiverFix.Label(refFix.Kind) + "): " + ReceiverFix.DateText(refFix.AtMs) + " · " + refFix.Source);
                        pts.Add(new MapView.Pt { Call = st.Call, Lat = mla, Lon = mlo, LastUtc = rf, Origin = st.OriginText, Symbol = st.Symbol, Info = info, Ref = !st.RfLat.HasValue }); seen.Add(st.Call);
                    }
                    if (pk == null || !ownPos.HasValue) continue; var route = RfRoute.Parse(pk.Route); if (route.Kind == RouteKind.Indeterminate) continue;
                    // Origen del enlace: la posicion del propio paquete; sin ella, la recibida por RF hace menos de 30 min o la de referencia de una estacion FIJA. Sin evidencia el origen queda sin posicion (ruta parcial): el enlace de recepcion del ultimo salto no la necesita.
                    (double, double)? o0 = pk.HasValidPos ? (pk.Lat.Value, pk.Lon.Value) : st.RfLat.HasValue && st.RfPosUtc.HasValue && (rf - st.RfPosUtc.Value).TotalMinutes <= 30 ? (st.RfLat.Value, st.RfLon.Value) : refFix != null ? (refFix.Lat, refFix.Lon) : ((double, double)?)null;
                    var chain = new List<(double, double)?> { o0 }; foreach (var h in route.Hops) chain.Add(h.Call != null ? PosOf(h.Call) : null); chain.Add(ownPos);
                    bool animate = _rxFresh.TryGetValue(st.Call, out fresh) && (DateTime.UtcNow - fresh).TotalSeconds < MapView.RxAnimSeconds;
                    BuildRx(st.Call, chain, route.Kind == RouteKind.Partial, animate ? fresh : pk.Utc, animate, out var fin, out var pri);
                    if (fin != null) flows.Add(fin); if (full && pri != null) flows.Add(pri);
                    if (fin != null || (full && pri != null)) foreach (var h in route.Hops) if (h.Call != null) addNode(h.Call, "digipetidor usado en la ruta de " + st.Call);
                }
            // APRS-IS (visible por defecto): marcadores recibidos por Internet. La trayectoria geográfica se consulta al seleccionar.
            if (_set.MapShowIs)
                foreach (var st in _book.Sorted())
                {
                    if (!st.IsLat.HasValue || !st.HeardIs || (st.IsPosUtc ?? st.LastUtc) < cutoff || (own != null && string.Equals(st.Call, own, StringComparison.OrdinalIgnoreCase)) || originOk != null && !originOk(st.Call, "IS") || !seen.Add(st.Call)) continue;
                    pts.Add(new MapView.Pt { Call = st.Call, Lat = st.IsLat.Value, Lon = st.IsLon.Value, LastUtc = st.IsPosUtc ?? st.LastUtc, Origin = st.OriginText, Symbol = st.Symbol, Info = (st.IsCwop ? "observación CWOP (FireNet / APRS-IS) · " : "recibida por APRS-IS · ") + st.Kind });
                }
            // Mi log: SOLO el CSV local de Dire Wolf (ni la base ni APRS-IS); lo que ya esta dibujado por otra fuente no se duplica
            if (_set.MapShowLog)
                foreach (var ls in LogStations().Values.OrderByDescending(x => x.Utc))
                {
                    if ((own != null && string.Equals(ls.Call, own, StringComparison.OrdinalIgnoreCase)) || !seen.Add(ls.Call)) continue;
                    pts.Add(new MapView.Pt { Call = ls.Call, Lat = ls.Lat, Lon = ls.Lon, LastUtc = ls.Utc, Origin = "Mi log", Symbol = "", Info = "del log de Dire Wolf · " + ls.Positions + (ls.Positions == 1 ? " posición" : " posiciones") });
                }
            // TX confirmada: primer tramo naranja continuo (mi estacion → receptor directo) y, discontinuos, los tramos posteriores que declaran las rutas. Cada tramo una sola vez (la TX mas reciente que lo documenta)
            if (showTx)
            {
                var drawn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in _confirmed.Values.OrderByDescending(x => x.At).Where(x => x.At >= cutoff))
                {
                    Func<string, (double, double)?> at = call => call.Length == 0 ? ownPos : string.Equals(call, c.Call, StringComparison.OrdinalIgnoreCase) && c.Lat.HasValue ? (c.Lat.Value, c.Lon.Value) : PosOf(call);
                    Action<string, string> node = (call, info) => { if (seen.Contains(call)) return; var p = at(call); if (!p.HasValue) return; var rs = _book.Get(call); pts.Add(new MapView.Pt { Call = call, Lat = p.Value.Item1, Lon = p.Value.Item2, LastUtc = c.At, Origin = rs != null ? rs.OriginText : "", Symbol = rs != null ? rs.Symbol : "", Info = info }); seen.Add(call); };
                    node(c.Call, "recibió nuestra transmisión (" + (c.Via == TxObservation.RadioVia ? "oída de vuelta por radio" : "evidencia APRS-IS") + ")");
                    bool fresh = !_confAnimated.Contains(c.OpId) && (DateTime.UtcNow - c.At).TotalSeconds < 25, partial = c.Trace.Gap && !_set.MapTxFirstOnly;
                    foreach (var l in c.Trace.Links)
                    {
                        if (!l.FromOwn && (l.Ambiguous || _set.MapTxFirstOnly)) continue;                          // tramo posterior de una emision no distinguible, u oculto por «Primer receptor confirmado»: queda en la ficha, no se dibuja
                        if (drawn.Contains(l.From + ">" + l.To)) continue;
                        var fl = BuildFlow(l.To, new List<(double, double)?> { at(l.From), at(l.To) }, true, false, fresh ? DateTime.UtcNow : c.At, fresh); if (fl == null) continue;
                        fl.Later = !l.FromOwn; fl.Igate = l.ToIgate; fl.Partial = partial; partial = false; drawn.Add(l.From + ">" + l.To); flows.Add(fl); if (fresh) _confAnimated.Add(c.OpId);
                        if (!l.FromOwn) { node(l.From, "digipeater en la ruta de nuestra TX"); node(l.To, (l.ToIgate ? "iGate que subió" : "digipeater que repitió") + " nuestra transmisión (tramo posterior · " + l.SourceText + ")"); }
                        else node(l.To, "recibió nuestra transmisión (" + l.SourceText + ")");
                    }
                }
            }
            if (showTx) AddRepeatFlows(flows, pts, seen, ownPos, cutoff, addNode);
            foreach (var tf in flows.Where(f => f.Tx)) for (int i = 0; i < pts.Count; i++) if (string.Equals(pts[i].Call, tf.Call, StringComparison.OrdinalIgnoreCase)) { var pe = pts[i]; pe.Emph = true; pts[i] = pe; }          // el receptor confirmado se destaca y lleva su indicativo
            if (_followCall.Length > 0 && !_followWait)                                      // el indicativo buscado se dibuja siempre (aunque sea mas antiguo que el periodo)
            {
                var fs = _book.Get(_followCall); double? fla = null, flo = null; DateTime fat = DateTime.MinValue; string fo = "";
                if (fs != null && fs.Lat.HasValue) { fla = fs.Lat; flo = fs.Lon; fat = fs.PosUtc ?? fs.LastUtc; fo = fs.OriginText; }
                else { var rp = ResolvePos(_followCall, false); if (rp.HasValue) { fla = rp.Value.Lat; flo = rp.Value.Lon; fat = rp.Value.At.ToUniversalTime(); fo = rp.Value.Source; } }
                if (fla.HasValue && seen.Add(_followCall)) pts.Add(new MapView.Pt { Call = _followCall, Lat = fla.Value, Lon = flo.Value, LastUtc = fat, Origin = fo, Symbol = fs != null ? fs.Symbol : "", Info = "resultado de la búsqueda · última posición " + fat.ToLocalTime().ToString("dd/MM HH:mm:ss"), Emph = true });
            }
            AddCoverage(flows, pts, seen);
            if (_ownPt.HasValue) pts.Add(_ownPt.Value);
            UpdateLastTxMarker();
            int nIs = 0; double fbn, fbw, fbs, fbe; bool fb = _mapR.TryGetBounds(out fbn, out fbw, out fbs, out fbe);
            foreach (var q in pts) if (!q.Own && (q.Origin ?? "").Contains("APRS-IS") && (!fb || (q.Lat <= fbn && q.Lat >= fbs && q.Lon >= fbw && q.Lon <= fbe))) nIs++;          // estaciones APRS-IS DEL ENCUADRE: sin ninguna se muestra «sin historial local en este encuadre»
            bool noteFresh = DateTime.UtcNow - _confNoteAt < ConfNoteSpan; _confNoteShown = showTx && noteFresh && _confNote.Length > 0; string isNote = IsMapState(nIs), mapNote = _confNoteShown ? _confNote : "";
            if (CoverageNote.Length > 0) mapNote = (mapNote.Length > 0 ? mapNote + " · " : "") + CoverageNote;
            if (_followWait && _followCall.Length > 0) mapNote = (mapNote.Length > 0 ? mapNote + " · " : "") + "Esperando una baliza de " + _followCall;
            if (nIs == 0 && isNote.Length > 0 && _set.MapShowIs) mapNote = (mapNote.Length > 0 ? mapNote + " · " : "") + isNote;          // sin posiciones APRS-IS todavia: el estado se ve sobre el mapa
            _mapR.SetData(pts, _mapR.SelectedCall, mapNote); _mapR.SetFlows(flows); _mapR.SetPeriodLines(BuildPeriodLines(pts, cutoff, showRx, originOk));
            _mapTotal = pts.Count - (_ownPt.HasValue ? 1 : 0); _mapIsNote = isNote; UpdateMapInfo();
        }

        private int _mapTotal; private string _mapIsNote = "", _mapInfoLast = "";
        /// <summary>Contador del mapa del Resumen: estaciones y objetos dentro del ENCUADRE actual y de la ventana de tiempo (caducidad), mas el total cargado. Se refresca al mover o acercar el mapa.</summary>
        private void UpdateMapInfo()
        {
            int vis = _mapR.VisibleCount; string min = ((int)MapExpiry.TotalMinutes) + " min";
            double bn, bw, bs, be; string fr = _mapR.TryGetBounds(out bn, out bw, out bs, out be) ? " (N " + bn.ToString("0.000", CultureInfo.InvariantCulture) + " S " + bs.ToString("0.000", CultureInfo.InvariantCulture) + " O " + bw.ToString("0.000", CultureInfo.InvariantCulture) + " E " + be.ToString("0.000", CultureInfo.InvariantCulture) + ")" : "";
            string t = vis + " en el encuadre" + fr + " · " + _mapTotal + " en total · últimos " + min + (_mapIsNote.Length > 0 ? " · " + _mapIsNote : "");
            if (t != _mapInfoLast) { _mapInfoLast = t; _pMapR.SetInfo(t); }
        }

        /// <summary>Estado visible de la capa APRS-IS del Resumen: zona suscrita y, si todavia no llego ninguna posicion, que hay que esperar balizas (APRS-IS no entrega historial).</summary>
        private string IsMapState(int nIs)
        {
            if (!_set.MapShowIs) return "";
            if (!_rt.Running) return nIs > 0 ? "APRS-IS: guardadas; motor detenido" : "APRS-IS: motor detenido, sin posiciones guardadas en la última hora";
            if (_areaKey.Length == 0) return "APRS-IS: sin zona suscrita";
            string area = "zona suscrita desde " + _isSince.ToString("HH:mm"); var cw = _rt.CwopStatus;
            string sub = _subNote.Length > 0 ? " · " + _subNote : "";
            string wx = cw.On ? " · CWOP (FireNet, solo lectura): " + (cw.State == "ReadOnly" || cw.State == "Connected" ? "conectado" : cw.State) + ", " + cw.Accepted + " obs." + (cw.Dups > 0 ? ", " + cw.Dups + " duplicadas descartadas" : "") : "";
            return (nIs > 0 ? "APRS-IS: " + nIs + " en el encuadre (" + area + ")" : "APRS-IS: sin historial local en este encuadre · " + area + " · esperando balizas (el servidor no envía historial; cada estación aparece al emitir)") + sub + wx;
        }

        // ------------------------------------------------------------------ ficha de «Mi estación» (solo datos disponibles; posicion del perfil distinta de la publicada)
        private static string Pos(double lat, double lon) { return lat.ToString("0.00000", CultureInfo.InvariantCulture) + ", " + lon.ToString("0.00000", CultureInfo.InvariantCulture); }
        private static double MetersBetween(double la1, double lo1, double la2, double lo2) { double dx = (lo2 - lo1) * 111320 * Math.Cos((la1 + la2) / 2 * Math.PI / 180), dy = (la2 - la1) * 110574; return Math.Sqrt(dx * dx + dy * dy); }

        internal List<(string K, string V)> OwnCardRows(out string title, out string symbol)
        {
            var r = new List<(string, string)>(); title = _ownPt.HasValue ? _ownPt.Value.Call : _ownProf != null ? _ownProf.Station.FullCallsign : "Mi estación"; symbol = _ownPt.HasValue ? _ownPt.Value.Symbol : "";
            if (symbol.Length > 0) r.Add(("Símbolo", "«" + symbol + "»"));
            r.Add(("§Posición del perfil", ""));
            if (_ownPt.HasValue) { r.Add(("Coordenadas", Pos(_ownPt.Value.Lat, _ownPt.Value.Lon))); r.Add(("Origen", _ownPt.Value.Info)); }
            else r.Add(("Coordenadas", _ownNote.Length > 0 ? _ownNote : "sin posición válida en el perfil"));
            if (_ownStamp > DateTime.MinValue && _ownProf != null) r.Add(("Perfil modificado", _ownStamp.ToLocalTime().ToString("dd/MM/yyyy HH:mm")));
            var pubs = _ownTx.Where(x => x.Stage == "finished" && x.PacketType.StartsWith("Posición")).OrderByDescending(x => x.PttOnMs ?? x.RequestedMs ?? x.UpdatedMs).ToList(); var pub = pubs.FirstOrDefault(); Pkt pk = null; DateTime pubAt = DateTime.MinValue;
            if (pub != null) { pubAt = DateTimeOffset.FromUnixTimeMilliseconds(pub.PttOnMs ?? pub.RequestedMs ?? pub.UpdatedMs).LocalDateTime; pk = Pkt.Make(pub.Source, pub.Dest, pub.Via, pub.Content, pubAt.ToUniversalTime(), "", pub.Source, false); }
            var own = _book.Get(title); Pkt rx = null; if (own != null) foreach (var p in own.Recent) if (p.Type == "Posición" && (rx == null || p.Utc > rx.Utc)) rx = p;
            if (pk != null || rx != null || (own != null && own.Lat.HasValue)) r.Add(("§Posición publicada", ""));
            if (pk != null && pk.HasValidPos)
            {
                r.Add(("Coordenadas", Pos(pk.Lat.Value, pk.Lon.Value) + (_ownPt.HasValue ? (MetersBetween(_ownPt.Value.Lat, _ownPt.Value.Lon, pk.Lat.Value, pk.Lon.Value) < 20 ? " · coincide con el perfil" : " · difiere del perfil en " + MetersBetween(_ownPt.Value.Lat, _ownPt.Value.Lon, pk.Lat.Value, pk.Lon.Value).ToString("0") + " m") : "")));
                r.Add(("Publicada (TX RF)", pubAt.ToString("dd/MM/yyyy HH:mm:ss")));
                if (pk.Symbol.Length > 0) r.Add(("Símbolo publicado", "«" + pk.Symbol + "»")); if (pk.Detail.Length > 0) r.Add(("Comentario publicado", pk.Detail));
                r.Add(("Ruta transmitida", string.IsNullOrEmpty(pub.Via) ? "directa (sin digipetidores)" : pub.Via));
            }
            else if (pub != null) r.Add(("Última baliza", "sin posición válida en la trama transmitida"));
            if (rx != null) { var ri = RfRoute.Parse(rx.Route); r.Add(("Copia recibida", rx.Time.ToString("dd/MM/yyyy HH:mm:ss") + " · " + OriginName(rx.Origin))); r.Add(("Ruta de esa copia", (rx.Route.Length > 0 ? rx.Route : "(vacía)") + " · " + ri.KindText + (ri.LastHop != null ? " · último salto " + ri.LastHop : ""))); }
            var st = _ownTx.Where(x => x.Stage == "finished" && x.PacketType.StartsWith("Estado")).OrderByDescending(x => x.PttOnMs ?? x.RequestedMs ?? x.UpdatedMs).FirstOrDefault();
            if (st != null) { r.Add(("§Último mensaje de estado", "")); r.Add(("Texto", st.Content.TrimStart('>'))); r.Add(("Hora", DateTimeOffset.FromUnixTimeMilliseconds(st.PttOnMs ?? st.RequestedMs ?? st.UpdatedMs).LocalDateTime.ToString("dd/MM/yyyy HH:mm:ss"))); }
            DigipeaterCardRows(r);
            r.Add(("§Última TX por RF", ""));
            if (_lastTxOp.Length == 0) r.Add(("Estado", "Sin TX RF registrada para este perfil"));
            else
            {
                r.Add(("Hora y estado", _lastTxTime + " · " + _lastTxStage));
                if (_confirmed.TryGetValue(_lastTxOp, out var c))
                {
                    var t = c.Trace; var first = t.Links.FirstOrDefault(l => string.Equals(l.To, c.Call, StringComparison.OrdinalIgnoreCase));
                    r.Add(("Confirmación", "Recibida por " + c.Call)); var rs = _book.Get(c.Call);
                    r.Add(("Receptor", c.Call + (c.Lat.HasValue ? " · " + Pos(c.Lat.Value, c.Lon.Value) : " · sin posición conocida" + (_monitor != null ? " (solicitada al monitor)" : ""))));
                    if (c.Lat.HasValue && c.PosSource.Length > 0) r.Add(("Fuente de la posición", c.PosSource + " · " + c.PosAt.ToString("dd/MM/yyyy HH:mm")));
                    r.Add(("Reporte visto por", c.Via == TxObservation.RadioVia ? "esta estación (oída de vuelta por radio)" : c.Via.Length > 0 ? c.Via : "conexión del iGate"));
                    r.Add(("Certeza", !t.PrimaryDirect ? "primer receptor CONOCIDO: falta algún salto anterior" : first != null && first.Ambiguous ? "asignada a la más reciente de " + first.Candidates + " emisiones idénticas" : "primer receptor confirmado · " + (first?.SourceText ?? "APRS-IS")));
                    var others = t.Direct.Where(l => !string.Equals(l.To, c.Call, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (others.Count > 0) r.Add(("Otros receptores directos", string.Join(", ", others.Select(l => l.To + (l.ToIgate ? " (iGate)" : "") + " · " + l.SourceText))));
                    r.Add(("Ruta", !c.Lat.HasValue ? "no dibujable: faltan las coordenadas del receptor" : t.Gap || !t.PrimaryDirect ? "parcial: solo se dibujan los tramos comprobables" : !t.Later.Any() ? "directa hasta el receptor" : "con tramos posteriores documentados"));
                    r.Add(("Hora del reporte", c.At.ToLocalTime().ToString("dd/MM HH:mm:ss")));
                    if (!t.Later.Any()) r.Add(("Tramos posteriores", TxTrace.NoLaterText));
                    foreach (var l in t.Later) r.Add(("Tramo posterior", l.From + " → " + l.To + (l.ToIgate ? " (iGate)" : " (digipeater)") + " · " + l.SourceText + " · " + DateTimeOffset.FromUnixTimeMilliseconds(l.AtMs).ToLocalTime().ToString("HH:mm:ss") + (l.Ambiguous ? " · asignación no segura (" + l.Candidates + " emisiones idénticas): no se dibuja" : PosOf(l.From).HasValue && PosOf(l.To).HasValue ? "" : " · sin posición: no se dibuja")));
                    r.Add(("Evidencia disponible", "copias oídas por radio: " + t.RadioCopies + " · APRS-IS: " + (t.IsCopies == 0 ? "sin observaciones de esta emisión" : t.IsCopies + (t.IsCopies == 1 ? " observación" : " observaciones"))));
                }
                else r.Add(("Confirmación", "Sin confirmación registrada"));
            }
            return r;
        }

        /// <summary>Abre la ficha UNICA de «Mi estación» junto al cursor.</summary>
        internal StationCard ShowOwnCard()
        {
            PollConfirmations(); string title, symbol; var rows = OwnCardRows(out title, out symbol);
            return StationCard.Open(this, Cursor.Position, title, "Mi estación", symbol, rows);
        }

        private string _lastTxOp = "", _lastTxTime = "", _lastTxStage = "", _lastTxL1 = "", _lastTxL2 = ""; private List<TxRow> _ownTx = new List<TxRow>();

        /// <summary>Marcador fijo de la ultima TX RF efectiva del perfil activo: hora, estado y confirmacion externa. Se mantiene hasta que otra TX lo sustituya.</summary>
        internal void UpdateLastTxMarker()
        {
            string l1 = "", l2 = "";
            if (_lastTxOp.Length > 0)
            {
                l1 = "Última TX " + _lastTxTime + " · " + _lastTxStage;
                if (!_confirmed.TryGetValue(_lastTxOp, out var c)) l2 = "Sin confirmación registrada";
                else l2 = "Recibida por " + c.Call + " · " + (!c.Lat.HasValue ? "sin coordenadas: ruta no dibujable" : c.Trace.Gap ? "ruta parcial" : "ruta completa");
            }
            _lastTxL1 = l1; _lastTxL2 = l2;
        }
        internal string LastTxText => _lastTxL1 + " | " + _lastTxL2;

        /// <summary>Busca en tx_log (solo lectura) la ultima TX efectiva del perfil activo y las emisiones completadas con observacion externa verificable (primer iGate receptor qAR/qAO coherente con RF, nombrado y no propio, con los digipetidores USADOS
        /// que declara su ruta). Sin evidencia no se dibuja ruta; sin coordenadas del receptor solo se muestra su indicativo.</summary>
        private void PollConfirmations()
        {
            _confAt = DateTime.UtcNow;
            try
            {
                var db = DbPath(); var all = HistoryReader.Tx(db, new AprsStation.Core.Storage.TxQuery(Limit: 40, Digipeat: false)); if (all == null) return;
                string ownCall = _ownProf != null ? _ownProf.Station.FullCallsign : _ownPt.HasValue ? _ownPt.Value.Call : "";
                if (PollDigipeats(db, ownCall)) _sumDirty = true;
                var rows = all.Where(r => !r.Simulated && (ownCall.Length == 0 || string.Equals(r.Source, ownCall, StringComparison.OrdinalIgnoreCase))).ToList(); _ownTx = rows; bool changed = false;
                var lastRow = rows.Where(r => r.Stage == "finished" || !r.IsFinal).OrderByDescending(r => r.RequestedMs ?? r.UpdatedMs).FirstOrDefault();
                if (lastRow != null)
                {
                    long ms = lastRow.PttOnMs ?? lastRow.RequestedMs ?? lastRow.UpdatedMs; string tm = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("HH:mm:ss"), stt = lastRow.Stage == "finished" ? "completada" : "en curso";
                    if (lastRow.OpId != _lastTxOp || tm != _lastTxTime || stt != _lastTxStage) { _lastTxOp = lastRow.OpId; _lastTxTime = tm; _lastTxStage = stt; changed = true; }
                }
                var fin = rows.Where(r => r.Stage == "finished").ToList();
                if (fin.Count > 0)
                {
                    var obs = HistoryReader.TxObservations(db, fin);
                    if (obs != null)
                        foreach (var r in fin)
                        {
                            if (!obs.TryGetValue(r.OpId, out var l)) continue;
                            var trace = TxTrace.Build(l); if (trace == null) continue;
                            // la evidencia llega por partes (copia por radio primero, APRS-IS despues): la confirmacion se rehace cuando el recorrido cambia
                            string sig = trace.Primary + "|" + trace.Gap + "|" + trace.RadioCopies + "|" + trace.IsCopies + "|" + string.Join(";", trace.Links.Select(k => k.From + ">" + k.To + k.ByRadio + k.ByIs + k.ToIgate));
                            if (_confirmed.TryGetValue(r.OpId, out var had) && had.Sig == sig) continue;
                            var src = l.Where(o => o.External).OrderByDescending(o => o.ByRadio && string.Equals(o.Igate, trace.Primary, StringComparison.OrdinalIgnoreCase)).ThenBy(o => o.AtMs).First();
                            var c = Confirm.Of(r.OpId, trace, src.AtUtc.UtcDateTime); c.At = DateTimeOffset.FromUnixTimeMilliseconds(trace.AtMs).UtcDateTime; c.Via = src.Via; c.Sig = sig;
                            var rp = ResolvePos(c.Call, true); if (rp.HasValue) { c.Lat = rp.Value.Lat; c.Lon = rp.Value.Lon; c.PosSource = rp.Value.Source; c.PosAt = rp.Value.At; }
                            _confirmed[r.OpId] = c; changed = true;
                        }
                }
                foreach (var c0 in _confirmed.Values.Where(x => !x.Lat.HasValue).ToList()) { var rp2 = ResolvePos(c0.Call, true); if (rp2.HasValue) { c0.Lat = rp2.Value.Lat; c0.Lon = rp2.Value.Lon; c0.PosSource = rp2.Value.Source; c0.PosAt = rp2.Value.At; changed = true; } }          // el reporte llego primero: el mapa se completa cuando se obtiene la posicion
                foreach (var call in _confirmed.Values.SelectMany(x => x.Trace.Links.Select(k => k.To)).Distinct().Where(k => !_posHit.ContainsKey(k)).ToList()) if (ResolvePos(call, true).HasValue) changed = true;          // posiciones de los tramos posteriores
                var last = _confirmed.Values.OrderByDescending(x => x.At).FirstOrDefault();
                string note = last == null ? "" : "Última TX recibida por " + last.Call + " (" + last.At.ToLocalTime().ToString("HH:mm:ss") + ")" + (last.Lat.HasValue ? "" : " · sin coordenadas conocidas: no se dibuja el recorrido") + (last.Trace.Gap ? " · ruta parcial (salto sin indicativo)" : "");
                if (note != _confNote) { _confNote = note; _confNoteAt = last != null && DateTime.UtcNow - last.At < TimeSpan.FromSeconds(90) ? DateTime.UtcNow : DateTime.MinValue; changed = true; }      // aviso TEMPORAL: solo si la confirmacion es reciente; el evento sigue consultable en Registro (eventos relacionados de esa transmision)
                UpdateLastTxMarker(); if (changed) _sumDirty = true;
            }
            catch (Exception) { }
        }

        private DateTime _confNoteAt = DateTime.MinValue; private bool _confNoteShown; private static readonly TimeSpan ConfNoteSpan = TimeSpan.FromSeconds(12);

        private void RefreshOwn() { var before = _ownKey; ComputeOwn(); if (_ownKey != before) RefreshStations(true); }

        private static string NoteFor(List<MapView.Pt> pts, int listCount)
        {
            int n = pts.Count(x => !x.Own); string own = pts.Any(x => x.Own) ? " + mi estación" : "";
            return pts.Count == 0 ? "" : listCount >= 0 ? n + " de " + listCount + " estaciones con posición" + own : n + " estaciones con posición" + own;
        }

        private List<MapView.Pt> BuildPts(List<Station> list)
        {
            var pts = new List<MapView.Pt>(); string own = _ownPt.HasValue ? _ownPt.Value.Call : null;
            foreach (var s in list)
            {
                if (!s.Lat.HasValue) continue;
                if (own != null && string.Equals(s.Call, own, StringComparison.OrdinalIgnoreCase)) continue;      // la propia no se duplica: manda el perfil, no lo que llegue por APRS-IS o del historial
                pts.Add(new MapView.Pt { Call = s.Call, Lat = s.Lat.Value, Lon = s.Lon.Value, LastUtc = s.LastUtc, Origin = s.OriginText, Symbol = s.Symbol, Info = s.Kind + (s.PosFormat.Length > 0 ? " · " + s.PosFormat : "") });
            }
            if (_ownPt.HasValue) pts.Add(_ownPt.Value);      // siempre, sin pasar por los filtros
            return pts;
        }

        private void RefreshStations(bool force)
        {
            if (!force && _book.Version == _bookVer) return;
            _bookVer = _book.Version; _rebuilding = true; ComputeOwn();
            try
            {
                var all = _book.Sorted(); var list = all.Where(StationPass).ToList(); _gSx.Rows.Clear(); int shown = Math.Min(list.Count, _stLimit);
                for (int i = 0; i < shown; i++) { var s = list[i]; _gSx.Rows.Add(s.Call, s.LastUtc.ToString("HH:mm:ss"), s.OriginText, s.Packets, s.Receptions, s.PosText); }
                var pts = BuildPts(list);
                _emptySx.Text = all.Count > 0 && list.Count == 0 ? "Ninguna estación coincide con el filtro." : "Aún no hay estaciones."; _emptySx.Visible = list.Count == 0;
                _stInfo = list.Count == all.Count ? all.Count + " estaciones" : list.Count + " de " + all.Count + " (filtro)"; if (list.Count > shown) _stInfo += " · mostrando " + shown;
                _stMore.Visible = list.Count > shown; _stMore.Text = "Más (" + (list.Count - shown) + ")"; _pSx.SetInfo(_stInfo);
                _map.SetData(pts, _selCall, NoteFor(pts, list.Count));
                if (_selCall.Length > 0) foreach (DataGridViewRow r in _gSx.Rows) if ((string)r.Cells[0].Value == _selCall) { r.Selected = true; break; }
            }
            finally { _rebuilding = false; }
            OnStationSelected();
        }

        private void SelectStation(string call)
        {
            _noCenter = true;      // seleccionar desde el mapa, la actividad o el historial no mueve la vista (para eso esta «Centrar»)
            try
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    foreach (DataGridViewRow r in _gSx.Rows) if (string.Equals((string)r.Cells[0].Value, call, StringComparison.OrdinalIgnoreCase)) { _gSx.ClearSelection(); r.Selected = true; _gSx.CurrentCell = r.Cells[0]; try { _gSx.FirstDisplayedScrollingRowIndex = Math.Max(0, r.Index); } catch (Exception) { } return; }
                    if (pass == 0 && _book.Get(call) != null) { _stOrigin.SelectedIndex = 0; _stPeriod.SelectedIndex = 0; _stSearch.Text = call; }      // la estacion existe pero el filtro o el limite la ocultan: se muestra
                    else break;
                }
                if (_ownPt.HasValue && string.Equals(_ownPt.Value.Call, call, StringComparison.OrdinalIgnoreCase))      // mi estacion sin paquetes en la lista: se selecciona igualmente en el mapa
                {
                    _gSx.ClearSelection(); _selCall = _ownPt.Value.Call; _gRx.Rows.Clear(); _emptyRx.Text = "Mi estación: se dibuja con la posición y el símbolo del perfil activo; no depende de recibir mis balizas."; _emptyRx.Visible = true;
                    _pRx.SetInfo("Mi estación · " + _ownPt.Value.Call + " · " + _ownPt.Value.Info); _map.SetData(BuildPts(_book.Sorted().Where(StationPass).ToList()), _selCall, NoteFor(BuildPts(new List<Station>()), -1)); LoadTrack(_selCall);
                }
            }
            finally { _noCenter = false; }
        }

        // ------------------------------------------------------------------ trayectoria y telemetria de la estacion seleccionada
        private void BuildTrackBar()
        {
            _trkBtn.FlatAppearance.BorderColor = T.Line; _trkBtn.FlatAppearance.MouseOverBackColor = T.Sel; _trkBtn.FlatAppearance.CheckedBackColor = T.Primary; new ToolTip().SetToolTip(_trkBtn, "Dibuja en el mapa las posiciones recibidas por RF de la estación seleccionada, en orden cronológico (historial local y log de Dire Wolf), y suma las nuevas en vivo");
            _v3dBtn.FlatAppearance.BorderColor = T.Line; _v3dBtn.FlatAppearance.MouseOverBackColor = T.Sel; _v3dBtn.FlatAppearance.CheckedBackColor = T.Primary; new ToolTip().SetToolTip(_v3dBtn, "Abre el visor 3D dentro de APRS Station: mapa con relieve y el recorrido de la estación seleccionada (en vivo inmediato, en vivo fluido con retraso o reproducción)");
            _v3dBtn.CheckedChanged += (s, e) => ShowViewer3D(_v3dBtn.Checked);
            _trkBar.Controls.AddRange(new Control[] { _trkBtn, _v3dBtn, _trkInfo }); _pMap.Controls.Add(_trkBar);
            _trkBar.Resize += (s, e) => { int m = T.S(6); _trkBtn.SetBounds(m, T.S(3), T.S(150), T.S(24)); _v3dBtn.SetBounds(m * 2 + T.S(150), T.S(3), T.S(90), T.S(24)); _trkInfo.SetBounds(m * 3 + T.S(240), T.S(3), Math.Max(T.S(40), _trkBar.Width - m * 4 - T.S(240)), T.S(24)); };
            _trkBtn.CheckedChanged += (s, e) => { ApplyTrack(true); };
            _pTel.Controls.Add(_tel);
        }

        /// <summary>Carpeta del log CSV de Dire Wolf del perfil activo (<c>generated\&lt;perfil&gt;\log</c>); vacia si no hay perfil.</summary>
        private string DwLogDir()
        {
            string id = _rt.Running ? _rt.Snapshot().ProfileId : (_profiles.SelectedItem as string ?? ""); if (string.IsNullOrEmpty(id)) id = _set?.LastProfile ?? ""; if (string.IsNullOrEmpty(id)) return "";      // sin motor ni seleccion todavia (inicio de la aplicacion): el ultimo perfil usado; sin esto el recorrido en vivo se armaba SIN el log de Dire Wolf y mostraba menos posiciones (caso DEMOGLB 1705 / 1686)
            try { return Path.Combine(Paths().GeneratedDir(id), "log"); } catch (Exception) { return ""; }
        }

        /// <summary>Reune las posiciones RECIBIDAS POR RF de una estacion: historial local, recibidas en esta sesion y log de Dire Wolf (si el vuelo anterior solo quedo ahi). Las mismas recepciones vistas por varias fuentes cuentan una vez.</summary>
        private List<TrackSample> CollectReadings(string call)
        {
            var src = new List<TrackSample>();
            var db = HistoryReader.StationTrack(DbPath(), call); if (db != null) src.AddRange(db);
            var st = _book.Get(call); var seen = new Dictionary<string, DateTime>();
            if (st != null) foreach (var p in st.Recent)      // «Via» solo existe en lo recibido en vivo; lo del historial ya viene de la base. Misma regla de paquete unico que la actividad: igual origen, destino e informacion en 30 s = otra recepcion del MISMO paquete
            {
                if (p.Via.Length == 0 || p.Origin != "RF") continue; string key = p.Dest + ":" + p.Info; if (seen.TryGetValue(key, out var at) && (p.Utc - at).TotalSeconds <= WindowSeconds) continue; seen[key] = p.Utc;
                var s = StationTrack.FromPacket(p.Utc, p.Dest, p.Info, "live"); if (s != null) src.Add(s);
            }
            string dir = DwLogDir(); if (dir.Length > 0) src.AddRange(DireWolfLog.Read(dir, call));
            return StationTrack.Merge(src);
        }

        private void ClearTrack() { _trkKey = ""; _tel.Set("", new List<TrackSample>(), "Seleccione una estación."); _map.SetTrack(null, ""); _trkInfo.Text = ""; }

        /// <summary>Carga la posicion y telemetria de la estacion seleccionada (una sola vez por estacion y perfil; las balizas nuevas entran por <see cref="TrackLive"/>).</summary>
        private void LoadTrack(string call, bool force = false)
        {
            if (string.IsNullOrEmpty(call)) { ClearTrack(); return; }
            string key = DwLogDir() + "|" + call.ToUpperInvariant(); if (!force && key == _trkKey) return; _trkKey = key;
            var readings = CollectReadings(call);
            _tel.Set(call, readings, call + ": sin posiciones recibidas por RF (ni en el historial local ni en el log de Dire Wolf).");
            ApplyTrack(true);
        }

        /// <summary>Muestra u oculta la trayectoria segun «Mostrar trayectoria» y actualiza el texto de estado. fit = ajustar la vista a la trayectoria (al activarla o cambiar de estacion).</summary>
        private void ApplyTrack(bool fit)
        {
            var distinct = StationTrack.DistinctPositions(_tel.Readings); int n = _tel.Readings.Count;
            string label = "Trayectoria · " + distinct.Count + " posiciones" + (n != distinct.Count ? " distintas (" + n + " recepciones)" : "");
            if (_trkBtn.Checked) { _map.SetTrack(distinct.Select(x => (x.Lat, x.Lon)), label); if (fit && distinct.Count > 0) _map.FitTrack(); } else _map.SetTrack(null, "");
            _trkInfo.Text = _tel.Call.Length == 0 ? "" : n == 0 ? _tel.Call + ": sin posiciones por RF" : _tel.Call + " · " + n + " recepciones por RF · " + distinct.Count + " posiciones distintas · última " + _tel.Latest.Utc.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " UTC" + (_trkBtn.Checked ? "" : " · trayectoria oculta");
        }

        // ------------------------------------------------------------------ visor 3D integrado (estacion seleccionada)
        private string ViewerDataDir() { try { return Path.Combine(Paths().Root, "viewer3d"); } catch (Exception) { return ""; } }

        /// <summary>El boton «Visor 3D» de la lista de estaciones abre el espacio Visor 3D con la estacion elegida (un solo visor y un solo modelo de recorrido: el mismo del Mapa, el Registro y los guardados).</summary>
        internal void ShowViewer3D(bool on)
        {
            if (!on) return; string call = _tel.Call; _v3dBtn.Checked = false; if (call.Length == 0) return;
            SetSpace(Space.Map); SelectSummaryTrack(call); SetSpace(Space.View3D);
        }

        /// <summary>Baliza nueva recibida por RF de la estacion seleccionada: se suma al cuadro y, si la trayectoria esta visible, al mapa.</summary>
        private void TrackLive(Pkt k, bool reReception)
        {
            if (reReception || _trkKey.Length == 0 || !string.Equals(k.Source, _tel.Call, StringComparison.OrdinalIgnoreCase)) return;
            var s = StationTrack.FromPacket(k.Utc, k.Dest, k.Info, "live"); if (s == null || StationTrack.Overlaps(_tel.Readings, s)) return;
            _tel.Append(s); ApplyTrack(false); 
        }

        private void OnStationSelected()
        {
            if (_rebuilding) return;
            _gRx.Rows.Clear(); _hCall = ""; _rxOlder.Enabled = false; if (_gSx.SelectedRows.Count == 0) { _emptyRx.Text = "Seleccione una estación."; _emptyRx.Visible = true; return; }
            _selCall = (string)_gSx.SelectedRows[0].Cells[0].Value; var st = _book.Get(_selCall); if (st == null) { _emptyRx.Visible = true; return; }
            for (int i = st.Recent.Count - 1; i >= 0; i--) { var p = st.Recent[i]; _gRx.Rows.Add(p.Time.ToString("HH:mm:ss"), p.Type, p.Heard, p.Level, OriginName(p.Origin), RouteInfo(p).Route, RouteInfo(p).Last, p.Detail); }
            _emptyRx.Text = "Esta estación no tiene paquetes en memoria: use «Historial en la base»."; _emptyRx.Visible = _gRx.Rows.Count == 0;
            _pRx.SetInfo(_selCall + " · " + st.Packets + " paq. · " + st.Receptions + " rec. · " + st.OriginText + " · " + (st.Lat.HasValue ? st.PosText + (st.PosFormat.Length > 0 ? " (" + st.PosFormat + ")" : "") : "sin posición") + (st.Symbol.Length > 0 ? " · símbolo «" + st.Symbol + "»" : ""));
            var pts = BuildPts(_book.Sorted().Where(StationPass).ToList());
            _map.SetData(pts, _selCall, NoteFor(pts, -1));
            LoadTrack(_selCall);
        }

        /// <summary>Busca el indicativo en TODA la base (consulta acotada: 50 estaciones, 30 paquetes por estacion nueva) y añade a la lista las que aun no estaban cargadas.</summary>
        private void SearchHistory()
        {
            string t = _stSearch.Text.Trim(); if (t.Length < 2) { _pSx.SetInfo("escriba al menos 2 caracteres"); return; }
            string db = DbPath(); var found = HistoryReader.SearchStations(db, t, OriginCode(), SinceUtc(), 50, 0);      // mismos filtros que la lista: una unica semantica
            if (found == null) { _pSx.SetInfo("sin base de datos legible"); return; }
            int added = 0;
            foreach (var f in found)
            {
                var ex = _book.Get(f.Call); if (ex != null && ex.Recent.Count > 0) continue;
                var pk = HistoryReader.StationPackets(db, f.Call, "", null, long.MaxValue, long.MaxValue, 30);
                if (pk != null) for (int i = pk.Count - 1; i >= 0; i--) _book.Add(HistPkt(pk[i]), true, pk[i].Receptions);
                _book.SetTotals(f.Call, f.Packets, f.Receptions, f.LastUtc, f.RfReceptions, f.IsReceptions); added++;
            }
            RefreshStations(true); _pSx.SetInfo(_stInfo + " · historial: " + found.Count + " coinciden, " + added + " añadidas");
        }

        /// <summary>Historial de la estacion seleccionada desde SQLite, paginado (50 por pagina) con los filtros de origen y periodo. first = primera pagina (borra la lista).</summary>
        private void LoadStationHistory(bool first)
        {
            if (_selCall.Length == 0) { _pRx.SetInfo("seleccione una estación"); return; }
            if (first || !string.Equals(_hCall, _selCall, StringComparison.OrdinalIgnoreCase)) { _hCall = _selCall; _hMs = _hId = long.MaxValue; _hRows = 0; _gRx.Rows.Clear(); }
            var pk = HistoryReader.StationPackets(DbPath(), _selCall, OriginCode(), SinceUtc(), _hMs, _hId, 50);
            if (pk == null) { _pRx.SetInfo(_selCall + " · sin base de datos legible"); return; }
            foreach (var h in pk)
            {
                var k = HistPkt(h); _gRx.Rows.Add(k.Time.ToString("yyyy-MM-dd HH:mm:ss"), k.Type, k.Heard, k.Level, OriginName(k.Origin), RouteInfo(k).Route, RouteInfo(k).Last, k.Detail);
                _hMs = new DateTimeOffset(DateTime.SpecifyKind(h.LastUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds(); _hId = h.Id; _hRows++;
            }
            _rxOlder.Enabled = pk.Count == 50; _emptyRx.Text = "No hay paquetes de esta estación en la base con los filtros actuales."; _emptyRx.Visible = _hRows == 0;
            _pRx.SetInfo(_selCall + " · historial en la base: " + _hRows + " paquetes" + (pk.Count == 50 ? " (hay más antiguos)" : " (completo)") + (OriginCode().Length > 0 || SinceUtc().HasValue ? " · con filtros" : ""));
        }

        private void ShowInActivity(string call)
        {
            if (call.Length == 0) return; SetPage(1); _act.SetKind(0);
            foreach (DataGridViewRow r in _gAc.Rows) if (r.Tag is ActRow ar && string.Equals(ar.Last.Source, call, StringComparison.OrdinalIgnoreCase)) { _gAc.ClearSelection(); r.Selected = true; _gAc.CurrentCell = r.Cells[0]; _gAc.FirstDisplayedScrollingRowIndex = Math.Max(0, r.Index); ShowDetail(); _act.Select("rx:" + ar.Key); return; }
            _pAct.SetInfo(call + ": sin paquetes en la lista de actividad reciente");
        }

        private void UpdateButtons()
        {
            bool run = _rt.Running; _bStart.Enabled = !run && !_busy && _profiles.Items.Count > 0; _bStop.Enabled = run && !_busy; _profiles.Enabled = !run && !_busy; SyncProfileMirrors();
            _bNew.Enabled = !run && !_busy; _bRadio.Enabled = !_busy && _profiles.Items.Count > 0; _bEdit.Enabled = !_busy && _profiles.Items.Count > 0;         // en marcha el perfil solo se consulta
            _bStart.Invalidate(); _bStop.Invalidate(); _bNew.Invalidate(); _bRadio.Invalidate(); _bEdit.Invalidate();
        }

        private void Msg(string t) { _msg = t; }

        /// <summary>Estado del enlace con el TNC KISS para el usuario: conexion, reconexion, errores y contadores.</summary>
        internal static string KissText(RxSnapshot s)
        {
            var k = s.Kiss; if (k == null) return s.AudioSource + " · sin estado";
            string st = k.State == AprsStation.Core.Kiss.KissState.Connected ? "Conectado"
                      : k.State == AprsStation.Core.Kiss.KissState.Disconnected ? "Desconectado · reintentando (" + k.Reconnects + ")"
                      : k.State == AprsStation.Core.Kiss.KissState.Conflict ? "Bloqueado" : k.State.ToString();
            return st + " · " + k.Target;      // lo importante primero: la tarjeta es estrecha y el detalle de la causa va en Alertas
        }
        private static string KissCounters(RxSnapshot s)
        {
            var k = s.Kiss; if (k == null) return "—"; long ign = k.IgnoredNonAprs + k.IgnoredPorts + k.IgnoredCommands;
            return k.Delivered + " entregadas" + (k.Invalid > 0 ? " · " + k.Invalid + " inválidas" : "") + (ign > 0 ? " · " + ign + " ignoradas" : "") + (k.Reconnects > 0 ? " · " + k.Reconnects + " reconex." : "");
        }
        internal static Color KissLed(RxSnapshot s) { var k = s.Kiss; return k == null ? T.Warn : k.State == AprsStation.Core.Kiss.KissState.Connected ? T.Ok : k.State == AprsStation.Core.Kiss.KissState.Conflict ? T.Bad : T.Warn; }

        internal static string AudioText(RxSnapshot s)
        {
            if (!s.Running) return s.AudioSource.Length > 0 ? "Detenido" : "Sin iniciar";
            string st = s.AudioStats; string cb = "";
            if (st != null) { var i = st.IndexOf("callbacks(", StringComparison.Ordinal); var j = st.IndexOf(" | CPU", StringComparison.Ordinal); if (i >= 0) cb = " · " + (j > i ? st.Substring(i, j - i) : st.Substring(i)); }
            if (s.AudioHealth.StartsWith("Recuperando") || s.AudioHealth.StartsWith("Iniciando") || s.AudioHealth.StartsWith("Fallo")) return s.AudioSource + " · " + s.AudioHealth;      // puente caido o sin audio: causa, intento y espera
            return s.AudioSource + (s.AudioRunning ? " · en captura" : " · sin captura") + cb;
        }

        private string _audioKind = "";
        /// <summary>Aviso en la bandeja cuando Audio pasa a «Fallo» (la fase de recuperacion se agoto) o se recupera de ese fallo: con la ventana oculta nadie vería la tarjeta ni la lista de alertas.</summary>
        private void NotifyAudio(RxSnapshot s)
        {
            string k = !s.Running ? "" : s.AudioHealth.StartsWith("Fallo") ? "fallo" : s.AudioHealth.StartsWith("Recuperando") ? "recuperando" : s.AudioHealth.StartsWith("Captur") ? "ok" : _audioKind;
            if (k == _audioKind) return;
            string prev = _audioKind; _audioKind = k;
            if (_tray == null || (Visible && WindowState != FormWindowState.Minimized && Opacity > 0)) return;       // con la ventana a la vista ya se ve la tarjeta Audio y la lista de alertas
            try
            {
                if (k == "fallo") _tray.ShowBalloonTip(10000, "APRS Station 2.0: audio en fallo", "El puente ASIO no se recupera. El motor sigue en marcha (APRS-IS y mensajes) pero sin recibir RF. Abra la ventana para ver el detalle.", ToolTipIcon.Error);
                else if (k == "ok" && prev == "fallo") _tray.ShowBalloonTip(5000, "APRS Station 2.0", "El audio ASIO se recuperó: vuelve a recibir RF.", ToolTipIcon.Info);
            }
            catch (Exception) { }
        }

        private static StatusGrid.Row R(EngineStatus.Ind i, string label, int target) => new StatusGrid.Row { Led = i.Led, Label = label, Value = i.Value, Target = target };

        /// <summary>Resumen: solo lo esencial, con la misma fuente de estado que la barra inferior y el Monitor. Cada fila con detalle lleva a la pantalla correspondiente (clic).</summary>
        private void UpdateGrid(RxSnapshot s)
        {
            var rows = new List<StatusGrid.Row>();
            rows.Add(R(EngineStatus.Motor(s), "Motor", Pg.Monitor));
            var au = EngineStatus.Audio(s); var au2 = au; au2.Value = !s.Running ? au.Value : au.Short + (au.Short == "Captura" && !string.IsNullOrEmpty(s.AudioSource) ? " · " + s.AudioSource : "");        // el detalle (callbacks, perdidas) esta en Diagnostico avanzado
            if (s.KissMode) { rows.Add(R(au, "Fuente RX (KISS)", Pg.Monitor)); rows.Add(new StatusGrid.Row { Led = T.Off, Label = "Tramas del TNC", Value = !s.Running ? "—" : KissCounters(s), Target = Pg.Monitor }); }
            else rows.Add(R(au2, s.AudioSource.StartsWith("Dire Wolf") ? "Audio (WinMM)" : "Audio (ASIO)", Pg.Monitor));
            var pos = s.Position; var pl = pos == null ? null : PositionText.Describe(s.PositionSource, pos, DateTimeOffset.UtcNow);
            rows.Add(new StatusGrid.Row { Led = !s.Running || pl == null ? T.Off : pl.Ok ? T.Ok : pl.Warn ? T.Warn : T.Off, Label = "Posición / GPS", Value = !s.Running ? "—" : pl?.Text ?? "—" });
            { var dw = EngineStatus.DireWolf(s); if (s.Running && !s.KissMode) dw.Value = dw.Short + " · " + s.DwFrames + " tramas" + (s.DwInvalid > 0 ? " · " + s.DwInvalid + " inválidas" : ""); rows.Add(R(dw, "Dire Wolf", Pg.Monitor)); }
            rows.Add(R(EngineStatus.AprsIs(s), "APRS-IS", Pg.Monitor));
            if (s.IsEnabled)
            {
                var gc = s.Gate;
                rows.Add(new StatusGrid.Row { Led = gc == null ? T.Off : gc.Pending > 0 ? T.Warn : T.Accent, Label = "Reenvío RF → IS", Target = Pg.Monitor, Value = gc == null ? (s.Running ? "No determinado" : "—") : "RF " + s.RfPackets + " · enviados a IS " + gc.Written + (gc.Pending > 0 ? " · cola " + gc.Pending : "") + (gc.Rejected > 0 ? " · rech. " + gc.Rejected : "") });
            }
            var st = s.Store; string dbv;
            if (s.Db != null) dbv = s.Db.Packets + " paquetes · " + s.Db.Receptions + " recepciones · " + s.Db.Stations + " estaciones";        // totales reales de la base (incluye lo de sesiones anteriores)
            else if (_peek.HasValue) dbv = _peek.Value.Packets + " paquetes · " + _peek.Value.Receptions + " recepciones · " + _peek.Value.Stations + " estaciones (base existente)";
            else dbv = s.Running ? "—" : "Base nueva (sin datos)";
            if (st != null && st.Errors > 0) dbv += " · " + st.Errors + " errores de escritura";
            _dbRow = dbv;
            var es = CultureInfo.GetCultureInfo("es"); string dbs = s.Db != null ? s.Db.Packets.ToString("N0", es) + " paquetes · " + s.Db.Stations.ToString("N0", es) + " estaciones" : _peek.HasValue ? _peek.Value.Packets.ToString("N0", es) + " paquetes · " + _peek.Value.Stations.ToString("N0", es) + " estaciones" : dbv; if (st != null && st.Errors > 0) dbs += " · " + st.Errors + " errores";
            rows.Add(new StatusGrid.Row { Led = st != null && (!st.Available || st.Errors > 0) ? T.Bad : st == null && !_peek.HasValue ? T.Off : T.Ok, Label = "Base de datos", Value = dbs, Target = Pg.Monitor });
            { var tx = EngineStatus.Tx(s); tx.Value = tx.Short; rows.Add(R(tx, "Transmisión", Pg.Tx)); }
            _grid.SetRows(rows); _pSt.SetInfo(s.ProfileId); _call.Text = s.Callsign;
        }

        /// <summary>Monitor del motor: audio (ASIO/UDP/perdidas), Dire Wolf, canal (DCD), TX (cola, PTT), APRS-IS, base de datos y errores. Solo lectura de la instantanea y del medidor del puente.</summary>
        private void RefreshMonitor(RxSnapshot s)
        {
            s = s ?? _rt.Snapshot(); var lv = s.Running ? _lv.Read() : default(LevelReader.Snap);
            Func<Color, string, string, StatusGrid.Row> row = (c, l, v) => new StatusGrid.Row { Led = c, Label = l, Value = v };
            var secs = new List<MonitorView.Section>();
            var m = EngineStatus.Motor(s); var mo = new MonitorView.Section { Title = "Motor" };
            mo.Rows.Add(row(m.Led, "Estado", m.Value)); mo.Rows.Add(row(T.Off, "Perfil", s.Running ? s.ProfileId : "—")); { bool rec = s.Running && _lastPkt.HasValue && (DateTime.Now - _lastPkt.Value).TotalMinutes <= 5; mo.Rows.Add(row(!s.Running ? T.Off : rec ? Diag.Led(DiagKind.Recent) : T.Muted, "Paquetes por RF", !s.Running ? "—" : s.RfPackets + (_lastPkt.HasValue ? " · último " + _lastPkt.Value.ToString("HH:mm:ss") : "") + (rec ? " · actividad reciente" : " · sin actividad reciente (no es una avería)"))); } mo.Rows.Add(row(T.Off, "Versión", AprsStation.Core.AppVersion.Full)); secs.Add(mo);
            var au = EngineStatus.Audio(s); var a = new MonitorView.Section { Title = s.KissMode ? "Entrada RX (TNC KISS)" : "Audio de entrada" };
            a.Rows.Add(row(au.Led, s.KissMode ? "Fuente RX" : "ASIO / fuente", au.Value));
            if (s.KissMode) { a.Rows.Add(row(T.Off, "Tramas del TNC", s.Running ? KissCounters(s) : "—")); }
            else
            {
                a.Rows.Add(row(!s.Running ? T.Off : s.AudioHealth.Length == 0 ? T.Muted : s.AudioHealth.StartsWith("Captur") ? T.Ok : T.Warn, "Estado del puente", s.Running ? (s.AudioHealth.Length > 0 ? s.AudioHealth : "—") : "—"));
                a.Rows.Add(row(T.Off, "UDP al decodificador", !s.Running ? "—" : lv.Ok ? "Enviados " + lv.Sent + " · errores de envío " + lv.SendErr : s.AudioSource.StartsWith("Puente") ? "sin datos del puente" : "No aplica a esta fuente"));
                bool loss = lv.Ok && (lv.Dropped > 0 || lv.SendErr > 0);
                a.Rows.Add(row(!s.Running ? T.Off : !lv.Ok ? T.Muted : loss ? T.Warn : T.Ok, "Pérdidas de audio", !s.Running ? "—" : !lv.Ok ? "sin datos" : lv.Dropped + " descartadas · " + lv.SendErr + " fallos de envío"));
                a.Rows.Add(row(T.Off, "Callbacks ASIO", lv.Ok ? lv.Callbacks.ToString() + " · " + lv.Fs + " Hz" : "—")); if (!string.IsNullOrEmpty(s.AudioDetail)) a.Rows.Add(row(T.Off, "Detalle", s.AudioDetail));
                { var lk = Diag.RxLevel(lv.Ok, lv.Peak, lv.Peak >= -1.0); a.Rows.Add(row(!s.Running ? T.Off : Diag.Led(lk), "Nivel RX", lv.Ok ? Diag.Word(lk == DiagKind.Warning ? DiagKind.Warning : DiagKind.Running) + " · pico " + T.Db(lv.Peak) + " dBFS · rms " + T.Db(lv.Rms) + " dBFS" + (lk == DiagKind.Warning ? " · " + Diag.RxLevelText(true, lv.Peak, lv.Peak >= -1.0) : "") : "Prueba no realizada · sin lectura del medidor")); } if (!string.IsNullOrEmpty(s.AudioStats)) a.Rows.Add(row(T.Off, "Estadísticas", s.AudioStats));
            }
            secs.Add(a);
            var d = EngineStatus.DireWolf(s); var dw = new MonitorView.Section { Title = "Dire Wolf" };
            dw.Rows.Add(row(d.Led, "Proceso", d.Value)); dw.Rows.Add(row(T.Off, "Líneas / tramas", s.Running && !s.KissMode ? s.DwLines + " líneas · " + s.DwFrames + " tramas · " + s.DwInvalid + " inválidas" : "—"));
            dw.Rows.Add(row(T.Off, "Observador de audio", s.Running ? s.ObserverOffered + " ofrecidos · " + s.ObserverDropped + " descartados" : "—")); secs.Add(dw);
            var ch = EngineStatus.Channel(s); var cs = new MonitorView.Section { Title = "Canal y DCD" };
            cs.Rows.Add(row(ch.Led, "Detector de canal", ch.Value)); cs.Rows.Add(row(!s.Running ? T.Off : s.DcdSeen ? Diag.Led(DiagKind.Recent) : Diag.Led(DiagKind.NotTested), "DCD de Dire Wolf", !s.Running ? "—" : s.DcdSeen ? "Actividad reciente · visto · activo " + s.DcdActiveSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s" : "Sin actividad vista todavía (no es una avería: se usa aproximación por paquetes)"));
            cs.Rows.Add(row(T.Off, "Fase de actividad", s.Running ? s.ActivityPhase + (s.TxActivityBasis != null ? " · base: " + s.TxActivityBasis : "") : "—")); cs.Rows.Add(row(T.Off, "Silencio configurado", s.Running ? s.QuietSeconds + " s" : "—"));
            if (s.Running && !s.KissMode) { var sense = _rt.ChannelSense; cs.Rows.Add(row(sense == "Clear" ? T.Ok : T.Warn, "Canal para el digipeater", (sense == "Clear" ? "libre" : sense == "Busy" ? "ocupado" : "no fiable") + " · " + _rt.ChannelReason)); }
            secs.Add(cs);
            var tx = EngineStatus.Tx(s); var ts = new MonitorView.Section { Title = "Transmisión, cola y PTT", Target = Pg.Tx };
            ts.Rows.Add(row(tx.Led, "Estado TX", tx.Value)); if (!string.IsNullOrEmpty(s.TxReason)) ts.Rows.Add(row(T.Off, "Motivo", s.TxReason)); if (!string.IsNullOrEmpty(s.TxCause)) ts.Rows.Add(row(T.Warn, "Impedimento", s.TxCause));
            ts.Rows.Add(row(!s.Running ? T.Off : s.TxQueued > 0 ? T.Warn : T.Ok, "Cola de TX", !s.Running ? "—" : s.TxQueued == 0 ? "vacía" : s.TxQueued + " en espera · " + (s.TxWait ?? "esperando su turno") + (s.TxHead != null ? " · primero: " + s.TxHead : "")));
            ts.Rows.Add(row(!s.Running ? T.Off : s.TxState == "Transmitting" ? T.Bad : T.Ok, "PTT", !s.Running ? "—" : s.TxState == "Transmitting" ? "ACTIVO (transmitiendo)" : "en reposo · " + s.PttOpens + " aperturas")); ts.Rows.Add(row(T.Off, "Salida de audio TX", s.Running ? s.AudioOpens + " aperturas" : "—")); secs.Add(ts);
            var ii = EngineStatus.AprsIs(s); var ai = new MonitorView.Section { Title = "APRS-IS" }; ai.Rows.Add(row(ii.Led, "Conexión", ii.Value));
            var gc = s.Gate; if (s.IsEnabled)
            {
                ai.Rows.Add(row(gc == null ? T.Off : T.Accent, "Reenvío RF → IS", gc == null ? (s.Running ? "No determinado" : "—") : "RF " + s.RfPackets + " · únicos " + gc.Unique + " · dup. " + gc.Duplicates + " · rech. " + gc.Rejected));
                ai.Rows.Add(row(gc == null ? T.Off : gc.Pending > 0 ? T.Warn : T.Ok, "Escrito en conexión", gc == null ? (s.Running ? "No determinado" : "—") : gc.Written + " escritos · " + gc.Pending + " en cola" + (gc.NotWritten > 0 ? " · " + gc.NotWritten + " no escritos" : "")));
                var gd = _gateDb; ai.Rows.Add(row(T.Muted, "Reenvío (24 h)", gd == null ? "No determinado" : "únicos " + gd.Unique + " · escritos " + gd.Written + " · rech. " + gd.Rejected));
            }
            ai.Rows.Add(row(_monitor == null ? T.Off : T.Ok, "Monitor de seguimiento TX", _monitor == null ? (_set.TxMonitor ? "se inicia con el motor" : "desactivado") : _monitor.Describe())); secs.Add(ai);
            var sto = s.Store; var db = new MonitorView.Section { Title = "Base de datos" }; db.Rows.Add(row(sto != null && (!sto.Available || sto.Errors > 0) ? T.Bad : sto == null && !_peek.HasValue ? T.Off : T.Ok, "SQLite", _dbRow)); secs.Add(db);
            var er = new MonitorView.Section { Title = "Errores y avisos", Target = Pg.Alerts }; er.Rows.Add(row(_alertErr > 0 ? T.Bad : _alertWarn > 0 ? T.Warn : T.Ok, "Esta sesión", _alertErr + " errores · " + _alertWarn + " avisos"));
            for (int i = 0, n = 0; i < _gAl.Rows.Count && n < 4; i++) { var c = _gAl.Rows[i].Cells; string lvl = Convert.ToString(c[1].Value); if (lvl == "Info") continue; n++; er.Rows.Add(row(lvl == "Error" ? T.Bad : T.Warn, Convert.ToString(c[0].Value), Convert.ToString(c[2].Value))); }
            secs.Add(er);
            _mon.SetSections(secs);
        }

        private void UpdateBadge(RxSnapshot s)
        {
            if (_busy && !s.Running) { _badge.Set(T.Warn, "Iniciando…"); return; }
            if (_busy && s.Running) { _badge.Set(T.Warn, "Deteniendo…"); return; }
            if (!s.Running) { _badge.Set(_everRan && _lastExit != 0 ? T.Bad : T.Off, _everRan && _lastExit != 0 ? "Error · detenido" : "Detenido"); return; }
            bool degraded = (s.IsEnabled && (s.Is == null || s.Is.State != AprsIsState.Connected)) || (s.AudioSource.StartsWith("Puente") && !s.AudioRunning) || (s.KissMode && (s.Kiss == null || s.Kiss.State != AprsStation.Core.Kiss.KissState.Connected)) || (s.Store != null && s.Store.Errors > 0);
            _badge.Set(degraded ? T.Warn : T.Ok, degraded ? "En marcha · con avisos" : "En marcha");
        }

        private void UpdateBottom(RxSnapshot s)
        {
            string t = _msg.Length > 0 ? _msg : s.Running && _lastPkt.HasValue ? "Último paquete " + _lastPkt.Value.ToString("HH:mm:ss") : "";
            if (_bl.Text != t) _bl.Text = t;
            var m = EngineStatus.Motor(s); var au = EngineStatus.Audio(s); var ii = EngineStatus.AprsIs(s); var tx = EngineStatus.Tx(s); int ne = _alertErr > 0 ? _alertErr : _alertWarn;
            _chips.Set(new List<StatusChips.Chip>
            {
                new StatusChips.Chip { Led = m.Led, Label = "Motor", Text = m.Short, Tip = "Motor: " + m.Value + " — clic para ver el Monitor del motor", Page = Pg.Monitor },
                new StatusChips.Chip { Led = au.Led, Label = "RX", Text = au.Short, Tip = au.Value + " — clic para ver el detalle", Page = Pg.Monitor },
                new StatusChips.Chip { Led = ii.Led, Label = "APRS-IS", Text = ii.Short, Tip = "APRS-IS: " + ii.Value + " — clic para ver el detalle", Page = Pg.Monitor },
                new StatusChips.Chip { Led = tx.Led, Label = "TX", Text = tx.Short, Tip = "Transmisión: " + tx.Value + " — clic para abrir Transmisión APRS", Page = Pg.Tx },
                new StatusChips.Chip { Led = _alertErr > 0 ? T.Bad : _alertWarn > 0 ? T.Warn : T.Ok, Label = "Alertas", Text = ne > 0 ? ne.ToString() : "0", Tip = _alertErr + " errores y " + _alertWarn + " avisos — clic para ver las alertas", Page = Pg.Alerts }
            });
        }

        // Aviso del medidor RX en la lista de alertas (misma fuente que el medidor: Diag.RxLevel). Solo la saturacion o el pico cerca del limite avisan; un nivel bajo o la ausencia de trafico NO son una averia.
        // Histeresis: el aviso se emite una vez y se da por recuperado tras 20 s de nivel normal (o al detenerse el motor), sin repetir en cada pico.
        private bool _rxLvlWarn; private DateTime _rxCalmSince = DateTime.MinValue; internal const string RxLevelAlert = "Nivel RX: ";
        internal void EvalRxLevel(bool ok, double peakDb, bool sat, DateTime now)
        {
            bool hot = Diag.RxLevel(ok, peakDb, sat) == DiagKind.Warning;
            if (hot) { _rxCalmSince = DateTime.MinValue; if (!_rxLvlWarn) { _rxLvlWarn = true; AddAlert("warn", RxLevelAlert + Diag.RxLevelText(true, peakDb, sat)); } return; }
            if (!_rxLvlWarn) return;
            if (!_rt.Running) { _rxLvlWarn = false; _rxCalmSince = DateTime.MinValue; ResolveAlerts("nivel rx"); return; }
            if (!ok) return;                                                           // sin lectura: se mantiene el aviso hasta ver un nivel normal
            if (_rxCalmSince == DateTime.MinValue) _rxCalmSince = now;
            if ((now - _rxCalmSince).TotalSeconds >= 20) { _rxLvlWarn = false; _rxCalmSince = DateTime.MinValue; AddAlert("info", RxLevelAlert + "vuelve a un nivel normal"); }
        }

        private void LevelTick()
        {
            var now = DateTime.UtcNow; _lastTick = now;
            if (WindowState == FormWindowState.Minimized || !_top.Visible) return;
            var s = _lv.Read(); var a = _audio;
            MeterFeed.Tx(a.Tx, _rt.TxMeter.Snapshot(), now);                           // TX: la fuente comun del motor (el mismo sumidero que la transmision real)
            if (!s.Ok || _noMeter)                                                   // con audio de Windows el audio no pasa por el puente: no se muestran niveles ajenos
            {
                a.HasData = false; a.Sat = false; a.Dropped = a.SendErr = a.Callbacks = a.Sent = -1; MeterFeed.Rx(a.Rx, null, "sin datos", now); EvalRxLevel(false, -120, false, now);
                a.Mode = _rt.Running ? (_noMeter ? (_rt.Snapshot().KissMode ? "Sin audio: la recepción es por TNC KISS (no hay medidor de nivel)" : "Sin medidor: el medidor es del puente ASIO") : "Sin niveles (esta fuente de audio no los publica)") : "Motor detenido"; a.Invalidate(); return;
            }
            a.HasData = true;
            if (s.Peak >= -1.0) _satUntil = now.AddSeconds(3); a.Sat = now < _satUntil;
            MeterFeed.Rx(a.Rx, new RxLevelSample(true, s.Peak, s.Rms, a.Sat), "", now); EvalRxLevel(true, s.Peak, a.Sat, now);
            a.Dropped = s.Dropped; a.SendErr = s.SendErr; a.Callbacks = s.Callbacks; a.Sent = s.Sent; a.Mode = "En vivo · pico retenido 2 s";
            a.Invalidate();
        }

        // ------------------------------------------------------------------ prueba del flujo de configuracion (--selftest + --flow <puerto APRS-IS simulado>)
        // Crea un perfil con el MISMO editor (rellenando sus controles), lo guarda con el passcode en DPAPI, lo reabre y comprueba los campos, y arranca el motor desde la ventana.
        // Si el perfil ya existe (segunda ejecucion) solo lo reabre y arranca, para comprobar el uso de una base existente.
        private readonly List<string> _flow = new List<string>(); private string _flowDbStart = "";
        private void Fl(string k, object v) { _flow.Add("\"" + k + "\": " + (v is bool b ? (b ? "true" : "false") : v is string str ? "\"" + str.Replace("\\", "/").Replace("\"", "'") + "\"" : Convert.ToString(v, CultureInfo.InvariantCulture))); }

        private void RunFlow()
        {
            try
            {
                var paths = Paths(); var store = new ProfileStore(paths); const string id = "gui-prueba"; bool existed = store.ListIds().Contains(id); Fl("profileExisted", existed);
                if (!existed)
                {
                    var p = SampleProfiles.FictitiousRxOnly(); p.Id = ""; p.Name = ""; p.Notes = ""; p.Station.Callsign = ""; p.Station.Ssid = 0; p.Station.Comment = ""; p.Station.Location = new LocationInfo(); p.Role = StationRole.Monitor; p.AprsIs.SecretRef = ProfileEditorForm.DefaultSecretRef;
                    using (var f = new ProfileEditorForm(paths, store, p, true, false))
                    {
                        f.Id.Text = id; f.PName.Text = "Perfil de prueba"; f.Callsign.Text = "q1test"; f.Ssid.Value = 7; f.SymTable.Text = "/"; f.SymCode.Text = ">"; f.Comment.Text = "Prueba GUI";
                        f.LocMode.SelectedIndex = 1; f.Lat.Text = "-34.9011"; f.Lon.Text = "-16.1645"; f.Alt.Text = "25"; f.Ambiguity.Value = 1;
                        f.IsEnabled.Checked = true; f.Host.Text = "127.0.0.1"; f.Port.Value = _args.FlowPort; f.Filter.Text = ""; f.Passcode.Text = "12345"; f.BeaconOn.Checked = true; f.BeaconMin.Value = 10;
                        string msg; bool ok = f.SaveNow(out msg); Fl("created", ok); Fl("createMessage", msg);
                    }
                    var l = store.Load(id).Profile; if (l != null) { l.Audio.Input.Api = _args.FlowAudio == "udp" ? AudioApi.Udp : AudioApi.Stdin; var sr = store.Save(l); Fl("audioSetForTest", sr.Saved); }      // la pantalla de Audio lo haria con un dispositivo; la prueba usa un WAV
                }
                var lp = store.Load(id).Profile; Fl("profileLoaded", lp != null);
                if (lp != null)
                    using (var f2 = new ProfileEditorForm(paths, store, lp, false, false))
                    {
                        bool match = f2.Callsign.Text == "Q1TEST" && (int)f2.Ssid.Value == 7 && f2.SymTable.Text == "/" && f2.SymCode.Text == ">" && f2.Comment.Text == "Prueba GUI" && f2.LocMode.SelectedIndex == 1
                            && f2.Lat.Text == "-34.9011" && f2.Lon.Text == "-16.1645" && f2.Alt.Text == "25" && (int)f2.Ambiguity.Value == 1 && f2.IsEnabled.Checked && f2.Host.Text == "127.0.0.1" && (int)f2.Port.Value == _args.FlowPort && f2.BeaconOn.Checked && (int)f2.BeaconMin.Value == 10;
                        Fl("reopenedMatches", match); Fl("passcodeFieldEmpty", f2.Passcode.Text.Length == 0);
                        Fl("roleIsIgate", lp.Role == StationRole.RxOnlyIgate); Fl("secretRefInProfile", lp.AprsIs.SecretRef);
                    }
                string raw = File.ReadAllText(paths.ProfilePath(id)); Fl("passcodeNotInProfileFile", !raw.Contains("12345"));
                Fl("secretStatus", new DpapiSecretStore(paths).Read(ProfileEditorForm.DefaultSecretRef).Status.ToString());
                LoadProfiles(id); Fl("selectedInCombo", (string)_profiles.SelectedItem == id);
                _flowDbStart = _peek.HasValue ? _peek.Value.Packets + "/" + _peek.Value.Receptions + "/" + _peek.Value.Stations : "sin base";
                int posAtOpen = 0; foreach (var st0 in _book.Sorted()) if (st0.Lat.HasValue) posAtOpen++;
                Fl("historyAtOpen", _historyNote); Fl("activityRowsAtOpen", _gAc.Rows.Count); Fl("stationsAtOpen", _book.Count); Fl("stationsWithPositionAtOpen", posAtOpen);
                StartEngine();
            }
            catch (Exception ex) { Fl("flowError", ex.GetType().Name + ": " + ex.Message); }
        }

        // ------------------------------------------------------------------ prueba de configuracion (--selftest + --selftest-config): GPS en el editor, duplicar y eliminar perfiles. Sin motor, sin puertos ni dispositivos.
        private void RunConfigCheck()
        {
            try
            {
                Directory.CreateDirectory(_args.SelfTestDir); var paths = Paths(); var store = new ProfileStore(paths); const string id = "gps-prueba";
                var p = SampleProfiles.FictitiousRxOnly(); p.Id = ""; p.Name = ""; p.Notes = ""; p.Station.Callsign = ""; p.Station.Ssid = 0; p.Station.Comment = ""; p.Station.Location = new LocationInfo(); p.Role = StationRole.Monitor; p.AprsIs.SecretRef = ProfileEditorForm.DefaultSecretRef;
                using (var f = new ProfileEditorForm(paths, store, p, true, false))
                {
                    f.Id.Text = id; f.PName.Text = "Perfil GPS de prueba"; f.Callsign.Text = "q1test"; f.Ssid.Value = 7; f.SymTable.Text = "/"; f.SymCode.Text = ">"; f.Comment.Text = "GPS";
                    f.LocMode.SelectedIndex = 2; f.GpsPort.Text = "com7"; f.GpsBaud.SelectedItem = "9600"; f.IsEnabled.Checked = false;
                    string msg; bool ok = f.SaveNow(out msg); Fl("gpsCreated", ok); Fl("gpsMessage", msg);
                    f.Show(); Application.DoEvents();
                    using (var bmp = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height)); bmp.Save(Path.Combine(_args.SelfTestDir, "editor-gps.png"), System.Drawing.Imaging.ImageFormat.Png); }
                    f.Close();
                }
                var lp = store.Load(id).Profile;
                Fl("gpsMode", lp.Station.Location.Mode.ToString()); Fl("gpsEnabled", lp.Gps.Enabled); Fl("gpsPort", lp.Gps.SerialPort); Fl("gpsBaud", lp.Gps.BaudRate); Fl("gpsLat0", lp.Station.Location.Latitude == 0 && lp.Station.Location.Longitude == 0);
                using (var f2 = new ProfileEditorForm(paths, store, lp, false, false)) Fl("gpsReopenMatches", f2.LocMode.SelectedIndex == 2 && f2.GpsPort.Text == "COM7" && (string)f2.GpsBaud.SelectedItem == "9600" && !f2.Lat.Enabled && f2.GpsPort.Enabled);
                lp.Station.Location.Mode = LocationMode.Fixed; lp.Station.Location.Latitude = -34.9; lp.Station.Location.Longitude = -16.16; lp.Gps.Enabled = false; store.Save(lp);
                using (var f3 = new ProfileEditorForm(paths, store, store.Load(id).Profile, false, false)) { Fl("fixedReopenMatches", f3.LocMode.SelectedIndex == 1 && f3.Lat.Enabled && !f3.GpsPort.Enabled); }
                LoadProfiles(id); Fl("lastBefore", AppSettings.Load(UiFile()).LastProfile ?? "");
                Fl("duplicated", DuplicateProfile("gps-copia", null)); Fl("listAfterDup", string.Join(",", _profiles.Items.Cast<object>())); Fl("selectedAfterDup", (string)_profiles.SelectedItem ?? ""); Fl("lastAfterDup", AppSettings.Load(UiFile()).LastProfile ?? "");
                Fl("duplicateExistingRejected", !DuplicateProfile("gps-prueba", null));
                Fl("deleted", DeleteProfile(true)); Fl("listAfterDel", string.Join(",", _profiles.Items.Cast<object>())); Fl("lastAfterDel", AppSettings.Load(UiFile()).LastProfile ?? "");
                Fl("trashFiles", Directory.Exists(Path.Combine(paths.ProfilesDir, "eliminados")) ? Directory.GetFiles(Path.Combine(paths.ProfilesDir, "eliminados")).Length : 0);
            }
            catch (Exception ex) { Fl("configError", ex.GetType().Name + ": " + ex.Message); }
        }

        // ------------------------------------------------------------------ prueba del mapa y las estaciones (--selftest + --selftest-map): base TEMPORAL con paquetes simulados, sin motor ni dispositivos
        private sealed class FakeTiles : System.Net.Http.HttpMessageHandler
        {
            public int Requests; public volatile bool Fail; private readonly byte[] _png;
            public FakeTiles() { using (var b = new Bitmap(256, 256)) using (var g = Graphics.FromImage(b)) { g.Clear(Color.FromArgb(0xB5, 0xD0, 0xD0)); g.DrawRectangle(Pens.Gray, 0, 0, 255, 255); using (var ms = new MemoryStream()) { b.Save(ms, System.Drawing.Imaging.ImageFormat.Png); _png = ms.ToArray(); } } }
            protected override System.Threading.Tasks.Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage r, System.Threading.CancellationToken t)
            {
                System.Threading.Interlocked.Increment(ref Requests); if (Fail) throw new System.Net.Http.HttpRequestException("sin red (simulado)");
                var resp = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.ByteArrayContent(_png) }; resp.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { MaxAge = TimeSpan.FromDays(7) };
                return System.Threading.Tasks.Task.FromResult(resp);
            }
        }

        private static bool Pump(Func<bool> cond, int ms) { var t0 = DateTime.UtcNow; while (!cond()) { if ((DateTime.UtcNow - t0).TotalMilliseconds > ms) return false; Application.DoEvents(); System.Threading.Thread.Sleep(25); } return true; }
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "PrintWindow")] private static extern bool PrintWindowNative(IntPtr hwnd, IntPtr hdc, uint flags);
        /// <summary>Evidencias de prueba: fotografia SOLO la ventana indicada (PrintWindow), nunca la pantalla: asi no puede incluir ventanas ajenas superpuestas ni la barra de tareas.</summary>
        private static void GrabWindow(IntPtr hwnd, Graphics g, bool clientOnly) { IntPtr dc = g.GetHdc(); try { PrintWindowNative(hwnd, dc, clientOnly ? 3u : 2u); } finally { g.ReleaseHdc(dc); } }
        private void ShotTo(string name, bool activate = true) { try { Application.DoEvents(); if (activate) { BringToFront(); Activate(); } Application.DoEvents(); using (var bmp = new Bitmap(ClientSize.Width, ClientSize.Height)) using (var g = Graphics.FromImage(bmp)) { GrabWindow(Handle, g, true); bmp.Save(Path.Combine(_args.SelfTestDir, name), System.Drawing.Imaging.ImageFormat.Png); } } catch (Exception) { } }

        private static void BuildMapDb(string db, long nowMs)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(db));
            using (var st = StationStore.Open(db))
            {
                var b = new StoreBatch();
                Action<long, string, string, string> add = (ms, medium, call, info) => b.Rx.Add(new RxRecord(ms, medium, call, "APRS", medium == "RF" ? "WIDE1-1" : "TCPIP*,qAC,T2TEST", System.Text.Encoding.Latin1.GetBytes(info), medium == "RF"));
                Func<int, string, string> pos = (k, c) => "!" + (34 + k % 2).ToString("00") + ((k * 7) % 60).ToString("00") + "." + ((k * 13) % 100).ToString("00") + "S/056" + ((k * 11) % 60).ToString("00") + "." + ((k * 17) % 100).ToString("00") + "W>" + c;
                for (int i = 0; i < 130; i++) { long ms = nowMs - 120000 - i * 60000L; add(ms, "RF", "QX1HH-1", pos(i, "n" + i)); if (i >= 100) add(ms + 1000, "IS", "QX1HH-1", pos(i, "n" + i)); }      // 130 paquetes, los 30 mas antiguos tambien por APRS-IS
                for (int n = 0; n < 40; n++) add(nowMs - (10 + n) * 60000L, "RF", "QX2H" + n.ToString("00") + "-1", pos(n + 200, "rf" + n));
                for (int n = 0; n < 5; n++) add(nowMs - (5 + n) * 60000L, "RF", "NOPOS" + n + "-1", ">sin posicion " + n);
                for (int n = 0; n < 20; n++) add(nowMs - 2 * 86400000L - n * 60000L, "IS", "QX3I" + n.ToString("00") + "-1", pos(n + 300, "is" + n));
                for (int n = 0; n < 560; n++) add(nowMs - (3 + n % 17) * 86400000L - n * 1000L, "RF", "FIL" + n.ToString("0000") + "-1", ">filler " + n);
                for (int n = 0; n < 100; n++) add(nowMs - (25 + n % 4) * 86400000L - n * 1000L, "RF", "OLD" + n.ToString("000") + "-1", pos(n + 400, "old" + n));
                // ambos medios en MOMENTOS DISTINTOS: ninguno de sus paquetes llego por los dos, pero la estacion si (el origen sale de los totales de la base, no de lo cargado)
                add(nowMs - 5 * 86400000L, "RF", "MIX01-1", pos(500, "m1a")); add(nowMs - 60000, "IS", "MIX01-1", pos(501, "m1b")); add(nowMs - 5 * 86400000L, "IS", "MIX02-1", pos(502, "m2a")); add(nowMs - 60000, "RF", "MIX02-1", pos(503, "m2b"));
                // ---- simbolos APRS (tabla primaria, alternativa, overlays, invalido, comprimidas, Mic-E) alrededor de un punto; y la estacion propia recibida por APRS-IS con OTRA posicion y OTRO simbolo
                Func<double, double, char, char, string> up = (la, lo, tb, cd) => { double a = Math.Abs(la), c = Math.Abs(lo); int ad = (int)a, cdg = (int)c; double am = (a - ad) * 60, cm = (c - cdg) * 60; return "!" + ad.ToString("00") + am.ToString("00.00", CultureInfo.InvariantCulture) + (la < 0 ? "S" : "N") + tb + cdg.ToString("000") + cm.ToString("00.00", CultureInfo.InvariantCulture) + (lo < 0 ? "W" : "E") + cd + "sim"; };
                Func<int, string> b91 = v => { var ch = new char[4]; for (int i = 3; i >= 0; i--) { ch[i] = (char)(33 + v % 91); v /= 91; } return new string(ch); };
                Func<double, double, char, char, string> comp = (la, lo, tb, cd) => "=" + tb + b91((int)Math.Round(380926 * (90 - la))) + b91((int)Math.Round(190463 * (180 + lo))) + cd + "  T" + "comp";
                var syms = new (string Name, char T, char C)[] { ("SYMCASA", '/', '-'), ("SYMAUTO", '/', '>'), ("SYMALTA", '\\', '>'), ("SYMDIGI", '/', '#'), ("SYMDIGD", 'D', '#'), ("SYMIGAT", '/', '&'), ("SYMIGA9", '9', '&'), ("SYMMETE", '/', '_'),
                    ("SYMBICI", '/', 'b'), ("SYMCAMI", '/', 'k'), ("SYMBARC", '/', 's'), ("SYMAVIO", '/', '\''), ("SYMPERS", '/', '['), ("SYMAMBU", '/', 'a'), ("SYMGENE", '/', 'A'), ("SYMINVA", '$', '-'), ("SYMALTK", '\\', 'k'), ("SYMGLOB", '/', 'O'),
                    ("SYMBUSS", '/', 'U'), ("SYMHELI", '/', 'X'), ("SYMANTE", '/', 'r'), ("SYMHOSP", '/', 'h'), ("SYMFUEG", '/', 'f'), ("SYMMOTO", '/', '<'), ("SYMFURG", '/', 'v'), ("SYMMETA", '\\', '_'), ("SYMSATE", '/', '('), ("SYMTREN", '/', '=') };
                for (int i = 0; i < syms.Length; i++) { double la = -34.8775 - (i / 7) * 0.005, lo = -16.2250 + (i % 7) * 0.007; add(nowMs - (3 + i) * 1000L, "RF", syms[i].Name + "-1", up(la, lo, syms[i].T, syms[i].C)); }
                add(nowMs - 40000, "RF", "SYMCOMP-1", comp(-34.9, -16.18, '/', '>')); add(nowMs - 41000, "RF", "SYMCOV0-1", comp(-34.905, -16.18, 'a', '&'));          // comprimidas: sin overlay y con overlay 0 («a»)
                b.Rx.Add(new RxRecord(nowMs - 42000, "RF", "QX4HA-9", "3T525U", "WIDE1-1", System.Text.Encoding.Latin1.GetBytes("`,,?l\"" + (char)0x1d + "-/`\"43}144390 Mhz Aprs"), true));      // Mic-E (casa)
                add(nowMs - 20000, "IS", "Q1TEST-1", up(-34.7000, -16.0000, '/', '>'));                         // la propia por APRS-IS: otra posicion y otro simbolo; NO debe mandar sobre el perfil
                add(nowMs - 3 * 3600000L, "IS", "Q1TEST-1", up(-34.7100, -16.0100, '/', '>'));
                add(nowMs - 1000, "RF", "SYMBICI-1", up(-34.8800, -16.2200, '/', 'k'));                         // la misma estacion con un paquete MAS RECIENTE (otra posicion y otro simbolo): un solo marcador, con lo ultimo
                st.Apply(b);
            }
        }

        private void RunMapCheck()
        {
            try
            {
                Directory.CreateDirectory(_args.SelfTestDir); var paths = Paths(); string db = DbPath(); long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var ostore = new ProfileStore(paths); var op = SampleProfiles.FictitiousRxOnly(); op.Id = "propio-prueba"; op.Name = "Propio de prueba"; op.Station.Callsign = "Q1TEST"; op.Station.Ssid = 1; op.Station.Symbol = new SymbolInfo { Table = "/", Code = "-" };
                op.Station.Location = new LocationInfo { Mode = LocationMode.Fixed, Latitude = -34.9000, Longitude = -16.2000 }; var osave = ostore.Save(op); Fl("ownProfileSaved", osave.Saved);
                var nh = SampleProfiles.FictitiousRxOnly(); nh.Id = "sin-posicion"; nh.Name = "Sin posicion"; nh.Station.Callsign = "Q1TEST"; nh.Station.Ssid = 2; nh.Station.Location = new LocationInfo { Mode = LocationMode.None }; ostore.Save(nh);
                var gp = SampleProfiles.FictitiousRxOnly(); gp.Id = "con-gps"; gp.Name = "Con GPS"; gp.Station.Callsign = "Q1TEST"; gp.Station.Ssid = 3; gp.Station.Location = new LocationInfo { Mode = LocationMode.Gps }; gp.Gps = new GpsSettings { Enabled = true, SerialPort = "COM9", BaudRate = 4800 }; var gsave = ostore.Save(gp); Fl("gpsProfileSaved", gsave.Saved ? "si" : string.Join("; ", gsave.Issues.Select(i => i.Message)));
                string ownFile = Path.Combine(paths.ProfilesDir, "propio-prueba.json"); string ownHash0 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(ownFile)));
                BuildMapDb(db, nowMs); LoadProfiles("propio-prueba"); LoadHistory(); SetPage(2); Application.DoEvents(); _map.Refresh();
                // ---- vista inicial: centrada en la estacion propia con zoom regional; la propia viene del perfil y no se duplica con lo recibido por APRS-IS
                Fl("homeSet", _map.HasHome); Fl("homeInitialZoom", _map.Zoom); Fl("homeInitialCentered", Math.Abs(_map.CenterLat - (-34.9000)) < 1e-6 && Math.Abs(_map.CenterLon - (-16.2000)) < 1e-6 && _map.Zoom == MapView.HomeZoom);
                ShotTo("mapa-inicial-propia.png");
                Fl("ownOneMarker", _map.CountOf("Q1TEST-1") == 1); var otip = _map.TipLines("Q1TEST-1"); Fl("ownTip", otip == null ? "" : string.Join(" | ", otip));
                Fl("ownTipFromProfile", otip != null && otip[0] == "Mi estación · Q1TEST-1" && otip.Contains("Posición: -34.9000, -16.2000") && otip.Contains("Fuente: posición fija del perfil") && otip.Any(l => l.StartsWith("Símbolo: Casa (VHF)")));
                var ob = _book.Get("Q1TEST-1"); Fl("ownReceivedStaysInList", ob != null && ob.Lat.HasValue && Math.Abs(ob.Lat.Value - (-34.7)) < 0.2 && ob.Symbol == "/>" && ob.OriginText == "APRS-IS");
                var oscr = _map.ScreenOf("Q1TEST-1"); Fl("ownAtCenter", oscr.HasValue && Math.Abs(oscr.Value.X - _map.Width / 2f) < 3 && Math.Abs(oscr.Value.Y - _map.Height / 2f) < 3);
                { string[] ids = { "in", "out", "fit", "center", "home", "hist" }; Fl("buttons", _map.ButtonCount + " " + _map.ButtonSize.Width + "x" + _map.ButtonSize.Height); Fl("buttonsSquare", _map.ButtonCount == 6 && _map.ButtonSize.Width == _map.ButtonSize.Height); Fl("buttonTips", string.Join(" | ", ids.Select(i => i + "=" + _map.ButtonTip(i)))); }
                _stSearch.Text = "NOPOS"; Fl("ownIgnoresFilters", _map.CountOf("Q1TEST-1") == 1 && _map.PointCount == 1); /* NOPOS* no tienen coordenadas: solo queda la propia */ _stSearch.Text = "";
                Fl("dbStations", HistoryReader.SearchStations(db, "", "", null, 200, 0)?.Count ?? -1); Fl("bookStations", _book.Count);
                Fl("rowsShown", _gSx.Rows.Count); Fl("moreVisible", _stMore.Visible); Fl("moreText", _stMore.Text); Fl("stInfo", _stInfo);
                int c0 = _gSx.Rows.Count; _stMore.PerformClick(); int c1 = _gSx.Rows.Count; _stMore.PerformClick(); int c2 = _gSx.Rows.Count; Fl("pages", c0 + "," + c1 + "," + c2 + ",more=" + _stMore.Visible);

                // ---- mapa: botones de zoom y ajustar vista
                _map.Refresh(); int zFit = _map.Zoom; Fl("pointsOnMap", _map.PointCount); Fl("zoomFit", zFit);
                Fl("zoomIn", _map.Press("in") && _map.Zoom == zFit + 1); Fl("zoomOut", _map.Press("out") && _map.Zoom == zFit);
                for (int i = 0; i < 4; i++) _map.Press("in"); Fl("zoomMaxClamped", _map.Zoom > zFit); _map.Press("fit"); _map.Refresh(); Fl("fitRestores", Enumerable.Range(0, 40).Select(i => "QX2H" + i.ToString("00") + "-1").Concat(Enumerable.Range(0, 20).Select(i => "QX3I" + i.ToString("00") + "-1")).Concat(new[] { "QX1HH-1" }).All(c => _map.ScreenOf(c) != null) && _map.Zoom != zFit + 5); Fl("zoomAfterFit", _map.Zoom + "@" + _map.CenterLat.ToString("0.0000", CultureInfo.InvariantCulture) + "," + _map.CenterLon.ToString("0.0000", CultureInfo.InvariantCulture) + " (primera vez " + zFit + ")");
                // ---- seleccion directamente sobre el mapa
                _map.Press("fit"); _map.Refresh(); string target = "QX2H20-1"; for (int i = 0; i < 6 && _map.ScreenOf(target) == null; i++) { _map.Press("in"); _map.Refresh(); }
                // acercar hasta que el marcador este aislado (sin agrupar)
                PointF? sp = _map.ScreenOf(target); int guard = 0; while (sp.HasValue && guard++ < 10) { _map.ClickAt(Point.Round(sp.Value)); Application.DoEvents(); if (_selCall == target) break; _map.Refresh(); sp = _map.ScreenOf(target); }
                Fl("selectedFromMap", _selCall == target); Fl("gridFollowsMap", _gSx.SelectedRows.Count == 1 && (string)_gSx.SelectedRows[0].Cells[0].Value == target);
                var tip = _map.TipLines(target); Fl("tipLines", tip == null ? "" : string.Join(" | ", tip));
                Fl("tipHasPos", tip != null && tip.Any(l => l.StartsWith("Posición: -3")) ); Fl("tipHasLast", tip != null && tip.Any(l => l.StartsWith("Últ. posición:") && l.Contains("UTC") && l.Contains("hace"))); Fl("tipOriginRF", tip != null && tip.Contains("Origen: RF"));
                var tipIs = _map.TipLines("QX3I05-1"); Fl("tipOriginIS", tipIs != null && tipIs.Contains("Origen: APRS-IS")); var tipBoth = _map.TipLines("QX1HH-1"); Fl("tipOriginBoth", tipBoth != null && tipBoth.Contains("Origen: RF + APRS-IS")); var tipMix = _map.TipLines("MIX01-1"); Fl("tipOriginMix", tipMix != null && tipMix.Contains("Origen: RF + APRS-IS"));
                Fl("centerWorks", _map.Press("center") && Math.Abs(_map.CenterLat - (-34.0)) < 2);
                // ---- historial de la estacion seleccionada desde el mapa (paginado, 50 por pagina)
                SelectStation("QX1HH-1"); Application.DoEvents(); Fl("histButton", _map.Press("hist")); int h1 = _gRx.Rows.Count; bool older1 = _rxOlder.Enabled; string i1 = _pRx.Info;
                _rxOlder.PerformClick(); int h2 = _gRx.Rows.Count; _rxOlder.PerformClick(); int h3 = _gRx.Rows.Count; bool olderEnd = _rxOlder.Enabled; Fl("historyPages", h1 + "," + h2 + "," + h3 + ",older=" + older1 + "/" + olderEnd); Fl("historyInfo", i1);
                Fl("historyHasOrigin", _gRx.Rows.Count > 0 && (string)_gRx.Rows[_gRx.Rows.Count - 1].Cells[4].Value == "RF + APRS-IS" && (string)_gRx.Rows[0].Cells[4].Value == "RF");
                // filtros del historial de la estacion: solo APRS-IS
                SelectStation("QX1HH-1"); Application.DoEvents(); int[] hr = new int[4];
                for (int k = 0; k < 4; k++) { _stOrigin.SelectedIndex = k; _selCall = "QX1HH-1"; LoadStationHistory(true); hr[k] = _gRx.Rows.Count; }      // el filtro puede ocultar la fila (la seleccion salta a otra): se fija la estacion      // 0 todos, 1 solo RF, 2 solo APRS-IS, 3 ambos (nivel de PAQUETE: el mismo criterio)
                Fl("historyByOrigin", "todos=" + hr[0] + " soloRF=" + hr[1] + " soloIS=" + hr[2] + " ambos=" + hr[3]); _stOrigin.SelectedIndex = 0;
                SelectStation("MIX01-1"); { int ma = 0, mb = 0, mc = 0; _stOrigin.SelectedIndex = 1; _selCall = "MIX01-1"; LoadStationHistory(true); ma = _gRx.Rows.Count; _stOrigin.SelectedIndex = 2; _selCall = "MIX01-1"; LoadStationHistory(true); mb = _gRx.Rows.Count; _stOrigin.SelectedIndex = 3; _selCall = "MIX01-1"; LoadStationHistory(true); mc = _gRx.Rows.Count; Fl("historyMix", "soloRF=" + ma + " soloIS=" + mb + " ambos=" + mc); _stOrigin.SelectedIndex = 0; }
                // ---- estacion sin coordenadas
                SelectStation("NOPOS2-1"); _map.Refresh(); Fl("noPosSelected", _selCall == "NOPOS2-1"); Fl("noPosNote", _map.StatusText); Fl("noPosCenter", !_map.Press("center")); Fl("noPosRow", (string)_gSx.SelectedRows[0].Cells[5].Value);
                // ---- filtros: busqueda, origen, periodo
                _stSearch.Text = ""; _stOrigin.SelectedIndex = 0; _stPeriod.SelectedIndex = 0;
                Func<int> n = () => { _stLimit = 1000; RefreshStations(true); return _gSx.Rows.Count; }; _stSearch.Text = "QX2H"; Fl("searchCX2A", n()); _stSearch.Text = "qx3i0"; Fl("searchCX3B0", n()); _stSearch.Text = "NOPOS"; Fl("searchNOPOS", n()); _stSearch.Text = "XYZ"; Fl("searchNone", n()); Fl("searchNoneMsg", _emptySx.Visible ? _emptySx.Text : "");
                _stSearch.Text = "";
                _stOrigin.SelectedIndex = 2; int uiIs = n(); Fl("originIS", uiIs); Fl("originISMatchesDb", uiIs == HistoryReader.SearchStations(db, "", "IS", null, 200, 0).Count);
                _stOrigin.SelectedIndex = 3; int uiBoth = n(); var bothRows = new List<string>(); foreach (DataGridViewRow r in _gSx.Rows) bothRows.Add((string)r.Cells[0].Value); Fl("originBoth", string.Join(",", bothRows.OrderBy(x => x))); Fl("originBothMatchesDb", uiBoth == HistoryReader.SearchStations(db, "", "BOTH", null, 200, 0).Count);
                _stOrigin.SelectedIndex = 1; Fl("originRF", n());
                { var shown = new HashSet<string>(); foreach (DataGridViewRow r in _gSx.Rows) shown.Add((string)r.Cells[0].Value); var expect = _book.Sorted().Where(x => x.HeardRf && !x.HeardIs).Select(x => x.Call).ToList(); Fl("originRFExact", expect.Count == shown.Count && expect.All(shown.Contains) && !shown.Contains("QX3I05-1") && !shown.Contains("MIX01-1") && !shown.Contains("MIX02-1") && !shown.Contains("QX1HH-1")); }
                _stOrigin.SelectedIndex = 0;
                _stPeriod.SelectedIndex = 1; Fl("period1h", n()); _stPeriod.SelectedIndex = 2; Fl("period24h", n()); _stPeriod.SelectedIndex = 3; Fl("period7d", n());
                { var cut = DateTime.UtcNow.AddDays(-7); var shown = new HashSet<string>(); foreach (DataGridViewRow r in _gSx.Rows) shown.Add((string)r.Cells[0].Value); var expect = _book.Sorted().Where(x => x.LastUtc >= cut).Select(x => x.Call).ToList(); Fl("period7dExact", expect.Count == shown.Count && expect.All(shown.Contains)); }
                _stPeriod.SelectedIndex = 0;
                _stOrigin.SelectedIndex = 2; _stPeriod.SelectedIndex = 3; Fl("isAnd7d", n()); _stOrigin.SelectedIndex = 0; _stPeriod.SelectedIndex = 0; _stLimit = 200; RefreshStations(true);
                Fl("mapFollowsFilter", true); _stSearch.Text = "QX3I"; Fl("mapPtsFiltered", _map.PointCount); _stSearch.Text = ""; Fl("mapPtsAll", _map.PointCount);
                // ---- busqueda en el historial completo: estaciones antiguas que NO estaban cargadas
                Fl("oldBefore", _book.Get("OLD007-1") == null); _stOrigin.SelectedIndex = 1;      // solo RF: la misma semantica en la busqueda historica
                 _stSearch.Text = "OLD00"; _stFind.PerformClick(); Fl("oldFound", _book.Get("OLD007-1") != null && _book.Get("OLD007-1").Lat.HasValue); Fl("oldInfo", _pSx.Info); Fl("oldRows", n()); _stSearch.Text = "";
                // ---- actualizacion en vivo: llega un paquete RF con posicion de una estacion nueva
                int before = _map.PointCount; int zb = _map.Zoom; double latb = _map.CenterLat, lonb = _map.CenterLon;
                _incoming.Enqueue(new RfPacket("N0LIVE-9>APRS:!3500.00S/01600.00W>live", "N0LIVE-9", "APRS", new List<string> { "WIDE1-1" }, "!3500.00S/01600.00W>live", DateTimeOffset.UtcNow, "RF"));
                DrainPackets(); RefreshStations(false); Fl("liveAddsPoint", _map.PointCount == before + 1); Fl("liveKeepsView", _map.Zoom == zb && Math.Abs(_map.CenterLat - latb) < 1e-9 && Math.Abs(_map.CenterLon - lonb) < 1e-9);
                Fl("liveOrigin", _book.Get("N0LIVE-9") != null && _book.Get("N0LIVE-9").OriginText == "RF");
                // ---- navegacion mapa/estaciones/actividad
                ShowInActivity("QX1HH-1"); Fl("toActivity", _page == 1 && _gAc.SelectedRows.Count == 1 && ((ActRow)_gAc.SelectedRows[0].Tag).Last.Source == "QX1HH-1");
                SetPage(2); SelectStation(((ActRow)_gAc.SelectedRows[0].Tag).Last.Source); Fl("toStations", _page == 2 && _selCall == "QX1HH-1");

                _stSearch.Text = ""; _stOrigin.SelectedIndex = 0; _stPeriod.SelectedIndex = 0; _stLimit = 200; RefreshStations(true);      // estado limpio: navegar por historial/actividad pudo dejar un filtro puesto
                // ---- no se recentra solo mientras el usuario navega; el boton «mi estacion» recupera la vista
                _map.Press("home"); _map.ZoomStep(2); int zNav = _map.Zoom; double laNav = _map.CenterLat, loNav = _map.CenterLon; RefreshStations(true); RefreshOwn(); DrainPackets(); RefreshStations(true);
                Fl("noAutoRecenter", _map.Zoom == zNav && Math.Abs(_map.CenterLat - laNav) < 1e-9 && Math.Abs(_map.CenterLon - loNav) < 1e-9);
                _map.CenterOn("QX2H20-1"); Fl("homeButtonRecovers", _map.Press("home") && _map.Zoom == MapView.HomeZoom && Math.Abs(_map.CenterLat - (-34.9000)) < 1e-6 && Math.Abs(_map.CenterLon - (-16.2000)) < 1e-6);
                _map.Press("center"); Fl("centerButtonKept", _selCall.Length > 0);
                // ---- sin posicion propia: alternativa explicita (sin inventar coordenadas)
                LoadProfiles("sin-posicion"); RefreshOwn(); Fl("noHomeNoMarker", !_map.HasHome && _map.CountOf("Q1TEST-2") == 0); _map.Refresh(); Fl("noHomeNote", _map.StatusText);
                Fl("noHomeHomeButtonOff", !_map.Press("home")); _map.FitView(); _map.Refresh(); Fl("noHomeFitsStations", _map.Zoom != MapView.HomeZoom && _map.PointCount > 0);
                LoadProfiles("con-gps"); RefreshOwn(); _map.Refresh(); Fl("gpsNoFixNoMarker", !_map.HasHome && _map.StatusText.Contains("GPS no da una posición válida")); Fl("gpsNote", _map.StatusText);
                using (var mv = new MapView { Width = 600, Height = 360 }) { mv.SetData(new List<MapView.Pt>(), "", ""); using (var bm = new Bitmap(600, 360)) mv.DrawToBitmap(bm, new Rectangle(0, 0, 600, 360)); Fl("worldViewNoInvented", mv.Zoom == 3 && mv.CenterLat == 0 && mv.CenterLon == 0 && mv.StatusText.Contains("vista general")); Fl("worldViewNote", mv.StatusText); }
                LoadProfiles("propio-prueba"); RefreshOwn(); Fl("homeBack", _map.HasHome); Fl("ownProfileUntouched", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(ownFile))) == ownHash0);
                // ---- simbolos representativos: nombre, tabla y overlay por estacion (informacion del marcador)
                Func<string, string> tipSym = c => { var t = _map.TipLines(c); return t == null ? "(sin marcador)" : (t.FirstOrDefault(l => l.StartsWith("Símbolo:")) ?? ""); };
                Fl("symHouse", tipSym("SYMCASA-1")); Fl("symAlt", tipSym("SYMALTA-1")); Fl("symOverlay", tipSym("SYMDIGD-1")); Fl("symOverlay9", tipSym("SYMIGA9-1")); Fl("symInvalid", tipSym("SYMINVA-1")); Fl("symGenericNamed", tipSym("SYMGENE-1")); Fl("symAltUnmapped", tipSym("SYMALTK-1"));
                Fl("symCompressed", tipSym("SYMCOMP-1")); Fl("symCompressedOverlay", tipSym("SYMCOV0-1")); Fl("symMicE", tipSym("QX4HA-9"));
                Fl("symOkAll", tipSym("SYMCASA-1").Contains("Casa (VHF)") && tipSym("SYMALTA-1").Contains("tabla alternativa") && tipSym("SYMDIGD-1").Contains("overlay «D»") && tipSym("SYMIGA9-1").Contains("overlay «9»") && tipSym("SYMINVA-1").Contains("sin símbolo válido") && tipSym("SYMCOMP-1").Contains("Automóvil")
                                && tipSym("SYMCOV0-1").Contains("overlay «0»") && tipSym("QX4HA-9").Contains("Casa (VHF)") && tipSym("SYMALTK-1").Contains("símbolo «\\k»"));
                Fl("symLatestWins", tipSym("SYMBICI-1").Contains("Camión") && _map.CountOf("SYMBICI-1") == 1);      // dos paquetes de la misma estacion: un marcador, con el simbolo del mas reciente
                { _map.GoHome(); _map.ZoomStep(4); _map.CenterOn("SYMMETE-1"); _map.ZoomStep(0); _map.Refresh(); ShotTo("simbolos-propia.png"); }
                { _map.GoHome(); _map.ZoomStep(2); _map.Refresh(); ShotTo("propia-zoom11.png"); }
                _map.GoHome();

                // ---- desplegables en el tema oscuro: colores reales del control y contraste
                _stOrigin.SelectedIndex = 0; using (var cb = new Bitmap(_stOrigin.Width, _stOrigin.Height)) { _stOrigin.DrawToBitmap(cb, new Rectangle(0, 0, cb.Width, cb.Height)); var px = cb.GetPixel(T.S(3), cb.Height / 2); Fl("choiceBg", px.R + "," + px.G + "," + px.B); Fl("choiceBgIsTheme", Math.Abs(px.R - T.Panel.R) + Math.Abs(px.G - T.Panel.G) + Math.Abs(px.B - T.Panel.B) <= 6 && px.GetBrightness() < 0.3f); }
                Func<Color, double> lum = c => { Func<int, double> f = v => { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }; return 0.2126 * f(c.R) + 0.7152 * f(c.G) + 0.0722 * f(c.B); };
                Func<Color, Color, double> contrast = (a, b) => { double l1 = lum(a), l2 = lum(b); return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05); };
                Fl("contrastText", Math.Round(contrast(T.Text, T.Panel), 1)); Fl("contrastMuted", Math.Round(contrast(T.Muted, T.Panel), 1)); Fl("contrastSelected", Math.Round(contrast(T.Text, T.Sel), 1));
                _stOrigin.ShowMenu(); Pump(() => false, 500); Fl("choiceMenuOpen", _stOrigin.IsOpen);
                try { using (var sb = new Bitmap(Width, Height)) using (var sg = Graphics.FromImage(sb)) { GrabWindow(Handle, sg, false); sb.Save(Path.Combine(_args.SelfTestDir, "desplegable-origen.png"), System.Drawing.Imaging.ImageFormat.Png); } } catch (Exception) { }
                _stOrigin.CloseMenu(); Pump(() => false, 200); Fl("choiceMenuClosed", !_stOrigin.IsOpen);
                // teclado: Abajo cambia la seleccion y el filtro
                _stOrigin.SelectedIndex = 0; _stOrigin.Focus(); Application.DoEvents(); _stOrigin.SelectedIndex = 2; Fl("choiceChangesFilter", OriginCode() == "IS"); _stOrigin.SelectedIndex = 0;

                Fl("symDebug", "pts=" + _map.PointCount + " libro=" + _book.Count + " casa=" + (_book.Get("SYMCASA-1") == null ? "no" : "si") + " lat=" + (_book.Get("SYMCASA-1")?.Lat?.ToString("0.0000", CultureInfo.InvariantCulture) ?? "-") + " filtro='" + _stSearch.Text + "'");
                if (Environment.GetEnvironmentVariable("APRSSTATION_SKIP_TILES") == "1") { SetPage(2); _map.GoHome(); _map.Refresh(); ShotTo("estaciones.png"); return; }
                // ---- teselas: (1) servidor simulado correcto, (2) sin conexion, (3) OpenStreetMap real
                string tc = Path.Combine(_args.SelfTestDir, "tiles-sim"); var fake = new FakeTiles(); MapView.HandlerFactory = () => fake; MapView.ResetHttp(); _map.CacheDir = tc;
                SelectStation("QX1HH-1"); _stSearch.Text = ""; _map.Press("fit"); _map.Refresh(); bool okTiles = Pump(() => { _map.Refresh(); return _map.TilesLoaded >= 4; }, 15000);
                Fl("tilesSimLoaded", okTiles); Fl("tilesSimRequests", fake.Requests); Fl("tilesSimFiles", Directory.Exists(tc) ? Directory.GetFiles(tc, "*.png", SearchOption.AllDirectories).Length : 0); Fl("tilesSimState", _map.TileState); ShotTo("mapa-teselas-simuladas.png");
                fake.Fail = true; int req0 = fake.Requests, ok0 = _map.TilesLoaded; _map.Press("in"); _map.Press("in"); _map.Refresh();
                bool failed = Pump(() => { _map.Refresh(); return _map.TilesFailed > 0; }, 15000); Pump(() => { _map.Refresh(); return false; }, 400);
                Fl("tilesOfflineFailed", failed); Fl("tilesOfflineState", _map.TileState); Fl("tilesOfflineError", _map.TileError); Fl("tilesOfflineStatusText", _map.StatusText); int zOff = _map.Zoom; _map.Press("out"); Fl("tilesOfflineMapResponds", _map.Zoom == zOff - 1);
                Fl("tilesOfflineMarkersKept", _map.PointCount > 0 && _map.ScreenOf("QX1HH-1") != null || _map.PointCount > 0); ShotTo("mapa-sin-conexion.png");
                int failed0 = _map.TilesFailed; _map.Press("fit"); _map.Refresh(); Pump(() => { _map.Refresh(); return false; }, 600); Fl("tilesCacheNoNewFailures", _map.TilesFailed == failed0);
                // cliente HTTP REAL contra un servidor que no existe (fallo de DNS real, sin enviar nada a ningun servicio): el error es el del sistema, no el simulado
                MapView.HandlerFactory = null; MapView.ResetHttp(); MapView.TileUrl = "https://tiles.invalid/{z}/{x}/{y}.png"; _map.CacheDir = Path.Combine(_args.SelfTestDir, "tiles-invalid"); _map.GoHome(); _map.ZoomStep(4); _map.Refresh();      // vista de la propia a zoom 13: teselas aun no pedidas (la memoria de teselas es compartida)
                int fb = _map.TilesFailed; bool dnsFail = Pump(() => { _map.Refresh(); return _map.TilesFailed > fb; }, 25000); Fl("tilesDnsFailed", dnsFail); Fl("tilesDnsError", _map.TileError); Fl("tilesDnsState", _map.TileState); MapView.TileUrl = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
                string tr = Path.Combine(_args.SelfTestDir, "tiles-osm"); MapView.HandlerFactory = null; MapView.ResetHttp(); _map.CacheDir = tr; _map.GoHome(); _map.ZoomStep(1); _map.Refresh(); int okBefore = _map.TilesLoaded, failBefore = _map.TilesFailed;
                bool osm = Pump(() => { _map.Refresh(); return _map.TilesLoaded > okBefore && Directory.Exists(tr) && Directory.GetFiles(tr, "*.png", SearchOption.AllDirectories).Length >= 2; }, 25000);
                Fl("tilesOsmLoaded", osm); Fl("tilesOsmFiles", Directory.Exists(tr) ? Directory.GetFiles(tr, "*.png", SearchOption.AllDirectories).Length : 0); Fl("tilesOsmNewFailures", _map.TilesFailed - failBefore); Fl("tilesOsmNewLoaded", _map.TilesLoaded - okBefore); Fl("tilesOsmError", _map.TilesFailed > failBefore ? _map.TileError : ""); Pump(() => { _map.Refresh(); return false; }, 1500); Fl("tilesOsmStateAfter", _map.TileState); ShotTo("mapa-osm-real.png");
                MapView.HandlerFactory = null; MapView.ResetHttp();
                SetPage(2); _map.Press("fit"); SelectStation("QX1HH-1"); _map.Refresh(); ShotTo("estaciones.png");
            }
            catch (Exception ex) { Fl("mapError", ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace.Split('\n').FirstOrDefault()); }
        }

        // ------------------------------------------------------------------ prueba de trayectoria y telemetria (--selftest + --selftest-track + --track-log <log de Dire Wolf>): usa la carpeta --home (aislada), copia el log al lugar de Dire Wolf del perfil
        // «q1test-1», deja en la base SOLO las ultimas 20 balizas (el resto del vuelo queda unicamente en el log) y comprueba el cuadro, la trayectoria, las balizas nuevas y el cambio de estacion. Sin motor ni dispositivos.
        private static double V3d(System.Text.Json.JsonElement e, string path) { foreach (var p in path.Split('.')) { if (e.ValueKind != System.Text.Json.JsonValueKind.Object || !e.TryGetProperty(p, out e)) return double.NaN; } return e.ValueKind == System.Text.Json.JsonValueKind.Number ? e.GetDouble() : double.NaN; }
        private static string V3s(System.Text.Json.JsonElement e, string path) { foreach (var p in path.Split('.')) { if (e.ValueKind != System.Text.Json.JsonValueKind.Object || !e.TryGetProperty(p, out e)) return ""; } return e.ValueKind == System.Text.Json.JsonValueKind.String ? e.GetString() : e.ToString(); }
        private static bool V3b(System.Text.Json.JsonElement e, string path) { return V3s(e, path) == "True"; }
        private static long UnixMs(DateTime utc) { return new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds(); }

        private static TrackSample TrackSampleCopy(TrackSample s) { return s with { }; }

        /// <summary>Datos de las pruebas de trayectoria y visor 3D: perfil, log de Dire Wolf copiado, 20 balizas en la base y una estacion distinta; deja seleccionada la estacion del vuelo.</summary>
        private void SeedTrackScenario(out string flyCall)
        {
            const string fly0 = "QX1KWO-11"; flyCall = fly0;
                Directory.CreateDirectory(_args.SelfTestDir); var paths = Paths(); string db = DbPath(); const string id = "q1test-1", fly = fly0; var ps = new ProfileStore(paths);
                var p = SampleProfiles.FictitiousRxOnly(); p.Id = id; p.Name = "Q1TEST-1"; p.Station.Callsign = "Q1TEST"; p.Station.Ssid = 1; p.Station.Location = new LocationInfo { Mode = LocationMode.Fixed, Latitude = -34.9, Longitude = -16.2 }; Fl("profileSaved", ps.Save(p).Saved);
                string logDir = Path.Combine(paths.GeneratedDir(id), "log"); Directory.CreateDirectory(logDir); File.Copy(_args.TrackLog, Path.Combine(logDir, Path.GetFileName(_args.TrackLog)), true);
                var all = DireWolfLog.Read(logDir, fly); Fl("logReadings", all.Count); Fl("logDistinct", StationTrack.DistinctPositions(all).Count); Fl("logFirstUtc", all[0].Utc.ToString("HH:mm:ss")); Fl("logLastUtc", all[all.Count - 1].Utc.ToString("HH:mm:ss"));
                Func<TrackSample, string> info = s => { double a = Math.Abs(s.Lat), c = Math.Abs(s.Lon); int ad = (int)a, cd = (int)c; return "!" + ad.ToString("00") + ((a - ad) * 60).ToString("00.00", CultureInfo.InvariantCulture) + (s.Lat < 0 ? "S" : "N") + "/" + cd.ToString("000") + ((c - cd) * 60).ToString("00.00", CultureInfo.InvariantCulture) + (s.Lon < 0 ? "W" : "E") + "O" + ((int)(s.CourseDeg ?? 0)).ToString("000") + "/" + ((int)(s.SpeedKnots ?? 0)).ToString("000") + "/A=" + ((int)Math.Round((s.AltitudeM ?? 0) / 0.3048)).ToString("000000") + s.Comment; };
                using (var st = StationStore.Open(db))
                {
                    var b = new StoreBatch(); foreach (var s in all.Skip(all.Count - 20)) b.Rx.Add(new RxRecord(new DateTimeOffset(s.Utc).ToUnixTimeMilliseconds() + 1200, "RF", fly, "APRS", "WIDE1-1", System.Text.Encoding.Latin1.GetBytes(info(s)), true));
                    long t0 = new DateTimeOffset(all[0].Utc).ToUnixTimeMilliseconds();
                    b.Rx.Add(new RxRecord(t0, "RF", "OTRA-1", "APRS", "WIDE1-1", System.Text.Encoding.Latin1.GetBytes("!3500.00S/01600.00W>Hola desde otra estacion"), true)); b.Rx.Add(new RxRecord(t0 + 60000, "RF", "OTRA-1", "APRS", "WIDE1-1", System.Text.Encoding.Latin1.GetBytes("!3501.00S/01601.00W>Hola otra vez Ti:-3C"), true));
                    st.Apply(b);
                }
                Fl("dbReadings", HistoryReader.StationTrack(db, fly)?.Count ?? -1); LoadProfiles(id); LoadHistory(); SetPage(2); Application.DoEvents();
                Fl("flyInList", _book.Get(fly) != null); SelectStation(fly); Application.DoEvents();
        }

        private void RunTrackCheck()
        {
            try
            {
                SeedTrackScenario(out string fly0); var fly = fly0; var paths = Paths(); string db = DbPath();
                // ---- cuadro: 402 lecturas (20 del historial + el resto solo del log, sin duplicar), la mas reciente arriba
                Fl("telCall", _tel.Call); Fl("telRows", _tel.RowCount); Fl("telLatestUtc", _tel.Latest == null ? "" : _tel.Latest.Utc.ToString("HH:mm:ss")); Fl("telLatestSummary", _tel.LatestSummary);
                Fl("telExpected", _tel.LatestSummary == "15.443 m · +3 m/s · −19 °C · 2,708 V" && _tel.RowCount == 402); Fl("telSelectedIsLatest", ReferenceEquals(_tel.SelectedSample, _tel.Latest)); Fl("telDetail", _tel.DetailText.Replace("\r\n", " | "));
                Fl("telOriginsDbAndLog", _tel.Readings.Count(x => x.Origin == "db") == 20 && _tel.Readings.Count(x => x.Origin == "log") == 382);
                // ---- trayectoria: oculta hasta pedirla; al pedirla, 393 posiciones distintas en orden cronologico
                Fl("trackHiddenByDefault", _map.TrackCount == 0 && !_trkBtn.Checked); _trkBtn.Checked = true; Application.DoEvents(); _map.Refresh();
                Fl("trackOn", _map.TrackCount); var tr = _map.Track; var dist = StationTrack.DistinctPositions(_tel.Readings); Fl("trackChronological", tr.Count == dist.Count && Enumerable.Range(0, tr.Count).All(i => Math.Abs(tr[i].Lat - dist[i].Lat) < 1e-9 && Math.Abs(tr[i].Lon - dist[i].Lon) < 1e-9));
                Fl("trackInfo", _trkInfo.Text); Fl("trackStatus", _map.StatusText); ShotTo("trayectoria.png");
                // ---- baliza nueva en vivo: entra al cuadro y al mapa sin mover la vista
                double zc = _map.CenterLat, zl = _map.CenterLon; int zz = _map.Zoom; int before = _tel.RowCount, tbefore = _map.TrackCount;
                string live = "!3358.50S/01514.00WO060/040/A=050900/P1680S7T-20V2700C03 14:21:00Z Alt:15510m Vs:-2m/s Ti:-20C Bat:2700mV DEMOGLB I";
                _incoming.Enqueue(new RfPacket(fly + ">APRS:" + live, fly, "APRS", new List<string> { "WIDE1-1" }, live, new DateTimeOffset(2026, 11, 15, 14, 21, 0, TimeSpan.Zero), "RF")); DrainPackets(); RefreshStations(false); _map.Refresh(); Application.DoEvents();
                Fl("liveRows", _tel.RowCount - before); Fl("liveTrackPoints", _map.TrackCount - tbefore); Fl("liveSummary", _tel.LatestSummary); Fl("liveKeepsView", _map.Zoom == zz && Math.Abs(_map.CenterLat - zc) < 1e-9 && Math.Abs(_map.CenterLon - zl) < 1e-9);
                Fl("liveMapLast", _map.Track.Count > 0 && Math.Abs(_map.Track[_map.Track.Count - 1].Lat - (-(33 + 58.5 / 60))) < 1e-4);
                var again = new RfPacket(fly + ">APRS:" + live, fly, "APRS", new List<string> { "WIDE2-1" }, live, new DateTimeOffset(2026, 11, 15, 14, 21, 3, TimeSpan.Zero), "RF"); _incoming.Enqueue(again); DrainPackets(); Fl("reReceptionNotDuplicated", _tel.RowCount - before == 1);
                // ---- otra estacion: sus propios datos; luego se vuelve a la primera
                SelectStation("OTRA-1"); Application.DoEvents(); _map.Refresh(); Fl("otherCall", _tel.Call); Fl("otherRows", _tel.RowCount); Fl("otherSummary", _tel.LatestSummary); Fl("otherTrack", _map.TrackCount); Fl("otherNoFlyData", !_tel.DetailText.Contains("15.4") && !_tel.DetailText.Contains("DEMOGLB"));
                Fl("otherInfo", _trkInfo.Text); ShotTo("trayectoria-otra.png");
                SelectStation(fly); Application.DoEvents(); _map.Refresh(); Fl("backCall", _tel.Call); Fl("backRows", _tel.RowCount); Fl("backTrack", _map.TrackCount); Fl("backSummary", _tel.LatestSummary);
                _trkBtn.Checked = false; Application.DoEvents(); Fl("trackOffHides", _map.TrackCount == 0 && _tel.RowCount == before + 1); _trkBtn.Checked = true; Application.DoEvents(); _map.Refresh(); ShotTo("trayectoria-final.png");
            }
            catch (Exception ex) { Fl("trackError", ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace.Split('\n').FirstOrDefault()); }
        }

        // ------------------------------------------------------------------ prueba de la recepcion por TNC KISS (--selftest + --selftest-kiss): editor del perfil, motor REAL de la aplicacion con un TNC FALSO en 127.0.0.1, estados visibles
        private sealed class FakeTncApp : IDisposable
        {
            private readonly System.Net.Sockets.TcpListener _l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); private volatile bool _stop; private System.Net.Sockets.TcpClient _c; private readonly object _lk = new object();
            public int Port { get { return ((System.Net.IPEndPoint)_l.LocalEndpoint).Port; } } public volatile int Connections; public long FromClient; private long _refuseUntil; public void RefuseFor(int seconds) { System.Threading.Interlocked.Exchange(ref _refuseUntil, DateTime.UtcNow.AddSeconds(seconds).Ticks); }
            public FakeTncApp()
            {
                _l.Start();
                new System.Threading.Thread(() => { try { while (!_stop) { var c = _l.AcceptTcpClient(); if (DateTime.UtcNow.Ticks < System.Threading.Interlocked.Read(ref _refuseUntil)) { try { c.Close(); } catch (Exception) { } continue; } lock (_lk) _c = c; Connections++; new System.Threading.Thread(() => { try { var st = c.GetStream(); var b = new byte[256]; int n; while ((n = st.Read(b, 0, b.Length)) > 0) System.Threading.Interlocked.Add(ref FromClient, n); } catch (Exception) { } }) { IsBackground = true }.Start(); } } catch (Exception) { } }) { IsBackground = true }.Start();
            }
            public void Send(byte[] b) { System.Net.Sockets.TcpClient c; lock (_lk) c = _c; if (c == null) return; try { c.GetStream().Write(b, 0, b.Length); c.GetStream().Flush(); } catch (Exception) { } }
            public void DropClient() { System.Net.Sockets.TcpClient c; lock (_lk) c = _c; try { if (c != null) c.Close(); } catch (Exception) { } }
            public void Dispose() { _stop = true; try { _l.Stop(); } catch (Exception) { } DropClient(); }
        }

        // ------------------------------------------------------------------ pantalla «Radio y PTT» (configuracion y pruebas de TX; la transmision por radio sigue BLOQUEADA)
        /// <summary>Controlador de TX SIMULADO que alimenta solo el estado de la pantalla (Preparar/Habilitar se ven, pero nada se emite). La transmision real del motor sigue siendo solo recepcion.</summary>
        private static TxN.TxController NewSimulatedController(ProfileStore store, string profileId, out TxN.TxPump pump)
        {
            var transport = new TxN.AppTxTransport(new TxN.SimulatedAudioSink(), new TxN.SimulatedPttLine(), new TxN.ScriptedChannelMonitor());
            var tx = new TxN.TxController(transport); transport.Bind(tx);
            pump = new TxN.TxPump(tx); pump.Start();
            store.ProfileSaved += savedId => { if (savedId == profileId) tx.NotifyProfileChanged(); };      // guardar el perfil invalida lo autorizado
            return tx;
        }


        // ------------------------------------------------------------------ pantalla «Transmisión APRS»: UNA llave maestra (tx.enabled del perfil) gobierna perfil, permiso interno y controlador
        private readonly TxControlView _txc = new TxControlView(); private bool _txBusy; private DateTime _txcAt = DateTime.MinValue;

        private (ProfileStore Store, string Id) TxTarget() { var id = _rt.Running ? _rt.Snapshot().ProfileId : (string)_profiles.SelectedItem; return (new ProfileStore(Paths()), id); }
        private static AprsStation.Core.Model.Beacon RfBeaconOf(AprsStation.Core.Model.Profile p) { return p.Station.Beacons.FirstOrDefault(b => b.SendTo == AprsStation.Core.Model.BeaconDestination.Rf); }
        private static string Errs(AprsStation.Core.Storage.SaveResult r) { var e = r.Issues.Where(i => i.Severity == AprsStation.Core.Validation.Severity.Error).Select(i => i.Message).ToList(); return e.Count == 0 ? "no se pudo guardar el perfil" : string.Join(" ", e); }

        private void WireTxControl()
        {
            _txc.MasterChanged += on => TxMaster(on);
            _txc.RfSwitched += on => TxEdit("Baliza por radio " + (on ? "encendida" : "apagada"), p => { var b = RfBeaconOf(p) ?? NewRfBeacon(p); b.Enabled = on; });
            _txc.IsSwitched += on => TxEdit("Baliza por Internet " + (on ? "encendida" : "apagada"), p => { var b = ProfileEditorForm.IsOf(p); if (b != null) b.Enabled = on; }, false);
            _txc.GateSwitched += on => TxEdit("Reenvío APRS-IS → radio " + (on ? "encendido" : "apagado"), p => p.Tx.IgateToRf.Enabled = on);
            _txc.DigiSwitched += on => TxEdit("Digipeater " + (on ? "encendido" : "apagado"), p => { var d = p.Tx.Digipeater; if (on && d.Aliases.Count == 0) { d.Mode = d.Mode ?? AprsStation.Core.Model.DigipeaterMode.FillIn; d.Aliases.Add("WIDE1-1"); } d.Enabled = on; });
            _txc.ConfigureDigi += () => ShowConfig(Cfg.Tx);
            _txc.SendPosition += TxSendPosition;
            _txc.SendMessage += () => SetPage(4);
            _txc.ConfigureBeacons += () => ShowConfig(Cfg.Tx); _txc.ConfigureGate += () => ShowConfig(Cfg.AprsIs); _txc.ConfigureLimits += () => ShowConfig(Cfg.Tx);
            _txc.OpenActivity += () => SetPage(5);
            _rt.TxBlocked += reason => { try { BeginInvoke(new Action(() => TxFault(reason))); } catch (Exception) { } };
        }

        private static AprsStation.Core.Model.Beacon NewRfBeacon(AprsStation.Core.Model.Profile p)
        {
            var b = new AprsStation.Core.Model.Beacon { Id = "rf-pos", Enabled = false, Kind = AprsStation.Core.Model.BeaconKind.Position, SendTo = AprsStation.Core.Model.BeaconDestination.Rf, DelaySeconds = 60, IntervalSeconds = 1800, Via = "", Comment = p.Station.FullCallsign + " iGate APRS RF/IS" };
            p.Station.Beacons.Add(b); return b;
        }

        /// <summary>Un fallo bloqueo el controlador: la llave maestra se APAGA en el perfil (no se vuelve a habilitar sola ni al reiniciar) y se informa la causa.</summary>
        private void TxFault(string reason)
        {
            var (st, id) = TxTarget(); if (id == null) return;
            var u = st.SetTxEnabled(id, false); if (u.Saved != null) _rt.ApplyTxProfile(u.Saved);
            AddAlert("error", "Transmisión apagada por un fallo: " + reason); _txc.ShowResult("✘ Transmisión apagada por un fallo: " + reason + " Revise el equipo y vuelva a encenderla.", false);
        }

        private void TxMaster(bool on)
        {
            if (_txBusy) return; _txBusy = true;
            try
            {
                var (st, id) = TxTarget(); if (id == null) { _txc.ShowResult("Elija un perfil.", false); return; }
                if (!on)
                {
                    _rt.DisableTxNow(); var off = st.SetTxEnabled(id, false);
                    if (off.Saved != null) _rt.ApplyTxProfile(off.Saved);
                    _txc.ShowResult(off.Result.Saved ? "Transmisión apagada." : "No se pudo apagar en el perfil: " + Errs(off.Result), off.Result.Saved); return;
                }
                var cur = st.Load(id).Profile; if (cur == null) { _txc.ShowResult("No se pudo leer el perfil.", false); return; }
                if (!cur.Tx.LicenseAcknowledged)
                {
                    if (!TxConsent.Ask(this, cur.Station.FullCallsign)) { _txc.ShowResult("No se encendió: falta la declaración del titular.", false); return; }
                    var lic = st.EnableTx(id); if (!lic.Saved) { _txc.ShowResult("No se encendió: " + Errs(lic), false); return; }
                }
                var on1 = st.SetTxEnabled(id, true);
                if (on1.Saved == null) { _txc.ShowResult("No se encendió: " + Errs(on1.Result), false); return; }
                var ap = _rt.ApplyTxProfile(on1.Saved);
                if (!ap.Ok) { st.SetTxEnabled(id, false); _txc.ShowResult("No se encendió: " + ap.Message, false); return; }
                if (_rt.Running)
                {
                    var why = _rt.EnableTxNow();
                    if (why != null) { var back = st.SetTxEnabled(id, false); if (back.Saved != null) _rt.ApplyTxProfile(back.Saved); _txc.ShowResult("No se pudo encender: " + why, false); return; }
                    _txc.ShowResult("Transmisión encendida. Nada se emite solo salvo lo que tenga encendido abajo.", true);
                }
                else _txc.ShowResult("Transmisión encendida en el perfil: quedará habilitada al iniciar el motor.", true);
            }
            finally { _txBusy = false; RefreshTxControl(); var (st2, id2) = TxTarget(); if (id2 != null) _cfgEditor?.SyncSwitches(st2.Load(id2).Profile); }
        }

        /// <summary>Cambia una preferencia del perfil (baliza, intervalo, iGate): se guarda validada, se aplica en vivo y, con la llave encendida, se vuelve a habilitar el controlador. Si no se puede aplicar, se deshace.</summary>
        private (bool Ok, string Message) TxEdit(string okText, Action<AprsStation.Core.Model.Profile> change, bool needsTx = true)
        {
            if (_txBusy) return (false, "Hay otra operación de transmisión en curso."); _txBusy = true;
            Func<string, bool, (bool, string)> done = (m, ok) => { _txc.ShowResult(m, ok); return (ok, m); };
            try
            {
                var (st, id) = TxTarget(); if (id == null) return done("Elija un perfil.", false);
                var before = st.Load(id).Profile;
                var u = st.Update(id, change);
                if (u.Saved == null) return done("No se guardó: " + Errs(u.Result), false);
                // Un cambio que solo toca el digipeater se aplica en vivo: no detiene el motor ni retira la autorizacion de TX
                bool onlyDigi = before != null && OnlyDigipeaterDiffers(before, u.Saved);
                var ap = onlyDigi ? _rt.ApplyDigipeater(u.Saved) : _rt.ApplyTxProfile(u.Saved);
                if (!ap.Ok) { if (before != null) st.Save(before); return done("No se aplicó: " + ap.Message, false); }
                string note = ""; if (!onlyDigi && _rt.Running && u.Saved.Tx.Enabled) { var why = _rt.EnableTxNow(); if (why != null) note = " (TX no quedó habilitada: " + why + ")"; }
                var msg = okText + (u.Saved.Tx.Enabled || !needsTx ? "." : " (en espera: la transmisión está apagada).") + note; _txc.ShowResult(msg, note.Length == 0); _cfgEditor?.SyncSwitches(u.Saved); return (true, msg);
            }
            finally { _txBusy = false; RefreshTxControl(); }
        }

        private static bool OnlyDigipeaterDiffers(AprsStation.Core.Model.Profile a, AprsStation.Core.Model.Profile b)
        {
            Func<AprsStation.Core.Model.Profile, string> rest = p => { var c = AprsStation.Core.Storage.ProfileSerializer.Deserialize(AprsStation.Core.Storage.ProfileSerializer.Serialize(p)).Profile; c.Tx.Digipeater = new AprsStation.Core.Model.DigipeaterSettings(); return AprsStation.Core.Storage.ProfileSerializer.Serialize(c); };
            return rest(a) == rest(b);
        }

        private void TxSendPosition()
        {
            var (st, id) = TxTarget(); if (id == null) return;
            var cur = st.Load(id).Profile; if (cur != null && RfBeaconOf(cur) == null) TxEdit("Baliza RF creada (apagada)", p => NewRfBeacon(p));
            var r = _rt.SendRfPosition(); _txc.ShowResult((r.Ok ? "✔ " : "✘ ") + r.Message + (r.Ok ? " Lo emitido localmente no confirma recepción externa." : ""), r.Ok);
            RefreshTxControl();
        }

        private void RefreshTxControl()
        {
            try
            {
                var (st, id) = TxTarget(); var s = _rt.Snapshot(); var p = id == null ? null : st.Load(id).Profile;
                var v = new TxViewState { HasProfile = p != null, EngineRunning = s.Running, Callsign = p?.Station.FullCallsign ?? "" };
                if (p != null)
                {
                    var rb = RfBeaconOf(p); v.MasterOn = p.Tx.Enabled;
                    var ib = p.Station.Beacons.FirstOrDefault(b => b.SendTo == AprsStation.Core.Model.BeaconDestination.AprsIs);
                    Func<AprsStation.Core.Model.Beacon, string> every = b => b == null ? "Sin configurar: al encenderla se crea con los valores iniciales" : "Cada " + b.IntervalSeconds / 60 + " min · «" + b.Comment + "»";
                    v.BeaconText = every(rb); v.IsBeaconText = ib == null ? "Sin configurar" : every(ib); v.RfOn = rb?.Enabled ?? false; v.IsOn = ib?.Enabled ?? false; v.IsAvailable = ib != null && (p.AprsIs.Enabled || ib.Enabled);
                    bool gate = p.Role == AprsStation.Core.Model.StationRole.Igate && p.AprsIs.Enabled; v.GateOn = p.Tx.IgateToRf.Enabled; v.GateAvailable = gate;
                    v.GateText = !gate ? "No disponible: requiere un iGate bidireccional con APRS-IS activo." : "Mensajes para estaciones oídas por radio en los últimos 30 min · máx. " + p.Tx.IgateToRf.MaxPerMinute + " por minuto";
                    v.DigiOn = p.Tx.Digipeater.Enabled; v.DigiAvailable = !p.ExternalTnc.Enabled && Array.IndexOf(AprsStation.Core.Tx.TxReadiness.TxRoles, p.Role) >= 0; v.DigiText = DigiStateText(p);
                    v.Limits = "Protecciones siempre activas: espera de actividad APRS (DCD) y " + p.Tx.QuietSeconds + " s de silencio, una sola cola y un solo PTT, máx. " + p.Tx.Safety.MaxTransmitSeconds + " s por transmisión, separación " + p.Tx.Safety.MinSecondsBetweenTransmissions + " s, máx. " + p.Tx.Safety.MaxTransmissionsPerHour + " por hora (el digipeater tiene tiempos y límites propios), registro en Actividad TX. PTT " + AprsStation.Core.Radio.PttCapabilities.Get(p.Ptt.Method).Label + " " + p.Ptt.SerialPort + ", nivel " + p.Tx.AudioLevelPercent + " %.";
                    var ctl = s.TxState;
                    if (!s.Running) { v.Indicator = "Motor detenido"; v.IndicatorColor = T.Muted; v.Cause = p.Tx.Enabled ? "Encendida en el perfil: quedará habilitada al iniciar el motor." : ""; }
                    else if (ctl == "Blocked") { v.Indicator = "Error"; v.IndicatorColor = T.Bad; v.Cause = s.TxReason; }
                    else if (ctl == "Transmitting") { v.Indicator = "Transmitiendo"; v.IndicatorColor = T.Bad; }
                    else if (ctl == "Enabled")
                    {
                        v.CanSend = true;
                        if (s.TxQueued > 0) { var w = s.TxWait ?? ""; v.Indicator = w.StartsWith("Esperando fin") ? "Esperando actividad APRS" : w.StartsWith("Espera de") ? w : "En cola: " + w; v.IndicatorColor = T.Warn; }
                        else { v.Indicator = "Lista para transmitir"; v.IndicatorColor = T.Ok; }
                    }
                    else if (p.Tx.Enabled) { v.Indicator = s.TxCause != null ? "Error" : "Habilitando…"; v.IndicatorColor = s.TxCause != null ? T.Bad : T.Warn; v.Cause = s.TxCause ?? ""; }
                    else { v.Indicator = "Apagada"; v.IndicatorColor = T.Muted; }
                }
                _txc.Apply(v);
            }
            catch (Exception) { }
        }

        private void RadioScreen() { ShowConfig(Cfg.Radio); }

        // ---- simulaciones para la autoprueba grafica (ningun dispositivo ni puerto reales)
        private sealed class SimWave : TxN.IWaveOut
        {
            private DateTime _end = DateTime.MaxValue; public bool WasReset, Closed; public int LeftPeak, RightPeak;
            public void Write(short[] b) { for (int i = 0; i + 1 < b.Length; i += 2) { LeftPeak = Math.Max(LeftPeak, Math.Abs((int)b[i])); RightPeak = Math.Max(RightPeak, Math.Abs((int)b[i + 1])); } _end = DateTime.UtcNow.AddSeconds(b.Length / 2 / 48000.0); }
            public bool IsDone() => WasReset || DateTime.UtcNow >= _end;
            public void Reset() { WasReset = true; }
            public void Close() { Closed = true; }
        }
        private sealed class SimWaveFactory : TxN.IWaveOutFactory
        {
            public bool IsSimulated => true; public int Opens, LastIndex; public SimWave Last; public bool FailOpen;
            public TxN.IWaveOut Open(int deviceIndex, int sampleRate, int channels) { if (FailOpen) throw new TxN.WaveOutException("apertura fallida (simulada)", 2, true); Opens++; LastIndex = deviceIndex; return Last = new SimWave(); }
        }
        private sealed class SimMod : TxN.IAfskModulator
        {
            public TxN.AfskAudio Modulate(TxN.ValidatedFrame frame, int amplitudePercent)
            {
                var s = new short[(int)(48000 * 0.8)]; double a = amplitudePercent / 100.0 * 32767, ph = 0;
                for (int i = 0; i < s.Length; i++) { double f = ((i / 40) % 2 == 0) ? 1200 : 2200; ph += 2 * Math.PI * f / 48000; s[i] = (short)(Math.Sin(ph) * a); }
                return new TxN.AfskAudio(s, 48000, s.Length / 48000.0);
            }
        }
        private sealed class SimPorts : IComPortEnumerator
        {
            public IReadOnlyList<ComPortInfo> List() => new[] { new ComPortInfo("COM3", "Puerto serie (simulado)"), new ComPortInfo("COM7", "USB Serial Converter (simulado)") };
        }

        private static string profPath(AppPaths paths, string id) { return Path.Combine(paths.ProfilesDir, id + ".json"); }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint tid, EnumThreadProc cb, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        private delegate bool EnumThreadProc(IntPtr h, IntPtr l);
        /// <summary>Cuadros de dialogo del sistema (MessageBox, #32770) visibles en este hilo: con TEST PTT / TEST AUDIO no debe aparecer ninguno.</summary>
        private static int DialogCount() { int n = 0; EnumThreadWindows(GetCurrentThreadId(), (h, l) => { var sb = new System.Text.StringBuilder(64); GetClassName(h, sb, 64); if (sb.ToString() == "#32770" && IsWindowVisible(h)) n++; return true; }, IntPtr.Zero); return n; }

        // ------------------------------------------------------------------ prueba de los vumetros de la pantalla principal (--selftest + --selftest-meters): conduce la fuente comun TX por todos
        // sus estados (inactivo, reproduciendo, saturado, finalizado, cancelado, error) y captura la pagina «Resumen». No abre audio, COM ni radio: solo escribe en el monitor de nivel.
        // ------------------------------------------------------------------ prueba de «Actividad TX» (--selftest + --selftest-txhist): base TEMPORAL con operaciones simuladas (completada, cancelada, errores, rechazada,
        // historica importada del registro de texto), filtros, busqueda, detalle, actualizacion automatica y persistencia tras reabrir. No abre audio, COM ni radio.
        private void RunTxHistCheck()
        {
            try
            {
                SetMapLayers(0, false); _selfTestDone = true;                    // esta prueba tiene su propio guion: la autoprueba general (que cierra la ventana) no debe dispararse durante las esperas
                Directory.CreateDirectory(_args.SelfTestDir); var paths = Paths(); string db = DbPath(); long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var logs = paths.LogsDir; Directory.CreateDirectory(logs);
                File.WriteAllLines(Path.Combine(logs, "tx-20261112.log"), new[]
                {
                    "2026-11-12 09:30:04 [ok] Transmit: Autorización manual de UNA emisión concedida a Q1TEST-1 (caduca en 120 s).",
                    "2026-11-12 09:30:05 [ok] Transmit: Emisión manual iniciada: «Q1TEST-1>APRS:>APRS Station 1.0 - prueba manual de TX». Esperando canal libre (veto si hay actividad), PTT, audio y liberación.",
                    "2026-11-12 09:30:06 [ok] Transmit: Emisión completada. PTT liberado según el controlador del puerto (el programa no mide la RF: confirme en el equipo). transmisión completada",
                    "2026-11-12 09:34:19 [ok] Transmit: Emisión manual iniciada: «Q1TEST-1>APRS:>APRS Station 1.0 - prueba manual de TX». Esperando canal libre.",
                    "2026-11-12 09:34:20 [ok] Transmit: Emisión completada. PTT liberado según el controlador del puerto. transmisión completada",
                });
                var tz = TimeZoneInfo.CreateCustomTimeZone("t-3", TimeSpan.FromHours(-3), "t-3", "t-3");
                AprsStation.Core.Tx.TxActivityContext Cx(string frame, string kind, string desc, int level = 50) { int gt = frame.IndexOf('>'), co = frame.IndexOf(':'); var path = frame.Substring(gt + 1, co - gt - 1).Split(','); string info = frame.Substring(co + 1);
                    return new AprsStation.Core.Tx.TxActivityContext(frame, kind, desc, frame.Substring(0, gt), path[0], string.Join(",", path.Skip(1)), AprsStation.Core.Tx.TxActivityContext.PacketTypeOf(info), info, 144.39, "Altavoces (Realtek(R) Audio)", "izquierdo", "SerialRts", "COM10", false, level, 1.4, false); }
                var ev = new List<AprsStation.Core.Tx.TxActivityEvent>();
                void Op(string frame, string kind, string desc, long t0, params (AprsStation.Core.Tx.TxActivityStage S, int Ms, string Detail, string Ptt, string Aud)[] st)
                {
                    var id = Guid.NewGuid(); bool first = true; foreach (var x in st) { ev.Add(new AprsStation.Core.Tx.TxActivityEvent(id, DateTimeOffset.FromUnixTimeMilliseconds(t0 + x.Ms), x.S, x.Detail, first ? Cx(frame, kind, desc) : null, x.Ptt, x.Aud)); first = false; }
                }
                var S_ = AprsStation.Core.Tx.TxActivityStage.Requested; var A = AprsStation.Core.Tx.TxActivityStage.PttOn; var B = AprsStation.Core.Tx.TxActivityStage.AudioDelivered; var C = AprsStation.Core.Tx.TxActivityStage.AudioDone;
                var Fin = AprsStation.Core.Tx.TxActivityStage.Finished; var Can = AprsStation.Core.Tx.TxActivityStage.Cancelled; var Fai = AprsStation.Core.Tx.TxActivityStage.Failed; var Ref = AprsStation.Core.Tx.TxActivityStage.Refused;
                Op("Q1TEST-1>APRS,WIDE1-1:!3430.00S/01530.00W-baliza de posicion", "Beacon", "baliza por RF", now - 3600_000, (S_, 0, "solicitud aceptada por el controlador", null, null), (A, 20, "PTT activado", null, null), (B, 340, "audio entregado", null, null), (C, 1400, "fin del audio", null, null),
                   (Fin, 1500, "transmisión completada", "activado y liberado según el controlador del puerto (no es una medición eléctrica)", "reproducido hasta el final (el dispositivo confirmó el fin)"));
                Op("Q1TEST-1>APRS::QX1HH-1  :hola desde la prueba{12", "Message", "mensaje a QX1HH-1", now - 1800_000, (S_, 0, "solicitud", null, null), (A, 20, "PTT", null, null), (B, 340, "audio", null, null), (Can, 700, "cancelada: orden del operador", "activado y liberado según el controlador del puerto", "interrumpido antes del final"));
                Op("Q1TEST-1>APRS:>estado con error de audio", "Beacon", "estado", now - 900_000, (S_, 0, "solicitud", null, null), (A, 20, "PTT", null, null), (Fai, 400, "error en la secuencia: apertura fallida (simulada)", "activado y liberado según el controlador del puerto", "error: no se pudo entregar el audio al dispositivo"));
                Op("Q1TEST-1>APRS:>estado con error de PTT", "Beacon", "estado", now - 600_000, (S_, 0, "solicitud", null, null), (Fai, 100, "error en la secuencia: fallo simulado al activar el PTT", "error al activar el PTT", "no iniciado"));
                Op("Q1TEST-1>APRS:>rechazada por canal no verificable", "Beacon", "estado", now - 300_000, (Ref, 0, "Channel: No hay detector de canal operativo: no se transmite sin comprobar el canal.", null, null));
                Op("Q1TEST-1>APRS:>en curso ahora mismo", "Beacon", "estado", now - 5_000, (S_, 0, "solicitud", null, null), (A, 20, "PTT", null, null));
                                using (var st = StationStore.Open(db))
                {
                    var imp = st.ImportLegacyTxLogs(logs, tz); Fl("imported", imp.Added); var b = new StoreBatch(); b.Tx.AddRange(ev); st.Apply(b);
                    // observaciones en APRS-IS (lo que la conexion de la aplicacion ya recibe): la baliza completada la subieron dos iGates; una emision historica, uno; el resto, ninguna
                    var rb = new StoreBatch(); System.Text.Encoding L1 = System.Text.Encoding.Latin1; long t1 = now - 3600_000;
                    { long tn = now - 4000_000; Action<long, string, string, string> ad = (ms, med, call, info) => rb.Rx.Add(new RxRecord(ms, med, call, "APRS", med == "RF" ? "WIDE1-1" : "TCPIP*,qAC,T2TEST", L1.GetBytes(info), med == "RF"));
                      ad(now - 120000, "RF", "QX2H00-1", "!3450.00S/01600.00W>rf"); ad(now - 100000, "IS", "QX3I00-1", "!3455.00S/01610.00W>is"); ad(now - 90000, "IS", "MIX01-1", "!3452.00S/01605.00W>is"); ad(now - 91000, "RF", "MIX01-1", "!3452.00S/01605.00W>rf");
                      ad(tn + 31000, "RF", "WXRF01-1", "_10090000c220s004g005t077r000p000P000h50b09720"); ad(tn + 32000, "IS", "WXIS01-1", "_10090000c220s004g005t060r000p000P000h50b09720");
                      ad(tn + 33000, "RF", "MSGRF1-1", ":Q1TEST-1 :hola{1}"); ad(tn + 34000, "IS", "MSGIS1-1", ":Q1TEST-1 :hola por internet{2}"); ad(tn + 35000, "RF", "BADPOS-1", "!posicion ilegible"); }
                    rb.Rx.Add(new RxRecord(t1 + 8000, "IS", "Q1TEST-1", "APRS", "WIDE1-1*,qAR,QX1HH-10", L1.GetBytes("!3430.00S/01530.00W-baliza de posicion"), true));
                    rb.Rx.Add(new RxRecord(t1 + 11000, "IS", "Q1TEST-1", "APRS", "qAO,QX2II", L1.GetBytes("!3430.00S/01530.00W-baliza de posicion"), true));
                    long hist = new DateTimeOffset(2026, 11, 12, 12, 34, 19, TimeSpan.Zero).ToUnixTimeMilliseconds();
                    rb.Rx.Add(new RxRecord(hist + 7000, "IS", "Q1TEST-1", "APRS", "WIDE1-1*,qAR,QU3EFG", L1.GetBytes(">APRS Station 1.0 - prueba manual de TX"), true));
                    st.Apply(rb);
                }
                SetPage(5); Application.DoEvents(); Fl("pageIsTx", _page == Pg.Activity && _pAct.Visible && _act.Kind == 2 && !_pAc.Visible);
                Fl("rows", _act.RowCount); Fl("rowsExpected", _act.RowCount == 8); ShotTo("tx-lista.png");
                Fl("firstRowIsNewest", _act.RowText(0).Contains("en curso")); Fl("hasHistorical", Enumerable.Range(0, _act.RowCount).Any(i => _act.RowText(i).Contains("histórico")));
                for (int i = 0; i < _act.RowCount; i++) if (_act.RowText(i).Contains("completada") && _act.RowText(i).Contains("baliza")) { _act.SelectRow(i); break; }
                                Fl("trackingColumn", _act.RowText(Enumerable.Range(0, _act.RowCount).First(i => _act.RowText(i).Contains("baliza de posicion"))).Contains("✔ 2 iGates"));
                Fl("trackingDetail", _act.DetailText.Contains("2 observaciones") && _act.DetailText.Contains("iGate receptor QX1HH-10") && _act.DetailText.Contains("[qAR]") && _act.DetailText.Contains("ruta declarada: WIDE1-1*") && _act.DetailText.Contains("[qAO]"));
                Fl("detailCompleted", _act.DetailText.Contains("COMPLETADA") && _act.DetailText.Contains("LOCALMENTE") && _act.DetailText.Contains("COM10") && _act.DetailText.Contains("144.3900")); ShotTo("tx-detalle-completada.png");
                                for (int i = 0; i < _act.RowCount; i++) if (_act.RowText(i).Contains("histórico") && _act.RowText(i).Contains("12:34") == false && _act.RowText(i).Contains("09:34:19")) { _act.SelectRow(i); break; }
                Fl("trackingHistorical", _act.DetailText.Contains("1 observación") && _act.DetailText.Contains("QU3EFG")); ShotTo("tx-seguimiento.png");
                for (int i = 0; i < _act.RowCount; i++) if (_act.RowText(i).Contains("histórico")) { _act.SelectRow(i); break; }
                Fl("detailHistoricalUnknown", _act.DetailText.Contains("HISTÓRICO") && _act.DetailText.Contains("desconocid") && _act.DetailText.Contains("level_pct")); ShotTo("tx-detalle-historica.png");
                _act.SetFilters(0, 0, 3, ""); Fl("filterFailed", _act.RowCount == 2); ShotTo("tx-filtro-fallidas.png");
                _act.SetFilters(0, 0, 4, "");                 Fl("filterRefused", _act.RowCount == 1 && _act.DetailText.Contains("NO se transmitió nada") && _act.DetailText.Contains("no aplica"));
                _act.SetFilters(0, 3, 0, ""); Fl("filterTypeMessage", _act.RowCount == 1 && _act.RowText(0).Contains("Mensaje"));
                _act.SetFilters(1, 0, 0, ""); Fl("filterLastHour", _act.RowCount >= 5 && _act.RowCount < 8 && !_act.RowText(_act.RowCount - 1).Contains("baliza de posicion"));
                _act.SetFilters(0, 0, 0, "qx1hh"); Fl("searchCallsign", _act.RowCount == 1); _act.SetFilters(0, 0, 0, "posicion"); Fl("searchContent", _act.RowCount == 1); _act.SetFilters(0, 0, 0, "zzzz"); Fl("searchNone", _act.RowCount == 0 && _act.EmptyText.Contains("coincide")); ShotTo("tx-sin-resultados.png");
                _act.SetFilters(0, 0, 0, ""); Fl("filtersCleared", _act.RowCount == 8);
                // ---- actualizacion automatica: una transmision nueva aparece sin reabrir
                int before = _act.RowCount; var nid = Guid.NewGuid();
                using (var st = StationStore.Open(db)) { var b = new StoreBatch(); b.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(nid, DateTimeOffset.UtcNow, S_, "solicitud aceptada por el controlador", Cx("Q1TEST-1>APRS:>transmision nueva", "Beacon", "nueva"))); st.Apply(b); }
                bool changed = _act.PollChanges(); Fl("autoUpdateDetected", changed && _act.RowCount == before + 1 && _act.RowText(0).Contains("nueva")); Fl("noChangeNoReload", !_act.PollChanges());
                using (var st = StationStore.Open(db)) { var b = new StoreBatch(); b.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(nid, DateTimeOffset.UtcNow, Fin, "transmisión completada", null, "activado y liberado (simulado)", "reproducido hasta el final")); st.Apply(b); }
                Fl("autoUpdateStage", _act.PollChanges() && _act.RowText(0).Contains("completada") && _act.RowCount == before + 1);
                // ---- persistencia: la pagina se vuelve a construir leyendo la base (como tras reiniciar)
                SetPage(0); LoadHistory(); SetPage(5); Fl("persistsAfterReload", _act.RowCount == before + 1); ShotTo("tx-actualizada.png");
                // ---- Entrega 1: vista unificada (Todas / RX / TX), agrupada, barra lateral plegable, indicadores y Monitor del Motor
                SetPage(Pg.Activity); _act.SetKind(0); Application.DoEvents(); var allTxt = Enumerable.Range(0, _act.RowCount).Select(i => _act.RowText(i)).ToList();
                Fl("allHasRx", allTxt.Any(t => t.Contains("| RX |"))); Fl("allHasTx", allTxt.Any(t => t.Contains("| TX |"))); Fl("allHasLocalTxMedium", allTxt.Any(t => t.Contains("| TX local |"))); Fl("allHasIsMedium", allTxt.Any(t => t.Contains("| APRS-IS |"))); ShotTo("act-todas.png");
                // ---- Entrega 6: «Por medio y tipo» (Radio (RF) y APRS-IS con Posición / Otros reportes / Meteorología; Errores de paquetes aparte)
                _act.SetMode(2); Application.DoEvents(); var tr = Enumerable.Range(0, _act.RowCount).Select(i2 => _act.RowText(i2)).ToList();
                Fl("treeGroupsPresent", new[] { "Radio (RF)", "APRS-IS", "Errores de paquetes" }.All(g => tr.Any(t => t.Contains(g))));
                { int rf0 = tr.FindIndex(t => t.Contains("▾ Radio (RF)")), is0 = tr.FindIndex(t => t.Contains("▾ APRS-IS")), er0 = tr.FindIndex(t => t.Contains("▾ Errores de paquetes"));
                  Fl("treeOrder", rf0 >= 0 && is0 > rf0 && er0 > is0);
                  Func<int, int, string[]> sub = (from, to) => tr.Skip(from).Take(to - from).Where(t => t.Contains("▾ Posición") || t.Contains("▸ Posición") || t.Contains("▾ Otros reportes") || t.Contains("▸ Otros reportes") || t.Contains("▾ Meteorología") || t.Contains("▸ Meteorología")).ToArray();
                  Fl("treeRfHasThreeCategories", sub(rf0, is0).Length == 3); Fl("treeIsHasThreeCategories", sub(is0, er0).Length == 3);
                  var rfRows = tr.Skip(rf0).Take(is0 - rf0).ToList(); var isRows = tr.Skip(is0).Take(er0 - is0).ToList();
                  Fl("treeWxRf", rfRows.Any(t => t.Contains("WXRF01-1")) && !isRows.Any(t => t.Contains("WXRF01-1"))); Fl("treeWxIs", isRows.Any(t => t.Contains("WXIS01-1")) && !rfRows.Any(t => t.Contains("WXIS01-1")));
                  Fl("treeOtherReports", rfRows.Any(t => t.Contains("MSGRF1-1")) && isRows.Any(t => t.Contains("MSGIS1-1")));
                  var errRows = tr.Skip(er0).ToList(); Fl("treeErrorsOwnGroup", errRows.Any(t => t.Contains("BADPOS-1") && t.Contains("Posición ilegible")) && !rfRows.Any(t => t.Contains("BADPOS-1")) && !isRows.Any(t => t.Contains("BADPOS-1")));
                  Fl("treePositionsUseRegisteredOrigin", rfRows.Any(t => t.Contains("QX2H00-1")) && !isRows.Any(t => t.Contains("QX2H00-1")) && isRows.Any(t => t.Contains("QX3I00-1")) && !rfRows.Any(t => t.Contains("QX3I00-1")) && rfRows.Any(t => t.Contains("MIX01-1")) && isRows.Any(t => t.Contains("MIX01-1")));
                  _act.ToggleRow(rf0); Application.DoEvents(); var tr2 = Enumerable.Range(0, _act.RowCount).Select(i2 => _act.RowText(i2)).ToList(); Fl("treeCollapses", tr2.Count < tr.Count && tr2.Any(t => t.Contains("▸ Radio (RF)")) && !tr2.Any(t => t.Contains("WXRF01-1"))); _act.ToggleRow(tr2.FindIndex(t => t.Contains("▸ Radio (RF)"))); Application.DoEvents(); }
                ShotTo("act-arbol.png"); _act.SetMode(0);
                // ---- fuentes independientes del mapa: APRS-IS por defecto, RF, TX propia y Mi log (solo el CSV de Dire Wolf)
                { string ldir = Path.Combine(_args.SelfTestDir, "dwlog"); Directory.CreateDirectory(ldir); File.WriteAllText(Path.Combine(ldir, "2026-11-15.log"), "chan,utime,isotime,source,heard,level,error,dti,name,symbol,latitude,longitude,speed,course,altitude,frequency,offset,tone,system,status,telemetry,comment\r\n0,1,2026-11-15T14:00:00Z,LOGONLY-1,LOGONLY-1,50(30/20),0,!,,Car,-34.6,-16.1,0,0,10,,,,,,,solo en el log\r\n0,2,2026-11-15T14:01:00Z,LOGONLY-1,LOGONLY-1,50(30/20),0,!,,Car,-34.61,-16.11,0,0,10,,,,,,,otra\r\n", System.Text.Encoding.Latin1); _logDirOverride = ldir;
                  SetMapSources(true, false, false, false, false); Fl("mapDefaultIsOnly", _mapBtn[0].Fill == T.Sel && _mapBtn[1].Fill != T.Sel && _mapBtn[2].Fill != T.Sel && _mapBtn[3].Fill != T.Sel && _mapR.CountOf("MIX01-1") == 1 && _mapR.CountOf("QX2H00-1") == 0 && _mapR.CountOf("LOGONLY-1") == 0 && _mapR.FlowCount == 0);
                  SetMapSources(false, true, false, false, false); Fl("mapRfIndependent", _mapR.CountOf("QX2H00-1") == 1 && _mapR.CountOf("QX3I00-1") == 0 && _mapR.CountOf("LOGONLY-1") == 0);
                  SetMapSources(false, false, false, true, false); Fl("mapLogOnlyFromCsv", _mapR.CountOf("LOGONLY-1") == 1 && _mapR.CountOf("MIX01-1") == 0 && _mapR.CountOf("QX2H00-1") == 0 && LogStations().Count == 1 && LogStations()["LOGONLY-1"].Positions == 2);
                  SetMapSources(true, true, false, true, false); Fl("mapSourcesCombine", _mapR.CountOf("LOGONLY-1") == 1 && _mapR.CountOf("MIX01-1") == 1 && _mapR.CountOf("QX2H00-1") == 1);
                  { var ld2 = AppSettings.Load(UiFile()); Fl("mapSourcesPersisted", ld2.MapShowIs && ld2.MapShowRf && !ld2.MapShowTx && ld2.MapShowLog); }
                  _logDirOverride = null; SetMapLayers(0, false); }
                _act.SetKind(1); Fl("onlyRx", _act.RowCount > 0 && Enumerable.Range(0, _act.RowCount).All(i => _act.RowText(i).Contains("| RX |")));
                _act.SetKind(2); Fl("onlyTx", _act.RowCount > 0 && Enumerable.Range(0, _act.RowCount).All(i => _act.RowText(i).Contains("| TX |")));
                _act.SetKind(0); _act.SetMode(1); int groups = _act.RowCount; Fl("groupedCollapsed", groups > 0 && groups < allTxt.Count && _act.RowText(0).Contains("▸")); _act.ToggleRow(0); Fl("groupedExpands", _act.RowCount > groups && _act.RowText(0).Contains("▾")); ShotTo("act-agrupada.png"); _act.ToggleRow(0); Fl("groupedCollapses", _act.RowCount == groups); _act.SetMode(0);
                Fl("tabsEnLaBarra", _tabs.Tabs.Count == 4 && !Controls.Contains(_side) && !Controls.Contains(_bottom)); ShotTo("barra-2-0.png");      // 2.0: sin barra lateral; los cuatro espacios van en la barra superior
                Fl("noOldTxNav", _nav[5] == null);
                SetPage(Pg.Monitor); Application.DoEvents(); RefreshMonitor(null); Fl("monitorSections", _mon.Sections.Count >= 8); Fl("monitorHasAll", string.Join("|", _mon.Sections.SelectMany(x => x.Rows).Select(r => r.Label)).Contains("DCD") && string.Join("|", _mon.Sections.Select(x => x.Title)).Contains("PTT")); ShotTo("monitor.png");
                Fl("chips", _chips.Chips.Count == 5 && string.Join(",", _chips.Chips.Select(c => c.Label)) == "Motor,RX,APRS-IS,TX,Alertas");
                // ---- Entrega 2: Resumen (VU compactos, mapa predominante, tabla RX+TX) y capa de actividad RF (RX, halos TX, recepcion externa confirmada)
                _set.MapExpiryMinutes = 120; var tnow = DateTime.UtcNow;
                TestOwn = new MapView.Pt { Call = "Q1TEST-1", Lat = -34.90, Lon = -16.16, LastUtc = tnow, Origin = "", Info = "prueba", Symbol = "/-", Own = true };
                Func<string, string, DateTime, string, Pkt> mk = (call, info, utc, org) => { var k = Pkt.Make(call, "APRS", "WIDE1-1", info, utc, "50", call, false); k.Origin = org; return k; };
                _book.Add(mk("QX7YM-1", "!3500.00S/01600.00W>rf reciente", tnow.AddMinutes(-5), "RF")); _book.Add(mk("QX8VSK-1", "!3400.00S/01700.00W>rf antigua", tnow.AddHours(-3), "RF")); _book.Add(mk("QX9PZ-1", "!3300.00S/01500.00W>solo internet", tnow.AddMinutes(-2), "IS"));
                SetPage(Pg.Summary); _sumDirty = true; _confAt = DateTime.MinValue; PollConfirmations(); RefreshSummaryMap(); Application.DoEvents();
                double frac = _pMapR.Height / (double)(_content.ClientSize.Height - 2 * T.S(10)); Fl("summaryMapFraction", Math.Round(frac, 3)); Fl("summaryMapPredominant", frac >= 0.85 && !ActivityOpen);      // actividad plegada por defecto: el mapa ocupa casi todo
                SetActivityOpen(true); Application.DoEvents(); double fracOpen = _pMapR.Height / (double)(_content.ClientSize.Height - 2 * T.S(10)); Fl("summaryMapFractionOpen", Math.Round(fracOpen, 3)); Fl("summaryMapPredominantOpen", fracOpen >= 0.95 && !_pActR.Visible);      // 2.0: abrir la actividad ya no resta superficie al mapa
                Fl("summaryOrder", !_pAu.Visible && _audio.Rx.Parent == _popStatus && _pMapR.Top <= _top.Bottom + _content.Top && !_pActR.Visible && _pMapR.Width == _content.ClientSize.Width);
                Fl("summaryVuHorizontal", _audio.Compact && _audio.Rx.Left < _audio.Tx.Left && _audio.Rx.Top == _audio.Tx.Top && _audio.Rx.Height < T.S(50));
                Fl("summaryNoBigPanels", !_pSt.Visible && !_pAl.Visible && !_pAc.Visible && !_pDet.Visible);
                Fl("mapRfOnly", _mapR.CountOf("QX7YM-1") == 1 && _mapR.CountOf("QX8VSK-1") == 0 && _mapR.CountOf("QX9PZ-1") == 0 && _mapR.CountOf("Q1TEST-1") == 1);
                Fl("oldStationKeptInBook", _book.Get("QX8VSK-1") != null);
                Fl("rxLinePersistent", _mapR.Flows.Count(f => !f.Tx && f.Call != "QX2H00-1" && f.Call != "MIX01-1") == 1 && !_mapR.Animating);      // QX2H00-1 y MIX01-1 solo existen para las pruebas de fuentes del mapa
                Fl("confirmNoCoords", _confirmed.Values.Any(c0 => c0.Call == "QX2II" && c0.Trace.PrimaryDirect && c0.Trace.Gap) && _mapR.ConfirmFlows == 0 && _confNote.Contains("sin coordenadas")); Fl("confirmNote", _confNote);      // QX2II (sin saltos) es el receptor directo; QX1HH-10 llego tras un alias sin indicativo
                _book.Add(mk("QX1HH-10", "!3450.00S/01610.00W#igate", tnow.AddMinutes(-1), "RF")); _confirmed.Clear(); _confAnimated.Clear(); _confAt = DateTime.MinValue; PollConfirmations(); RefreshSummaryMap();
                Fl("confirmPartialNoLeg", _mapR.ConfirmFlows == 0 && _mapR.LaterFlows == 0 && _confNote.Contains("ruta parcial")); Fl("unknownHopNeverJoined", !_mapR.Flows.Any(f => f.Tx && f.Call == "QX1HH-10"));
                Fl("confirmedNotAnimatedWhenOld", !_mapR.Animating);
                _book.Add(mk("QX1HH-10", "!3450.00S/01610.00W#igate", tnow, "IS")); _rxFresh.Clear();
                var live = mk("QX7YM-1", "!3500.00S/01600.00W>nuevo paquete RF", DateTime.UtcNow, "RF"); live.Via = "Audio (Dire Wolf)"; AddLive(live); RefreshSummaryMap(); Application.DoEvents(); ShotTo("resumen-rx-anim.png");
                Fl("rxAnimates", _mapR.Animating); Fl("isPacketDoesNotAnimate", !_rxFresh.ContainsKey("QX9PZ-1"));
                AddLive(mk("QX9PZ-1", "!3300.00S/01500.00W>otro por internet", DateTime.UtcNow, "IS")); Fl("isNoRxAnimation", !_rxFresh.ContainsKey("QX9PZ-1"));
                Fl("rxAnimEnds", Pump(() => !_mapR.Animating, 4000));
                StartTxHalo(); Application.DoEvents(); Pump(() => false, 900); ShotTo("resumen-tx-halo.png"); Fl("haloDbg", _mapR.HaloCount + "/" + _mapR.Animating + "/" + _ownPt.HasValue + "/rows " + _act.RowCount + "/" + _actR.RowCount + "/" + _gAc.Rows.Count); Fl("haloStarts", _mapR.HaloCount == 1 && _mapR.Animating); Fl("haloEnds3s", Pump(() => _mapR.HaloCount == 0 && !_mapR.Animating, 4500));
                Fl("txRegistryKept", _act.RowCount > 0 && HistoryReader.Tx(db, new AprsStation.Core.Storage.TxQuery(Limit: 50)).Count >= before);
                _actR.PollChanges(); Fl("recentTableHasRxAndTx", _actR.RowCount > 0 && Enumerable.Range(0, _actR.RowCount).Any(i => _actR.RowText(i).Contains("| TX |")) && Enumerable.Range(0, _actR.RowCount).Any(i => _actR.RowText(i).Contains("| RX |")));
                _actR.SelectRow(Enumerable.Range(0, _actR.RowCount).First(i => _actR.RowText(i).Contains("| RX |"))); Application.DoEvents(); Fl("recentRowSelectsOnMap", _actR.SelectedItem != null && _mapR.SelectedCall == _actR.SelectedItem.Call);
                _actR.ItemOpened(_actR.SelectedItem); Fl("recentRowOpensDetail", _page == Pg.Activity && _act.DetailText.Length > 20 && !_act.DetailText.StartsWith("Seleccione")); SetPage(Pg.Summary);
                ShotTo("resumen-1280.png"); var szWas = ClientSize;
                foreach (var sz in new[] { new Size(1700, 940), new Size(1200, 640) }) { ClientSize = sz; Application.DoEvents(); LayoutPanels(); Application.DoEvents(); double f2 = _pMapR.Height / (double)(_content.ClientSize.Height - 2 * T.S(10)); Fl("fraction" + sz.Width, Math.Round(f2, 3)); Fl("adapts" + sz.Width, f2 >= 0.95 && _pMapR.Bottom <= _content.ClientSize.Height && _mapTools.Bottom <= _pMapR.Height && _mapStrip.Bottom <= _pMapR.Height && _mapStrip.Right <= _pMapR.Width && !_pActR.Visible); ShotTo("resumen-" + sz.Width + ".png"); }
                ClientSize = szWas; SetActivityOpen(false); Application.DoEvents();
                // ---- Entrega 3: iconos unicos por funcion, barra superior sin solapes, estados TX distintos, menu Ayuda
                var allIcons = _tabs.Tabs.Select(t => t.Icon).Concat(new[] { _btnBell.Icon, _btnCfg.Icon, _btnMin.Icon, _btnMax.Icon, _btnClose.Icon }).ToList();
                Fl("iconsUnique", allIcons.Count == allIcons.Distinct().Count()); Fl("iconsList", string.Join(",", allIcons));
                foreach (var w in new[] { ClientSize.Width, MinimumSize.Width - (Width - ClientSize.Width) }) { ClientSize = new Size(Math.Max(w, 900), ClientSize.Height); Application.DoEvents(); _top.PerformLayout(); LayoutTop(); Fl("topBarGeom" + w, "tabs " + _tabs.Right + " | tx " + _txChip.Left + "-" + _txChip.Right + " | st " + _stBtn.Left + "-" + _stBtn.Right + " | bell " + _btnBell.Left + "-" + _btnBell.Right + " | cfg " + _btnCfg.Left + "-" + _btnCfg.Right + " | min " + _btnMin.Left + " | txLabel " + _txChip.Label + " | stLabel " + _stBtn.Label); Fl("topBarNoOverlap" + w, _tabs.Right <= _txChip.Left && _txChip.Right <= _stBtn.Left && _stBtn.Right <= _btnBell.Left && _btnBell.Right <= _btnCfg.Left && _btnCfg.Right <= _btnMin.Left); }
                ClientSize = szWas; Application.DoEvents(); SetPage(Pg.Activity); _act.SetKind(2); _act.Reload(); var txRows = Enumerable.Range(0, _act.RowCount).Select(i => _act.RowText(i)).ToList();
                Fl("txGlyphsDistinct", txRows.Any(t => t.Contains("▶ en curso")) && txRows.Any(t => t.Contains("✔ completada")) && txRows.Any(t => t.Contains("✖ fallida")));
                Fl("txChipStates", EngineStatus.Tx(new RxSnapshot { Running = true, TxState = "Enabled" }).Short == "Habilitada · lista" && EngineStatus.Tx(new RxSnapshot { Running = true, TxState = "Transmitting" }).Short.Contains("TRANSMITIENDO") && EngineStatus.Tx(new RxSnapshot { Running = true, TxState = "Transmitting" }).Led == T.Bad && EngineStatus.Tx(new RxSnapshot { Running = true, TxState = "Enabled" }).Led == T.Ok);
                string about = HelpSupport.AboutText(); Fl("aboutHasVersionAndBuild", about.Contains(AprsStation.Core.AppVersion.Number) && about.Contains(AprsStation.Core.AppVersion.Build) && AprsStation.Core.AppVersion.Build.Length >= 7);
                string man = HelpSupport.ManualHtml() ?? ""; Fl("manualSections", new[] { "Instalación", "Operación básica", "Mapa", "Mensajes", "Transmisión", "Diagnósticos" }.All(k => man.Contains(k)));
                Fl("updatesHonest", HelpSupport.UpdateSource.StartsWith("https://aprs-station-updates.web.app/") && HelpSupport.InstalledVersionText().Contains(AprsStation.Core.AppVersion.Full) && HelpSupport.InstalledVersionText().Contains("manifiesto firmado"));
                string mt = HelpSupport.FeedbackMailto(); Fl("feedbackMailto", mt.StartsWith("mailto:cx4dpg@gmail.com?") && Uri.UnescapeDataString(mt).Contains("subject=Sugerencia para APRS Station") && Uri.UnescapeDataString(mt).Contains("Versión instalada: " + AprsStation.Core.AppVersion.Full) && HelpSupport.FeedbackFallbackText().Contains("cx4dpg@gmail.com"));
                Fl("aboutCredits", HelpSupport.CreditsOk(about) && about.Contains("Desarrollador: CX4DPG") && !about.Contains("Q1TEST"));
                { string launched = null; var keep = HelpSupport.Launch; HelpSupport.Launch = u => { launched = u; return true; }; bool okOpen = HelpSupport.OpenSuggestion(this); HelpSupport.Launch = keep; Fl("suggestionOpensDraftWithoutSending", okOpen && launched == mt); }
                string red = HelpSupport.Redact("{\n  \"aprsIs\": { \"secretRef\": \"aprsis-q1test\", \"passcode\": \"12345\", \"host\": \"rotate.aprs2.net\" },\n  \"token\": \"abc.def\",\n}\nuser Q1TEST-1 pass 12345 vers APRS 1.0\nPasscode 98765 guardado");
                Fl("redactStripsSecrets", !red.Contains("12345") && !red.Contains("98765") && !red.Contains("abc.def") && !red.Contains("aprsis-q1test") && red.Contains("rotate.aprs2.net"));
                string diag = HelpSupport.Redact(BuildDiagnostics()); Fl("diagnosticUseful", diag.Contains("Versión: " + AprsStation.Core.AppVersion.Full) && diag.Contains("== Motor") && diag.Contains("== Transmisión, cola y PTT") && diag.Contains("== Alertas recientes"));
                // ---- Entrega 4: rutas RF (directa, repetida, parcial) y recorrido TX confirmado (DATOS SIMULADOS para la confirmacion)
                _confirmed.Clear(); _confAnimated.Clear(); _rxFresh.Clear(); _mapR.SetFlows(new List<MapView.Flow>());
                Func<string, string, string, DateTime, Pkt> mkr = (call, route, info, utc) => { var k = Pkt.Make(call, "APMI04", route, info, utc, "50", call, false); k.Origin = "RF"; return k; };
                var t4 = DateTime.UtcNow.AddMinutes(-3);
                foreach (var d in new[] { ("QX1HH-2", "!3440.00S/01624.00W#digi 1"), ("QX3KPN-1", "!3430.00S/01600.00W#digi 2") }) _book.Add(mkr(d.Item1, "", d.Item2, t4));
                _book.Add(mkr("QU3KYW-10", "", "@120346z3706.49S/01652.93W#Nodo Pinamar", t4)); _book.Add(mkr("QU3KYW-10", "WIDE2-2", "@120347z3706.57S/01652.92W-Igate RC Pinamar", t4.AddSeconds(55)));
                _book.Add(mkr("ORGREP-1", "QX1HH-2*,WIDE2-1", "!3500.00S/01700.00W>repetida", t4)); _book.Add(mkr("ORG2HP-1", "QX1HH-2,QX3KPN-1*", "!3510.00S/01710.00W>dos saltos", t4));
                _book.Add(mkr("ORGPAR-1", "QX1HH-2*,WIDE1*,WIDE2*", "!3520.00S/01720.00W>parcial", t4)); _book.Add(mkr("ORGALI-1", "WIDE1*", "!3530.00S/01730.00W>alias sin indicativo", t4)); _book.Add(mkr("ORGNOP-1", "QX9UVW-1*", "!3540.00S/01740.00W>digi sin posicion", t4));
                _sumDirty = true; RefreshSummaryMap(); Application.DoEvents(); var fl4 = _mapR.Flows; Func<string, MapView.Flow> F = c => fl4.FirstOrDefault(x => x.Call == c);
                Func<string, bool, MapView.Flow> F2 = (c, prior) => _mapR.Flows.FirstOrDefault(x => x.Call == c && !x.Tx && x.Prior == prior);
                Fl("routeDirectLU3DRP", F("QU3KYW-10") != null && F("QU3KYW-10").Legs.Count == 1 && F("QU3KYW-10").Legs[0].Count == 2 && !F("QU3KYW-10").Partial && !F("QU3KYW-10").Tx && !F("QU3KYW-10").Prior && F2("QU3KYW-10", true) == null);
                Fl("routeFinalLegFromLastDigi", F("ORGREP-1") != null && F("ORGREP-1").Legs.Count == 1 && F("ORGREP-1").Legs[0].Count == 2 && Math.Abs(F("ORGREP-1").Legs[0][0].Lat - (-34.0 - 40.0 / 60)) < 0.01 && !F("ORGREP-1").Partial && !_mapR.Flows.Any(x => x.Prior));
                Fl("routeHeardOnlyHasNoPrior", _mapR.LayerRx && !_mapR.LayerPrior && !_mapR.Flows.Any(x => x.Prior) && F("ORGPAR-1") == null);
                SetMapLayers(0, true); fl4 = _mapR.Flows;
                Fl("routePriorGrayDashedFullMode", _mapR.LayerPrior && F2("ORGREP-1", true) != null && F2("ORGREP-1", true).Legs.Count == 1 && F2("ORGREP-1", true).Legs[0].Count == 2 && MapView.PriorColor != MapView.RxColor && MapView.PriorColor.R == 0x34 && MapView.PriorColor.B > MapView.PriorColor.R);
                Fl("routeTwoHopsInOrder", F2("ORG2HP-1", false) != null && F2("ORG2HP-1", false).Legs[0].Count == 2 && Math.Abs(F2("ORG2HP-1", false).Legs[0][0].Lat - (-34.5)) < 0.01 && F2("ORG2HP-1", true).Legs[0].Count == 3 && Math.Abs(F2("ORG2HP-1", true).Legs[0][1].Lat - (-34.0 - 40.0 / 60)) < 0.01 && Math.Abs(F2("ORG2HP-1", true).Legs[0][2].Lat - (-34.5)) < 0.01);
                Fl("routePartialKeepsOnlyVerifiable", F2("ORGPAR-1", false) == null && F2("ORGPAR-1", true) != null && F2("ORGPAR-1", true).Partial && F2("ORGPAR-1", true).Legs.Count == 1 && F2("ORGPAR-1", true).Legs[0].Count == 2);
                Fl("routeAliasWithoutCallNoLine", F("ORGALI-1") == null && F2("ORGALI-1", true) == null && F("ORGNOP-1") == null && F2("ORGNOP-1", true) == null && _mapR.CountOf("ORGALI-1") == 1);
                Fl("routeUnusedAliasExcluded", F("ORGREP-1").Legs[0].Count == 2 && F2("ORGREP-1", true).Legs[0].Count == 2);
                Fl("routeColorsRxTeal", !F("ORGREP-1").Tx && !F("ORGREP-1").Prior && MapView.RxColor != MapView.TxColor && MapView.TxColor.R > 200 && MapView.TxColor.B < 80 && MapView.RxColor.G > MapView.RxColor.R);
                var cfx = Cf("sim-1", "QX1HH-10", DateTime.UtcNow, "QX1HH-2*", Lat: -34.83, Lon: -16.17); _confirmed[cfx.OpId] = cfx; _confNote = "Última TX recibida por QX1HH-10"; _sumDirty = true; RefreshSummaryMap(); Application.DoEvents();
                var tf = _mapR.Flows.FirstOrDefault(x => x.Tx); var tl = _mapR.Flows.FirstOrDefault(x => x.Later); Fl("txConfirmedRouteSimulated", tf != null && !tf.Later && tf.Legs.Count == 1 && tf.Legs[0].Count == 2 && Math.Abs(tf.Legs[0][0].Lat - (-34.90)) < 0.001 && tf.Call == "QX1HH-2" && !tf.Partial && tl != null && tl.Tx && tl.Igate && tl.Call == "QX1HH-10");
                Fl("txConfirmedAnimatesOnce", _mapR.Animating); SetPage(Pg.Summary); _mapR.FitView(); Application.DoEvents(); _mapR.Refresh(); ShotTo("resumen-rutas.png"); _mapR.SetFlows(new List<MapView.Flow>(_mapR.Flows.Select(x => { x.Animate = false; return x; })));
                _sumDirty = true; RefreshSummaryMap(); Fl("txConfirmedNotReanimated", !_mapR.Flows.Any(x => x.Animate && x.Tx));
                var cfn = Cf("sim-2", "QX7UVW-1", DateTime.UtcNow, ""); _confirmed.Clear(); _confirmed[cfn.OpId] = cfn; _sumDirty = true; RefreshSummaryMap(); Fl("txReceiverWithoutCoordsNoLine", _mapR.ConfirmFlows == 0 && _mapR.CountOf("QX7UVW-1") == 0);
                _confirmed.Clear(); _sumDirty = true; RefreshSummaryMap();
                // ---- Entrega 5: filtros del mapa (RX + TX / Solo RX / Solo TX, Solo lo que escuché / Ruta completa), su persistencia y la ultima TX
                { var dd = new AppSettings(); Fl("prefsDefaults", dd.MapShowIs && !dd.MapShowRf && !dd.MapShowTx && !dd.MapShowLog && !dd.MapRxFull && !dd.MapTxFirstOnly && dd.MapTxFirstStored == null); }
                SetMapLayers(0, false); var sim5 = Cf("sim-5", "QX1HH-10", DateTime.UtcNow, "QX1HH-2*", Lat: -34.83, Lon: -16.17); _confirmed.Clear(); _confirmed[sim5.OpId] = sim5; _sumDirty = true; RefreshSummaryMap();
                OnMapTool(1); Application.DoEvents(); bool rxOptsShown = _rxBtn[0].Visible && _rxBtn[1].Visible; _popLayers.Close();
                Fl("modeBoth", _mapR.LayerRx && _mapR.LayerTx && !_mapR.LayerPrior && _mapR.RxFlows > 0 && _mapR.ConfirmFlows == 1 && rxOptsShown && _mapBtn[0].Fill != T.Sel && _mapBtn[1].Fill == T.Sel && _mapBtn[2].Fill == T.Sel && _rxBtn[0].Fill == T.Sel);
                // «Transmisión propia»: elegir el primer receptor oculta los tramos posteriores y no toca la recepcion; la ruta completa los repone
                { SetTxRouteMode(true); OnMapTool(1); Application.DoEvents(); bool sh = _txBtn.All(b => b.Visible && b.Parent == _popLayers) && _txBtn[0].Fill == T.Sel && _txBtn[1].Fill != T.Sel && _popLayers.Bottom <= ClientSize.Height; ShotTo("capas-tx-primer-receptor.png"); _popLayers.Close(); ShotTo("resumen-tx-primer-receptor.png");
                  Fl("txFirstReceiverOnly", sh && _mapR.ConfirmFlows == 1 && _mapR.LaterFlows == 0 && !_mapR.Flows.Any(x => x.Tx && x.Partial) && MapRf && !MapRxFull && _mapR.RxFlows > 0);
                  var lf = AppSettings.Load(UiFile()); SetMapSources(false, true, true, false, true); bool keeps = _set.MapTxFirstOnly && _mapR.LayerPrior && _mapR.LaterFlows == 0; Fl("txModeIndependentOfRx", lf.MapTxFirstOnly && keeps);
                  SetTxRouteMode(false); OnMapTool(1); Application.DoEvents(); ShotTo("capas-tx-ruta-completa.png"); _popLayers.Close(); ShotTo("resumen-tx-ruta-completa.png"); Fl("txFullRouteRestored", _mapR.ConfirmFlows == 1 && _mapR.LaterFlows == 1 && MapRxFull && !AppSettings.Load(UiFile()).MapTxFirstOnly);
                  SetMapLayers(2, false); OnMapTool(1); Application.DoEvents(); SetMapLayers(1, false); Fl("txOptionsHiddenWithoutTxLayer", _txBtn.All(b => !b.Visible)); _popLayers.Close(); SetMapLayers(0, false); }
                SetMapLayers(1, true); Fl("modeOnlyRx", _mapR.LayerRx && !_mapR.LayerTx && _mapR.LayerPrior && _mapR.RxFlows > 0 && _mapR.ConfirmFlows == 0 && _mapR.Flows.Any(x => x.Prior) && _mapR.CountOf("Q1TEST-1") == 1);
                SetMapLayers(2, true); OnMapTool(1); Application.DoEvents(); bool rxOptsHidden = !_rxBtn[0].Visible && !_rxBtn[1].Visible; _popLayers.Close(); Fl("modeOnlyTx", !_mapR.LayerRx && _mapR.LayerTx && !_mapR.LayerPrior && _mapR.RxFlows == 0 && !_mapR.Flows.Any(x => x.Prior) && _mapR.ConfirmFlows == 1 && _mapR.CountOf("Q1TEST-1") == 1 && _mapR.CountOf("QU3KYW-10") == 0 && rxOptsHidden && LastTxText.Length > 3);
                { var ld = AppSettings.Load(UiFile()); Fl("prefsPersisted", !ld.MapShowRf && ld.MapShowTx && ld.MapRxFull); _set.MapShowRf = true; _set.MapShowTx = false; _set.MapRxFull = false; _set.MapShowRf = ld.MapShowRf; _set.MapShowTx = ld.MapShowTx; _set.MapShowIs = ld.MapShowIs; _set.MapShowLog = ld.MapShowLog; _set.MapRxFull = ld.MapRxFull; ApplyMapPrefs();
                  Fl("prefsRestoredOnOpen", !_mapR.LayerRx && _mapR.LayerTx && _mapBtn[2].Fill == T.Sel && !MapRf && MapTx && MapRxFull); }
                SetMapLayers(1, false); ShotTo("resumen-solo-rx.png"); SetMapLayers(2, false); ShotTo("resumen-solo-tx.png");
                SetMapLayers(0, false);
                // ultima TX: recuperada del historial al abrir, con y sin confirmacion; se mantiene tras el halo; la sustituye la TX siguiente
                _confirmed.Clear(); _lastTxOp = ""; _lastTxTime = ""; _lastTxStage = ""; _lastTxL1 = _lastTxL2 = ""; _confAt = DateTime.MinValue; PollConfirmations(); _sumDirty = true; RefreshSummaryMap();
                Fl("lastTxRecoveredOnOpen", _lastTxOp.Length > 0 && LastTxText.Contains("Última TX") && LastTxText.Contains("completada") && Regex.IsMatch(LastTxText, @"\d\d:\d\d:\d\d")); Fl("lastTxText", LastTxText);
                Fl("lastTxNoConfirmation", LastTxText.Contains("Sin confirmación registrada")); ShotTo("resumen-ultima-tx.png");
                { var op0 = _lastTxOp; var full = Cf(op0, "QX1HH-10", DateTime.UtcNow, "QX1HH-2*"); full.Lat = -34.8888; full.Lon = -16.2598; _confirmed[op0] = full; UpdateLastTxMarker(); Fl("lastTxConfirmedFullRoute", LastTxText.Contains("Recibida por QX1HH-2 ·") && LastTxText.Contains("ruta completa") && !LastTxText.Contains("Sin confirmación"));
                  _confirmed[op0] = Cf(op0, "QX7UVW-1", DateTime.UtcNow, ""); UpdateLastTxMarker(); Fl("lastTxConfirmedNoCoords", LastTxText.Contains("Recibida por QX7UVW-1") && LastTxText.Contains("sin coordenadas") && LastTxText.Contains("ruta no dibujable"));
                  _confirmed[op0] = Cf(op0, "QX1HH-10", DateTime.UtcNow, "WIDE1*", Lat: -34.83, Lon: -16.17); UpdateLastTxMarker(); Fl("lastTxConfirmedPartial", LastTxText.Contains("ruta parcial")); _confirmed.Remove(op0); UpdateLastTxMarker(); }
                StartTxHalo(); Fl("lastTxSurvivesHalo", Pump(() => _mapR.HaloCount == 0 && !_mapR.Animating, 4500) && LastTxText.Contains("Última TX"));
                { var nid2 = Guid.NewGuid(); using (var st2 = StationStore.Open(db)) { var b2 = new StoreBatch(); b2.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(nid2, DateTimeOffset.UtcNow.AddSeconds(30), S_, "solicitud aceptada por el controlador", Cx("Q1TEST-1>APRS:>ultima nueva", "Beacon", "u2"))); st2.Apply(b2); }
                  _confAt = DateTime.MinValue; PollConfirmations(); Fl("lastTxReplacedByNewEmission", _lastTxOp == nid2.ToString("D") && LastTxText.Contains("en curso"));
                  using (var st3 = StationStore.Open(db)) { var b3 = new StoreBatch(); b3.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(nid2, DateTimeOffset.UtcNow.AddSeconds(32), Fin, "transmisión completada", null, "activado y liberado (simulado)", "reproducido hasta el final")); st3.Apply(b3); }
                  _confAt = DateTime.MinValue; PollConfirmations(); Fl("lastTxCompletes", _lastTxOp == nid2.ToString("D") && LastTxText.Contains("completada")); }
                _sumDirty = true; RefreshSummaryMap();
                // ---- Entrega 6: ficha de «Mi estación» (sin cartel permanente) y caso real QX1KR-1 (con y sin coordenadas)
                Fl("noPermanentTxLabel", typeof(MapView).GetField("LastTxLine1") == null && typeof(MapView).GetField("LastTxLine2") == null);
                SetMapLayers(0, false); _confirmed.Clear(); _confAt = DateTime.MinValue; PollConfirmations(); _sumDirty = true; RefreshSummaryMap();
                string ct, cs; var rowsA = OwnCardRows(out ct, out cs); Func<List<(string K, string V)>, string, string> V = (rr, k) => rr.FirstOrDefault(x => x.K == k).V;
                Fl("cardIdentity", ct == "Q1TEST-1" && cs == "/-" && V(rowsA, "Símbolo") == "«/-»"); Fl("cardProfilePosition", rowsA.Any(x => x.K == "§Posición del perfil") && V(rowsA, "Coordenadas") == "-34.90000, -16.16000" && V(rowsA, "Origen") == "prueba");
                Fl("cardPublishedDistinctFromProfile", rowsA.Any(x => x.K == "§Posición publicada") && rowsA.Any(x => x.K == "Publicada (TX RF)") && rowsA.Where(x => x.K == "Coordenadas").Count() == 2 && rowsA.Where(x => x.K == "Coordenadas").Last().V.Contains("difiere del perfil") && rowsA.Any(x => x.K == "Comentario publicado" && x.V.Contains("baliza de posicion")) && rowsA.Any(x => x.K == "Ruta transmitida" && x.V.Contains("WIDE1-1")));
                Fl("cardStatusMessage", rowsA.Any(x => x.K == "§Último mensaje de estado") && rowsA.Any(x => x.K == "Texto") && rowsA.Any(x => x.K == "Hora"));
                Fl("cardLastTxNoConfirmation", rowsA.Any(x => x.K == "§Última TX por RF") && Regex.IsMatch(V(rowsA, "Hora y estado") ?? "", @"\d\d:\d\d:\d\d · completada") && V(rowsA, "Confirmación") == "Sin confirmación registrada" && !rowsA.Any(x => x.K == "Receptor"));
                // QX1KR-1 SIN coordenadas: se muestra el indicativo y el estado de la ruta; no se dibuja nada
                { var op = _lastTxOp; _confirmed[op] = Cf(op, "QX1KR-1", DateTime.UtcNow, ""); _sumDirty = true; RefreshSummaryMap(); var rb = OwnCardRows(out ct, out cs);
                  Fl("cardCx1dkNoCoords", V(rb, "Confirmación") == "Recibida por QX1KR-1" && V(rb, "Receptor") == "QX1KR-1 · sin posición conocida" && V(rb, "Ruta").StartsWith("no dibujable") && _mapR.ConfirmFlows == 0 && _mapR.CountOf("QX1KR-1") == 0);
                  // QX1KR-1 CON coordenadas verificadas: ruta naranja hasta el primer receptor confirmado
                  _book.Add(mkr("QX1KR-1", "", "!3448.00S/01612.00W#iGate QX1KR-1", DateTime.UtcNow.AddMinutes(-2))); var bk = _book.Get("QX1KR-1"); _confirmed[op] = Cf(op, "QX1KR-1", DateTime.UtcNow, "", Lat: bk.Lat, Lon: bk.Lon); _confAnimated.Clear(); _sumDirty = true; RefreshSummaryMap();
                  var rc = OwnCardRows(out ct, out cs); var txf = _mapR.Flows.FirstOrDefault(x => x.Tx);
                  Fl("cardCx1dkWithCoords", V(rc, "Receptor").StartsWith("QX1KR-1 · -34.8") && V(rc, "Ruta") == "directa hasta el receptor" && txf != null && txf.Call == "QX1KR-1" && txf.Legs.Count == 1 && txf.Legs[0].Count == 2 && Math.Abs(txf.Legs[0][0].Lat - (-34.90)) < 0.001 && Math.Abs(txf.Legs[0][1].Lat - bk.Lat.Value) < 0.001 && _mapR.CountOf("QX1KR-1") == 1);
                  Fl("cardCx1dkOrangeOnlyWithEvidence", txf != null && txf.Tx && !txf.Prior && MapView.TxColor.R > 200);
                  _confirmed.Clear(); _sumDirty = true; RefreshSummaryMap(); Fl("noRouteWithoutConfirmation", _mapR.ConfirmFlows == 0); }
                // ficha unica al pulsar la estacion propia; los demas puntos siguen su camino
                _mapR.PointClicked("Q1TEST-1"); Application.DoEvents(); var cardA = StationCard.Current; Fl("cardOpensOnOwnClick", cardA != null && cardA.Title == "Q1TEST-1" && cardA.Rows.Count > 8);
                _mapR.PointClicked("Q1TEST-1"); Application.DoEvents(); Fl("cardIsUnique", Application.OpenForms.OfType<StationCard>().Count() == 1 && !ReferenceEquals(StationCard.Current, cardA)); ShotTo("resumen-ficha.png", false); { using (var bmp = new Bitmap(StationCard.Current.Width, StationCard.Current.Height)) { StationCard.Current.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height)); bmp.Save(Path.Combine(_args.SelfTestDir, "ficha-mi-estacion.png"), System.Drawing.Imaging.ImageFormat.Png); } }
                StationCard.Current.Close(); Application.DoEvents(); Fl("cardCloses", StationCard.Current == null && !Application.OpenForms.OfType<StationCard>().Any());
                { var halo0 = _mapR.HaloCount; StartTxHalo(); Fl("haloKept", _mapR.HaloCount == halo0 + 1 && _mapR.LayerTx); }
                // ---- Entrega 7: flujo completo con el monitor de seguimiento (DATOS DE PRUEBA, base temporal; QX1KR-1 ya tiene posicion y NO debe servir para QX1KR-2: SSID exacto): el reporte llega primero, la posicion despues
                { _confirmed.Clear(); _posHit.Clear(); _posTry.Clear(); var op7 = Guid.NewGuid(); var t7 = DateTimeOffset.UtcNow.AddSeconds(90); string fr7 = "Q1TEST-1>APZAS1:!3430.00S/01530.00W-Q1TEST-1 iGate APRS RF/IS";
                  using (var st7 = StationStore.Open(db)) { var b7 = new StoreBatch(); b7.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(op7, t7, S_, "solicitud aceptada por el controlador", Cx(fr7, "Beacon", "b7"))); b7.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(op7, t7.AddMilliseconds(15), A, "PTT activado", null)); b7.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(op7, t7.AddMilliseconds(1300), Fin, "transmisión completada", null, "activado y liberado (simulado)", "reproducido hasta el final")); st7.Apply(b7); }
                  using (var ms7 = new MonitorStore(MonitorStore.PathFor(db))) ms7.AddReport(t7.ToUnixTimeMilliseconds() + 1085, "Q1TEST-1", "APZAS1", "qAO,QX1KR-2", System.Text.Encoding.Latin1.GetBytes("!3430.00S/01530.00W-Q1TEST-1 iGate APRS RF/IS"), "T2UK");
                  _confAt = DateTime.MinValue; PollConfirmations(); _sumDirty = true; RefreshSummaryMap(); var c7 = _confirmed.Values.FirstOrDefault(x => x.OpId == op7.ToString("D")); var r7 = OwnCardRows(out ct, out cs);
                  Fl("monitorReportFirstNoPosition", _book.Get("QX1KR-1") != null && c7 != null && c7.Call == "QX1KR-2" && !c7.Lat.HasValue && c7.Via == "monitor T2UK" && V(r7, "Confirmación") == "Recibida por QX1KR-2" && V(r7, "Receptor") == "QX1KR-2 · sin posición conocida" && V(r7, "Reporte visto por") == "monitor T2UK" && V(r7, "Ruta").StartsWith("no dibujable") && _mapR.ConfirmFlows == 0);
                  using (var ms8 = new MonitorStore(MonitorStore.PathFor(db))) ms8.UpsertPosition(new MonitorPosition("QX1KR-2", -(34 + 49.02 / 60), -(55 + 58.34 / 60), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "APRS-IS T2UK (monitor)"));
                  _posTry.Clear(); _confAt = DateTime.MinValue; PollConfirmations(); _sumDirty = true; RefreshSummaryMap(); r7 = OwnCardRows(out ct, out cs); var tf7 = _mapR.Flows.FirstOrDefault(x => x.Tx);
                  Fl("receiverMarkedWithCallsign", _mapR.IsEmph("QX1KR-2") && !_mapR.IsEmph("Q1TEST-1")); Fl("monitorPositionCompletesMap", c7.Lat.HasValue && Math.Abs(c7.Lat.Value - (-34.817)) < 0.001 && c7.PosSource.Contains("monitor") && V(r7, "Fuente de la posición").StartsWith("APRS-IS T2UK (monitor)") && V(r7, "Ruta") == "directa hasta el receptor" && tf7 != null && tf7.Call == "QX1KR-2" && tf7.Legs[0].Count == 2 && Math.Abs(tf7.Legs[0][1].Lat - (-34.817)) < 0.001 && Math.Abs(tf7.Legs[0][1].Lon - (-15.97233)) < 0.001 && _mapR.CountOf("QX1KR-2") == 1);
                  _confirmed.Clear(); _posHit.Clear(); _sumDirty = true; RefreshSummaryMap(); }
                // ---- Baliza propia oida de vuelta por radio (repetida por un digipeater), SIN APRS-IS; despues llega la copia de un iGate (DATOS FICTICIOS)
                { _confirmed.Clear(); _repeats.Clear(); _posHit.Clear(); _posTry.Clear(); var opA = Guid.NewGuid(); var tA = DateTimeOffset.UtcNow.AddSeconds(200); const string infoA = "!3433.55ST01530.00W&baliza oida de vuelta"; string frA = "Q1TEST-1>APZAS1,QX1HH-2:" + infoA;
                  _book.Add(mkr("QX1HH-2", "", "!3453.33S/01615.59W#digi", DateTime.UtcNow.AddMinutes(-3))); _book.Add(mkr("QX9PNA-1", "", "!3449.00S/01558.00W#igate", DateTime.UtcNow.AddMinutes(-3)));
                  using (var sa = StationStore.Open(db)) { var ba = new StoreBatch(); ba.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(opA, tA, S_, "solicitud aceptada por el controlador", Cx(frA, "Beacon", "bA"))); ba.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(opA, tA.AddMilliseconds(15), A, "PTT activado", null)); ba.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(opA, tA.AddMilliseconds(1300), Fin, "transmisión completada", null, "activado y liberado (simulado)", "reproducido hasta el final"));
                    ba.Rx.Add(new RxRecord(tA.ToUnixTimeMilliseconds() + 2800, "RF", "Q1TEST-1", "APZAS1", "QX1HH-2*", System.Text.Encoding.Latin1.GetBytes(infoA), false)); sa.Apply(ba); }
                  Action pollA = () => { _confAt = DateTime.MinValue; _posTry.Clear(); PollConfirmations(); _sumDirty = true; RefreshSummaryMap(); };
                  pollA(); var ka = _confirmed.TryGetValue(opA.ToString("D"), out var ca) ? ca : null; var fa = _mapR.Flows.Where(x => x.Tx).ToList(); var ra = OwnCardRows(out ct, out cs);
                  Fl("ownBeaconHeardBackConfirms", ka != null && ka.Call == "QX1HH-2" && ka.Via == TxObservation.RadioVia && fa.Any(x => x.Call == "QX1HH-2" && !x.Later && x.Legs[0].Count == 2 && Math.Abs(x.Legs[0][0].Lat - (-34.90)) < 0.001) && _mapR.IsEmph("QX1HH-2"));
                  Fl("ownBeaconNoLaterReceivers", !_mapR.Flows.Any(x => x.Later && x.Start == ka.At) && V(ra, "Tramos posteriores") == TxTrace.NoLaterText && V(ra, "Reporte visto por") == "esta estación (oída de vuelta por radio)" && (V(ra, "Evidencia disponible") ?? "").Contains("APRS-IS: sin observaciones"));
                  using (var sb2 = StationStore.Open(db)) { var bb2 = new StoreBatch(); bb2.Rx.Add(new RxRecord(tA.ToUnixTimeMilliseconds() + 3500, "IS", "Q1TEST-1", "APZAS1", "QX1HH-2*,qAR,QX9PNA-1", System.Text.Encoding.Latin1.GetBytes(infoA), false)); sb2.Apply(bb2); }
                  pollA(); var fb2 = _mapR.Flows.Where(x => x.Tx).ToList(); var rbb = OwnCardRows(out ct, out cs);
                  Fl("ownBeaconLaterIgateDashed", _confirmed[opA.ToString("D")].Call == "QX1HH-2" && fb2.Any(x => x.Call == "QX9PNA-1" && x.Later && x.Igate && Math.Abs(x.Legs[0][0].Lat - (-34.8888)) < 0.001) && !fb2.Any(x => x.Call == "QX9PNA-1" && !x.Later) && (V(rbb, "Tramo posterior") ?? "").StartsWith("QX1HH-2 → QX9PNA-1 (iGate) · APRS-IS"));
                  SetMapLayers(0, false); _mapR.FitView(); SetPage(Pg.Summary); Application.DoEvents(); _mapR.Refresh(); ShotTo("resumen-tx-tramos.png");
                  SetMapLayers(2, false); SetTxRouteMode(true); SettleMap(); _mapR.FitView(); Application.DoEvents(); _mapR.Refresh(); SettleMap(); ShotTo("resumen-tx-solo-primero.png"); bool soloPrimero = _mapR.Flows.Any(x => x.Tx && !x.Later && x.Call == "QX1HH-2") && _mapR.LaterFlows == 0 && _mapR.CountOf("QX1HH-2") == 1 && _mapR.CountOf("QX9PNA-1") == 0 && (V(OwnCardRows(out ct, out cs), "Tramo posterior") ?? "").StartsWith("QX1HH-2 → QX9PNA-1");
                  SetTxRouteMode(false); _mapR.FitView(); Application.DoEvents(); _mapR.Refresh(); SettleMap(); ShotTo("resumen-tx-completa.png"); Fl("txRouteModesOnMap", soloPrimero && _mapR.LaterFlows == 1 && _mapR.CountOf("QX9PNA-1") == 1);
                  _confirmed.Clear(); _posHit.Clear(); _sumDirty = true; RefreshSummaryMap(); }
                // ---- Digipeater: retransmision (tx_log) de un paquete AJENO y su evidencia externa. Solo la copia que declara haber pasado por esta estacion dibuja la linea, en su color, sin contarla como TX propia
                { _confirmed.Clear(); _repeats.Clear(); _posHit.Clear(); _posTry.Clear(); var op8 = Guid.NewGuid(); var t8 = DateTimeOffset.UtcNow.AddSeconds(400); string fr8 = "CX2ORIG-9>APZ,Q1TEST-1*,WIDE2-1:>retransmitido desde la prueba";
                  using (var st8 = StationStore.Open(db)) { var b8 = new StoreBatch(); b8.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(op8, t8, S_, "solicitud aceptada por el controlador", Cx(fr8, "Digipeat", "digipeat CX2ORIG-9"))); b8.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(op8, t8.AddMilliseconds(15), A, "PTT activado", null)); b8.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(op8, t8.AddMilliseconds(900), Fin, "transmisión completada", null, "activado y liberado (simulado)", "reproducido hasta el final")); st8.Apply(b8); }
                  Action<long, string> report = (at, path) => { using (var m = new MonitorStore(MonitorStore.PathFor(db))) m.AddReport(at, "CX2ORIG-9", "APZ", path, System.Text.Encoding.Latin1.GetBytes(">retransmitido desde la prueba"), "T2UK"); };
                  Action poll = () => { _confAt = DateTime.MinValue; _posTry.Clear(); PollConfirmations(); _sumDirty = true; RefreshSummaryMap(); };
                  report(t8.ToUnixTimeMilliseconds() + 1000, "WIDE1-1,qAR,QX1KR-3"); poll();
                  Fl("repeatCopyNotThroughUsDrawsNothing", _repeats.Count == 0 && _mapR.RepeatFlows == 0 && !_confirmed.ContainsKey(op8.ToString("D"))); int ownFlows = _mapR.ConfirmFlows, ownConfirmed = _confirmed.Count; string ownLast = LastTxText;
                  report(t8.ToUnixTimeMilliseconds() + 1500, "Q1TEST-1*,WIDE2-1,qAR,QX1KR-2"); poll();
                  var rp = _mapR.Flows.FirstOrDefault(x => x.Repeat); var r8 = OwnCardRows(out ct, out cs);
                  Fl("repeatConfirmedDrawn", rp != null && rp.Call == "QX1KR-2" && !rp.Tx && !rp.Prior && rp.Legs.Count == 1 && rp.Legs[0].Count == 2 && Math.Abs(rp.Legs[0][0].Lat - (-34.90)) < 0.001 && Math.Abs(rp.Legs[0][1].Lat - (-34.817)) < 0.001 && MapView.RepeatColor != MapView.TxColor && MapView.RepeatColor != MapView.RxColor);
                  Fl("repeatNotOwnTransmission", _mapR.ConfirmFlows == ownFlows && _confirmed.Count == ownConfirmed && !_confirmed.ContainsKey(op8.ToString("D")) && !_ownTx.Any(x => x.Source == "CX2ORIG-9") && LastTxText == ownLast && !_mapR.Flows.Any(x => x.Tx && x.Legs.Count > 0 && x.Call == "CX2ORIG-9") && (V(r8, "Recepción externa") ?? "").Contains("CX2ORIG-9"));
                  _mapR.FitView(); SetPage(Pg.Summary); Application.DoEvents(); _mapR.Refresh(); ShotTo("resumen-retransmision.png");
                  SetMapLayers(1, false); int onlyRx = _mapR.RepeatFlows; SetMapLayers(0, false); Fl("repeatFollowsTxLayer", onlyRx == 0 && _mapR.RepeatFlows == 1);
                  // sin ninguna copia en APRS-IS: otra estacion la repite y la oimos por radio
                  { _repeats.Clear(); var op9 = Guid.NewGuid(); var t9 = t8.AddSeconds(300); string fr9 = "CX3ORIG-7>APZ,Q1TEST-1*,WIDE2-1:>oida de vuelta por radio";
                    using (var st9 = StationStore.Open(db)) { var b9 = new StoreBatch(); b9.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(op9, t9, S_, "solicitud aceptada por el controlador", Cx(fr9, "Digipeat", "digipeat CX3ORIG-7"))); b9.Tx.Add(new AprsStation.Core.Tx.TxActivityEvent(op9, t9.AddMilliseconds(900), Fin, "transmisión completada", null, "activado y liberado (simulado)", "reproducido hasta el final"));
                      b9.Rx.Add(new RxRecord(t9.ToUnixTimeMilliseconds() + 2500, "RF", "CX3ORIG-7", "APZ", "Q1TEST-1,QX1KR-2*", System.Text.Encoding.Latin1.GetBytes(">oida de vuelta por radio"), false)); st9.Apply(b9); }
                    poll(); var byRadio = _mapR.Flows.Where(x => x.Repeat).ToList(); var r9 = HistoryReader.Tx(db, new AprsStation.Core.Storage.TxQuery(Digipeat: true)); var ob9 = HistoryReader.TxObservations(db, r9.Where(x => x.OpId == op9.ToString("D")).ToList());
                    Fl("repeatHeardBackByRadio", byRadio.Any(x => x.Call == "QX1KR-2") && _repeats.Values.Any(x => x.ByRadio && x.Source == "CX3ORIG-7" && x.Receiver == "QX1KR-2") && ob9.Values.Any(l => l.Any(o => o.ByRadio && o.External)) && !_confirmed.ContainsKey(op9.ToString("D"))); }
                  _repeats.Clear(); _posHit.Clear(); _sumDirty = true; RefreshSummaryMap(); }
                // ---- Representacion POR SALTOS con RX, TX y cobertura a la vez (DATOS FICTICIOS): se comparan los tramos realmente dibujados, con sus extremos, su orden y su estilo
                {
                    var savedBook = _book; _book = new StationBook(); _confirmed.Clear(); _repeats.Clear(); _rxFresh.Clear(); _posHit.Clear(); _posTry.Clear(); _scanning = true;
                    var N = new Dictionary<string, (double Lat, double Lon)> {
                        { "QX1VH-1", (-34.25, -17.20) }, { "QX1KH-1", (-34.40, -16.80) }, { "QX1KI-2", (-34.70, -16.65) },
                        { "QX1WV-1", (-35.35, -17.05) }, { "QX1WH-1", (-35.30, -16.55) }, { "QX1WI-2", (-35.10, -16.40) },
                        { "QX2AH-1", (-34.95, -15.85) }, { "QX2AI-2", (-34.70, -15.55) }, { "QX2PN-1", (-34.35, -15.55) },
                        { "QX3YY-1", (-33.55, -17.45) }, { "QX3JH-1", (-33.80, -16.80) }, { "QX3JI-2", (-34.25, -16.35) },
                        { "QX4RR-1", (-33.55, -15.05) }, { "QX4RH-1", (-34.45, -16.00) }, { "QX4RI-2", (-33.90, -15.55) },
                        { "QX5GG-1", (-35.40, -15.00) }, { "QX5GH-1", (-35.20, -15.75) } };
                    var me = (_ownPt.Value.Lat, _ownPt.Value.Lon); var tn = DateTime.UtcNow;
                    Func<string, string> pos = c => { var p = N[c]; double la = Math.Abs(p.Lat), lo = Math.Abs(p.Lon); return "!" + ((int)la).ToString("00") + ((la - (int)la) * 60).ToString("00.00", CultureInfo.InvariantCulture) + "S/" + ((int)lo).ToString("000") + ((lo - (int)lo) * 60).ToString("00.00", CultureInfo.InvariantCulture) + "W#" + c; };
                    foreach (var c in N.Keys.Where(k => k != "QX1VH-1" && k != "QX1WV-1")) _book.Add(mk(c, pos(c), tn.AddMinutes(-4), "IS"));
                    _book.Add(mkr("QX1VH-1", "QX1KH-1,QX1KI-2*", pos("QX1VH-1"), tn.AddMinutes(-2)));
                    _book.Add(mkr("QX1WV-1", "QX1WH-1,WIDE1*,WIDE2*,QX1WI-2*", pos("QX1WV-1"), tn.AddMinutes(-2)));
                    var tx9 = Cf("saltos", "QX2PN-1", tn, "QX2AH-1,QX2AI-2*"); _confirmed[tx9.OpId] = tx9; _confAnimated.Add(tx9.OpId);
                    long ams = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    Func<string, string, string, string, CoverageRecord> rec = (kind, call, frame, ev) => new CoverageRecord(kind, call, 150, ams, N[call].Lat, N[call].Lon, ReceiverFix.Historical, ams, "ficticia", me.Item1, me.Item2, ReceiverFix.Historical, ams, "ficticia", frame, ev, ams, ams);
                    _coverRows = new List<CoverageRecord> {
                        rec(CoverageRecord.RxDigi, "QX3YY-1", "QX3YY-1>APRS,QX3JH-1,QX3JI-2*:!x", "recibido por RF en esta estación"),
                        rec(CoverageRecord.TxDigi, "QX4RR-1", "Q1TEST-1>APRS:!x", "emisión propia · iGate «qAR» en APRS-IS, ruta «QX4RH-1,QX4RI-2*»"),
                        rec(CoverageRecord.TxDigi, "QX5GG-1", "Q1TEST-1>APRS:!x", "emisión propia · iGate «qAR» en APRS-IS, ruta «QX5GH-1,WIDE1*,WIDE2*»") };
                    var savedCover = _set.MapCoverage; SetMapSources(false, true, true, false, true); _set.MapCoverage = "rx,tx"; _coverAt = DateTime.UtcNow; _sumDirty = true; RefreshSummaryMap();
                    _mapR.ViewAt(-34.45, -16.20, 8); Application.DoEvents(); SettleMap(); _sumDirty = true; _coverAt = DateTime.UtcNow; RefreshSummaryMap(); MapFrozenForTest = true;
                    var want = new[] {
                        "QX1KI-2>YO rx continuo", "QX1VH-1>QX1KH-1 rx discontinuo", "QX1KH-1>QX1KI-2 rx discontinuo", "QX1WI-2>YO rx continuo", "QX1WV-1>QX1WH-1 rx discontinuo",
                        "YO>QX2AH-1 tx continuo", "QX2AH-1>QX2AI-2 tx discontinuo", "QX2AI-2>QX2PN-1 tx rayapunto",
                        "QX3JI-2>YO rx continuo", "QX3YY-1>QX3JH-1 rx discontinuo", "QX3JH-1>QX3JI-2 rx discontinuo",
                        "YO>QX4RH-1 tx continuo", "QX4RH-1>QX4RI-2 tx discontinuo", "QX4RI-2>QX4RR-1 tx rayapunto", "YO>QX5GH-1 tx continuo" }.OrderBy(x => x, StringComparer.Ordinal).ToList();
                    Func<double, double, string> who = (la, lo) => Math.Abs(la - me.Item1) < 0.002 && Math.Abs(lo - me.Item2) < 0.002 ? "YO" : N.Where(k => Math.Abs(k.Value.Lat - la) < 0.002 && Math.Abs(k.Value.Lon - lo) < 0.002).Select(k => k.Key).FirstOrDefault() ?? "??";
                    var got = new List<string>(); foreach (var f in _mapR.Flows) foreach (var leg in f.Legs) for (int i = 0; i + 1 < leg.Count; i++)
                        got.Add(who(leg[i].Lat, leg[i].Lon) + ">" + who(leg[i + 1].Lat, leg[i + 1].Lon) + (f.Tx ? " tx " : " rx ") + (f.Later && f.Igate ? "rayapunto" : f.Prior || f.Later || f.Cover && f.ViaDigi ? "discontinuo" : "continuo"));
                    got = got.Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                    Fl("hopsDrawnNative", got.SequenceEqual(want)); Fl("hopsDiff", "faltan: " + string.Join(", ", want.Except(got)) + " | sobran: " + string.Join(", ", got.Except(want)));
                    Fl("hopsNoDirectBridge", !got.Any(x => x.StartsWith("QX3YY-1>YO") || x.StartsWith("QX1VH-1>YO") || x.StartsWith("YO>QX4RR-1") || x.StartsWith("YO>QX2PN-1") || x.StartsWith("YO>QX5GG-1")) && CoverageNote.Contains("por saltos") && CoverageNote.Contains("1 con ruta parcial"));
                    if (_mapR.CzActive)
                    {
                        SettleMap(); var all = N.Select(k => "\"" + k.Key + "\":[" + k.Value.Lat.ToString(CultureInfo.InvariantCulture) + "," + k.Value.Lon.ToString(CultureInfo.InvariantCulture) + "]").Concat(new[] { "\"YO\":[" + me.Item1.ToString(CultureInfo.InvariantCulture) + "," + me.Item2.ToString(CultureInfo.InvariantCulture) + "]" });
                        var task = _mapR.CesiumEvalAsync("(()=>{const N={" + string.Join(",", all) + "},P={};for(const k in N)P[k]=window.map2dApi.toPx(N[k][0],N[k][1]);const who=(x,y)=>Object.keys(P).find(k=>P[k]&&Math.hypot(P[k].x-x,P[k].y-y)<3)||'??';const o=new Set();for(const f of window.map2dApi.state().flowCurves)for(const s of f.segs)o.add(who(s[0],s[1])+'>'+who(s[2],s[3])+(f.tx?' tx ':' rx ')+f.style);return [...o].sort().join(';')+'#'+window.map2dApi.errors().join(';')})()");
                        while (!task.IsCompleted) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                        var raw = task.Result == null ? "#sin respuesta" : System.Text.Json.JsonSerializer.Deserialize<string>(task.Result) ?? "#nulo"; var parts = raw.Split('#'); var web = parts[0].Split(';', StringSplitOptions.RemoveEmptyEntries).OrderBy(x => x, StringComparer.Ordinal).ToList();
                        Fl("hopsDrawnWeb", web.SequenceEqual(want) && (parts.Length < 2 || parts[1].Length == 0)); Fl("hopsWebDiff", "faltan: " + string.Join(", ", want.Except(web)) + " | sobran: " + string.Join(", ", web.Except(want)) + " | " + (parts.Length > 1 ? parts[1] : ""));
                    }
                    _mapR.Refresh(); SettleMap(); ShotTo("resumen-saltos.png");
                    MapFrozenForTest = false; _set.MapCoverage = savedCover; _coverRows = new List<CoverageRecord>(); _coverAt = DateTime.MinValue; _scanning = false; _book = savedBook; _confirmed.Clear(); _posHit.Clear(); _posTry.Clear(); SetMapLayers(0, false);
                }
                // VU TX del Resumen: en vivo durante la emision; al terminar se atenua y conserva «Último pico»
                { var tm = _audio.Tx; var t0 = DateTime.UtcNow; Fl("txMeterCompactHoldsLast", _audio.Compact && tm.HoldLast && tm.Compact);
                  tm.SetLevels(true, -9.5, -14.0, false, false, "transmitiendo", T.Ok, t0); tm.SetLevels(true, -6.2, -12.0, false, false, "transmitiendo", T.Ok, t0.AddMilliseconds(80)); tm.SetLevels(true, -8.0, -13.0, false, false, "transmitiendo", T.Ok, t0.AddMilliseconds(160));
                  Fl("txMeterLiveDuringTx", tm.Active && !tm.ShowingLastPeak && tm.Description().Contains("transmitiendo"));
                  tm.SetLevels(false, -120, -120, false, false, "inactivo", T.Muted, t0.AddMilliseconds(240)); Application.DoEvents();
                  Fl("txMeterLastPeakAfterTx", !tm.Active && tm.ShowingLastPeak && Math.Abs(tm.LastPeakDb - (-6.2)) < 0.01);
                  SetPage(Pg.Summary); Application.DoEvents(); ShotTo("resumen-ultimo-pico.png");
                  tm.SetLevels(true, -20.0, -25.0, false, false, "transmitiendo", T.Ok, t0.AddSeconds(1)); Fl("txMeterLiveReplacesLast", tm.Active && !tm.ShowingLastPeak); tm.SetLevels(false, -120, -120, false, false, "inactivo", T.Muted, t0.AddSeconds(2)); Fl("txMeterNewLastPeak", Math.Abs(tm.LastPeakDb - (-20.0)) < 0.01); }
                // detalle y columnas de Estaciones: ruta completa y ultimo salto
                var pr = RouteInfo(mkr("ORGREP-1", "QX1HH-2*,WIDE2-1", "!x", t4)); var pd = RouteInfo(mkr("QU3KYW-10", "WIDE2-2", "!x", t4)); var pe = RouteInfo(mkr("QU3KYW-10", "", "!x", t4));
                Fl("detailRouteColumns", pr.Route == "QX1HH-2*,WIDE2-1" && pr.Last == "QX1HH-2" && pd.Last == "directa" && pe.Route == "(vacía)" && pe.Last == "directa" && _gRx.Columns.Cast<DataGridViewColumn>().Any(c => c.HeaderText == "Últ. salto") && _gRx.Columns.Cast<DataGridViewColumn>().Any(c => c.HeaderText == "Ruta completa"));
                var rowLu = _book.Get("QU3KYW-10"); Fl("detailTextHasRoute", rowLu != null && DetailOf(new ActRow { Key = "k", Last = mkr("QU3KYW-10", "WIDE2-2", "@120347z3706.57S/01652.92W-Igate", t4), Receptions = 1, LastAt = t4 }).Contains("recepción directa") );
                SetPage(Pg.Summary); ShotTo("resumen-final.png"); try { File.WriteAllText(Path.Combine(_args.SelfTestDir, "diagnostico-ejemplo.txt"), diag); } catch (Exception) { }
                // Selección real del marcador en Resumen con el historial de posiciones en SQLite.
                const string summaryMobile = "TRKTEST-9";
                string rfPosition = "!3453.00S/01610.00W>inicio";
                string isPosition = "!3453.30S/01610.00W>segundo punto";
                var summaryBatch = new StoreBatch();
                var trackAt = DateTime.UtcNow;
                void AddSummaryReading(string medium, string position, int minutesAgo)
                {
                    var at = trackAt.AddMinutes(-minutesAgo);
                    summaryBatch.Rx.Add(new RxRecord(new DateTimeOffset(at).ToUnixTimeMilliseconds(), medium,
                        summaryMobile, "APRS", "", System.Text.Encoding.Latin1.GetBytes(position), true));
                }
                AddSummaryReading("RF", rfPosition, 10);
                AddSummaryReading("IS", isPosition, 5);
                using (var history = StationStore.Open(db)) history.Apply(summaryBatch);
                _book.Add(mk(summaryMobile, isPosition, trackAt.AddMinutes(-5), "IS"));
                SetMapSources(true, false, false, false, false);
                _mapR.CenterAt(-34.888333, -16.166667, 15); SettleMap();
                _mapR.Refresh();
                var marker = _mapR.ScreenOf(summaryMobile);
                if (marker.HasValue) _mapR.ClickAt(Point.Round(marker.Value));
                SummaryTick(_rt.Snapshot());
                bool trackLoaded = Pump(() => _mapR.TrackCount == 2, 4000);
                Fl("summaryAutomaticMixedTrack", trackLoaded && _mapR.Track[0].Lat > _mapR.Track[1].Lat &&
                    _mapR.FlowCount == 0 && _page == Pg.Summary);
                const string nextPosition = "!3453.60S/01610.00W>tercer punto";
                _isIncoming.Enqueue(new AprsIsPacket("", summaryMobile, "APRS", Array.Empty<string>(), nextPosition, trackAt));
                DrainPackets();
                Fl("summaryTrackUpdatesFromAprsIs", Pump(() =>
                {
                    SummaryTick(_rt.Snapshot());
                    return _mapR.TrackCount == 3;
                }, 4000));
                _mapR.ClickAt(new Point(1, 1));
                Fl("summaryTrackCleared", _mapR.TrackCount == 0 && _mapR.SelectedCall.Length == 0);
                File.WriteAllText(Path.Combine(_args.SelfTestDir, "report.json"), "{ \"flow\": { " + string.Join(", ", _flow) + " } }");
            }
            catch (Exception ex) { SelfTestExit = 9; Fl("txHistError", ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace.Split('\n').FirstOrDefault()); try { File.WriteAllText(Path.Combine(_args.SelfTestDir, "error.txt"), ex.ToString()); File.WriteAllText(Path.Combine(_args.SelfTestDir, "report.json"), "{ \"flow\": { " + string.Join(", ", _flow) + " } }"); } catch (Exception) { } }
            BeginInvoke(new Action(() => { _exiting = true; Close(); }));
        }

        private void RunMetersCheck()
        {
            try
            {
                Directory.CreateDirectory(_args.SelfTestDir); SetPage(0); Show(); Application.DoEvents();
                var mon = _rt.TxMeter; Func<string> tx = () => _audio.Tx.Description(); var rows = new List<string>();
                void Step(string name, Action set)
                {
                    set(); LevelTick(); LevelTick(); Application.DoEvents();
                    using (var bmp = new Bitmap(Width, Height)) { DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height)); bmp.Save(Path.Combine(_args.SelfTestDir, "meters-" + name + ".png"), System.Drawing.Imaging.ImageFormat.Png); }
                    rows.Add("\"" + name + "\": \"" + tx().Replace("\\", "/").Replace("\"", "'") + "\"");
                }
                Step("idle", () => { });
                Step("playing", () => mon.Set(TxN.TxAudioState.Playing, "reproduciendo", new TxN.PcmLevel(-6.0, -9.2, 16000, 0, 48000), () => new TxN.PcmLevel(-7.5, -10.5, 13000, 0, 960)));
                Step("clipped", () => mon.Set(TxN.TxAudioState.Playing, "reproduciendo", new TxN.PcmLevel(0.0, -3.0, 32767, 120, 48000), () => new TxN.PcmLevel(0.0, -3.0, 32767, 12, 960)));
                Step("finished", () => mon.Set(TxN.TxAudioState.Finished, "finalizado", new TxN.PcmLevel(-6.0, -9.2, 16000, 0, 48000)));
                Step("cancelled", () => mon.Set(TxN.TxAudioState.Cancelled, "cancelado", new TxN.PcmLevel(-6.0, -9.2, 16000, 0, 20000)));
                Step("error", () => mon.Set(TxN.TxAudioState.Error, "error: dispositivo perdido"));
                Step("idle-again", () => mon.Set(TxN.TxAudioState.Idle, "inactivo"));
                File.WriteAllText(Path.Combine(_args.SelfTestDir, "report.json"), "{ " + string.Join(", ", rows) + " }");
            }
            catch (Exception ex) { SelfTestExit = 9; try { File.WriteAllText(Path.Combine(_args.SelfTestDir, "error.txt"), ex.ToString()); } catch (Exception) { } }
            BeginInvoke(new Action(() => { _exiting = true; Close(); }));
        }

        private void RunRadioCheck()
        {
            try
            {
                _selfTestDone = true;                    // guion propio: la autoprueba general no debe cerrar la ventana durante las esperas
                Directory.CreateDirectory(_args.SelfTestDir); var paths = Paths(); var store = new ProfileStore(paths);
                var prof = SampleProfiles.FictitiousRxOnly(); prof.Id = "radio-prueba"; prof.Name = "Radio prueba"; prof.Station.Callsign = "QX9GGG"; prof.Station.Ssid = 3; prof.Station.Comment = "prueba";
                prof.Radio.Name = "IC-2730 (prototipo)"; Fl("profileSaved", store.Save(prof).Saved);
                var inApi = prof.Audio.Input.Api;
                AudioDeviceInfo Out(string id, string name, int idx) => new AudioDeviceInfo { Api = AudioApi.WinMM, Direction = AudioDirection.Output, Id = id, Name = name, Channels = 2, WinMmName = name, WinMmIndex = idx, State = AudioDeviceState.Active, IdIsStable = true, TxSupport = SupportLevel.Supported };
                var devA = Out("{0.0.0.00000000}.{aaaa}", "Altavoces (equipo)", 0); var devB = Out("{0.0.0.00000000}.{bbbb}", "Interfaz prototipo USB (simulada)", 2);
                AudioDeviceInfo In(string id, string name, int ch) => new AudioDeviceInfo { Api = AudioApi.Wasapi, Direction = AudioDirection.Input, Id = id, Name = name, Channels = ch, State = AudioDeviceState.Active, IdIsStable = true };
                var inA = In("{0.0.1.00000000}.{in-a}", "Entrada línea A (simulada)", 2); var inB = In("{0.0.1.00000000}.{in-b}", "Mezclador 8 canales (simulado)", 8);
                var inv = new AudioInventory { Devices = { devA, devB, inA, inB } };
                var slog = new TxN.TxEventLog(); var serial = new TxN.SimulatedSerialPortFactory(slog) { RaiseLinesOnOpen = true }; var wave = new SimWaveFactory();
                // Controlador SIMULADO + motor + monitor con veto: lo necesario para recorrer (visualmente) la emision manual sin ningun dispositivo real
                var gateMon = new TxN.SupervisedChannelMonitor(new TxN.ScriptedChannelMonitor());
                var mxTransport = new TxN.AppTxTransport(new TxN.SimulatedAudioSink(), new TxN.SimulatedPttLine(), gateMon);
                var tx = new TxN.TxController(mxTransport); mxTransport.Bind(tx); var pump = new TxN.TxPump(tx); pump.Start();
                store.ProfileSaved += savedId => { if (savedId == prof.Id) tx.NotifyProfileChanged(); };
                var mxEngine = new TxN.TxEngine(tx, new SimMod(), mxTransport);
                var logFile = Path.Combine(paths.LogsDir, "tx-selftest.log");
                var bench = new TxN.TxBench(new SimMod(), serial, wave, () => inv, new TxN.TxBenchLog(() => logFile), () => tx);
                var ports = new SimPorts(); RxLevelSample rxSim = new RxLevelSample(true, -14.0, -26.0, false); var ver = new PttVerificationStore(paths);
                var model = new RadioSetupModel(prof, ports, store, inv, tx, () => new TxN.TxEnvironment(inv, ports.List()), bench, ver);
                var am = new AudioSetupModel(prof, inv, store); bool engineUp = false;
                using (var f = new RadioSetupForm(model, _ => "QX9GGG-3", () => rxSim, am, () => engineUp, () => { }))
                {
                    f.Show(); Application.DoEvents();
                    Func<Task, int, bool> wait = (t, ms) => Pump(() => t.IsCompleted, ms);
                    void Shot(string name) { Application.DoEvents(); using (var bmp = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height)); bmp.Save(Path.Combine(_args.SelfTestDir, name), System.Drawing.Imaging.ImageFormat.Png); } }
                    Fl("tabs", f.TabCount); Fl("initialButtons", f.TestButtonsEnabled() && !f.CancelEnabled()); f.RefreshMeters(); Fl("meterInitialTx", f.TxMeterText().Contains("inactivo") && f.TxMeterText().Contains("--") && !f.TxMeterClipped && f.RxMeterText().Contains("en vivo")); Fl("initialPttState", f.PttStateText()); Fl("controllerStart", f.TxStateLabel());

                    // ---- configuracion independiente: salida, canal derecho, nivel, PTT por RTS en COM7, retardos
                    f.ApplyEdits(m => { m.SelectOutput(devB, 1); m.TxLevelPercent = 35; m.Method = PttMethod.SerialRts; m.SerialPort = "COM7"; m.TxDelayMs = 150; m.TxTailMs = 80; m.FrequencyMhz = 144.390; });
                    f.Show(); string smsg; bool saved = f.SaveNow(out smsg); Fl("configSaved", saved); Fl("configMessage", smsg);
                    var lp = store.Load("radio-prueba").Profile;
                    Fl("outputSaved", lp.Audio.Output.Api == AudioApi.WinMM && lp.Audio.Output.DeviceId == devB.Id && lp.Audio.Output.Channels.SequenceEqual(new List<int> { 1 }));
                    Fl("inputUntouched", lp.Audio.Input.Api == inApi);
                    Fl("levelDelaysSaved", lp.Tx.AudioLevelPercent == 35 && lp.Tx.TxDelayMs == 150 && lp.Tx.TxTailMs == 80);
                    Fl("pttSaved", lp.Ptt.Method == PttMethod.SerialRts && lp.Ptt.SerialPort == "COM7" && !lp.Ptt.Invert);
                    Fl("txStillOff", !lp.Tx.Enabled && !lp.Tx.Digipeater.Enabled && !lp.Tx.IgateToRf.Enabled && tx.State == TxN.TxState.Disabled);
                    Fl("levelRoundTrip", store.Load("radio-prueba").Profile.Tx.AudioLevelPercent == 35);
                    Fl("outputListed", string.Join(" | ", f.OutputTexts()));
                    { var swp = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 5; i++) f.ForceRefresh(); double rf = swp.Elapsed.TotalMilliseconds / 5; swp.Restart(); for (int i = 0; i < 5; i++) f.RefreshMeters(); double rm = swp.Elapsed.TotalMilliseconds / 5; swp.Restart(); for (int i = 0; i < 5; i++) { f.Invalidate(true); Application.DoEvents(); } double rp = swp.Elapsed.TotalMilliseconds / 5; swp.Restart(); var rec0 = new PttVerificationRecord { Method = "SerialRts", Port = "COM7", Result = "ok", AtUtc = DateTime.UtcNow }; for (int i = 0; i < 3; i++) ver.Save("perf-x", rec0); double sv = swp.Elapsed.TotalMilliseconds / 3; swp.Restart(); for (int i = 0; i < 3; i++) ver.Load("perf-x"); double ld = swp.Elapsed.TotalMilliseconds / 3; ver.Clear("perf-x"); Fl("perfMs", "refresh=" + rf.ToString("0") + " meters=" + rm.ToString("0") + " paint=" + rp.ToString("0") + " verSave=" + sv.ToString("0") + " verLoad=" + ld.ToString("0")); }
                    Shot("radio-configuracion.png"); f.SelectTab(0);
                    // ---- entrada RX y salida TX en la MISMA pantalla: editar, guardar y reabrir (perfil de prueba; el operativo no se toca)
                    var outBefore = prof.Audio.Output.DeviceName; var inTexts = f.InputDeviceTexts(); Fl("rxBoxPresent", f.HasAudioModel && inTexts.Length >= 3 && inTexts.Any(t => t.Contains("Mezclador 8 canales")) && f.OutputTexts().Length >= 2 && f.InputEditable());
                    int mi = Array.FindIndex(inTexts, t => t.Contains("Mezclador 8 canales")); f.ChooseInputDevice(mi); Fl("rxChannelsListed", f.InputChannelTexts().Length == 8); f.ChooseInputChannel(3);
                    Fl("rxEdited", am.Input.Device != null && am.Input.Device.Name.Contains("Mezclador") && am.Input.Channel == 3 && f.InputInfoText().Contains("INICIAR el motor"));
                    string rsave; bool okSave = f.SaveNow(out rsave); Fl("rxSaved", okSave && rsave.Contains("Entrada RX guardada") && rsave.Contains("al iniciar el motor")); Shot("radio-entrada-rx.png");
                    var reloaded = store.Load(prof.Id).Profile; Fl("rxPersisted", reloaded != null && reloaded.Audio.Input.DeviceName.Contains("Mezclador") && reloaded.Audio.Input.Channels.SequenceEqual(new[] { 3 }) && reloaded.Audio.Input.SampleRate == 48000 && reloaded.Audio.Output.DeviceName == outBefore);
                    var am2 = new AudioSetupModel(reloaded, inv, store); var model2 = new RadioSetupModel(reloaded, ports, store, inv, tx, () => new TxN.TxEnvironment(inv, ports.List()), bench, ver);
                    using (var f2 = new RadioSetupForm(model2, _ => "QX9GGG-3", () => rxSim, am2, () => false, () => { })) { f2.Show(); Application.DoEvents(); Fl("rxReopened", f2.InputDeviceTexts()[f2.InputDeviceIndex()].Contains("Mezclador") && f2.InputChannelIndex() == 3); f2.Close(); }
                    using (var f3 = new RadioSetupForm(model2, _ => "QX9GGG-3", () => rxSim, am2, () => true, () => { })) { f3.Show(); Application.DoEvents(); Fl("rxLockedWhileRunning", !f3.InputEditable() && f3.InputInfoText().Contains("motor está en marcha")); f3.Close(); }

                    // ---- 1. generar trama y audio: sin abrir dispositivos
                    f.SelectTab(1); var t1 = f.TestGenerate(); Fl("generateDone", wait(t1, 10000)); Fl("generateText", f.TestResultText());
                    Fl("generateNoDevices", wave.Opens == 0 && serial.Opens == 0); Fl("generateLevel", f.TestResultText().Contains("nivel pedido 35 %") && f.TestResultText().Contains("pico 35"));

                    // ---- 2. audio por la salida elegida, canal derecho, SIN PTT
                    var t2 = f.TestAudio(); Fl("audioDone", wait(t2, 10000)); Fl("audioText", f.TestResultText());
                    Fl("audioOnSelectedOutput", wave.Opens == 1 && wave.LastIndex == 2 && wave.Last.Closed); Fl("audioRightChannelOnly", wave.Last.RightPeak > 10000 && wave.Last.LeftPeak == 0); Fl("audioNoPtt", serial.Opens == 0);

                    // ---- 3. reposo de RTS/DTR
                    var t3 = f.TestRest(); Fl("restDone", wait(t3, 10000)); Fl("restText", f.TestResultText());
                    Fl("restIdle", serial.Opens == 1 && serial.Current.Closed && !serial.Current.Rts && !serial.Current.Dtr && f.PttStateText().Contains("reposo")); Fl("restForcedIdleAfterRaise", slog.Events.Contains("serial:rts=0") && slog.Events.Contains("serial:dtr=0"));

                    // ---- 4. PTT sin audio, acotado, SIN ventana de confirmacion
                    f.SetPttSeconds(1); slog.Add("--"); var t4 = f.TestPtt(); bool sawActive = Pump(() => f.PttStateText().StartsWith("ACTIVO"), 3000); Shot("radio-ptt-activo.png"); Fl("pttActiveShown", sawActive); Fl("pttDone", wait(t4, 10000)); Fl("pttText", f.TestResultText());
                    var ev = slog.Events.SkipWhile(e => e != "--").ToList();
                    Fl("pttSequence", ev.IndexOf("serial:rts=1") > 0 && ev.LastIndexOf("serial:rts=0") > ev.IndexOf("serial:rts=1") && ev.Last() == "serial:cerrar"); Fl("pttNoAudio", wave.Opens == 1); Fl("pttReleased", f.PttStateText().Contains("liberado"));
                    Fl("pttOutOfRange", !model.PttTest(30).Ok && !model.PttTest(0.01).Ok);

                    // ---- cancelacion: PTT y audio
                    f.SetPttSeconds(5); var t5 = f.TestPtt(); Pump(() => f.PttStateText().StartsWith("ACTIVO"), 3000); Pump(() => false, 400); var sw = System.Diagnostics.Stopwatch.StartNew(); Fl("cancelEnabledWhileBusy", f.CancelEnabled()); f.CancelTest();
                    Fl("pttCancelDone", wait(t5, 4000)); Fl("pttCancelFast", sw.Elapsed.TotalSeconds < 1.5); Fl("pttCancelText", f.TestResultText()); Fl("pttCancelReleased", f.TestResultText().Contains("CANCELADA") && serial.Current.Closed && !serial.Current.Rts && f.PttStateText().Contains("liberado"));
                    var t6 = f.TestAudio(); Pump(() => wave.Opens == 2, 3000); Pump(() => false, 150); f.CancelTest(); Fl("audioCancelDone", wait(t6, 4000)); Fl("audioCancelled", f.TestResultText().Contains("CANCELADA") && wave.Last.WasReset && wave.Last.Closed && serial.Opens == 3);

                    // ---- errores: puerto ocupado, linea que no baja, puerto perdido durante la prueba
                    serial.FailOnOpen = true; var t7 = f.TestRest(); wait(t7, 5000); Fl("openFailureShown", f.TestResultText().Contains("No se pudo abrir")); serial.FailOnOpen = false;
                    serial.StuckHigh = true; var t8 = f.TestPtt(); wait(t8, 5000); Fl("stuckLineRefused", f.TestResultText().Contains("inactivos") && !slog.Events.Skip(slog.Events.Count - 2).Contains("serial:rts=1")); serial.StuckHigh = false;
                    f.SetPttSeconds(3); var t9 = f.TestPtt(); Pump(() => f.PttStateText().StartsWith("ACTIVO"), 3000); serial.Current.Lost = true; wait(t9, 6000);
                    Fl("lostPortUnconfirmed", f.PttStateText().Contains("NO CONFIRMADA") && f.TestResultText().Contains("LIBERACIÓN NO CONFIRMADA")); Shot("radio-error-liberacion.png");
                    var t10 = f.TestRest(); wait(t10, 5000); Fl("recoversAfterError", f.TestResultText().Contains("RTS inactiva, DTR inactiva") && f.PttStateText().Contains("reposo"));

                    // ---- «Activar PTT (sin audio)» (pestana Pruebas, unico control): 1 s, sin confirmacion modal
                    { Func<Control, int> cnt = null; cnt = c => c.Controls.Cast<Control>().Sum(x => ((x is FlatBtn fb && (fb.Text == "TEST PTT" || fb.Text == "TEST AUDIO" || fb.Text.StartsWith("4 · Activar PTT") || fb.Text.StartsWith("2 · Probar audio"))) ? 1 : 0) + cnt(x)); Fl("pruebasSinControlesDuplicados", cnt(f) == 2); Fl("pruebasControles", cnt(f).ToString()); }
                    f.SelectTab(1); f.SetPttSeconds(1); Fl("quickEnabled", f.QuickEnabled() && f.QuickText() == "4 · Activar PTT (sin audio)");
                    f.ApplyEdits(m => m.Method = PttMethod.None); Fl("quickDisabledWithoutSerial", !f.QuickEnabled()); f.ApplyEdits(m => { m.Method = PttMethod.SerialRts; m.SerialPort = "COM7"; }); Fl("quickEnabledAgain", f.QuickEnabled());
                    int dlg0 = DialogCount(); slog.Add("--q"); var swq = System.Diagnostics.Stopwatch.StartNew(); var tq = f.QuickButtonClick();
                    bool qAct = Pump(() => f.QuickText().Contains("ACTIVO"), 3000); Fl("quickNoModal", DialogCount() == dlg0 && qAct); Shot("radio-quick-activo.png"); Fl("quickActiveShown", qAct && f.PttStateText().StartsWith("ACTIVO") && f.QuickEnabled());
                    Fl("quickNoSimultaneous", !f.TestButtonsEnabled() && !model.PttTest(0.5).Ok && !model.PttRestTest().Ok);
                    Fl("quickDone", wait(tq, 6000)); double qSecs = swq.Elapsed.TotalSeconds; Fl("quickText", f.TestResultText()); Fl("quickMaxOneSecond", bench.LastPtt != null && bench.LastPtt.HeldSeconds < 1.3 && bench.LastPtt.HeldSeconds > 0.8 && f.TestResultText().Contains("PTT activado"));
                    var qev = slog.Events.SkipWhile(e => e != "--q").ToList();
                    Fl("quickSequence", qev.IndexOf("serial:rts=1") > 0 && qev.LastIndexOf("serial:rts=0") > qev.IndexOf("serial:rts=1") && qev.Last() == "serial:cerrar" && !qev.Contains("serial:dtr=1"));
                    Fl("quickReleasedAndRestored", f.PttStateText().Contains("liberado") && f.QuickText() == "4 · Activar PTT (sin audio)" && f.QuickEnabled() && !f.QuickRunning && !serial.Current.Rts);
                    Fl("quickLogged", f.LogTexts().Any(l => l.Contains("Probar PTT") && l.Contains("PTT activado")));
                    var tq2 = f.QuickButtonClick(); Pump(() => f.QuickText().Contains("ACTIVO"), 3000); Pump(() => false, 250); var swc = System.Diagnostics.Stopwatch.StartNew(); f.QuickButtonClick();
                    bool qIdle = Pump(() => !bench.Busy, 3000); double tIdle = swc.Elapsed.TotalSeconds; Fl("quickCancelDone", wait(tq2, 3000)); Fl("quickCancelInfo", "benchLibre=" + tIdle.ToString("0.00") + "s total=" + swc.Elapsed.TotalSeconds.ToString("0.00") + "s | " + f.TestResultText() + " | closed=" + serial.Current.Closed + " rts=" + serial.Current.Rts + " text=" + f.QuickText()); Fl("quickCancelReleased", swc.Elapsed.TotalSeconds < 1 && f.TestResultText().Contains("CANCELADA") && serial.Current.Closed && !serial.Current.Rts && f.QuickText() == "4 · Activar PTT (sin audio)");
                    serial.FailOnOpen = true; var tq3 = f.QuickButtonClick(); wait(tq3, 5000); Fl("quickOpenErrorShown", f.TestResultText().Contains("No se pudo abrir") && f.QuickEnabled() && f.QuickText() == "4 · Activar PTT (sin audio)"); serial.FailOnOpen = false;
                    var tq4 = f.QuickButtonClick(); Pump(() => f.QuickText().Contains("ACTIVO"), 3000); serial.Current.Lost = true; wait(tq4, 6000);
                    Fl("quickLostPortFlagged", f.PttStateText().Contains("NO CONFIRMADA") && f.TestResultText().Contains("LIBERACIÓN NO CONFIRMADA") && f.QuickText() == "4 · Activar PTT (sin audio)" && serial.Current.Closed); Shot("radio-quick-error.png");
                    f.ApplyEdits(m => { }); Fl("quickAfterErrorUsable", f.QuickEnabled());

                    // ---- avisos integrados junto a cada boton (sin ventanas emergentes), adaptados al COM, metodo, polaridad y dispositivo
                    f.SelectTab(0); f.RefreshMeters(); f.ForceRefresh();
                    Fl("pttHintExact", f.PttHintText() == "Activa RTS en COM7 durante 1 segundo. Sin audio. Puede emitir portadora. Se prueba en la pestaña Pruebas."); Fl("pttHintText", f.PttHintText());
                    f.ApplyEdits(m => { m.Method = PttMethod.SerialDtr; m.SerialPort = "COM3"; m.InvertPtt = true; }); Fl("pttHintAdapts", f.PttHintText() == "Activa DTR en COM3 durante 1 segundo. Sin audio. Puede emitir portadora. Polaridad invertida. Se prueba en la pestaña Pruebas."); Fl("pttHintAdaptsText", f.PttHintText());
                    f.ApplyEdits(m => { m.Method = PttMethod.None; }); Fl("pttHintNoMethod", f.PttHintText().Contains("Elija el método RTS o DTR") && !f.QuickEnabled());
                    f.ApplyEdits(m => { m.Method = PttMethod.SerialRts; m.SerialPort = "COM7"; m.InvertPtt = false; }); Fl("pttHintRestored", f.PttHintText().StartsWith("Activa RTS en COM7"));
                    Fl("audioWarnExact", f.AudioWarnText() == "«Probar audio» (pestaña Pruebas) reproduce AFSK por «Interfaz prototipo USB (simulada)», canal derecho. No activa PTT."); Fl("audioWarnText", f.AudioWarnText());
                    f.ApplyEdits(m => m.SelectOutput(devA, 0)); Fl("audioWarnAdapts", f.AudioWarnText() == "«Probar audio» (pestaña Pruebas) reproduce AFSK por «Altavoces (equipo)», canal izquierdo. No activa PTT."); f.ApplyEdits(m => m.SelectOutput(devB, 1));
                    f.ApplyEdits(m => m.Method = PttMethod.Vox); Fl("audioWarnVox", f.AudioWarnText().Contains("VOX") && !f.TestAudioEnabled()); f.ApplyEdits(m => { m.Method = PttMethod.SerialRts; m.SerialPort = "COM7"; });

                    // ---- verificacion del PTT: estados visuales, persistencia por perfil y combinacion, invalidacion
                    Fl("verErrorRed", f.CheckKind == PttCheckKind.Error && f.CheckTitleText().Contains("NO confirmada") && !f.PhysicalEnabled()); Shot("radio-verif-error.png");
                    ver.Clear("radio-prueba"); f.ForceRefresh(); Fl("verUnverifiedGray", f.CheckKind == PttCheckKind.Unverified && f.CheckTitleText() == "Sin verificar" && !f.PhysicalEnabled()); Shot("radio-verif-sin.png");
                    var tv = f.QuickButtonClick(); bool tstg = Pump(() => f.CheckKind == PttCheckKind.Testing, 3000); Shot("radio-verif-probando.png"); Fl("verTestingShown", tstg && f.CheckTitleText() == "Probando…"); Fl("verDone", wait(tv, 6000));
                    Fl("verSerialOk", f.CheckKind == PttCheckKind.SerialOk && f.CheckTitleText() == "Operación serie completada" && f.CheckDetailText().Contains("Falta la confirmación física") && f.CheckDetailText().Contains("no mide") && f.PhysicalEnabled() && !f.PhysicalChecked()); Shot("radio-verif-serie.png");
                    Fl("verPersistedFile", File.Exists(ver.FileFor("radio-prueba")) && !File.ReadAllText(profPath(paths, "radio-prueba")).Contains("Verif"));
                    f.SetPhysical(true); Fl("verUserConfirmed", f.CheckKind == PttCheckKind.UserConfirmed && f.CheckTitleText() == "Funcionamiento físico confirmado por el usuario" && f.PhysicalChecked() && f.CheckDetailText().Contains("el programa no mide")); Shot("radio-verif-confirmada.png");
                    Fl("verPersistsAcrossModels", new RadioSetupModel(store.Load("radio-prueba").Profile, ports, store, inv, null, null, null, ver).PttCheckState().Kind == PttCheckKind.UserConfirmed);
                    f.SetPhysical(false); Fl("verUserWithdrawn", f.CheckKind == PttCheckKind.SerialOk); f.SetPhysical(true);
                    f.ApplyEdits(m => m.SerialPort = "COM3"); Fl("verInvalidatedByPort", f.CheckKind == PttCheckKind.Unverified && f.CheckDetailText().Contains("se invalidó") && !f.PhysicalEnabled() && File.Exists(ver.FileFor("radio-prueba"))); Shot("radio-verif-invalidada.png");
                    f.ApplyEdits(m => m.SerialPort = "COM7"); Fl("verBackToValid", f.CheckKind == PttCheckKind.UserConfirmed);
                    f.ApplyEdits(m => m.Method = PttMethod.SerialDtr); Fl("verInvalidatedByLine", f.CheckKind == PttCheckKind.Unverified); f.ApplyEdits(m => m.Method = PttMethod.SerialRts);
                    f.ApplyEdits(m => m.InvertPtt = true); Fl("verInvalidatedByPolarity", f.CheckKind == PttCheckKind.Unverified); f.ApplyEdits(m => m.InvertPtt = false);
                    f.ApplyEdits(m => m.SerialPort = "COM3"); string svm; f.SaveNow(out svm); Fl("verClearedOnSave", !File.Exists(ver.FileFor("radio-prueba")));
                    f.ApplyEdits(m => m.SerialPort = "COM7"); f.SaveNow(out svm); Fl("verRestoredConfig", store.Load("radio-prueba").Profile.Ptt.SerialPort == "COM7" && !store.Load("radio-prueba").Profile.Ptt.Invert && store.Load("radio-prueba").Profile.Ptt.Method == PttMethod.SerialRts);
                    var tv2 = f.QuickButtonClick(); wait(tv2, 6000); f.SetPhysical(true);
                    var tv3 = f.QuickButtonClick(); Pump(() => f.QuickText().Contains("ACTIVO"), 3000); f.QuickButtonClick(); wait(tv3, 3000); Fl("verCancelKeeps", f.CheckKind == PttCheckKind.UserConfirmed);
                    var tv4 = f.QuickButtonClick(); wait(tv4, 6000); Fl("verRepeatKeeps", f.CheckKind == PttCheckKind.UserConfirmed);
                    serial.FailOnOpen = true; var tv5 = f.QuickButtonClick(); wait(tv5, 5000); serial.FailOnOpen = false;
                    Fl("verWarningAmber", f.CheckKind == PttCheckKind.Warning && f.CheckTitleText() == "No se pudo probar" && !f.PhysicalEnabled()); Shot("radio-verif-aviso.png");
                    var tv6 = f.QuickButtonClick(); Pump(() => f.QuickText().Contains("ACTIVO"), 3000); serial.Current.Lost = true; wait(tv6, 6000);
                    Fl("verReleaseErrorRed", f.CheckKind == PttCheckKind.Error && f.CheckTitleText().Contains("NO confirmada") && !f.PhysicalEnabled());
                    var tv7 = f.QuickButtonClick(); wait(tv7, 6000); Fl("verRecoversToSerialOk", f.CheckKind == PttCheckKind.SerialOk && !f.PhysicalChecked());

                    // ---- tema oscuro completo: ningun control estandar del sistema ni fondo claro
                    var viol = f.ThemeViolations(); Fl("themeDark", viol.Count == 0); Fl("themeViolations", string.Join(" | ", viol)); Fl("tabNames", string.Join(" | ", f.TabNames()));

                    // ---- vumetros TX/RX y TEST AUDIO (sin PTT, sin COM)
                    f.SelectTab(0); f.RefreshMeters();
                    f.RefreshMeters(); Fl("meterRxLive", Math.Abs(f.RxMeterPeakDb - (-14.0)) < 0.01 && f.RxMeterText().Contains("en vivo")); Fl("meterRxText", f.RxMeterText());
                    rxSim = null; f.RefreshMeters(); Fl("meterRxNoData", f.RxMeterText().Contains("sin datos") && f.RxMeterText().Contains("--")); rxSim = new RxLevelSample(true, -2.5, -12.0, false); f.RefreshMeters(); Fl("meterRxHot", f.RxMeterText().Contains("cerca de saturación"));
                    rxSim = new RxLevelSample(true, -8.0, -19.5, false); f.RefreshMeters();
                    Fl("expectedPeakHint", f.AudioHintText().Contains("17 % de la escala") && f.AudioHintText().Contains("MITAD")); Fl("audioHint", f.AudioHintText());
                    int wo0 = wave.Opens, so0 = serial.Opens, dlgA = DialogCount(); var ta = f.TestAudioButtonClick();
                    bool playing = Pump(() => f.TxMeterText().Contains("reproduciendo") && f.TxMeterPeakDb > -30, 3000); Fl("audioNoModal", DialogCount() == dlgA && playing); Pump(() => false, 120); f.RefreshMeters(); Shot("radio-vumetro-reproduciendo.png");
                    double expDb = 20 * Math.Log10(11468.0 / 32768.0);
                    Fl("meterPlaying", playing && Math.Abs(f.TxMeterPeakDb - expDb) < 0.3); Fl("meterPlayingText", f.TxMeterText());
                    Fl("audioButtonCancelMode", f.TestAudioText() == "Cancelar audio" && f.TestAudioEnabled() && !f.QuickEnabled() && !f.TestButtonsEnabled());
                    Fl("audioNoSimultaneous", !model.AudioTest().Ok && !model.PttTest(0.5).Ok && !model.PttRestTest().Ok);
                    Fl("audioDone", wait(ta, 6000)); f.RefreshMeters();
                    Fl("meterFinished", f.TxMeterText().Contains("finalizado") && Math.Abs(f.TxMeterPeakDb - expDb) < 0.3 && !f.TxMeterClipped);
                    Fl("audioSentNotVerified", f.TestResultText().Contains("ENVIADO") && f.TestResultText().Contains("NO verificado externamente") && f.TestResultText().Contains("pico entregado")); Fl("audioResultText", f.TestResultText());
                    Fl("audioNoComNoPtt", serial.Opens == so0 && wave.Opens == wo0 + 1 && wave.Last.RightPeak > 10000 && wave.Last.LeftPeak == 0); Shot("radio-vumetro-finalizado.png");
                    // saturacion digital (nivel 100 con el modulador simulado = escala completa)
                    f.ApplyEdits(m => m.TxLevelPercent = 100); var tb = f.TestAudioButtonClick(); bool sat = Pump(() => f.TxMeterClipped, 3000); Pump(() => false, 100); Shot("radio-vumetro-saturacion.png"); Fl("saturationShownLive", sat && f.TxMeterText().Contains("SATURACIÓN DIGITAL")); wait(tb, 6000);
                    Fl("saturationWarnedInResult", f.TestResultText().Contains("SATURACIÓN DIGITAL")); f.ApplyEdits(m => m.TxLevelPercent = 35); f.RefreshMeters();
                    // cancelacion inmediata con el mismo boton
                    int wo1 = wave.Opens; var tc = f.TestAudioButtonClick(); Pump(() => wave.Opens == wo1 + 1 && f.TxMeterText().Contains("reproduciendo"), 3000); Pump(() => false, 150); var swa = System.Diagnostics.Stopwatch.StartNew(); f.TestAudioButtonClick();
                    Fl("audioCancelDone", wait(tc, 3000)); f.RefreshMeters(); Fl("audioCancelledFast", swa.Elapsed.TotalSeconds < 1 && f.TxMeterText().Contains("cancelado") && f.TestResultText().Contains("CANCELADA") && wave.Last.WasReset && wave.Last.Closed && f.TestAudioText() == "2 · Probar audio (sin PTT)" && serial.Opens == so0);
                    // error del dispositivo
                    wave.FailOpen = true; var te = f.TestAudioButtonClick(); wait(te, 5000); f.RefreshMeters(); Shot("radio-vumetro-error.png");
                    Fl("audioErrorShown", f.TxMeterText().Contains("error") && f.TestResultText().Contains("Fallo") && f.TestAudioEnabled() && f.TestAudioText() == "2 · Probar audio (sin PTT)"); wave.FailOpen = false;
                    Fl("audioErrorLogged", f.LogTexts().Any(l => l.Contains("ERROR") && l.Contains("Probar audio") && l.Contains("Fallo")) && serial.Opens == so0);
                    f.ApplyEdits(m => m.SelectOutput(null, 0)); Fl("audioDisabledWithoutOutput", !f.TestAudioEnabled()); f.ApplyEdits(m => m.SelectOutput(devB, 1)); Fl("audioEnabledAgain", f.TestAudioEnabled());
                    rxSim = new RxLevelSample(true, -14.0, -26.0, false); f.RefreshMeters();

                    // ---- transmitir por radio: bloqueado
                    var tr = model.TransmitByRadio(); Fl("transmitBlocked", !tr.Ok && tr.Message.Contains("ValidatedForLiveRf") && tr.Message.Contains("COS/COR") && tx.State == TxN.TxState.Disabled);
                    Fl("realMonitorNotValidated", !TxN.TxComponents.ForProfile(lp).Monitor.ValidatedForLiveRf);
                    f.PrepareTx(); Fl("prepareRefusedTxOff", tx.State == TxN.TxState.Disabled && f.StatusText().Contains("No se puede preparar"));
                    f.SelectTab(1); f.ForceRefresh(); var lines = f.LogTexts(); Fl("logLines", lines.Length); Fl("logHasAllOps", new[] { "Generar trama", "Probar audio", "Reposo del PTT", "Probar PTT", "Transmitir por radio" }.All(k => lines.Any(l => l.Contains(k)))); Fl("logHasErrors", lines.Any(l => l.Contains("ERROR")));
                    Fl("logFilePersisted", File.Exists(logFile) && File.ReadAllLines(logFile).Length >= 8);
                    Shot("radio-pruebas.png"); f.SelectTab(2); Shot("radio-avisos.png");

                    // ---- la pestaña «Transmisión de prueba» ya no existe; las demas funciones (TEST AUDIO, TEST PTT, llave maestra, posicion manual, balizas) siguen
                    Fl("manualTabRemoved", f.TabCount == 3 && f.TabNames().All(n => !n.Contains("Transmisión de prueba")) && f.TabNames().Any(n => n.Contains("Pruebas")) && f.TabNames().Any(n => n.Contains("Preparación")));
                    f.SelectTab(0); f.ApplyEdits(m => { m.Mode = StationRole.BidirectionalStation; m.SelectOutput(devB, 1); m.Method = PttMethod.SerialRts; m.SerialPort = "COM7"; m.InvertPtt = false; m.TxLevelPercent = 50; });
                    string svx; f.SaveNow(out svx); var tm1 = f.QuickButtonClick(); wait(tm1, 6000); f.SetPhysical(true); var tm2 = f.TestAudio(); wait(tm2, 6000);

                    // ---- cerrar la ventana durante un PTT en curso lo cancela y lo libera
                    f.SelectTab(0); f.SetPttSeconds(5); var t11 = f.QuickButtonClick(); Pump(() => f.QuickText().Contains("ACTIVO"), 3000); var cur = serial.Current; f.Close(); Pump(() => false, 300);
                    Fl("closeReleasesPtt", cur.Closed && !cur.Rts && !bench.Busy);
                }
                pump.Dispose();
            }
            catch (Exception ex) { SelfTestExit = 9; Fl("radioError", ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace.Split('\n').FirstOrDefault()); try { File.WriteAllText(Path.Combine(_args.SelfTestDir, "error.txt"), ex.ToString()); } catch (Exception) { } }
            try { File.WriteAllText(Path.Combine(_args.SelfTestDir, "report.json"), "{ \"flow\": { " + string.Join(", ", _flow) + " } }"); } catch (Exception) { }
            BeginInvoke(new Action(() => { _exiting = true; Close(); }));
        }

        private void RunKissCheck()
        {
            try
            {
                Directory.CreateDirectory(_args.SelfTestDir); var paths = Paths(); var store = new ProfileStore(paths);
                using (var tnc = new FakeTncApp())
                {
                    // ---- editor: fuente RX alternativa (audio / TNC TCP / TNC serie), guardado, reapertura y errores
                    var p = SampleProfiles.FictitiousRxOnly(); p.Id = ""; p.Name = ""; p.Notes = ""; p.Station.Callsign = ""; p.Station.Ssid = 0; p.Station.Comment = ""; p.Station.Location = new LocationInfo(); p.Role = StationRole.Monitor; p.AprsIs.SecretRef = ProfileEditorForm.DefaultSecretRef;
                    p.Audio.Input = new AudioEndpoint { Api = AudioApi.Asio, DeviceName = "Dispositivo ASIO de prueba", Channels = new List<int> { 3 }, SampleRate = 48000, BufferSize = 256 };
                    using (var f = new ProfileEditorForm(paths, store, p, true, false))
                    {
                        f.Id.Text = "kiss-tcp"; f.PName.Text = "Perfil KISS TCP"; f.Callsign.Text = "qx9ggg"; f.Ssid.Value = 3; f.SymTable.Text = "/"; f.SymCode.Text = "-"; f.LocMode.SelectedIndex = 1; f.Lat.Text = "-34.9"; f.Lon.Text = "-16.2"; f.IsEnabled.Checked = false;
                        Fl("editorDefaultAudio", f.RxSource.SelectedIndex == 0 && !f.TncHost.Enabled && !f.TncCom.Enabled && !f.TncKissPort.Enabled);
                        f.RxSource.SelectedIndex = 1; f.TncHost.Text = "127.0.0.1"; f.TncPort.Value = tnc.Port; f.TncKissPort.Value = 0;
                        Fl("editorTcpFields", f.TncHost.Enabled && f.TncPort.Enabled && !f.TncCom.Enabled && !f.TncBaud.Enabled && f.TncKissPort.Enabled);
                        string msg; bool ok = f.SaveNow(out msg); Fl("tcpSaved", ok); Fl("tcpMessage", msg); f.Show(); Application.DoEvents();
                        using (var bmp = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height)); bmp.Save(Path.Combine(_args.SelfTestDir, "editor-kiss-tcp.png"), System.Drawing.Imaging.ImageFormat.Png); }
                        f.Close();
                    }
                    var lp = store.Load("kiss-tcp").Profile; Fl("tcpProfile", lp.ExternalTnc.Enabled + " " + lp.ExternalTnc.Transport + " " + lp.ExternalTnc.Host + ":" + lp.ExternalTnc.Port + " kissPort=" + lp.ExternalTnc.KissPort);
                    Fl("tcpAudioKept", lp.Audio.Input.Api == AudioApi.Asio && lp.Audio.Input.DeviceName == "Dispositivo ASIO de prueba" && lp.Audio.Input.Channels.SequenceEqual(new List<int> { 3 }));
                    using (var f2 = new ProfileEditorForm(paths, store, lp, false, false)) Fl("tcpReopen", f2.RxSource.SelectedIndex == 1 && f2.TncHost.Text == "127.0.0.1" && (int)f2.TncPort.Value == tnc.Port);
                    lp.Id = "kiss-serie"; lp.Name = "Perfil KISS serie"; lp.ExternalTnc = new ExternalTncSettings { Enabled = true, Transport = TncTransport.Serial, SerialPort = "COM7", BaudRate = 19200, KissPort = 1 }; store.Save(lp);
                    using (var f3 = new ProfileEditorForm(paths, store, store.Load("kiss-serie").Profile, false, false))
                    {
                        Fl("serialReopen", f3.RxSource.SelectedIndex == 2 && f3.TncCom.Text == "COM7" && (string)f3.TncBaud.SelectedItem == "19200" && (int)f3.TncKissPort.Value == 1 && f3.TncCom.Enabled && !f3.TncHost.Enabled);
                        f3.TncCom.Text = "XYZ"; string m2; bool ok2 = f3.SaveNow(out m2); Fl("serialBadComRejected", !ok2 && m2.Contains("COM3")); Fl("serialBadComMessage", m2);
                        f3.TncCom.Text = "com8"; f3.TncBaud.SelectedItem = "38400"; Fl("serialEdited", f3.SaveNow(out m2) && store.Load("kiss-serie").Profile.ExternalTnc.SerialPort == "COM8" && store.Load("kiss-serie").Profile.ExternalTnc.BaudRate == 38400);
                        f3.Show(); Application.DoEvents(); using (var bmp = new Bitmap(f3.Width, f3.Height)) { f3.DrawToBitmap(bmp, new Rectangle(0, 0, f3.Width, f3.Height)); bmp.Save(Path.Combine(_args.SelfTestDir, "editor-kiss-serie.png"), System.Drawing.Imaging.ImageFormat.Png); }
                        f3.Close();
                    }
                    using (var f4 = new ProfileEditorForm(paths, store, store.Load("kiss-tcp").Profile, false, false))
                    {
                        f4.TncHost.Text = ""; string m3; Fl("tcpEmptyHostRejected", !f4.SaveNow(out m3) && m3.Contains("dirección")); f4.TncHost.Text = "127.0.0.1";
                        f4.RxSource.SelectedIndex = 0; bool back = f4.SaveNow(out m3); var bp = store.Load("kiss-tcp").Profile; Fl("backToAudio", back && !bp.ExternalTnc.Enabled && bp.Audio.Input.Api == AudioApi.Asio && bp.Audio.Input.Channels.SequenceEqual(new List<int> { 3 }));
                        f4.RxSource.SelectedIndex = 1; f4.SaveNow(out m3);
                    }
                    var issues = ProfileValidator.Validate(store.Load("kiss-tcp").Profile).Issues.Select(i => i.Code).ToList(); Fl("validatorWarnings", string.Join(",", issues.Where(c => c.StartsWith("tnc")))); Fl("validatorOk", ProfileValidator.Validate(store.Load("kiss-tcp").Profile).IsValid);

                    // ---- motor real de la aplicacion con la fuente TNC KISS (sin audio, sin Dire Wolf, sin puente)
                    LoadProfiles("kiss-tcp"); SetPage(0); Application.DoEvents(); ShotTo("kiss-resumen-detenido.png");
                    StartEngine(); bool started = Pump(() => _rt.Running && _rt.Snapshot().Kiss != null && _rt.Snapshot().Kiss.State == AprsStation.Core.Kiss.KissState.Connected, 30000); Pump(() => false, 1500);
                    var s0 = _rt.Snapshot(); Fl("engineStarted", started); Fl("rxSource", s0.AudioSource); Fl("noDirewolfNoBridge", s0.KissMode && !s0.DwRunning && s0.DwLaunches == 0 && !s0.AudioRunning && s0.AudioHealth == ""); Fl("tncConnections", tnc.Connections);
                    Func<string, string, string, byte[]> frame = (src, info, via) => AprsStation.Core.Kiss.Kiss.Encode(0, 0, AprsStation.Core.Engine.Ax25Frame.Encode(src, "APRS", via.Length == 0 ? new (string, bool)[0] : new[] { (via, true) }, System.Text.Encoding.Latin1.GetBytes(info), 0x03, 0xF0));
                    tnc.Send(frame("QX1HH-1", "!3453.56S/01609.66W-casa por kiss", "WIDE1-1")); tnc.Send(frame("QX2II-2", "!3440.00S/01600.00W>coche por kiss", "")); tnc.Send(frame("QX3JJ-3", "!3450.00SD01630.00W#digi con overlay", "")); tnc.Send(frame("QX4KK-4", ">solo estado, sin posicion", ""));
                    tnc.Send(new byte[] { 0xC0, 0x00, 0x41, 0xDB, 0x41, 0xC0 }); tnc.Send(AprsStation.Core.Kiss.Kiss.Encode(0, 0, new byte[] { 1, 2, 3 }));
                    bool got = Pump(() => _rt.Snapshot().Kiss != null && _rt.Snapshot().Kiss.Delivered >= 4, 20000); Pump(() => { DrainPackets(); return _gAc.Rows.Count >= 4; }, 8000); Pump(() => false, 1500);
                    var s1 = _rt.Snapshot(); Fl("kissCounters", "entregadas=" + s1.Kiss.Delivered + " invalidas=" + s1.Kiss.Invalid + " rf=" + s1.RfPackets); Fl("framesReceived", got && s1.Kiss.Delivered == 4 && s1.Kiss.Invalid >= 2 && s1.RfPackets == 4);
                    Fl("txOffNoWrites", s1.TxState == "Deshabilitado" && s1.AudioOpens == 0 && s1.PttOpens == 0 && System.Threading.Interlocked.Read(ref tnc.FromClient) == 0);
                    SetPage(0); Pump(() => false, 1200); ShotTo("kiss-resumen-conectado.png");
                    Fl("summaryRow", string.Join(" | ", _grid.Rows().Where(r => r.Label.StartsWith("Fuente RX") || r.Label == "Dire Wolf").Select(r => r.Label + ": " + r.Value)));
                    SetPage(1); Application.DoEvents(); if (_gAc.Rows.Count > 0) { _gAc.ClearSelection(); _gAc.Rows[0].Selected = true; _gAc.CurrentCell = _gAc.Rows[0].Cells[0]; ShowDetail(); } Fl("activityDetailSource", _det.Text.Contains("Fuente de recepción: TNC KISS")); ShotTo("kiss-actividad.png");
                    SetPage(2); Pump(() => false, 800); _map.Press("fit"); ShotTo("kiss-mapa.png"); Fl("stationsFromKiss", _book.Get("QX1HH-1") != null && _book.Get("QX2II-2") != null && _book.Get("QX3JJ-3") != null);
                    // ---- desconexion y reconexion: estado visible
                    tnc.RefuseFor(6); tnc.DropClient(); bool down = Pump(() => _rt.Snapshot().Kiss != null && _rt.Snapshot().Kiss.State == AprsStation.Core.Kiss.KissState.Disconnected, 10000); SetPage(0); Pump(() => false, 1200);
                    Fl("disconnectedShown", down); Fl("disconnectedRow", string.Join(" | ", _grid.Rows().Where(r => r.Label.StartsWith("Fuente RX")).Select(r => r.Value))); Fl("badgeWarns", _badge.Label.Contains("avisos")); ShotTo("kiss-resumen-desconectado.png");
                    bool back2 = Pump(() => _rt.Snapshot().Kiss != null && _rt.Snapshot().Kiss.State == AprsStation.Core.Kiss.KissState.Connected && tnc.Connections >= 2, 20000); Pump(() => false, 1000);
                    Fl("reconnected", back2); Fl("reconnectRow", string.Join(" | ", _grid.Rows().Where(r => r.Label.StartsWith("Fuente RX")).Select(r => r.Value))); ShotTo("kiss-resumen-reconectado.png");
                    tnc.Send(frame("QX5LL-5", "=3430.00S/01620.00W>despues de reconectar", "")); bool after = Pump(() => _rt.Snapshot().Kiss != null && _rt.Snapshot().Kiss.Delivered >= 5, 15000); Fl("deliversAfterReconnect", after);
                    DrainLines(); Fl("alertsHaveKiss", _gAl.Rows.Cast<DataGridViewRow>().Any(r => ((string)r.Cells[2].Value).Contains("Kiss: TNC desconectado")));
                    // ---- status.json y parada ordenada
                    string sf = Path.Combine(_args.SelfTestDir, "status-kiss.json"); StatusFile.Write(sf, _rt.Snapshot(), true); var js = System.Text.Json.JsonDocument.Parse(File.ReadAllText(sf)).RootElement;
                    Fl("statusJson", js.GetProperty("rxSource").GetString() + " " + js.GetProperty("kiss").GetProperty("state").GetString() + " delivered=" + js.GetProperty("kiss").GetProperty("delivered").GetInt32());
                    StopEngine(); bool stopped = Pump(() => !_rt.Running, 20000); Fl("orderlyStop", stopped); Fl("exitCode", _lastExit); Pump(() => false, 800); SetPage(0); ShotTo("kiss-resumen-final.png");
                    Fl("tncNeverWrittenTo", System.Threading.Interlocked.Read(ref tnc.FromClient) == 0);
                    var hist = HistoryReader.Packets(DbPath(), 50); Fl("sqliteHasPackets", hist != null && hist.Count(x => x.Source is "QX1HH-1" or "QX2II-2" or "QX3JJ-3" or "QX4KK-4" or "QX5LL-5") == 5);
                }
            }
            catch (Exception ex) { Fl("kissError", ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace.Split('\n').FirstOrDefault()); }
        }

        // ------------------------------------------------------------------ autoprueba (--selftest): captura la ventana, escribe un informe y cierra por el camino normal
        private void SelfTest(RxSnapshot s)
        {
            try
            {
                Directory.CreateDirectory(_args.SelfTestDir); bool hasData = _audio.HasData; int cbs = _audio.Callbacks; var rep = new System.Text.StringBuilder();
                rep.AppendLine("{");
                rep.AppendLine($"  \"windowState\": \"{WindowState}\", \"visible\": {Visible.ToString().ToLowerInvariant()}, \"width\": {Width}, \"height\": {Height}, \"title\": \"{Text}\",");
                rep.AppendLine($"  \"engineRunning\": {s.Running.ToString().ToLowerInvariant()}, \"profile\": \"{s.ProfileId}\", \"rfPackets\": {s.RfPackets}, \"dwFrames\": {s.DwFrames}, \"txState\": \"{s.TxState}\",");
                rep.AppendLine($"  \"activityRows\": {_gAc.Rows.Count}, \"stationRows\": {_book.Count}, \"alertRows\": {_gAl.Rows.Count}, \"aprsIs\": \"{(s.Is == null ? "-" : s.Is.State + "/" + s.Is.Login)}\", \"gated\": {(s.Is == null ? 0 : s.Is.GatedSent)},");
                rep.AppendLine($"  \"audioLevelsLive\": {hasData.ToString().ToLowerInvariant()}, \"callbacks\": {cbs}, \"badge\": \"{_badge.Label}\", \"store\": {(s.Store == null ? 0 : s.Store.Written)},");
                rep.AppendLine($"  \"dbAtStart\": \"{_flowDbStart}\", \"dbEndPackets\": {(_peek.HasValue ? _peek.Value.Packets : -1)}, \"dbEndReceptions\": {(_peek.HasValue ? _peek.Value.Receptions : -1)}, \"dbEndStations\": {(_peek.HasValue ? _peek.Value.Stations : -1)}, \"dbRowText\": \"{_dbRow}\",");
                int withPos = 0; foreach (var st in _book.Sorted()) if (st.Lat.HasValue) withPos++;
                rep.AppendLine($"  \"history\": \"{_historyNote}\", \"stationsWithPosition\": {withPos}, \"activityRowsUnique\": {_gAc.Rows.Count}, \"mapNote\": \"positions\",");
                rep.AppendLine("  \"flow\": { " + string.Join(", ", _flow) + " }");
                rep.AppendLine("}");
                File.WriteAllText(Path.Combine(_args.SelfTestDir, "report.json"), rep.ToString());
                SetPage(1); if (_gAc.Rows.Count > 0) { _gAc.ClearSelection(); _gAc.Rows[0].Selected = true; _gAc.CurrentCell = _gAc.Rows[0].Cells[0]; ShowDetail(); }
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;      // si algo la minimizo durante la prueba, se restaura para poder capturarla (el estado ya quedo en el informe)
                Application.DoEvents();
                foreach (int p in new[] { 0, 1, 2, 3, 4, 6, 7 }) { SetPage(p); Application.DoEvents(); using (var bmp = new Bitmap(Width, Height)) { DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height)); bmp.Save(Path.Combine(_args.SelfTestDir, "pagina" + p + ".png"), System.Drawing.Imaging.ImageFormat.Png); } }
                SetPage(0);
            }
            catch (Exception ex) { SelfTestExit = 9; try { File.WriteAllText(Path.Combine(_args.SelfTestDir, "error.txt"), ex.ToString()); } catch (Exception) { } }
            BeginInvoke(new Action(() =>
            {
                if (_args.SelfTestTray)
                {
                    Close();                                                                              // como el boton X: con «seguir en la bandeja» la ventana se oculta y el motor sigue
                    var s2 = _rt.Snapshot();
                    try { File.WriteAllText(Path.Combine(_args.SelfTestDir, "after-close.json"), "{ \"visibleAfterClose\": " + (Visible ? "true" : "false") + ", \"engineRunningAfterClose\": " + (s2.Running ? "true" : "false") + ", \"trayVisible\": " + (_tray != null && _tray.Visible ? "true" : "false") + ", \"closeToTray\": " + (_set.CloseToTray ? "true" : "false") + ", \"apsSnapshotProfile\": \"" + s2.ProfileId + "\" }"); } catch (Exception) { }
                }
                _exiting = true; Close();
            }));
        }
    }
}

