// Configuracion › APRS-IS › PSK Reporter: opcion (desactivada de origen) y estado. La casilla es el envio REAL; la prueba local solo existe en el archivo del perfil.
using System;
using System.Windows.Forms;
using AprsStation.Core.Model;

namespace AprsStation.App
{
    internal sealed partial class ProfileEditorForm
    {
        internal readonly ThemedCheck PskOn = SettingsUi.Check("Enviar recepciones RF a PSK Reporter");
        private readonly Label _pskState = SettingsUi.Hint(""), _pskNote = SettingsUi.Hint("Qué comparte, para publicarse en pskreporter.info: su indicativo, un locator de 6 caracteres de la posición fija (zona de unos 5 km; no aplica la ambigüedad APRS), la frecuencia configurada en el perfil (no es una medición) "
            + "y las estaciones oídas por radio con la hora. El servicio ve su dirección IP. Como máximo un envío cada 5 minutos y cada estación cada 20. Sin datos de señal. No requiere ni habilita transmisión por radio. Se puede cambiar con el motor en marcha; al apagarlo se descarta lo que esperaba envío.");
        private readonly Timer _pskRefresh = new Timer { Interval = 2000 };
        private bool _loadedPsk;

        /// <summary>Estado de los informes para el perfil editado (lo da la ventana principal).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string, string> PskStateText { get; set; }
        internal string PskShown { get { return _pskState.Text; } }
        /// <summary>Con el motor en marcha el interruptor guarda y aplica solo esta opcion, en el acto (lo hace la ventana principal; no toca el resto del perfil ni la transmision).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Func<string, bool, (bool Saved, string Message)> PskApply { get; set; }
        private string _pskResult = "";

        private void BuildPskReporter(FlowLayoutPanel p)
        {
            p.Controls.Add(SettingsUi.Header("PSK Reporter"));
            Row(p, "Informes", "pskReporter", PskOn);
            p.Controls.Add(_pskState); p.Controls.Add(_pskNote);
            PskOn.CheckedChanged += OnPskToggled; PskOn.CheckedChanged += OnEdit;
            _pskRefresh.Tick += (s, e) => { if (Visible && !IsDisposed) ShowPsk(); }; _pskRefresh.Start();
        }

        private void LoadPskReporter(Profile p) { PskOn.Checked = _loadedPsk = p.PskReporter != null && p.PskReporter.Enabled && p.PskReporter.Service; }

        private void OnPskToggled(object sender, EventArgs e)
        {
            if (_loading || !_readOnly || _isNew || PskApply == null) return;          // con el motor detenido es un cambio mas del perfil: se guarda con «Guardar»
            var r = PskApply(_profile.Id, PskOn.Checked);
            _pskResult = r.Message;
            if (r.Saved) AdoptPsk(_store.Load(_profile.Id).Profile?.PskReporter);
            else { bool was = _loading; _loading = true; try { PskOn.Checked = _loadedPsk; } finally { _loading = was; } }
            ShowPsk();
        }

        /// <summary>La opcion ya esta guardada: pasa a ser la cargada, sin contar como cambio pendiente.</summary>
        private void AdoptPsk(PskReporterSettings s)
        {
            _profile.PskReporter = s;
            var snap = AprsStation.Core.Storage.ProfileSerializer.Deserialize(_snapshot).Profile;
            if (snap != null) { snap.PskReporter = s; _snapshot = AprsStation.Core.Storage.ProfileSerializer.Serialize(snap); }
            bool was = _loading; _loading = true; try { LoadPskReporter(_profile); } finally { _loading = was; }
        }

        /// <summary>La opcion cambio desde fuera (--psk-reporter): el editor abierto no debe volver a escribir la anterior.</summary>
        internal void PskChangedOutside(string id, PskReporterSettings s)
        {
            if (_profile == null || _profile.Id != id) return;
            bool edited = PskOn.Checked != _loadedPsk;
            if (!edited) { _pskResult = ""; AdoptPsk(s); }
            else _profile.PskReporter = s;
            ShowPsk(); Review();
        }

        /// <summary>Sin tocar la casilla, el perfil queda como estaba. Apagado y sin puerto propio no se escribe nada.</summary>
        private void CollectPskReporter(Profile p)
        {
            if (PskOn.Checked == _loadedPsk) return;
            var s = p.PskReporter ?? new PskReporterSettings(); s.Enabled = s.Service = PskOn.Checked;
            p.PskReporter = s.Enabled || s.LocalTestPort.HasValue ? s : null;
        }

        private void ShowPsk()
        {
            PskOn.Enabled = !_readOnly || !_isNew && PskApply != null;
            var saved = !_isNew && PskStateText != null ? PskStateText(_profile.Id) : _profile.PskReporter != null && _profile.PskReporter.Enabled ? "Activado en el perfil" : "Desactivado";
            var text = "Estado: " + saved + (PskOn.Checked != _loadedPsk ? "\nCambio sin guardar." : _readOnly ? "\nEl cambio se guarda y se aplica en el acto." : "") + (_pskResult.Length > 0 && _readOnly ? "\n" + _pskResult : "");
            if (_pskState.Text != text) _pskState.Text = text;
        }
    }
}
