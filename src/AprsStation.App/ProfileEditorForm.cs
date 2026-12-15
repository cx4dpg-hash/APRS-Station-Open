// Ajustes del perfil (categorias Estacion, Radio y audio, APRS-IS y Transmision de la pantalla de Configuracion). Cada ajuste se edita en un solo lugar y el perfil se guarda completo, una sola vez.
// Usa el modelo, el validador y los almacenes ya desarrollados; el audio y el PTT salen de RadioSetupModel/AudioSetupModel. Los valores ocultos se conservan.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using AprsStation.Core.Audio;
using AprsStation.Core.Model;
using AprsStation.Core.Radio;
using AprsStation.Core.Storage;
using AprsStation.Core.Validation;

namespace AprsStation.App
{
    /// <summary>Controles y modelos de radio de un perfil (audio, PTT, pruebas). La aplicacion los crea con el controlador, el inventario y el banco de pruebas; <see cref="Dispose"/> los libera.</summary>
    internal sealed class RadioKit : IDisposable
    {
        public RadioSetupForm Screen; public AudioSetupModel Audio; public Action Release;
        public RadioKit(RadioSetupForm screen, AudioSetupModel audio = null, Action release = null) { Screen = screen; Audio = audio; Release = release; }
        public void Dispose()
        {
            try { Screen.ReleaseBench(); Screen.Dispose(); } finally { if (Release != null) Release(); }
        }
    }

    internal sealed partial class ProfileEditorForm : Form
    {
        public const string DefaultSecretRef = "aprsis-passcode";
        public const string BeaconId = "is-pos", RfBeaconId = "rf-pos";
        public const int Station = 0, Radio = 1, AprsIsSection = 2, Transmission = 3;
        public static readonly string[] SectionNames = { "Estación", "Radio y audio", "APRS-IS", "Transmisión" };

        private readonly AppPaths _paths; private readonly ProfileStore _store; private readonly DpapiSecretStore _secrets; private bool _isNew, _readOnly; private Profile _profile;
        private readonly Func<Profile, RadioKit> _radioFactory; private RadioKit _kit;

        // ---- identidad
        internal readonly ThemedInput Id = SettingsUi.Input(220, 40), PName = SettingsUi.Input(320, 64), Callsign = SettingsUi.Input(110, 6), Comment = SettingsUi.Input(420, 43);
        internal readonly ThemedNumber Ssid = SettingsUi.Number(0, 15, 56);
        internal readonly ThemedInput SymTable = SettingsUi.Input(34, 1), SymCode = SettingsUi.Input(34, 1);
        private readonly Label _callPreview = SettingsUi.Value(), _caps = SettingsUi.Value(), _symName = SettingsUi.Value(), _symSuggest = SettingsUi.Hint(""), _modeNeeds = SettingsUi.Hint("");
        private readonly SymbolTile _symNow = new SymbolTile { Compact = true, Size = new Size(T.S(40), T.S(34)) };
        private readonly FlatBtn _symChange = SettingsUi.Button("Cambiar…"), _symAll = SettingsUi.Button("Todos los símbolos ▸"), _stationAdv = SettingsUi.Button("Opciones avanzadas ▸");
        private readonly Panel _modeHost = new Panel { Size = new Size(T.S(300), T.S(26)) };
        private FlowLayoutPanel _gallery, _allGrid; private readonly List<SymbolTile> _tiles = new List<SymbolTile>();
        private readonly ThemedChoice _allTable = SettingsUi.Choice(200, "Tabla primaria  /", "Tabla alternativa  \\"); private readonly ThemedInput _allOverlay = SettingsUi.Input(34, 1);
        // ---- ubicacion
        internal readonly ThemedChoice LocMode = SettingsUi.Choice(220, "Sin ubicación", "Fija", "GPS (puerto serie)"), GpsBaud = SettingsUi.Choice(100, Bauds), _gpsPorts = SettingsUi.Choice(180);
        internal readonly ThemedInput Lat = SettingsUi.Input(120, 20), Lon = SettingsUi.Input(120, 20), Alt = SettingsUi.Input(90, 12), GpsPort = SettingsUi.Input(80, 6);
        internal readonly ThemedNumber Ambiguity = SettingsUi.Number(0, 4, 56);
        // ---- fuente de recepcion: audio (Dire Wolf) o TNC KISS por TCP / serie. Son ALTERNATIVAS: no se reciben a la vez.
        internal readonly ThemedChoice RxSource = SettingsUi.Choice(260, "Audio (Dire Wolf)", "TNC KISS por TCP", "TNC KISS por puerto serie"), TncBaud = SettingsUi.Choice(100, Bauds);
        private readonly ThemedChoice _tncPorts = SettingsUi.Choice(180);
        internal readonly ThemedInput TncCom = SettingsUi.Input(80, 6), TncHost = SettingsUi.Input(220, 255);
        internal readonly ThemedNumber TncPort = SettingsUi.Number(1, 65535, 90), TncKissPort = SettingsUi.Number(0, 15, 56);
        // ---- APRS-IS
        internal readonly ThemedCheck IsEnabled = SettingsUi.Check("Conectar a APRS-IS (red de Internet APRS)");
        internal readonly ThemedInput Host = SettingsUi.Input(260, 255), Filter = SettingsUi.Input(420, 200), Passcode = SettingsUi.Input(120, 8);
        internal readonly ThemedNumber Port = SettingsUi.Number(1, 65535, 90);
        private readonly Label _passState = SettingsUi.Hint(""), _gateState = SettingsUi.Value();
        private readonly FlatBtn _savePass = SettingsUi.Button("Guardar passcode"), _delPass = SettingsUi.Button("Quitar passcode"), _isAdv = SettingsUi.Button("Opciones avanzadas ▸");
        // ---- balizas (BeaconOn / BeaconMin = APRS-IS)
        internal readonly ThemedCheck RfOn = SettingsUi.Check("Emitir la baliza de posición por radio (RF)"), BeaconOn = SettingsUi.Check("Publicar la baliza de posición en APRS-IS (Internet)");
        internal readonly ThemedNumber RfMin = SettingsUi.Number(10, 1440), BeaconMin = SettingsUi.Number(10, 1440), RfDelay = SettingsUi.Number(0, 3600), IsDelay = SettingsUi.Number(0, 3600);
        internal readonly ThemedInput RfText = SettingsUi.Input(420, 43), IsText = SettingsUi.Input(420, 43), RfVia = SettingsUi.Input(220, 80);
        private readonly Label _txState = SettingsUi.Value(), _otherBeacons = SettingsUi.Hint("", false), _digiState = SettingsUi.Value();
        private readonly FlatBtn _openTx = SettingsUi.Button("Abrir el panel de transmisión"), _txAdv = SettingsUi.Button("Opciones avanzadas ▸");

        private static string[] Bauds { get { return new[] { "1200", "2400", "4800", "9600", "19200", "38400", "57600", "115200" }; } }

        // ---- marco
        private readonly Panel _body = new Panel { Dock = DockStyle.Fill, BackColor = T.Panel };
        private readonly Control[] _pages = new Control[4];
        private readonly Label _title = new Label { AutoSize = false, Font = T.Title, ForeColor = T.Text, Dock = DockStyle.Left, Width = T.S(200), TextAlign = ContentAlignment.MiddleLeft }, _who = new Label { AutoSize = false, Font = T.Ui, ForeColor = T.Muted, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true };
        private readonly Label _status = new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = T.Small, ForeColor = T.Muted };
        private readonly FlatBtn _summary = SettingsUi.Button("Sin avisos"), _save = SettingsUi.Button("Guardar", 110), _discard = SettingsUi.Button("Descartar", 100);
        private readonly ListBox _issues = new ListBox { IntegralHeight = false, Dock = DockStyle.Bottom, Height = T.S(96), Visible = false, BorderStyle = BorderStyle.None, BackColor = T.Track, ForeColor = T.Text, Font = T.Small, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = T.S(19) };
        private readonly List<int> _issueSection = new List<int>(); private readonly List<SettingRow> _rows = new List<SettingRow>(); private readonly ToolTip _tip = new ToolTip();
        private FlowLayoutPanel _stationPage, _radioRx, _radioTx, _radioTests, _txLimits, _igateHost; private ThemedTabs _radioTabs; private Control _profileHost;
        private SettingRow _rMode, _rLat, _rLon, _rAlt, _rGps, _rAmb, _rTncHost, _rTncCom, _rKiss, _rHost, _rPass, _rIgate, _rIgatePer, _rFilter, _rRfMin, _rRfText, _rRfVia, _rRfDelay, _rIsMin, _rIsText, _rIsDelay, _rId, _rTable, _rQuiet;
        private Control _gpsNote, _tncNote, _fixedNote, _igateHint, _idNote, _filterNote, _beaconNote, _audioRxHost, _audioNote; private Control[] _rxOwn = new Control[0];
        private readonly System.Windows.Forms.Timer _debounce = new System.Windows.Forms.Timer { Interval = 350 };
        private bool _loading, _showAll, _stationAdvOpen, _isAdvOpen, _txAdvOpen, _galleryOpen, _allOpen;
        private string _snapshot = "", _loadedLat = "", _loadedLon = "", _loadedAlt = ""; private int _loadedLoc, _loadedRx, _section; private bool _nameTouched;
        private Func<Action<Profile>, (bool Ok, string Message)> _live;

        public string SavedId { get; private set; }
        /// <summary>Se guardo el perfil (identificador).</summary>
        public event Action<string> ProfileWritten;
        /// <summary>Cambiaron los avisos: errores y avisos por seccion.</summary>
        public event Action<int[], int[]> IssuesChanged;
        /// <summary>El usuario pulso un aviso: la pantalla anfitriona marca la categoria correspondiente.</summary>
        public event Action<int> SectionRequested;
        public event Action OpenTxPanel;
        /// <summary>Con el motor en marcha: aplica en vivo las preferencias de transmision (balizas, reenvio APRS-IS → radio y silencio). null = no disponible.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden), System.ComponentModel.Browsable(false)]
        public Func<Action<Profile>, (bool Ok, string Message)> LiveApply { get { return _live; } set { _live = value; Review(); } }

        public ProfileEditorForm(AppPaths paths, ProfileStore store, Profile profile, bool isNew, bool readOnly, Func<Profile, RadioKit> radioFactory = null)
        {
            _paths = paths; _store = store; _profile = profile; _isNew = isNew; _readOnly = readOnly; _secrets = new DpapiSecretStore(paths);
            _radioFactory = radioFactory ?? (p => new RadioKit(new RadioSetupForm(new RadioSetupModel(p, new RegistryComPortEnumerator(), store))));
            Text = "Configuración del perfil"; AutoScaleMode = AutoScaleMode.None; Font = T.Ui; BackColor = T.Panel; ForeColor = T.Text; ClientSize = new Size(T.S(760), Math.Min(T.S(660), Screen.PrimaryScreen.WorkingArea.Height - T.S(70)));
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; MaximizeBox = false; MinimizeBox = false;
            Passcode.UseSystemPasswordChar = true; Callsign.Casing = CharacterCasing.Upper;
            FillPorts(_gpsPorts); FillPorts(_tncPorts);
            BuildFrame(); BuildStation(); BuildRadio(); BuildAprsIs(); BuildTransmission(); SelectSection(Station);
            foreach (var page in new[] { _pages[Station], _pages[AprsIsSection], _pages[Transmission] }) Remember(page); Remember(_gallery);
            Wire();
            LoadFrom(profile);
            DarkNative.TitleBar(this);
        }

        // ------------------------------------------------------------------ construccion
        private void BuildFrame()
        {
            var head = new Panel { Dock = DockStyle.Top, Height = T.S(40), BackColor = T.Panel, Padding = new Padding(T.S(18), T.S(4), T.S(18), 0) }; head.Controls.Add(_who); head.Controls.Add(_title);
            var foot = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = T.S(44), BackColor = T.Head, ColumnCount = 4, RowCount = 1, Padding = new Padding(T.S(14), T.S(5), T.S(14), T.S(5)) };
            foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            foot.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            foreach (var b in new[] { _summary, _discard, _save }) b.Anchor = AnchorStyles.Right;
            foot.Controls.Add(_status, 0, 0); foot.Controls.Add(_summary, 1, 0); foot.Controls.Add(_discard, 2, 0); foot.Controls.Add(_save, 3, 0);
            _save.Fill = T.Primary; _summary.Visible = false;
            _issues.DrawItem += (s, e) =>
            {
                if (e.Index < 0 || e.Index >= _issues.Items.Count) return; string t = (string)_issues.Items[e.Index];
                using (var b = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? T.Sel : T.Track)) e.Graphics.FillRectangle(b, e.Bounds);
                TextRenderer.DrawText(e.Graphics, t, _issues.Font, Rectangle.Inflate(e.Bounds, -T.S(18), 0), t.StartsWith("Error") ? T.Bad : T.Warn, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            _issues.SelectedIndexChanged += (s, e) => { int i = _issues.SelectedIndex; if (i >= 0 && i < _issueSection.Count) { SelectSection(_issueSection[i]); if (SectionRequested != null) SectionRequested(_issueSection[i]); } };
            _summary.Click += (s, e) => _issues.Visible = !_issues.Visible && _issues.Items.Count > 0;
            DarkNative.Scrollbars(_issues);
            Controls.Add(_body); Controls.Add(head); Controls.Add(_issues); Controls.Add(foot);
        }

        public void SelectSection(int i)
        {
            _section = Math.Max(0, Math.Min(3, i)); _title.Text = SectionNames[_section];
            for (int k = 0; k < 4; k++) if (_pages[k] != null) _pages[k].Visible = k == _section;
        }
        public int Section { get { return _section; } }
        /// <summary>Pestana de «Radio y audio»: 0 Recepcion, 1 PTT y salida de audio, 2 Pruebas.</summary>
        public void SelectRadioTab(int i) { _radioTabs.SelectedIndex = i; }

        /// <summary>Para las autopruebas: despliega la galeria de simbolos o las opciones avanzadas.</summary>
        internal void TestExpand(bool gallery, bool advanced) { _galleryOpen = gallery; _stationAdvOpen = _isAdvOpen = _txAdvOpen = advanced; UpdateVisibility(); }
        internal void TestScroll(int y) { var p = _pages[_section] as ScrollableControl; if (p != null) p.AutoScrollPosition = new Point(0, y); }

        private SettingRow Row(FlowLayoutPanel page, string label, string paths, params Control[] controls)
        {
            var r = new SettingRow(label, controls) { Paths = paths.Length == 0 ? new string[0] : paths.Split(',') }; _rows.Add(r); page.Controls.Add(r); return r;
        }
        private static Label Inline(string text) { return new Label { Text = text, AutoSize = true, ForeColor = T.Muted, Padding = new Padding(0, T.S(4), 0, 0) }; }
        private static FlowLayoutPanel Stack() { return new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) }; }

        /// <summary>Barra de gestion de perfiles (la pone la pantalla anfitriona al principio de «Estación»).</summary>
        public void SetProfileBar(Control bar)
        {
            if (_profileHost != null) _stationPage.Controls.Remove(_profileHost);
            _profileHost = new SettingRow("Perfil activo", bar); _stationPage.Controls.Add(_profileHost); _stationPage.Controls.SetChildIndex(_profileHost, 0);
            _order[_stationPage] = new[] { _profileHost }.Concat(_order[_stationPage].Where(c => c.Parent == _stationPage && c != _profileHost)).ToArray();
        }

        private void AddPage(int i, Control c) { c.Dock = DockStyle.Fill; _pages[i] = c; _body.Controls.Add(c); }

        private void BuildStation()
        {
            var p = _stationPage = SettingsUi.Page(); AddPage(Station, p);
            p.Controls.Add(SettingsUi.Header("Identidad APRS"));
            _callPreview.Font = T.Big2;
            Row(p, "Indicativo y SSID", "station.callsign,station.ssid", Callsign, Inline("–"), Ssid, _callPreview);
            Row(p, "Nombre del perfil", "name", PName);
            _rMode = Row(p, "Función de la estación", "role", _modeHost);
            p.Controls.Add(_modeNeeds);
            Row(p, "Capacidades", "", _caps);
            Row(p, "Símbolo APRS", "station.symbol", _symNow, _symName, _symChange);
            p.Controls.Add(_symSuggest);
            _gallery = new FlowLayoutPanel { AutoSize = true, MaximumSize = new Size(SettingsUi.Width, 0), MinimumSize = new Size(SettingsUi.Width, 0), Margin = new Padding(0, 0, 0, T.S(4)) };
            foreach (var group in SymbolChoice.Catalog.GroupBy(x => x.Group))
            {
                var h = new Label { Text = group.Key, AutoSize = false, Size = new Size(SettingsUi.Width - T.S(8), T.S(20)), Font = T.SmallB, ForeColor = T.Muted, TextAlign = ContentAlignment.BottomLeft }; _gallery.Controls.Add(h); _gallery.SetFlowBreak(h, true);
                SymbolTile last = null;
                foreach (var s in group) { var t = Tile(new Size(T.S(170), T.S(36))); t.Set(s.Table, s.Code, s.Name); _gallery.Controls.Add(t); last = t; }
                if (last != null) _gallery.SetFlowBreak(last, true);
            }
            _gallery.Controls.Add(_symAll); _gallery.SetFlowBreak(_symAll, true);
            var allBar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) }; var ov = Inline("Carácter superpuesto (0-9, A-Z)"); ov.Margin = new Padding(T.S(10), T.S(2), T.S(6), 0); allBar.Controls.AddRange(new Control[] { _allTable, ov, _allOverlay });
            _allGrid = new FlowLayoutPanel { AutoSize = true, MaximumSize = new Size(SettingsUi.Width, 0), MinimumSize = new Size(SettingsUi.Width, 0), Margin = new Padding(0) };
            _allGrid.Controls.Add(allBar); _allGrid.SetFlowBreak(allBar, true); _gallery.Controls.Add(_allGrid);
            p.Controls.Add(_gallery);
            _rTable = Row(p, "Tabla y código", "station.symbol.table,station.symbol.code", SymTable, SymCode);
            Row(p, "Comentario APRS", "station.comment", Comment);

            p.Controls.Add(SettingsUi.Header("Ubicación"));
            Row(p, "Fuente de posición", "station.location.mode", LocMode);
            _rLat = Row(p, "Latitud (°, sur negativa)", "station.location.latitude", Lat);
            _rLon = Row(p, "Longitud (°, oeste negativa)", "station.location.longitude", Lon);
            _rAlt = Row(p, "Altitud (m, opcional)", "station.location.altitudeMeters", Alt);
            _rGps = Row(p, "Puerto del GPS", "gps.serialPort,gps.baudRate", GpsPort, _gpsPorts, Inline("Baudios"), GpsBaud);
            _gpsNote = SettingsUi.Hint("GPS NMEA 0183 de solo lectura. El puerto se abre al iniciar el motor. Solo se publica una posición válida y reciente (30 s)."); p.Controls.Add(_gpsNote);
            _fixedNote = SettingsUi.Hint("Sin ubicación no se pueden publicar balizas de posición."); p.Controls.Add(_fixedNote);
            p.Controls.Add(_stationAdv);
            _rAmb = Row(p, "Ambigüedad (0-4)", "station.location.ambiguity", Ambiguity);
            _rId = Row(p, "Identificador interno", "id", Id);
            _idNote = SettingsUi.Hint("Clave fija del perfil: da nombre a su archivo, a sus registros de Dire Wolf y a la comprobación del PTT. No es el nombre ni el indicativo, y no se cambia después de crearlo."); p.Controls.Add(_idNote);
        }

        private SymbolTile Tile(Size size)
        {
            var t = new SymbolTile { Size = size, Margin = new Padding(0, T.S(2), T.S(4), T.S(2)) };
            t.Click += (s, e) => { if (_readOnly) return; SymTable.Text = t.Table; SymCode.Text = t.Code; };
            _tiles.Add(t); return t;
        }

        private void FillAllGrid()
        {
            _allGrid.SuspendLayout();
            while (_allGrid.Controls.Count > 1) { var c = _allGrid.Controls[1]; _allGrid.Controls.RemoveAt(1); _tiles.Remove(c as SymbolTile); c.Dispose(); }
            bool alt = _allTable.SelectedIndex == 1; string ov = _allOverlay.Text.Trim().ToUpperInvariant(); string table = !alt ? "/" : Regex.IsMatch(ov, "^[0-9A-Z]$") ? ov : "\\"; _allOverlay.Enabled = alt;
            for (char c = '!'; c <= '~'; c++) { var t = Tile(new Size(T.S(38), T.S(34))); t.Compact = true; t.Set(table, c.ToString(), SymbolChoice.NameOf(table, c.ToString())); _allGrid.Controls.Add(t); }
            _allGrid.ResumeLayout(); MarkSymbol();
        }

        private void BuildRadio()
        {
            _radioTabs = new ThemedTabs(); AddPage(Radio, _radioTabs); _radioTabs.BackColor = T.Panel;
            _radioRx = SettingsUi.Page(); _radioTx = SettingsUi.Page(); _radioTests = SettingsUi.Page();
            foreach (var pair in new[] { ("Recepción", _radioRx), ("PTT y salida de audio", _radioTx), ("Pruebas", _radioTests) }) { var pg = _radioTabs.AddPage(pair.Item1); pg.BackColor = T.Panel; pg.Controls.Add(pair.Item2); }
            var first = new SettingRow("Fuente de recepción", RxSource) { Paths = new[] { "rx.enabled", "audio.input" } };
            _audioNote = SettingsUi.Hint("Dire Wolf decodifica el audio de la entrada elegida.");
            _rTncHost = new SettingRow("Dirección y puerto", TncHost, TncPort) { Paths = new[] { "externalTnc.host", "externalTnc.port" } };
            _rTncCom = new SettingRow("Puerto del TNC", TncCom, _tncPorts, Inline("Baudios"), TncBaud) { Paths = new[] { "externalTnc.serialPort", "externalTnc.baudRate" } };
            _rKiss = new SettingRow("Puerto KISS (0-15)", TncKissPort) { Paths = new[] { "externalTnc.kissPort" } };
            _tncNote = SettingsUi.Hint("APRS Station solo lee las tramas del TNC y nunca le envía nada. Con un TNC no se abre el audio ni Dire Wolf. Un TNC puede transmitir por su cuenta y esta aplicación no lo controla.");
            _rows.AddRange(new[] { first, _rTncHost, _rTncCom, _rKiss });
            _rxOwn = new Control[] { first, _audioNote, _rTncHost, _rTncCom, _rKiss, _tncNote };
        }

        /// <summary>Coloca en las paginas los controles de radio del perfil cargado (se recrean al guardar).</summary>
        private void AttachRadio()
        {
            if (_kit != null) { _kit.Dispose(); _kit = null; }
            _kit = _radioFactory(_profile); var s = _kit.Screen; s.AttachTo(this);
            _radioRx.Controls.Clear();
            _radioTx.Controls.Clear(); _radioTests.Controls.Clear(); _modeHost.Controls.Clear(); _txLimits.Controls.Clear(); _igateHost.Controls.Clear();
            _rows.Remove(_rQuiet); _rows.Remove(_rIgate); _rows.Remove(_rIgatePer);
            var mc = s.ModeChoice; mc.Parent = null; mc.Font = T.Ui; mc.Margin = new Padding(0); mc.Dock = DockStyle.Fill; _modeHost.Controls.Add(mc);
            // recepcion: fuente, la entrada de audio o los datos del TNC, y el transceptor (se agregan en el orden en que se ven)
            _audioRxHost = Part(s.PartAudioRx);
            foreach (var c in new[] { _rxOwn[0], _audioRxHost }.Concat(_rxOwn.Skip(1))) _radioRx.Controls.Add(c);
            _radioRx.Controls.Add(SettingsUi.Header("Transceptor (informativo)")); _radioRx.Controls.Add(Part(s.PartRadio));
            // PTT y salida
            _radioTx.Controls.Add(SettingsUi.Header("PTT")); _radioTx.Controls.Add(Part(s.PartPtt));
            _radioTx.Controls.Add(SettingsUi.Header("Salida de audio para transmitir")); _radioTx.Controls.Add(Part(s.PartAudioTx));
            // pruebas
            _radioTests.Controls.Add(SettingsUi.Header("Niveles de audio")); _radioTests.Controls.Add(Part(s.PartMeters));
            s.AddTestsTo(_radioTests);
            // limites (en Transmision)
            _txLimits.Controls.Add(Part(s.PartTiming));
            var quiet = s.QuietSecondsBox; quiet.Parent = null; _rQuiet = new SettingRow("Silencio previo (s)", quiet) { Paths = new[] { "tx.quietSeconds" } }; _rows.Add(_rQuiet); _txLimits.Controls.Add(_rQuiet);
            _txLimits.Controls.Add(SettingsUi.Hint("Segundos sin actividad APRS antes de transmitir. Se aplica al reiniciar el motor."));
            // reenvio APRS-IS -> radio (en APRS-IS)
            var ig = s.IgateRfCheck; ig.Parent = null; ig.Text = "Reenviar por radio los mensajes de APRS-IS dirigidos a estaciones oídas recientemente por RF"; ig.MaximumSize = new Size(SettingsUi.Width - SettingsUi.LabelW, 0);
            var per = s.IgatePerMinute; per.Parent = null;
            _rIgate = new SettingRow("APRS-IS → radio", ig) { Paths = new[] { "tx.igateToRf" } }; _rIgatePer = new SettingRow("Máximo por minuto", per) { Paths = new[] { "tx.igateToRf.maxPerMinute" } }; _rows.Add(_rIgate); _rows.Add(_rIgatePer);
            _igateHost.Controls.Add(_rIgate); _igateHost.Controls.Add(_rIgatePer);
            Remember(_radioRx); Remember(_igateHost); Remember(_txLimits);
            ig.CheckedChanged += OnEdit; per.ValueChanged += OnEdit; quiet.ValueChanged += OnEdit;
            s.ModelChanged += OnRadioChanged;
            s.SetLocked(_readOnly);
        }

        private static Control Part(TableLayoutPanel t, int height = 0)
        {
            t.Parent = null; t.Dock = DockStyle.None; t.Margin = new Padding(0, 0, 0, T.S(4)); t.BackColor = T.Panel;
            if (height > 0) { t.AutoSize = false; t.Size = new Size(SettingsUi.Width, height); }
            else
            {
                if (t.ColumnStyles.Count == 2) { t.ColumnStyles[0] = new ColumnStyle(SizeType.Absolute, SettingsUi.LabelW); t.ColumnStyles[1] = new ColumnStyle(SizeType.Absolute, SettingsUi.Width - SettingsUi.LabelW); }
                t.MinimumSize = new Size(SettingsUi.Width, 0); t.MaximumSize = new Size(SettingsUi.Width, 0); t.AutoSize = true;
            }
            return t;
        }

        private void BuildAprsIs()
        {
            var p = SettingsUi.Page(); AddPage(AprsIsSection, p);
            p.Controls.Add(SettingsUi.Header("Conexión"));
            Row(p, "APRS-IS", "aprsIs", IsEnabled);
            _rHost = Row(p, "Servidor y puerto", "aprsIs.host,aprsIs.port", Host, Port);
            _rPass = Row(p, "Passcode", "aprsIs.secretRef", Passcode, _savePass, _delPass);
            p.Controls.Add(_passState);
            p.Controls.Add(SettingsUi.Header("Reenvío entre radio e Internet"));
            Row(p, "Radio → APRS-IS", "", _gateState);
            _igateHost = Stack(); p.Controls.Add(_igateHost);
            _igateHint = SettingsUi.Hint(""); p.Controls.Add(_igateHint);
            p.Controls.Add(_isAdv);
            _rFilter = Row(p, "Filtro del servidor", "aprsIs.filter", Filter);
            _filterNote = SettingsUi.Hint("Vacío = solo los mensajes dirigidos a esta estación. Las regiones del mapa se administran en «Datos y respaldos»."); p.Controls.Add(_filterNote);
            BuildPskReporter(p);
            Remember(p);          // las filas que aparecen despues (APRS-IS) conservan su orden
        }

        private void BuildTransmission()
        {
            var p = SettingsUi.Page(); AddPage(Transmission, p);
            p.Controls.Add(SettingsUi.Header("Habilitación"));
            Row(p, "Transmisión", "tx.enabled,tx.licenseAcknowledged", _txState, _openTx);
            p.Controls.Add(SettingsUi.Header("Baliza por radio (RF)"));
            Row(p, "Estado", "station.beacons.rf", RfOn);
            _rRfMin = Row(p, "Intervalo (minutos)", "station.beacons.rf.intervalSeconds", RfMin);
            _rRfText = Row(p, "Texto", "station.beacons.rf.comment", RfText);
            _rRfVia = Row(p, "Ruta RF (vacía = directa)", "station.beacons.rf.via", RfVia);
            p.Controls.Add(SettingsUi.Header("Baliza por Internet (APRS-IS)"));
            Row(p, "Estado", "station.beacons.is", BeaconOn);
            _rIsMin = Row(p, "Intervalo (minutos)", "station.beacons.is.intervalSeconds", BeaconMin);
            _rIsText = Row(p, "Texto", "station.beacons.is.comment", IsText);
            _beaconNote = SettingsUi.Hint("Use textos distintos: APRS-IS descarta como duplicada una trama idéntica recibida en menos de 30 s."); p.Controls.Add(_beaconNote);
            p.Controls.Add(_otherBeacons);
            p.Controls.Add(_txAdv);
            _rRfDelay = Row(p, "Primera emisión RF (s)", "station.beacons.rf.delaySeconds", RfDelay);
            _rIsDelay = Row(p, "Primera emisión IS (s)", "station.beacons.is.delaySeconds", IsDelay);
            p.Controls.Add(SettingsUi.Header("Límites de transmisión"));
            _txLimits = Stack(); p.Controls.Add(_txLimits);
            BuildDigipeater(p);
            Remember(p);          // las filas que aparecen despues (digipeater) conservan su orden
        }

        private void Wire()
        {
            foreach (var t in new[] { Id, PName, Callsign, Comment, SymTable, SymCode, Lat, Lon, Alt, GpsPort, TncCom, TncHost, Host, Filter, Passcode, RfText, IsText, RfVia }) t.TextChanged += OnEdit;
            foreach (var n in new[] { Ssid, Ambiguity, TncPort, TncKissPort, Port, RfMin, BeaconMin, RfDelay, IsDelay }) n.ValueChanged += OnEdit;
            foreach (var c in new[] { LocMode, GpsBaud, RxSource, TncBaud }) c.SelectedIndexChanged += OnEdit;
            foreach (var c in new[] { RfOn, BeaconOn }) c.CheckedChanged += OnEdit;
            PName.TextChanged += (s, e) => { if (!_loading && PName.Text != SuggestedName()) _nameTouched = true; };
            Callsign.TextChanged += (s, e) => SuggestName(); Ssid.ValueChanged += (s, e) => SuggestName();
            IsEnabled.CheckedChanged += (s, e) =>
            {
                if (_loading) return;
                // sin transmision, la funcion acompaña a la conexion: iGate de solo recepcion con APRS-IS, monitor sin el
                var m = _kit.Screen.GetModel(); if (m.Mode == StationRole.Monitor && IsEnabled.Checked) _kit.Screen.ChangeMode(StationRole.RxOnlyIgate); else if (m.Mode == StationRole.RxOnlyIgate && !IsEnabled.Checked) _kit.Screen.ChangeMode(StationRole.Monitor);
                OnEdit(s, e);
            };
            _gpsPorts.SelectedIndexChanged += (s, e) => PickPort(_gpsPorts, GpsPort); _tncPorts.SelectedIndexChanged += (s, e) => PickPort(_tncPorts, TncCom);
            _symChange.Click += (s, e) => { _galleryOpen = !_galleryOpen; UpdateVisibility(); };
            _symNow.Click += (s, e) => { _galleryOpen = !_galleryOpen; UpdateVisibility(); };
            _symAll.Click += (s, e) => { _allOpen = !_allOpen; if (_allOpen && _allGrid.Controls.Count == 1) { _allTable.SelectedIndex = SymTable.Text == "/" ? 0 : 1; FillAllGrid(); } UpdateVisibility(); };
            _allTable.SelectedIndexChanged += (s, e) => { if (_allOpen) FillAllGrid(); }; _allOverlay.TextChanged += (s, e) => { if (_allOpen) FillAllGrid(); };
            _stationAdv.Click += (s, e) => { _stationAdvOpen = !_stationAdvOpen; UpdateVisibility(); };
            _isAdv.Click += (s, e) => { _isAdvOpen = !_isAdvOpen; UpdateVisibility(); };
            _txAdv.Click += (s, e) => { _txAdvOpen = !_txAdvOpen; UpdateVisibility(); };
            _openTx.Click += (s, e) => { if (OpenTxPanel != null) OpenTxPanel(); };
            _save.Click += (s, e) => { string m; bool ok = SaveNow(out m); Say(m, ok); };
            _discard.Click += (s, e) => { Reload(); Say("Cambios descartados.", true); };
            _savePass.Click += (s, e) => { string m; bool ok = SavePasscode(out m); Say(m, ok); };
            _delPass.Click += (s, e) =>
            {
                if (!Ui.Confirm(this, "Quitar el passcode", "Se eliminará el passcode de APRS-IS guardado en este equipo. Los perfiles que lo comparten dejarán de poder conectarse.", "Quitar")) return;
                try { _secrets.Delete(SecretRef()); RefreshPassState(); Say("Passcode eliminado del almacén protegido.", true); } catch (Exception ex) { Say("No se pudo quitar el passcode: " + ex.Message, false); }
            };
            WireDigipeater();
            _debounce.Tick += (s, e) => { _debounce.Stop(); Review(); };
        }

        private void OnEdit(object sender, EventArgs e) { if (_loading) return; UpdateVisibility(); _debounce.Stop(); _debounce.Start(); }
        private void OnRadioChanged() { if (_loading || IsDisposed) return; if (!_debounce.Enabled) _debounce.Start(); }

        private static void FillPorts(ThemedChoice c)
        {
            var l = new List<string> { "Puertos detectados…" };
            try { l.AddRange(new RegistryComPortEnumerator().List().Select(x => x.Name)); } catch (Exception) { }         // solo lee el Registro: no abre ningun puerto
            c.SetItems(l.ToArray());
        }
        private static void PickPort(ThemedChoice c, ThemedInput target) { if (c.SelectedIndex > 0) { target.Text = (string)c.SelectedItem; c.SelectedIndex = 0; } }

        private string SuggestedName() { var c = Callsign.Text.Trim().ToUpperInvariant(); return c.Length == 0 ? "" : Ssid.Value == 0 ? c : c + "-" + (int)Ssid.Value; }
        private void SuggestName() { if (_loading || !_isNew || _nameTouched) return; PName.Text = SuggestedName(); }

        private void Say(string text, bool ok) { _status.Text = text; _status.ForeColor = ok ? T.Muted : T.Bad; _tip.SetToolTip(_status, text); }
        public string StatusText { get { return _status.Text; } }

        // ------------------------------------------------------------------ carga
        private string SecretRef() { return string.IsNullOrEmpty(_profile.AprsIs.SecretRef) ? DefaultSecretRef : _profile.AprsIs.SecretRef; }

        private void RefreshPassState()
        {
            string t;
            try
            {
                var r = _secrets.Read(SecretRef());
                t = r.Status == SecretStatus.Ok ? "Guardado cifrado en este equipo. Deje el campo vacío para conservarlo."
                  : r.Status == SecretStatus.Missing ? "Aún no hay passcode guardado."
                  : "El passcode guardado no se puede usar (" + r.Status + "): vuelva a introducirlo.";
            }
            catch (Exception ex) { t = "No se pudo comprobar el passcode: " + ex.Message; }
            _passState.Text = t;
        }

        internal static Beacon RfOf(Profile p) { return p.Station.Beacons.FirstOrDefault(b => b.SendTo == BeaconDestination.Rf); }
        internal static Beacon IsOf(Profile p) { return p.Station.Beacons.FirstOrDefault(b => b.Id == BeaconId && b.SendTo == BeaconDestination.AprsIs) ?? p.Station.Beacons.FirstOrDefault(b => b.SendTo == BeaconDestination.AprsIs); }
        private static int Minutes(Beacon b, int fallback) { return b == null ? fallback : Math.Max(1, Math.Min(1440, b.IntervalSeconds / 60)); }
        private static string Deg(double v) { return v.ToString("0.########", CultureInfo.InvariantCulture); }
        private static void Pick(ThemedChoice c, int value, string fallback)
        {
            var s = value.ToString(CultureInfo.InvariantCulture);
            if (value > 0 && !c.Items.Contains(s)) { var l = c.Items.ToList(); l.Add(s); c.SetItems(l.ToArray()); }
            c.SelectedItem = c.Items.Contains(s) ? s : fallback;
        }

        private void LoadFrom(Profile p)
        {
            _loading = true;
            try
            {
                _profile = p; AttachRadio();
                Id.Text = p.Id; PName.Text = p.Name; Callsign.Text = p.Station.Callsign; Ssid.Value = Math.Max(0, Math.Min(15, p.Station.Ssid)); Comment.Text = p.Station.Comment;
                SymTable.Text = p.Station.Symbol.Table; SymCode.Text = p.Station.Symbol.Code;
                LoadDigipeater(p); LoadPskReporter(p);
                var l = p.Station.Location; _loadedLoc = l.Mode == LocationMode.Fixed ? 1 : (l.Mode == LocationMode.Gps && p.Gps.Enabled) ? 2 : 0; LocMode.SelectedIndex = _loadedLoc;
                bool hasPos = l.Latitude != 0 || l.Longitude != 0 || l.Mode == LocationMode.Fixed;
                Lat.Text = _loadedLat = hasPos ? Deg(l.Latitude) : ""; Lon.Text = _loadedLon = hasPos ? Deg(l.Longitude) : "";
                Alt.Text = _loadedAlt = l.AltitudeMeters.HasValue ? l.AltitudeMeters.Value.ToString("0.###", CultureInfo.InvariantCulture) : ""; Ambiguity.Value = Math.Max(0, Math.Min(4, l.Ambiguity));
                GpsPort.Text = p.Gps.SerialPort ?? ""; Pick(GpsBaud, p.Gps.BaudRate, "4800");
                var tn = p.ExternalTnc; _loadedRx = !tn.Enabled ? 0 : tn.Transport == TncTransport.Tcp ? 1 : 2; RxSource.SelectedIndex = _loadedRx; TncHost.Text = tn.Host ?? ""; TncPort.Value = Math.Max(1, Math.Min(65535, tn.Port)); TncCom.Text = tn.SerialPort ?? "";
                Pick(TncBaud, tn.BaudRate, "9600"); TncKissPort.Value = Math.Max(0, Math.Min(15, tn.KissPort));
                IsEnabled.Checked = p.AprsIs.Enabled; Host.Text = p.AprsIs.Host; Port.Value = Math.Max(1, Math.Min(65535, p.AprsIs.Port)); Filter.Text = p.AprsIs.Filter; Passcode.Text = "";
                var rf = RfOf(p); RfOn.Checked = rf != null && rf.Enabled; RfMin.Minimum = Math.Min(10, Minutes(rf, 30)); RfMin.Value = Minutes(rf, 30); RfText.Text = rf != null ? rf.Comment : ""; RfVia.Text = rf != null ? rf.Via : ""; RfDelay.Value = rf != null ? Math.Max(0, Math.Min(3600, rf.DelaySeconds)) : 60;
                var bk = IsOf(p); BeaconOn.Checked = bk != null && bk.Enabled; BeaconMin.Minimum = Math.Min(10, Minutes(bk, 30)); BeaconMin.Value = Minutes(bk, 30); IsText.Text = bk != null ? bk.Comment : ""; IsDelay.Value = bk != null ? Math.Max(0, Math.Min(3600, bk.DelaySeconds)) : 30;
                int others = p.Station.Beacons.Count(b => b != rf && b != bk); _otherBeacons.Text = others == 0 ? "" : "El perfil tiene " + others + " baliza(s) más (de otro tipo o destino). Se conservan sin cambios.";
                _nameTouched = !_isNew || p.Name.Length > 0;
                RefreshPassState(); ApplyReadOnly(); UpdateVisibility();
            }
            finally { _loading = false; }
            _snapshot = Fingerprint(); Review();
        }

        /// <summary>Vuelve a leer el perfil guardado y descarta lo editado.</summary>
        public void Reload()
        {
            Profile p = _isNew ? Copy(_profile) : _store.Load(_profile.Id).Profile ?? _profile;
            _showAll = false; LoadFrom(p);
        }

        /// <summary>Los accesos rapidos del panel de transmision guardaron <paramref name="saved"/>: la unica fuente es el perfil guardado. Sin cambios pendientes se vuelve a leer; con cambios, se toma lo accionado alli y se conserva lo editado aqui.</summary>
        public void SyncSwitches(Profile saved)
        {
            if (_kit == null || _isNew || saved == null || saved.Id != _profile.Id) return;
            if (!Dirty) { Reload(); return; }
            var snap = ProfileSerializer.Deserialize(_snapshot).Profile;
            _loading = true;
            try
            {
                Take(saved, snap, RfOf, RfOn, RfMin, RfText, RfVia, RfDelay);
                Take(saved, snap, IsOf, BeaconOn, BeaconMin, IsText, null, IsDelay);
                var model = _kit.Screen.GetModel(); bool follow = model.IgateToRfEnabled == _profile.Tx.IgateToRf.Enabled;
                foreach (var p in new[] { _profile, snap }) { p.Tx.IgateToRf.Enabled = saved.Tx.IgateToRf.Enabled; p.Tx.Enabled = saved.Tx.Enabled; p.Tx.LicenseAcknowledged = saved.Tx.LicenseAcknowledged; p.Tx.LicenseAcknowledgedUtc = saved.Tx.LicenseAcknowledgedUtc; }
                if (follow) { _kit.Screen.IgateRfCheck.Checked = saved.Tx.IgateToRf.Enabled; model.IgateToRfEnabled = saved.Tx.IgateToRf.Enabled; }
                if (DigiSignature() == _loadedDigi) { _profile.Tx.Digipeater = saved.Tx.Digipeater.Copy(); snap.Tx.Digipeater = saved.Tx.Digipeater.Copy(); LoadDigipeater(saved); }
                else snap.Tx.Digipeater = saved.Tx.Digipeater.Copy();
                var beacon = model.RfBeacon; if (beacon != null) { model.RfBeaconEnabled = beacon.Enabled; model.RfBeaconIntervalMinutes = Math.Max(1, beacon.IntervalSeconds / 60); }      // la baliza se edita aqui: el modelo de radio no la considera un cambio suyo
            }
            finally { _loading = false; }
            _snapshot = ProfileSerializer.Serialize(snap); Review();
        }

        private void Take(Profile saved, Profile snap, Func<Profile, Beacon> pick, ThemedCheck on, ThemedNumber min, ThemedInput text, ThemedInput via, ThemedNumber delay)
        {
            var now = pick(saved); if (now == null) return; var mine = pick(_profile);
            if (mine == null)
            {
                bool untouched = !on.Checked && text.Text.Length == 0;
                _profile.Station.Beacons.Add(Copy(saved).Station.Beacons.First(b => b.Id == now.Id)); snap.Station.Beacons.Add(Copy(saved).Station.Beacons.First(b => b.Id == now.Id));
                if (untouched) { on.Checked = now.Enabled; min.Value = Minutes(now, 30); text.Text = now.Comment; if (via != null) via.Text = now.Via; delay.Value = now.DelaySeconds; }
                return;
            }
            if (on.Checked == mine.Enabled) on.Checked = now.Enabled;
            mine.Enabled = now.Enabled; var s = pick(snap); if (s != null) s.Enabled = now.Enabled;
        }

        /// <summary>El motor se puso en marcha o se detuvo mientras la pantalla estaba abierta.</summary>
        public void SetEngineRunning(bool running) { if (running == _readOnly) return; _readOnly = running; _kit.Screen.SetLocked(running); ApplyReadOnly(); UpdateVisibility(); if (!running) Say("", true); Review(); }
        public bool ReadOnly { get { return _readOnly; } }

        private void ApplyReadOnly()
        {
            bool on = !_readOnly;
            foreach (Control c in new Control[] { PName, Callsign, Ssid, Comment, SymTable, SymCode, _symNow, _symChange, LocMode, RxSource, IsEnabled, _modeHost }) c.Enabled = on;
            Id.ReadOnly = !_isNew; Id.Enabled = on;
            Passcode.Enabled = _savePass.Enabled = _delPass.Enabled = on;
        }

        private void UpdateVisibility()
        {
            if (_kit == null) return;
            bool ro = _readOnly; int loc = LocMode.SelectedIndex, rx = RxSource.SelectedIndex; bool isOn = IsEnabled.Checked;
            var m = _kit.Screen.GetModel(); var mode = m.Mode;
            _rLat.Visible = _rLon.Visible = _rAlt.Visible = loc == 1; Lat.Enabled = Lon.Enabled = Alt.Enabled = loc == 1 && !ro;
            _rGps.Visible = _gpsNote.Visible = loc == 2; GpsPort.Enabled = GpsBaud.Enabled = _gpsPorts.Enabled = loc == 2 && !ro; _fixedNote.Visible = loc == 0;
            _stationAdv.Text = _stationAdvOpen ? "Opciones avanzadas ▾" : "Opciones avanzadas ▸"; _rAmb.Visible = _stationAdvOpen && loc != 0; Ambiguity.Enabled = loc != 0 && !ro;
            _rTable.Visible = _stationAdvOpen; _rId.Visible = _idNote.Visible = _stationAdvOpen;
            _gallery.Visible = _galleryOpen; _symChange.Text = _galleryOpen ? "Ocultar" : "Cambiar…"; _allGrid.Visible = _allOpen; _symAll.Text = _allOpen ? "Todos los símbolos ▾" : "Todos los símbolos ▸";
            _audioRxHost.Visible = _audioNote.Visible = rx == 0;
            _rTncHost.Visible = rx == 1; TncHost.Enabled = TncPort.Enabled = rx == 1 && !ro;
            _rTncCom.Visible = rx == 2; TncCom.Enabled = TncBaud.Enabled = _tncPorts.Enabled = rx == 2 && !ro;
            _rKiss.Visible = _tncNote.Visible = rx != 0; TncKissPort.Enabled = rx != 0 && !ro;
            _rHost.Visible = _rPass.Visible = _passState.Visible = isOn; Host.Enabled = Port.Enabled = isOn && !ro;
            _isAdv.Visible = isOn; _isAdv.Text = _isAdvOpen ? "Opciones avanzadas ▾" : "Opciones avanzadas ▸"; _rFilter.Visible = _filterNote.Visible = isOn && _isAdvOpen; Filter.Enabled = isOn && !ro;
            bool gate = isOn && (mode == StationRole.RxOnlyIgate || mode == StationRole.Igate), toRf = isOn && mode == StationRole.Igate;
            _gateState.Text = gate ? "Activo: lo recibido por radio se publica en APRS-IS (función «" + m.CurrentMode.Label + "»)." : !isOn ? "Inactivo: APRS-IS está desconectado." : "Inactivo: la función «" + m.CurrentMode.Label + "» no reenvía. Se cambia en «Estación».";
            _igateHost.Visible = toRf; _igateHint.Visible = !toRf; _igateHint.Text = "APRS-IS → radio: solo para un iGate bidireccional con APRS-IS conectado." + (m.IgateToRfEnabled && !toRf ? " El perfil lo tiene guardado como activo; se conserva." : "");
            bool rfOn = RfOn.Checked, rfHas = rfOn || RfOf(_profile) != null;
            _rRfMin.Visible = _rRfText.Visible = _rRfVia.Visible = rfHas; _rRfDelay.Visible = _txAdvOpen && rfHas;
            RfText.Enabled = RfVia.Enabled = RfDelay.Enabled = !ro;
            bool isHas = BeaconOn.Checked || IsOf(_profile) != null;
            _rIsMin.Visible = _rIsText.Visible = isHas; _rIsDelay.Visible = _txAdvOpen && isHas; BeaconOn.Enabled = BeaconMin.Enabled = !ro || IsOf(_profile) != null; IsText.Enabled = IsDelay.Enabled = !ro;
            _txAdv.Visible = rfHas || isHas; _txAdv.Text = _txAdvOpen ? "Opciones avanzadas ▾" : "Opciones avanzadas ▸";
            _beaconNote.Visible = rfHas && isHas; _otherBeacons.Visible = _otherBeacons.Text.Length > 0;
            ShowDigipeater(mode, rx != 0); ShowPsk();
            KeepOrder();          // despues de mostrar u ocultar filas
            _txState.Text = _profile.Tx.Enabled ? "Encendida en el perfil" : "Apagada";
            // identidad
            var call = SuggestedName(); _callPreview.Text = call; var table = SymTable.Text; var code = SymCode.Text;
            _symNow.Set(table, code, SymbolChoice.NameOf(table, code)); _symName.Text = SymbolChoice.NameOf(table, code) + "   " + table + code; MarkSymbol();
            _modeNeeds.Text = m.CurrentMode.Needs;
            string sug = mode == StationRole.Igate ? "T&" : mode == StationRole.RxOnlyIgate ? "R&" : mode == StationRole.Digipeater ? "/#" : "";
            bool differs = sug.Length == 2 && !((table + code) == sug || (mode == StationRole.Igate && code == "&" && (table == "2" || table == "I")));
            _symSuggest.Visible = differs; if (differs) _symSuggest.Text = "Para «" + m.CurrentMode.Label + "» APRS define " + sug + " (" + SymbolChoice.NameOf(sug.Substring(0, 1), sug.Substring(1)) + "). Su símbolo no se cambia solo.";
            _caps.Text = "Recepción: " + (rx == 0 ? "audio con Dire Wolf" : "TNC KISS") + "\nReenvío: radio → APRS-IS " + (gate ? "sí" : "no") + " · APRS-IS → radio " + (toRf && m.IgateToRfEnabled ? "sí" : "no") + "\nBalizas propias: radio " + (rfOn ? "cada " + (int)RfMin.Value + " min" : "no") + " · Internet " + (BeaconOn.Checked ? "cada " + (int)BeaconMin.Value + " min" : "no") + "\nTransmisión: " + (_profile.Tx.Enabled ? "encendida" : "apagada") + " · Digipeater: " + (_profile.Tx.Digipeater.Enabled ? "activado" : "apagado");
            _who.Text = (call.Length > 0 ? call : "Sin indicativo") + "  ·  " + m.CurrentMode.Label + (_isNew ? "  ·  perfil nuevo" : "  ·  " + PName.Text);
        }

        // Windows Forms puede reordenar las filas al crear los controles que estaban ocultos: cada contenedor recuerda su orden de lectura y se restituye.
        private readonly Dictionary<Control, Control[]> _order = new Dictionary<Control, Control[]>();
        private void Remember(Control box) { _order[box] = box.Controls.Cast<Control>().ToArray(); }
        private void KeepOrder()
        {
            foreach (var pair in _order) { int i = 0; foreach (var c in pair.Value) { if (c.Parent != pair.Key) continue; if (pair.Key.Controls.GetChildIndex(c) != i) pair.Key.Controls.SetChildIndex(c, i); i++; } }
        }
        /// <summary>Autopruebas: filas visibles de la seccion actual dibujadas fuera de su orden (vacio = ninguna).</summary>
        internal string OrderProblems()
        {
            var bad = new List<string>();
            foreach (var pair in _order.Where(p => p.Key.Visible)) { Control prev = null; foreach (var c in pair.Value.Where(x => x.Parent == pair.Key && x.Visible)) { if (prev != null && c.Top < prev.Top) bad.Add(c.GetType().Name + " «" + c.Text + "» sobre «" + prev.Text + "»"); prev = c; } }
            return string.Join("; ", bad);
        }

        private void MarkSymbol() { foreach (var t in _tiles) t.On = t.Table == SymTable.Text && t.Code == SymCode.Text; }

        // ------------------------------------------------------------------ recoger y validar
        private static bool Num(string s, out double v) { return double.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v); }
        private static Profile Copy(Profile p) { return ProfileSerializer.Deserialize(ProfileSerializer.Serialize(p)).Profile; }
        private void Flush() { foreach (var n in new[] { Ssid, Ambiguity, TncPort, TncKissPort, Port, RfMin, BeaconMin, RfDelay, IsDelay, DigiPerMin, DigiPerHour, DigiExpiry, DigiHops }) n.Flush(); _kit.Screen.Flush(); }

        /// <summary>Aplica los controles sobre una copia de <paramref name="origin"/>. Solo cambia lo que esta pantalla edita; lo oculto se conserva. <paramref name="bad"/> = problemas de formato.</summary>
        private Profile Collect(Profile origin, List<Issue> bad)
        {
            var p = Copy(origin); var model = _kit.Screen.GetModel();
            Action<string, string> err = (path, msg) => bad.Add(new Issue(Severity.Error, path, "format", msg));
            if (model.HasUnsavedChanges) { model.ApplyTo(p); foreach (var i in model.Check()) if (i.Severity == Severity.Error) bad.Add(i); }
            if (_kit.Audio != null && _kit.Audio.Input.Changed) { _kit.Audio.ApplyInputTo(p); foreach (var i in _kit.Audio.Check()) if (i.Severity == Severity.Error && i.Path == "audio.input") bad.Add(i); }
            p.Id = _isNew ? Id.Text.Trim() : origin.Id; p.Name = PName.Text.Trim(); p.Station.Callsign = Callsign.Text.Trim().ToUpperInvariant(); p.Station.Ssid = (int)Ssid.Value; p.Station.Comment = Comment.Text;
            p.Station.Symbol.Table = SymTable.Text; p.Station.Symbol.Code = SymCode.Text;
            var l = p.Station.Location; int loc = LocMode.SelectedIndex;
            if (loc == 1)
            {
                l.Mode = LocationMode.Fixed; double v;
                if (_loadedLoc != 1 || Lat.Text != _loadedLat) { if (!Num(Lat.Text, out v)) err("station.location.latitude", "La latitud debe ser un número (por ejemplo -34.9011)."); else l.Latitude = v; }
                if (_loadedLoc != 1 || Lon.Text != _loadedLon) { if (!Num(Lon.Text, out v)) err("station.location.longitude", "La longitud debe ser un número (por ejemplo -15.1645)."); else l.Longitude = v; }
                if (_loadedLoc != 1 || Alt.Text != _loadedAlt) { if (Alt.Text.Trim().Length == 0) l.AltitudeMeters = null; else if (Num(Alt.Text, out v)) l.AltitudeMeters = v; else err("station.location.altitudeMeters", "La altitud debe ser un número en metros o quedar vacía."); }
                l.Ambiguity = (int)Ambiguity.Value;
            }
            else if (loc == 2)
            {
                l.Mode = LocationMode.Gps; l.Ambiguity = (int)Ambiguity.Value;                  // la posicion la da el GPS; la fija guardada se conserva sin usarse
                p.Gps.Enabled = true; p.Gps.SerialPort = GpsPort.Text.Trim().ToUpperInvariant(); p.Gps.BaudRate = int.TryParse(GpsBaud.SelectedItem as string, out var bd) ? bd : 4800;
                if (!Regex.IsMatch(p.Gps.SerialPort, "^COM[1-9][0-9]{0,2}$")) err("gps.serialPort", "El puerto GPS debe ser del tipo COM3.");
            }
            else if (_loadedLoc != 0) l.Mode = LocationMode.None;
            if (loc != 2 && _loadedLoc == 2) p.Gps.Enabled = false;                              // al dejar el modo GPS no queda fuente GPS (puerto y baudios se conservan)
            // fuente RX: audio (Dire Wolf) o TNC KISS (TCP/serie), alternativas. El audio del perfil NO se toca al elegir TNC.
            var tn = p.ExternalTnc; int rx = RxSource.SelectedIndex;
            if (rx == 0) { if (_loadedRx != 0) tn.Enabled = false; }
            else { tn.Enabled = true; tn.KissPort = (int)TncKissPort.Value; }
            if (rx == 1) { tn.Transport = TncTransport.Tcp; tn.Host = TncHost.Text.Trim(); tn.Port = (int)TncPort.Value; if (tn.Host.Length == 0) err("externalTnc.host", "Indique la dirección del TNC KISS (por ejemplo 127.0.0.1)."); }
            else if (rx == 2)
            {
                tn.Transport = TncTransport.Serial; tn.SerialPort = TncCom.Text.Trim().ToUpperInvariant(); tn.BaudRate = int.TryParse(TncBaud.SelectedItem as string, out var tb) ? tb : 9600;
                if (!Regex.IsMatch(tn.SerialPort, "^COM[1-9][0-9]{0,2}$")) err("externalTnc.serialPort", "El puerto del TNC debe ser del tipo COM3.");
            }
            p.AprsIs.Enabled = IsEnabled.Checked;
            if (p.AprsIs.Enabled) { p.AprsIs.Host = Host.Text.Trim(); p.AprsIs.Port = (int)Port.Value; p.AprsIs.Filter = Filter.Text.Trim(); if (string.IsNullOrEmpty(p.AprsIs.SecretRef)) p.AprsIs.SecretRef = DefaultSecretRef; }
            // balizas: se editan aqui y solo aqui; apagarlas conserva intervalo, texto y ruta
            var rf = RfOf(p);
            if (rf == null && RfOn.Checked)
            {
                rf = new Beacon { Id = p.Station.Beacons.Any(b => b.Id == RfBeaconId) ? RfBeaconId + "-2" : RfBeaconId, Kind = BeaconKind.Position, SendTo = BeaconDestination.Rf }; p.Station.Beacons.Add(rf);
                Edit(rf, RfOn, RfMin, RfText, RfVia, RfDelay); if (rf.Comment.Length == 0) rf.Comment = p.Station.FullCallsign + " APRS";
            }
            else if (rf != null) Edit(rf, RfOn, RfMin, RfText, RfVia, RfDelay);
            var bk = IsOf(p);
            if (bk == null && BeaconOn.Checked)
            {
                p.Station.Beacons.RemoveAll(x => x.Id == BeaconId);
                bk = new Beacon { Id = BeaconId, Kind = BeaconKind.Position, SendTo = BeaconDestination.AprsIs, Via = "" }; p.Station.Beacons.Add(bk); Edit(bk, BeaconOn, BeaconMin, IsText, null, IsDelay);
                if (bk.Comment.Length == 0) bk.Comment = p.Station.Comment;
            }
            else if (bk != null) Edit(bk, BeaconOn, BeaconMin, IsText, null, IsDelay);
            if (BeaconOn.Checked)
            {
                if (!p.AprsIs.Enabled) err("station.beacons.is", "La baliza se publica por APRS-IS: active APRS-IS.");
                if (p.Station.Location.Mode == LocationMode.None) err("station.beacons.is", "La baliza necesita una ubicación: fija (latitud y longitud) o GPS.");
                if (p.Station.Callsign.Length == 0) err("station.beacons.is", "La baliza necesita el indicativo.");
            }
            CollectDigipeater(p); CollectPskReporter(p);
            return p;
        }

        private static void Edit(Beacon b, ThemedCheck on, ThemedNumber min, ThemedInput text, ThemedInput via, ThemedNumber delay)
        {
            b.Enabled = on.Checked;
            if ((int)min.Value != Minutes(b, -1)) b.IntervalSeconds = (int)min.Value * 60;      // un intervalo no tocado se conserva exacto
            b.Comment = text.Text; if (via != null) b.Via = via.Text.Trim().ToUpperInvariant(); b.DelaySeconds = (int)delay.Value;
        }

        private string Fingerprint() { return ProfileSerializer.Serialize(Collect(_profile, new List<Issue>())); }
        /// <summary>Hay cambios sin guardar.</summary>
        public bool Dirty { get { return Passcode.Text.Length > 0 || Fingerprint() != _snapshot; } }

        /// <summary>Todos los problemas del perfil tal como quedaria al guardar.</summary>
        private List<Issue> Problems(Profile p, List<Issue> bad)
        {
            var list = new List<Issue>(bad);
            foreach (var i in ProfileValidator.Validate(p).Issues) if (!list.Any(x => x.Path == i.Path && (x.Message == i.Message || i.Severity == Severity.Error))) list.Add(i);
            var rf = RfOf(p); var bk = IsOf(p);
            if (rf != null && bk != null && rf.Enabled && bk.Enabled && rf.Comment == bk.Comment) list.Add(new Issue(Severity.Warning, "station.beacons.rf.comment", "same-text", "Las dos balizas tienen el mismo texto: APRS-IS puede descartar una como duplicada."));
            return list;
        }

        private static string Normalize(string path, Profile p)
        {
            var m = Regex.Match(path ?? "", @"^station\.beacons\[(\d+)\](.*)$"); if (!m.Success) return path ?? "";
            int i = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); if (i >= p.Station.Beacons.Count) return "station.beacons";
            var b = p.Station.Beacons[i]; return "station.beacons." + (b == RfOf(p) ? "rf" : b == IsOf(p) ? "is" : "other") + m.Groups[2].Value;
        }

        private static int SectionOf(string path)
        {
            if (path.StartsWith("station.beacons") || path.StartsWith("tx")) return path.StartsWith("tx.igateToRf") ? AprsIsSection : Transmission;
            if (path.StartsWith("aprsIs") || path.StartsWith("pskReporter")) return AprsIsSection;
            if (path.StartsWith("rx") || path.StartsWith("audio") || path.StartsWith("ptt") || path.StartsWith("radio") || path.StartsWith("externalTnc") || path.StartsWith("ports")) return Radio;
            return Station;
        }

        private void Review()
        {
            if (_loading || IsDisposed || _kit == null) return; UpdateVisibility();
            var bad = new List<Issue>(); var p = Collect(_profile, bad); bool dirty = Passcode.Text.Length > 0 || ProfileSerializer.Serialize(p) != _snapshot;
            ShowIssues(p, _isNew && !_showAll ? new List<Issue>() : Problems(p, bad));
            bool live = _readOnly && _live != null;
            _save.Text = _readOnly ? "Aplicar ahora" : "Guardar"; _save.Enabled = _readOnly ? live && dirty : dirty || _isNew; _discard.Enabled = dirty; _save.Invalidate(); _discard.Invalidate();
            if (_readOnly) { if (_status.Text.Length == 0 || _status.Text.StartsWith("Cambios sin")) Say(live ? "Motor en marcha: ahora solo se aplican las balizas (estado e intervalo), el reenvío a radio, el digipeater, el silencio y PSK Reporter; el resto requiere detenerlo." : "Motor en marcha: la configuración se puede consultar. Deténgalo para cambiarla (PSK Reporter, en APRS-IS, se puede cambiar ahora).", true); }
            else if (dirty) Say("Cambios sin guardar. Se aplican la próxima vez que se inicie el motor.", true);
            else if (_status.Text.StartsWith("Cambios sin guardar") || _status.Text.StartsWith("Motor en marcha")) Say("", true);
        }

        private void ShowIssues(Profile p, List<Issue> issues)
        {
            foreach (var r in _rows) r.SetIssue("", false);
            var errs = new int[4]; var warns = new int[4]; _issues.BeginUpdate(); _issues.Items.Clear(); _issueSection.Clear();
            foreach (var i in issues.OrderBy(x => x.Severity == Severity.Error ? 0 : 1))
            {
                string path = Normalize(i.Path, p); bool error = i.Severity == Severity.Error; int sec = SectionOf(path);
                if (error) errs[sec]++; else warns[sec]++;
                _issues.Items.Add((error ? "Error · " : "Aviso · ") + SectionNames[sec] + " · " + i.Message); _issueSection.Add(sec);
                var row = _rows.Select(r => new { r, len = r.Paths.Where(x => path == x || path.StartsWith(x + ".") || path.StartsWith(x + "[")).Select(x => x.Length).DefaultIfEmpty(0).Max() }).Where(x => x.len > 0).OrderByDescending(x => x.len).Select(x => x.r).FirstOrDefault();
                if (row != null && row.Issue.Length == 0) row.SetIssue(i.Message, error);
            }
            _issues.EndUpdate();
            int ne = errs.Sum(), nw = warns.Sum();
            _summary.Visible = ne + nw > 0; _summary.Text = (ne > 0 ? ne + (ne == 1 ? " error" : " errores") : "") + (ne > 0 && nw > 0 ? " · " : "") + (nw > 0 ? nw + (nw == 1 ? " aviso" : " avisos") : "");
            if (ne + nw == 0) _issues.Visible = false;
            if (IssuesChanged != null) IssuesChanged(errs, warns);
        }

        /// <summary>Avisos del perfil (pruebas).</summary>
        public string[] IssueTexts() { return _issues.Items.Cast<object>().Select(o => (string)o).ToArray(); }
        /// <summary>Vuelve a notificar los avisos (la pantalla anfitriona se suscribe despues de crear el editor).</summary>
        public void Refresh2() { Review(); }

        private string NewId(Profile p)
        {
            var slug = Regex.Replace((p.Station.FullCallsign.Length > 0 ? p.Station.FullCallsign : p.Name).ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-'); if (slug.Length == 0) slug = "perfil"; if (slug.Length > 36) slug = slug.Substring(0, 36);
            var ids = _store.ListIds(); var id = slug; for (int n = 2; ids.Contains(id); n++) id = slug + "-" + n; return id;
        }

        // ------------------------------------------------------------------ guardado
        /// <summary>Guarda el perfil (solo si es valido) y, si hay un passcode escrito, tambien lo guarda con DPAPI. Sin cambios no se escribe nada.</summary>
        internal bool SaveNow(out string message)
        {
            Flush(); _debounce.Stop();
            if (_readOnly) return ApplyLive(out message);
            if (!_isNew && !Dirty) { message = "No hay cambios que guardar."; return true; }
            var origin = _isNew ? _profile : _store.Load(_profile.Id).Profile ?? _profile;         // se parte de lo guardado: nada ajeno a esta pantalla se pisa
            var bad = new List<Issue>(); var p = Collect(origin, bad);
            if (_isNew && p.Id.Length == 0) p.Id = NewId(p);
            _showAll = true; var issues = Problems(p, bad); ShowIssues(p, issues);
            if (bad.Count > 0) { message = bad[0].Message; return false; }
            if (_isNew && _store.ListIds().Contains(p.Id)) { message = "Ya existe un perfil con ese identificador."; return false; }
            if (!ProfileValidator.IsValidId(p.Id)) { message = "Identificador no válido: minúsculas, dígitos y guiones (hasta 40)."; return false; }
            if (Passcode.Text.Length > 0 && !PasscodeOk(Passcode.Text)) { message = "El passcode debe ser un número (hasta 6 dígitos)."; return false; }
            var r = _store.Save(p);
            if (!r.Saved) { message = "No se guardó: " + string.Join(" ", r.Issues.Where(i => i.Severity == Severity.Error).Select(i => i.Message)); return false; }
            _kit.Screen.GetModel().ProfileSavedExternally(p);
            string pc = Passcode.Text; _isNew = false; SavedId = p.Id; LoadFrom(p);
            string passMsg = "";
            if (pc.Length > 0) { Passcode.Text = pc; bool ok = SavePasscode(out passMsg); pc = null; if (!ok) { message = "Perfil guardado, pero " + passMsg; return false; } passMsg = " " + passMsg; Review(); }
            message = "Perfil guardado." + passMsg + " Los cambios se aplican la próxima vez que se inicie el motor."; Say(message, true);
            if (ProfileWritten != null) ProfileWritten(p.Id);
            return true;
        }

        private bool ApplyLive(out string message)
        {
            if (_live == null) { message = "El motor está en marcha: no se puede cambiar la configuración."; return false; }
            var model = _kit.Screen.GetModel(); bool rfOn = RfOn.Checked, isOn = BeaconOn.Checked, igate = model.IgateToRfEnabled; int isMinutes = (int)BeaconMin.Value, minutes = (int)RfMin.Value, per = model.IgateToRfPerMinute, quiet = model.QuietSeconds;
            bool digiChanged = DigiSignature() != _loadedDigi;
            var res = _live(p =>
            {
                if (digiChanged) { var edited = Collect(p, new List<Issue>()); p.Tx.Digipeater = edited.Tx.Digipeater; }
                var rf = RfOf(p);
                if (rf == null && rfOn) { rf = new Beacon { Id = RfBeaconId, Kind = BeaconKind.Position, SendTo = BeaconDestination.Rf, DelaySeconds = 60, IntervalSeconds = minutes * 60, Via = "", Comment = p.Station.FullCallsign + " APRS" }; p.Station.Beacons.Add(rf); }
                if (rf != null) { rf.Enabled = rfOn; if (minutes != Minutes(rf, -1)) rf.IntervalSeconds = minutes * 60; }
                var bk = IsOf(p); if (bk != null) { bk.Enabled = isOn; if (isMinutes != Minutes(bk, -1)) bk.IntervalSeconds = isMinutes * 60; }
                p.Tx.IgateToRf.Enabled = igate; p.Tx.IgateToRf.MaxPerMinute = per; p.Tx.QuietSeconds = quiet;
            });
            message = res.Message; if (res.Ok) { string id = _profile.Id; Reload(); Say(res.Message, true); if (ProfileWritten != null) ProfileWritten(id); }
            return res.Ok;
        }

        private static bool PasscodeOk(string s) { return Regex.IsMatch(s.Trim(), "^-?[0-9]{1,6}$"); }

        private bool SavePasscode(out string message)
        {
            if (_readOnly) { message = "El motor está en marcha: no se puede cambiar el passcode."; return false; }
            string pc = Passcode.Text.Trim();
            if (!PasscodeOk(pc)) { message = "El passcode debe ser un número (hasta 6 dígitos)."; return false; }
            try { _secrets.Set(SecretRef(), pc); Passcode.Text = ""; RefreshPassState(); message = "Passcode guardado de forma protegida."; return true; }
            catch (Exception ex) { message = "No se pudo guardar el passcode: " + ex.Message; return false; }
            finally { pc = null; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _debounce.Dispose(); _pskRefresh.Dispose(); if (_kit != null) { var k = _kit; _kit = null; k.Dispose(); } }
            base.Dispose(disposing);
        }
    }
}
