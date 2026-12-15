// Autoprueba aislada de la pantalla de Configuracion (--selftest <carpeta> --selftest-ajustes): conservacion de valores, validacion, perfil nuevo y capturas SOLO de la ventana de la aplicacion.
// Perfil ficticio; no inicia el motor ni abre puertos o audio.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Model;
using AprsStation.Core.Storage;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        private static Profile ConfigSample()
        {
            var p = SampleProfiles.FictitiousRxOnly(); p.Id = "qx9ggg-1"; p.Name = "Estación de prueba"; p.Notes = "Notas que la pantalla no edita";
            p.Station.Callsign = "QX9GGG"; p.Station.Ssid = 1; p.Station.Comment = "iGate de prueba"; p.Station.Symbol = new SymbolInfo { Table = "T", Code = "&" };
            p.Station.Location = new LocationInfo { Mode = LocationMode.Fixed, Latitude = -34.9012345, Longitude = -16.1645678, AltitudeMeters = 43.5, Ambiguity = 0 };
            p.Role = StationRole.Igate; p.AprsIs.Enabled = true; p.AprsIs.Host = "127.0.0.1"; p.AprsIs.Port = 14580; p.AprsIs.Filter = ""; p.AprsIs.SecretRef = ProfileEditorForm.DefaultSecretRef;
            p.Audio.Input = new AudioEndpoint { Api = AudioApi.Asio, DeviceName = "Dispositivo ASIO de prueba", DeviceId = "asio-prueba", Channels = new List<int> { 3 }, SampleRate = 48000, BufferSize = 256 };
            p.Ptt.Method = PttMethod.SerialRts; p.Ptt.SerialPort = "COM7"; p.Radio.Name = "Equipo de prueba"; p.Radio.FrequencyMhz = 144.93;
            p.Gps.SerialPort = "COM5"; p.Gps.BaudRate = 19200; p.ExternalTnc.Host = "192.168.1.9"; p.ExternalTnc.Port = 9000;
            p.Tx.Enabled = true; p.Tx.LicenseAcknowledged = true; p.Tx.LicenseAcknowledgedUtc = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
            p.Audio.Output = new AudioEndpoint { Api = AudioApi.WinMM, DeviceName = "Salida de prueba", DeviceId = "winmm-prueba", Channels = new List<int> { 1 }, SampleRate = 48000 };
            p.Ptt.Invert = true; p.Tx.TxDelayMs = 350; p.Tx.AudioLevelPercent = 40; p.Tx.Digipeater.Enabled = false; p.Tx.Digipeater.Aliases = new List<string> { "WIDE1-1" };
            p.Station.Beacons.Clear();
            p.Station.Beacons.Add(new Beacon { Id = "rf-pos", Enabled = true, Kind = BeaconKind.Position, SendTo = BeaconDestination.Rf, DelaySeconds = 90, IntervalSeconds = 1800, Via = "WIDE2-1", Comment = "iGate RF 144.930" });
            p.Station.Beacons.Add(new Beacon { Id = "is-pos", Enabled = true, Kind = BeaconKind.Position, SendTo = BeaconDestination.AprsIs, DelaySeconds = 45, IntervalSeconds = 3600, Via = "", Comment = "iGate APRS Internet" });
            return p;
        }

        private static Profile ConfigWith(Profile p, Action<Profile> change) { var c = ProfileSerializer.Deserialize(ProfileSerializer.Serialize(p)).Profile; change(c); return c; }

        /// <summary>Respaldos, almacenamiento, copias de versiones y versiones del canal sobre la carpeta de prueba propia.</summary>
        private async Task CheckCare(Action<string, bool, string> ck, Func<string, Task> shot, Func<int, Task> wait)
        {
            var root = Paths().Root; var ver = AprsStation.Core.AppVersion.Full;
            var data = Path.Combine(root, "data"); Directory.CreateDirectory(data); using (var d = SqliteDb.Open(Path.Combine(data, "libro.db"))) d.Script("CREATE TABLE IF NOT EXISTS qso(id INTEGER PRIMARY KEY); INSERT INTO qso DEFAULT VALUES;");
            PersonalBackup.Create(root, PersonalBackup.Automatic, ver, DateTime.UtcNow.AddDays(-90)); PersonalBackup.Create(root, PersonalBackup.Automatic, ver, DateTime.UtcNow.AddDays(-1));
            void Seed(string rel, int days, int kb) { var f = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllBytes(f, new byte[kb * 1024]); File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-days)); }
            Seed("logs/antiguo.log", 60, 300); Seed("updates/descargas/AprsStation-vieja-Setup.exe", 9, 2048); Seed("updates/descargas/AprsStation-nueva-Setup.exe", 1, 2048); Seed("meteo/mapa.png", 2, 512);

            ShowConfig(Cfg.Data, 2); await wait(900); var bf = Find<PersonalBackupsForm>(ConfigPanel);
            ck("respaldosEnLaPantalla", bf != null && bf.Listed == 2, bf == null ? "sin panel" : bf.SummaryText);
            if (bf != null)
            {
                await bf.CreateNow(); ck("respaldoManualCreadoYVerificado", bf.Listed == 3 && bf.SummaryText.Contains("verificado"), bf.SummaryText);
                bf.Lv.Items[0].Selected = true; await wait(300); await shot("17-datos-respaldos");
                ck("accionesSegunSeleccion", bf.BRestore.Enabled && bf.BExport.Enabled && bf.BDelete.Enabled, "");
                ck("politicaRetiraSoloElAntiguo", bf.ApplyPolicy(true) && bf.Listed == 2, bf.SummaryText);
                bf.NKeep.Value = 12; ck("politicaGuardada", bf.SavePolicy() && PersonalBackupSettings.Load(root).Keep == 12, "");
            }
            ShowConfig(Cfg.App); ShowConfig(Cfg.Data, 3); await wait(1500); var mf = Find<MaintenanceForm>(ConfigPanel);
            ck("almacenamientoCalculado", mf != null && mf.PlanCount >= 3, mf == null ? "sin panel" : mf.RecoverText);
            if (mf != null)
            {
                await shot("18a-datos-almacenamiento");
                await mf.CleanAsync(true); await wait(500);
                ck("limpiezaConservaDatos", File.Exists(Path.Combine(data, "libro.db")) && !File.Exists(Path.Combine(root, "logs", "antiguo.log")) && File.Exists(Path.Combine(root, "updates", "descargas", "AprsStation-nueva-Setup.exe")) && PersonalBackup.List(root).Count == 2, mf.ResultText);
                await shot("18b-datos-almacenamiento-limpio");
            }
            ShowConfig(Cfg.App); ShowConfig(Cfg.Data, 4); await wait(900); await shot("18c-datos-copias-de-versiones");
            ShowConfig(Cfg.Updates); await wait(1500); var uf = Find<UpdateForm>(ConfigPanel);
            ck("versionesSinCatalogoSeInforman", uf != null && uf.CatalogText.Length > 0 && uf.Versions.Items.Count == 0, uf == null ? "sin panel" : uf.CatalogText);
            if (uf != null)
            {
                AprsStation.Core.Update.CatalogEntry E(string v, string date) { var m = new AprsStation.Core.Update.UpdateManifest("APRS Station", v, date, "Novedades de la versión " + v + " (ejemplo de prueba).", new AprsStation.Core.Update.UpdateArtifact[0], "k1", ""); var c = AprsStation.Core.Update.VersionCatalog.Compare(v, ver); return new AprsStation.Core.Update.CatalogEntry(m, c.Relation, c.Reason); }
                uf.ShowCatalog(new AprsStation.Core.Update.Catalog(true, "4 versiones de ejemplo (datos de prueba, no publicadas).", new[] { E("2.0.0-rc23", "2026-12-05T12:00:00Z"), E(ver.Split('+')[0], "2026-12-01T12:00:00Z"), E("2.0.0-rc13", "2026-11-29T22:24:00Z"), E("1.0.1-rc7", "2026-11-17T16:39:00Z") }));
                uf.Versions.Items[2].Selected = true; await wait(300);
                ck("versionAnteriorOfreceVolver", uf.BVersion.Enabled && uf.BVersion.Text.StartsWith("Volver"), uf.BVersion.Text);
                uf.Versions.Items[3].Selected = true; await wait(200); ck("versionIncompatibleNoSeOfrece", !uf.BVersion.Enabled, ""); uf.Versions.Items[2].Selected = true; await wait(200);
                await shot("19-actualizaciones");
            }
        }

        private async void RunSettingsCheck()
        {
            var checks = new List<(string Name, bool Ok, string Detail)>(); var dir = _args.SelfTestDir; var evid = Path.Combine(dir, "capturas");
            Action<string, bool, string> ck = (n, ok, d) => checks.Add((n, ok, d ?? ""));
            try
            {
                _selfTestDone = true; Directory.CreateDirectory(evid);
                var paths = Paths(); var store = new ProfileStore(paths); var sample = ConfigSample();
                var saved = store.Save(sample); ck("perfilDePruebaValido", saved.Saved, string.Join(" ", saved.Issues.Select(i => i.Message)));
                new DpapiSecretStore(paths).Set(ProfileEditorForm.DefaultSecretRef, "31337");
                var file = paths.ProfilePath(sample.Id); var original = File.ReadAllText(file); LoadProfiles(sample.Id);
                string tag = ((int)Math.Round(T.Sc * 100)).ToString();
                WindowState = FormWindowState.Normal; Size = new System.Drawing.Size(Math.Min(T.S(1240), Screen.PrimaryScreen.WorkingArea.Width), Math.Min(T.S(820), Screen.PrimaryScreen.WorkingArea.Height)); Show(); Application.DoEvents();
                Func<int, Task> wait = async ms => { await Task.Delay(ms); Application.DoEvents(); };
                Func<string, Task> shot = async name => { await wait(500); ShotDialog(this, Path.Combine(evid, name + "-" + tag + ".png")); };
                Func<string> current = () => File.ReadAllText(file);

                ShowConfig(Cfg.Station); await wait(600); var ed = ConfigEditor;
                ck("editorEnLaMismaPantalla", ed != null && ed.Visible && _cfg.Visible && Application.OpenForms.Cast<Form>().Count(f => f.TopLevel && f.Visible) == 1, "");
                ck("abrirNoGeneraCambios", !ed.Dirty, ""); string msg; ck("guardarSinCambiosNoEscribe", ed.SaveNow(out msg) && current() == original, msg);
                await shot("01-estacion");
                ed.TestExpand(true, false); ed.TestScroll(T.S(230)); await shot("02-estacion-simbolos"); ed.TestExpand(false, true); ed.TestScroll(10000); await shot("03-estacion-ubicacion-avanzado"); ed.TestExpand(false, false); ed.TestScroll(0);
                ck("idInternoNoEditable", ed.Id.ReadOnly && ed.Id.Text == sample.Id, ed.Id.Text);

                // ---- recorrer todo sin tocar nada no ensucia ni escribe
                for (int c = 0; c < Cfg.Names.Length; c++) { ShowConfig(c); await wait(250); }
                ShowConfig(Cfg.Station); await wait(300); ed = ConfigEditor;
                ck("navegarNoEscribe", current() == original && !ed.Dirty, "");

                ShowConfig(Cfg.Radio); ed.SelectRadioTab(0); await shot("04-radio-recepcion-audio");
                ed.RxSource.SelectedIndex = 1; await shot("05-radio-recepcion-tnc-tcp"); ck("ordenTncTcp", ed.OrderProblems() == "", ed.OrderProblems());
                ck("tncTcpSoloSusCampos", ed.TncHost.Enabled && !ed.TncCom.Enabled, "");
                ed.RxSource.SelectedIndex = 2; await shot("06-radio-recepcion-tnc-serie"); ck("ordenTncSerie", ed.OrderProblems() == "", ed.OrderProblems()); ed.RxSource.SelectedIndex = 0;
                ed.SelectRadioTab(1); await shot("07-radio-ptt-salida"); ed.SelectRadioTab(2); await shot("08-radio-pruebas"); ed.SelectRadioTab(0);
                ed.LocMode.SelectedIndex = 2; ed.LocMode.SelectedIndex = 1; ed.IsEnabled.Checked = false; ed.IsEnabled.Checked = true;
                ck("alternarOpcionesYVolverNoEsUnCambio", !ed.Dirty, "");

                ShowConfig(Cfg.AprsIs); ed.TestExpand(false, true); await shot("09-aprs-is"); ed.TestExpand(false, false);
                ShowConfig(Cfg.Tx); await shot("10-transmision-balizas"); ed.TestExpand(false, true); ed.TestScroll(10000); await shot("11-transmision-limites"); ed.TestExpand(false, false); ed.TestScroll(0);

                // ---- un solo cambio: solo cambia ese campo; lo oculto y lo no editado se conservan
                ShowConfig(Cfg.Station); ed.Comment.Text = "Comentario nuevo"; await wait(500); ck("cambioDetectado", ed.Dirty, "");
                ck("guardaUnCambio", ed.SaveNow(out msg), msg);
                var after = store.Load(sample.Id).Profile; var expected = ProfileSerializer.Deserialize(original).Profile; expected.Station.Comment = "Comentario nuevo";
                ck("soloCambiaElCampoEditado", ProfileSerializer.Serialize(after) == ProfileSerializer.Serialize(expected), "");
                var rfa = after.Station.Beacons.First(b => b.Id == "rf-pos"); var isa = after.Station.Beacons.First(b => b.Id == "is-pos");
                ck("textosDeBalizasIndependientes", rfa.Comment == "iGate RF 144.930" && isa.Comment == "iGate APRS Internet", rfa.Comment + " / " + isa.Comment);
                ck("intervalosYRetardos", rfa.IntervalSeconds == 1800 && isa.IntervalSeconds == 3600 && rfa.DelaySeconds == 90 && isa.DelaySeconds == 45 && rfa.Via == "WIDE2-1", "");
                ck("audioYPtt", after.Audio.Input.DeviceName == "Dispositivo ASIO de prueba" && after.Audio.Input.Channels.SequenceEqual(new[] { 3 }) && after.Audio.Output.DeviceName == "Salida de prueba" && after.Audio.Output.Channels.SequenceEqual(new[] { 1 }) && after.Ptt.Method == PttMethod.SerialRts && after.Ptt.SerialPort == "COM7" && after.Ptt.Invert && after.Tx.TxDelayMs == 350 && after.Tx.AudioLevelPercent == 40, "");
                ck("credencial", new DpapiSecretStore(paths).Get(ProfileEditorForm.DefaultSecretRef) == "31337" && after.AprsIs.SecretRef == ProfileEditorForm.DefaultSecretRef, "");
                ck("identificadorInterno", after.Id == sample.Id && File.Exists(file), after.Id);
                ck("transmisionHabilitadaSeConserva", after.Tx.Enabled && after.Tx.LicenseAcknowledged, "");
                ck("digipeaterSigueApagado", !after.Tx.Digipeater.Enabled && after.Tx.Digipeater.Aliases.SequenceEqual(new[] { "WIDE1-1" }), "");
                // ---- accesos rapidos del panel de transmision: una sola fuente (el perfil guardado)
                ShowTool(Pg.Tx); await wait(500);
                Func<Profile> disk = () => store.Load(sample.Id).Profile; Func<Profile, string> ser = x => ProfileSerializer.Serialize(x);
                Action<AprsStation.App.FlatBtn> press = b => { b.PerformClick(); Application.DoEvents(); };
                press(_txc.BRf); var want = ser(ConfigWith(expected, x => x.Station.Beacons.First(b => b.Id == "rf-pos").Enabled = false)); ck("rapidoBalizaRfSoloCambiaEso", ser(disk()) == want, "");
                press(_txc.BRf); ck("rapidoBalizaRfVuelve", ser(disk()) == ser(expected), "");
                press(_txc.BIs); ck("rapidoBalizaInternet", ser(disk()) == ser(ConfigWith(expected, x => x.Station.Beacons.First(b => b.Id == "is-pos").Enabled = false)), ""); press(_txc.BIs);
                press(_txc.BGate); ck("rapidoReenvio", ser(disk()) == ser(ConfigWith(expected, x => x.Tx.IgateToRf.Enabled = !expected.Tx.IgateToRf.Enabled)), ""); press(_txc.BGate); ck("rapidosDejanElPerfilComoEstaba", ser(disk()) == ser(expected), "");
                ShowConfig(Cfg.Station); await wait(500); ed = ConfigEditor; ed.Comment.Text = "Editado sin guardar"; await wait(500);
                ShowTool(Pg.Tx); await wait(300); press(_txc.BRf); press(_txc.BGate); await wait(300);
                ShowConfig(Cfg.Tx); await wait(400); ed = ConfigEditor;
                ck("editorPendienteReflejaElAccesoRapido", !ed.RfOn.Checked && ed.Dirty && ed.Comment.Text == "Editado sin guardar", "");
                ed.SaveNow(out msg); var both = ConfigWith(expected, x => { x.Station.Comment = "Editado sin guardar"; x.Station.Beacons.First(b => b.Id == "rf-pos").Enabled = false; x.Tx.IgateToRf.Enabled = !expected.Tx.IgateToRf.Enabled; });
                ck("guardarNoPisaElAccesoRapido", ser(disk()) == ser(both), msg);
                store.Save(ProfileSerializer.Deserialize(ser(expected)).Profile); DisposeEditor(); ShowConfig(Cfg.Station); await wait(400);
                // ---- apagar y encender una baliza conserva su contenido
                ShowConfig(Cfg.Tx); ed = ConfigEditor; ed.RfOn.Checked = false; ck("apagaBalizaRf", ed.SaveNow(out msg), msg);
                var off = store.Load(sample.Id).Profile.Station.Beacons.First(b => b.Id == "rf-pos");
                ck("balizaApagadaConservaTodo", !off.Enabled && off.IntervalSeconds == 1800 && off.Via == "WIDE2-1" && off.Comment == "iGate RF 144.930" && off.DelaySeconds == 90, "");
                ed = ConfigEditor; ed.RfOn.Checked = true; ed.SaveNow(out msg); ck("reencenderDejaElPerfilComoEstaba", ProfileSerializer.Serialize(store.Load(sample.Id).Profile) == ProfileSerializer.Serialize(expected), msg);
                // ---- validacion junto al campo y sin guardar
                ShowConfig(Cfg.Station); ed = ConfigEditor; var before = current(); ed.Lat.Text = "abc"; ed.Callsign.Text = "X"; await wait(600);
                ck("noGuardaInvalido", !ed.SaveNow(out msg) && current() == before, msg); ck("avisosEnumerados", ed.IssueTexts().Any(t => t.Contains("latitud")), string.Join(" | ", ed.IssueTexts()));
                await shot("12-estacion-validacion"); ed.Reload(); ck("descartarRestaura", !ed.Dirty && ed.Lat.Text == "-34.9012345", ed.Lat.Text);

                // ---- motor en marcha (simulado en el editor): solo las preferencias de transmision
                using (var ro = new ProfileEditorForm(paths, store, store.Load(sample.Id).Profile, false, true))
                {
                    Profile applied = null; ro.LiveApply = change => { applied = store.Load(sample.Id).Profile; change(applied); return (true, "Aplicado."); };
                    ck("enMarchaSoloLectura", !ro.Callsign.Enabled && !ro.Host.Enabled && ro.RfOn.Enabled && ro.BeaconOn.Enabled && !ro.IsText.Enabled && !ro.RfText.Enabled, "");
                    ro.RfMin.Value = 45; string m; bool ok = ro.SaveNow(out m);
                    var exp = store.Load(sample.Id).Profile; exp.Station.Beacons.First(b => b.Id == "rf-pos").IntervalSeconds = 2700;
                    ck("enMarchaAplicaSoloLoPermitido", ok && applied != null && ProfileSerializer.Serialize(applied) == ProfileSerializer.Serialize(exp), m);
                }

                ShowConfig(Cfg.Comms); await shot("13-comunicaciones"); ShowConfig(Cfg.Maps); await shot("14-cartografia");
                ShowConfig(Cfg.Data, 0); await shot("15-datos-historial"); ShowConfig(Cfg.App); ShowConfig(Cfg.Data, 1); await shot("16-datos-regiones"); ShowConfig(Cfg.App); await CheckCare(ck, shot, wait);
                ShowConfig(Cfg.App); await shot("18-aplicacion"); ShowConfig(Cfg.Diagnostics); await wait(1200); await shot("20-diagnostico");
                ShowTool(Pg.Tx); await shot("21-panel-transmision");

                // ---- perfil nuevo desde la misma pantalla, con identificador automatico
                NewProfile(); await wait(500); ed = ConfigEditor;
                ed.Callsign.Text = "qx9hhh"; ed.Ssid.Value = 2; await wait(500); ck("nombreSugerido", ed.PName.Text == "QX9HHH-2", ed.PName.Text);
                var model = ed.SaveNow(out msg); ck("perfilNuevoCreado", model && ed.SavedId == "qx9hhh-2" && store.ListIds().Contains("qx9hhh-2"), msg + " " + ed.SavedId);
                await shot("22-perfil-nuevo");
                { var mal = new List<string>(); ed = ConfigEditor; ShowConfig(Cfg.Station); ed.LocMode.SelectedIndex = 1; ed.TestExpand(true, true); await wait(300); mal.Add(ed.OrderProblems()); ed.LocMode.SelectedIndex = 2; await wait(300); mal.Add(ed.OrderProblems());
                  ShowConfig(Cfg.AprsIs); ed.IsEnabled.Checked = true; await wait(300); mal.Add(ed.OrderProblems()); await shot("23-aprs-is-recien-activado"); ShowConfig(Cfg.Tx); ed.RfOn.Checked = true; ed.BeaconOn.Checked = true; await wait(300); mal.Add(ed.OrderProblems()); await shot("24-balizas-recien-activadas");
                  ck("ordenDeFilasAlMostrarCampos", mal.All(x => x == ""), string.Join(" / ", mal.Where(x => x != ""))); ed.Reload(); }
                LoadProfiles(sample.Id); ShowConfig(Cfg.Station); await wait(400);
                ck("perfilOriginalIntacto", ProfileSerializer.Serialize(store.Load(sample.Id).Profile) == ProfileSerializer.Serialize(expected), "");
                // ---- digipeater: interruptor rapido, editor, persistencia y capturas (motor detenido: no transmite)
                {
                    ShowTool(Pg.Tx); await wait(400); Func<Profile> disco = () => store.Load(sample.Id).Profile; Func<Profile, string> t = x => ProfileSerializer.Serialize(x);
                    ck("digiNaceApagado", !disco().Tx.Digipeater.Enabled && _txc.BDigi.Text == "Apagado" && _txc.BDigi.Enabled, _txc.BDigi.Text);
                    _txc.BDigi.PerformClick(); await wait(300);
                    ck("digiRapidoSoloCambiaEso", t(disco()) == t(ConfigWith(expected, x => x.Tx.Digipeater.Enabled = true)) && _txc.BDigi.Text == "Encendido", "");
                    await shot("25-panel-transmision-digipeater");
                    _txc.BDigi.PerformClick(); await wait(300); ck("digiRapidoApagaYRestaura", t(disco()) == t(expected), "");
                    ShowConfig(Cfg.Tx); await wait(400); ed = ConfigEditor; ck("digiEditorDesactivado", ed.DigiMode.SelectedIndex == 0 && !ed.Dirty, "");
                    ed.DigiMode.SelectedIndex = 1; await wait(500); ed.TestScroll(10000); await shot("26-digipeater-fill-in");
                    ck("digiGuardaFillIn", ed.SaveNow(out msg) && disco().Tx.Digipeater.Enabled && disco().Tx.Digipeater.Mode == DigipeaterMode.FillIn, msg);
                    ed = ConfigEditor; ed.DigiMode.SelectedIndex = 2; ed.DigiWide2.SelectedIndex = 0; ed.DigiWide1.Checked = true; ed.DigiExcluded.Text = "qx1hh-2, QX3II"; ed.TestExpand(false, true); ed.TestDigiAdvanced(true); await wait(500); ed.TestScroll(10000); await shot("27-digipeater-regional-avanzado");
                    ck("digiOrdenDeFilas", ed.OrderProblems() == "", ed.OrderProblems());
                    ck("digiGuardaRegional", ed.SaveNow(out msg), msg); var dg = disco().Tx.Digipeater;
                    ck("digiPersistido", dg.Mode == DigipeaterMode.Regional && dg.Aliases.SequenceEqual(new[] { "WIDE1-1", "WIDE2-2" }) && dg.EffectiveExcluded().SequenceEqual(new[] { "QX1HH-2", "QX3II" }) && dg.MaxPerHour == null && dg.ExpirySeconds == null, string.Join(",", dg.Aliases));
                    DisposeEditor(); ShowConfig(Cfg.Tx); await wait(400); ed = ConfigEditor; ck("digiReabreIgualYSinCambios", ed.DigiMode.SelectedIndex == 2 && ed.DigiExcluded.Text == "QX1HH-2, QX3II" && !ed.Dirty, ed.DigiExcluded.Text);
                    ed.DigiExcluded.Text = "no!"; await wait(500); ck("digiExcluidoInvalidoNoGuarda", !ed.SaveNow(out msg) && disco().Tx.Digipeater.EffectiveExcluded().Count == 2, msg); ed.Reload();
                    store.Save(ProfileSerializer.Deserialize(t(expected)).Profile); DisposeEditor(); LoadProfiles(sample.Id);
                }
                ck("passcodeIntacto", new DpapiSecretStore(paths).Read(ProfileEditorForm.DefaultSecretRef).Status == SecretStatus.Ok && !current().Contains("31337"), "");
                ck("motorNuncaIniciado", !_rt.Running, "");
            }
            catch (Exception ex) { ck("excepcion", false, ex.ToString()); }
            var sb = new StringBuilder(); foreach (var c in checks) sb.AppendLine((c.Ok ? "OK    " : "FALLA ") + c.Name + (c.Ok || c.Detail.Length == 0 ? "" : "  -> " + c.Detail));
            sb.AppendLine(checks.Count(c => c.Ok) + "/" + checks.Count + " correctas");
            try { File.WriteAllText(Path.Combine(dir, "ajustes.txt"), sb.ToString(), new UTF8Encoding(false)); } catch (Exception) { }
            SelfTestExit = checks.All(c => c.Ok) ? 0 : 9; BeginInvoke(new Action(() => { _exiting = true; Close(); }));
        }
    }
}
