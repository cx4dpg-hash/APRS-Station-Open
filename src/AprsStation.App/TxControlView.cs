// Pantalla unica «Transmision APRS»: llave maestra, baliza automatica, iGate bidireccional, envio manual y estado.
// Solo muestra y pide: la logica (consentimiento, perfil, controlador) esta en MainForm / RxRuntime.
using System;
using System.Drawing;
using System.Windows.Forms;

namespace AprsStation.App
{
    /// <summary>Lo que la pantalla muestra. La calcula MainForm a partir del perfil guardado y del estado real del controlador: la pantalla no guarda nada propio.</summary>
    internal sealed class TxViewState
    {
        public bool HasProfile, EngineRunning, MasterOn, RfOn, IsOn, IsAvailable, GateOn, GateAvailable, DigiOn, DigiAvailable;
        public string BeaconText = "", IsBeaconText = "", GateText = "", DigiText = "";
        public string Indicator = "", Cause = "", Limits = "", Callsign = "";
        public Color IndicatorColor = Color.Gray;
        public bool CanSend;
    }

    internal sealed class TxControlView
    {
        public readonly PanelBox Panel = new PanelBox { Title = "Transmisión APRS" };
        public event Action<bool> MasterChanged, RfSwitched, IsSwitched, GateSwitched, DigiSwitched;
        public event Action SendPosition, SendMessage, ConfigureBeacons, ConfigureGate, ConfigureLimits, ConfigureDigi, OpenActivity;

        internal readonly FlatBtn BRf = Switch(), BIs = Switch(), BGate = Switch(), BDigi = Switch();
        private readonly FlatBtn _master = new FlatBtn { Plain = true, MinW = 190 }, _pos = Btn("Enviar mi posición ahora"), _msg = Btn("Enviar un mensaje APRS…"), _cfgBeacons = Btn("Configurar balizas…"), _cfgGate = Btn("Configurar reenvío…"), _cfgLimits = Btn("Límites…"), _act = Btn("Actividad TX (historial, ACK)…"), _cfgDigi = Btn("Configurar digipeater…");
        private readonly Label _lMaster = Head("Transmisión"), _lBeacon = Head("Baliza por radio"), _lIs = Head("Baliza por Internet"), _lGate = Head("APRS-IS → radio"), _lDigi = Head("Digipeater");
        private readonly Label _indicator = Value(), _cause = Value(), _beacon = Value(), _is = Value(), _gate = Value(), _result = Value(), _limits = Value(), _digi = Value();
        private TxViewState _s = new TxViewState();

        public TxControlView()
        {
            T.Ensure();
            _indicator.Font = T.Big2; _cause.Font = T.Ui; _cause.ForeColor = T.Bad; _result.Font = T.UiB; _limits.Font = T.Small; _limits.ForeColor = T.Muted; _limits.TextAlign = ContentAlignment.TopLeft;
            foreach (var l in new[] { _lMaster, _lBeacon, _lIs, _lGate, _lDigi }) l.Font = T.UiB;
            Panel.Controls.AddRange(new Control[] { BRf, BIs, BGate, _lMaster, _master, _indicator, _cause, _lBeacon, _beacon, _lIs, _is, _cfgBeacons, _lGate, _gate, _cfgGate, BDigi, _lDigi, _digi, _cfgDigi, _pos, _msg, _result, _cfgLimits, _act, _limits });
            _master.Click += (s, e) => MasterChanged?.Invoke(!_s.MasterOn);
            BRf.Click += (s, e) => RfSwitched?.Invoke(!_s.RfOn); BIs.Click += (s, e) => IsSwitched?.Invoke(!_s.IsOn); BGate.Click += (s, e) => GateSwitched?.Invoke(!_s.GateOn); BDigi.Click += (s, e) => DigiSwitched?.Invoke(!_s.DigiOn);
            _cfgDigi.Click += (s, e) => ConfigureDigi?.Invoke();
            _pos.Click += (s, e) => SendPosition?.Invoke(); _msg.Click += (s, e) => SendMessage?.Invoke();
            _cfgBeacons.Click += (s, e) => ConfigureBeacons?.Invoke(); _cfgGate.Click += (s, e) => ConfigureGate?.Invoke(); _cfgLimits.Click += (s, e) => ConfigureLimits?.Invoke(); _act.Click += (s, e) => OpenActivity?.Invoke();
            Panel.Resize += (s, e) => DoLayout();
            DoLayout();
        }

        private static FlatBtn Switch() { T.Ensure(); return new FlatBtn { Plain = true, Check = 1, MinW = 120 }; }
        private static void SetSwitch(FlatBtn b, bool on, bool enabled) { var t = on ? "Encendida" : "Apagada"; if (b.Text != t) b.Text = t; b.Fill = on ? T.Sel : Color.Empty; b.Enabled = enabled; b.Invalidate(); }
        private static FlatBtn Btn(string t) { T.Ensure(); var b = new FlatBtn { Plain = true, Text = t, MinW = 150 }; b.Fit(); return b; }
        private static Label Head(string t) { return new Label { Text = t, AutoSize = false, ForeColor = T.Muted, BackColor = Color.Transparent, TextAlign = ContentAlignment.MiddleLeft }; }
        private static Label Value() { return new Label { AutoSize = false, ForeColor = T.Text, BackColor = Color.Transparent, TextAlign = ContentAlignment.MiddleLeft }; }

        public void ShowResult(string text, bool ok) { _result.Text = text; _result.ForeColor = ok ? T.Ok : T.Bad; }

        public void Apply(TxViewState s)
        {
            _s = s;
            _master.Fill = s.MasterOn ? Color.FromArgb(0x2E, 0x7D, 0x4F) : T.Primary; var t = s.MasterOn ? "Transmisión: ENCENDIDA" : "Transmisión: APAGADA"; if (_master.Text != t) _master.Text = t; _master.Invalidate();
            _indicator.Text = "● " + s.Indicator; _indicator.ForeColor = s.IndicatorColor;
            _cause.Text = s.Cause; _cause.ForeColor = s.IndicatorColor == T.Muted ? T.Muted : T.Bad; _beacon.Text = s.BeaconText; _is.Text = s.IsBeaconText; _gate.Text = s.GateText; _limits.Text = s.Limits;
            SetSwitch(BRf, s.RfOn, s.HasProfile); SetSwitch(BIs, s.IsOn, s.HasProfile && s.IsAvailable); SetSwitch(BGate, s.GateOn, s.HasProfile && s.GateAvailable);
            _digi.Text = s.DigiText; SetSwitch(BDigi, s.DigiOn, s.HasProfile && (s.DigiAvailable || s.DigiOn)); var dt = s.DigiOn ? "Encendido" : "Apagado"; if (BDigi.Text != dt) BDigi.Text = dt; BDigi.AccessibleName = "Digipeater";
            BRf.AccessibleName = "Baliza por radio"; BIs.AccessibleName = "Baliza por Internet"; BGate.AccessibleName = "Reenvío APRS-IS a radio";
            _master.Enabled = s.HasProfile; _pos.Enabled = s.CanSend; _msg.Enabled = true;
            DoLayout();
        }

        private void DoLayout()
        {
            // ventana baja (tamaño minimo): se estrechan los espacios para que todo el panel quede a la vista
            bool tight = Panel.ClientSize.Height < PanelBox.HeadH + T.S(590); Func<int, int> g = v => T.S(tight ? Math.Max(0, v - 8) : v);
            int x = T.S(18), y = PanelBox.HeadH + T.S(16), w = Math.Max(T.S(200), Panel.ClientSize.Width - 2 * x), bh = T.S(40), rh = T.S(30), lab = T.S(180);
            _lMaster.SetBounds(x, y, lab, bh); _master.SetBounds(x + lab, y, T.S(240), bh); _indicator.SetBounds(x + lab + T.S(256), y, Math.Max(T.S(120), w - lab - T.S(256)), bh); y += bh + T.S(4);
            _cause.SetBounds(x + lab, y, Math.Max(T.S(120), w - lab), _cause.Text.Length > 0 ? T.S(40) : 0); y += (_cause.Text.Length > 0 ? T.S(44) : 0) + T.S(14);
            int sw = T.S(156), tx = x + lab + sw + T.S(14), tw = Math.Max(T.S(120), w - lab - sw - T.S(14));
            _lBeacon.SetBounds(x, y, lab, rh); BRf.SetBounds(x + lab, y + T.S(2), sw, T.S(26)); _beacon.SetBounds(tx, y, tw, rh); y += rh + T.S(4);
            _lIs.SetBounds(x, y, lab, rh); BIs.SetBounds(x + lab, y + T.S(2), sw, T.S(26)); _is.SetBounds(tx, y, tw, rh); y += rh + T.S(8);
            _cfgBeacons.SetBounds(x + lab, y, T.S(180), T.S(26)); y += g(40);
            _lGate.SetBounds(x, y, lab, rh); BGate.SetBounds(x + lab, y + T.S(2), sw, T.S(26)); _gate.SetBounds(tx, y, tw, rh); y += rh + T.S(8);
            _cfgGate.SetBounds(x + lab, y, T.S(180), T.S(26)); y += g(38);
            _lDigi.SetBounds(x, y, lab, rh); BDigi.SetBounds(x + lab, y + T.S(2), sw, T.S(26)); _digi.SetBounds(tx, y - T.S(4), tw, rh + T.S(14)); y += rh + T.S(12);
            _cfgDigi.SetBounds(x + lab, y, T.S(180), T.S(26)); y += g(40);
            _pos.SetBounds(x, y, T.S(230), T.S(34)); _msg.SetBounds(x + T.S(242), y, T.S(230), T.S(34)); y += g(42);
            _result.SetBounds(x, y, w, g(40)); y += g(48);
            _cfgLimits.SetBounds(x, y, T.S(120), T.S(26)); _act.SetBounds(x + T.S(132), y, T.S(240), T.S(26)); y += g(36);
            _limits.SetBounds(x, y, w, Math.Max(T.S(40), Panel.ClientSize.Height - y - T.S(8)));
        }
    }

    /// <summary>Declaracion de licencia, UNA sola vez por perfil: despues se reutiliza mientras siga registrada.</summary>
    internal static class TxConsent
    {
        public static bool Ask(IWin32Window owner, string callsign)
        {
            using (var f = new Form { Text = "Declaración del titular", AutoScaleMode = AutoScaleMode.Dpi, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(560, 230) })
            {
                var t = new Label { Left = 14, Top = 12, Width = 530, Height = 40, Text = "Se registrará una sola vez en este perfil. Después la transmisión se enciende y apaga sin volver a pedirla." };
                var c = new CheckBox { Left = 14, Top = 58, Width = 530, Height = 40, Text = "Soy el titular del indicativo " + callsign + " y tengo licencia vigente para transmitir en la frecuencia configurada." };
                var l = new Label { Left = 14, Top = 108, Width = 530, Text = "Escriba el indicativo completo, con SSID, para confirmar:" };
                var tb = new TextBox { Left = 14, Top = 132, Width = 200, MaxLength = 12 };
                var ok = new Button { Text = "Registrar y continuar", Left = 290, Top = 184, Width = 150, Height = 30, DialogResult = DialogResult.OK, Enabled = false };
                var no = new Button { Text = "Cancelar", Left = 450, Top = 184, Width = 94, Height = 30, DialogResult = DialogResult.Cancel };
                Action upd = () => ok.Enabled = c.Checked && string.Equals(tb.Text.Trim(), callsign, StringComparison.OrdinalIgnoreCase);
                c.CheckedChanged += (s, e) => upd(); tb.TextChanged += (s, e) => upd();
                f.Controls.AddRange(new Control[] { t, c, l, tb, ok, no }); f.AcceptButton = ok; f.CancelButton = no; DarkDialog.Apply(f);
                return f.ShowDialog(owner) == DialogResult.OK;
            }
        }
    }
}
