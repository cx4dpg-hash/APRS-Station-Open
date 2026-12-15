// Soporte de la aplicacion: opciones del usuario (config\app-ui.json), arranque con Windows (clave Run del usuario, sin servicios ni tareas) y archivo de estado para supervision externa.
using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using AprsStation.Core.AprsIs;
using AprsStation.Runtime;
using Microsoft.Win32;

namespace AprsStation.App
{
    internal sealed class AppSettings
    {
        public string LastProfile { get; set; } = "";
        /// <summary>Al abrir la aplicacion (sin arranque automatico) iniciar tambien el motor con el ultimo perfil.</summary>
        public bool StartEngine { get; set; }
        /// <summary>Al cerrar la ventana la aplicacion sigue en la bandeja con el motor en marcha; «Salir» del menu de la bandeja lo detiene.</summary>
        public bool CloseToTray { get; set; } = true;
        /// <summary>Autorizacion explicita para que el motor use la configuracion de TX del perfil (por defecto NO). No habilita TX: ver RxOptions.AllowTx.</summary>
        public bool AllowTx { get; set; }
        /// <summary>Habilitar TX solo al iniciar el motor (ver RxOptions.AutoEnableTx). Por defecto NO.</summary>
        public bool AutoEnableTx { get; set; }
        /// <summary>Barra lateral de navegacion plegada (solo iconos). Preferencia de interfaz; no afecta al motor.</summary>
        public bool NavCollapsed { get; set; }
        /// <summary>Minutos sin actividad tras los que una estacion RF deja de verse en el mapa del Resumen (no borra nada de la base). Por defecto 60.</summary>
        public int MapExpiryMinutes { get; set; } = 60;
        /// <summary>Fraccion de la altura del Resumen que ocupa el mapa (la tabla de actividad ocupa el resto).</summary>
        public double SummaryMapFraction { get; set; } = 0.66;
        /// <summary>OBSOLETO (version anterior del selector 0 = RX + TX, 1 = solo RX, 2 = solo TX). Se conserva solo para leer archivos antiguos; el mapa usa las cuatro fuentes independientes de abajo.</summary>
        public int MapLayers { get; set; }
        /// <summary>Fuentes independientes del mapa del Resumen. APRS-IS visible por defecto; RF, TX propia y «Mi log» (CSV local de Dire Wolf) se activan a voluntad.</summary>
        public bool MapShowIs { get; set; } = true;
        public bool MapShowRf { get; set; }
        public bool MapShowTx { get; set; }
        public bool MapShowLog { get; set; }
        /// <summary>Resumen: «Actividad reciente» desplegada. Por defecto plegada: el mapa ocupa casi toda la ventana.</summary>
        /// <remarks>Se guarda como campo opcional: mientras el usuario no lo cambie NO aparece en app-ui.json, asi la primera ejecucion de una version nueva deja el archivo igual que lo dejo la anterior (el actualizador de las versiones previas exige huella identica).</remarks>
        [System.Text.Json.Serialization.JsonIgnore] public bool SummaryActivityOpen { get { return _summaryActivityOpen ?? false; } set { _summaryActivityOpen = value; } }
        [System.Text.Json.Serialization.JsonPropertyName("summaryActivityOpen"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public bool? SummaryActivityOpenStored { get { return _summaryActivityOpen; } set { _summaryActivityOpen = value; } }
        private bool? _summaryActivityOpen, _mapShowSaved, _mapDark; private string _registryPrefs, _commsPrefs;
        /// <summary>Resumen: mostrar en el mapa los recorridos guardados sin vencimiento (marcadores propios). Por defecto si.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public bool MapShowSaved { get { return _mapShowSaved ?? true; } set { _mapShowSaved = value; } }
        [System.Text.Json.Serialization.JsonPropertyName("mapShowSaved"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public bool? MapShowSavedStored { get { return _mapShowSaved; } set { _mapShowSaved = value; } }
        /// <summary>Mapa base oscuro (las mismas teselas de OpenStreetMap con un filtro de color; no hay servicio ni fuente nueva). Por defecto no. Campo opcional: no aparece en app-ui.json hasta que se usa.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public bool MapDark { get { return _mapDark ?? false; } set { _mapDark = value; } }
        [System.Text.Json.Serialization.JsonPropertyName("mapDark"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public bool? MapDarkStored { get { return _mapDark; } set { _mapDark = value; } }
        /// <summary>Grosor del recorrido en el mapa 2D: 0 fino, 1 normal, 2 grueso, 3 muy grueso. Campo opcional.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public int MapTrackWidth { get { return Math.Max(0, Math.Min(3, _mapTrackWidth ?? 1)); } set { _mapTrackWidth = value; } }
        [System.Text.Json.Serialization.JsonPropertyName("mapTrackWidth"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public int? MapTrackWidthStored { get { return _mapTrackWidth; } set { _mapTrackWidth = value; } }
        private int? _mapTrackWidth;
        /// <summary>Mapa: origenes ocultos (nombres de ActivityOrigin separados por «|»). Campo opcional: vacio = se muestran todos.</summary>
        [System.Text.Json.Serialization.JsonPropertyName("mapOriginOff"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string MapOriginOff { get; set; }
        /// <summary>Mapa: capas de cobertura observada activas («rx», «tx»). Campo opcional: por defecto ninguna.</summary>
        [System.Text.Json.Serialization.JsonPropertyName("mapCoverage"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string MapCoverage { get; set; }
        /// <summary>Preferencias de visualizacion del Registro (vista, periodo, clases, paneles, hora local/UTC, alturas). Campo opcional: no aparece en app-ui.json hasta que el usuario cambia algo.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public string RegistryPrefs { get { return _registryPrefs ?? ""; } set { _registryPrefs = value; } }
        [System.Text.Json.Serialization.JsonPropertyName("registryPrefs"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string RegistryPrefsStored { get { return _registryPrefs; } set { _registryPrefs = value; } }
        /// <summary>Preferencias de Comunicaciones (panel de informacion, medio elegido, anchos, ultima lectura por conversacion). Campo opcional: no aparece en app-ui.json hasta que el usuario cambia algo.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public string CommsPrefs { get { return _commsPrefs ?? ""; } set { _commsPrefs = value; } }
        [System.Text.Json.Serialization.JsonPropertyName("commsPrefs"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string CommsPrefsStored { get { return _commsPrefs; } set { _commsPrefs = value; } }
        /// <summary>Retraso (s) del modo «En vivo fluido» del visor 3D (5 a 300).</summary>
        public int Viewer3DDelayS { get; set; } = 15;
        /// <summary>Relieve 3D de Cesium Ion en el Visor 3D (null = activado). Campo opcional: no aparece en app-ui.json hasta que el usuario lo cambia.</summary>
        [System.Text.Json.Serialization.JsonPropertyName("viewer3dTerrain"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public bool? Viewer3DTerrain { get; set; }
        /// <summary>Cartografia del visor: sat, satlabels, osm o dark (null = satelite). Campo opcional.</summary>
        [System.Text.Json.Serialization.JsonPropertyName("viewer3dBase"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string Viewer3DBase { get; set; }
        /// <summary>Con RX visible: false = «Solo lo que escuché» (tramo final, predeterminado); true = «Ruta completa» (suma los tramos anteriores en gris).</summary>
        public bool MapRxFull { get; set; }
        /// <summary>Con TX visible: true = «Primer receptor confirmado»; false (predeterminado) = «Ruta completa documentada». Campo opcional: no aparece en app-ui.json hasta que el usuario lo cambia.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public bool MapTxFirstOnly { get { return MapTxFirstStored ?? false; } set { MapTxFirstStored = value; } }
        [System.Text.Json.Serialization.JsonPropertyName("mapTxFirst"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public bool? MapTxFirstStored { get; set; }
        /// <summary>Monitor de seguimiento TX (conexion APRS-IS de SOLO RECEPCION, otro servidor, identificador propio distinto): copias de nuestros paquetes reenviadas por iGates externos y posiciones de receptores. Nunca publica.</summary>
        public bool TxMonitor { get; set; } = true;
        public string TxMonitorHost { get; set; } = "soam.aprs2.net";
        /// <summary>Servidores alternativos: si el monitor cae en el MISMO servidor que el iGate, se cambia al siguiente.</summary>
        public static readonly string[] TxMonitorAlternates = { "euro.aprs2.net", "asia.aprs2.net", "noam.aprs2.net" };
        public int TxMonitorPort { get; set; } = 14580;
        /// <summary>Identificador del monitor; vacio = INDICATIVO-15 (distinto del iGate).</summary>
        public string TxMonitorLogin { get; set; } = "";

        private static readonly JsonSerializerOptions J = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        public static AppSettings Load(string file)
        {
            try { if (File.Exists(file)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), J) ?? new AppSettings(); } catch (Exception) { }
            return new AppSettings();
        }

        public void Save(string file)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)); string json = JsonSerializer.Serialize(this, J); bool held = false;
                // durante la comprobacion de una actualizacion las preferencias de vista no se escriben todavia (ver UpdateSettingsHold); los demas ajustes, si
                if (File.Exists(file) && AprsStation.Core.Update.UpdateSettingsHold.VerificationPending(RootOf(file))) json = AprsStation.Core.Update.UpdateSettingsHold.KeepViewKeys(json, File.ReadAllText(file), out held);
                var tmp = file + ".tmp"; File.WriteAllText(tmp, json, new UTF8Encoding(false)); File.Move(tmp, file, true); _viewHeld = held;
            }
            catch (Exception) { }
        }

        private bool _viewHeld;
        private static string RootOf(string file) { return Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(file))); }
        /// <summary>Guarda las preferencias de vista retenidas en cuanto el actualizador cierra la comprobacion.</summary>
        public void FlushHeld(string file) { if (_viewHeld && !AprsStation.Core.Update.UpdateSettingsHold.VerificationPending(RootOf(file))) Save(file); }
    }

    /// <summary>Arranque con Windows: un valor en HKCU\...\Run (por usuario, sin administrador, sin servicios ni tareas programadas). Se activa y desactiva desde Opciones; el valor
    /// arranca la aplicacion minimizada en la bandeja y con el motor iniciado (--autostart --minimized).</summary>
    internal static class WindowsAutostart
    {
        public const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run", ValueName = "AprsStation 1.0";
        public static string Command { get { return "\"" + Environment.ProcessPath + "\" --autostart --minimized"; } }

        public static bool IsEnabled
        {
            get
            {
                try { using (var k = Registry.CurrentUser.OpenSubKey(KeyPath)) return k != null && k.GetValue(ValueName) is string s && s.Length > 0; } catch (Exception) { return false; }
            }
        }

        public static bool Set(bool on)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(KeyPath))
                {
                    if (on) k.SetValue(ValueName, Command, RegistryValueKind.String); else if (k.GetValue(ValueName) != null) k.DeleteValue(ValueName, false);
                }
                return IsEnabled == on;
            }
            catch (Exception) { return false; }
        }
    }

    /// <summary>Estado de la aplicacion en config-independiente <c>status.json</c> (datos de 1.0): lo escribe la aplicacion cada pocos segundos para poder supervisarla desde fuera. Sin credenciales.</summary>
    internal static class StatusFile
    {
        /// <summary>Estado del monitor de seguimiento TX (texto sin credenciales), para supervision externa.</summary>
        public static string TxMonitor = "";
        public static void Write(string file, RxSnapshot s, bool windowVisible)
        {
            try
            {
                var i = s.Is; var sb = new StringBuilder("{\n");
                sb.Append("  \"updatedUtc\": \"").Append(DateTime.UtcNow.ToString("o")).Append("\", \"appPid\": ").Append(Environment.ProcessId).Append(", \"version\": \"").Append(AprsStation.Core.AppVersion.Full).Append("\", \"windowVisible\": ").Append(windowVisible ? "true" : "false").Append(",\n");
                sb.Append("  \"engineRunning\": ").Append(s.Running ? "true" : "false").Append(", \"profile\": \"").Append(s.ProfileId).Append("\", \"callsign\": \"").Append(s.Callsign).Append("\", \"engineState\": \"").Append(s.EngineState).Append("\", \"tx\": \"").Append(s.TxState).Append("\",\n");
                sb.Append("  \"audio\": { \"source\": \"").Append(s.AudioSource).Append("\", \"health\": \"").Append((s.AudioHealth ?? "").Replace("\\", "/").Replace("\"", "'")).Append("\", \"capturing\": ").Append(s.AudioRunning ? "true" : "false").Append(", \"lastStats\": \"").Append((s.AudioStats ?? "").Replace("\\", "/").Replace("\"", "'")).Append("\" },\n");
                sb.Append("  \"rxSource\": \"").Append(s.KissMode ? "kiss" : "audio").Append("\", \"kiss\": ").Append(s.Kiss == null ? "null" : "{ \"state\": \"" + s.Kiss.State + "\", \"target\": \"" + s.Kiss.Target.Replace("\\", "/") + "\", \"frames\": " + s.Kiss.Frames + ", \"delivered\": " + s.Kiss.Delivered + ", \"invalid\": " + s.Kiss.Invalid + ", \"reconnects\": " + s.Kiss.Reconnects + " }").Append(",\n");
                sb.Append("  \"direwolf\": { \"running\": ").Append(s.DwRunning ? "true" : "false").Append(", \"pid\": ").Append(s.DwPid).Append(", \"launches\": ").Append(s.DwLaunches).Append(", \"frames\": ").Append(s.DwFrames).Append(", \"invalid\": ").Append(s.DwInvalid).Append(" },\n");
                sb.Append("  \"aprsIs\": { \"enabled\": ").Append(s.IsEnabled ? "true" : "false");
                if (i != null) sb.Append(", \"state\": \"").Append(i.State).Append("\", \"login\": \"").Append(i.Login).Append("\", \"server\": \"").Append(i.ServerName ?? i.Server).Append("\", \"connections\": ").Append(i.Connections).Append(", \"received\": ").Append(i.Received).Append(", \"ownSent\": ").Append(i.Sent).Append(", \"gatedSent\": ").Append(i.GatedSent).Append(", \"gateRefused\": ").Append(i.GateRefused);
                if (i != null) sb.Append(", \"filter\": \"").Append((i.Filter ?? "").Replace("\\", "/").Replace("\"", "'")).Append("\"");          // filtro efectivo del servidor (sin credenciales)
                sb.Append(" },\n");
                var gc = s.Gate;
                sb.Append("  \"txMonitor\": \"").Append((TxMonitor ?? "").Replace("\\", "/").Replace("\"", "'")).Append("\",\n");
                sb.Append("  \"rfToIs\": { \"note\": \"sin confirmacion externa: APRS-IS no devuelve acuse por paquete\"");
                if (gc != null) sb.Append(", \"evaluated\": ").Append(gc.Evaluated).Append(", \"unique\": ").Append(gc.Unique).Append(", \"duplicates\": ").Append(gc.Duplicates).Append(", \"rejected\": ").Append(gc.Rejected).Append(", \"queued\": ").Append(gc.Pending).Append(", \"writtenToConnection\": ").Append(gc.Written).Append(", \"notWritten\": ").Append(gc.NotWritten).Append(", \"undetermined\": ").Append(gc.Undetermined);
                sb.Append(" },\n");
                sb.Append("  \"rfPackets\": ").Append(s.RfPackets).Append(", \"database\": { \"packets\": ").Append(s.Db == null ? -1 : s.Db.Packets).Append(", \"receptions\": ").Append(s.Db == null ? -1 : s.Db.Receptions).Append(", \"stations\": ").Append(s.Db == null ? -1 : s.Db.Stations).Append(" },\n");
                sb.Append("  \"channel\": { \"detector\": \"").Append(s.DetectorState).Append("\", \"monitor\": \"").Append(s.ChannelState).Append("\", \"validatedForLiveRf\": ").Append(s.ValidatedForLiveRf ? "true" : "false").Append(", \"observerDropped\": ").Append(s.ObserverDropped).Append(" },\n");
                sb.Append("  \"txQueue\": { \"queued\": ").Append(s.TxQueued).Append(", \"wait\": \"").Append((s.TxWait ?? "").Replace("\\", "/").Replace("\"", "'")).Append("\", \"activityPhase\": \"").Append(s.ActivityPhase).Append("\", \"dcdSeen\": ").Append(s.DcdSeen ? "true" : "false").Append(", \"dcdActiveSeconds\": ").Append(s.DcdActiveSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)).Append(", \"quietSeconds\": ").Append(s.QuietSeconds).Append(" },\n");
                sb.Append("  \"txOutputOpens\": ").Append(s.AudioOpens).Append(", \"pttOpens\": ").Append(s.PttOpens).Append("\n}\n");
                Directory.CreateDirectory(Path.GetDirectoryName(file)); var tmp = file + ".tmp"; File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false)); File.Move(tmp, file, true);
            }
            catch (Exception) { }
        }
    }
}
