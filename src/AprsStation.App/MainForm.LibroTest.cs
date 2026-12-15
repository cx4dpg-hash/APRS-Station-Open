// Autoprueba del Libro de guardia (<c>--selftest &lt;dir&gt; --selftest-libro --libro-fase 1|2 --home &lt;dir&gt;\home --db &lt;dir&gt;\data\station.db</c>), la lanza tools\probar-libro.ps1. Perfil y datos AISLADOS; QRZ SIMULADO en 127.0.0.1
// (QrzSim.cs): nunca se habla con QRZ real, no se inicia el motor, no se usa audio y no se toca la estacion. Todo se hace por la interfaz: clic derecho sobre el mensaje → «Registrar QSO», la ficha, la API Key,
// «Guardar y subir a QRZ», un corte de conexion durante la subida y, en la fase 2 (otro proceso = «reabrir la app»), el QSO que quedo incierto sigue guardado y se resuelve con FETCH sin reenviarlo.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Logbook;
using AprsStation.Core.Messaging;
using AprsStation.Core.Model;
using AprsStation.Core.Storage;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        private async Task<bool> WaitUi(Func<bool> cond, int ms = 20000)
        {
            int t0 = Environment.TickCount; while (Environment.TickCount - t0 < ms) { if (cond()) return true; await Task.Delay(30); }
            return cond();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "PrintWindow")] private static extern bool PrintWindowDlg(IntPtr hwnd, IntPtr hdc, uint flags);
        private void ShotForm(Form f, string name) { try { Application.DoEvents(); using (var bmp = new Bitmap(f.Width, f.Height)) { using (var gg = Graphics.FromImage(bmp)) { IntPtr dc = gg.GetHdc(); try { if (!PrintWindowDlg(f.Handle, dc, 2)) f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height)); } finally { gg.ReleaseHdc(dc); } } bmp.Save(Path.Combine(_args.SelfTestDir, name), System.Drawing.Imaging.ImageFormat.Png); } } catch (Exception) { } }

        private static bool Contains(string hay, string needle) { return hay != null && hay.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0; }

        private static MessageRecord Msg(string id, string dir, string peer, string text, string no, string transport, long at, string state) { return new MessageRecord(id, dir, peer, text, no, transport, at, at, state, 0, dir == "IN" ? "ACK enviado" : "", "QX1AZA-7"); }

        private async void RunLibroCheck()
        {
            _selfTestDone = true; int fase = _args.LibroFase; string tag = "fase" + fase + "-escala" + ((int)Math.Round(T.Sc * 100)).ToString(CultureInfo.InvariantCulture);
            SimQrzServer sim = null; Form host = null;
            try
            {
                Directory.CreateDirectory(_args.SelfTestDir); var paths = Paths(); string db = DbPath(); SelfTestNoConfirm = true; string dir = _args.SelfTestDir; string bookFile = Path.Combine(dir, "qrz-simulado.txt");
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                Ck("perfilYDatosAislados", paths.Root.StartsWith(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase) && Path.GetFullPath(db).StartsWith(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase) && !paths.Root.StartsWith(Path.Combine(local, "AprsStation"), StringComparison.OrdinalIgnoreCase), paths.Root + " | " + db);
                Ck("escalaEmulada", true, "T.Sc=" + T.Sc.ToString(CultureInfo.InvariantCulture));
                sim = new SimQrzServer { BookCall = "QX1AZA" }; if (fase == 2) sim.LoadBook(bookFile);
                Environment.SetEnvironmentVariable(QrzEndpoint.TestUrlEnvVar, sim.Url);                       // QRZ simulado: solo direcciones de este equipo se aceptan
                long m1At = new DateTimeOffset(2026, 11, 18, 23, 50, 0, TimeSpan.FromHours(-3)).ToUnixTimeMilliseconds();          // 18/11 23:50 en Uruguay (UTC-3) = 19/11 02:50 UTC
                const string M1 = "h-001", M2 = "h-002", M4 = "h-004", M5 = "h-005";
                if (fase == 1)
                {
                    using (var s = StationStore.Open(db))
                    {
                        var b = new StoreBatch();
                        b.Messages[M1] = Msg(M1, "IN", "QX9GGG-5", "Hola, QSL 2350z https://qrz.example/cx9zzz/qsl", "001", "RF", m1At, null);
                        b.Messages[M2] = Msg(M2, "OUT", "QX9GGG-5", "73 y gracias", "002", "IS", m1At + 120_000, "Acked");
                        b.Messages[M4] = Msg(M4, "IN", "QX7III-2", "Prueba de corte de conexion", "003", "RF", m1At + 3600_000, null);
                        b.Messages["h-004o"] = Msg("h-004o", "OUT", "QX7III-2", "Recibido, gracias", "005", "RF", m1At + 3600_000 + 60_000, "Acked");
                        b.Messages[M5] = Msg(M5, "IN", "QX5UUU-1", "Prueba de frecuencia, solo por Internet", "004", "IS", m1At + 7200_000, null);
                        b.Messages["h-005o"] = Msg("h-005o", "OUT", "QX5UUU-1", "Entendido", "006", "IS", m1At + 7200_000 + 60_000, "Acked");
                        s.Apply(b);
                    }
                    var ps = new ProfileStore(paths); var op = SampleProfiles.FictitiousRxOnly(); op.Id = "propio-prueba"; op.Name = "Propio de prueba"; op.Station.Callsign = "QX1AZA"; op.Station.Ssid = 7; op.Radio.FrequencyMhz = 144.390; var sv = ps.Save(op); Ck("perfilPropioGuardado", sv.Saved, string.Join("; ", sv.Issues.Select(i => i.Severity + " " + i.Message)));
                }
                var defaultAsk = QrzConfirmForm.Ask; var asks = new List<IReadOnlyList<Qso>>(); bool confirmAll = true;
                QrzConfirmForm.Ask = qs => { asks.Add(qs.ToList()); if (!confirmAll) return null; var c = new QrzConfirmForm.Choice(); foreach (var q in qs.Where(x => x.QrzBlockReason.Length == 0 && !x.OnQrz)) c.Items.Add((q, q.FreqIsDefaultOnly, q.NeedsInternetAck)); return c; };
                LoadProfiles("propio-prueba"); LoadHistory(); SetPage(Pg.Messages); Application.DoEvents();
                if (fase == 1)
                {
                    var now = DateTimeOffset.UtcNow;
                    _msgs.Apply(new MessageView(Guid.NewGuid(), MessageDirection.In, "CX6LIVE-1", "Mensaje en vivo por RF", "004", MessageTransport.Rf, now, now, null, 0, null, null, 0, AckReplyState.Sent, "ACK enviado", new List<MessageEvent>()));
                    var now2 = now.AddSeconds(2); _msgs.Apply(new MessageView(Guid.NewGuid(), MessageDirection.Out, "CX6LIVE-1", "Recibido, 73", "007", MessageTransport.Rf, now2, now2, MessageState.Acked, 1, null, null, 0, AckReplyState.NotNeeded, "", new List<MessageEvent>()));
                }
                _msgs.Tick(true); Application.DoEvents();
                var svc = Logbook(); Ck("libroAbierto", svc != null && File.Exists(LogbookStore.PathFor(db)) && Path.GetDirectoryName(LogbookStore.PathFor(db)) == Path.GetDirectoryName(db), LogbookStore.PathFor(db));
                if (svc == null) throw new InvalidOperationException("sin libro");
                FormHost = f => { host = f; f.StartPosition = FormStartPosition.CenterScreen; f.Show(this); Application.DoEvents(); return true; };
                Ck("navegacionConLibroDeGuardiaTrasMensajes", _tabs.Tabs.Count == 4 && _tabs.Tabs[2].Text == "Comunicaciones" && _cbMsg.Text.StartsWith("Mensajes") && _cbLib.Text == "Libro de guardia", "pestañas y subpestañas de Comunicaciones");
                Ck("menuClicDerechoConRegistrarQso", _msgs.MenuHasRegister);
                string liveId = _msgs.Rows.FirstOrDefault(r => r.Live)?.Id;
                Ck("mensajesHistoricosYEnVivoEnLaBandeja", _msgs.Rows.Any(r => r.Id == M1 && !r.Live) && _msgs.Rows.Any(r => r.Id == M2) && (fase == 2 || liveId != null), "filas=" + _msgs.RowCount);

                if (fase == 1)
                {
                    // ---- A. mensaje HISTORICO del 18/11 23:50 (Uruguay): clic derecho → Registrar QSO
                    Ck("menuTextoRegistrar", _msgs.MenuTextFor(M1) == "Registrar QSO", _msgs.MenuTextFor(M1));
                    bool opened = _msgs.RightClickRegister(M1); await WaitUi(() => host != null && !host.IsDisposed); var f1 = LastQsoForm; Application.DoEvents();
                    Ck("fichaAbiertaDesdeMensajeHistorico", opened && f1 != null && f1.Visible && f1.Current.Id == 0);
                    Ck("fichaIndicativosConSsidYBase", f1.TbOwnFull.Text == "QX1AZA-7" && f1.TbOwnBase.Text == "QX1AZA" && f1.TbPeerFull.Text == "QX9GGG-5" && f1.TbPeerBase.Text == "QX9GGG", f1.TbOwnFull.Text + "/" + f1.TbOwnBase.Text + "/" + f1.TbPeerFull.Text + "/" + f1.TbPeerBase.Text);
                    Ck("QSO_18_11_23_50_Uruguay_es_19_11_02_50_UTC", f1.TbDate.Text == "2026-11-19" && f1.TbTime.Text == "02:50:00", f1.TbDate.Text + " " + f1.TbTime.Text);
                    Ck("fichaMuestraHoraLocalYUtc", Contains(f1.LocalText, DateTimeOffset.FromUnixTimeMilliseconds(m1At).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)) && Contains(f1.LocalText, "02:50:00Z"), f1.LocalText);
                    Ck("fichaModoPktMedioRfBandaFrecuencia", f1.TbMode.Text == "PKT" && f1.TbMedia.Text == "RF + APRS-IS" && (string)f1.ChBand.SelectedItem == "2m" && f1.TbFreqObs.Text == "144.390" && f1.TbFreqDecl.Text == "" && f1.TbFreq.Text == "144.390", f1.TbMode.Text + "/" + f1.TbMedia.Text + "/" + f1.ChBand.SelectedItem + "/" + f1.TbFreqObs.Text + "/" + f1.TbFreqDecl.Text);
                    Ck("fichaEnlaceQslYHoraDeclaradaParaRevisar", f1.TbQsl.Text == "https://qrz.example/cx9zzz/qsl" && Contains(f1.ReviewText, "La QSL declara") && Contains(f1.ReviewText, "2350z") && Contains(f1.ReviewText, "02:50:00Z"), f1.ReviewText);
                    Ck("fichaProponeElIntercambioCompleto_yClasifica", f1.RowCount == 2 && f1.Current.Messages.Any(m => m.MessageId == M2) && Contains(f1.ClassText, "Mixto") && Contains(f1.ClassText, "RX RF / TX APRS-IS") && Contains(f1.MediaDetailText, "Recepción de mensajes: RF") && Contains(f1.MediaDetailText, "Transmisión de respuestas: APRS-IS"), "filas=" + f1.RowCount + " " + f1.ClassText + " | " + f1.MediaDetailText);
                    Ck("ficha_laEvidenciaAjustaElTextoYNoLoRecorta", f1.GMsgs.Rows.Count > 0 && f1.GMsgs.Rows[0].Cells[7].InheritedStyle.WrapMode == DataGridViewTriState.True && f1.GMsgs.AutoSizeRowsMode == DataGridViewAutoSizeRowsMode.AllCells && f1.GMsgs.Height >= T.S(200), "wrap=" + (f1.GMsgs.Rows.Count > 0 ? f1.GMsgs.Rows[0].Cells[7].InheritedStyle.WrapMode.ToString() : "sin filas") + " auto=" + f1.GMsgs.AutoSizeRowsMode);
                    Ck("ficha_distingueIntentoEntregaYConfirmacion", Contains(f1.MediaDetailText, "intentos") && Contains(f1.MediaDetailText, "entregados al transporte local") && Contains(f1.MediaDetailText, "confirmados por ACK/REJ"), f1.MediaDetailText);
                    Ck("fichaFrecuenciaConfiguradaNoEsMedida", Contains(f1.ProvenanceText, "configurada en el perfil") && Contains(f1.ProvenanceText, "no medida") && !Contains(f1.ProvenanceText, "observada"), f1.ProvenanceText);
                    ShotForm(f1, "qso-ficha-nueva-" + tag + ".png");
                    f1.SetIncluded(M2, true); Application.DoEvents();
                    f1.BtnSave.PerformClick(); await WaitUi(() => f1.Current.Id > 0);
                    var q1 = svc.Store.Get(1);
                    Ck("guardarCreaUnQsoLocalConLosDosMensajes", q1 != null && q1.State == QsoState.Local && q1.Messages.Count == 2 && svc.Store.Count() == 1 && q1.StatusText == "Guardado", q1 == null ? "null" : q1.StatusText + " msgs=" + q1.Messages.Count);
                    Ck("qsoGuardadoEs19_11_02_50Z", q1.StartUtc == new DateTime(2026, 11, 19, 2, 50, 0, DateTimeKind.Utc), q1.StartUtc.ToString("o"));
                    Ck("medioPorMensajeConservado", q1.Messages.First(m => m.MessageId == M1).Medium == "RF" && q1.Messages.First(m => m.MessageId == M2).Medium == "IS" && q1.MediaText == "RF + APRS-IS" && q1.Messages.First(m => m.MessageId == M1).Peer == "QX9GGG-5", q1.MediaText);
                    Ck("sinSubirNadaAlGuardar", sim.Requests.Count == 0);
                    ShotForm(f1, "qso-ficha-guardado-" + tag + ".png"); f1.Close(); host = null; Application.DoEvents();

                    // ---- B. repetir la accion: se abre el existente, no se crea otro (mensaje ya asociado, por M1 o por M2)
                    Ck("menuAhoraDiceAbrirQso", Contains(_msgs.MenuTextFor(M1), "Abrir QSO #1") && Contains(_msgs.MenuTextFor(M2), "Abrir QSO #1"), _msgs.MenuTextFor(M1));
                    // ---- B0. desde la CONVERSACION (Comunicaciones): «Abrir QSO #1» abre el existente; registrar nunca es automatico
                    SetPage(Pg.Messages); _comms.SetVisibleState(true); _comms.Refresh2(true); _comms.Select("QX9GGG-5", true); _comms.SelectMessage(M1); Application.DoEvents(); string qbtn = _comms.ContextButtons; host = null; _comms.ClickRegisterQso(); await WaitUi(() => host != null && !host.IsDisposed); var fc = LastQsoForm;
                    Ck("conversacionAbreElQsoExistenteSinCrearOtro", fc != null && fc.Current.Id == 1 && qbtn.Contains("Abrir QSO #1") && svc.Store.Count() == 1 && sim.Requests.Count == 0, qbtn + " / " + svc.Store.Count());
                    fc.Close(); host = null; Application.DoEvents();
                    _msgs.RightClickRegister(M1); await WaitUi(() => host != null && !host.IsDisposed); var f1b = LastQsoForm;
                    Ck("repetirAbreElQsoExistente", f1b.Current.Id == 1 && Contains(f1b.NoticeText, "ya estaba registrado") && svc.Store.Count() == 1, f1b.NoticeText);
                    f1b.Close(); host = null; _msgs.RightClickRegister(M2); await WaitUi(() => host != null && !host.IsDisposed); var f1c = LastQsoForm;
                    Ck("repetirDesdeElOtroMensajeTambienAbreElMismo", f1c.Current.Id == 1 && svc.Store.Count() == 1); f1c.Close(); host = null; Application.DoEvents();

                    // ---- C. Libro de guardia (pagina) y configuracion de la API Key (almacen DPAPI)
                    SetPage(Pg.Logbook); Application.DoEvents(); LayoutPanels();
                    Ck("paginaLibroDeGuardia", _lb.Panel.Visible && _lb.Rows.Count == 1 && _lb.Rows[0].Id == 1 && CurrentSpace == 2 && _page == Pg.Logbook, "filas=" + _lb.Rows.Count);
                    ShotTo("libro-pagina-" + tag + ".png");
                    ConfigureQrz(); await WaitUi(() => host != null && !host.IsDisposed); var cf = LastQrzForm;
                    Ck("configurarQrzSinClaveAun", Contains(cf.StateText, "Aún no hay API Key") && !cf.BCheck.Enabled, cf.StateText);
                    cf.TbKey.Text = "clave-mala"; cf.BSave.PerformClick(); Ck("claveConFormatoInvalidoSeRechaza", Contains(cf.ResultText, "formato") && !new DpapiSecretStore(paths).Exists(QrzConfigForm.SecretName), cf.ResultText);
                    cf.TbKey.Text = SimQrzServer.ValidKey; cf.BSave.PerformClick(); await WaitUi(() => new DpapiSecretStore(paths).Exists(QrzConfigForm.SecretName));
                    Ck("claveGuardadaEnDpapi", new DpapiSecretStore(paths).Get(QrzConfigForm.SecretName) == SimQrzServer.ValidKey && cf.TbKey.Text == "" && Contains(cf.StateText, "guardada"), cf.StateText);
                    cf.BCheck.PerformClick(); await WaitUi(() => Contains(cf.ResultText, "Libro de QRZ") || Contains(cf.ResultText, "No se pudo"));
                    Ck("statusVerificaElLibroDeDestino", Contains(cf.ResultText, "Libro de prueba") && Contains(cf.ResultText, "QX1AZA") && Contains(cf.ResultText, "Coincide") && sim.Count("STATUS") >= 1, cf.ResultText);
                    ShotForm(cf, "qrz-configuracion-" + tag + ".png"); cf.Close(); host = null; Application.DoEvents();

                    // ---- D. «Guardar y subir a QRZ» desde la ficha del libro
                    _lb.Select(1); Application.DoEvents(); Ck("libroSeleccionaQso1", _lb.Selected != null && _lb.Selected.Id == 1);
                    _lb.BOpen.PerformClickCompat(); await WaitUi(() => host != null && !host.IsDisposed); var fu = LastQsoForm;
                    Ck("fichaDeUnPendienteEsEditable", fu.Current.Editable && !fu.TbComment.ReadOnly && fu.BtnSaveUp.Enabled && fu.BtnSave.Visible);
                    fu.TbComment.Text = "QSO de prueba"; Ck("conCambiosSinGuardarNoSePuedeSubir", fu.Dirty && !fu.BtnSaveUp.Enabled && Contains(fu.UpNote, "sin guardar"), fu.UpNote);
                    fu.BtnSave.PerformClick(); Ck("guardarNoPublicaNiPideConfirmacion", sim.Count("INSERT") == 0 && asks.Count == 0 && fu.BtnSaveUp.Enabled && !fu.Dirty);
                    confirmAll = false; fu.BtnSaveUp.PerformClick(); await WaitUi(() => !fu.Busy);
                    Ck("cancelarLaConfirmacionNoSubeNada", asks.Count == 1 && sim.Count("INSERT") == 0 && fu.Current.State == QsoState.Local && Contains(fu.NoticeText, "cancelada") && asks[0].Count == 1 && asks[0][0].Id == 1, fu.NoticeText);
                    confirmAll = true; fu.BtnSaveUp.PerformClick();
                    bool up = await WaitUi(() => fu.Current.State == QsoState.Uploaded);
                    Ck("subidoAQrzConIdDevuelto", up && fu.Current.QrzLogId == "130877825" && Contains(fu.StatusText, "Subido a QRZ") && Contains(fu.StatusText, "130877825"), fu.StatusText);
                    var qb = sim.Book.FirstOrDefault(b => b["call"] == "QX9GGG");
                    Ck("qrzRecibioElQsoDel19_11_a_las_02_50Z", qb != null && qb["qso_date"] == "20261119" && qb["time_on"] == "025000" && qb["mode"] == "PKT" && qb["station_callsign"] == "QX1AZA" && qb["band"] == "2m" && qb["comment"] == "QSO de prueba", qb == null ? "sin registro" : qb["qso_date"] + " " + qb["time_on"]);
                    Ck("insertSinReplaceYStatusAntes", sim.Count("INSERT") == 1 && !sim.AnyReplace && sim.Requests.Select(r => r.Action).ToList().IndexOf("STATUS") < sim.Requests.Select(r => r.Action).ToList().IndexOf("INSERT") && !sim.AnyKeyInUrl && sim.Requests.All(r => r.KeyOk && r.UserAgent.StartsWith("AprsStation/")));
                    Ck("qsoSubidoYaNoSeEditaNiSeReenvia", !fu.BtnSaveUp.Enabled && !fu.BtnSave.Visible && fu.TbComment.ReadOnly);
                    fu.BtnSaveUp.PerformClick(); Application.DoEvents(); Ck("repetirSubidaNoDuplica", sim.Count("INSERT") == 1 && sim.BookCount == 1 && svc.Store.Count() == 1);
                    ShotForm(fu, "qso-ficha-subido-" + tag + ".png"); fu.Close(); host = null; Application.DoEvents();
                    _msgs.RightClickRegister(M1); await WaitUi(() => host != null && !host.IsDisposed); LastQsoForm.Close(); host = null;
                    Ck("repetirRegistroTrasSubirConservaUnSoloQso", svc.Store.Count() == 1 && sim.BookCount == 1 && sim.Count("INSERT") == 1);

                    // ---- E. confirmacion (la otra estacion registro el mismo QSO)
                    sim.Confirm("130877825"); _lb.BConfirm.PerformClickCompat(); await WaitUi(() => svc.Store.Get(1).State == QsoState.Confirmed && _lb.Rows.Any(r => r.Id == 1 && r.State == QsoState.Confirmed));
                    Ck("listadoFrecuenciaTresDecimales", _lb.CellOf(1, 4) == "144.390", _lb.CellOf(1, 4));
                    Ck("confirmadoEnQrz", svc.Store.Get(1).State == QsoState.Confirmed && _lb.Rows.Any(r => r.Id == 1 && r.StatusText.StartsWith("Confirmado en QRZ")), svc.Store.Get(1).StatusText);

                    // ---- F. CORTE de la conexion durante la subida (QRZ lo guardo, la respuesta no llego)
                    SetPage(Pg.Messages); Application.DoEvents(); _msgs.RightClickRegister(M4); await WaitUi(() => host != null && !host.IsDisposed); var f2 = LastQsoForm;
                    Ck("fichaDeOtroCorresponsal", f2.TbPeerFull.Text == "QX7III-2" && f2.TbPeerBase.Text == "QX7III" && f2.TbDate.Text == "2026-11-19" && f2.TbTime.Text == "03:50:00", f2.TbDate.Text + " " + f2.TbTime.Text);
                    f2.BtnSave.PerformClick(); sim.NextInsert = SimQrzServer.Fault.DropAfterStore; f2.BtnSaveUp.PerformClick();
                    bool unc = await WaitUi(() => f2.Current.State == QsoState.Uncertain && !f2.Busy);
                    var q2 = svc.Store.Get(2);
                    Ck("corteDuranteLaSubida_RegistroLocalIntacto", unc && q2 != null && q2.State == QsoState.Uncertain && q2.Messages.Count == 2 && q2.Messages.Any(m => m.Text.StartsWith("Prueba de corte")) && q2.PeerFull == "QX7III-2", f2.StatusText);
                    Ck("cortePresentadoComoSubidaIncierta", Contains(f2.StatusText, "desconocido") && Contains(f2.NoticeText, "conexion") && f2.BtnVerify.Visible && f2.BtnSaveUp.Text.StartsWith("Reintentar") && !f2.Current.Editable, f2.StatusText + " | " + f2.NoticeText);
                    ShotForm(f2, "qso-ficha-corte-" + tag + ".png"); f2.Close(); host = null; Application.DoEvents();
                    SetPage(Pg.Logbook); Application.DoEvents();
                    Ck("libroMuestraElIncierto", _lb.Rows.Count == 2 && _lb.Rows.Any(r => r.Id == 2 && r.State == QsoState.Uncertain));

                    // ---- G. corte ANTES de que QRZ lo guardara: «Verificar en QRZ» → no estaba → reenviar
                    SetPage(Pg.Messages); Application.DoEvents(); _msgs.Tick(true); string live = _msgs.Rows.First(r => r.Live).Id; _msgs.RightClickRegister(live); await WaitUi(() => host != null && !host.IsDisposed); var f3 = LastQsoForm;
                    Ck("mensajeEnVivoTambienSeRegistra", f3.Current.Id == 0 && f3.TbPeerFull.Text == "CX6LIVE-1" && f3.TbMedia.Text == "RF" && (string)f3.ChBand.SelectedItem == "2m", f3.TbPeerFull.Text);
                    f3.BtnSave.PerformClick(); sim.NextInsert = SimQrzServer.Fault.DropBeforeStore; f3.BtnSaveUp.PerformClick(); await WaitUi(() => f3.Current.State == QsoState.Uncertain && !f3.Busy);
                    int books = sim.BookCount; f3.BtnVerify.PerformClick(); await WaitUi(() => f3.Current.State == QsoState.Local && !f3.Busy);
                    Ck("verificarEnQrz_noEstaba_vuelveAGuardado", f3.Current.State == QsoState.Local && sim.BookCount == books && Contains(f3.NoticeText, "no esta en QRZ"), f3.StatusText + " | " + f3.NoticeText);
                    f3.BtnSaveUp.PerformClick(); await WaitUi(() => f3.Current.State == QsoState.Uploaded && !f3.Busy);
                    Ck("reenvioTrasVerificarSubeUnaVez", f3.Current.State == QsoState.Uploaded && sim.BookCount == books + 1 && Contains(f3.StatusText, "Subido a QRZ"), f3.StatusText);
                    f3.Close(); host = null; Application.DoEvents();

                    // ---- G2. busqueda y orden del Libro
                    SetPage(Pg.Logbook); Application.DoEvents(); _lb.SearchText = "qx7iii"; var rs1 = _lb.Rows.Select(r => r.Id).ToList(); _lb.SearchText = "no-existe-zz"; var rs0 = _lb.Rows.Count; _lb.SearchText = "2m"; var rsb = _lb.Rows.Count; _lb.SearchText = "";
                    Ck("libro_busquedaPorIndicativoBandaYSinResultados", rs1.SequenceEqual(new long[] { 2 }) && rs0 == 0 && rsb == 3 && _lb.Rows.Count == 3, string.Join(",", rs1) + "/" + rs0 + "/" + rsb);
                    _lb.SortBy(0); var o1 = _lb.Rows.Select(r => r.Id).ToList(); _lb.SortBy(0); var o2 = _lb.Rows.Select(r => r.Id).ToList(); _lb.SortBy(2); var o3 = _lb.Rows.Select(r => r.PeerBase).ToList(); _lb.SortBy(2);
                    Ck("libro_ordenAscendenteDescendentePorColumna", o1.SequenceEqual(new long[] { 1, 2, 3 }) && o2.SequenceEqual(new long[] { 3, 2, 1 }) && o3.SequenceEqual(o3.OrderBy(x => x, StringComparer.Ordinal).ToList()), string.Join(",", o1) + " " + string.Join(",", o2) + " " + string.Join(",", o3));
                    Ck("libro_columnaIntercambioClasificaSinDependerDelColor", _lb.CellOf(1, 5) == "Mixto RF/APRS-IS" && _lb.CellOf(2, 5) == "RF" && _lb.CellOf(1, 6).Contains("QRZ") , _lb.CellOf(1, 5) + " / " + _lb.CellOf(2, 5) + " / " + _lb.CellOf(1, 6));
                    _lb.Select(1); Application.DoEvents(); Ck("libro_detalleMuestraClasificacionYMediosPorSeparado", Contains(_lb.DetailText, "Mixto RF/APRS-IS") && Contains(_lb.DetailText, "Recepción de mensajes") && Contains(_lb.DetailText, "Transmisión de respuestas") && Contains(_lb.DetailText, "configurada en el perfil") && Contains(_lb.DetailText, "Indicativo APRS"), _lb.DetailText.Replace("\r\n", " | ")); await Task.Delay(900); ShotTo("libro-detalle-" + tag + ".png");
                    // ---- G3. dialogo de confirmacion de subida (en memoria: nada se guarda ni se envia; se abre sin modal para capturarlo)
                    {
                        QsoMessage Mq(string id, string dir, string med, long at, string peer) => new QsoMessage(id, dir, peer, "QX1AZA-7", "x", "1", med, at, dir == "OUT" ? "Acked" : "");
                        var cqa = LogbookService.Draft(new[] { Mq("a1", "IN", "RF", m1At, "QX9HHH-1"), Mq("a2", "OUT", "RF", m1At + 1000, "QX9HHH-1") }, "QX1AZA-7", 144.390); cqa.Id = 101;
                        var cqb = LogbookService.Draft(new[] { Mq("b1", "IN", "RF", m1At + 60000, "QX9III-1"), Mq("b2", "OUT", "RF", m1At + 61000, "QX9III-1") }, "QX1AZA-7", null); cqb.Id = 102;
                        var cqc = LogbookService.Draft(new[] { Mq("c1", "IN", "IS", m1At + 120000, "QX9JJJ-1"), Mq("c2", "OUT", "IS", m1At + 121000, "QX9JJJ-1") }, "QX1AZA-7", null); cqc.Id = 103;
                        var cf3 = new QrzConfirmForm(new[] { cqa, cqb, cqc }); cf3.StartPosition = FormStartPosition.CenterScreen; cf3.Show(this); Application.DoEvents();
                        Ck("confirmacion_laAccionPredeterminadaEsCancelar", cf3.AcceptButton == cf3.BtnCancel && cf3.CancelButton == cf3.BtnCancel && cf3.ActiveControl == cf3.BtnCancel, "AcceptButton=" + (cf3.AcceptButton as Button)?.Text);
                        bool blockedRow = !(bool)cf3.G.Rows[2].Cells[0].Value && cf3.G.Rows[2].Cells[0].ReadOnly && Contains(Convert.ToString(cf3.G.Rows[2].Cells[9].Value), "NO se publica") && Contains(Convert.ToString(cf3.G.Rows[2].Cells[9].Value), "APRS-IS");
                        Ck("confirmacion_internetApareceNoPublicableConSuMotivo", blockedRow, Convert.ToString(cf3.G.Rows[2].Cells[9].Value));
                        Ck("confirmacion_frecuenciaPredeterminadaExigeCasillaExpresa", cf3.ChkFreq.Visible && !cf3.ChkFreq.Checked && !cf3.BtnUpload.Enabled, "casilla=" + cf3.ChkFreq.Visible + "/" + cf3.ChkFreq.Checked + " subir=" + cf3.BtnUpload.Enabled);
                        Ck("confirmacion_muestraLosDatosDelContacto", Contains(Convert.ToString(cf3.G.Rows[0].Cells[1].Value), "QX1AZA") && Contains(Convert.ToString(cf3.G.Rows[0].Cells[3].Value), "02:50:00Z") && Convert.ToString(cf3.G.Rows[0].Cells[4].Value) == "2m" && Contains(Convert.ToString(cf3.G.Rows[0].Cells[5].Value), "configurada en el perfil") && Contains(Convert.ToString(cf3.G.Rows[1].Cells[5].Value), "predeterminada") && Contains(Convert.ToString(cf3.G.Rows[0].Cells[7].Value), "RF") && Contains(cf3.Text, "3 contactos") && Contains(cf3.Text, "QRZ Logbook"), cf3.Text);
                        Ck("confirmacion_sinTextosRecortados", Enumerable.Range(0, cf3.G.Rows.Count).All(i => cf3.G.Rows[i].Height >= cf3.G.Rows[i].GetPreferredHeight(i, DataGridViewAutoSizeRowMode.AllCells, true) - 1) && cf3.G.Rows.Cast<DataGridViewRow>().Any(r => r.Height > cf3.G.RowTemplate.Height), string.Join(",", cf3.G.Rows.Cast<DataGridViewRow>().Select(r => r.Height)));
                        ShotForm(cf3, "qrz-confirmacion-varios-" + tag + ".png");
                        cf3.ChkFreq.Checked = true; Application.DoEvents(); bool habilita = cf3.BtnUpload.Enabled; cf3.BtnUpload.PerformClick(); Application.DoEvents();
                        Ck("confirmacion_marcadaLaCasillaSeSubenSoloLosPublicables", habilita && cf3.Result != null && cf3.Result.Items.Count == 2 && cf3.Result.Items.Select(i => i.Qso.Id).OrderBy(x => x).SequenceEqual(new long[] { 101, 102 }) && cf3.Result.Items.First(i => i.Qso.Id == 102).FreqOk && !cf3.Result.Items.First(i => i.Qso.Id == 101).FreqOk, "items=" + cf3.Result?.Items.Count);
                        var cqm = LogbookService.Draft(new[] { Mq("m1", "IN", "RF", m1At + 180000, "QX9TTT-1"), Mq("m2", "OUT", "IS", m1At + 181000, "QX9TTT-1") }, "QX1AZA-7", 144.390); cqm.Id = 104;
                        var cf4 = new QrzConfirmForm(new[] { cqa, cqm }); cf4.StartPosition = FormStartPosition.CenterScreen; cf4.Show(this); Application.DoEvents();
                        bool pide = cf4.ChkNet.Visible && !cf4.ChkNet.Checked && !cf4.BtnUpload.Enabled; ShotForm(cf4, "qrz-confirmacion-sin-par-" + tag + ".png");
                        bool entero = new Control[] { cf4.LblNet, cf4.ChkNet }.All(x => cf4.ClientRectangle.Contains(cf4.RectangleToClient(x.RectangleToScreen(x.ClientRectangle)))) && cf4.ChkNet.Width >= TextRenderer.MeasureText(cf4.ChkNet.Text, cf4.ChkNet.Font).Width;
                        Ck("confirmacion_elAvisoSobreQrzSeVeEntero", entero, "aviso=" + cf4.LblNet.Bounds + " casilla=" + cf4.ChkNet.Bounds);
                        cf4.SetMarked(104, false); Application.DoEvents(); bool sinEl = !cf4.ChkNet.Visible && cf4.BtnUpload.Enabled; cf4.SetMarked(104, true); Application.DoEvents();
                        cf4.ChkNet.Checked = true; Application.DoEvents(); bool con = cf4.BtnUpload.Enabled; cf4.BtnUpload.PerformClick(); Application.DoEvents();
                        Ck("confirmacion_sinParPorRadioExigeReconocimientoAparte", pide && sinEl && con && cf4.Result != null && cf4.Result.Items.First(i => i.Qso.Id == 104).NetOk && !cf4.Result.Items.First(i => i.Qso.Id == 101).NetOk, "pide=" + pide + " sinEl=" + sinEl + " con=" + con);
                        var cf1 = new QrzConfirmForm(new[] { cqa }); cf1.StartPosition = FormStartPosition.CenterScreen; cf1.Show(this); Application.DoEvents(); ShotForm(cf1, "qrz-confirmacion-" + tag + ".png"); cf1.BtnCancel.PerformClick(); Application.DoEvents();
                        Ck("confirmacion_cancelarNoDevuelveNada", cf1.Result == null, "");
                        bool aislado = AprsStation.Core.Safety.Isolation.Active;
                        Ck("confirmacion_enAislamientoSinSustitutoNuncaSePublica", aislado && defaultAsk(new[] { cqa }) == null, "aislado=" + aislado);
                    }
                    // ---- H. exportacion ADIF
                    SetPage(Pg.Logbook); Application.DoEvents(); string adi = Path.Combine(dir, "libro-guardia.adi"); string sum = ExportTo(adi);
                    var recs = Adif.Parse(File.ReadAllText(adi)); var r1 = recs.FirstOrDefault(r => r["call"] == "QX9GGG");
                    Ck("exportaAdif3_1_8", File.Exists(adi) && Contains(File.ReadAllText(adi), "<ADIF_VER:5>3.1.8") && recs.Count == 3, sum);
                    Ck("adifConFechaHoraUtcModoPktYEvidencia", r1 != null && r1["qso_date"] == "20261119" && r1["time_on"] == "025000" && r1["mode"] == "PKT" && r1["app_aprsstation_peer_full"] == "QX9GGG-5" && r1["app_aprsstation_media"] == "RF + APRS-IS" && r1["freq"] == "144.390" && r1["app_qrzlog_logid"] == "130877825", r1 == null ? "" : string.Join(",", r1.Keys));
                    sim.SaveBook(bookFile);                                                       // el «QRZ» simulado conserva su estado para la fase 2 (aplicacion reabierta)
                }
                else
                {
                    // ---- fase 2: aplicacion REABIERTA. El QSO #2 quedo «subida incierta» en la fase 1.
                    Ck("QRZSimuladoConservaElEstado", sim.BookCount == 3 && sim.Count("INSERT") == 0, "registros=" + sim.BookCount);
                    var q2 = svc.Store.Get(2);
                    Ck("reabrirConservaElRegistroLocalDelCorte", q2 != null && q2.State == QsoState.Uncertain && q2.Messages.Count == 2 && svc.Store.Count() == 3 && File.Exists(LogbookStore.PathFor(db)), q2 == null ? "sin QSO" : q2.StatusText);
                    SetPage(Pg.Logbook); Application.DoEvents();
                    Ck("libroReabiertoListaLosTres", _lb.Rows.Count == 3 && _lb.Rows.First(r => r.Id == 2).StatusText.Contains("incierta") && _lb.Rows.First(r => r.Id == 1).State == QsoState.Confirmed && _lb.Rows.First(r => r.Id == 3).State == QsoState.Uploaded);
                    ShotTo("libro-reabierto-" + tag + ".png");
                    Ck("claveSigueEnDpapiTrasReabrir", new DpapiSecretStore(paths).Verify(QrzConfigForm.SecretName) == SecretStatus.Ok);
                    _msgs.RightClickRegister(M4); SetPage(Pg.Messages); await WaitUi(() => host != null && !host.IsDisposed); var fr = LastQsoForm;
                    Ck("registrarDeNuevoEnLaAppReabiertaAbreElExistente", fr.Current.Id == 2 && svc.Store.Count() == 3, "id=" + fr.Current.Id);
                    Ck("fichaIncierta_reintentar", fr.BtnSaveUp.Text.StartsWith("Reintentar") && fr.BtnVerify.Visible && fr.BtnSaveUp.Enabled);
                    fr.BtnSaveUp.PerformClick(); bool done = await WaitUi(() => fr.Current.State == QsoState.Uploaded && !fr.Busy);
                    Ck("reintentoVerificaConFetchYAdoptaElId_sinReenviar", done && fr.Current.QrzLogId == "130877826" && sim.Count("INSERT") == 0 && sim.Count("FETCH") >= 1 && sim.BookCount == 3, fr.StatusText + " insert=" + sim.Count("INSERT") + " fetch=" + sim.Count("FETCH"));
                    ShotForm(fr, "qso-ficha-adoptado-" + tag + ".png"); fr.Close(); host = null; Application.DoEvents();
                    Ck("sigueHabiendoTresQso", svc.Store.Count() == 3 && svc.Store.List().All(q => q.State == QsoState.Uploaded || q.State == QsoState.Confirmed));
                    // ---- I. intercambio solo por APRS-IS (Internet): se conserva en local, pero NO se publica en QRZ; ningun medio inventado
                    int ins0 = sim.Count("INSERT"), books0 = sim.BookCount, asks0 = asks.Count;
                    SetPage(Pg.Messages); Application.DoEvents(); _msgs.RightClickRegister(M5); await WaitUi(() => host != null && !host.IsDisposed); var fi = LastQsoForm;
                    Ck("fichaSoloAprsIs_internet_sinFrecuenciaConfigurada", fi.TbMedia.Text == "APRS-IS" && Contains(fi.ClassText, "Internet") && fi.TbFreqObs.Text == "" && fi.TbFreqDecl.Text == "" && Contains(fi.ProvenanceText, "predeterminada"), fi.ClassText + " | " + fi.ProvenanceText);
                    fi.BtnSave.PerformClick(); await WaitUi(() => fi.Current.Id > 0);
                    Ck("internetSeGuardaEnLocalSinPreguntarNiSubir", fi.Current.State == QsoState.Local && asks.Count == asks0 && sim.Count("INSERT") == ins0, "preguntas=" + (asks.Count - asks0));
                    Ck("internetNoSePublica_seDiceElMotivo", !fi.BtnSaveUp.Enabled && Contains(fi.UpNote, "APRS-IS") && Contains(fi.UpNote, "No se publica"), fi.UpNote);
                    fi.BtnSaveUp.PerformClick(); Application.DoEvents();
                    Ck("internetNoSubeAunForzandoElClic", asks.Count == asks0 && sim.Count("INSERT") == ins0 && sim.BookCount == books0);
                    var rej = await svc.UploadAsync(fi.Current.Id, svc.IssueConsent(fi.Current, true));
                    Ck("internetNoSubeAunConAutorizacionValida", !rej.Done && rej.State == QsoState.Local && Contains(rej.Message, "APRS-IS") && sim.Count("INSERT") == ins0, rej.Message);
                    var rej2 = await svc.UploadAsync(fi.Current.Id, null);
                    Ck("sinAutorizacionNoSeSube", Contains(rej2.Message, "confirmación explícita") && sim.Count("INSERT") == ins0, rej2.Message);
                    fi.Close(); host = null; Application.DoEvents();
                }

                // ---- la API Key nunca queda en archivos (salvo el cifrado) ni en el registro
                var leaks = new List<string>(); byte[] needle = Encoding.ASCII.GetBytes(SimQrzServer.ValidKey);
                foreach (var root in new[] { paths.Root, dir }.Distinct())
                    foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                    {
                        if (f.EndsWith(".dpapi", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
                        try { var bytes = File.ReadAllBytes(f); if (bytes.AsSpan().IndexOf(needle) >= 0 || Encoding.Unicode.GetString(bytes).Contains(SimQrzServer.ValidKey)) leaks.Add(f); } catch (IOException) { }
                    }
                string logFile = Path.Combine(paths.LogsDir, "libro.log");
                Ck("apiKeyFueraDeArchivosYRegistros", leaks.Count == 0 && File.Exists(logFile), leaks.Count == 0 ? "" : string.Join(" ; ", leaks));
                Ck("registroDeOperacionesSinClaveNiAdif", File.Exists(logFile) && Contains(File.ReadAllText(logFile), fase == 1 ? "INSERT qso #1" : "FETCH qso #2") && !Contains(File.ReadAllText(logFile), "<call:") && !Contains(File.ReadAllText(logFile), SimQrzServer.ValidKey), File.Exists(logFile) ? "" : "sin libro.log");
                Ck("motorNoIniciado", !_rt.Running);
            }
            catch (Exception ex) { SelfTestExit = 9; Ck("EXCEPCION", false, ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace); }
            try { FormHost = null; sim?.Dispose(); Environment.SetEnvironmentVariable(QrzEndpoint.TestUrlEnvVar, null); } catch (Exception) { }
            try
            {
                int failed = _rs.Count(r => !r.Ok); if (failed > 0 && SelfTestExit == 0) SelfTestExit = 1;
                var sb = new StringBuilder(); sb.AppendLine("{ \"fase\": " + fase + ", \"escala\": " + T.Sc.ToString(CultureInfo.InvariantCulture) + ", \"correctas\": " + _rs.Count(r => r.Ok) + ", \"total\": " + _rs.Count + ", \"checks\": [");
                for (int i = 0; i < _rs.Count; i++) sb.AppendLine("  { \"nombre\": \"" + _rs[i].Name.Replace("\"", "'") + "\", \"ok\": " + (_rs[i].Ok ? "true" : "false") + ", \"detalle\": \"" + (_rs[i].Detail ?? "").Replace("\\", "/").Replace("\"", "'").Replace("\r", " ").Replace("\n", " ") + "\" }" + (i < _rs.Count - 1 ? "," : ""));
                sb.AppendLine("] }"); File.WriteAllText(Path.Combine(_args.SelfTestDir, "libro-" + tag + ".json"), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception) { SelfTestExit = 9; }
            BeginInvoke(new Action(() => { _exiting = true; Close(); }));
        }
    }
}
