using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Model;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;
using AprsStation.Core.Validation;
using AprsStation.Runtime;
using AprsStation.Core.Engine;
using AprsStation.Core.AprsIs;

namespace AprsStation.App
{
    /// <summary>Autoprueba del flujo del Resumen (<c>--selftest &lt;dir&gt; --selftest-resumen --resumen-fase 1|2 [--ui-scale 1.25] --home &lt;dir&gt;\home --db &lt;dir&gt;\data\station.db</c>). Perfil y datos AISLADOS:
    /// sin motor, sin audio, sin red y sin tocar la estacion real. Fase 1: seleccionar, ver el recorrido (RF y APRS-IS), elegir un tramo, abrirlo en 3D, guardarlo. Fase 2 (otro proceso = «reabrir la app»): se ejecuta la
    /// limpieza sobre el historial de prueba, el guardado sigue en el mapa, se selecciona, se dibuja su recorrido, y por ultimo se elimina a mano.</summary>
    internal sealed partial class MainForm
    {
        private readonly List<(string Name, bool Ok, string Detail)> _rs = new List<(string, bool, string)>();
        private void Ck(string name, bool ok, string detail = "") { _rs.Add((name, ok, detail)); }
        private const string FlyCall = "QX1HI-9";
        private static readonly string[] FlyMedium = { "RF", "IS", "RF+IS", "IS", "RF", "IS", "RF+IS", "RF" };

        private static string Ddm(double v, bool lat) { double a = Math.Abs(v); int d = (int)a; double m = (a - d) * 60; return (lat ? d.ToString("00") : d.ToString("000")) + m.ToString("00.00", CultureInfo.InvariantCulture); }
        private static string PosInfo(double lat, double lon, int crs, int spd, double altM) { return "!" + Ddm(lat, true) + (lat < 0 ? "S" : "N") + "/" + Ddm(lon, false) + (lon < 0 ? "W" : "E") + ">" + crs.ToString("000") + "/" + spd.ToString("000") + "/A=" + ((int)Math.Round(altM / 0.3048)).ToString("000000"); }
        private static double FlyLat(int i) { return -34.95 + 0.02 * i; }
        private static double FlyLon(int i) { return -16.30 + 0.025 * i; }
        private static double FlyAlt(int i) { return 100 + 100 * i; }

        /// <summary>Historial de prueba: QX1HI-9 con 8 posiciones (RF, APRS-IS y ambas) con altitud, velocidad y rumbo; mas dos estaciones sueltas. Todo relativo a la hora actual.</summary>
        private void BuildResumenDb(string db, long nowMs)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(db));
            using (var s = StationStore.Open(db))
            {
                var b = new StoreBatch(); long t0 = nowMs - 50L * 60000;
                for (int i = 0; i < 8; i++)
                {
                    long at = t0 + i * 6L * 60000; string info = PosInfo(FlyLat(i), FlyLon(i), 45 + i, 20 + i, FlyAlt(i)); string m = FlyMedium[i];
                    if (m == "RF" || m == "RF+IS") b.Rx.Add(new RxRecord(at, "RF", FlyCall, "APRS", "WIDE1-1", Encoding.Latin1.GetBytes(info), true));
                    if (m == "IS" || m == "RF+IS") b.Rx.Add(new RxRecord(at + (m == "RF+IS" ? 1000 : 0), "IS", FlyCall, "APRS", "TCPIP*,qAC,T2TEST", Encoding.Latin1.GetBytes(info), false));
                }
                b.Rx.Add(new RxRecord(nowMs - 20L * 60000, "IS", "CX2OTRO-1", "APRS", "TCPIP*,qAC,T2TEST", Encoding.Latin1.GetBytes(PosInfo(-34.80, -16.00, 0, 0, 0).Replace("/A=000000", "")), false));
                b.Rx.Add(new RxRecord(nowMs - 15L * 60000, "RF", "CX3SOLORF-1", "APRS", "WIDE1-1", Encoding.Latin1.GetBytes(PosInfo(-34.70, -16.40, 0, 0, 0).Replace("/A=000000", "")), true));
                s.Apply(b);
            }
        }

        private static bool Inside(Control c, Control parent, int slack = 1) { var r = c.Bounds; return r.Left >= -slack && r.Top >= -slack && r.Right <= parent.ClientSize.Width + slack && r.Bottom <= parent.ClientSize.Height + slack; }

        private string LayoutProblems(string where, Control container, IEnumerable<Control> kids, bool checkBottom = true)
        {
            var bad = new List<string>(); foreach (var c in kids) { if (!c.Visible) continue; var r = c.Bounds; if (r.Left < -1 || r.Right > container.ClientSize.Width + 1 || (checkBottom && r.Bottom > container.ClientSize.Height + 1)) bad.Add((c.Text.Length > 0 ? c.Text : c.AccessibleName ?? c.GetType().Name) + "@" + r); }
            return bad.Count == 0 ? "" : where + ": " + string.Join("; ", bad);
        }

        private async void RunResumenCheck()
        {
            _selfTestDone = true; int fase = _args.ResumenFase; string tag = "fase" + fase + "-escala" + ((int)Math.Round(T.Sc * 100)).ToString(CultureInfo.InvariantCulture);
            try
            {
                Directory.CreateDirectory(_args.SelfTestDir); var paths = Paths(); string db = DbPath(); long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); SelfTestNoConfirm = true;
                Ck("escalaEmulada", true, "T.Sc=" + T.Sc.ToString(CultureInfo.InvariantCulture));
                if (fase == 1)
                {
                    BuildResumenDb(db, nowMs);
                    var ps = new ProfileStore(paths); var op = SampleProfiles.FictitiousRxOnly(); op.Id = "propio-prueba"; op.Name = "Propio de prueba"; op.Station.Callsign = "Q1TEST"; op.Station.Ssid = 1; op.Station.Symbol = new SymbolInfo { Table = "/", Code = "-" };
                    op.Station.Location = new LocationInfo { Mode = LocationMode.Fixed, Latitude = -34.9000, Longitude = -16.2000 }; ps.Save(op);
                }
                else
                {
                    // «ejecutar la limpieza sobre el historial de prueba»: la retencion vence TODO lo anterior a 1 dia respecto de dentro de 40 dias
                    using (var s = StationStore.Open(db, new StoreOptions { RetainPacketDays = 1, RetainEventDays = 1, RetainStatsDays = 1 })) { var pr = s.Prune(DateTimeOffset.UtcNow.AddDays(40)); Ck("limpiezaBorraElHistorial", pr.Receptions > 0 && s.Packets(limit: 100).Count == 0, "recepciones borradas " + pr.Receptions); }
                    Ck("historialVencidoSinRecorrido", (HistoryReader.SummaryTrack(db, FlyCall, DateTime.UtcNow.AddDays(-60)) ?? new List<TrackSample>()).Count == 0);
                }
                LoadProfiles("propio-prueba"); _set.MapShowRf = true; _set.MapShowIs = true; ApplyMapPrefs(); LoadHistory(); SetPage(Pg.Summary); Application.DoEvents(); RefreshSavedPins();
                _mapR.Refresh(); LayoutTop(); LayoutPanels(); Application.DoEvents();

                // ---- 1. APRS Station 2.0: barra superior unica con cuatro espacios, estado y herramientas; mapa a toda el area bajo la barra, sin columnas laterales
                var cl = ClientSize; double mapShare = (_pMapR.Width * (double)_pMapR.Height) / (cl.Width * (double)cl.Height);
                var topCtl = new Control[] { _title, _tabs, _txChip, _stBtn, _btnBell, _btnCfg, _btnMin, _btnMax, _btnClose };
                Ck("cuatroEspaciosEnLaBarra", _tabs.Tabs.Count == 4 && string.Join("|", _tabs.Tabs.Select(t => t.Text)) == "Mapa|Registro|Comunicaciones|Visor 3D" && _top.Parent == this && !Controls.Contains(_side) && !Controls.Contains(_bottom), string.Join("|", _tabs.Tabs.Select(t => t.Text)));
                Ck("barraSuperiorDelgada", _top.Height <= T.S(34) && _top.Dock == DockStyle.Top, "alto=" + _top.Height);
                { var bad = _top.Controls.Cast<Control>().Where(c => c.Visible && (c.Left < 0 || c.Right > _top.Width + 1 || c.Top < 0 || c.Bottom > _top.Height + 1)).Select(c => c.GetType().Name +  " "  + c.Left + "-" + c.Right + "/" + _top.Width).ToList(); Ck("barraSuperiorSinRecortes", bad.Count == 0, string.Join(";", bad) + " ventana=" + ClientSize.Width + "/" + Screen.FromControl(this).WorkingArea.Width); }
                Ck("barraUnica_todoDentro", LayoutProblems("barra", _top, topCtl, false) == "", LayoutProblems("barra", _top, topCtl, false));
                var tops = topCtl.Where(c => c.Visible).OrderBy(c => c.Left).ToList(); bool overlap = false; for (int i = 1; i < tops.Count; i++) if (tops[i].Left < tops[i - 1].Right - 1) overlap = true;
                Ck("barraUnica_sinSolapes", !overlap, string.Join(" | ", tops.Select(c => c.GetType().Name + ":" + c.Left + "-" + c.Right)));
                Ck("estadoYTxSiempreVisibles", _stBtn.Visible && _txChip.Visible && _stBtn.Width > T.S(60) && _txChip.Width > T.S(60), _stBtn.Label + " | " + _txChip.Label);
                Ck("mapaOcupaAlMenos95", mapShare >= 0.95, "mapa=" + _pMapR.Width + "x" + _pMapR.Height + " cliente=" + cl.Width + "x" + cl.Height + " (" + (mapShare * 100).ToString("0.0", CultureInfo.InvariantCulture) + " %)");
                Ck("sinColumnasLateralesPermanentes", _pMapR.Left == 0 && _pMapR.Right == _content.ClientSize.Width && !_pCard.Visible && _content.Controls.OfType<Control>().All(c => !c.Visible || c == _pMapR || c.Dock == DockStyle.None) && _pMapR.Top == 0, "mapa x=" + _pMapR.Left + ".." + _pMapR.Right);
                Ck("herramientasFlotantesDelMapa", _mapTools.Visible && _mapTools.Parent == _pMapR && _mt.All(b => b.Visible && _mapTools.ClientRectangle.Contains(b.Bounds)) && _mapStrip.Visible && _mapTools.Right < _pMapR.Width / 4 && _mapStrip.Bottom <= _pMapR.Height, "barra=" + _mapTools.Bounds);
                Ck("sinActividadNiBarraEnElMapa", !_pActR.Visible && _mapBar.Parent != _pMapR && !_pMapR.Controls.Contains(_mapBar));
                if (fase == 1) { var pm = _mapTools.Bounds; double net = (_pMapR.Width * (double)_pMapR.Height - _mapTools.Width * (double)_mapTools.Height - _mapStrip.Width * (double)_mapStrip.Height) / (cl.Width * (double)cl.Height); File.WriteAllText(Path.Combine(_args.SelfTestDir, "medicion-mapa-" + tag + ".txt"), "cliente " + cl.Width + "x" + cl.Height + " px; barra superior " + _top.Height + " px; mapa " + _pMapR.Width + "x" + _pMapR.Height + " px = " + (mapShare * 100).ToString("0.00", CultureInfo.InvariantCulture) + " % del area cliente con los paneles cerrados; descontando ademas las herramientas flotantes opacas (barra " + _mapTools.Width + "x" + _mapTools.Height + ", franja " + _mapStrip.Width + "x" + _mapStrip.Height + "): " + (net * 100).ToString("0.00", CultureInfo.InvariantCulture) + " %"); }
                if (fase == 1) ShotTo("mapa-paneles-cerrados-" + tag + ".png");
                { var sn = _rt.Snapshot(); _popStatus.Tag = null; ToggleStatus(); Application.DoEvents(); Ck("estadoSeAbreBajoDemanda", _popStatus.Visible && _popStatus.Height > T.S(200) && _popStatus.Bottom <= ClientSize.Height && _popStatus.Right <= ClientSize.Width && _grid.Rows().Count >= 5, "alto=" + _popStatus.Height + " filas=" + _grid.Rows().Count); Ck("estadoPerfilIntegrado", _stProfile.Visible && _stProfile.Parent == _popStatus && _stProfile.Items.Count == _profiles.Items.Count && _stProfile.SelectedIndex == _profiles.SelectedIndex && _stProfile.Right <= _popStatus.Width, "items=" + _stProfile.Items.Count); Ck("estadoSinTextosCortados", _grid.Rows().All(r => TextRenderer.MeasureText(r.Value, T.Ui).Width <= _grid.Width - Math.Min(T.S(150), _grid.Width * 2 / 5) - T.S(20)), string.Join(" | ", _grid.Rows().Where(r => TextRenderer.MeasureText(r.Value, T.Ui).Width > _grid.Width - Math.Min(T.S(150), _grid.Width * 2 / 5) - T.S(20)).Select(r => r.Label + "=" + r.Value))); if (fase == 1) ShotTo("mapa-estado-abierto-" + tag + ".png"); _popStatus.Close(); }
                ToggleAlerts(); Application.DoEvents(); Ck("alertasSeAbrenBajoDemanda", _popAlerts.Visible && _alTabs.Length == 3 && _popAlerts.Right <= ClientSize.Width); { int ac = _alertList.Count, lh = ac == 0 ? T.S(40) : Math.Min(ac, 6) * AlertList.RowHeight; Ck("alertasPanelSeAdaptaALaCantidad", _popAlerts.Height == T.S(8) * 2 + T.S(26) + T.S(6) + lh + T.S(6) + T.S(26), "alertas=" + ac + " alto=" + _popAlerts.Height); } if (fase == 1) ShotTo("mapa-alertas-abiertas-" + tag + ".png"); _popAlerts.Close();
                OnMapTool(1); Application.DoEvents(); Ck("capasSeAbren", _popLayers.Visible && _mapBtn.All(b => b.Visible && b.Parent == _popLayers) && _popLayers.Right <= ClientSize.Width && _popLayers.Bottom <= ClientSize.Height); Ck("capasConInterruptores", _mapBtn.All(b => b.Check == 1) && _rxBtn.All(b => b.Check == 2) && _txBtn.All(b => b.Check == 2) && _bLayerSaved.Check == 1 && _bDark.Check == 1 && _mapBtn[0].On == _set.MapShowIs && _popLayers.Height < T.S(330), "alto=" + _popLayers.Height); if (fase == 1) ShotTo("mapa-capas-abiertas-" + tag + ".png"); _popLayers.Close();
                OnMapTool(0); Application.DoEvents(); Ck("busquedaSeAbre", _popSearch.Visible && _vwText.Visible && _vwFind.Visible && _vwText.Parent == _popSearch); _popSearch.Close();
                OnMapTool(2); Application.DoEvents(); Ck("filtrosSeAbren", _popFilters.Visible && _vwSel.Visible && _vwRefresh.Visible); _popFilters.Close();
                ToggleLegend(); Application.DoEvents(); Ck("leyendaDesplegable", _popLegend.Visible && _popLegend.Bottom <= _mapStrip.Top + _pMapR.Top + T.S(40) && _popLegend.Right <= ClientSize.Width); if (fase == 1) ShotTo("mapa-leyenda-" + tag + ".png"); _popLegend.Close();
                { var clic = typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance); int abiertos = Application.OpenForms.Cast<Form>().Count(x => x.TopLevel && x.Visible); clic.Invoke(_btnCfg, new object[] { EventArgs.Empty }); Application.DoEvents();
                  Ck("engranajeAbreConfiguracionConUnClic", _page == PgX.Config && _cfg.Visible && !Popover.AnyOpen && Application.OpenForms.Cast<Form>().Count(x => x.TopLevel && x.Visible) == abiertos && _toolReturn == Pg.Summary, "pagina=" + _page + " cfg=" + _cfg.Visible + " pop=" + Popover.AnyOpen + " forms=" + abiertos + "/" + Application.OpenForms.Cast<Form>().Count(x => x.TopLevel && x.Visible) + " vuelve=" + _toolReturn);
                  clic.Invoke(_btnCfg, new object[] { EventArgs.Empty }); Application.DoEvents(); CloseTool(); Application.DoEvents(); Ck("segundoClicNoCambiaElRegreso", _page == Pg.Summary && _pMapR.Visible, "pagina=" + _page + " cfg=" + _cfg.Visible + " pop=" + Popover.AnyOpen + " forms=" + abiertos + "/" + Application.OpenForms.Cast<Form>().Count(x => x.TopLevel && x.Visible) + " vuelve=" + _toolReturn);
                  var filas = _popMore.Controls.OfType<MenuRow>().Count(); Ck("herramientasDelMapaIntactas", _mapTools.Visible && filas == 5, "filas=" + filas); }
                ShowTool(Pg.Monitor); Application.DoEvents(); Ck("diagnosticoBajoDemanda", _pMon.Visible && _toolHead.Visible && CurrentSpace == -1 && _toolReturn == Pg.Summary); CloseTool(); Application.DoEvents(); Ck("cerrarDevuelveAlEspacioAnterior", _page == Pg.Summary && _pMapR.Visible && !_toolHead.Visible && CurrentSpace == 0);
                ShowTool(PgX.Config); Application.DoEvents(); Ck("configuracionCentralizada", _cfg.Visible && _cfgNav.Items.Count == 10 && ConfigEditor != null && ConfigEditor.Visible);
                { var mal = new List<string>(); for (int c = 0; c < Cfg.Names.Length; c++) { ShowConfig(c); Application.DoEvents(); bool ok = c <= Cfg.Tx ? ConfigEditor != null && ConfigEditor.Visible && ConfigEditor.Section == c : ConfigPanel != null && ConfigPanel.Visible; if (!ok) mal.Add(Cfg.Names[c]); if (fase == 1) ShotTo("configuracion-" + c + "-" + tag + ".png"); } Ck("configuracionCategoriasEnLaMismaPantalla", mal.Count == 0, string.Join(", ", mal)); } CloseTool();
                SetSpace(Space.Log); Application.DoEvents(); Ck("espacioRegistro", _pAct.Visible && CurrentSpace == 1 && _tabs.Selected == 1); if (fase == 1) ShotTo("registro-" + tag + ".png"); if (fase == 1) RegistroChecks(fase, tag);
                if (fase == 2) Ck("comms_preferenciasGuardadasSeAplicanAlArrancar", _set.CommsPrefs.Length > 0 && _comms.Prefs == _set.CommsPrefs && _comms.Prefs.Contains("QX1HH-1:") && _comms.SelectedPeer.Length > 0, _set.CommsPrefs + " | " + _comms.Prefs); SetSpace(Space.Comms); Application.DoEvents(); Ck("espacioComunicaciones", _commsBar.Visible && _comms.Visible && !_msgs.PList.Visible && CurrentSpace == 2 && _tabs.Selected == 2); _cbLib.InvokeOnClick(); Application.DoEvents(); Ck("comunicacionesIncluyeLibro", _lb.Panel.Visible && CurrentSpace == 2); if (fase == 1) ShotTo("comunicaciones-libro-" + tag + ".png"); _cbMsg.InvokeOnClick(); Application.DoEvents(); if (fase == 1) CommsChecks(fase, tag); if (fase == 1) ShotTo("comunicaciones-" + tag + ".png");
                SetSpace(Space.Map); Application.DoEvents(); Ck("volverAlMapaConservaElContexto", _page == Pg.Summary && _pMapR.Visible && _tabs.Selected == 0);
                SetSpace(Space.View3D); Application.DoEvents(); Ck("visor3dSinContextoSeAbreConSuSelectorDeRecorridos", _tabs.Selected == 3 && _sum3d && SummaryViewer != null && SummaryViewer.Visible && !_pCard.Visible && !_v3dBar.Visible); SetSpace(Space.Map); CloseCard(); Application.DoEvents(); Ck("mapaDesdeVisor3dSinContexto", !_want3d && _tabs.Selected == 0 && _mapTools.Visible);
                if (fase == 1) ShotTo("resumen-sin-seleccion-" + tag + ".png");

                // ---- 1b. integridad de procedencia (C02/C11): una recepcion RF NO se dibuja con una posicion posterior que solo llego por APRS-IS
                {
                    var tN = DateTime.UtcNow; var rfP = Pkt.Make("Q9ATRIB-1", "APRS", "WIDE1-1", "!3430.00S/01606.00W-prueba", tN.AddMinutes(-6), "", "Q9ATRIB-1", false); rfP.Origin = "RF"; var isP = Pkt.Make("Q9ATRIB-1", "APRS", "TCPIP*,qAC,T2TEST", "!3442.00S/01618.00W-prueba", tN.AddMinutes(-1), "", "Q9ATRIB-1", false); isP.Origin = "IS";
                    _book.Add(rfP); _book.Add(isP); var stA = _book.Get("Q9ATRIB-1"); bool isOn = _set.MapShowIs, rfOn = _set.MapShowRf;
                    Ck("procedencia_posicionPorOrigen", stA != null && Math.Abs(stA.RfLat.Value - (-34.5)) < 1e-4 && Math.Abs(stA.IsLat.Value - (-34.7)) < 1e-4 && Math.Abs(stA.Lat.Value - (-34.7)) < 1e-4 && stA.PosOrigin == "IS", stA == null ? "sin estacion" : stA.RfLat + " / " + stA.IsLat + " / " + stA.Lat);
                    _set.MapShowRf = true; _set.MapShowIs = false; ApplyMapPrefs(); RefreshSummaryMap(); var pr = _mapR.PositionOf("Q9ATRIB-1");
                    Ck("procedencia_capaRfUsaLaPosicionRf", pr.HasValue && Math.Abs(pr.Value.Lat - (-34.5)) < 1e-4 && Math.Abs(pr.Value.Lon - (-16.1)) < 1e-3, pr.HasValue ? pr.Value.Lat + "," + pr.Value.Lon : "no esta en el mapa");
                    _set.MapShowRf = false; _set.MapShowIs = true; ApplyMapPrefs(); RefreshSummaryMap(); var pi = _mapR.PositionOf("Q9ATRIB-1");
                    Ck("procedencia_capaIsUsaLaPosicionIs", pi.HasValue && Math.Abs(pi.Value.Lat - (-34.7)) < 1e-4, pi.HasValue ? pi.Value.Lat + "," + pi.Value.Lon : "no esta en el mapa");
                    var stOnlyIs = Pkt.Make("Q9SOLOIS-1", "APRS", "TCPIP*,qAC,T2TEST", "!3400.00S/01600.00W-prueba", tN.AddMinutes(-2), "", "Q9SOLOIS-1", false); stOnlyIs.Origin = "IS"; var stRfNoPos = Pkt.Make("Q9SOLOIS-1", "APRS", "WIDE1-1", ">estado por RF sin posicion", tN.AddMinutes(-1), "", "Q9SOLOIS-1", false); stRfNoPos.Origin = "RF"; _book.Add(stOnlyIs); _book.Add(stRfNoPos);
                    _set.MapShowRf = true; _set.MapShowIs = false; ApplyMapPrefs(); RefreshSummaryMap();
                    Ck("procedencia_rfSinPosicionRfNoSeDibuja", !_mapR.PositionOf("Q9SOLOIS-1").HasValue && _book.Get("Q9SOLOIS-1").HeardRf, "una estacion oida por RF cuya unica posicion vino por APRS-IS no aparece en la capa RF");
                    var keyWas = _areaKey; _areaKey = "zona-pedida"; _set.MapShowIs = false; SyncIsSubscription(true);
                    Ck("capaIsOcultaNoCancelaLaZonaSuscrita", _areaKey == "zona-pedida", "ocultar la capa es solo presentacion: la zona pedida no se borra"); _areaKey = keyWas;
                    _set.MapShowIs = isOn; _set.MapShowRf = rfOn; ApplyMapPrefs(); RefreshSummaryMap();
                }
                // ---- 1c. alertas: activas, recuperadas e historicas (C09)
                {
                    int w0 = _alertWarn, e0 = _alertErr; AddAlert("warn", "Prueba2: canal degradado"); Ck("alertaActiva", _alertWarn == w0 + 1 && _alerts[0].State == 0 && _alerts[0].Level == "warn");
                    AddAlert("info", "Prueba2: canal recuperado"); Ck("alertaRecuperadaDejaDeContarComoActiva", _alertWarn == w0 && _alerts.Any(x => x.Key == "prueba2" && x.Level == "warn" && x.State == 1 && x.RecoveredAt.HasValue), "avisos activos " + _alertWarn);
                    AddAlert("error", "Prueba3: fallo antiguo", DateTime.Now.AddHours(-30)); Ck("alertaErrorActivaAlCrear", _alertErr == e0 + 1); _alAge = DateTime.MinValue; AgeAlerts(); Ck("alertaAntiguaPasaAHistorica", _alertErr == e0 && _alerts.Any(x => x.Key == "prueba3" && x.State == 2));
                    ToggleAlerts(); Application.DoEvents(); _alTabs[1].InvokeOnClick(); Application.DoEvents(); Ck("alertasRecuperadasEnElPanel", _alertList.Count >= 1 && _alTabs[1].Text.StartsWith("Recuperadas (")); _alTabs[2].InvokeOnClick(); Ck("alertasHistoricasEnElPanel", _alertList.Count >= 1); _popAlerts.Close();
                }
                // ---- 1d. vocabulario de diagnostico y aviso del medidor RX unificado con las alertas
                {
                    Ck("diagPalabrasDistintas", new[] { DiagKind.Off, DiagKind.Running, DiagKind.Recent, DiagKind.Warning, DiagKind.Failure, DiagKind.NotTested, DiagKind.Blocked }.Select(Diag.Word).Distinct().Count() == 7);
                    Ck("diagColoresDistintos", new[] { DiagKind.Running, DiagKind.Recent, DiagKind.Warning, DiagKind.Failure, DiagKind.Blocked }.Select(k => Diag.Led(k).ToArgb()).Distinct().Count() == 5 && Diag.Led(DiagKind.Blocked) != Diag.Led(DiagKind.Failure));
                    Ck("diagSinDatosNoEsAveria", Diag.RxLevel(false, -120, false) == DiagKind.NotTested && Diag.RxLevel(true, -40, false) == DiagKind.Running && Diag.RxLevel(true, -20, false) == DiagKind.Running && Diag.RxLevel(true, -2, false) == DiagKind.Warning && Diag.RxLevel(true, -30, true) == DiagKind.Warning);
                    int w0 = _alertWarn; var t0 = DateTime.UtcNow; _rxLvlWarn = false; _rxCalmSince = DateTime.MinValue;
                    EvalRxLevel(true, -40, false, t0); EvalRxLevel(false, -120, false, t0); Ck("rxNivelNormalOSinDatosNoAlerta", _alertWarn == w0 && !_rxLvlWarn);
                    EvalRxLevel(true, -0.5, true, t0); EvalRxLevel(true, -0.4, true, t0.AddSeconds(1)); EvalRxLevel(true, -2.0, false, t0.AddSeconds(2));
                    Ck("rxSaturacionAvisaUnaVezEnLasAlertas", _alertWarn == w0 + 1 && _alerts.Count(x => x.Key == "nivel rx" && x.State == 0) == 1 && _alerts.First(x => x.Key == "nivel rx").Text.Contains("saturación"), "avisos " + _alertWarn);
                    EvalRxLevel(true, -30, false, t0.AddSeconds(3)); EvalRxLevel(true, -30, false, t0.AddSeconds(10)); Ck("rxHisteresisMantieneElAvisoAntesDe20s", _rt.Running ? _alertWarn == w0 + 1 : true);
                    if (!_rt.Running) Ck("rxAvisoSeResuelveConElMotorDetenido", _alertWarn == w0 && _alerts.Any(x => x.Key == "nivel rx" && x.State == 1));
                    else { EvalRxLevel(true, -30, false, t0.AddSeconds(30)); Ck("rxAvisoSeRecuperaTras20sNormal", _alertWarn == w0 && _alerts.Any(x => x.Key == "nivel rx" && x.State == 1)); }
                }
                {   // revision visual: Monitor con el vocabulario unico y el aviso del medidor RX dentro de las alertas
                    _rxLvlWarn = false; EvalRxLevel(true, -0.5, true, DateTime.UtcNow); ToggleAlerts(); Application.DoEvents(); ShotTo("alertas-nivel-rx.png"); _popAlerts.Close();
                    SetPage(Pg.Monitor); RefreshMonitor(null); Application.DoEvents(); ShotTo("monitor-diagnostico.png"); SetPage(Pg.Summary); Application.DoEvents();
                    ResolveAlerts("nivel rx"); _rxLvlWarn = false;
                }
                // ---- 2. seleccionar una estacion en el mapa: la ficha lateral se abre
                SelectionResult sel = null;
                if (fase == 1)
                {
                    int periodIdx = _vwSel.SelectedIndex; int expiry = _set.MapExpiryMinutes;
                    Ck("estacionEnElMapa", _book.Get(FlyCall) != null && _mapR.CountOf(FlyCall) >= 0 && _book.Get(FlyCall).HeardRf && _book.Get(FlyCall).HeardIs, _book.Get(FlyCall) == null ? "no esta en memoria" : _book.Get(FlyCall).OriginText);
                    _mapR.CenterAt(FlyLat(7), FlyLon(7), 11); _mapR.Refresh(); Application.DoEvents(); var at = _mapR.ScreenOf(FlyCall);
                    Ck("marcadorVisible", at.HasValue, "centro " + _mapR.CenterLat + "," + _mapR.CenterLon + " pts=" + _mapR.PointCount);
                    if (at.HasValue) _mapR.ClickAt(Point.Round(at.Value)); Application.DoEvents();
                    Ck("seleccionarEnElMapaAbreLaFicha", _mapR.SelectedCall == FlyCall && _card.Mode == CardMode.Station && _pCard.Visible && _card.Header == FlyCall);
                    Ck("fichaCompactaPorDefecto", !_card.TrackOpen && !_card.RangeBar.Visible && _card.ButtonTrack.Visible && _pCard.Height <= T.S(420) && _card.Button3D.Visible, "alto=" + _pCard.Height + " abierta=" + _card.TrackOpen); ShotTo("mapa-ficha-compacta-" + tag + ".png");
                    _card.TrackOpen = true; Application.DoEvents(); Ck("fichaSeccionRecorridoSeDespliega", _card.RangeBar.Visible && _card.ButtonSave.Visible && _pCard.Height > T.S(420));
                    Ck("fichaFlotanteSobreElMapa", _pCard.Visible && _pCard.Bottom <= _content.ClientSize.Height && _pCard.Right <= _content.ClientSize.Width && _pCard.Left > _mapTools.Right && _pMapR.Width == _content.ClientSize.Width, "ficha=" + _pCard.Bounds + " mapa=" + _pMapR.Bounds);
                    Ck("fichaDentro", LayoutProblems("ficha", _card, _card.Controls.Cast<Control>().Where(c => c != _card.SavedList), false) == "", LayoutProblems("ficha", _card, _card.Controls.Cast<Control>(), false));
                    // recorrido: RF y APRS-IS
                    Ck("recorridoCargado", ReloadTrackNow() && _trkAll.Count == 8 && _mapR.TrackCount == 8, "muestras=" + _trkAll.Count + " mapa=" + _mapR.TrackCount);
                    SetSpace(Space.View3D); await Task.Delay(600); Application.DoEvents(); Ck("visor3dConContextoAbreElTramo", _sum3d && _tabs.Selected == 3 && !_mapTools.Visible && SegmentSamples().Count > 1, "sum3d=" + _sum3d + " tab=" + _tabs.Selected); SetSpace(Space.Map); Application.DoEvents(); Ck("mapaCierraElVisor3dYConservaLaSeleccion", !_sum3d && _mapTools.Visible && _tabs.Selected == 0 && _mapR.SelectedCall == FlyCall && _card.Mode == CardMode.Station, "sel=" + _mapR.SelectedCall);
                    Ck("recorridoProcedenciaRfYAprsIs", string.Join(",", _trkAll.Select(x => x.Medium)) == string.Join(",", FlyMedium), string.Join(",", _trkAll.Select(x => x.Medium)));
                    // regresion (autoprueba txhist, 17/11): el mismo paquete en memoria con la hora a fracciones de milisegundo de la de SQLite NO se suma otra vez
                    _isIncoming.Enqueue(new AprsIsPacket("", FlyCall, "APRS", Array.Empty<string>(), PosInfo(FlyLat(7), FlyLon(7), 52, 27, FlyAlt(7)), new DateTimeOffset(_trkAll[7].Utc.AddTicks(3), TimeSpan.Zero))); DrainPackets();
                    Ck("recorridoNoDuplicaElPaqueteEnMemoria", ReloadTrackNow() && _trkAll.Count == 8, "muestras=" + _trkAll.Count);
                    Ck("recorridoCoincideConLaBase", Enumerable.Range(0, 8).All(i => Math.Abs(_trkAll[i].Lat - FlyLat(i)) < 0.001 && Math.Abs(_trkAll[i].Lon - FlyLon(i)) < 0.001 && _trkAll[i].AltitudeM is double a && Math.Abs(a - FlyAlt(i)) < 1.5));
                    // ficha: datos
                    var rows = _card.Rows.ToDictionary(r => r.K.Length > 0 ? r.K : "#utc", r => r.V);
                    var last = _trkAll[7]; var st = _book.Get(FlyCall);
                    Ck("fichaUltimaRecepcionCompleta", rows["Últ. recepción"].StartsWith(st.LastUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture)) && rows["#utc"] == st.LastUtc.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture) + " UTC", rows["Últ. recepción"] + " | " + rows["#utc"]);
                    Ck("fichaAntiguedad", rows["Antigüedad"].StartsWith("hace "), rows["Antigüedad"]);
                    Ck("fichaDistingueRecepcionYPosicion", rows.ContainsKey("Últ. posición") && rows["Últ. posición"].Contains("(local)") && rows["Últ. posición"].Contains("vía "), rows.ContainsKey("Últ. posición") ? rows["Últ. posición"] : "sin fila");
                    Ck("fichaAccionesConIconos", new[] { _card.ButtonFollow, _card.ButtonMessage, _card.ButtonLog, _card.Button3D, _card.ButtonTrack, _card.ButtonSaved, _card.ButtonImport }.All(b => b.Visible && b.Glyph.Length > 0 && b.Width <= T.S(40) && b.Height <= T.S(40)));
                    Ck("fichaOrigen", rows["Origen"] == "RF + APRS-IS", rows["Origen"]);
                    Ck("fichaVelocidadRumboAltitud", rows["Velocidad"].StartsWith("27 kn") && rows["Rumbo"] == "52°" && rows["Altitud"].Contains("800"), rows["Velocidad"] + " | " + rows["Rumbo"] + " | " + rows["Altitud"]);
                    _incoming.Enqueue(new RfPacket("CX9LIBRE-1>APRS:>sin posicion", "CX9LIBRE-1", "APRS", new List<string> { "WIDE1-1" }, ">sin posicion", DateTimeOffset.UtcNow, "RF")); DrainPackets();
                    var noPos = InfoFor("CX9LIBRE-1"); Ck("datoAusenteSeMuestraComoNoInformado", noPos.SpeedKnots == null && noPos.AltitudeM == null && noPos.CourseDeg == null);
                    int flowsBefore = _mapR.FlowCount;
                    Ck("animacionesYEnlacesSoloDeRfPropia", !_mapR.Flows.Any(f => f.Call == "CX2OTRO-1") && _mapR.ConfirmFlows == 0 && _mapR.Flows.All(f => !f.Tx) && !_mapR.Animating, "enlaces=" + _mapR.FlowCount + " confirmados=" + _mapR.ConfirmFlows);
                    // tramo: el periodo de los marcadores no cambia
                    _card.ChooseSegment(2, 5); Application.DoEvents(); _mapR.Refresh();
                    Ck("tramoElegido2D", _mapR.TrackSegmentFrom == 2 && _mapR.TrackSegmentTo == 5 && _card.SegCount == 4 && _mapR.TrackSegmentPoints.Count == 4, _card.SegmentSummary);
                    Ck("tramoNoCambiaElPeriodoDeMarcadores", _vwSel.SelectedIndex == periodIdx && _set.MapExpiryMinutes == expiry);
                    Ck("tramoMuestraProcedenciaYAltitud", _card.SegmentSummary.Contains("RF") && _card.SegmentSummary.Contains("APRS-IS") && _card.SegmentSummary.Contains("altitud"), _card.SegmentSummary);
                    _card.ChoosePeriod(4); Application.DoEvents(); Ck("periodo15min", _card.SegCount == 3 && _card.SegTo == 7 && _mapR.TrackSegmentFrom == 5 && _vwSel.SelectedIndex == periodIdx, "n=" + _card.SegCount + " desde=" + _card.SegFrom);
                    _card.ChoosePeriod(0); Application.DoEvents(); Ck("periodoTodo", _card.SegCount == 8 && _mapR.TrackSegmentFrom == -1);
                    var rb = _card.RangeBar; float xFrom = rb.ThumbX(false), xTo = rb.ThumbX(true); Ck("selectorDeTramoConTiradores", rb.Count == 8 && xTo > xFrom);
                    // arrastre real del tirador «desde» hasta la posicion 3
                    float x3 = (float)(rb.Width > 0 ? rb.ThumbX(false) : 0); int pad = T.S(10); double span = (rb.TimeAt(7) - rb.TimeAt(0)).TotalSeconds; float target = pad + (float)((rb.TimeAt(3) - rb.TimeAt(0)).TotalSeconds / span) * (rb.Width - 2 * pad);
                    var mm = typeof(Control).GetMethod("OnMouseDown", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    mm.Invoke(rb, new object[] { new MouseEventArgs(MouseButtons.Left, 1, (int)xFrom + 1, 5, 0) }); typeof(Control).GetMethod("OnMouseMove", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(rb, new object[] { new MouseEventArgs(MouseButtons.Left, 0, (int)target, 5, 0) });
                    typeof(Control).GetMethod("OnMouseUp", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(rb, new object[] { new MouseEventArgs(MouseButtons.Left, 1, (int)target, 5, 0) }); Application.DoEvents();
                    Ck("arrastreDelTiradorMueveElTramo", rb.From == 3 && _mapR.TrackSegmentFrom == 3 && _card.PeriodIndex == 5, "from=" + rb.From + " periodo=" + _card.PeriodIndex);
                    _card.ChooseSegment(2, 5); Application.DoEvents();
                    var seg = SegmentSamples(); var seg2d = _mapR.TrackSegmentPoints;
                    Ck("tramo2DIgualAlTramoElegido", seg.Count == 4 && seg2d.Count == 4 && Enumerable.Range(0, 4).All(i => Math.Abs(seg2d[i].Lat - seg[i].Lat) < 1e-9 && Math.Abs(seg2d[i].Lon - seg[i].Lon) < 1e-9 && Math.Abs(seg[i].Lat - FlyLat(i + 2)) < 0.001));
                    _mapR.Refresh(); ShotTo("resumen-recorrido-" + tag + ".png");
                    sel = new SelectionResult { Segment = seg };

                    // ---- 3. el MISMO tramo en el visor 3D existente
                    Ck("visor3dSinAbrir", !SummaryIn3D); _card.Button3D.PerformClickCompat(); Application.DoEvents();
                    Ck("visor3dAbre", SummaryIn3D && SummaryViewer != null && SummaryViewer.Visible && !_mapR.Visible && !_v3dBar.Visible && SummaryViewer.Width * SummaryViewer.Height >= 0.95 * _pMapR.ClientSize.Width * _pMapR.ClientSize.Height);
                    var v = SummaryViewer; Ck("visor3dRecibeElMismoTramo", v.LastCall == FlyCall && v.LastSamples.Count == 4 && Enumerable.Range(0, 4).All(i => v.LastSamples[i] == seg[i]), "n=" + v.LastSamples.Count);
                    bool rt = Viewer3DControl.RuntimeAvailable(); Ck("webview2Disponible", rt);
                    if (rt)
                    {
                        for (int i = 0; i < 300 && !v.IsReady && v.LastError.Length == 0; i++) await Task.Delay(100);
                        Ck("visor3dListo", v.IsReady, v.LastError);
                        if (v.IsReady)
                        {
                            var stt = default(System.Text.Json.JsonElement); bool got = false;
                            for (int i = 0; i < 80 && !got; i++) { await Task.Delay(250); string raw = await v.EvalAsync("JSON.stringify(window.viewerApi ? window.viewerApi.state() : null)"); if (raw != null && raw != "null") { try { string inner = System.Text.Json.JsonSerializer.Deserialize<string>(raw); if (inner != null && inner != "null") { stt = System.Text.Json.JsonDocument.Parse(inner).RootElement.Clone(); got = stt.ValueKind == System.Text.Json.JsonValueKind.Object && V3d(stt, "samples") == 4; } } catch (Exception) { } } }
                            Ck("visor3dPaginaTieneLosMismosPuntos", got && V3d(stt, "samples") == 4 && V3d(stt, "firstT") == UnixMs(seg[0].Utc) && V3d(stt, "lastT") == UnixMs(seg[3].Utc) && V3s(stt, "call") == FlyCall, got ? "samples=" + V3d(stt, "samples") + " first=" + V3d(stt, "firstT") + " last=" + V3d(stt, "lastT") : "sin estado");
                            Ck("visor3dContadoresSeparados", got && V3d(stt, "counts.original") == 4 && V3d(stt, "counts.representable") == 4 && V3d(stt, "counts.instants") == 4 && V3d(stt, "counts.invalid") == 0);
                            Ck("visor3dPanelesDentroDeLaVentana", got && V3b(stt, "ui.infoVisible") && V3b(stt, "area.ok"), got ? V3s(stt, "area.overlaps") + " fuera=" + V3s(stt, "area.outside") : "");
                            Ck("visor3dSinErroresDePagina", got && stt.GetProperty("errors").GetArrayLength() == 0 && !V3b(stt, "renderError"), got ? stt.GetProperty("errors").ToString() : "");
                            Ck("visor3dSinSalidaARed", v.BlockedRequests == 0, "bloqueadas=" + v.BlockedRequests);
                            // Registro <-> Visor 3D
                            LocateIn3D(FlyCall, UnixMs(seg[2].Utc) + 1500); await Task.Delay(1500); var lo3 = await Page3d(v, "JSON.stringify(window.viewerApi.state())");
                            Ck("registroAlVisor3d_ubicaLaObservacionMasCercana", lo3.HasValue && V3d(lo3.Value, "selIdx") == 2 && _tabs.Selected == 3, lo3.HasValue ? "sel=" + V3d(lo3.Value, "selIdx") : "sin estado");
                            await Page3d(v, "(window.chrome.webview.postMessage({ type: 'locate-registry', call: '" + FlyCall + "', t: " + UnixMs(seg[2].Utc).ToString(CultureInfo.InvariantCulture) + " }), 'null')"); await Task.Delay(900); Application.DoEvents();
                            Ck("visor3dAlRegistro_abreElRegistroConElIndicativo", _tabs.Selected == 1 && _reg.CurrentFilter.Call == FlyCall, "pestana=" + _tabs.Selected + " filtro=" + _reg.CurrentFilter.Call);
                            _reg.ClearFilterForTest(); SetSpace(Space.View3D); await Task.Delay(600); Application.DoEvents();
                            await Page3d(v, "(window.chrome.webview.postMessage({ type: 'back-to-map' }), 'null')"); await Task.Delay(600); Application.DoEvents();
                            Ck("visor3dAlMapa_conservaLaEstacionSeleccionada", !SummaryIn3D && _mapR.Visible && _tabs.Selected == 0 && _mapR.SelectedCall == FlyCall, "estacion=" + _mapR.SelectedCall);
                            OpenSegmentIn3DForTest(); Application.DoEvents(); v = SummaryViewer; for (int i = 0; i < 120 && !(await Wait3dQuick(v, 4)); i++) await Task.Delay(100);
                            // cada camara: no reinicia el recorrido ni cambia el instante
                            var camT0 = await Page3d(v, "(window.viewerApi.seekFraction(0.5), window.viewerApi.pause(), window.viewerApi.render(), JSON.stringify({ t: window.viewerApi.state().tDisp, f: window.viewerApi.state().cur.frame }))");
                            foreach (var cm in new[] { "free", "overview", "top", "oblique", "follow" })
                            {
                                var cs = await Page3d(v, "(window.viewerApi.setCamera('" + cm + "'), JSON.stringify({ m: window.viewerApi.state().camMode, t: window.viewerApi.state().tDisp, f: window.viewerApi.state().cur.frame, e: window.viewerApi.state().errors.length }))");
                                Ck("visor3dCamara_" + cm + "_noAlteraElInstante", cs.HasValue && V3s(cs.Value, "m") == cm && V3d(cs.Value, "t") == V3d(camT0.Value, "t") && V3d(cs.Value, "f") == V3d(camT0.Value, "f") && V3d(cs.Value, "e") == 0, cs.HasValue ? cs.Value.ToString() : "sin estado");
                            }
                            // reproduccion: avanzar, retroceder, reiniciar, velocidad y reproducir
                            var pn = await Page3d(v, "(window.viewerApi.seekFraction(0), window.viewerApi.seekIdx(2), window.viewerApi.render(), JSON.stringify(window.viewerApi.state().cur.frame))"); Ck("visor3dReproduccion_irAUnaObservacion", pn.HasValue && V3d(pn.Value, "") == 2 || pn.HasValue && pn.Value.ToString() == "2");
                            var ps = await Page3d(v, "(window.viewerApi.setSpeed(16), window.viewerApi.seekFraction(0), window.viewerApi.play(), 'null')"); await Task.Delay(1200);
                            var pl = await Page3d(v, "JSON.stringify(window.viewerApi.state().playback)"); Ck("visor3dReproduccion_avanzaYRespetaLaVelocidad", pl.HasValue && V3s(pl.Value, "playing") == "True" && V3d(pl.Value, "speed") >= 16 && V3d(pl.Value, "offsetMs") > 0, pl.HasValue ? pl.Value.ToString() : "");
                            await Page3d(v, "(window.viewerApi.pause(), 'null')");
                            // paneles y listas
                            var ui = await Page3d(v, "(window.viewerApi.toggleCharts(true), window.viewerApi.togglePanel('telemetry', 'telCollapsed'), JSON.stringify(window.viewerApi.state().ui))");
                            Ck("visor3dPaneles_plegablesYGraficosBajoDemanda", ui.HasValue && V3b(ui.Value, "telCollapsed") && V3d(ui.Value, "tracksListed") >= 0, ui.HasValue ? ui.Value.ToString() : "");
                            await Page3d(v, "(window.viewerApi.togglePanel('telemetry', 'telCollapsed'), window.viewerApi.toggleCharts(false), 'null')");
                            var ar = await Page3d(v, "JSON.stringify(window.viewerApi.state().area)"); Ck("visor3dSinSolapesTrasUsarLosPaneles", ar.HasValue && V3b(ar.Value, "ok"), ar.HasValue ? V3s(ar.Value, "overlaps") : "");
                            await Task.Delay(1500); Ck("capturaDelVisor3d", await v.CaptureAsync(Path.Combine(_args.SelfTestDir, "resumen-3d-" + tag + ".png")));
                        }
                    }
                    // cambiar el tramo con el 3D abierto lo recarga con el nuevo
                    _card.ChooseSegment(0, 6); Application.DoEvents(); Ck("visor3dSigueElTramo", v.LastSamples.Count == 7 && v.LastSamples[6] == _trkAll[6]);
                    _card.ChooseSegment(2, 5); Application.DoEvents(); CloseSummary3D(); Application.DoEvents(); Ck("volverAlMapa2D", !SummaryIn3D && _mapR.Visible && !v.Visible);

                    // ---- 4. guardar sin vencimiento
                    Ck("guardarHabilitado", _card.SaveEnabled && _savedCount == 0);
                    bool saved = SaveSegment_(); long id = LastSavedId; Application.DoEvents(); Ck("guardadoConfirmaEnLaFicha", _card.SaveButtonText.Contains("Guardado sin vencimiento"), _card.SaveButtonText); _mapR.Refresh(); ShotTo("resumen-guardado-confirmado-" + tag + ".png");
                    Ck("guardado", saved && id > 0 && _savedCount == 1 && SavedButtonText == "Guardados (1)" && _mapR.SavedPinCount == 1, "id=" + id + " boton=" + SavedButtonText);
                    using (var chk = new SavedTrackStore(SavedTrackStore.PathFor(db)))
                    {
                        var g = chk.Get(id); var pts = chk.Points(id);
                        Ck("guardadoConservaPuntosHorasAltitudProcedencia", g != null && pts.Count == 4 && Enumerable.Range(0, 4).All(i => pts[i].Utc == seg[i].Utc && pts[i].Lat == seg[i].Lat && pts[i].Lon == seg[i].Lon && pts[i].AltitudeM == seg[i].AltitudeM && pts[i].Medium == seg[i].Medium && pts[i].SpeedKnots == seg[i].SpeedKnots && pts[i].CourseDeg == seg[i].CourseDeg));
                        Ck("guardadoAnclaYProcedencia", g != null && Math.Abs(g.Lat - seg[3].Lat) < 1e-9 && g.RfPoints + g.IsPoints + g.BothPoints == 4 && g.MinAltM is double mn && Math.Abs(mn - seg[0].AltitudeM.Value) < 1e-9, g == null ? "" : g.RfPoints + "/" + g.IsPoints + "/" + g.BothPoints);
                    }
                    Ck("seleccionarTramoYGuardarNoAgregaEnlaces", _mapR.FlowCount == flowsBefore && _mapR.ConfirmFlows == 0 && !_mapR.Animating, "antes=" + flowsBefore + " ahora=" + _mapR.FlowCount);
                    Ck("guardarDosVecesNoDuplica", SaveSegment_() && _savedCount == 1);
                    Ck("guardadoEnLaFicha", _card.ButtonSaved.Text == "Guardados (1)" && _card.SaveButtonText.Contains("Ya estaba guardado"), _card.SaveButtonText);
                    // Guardados lista
                    ClickSavedButton(); Application.DoEvents(); Ck("guardadosLista", _card.Mode == CardMode.List && _card.ListCount == 1 && _card.SavedList.Items.Count == 1 && _pCard.Visible);
                    ShotTo("resumen-guardados-" + tag + ".png");
                    // el guardado se ve en el mapa general y se abre desde alli
                    CloseCardForTest(); Application.DoEvents(); Ck("sinSeleccionSinFicha", _card.Mode == CardMode.None && !_pCard.Visible && _mapR.TrackCount == 0);
                    _mapR.CenterAt(seg[3].Lat, seg[3].Lon, 9); _mapR.Refresh(); Application.DoEvents(); var pin = _mapR.ScreenOfSaved(id); Ck("guardadoVisibleEnElMapaGeneral", pin.HasValue && _mapR.LayerSaved);
                    if (pin.HasValue) _mapR.ClickAt(new Point((int)pin.Value.X, (int)pin.Value.Y - T.S(8))); Application.DoEvents();
                    Ck("guardadoSeAbreDesdeElMapa", _card.Mode == CardMode.Saved && SavedOpenId == id && _mapR.TrackCount == 4 && _mapR.SelectedSavedId == id, "modo=" + _card.Mode + " track=" + _mapR.TrackCount);
                    Ck("guardadoDibujaSuRecorrido", Enumerable.Range(0, 4).All(i => Math.Abs(_mapR.Track[i].Lat - seg[i].Lat) < 1e-9 && Math.Abs(_mapR.Track[i].Lon - seg[i].Lon) < 1e-9));
                    _mapR.Refresh(); ShotTo("resumen-guardado-abierto-" + tag + ".png");
                    Ck("fichaGuardadoSinVencimiento", _card.Rows.Any(r => r.K == "Vence" && r.V.Contains("nunca")) && _card.ButtonDelete.Visible && _card.Button3D.Visible);
                    CloseCardForTest();
                    // ---- receptores confirmados del guardado (RC24): posicion con su calidad y fecha; sin posicion no hay enlace ni distancia
                    {
                        long rxId = 0; var rxBase = seg[0].Utc; long rms = new DateTimeOffset(DateTime.SpecifyKind(rxBase, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
                        var lks = new List<RxLink> {
                            new RxLink(RxLink.Igate, "QX9OPZ-1", "iGate documentado por «qAR»", seg[0].Lat - 0.30, seg[0].Lon + 0.20, ReceiverFix.Describe(ReceiverFix.Historical, rms + 600_000), ReceiverFix.Historical, rms + 600_000),
                            new RxLink(RxLink.Igate, "QX9WZA-1", "iGate documentado por «qAO»", seg[0].Lat + 0.40, seg[0].Lon - 0.10, ReceiverFix.Describe(ReceiverFix.After, rms + 3 * 86_400_000L), ReceiverFix.After, rms + 3 * 86_400_000L),
                            new RxLink(RxLink.Igate, "QX9UVU-1", "iGate documentado por «qAO»"), new RxLink(RxLink.Digi, "QX9KPN-2", "salto por digipeater declarado") };
                        var rxOff = new[] { 0, 90, 210, 300, 1200 }; var rxs = Enumerable.Range(0, 5).Select(i => new TrackSample(rxBase.AddSeconds(rxOff[i]), seg[0].Lat + i * 0.01, seg[0].Lon + i * 0.01, null, null, 100 + i, "", "db", "IS", "QX9KPN-2*,WIDE2-1,qAR,QX9OPZ-1", "QX9OPZ-1", seg[0].Lat - 0.30, seg[0].Lon + 0.20, "", lks)).ToList();
                        using (var rst = new SavedTrackStore(SavedTrackStore.PathFor(db))) rxId = rst.Save("QX9YEA-9", rxs, "receptores", DateTime.UtcNow, out _);
                        RefreshSavedPins(); OpenSaved(rxId); Application.DoEvents();
                        string RowV(string k) => _card.Rows.FirstOrDefault(r => r.K == k).V ?? "";
                        Ck("receptoresResumenEnLaFicha", RowV("Receptores").Contains("4 confirmados") && RowV("Receptores").Contains("2 con posición"), RowV("Receptores"));
                        string After(string k, int n) { var rows = _card.Rows.ToList(); int i = rows.FindIndex(r => r.K == k); return i < 0 ? "" : string.Join(" | ", rows.Skip(i).Take(n).Select(r => r.V)); }
                        Ck("receptorHistoricoConPosicionYDistancia", After("QX9OPZ-1", 3).StartsWith("iGate · 5 observaciones") && After("QX9OPZ-1", 3).Contains("histórica") && After("QX9OPZ-1", 4).Contains("distancia"), After("QX9OPZ-1", 3));
                        Ck("receptorPosteriorSeRotulaConFecha", After("QX9WZA-1", 3).Contains("referencia posterior") && After("QX9WZA-1", 3).Contains("registrada") && After("QX9WZA-1", 3).Contains("UTC") && After("QX9WZA-1", 4).Contains("distancia"), After("QX9WZA-1", 3));
                        Ck("receptorSinPosicionNoDibujaNiMide", After("QX9UVU-1", 2).Contains("sin posición conocida: sin enlace ni distancia") && !After("QX9UVU-1", 2).Contains("distancia "), After("QX9UVU-1", 2));
                        Ck("digipeaterSinPosicionNoSeInventa", After("QX9KPN-2", 2).StartsWith("digipeater") && After("QX9KPN-2", 2).Contains("sin posición conocida"), After("QX9KPN-2", 2));
                        Ck("receptoresNoModificanLosPuntosGuardados", _trkAll.Count == 5 && _trkAll.All(x => x.Links!.Count(l => l.HasPos) == 2), "puntos " + _trkAll.Count);
                        ShotTo("resumen-receptores-" + tag + ".png");
                        Ck("visor3dRecibePosicionCalidadYFechaDeReceptores", System.Text.Json.JsonSerializer.Serialize(Viewer3DControl.SampleOf(_trkAll[0])).Contains("\"posKind\":\"posterior\"") && System.Text.Json.JsonSerializer.Serialize(Viewer3DControl.SampleOf(_trkAll[0])).Contains("\"posAtMs\":"));
                        if (Viewer3DControl.RuntimeAvailable())
                        {
                            OpenSegmentIn3DForTest(); Application.DoEvents(); var rv = SummaryViewer; for (int i = 0; i < 120 && !(await Wait3dQuick(rv, 5)); i++) await Task.Delay(100);
                            if (rv != null && rv.IsReady)
                            {
                                await Task.Delay(1500); var ap = await Page3d(rv, "JSON.stringify(window.viewerApi.state())");
                                Ck("visor3dApreRecorridoCompletoEnPausa", ap.HasValue && V3s(ap.Value, "camMode") == "overview" && !V3b(ap.Value, "playing") && V3b(ap.Value, "atEnd") && V3s(ap.Value, "mode") == "reproduccion", ap.HasValue ? V3s(ap.Value, "camMode") + " playing=" + V3b(ap.Value, "playing") + " atEnd=" + V3b(ap.Value, "atEnd") : "");
                                Ck("visor3dApreEnPerspectivaOblicua", ap.HasValue && V3d(ap.Value, "camEl") > 15 && V3d(ap.Value, "camEl") < 45, ap.HasValue ? "elevacion " + V3d(ap.Value, "camEl").ToString("0.0", CultureInfo.InvariantCulture) : "");
                                Ck("visor3dIntervaloSinDatosNoSeUne", ap.HasValue && V3d(ap.Value, "segGaps") == 1 && V3d(ap.Value, "segDrawn") == V3d(ap.Value, "segTotal") - V3d(ap.Value, "segGaps"), ap.HasValue ? "huecos " + V3d(ap.Value, "segGaps") + " dibujados " + V3d(ap.Value, "segDrawn") + " de " + V3d(ap.Value, "segTotal") : "");
                                Ck("visor3dTramoSinObservacionesIntermediasEsDiscontinuo", ap.HasValue && V3d(ap.Value, "segDash") >= 1, ap.HasValue ? "discontinuos " + V3d(ap.Value, "segDash") : "");
                                Ck("visor3dGrosorPorDefecto", ap.HasValue && Math.Abs(V3d(ap.Value, "pathW") - 3.4) < 0.01);
                                Ck("capturaVisor3dApertura", await rv.CaptureAsync(Path.Combine(_args.SelfTestDir, "resumen-3d-apertura-" + tag + ".png")));
                                var gw = await Page3d(rv, "(window.viewerApi.setPathWidth(7), JSON.stringify(window.viewerApi.state()))"); await Task.Delay(700);
                                Ck("visor3dGrosorConfigurable", gw.HasValue && Math.Abs(V3d(gw.Value, "pathW") - 7) < 0.01); Ck("capturaVisor3dTrayectoGrueso", await rv.CaptureAsync(Path.Combine(_args.SelfTestDir, "resumen-3d-trayecto-grueso-" + tag + ".png")));
                                await Page3d(rv, "(window.viewerApi.setPathWidth(3.4), 'null')");
                                var rx3 = await Page3d(rv, "(window.viewerApi.selectObs(2), JSON.stringify({ title: document.getElementById('rxTitle').textContent, rows: Array.from(document.querySelectorAll('#rxBody .rxRow')).map(r => r.textContent) }))");
                                string rowsTxt = rx3.HasValue ? string.Join(" | ", rx3.Value.GetProperty("rows").EnumerateArray().Select(x => x.GetString())) : "";
                                Ck("visor3dListaReceptoresConCalidad", rx3.HasValue && V3s(rx3.Value, "title") == "Recepciones (4)" && rowsTxt.Contains("QX9OPZ-1") && rowsTxt.Contains("histórica") && rowsTxt.Contains(" km") && rowsTxt.Contains("QX9WZA-1") && rowsTxt.Contains("ref. posterior") && rowsTxt.Contains("QX9UVU-1") && rowsTxt.Contains("sin posición"), rowsTxt);
                                await Task.Delay(1200); Ck("capturaVisor3dReceptores", await rv.CaptureAsync(Path.Combine(_args.SelfTestDir, "resumen-3d-receptores-" + tag + ".png")));
                            }
                            CloseSummary3D(); Application.DoEvents();
                            // un vuelo ficticio con altura: se abre completo, encuadrado, en pausa y en perspectiva oblicua; un tramo con menos observaciones (discontinuo) y un intervalo sin datos (sin linea)
                            long gloId; var gt0 = rxBase;
                            var glo = Enumerable.Range(0, 40).Select(i => { double f = i / 39.0, alt = f < 0.55 ? 30000 * Math.Sin(f / 0.55 * Math.PI / 2) : 30000 * (1 - (f - 0.55) / 0.45) + 300; return new TrackSample(gt0.AddSeconds(60 * i + (i >= 15 ? 60 : 0) + (i >= 25 ? 900 : 0)), -34.6 + f * 0.55, -16.0 + f * 0.9, null, null, alt, "", "db", "IS", "", "", null, null, "", null); }).ToList();
                            using (var gs = new SavedTrackStore(SavedTrackStore.PathFor(db))) gloId = gs.Save("QX9NSV-1", glo, "Globo de prueba", DateTime.UtcNow, out _);
                            RefreshSavedPins(); OpenSaved(gloId); Application.DoEvents(); OpenSegmentIn3DForTest(); Application.DoEvents(); var gv = SummaryViewer; for (int i = 0; i < 120 && !(await Wait3dQuick(gv, 40)); i++) await Task.Delay(100);
                            if (gv != null && gv.IsReady)
                            {
                                await Task.Delay(2500); var gs0 = await Page3d(gv, "JSON.stringify(window.viewerApi.state())");
                                Ck("vueloAbreCompletoEnPausaYOblicuo", gs0.HasValue && V3s(gs0.Value, "camMode") == "overview" && !V3b(gs0.Value, "playing") && V3b(gs0.Value, "atEnd") && V3d(gs0.Value, "camEl") > 15 && V3d(gs0.Value, "camEl") < 45, gs0.HasValue ? V3s(gs0.Value, "camMode") + " el=" + V3d(gs0.Value, "camEl").ToString("0", CultureInfo.InvariantCulture) : "");
                                Ck("vueloSinUnionEnElIntervaloSinDatos", gs0.HasValue && V3d(gs0.Value, "segGaps") == 1 && V3d(gs0.Value, "segDrawn") == V3d(gs0.Value, "segTotal") - 1 && V3d(gs0.Value, "segDash") >= 1, gs0.HasValue ? "huecos " + V3d(gs0.Value, "segGaps") + " dibujados " + V3d(gs0.Value, "segDrawn") + "/" + V3d(gs0.Value, "segTotal") + " discontinuos " + V3d(gs0.Value, "segDash") : "");
                                Ck("capturaVisor3dVueloApertura", await gv.CaptureAsync(Path.Combine(_args.SelfTestDir, "resumen-3d-vuelo-apertura-" + tag + ".png")));
                            }
                            CloseSummary3D(); Application.DoEvents(); using (var gs2 = new SavedTrackStore(SavedTrackStore.PathFor(db))) gs2.Delete(gloId); RefreshSavedPins();
                        }
                        // con COPIAS de los datos reales (APRSSTATION_RX_REAL_DIR: station.db, guardados.db y monitor.db copiados): la ficha del primer guardado real, sin tocar los originales
                        string realDir = Environment.GetEnvironmentVariable("APRSSTATION_RX_REAL_DIR");
                        if (!string.IsNullOrEmpty(realDir) && File.Exists(Path.Combine(realDir, "guardados.db")))
                        {
                            long realId; List<TrackSample> rp;
                            using (var rs = new SavedTrackStore(Path.Combine(realDir, "guardados.db"))) rp = rs.Points(rs.List().OrderBy(x => x.Id).First().Id);
                            try { File.Copy(Path.Combine(realDir, "monitor.db"), MonitorStore.PathFor(db), true); } catch (Exception) { }
                            using (var ws = new SavedTrackStore(SavedTrackStore.PathFor(db))) realId = ws.Save("QX1KWO-11", rp, "copia del guardado real", DateTime.UtcNow, out _);
                            RefreshSavedPins(); OpenSaved(realId); Application.DoEvents();
                            string RealAfter(string k, int n) { var rows = _card.Rows.ToList(); int i = rows.FindIndex(r => r.K == k); return i < 0 ? "" : string.Join(" | ", rows.Skip(i).Take(n).Select(r => r.V)); }
                            Ck("real_receptoresCX2TG1_conPosicionDeReferenciaYDistancia", RealAfter("QX2AN-1", 4).Contains("-34.4778, -14.3420") && RealAfter("QX2AN-1", 4).Contains("referencia") && RealAfter("QX2AN-1", 4).Contains("registrada 15/11/2026 16:39 UTC") && RealAfter("QX2AN-1", 4).Contains("distancia"), RealAfter("QX2AN-1", 4));
                            Ck("real_receptoresCX7FH1YCX8AF8_conPosicionDeReferencia", RealAfter("QX7MO-1", 4).Contains("-34.3725, -17.7360") && RealAfter("QX8HM-8", 4).Contains("-34.8558, -16.1667") && RealAfter("QX8HM-8", 4).Contains("distancia"), RealAfter("QX7MO-1", 4) + " // " + RealAfter("QX8HM-8", 4));
                            Ck("real_puntosGuardadosIntactos", _trkAll.Count == rp.Count && _trkAll.Zip(rp, (x, y) => x.Utc == y.Utc && x.Lat == y.Lat && x.Lon == y.Lon && x.Comment == y.Comment).All(x => x), "puntos " + _trkAll.Count);
                            _mapR.Refresh(); ShotTo("resumen-receptores-real-" + tag + ".png");
                            using (var rst3 = new SavedTrackStore(SavedTrackStore.PathFor(db))) rst3.Delete(realId);
                        }
                        using (var rst2 = new SavedTrackStore(SavedTrackStore.PathFor(db))) rst2.Delete(rxId);
                        CloseCardForTest(); RefreshSavedPins(); Application.DoEvents();
                    }
                    // ---- recorridos 2D (RC25): nombre completo, un solo cierre, lista a su altura y recorrido aislado
                    {
                        const string Largo = "Recorrido de prueba con un nombre largo que debe verse completo en la ficha, en la lista y en el mapa";
                        var loff = new[] { 0, 40, 80, 200, 240, 280, 1300 }; var lsmp = Enumerable.Range(0, 7).Select(i => new TrackSample(seg[0].Utc.AddSeconds(loff[i]), seg[0].Lat + i * 0.01, seg[0].Lon + i * 0.012, null, null, 100 + i, "", "db", "IS", "", "", null, null, "", null)).ToList();
                        long lonId; using (var ls = new SavedTrackStore(SavedTrackStore.PathFor(db))) lonId = ls.Save("QX9SVU-1", lsmp, Largo, DateTime.UtcNow, out _);
                        RefreshSavedPins(); OpenSaved(lonId); Application.DoEvents(); _mapR.Refresh(); Application.DoEvents();
                        Ck("fichaGuardadoMuestraElNombreCompletoEnVariasLineas", _card.Mode == CardMode.Saved && _card.SavedHeadLinesForTest >= 2, "lineas " + _card.SavedHeadLinesForTest);
                        Ck("fichaGuardadoOfreceAislarElRecorrido", _card.ButtonIsolate.Visible && _card.ButtonIsolate.Text == "Aislar este recorrido" && !IsolateForTest);
                        var kinds2 = MapView.SegmentKinds(lsmp.Select(x => x.Utc).ToList());
                        Ck("recorrido2dSinUnirIntervaloSinDatosYTramoDirectoDiscontinuo", kinds2.SequenceEqual(new[] { 0, 0, 1, 0, 0, 2 }), string.Join(",", kinds2));
                        Ck("recorrido2dSinHorasSeDibujaComoSiempre", MapView.SegmentKinds(new List<DateTime>()).Length == 0 && MapView.SegmentKinds(new List<DateTime> { DateTime.UtcNow }).Length == 0);
                        int w0 = _set.MapTrackWidth; _bTrackW.PerformClickCompat(); Application.DoEvents();
                        Ck("recorrido2dGrosorConfigurableYRecordado", _set.MapTrackWidth == (w0 + 1) % 4 && _mapR.TrackWidthIndex == _set.MapTrackWidth && _bTrackW.Text.StartsWith("Grosor del recorrido: "), _bTrackW.Text);
                        _bTrackW.PerformClickCompat(); _bTrackW.PerformClickCompat(); Application.DoEvents(); _mapR.TrackWidthIndex = 3; _mapR.Refresh(); Application.DoEvents(); ShotTo("resumen-recorrido-2d-grueso-" + tag + ".png"); _mapR.TrackWidthIndex = _set.MapTrackWidth; _mapR.Refresh();
                        ShotTo("resumen-guardado-nombre-completo-" + tag + ".png");
                        _card.ButtonIsolate.PerformClickCompat(); Application.DoEvents(); _mapR.Refresh(); Application.DoEvents();
                        Ck("aislarRecorridoOcultaLaActividadActual", IsolateForTest && _card.ButtonIsolate.Text == "Mostrar toda la actividad" && _mapR.Isolate && _mapR.TrackCount == 7, "texto " + _card.ButtonIsolate.Text);
                        ShotTo("resumen-recorrido-aislado-" + tag + ".png");
                        _card.ButtonIsolate.PerformClickCompat(); Application.DoEvents();
                        Ck("volverAMostrarTodaLaActividad", !IsolateForTest && _card.ButtonIsolate.Text == "Aislar este recorrido");
                        _card.ButtonIsolate.PerformClickCompat(); Application.DoEvents(); ClickSavedButton(); Application.DoEvents();
                        Ck("alAbrirLaListaSeRestauraLaActividad", !IsolateForTest && _card.Mode == CardMode.List);
                        Ck("listaConUnSoloCierre", _card.ButtonClose.Visible && !_card.ButtonBack.Visible, "cierre " + _card.ButtonClose.Visible + " volver " + _card.ButtonBack.Visible);
                        Ck("listaConAlturaSegunElContenido", _pCard.Height <= Math.Max(T.S(200), _card.ListWantedHeight) + 2 && _pCard.Height >= Math.Min(T.S(200), _card.ListWantedHeight), "alto " + _pCard.Height + " pedido " + _card.ListWantedHeight);
                        ShotTo("resumen-guardados-lista-" + tag + ".png");
                        using (var ls2 = new SavedTrackStore(SavedTrackStore.PathFor(db))) ls2.Delete(lonId);
                        CloseCardForTest(); RefreshSavedPins(); Application.DoEvents();
                    }
                    // ---- RX RF de mensajes SIN posicion de una estacion FIJA (caso real de QX1HH-1, 01/12 22:48:03 y 22:48:04, con otros indicativos): marcador de REFERENCIA y enlace de recepcion, sin atribuir la posicion al paquete
                    {
                        long rxNowMs = new DateTimeOffset(DateTime.UtcNow).ToUnixTimeMilliseconds(); string pa = "QX6HH-2*,WIDE2-1,qAO,QX6KR-1";
                        RxRecord RxIs(long ms, string src, string path, string info) => new RxRecord(ms, "IS", src, "APMI06", path, System.Text.Encoding.Latin1.GetBytes(info), false);
                        using (var sx = AprsStation.Core.Storage.StationStore.Open(db))
                        {
                            var bt = new AprsStation.Core.Storage.StoreBatch();
                            bt.Rx.Add(RxIs(rxNowMs - 3 * 3600_000L, "QX6HH-1", pa, "@012346z3454.45S/01609.62W-PHG5440Digi IGate RADIO CLUB URUGUAYO"));          // estacion fija: tres posiciones coherentes de otros momentos
                            bt.Rx.Add(RxIs(rxNowMs - 2 * 3600_000L, "QX6HH-1", pa, "@012346z3454.45S/01609.62W-PHG5440IGate Apagado RADIO CLUB URUGUAYO"));
                            bt.Rx.Add(RxIs(rxNowMs - 150 * 60_000L, "QX6HH-1", pa, "@012346z3454.46S/01609.62W-PHG5440Digi IGate RADIO CLUB URUGUAYO"));
                            bt.Rx.Add(RxIs(rxNowMs - 2 * 3600_000L, "QX6HH-2", "qAO,QX6KR-1", "!3453.33S/01615.59W#digi"));                                             // el digipeater usado
                            bt.Rx.Add(RxIs(rxNowMs - 5 * 3600_000L, "QX6TVC-1", pa, "!3400.00S/01600.00W>movil")); bt.Rx.Add(RxIs(rxNowMs - 4 * 3600_000L, "QX6TVC-1", pa, "!3430.00S/01700.00W>movil"));       // se mueve: ninguna posicion es suya ahora
                            sx.Apply(bt);
                        }
                        var srcOld = (_set.MapShowIs, _set.MapShowRf, _set.MapShowTx, _set.MapShowLog, _set.MapRxFull); SetMapSources(true, true, false, false, false); ClearRfReferenceCache(); _posHit.Clear(); _posTry.Clear(); _rxFresh.Clear(); _mapR.SetFlows(new List<MapView.Flow>());
                        Pkt Msg(string src, string info) { var k = Pkt.Make(src, "APMI06", "QX6HH-2*,WIDE2-1", info, DateTime.UtcNow, "40", "QX6HH-2", false); k.Origin = "RF"; return k; }
                        AddLive(Msg("QX6HH-1", ":QX6HH-1  :UNIT.Volt,Pkt,Pkt,Pcnt,None,On,On,On,On,Hi,Hi,Hi,Hi")); AddLive(Msg("QX6HH-1", ":QX6HH-1  :EQNS.0,0.075,0,0,10,0,0,10,0,0,1,0,0,0,0"));
                        AddLive(Msg("QX6TVC-1", ":QX6TVC-1 :PARM.Vin")); AddLive(Msg("QX6UVW-1", ":QX6UVW-1 :PARM.Vin"));
                        _sumDirty = true; RefreshSummaryMap(); Application.DoEvents();
                        var cx = _book.Get("QX6HH-1"); var ptc = _mapR.PtOf("QX6HH-1");
                        Ck("rxMensajeSinPosicion_noAtribuyePosicionAlPaquete", cx != null && cx.HeardRf && !cx.RfLat.HasValue && !cx.Lat.HasValue, cx == null ? "sin estacion" : "RfLat=" + cx.RfLat);
                        Ck("rxMensajeSinPosicion_marcadorDeReferenciaDeLaEstacionFija", ptc.HasValue && ptc.Value.Ref && Math.Abs(ptc.Value.Lat - (-34.90742)) < 0.001 && Math.Abs(ptc.Value.Lon - (-16.16033)) < 0.001 && ptc.Value.Info.Contains("REFERENCIA") && ptc.Value.Info.Contains("no trae posición"), ptc.HasValue ? ptc.Value.Info : "sin marcador");
                        Ck("rxMensajeSinPosicion_enlaceDeRecepcionDelUltimoSalto", _mapR.Flows.Any(f => f.Call == "QX6HH-1" && !f.Tx && !f.Prior) && _mapR.Animating, "enlaces " + string.Join(",", _mapR.Flows.Select(f => f.Call)));
                        Ck("rxMensajeSinPosicion_estacionQueSeMueveNoSeRepresenta", _mapR.CountOf("QX6TVC-1") == 0 && !_mapR.Flows.Any(f => f.Call == "QX6TVC-1" && !f.Prior && f.Legs.Count > 0 && f.Legs[0].Count > 1 && Math.Abs(f.Legs[0][0].Lat - (-34.0)) < 0.5), "marcadores " + _mapR.CountOf("QX6TVC-1"));
                        var fnop = _mapR.Flows.FirstOrDefault(f => f.Call == "QX6UVW-1" && !f.Tx && !f.Prior);
                        Ck("rxMensajeSinPosicion_sinPosicionNoTieneMarcadorYElEnlaceNaceEnElDigipeater", _mapR.CountOf("QX6UVW-1") == 0 && fnop != null && Math.Abs(fnop.Legs[0][0].Lat - (-34.8888)) < 0.01 && Math.Abs(fnop.Legs[0][0].Lon - (-16.2598)) < 0.01, fnop == null ? "sin enlace" : "origen " + fnop.Legs[0][0].Lat.ToString("0.0000", CultureInfo.InvariantCulture));
                        _mapR.CenterAt(-34.89, -16.21, 11); await Task.Delay(2600); _mapR.Refresh(); Application.DoEvents(); string dbgF = "enlaces " + string.Join(";", _mapR.Flows.Select(f => f.Call + (f.Prior ? "(prev)" : "") + "[" + string.Join(">", f.Legs.SelectMany(l => l).Select(q => q.Lat.ToString("0.000", CultureInfo.InvariantCulture) + "," + q.Lon.ToString("0.000", CultureInfo.InvariantCulture))) + "]")) + " espacio " + CurrentSpace + " centro " + _mapR.CenterLat + "," + _mapR.CenterLon + " z" + _mapR.Zoom; File.WriteAllText(Path.Combine(_args.SelfTestDir, "dbg-flow.txt"), dbgF); Ck("rxMensajeSinPosicion_enlacePersisteTrasLaAnimacion", _mapR.Flows.Any(f => f.Call == "QX6HH-1" && !f.Tx && !f.Prior) && CurrentSpace == 0 && _mapR.Visible, dbgF); int drawnPx = 0; { var keepF = _mapR.Flows.ToList(); using (var b1 = new Bitmap(_mapR.Width, _mapR.Height)) using (var b2 = new Bitmap(_mapR.Width, _mapR.Height)) { _mapR.DrawToBitmap(b1, new Rectangle(0, 0, _mapR.Width, _mapR.Height)); _mapR.SetFlows(new List<MapView.Flow>()); _mapR.DrawToBitmap(b2, new Rectangle(0, 0, _mapR.Width, _mapR.Height)); _mapR.SetFlows(keepF); for (int yy = 0; yy < b1.Height; yy += 1) for (int xx = 0; xx < b1.Width; xx += 1) if (b1.GetPixel(xx, yy) != b2.GetPixel(xx, yy)) drawnPx++; } }
                        File.AppendAllText(Path.Combine(_args.SelfTestDir, "dbg-flow.txt"), " pixelesDelEnlace=" + drawnPx); Ck("rxMensajeSinPosicion_elEnlaceSeDibujaEnElMapa", drawnPx > 150, "pixeles " + drawnPx);
                        ShotTo("resumen-rx-referencia-" + tag + ".png");
                        _book.Get("QX6HH-1").Recent.Clear(); _rxFresh.Clear(); _mapR.SetFlows(new List<MapView.Flow>()); SetMapSources(srcOld.MapShowIs, srcOld.MapShowRf, srcOld.MapShowTx, srcOld.MapShowLog, srcOld.MapRxFull); _book.Get("QX6TVC-1")?.Recent.Clear(); _book.Get("QX6UVW-1")?.Recent.Clear();
                    }
                    // ---- las animaciones RX siguen siendo de RF propia: un paquete RF nuevo anima una vez; uno de APRS-IS, no
                    string liveInfo = PosInfo(-34.7010, -16.4010, 10, 5, 0).Replace("/A=000000", "");
                    _incoming.Enqueue(new RfPacket("CX3SOLORF-1>APRS:" + liveInfo, "CX3SOLORF-1", "APRS", new List<string> { "WIDE1-1" }, liveInfo, DateTimeOffset.UtcNow, "RF")); DrainPackets(); _sumDirty = true; RefreshSummaryMap(); Application.DoEvents();
                    Ck("rxPorRfPropiaAnimaUnaVez", _mapR.Flows.Any(f => f.Call == "CX3SOLORF-1" && !f.Tx && f.Animate), "enlaces=" + string.Join(",", _mapR.Flows.Select(f => f.Call + (f.Animate ? "*" : ""))));
                    string isInfo = PosInfo(FlyLat(8), FlyLon(8), 60, 25, 900);
                    _isIncoming.Enqueue(new AprsIsPacket("", FlyCall, "APRS", Array.Empty<string>(), isInfo, DateTimeOffset.UtcNow)); DrainPackets(); _sumDirty = true; RefreshSummaryMap(); Application.DoEvents();
                    Ck("aprsIsNoAnimaNiDibujaEnlaceDeRf", !_mapR.Flows.Any(f => f.Call == FlyCall && (f.Animate || f.Tx)) && _mapR.ConfirmFlows == 0);
                }
                else
                {
                    // ---- fase 2: «reabrir la app». El historial vencio y se limpio; el guardado sigue
                    Ck("historialVacioTrasLimpieza", (_book.Get(FlyCall) == null || _book.Get(FlyCall).Recent.Count == 0), "paquetes en memoria=" + (_book.Get(FlyCall)?.Recent.Count ?? 0));
                    SelectForTest(FlyCall); Application.DoEvents(); Ck("estacionVencidaSinRecorrido", ReloadTrackNow() && _trkAll.Count == 0 && _mapR.TrackCount == 0 && !_card.SaveEnabled, "muestras=" + _trkAll.Count); CloseCardForTest();
                    Ck("guardadoSigueEnLaLista", _savedCount == 1 && SavedButtonText == "Guardados (1)" && _mapR.SavedPinCount == 1, "n=" + _savedCount);
                    using (var chk = new SavedTrackStore(SavedTrackStore.PathFor(db))) { var l = chk.List(); Ck("guardadoPersisteEnDisco", l.Count == 1 && l[0].Call == FlyCall && l[0].Points == 4 && chk.Points(l[0].Id).Count == 4); sel = new SelectionResult { SavedId = l[0].Id, Segment = chk.Points(l[0].Id) }; }
                    long id = sel.SavedId; var seg = sel.Segment; _mapR.CenterAt(seg[3].Lat, seg[3].Lon, 9); _mapR.Refresh(); Application.DoEvents();
                    var pin = _mapR.ScreenOfSaved(id); Ck("guardadoVisibleEnElMapaTrasReabrirYLimpiar", pin.HasValue && _mapR.LayerSaved);
                    ShotTo("resumen-reabierto-" + tag + ".png");
                    if (pin.HasValue) _mapR.ClickAt(new Point((int)pin.Value.X, (int)pin.Value.Y - T.S(8))); Application.DoEvents();
                    Ck("seleccionarGuardadoDibujaRecorrido", _card.Mode == CardMode.Saved && _mapR.TrackCount == 4 && Enumerable.Range(0, 4).All(i => Math.Abs(_mapR.Track[i].Lat - seg[i].Lat) < 1e-9 && Math.Abs(_mapR.Track[i].Lon - seg[i].Lon) < 1e-9));
                    _mapR.Refresh(); ShotTo("resumen-guardado-reabierto-" + tag + ".png");
                    OpenSegmentIn3DForTest(); Application.DoEvents(); var v = SummaryViewer;
                    Ck("guardado3dMismosPuntos", SummaryIn3D && v != null && v.LastCall == FlyCall && v.LastSamples.Count == 4 && Enumerable.Range(0, 4).All(i => v.LastSamples[i] == seg[i]));
                    CloseSummary3D();
                    // eliminar: solo manual
                    DeleteSavedForTest(); Application.DoEvents(); Ck("eliminarGuardadoManual", _savedCount == 0 && _mapR.SavedPinCount == 0 && SavedButtonText == "Guardados (0)" && _card.Mode == CardMode.List && _card.ListCount == 0);
                    using (var chk = new SavedTrackStore(SavedTrackStore.PathFor(db))) Ck("eliminarGuardadoEnDisco", chk.Count() == 0);
                }
                // ---- 5. el iGate no se tocó: la prueba no inicio motor ni audio
                Ck("sinMotorNiAudio", !_rt.Running);
            }
            catch (Exception ex) { SelfTestExit = 9; Ck("EXCEPCION", false, ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace); }
            try
            {
                int failed = _rs.Count(r => !r.Ok); if (failed > 0 && SelfTestExit == 0) SelfTestExit = 1;
                var sb = new StringBuilder(); sb.AppendLine("{ \"fase\": " + fase + ", \"escala\": " + T.Sc.ToString(CultureInfo.InvariantCulture) + ", \"correctas\": " + _rs.Count(r => r.Ok) + ", \"total\": " + _rs.Count + ", \"checks\": [");
                for (int i = 0; i < _rs.Count; i++) sb.AppendLine("  { \"nombre\": \"" + _rs[i].Name.Replace("\"", "'") + "\", \"ok\": " + (_rs[i].Ok ? "true" : "false") + ", \"detalle\": \"" + (_rs[i].Detail ?? "").Replace("\\", "/").Replace("\"", "'").Replace("\r", " ").Replace("\n", " ") + "\" }" + (i + 1 < _rs.Count ? "," : ""));
                sb.AppendLine("] }"); File.WriteAllText(Path.Combine(_args.SelfTestDir, "resumen-" + tag + ".json"), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception) { SelfTestExit = 9; }
            BeginInvoke(new Action(() => { _exiting = true; Close(); }));
        }

        private sealed class SelectionResult { public List<TrackSample> Segment; public long SavedId; }
    }

    internal static class ControlTestExt
    {
        /// <summary>Clic como el del usuario sobre un boton propio (FlatBtn no deriva de Button).</summary>
        public static void PerformClickCompat(this Control c) { typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(c, new object[] { EventArgs.Empty }); }
    }
}
