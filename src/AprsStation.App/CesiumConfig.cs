using System;
using System.Drawing;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Storage;

namespace AprsStation.App
{
    /// <summary>Cartografia y 3D: el token de Cesium Ion (satelite y relieve) se guarda cifrado con DPAPI (nunca en el repositorio, los registros ni las capturas), se verifica solo cuando el operador lo pide y el relieve
    /// se puede desactivar. La aplicacion funciona sin token (mapa basico). No se copian credenciales de otros proyectos: el operador crea y pega su propio token.</summary>
    internal sealed class CesiumConfigForm : SettingsPanelForm
    {
        public const string SecretName = "cesium-ion-token";
        private readonly DpapiSecretStore _secrets; private readonly Func<bool?> _getTerrain; private readonly Action<bool> _setTerrain;
        internal readonly ThemedInput TbKey = SettingsUi.Input(380, 4096);
        internal readonly FlatBtn BSave = SettingsUi.Button("Guardar token", 120), BDel = SettingsUi.Button("Quitar token", 120), BCheck = SettingsUi.Button("Verificar disponibilidad", 170), BMap = SettingsUi.Button("Abrir el mapa", 120);
        internal readonly ThemedCheck ChkTerrain = SettingsUi.Check("Usar relieve 3D (Cesium World Terrain)");
        private readonly Label _state = SettingsUi.Value(), _result = SettingsUi.Result();
        public string StateText { get { return _state.Text; } } public string ResultText { get { return _result.Text; } }
        private static readonly string[] BaseIds = { "sat", "satlabels", "osm", "dark" };
        private static readonly string[] BaseNames = { "Satélite", "Satélite con referencias", "OpenStreetMap", "Mapa oscuro" };

        public CesiumConfigForm(DpapiSecretStore secrets, Func<bool?> getTerrain, Action<bool> setTerrain, Func<string> getBase, Action openMap = null) : base("Cartografía y 3D")
        {
            _secrets = secrets; _getTerrain = getTerrain; _setTerrain = setTerrain; TbKey.UseSystemPasswordChar = true;
            Add(SettingsUi.Header("Cesium Ion"));
            Add(new SettingRow("Estado", _state, BDel));
            Add(new SettingRow("Token de acceso", TbKey, BSave));
            Add(SettingsUi.Hint("Cree uno propio de solo lectura en ion.cesium.com › Access Tokens. Se guarda cifrado en este equipo; sin token se usa el mapa básico."));
            Add(new SettingRow("Comprobación", BCheck)); Add(_result);
            Add(SettingsUi.Header("Visor 3D y mapa"));
            Add(new SettingRow("Relieve", ChkTerrain));
            var baseName = SettingsUi.Value(BaseNames[Math.Max(0, Array.IndexOf(BaseIds, getBase()))]);
            Add(openMap == null ? new SettingRow("Capa base", baseName) : new SettingRow("Capa base", baseName, BMap));
            Add(SettingsUi.Hint("La capa base se elige en el propio mapa y en el Visor 3D."));
            Add(new SettingRow("Meteorología", SettingsUi.Value("Apagada por defecto. Se activa y se ajusta en el Visor 3D.")));
            var legal = SettingsUi.Hint("Las teselas y el terreno cuentan contra la cuota mensual de su plan de Cesium Ion (consúltela en ion.cesium.com); la aplicación no puede leerla. La verificación hace una única consulta y solo cuando usted la pide. Si el servicio no responde, el visor usa OpenStreetMap sin relieve. Las atribuciones de Cesium y del proveedor de imágenes se muestran en pantalla.", false);
            foreach (var c in SettingsUi.Disclosure("Cuotas y atribuciones", legal)) Add(c);
            BSave.Click += (s, e) => Save(); BDel.Click += (s, e) => Remove(); BCheck.Click += async (s, e) => await CheckAsync(); BMap.Click += (s, e) => openMap?.Invoke();
            ChkTerrain.Checked = _getTerrain() != false; ChkTerrain.CheckedChanged += (s, e) => _setTerrain(ChkTerrain.Checked);
            DarkDialog.Apply(this); RefreshState();
        }

        private void RefreshState()
        {
            string t;
            try
            {
                var r = _secrets.Read(SecretName);
                t = r.Status == SecretStatus.Ok ? "Token guardado de forma protegida."
                  : r.Status == SecretStatus.Missing ? "No hay token: mapa básico sin relieve."
                  : "El token guardado no se puede usar (" + r.Status + "): vuelva a introducirlo.";
            }
            catch (Exception e) { t = "No se pudo comprobar el token: " + e.Message; }
            _state.Text = t; BDel.Visible = BCheck.Enabled = _secrets.Exists(SecretName); BCheck.Invalidate();
        }

        internal bool Save()
        {
            string k = TbKey.Text.Trim();
            if (!LooksValid(k)) { _result.Text = "El token no tiene el formato esperado (una cadena larga sin espacios, normalmente comienza con «eyJ»)."; _result.ForeColor = T.Bad; return false; }
            try { _secrets.Set(SecretName, k); TbKey.Text = ""; RefreshState(); _result.Text = "Token guardado. Use «Verificar disponibilidad» para comprobarlo."; _result.ForeColor = T.Ok; return true; }
            catch (Exception e) { _result.Text = "No se pudo guardar el token: " + e.Message; _result.ForeColor = T.Bad; return false; }
        }

        internal void Remove()
        {
            try { _secrets.Delete(SecretName); RefreshState(); _result.Text = "Token eliminado del almacén protegido."; _result.ForeColor = T.Muted; }
            catch (Exception e) { _result.Text = "No se pudo eliminar el token: " + e.Message; _result.ForeColor = T.Bad; }
        }

        internal static bool LooksValid(string k) { if (k.Length < 40 || k.Length > 4096) return false; foreach (char c in k) if (char.IsWhiteSpace(c) || c < 33 || c > 126) return false; return true; }

        internal async Task CheckAsync()
        {
            BCheck.Enabled = false; _result.Text = "Verificando…"; _result.ForeColor = T.Muted;
            try { var r = await VerifyAsync(_secrets.Get(SecretName) ?? ""); if (IsDisposed) return; _result.Text = r.Text; _result.ForeColor = r.Ok ? T.Ok : T.Bad; }
            finally { if (!IsDisposed) { BCheck.Enabled = _secrets.Exists(SecretName); BCheck.Invalidate(); } }
        }

        /// <summary>Una sola consulta (el recurso de terreno, assets/1) al servicio de Cesium Ion con el token. Solo se invoca por una accion explicita del operador; no se registra el token. Con la guardia de aislamiento activa no sale a la red.</summary>
        internal static async Task<(bool Ok, string Text)> VerifyAsync(string token)
        {
            if (string.IsNullOrEmpty(token)) return (false, "No hay token guardado.");
            if (AprsStation.Core.Safety.Isolation.Active) return (false, "Aislamiento técnico activo: la verificación de red no se ejecuta.");
            try
            {
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, "https://api.cesium.com/v1/assets/1/endpoint"); req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using (var resp = await http.SendAsync(req))
                    {
                        if (resp.IsSuccessStatusCode) return (true, "Disponible: Cesium Ion aceptó el token (" + DateTime.Now.ToString("HH:mm") + ").");
                        if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden) return (false, "Cesium Ion rechazó el token (HTTP " + (int)resp.StatusCode + "): compruebe que esté vigente y con permiso de lectura de assets.");
                        return (false, "El servicio respondió HTTP " + (int)resp.StatusCode + ": reintente más tarde.");
                    }
                }
            }
            catch (Exception e) { return (false, "No se pudo conectar con Cesium Ion (" + e.GetType().Name + "): sin conexión o servicio no disponible."); }
        }
    }
}
