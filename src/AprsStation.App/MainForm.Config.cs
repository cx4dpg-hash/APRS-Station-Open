// APRS Station 2.0: pantalla unica de Configuracion. Diez categorias con el contenido en el mismo lugar (sin ventanas secundarias para los ajustes habituales). Cada ajuste tiene una sola ubicacion.
// Las categorias del perfil las pinta ProfileEditorForm; el resto son los paneles que ya existian, incrustados.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using AprsStation.AudioSetup;
using AprsStation.Core.Audio;
using AprsStation.Core.Logbook;
using AprsStation.Core.Model;
using AprsStation.Core.Radio;
using AprsStation.Core.Storage;
using AprsStation.Runtime;
using TxN = AprsStation.Core.Tx;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        internal static class Cfg
        {
            public const int Station = 0, Radio = 1, AprsIs = 2, Tx = 3, Comms = 4, Maps = 5, Data = 6, App = 7, Updates = 8, Diagnostics = 9;
            public static readonly string[] Names = { "Estación", "Radio y audio", "APRS-IS", "Transmisión", "Comunicaciones", "Cartografía y 3D", "Datos y respaldos", "Aplicación", "Actualizaciones", "Diagnóstico" };
        }

        private Panel _cfg, _cfgHost; private CategoryNav _cfgNav; private Control _cfgPanel; private ProfileEditorForm _cfgEditor;
        private DateTime _cfgAt = DateTime.MinValue; private int _cfgCat, _cfgDataTab; private string _cfgEditorId = ""; private bool _cfgNew, _cfgRunning, _cfgBusy;
        internal ProfileEditorForm ConfigEditor { get { return _cfgEditor; } }
        internal Control ConfigPanel { get { return _cfgPanel; } }
        internal int ConfigCategory { get { return _cfgCat; } }

        private void BuildConfigView()
        {
            _cfg = new Panel { BackColor = T.Panel, Visible = false, AccessibleName = "Configuración" };
            _cfgHost = new Panel { Dock = DockStyle.Fill, BackColor = T.Panel };
            _cfgNav = new CategoryNav { Dock = DockStyle.Left, Width = T.S(190) }; _cfgNav.SetItems(Cfg.Names); _cfgNav.Chosen = SelectCategory;
            _cfg.Controls.Add(_cfgHost); _cfg.Controls.Add(_cfgNav);
        }

        private void LayoutCfg() { }

        /// <summary>Abre la Configuracion en una categoria.</summary>
        internal void ShowConfig(int category, int dataTab = -1)
        {
            if (dataTab >= 0) _cfgDataTab = dataTab;
            Popover.CloseAny(); _cfgCat = category; _cfgNav.Selected = category;
            if (_page != PgX.Config) SetPage(PgX.Config); else SelectCategory(category);
        }

        /// <summary>Entrada en la pagina, cambios de motor o de perfil: pone la pantalla al dia sin perder lo editado.</summary>
        private void RefreshCfg()
        {
            if (_page != PgX.Config || _cfgBusy) return;
            bool running = _rt.Running; string id = _profiles.SelectedItem as string ?? "";
            if (_cfgEditor != null)
            {
                if (!_cfgNew && id != _cfgEditorId)
                {
                    if (_cfgEditor.Dirty) AddAlert("info", "Configuración: se descartaron cambios sin guardar del perfil «" + _cfgEditorId + "».");
                    DisposeEditor();
                }
                else if (running != _cfgRunning)
                {
                    if (!_cfgEditor.Dirty) DisposeEditor();
                    else { _cfgRunning = running; _cfgEditor.SetEngineRunning(running); _cfgEditor.LiveApply = running ? LiveApplyTx : (Func<Action<Profile>, (bool, string)>)null; }
                }
            }
            bool profileCat = _cfgCat <= Cfg.Tx;
            if (profileCat ? (_cfgEditor == null ? _cfgHost.Controls.Count == 0 : !_cfgEditor.Visible) : _cfgPanel == null || _cfgPanel.IsDisposed) SelectCategory(_cfgCat);
        }

        /// <summary>Al salir de la pagina: se liberan los paneles; el editor se conserva solo si tiene cambios sin guardar.</summary>
        private void LeaveCfg()
        {
            DisposePanel();
            if (_cfgEditor != null && !_cfgEditor.Dirty) { DisposeEditor(); _cfgNew = false; }
        }

        private void DisposePanel()
        {
            if (_cfgPanel == null) return; if (Updating) return; var p = _cfgPanel; _cfgPanel = null; _cfgHost.Controls.Remove(p); p.Dispose();
            LastDiagnostics = null;
            if (_cfgPanelCat == Cfg.Maps) { ApplyMapCartography(); if (_sum3d) Load3DSummary(); }
            if (_cfgPanelCat == Cfg.Updates && _upd != null && _upd.Last != null) OnUpdateChecked(_upd.Last);
            _cfgPanelCat = -1;
        }
        private int _cfgPanelCat = -1;
        private bool Updating { get { return _cfgPanel != null && Find<UpdateForm>(_cfgPanel) is UpdateForm u && u.Installing; } }      // durante una instalacion el panel no se descarta
        private static TForm Find<TForm>(Control c) where TForm : Control { foreach (Control k in c.Controls) { if (k is TForm t) return t; var x = Find<TForm>(k); if (x != null) return x; } return null; }

        private void DisposeEditor()
        {
            if (_cfgEditor == null) return; var e = _cfgEditor; _cfgEditor = null; _cfgHost.Controls.Remove(e); e.Dispose();
            for (int i = Cfg.Station; i <= Cfg.Tx; i++) _cfgNav.SetDot(i, null);
        }

        private void SelectCategory(int category)
        {
            if (_cfgBusy) return; _cfgBusy = true;
            try
            {
                _cfgCat = category; _cfgNav.Selected = category;
                if (category <= Cfg.Tx)
                {
                    DisposePanel(); EnsureEditor();
                    if (_cfgEditor != null) { _cfgEditor.SelectSection(category); _cfgEditor.Visible = true; _cfgEditor.BringToFront(); }
                }
                else
                {
                    DisposePanel(); if (_cfgEditor != null) { if (_cfgEditor.Dirty) _cfgEditor.Visible = false; else { DisposeEditor(); _cfgNew = false; } }
                    var panel = new Panel { Dock = DockStyle.Fill, BackColor = T.Panel }; _cfgPanel = panel; _cfgPanelCat = category; _cfgHost.Controls.Add(panel); panel.BringToFront();
                    try { BuildCategory(category, panel); }
                    catch (Exception ex)
                    {
                        StartupTrace.Write("EXCEPCION-CONFIG " + Cfg.Names[category], ex.ToString());          // la excepcion completa queda en logs\arranque.log: en pantalla solo cabe el mensaje
                        panel.Controls.Add(Message("No se pudo abrir «" + Cfg.Names[category] + "»: " + ex.Message + "\nEl detalle quedó en logs\\arranque.log.")); AddAlert("warn", Cfg.Names[category] + ": " + ex.Message);
                    }
                }
            }
            finally { _cfgBusy = false; }
        }

        private static Label Message(string text) { return new Label { Text = text, Dock = DockStyle.Top, AutoSize = false, Height = T.S(60), ForeColor = T.Muted, Padding = new Padding(T.S(18), T.S(14), T.S(18), 0) }; }

        // ------------------------------------------------------------------ categorias del perfil
        private void EnsureEditor()
        {
            if (_cfgEditor != null) return;
            foreach (var c in _cfgHost.Controls.Cast<Control>().ToArray()) { _cfgHost.Controls.Remove(c); c.Dispose(); }
            var paths = Paths(); var store = new ProfileStore(paths); string id = _profiles.SelectedItem as string; Profile profile = null; bool isNew = _cfgNew;
            if (!isNew)
            {
                if (id == null)
                {
                    var empty = new Panel { Dock = DockStyle.Fill }; var create = SettingsUi.Button("Crear el primer perfil", 180); create.SetBounds(T.S(18), T.S(62), T.S(200), T.S(28)); create.Click += (s, e) => NewProfile();
                    empty.Controls.Add(create); empty.Controls.Add(Message("Aún no hay ningún perfil: indicativo, ubicación y APRS-IS.")); _cfgHost.Controls.Add(empty); return;
                }
                var load = store.Load(id); profile = load.Profile;
                if (profile == null) { _cfgHost.Controls.Add(Message("No se pudo leer el perfil: " + string.Join(" ", load.Issues.Select(i => i.Message)))); return; }
            }
            else profile = BlankProfile();
            _cfgRunning = _rt.Running;
            var ed = new ProfileEditorForm(paths, store, profile, isNew, _cfgRunning, RadioKitFor);
            _cfgEditor = ed; _cfgEditorId = isNew ? "" : id;
            SettingsUi.Embed(ed, _cfgHost); ed.SetProfileBar(ProfileBar(isNew));
            ed.DigiStatus = pid => DigiStateText(store.Load(pid).Profile); ed.PskStateText = pid => PskText(store.Load(pid).Profile); ed.PskApply = SwitchPskReporter; ed.Refresh2();
            ed.SectionRequested += i => { _cfgCat = i; _cfgNav.Selected = i; };
            ed.IssuesChanged += (errs, warns) => { for (int i = 0; i < 4; i++) _cfgNav.SetDot(i, errs[i] > 0 ? T.Bad : warns[i] > 0 ? T.Warn : (Color?)null); };
            ed.OpenTxPanel += () => ShowTool(Pg.Tx);
            ed.ProfileWritten += saved =>
            {
                bool created = _cfgNew; _cfgNew = false; _cfgEditorId = saved;
                if (created || !_profiles.Items.Contains(saved)) { var was = _cfgBusy; _cfgBusy = true; try { LoadProfiles(saved); } finally { _cfgBusy = was; } ed.SetProfileBar(ProfileBar(false)); }
                AddAlert("info", "Perfil «" + saved + "» " + (created ? "creado." : "guardado.")); UpdateButtons();
            };
            ed.LiveApply = _cfgRunning ? LiveApplyTx : (Func<Action<Profile>, (bool, string)>)null;
            ed.Refresh2();
        }

        private static Profile BlankProfile()
        {
            var p = SampleProfiles.FictitiousRxOnly(); p.Id = ""; p.Name = ""; p.Notes = ""; p.Station.Callsign = ""; p.Station.Ssid = 0; p.Station.Comment = ""; p.Station.Location = new LocationInfo();
            p.Role = StationRole.Monitor; p.AprsIs.SecretRef = ProfileEditorForm.DefaultSecretRef; return p;
        }

        private Control ProfileBar(bool isNew)
        {
            var bar = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            if (isNew)
            {
                var l = SettingsUi.Value("Perfil nuevo, sin guardar"); l.Margin = new Padding(0, T.S(6), T.S(12), 0); var cancel = SettingsUi.Button("Cancelar"); cancel.Click += (s, e) => BeginInvoke(new Action(() => { _cfgNew = false; DisposeEditor(); SelectCategory(Cfg.Station); }));
                bar.Controls.Add(l); bar.Controls.Add(cancel); return bar;
            }
            bool run = _rt.Running;
            var choice = SettingsUi.Choice(230); choice.AccessibleName = "Perfil activo"; var ids = _profiles.Items.Cast<object>().Select(o => Convert.ToString(o)).ToArray(); choice.SetItems(ids); choice.SelectedIndex = _profiles.SelectedIndex; choice.Enabled = _profiles.Enabled && !run;
            choice.Margin = new Padding(0, T.S(2), T.S(8), T.S(2));
            choice.SelectedIndexChanged += (s, e) =>
            {
                int i = choice.SelectedIndex; if (i < 0 || i == _profiles.SelectedIndex) return;
                BeginInvoke(new Action(() =>
                {
                    if (_cfgEditor != null && _cfgEditor.Dirty && !Ui.Confirm(this, "Cambiar de perfil", "Hay cambios sin guardar en este perfil. ¿Descartarlos y cambiar de perfil?", "Descartar")) { choice.SelectedIndex = _profiles.SelectedIndex; return; }
                    DisposeEditor(); _profiles.SelectedIndex = i; SelectCategory(Cfg.Station);
                }));
            };
            var bNew = SettingsUi.Button("Nuevo"); var bDup = SettingsUi.Button("Duplicar…"); var bDel = SettingsUi.Button("Eliminar…");
            bNew.Enabled = bDup.Enabled = bDel.Enabled = !run;
            bNew.Click += (s, e) => BeginInvoke(new Action(NewProfile));
            bDup.Click += (s, e) => BeginInvoke(new Action(() => { if (DuplicateProfile()) { DisposeEditor(); SelectCategory(Cfg.Station); } }));
            bDel.Click += (s, e) => BeginInvoke(new Action(() => { if (DeleteProfile()) { DisposeEditor(); SelectCategory(Cfg.Station); } }));
            bar.Controls.AddRange(new Control[] { choice, bNew, bDup, bDel }); return bar;
        }

        /// <summary>Controles y modelos de radio de un perfil: el controlador del motor en marcha (la unica autoridad) o uno simulado, el banco de pruebas y la lectura de niveles.</summary>
        private RadioKit RadioKitFor(Profile prof)
        {
            var paths = Paths(); var store = new ProfileStore(paths); var inv = WindowsAudio.Capture(); var ports = new RegistryComPortEnumerator();
            TxN.TxPump pump = null; var tx = _rt.Running ? _rt.TxController : null; if (tx == null) tx = NewSimulatedController(store, prof.Id, out pump);
            string gen = Path.Combine(RxRuntime.FindDirewolfDir() ?? "", "gen_packets.exe");
            TxN.IAfskModulator mod = File.Exists(gen) ? new TxN.GenPacketsModulator(gen, TxN.GenPacketsModulator.DireWolf181Sha256) : new TxN.UnavailableModulator("no se encuentra gen_packets.exe");
            var bench = new TxN.TxBench(mod, new TxN.Win32SerialPortFactory(), new TxN.WinMmWaveOutFactory(), WindowsAudio.Capture, new TxN.TxBenchLog(() => Path.Combine(paths.LogsDir, "tx-" + DateTime.Now.ToString("yyyyMMdd") + ".log")), () => tx, levelMonitor: _rt.TxMeter);
            var model = new RadioSetupModel(prof, ports, store, inv, tx, () => new TxN.TxEnvironment(WindowsAudio.Capture(), ports.List()), bench, new PttVerificationStore(paths));
            model.SendPositionNow = () => _rt.SendRfPosition(); var audioModel = new AudioSetupModel(prof, inv, store, new AsioChannelDetector());
            var lv = new LevelReader();                      // RX: la MISMA memoria compartida que ya lee el monitor de audio (solo lectura; no abre otro ASIO)
            var screen = new RadioSetupForm(model, null, () => { var sn = lv.Read(); return sn.Ok ? new RxLevelSample(sn.Live, sn.Peak, sn.Rms, sn.Peak >= -1.0) : null; }, audioModel, () => _rt.Running, () => AudioInventory(audioModel));
            var own = pump; var ctl = tx;
            return new RadioKit(screen, audioModel, () => { lv.Dispose(); if (own != null) { ctl.DisableTx("cierre de la configuración de radio"); own.Dispose(); } UpdateButtons(); });      // con el motor en marcha NO se toca su controlador
        }

        /// <summary>Con el motor en marcha: las preferencias de transmision se guardan validadas y se aplican en vivo (la misma via que el panel de transmision).</summary>
        private (bool Ok, string Message) LiveApplyTx(Action<Profile> change) { return TxEdit("Preferencias de transmisión aplicadas", change); }

        // ------------------------------------------------------------------ resto de categorias
        private static Panel Titled(Control host, string title, params Control[] actions)
        {
            var body = new Panel { Dock = DockStyle.Fill, BackColor = T.Panel };
            var head = new Panel { Dock = DockStyle.Top, Height = T.S(40), BackColor = T.Panel, Padding = new Padding(T.S(18), T.S(4), T.S(18), 0) };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, T.S(3), 0, 0) }; bar.Controls.AddRange(actions);
            head.Controls.Add(new Label { Text = title, Font = T.Title, ForeColor = T.Text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }); head.Controls.Add(bar);
            host.Controls.Add(body); host.Controls.Add(head); return body;
        }

        private void BuildCategory(int category, Panel panel)
        {
            switch (category)
            {
                case Cfg.Comms:
                    {
                        var body = Titled(panel, "Comunicaciones"); var svc = Logbook();
                        if (svc == null) { body.Controls.Add(Message("El libro de guardia no está disponible.")); break; }
                        var f = new QrzConfigForm(_lbSecrets, svc, LogCall.Base(LogProfile().Full), () => BeginInvoke(new Action(() => { _commsPage = Pg.Messages; SetPage(Pg.Messages); })), () => BeginInvoke(new Action(() => { _commsPage = Pg.Logbook; SetPage(Pg.Logbook); })));
                        LastQrzForm = f; SettingsUi.Embed(f, body); break;
                    }
                case Cfg.Maps:
                    {
                        var body = Titled(panel, "Cartografía y 3D"); var s = IonSecrets();
                        if (s == null) { body.Controls.Add(Message("El almacén protegido de Windows no está disponible.")); break; }
                        SettingsUi.Embed(new CesiumConfigForm(s, () => _set.Viewer3DTerrain, v => { _set.Viewer3DTerrain = v; _set.Save(UiFile()); }, () => _set.Viewer3DBase ?? "sat", () => BeginInvoke(new Action(() => SetSpace(Space.Map)))), body); break;
                    }
                case Cfg.Data:
                    {
                        var open = SettingsUi.Button("Abrir la carpeta de datos"); open.Click += (s, e) => OpenData();
                        var body = Titled(panel, "Datos y respaldos", open);
                        var tabs = new ThemedTabs { Dock = DockStyle.Fill, BackColor = T.Panel }; var pages = new[] { tabs.AddPage("Historial"), tabs.AddPage("Regiones de interés"), tabs.AddPage("Respaldos"), tabs.AddPage("Almacenamiento"), tabs.AddPage("Copias de versiones") };
                        foreach (var p in pages) p.BackColor = T.Panel; body.Controls.Add(tabs);
                        Action build = () =>
                        {
                            int i = tabs.SelectedIndex; _cfgDataTab = i; if (pages[i].Controls.Count > 0) return;
                            Form f = i == 0 ? (Form)new RetentionForm(Paths().DataDir, DbPath()) : i == 1 ? new CoverageForm(Cov(), CoverageNow, () => { _areaKey = ""; SyncIsSubscription(true); }) : i == 2 ? NewPersonalBackups() : i == 3 ? new MaintenanceForm(Paths().Root, AppContext.BaseDirectory) : (Form)new BackupsForm(Paths().Root, Paths().DataDir);
                            SettingsUi.Embed(f, pages[i]);
                        };
                        tabs.SelectedIndex = Math.Max(0, Math.Min(4, _cfgDataTab)); tabs.SelectedIndexChanged += (s, e) => build(); build(); break;
                    }
                case Cfg.App: BuildAppCategory(Titled(panel, "Aplicación")); break;
                case Cfg.Updates:
                    {
                        var body = Titled(panel, "Actualizaciones");
                        if (_upd == null) _upd = new UpdateController(_args, Paths().Root);
                        SettingsUi.Embed(new UpdateForm(_upd), body); break;
                    }
                default:
                    {
                        var export = SettingsUi.Button("Exportar diagnóstico…"); export.Click += (s, e) => { string path; if (HelpSupport.Export(this, BuildDiagnostics(), out path)) AddAlert("info", "Diagnóstico exportado: " + path); };
                        var body = Titled(panel, "Diagnóstico", export);
                        var f = new DiagnosticsForm(() => _rt.Snapshot(), () => { var r = _lv.Read(); return (r.Ok && !_noMeter, r.Live, r.Peak, r.Rms); }, () => _rt.TxMeter.Snapshot(), () => (_alertErr, _alertWarn), () => BeginInvoke(new Action(() => ShowTool(Pg.Monitor))));
                        LastDiagnostics = f; SettingsUi.Embed(f, body); break;
                    }
            }
        }

        /// <summary>Preferencias de la aplicacion (se aplican al momento). No tocan el perfil ni la transmision.</summary>
        private void BuildAppCategory(Panel body)
        {
            var page = SettingsUi.Page(); body.Controls.Add(page); bool loading = true;
            var win = SettingsUi.Check("Iniciar APRS Station al iniciar sesión en Windows"); var tray = SettingsUi.Check("Al cerrar la ventana, seguir funcionando en la bandeja"); var eng = SettingsUi.Check("Iniciar el motor al abrir la aplicación");
            var result = SettingsUi.Hint("");
            try { win.Checked = WindowsAutostart.IsEnabled; } catch (Exception) { }
            tray.Checked = _set.CloseToTray; eng.Checked = _set.StartEngine;
            page.Controls.Add(SettingsUi.Header("Inicio")); page.Controls.Add(new SettingRow("Windows", win)); page.Controls.Add(SettingsUi.Hint("Arranca en la bandeja y con el motor iniciado. Usa una entrada de inicio del usuario: no instala servicios ni tareas."));
            page.Controls.Add(new SettingRow("Motor", eng));
            page.Controls.Add(SettingsUi.Header("Ventana")); page.Controls.Add(new SettingRow("Al cerrar", tray)); page.Controls.Add(SettingsUi.Hint("«Salir» en el menú de la bandeja detiene el motor de forma ordenada."));
            page.Controls.Add(result);
            page.Controls.Add(SettingsUi.Header("Ayuda"));
            var manual = SettingsUi.Button("Manual", 110); manual.Click += (s, e) => { string err; if (!HelpSupport.OpenManual(out err)) AddAlert("warn", "No se pudo abrir el manual: " + err); };
            var about = SettingsUi.Button("Acerca de…", 110); about.Click += (s, e) => HelpSupport.Info(this, "Acerca de APRS Station 2.0", HelpSupport.AboutText());
            var idea = SettingsUi.Button("Sugerencias…", 120); idea.Click += (s, e) => HelpSupport.OpenSuggestion(this);
            page.Controls.Add(new SettingRow("Documentación", manual, about)); page.Controls.Add(new SettingRow("Contacto", idea)); page.Controls.Add(SettingsUi.Hint("«Sugerencias» abre un borrador de correo; nada se envía solo."));
            win.CheckedChanged += (s, e) =>
            {
                if (loading) return; bool want = win.Checked; bool ok; try { ok = WindowsAutostart.Set(want); } catch (Exception ex) { ok = false; AddAlert("warn", "Opciones: " + ex.Message); }
                result.Text = ok ? (want ? "Arranque con Windows activado." : "Arranque con Windows desactivado.") : "No se pudo cambiar el arranque con Windows.";
                if (!ok) { loading = true; win.Checked = !want; loading = false; }
            };
            Action save = () => { try { _set.Save(UiFile()); result.Text = "Guardado."; } catch (Exception ex) { result.Text = "No se pudo guardar: " + ex.Message; } };
            tray.CheckedChanged += (s, e) => { if (loading) return; _set.CloseToTray = tray.Checked; save(); };
            eng.CheckedChanged += (s, e) => { if (loading) return; _set.StartEngine = eng.Checked; save(); };
            loading = false;
        }
    }
}
