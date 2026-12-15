// Autopruebas del espacio Registro (Encargo 02) dentro de la ventana real de prueba (perfil y base AISLADOS; sin motor, sin red). Cubre la integracion con la ventana: tabla virtual contra SQLite,
// en vivo sin perder la seleccion, pausa, paneles plegables, filtros combinados, contadores, preferencias y vinculos con el Mapa. Las reglas del modelo de datos estan en RegistryTests (nucleo).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AprsStation.Core.Storage;
using AprsStation.Runtime;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        /// <summary>Ficha comun (RC23): Mic-E, telemetria, decodificador y recorrido en el inspector del Registro y en la ficha ampliada del Mapa.</summary>
        private void FichaChecks(int fase, string tag)
        {
            var rg = _reg; string db = DbPath(); long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); const string call = "QX7MPJ-9";
            using (var s = StationStore.Open(db))
            {
                var b = new StoreBatch(); Func<string, byte[]> L = x => Encoding.Latin1.GetBytes(x);
                b.Rx.Add(new RxRecord(now - 60000, "RF", call, "APRS", "WIDE1-1", L(":QX7MPJ-9 :PARM.Vin,Rx1h,Dg1h,Eff1h,A5,O1,O2,O3,O4,I1,I2,I3,I4"), true, "41(10/9)", "Dire Wolf \u00b7 canal 0.0"));
                b.Rx.Add(new RxRecord(now - 50000, "RF", call, "APRS", "WIDE1-1", L(":QX7MPJ-9 :EQNS.0,0.075,0,0,10,0,0,10,0,0,1,0,0,0,0"), true, "40(9/9)", "Dire Wolf \u00b7 canal 0.0"));
                b.Rx.Add(new RxRecord(now - 40000, "RF", call, "APRS", "WIDE1-1", L(":QX7MPJ-9 :UNIT.Volt,Pkt,Pkt,Pcnt,None,On,On,On,On,Hi,Hi,Hi,Hi"), true, "42(10/9)", "Dire Wolf \u00b7 canal 0.0"));
                b.Rx.Add(new RxRecord(now - 35000, "RF", call, "APRS", "WIDE1-1", L(":QX7MPJ-9 :BITS.11111111,Pasarela de prueba"), true, "42(10/9)", "Dire Wolf \u00b7 canal 0.0"));
                b.Rx.Add(new RxRecord(now - 30000, "RF", call, "APRS", "WIDE2-1", L("T#083,123,002,000,089,000,00000000"), true, "39(9/8)", "TNC KISS"));
                b.Rx.Add(new RxRecord(now - 1000, "RF", call, "S32U6T", "QX1HH-2,WIDE1*,WIDE2-1", L("`(_fn\"Oj/`\"4T}Movil de prueba_0"), true, "27(7/5)", "Dire Wolf \u00b7 canal 0.0"));
                s.Apply(b);
            }
            SetSpace(Space.Log); rg.SetOwn(false); rg.SetPeriod(3); rg.SetCall(call); rg.SetTabForTest(0); Application.DoEvents(); rg.Poll(); Application.DoEvents(); rg.SelectAt(0); Application.DoEvents();
            string d = rg.DetailText;
            Ck("fichaMicEEnElRegistro", d.Contains("Yaesu FT3D") && d.Contains("Regresando") && d.Contains("codifica latitud") && d.Contains("Dire Wolf") && d.Contains("1: QX1HH-2") && d.Contains("27 \u00b7 tonos mark/space 7/5") && !d.Contains("RSSI") && !d.Contains("Confirmaci\u00f3n externa"), d);
            if (fase == 1) ShotTo("ficha-registro-mice-" + tag + ".png");
            rg.SelectAt(1); Application.DoEvents(); d = rg.DetailText;
            Ck("fichaTelemetriaConDefiniciones", d.Contains("Vin: 9.225 V") && d.Contains("Dg1h: 0 paquetes") && d.Contains("89 %") && d.Contains("ninguno (O1, O2, O3, O4)") && d.Contains("Sin confirmar") && !d.Contains("Digipeteados") && !d.Contains("sin uso") && !d.Contains("inactivo"), d);
            if (fase == 1) ShotTo("ficha-registro-telemetria-" + tag + ".png");
            {
                var insp = rg.Inspector; var tv = insp.TechnicalView;
                rg.DragDetailForTest(0); Application.DoEvents(); int folded = rg.DetailHeight, needFolded = insp.RequiredHeight(insp.Width);
                Ck("telemetria_detalleTecnicoPlegadoPorDefecto", tv.Foldable && !tv.Expanded && !insp.ShownText.Contains("bruto") && insp.DetailText.Contains("bruto 123") && insp.ShownText.Contains("9.225 V"), insp.ShownText);
                tv.Expanded = true; Application.DoEvents(); int needOpen = insp.RequiredHeight(insp.Width);
                Ck("telemetria_alDesplegarAmpliaElAlto", needOpen > needFolded && rg.DetailHeight == Math.Min(rg.DetailMaxHeight, Math.Max(folded, needOpen)) && insp.ShownText.Contains("bruto 123"), "plegado=" + needFolded + "/" + folded + " abierto=" + needOpen + "/" + rg.DetailHeight + " max=" + rg.DetailMaxHeight);
                if (fase == 1) ShotTo("ficha-registro-telemetria-tecnico-" + tag + ".png");
                tv.Expanded = false; Application.DoEvents();
                Ck("telemetria_alPlegarNoReservaEspacio", insp.RequiredHeight(insp.Width) == needFolded && rg.DetailHeight == folded, "alto=" + rg.DetailHeight + " antes=" + folded);
                tv.Expanded = true; rg.SelectAt(0); Application.DoEvents(); rg.SelectAt(1); Application.DoEvents();
                Ck("telemetria_otraFichaVuelveAAbrirsePlegada", !tv.Expanded && rg.DetailHeight == folded, "alto=" + rg.DetailHeight);
            }
            {
                var insp = rg.Inspector;
                Func<bool> whole = () => insp.DetailScrolls ? rg.DetailHeight == rg.DetailMaxHeight : insp.DetailBottom <= insp.ContentHeight && rg.DetailHeight >= insp.RequiredHeight(insp.Width);
                Func<string> dims = () => "alto=" + rg.DetailHeight + " min=" + rg.DetailMinHeight + " max=" + rg.DetailMaxHeight + " pide=" + insp.RequiredHeight(insp.Width) + " desplaza=" + insp.DetailScrolls;
                var needs = Enumerable.Range(0, 5).Select(i => { rg.SelectAt(i); Application.DoEvents(); return (I: i, H: insp.RequiredHeight(insp.Width)); }).OrderBy(x => x.H).ToList(); int iShort = needs[0].I, iLong = needs[4].I;
                rg.SelectAt(iShort); rg.DragDetailForTest(0); Application.DoEvents(); int shortH = rg.DetailHeight;
                Ck("inspector_fichaCortaEntraEnteraYNoBajaDeSuMinimo", whole() && shortH == rg.DetailMinHeight && shortH == Math.Min(rg.DetailMaxHeight, insp.RequiredHeight(insp.Width)), dims());
                if (fase == 1) ShotTo("inspector-ficha-corta-" + tag + ".png");
                rg.SelectAt(iLong); Application.DoEvents(); int longH = rg.DetailHeight;
                Ck("inspector_fichaMasLargaLoAmpliaSolo", (longH > shortH || (needs[0].H >= rg.DetailMaxHeight && longH == rg.DetailMaxHeight)) && whole(), "alturas=" + string.Join(",", needs.Select(x => x.I + ":" + x.H)) + " corta=" + shortH + " " + dims());
                if (fase == 1) ShotTo("inspector-ficha-larga-" + tag + ".png");
                rg.SelectAt(iShort); Application.DoEvents();
                Ck("inspector_alVolverALaCortaRecuperaLaAlturaElegida", rg.DetailHeight == shortH, "antes=" + shortH + " " + dims());
                rg.DragDetailForTest(shortH + T.S(40)); Application.DoEvents();
                Ck("inspector_porEncimaDelMinimoSeAjustaLibre", rg.DetailHeight == Math.Min(rg.DetailMaxHeight, shortH + T.S(40)), dims());
                rg.DragDetailForTest(0); rg.SelectAt(iLong); Application.DoEvents();
                Ck("inspector_conMenosAnchoPideMasAlto", insp.RequiredHeight(T.S(640)) > insp.RequiredHeight(T.S(1600)), insp.RequiredHeight(T.S(640)) + " / " + insp.RequiredHeight(T.S(1600)));
                var size = Size; Size = new Size(Math.Max(MinimumSize.Width, T.S(1000)), Math.Max(MinimumSize.Height, T.S(560))); Application.DoEvents();
                var asked = Size; bool fits = !insp.DetailScrolls; insp.ScrollDetailToEndForTest(); Application.DoEvents();
                Ck("inspector_alRedimensionarNoRecortaNiAgrandaLaVentana", Size == asked && (fits ? whole() : rg.DetailHeight == rg.DetailMaxHeight && insp.DetailBottom <= insp.ContentHeight + 2), dims() + " ventana=" + Size + " fondo=" + insp.DetailBottom + " contenido=" + insp.ContentHeight);
                if (fase == 1) ShotTo("inspector-ventana-chica-" + tag + ".png");
                Size = size; Application.DoEvents(); rg.SetTabForTest(1); Application.DoEvents();
                Ck("inspector_laPestanaDeTramaTambienPideSuAlto", rg.DetailHeight >= Math.Min(rg.DetailMaxHeight, insp.RequiredHeight(insp.Width)), dims());
                rg.SetTabForTest(0); rg.SelectAt(1); Application.DoEvents();
            }
            using (var f = new PacketDetailForm())
            {
                f.LoadStation(db, call, null, rg.OwnCall() ?? ""); bool ok = f.WaitLoaded(); f.Show(this); Application.DoEvents();
                var st = f.Station; string sd = st.Text_;
                Ck("estacion_esLaVistaInicialDeDetalles", ok && f.OnStation && st.Visible && !f.Inspector.Visible && sd.Contains(call) && sd.Contains("Historial local conservado desde"), sd);
                Ck("estacion_actividadYLlegadaPorRadio", sd.Contains("6 recepciones") && sd.Contains("APRS-IS: sin recepciones") && sd.Contains("Vía QX1HH-2") && sd.Contains("Directas") && sd.Contains("Mensajes: ninguno") && sd.Contains("QSO: ninguno"), sd);
                Ck("estacion_ultimosDatosConFechaYFuente", sd.Contains("Yaesu FT3D") && sd.Contains("Vin: 9.225 V") && sd.Contains("Definición PARM") && sd.Contains("RF · llegada sin determinar") && !sd.Contains("Origen desconocido") && sd.Contains("sin informe de estado") && sd.Contains("Recibido: ") && !sd.Contains("Observado") && sd.Contains("sin informes meteorológicos") && !sd.Contains("sin uso"), sd);
                if (fase == 1) ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "estacion-" + tag + ".png"));
                var wa0 = Screen.FromControl(f).WorkingArea; f.Refresh(); Application.DoEvents();
                Ck("estacion_entraEnPantallaYLosDatosSonActivables", f.Height <= wa0.Height && f.Bottom <= wa0.Bottom + 1 && (!st.Scrolls || f.Height >= wa0.Height - 1) && st.Activity.ActionsDrawn > 0 && st.Data.ActionsDrawn > 0, "ventana=" + f.Bounds + " area=" + wa0 + " desplaza=" + st.Scrolls);
                Ck("estacion_unDatoAbreSuObservacion", st.Data.ActivateForTest("Definición PARM") && !f.OnStation && f.Inspector.Visible && f.Inspector.RawText.Contains("PARM.Vin"), f.PositionText + " " + f.Inspector.RawText);
                f.ShowView(true); Application.DoEvents(); var size0 = f.Size; f.Size = f.MinimumSize; Application.DoEvents();
                if (fase == 1) ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "estacion-minimo-" + tag + ".png"));
                f.Size = size0; f.ShowView(false); f.ShowObservation(RegistryReader.StationReceptions(db, call, null)[0]); Application.DoEvents();
                Ck("fichaAmpliadaDelMapa", ok && f.Count == 6 && f.Inspector.DetailText.Contains("Yaesu FT3D") && f.Inspector.Symbol.Valid && f.Inspector.RawText.Contains("TRAMA APRS"), f.Inspector.DetailText);
                if (fase == 1) { ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "ficha-mapa-detalle-" + tag + ".png")); f.Inspector.Tab = 1; ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "ficha-mapa-trama-" + tag + ".png")); }
                f.Inspector.Tab = 0; Application.DoEvents(); var wa = Screen.FromControl(f).WorkingArea;
                Ck("inspector_fichaAmpliadaEntraEnPantalla", f.Height <= wa.Height && f.Bottom <= wa.Bottom + 1 && (!f.Inspector.DetailScrolls || f.Height >= wa.Height - 1), "ventana=" + f.Bounds + " area=" + wa + " desplaza=" + f.Inspector.DetailScrolls);
                f.Height = f.MinimumSize.Height; Application.DoEvents(); Ck("inspector_fichaAmpliadaNoBajaDeSuMinimo", !f.Inspector.DetailScrolls || f.Height >= wa.Height - 1, "min=" + f.MinimumSize + " alto=" + f.Height);
                if (fase == 1) ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "ficha-mapa-minimo-" + tag + ".png"));
                f.Close();
            }
            SetSpace(Space.Map); _mapR.SetSelected(FlyCall); SelectSummaryTrack(FlyCall); for (int w = 0; w < 25; w++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }
            using (var f = new PacketDetailForm()) { f.LoadStation(db, FlyCall, null, rg.OwnCall() ?? ""); if (f.WaitLoaded() && fase == 1) { f.Show(this); ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "estacion-mapa-" + tag + ".png")); f.ShowView(false); f.Inspector.Tab = 2; ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "ficha-mapa-relacionados-" + tag + ".png")); f.Close(); } }
            StationCommsCheck(fase, tag, rg.OwnCall() ?? "");
            StationChartsCheck(fase, tag, rg.OwnCall() ?? "");
            Ck("fichaBotonDetallesEnLaTarjetaDelMapa", _card.ButtonDetail.Visible);
            SetSpace(Space.Log); rg.SetOwn(false); rg.SetPeriod(3); rg.SetCall(call); Application.DoEvents(); rg.Poll(); rg.SelectAt(0); Application.DoEvents();
            using (var f = rg.BuildStationForm()) Ck("estacion_accesoDesdeElRegistro", rg.ButtonStation.Visible && rg.ButtonStation.Enabled && f != null && f.WaitLoaded() && f.OnStation && f.Station.Overview.Call == call, "boton=" + rg.ButtonStation.Bounds);
            if (fase == 1) ShotTo("estacion-boton-registro-" + tag + ".png");
            SetSpace(Space.Map);
            if (fase == 1) ShotTo("ficha-mapa-tarjeta-" + tag + ".png");
            rg.SetCall(""); rg.SetOwn(true); rg.SetPeriod(0); Application.DoEvents();
        }

        /// <summary>Vista «Estacion» con comunicaciones y origen APRS-IS: base y libro APARTE (ficticios), para no alterar los de la ventana de prueba.</summary>
        private void StationCommsCheck(int fase, string tag, string own)
        {
            if (own.Length == 0) own = "QX7VDU-1";
            const string call = "QX7JVT-7"; long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string dir = System.IO.Path.Combine(_args.SelfTestDir, "estacion-com-" + fase); System.IO.Directory.CreateDirectory(dir); string db = System.IO.Path.Combine(dir, "station.db");
            Func<string, byte[]> L = x => Encoding.Latin1.GetBytes(x);
            using (var s = StationStore.Open(db))
            {
                var b = new StoreBatch();
                b.Rx.Add(new RxRecord(now - 90000, "IS", call, "APRS", "qAR,QX2KHQ-1", L("!3453.00S/01609.00W>Fija de prueba"), false));
                b.Rx.Add(new RxRecord(now - 80000, "IS", call, "APRS", "TCPIP*,qAC,T2TEST", L(">Estado de prueba"), false));
                b.Rx.Add(new RxRecord(now - 70000, "RF", call, "APRS", "WIDE1-1", L(":" + own.PadRight(9) + ":hola de prueba{7"), true));
                b.Rx.Add(new RxRecord(now - 60000, "IS", call, "APRS", "TCPXX*,qAX,CWOP-5", L("@031200z3453.00S/01609.00W_220/004g005t-07h00b10132wRSW"), false));
                b.Messages["c1"] = new MessageRecord("c1", "IN", call, "hola de prueba", "7", "RF", now - 70000, now - 70000, null, 0, "", own);
                s.Apply(b);
            }
            using (var book = new AprsStation.Core.Logbook.LogbookStore(AprsStation.Core.Logbook.LogbookStore.PathFor(db)))
                book.CreateOrGetExisting(AprsStation.Core.Logbook.LogbookService.Draft(new[] { new AprsStation.Core.Logbook.QsoMessage("c1", "IN", call, own, "hola de prueba", "7", "RF", now - 70000, "") }, own, 144.390));
            using var f = new PacketDetailForm();
            f.LoadStation(db, call, null, own); bool ok = f.WaitLoaded(); f.Show(this); Application.DoEvents(); string t = f.Station.Text_;
            Ck("estacion_comunicacionesYOrigenAprsIs", ok && t.Contains("1 mensaje (recibidos 1") && t.Contains("1 registrado") && t.Contains("mensajería local") && t.Contains("libro de guardia") && t.Contains("RF externa") && t.Contains("APRS-IS directo") && t.Contains("Estado de prueba"), t);
            if (fase == 1) ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "estacion-comunicaciones-" + tag + ".png"));
            Ck("estacion_meteorologiaDeUnaObservacion", t.Contains("Última meteorología") && t.Contains("Temperatura: -21.7 °C") && t.Contains("Viento: 220° · 6.4 km/h · ráfaga 8.0 km/h") && t.Contains("Humedad: 100 %") && t.Contains("Presión informada: 1013.2 hPa") && t.Contains("Hora declarada: 031200z") && t.Contains("Red CWOP: ") && t.Contains("CWOP-5"), t);
            f.Height = Math.Min(Screen.FromControl(f).WorkingArea.Height, Math.Max(f.Height, T.S(600))); Application.DoEvents();
            Ck("estacion_laMeteorologiaAbreSuObservacion", f.Station.Data.ActivateForTest("Recibido", "Última meteorología") && !f.OnStation && f.Inspector.RawText.Contains("_220/004g005") && f.Inspector.DetailText.Contains("Temperatura") && !f.Inspector.DetailText.Contains("Rumbo"), f.Inspector.DetailText);
            if (fase == 1) ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "meteorologia-paquete-" + tag + ".png"));
            f.ShowView(true); Application.DoEvents();
            Ck("estacion_elMensajeAbreSuRecepcion", f.Station.Activity.ActivateForTest("Último mensaje") && !f.OnStation && f.Inspector.RawText.Contains("hola de prueba"), f.PositionText);
            f.Close();
        }

        /// <summary>Pestana «Graficos»: base APARTE (ficticia) con meteorologia de 7 dias, un hueco, y telemetria con definicion posterior y cambio de ecuacion.</summary>
        private void StationChartsCheck(int fase, string tag, string own)
        {
            const string call = "QX7NYH-13"; long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); const long min = 60000;
            string dir = System.IO.Path.Combine(_args.SelfTestDir, "estacion-graf-" + fase); System.IO.Directory.CreateDirectory(dir); string db = System.IO.Path.Combine(dir, "station.db");
            using (var s = StationStore.Open(db))
            {
                var b = new StoreBatch();
                Action<long, string, string> add = (at, medium, info) => b.Rx.Add(new RxRecord(at, medium, call, "APRS", medium == "RF" ? "WIDE1-1" : "TCPIP*,qAC,T2TEST", Encoding.Latin1.GetBytes(info), medium == "RF"));
                for (int i = 336; i >= 1; i--)
                {
                    long at = now - i * 30 * min; if (i >= 14 && i <= 24) continue;                    // hueco de mas de 5 horas
                    double a = (336 - i) / 48.0 * 2 * Math.PI; int t = (int)Math.Round(64 + 11 * Math.Sin(a) + 2 * Math.Sin(a * 5)), w = (int)Math.Round(7 + 4 * Math.Sin(a * 3)), g = w + 3 + i % 5;
                    add(at, "RF", "_1203" + (i % 10000).ToString("0000", System.Globalization.CultureInfo.InvariantCulture) + "c" + ((i * 7) % 360 + 1).ToString("000", System.Globalization.CultureInfo.InvariantCulture) + "s" + w.ToString("000", System.Globalization.CultureInfo.InvariantCulture) + "g" + g.ToString("000", System.Globalization.CultureInfo.InvariantCulture) + "t" + (i == 6 ? "..." : t.ToString("000", System.Globalization.CultureInfo.InvariantCulture)) + "h" + (55 + i % 20).ToString(System.Globalization.CultureInfo.InvariantCulture) + "b" + (10100 + i % 60).ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                Action<long, string> def = (at, text) => add(at, "IS", ":" + call.PadRight(9) + ":" + text);
                for (int i = 40; i >= 1; i--)
                {
                    long at = now - i * 20 * min;
                    add(at, "IS", "T#" + (41 - i).ToString("000", System.Globalization.CultureInfo.InvariantCulture) + "," + (118 + (i * 3) % 14).ToString(System.Globalization.CultureInfo.InvariantCulture) + ",042,,,,00000000");
                }
                def(now - 36 * 20 * min + min, "PARM.Vin,Rx"); def(now - 36 * 20 * min + min, "UNIT.volt,None"); def(now - 36 * 20 * min + min, "EQNS.0,0.1,0,0,1,0"); def(now - 15 * 20 * min + min, "EQNS.0,0.11,0,0,1,0");
                s.Apply(b);
            }
            using var f = new PacketDetailForm();
            // la ventana aparece antes que los datos, y solo vale la ultima carga pedida
            f.TestLoadDelayMs = 700; f.LoadStation(db, call, null, own); f.Show(this); Application.DoEvents();
            Ck("detalles_aparecenEnseguidaConIndicador", f.Visible && f.Loading && !f.HasData && f.WaitText.Contains("Cargando " + call) && !f.ChartsTab.Enabled && !f.Station.Visible, f.WaitText);
            if (fase == 1) ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "detalles-cargando-" + tag + ".png"));
            f.TestLoadDelayMs = 0; f.LoadStation(db, "CX9NADA-1", null, own); f.WaitLoaded(); for (int w = 0; w < 100; w++) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
            Ck("detalles_unaCargaAtrasadaNoPisaALaNueva", !f.Loading && !f.HasData && f.WaitText.Contains("No hay datos conservados de CX9NADA-1") && !f.Station.Visible, f.WaitText);
            using (var g = new PacketDetailForm()) { g.TestLoadDelayMs = 300; g.LoadStation(db, call, null, own); g.Show(this); Application.DoEvents(); g.Close(); for (int w = 0; w < 60; w++) { Application.DoEvents(); System.Threading.Thread.Sleep(10); } Ck("detalles_cerrarDuranteLaCargaDescartaElResultado", !g.Loading && !g.HasData); }
            f.LoadStation(db, call, null, own); bool ok = f.WaitLoaded(); Application.DoEvents(); var c = f.Charts; var before = f.Size;
            Ck("graficos_seCarganSoloAlAbrirLaPestana", ok && f.OnStation && !c.Visible && c.Set == null && f.ChartsTab.Enabled);
            f.ShowCharts(); Application.DoEvents();
            Ck("graficos_24hConMagnitudesYUnidades", f.OnCharts && !f.OnStation && c.Visible && !c.Week && string.Join("|", c.Choices).Contains("Temperatura (°C)") && string.Join("|", c.Choices).Contains("Viento y ráfaga (km/h)") && string.Join("|", c.Choices).Contains("canal 1 · Vin (V)") && c.NoteText.Contains("1 canal analógico sin unidad") && c.NoteText.Contains("8 canales digitales"), string.Join("|", c.Choices) + " / " + c.NoteText);
            Ck("graficos_puntoElegidoConFechaFuenteYUnidad", c.Chart.PointCount > 20 && c.DetailText.Contains("Temperatura: ") && c.DetailText.Contains("°C · Recibido ") && c.DetailText.Contains("· RF") && c.OpenButton.Enabled && c.Fits, c.DetailText);
            if (fase == 1) ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "graficos-temperatura-" + tag + ".png"));
            c.Chart.ClickAtForTest(c.Chart.LocationOf(3)); var chosen = c.Chart.Selected;
            Ck("graficos_unClicEligeEsePunto", chosen != null && chosen.Value.Point.AtMs == c.Set.Quantities.First(q => q.Key == "wx:temp").Series[0].Points[3].AtMs, c.DetailText);
            c.OpenButton.PerformClick(); Application.DoEvents();
            Ck("graficos_elPuntoAbreSuObservacion", !f.OnCharts && f.Inspector.Visible && f.Inspector.RawText.Contains(chosen.Value.Point.Row.Content), f.Inspector.RawText);
            f.ShowCharts(); Application.DoEvents(); c.WeekButton.PerformClick(); c.SelectQuantity("wx:wind"); Application.DoEvents();
            Ck("graficos_7diasVientoYRafaga", c.Week && c.Chart.Quantity.Series.Count == 2 && c.Chart.PointCount > 600 && c.DetailText.Contains("km/h"), c.Chart.PointCount + " " + c.DetailText);
            if (fase == 1) ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "graficos-viento-7d-" + tag + ".png"));
            int both = c.Chart.PointCount; c.Chart.SelectAt(both - 2); long when = c.Chart.Selected.Value.Point.AtMs;
            c.SecondSeriesButton.PerformClick(); Application.DoEvents();
            Ck("graficos_soloRafaga", c.SeriesShown == 1 && c.Chart.PointCount == c.Chart.Quantity.Series[1].Points.Count && c.DetailText.StartsWith("◆ Ráfaga: ") && c.Chart.Selected.Value.Point.AtMs == when && c.Fits, c.DetailText);
            c.SetPeriod(false); Application.DoEvents(); Ck("graficos_laSerieElegidaSeConservaAlCambiarDePeriodo", c.SeriesShown == 1 && c.Chart.PointCount == c.Chart.Quantity.Series[1].Points.Count, c.DetailText);
            if (fase == 1) ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "graficos-solo-rafaga-" + tag + ".png"));
            c.FirstSeriesButton.PerformClick(); Application.DoEvents(); Ck("graficos_soloViento", c.SeriesShown == 0 && c.Chart.PointCount == c.Chart.Quantity.Series[0].Points.Count && c.DetailText.StartsWith("● Viento: "), c.DetailText);
            c.BothButton.PerformClick(); Application.DoEvents(); Ck("graficos_ambasSeriesJuntas", c.SeriesShown == -1 && c.Chart.PointCount == c.Chart.Quantity.Series.Sum(s => s.Points.Count) && c.BothButton.Visible, c.Chart.PointCount.ToString());
            if (fase == 1) ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "graficos-viento-ambas-" + tag + ".png"));
            c.SetPeriod(false); c.SelectQuantity("Telemetría T# · canal 1 · Vin"); c.Chart.SelectAt(0); Application.DoEvents();
            Ck("graficos_telemetriaConDefinicionPosteriorYCambioDeEcuacion", c.DetailText.Contains("definición recibida después del dato") && c.NoteText.Contains("definición posterior") && c.Chart.Quantity.Series[0].Points.Any(p => p.Break == SeriesBreak.EquationChange), c.DetailText);
            c.Chart.SelectAt(2);
            if (fase == 1) ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "graficos-telemetria-" + tag + ".png"));
            var size = f.Size; f.Size = f.MinimumSize; Application.DoEvents(); c.SelectQuantity("wx:wind"); Application.DoEvents(); bool fitsWind = c.Fits && c.BothButton.Visible;
            if (fase == 1) ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "graficos-viento-minimo-" + tag + ".png"));
            c.SelectQuantity("wx:dir"); Application.DoEvents();
            Ck("graficos_usableEnElTamanoMinimo", fitsWind && c.Fits && !c.BothButton.Visible, "ventana=" + f.Size + " grafico=" + c.Chart.Size);
            if (fase == 1) ShotDialog(f, System.IO.Path.Combine(_args.SelfTestDir, "graficos-minimo-" + tag + ".png"));
            f.Size = size; f.ShowView(true); Application.DoEvents();
            Ck("graficos_noCambianElAltoDeEstacion", f.OnStation && !c.Visible && f.Height == before.Height, before + " / " + f.Size);
            f.Close();
        }

        private void RegistroChecks(int fase, string tag)
        {
            var rg = _reg; string db = DbPath(); long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            SetSpace(Space.Log); Application.DoEvents(); rg.OnShown(); Application.DoEvents();
            Ck("registroEnLaVentana", rg.Visible && _pAct.Visible && rg.GridBounds.Height > T.S(120) && rg.FiltersOpen && rg.Total >= 0);
            rg.SetOwn(false); rg.SetPeriod(3); rg.SetKindOn(5, true); Application.DoEvents();
            var c0 = RegistryReader.Count(db, rg.CurrentFilter);
            Ck("registroUnificadoTodoElHistorial", rg.Total > 0 && c0 != null && c0.Total == rg.Total && c0.ByKind[0] > 0 && c0.ByKind[1] > 0, "total=" + rg.Total);
            Ck("registroTotalEsDelConjuntoNoDeLasFilasVisibles", rg.GridRowCount == rg.Total && rg.CountText.Contains(rg.Total.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("es"))), rg.CountText);
            // la misma trama por RF y por APRS-IS = dos eventos
            var rowsFly = Enumerable.Range(0, (int)Math.Min(rg.Total, 200)).Select(i => rg.RowAtIndex(i)).Where(r => r != null && r.Call == FlyCall).ToList();
            Ck("registroNoFusionaObservaciones", rowsFly.Count(r => r.Kind == RegKind.RxRf) >= 1 && rowsFly.Count(r => r.Kind == RegKind.RxIs) >= 1 && rowsFly.Select(r => r.Key).Distinct().Count() == rowsFly.Count, "filas=" + rowsFly.Count);
            // seleccion y detalle
            int ix = Enumerable.Range(0, (int)Math.Min(rg.Total, 200)).First(i => { var r = rg.RowAtIndex(i); return r != null && r.Kind == RegKind.RxRf && r.Call == FlyCall && rowsFly.Any(q => q.Kind == RegKind.RxIs && q.Content == r.Content); });
            rg.SelectAt(ix); Application.DoEvents();
            Ck("registroDetalleDeLaRecepcion", rg.Selected != null && rg.DetailText.Contains("Hora UTC") && rg.DetailText.Contains("Digipeaters identificados") && rg.DetailText.Contains("Decodificador") && !rg.DetailText.Contains("RSSI") && rg.DetailText.Contains("Posición"), rg.DetailText.Length > 200 ? rg.DetailText.Substring(0, 200) : rg.DetailText);
            Ck("registroTramaAprsSeparaConservadoDeReconstruido", rg.RawText.StartsWith("DATOS CONSERVADOS EN LA BASE (originales)") && rg.RawText.Contains("hexadecimal") && rg.RawText.Contains("TRAMA APRS RECONSTRUIDA (línea TNC2: no es un dato original)") && rg.RawText.Contains("  " + FlyCall + ">APRS,WIDE1-1:!") && rg.RawText.Contains("no almacena la trama AX.25 binaria") && !rg.RawText.Contains("TRAMA ORIGINAL"), rg.RawText.Length > 120 ? rg.RawText.Substring(0, 120) : rg.RawText);
            Ck("registroDetalleDistingueDestinoAx25DeDestinatario", rg.DetailText.Contains("Destino AX.25") && rg.DetailText.Contains("APRS"), rg.DetailText.Length > 200 ? rg.DetailText.Substring(0, 200) : rg.DetailText);
            Ck("registroRelacionesPorContenidoSonProbablesNoConfirmadas", rg.RelatedCount >= 1 && rg.RelatedTexts.All(x => x.StartsWith("Probable") || x.StartsWith("Confirmada · misma recepción") || x.StartsWith("Confirmada · la trama lleva")) && rg.RelatedTexts.Where(x => x.Contains("mismo contenido")).All(x => x.StartsWith("Probable")), string.Join(" || ", rg.RelatedTexts));
            Ck("registroPosicionLocalizableEnElMapa", rg.LocateEnabled);
            // en vivo: llega un evento nuevo y la seleccion NO se pierde ni salta
            string keyBefore = rg.Selected.Key; int idxBefore = rg.SelectedIndex; long totBefore = rg.Total; string stBefore = RegistryReader.Stamp(db);
            using (var s = StationStore.Open(db)) { var b = new StoreBatch(); b.Rx.Add(new RxRecord(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "RF", "CX9VIVO-1", "APRS", "WIDE1-1", Encoding.Latin1.GetBytes(">llega en vivo"), true)); s.Apply(b); }
            rg.Poll(); Application.DoEvents();
            Ck("registroEnVivoActualizaSinPerderLaSeleccion", rg.Total == totBefore + 1 && rg.Selected.Key == keyBefore && rg.SelectedIndex == idxBefore + 1 && rg.RowAtIndex(0).Call == "CX9VIVO-1", "total " + totBefore + "→" + rg.Total + " sel " + idxBefore + "→" + rg.SelectedIndex);
            // pausa: la captura sigue (la base crece) pero la vista no cambia
            rg.SetModeForTest(2); Application.DoEvents(); long pausedTotal = rg.Total;
            using (var s = StationStore.Open(db)) { var b = new StoreBatch(); b.Rx.Add(new RxRecord(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 5, "IS", "CX9PAUSA-1", "APRS", "TCPIP*,qAC,T2TEST", Encoding.Latin1.GetBytes(">llega en pausa"), false)); s.Apply(b); }
            rg.Poll(); Application.DoEvents();
            Ck("registroPausaNoCambiaLaVistaPeroLaCapturaSigue", rg.IsPaused && rg.Total == pausedTotal && rg.StateText.Contains("pausado") && rg.StateText.Contains("1 nuevo sin mostrar") && (RegistryReader.Count(db, rg.CurrentFilter with { CeilingMs = null })?.Total ?? 0) == pausedTotal + 1, rg.StateText);
            rg.SetModeForTest(0); Application.DoEvents();
            Ck("registroReanudarMuestraLoNuevo", rg.IsLive && rg.Total == pausedTotal + 1 && rg.RowAtIndex(0).Call == "CX9PAUSA-1", "total=" + rg.Total);
            // historico: listado fijo
            rg.SetModeForTest(1); Application.DoEvents(); long histTotal = rg.Total;
            using (var s = StationStore.Open(db)) { var b = new StoreBatch(); b.Rx.Add(new RxRecord(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 10, "RF", "CX9HIST-1", "APRS", "WIDE1-1", Encoding.Latin1.GetBytes(">despues"), true)); s.Apply(b); }
            rg.Poll(); Application.DoEvents();
            Ck("registroHistoricoQuedaFijo", !rg.IsLive && rg.Total == histTotal && rg.StateText.Contains("consulta histórica"), rg.StateText);
            rg.SetModeForTest(0); Application.DoEvents();
            // filtros combinables y filtro temporal que no toca el mapa
            string mapFilterBefore = _set.MapShowIs + "/" + _set.MapShowRf + "/" + _set.MapShowTx; var ownIs = _mapR.CountOf(FlyCall);
            var solo = RegistryReader.StationReceptions(db, "CX3SOLORF-1", null)[0].TimeUtc.LocalDateTime; rg.LocalNow = () => solo;      // «Hoy» = el dia de la recepcion de prueba, sea cual sea la hora real
            rg.SetPeriod(0); rg.SetCall("CX3SOLORF"); Application.DoEvents();
            Ck("registroFiltrosCombinadosPorIndicativo", rg.Total == 1 && rg.RowAtIndex(0).Call == "CX3SOLORF-1", "total=" + rg.Total);
            Ck("registroDetalleSeLimpiaSiElEventoSaleDelConjunto", rg.Selected == null && rg.DetailText.Contains("ya no pertenece al conjunto filtrado") && rg.RawText.Contains("ya no pertenece") && !rg.RawText.Contains("DATOS CONSERVADOS") && rg.RelatedCount == 0, rg.DetailText);
            Ck("registroFiltrosDeConsultaNoTocanMapaNiCaptura", mapFilterBefore == _set.MapShowIs + "/" + _set.MapShowRf + "/" + _set.MapShowTx && _mapR.CountOf(FlyCall) == ownIs);
            {
                // limite entre dias con fechas fijas: un milisegundo antes de medianoche, medianoche exacta y despues
                var midnight = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Local); long m0 = new DateTimeOffset(midnight).ToUnixTimeMilliseconds();
                using (var s = StationStore.Open(db)) { var b = new StoreBatch(); long[] at = { m0 - 1, m0, m0 + 300000 }; for (int i = 0; i < 3; i++) b.Rx.Add(new RxRecord(at[i], "RF", "QX9SPT-" + (i + 1), "APRS", "WIDE1-1", Encoding.Latin1.GetBytes(">limite " + i), true)); s.Apply(b); }
                Func<DateTime, string> today = clock => { rg.LocalNow = () => clock; rg.Requery(); Application.DoEvents(); return string.Join(",", Enumerable.Range(0, (int)Math.Min(rg.Total, 10)).Select(i => rg.RowAtIndex(i).Call).OrderBy(x => x)); };
                rg.SetCall("QX9SPT"); Application.DoEvents();
                string before = today(midnight.AddMilliseconds(-1)), exact = today(midnight), after = today(midnight.AddHours(23).AddMinutes(59));
                Ck("registroHoyEmpiezaEnLaMedianocheLocal", before == "QX9SPT-1,QX9SPT-2,QX9SPT-3" && exact == "QX9SPT-2,QX9SPT-3" && after == exact, "antes=" + before + " medianoche=" + exact + " despues=" + after);
                rg.LocalNow = () => DateTime.Now;
            }
            rg.SetCall(""); rg.SetOwn(true); Application.DoEvents();
            Ck("registroActividadPropiaSinTraficoGeneralDeInternet", Enumerable.Range(0, (int)Math.Min(rg.Total, 300)).Select(i => rg.RowAtIndex(i)).All(r => r != null && !(r.Kind == RegKind.RxIs && r.Call.StartsWith("CX2OTRO"))));
            rg.ShowStation(FlyCall); Application.DoEvents();
            Ck("registroDesdeLaEstacionDelMapa", rg.Total >= 8 && Enumerable.Range(0, (int)Math.Min(rg.Total, 50)).All(i => rg.RowAtIndex(i).Call == FlyCall), "total=" + rg.Total);
            // paneles plegables: cerrados no reservan espacio
            int w0 = rg.GridBounds.Width, h0 = rg.GridBounds.Height; rg.Collapse(true, true); Application.DoEvents();
            Ck("registroPanelesCerradosNoReservanEspacio", rg.GridBounds.Width > w0 + T.S(150) && rg.GridBounds.Height > h0 + T.S(150) && rg.FiltersBounds.IsEmpty && rg.DetailBounds.IsEmpty, "grid " + w0 + "x" + h0 + " → " + rg.GridBounds.Width + "x" + rg.GridBounds.Height);
            if (fase == 1) ShotTo("registro-paneles-cerrados-" + tag + ".png");
            rg.Collapse(false, false); Application.DoEvents(); rg.SetTabForTest(0);
            // contadores con definicion y alcance
            rg.ShowCountersForTest(); Application.DoEvents(); string ct = rg.CountersText(); rg.CloseCounters();
            Ck("registroContadoresConAlcance", ct.Contains("Eventos (filas del Registro)") && ct.Contains("Paquetes únicos recibidos") && ct.Contains("Reenvíos iGate evaluados") && ct.Contains("· de ellas CWOP") && ct.Contains("Conciliación: APRS-IS") && ct.Contains("rf_to_is_duplicate") && ct.Contains("Envíos propios por APRS-IS"), ct.Length > 300 ? ct.Substring(0, 300) : ct);
            // exportacion del conjunto consultado (sin tope) con la trama original
            rg.SetOwn(false); rg.SetPeriod(3); rg.SetCall(""); Application.DoEvents(); string csv = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "reg-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".csv");
            try { long en = rg.ExportForTest(csv); var lines = System.IO.File.ReadAllLines(csv, Encoding.UTF8); Ck("registroExportaTodoElConjuntoConTramaOriginal", en == rg.Total && lines.Length == rg.Total + 1 && lines[0].StartsWith("﻿fecha_hora_utc") | lines[0].StartsWith("fecha_hora_utc") && lines.Any(l => l.Contains(FlyCall + ">APRS,WIDE1-1:!") && l.Contains("reconstruida (TNC2)")) && lines[0].Contains("trama_aprs;tipo_de_trama"), "filas " + en + " de " + rg.Total); } finally { try { System.IO.File.Delete(csv); } catch (Exception) { } }
            // vinculos con el Mapa: localizar desde el Registro y abrir el Registro desde la ficha del mapa
            rg.ShowStation(FlyCall); Application.DoEvents(); int lx = Enumerable.Range(0, (int)Math.Min(rg.Total, 30)).First(i => rg.RowAtIndex(i).Kind == RegKind.RxIs); rg.SelectAt(lx); Application.DoEvents(); rg.LocateForTest(); Application.DoEvents();
            Ck("registroLocalizaLaPosicionEnElMapa", CurrentSpace == 0 && _mapR.SelectedCall == FlyCall, "espacio " + CurrentSpace + " sel " + _mapR.SelectedCall);
            _mapR.SetSelected(FlyCall); CardLog(); Application.DoEvents();
            Ck("registroSeAbreDesdeLaFichaFiltradoPorEstacion", CurrentSpace == 1 && rg.CurrentFilter.Call == FlyCall && rg.Total >= 8 && rg.CurrentFilter.Kinds == null, "espacio " + CurrentSpace + " filtro " + rg.CurrentFilter.Call);
            Ck("registroDisposicionSinSolapes", rg.LayoutIssues() == "", rg.LayoutIssues());
            // preferencias
            rg.Prefs = "own=0;period=3;kinds=110000;filters=0;utc=1;tab=1"; Application.DoEvents();
            Ck("registroPreferenciasSeAplican", !rg.FiltersOpen && rg.Prefs.Contains("own=0") && rg.Prefs.Contains("period=3") && rg.Prefs.Contains("kinds=110000") && rg.Prefs.Contains("utc=1") && rg.Prefs.Contains("tab=1"), rg.Prefs);
            rg.Prefs = "own=1;period=0;kinds=111110;filters=1;utc=0;tab=0"; Application.DoEvents(); rg.OnShown(); Application.DoEvents();
            Ck("registroSinConsultaDeHistorialLimitada", rg.GridRowCount == rg.Total, "filas=" + rg.GridRowCount);
            if (fase == 1) { rg.SetOwn(false); rg.SetPeriod(3); rg.SelectAt(Enumerable.Range(0, 200).First(i => rg.RowAtIndex(i)?.Kind == RegKind.RxRf)); rg.SetTabForTest(1); Application.DoEvents(); ShotTo("registro-trama-" + tag + ".png"); rg.SetTabForTest(2); Application.DoEvents(); ShotTo("registro-relacionados-" + tag + ".png"); rg.SetTabForTest(0); Application.DoEvents(); ShotTo("registro-detalle-" + tag + ".png"); }
            FichaChecks(fase, tag);
            ActividadChecks(tag);
            CloseCard(); SetSpace(Space.Log);      // deja el mapa sin seleccion, como lo encuentran las comprobaciones siguientes
        }
    }
}
