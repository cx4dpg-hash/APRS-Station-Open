using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Audio;
using AprsStation.Core.Model;
using AprsStation.Core.Radio;
using AprsStation.Core.Tx;
using AprsStation.Core.Validation;

namespace AprsStation.App
{
    /// <summary>Pantalla «Radio y PTT» con el tema oscuro de la aplicacion (clase T, PanelBox, FlatBtn, ThemedChoice y los controles de ThemedControls). Configura la transmision y ofrece un banco de pruebas.
    /// Guardar NUNCA habilita TX: la autoridad es el <c>TxController</c>, cuyo estado se muestra arriba (SIMULADO mientras el transporte lo sea). «Activar PTT» y «Probar audio» no piden confirmacion en ventanas
    /// emergentes: el aviso va junto al boton; siguen limitados (duracion maxima, cancelacion, una prueba a la vez, liberacion del PTT).</summary>
    public sealed class RadioSetupForm : Form
    {
        static RadioSetupForm() { T.Ensure(); }
        /// <summary>Etiqueta de tamaño FIJO (ajusta el texto dentro de su caja): los textos de estado cambian mucho y, con tamaño automatico, cada cambio relanzaba la disposicion de toda la pagina (cientos de ms).</summary>
        private static Label Fixed(Label l, int widthPx, int lines) { l.AutoSize = false; l.MaximumSize = Size.Empty; l.Size = new Size(T.S(widthPx), T.S(lines * 16 + 4)); return l; }           // fuentes y colores del tema antes de crear ningun control (en la aplicacion ya estan; en pruebas se inicializan aqui)

        private readonly RadioSetupModel _m;
        private bool _loading, _syncing, _periodic;

        // ---- configuracion
        private readonly ThemedInput _name = new ThemedInput { MaxLength = 64 };
        private readonly ThemedNumber _freq = new ThemedNumber { DecimalPlaces = 4, Minimum = 0, Maximum = 1300, Increment = 0.005m, Width = T.S(120) };
        private readonly ThemedChoice _mode = new ThemedChoice(), _method = new ThemedChoice(), _port = new ThemedChoice(), _outDev = new ThemedChoice(), _outCh = new ThemedChoice();
        private readonly List<ModeOption> _modeOpts = new List<ModeOption>(); private readonly List<PttMethodInfo> _methodOpts = new List<PttMethodInfo>();
        private readonly List<ComPortInfo> _portOpts = new List<ComPortInfo>(); private readonly List<AudioDeviceInfo> _devOpts = new List<AudioDeviceInfo>();
        private readonly Label _modeInfo = Note(), _methodInfo = Note(), _unavailable = Note();
        private readonly ThemedCheck _invert = new ThemedCheck { Text = "Invertir polaridad de la línea (activo en nivel bajo)" };
        private readonly FlatBtn _refreshPorts = Btn("Actualizar puertos");
        private bool _quickRunning, _pttTesting;
        private readonly Label _ptHint = Note(true);
        private readonly Label _pttState = Strong();
        // ---- verificacion del PTT
        private readonly CheckBadge _badge = new CheckBadge();
        private readonly Label _verTitle = Strong(), _verDetail = Note();
        private readonly ThemedCheck _phys = new ThemedCheck { Text = "He comprobado en el equipo que entró en TX y volvió a RX (confirmación mía: el programa no la mide)" };
        // ---- vumetros y TEST AUDIO
        private readonly LevelMeter _tMeter = new LevelMeter { Title = "TX", Dock = DockStyle.Fill }, _rMeter = new LevelMeter { Title = "RX", Dock = DockStyle.Fill };
        private readonly Label _audioHint = Note(), _audioWarn = Note(true);
        private readonly System.Windows.Forms.Timer _meterTimer = new System.Windows.Forms.Timer { Interval = 60 };
        private readonly Func<RxLevelSample> _rxLevel;
        private bool _audioRunning;
        private readonly ThemedNumber _quiet = Num(1, 60), _igPerMin = Num(1, 30), _bcnMin = Num(1, 1440);
        private readonly ThemedCheck _igRf = new ThemedCheck { Text = "iGate bidireccional: reenviar por RF los mensajes de APRS-IS dirigidos a estaciones oídas recientemente por RF (nunca q-construcciones, NOGATE/RFONLY)" };
        private readonly ThemedCheck _bcnRf = new ThemedCheck { Text = "Baliza RF automática (la primera baliza del perfil con destino RF)" };
        private readonly ThemedCheck _opLic = new ThemedCheck { Text = "Soy el titular del indicativo y tengo licencia vigente para transmitir en esta frecuencia." };
        private readonly ThemedInput _opCall = new ThemedInput { MaxLength = 12, Width = T.S(140) }, _bcnComment = new ThemedInput { MaxLength = 43, Width = T.S(380) }, _bcnVia = new ThemedInput { MaxLength = 20, Width = T.S(140) };
        private readonly FlatBtn _opEnable = Btn("Activar TX en el perfil", 220), _bcnCreate = Btn("Crear baliza RF (desactivada)", 260), _posNow = Btn("Enviar posición ahora (RF)", 260);
        private readonly Label _opResult = new Label { AutoSize = true, MaximumSize = new Size(T.S(880), 0), ForeColor = T.Muted, BackColor = Color.Transparent, Font = T.UiB };
        private PanelBox _headBox;
        /// <summary>Con el motor en marcha la transmision se enciende y apaga en «Transmision APRS»: aqui se oculta el controlador para no tener dos mandos.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden), System.ComponentModel.Browsable(false)]
        public bool SimpleTx { set { if (_headBox != null) _headBox.Visible = !value; } }
        private readonly Label _opState = new Label { AutoSize = true, ForeColor = T.Muted, BackColor = Color.Transparent, MaximumSize = new Size(T.S(880), 0) };
        private readonly ThemedNumber _level = Num(5, 100), _txDelay = Num(0, 2000), _txTail = Num(0, 1000), _maxTx = Num(1, 30), _minGap = Num(0, 3600), _perHour = Num(1, 360);
        // ---- controlador
        private readonly Label _txState = Strong(), _txReason = Note(), _txCfg = Note();
        private readonly FlatBtn _prepare = Btn("Preparar TX"), _enable = Btn("Habilitar TX…"), _disableTx = Btn("Desactivar TX ahora", 0, true), _resetBlock = Btn("Restablecer bloqueo"), _removeTx = Btn("Quitar TX del perfil");
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        private readonly Func<string, string> _askCallsign;
        private readonly ToolTip _tip = new ToolTip();
        // ---- pruebas y registro
        private readonly ThemedNumber _pttSecs = new ThemedNumber { Minimum = 1, Maximum = 5, DecimalPlaces = 1, Increment = 0.5m, Value = 2, Width = T.S(72) };
        private readonly Label _pttState2 = Strong();
        private const string AudioLabel = "2 · Probar audio (sin PTT)", PttLabel = "4 · Activar PTT (sin audio)";
        private readonly FlatBtn _tGen = Btn("1 · Generar trama y audio", 250), _tAudio = Btn(AudioLabel, 250), _tRest = Btn("3 · Reposo de RTS/DTR", 250), _tPtt = Btn(PttLabel, 250);
        private readonly FlatBtn _tCancel = Btn("Cancelar prueba", 0, true);
        // ---- entrada de audio RX (mismo perfil y mismo modelo que la pantalla de dispositivos; se guarda con «Guardar»)
        private readonly ThemedChoice _inDev = new ThemedChoice(), _inCh = new ThemedChoice();
        private readonly List<AudioDeviceInfo> _inDevOpts = new List<AudioDeviceInfo>(); private readonly List<ChannelOption> _inChOpts = new List<ChannelOption>();
        private readonly Label _inInfo = Note(); private readonly FlatBtn _inAdv = Btn("Inventario y detección ASIO…", 260);
        private readonly AudioSetupModel _am; private readonly Func<bool> _engineRunning; private readonly Action _openAdvanced;
        private readonly Label _testResult = new Label { AutoSize = true, MaximumSize = new Size(T.S(900), 0), ForeColor = T.Text, BackColor = Color.Transparent, Font = T.Ui, Margin = new Padding(T.S(12), T.S(4), 0, 0) };
        private readonly Label _pttHint2 = Note(true);
        private readonly ListBox _log = NewList(), _ready = NewList(), _issues = NewList();
        private readonly ThemedTabs _tabs = new ThemedTabs { Dock = DockStyle.Fill };
        private readonly Label _status = new Label { AutoSize = true, BackColor = Color.Transparent, ForeColor = T.Muted, Font = T.Ui, Anchor = AnchorStyles.Left, MaximumSize = new Size(T.S(700), 0) };
        private readonly FlatBtn _save = Btn("Guardar", 100), _close = Btn("Cerrar", 100);
        private int _logCount = -1, _ticks;

        // ---------------------------------------------------------------- fabricas con el estilo de la aplicacion
        private static Label Note(bool warn = false) { return new Label { AutoSize = true, MaximumSize = new Size(T.S(420), 0), ForeColor = warn ? T.Warn : T.Muted, BackColor = Color.Transparent, Font = T.Small, Margin = new Padding(0, T.S(2), 0, T.S(4)) }; }
        private static Label Strong() { return new Label { AutoSize = true, ForeColor = T.Text, BackColor = Color.Transparent, Font = T.UiB, Margin = new Padding(0, T.S(2), 0, T.S(2)) }; }
        private static Label Lbl(string text) { return new Label { Text = text, AutoSize = true, ForeColor = T.Text, BackColor = Color.Transparent, Font = T.Ui, Anchor = AnchorStyles.Left, Margin = new Padding(0, T.S(4), T.S(10), T.S(4)) }; }
        private static FlatBtn Btn(string text, int minW = 0, bool danger = false)
        {
            T.Ensure(); var b = new FlatBtn { Plain = true, Text = text, MinW = minW, Margin = new Padding(0, T.S(2), T.S(8), T.S(2)) };
            if (danger) b.Fill = Color.FromArgb(0x8E, 0x2F, 0x33); b.Fit(); return b;
        }
        private static ThemedNumber Num(int min, int max) { return new ThemedNumber { Minimum = min, Maximum = max, Width = T.S(76), Margin = new Padding(0, T.S(2), T.S(6), T.S(2)) }; }
        private static ListBox NewList()
        {
            var l = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = T.Track, ForeColor = T.Text, Font = T.Small, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = T.S(18), HorizontalScrollbar = true, IntegralHeight = false };
            l.DrawItem += (s, e) =>
            {
                if (e.Index < 0 || e.Index >= l.Items.Count) return; var txt = (string)l.Items[e.Index]; bool sel = (e.State & DrawItemState.Selected) != 0;
                using (var b = new SolidBrush(sel ? T.Sel : T.Track)) e.Graphics.FillRectangle(b, e.Bounds);
                TextRenderer.DrawText(e.Graphics, txt, T.Small, new Rectangle(e.Bounds.X + T.S(4), e.Bounds.Y, 100000, e.Bounds.Height), LineColor(txt), TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            };
            DarkNative.Scrollbars(l); return l;
        }
        private static Color LineColor(string s)
        {
            if (s.StartsWith("ERROR") || s.Contains("  ERROR ")) return T.Bad;
            if (s.StartsWith("Aviso") || s.StartsWith("✘")) return T.Warn;
            if (s.Contains("  TX    ")) return T.Muted;
            return T.Text;
        }
        private static void FillList(ListBox l, IEnumerable<string> lines)
        {
            var list = lines.ToList(); if (l.Items.Count == list.Count && list.Select((x, i) => (string)l.Items[i] == x).All(b => b)) return;      // sin cambios: no se repinta ni se pierde el desplazamiento
            lines = list;
            l.BeginUpdate(); l.Items.Clear(); int w = 0;
            foreach (var x in lines) { l.Items.Add(x); w = Math.Max(w, TextRenderer.MeasureText(x, T.Small).Width); }
            l.HorizontalExtent = w + T.S(12); l.EndUpdate();
        }

        /// <param name="askCallsign">Pide al operador que TECLEE su indicativo completo (habilitar TX: confirmacion explicita del controlador); devuelve null si cancela.</param>
        public RadioSetupForm(RadioSetupModel model, Func<string, string> askCallsign = null, Func<RxLevelSample> rxLevel = null, AudioSetupModel audio = null, Func<bool> engineRunning = null, Action openAdvanced = null)
        {
            _m = model; _rxLevel = rxLevel; _am = audio; _engineRunning = engineRunning; _openAdvanced = openAdvanced; _askCallsign = askCallsign ?? PromptCallsign;
            Fixed(_pttState, 330, 1); Fixed(_pttState2, 300, 1); Fixed(_verTitle, 440, 1); Fixed(_verDetail, 440, 3); Fixed(_ptHint, 520, 2); Fixed(_pttHint2, 560, 1); Fixed(_audioWarn, 500, 2); Fixed(_audioHint, 430, 2);
            Fixed(_testResult, 640, 3); Fixed(_txState, 560, 1); Fixed(_txReason, 480, 1); Fixed(_txCfg, 480, 1); Fixed(_status, 640, 2);
            foreach (var l in new[] { _txReason, _txCfg, _status }) l.AutoEllipsis = true;
            Text = "APRS Station 2.0 · Audio y Radio · perfil «" + _m.ProfileId + "»";
            AutoScaleMode = AutoScaleMode.None; Font = T.Ui; BackColor = T.Bg; ForeColor = T.Text; DarkNative.TitleBar(this);
            MinimumSize = new Size(T.S(1000), T.S(720)); Size = new Size(T.S(1100), Math.Min(T.S(960), Screen.PrimaryScreen.WorkingArea.Height - T.S(30))); StartPosition = FormStartPosition.CenterScreen;
            BuildLayout();
            _name.TextChanged += (s, e) => { if (!_loading) { _m.RadioName = _name.Text; RefreshStatus(); } };
            _freq.ValueChanged += (s, e) => { if (!_loading) { _m.FrequencyMhz = (double)_freq.Value; RefreshStatus(); } };
            _mode.SelectedIndexChanged += (s, e) => { if (!_loading && _mode.SelectedIndex >= 0 && _mode.SelectedIndex < _modeOpts.Count) { _m.Mode = _modeOpts[_mode.SelectedIndex].Role; RebuildAll(); } };
            _method.SelectedIndexChanged += (s, e) => { if (!_loading && _method.SelectedIndex >= 0 && _method.SelectedIndex < _methodOpts.Count) { _m.Method = _methodOpts[_method.SelectedIndex].Method; RebuildAll(); } };
            _port.SelectedIndexChanged += (s, e) => { if (!_loading) { _m.SerialPort = _port.SelectedIndex >= 1 && _port.SelectedIndex - 1 < _portOpts.Count ? _portOpts[_port.SelectedIndex - 1].Name : (_port.SelectedIndex == 0 ? "" : _m.SerialPort); RefreshStatus(); } };
            _invert.CheckedChanged += (s, e) => { if (!_loading) { _m.InvertPtt = _invert.Checked; RefreshStatus(); } };
            _phys.CheckedChanged += (s, e) => { if (!_syncing && !_loading) { _m.SetPhysicalConfirmation(_phys.Checked); RefreshStatus(); } };
            _refreshPorts.Click += (s, e) => RefreshPorts();
            _meterTimer.Tick += (s, e) => { UpdateMeters(); _badge.Pulse(DateTime.UtcNow); }; _meterTimer.Start();
            if (_m.Bench != null) _m.Bench.Changed += QueueTestRefresh;      // el estado activo se ve aunque la prueba dure 1 s
            _outDev.SelectedIndexChanged += (s, e) => { if (!_loading) ApplyOutput(); };
            _outCh.SelectedIndexChanged += (s, e) => { if (!_loading) ApplyOutput(); };
            _level.ValueChanged += (s, e) => { if (!_loading) { _m.TxLevelPercent = (int)_level.Value; RefreshStatus(); } };
            _tGen.Click += (s, e) => { var t = TestGenerate(); };
            _tAudio.Click += (s, e) => { var t = TestAudioButtonClick(); };
            _tRest.Click += (s, e) => { var t = TestRest(); };
            _tPtt.Click += (s, e) => { var t = QuickButtonClick(); };
            _tCancel.Click += (s, e) => CancelTest();
            _inDev.SelectedIndexChanged += (s, e) => { if (!_loading) OnInputDevice(); }; _inCh.SelectedIndexChanged += (s, e) => { if (!_loading) OnInputChannel(); };
            _inAdv.Click += (s, e) => { if (_openAdvanced != null) { _openAdvanced(); RebuildAll(); } }; _inAdv.Visible = _openAdvanced != null;
            foreach (var n in new[] { _quiet, _igPerMin, _bcnMin }) n.ValueChanged += (s, e) => { if (!_loading) ReadOperation(); };
            _opEnable.Click += (s, e) => OpEnable(); _bcnCreate.Click += (s, e) => OpCreateBeacon(); _posNow.Click += (s, e) => OpSendPosition();
            _opLic.CheckedChanged += (s, e) => RefreshOp(); _opCall.TextChanged += (s, e) => RefreshOp();
            _igRf.CheckedChanged += (s, e) => { if (!_loading) ReadOperation(); }; _bcnRf.CheckedChanged += (s, e) => { if (!_loading) ReadOperation(); };
            foreach (var n in new[] { _txDelay, _txTail, _maxTx, _minGap, _perHour }) n.ValueChanged += (s, e) => { if (!_loading) ReadTimings(); };
            _prepare.Click += (s, e) => PrepareTx();
            _enable.Click += (s, e) => EnableTx();
            _disableTx.Click += (s, e) => DisableTx();
            _resetBlock.Click += (s, e) => ResetBlock();
            _removeTx.Click += (s, e) => RemoveTxFromProfile();
            _timer.Tick += (s, e) =>
            {
                ++_ticks; if (_host == null || _engineRunning == null || !_engineRunning()) _m.TxTick(_ticks % 5 == 0);          // dentro de la Configuracion y con el motor en marcha no se actua sobre su controlador (lo lleva el motor)
                _periodic = true; try { RefreshStatus(); } finally { _periodic = false; }
            };         // la vigilancia del controlador la hace la propia ventana (sin hilos ni servicios)
            _save.Click += (s, e) => { string m; SaveNow(out m); };
            _close.Click += (s, e) => Close();
            RebuildAll();
            _timer.Start();
        }

        private int _pending;
        /// <summary>Los cambios del banco llegan desde el hilo de la prueba: se agrupan en UN refresco ligero de la interfaz (sin recalcular validaciones).</summary>
        private void QueueTestRefresh()
        {
            if (System.Threading.Interlocked.Exchange(ref _pending, 1) == 1) return;
            var h = _host ?? (Control)this;                 // incrustada en la configuracion, el hilo de la interfaz es el de la ventana anfitriona
            try { if (h.IsHandleCreated && !IsDisposed) h.BeginInvoke(new Action(() => { System.Threading.Interlocked.Exchange(ref _pending, 0); RefreshTests(); })); else System.Threading.Interlocked.Exchange(ref _pending, 0); }
            catch (Exception) { System.Threading.Interlocked.Exchange(ref _pending, 0); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e) { ReleaseBench(); base.OnFormClosing(e); }

        /// <summary>Al cerrar la ventana que muestra estos controles: cancela la prueba en curso y suelta el PTT.</summary>
        internal void ReleaseBench()
        {
            // Cerrar la pantalla CANCELA la prueba en curso y espera (acotado) a que suelte el PTT y corte el audio.
            _m.ManualTx?.Close("cierre de la pantalla");                           // sin autorizacion ni canal armado al cerrar
            var b = _m.Bench;
            if (b != null && b.Busy)
            {
                b.Cancel(); var t0 = DateTime.UtcNow;
                while (b.Busy && (DateTime.UtcNow - t0).TotalSeconds < 5) { Application.DoEvents(); Thread.Sleep(20); }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _timer.Dispose(); _meterTimer.Dispose(); }
            base.Dispose(disposing);
        }

        // ---------------------------------------------------------------- interfaz programable (usada por las pruebas)
        public RadioSetupModel GetModel() { return _m; }
        public string[] IssueTexts() { return _issues.Items.Cast<object>().Select(o => o.ToString()).ToArray(); }
        public string[] ReadinessTexts() { return _ready.Items.Cast<object>().Select(o => o.ToString()).ToArray(); }
        public string[] MethodTexts() { return _method.Items.ToArray(); }
        public string[] PortTexts() { return _port.Items.ToArray(); }
        public string StatusText() { return _status.Text; }
        public string TxStateLabel() { return _txState.Text; }
        public string TxReasonLabel() { return _txReason.Text; }
        public string TxConfigLabel() { return _txCfg.Text; }
        public bool PrepareEnabled() { return _prepare.Enabled; }
        public bool EnableEnabled() { return _enable.Enabled; }
        public bool ResetEnabled() { return _resetBlock.Enabled; }
        public bool DisableTxEnabled() { return _disableTx.Enabled; }
        public bool RemoveTxEnabled() { return _removeTx.Enabled; }
        public bool SaveEnabled() { return _save.Enabled; }
        public string[] LogTexts() { return _log.Items.Cast<object>().Select(o => o.ToString()).ToArray(); }
        public string TestResultText() { return _testResult.Text; }
        public string PttStateText() { return _pttState.Text; }
        public string[] OutputTexts() { return _outDev.Items.ToArray(); }
        public bool TestButtonsEnabled() { return _tGen.Enabled && _tRest.Enabled; }          // «Probar audio» y «Activar PTT» tienen sus propios requisitos (salida elegida, COM): ver TestAudioEnabled() y QuickEnabled()
        public bool CancelEnabled() { return _tCancel.Enabled; }
        public string[] InputDeviceTexts() { return _inDev.Items.ToArray(); }
        public string[] InputChannelTexts() { return _inCh.Items.ToArray(); }
        public string InputInfoText() { return _inInfo.Text; }
        public bool InputEditable() { return _inDev.Enabled && _inCh.Enabled; }
        public void ChooseInputDevice(int index) { _inDev.SelectedIndex = index; }
        public void ChooseInputChannel(int index) { _inCh.SelectedIndex = index; }
        public int InputDeviceIndex() { return _inDev.SelectedIndex; }
        public int InputChannelIndex() { return _inCh.SelectedIndex; }
        public bool HasAudioModel { get { return _am != null; } }
        public void SelectTab(int i) { _tabs.SelectedIndex = i; Application.DoEvents(); }
        public int TabCount { get { return _tabs.TabCount; } }
        public string[] TabNames() { return _tabs.TabNames; }
        public void SetPttSeconds(decimal s) { _pttSecs.Value = Math.Max(_pttSecs.Minimum, Math.Min(_pttSecs.Maximum, s)); }
        public void ForceRefresh() { RefreshStatus(); }
        public void ApplyEdits(Action<RadioSetupModel> edit) { edit(_m); RebuildAll(); }
        public string PttHintText() { return _ptHint.Text; }
        public string AudioWarnText() { return _audioWarn.Text; }
        public PttCheckKind CheckKind { get { return _badge.Kind; } }
        public string CheckTitleText() { return _verTitle.Text; }
        public string CheckDetailText() { return _verDetail.Text; }
        public bool PhysicalChecked() { return _phys.Checked; }
        public bool PhysicalEnabled() { return _phys.Enabled; }
        /// <summary>Equivale a marcar o desmarcar la casilla de confirmacion fisica.</summary>
        public void SetPhysical(bool on) { _phys.Checked = on; }
        public string QuickText() { return _tPtt.Text; }
        public bool QuickEnabled() { return _tPtt.Enabled; }
        public bool QuickRunning { get { return _quickRunning; } }
        public string TestAudioText() { return _tAudio.Text; }
        public bool TestAudioEnabled() { return _tAudio.Enabled; }
        public bool AudioRunning { get { return _audioRunning; } }
        public string AudioHintText() { return _audioHint.Text; }
        public string TxMeterText() { return _tMeter.Description(); }
        public string RxMeterText() { return _rMeter.Description(); }
        public double TxMeterPeakDb { get { return _tMeter.PeakDb; } }
        public double TxMeterRmsDb { get { return _tMeter.RmsDb; } }
        public bool TxMeterClipped { get { return _tMeter.Clipped; } }
        public double RxMeterPeakDb { get { return _rMeter.PeakDb; } }
        public void RefreshMeters() { UpdateMeters(); }

        /// <summary>Auditoria del tema: controles estandar del sistema (claros) o con fondo claro que no deberian existir en esta ventana. Vacia = tema oscuro completo.</summary>
        public List<string> ThemeViolations()
        {
            var bad = new List<string>(); Walk(this, bad); return bad;
        }
        private static void Walk(Control c, List<string> bad)
        {
            foreach (Control k in c.Controls)
            {
                string n = k.GetType().Name + (k.Text.Length > 0 && k.Text.Length < 30 ? " «" + k.Text + "»" : "");
                if (k is Button || k is ComboBox || k is NumericUpDown || k is CheckBox || k is RadioButton || k is TabControl || k is GroupBox || k is DateTimePicker) bad.Add("control estándar del sistema: " + n);
                else if (!(k is ThemedNumber || k is ThemedInput || k is ThemedChoice || k is ThemedCheck || k is FlatBtn || k is LevelMeter || k is CheckBadge))
                {
                    Color bg = k.BackColor; if (bg != Color.Transparent && Lum(bg) > 0.35) bad.Add("fondo claro en " + n + " (" + bg.Name + ")");
                    if (k is Label && k.ForeColor != Color.Transparent && Lum(k.ForeColor) < 0.30) bad.Add("texto oscuro sobre fondo oscuro en " + n);
                }
                if (!(k is ThemedNumber || k is ThemedInput)) Walk(k, bad);
            }
        }
        private static double Lum(Color c) { return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0; }

        public bool SaveNow(out string message)
        {
            ReadTimings();
            var r = _m.Save(); bool audioSaved = false; string audioMsg = "";
            if (r.Saved && _am != null && _am.Input.Changed) { var ar = _am.Save(); audioSaved = ar.Saved; if (!ar.Saved) audioMsg = " La entrada RX NO se guardó: " + (ar.Issues.FirstOrDefault(i => i.Severity == Severity.Error)?.Message ?? "revise los avisos."); }
            RebuildAll();
            message = r.Saved ? "Guardado en el perfil. TX no se modificó." + (audioSaved ? " Entrada RX guardada: se aplica al iniciar el motor." : "") + audioMsg : "No se guardó: " + (r.Issues.FirstOrDefault(i => i.Severity == Severity.Error) != null ? r.Issues.First(i => i.Severity == Severity.Error).Message : "revise los avisos.");
            _status.Text = message; _status.ForeColor = r.Saved ? T.Ok : T.Bad;
            return r.Saved;
        }

        /// <summary>ORDEN PRIORITARIA: bloquea al instante nuevas solicitudes y pide detener la actual. El texto distingue SIMULADA de confirmada.</summary>
        public void DisableTx()
        {
            var r = _m.DisableTxNow();
            _status.Text = "TX desactivado. " + r.Text; _status.ForeColor = r.PhysicalReleaseConfirmed ? T.Ok : T.Warn;
            RebuildAll();
        }

        public void PrepareTx()
        {
            var r = _m.PrepareTx();
            var first = r.Issues.FirstOrDefault(i => i.Severity == Severity.Error);
            _status.Text = r.Ok ? "Requisitos cumplidos: TX PREPARADO (falta la confirmación del operador)." : "No se puede preparar TX: " + (first != null ? first.Message : "revise los avisos.")
                + (_m.ManualTx != null && !_m.TxEnabled ? "  Esta es la vía PERMANENTE (exige tx.enabled en el perfil). La prueba manual NO la usa: vaya a «Transmisión de prueba»." : "");
            _status.ForeColor = r.Ok ? T.Ok : T.Bad;
            RebuildAll();
        }

        public void EnableTx()
        {
            var typed = _askCallsign(_m.Controller == null ? "" : "Para habilitar TX escriba su indicativo completo (con SSID) tal como figura en el perfil:");
            if (typed == null) { _status.Text = "Habilitación cancelada."; _status.ForeColor = T.Warn; return; }
            var r = _m.EnableTx(typed);
            _status.Text = r.Message + (r.Enabled && _m.TransportSimulated ? " (SIMULADO: nada se transmite)" : ""); _status.ForeColor = r.Enabled ? T.Warn : T.Bad;
            RebuildAll();
        }

        public void ResetBlock()
        {
            var r = _m.ResetTxBlock("restablecido desde la pantalla Radio y PTT");
            _status.Text = r.Message; _status.ForeColor = r.Enabled ? T.Ok : T.Bad;
            RebuildAll();
        }

        /// <summary>Quita la configuracion de TX del perfil guardado (distinto de desactivar la autorizacion en curso).</summary>
        public void RemoveTxFromProfile()
        {
            var r = _m.RemoveTxFromProfile();
            _status.Text = r.Saved ? "Configuración de TX quitada del perfil." : "No se pudo quitar TX del perfil: " + (r.Issues.FirstOrDefault() != null ? r.Issues.First().Message : "error desconocido");
            _status.ForeColor = r.Saved ? T.Ok : T.Bad;
            RebuildAll();
        }

        /// <summary>Dialogo de habilitacion de TX (teclear el indicativo): es la confirmacion del CONTROLADOR, no de los tests. Con el mismo tema.</summary>
        private static string PromptCallsign(string prompt)
        {
            using (var dlg = new Form { Text = "Confirmar habilitación de TX", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, ClientSize = new Size(T.S(520), T.S(170)), BackColor = T.Bg, ForeColor = T.Text, Font = T.Ui })
            {
                DarkNative.TitleBar(dlg);
                var lbl = new Label { Text = prompt, AutoSize = false, Left = T.S(14), Top = T.S(14), Width = T.S(492), Height = T.S(48), ForeColor = T.Text, BackColor = Color.Transparent };
                var box = new ThemedInput { Left = T.S(14), Top = T.S(70), Width = T.S(492) };
                var ok = new FlatBtn { Plain = true, Text = "Habilitar", Fill = T.Sel, MinW = 100, Left = T.S(304), Top = T.S(122) }; ok.Fit(); ok.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; };
                var cancel = new FlatBtn { Plain = true, Text = "Cancelar", MinW = 100, Left = T.S(412), Top = T.S(122) }; cancel.Fit(); cancel.Click += (s, e) => { dlg.DialogResult = DialogResult.Cancel; };
                dlg.Controls.AddRange(new Control[] { lbl, box, ok, cancel }); dlg.CancelButton = new Button { DialogResult = DialogResult.Cancel };
                return dlg.ShowDialog() == DialogResult.OK ? box.Text : null;
            }
        }

        public void RefreshPorts() { _m.RefreshPorts(); RebuildAll(); }

        public Bitmap Render()
        {
            StartPosition = FormStartPosition.Manual; Location = new Point(-20000, -20000); ShowInTaskbar = false;
            Show(); Application.DoEvents(); PerformLayout(); Application.DoEvents();
            var bmp = new Bitmap(Width, Height); DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
            Hide(); return bmp;
        }

        // ---------------------------------------------------------------- pruebas (sin confirmaciones modales)
        private void ApplyOutput()
        {
            AudioDeviceInfo dev = _outDev.SelectedIndex >= 1 && _outDev.SelectedIndex - 1 < _devOpts.Count ? _devOpts[_outDev.SelectedIndex - 1] : null;
            _m.SelectOutput(dev, Math.Max(0, _outCh.SelectedIndex)); RefreshStatus();
        }

        private void ShowResult(BenchResult r)
        {
            _testResult.Text = (r.Ok ? "✔  " : "✘  ") + r.Message; _testResult.ForeColor = r.Ok ? T.Ok : T.Bad;
            _status.Text = r.Ok ? "Prueba correcta." : "Prueba sin éxito: ver el registro."; _status.ForeColor = r.Ok ? T.Ok : T.Bad;
            RefreshStatus();
        }

        private async Task RunBench(Func<BenchResult> op)
        {
            BenchResult r;
            _testResult.Text = "En curso…"; _testResult.ForeColor = T.Muted; RefreshStatus();
            try { r = await Task.Run(op); }
            catch (Exception e) { r = new BenchResult(false, "Error inesperado: " + e.Message); }
            if (!IsDisposed) ShowResult(r);
        }

        /// <summary>1 · Trama AX.25 y audio AFSK. No abre dispositivos.</summary>
        public Task TestGenerate() { if (_m.Bench == null) return Task.CompletedTask; ReadTimings(); return RunBench(() => _m.GenerateTest()); }
        /// <summary>2 · Audio por la salida elegida, SIN PTT.</summary>
        public Task TestAudio() { if (_m.Bench == null) return Task.CompletedTask; ReadTimings(); return RunBench(() => _m.AudioTest()); }
        /// <summary>3 · Reposo de RTS/DTR.</summary>
        public Task TestRest() { if (_m.Bench == null) return Task.CompletedTask; ReadTimings(); return RunBench(() => _m.PttRestTest()); }
        /// <summary>4 · PTT SIN audio, acotado (1–5 s). Sin ventana de confirmacion: el aviso esta junto al boton.</summary>
        public Task TestPtt()
        {
            if (_m.Bench == null || _m.Bench.Busy) return Task.CompletedTask;
            ReadTimings(); double secs = (double)_pttSecs.Value; _pttTesting = true;
            return RunPttFlow(() => _m.PttTest(secs));
        }
        private async Task RunPttFlow(Func<BenchResult> op)
        {
            try { await RunBench(op); }
            finally { _pttTesting = false; _quickRunning = false; if (!IsDisposed) { RefreshStatus(); UpdateMeters(); } }
        }

        /// <summary>«Activar PTT (sin audio)» de la pestaña Pruebas: la operacion «PTT sin audio» (COM, linea y polaridad configurados) durante la duracion elegida (1–5 s), SIN ventana de confirmacion (el aviso va junto al boton).
        /// PUEDE EMITIR PORTADORA. Pulsado durante la prueba, la CANCELA. Es el unico control de esta prueba: no hay un segundo boton en otra pestana.</summary>
        public Task QuickButtonClick()
        {
            if (_m.Bench == null) return Task.CompletedTask;
            if (_quickRunning) { CancelTest(); return Task.CompletedTask; }
            if (_m.Bench.Busy) return Task.CompletedTask;                  // sin pruebas simultaneas
            ReadTimings(); double secs = (double)_pttSecs.Value; _quickRunning = true; _pttTesting = true;
            return RunPttFlow(() => _m.PttTest(secs));
        }

        /// <summary>«Probar audio (sin PTT)» de la pestana Pruebas: genera la señal con el modulador existente y la reproduce por la salida y el canal elegidos. SIN PTT, sin COM y SIN ventana de confirmacion. Pulsado durante la prueba, la CANCELA.</summary>
        public Task TestAudioButtonClick()
        {
            if (_m.Bench == null) return Task.CompletedTask;
            if (_audioRunning) { CancelTest(); return Task.CompletedTask; }
            if (_m.Bench.Busy) return Task.CompletedTask;
            ReadTimings(); _audioRunning = true; return RunAudio();
        }
        private async Task RunAudio()
        {
            try { await RunBench(() => _m.AudioTest()); }
            finally { _audioRunning = false; if (!IsDisposed) { RefreshStatus(); UpdateMeters(); } }
        }

        public void CancelTest() { _m.CancelTest(); _status.Text = "Cancelando la prueba…"; _status.ForeColor = T.Warn; }

        private static string DbText(double v) { return v <= -119 ? "−∞" : v.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture).Replace("-", "−"); }

        /// <summary>Refresco de los vumetros (cada 60 ms): TX a partir del PCM entregado, RX a partir de la lectura que da la aplicacion.</summary>
        private void UpdateMeters()
        {
            if (IsDisposed) return;
            var now = DateTime.UtcNow;
            if (_m.Bench == null) _tMeter.SetLevels(false, -120, -120, false, false, "sin banco de pruebas", T.Muted, now); else MeterFeed.Tx(_tMeter, _m.Bench.AudioMeter, now);
            RxLevelSample rx = null; try { rx = _rxLevel != null ? _rxLevel() : null; } catch (Exception) { }
            MeterFeed.Rx(_rMeter, rx, _rxLevel == null ? "sin lectura (la aplicación no la ofrece aquí)" : "sin datos (motor detenido o sin puente ASIO)", now);
        }

        // ---------------------------------------------------------------- construccion
        private static TableLayoutPanel Rows(params object[][] rows)
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = Color.Transparent };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int r = 0;
            foreach (var row in rows)
            {
                string label = (string)row[0]; var ctl = (Control)row[1];
                bool stretch = ctl is ThemedChoice || ctl is ThemedInput || ctl is LevelMeter || ctl is TableLayoutPanel;
                if (label != null) { t.Controls.Add(Lbl(label), 0, r); ctl.Margin = new Padding(0, T.S(2), 0, T.S(2)); if (stretch) ctl.Anchor = AnchorStyles.Left | AnchorStyles.Right; t.Controls.Add(ctl, 1, r); }
                else { t.SetColumnSpan(ctl, 2); t.Controls.Add(ctl, 0, r); }
                r++;
            }
            return t;
        }
        private static object[] Row(string label, Control c) { return new object[] { label, c }; }

        private static PanelBox Box(string title, Control inner, bool fill = false)
        {
            var b = new PanelBox { Title = title, Dock = DockStyle.Fill, Margin = new Padding(0, 0, T.S(10), T.S(10)) };
            b.Padding = new Padding(T.S(12), PanelBox.HeadH + T.S(10), T.S(12), T.S(10));
            if (!fill) { b.AutoSize = true; b.AutoSizeMode = AutoSizeMode.GrowAndShrink; }
            inner.Dock = fill ? DockStyle.Fill : DockStyle.Top; b.Controls.Add(inner); return b;
        }

        private static FlowLayoutPanel Flow(params Control[] c) { var f = new FlowLayoutPanel { AutoSize = true, WrapContents = true, BackColor = Color.Transparent, Margin = new Padding(0) }; f.Controls.AddRange(c); return f; }

        private void BuildLayout()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(T.S(12)), BackColor = T.Bg };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var head = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, BackColor = Color.Transparent };
            _txCfg.Margin = new Padding(T.S(14), T.S(2), 0, T.S(4)); var info2 = Flow(_txReason, _txCfg);
            head.Controls.Add(_txState); head.Controls.Add(info2);
            var hb = Flow(_prepare, _enable, _disableTx, _resetBlock, _removeTx); hb.Margin = new Padding(0, T.S(6), 0, 0); head.Controls.Add(hb);
            var headBox = _headBox = Box("Controlador de TX · autoridad única (la pantalla solo muestra y pide)", head); headBox.Margin = new Padding(0, 0, 0, T.S(10));
            root.Controls.Add(headBox, 0, 0);

            // ---- pestana 1: configuracion
            var pageCfg = _tabs.AddPage("Configuración");
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = T.Bg, Padding = new Padding(0, T.S(12), 0, 0) }; DarkNative.Scrollbars(scroll);
            var cfg = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, BackColor = T.Bg };
            cfg.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var cols = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = T.Bg };
            cols.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46)); cols.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            var left = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, BackColor = Color.Transparent };
            left.Controls.Add(Box("Transceptor (informativo)", _pRadio = Rows(Row("Nombre o modelo", _name), Row("Frecuencia (MHz)", _freq), new object[] { null, NoteText("Solo informativo: no se conecta al equipo ni se presume compatibilidad. 0 = sin indicar.") })));
            left.Controls.Add(Box("Modalidad", Rows(Row("Modalidad", _mode), new object[] { null, _modeInfo })));
            cols.Controls.Add(left, 0, 0);
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, BackColor = Color.Transparent };
            cols.Controls.Add(right, 1, 0);

            _badge.Margin = new Padding(0, T.S(2), T.S(8), 0);
            var verRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = Color.Transparent };
            verRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); verRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var verText = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, BackColor = Color.Transparent };
            _phys.MaximumSize = new Size(T.S(500), 0); _phys.Margin = new Padding(0, T.S(6), 0, 0);
            verText.Controls.Add(_verTitle); verText.Controls.Add(_verDetail);
            verRow.Controls.Add(_badge, 0, 0); verRow.Controls.Add(verText, 1, 0);
            _methodInfo.MaximumSize = new Size(T.S(500), 0); _unavailable.MaximumSize = new Size(T.S(500), 0);
            right.Controls.Add(Box("PTT por puerto COM", _pPtt = Rows(
                Row("Método", _method), new object[] { null, _methodInfo }, new object[] { null, _unavailable },
                Row("Puerto COM", _port),
                new object[] { null, Flow(_refreshPorts) }, new object[] { null, _ptHint },
                new object[] { null, _invert }, Row("Línea PTT", _pttState),
                new object[] { null, new Label { Height = T.S(8), BackColor = Color.Transparent } },
                new object[] { null, verRow }, new object[] { null, _phys })));
            cfg.Controls.Add(cols);

            left.Controls.Add(Box("Entrada de audio RX", _pAudioRx = Rows(
                Row("Dispositivo", _inDev), Row("Canal", _inCh), new object[] { null, _inInfo }, new object[] { null, Flow(_inAdv) })));
            left.Controls.Add(Box("Salida de audio TX", _pAudioTx = Rows(
                Row("Dispositivo", _outDev), Row("Canal", _outCh), Row("Nivel AFSK (%)", _level), new object[] { null, _audioHint },
                new object[] { null, NoteText("Solo salidas WinMM; no cambia la entrada de recepción. Ajuste el nivel con el medidor de la interfaz de audio.") })));
            var txRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = Color.Transparent };
            txRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); txRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            txRow.Controls.Add(_tMeter, 0, 0);
            right.Controls.Add(Box("Vúmetros de audio (dBFS)", _pMeters = Rows(
                Row("TX", txRow), new object[] { null, _audioWarn },
                Row("RX", _rMeter),
                new object[] { null, NoteText("TX: PCM entregado al dispositivo («enviado» no es «verificado externamente»). RX: entrada de recepción, solo lectura.", 500) })));

            var timing = Rows(Row("Retardo PTT→audio (ms)", _txDelay), Row("Liberación PTT (ms)", _txTail), Row("Máx. duración (s)", _maxTx), Row("Separación mínima (s)", _minGap), Row("Máx. por hora (tx)", _perHour),
                new object[] { null, NoteText("Los límites los aplica el controlador cuando TX esté habilitado.") });
            left.Controls.Add(Box("Temporizaciones y límites de TX", _pTiming = timing));
            scroll.Controls.Add(cfg); pageCfg.Controls.Add(scroll);

            // ---- pestana 2: pruebas y registro
            var pageTest = _tabs.AddPage("Pruebas y registro");
            var tests = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = Color.Transparent };
            tests.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); tests.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Action<Control, Control> add = (btn, txt) => { int r = tests.RowCount++; btn.Margin = new Padding(0, T.S(3), T.S(12), T.S(3)); tests.Controls.Add(btn, 0, r); txt.Margin = new Padding(0, T.S(6), 0, T.S(3)); tests.Controls.Add(txt, 1, r); };
            add(_tGen, NoteText("Valida la trama de prueba, la pasa a AX.25 y genera el audio AFSK 1200 Bd. No abre ningún dispositivo ni puerto.", 700));
            add(_tAudio, NoteText("Reproduce ese audio por la salida elegida. NO acciona el PTT (se rechaza con PTT por VOX, que transmitiría).", 700));
            add(_tRest, NoteText("Abre el puerto, deja RTS y DTR en reposo y lee su estado según el controlador de Windows. Sin audio.", 700));
            add(_tPtt, Flow(Lbl("Duración"), _pttSecs, Lbl("s (máx. 5)"), _pttHint2));
            var tbar = Flow(_tCancel, Lbl("PTT:"), _pttState2, _testResult); tbar.Margin = new Padding(0, 0, 0, T.S(8));
            var logBox = Box("Registro de operaciones y resultados", FramedList(_log), true);
            var testRoot = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = T.Bg, Padding = new Padding(0, T.S(12), 0, 0) };
            testRoot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            testRoot.RowStyles.Add(new RowStyle(SizeType.AutoSize)); testRoot.RowStyles.Add(new RowStyle(SizeType.AutoSize)); testRoot.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            testRoot.Controls.Add(Box("Operaciones separadas · solo «Activar PTT» puede emitir portadora", tests), 0, 0); testRoot.Controls.Add(tbar, 0, 1); testRoot.Controls.Add(logBox, 0, 2);
            pageTest.Controls.Add(testRoot); _pTests = testRoot;

            // ---- pestana 3: preparacion y avisos
            var pageInfo = _tabs.AddPage("Preparación y avisos");
            var info = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = T.Bg, Padding = new Padding(0, T.S(12), 0, 0) };
            info.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); info.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            info.Controls.Add(Box("Preparación para TX (informativo)", FramedList(_ready), true), 0, 0); info.Controls.Add(Box("Avisos y errores de validación", FramedList(_issues), true), 1, 0);
            pageInfo.Controls.Add(info); _pReady = info;

            root.Controls.Add(_tabs, 0, 1);

            var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, BackColor = Color.Transparent, Margin = new Padding(0, T.S(8), 0, 0) };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _save.Fill = T.Sel; _save.Margin = new Padding(0, 0, T.S(8), 0); _close.Margin = new Padding(0);
            bottom.Controls.Add(_status, 0, 0); bottom.Controls.Add(_save, 1, 0); bottom.Controls.Add(_close, 2, 0);
            root.Controls.Add(bottom, 0, 2);
            Controls.Add(root);
        }

        // ---------------------------------------------------------------- piezas para la ventana unica de configuracion (cada ajuste se edita en un solo lugar)
        private TableLayoutPanel _pRadio, _pPtt, _pAudioRx, _pAudioTx, _pMeters, _pTiming, _pTests, _pReady; private Control _host;
        /// <summary>El modelo o los controles cambiaron (la ventana anfitriona revisa la validacion y los resumenes).</summary>
        internal event Action ModelChanged;
        internal TableLayoutPanel PartRadio { get { return _pRadio; } }
        internal TableLayoutPanel PartPtt { get { return _pPtt; } }
        internal TableLayoutPanel PartAudioRx { get { return _pAudioRx; } }
        internal TableLayoutPanel PartAudioTx { get { return _pAudioTx; } }
        internal TableLayoutPanel PartMeters { get { return _pMeters; } }
        internal TableLayoutPanel PartTiming { get { return _pTiming; } }
        internal TableLayoutPanel PartTests { get { return _pTests; } }
        internal TableLayoutPanel PartReady { get { return _pReady; } }
        internal ThemedChoice ModeChoice { get { return _mode; } }
        internal Label ModeInfo { get { return _modeInfo; } }
        internal ThemedCheck IgateRfCheck { get { return _igRf; } }
        internal ThemedNumber IgatePerMinute { get { return _igPerMin; } }
        internal ThemedNumber QuietSecondsBox { get { return _quiet; } }
        internal Label StatusLine { get { return _status; } }
        internal void AttachTo(Control host) { _host = host; }

        /// <summary>Las operaciones de prueba, el registro y la preparacion con los mismos grupos y filas que el resto de la Configuracion (sin recuadros). Los avisos del perfil los muestra la pantalla anfitriona.</summary>
        internal void AddTestsTo(FlowLayoutPanel page)
        {
            Action<string, string, Control[]> op = (label, hint, c) => { page.Controls.Add(new SettingRow(label, c)); if (hint.Length > 0) page.Controls.Add(SettingsUi.Hint(hint)); };
            Func<string, Label> inline = s => new Label { Text = s, AutoSize = true, ForeColor = T.Muted, Padding = new Padding(0, T.S(5), 0, 0) };
            foreach (var b in new[] { _tGen, _tAudio, _tRest, _tPtt }) { b.MinW = 230; b.Fit(); }
            page.Controls.Add(SettingsUi.Header("Operaciones de prueba · solo «Activar PTT (sin audio)» acciona la línea y puede emitir portadora"));
            op("Trama y audio", "Genera el audio AFSK 1200 Bd de una trama de prueba. No abre ningún dispositivo ni puerto.", new Control[] { _tGen });
            op("Salida de audio", "Reproduce ese audio por la salida elegida, sin PTT (se rechaza con PTT por VOX).", new Control[] { _tAudio });
            op("Líneas en reposo", "Abre el puerto, deja RTS y DTR en reposo y lee su estado. Sin audio.", new Control[] { _tRest });
            op("PTT sin audio", "Acciona RTS/DTR: puede emitir portadora. Si hay un equipo conectado, entrará en TX.", new Control[] { _tPtt, inline("Duración"), _pttSecs, inline("s (máx. 5)") });
            _pttHint2.AutoSize = true; _pttHint2.MaximumSize = new Size(SettingsUi.Width - SettingsUi.LabelW, 0); _pttHint2.Margin = new Padding(SettingsUi.LabelW, 0, 0, T.S(6)); page.Controls.Add(_pttHint2);
            _pttState2.Size = new Size(T.S(260), T.S(22)); op("Prueba en curso", "", new Control[] { _tCancel, _pttState2 });
            _testResult.MaximumSize = new Size(SettingsUi.Width - SettingsUi.LabelW, 0); _testResult.Size = new Size(SettingsUi.Width - SettingsUi.LabelW, T.S(36)); _testResult.Margin = new Padding(SettingsUi.LabelW, 0, 0, 0); page.Controls.Add(_testResult);
            page.Controls.Add(SettingsUi.Header("Registro de operaciones"));
            var log = FramedList(_log); log.Dock = DockStyle.None; log.Size = new Size(SettingsUi.Width, T.S(130)); page.Controls.Add(log);
            page.Controls.Add(SettingsUi.Header("Preparación para transmitir"));
            var ready = FramedList(_ready); ready.Dock = DockStyle.None; ready.Size = new Size(SettingsUi.Width, T.S(110)); page.Controls.Add(ready);
        }
        internal void ChangeMode(StationRole role) { _m.Mode = role; RebuildAll(); }
        private bool _locked;
        /// <summary>Motor en marcha: los ajustes quedan de solo lectura (las pruebas siguen disponibles; el silencio y el reenvio a radio se aplican en vivo).</summary>
        internal void SetLocked(bool locked) { if (_locked == locked) return; _locked = locked; ApplyLock(); if (!locked) RebuildAll(); }
        private void ApplyLock()
        {
            foreach (var c in new Control[] { _name, _freq, _mode, _method, _port, _refreshPorts, _invert, _outDev, _outCh, _level, _txDelay, _txTail, _maxTx, _minGap, _perHour }) c.Enabled = !_locked;
        }
        /// <summary>Confirma los numeros escritos que aun no se hayan aplicado.</summary>
        internal void Flush() { foreach (var n in new[] { _freq, _level, _txDelay, _txTail, _maxTx, _minGap, _perHour, _quiet, _igPerMin }) n.Flush(); }

        private static Label NoteText(string text, int maxW = 420) { var l = Note(); l.Text = text; l.MaximumSize = new Size(T.S(maxW), 0); return l; }
        private static Panel FramedList(ListBox l) { var p = new Panel { BackColor = T.Line, Padding = new Padding(1), Dock = DockStyle.Fill }; p.Controls.Add(l); return p; }

        // ---------------------------------------------------------------- refresco
        private void OpEnable()
        {
            var r = _m.EnableTxInProfile(_opCall.Text, _opLic.Checked);
            ShowOp(r.Saved ? "TX activado en el perfil. El controlador sigue deshabilitado hasta que lo habilite." : "No se activó: " + string.Join(" ", r.Issues.Where(i => i.Severity == Severity.Error).Select(i => i.Message)), r.Saved);
            if (r.Saved) { _opLic.Checked = false; _opCall.Text = ""; }
            RebuildAll();
        }

        private void OpCreateBeacon()
        {
            var r = _m.CreateRfBeacon(_bcnComment.Text, _bcnVia.Text, (int)_bcnMin.Value);
            ShowOp(r.Saved ? "Baliza RF creada, desactivada. Actívela con su casilla y Guardar." : "No se creó: " + string.Join(" ", r.Issues.Where(i => i.Severity == Severity.Error).Select(i => i.Message)), r.Saved);
            RebuildAll();
        }

        private void OpSendPosition()
        {
            var f = _m.SendPositionNow; var r = f == null ? (false, "No disponible en esta pantalla.") : f();
            ShowOp(r.Item2, r.Item1);
        }

        private void ShowOp(string text, bool ok) { _opResult.Text = (ok ? "✔ " : "✘ ") + text; _opResult.ForeColor = ok ? T.Ok : T.Bad; }

        private void RefreshOp()
        {
            if (IsDisposed) return;
            _opEnable.Enabled = !_m.TxEnabled && _opLic.Checked && string.Equals(_opCall.Text.Trim(), _m.Callsign, StringComparison.OrdinalIgnoreCase) && !_m.HasUnsavedChanges;
            _opLic.Enabled = _opCall.Enabled = !_m.TxEnabled;
            _bcnCreate.Enabled = _m.RfBeacon == null && !_m.HasUnsavedChanges; _bcnComment.Enabled = _bcnVia.Enabled = _m.RfBeacon == null;
            _posNow.Enabled = _m.RfBeacon != null && _m.SendPositionNow != null;
        }

        private void ReadOperation()
        {
            _m.QuietSeconds = (int)_quiet.Value; _m.IgateToRfEnabled = _igRf.Checked; _m.IgateToRfPerMinute = (int)_igPerMin.Value;
            RefreshStatus();
        }

        private void ReadTimings()
        {
            _m.TxLevelPercent = (int)_level.Value; _m.TxDelayMs = (int)_txDelay.Value; _m.TxTailMs = (int)_txTail.Value; _m.MaxTransmitSeconds = (int)_maxTx.Value; _m.MinSecondsBetween = (int)_minGap.Value; _m.MaxTransmissionsPerHour = (int)_perHour.Value;
            RefreshStatus();
        }

        private void RebuildAll()
        {
            _loading = true;
            try
            {
                if (_name.Text != _m.RadioName) _name.Text = _m.RadioName;
                _freq.Value = (decimal)Math.Max(0, Math.Min(1300, _m.FrequencyMhz));
                _modeOpts.Clear(); _modeOpts.AddRange(_m.ModeOptions()); _mode.SetItems(_modeOpts.Select(o => o.Label).ToArray());
                _mode.SelectedIndex = Math.Max(0, _modeOpts.FindIndex(o => o.Role == _m.Mode)); _modeInfo.Text = _m.CurrentMode.Needs;

                _methodOpts.Clear(); _methodOpts.AddRange(PttCapabilities.All.Where(i => i.Selectable));
                var cur = PttCapabilities.Get(_m.Method); var labels = _methodOpts.Select(i => i.Label).ToList();
                if (!cur.Selectable) { _methodOpts.Add(cur); labels.Add(cur.Label + " (sin soporte comprobado)"); }
                _method.SetItems(labels.ToArray()); _method.SelectedIndex = Math.Max(0, _methodOpts.FindIndex(i => i.Method == _m.Method));
                _methodInfo.Text = cur.Selectable ? "" : cur.Support; _methodInfo.Visible = _methodInfo.Text.Length > 0;
                _unavailable.Text = "Sin soporte comprobado por ahora: " + string.Join("; ", PttCapabilities.All.Where(i => !i.Selectable).Select(i => i.Label)) + ".";

                _portOpts.Clear(); _portOpts.AddRange(_m.Ports); var pl = new List<string> { "(sin selección)" }; pl.AddRange(_portOpts.Select(p => p.Name + " — " + p.Description));
                int pi = _portOpts.FindIndex(p => string.Equals(p.Name, _m.SerialPort, StringComparison.OrdinalIgnoreCase));
                if (pi < 0 && _m.SerialPort.Length > 0) { pl.Add(_m.SerialPort + " — no presente"); pi = pl.Count - 2; }
                _port.SetItems(pl.ToArray()); _port.SelectedIndex = pi + 1;
                _port.Enabled = _refreshPorts.Enabled = _invert.Enabled = _m.SerialSelected; _invert.Checked = _m.InvertPtt;

                _devOpts.Clear(); _devOpts.AddRange(_m.OutputCandidates()); var dl = new List<string> { "(sin selección)" }; dl.AddRange(_devOpts.Select(d => d.Name + (d.IsDefault ? "  (predeterminado)" : "")));
                int oi = _m.OutputDevice == null ? 0 : _devOpts.FindIndex(x => string.Equals(x.Id, _m.OutputDevice.Id, StringComparison.OrdinalIgnoreCase)) + 1;
                _outDev.SetItems(dl.ToArray()); _outDev.SelectedIndex = Math.Max(0, oi);
                _outCh.SetItems("Izquierdo (canal 1)", "Derecho (canal 2)"); _outCh.SelectedIndex = Math.Max(0, Math.Min(1, _m.OutputChannel));
                _level.Value = Math.Max(5, Math.Min(100, _m.TxLevelPercent)); RebuildInput();
                _quiet.Value = Math.Max(1, Math.Min(60, _m.QuietSeconds)); _igRf.Checked = _m.IgateToRfEnabled; _igPerMin.Value = Math.Max(1, Math.Min(30, _m.IgateToRfPerMinute));
                RefreshOp(); if (_bcnComment.Text.Length == 0) { _bcnComment.Text = _m.RfBeacon != null ? _m.RfBeacon.Comment : _m.Callsign + " iGate APRS RF/IS"; if (_m.RfBeacon != null) _bcnVia.Text = _m.RfBeacon.Via; }
                _bcnRf.Enabled = _bcnMin.Enabled = _m.RfBeacon != null; _bcnRf.Checked = _m.RfBeaconEnabled; _bcnMin.Value = Math.Max(1, Math.Min(1440, _m.RfBeaconIntervalMinutes));
                _opState.Text = (_m.RfBeacon == null ? "El perfil no tiene ninguna baliza con destino RF: créela en Configuración de balizas. " : "") + "Valor en el perfil: TX general " + (_m.TxEnabled ? "configurado (no autoriza transmitir)" : "deshabilitado") + ".";
                _txDelay.Value = _m.TxDelayMs; _txTail.Value = _m.TxTailMs; _maxTx.Value = Math.Max(1, Math.Min(30, _m.MaxTransmitSeconds)); _minGap.Value = _m.MinSecondsBetween; _perHour.Value = Math.Max(1, Math.Min(360, _m.MaxTransmissionsPerHour));
            }
            finally { _loading = false; }
            if (_locked) ApplyLock();
            RefreshStatus();
        }

        // ---------------------------------------------------------------- entrada RX (reutiliza el modelo de la pantalla de dispositivos)
        private static string ApiLabel(AudioApi a) { return a == AudioApi.Asio ? "ASIO" : a == AudioApi.Wasapi ? "WASAPI" : a == AudioApi.WinMM ? "WinMM" : a.ToString(); }

        private void RebuildInput()
        {
            bool has = _am != null, running = has && _engineRunning != null && _engineRunning();
            _inDev.Enabled = _inCh.Enabled = has && !running; _inInfo.Visible = true;
            if (!has) { _inDev.SetItems("(no disponible en esta pantalla)"); _inDev.SelectedIndex = 0; _inCh.SetItems(); _inInfo.Text = ""; return; }
            var c = _am.Input; _inDevOpts.Clear(); _inDevOpts.AddRange(_am.DevicesFor(AudioDirection.Input)); var labels = new List<string> { "(sin selección)" }; labels.AddRange(_inDevOpts.Select(d => ApiLabel(d.Api) + " · " + d.Name));
            int idx = 0; if (c.Device != null) { idx = _inDevOpts.FindIndex(x => x.Api == c.Device.Api && x.Id == c.Device.Id) + 1; if (idx <= 0) { labels.Add(ApiLabel(c.Device.Api) + " · " + c.Device.Name + " (oculto)"); _inDevOpts.Add(c.Device); idx = labels.Count - 1; } }
            _inDev.SetItems(labels.ToArray()); _inDev.SelectedIndex = idx;
            _inChOpts.Clear(); if (c.Device != null) _inChOpts.AddRange(_am.ChannelsFor(c.Device, AudioDirection.Input));
            _inCh.SetItems(_inChOpts.Select(o => o.Label).ToArray()); _inCh.SelectedIndex = _inChOpts.Count == 0 ? -1 : Math.Max(0, Math.Min(c.Channel, _inChOpts.Count - 1));
            var ep = _am.Profile.Audio.Input; string rate = ep.SampleRate > 0 ? ep.SampleRate + " Hz" : "la del driver";
            _inInfo.Text = (c.Unresolved != null ? "Guardado: «" + c.Unresolved.DeviceName + "» — no disponible. " : "") + "Muestreo: " + rate + " (la del driver ASIO detectado). " + (running ? "El motor está en marcha: la entrada RX se cambia con el motor detenido (el puente tiene el driver abierto)." : "Los cambios de entrada RX se aplican al INICIAR el motor.");
        }

        private void OnInputDevice()
        {
            if (_am == null) return; int i = _inDev.SelectedIndex; var d = i <= 0 || i - 1 >= _inDevOpts.Count ? null : _inDevOpts[i - 1];
            if (d == null && _am.Input.Device == null && _am.Input.Unresolved == null) return;
            try { _am.SelectInput(d, 0); } catch (Exception ex) { _status.Text = ex.Message; _status.ForeColor = T.Bad; }
            RebuildAll();
        }

        private void OnInputChannel() { if (_am == null || _inCh.SelectedIndex < 0 || _inCh.SelectedIndex >= _inChOpts.Count) return; _am.SetInputChannel(_inChOpts[_inCh.SelectedIndex].Index); RefreshStatus(); }

        private string PttHint(double secs, bool pointer = false)
        {
            if (_m.Method != PttMethod.SerialRts && _m.Method != PttMethod.SerialDtr) return "Elija el método RTS o DTR para poder probar el PTT.";
            if (_m.SerialPort.Length == 0) return "Elija un puerto COM para poder probar el PTT.";
            string line = _m.Method == PttMethod.SerialRts ? "RTS" : "DTR", d = Math.Abs(secs - 1.0) < 1e-9 ? "1 segundo" : secs.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture) + " segundos";
            return "Activa " + line + " en " + _m.SerialPort + " durante " + d + ". Sin audio. Puede emitir portadora." + (_m.InvertPtt ? " Polaridad invertida." : "") + (pointer ? " Se prueba en la pestaña Pruebas." : "");
        }

        private void RefreshStatus()
        {
            if (ModelChanged != null && !_periodic) ModelChanged();          // el refresco periodico no es un cambio
            var st = _m.ControllerState;
            _txState.Text = _m.TxStateText; _tip.SetToolTip(_txReason, _m.TxReasonText); _tip.SetToolTip(_txCfg, _m.ProfileTxConfigText); _tip.SetToolTip(_status, _status.Text);
            _txState.ForeColor = st == TxState.Disabled ? T.Ok : st == TxState.Ready ? T.Warn : T.Bad;
            _txReason.Text = _m.TxReasonText; _txCfg.Text = _m.ProfileTxConfigText;
            bool hasCtl = _m.Controller != null;
            _prepare.Enabled = hasCtl && st == TxState.Disabled;
            _enable.Enabled = hasCtl && st == TxState.Ready;
            _disableTx.Enabled = true;                                    // la orden prioritaria esta SIEMPRE disponible
            _resetBlock.Enabled = hasCtl && st == TxState.Blocked;
            _removeTx.Enabled = _m.TxEnabled;
            FillList(_ready, _m.TxReadiness().Select(i => (i.Ok ? "✔  " : "✘  ") + i.Label + ": " + i.Detail));
            var issues = _m.Check().ToList();
            var il = issues.Select(i => (i.Severity == Severity.Error ? "ERROR  " : "Aviso  ") + i.Message).ToList(); if (issues.Count == 0) il.Add("Sin avisos.");
            FillList(_issues, il);
            _save.Enabled = !issues.Any(i => i.Severity == Severity.Error) && !(_am != null && _am.Input.Changed && _am.Check().Any(i => i.Severity == Severity.Error));
            RefreshTests();
        }

        /// <summary>Parte ligera del refresco: botones de prueba, avisos junto a cada boton, estado de la linea PTT, verificacion y registro.</summary>
        private void RefreshTests()
        {
            if (IsDisposed) return;
            // pruebas: una a la vez; «Cancelar» solo mientras hay una en curso; transmitir por radio, bloqueado
            var bench = _m.Bench; bool has = bench != null, busy = has && bench.Busy;
            foreach (var b in new[] { _tGen, _tRest }) b.Enabled = has && !busy;
            _tCancel.Enabled = busy; _pttSecs.Enabled = has && !busy;
            bool serialOk = _m.SerialSelected && _m.SerialPort.Length > 0;
            // Probar audio: el aviso de lo que hace; con PTT por VOX queda bloqueado (el audio transmitiria)
            string dev = _m.OutputDevice != null ? _m.OutputDevice.Name : null, ch = _m.OutputChannel == 0 ? "izquierdo" : "derecho";
            bool vox = _m.Method == PttMethod.Vox;
            _audioWarn.Text = vox ? "PTT por VOX: reproducir audio emitiría. «Probar audio» queda bloqueada como protección (no es un fallo)." : dev == null ? "Elija una salida de audio para poder probar el audio (pestaña Pruebas)." : "«Probar audio» (pestaña Pruebas) reproduce AFSK por «" + dev + "», canal " + ch + ". No activa PTT.";
            _audioWarn.ForeColor = vox ? T.Block : dev == null ? T.Muted : T.Accent;
            _tAudio.Enabled = has && (_audioRunning || (!busy && dev != null && !vox));
            _tAudio.Text = _audioRunning ? "Cancelar audio" : AudioLabel; _tAudio.Fill = _audioRunning ? Color.FromArgb(0x8E, 0x2F, 0x33) : Color.Empty;
            { int lvl = _m.TxLevelPercent; double expPct = AudioMeter.ExpectedPeakPercent(lvl); _audioHint.Text = "Nivel pedido " + lvl + " % → pico esperado ≈ " + (expPct <= 0 ? "−∞" : DbText(AudioMeter.ToDb(expPct / 100.0 * 32768))) + " dBFS (" + expPct.ToString("0") + " % de la escala): el modulador entrega la MITAD de la amplitud pedida."; }
            // Activar PTT: aviso junto al boton, adaptado a metodo, COM y polaridad
            _ptHint.Text = PttHint((double)_pttSecs.Value, true); _pttHint2.Text = PttHint((double)_pttSecs.Value);
            _tPtt.Enabled = has && (_quickRunning || (!busy && serialOk));
            _tPtt.Text = _quickRunning ? (bench.PttState == BenchPttState.Active ? "PTT ACTIVO · cancelar" : "Preparando PTT… · cancelar") : PttLabel; _tPtt.Fill = _quickRunning ? Color.FromArgb(0x8E, 0x2F, 0x33) : Color.Empty;
            string ps = bench != null ? bench.PttText : "sin banco de pruebas";
            Color pc = bench != null && (bench.PttState == BenchPttState.Active || bench.PttState == BenchPttState.ReleaseUnconfirmed) ? T.Bad : bench != null && bench.PttState == BenchPttState.Idle ? T.Ok : T.Muted;
            _pttState.Text = ps; _pttState.ForeColor = pc; _pttState2.Text = ps; _pttState2.ForeColor = pc;
            // verificacion del PTT para la combinacion actual
            var chk = _m.PttCheckState(_pttTesting);
            _badge.Set(chk.Kind); _verTitle.Text = chk.Title;
            _verTitle.ForeColor = chk.Kind == PttCheckKind.UserConfirmed || chk.Kind == PttCheckKind.SerialOk ? T.Ok : chk.Kind == PttCheckKind.Warning ? T.Warn : chk.Kind == PttCheckKind.Error ? T.Bad : chk.Kind == PttCheckKind.Testing ? T.Accent : T.Muted;
            _verDetail.Text = chk.Detail;
            _syncing = true; try { _phys.Enabled = chk.CanConfirm && !busy; _phys.Checked = chk.UserConfirmed; } finally { _syncing = false; }
            var logLines = _m.LogLines();
            if (logLines.Count != _logCount) { _logCount = logLines.Count; FillList(_log, logLines); if (_log.Items.Count > 0) _log.TopIndex = _log.Items.Count - 1; }
        }
    }
}
