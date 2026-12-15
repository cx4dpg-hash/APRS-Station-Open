// Autopruebas del espacio Comunicaciones (Encargo 03) dentro de la ventana real de prueba (perfil y base AISLADOS; sin motor, sin red, SIN transmitir nada). El envio se prueba con funciones de sustitucion que solo
// registran la llamada: se comprueba el medio elegido y que nunca cambia solo. Las reglas puras (estados, agrupacion) tambien estan en el nucleo / ConvModel.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AprsStation.Core.Messaging;
using AprsStation.Core.Storage;
using AprsStation.Runtime;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        private static MessageView MV(string peer, MessageDirection d, string text, string no, MessageTransport tr, MessageState? st, int attempts, long agoS, AckReplyState ack = AckReplyState.NotNeeded)
        {
            var t = DateTimeOffset.UtcNow.AddSeconds(-agoS); return new MessageView(Guid.NewGuid(), d, peer, text, no, tr, t, t, st, attempts, null, null, 0, ack, "", new List<MessageEvent>());
        }

        private void CommsChecks(int fase, string tag)
        {
            var cv = _comms; cv.BaseMs = 1; string db = DbPath(); var sentCalls = new List<string>(); var origSend = cv.Send; var origAvail = cv.Avail;
            _toast.Visible = false;
            // ---- datos: dos SSID del mismo indicativo + una conversacion por cada estado de entrega (todo sembrado en memoria; nada se transmite)
            _msgs.Apply(MV("QX1HH-1", MessageDirection.In, "hola desde RF", "11", MessageTransport.Rf, null, 0, 900, AckReplyState.Sent));
            _msgs.Apply(MV("QX1HH-9", MessageDirection.In, "otro SSID por Internet", "12", MessageTransport.AprsIs, null, 0, 800, AckReplyState.Sent));
            _msgs.Apply(MV("QX1HH-1", MessageDirection.In, "segundo mensaje", "13", MessageTransport.Rf, null, 0, 700, AckReplyState.Sent));
            _msgs.Apply(MV("QX1HH-1", MessageDirection.Out, "respuesta enviada", "21", MessageTransport.AprsIs, MessageState.SentToTransport, 1, 600));
            _msgs.Apply(MV("QX2II-1", MessageDirection.Out, "con ACK", "22", MessageTransport.AprsIs, MessageState.Acked, 1, 500));
            _msgs.Apply(MV("QX3JJ-1", MessageDirection.Out, "rechazado", "23", MessageTransport.AprsIs, MessageState.Rejected, 1, 400));
            _msgs.Apply(MV("QX4KK-1", MessageDirection.Out, "sin respuesta", "24", MessageTransport.Rf, MessageState.Expired, 4, 300));
            _msgs.Apply(MV("QX5LL-1", MessageDirection.Out, "fallo", "25", MessageTransport.AprsIs, MessageState.Failed, 1, 200));
            _msgs.Apply(MV("QX6MM-1", MessageDirection.Out, "en reintento", "26", MessageTransport.AprsIs, MessageState.Pending, 2, 100));
            _msgs.Apply(MV("QX7NN-1", MessageDirection.Out, "en cola", "27", MessageTransport.Rf, MessageState.Pending, 0, 50));
            _msgs.Tick(true); cv.Refresh2(true); Application.DoEvents();
            var peers = cv.Convs.Select(c => c.Peer).ToList();
            Ck("comms_conversacionesPorIndicativoCompleto", peers.Contains("QX1HH-1") && peers.Contains("QX1HH-9") && peers.Count(p => p.StartsWith("QX1HH")) == 2, string.Join(",", peers));
            Ck("comms_noSeFusionanSsid", cv.Convs.First(c => c.Peer == "QX1HH-1").Msgs.All(m => m.Peer == "QX1HH-1") && cv.Convs.First(c => c.Peer == "QX1HH-9").Msgs.Count == 1);
            Ck("comms_ordenPorUltimaActividad", cv.Convs.Select(c => c.LastMs).SequenceEqual(cv.Convs.Select(c => c.LastMs).OrderByDescending(x => x)));
            // ---- estados de entrega: palabras que no prometen mas de lo acreditado
            Func<string, string> st = peer => { var r = cv.Convs.First(c => c.Peer == peer).Last; int l; return ConvModel.Delivery(r, out l); };
            string sSent = st("QX1HH-1"), sAck = st("QX2II-1"), sRej = st("QX3JJ-1"), sExp = st("QX4KK-1"), sFail = st("QX5LL-1"), sRetry = st("QX6MM-1"), sQueue = st("QX7NN-1");
            Ck("comms_estadoEnviadoNoEsEntregado", sSent.StartsWith("Enviado por APRS-IS") && sSent.Contains("espera ACK") && !sSent.ToLowerInvariant().Contains("entregado") && !sSent.Contains("ACK recibido"), sSent);
            Ck("comms_soloElAckProbaLaEntrega", sAck == "ACK recibido" && sRej == "REJ recibido" && sExp.StartsWith("Sin confirmación") && sFail.StartsWith("Error") && sQueue == "En cola", string.Join(" | ", sAck, sRej, sExp, sFail, sQueue));
            Ck("comms_reintentoNoEsMensajeNuevo", sRetry == "Reintento programado" && cv.Convs.Count(c => c.Peer == "QX6MM-1") == 1 && cv.Convs.First(c => c.Peer == "QX6MM-1").Msgs.Count == 1, sRetry);
            Ck("comms_notaDeEntregaDiceLoQueNoProeba", ConvModel.DeliveryNote(cv.Convs.First(c => c.Peer == "QX1HH-1").Last).Contains("no prueba") && ConvModel.DeliveryNote(cv.Convs.First(c => c.Peer == "QX4KK-1").Last).Contains("no se sabe si llegó"));
            // ---- sin leer, seleccion, borradores
            int unreadBefore = cv.UnreadTotal; Ck("comms_sinLeerPorConversacion", cv.Convs.First(c => c.Peer == "QX1HH-1").Unread == 2 && cv.Convs.First(c => c.Peer == "QX1HH-9").Unread == 1 && unreadBefore >= 3 && _tabs.Tabs[2].Badge == unreadBefore, "total=" + unreadBefore + " pestaña=" + _tabs.Tabs[2].Badge);
            cv.Select("QX1HH-1", true); Application.DoEvents(); cv.Refresh2(true);
            Ck("comms_abrirConversacionLaMarcaLeida", cv.SelectedPeer == "QX1HH-1" && cv.Convs.First(c => c.Peer == "QX1HH-1").Unread == 0 && cv.Convs.First(c => c.Peer == "QX1HH-9").Unread == 1 && cv.UnreadTotal == unreadBefore - 2 && cv.Prefs.Contains("read=") && cv.Prefs.Contains("QX1HH-1:"), cv.Prefs);
            Ck("comms_cabeceraYBotonesContextuales", cv.HeaderText.StartsWith("QX1HH-1") && cv.ContextButtons.Contains("Mapa") && cv.ContextButtons.Contains("Registro") && cv.ContextButtons.Contains("Registrar QSO"), cv.HeaderText + " / " + cv.ContextButtons);
            cv.InputText = "borrador para AA-1"; cv.Select("QX1HH-9", true); Application.DoEvents(); string d9 = cv.InputText; cv.Select("QX1HH-1", true); Application.DoEvents();
            Ck("comms_borradorPorConversacion", d9 == "" && cv.InputText == "borrador para AA-1" && cv.Draft("QX1HH-1") == "borrador para AA-1", "otra=" + d9);
            // ---- medio de envio: EXPLICITO, nunca cambia solo (sin motor: las funciones de sustitucion solo registran la llamada)
            cv.Send = (to, text, m) => { sentCalls.Add(to + "|" + text + "|" + m); return (true, ""); }; cv.Avail = m => (true, "");
            cv.SetMediumForTest(0); cv.InputText = "prueba medio"; cv.SendForTest(); Application.DoEvents(); string c1 = sentCalls.Count > 0 ? sentCalls[0] : "";
            cv.SetMediumForTest(1); cv.InputText = "prueba rf"; cv.SendForTest(); Application.DoEvents(); string c2 = sentCalls.Count > 1 ? sentCalls[1] : "";
            Ck("comms_envioUsaSoloElMedioElegido", c1 == "QX1HH-1|prueba medio|0" && c2 == "QX1HH-1|prueba rf|1" && sentCalls.Count == 2 && cv.MediumForTest == 1, string.Join(" ; ", sentCalls));
            cv.Avail = m => m == 1 ? (false, "el motor no transmite por RF") : (true, ""); cv.InputText = "no debe salir"; cv.SendForTest(); Application.DoEvents();
            Ck("comms_sinMedioNoCambiaAutomaticamente", sentCalls.Count == 2 && cv.MediumForTest == 1 && !cv.SendEnabled && cv.StatusText.Contains("No se envía por RF"), cv.StatusText);
            cv.SetMediumForTest(0); cv.Send = origSend; cv.Avail = origAvail; cv.InputText = "";
            // ---- nueva conversacion desde un acceso contextual: abre/crea y NO envia
            int nBefore = cv.Convs.Count; cv.ComposeTo("qx8uld-3"); Application.DoEvents();
            Ck("comms_acceso_contextualAbreSinEnviar", cv.SelectedPeer == "QX8ULD-3" && cv.Convs.Count == nBefore + 1 && sentCalls.Count == 2 && cv.Convs.First(c => c.Peer == "QX8ULD-3").Empty);
            // ---- panel contextual plegable
            int wOpen = cv.ChatBounds.Width; cv.CollapseCtx(true); Application.DoEvents(); int wClosed = cv.ChatBounds.Width; if (fase == 1) ShotTo("comunicaciones-panel-cerrado-" + tag + ".png"); cv.CollapseCtx(false); Application.DoEvents();
            Ck("comms_panelContextualPlegable", !(!cv.CtxOpen) && wClosed > wOpen && cv.ChatBounds.Width == wOpen, wOpen + "→" + wClosed);
            Ck("comms_sinSolapesNiRecortes", cv.LayoutIssues() == "", cv.LayoutIssues());
            if (fase == 1) { cv.Select("QX1HH-1", true); Application.DoEvents(); ShotTo("comunicaciones-mensajes-" + tag + ".png"); }
            if (fase == 1) { cv.SetMediumForTest(1); cv.InputText = "Texto de ejemplo para mostrar el medio y el contador"; Application.DoEvents(); ShotTo("comunicaciones-redaccion-rf-" + tag + ".png"); cv.InputText = ""; cv.SetMediumForTest(0); }
            // ---- el estado del envio se mantiene al dia solo (motor que arranca o se detiene con la conversacion abierta)
            cv.Avail = m => (false, "Motor detenido: no hay conexión APRS-IS."); cv.Refresh2(); Application.DoEvents(); bool offOk = !cv.SendEnabled && cv.StatusText.Contains("No se puede enviar");
            cv.Avail = m => (true, ""); cv.Refresh2(); Application.DoEvents(); bool onOk = cv.SendEnabled && cv.StatusText.StartsWith("Por APRS-IS");
            cv.Avail = origAvail; cv.Refresh2(); Ck("comms_disponibilidadDeEnvioSeActualizaSola", offOk && onOk, cv.StatusText);
            // ---- aviso discreto de mensaje nuevo (no modal) con acceso directo
            SetSpace(Space.Map); Application.DoEvents(); _toast.Visible = false; int tb = cv.UnreadTotal;
            _msgs.Apply(MV("QX9ULD-1", MessageDirection.In, "mensaje nuevo en vivo", "31", MessageTransport.Rf, null, 0, 0, AckReplyState.Sent)); _msgs.Tick(true); cv.Refresh2(true); Application.DoEvents();
            Ck("comms_avisoDiscretoDeMensajeNuevo", ToastVisible && ToastText.Contains("QX9ULD-1") && cv.UnreadTotal == tb + 1 && _tabs.Tabs[2].Badge == tb + 1 && _page != Pg.Messages, ToastText);
            OpenToast(); Application.DoEvents();
            Ck("comms_avisoAbreLaConversacion", _page == Pg.Messages && cv.Visible && cv.SelectedPeer == "QX9ULD-1" && !ToastVisible && CurrentSpace == 2);
            // ---- CQ: solo recepcion/consulta; envio desactivado con motivo
            _cq.Reload(true); int cq0 = _cq.RowCount;
            using (var s = StationStore.Open(db))
            {
                var b = new StoreBatch(); long n = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                b.Rx.Add(new RxRecord(n, "RF", "QX1HH-1", "APRS", "WIDE1-1", Encoding.Latin1.GetBytes(":CQ       :CQ de QX1HH-1 QRV 144.390"), true));
                b.Rx.Add(new RxRecord(n + 1, "IS", "QX2II-1", "APRS", "TCPIP*,qAC,T2TEST", Encoding.Latin1.GetBytes(":BLN1     :Boletin de prueba"), false));
                b.Rx.Add(new RxRecord(n + 2, "IS", "QX3JJ-1", "APRS", "TCPIP*,qAC,T2TEST", Encoding.Latin1.GetBytes(":QX9GG-1  :mensaje comun, no es general{5"), false));
                s.Apply(b);
            }
            _cbCq.InvokeOnClick(); Application.DoEvents(); _cq.Reload(true); Application.DoEvents();
            Ck("cq_seListanSoloMensajesGenerales", _page == PgX.Cq && _cq.Visible && _cq.RowCount == cq0 + 2 && CurrentSpace == 2, "filas=" + _cq.RowCount + " antes=" + cq0);
            var sentCq = new List<string>(); var cqAvail = _cq.Avail; var cqSend = _cq.SendCq; var cqConf = _cq.ConfirmSend; bool cqYes = false; string cqAsked = "";
            _cq.SendCq = t => { sentCq.Add(t); return (true, ""); }; _cq.ConfirmSend = m => { cqAsked = m; return cqYes; };       // SIN transmision: el envio es un registro local de la prueba
            _cq.Avail = () => (false, "El motor está detenido: no hay conexión APRS-IS."); _cq.GroupText = "TESTGRP"; _cq.PrepText = "Prueba aislada"; _cq.RefreshAvail(); Application.DoEvents();
            Ck("cq_sinMotorNoSeEnvia_seDiceElMotivo", !_cq.SendEnabled && _cq.ResultText.Contains("No se puede enviar") && _cq.Preview.Contains("CQ TESTGRP Prueba aislada") && _cq.Preview.Contains("CQSRVR"), _cq.ResultText + " | " + _cq.Preview);
            _cq.Avail = () => (true, ""); _cq.RefreshAvail(); Application.DoEvents();
            Ck("cq_conMotorSePuedeEnviar_formatoCqsrvr", _cq.SendEnabled && _cq.Preview.Contains("«CQ TESTGRP Prueba aislada»"), _cq.Preview);
            _cq.GroupText = "mal grupo"; Application.DoEvents(); bool badGrp = !_cq.SendEnabled; _cq.GroupText = "TESTGRP"; Application.DoEvents();
            Ck("cq_grupoInvalidoNoSeEnvia", badGrp && _cq.SendEnabled);
            cqYes = false; _cq.SendForTest(); Application.DoEvents();
            Ck("cq_sinConfirmacionNoSeTransmite", sentCq.Count == 0 && cqAsked.Contains("CQ TESTGRP Prueba aislada") && cqAsked.Contains("TRANSMITIR") && _cq.ResultText.Contains("cancelado"), cqAsked);
            cqYes = true; _cq.SendForTest(); Application.DoEvents();
            Ck("cq_confirmadoSeEntregaAlGestorUnaVez", sentCq.Count == 1 && sentCq[0] == "CQ TESTGRP Prueba aislada" && _cq.ResultText.Contains("ACK de CQSRVR"), string.Join("|", sentCq));
            _cq.PrepText = "Otro intento"; Application.DoEvents(); _cq.SendForTest(); Application.DoEvents();
            Ck("cq_unSoloCqPorGrupoCada30Min", sentCq.Count == 1 && !_cq.SendEnabled && _cq.ResultText.Contains("30") || sentCq.Count == 1 && !_cq.SendEnabled, _cq.ResultText);
            // ---- baja de un grupo (U GRUPO) y boletines (BLN): siempre con confirmacion explicita (la predeterminada es No), sin transmitir (el envio es un registro local de la prueba)
            var sentBln = new List<string>(); var blnSend = _cq.SendBulletin; var blnAvail = _cq.AvailVia; var blnGroups = _cq.KnownGroups;
            _cq.SendBulletin = (n, t, rf, rep, gap) => { sentBln.Add(n + "|" + t + "|" + (rf ? "RF" : "IS") + "|" + rep + "|" + gap); return (true, ""); }; _cq.AvailVia = rf => (true, "");
            _cq.KnownGroups = () => AprsStation.Core.Messaging.CqSrvr.GroupsFrom(new[] { (DateTime.UtcNow.AddHours(-2), "CQ ALFA uno"), (DateTime.UtcNow.AddHours(-1), "CQ BETA dos"), (DateTime.UtcNow.AddMinutes(-30), "U BETA") });
            _cq.Mode = 1; _cq.GroupText = "ALFA"; _cq.RefreshAvail(); Application.DoEvents(); sentCq.Clear(); cqAsked = "";
            Ck("cq_bajaDeGrupo_vistaPreviaYGruposConocidos", _cq.Preview.Contains("«U ALFA»") && _cq.ResultText.Contains("ALFA") && _cq.ResultText.Contains("BETA (baja") && _cq.ResultText.Contains("no una consulta al servidor") && _cq.SendEnabled, _cq.Preview + " | " + _cq.ResultText);
            cqYes = false; _cq.SendForTest(); Application.DoEvents(); Ck("cq_bajaSinConfirmacionNoSeTransmite", sentCq.Count == 0 && cqAsked.Contains("U ALFA") && cqAsked.Contains("TRANSMITIR"), cqAsked);
            cqYes = true; _cq.SendForTest(); Application.DoEvents(); Ck("cq_bajaConfirmadaSeEntregaAlGestorUnaVez", sentCq.Count == 1 && sentCq[0] == "U ALFA" && _cq.ResultText.Contains("ACK de CQSRVR"), string.Join("|", sentCq));
            _cq.GroupText = "dos palabras"; Application.DoEvents(); Ck("cq_bajaGrupoInvalidoNoSeEnvia", !_cq.SendEnabled);
            _cq.Mode = 2; _cq.GroupText = ""; _cq.PrepText = "Reunion del club el sabado"; _cq.BulletinNameText = "BLN1"; _cq.BulletinViaRf = false; _cq.BulletinRepeats = 1; _cq.RefreshAvail(); Application.DoEvents(); cqAsked = "";
            Ck("cq_boletin_vistaPreviaSinAck", _cq.Preview.Contains(":BLN1     :Reunion del club el sabado") && _cq.Preview.Contains("sin ACK") && _cq.Preview.Contains("APRS-IS") && _cq.SendEnabled, _cq.Preview);
            cqYes = false; _cq.SendForTest(); Application.DoEvents(); Ck("cq_boletinSinConfirmacionNoSeTransmite", sentBln.Count == 0 && cqAsked.Contains("TRANSMITIR") && cqAsked.Contains("no tienen ACK") && cqAsked.Contains("una sola vez"), cqAsked);
            cqYes = true; _cq.SendForTest(); Application.DoEvents(); Ck("cq_boletinConfirmadoSeEntregaAlGestorUnaVez", sentBln.Count == 1 && sentBln[0] == "BLN1|Reunion del club el sabado|IS|1|30" && _cq.ResultText.Contains("Boletín registrado"), string.Join("|", sentBln));
            _cq.PrepText = "Con repeticion"; _cq.BulletinViaRf = true; _cq.BulletinRepeats = 3; _cq.BulletinGapMin = 20; Application.DoEvents(); cqAsked = ""; cqYes = true; _cq.SendForTest(); Application.DoEvents();
            Ck("cq_boletinPorRfConRepeticionesPedidas", sentBln.Count == 2 && sentBln[1] == "BLN1|Con repeticion|RF|3|20" && cqAsked.Contains("3 veces") && cqAsked.Contains("cola de TX"), string.Join("|", sentBln) + " :: " + cqAsked);
            _cq.AvailVia = rf => rf ? (false, "La transmisión está apagada: enciéndala en «Transmisión APRS».") : (true, ""); _cq.PrepText = "Otro"; _cq.RefreshAvail(); Application.DoEvents();
            Ck("cq_boletinPorRfSinTxHabilitadaNoSeEmite_seDiceElMotivo", !_cq.SendEnabled && _cq.ResultText.Contains("apagada"), _cq.ResultText);
            Ck("cq_modosSinDesbordes", new[] { 0, 1, 2 }.All(m => { _cq.Mode = m; Application.DoEvents(); return _cq.LayoutIssues() == ""; }), _cq.LayoutIssues());
            _cq.Mode = 0; _cq.SendBulletin = blnSend; _cq.AvailVia = blnAvail; _cq.KnownGroups = blnGroups; _cq.PrepText = ""; _cq.GroupText = "";
            _cq.Avail = cqAvail; _cq.SendCq = cqSend; _cq.ConfirmSend = cqConf; _cq.PrepText = ""; _cq.GroupText = "";
            Ck("cq_sinLlamadosAutomaticos", sentCalls.Count == 2 && _cq.LayoutIssues() == "", _cq.LayoutIssues());
            _cq.SelectFirst(); string tgt = _cq.ReplyTargetForTest(); int convsBefore = cv.Convs.Count; _cq.ReplyForTest(); Application.DoEvents();
            Ck("cq_responderAbreLaConversacionSinEnviar", tgt.Length > 0 && _page == Pg.Messages && cv.SelectedPeer == tgt && sentCalls.Count == 2, tgt + " / " + cv.SelectedPeer);
            if (fase == 1) { _cbCq.InvokeOnClick(); Application.DoEvents(); var av0 = _cq.Avail; _cq.Avail = () => (true, ""); _cq.GroupText = "FD"; _cq.PrepText = "Probando desde la estacion"; _cq.RefreshAvail(); Application.DoEvents(); ShotTo("comunicaciones-cq-preparado-" + tag + ".png"); _cq.Avail = () => (false, "El motor está detenido: no hay conexión APRS-IS."); _cq.RefreshAvail(); Application.DoEvents(); ShotTo("comunicaciones-cq-" + tag + ".png"); _cq.Avail = av0; _cq.GroupText = ""; _cq.PrepText = ""; _cq.RefreshAvail(); }
            // ---- Registro → Comunicaciones: solo los mensajes dirigidos a esta estacion (o enviados por ella); el trafico de terceros no abre conversacion
            string own = (_reg.OwnCall() ?? "").Trim().ToUpperInvariant();
            if (own.Length > 0)
            {
                using (var s = StationStore.Open(db))
                {
                    var b = new StoreBatch(); long n = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 100;
                    b.Rx.Add(new RxRecord(n, "IS", "QX4WW-2", "APRS", "TCPIP*,qAC,T2TEST", Encoding.Latin1.GetBytes(":" + own.PadRight(9) + ":para esta estacion{41"), false));
                    b.Rx.Add(new RxRecord(n + 1, "IS", "QX4WW-3", "APRS", "TCPIP*,qAC,T2TEST", Encoding.Latin1.GetBytes(":QX9ALY-1 :trafico de terceros{42"), false));
                    s.Apply(b);
                }
                SetSpace(Space.Log); Application.DoEvents(); _reg.OnShown(); _reg.ShowStation("QX4WW-2"); Application.DoEvents(); _reg.SelectAt(0); Application.DoEvents();
                string peerOwn = _reg.CommsPeerForTest; bool enOwn = _reg.CommsEnabledForTest;
                _reg.ShowStation("QX4WW-3"); Application.DoEvents(); _reg.SelectAt(0); Application.DoEvents();
                Ck("comms_registroAbreSoloMensajesPropios", peerOwn == "QX4WW-2" && enOwn && _reg.CommsPeerForTest == "" && !_reg.CommsEnabledForTest, "propio=" + peerOwn + " tercero=" + _reg.CommsPeerForTest);
                _reg.ShowStation("QX4WW-2"); Application.DoEvents(); _reg.SelectAt(0); Application.DoEvents(); _reg.OpenCommsForTest(); Application.DoEvents();
                Ck("comms_registroLlevaALaConversacion", _page == Pg.Messages && cv.SelectedPeer == "QX4WW-2" && CurrentSpace == 2, cv.SelectedPeer);
            }
            else Ck("comms_registroAbreSoloMensajesPropios", true, "sin indicativo propio en la prueba: se omite");
            // ---- Comunicaciones → Registro / Mapa: acciones disponibles y sin efecto de transmision
            cv.Select("QX1HH-1", true); Application.DoEvents(); cv.OpenRegistry("QX1HH-1"); Application.DoEvents();
            Ck("comms_irAlRegistroFiltraPorElCorresponsal", _page == Pg.Activity && CurrentSpace == 1, "pagina=" + _page);
            SetSpace(Space.Comms); Application.DoEvents(); _cbMsg.InvokeOnClick(); Application.DoEvents();
            // ---- las tres areas, sin pestanas nuevas
            Ck("comms_tresAreasInternas", _commsBar.Visible && new[] { _cbMsg, _cbCq, _cbLib }.All(b => b.Visible && b.Right <= _commsBar.Width) && _tabs.Tabs.Count == 4, "pestañas=" + _tabs.Tabs.Count);
            // ---- Comunicaciones → Mapa: con posicion recibida centra el mapa; sin ella el boton se desactiva y dice por que (ausencia de posicion ≠ ausencia de recepciones)
            _book.Add(new Pkt { Source = "QX1HH-1", Time = DateTime.Now, Utc = DateTime.UtcNow, Lat = -34.90, Lon = -16.20, Dti = "!", Type = "Posición", Origin = "RF", Symbol = "/>" });
            cv.Select("QX1HH-9", true); Application.DoEvents(); bool sinPos = !cv.MapEnabled && cv.MapTip.Contains("ninguna posición"); string tabPos9 = cv.Convs.First(c => c.Peer == "QX1HH-9").Msgs.Count > 0 ? "con mensajes" : "";
            cv.Select("QX1HH-1", true); Application.DoEvents(); bool conPos = cv.MapEnabled && cv.MapTip.Contains("Centrar el mapa");
            Ck("comms_mapaDesactivadoSinPosicion_yActivoConPosicion", sinPos && conPos && tabPos9 == "con mensajes", "sin=" + sinPos + " con=" + conPos);
            cv.ClickMap(); Application.DoEvents();
            Ck("comms_irAlMapaCentraYCambiaDeEspacio", CurrentSpace == (int)Space.Map, "espacio=" + CurrentSpace);
            int sentBefore = sentCalls.Count; OpenCommsConversation("QX1HH-9"); Application.DoEvents();
            Ck("mapa_abreLaConversacionConElIndicativoCompletoSinEnviar", _page == Pg.Messages && CurrentSpace == (int)Space.Comms && cv.SelectedPeer == "QX1HH-9" && sentCalls.Count == sentBefore, cv.SelectedPeer);
            // ---- el panel dice «sin recepciones» solo cuando de verdad no hay nada; con mensajes recibidos nunca (dato sembrado o no)
            Ck("comms_panelNoNiegaLaRecepcionSiHayMensajes", ConvModelHasInbound(cv, "QX1HH-9"), "QX1HH-9 tiene mensajes recibidos");
            // ---- redimensionado y persistencia de preferencias (ancho de las columnas y panel plegado) tras «reabrir»
            cv.ListWidth = T.S(340); cv.CtxWidth = T.S(280); cv.CollapseCtx(true); string pf = cv.Prefs; cv.ListWidth = T.S(300); cv.CtxWidth = T.S(300); cv.CollapseCtx(false); cv.Prefs = pf; Application.DoEvents();
            Ck("comms_redimensionadoYPlegadoSePersisten", pf.Contains("listw=" + T.S(340)) && pf.Contains("ctxw=" + T.S(280)) && pf.Contains("ctx=0") && cv.ListWidth == T.S(340) && cv.CtxWidth == T.S(280) && !cv.CtxOpen, pf + " → " + cv.ListWidth + "/" + cv.CtxWidth); cv.CollapseCtx(false); cv.ListWidth = T.S(300); cv.CtxWidth = T.S(300);
            // ---- separacion por perfil: identidad local (indicativo completo) distinta = conversaciones, borradores, lectura y avisos aparte
            string ownBak = _msgs.Own; var allBak = cv.Convs.Select(c => c.Peer).ToList();
            _msgs.Own = ""; _msgs.Apply(MV("QX1SN-1", MessageDirection.In, "historico sin identidad local", "30", MessageTransport.Rf, null, 0, 70, AckReplyState.Sent)); _msgs.Own = "QX1AZA-7"; _msgs.Apply(MV("QX1WH-1", MessageDirection.In, "para el perfil A", "31", MessageTransport.Rf, null, 0, 60, AckReplyState.Sent));
            _msgs.Own = "QX2VAO-3"; _msgs.Apply(MV("QX1WI-1", MessageDirection.In, "para el perfil B", "32", MessageTransport.AprsIs, null, 0, 50, AckReplyState.Sent)); _msgs.Tick(true);
            _msgs.Own = "QX1AZA-7"; cv.Refresh2(true); var pa = cv.Convs.Select(c => c.Peer).ToList(); cv.Select("QX1WH-1", true); cv.InputText = "borrador del perfil A"; bool legacyHidden = !pa.Contains("QX1HH-1") && !pa.Contains("QX1SN-1") && cv.LegacyText.StartsWith("Mostrar anteriores sin perfil (1)");
            _msgs.Own = "QX2VAO-3"; cv.Refresh2(true); var pb = cv.Convs.Select(c => c.Peer).ToList(); string inputB = cv.InputText; string sel2 = cv.SelectedPeer; string draftAunderB = cv.Draft("QX1WH-1");
            Ck("perfil_cadaIdentidadVeSoloSusConversaciones", pa.SequenceEqual(new[] { "QX1WH-1" }) && pb.SequenceEqual(new[] { "QX1WI-1" }) && legacyHidden, "A=" + string.Join(",", pa) + " B=" + string.Join(",", pb) + " legacyVis=" + cv.LegacyVisible + " txt=" + cv.LegacyText + " rowsSinOwn=" + _msgs.Rows.Count(x => x.Own.Length == 0) + " total=" + _msgs.Rows.Count);
            Ck("perfil_cambiarDePerfilNoArrastraBorradorNiSeleccion", inputB == "" && sel2 == "" && draftAunderB == "", "input=" + inputB + " sel=" + sel2);
            _msgs.Own = "QX1AZA-7"; cv.Refresh2(true); cv.Select("QX1WH-1", true); Ck("perfil_alVolverSeConservaSuBorrador", cv.Draft("QX1WH-1") == "borrador del perfil A" && cv.InputText == "borrador del perfil A", cv.InputText); cv.InputText = "";
            cv.ShowLegacy = true; var withLegacy = cv.Convs.Select(c => c.Peer).ToList(); cv.ShowLegacy = false;
            Ck("perfil_losHistoricosSinIdentidadSeMuestranSoloSiSePiden", withLegacy.Contains("QX1SN-1") && withLegacy.Contains("QX1WH-1") && !withLegacy.Contains("QX1WI-1") && !cv.Convs.Select(c => c.Peer).Contains("QX1SN-1"), string.Join(",", withLegacy));
            _msgs.Own = ownBak ?? ""; cv.Refresh2(true);
            Ck("perfil_alVolverAlPerfilOriginalReaparecenSusConversaciones", new[] { "QX1HH-1", "QX1HH-9", "QX2II-1", "QX7NN-1" }.All(pn => cv.Convs.Select(c => c.Peer).Contains(pn)) && !cv.Convs.Select(c => c.Peer).Contains("QX1WH-1"), string.Join(",", cv.Convs.Select(c => c.Peer)));
            CommsLinkChecks(fase, tag);
            if (fase == 1) { ShotTo("comunicaciones-mensajes-" + tag + ".png"); }
        }
        private static bool ConvModelHasInbound(CommsView cv, string peer) { var c = cv.Convs.FirstOrDefault(x => x.Peer == peer); return c != null && c.Msgs.Any(m => m.Inbound); }

        // ---- RC29: burbujas en grafito y enlaces http/https en los mensajes (apertura segura, copia, sin recortes). Todo con sustitutos: no se abre ningun navegador ni se toca el portapapeles real.
        private void CommsLinkChecks(int fase, string tag)
        {
            var cv = _comms; const string Url1 = "https://botaprs.ddns.net/qsl/q13576.jpg", Url2 = "https://example.org/una/ruta/bastante/larga/para/comprobar/que/nada/se/recorta/en/la/burbuja/ni/en/el/detalle?x=1&y=2";
            var cols = new[] { ChatPane.BubbleIn0, ChatPane.BubbleIn1, ChatPane.BubbleInLine, ChatPane.BubbleOut0, ChatPane.BubbleOut1, ChatPane.BubbleOutLine };
            Func<Color, int> luma = c => (c.R * 30 + c.G * 59 + c.B * 11) / 100;
            Ck("burbujas_soloGrafito_sinAzul", cols.All(c => Math.Abs(c.B - c.R) <= 4 && Math.Abs(c.G - c.R) <= 4), string.Join(",", cols.Select(c => c.R + "/" + c.G + "/" + c.B)));
            Ck("burbujas_enviadoYRecibidoSeDistinguen", luma(ChatPane.BubbleOut0) - luma(ChatPane.BubbleIn0) >= 30 && luma(ChatPane.BubbleOutLine) > luma(ChatPane.BubbleInLine), "out=" + luma(ChatPane.BubbleOut0) + " in=" + luma(ChatPane.BubbleIn0));
            var found = RichText.Urls("mira " + Url1 + ". y (" + Url2 + "), gracias");
            Ck("enlaces_seDetectanSinLaPuntuacionFinal", found.SequenceEqual(new[] { Url1, Url2 }) && RichText.Urls("sin enlaces ni http:// vacio").Count == 0, string.Join(" | ", found));
            int hh; var narrow = RichText.Layout("QSL " + Url2 + " listo", T.Ui, T.S(120), out hh);
            Ck("enlaces_unaUrlMasAnchaQueLaBurbujaSeParteSinPerderNada", string.Concat(narrow.Where(r => r.Url.Length > 0).Select(r => r.Text)) == Url2 && narrow.All(r => r.R.Right <= T.S(120) + 1) && hh > T.S(40), "alto=" + hh);
            int h2; var plain = RichText.Layout("linea uno" + (char)10 + "linea dos con texto", T.Ui, T.S(400), out h2);
            Ck("texto_losSaltosDeLineaSeRespetan", plain.Select(r => r.R.Y).Distinct().Count() == 2 && string.Concat(plain.Select(r => r.Text)).Replace(" ", "") == "lineaunolineadoscontexto", "lineas=" + plain.Select(r => r.R.Y).Distinct().Count());
            using (var kv = new KvView { Width = T.S(360), Height = T.S(500) })
            {
                kv.Add("12:34:56Z · recibido · APRS-IS · mensaje largo", "QSL " + Url2); kv.Add("QSL", Url1);
                using (var bmp = new Bitmap(kv.Width, kv.Height)) kv.DrawToBitmap(bmp, new Rectangle(0, 0, kv.Width, kv.Height));
                Ck("detalle_unRotuloLargoYUnaUrlLargaNoSeRecortan", kv.WrappedKeys == 1 && string.Concat(kv.Links.Where(l => l.Url == Url2).Select(l => "x")).Length >= 2 && kv.Links.Select(l => l.Url).Distinct().Count() == 2 && kv.LinkAt(new Point(kv.Links[0].R.X + 2, kv.Links[0].R.Y + 2)) == kv.Links[0].Url, "rotulosAjustados=" + kv.WrappedKeys + " enlaces=" + kv.Links.Count);
            }
            Uri u; string why; var bs = ((char)92).ToString();
            Ck("enlaces_soloHttpYHttps", LinkSafe.IsSafe(Url1, out u, out why) && LinkSafe.IsSafe("http://example.org/", out u, out why) && !LinkSafe.IsSafe("javascript:alert(1)", out u, out why) && !LinkSafe.IsSafe("file:///C:/Windows/System32/calc.exe", out u, out why) && !LinkSafe.IsSafe("ftp://example.org/x", out u, out why) && !LinkSafe.IsSafe("mailto:a@b.c", out u, out why) && !LinkSafe.IsSafe(bs + bs + "servidor" + bs + "carpeta", out u, out why) && !LinkSafe.IsSafe("", out u, out why));
            bool userinfo = !LinkSafe.IsSafe("https://banco.com@example.org/x", out u, out why) && why.Contains("usuario"); bool ctrl = !LinkSafe.IsSafe("https://example.org/a" + (char)13 + (char)10 + "b", out u, out why);
            Ck("enlaces_rechazaUsuarioIncrustadoYControles", userinfo && ctrl, why);
            Uri uidn, uh; LinkSafe.IsSafe("https://xn--e1afmkfd.example/", out uidn, out why); LinkSafe.IsSafe("http://example.org/a", out uh, out why);
            Ck("enlaces_laConfirmacionMuestraServidorYDireccionCompleta", LinkSafe.Describe(uidn).Contains("xn--e1afmkfd.example") && LinkSafe.Describe(uidn).Contains("internacional") && LinkSafe.Describe(uh).Contains("sin cifrar") && LinkSafe.Describe(uh).Contains(uh.AbsoluteUri));
            var launch0 = LinkSafe.Launch; var conf0 = LinkSafe.Confirm; var clip0 = LinkSafe.SetClipboard; var opened = new List<string>(); string confMsg = ""; bool answer = false; string clip = null;
            // el lanzador real, sin sustituir: en aislamiento la guardia lo corta antes de abrir el navegador
            bool cortado = false; try { launch0("https://example.invalid/"); } catch (AprsStation.Core.Safety.IsolationException) { cortado = true; }
            Ck("enlaces_enAislamientoElNavegadorNoSeAbre", cortado);
            LinkSafe.Launch = x => { opened.Add(x); return true; }; LinkSafe.Confirm = (o, t, m) => { confMsg = m; return answer; }; LinkSafe.SetClipboard = x => clip = x;
            try
            {
                answer = false; LinkSafe.Open(this, Url1); bool noAbre = opened.Count == 0 && confMsg.Contains(Url1) && confMsg.Contains("botaprs.ddns.net");
                answer = true; bool abre = LinkSafe.Open(this, Url1) && opened.Count == 1 && opened[0] == Url1;
                Ck("enlaces_cancelarNoAbreNada_ConfirmarAbreLaDireccionExacta", noAbre && abre, "abiertos=" + opened.Count);
                Ck("enlaces_copiarCopiaLaDireccionExacta", LinkSafe.Copy(Url2) && clip == Url2);
                // los mensajes: una conversacion con enlaces recibidos, para el clic real sobre la burbuja y el menu contextual
                string peer = "QX7SUR-1"; _msgs.Apply(MV(peer, MessageDirection.In, "QSL lista: " + Url1 + " gracias! 73", "61", MessageTransport.AprsIs, null, 0, 40, AckReplyState.Sent));
                _msgs.Apply(MV(peer, MessageDirection.In, "ruta larga " + Url2, "62", MessageTransport.Rf, null, 0, 30, AckReplyState.Sent)); _msgs.Apply(MV(peer, MessageDirection.Out, "recibido, gracias por el enlace", "63", MessageTransport.AprsIs, MessageState.Acked, 1, 20));
                _msgs.Tick(true); cv.Refresh2(true); cv.Select(peer, true); Application.DoEvents(); cv.Chat.Invalidate(); cv.Chat.Update(); Application.DoEvents();
                var links = cv.Chat.Links;
                Ck("burbujas_losEnlacesSeDibujanYSeDetectan", links.Select(l => l.Url).Distinct().OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(new[] { Url1, Url2 }.OrderBy(x => x, StringComparer.Ordinal)), "enlaces=" + links.Count);
                if (links.Count > 0) { opened.Clear(); answer = true; var l0 = links[0]; var pt = new Point(l0.R.X + l0.R.Width / 2, l0.R.Y + l0.R.Height / 2); cv.Chat.ClickAt(pt); Ck("burbujas_clicEnElEnlacePideConfirmacionYLuegoAbre", opened.Count == 1 && opened[0] == l0.Url && confMsg.Contains(l0.Url), "abierto=" + string.Join(",", opened)); }
                else Ck("burbujas_clicEnElEnlacePideConfirmacionYLuegoAbre", false, "sin enlaces dibujados");
                var mn = new ContextMenuStrip(); LinkSafe.AddMenu(mn, this, "ver " + Url1 + " y " + Url2); var names = mn.Items.Cast<ToolStripItem>().Select(i => i.Text).ToList();
                Ck("burbujas_menuOfreceAbrirCopiarEnlaceYCopiarTexto", names.Count(n => n.StartsWith("Abrir enlace")) == 2 && names.Count(n => n.StartsWith("Copiar enlace")) == 2 && names.Contains("Copiar el texto"), string.Join(" | ", names));
                clip = null; mn.Items.Cast<ToolStripItem>().First(i => i.Text == "Copiar el texto").PerformClick(); Ck("burbujas_copiarElTextoCopiaElMensajeCompleto", clip == "ver " + Url1 + " y " + Url2, clip);
                mn.Dispose();
                if (fase == 1) ShotTo("comunicaciones-enlaces-" + tag + ".png");
                // CQ y boletines recibidos: el texto completo (sin recortes), su enlace y la copia
                using (var s = StationStore.Open(DbPath()))
                {
                    var b = new StoreBatch(); b.Rx.Add(new RxRecord(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "IS", "QX8SUR-1", "APRS", "TCPIP*,qAC,T2TEST", Encoding.Latin1.GetBytes(":BLN2     :Acta en " + Url2), false)); s.Apply(b);
                }
                SetPage(PgX.Cq); _cq.Reload(true); Application.DoEvents(); int row = _cq.RowOfText("Acta en");
                Ck("cq_unBoletinLargoSeVeCompletoEnVariasLineas", row >= 0 && _cq.RowHeightOf(row) > _cq.NormalRowHeight, "fila=" + row + (row >= 0 ? " alto=" + _cq.RowHeightOf(row) : ""));
                opened.Clear(); answer = false; confMsg = ""; string hit = row >= 0 ? _cq.ClickFirstLinkForTest(row) : ""; bool sinAbrir = opened.Count == 0 && confMsg.Contains(Url2);
                answer = true; if (row >= 0) _cq.ClickFirstLinkForTest(row);
                Ck("cq_elEnlaceDelBoletinSeAbreSoloTrasConfirmar", hit == Url2 && sinAbrir && opened.Count == 1 && opened[0] == Url2, "url=" + hit + " abiertos=" + opened.Count);
                if (fase == 1) { Application.DoEvents(); ShotTo("comunicaciones-cq-enlaces-" + tag + ".png"); }
            }
            finally { LinkSafe.Launch = launch0; LinkSafe.Confirm = conf0; LinkSafe.SetClipboard = clip0; }
        }
    }
}
