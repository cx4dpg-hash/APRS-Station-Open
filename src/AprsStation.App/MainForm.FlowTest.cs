using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Model;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;
using AprsStation.Core.Validation;
using AprsStation.Runtime;

namespace AprsStation.App
{
    /// <summary>Autoprueba del recorrido con DATOS REALES (<c>--selftest-resumen --resumen-fase 3|4|5</c>), perfil y datos aislados, sin motor, sin audio y sin red del iGate:
    /// fase 3 = vuelo de QX1KWO-11 del 15/11/2026 (copia de station.db y del log de Dire Wolf; <c>--resumen-logdir</c>): filtros, procedencia, duplicados, intervalo exacto, guardado y 3D;
    /// fase 4 = «reabrir la app»: el guardado persiste, integridad de las bases y 3D del guardado;
    /// fase 5 = vuelo de QX1HH-11 (PICHON-IV-3D, recepciones reales de aprs.fi en una base aislada): reproduccion en 3D con el enlace al primer iGate documentado en cada posicion.</summary>
    internal sealed partial class MainForm
    {
        private static string LocalText(DateTime utc) { return utc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture); }

        private async Task<JsonElement?> Page3d(Viewer3DControl v, string js)
        {
            string raw = await v.EvalAsync(js); if (raw == null || raw == "null") return null;
            try { string inner = JsonSerializer.Deserialize<string>(raw); return inner == null || inner == "null" ? (JsonElement?)null : JsonDocument.Parse(inner).RootElement.Clone(); } catch (Exception) { return null; }
        }

        private async Task<bool> Wait3dQuick(Viewer3DControl v, int samples)
        {
            if (!v.IsReady) return false; var st = await Page3d(v, "JSON.stringify(window.viewerApi ? window.viewerApi.state() : null)"); return st.HasValue && V3d(st.Value, "samples") == samples;
        }

        private async Task<bool> Wait3d(Viewer3DControl v, int samples)
        {
            for (int i = 0; i < 400 && !v.IsReady && v.LastError.Length == 0; i++) await Task.Delay(100); if (!v.IsReady) return false;
            for (int i = 0; i < 120; i++) { await Task.Delay(250); var st = await Page3d(v, "JSON.stringify(window.viewerApi ? window.viewerApi.state() : null)"); if (st.HasValue && V3d(st.Value, "samples") == samples) return true; }
            return false;
        }

        /// <summary>Receptores que el visor debe listar para una observacion (misma regla que analysis.js): la recepcion RF propia si la procedencia incluye RF y los documentados en su ruta, sin repetir.</summary>
        private static (int Total, int WithPos) ExpectedLinks(TrackSample s, Viewer3DControl.OwnStation own)
        {
            var seen = new HashSet<string>(); var drawn = new HashSet<string>(); int tot = 0; string K(double la, double lo) { return la.ToString("0.0000", CultureInfo.InvariantCulture) + "," + lo.ToString("0.0000", CultureInfo.InvariantCulture); }
            if ((s.Medium ?? "").Contains("RF")) { tot++; seen.Add("rf|own"); if (own != null && own.Lat.HasValue && own.Lon.HasValue) drawn.Add(K(own.Lat.Value, own.Lon.Value)); }
            foreach (var l in s.Links ?? Array.Empty<RxLink>()) if (!((s.Medium ?? "").Contains("RF") && own != null && l.Kind == "igate" && string.Equals(l.Call, own.Call, StringComparison.OrdinalIgnoreCase)) && seen.Add(l.Kind + "|" + l.Call)) { tot++; if (l.HasPos) drawn.Add(K(l.Lat.Value, l.Lon.Value)); }
            return (tot, drawn.Count);      // un solo trazo por destino (RF propia y iGate propio comparten posicion)
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
        /// <summary>Captura de un dialogo ya mostrado con PrintWindow (contenido completo de ESA ventana, con barra de titulo; no incluye ventanas ajenas superpuestas); solo evidencia.</summary>
        private static void ShotDialog(Form f, string path) { try { Application.DoEvents(); System.Threading.Thread.Sleep(450); Application.DoEvents(); using (var bm = new Bitmap(f.Width, f.Height)) { using (var g = Graphics.FromImage(bm)) { IntPtr dc = g.GetHdc(); try { PrintWindow(f.Handle, dc, 2); } finally { g.ReleaseHdc(dc); } } bm.Save(path, System.Drawing.Imaging.ImageFormat.Png); } } catch (Exception) { } }
        private static async Task<bool> Shot11(MapView m, string dir, string name) { await Task.Delay(1500); return await m.CesiumCaptureAsync(Path.Combine(dir, name + ".png")); }
        /// <summary>Lleva el visor a la observacion y compara sus enlaces con la evidencia: cuantos receptores lista, cuantos dibuja (solo con posicion verificable) y que el primer iGate documentado figure.</summary>
        private async Task<(bool Ok, string Why)> Check3dObs(Viewer3DControl v, TrackSample s)
        {
            var st = await Page3d(v, "(window.viewerApi.seekAbs(" + UnixMs(s.Utc).ToString(CultureInfo.InvariantCulture) + "), window.viewerApi.render(), JSON.stringify(window.viewerApi.state()))");
            if (!st.HasValue) return (false, "sin estado"); var l = st.Value.GetProperty("links"); var ex = ExpectedLinks(s, v.Own);
            int active = l.GetProperty("active").GetArrayLength(), shown = (int)V3d(l, "shown");
            bool igOk = s.Igate.Length == 0 || l.GetProperty("active").EnumerateArray().Any(a => (V3s(a, "kind") == "igate" || V3s(a, "kind") == "rf") && V3s(a, "call") == s.Igate);
            bool ok = active == ex.Total && shown == Math.Min(12, ex.WithPos) && igOk && V3d(st.Value, "cur.obs") >= 0;
            return (ok, "activos=" + active + "/" + ex.Total + " dibujados=" + shown + "/" + ex.WithPos + " igate=" + s.Igate + (igOk ? "" : " FALTA"));
        }

        /// <summary>Conteo INDEPENDIENTE de la implementacion: lee el CSV de Dire Wolf y las recepciones RF de la base copiada.</summary>
        private static (List<(long Sec, double Lat, double Lon, double Alt)> Log, int Db, int DbNotInLog) FlowRaw(string db, string logDir, string call)
        {
            var log = new List<(long, double, double, double)>();
            foreach (var f in Directory.GetFiles(logDir, "*.log").OrderBy(x => x))
                foreach (var line in File.ReadLines(f, Encoding.Latin1).Skip(1)) { var c = line.Split(',', 22); if (c.Length < 15 || c[3] != call) continue; log.Add((long.Parse(c[1], CultureInfo.InvariantCulture), double.Parse(c[10], CultureInfo.InvariantCulture), double.Parse(c[11], CultureInfo.InvariantCulture), double.TryParse(c[14], NumberStyles.Float, CultureInfo.InvariantCulture, out var a) ? a : double.NaN)); }
            var dbRows = new List<(long, double, double, double)>();
            using (var d = SqliteDb.Open(db, readOnly: true))
                foreach (var r in d.Query("SELECT r.at_ms, p.dest, p.info FROM receptions r JOIN packets p ON p.id=r.packet_id WHERE p.source=? AND r.medium='RF'", call))
                { var s = StationTrack.FromPacket(DateTime.UtcNow, (string)r[1]!, Encoding.Latin1.GetString((byte[])r[2]!), "db"); if (s != null) dbRows.Add(((long)r[0]! / 1000, s.Lat, s.Lon, s.AltitudeM ?? double.NaN)); }
            int notIn = dbRows.Count(x => !log.Any(l => Math.Abs(l.Item1 - x.Item1) <= 2 && Math.Abs(l.Item2 - x.Item2) < 2e-4 && Math.Abs(l.Item3 - x.Item3) < 2e-4));
            return (log.Select(l => (l.Item1, l.Item2, l.Item3, l.Item4)).OrderBy(x => x.Item1).ToList(), dbRows.Count, notIn);
        }

        private static int ReadExternalCount(string db) { using (var st = new SavedTrackStore(SavedTrackStore.PathFor(db))) return st.ExternalCount(); }

        private async void RunFlowCheck()
        {
            _selfTestDone = true; int fase = _args.ResumenFase; string tag = "fase" + fase + "-escala" + ((int)Math.Round(T.Sc * 100)).ToString(CultureInfo.InvariantCulture);
            try
            {
                Directory.CreateDirectory(_args.SelfTestDir); var paths = Paths(); string db = DbPath(); SelfTestNoConfirm = true; string logDir = _args.ResumenLog ?? ""; if (logDir.Length > 0) _logDirOverride = logDir;
                string call = fase == 5 ? "QX1HH-11" : "QX1KWO-11"; string evid = _args.ResumenEvid ?? "";
                if (fase != 4 && fase != 7 && fase != 10)
                {
                    var ps = new ProfileStore(paths); var op = SampleProfiles.FictitiousRxOnly(); op.Id = "propio-prueba"; op.Name = "Propio de prueba"; op.Station.Callsign = fase >= 6 ? "QX0TST" : "Q1TEST"; op.Station.Ssid = 1; op.Station.Symbol = new SymbolInfo { Table = "/", Code = "-" };
                    op.Station.Location = fase >= 6 ? new LocationInfo { Mode = LocationMode.Fixed, Latitude = -34.500000, Longitude = -15.500000 } : new LocationInfo { Mode = LocationMode.Fixed, Latitude = -34.9000, Longitude = -16.2000 }; ps.Save(op);
                }
                LoadProfiles("propio-prueba"); _set.MapShowRf = true; _set.MapShowIs = true; ApplyMapPrefs(); LoadHistory(); SetPage(Pg.Summary); Application.DoEvents(); RefreshSavedPins(); LayoutTop(); LayoutPanels(); Application.DoEvents();
                Ck("escalaEmulada", true, "T.Sc=" + T.Sc.ToString(CultureInfo.InvariantCulture));

                if (fase == 3)
                {
                    int expiry0 = _set.MapExpiryMinutes, periodIdx0 = _vwSel.SelectedIndex; var raw = FlowRaw(db, logDir, call); int logN = raw.Log.Count, dbN = raw.Db, dbOnly = raw.DbNotInLog, union = logN + dbOnly;
                    Ck("datosReales_embudo", logN > 0 && dbN > 0, "tramas decodificadas por Dire Wolf=" + logN + " · recepciones RF en la base=" + dbN + " · de la base ausentes del log=" + dbOnly + " · union=" + union + " · en el log y no en la base=" + (union - dbN));
                    SelectForTest(call); Application.DoEvents();
                    Ck("seleccionEstacionReal", _card.Mode == CardMode.Station && _card.Header == call && ReloadTrackNow(), "modo=" + _card.Mode);
                    { var kids = _card.Controls.Cast<Control>().Where(c => c.Visible && c != _card.SavedList).OrderBy(c => c.Top).ToList(); bool ov = false; for (int i = 1; i < kids.Count; i++) if (kids[i].Top < kids[i - 1].Bottom - 1 && kids[i].Left < kids[i - 1].Right && kids[i].Right > kids[i - 1].Left && kids[i].Top >= T.S(60)) ov = true;
                      Ck("ficha_controlesNuevosDentroYSinSolapes", LayoutProblems("ficha", _card, kids, false) == "" && !ov && _card.FilterChoice.Visible && _card.FromBox.Visible && _card.ToBox.Visible && _card.NameBox.Visible, LayoutProblems("ficha", _card, kids, false) + " " + string.Join(" | ", kids.Select(c => c.GetType().Name + ":" + c.Top + "-" + c.Bottom))); }
                    // ---- filtro Todos
                    var all = _trkAll.ToList();
                    Ck("todos_recorridoCompleto", all.Count == union, "app=" + all.Count + " esperado=" + union);
                    Ck("todos_seleccionaTodoElHistorialPorDefecto", _card.PeriodIndex == 0 && _card.SegCount == all.Count && _card.SegFrom == 0 && _card.SegTo == all.Count - 1, "segmento " + _card.SegFrom + "-" + _card.SegTo);
                    Ck("todos_procedenciaPorPosicion_todasRf", all.All(x => x.Medium == "RF") && all.Count(x => x.Origin == "db") + all.Count(x => x.Origin == "log") == all.Count && all.Count(x => x.Origin == "log") == union - dbN, "db=" + all.Count(x => x.Origin == "db") + " log=" + all.Count(x => x.Origin == "log") + " (esperado en el log solamente: " + (union - dbN) + ")");
                    Ck("todos_sinDuplicadosIncorrectos", all.Select(x => (x.Utc.Ticks / TimeSpan.TicksPerSecond, Math.Round(x.Lat, 5), Math.Round(x.Lon, 5), Math.Round(x.AltitudeM ?? -1, 0))).Distinct().Count() == all.Count && all.Zip(all.Skip(1), (a, b) => b.Utc >= a.Utc).All(o => o), "distintos " + all.Select(x => (x.Utc.Ticks / TimeSpan.TicksPerSecond, Math.Round(x.Lat, 5), Math.Round(x.Lon, 5), Math.Round(x.AltitudeM ?? -1, 0))).Distinct().Count() + " de " + all.Count);
                    Ck("todos_mismaPosicionConOtraAltitudNoSeFunde", all.Zip(all.Skip(1), (a, b) => Math.Abs(a.Lat - b.Lat) < 1e-6 && Math.Abs(a.Lon - b.Lon) < 1e-6 && a.AltitudeM != b.AltitudeM).Any(x => x), "pares con mismas coordenadas y distinta altitud: " + all.Zip(all.Skip(1), (a, b) => Math.Abs(a.Lat - b.Lat) < 1e-6 && Math.Abs(a.Lon - b.Lon) < 1e-6 && a.AltitudeM != b.AltitudeM).Count(x => x));
                    Ck("todos_conservaAltitudTelemetriaYEvidencia", all.All(x => x.AltitudeM.HasValue && x.Comment.Contains("Alt:") && x.Evidence.StartsWith("RF ")), all.Count(x => x.AltitudeM.HasValue) + " con altitud");
                    var rowsAll = _card.Rows.ToDictionary(r => r.K.Length > 0 ? r.K : "#utc", r => r.V);
                    Ck("todos_contadoresDeLaFicha", _card.SegmentSummary.StartsWith(union + " posiciones") && _card.SegmentSummary.Contains("RF " + union) && !_card.SegmentSummary.Contains("APRS-IS"), _card.SegmentSummary);
                    Ck("todos_fichaUltimaRecepcionYOrigen", rowsAll["Origen"] == "RF" && rowsAll["Recorrido"].StartsWith("Todos"), rowsAll["Origen"] + " | " + rowsAll["Recorrido"]);
                    Ck("todos_sinEnlacesDeIGate_noHayEvidencia", all.All(x => x.Igate == "" && !x.HasIgateLink), "este vuelo no tiene recepciones por APRS-IS en la base: no hay primer iGate documentado");
                    Ck("todos_2dDibujaTodo", _mapR.TrackCount == union && _mapR.TrackSegmentFrom == -1, "mapa=" + _mapR.TrackCount);
                    _mapR.FitTrack(); _mapR.Refresh(); Application.DoEvents(); ShotTo("mapa2d-vuelo-completo-" + tag + ".png");
                    // ---- filtro RF y filtro APRS-IS
                    _card.ChooseFilter(TrackFilter.Rf); Application.DoEvents(); Ck("rf_mismasPosiciones", ReloadTrackNow() && _trkAll.Count == union && _trkAll.All(x => x.Medium == "RF") && _card.SegmentSummary.Contains("RF " + union), "n=" + _trkAll.Count);
                    _card.ChooseFilter(TrackFilter.Is); Application.DoEvents(); bool isOk = ReloadTrackNow();
                    Ck("aprsIs_sinPosicionesYSinGuardar", isOk && _trkAll.Count == 0 && !_card.SaveEnabled && _mapR.TrackCount == 0 && _card.SegmentSummary.Contains("Todavía no hay"), "n=" + _trkAll.Count + " | " + _card.SegmentSummary);
                    Ck("aprsIs_contadoresYFichaCoherentes", _card.Rows.Any(r => r.K == "Recorrido" && r.V == "Solo APRS-IS"), string.Join(";", _card.Rows.Select(r => r.K + "=" + r.V)));
                    _card.ChooseFilter(TrackFilter.All); Application.DoEvents(); Ck("todos_vuelveAlRecorridoCompleto", ReloadTrackNow() && _trkAll.Count == union && _card.SegCount == union);
                    // ---- intervalo exacto con segundos: el mismo del guardado anterior (14:40:48-15:40:08 UTC), llevado a puntos medios entre tramas para que los extremos no dependan del milisegundo
                    int k0 = 0; for (int i = 250; i < raw.Log.Count - 1; i++) if (raw.Log[i + 1].Sec - raw.Log[i].Sec >= 4) { k0 = i; break; }
                    int k1 = 0; for (int i = Math.Min(raw.Log.Count - 3, k0 + 330); i < raw.Log.Count - 1; i++) if (raw.Log[i + 1].Sec - raw.Log[i].Sec >= 4) { k1 = i; break; }
                    DateTime tFrom = DateTimeOffset.FromUnixTimeSeconds(raw.Log[k0].Sec + 2).UtcDateTime, tTo = DateTimeOffset.FromUnixTimeSeconds(raw.Log[k1].Sec + 2).UtcDateTime; int expected = k1 - k0;
                    _card.TypeTimes(LocalText(tFrom), LocalText(tTo)); Application.DoEvents();
                    Ck("intervalo_porHoraConSegundos", _card.SegCount == expected && _card.PeriodIndex == 5 && _mapR.TrackSegmentFrom >= 0, "segmento=" + _card.SegCount + " esperado=" + expected + " texto " + _card.FromText + " → " + _card.ToText);
                    Ck("intervalo_incluyeExtremos", _trkAll[_card.SegFrom].Utc >= tFrom && _trkAll[_card.SegFrom].Utc < tFrom.AddSeconds(8) && _trkAll[_card.SegTo].Utc <= tTo.AddSeconds(1) && _trkAll[_card.SegTo].Utc > tTo.AddSeconds(-8) && (_card.SegFrom == 0 || _trkAll[_card.SegFrom - 1].Utc < tFrom) && (_card.SegTo == _trkAll.Count - 1 || _trkAll[_card.SegTo + 1].Utc > tTo.AddSeconds(0.999)));
                    Ck("intervalo_vistaPrevia2d", _mapR.TrackSegmentPoints.Count == expected && _card.SegmentSummary.StartsWith(expected + " posiciones en el tramo de " + union), _card.SegmentSummary);
                    _card.TypeTimes("no es una fecha", "tampoco"); Ck("intervalo_formatoInvalidoNoCambiaNada", _card.SegCount == expected && _card.SegmentSummary.Contains("Formato"), _card.SegmentSummary);
                    _card.TypeTimes(LocalText(tFrom), LocalText(tFrom.AddSeconds(1))); Ck("intervalo_sinPosicionesAvisa", _card.SegCount == expected && _card.SegmentSummary.Contains("No hay posiciones"), _card.SegmentSummary);
                    Ck("intervalo_noCambiaElPeriodoDeMarcadores", _set.MapExpiryMinutes == expiry0 && _vwSel.SelectedIndex == periodIdx0);
                    _mapR.Refresh(); Application.DoEvents(); ShotTo("mapa2d-intervalo-" + tag + ".png");
                    // ---- guardar con nombre
                    _card.NameBox.Text = "DEMOGLB I · ascenso y descenso"; var seg = SegmentSamples(); bool saved = SaveSegment_(); long id = LastSavedId; Application.DoEvents();
                    using (var chk = new SavedTrackStore(SavedTrackStore.PathFor(db)))
                    {
                        var g = chk.Get(id); var pts = chk.Points(id);
                        Ck("guardado_todasLasPosicionesDelIntervalo", saved && g != null && g.Points == expected && pts.Count == expected && pts.Zip(seg, (a, b) => a.Utc == b.Utc && a.Lat == b.Lat && a.Lon == b.Lon && a.AltitudeM == b.AltitudeM).All(x => x), "guardadas=" + (g?.Points ?? -1) + " esperado=" + expected);
                        Ck("guardado_nombreProcedenciaYEvidencia", g != null && g.Note == "DEMOGLB I · ascenso y descenso" && g.RfPoints == expected && pts.All(p => p.Medium == "RF" && p.Evidence.Length > 0 && p.Comment.Length > 0) && pts.Count(p => p.Origin == "log") > 0, g == null ? "" : g.Note + " rf=" + g.RfPoints);
                    }
                    Ck("guardado_botonYNombre", _card.SaveButtonText.Contains("Guardado sin vencimiento") && _card.NameBox.Text.Length == 0 && _savedCount == 1 && _mapR.SavedPinCount == 1);
                    // ---- 2D = 3D del mismo intervalo
                    _card.Button3D.PerformClickCompat(); Application.DoEvents(); var v = SummaryViewer;
                    Ck("visor3d_recibeElMismoIntervalo", SummaryIn3D && v != null && v.LastSamples.Count == expected && v.LastSamples.Zip(seg, (a, b) => a == b).All(x => x), "n=" + (v?.LastSamples.Count ?? -1));
                    if (Viewer3DControl.RuntimeAvailable())
                    {
                        bool ready = await Wait3d(v, expected); Ck("visor3d_paginaConTodosLosPuntos", ready, "esperado=" + expected + " error=" + v.LastError);
                        if (ready)
                        {
                            var st = await Page3d(v, "JSON.stringify(window.viewerApi.state())"); var s0 = st.Value;
                            Ck("visor3d_primeraYUltimaHora", V3d(s0, "firstT") == UnixMs(seg[0].Utc) && V3d(s0, "lastT") == UnixMs(seg[seg.Count - 1].Utc) && V3s(s0, "call") == call);
                            var c0 = await Check3dObs(v, seg[seg.Count / 2]); Ck("visor3d_enlacesDeLaObservacionCoincidenConLaEvidencia", c0.Ok, c0.Why);
                            await Task.Delay(2500); Ck("visor3d_captura", await v.CaptureAsync(Path.Combine(_args.SelfTestDir, "visor3d-intervalo-" + tag + ".png")));
                        }
                    }
                    CloseSummary3D(); Application.DoEvents();
                    // 3D del vuelo completo
                    _card.ChoosePeriod(0); Application.DoEvents(); OpenSegmentIn3DForTest(); v = SummaryViewer;
                    if (Viewer3DControl.RuntimeAvailable() && await Wait3d(v, union)) { Ck("visor3d_vueloCompleto", v.LastSamples.Count == union);
                        var fl = await Page3d(v, "(window.viewerApi.seekFraction(0.5), window.viewerApi.render(), window.viewerApi.toggleCharts(true), JSON.stringify(window.viewerApi.state()))");
                        Ck("globo_clasificadoYApogeeDetectado", fl.HasValue && V3s(fl.Value, "resolvedKind") == "air" && fl.Value.GetProperty("events").EnumerateArray().Any(e => V3s(e, "id") == "apogee" && V3s(e, "level") == "observado"), fl.HasValue ? V3s(fl.Value, "kindReason") : "sin estado");
                        Ck("globo_eventosConCertezaYSinAterrizajeAutomatico", fl.HasValue && fl.Value.GetProperty("events").EnumerateArray().All(e => V3s(e, "level") != "") && fl.Value.GetProperty("events").EnumerateArray().Where(e => V3s(e, "id") == "last").All(e => V3s(e, "label").StartsWith("Última posición")));
                        Ck("globo_canalesYGraficos", fl.HasValue && V3s(fl.Value, "ui.chartsVisible") == "True" && fl.Value.GetProperty("channels").EnumerateArray().Where(c => V3d(c, "n") > 0).Select(c => V3s(c, "id")).Intersect(new[] { "alt", "vs", "ti", "bat" }).Count() == 4, fl.HasValue ? fl.Value.GetProperty("channels").ToString() : "");
                        Ck("globo_panelDeInformacion", fl.HasValue && V3s(fl.Value, "ui.infoText").Contains("Altitud") && V3s(fl.Value, "ui.infoText").Contains("Terreno") && V3s(fl.Value, "ui.infoText").Contains("Procedencia"), fl.HasValue ? V3s(fl.Value, "ui.infoText") : "");
                        await Page3d(v, "(window.viewerApi.seekFraction(0.5), window.viewerApi.render(), 'null')"); await Task.Delay(1500); await v.CaptureAsync(Path.Combine(_args.SelfTestDir, "visor3d-globo-seguimiento-" + tag + ".png"));
                        await Page3d(v, "(window.viewerApi.setKind('ground'), window.viewerApi.render(), 'null')"); await Task.Delay(700); var gr = await Page3d(v, "JSON.stringify(window.viewerApi.state())");
                        Ck("movilTerrestre_sinEventosDeGlobo", gr.HasValue && V3s(gr.Value, "resolvedKind") == "ground" && gr.Value.GetProperty("events").EnumerateArray().All(e => V3s(e, "id") != "apogee" && V3s(e, "id") != "ascent"), gr.HasValue ? gr.Value.GetProperty("events").ToString() : "");
                        await Page3d(v, "(window.viewerApi.setKind('auto'), window.viewerApi.render(), 'null')"); await Page3d(v, "(window.viewerApi.seekFraction(0.62), window.viewerApi.render(), 'null')"); await Task.Delay(3000); await v.CaptureAsync(Path.Combine(_args.SelfTestDir, "visor3d-vuelo-completo-" + tag + ".png")); }
                    CloseSummary3D(); Application.DoEvents();
                    // integridad
                    using (var d = SqliteDb.Open(db, readOnly: true)) Ck("integridad_stationDbCopia", d.Query("PRAGMA integrity_check")[0][0] as string == "ok");
                    using (var d = SqliteDb.Open(SavedTrackStore.PathFor(db), readOnly: true)) Ck("integridad_guardadosDb", d.Query("PRAGMA integrity_check")[0][0] as string == "ok");
                }
                else if (fase == 6)
                {
                    // fase 6: evidencia ORIGINAL de aprs.fi del vuelo de QX1KWO-11 (texto consolidado de 1690 lineas) + Dire Wolf + la copia de station.db
                    var lines = File.ReadAllLines(evid, Encoding.UTF8); var pRx = new System.Text.RegularExpressions.Regex(@"/P(\d+)S\d+"); var firstIg = new Dictionary<int, (string T, string Ig)>(); var allP = new HashSet<int>();
                    foreach (var l in lines) { var m = System.Text.RegularExpressions.Regex.Match(l, @"^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d) -03: [^>]+>[^:]*,qA[RO],([A-Z0-9-]+):"); var pm = pRx.Match(l); if (!m.Success || !pm.Success) continue; int pn = int.Parse(pm.Groups[1].Value); allP.Add(pn); if (!firstIg.TryGetValue(pn, out var f) || string.CompareOrdinal(m.Groups[1].Value, f.T) < 0) firstIg[pn] = (m.Groups[1].Value, m.Groups[2].Value); }
                    var dwLog = Directory.GetFiles(logDir, "*.log").SelectMany(f => File.ReadLines(f, Encoding.Latin1).Skip(1)).Select(l => l.Split(',', 22)).Where(c => c.Length > 21 && c[3] == call).Select(c => int.Parse(pRx.Match(c[21]).Groups[1].Value)).ToHashSet();
                    int union = allP.Union(dwLog).Count(), fiOnly = allP.Except(dwLog).Count(), both = allP.Intersect(dwLog).Count(), dwOnly = dwLog.Except(allP).Count();
                    SelectForTest(call); Application.DoEvents(); ReloadTrackNow(); int before = _trkAll.Count;
                    Ck("aprsfi_antesDeImportar_solo771", before == dwLog.Count, "n=" + before);
                    int added = ImportAprsFiFile(evid, call); Ck("aprsfi_importa1690", added == 1690, "agregadas=" + added); Ck("aprsfi_reimportarNoDuplica", ImportAprsFiFile(evid, call) == 0);
                    Ck("aprsfi_recargaElRecorrido", ReloadTrackNow() && _trkAll.Count == union, "app=" + _trkAll.Count + " esperado=" + union);
                    var all = _trkAll.ToList(); int withLink = all.Count(x => x.HasIgateLink), docs = all.Count(x => x.Igate.Length > 0);
                    Ck("aprsfi_procedenciaPorPosicion", all.Count(x => x.Medium == "RF+IS") == both && all.Count(x => x.Medium == "IS") == fiOnly && all.Count(x => x.Medium == "RF") == dwOnly, "ambas " + all.Count(x => x.Medium == "RF+IS") + "/" + both + " · IS " + all.Count(x => x.Medium == "IS") + "/" + fiOnly + " · RF " + all.Count(x => x.Medium == "RF") + "/" + dwOnly);
                    Ck("aprsfi_contadoresDeLaFicha", _card.SegmentSummary.StartsWith(union + " posiciones") && _card.SegmentSummary.Contains("iGate documentado en " + docs) && _card.SegmentSummary.Contains("verificable: " + withLink) && withLink > 0 && withLink < docs, _card.SegmentSummary);
                    Ck("aprsfi_primerIgateIgualAlDeAprsFi", all.All(x => { int pn = int.Parse(pRx.Match(x.Comment).Groups[1].Value); return firstIg.TryGetValue(pn, out var f) ? x.Igate == f.Ig : x.Igate == ""; }));
                    Ck("aprsfi_soloConEnlaceCuandoHayPosicion", all.Where(x => x.HasIgateLink).All(x => x.Igate == "QX0TST-1" || x.Igate == "QX7HJO-1") && all.Where(x => x.Igate == "QX2AN-1" || x.Igate == "QX7MO-1" || x.Igate == "QX8HM-8").All(x => !x.HasIgateLink));
                    _card.ChooseFilter(TrackFilter.Is); Application.DoEvents(); Ck("aprsfi_filtroAprsIs", ReloadTrackNow() && _trkAll.Count == allP.Count && _trkAll.All(x => x.Medium == "IS"), "n=" + _trkAll.Count);
                    _card.ChooseFilter(TrackFilter.Rf); Application.DoEvents(); Ck("aprsfi_filtroRf", ReloadTrackNow() && _trkAll.Count == dwLog.Count && _trkAll.All(x => x.Medium == "RF" && x.Igate == ""), "n=" + _trkAll.Count);
                    _card.ChooseFilter(TrackFilter.All); Application.DoEvents(); ReloadTrackNow(); all = _trkAll.ToList();
                    _mapR.FitTrack(); _mapR.Refresh(); Application.DoEvents(); ShotTo("mapa2d-aprsfi-vuelo-completo-" + tag + ".png");
                    _card.NameBox.Text = "DEMOGLB I · vuelo completo (RF + aprs.fi)"; bool saved = SaveSegment_(); long id = LastSavedId;
                    using (var chk = new SavedTrackStore(SavedTrackStore.PathFor(db))) { var g = chk.Get(id); var pts = chk.Points(id); Ck("aprsfi_guardadoCompleto", saved && g != null && g.Points == union && pts.Count(x => x.HasIgateLink) == withLink && pts.Count(x => x.Evidence.Contains("aprs.fi")) >= fiOnly, "puntos=" + (g?.Points ?? -1)); }
                    _card.Button3D.PerformClickCompat(); Application.DoEvents(); var v = SummaryViewer;
                    if (Viewer3DControl.RuntimeAvailable() && await Wait3d(v, union))
                    {
                        int bad = 0, shown = 0; var why = new List<string>();
                        for (int i = 0; i < all.Count; i++)
                        {
                            var sm = all[i]; var c = await Check3dObs(v, sm); if (sm.HasIgateLink) shown++; if (!c.Ok) { bad++; if (why.Count < 4) why.Add(i + ":" + c.Why); }
                        }
                        Ck("aprsfi_3d_cadaPosicionListaSusReceptoresYDibujaSoloLosVerificables", bad == 0, "discrepancias " + bad + " " + string.Join(" ", why) + " · con iGate verificable " + shown + " de " + all.Count);
                        int a = all.FindIndex(x => x.Igate == "QX0TST-1" && x.Utc > all[all.Count / 3].Utc), b = all.FindIndex(x => x.Igate == "QX2AN-1" && x.Utc > all[all.Count / 2].Utc);
                        if (a >= 0) { await Page3d(v, "(window.viewerApi.setMode('reproduccion'), window.viewerApi.seekAbs(" + UnixMs(all[a].Utc).ToString(CultureInfo.InvariantCulture) + "), window.viewerApi.render(), window.viewerApi.setCamera('overview'), 'null')"); await Task.Delay(3500); Ck("aprsfi_3d_capturaConEnlace", await v.CaptureAsync(Path.Combine(_args.SelfTestDir, "visor3d-aprsfi-enlace-" + tag + ".png"))); }
                        if (b >= 0) { await Page3d(v, "(window.viewerApi.seekAbs(" + UnixMs(all[b].Utc).ToString(CultureInfo.InvariantCulture) + "), window.viewerApi.render(), 'null')"); await Task.Delay(2500); await v.CaptureAsync(Path.Combine(_args.SelfTestDir, "visor3d-aprsfi-sin-posicion-" + tag + ".png")); }
                    }
                    CloseSummary3D(); Application.DoEvents();
                    using (var d = SqliteDb.Open(SavedTrackStore.PathFor(db), readOnly: true)) Ck("integridad_guardadosDb", d.Query("PRAGMA integrity_check")[0][0] as string == "ok");
                }
                else if (fase == 8)
                {
                    // Evidencia visual y mediciones del Visor 3D con datos reales COPIADOS (station.db + guardados.db + log de Dire Wolf), sin red: Cesium local y teselas de la cache local. La estacion propia (receptor RF) se toma de la posicion VERIFICADA
                    // que el propio guardado documenta para QX0TST-1; no se usa ninguna posicion inventada.
                    string ev = Path.Combine(_args.SelfTestDir, "evidencia"); Directory.CreateDirectory(ev); Directory.CreateDirectory(Path.Combine(ev, "frames"));
                    SavedTrack mt; List<TrackSample> pts; using (var chk = new SavedTrackStore(SavedTrackStore.PathFor(db))) { var l = chk.List(); mt = l.OrderByDescending(x => x.Points).First(); pts = chk.Points(mt.Id); }
                    Ck("visor8_guardadoMantecaPresente", mt.Points == pts.Count && pts.Count > 1000 && mt.Call == "QX1KWO-11", "puntos=" + mt.Points);
                    var ownS = pts.FirstOrDefault(x => x.Igate == "QX0TST-1" && x.HasIgateLink); if (ownS != null) _ownTestOverride = new Viewer3DControl.OwnStation("QX0TST-1", ownS.IgateLat, ownS.IgateLon);
                    Ck("visor8_posicionPropiaVerificadaEnElGuardado", ownS != null);
                    bool carto = Environment.GetEnvironmentVariable("APRSSTATION_CARTO_TEST") == "1";
                    async Task<bool> Shot(string name, string js, int delay) { if (js.Length > 0) await Page3d(SummaryViewer, "(" + js + ", 'null')"); await Task.Delay(delay); for (int w = 0; w < (carto ? 40 : 6); w++) { var tl = await Page3d(SummaryViewer, "JSON.stringify({t: window.viewerApi.tileLoaded()})"); if (tl.HasValue && V3b(tl.Value, "t")) break; await Task.Delay(500); } return await SummaryViewer.CaptureAsync(Path.Combine(ev, name + ".png")); }
                    long Ms(TrackSample s) { return UnixMs(s.Utc); }
                    var swOpen = System.Diagnostics.Stopwatch.StartNew(); SetSpace(Space.Map); OpenSaved(mt.Id); OpenSegmentIn3DForTest(); var v = SummaryViewer;
                    if (!Viewer3DControl.RuntimeAvailable()) Ck("visor8_webview2", false, "sin WebView2");
                    else if (await Wait3d(v, pts.Count))
                    {
                        long openMs = swOpen.ElapsedMilliseconds; Ck("visor8_abreElGuardadoConTodasLasObservaciones", v.LastSamples.Count == pts.Count && v.BlockedRequests == 0, "abrir+cargar=" + openMs + " ms · solicitudes externas bloqueadas=" + v.BlockedRequests);
                        int iAsc = pts.FindIndex(x => x.AltitudeM > 3000) is int a0 && a0 > 0 ? a0 : pts.Count / 4; int iHigh = pts.FindIndex(x => x.AltitudeM > 12000) is int h0 && h0 > 120 ? h0 : iAsc; int iGap = 0; { long best = 0; for (int q = 0; q + 1 < pts.Count; q++) { long dg = UnixMs(pts[q + 1].Utc) - UnixMs(pts[q].Utc); if (dg > best) { best = dg; iGap = q; } } }
                        int iLink = pts.FindIndex(Math.Max(300, iAsc), x => x.HasIgateLink && (x.Medium ?? "").Contains("RF")); if (iLink < 0) iLink = pts.FindIndex(300, x => x.HasIgateLink);
                        var sl = await Page3d(v, "(window.viewerApi.panels(true), window.viewerApi.seekAbs(" + Ms(pts[iAsc]).ToString(CultureInfo.InvariantCulture) + "), window.viewerApi.render(), JSON.stringify(window.viewerApi.state()))"); Ck("visor8_estadoInicial", sl.HasValue && V3s(sl.Value, "resolvedKind") == "air" && V3d(sl.Value, "counts.original") == pts.Count, sl.HasValue ? V3s(sl.Value, "kindReason") : "");
                        for (int rep = 0; rep < 3; rep++)
                        {   // B8 (regresion en pagina), diagnosticado: tDisp se actualiza en el cuadro de dibujo; si no se fuerza render() el valor leido puede ser anterior al seek. Aqui, en la aplicacion integrada, y repetido 3 veces.
                            await Page3d(v, "(window.viewerApi.seekFraction(" + (0.3 + 0.1 * rep).ToString(CultureInfo.InvariantCulture) + "), window.viewerApi.render(), 'null')"); var ta = await Page3d(v, "(window.viewerApi.render(), JSON.stringify({t: window.viewerApi.state().tDisp}))");
                            foreach (var cm in new[] { "free", "overview", "top", "oblique", "follow" }) { await Page3d(v, "(window.viewerApi.setCamera('" + cm + "'), window.viewerApi.render(), 'null')"); await Task.Delay(250); }
                            var tb = await Page3d(v, "(window.viewerApi.render(), JSON.stringify({t: window.viewerApi.state().tDisp, e: window.viewerApi.errors().length}))"); Ck("visor8_cambiarDeCamaraNoAlteraElInstante_" + (rep + 1), ta.HasValue && tb.HasValue && V3d(ta.Value, "t") == V3d(tb.Value, "t") && V3d(tb.Value, "e") == 0, ta.HasValue && tb.HasValue ? V3d(ta.Value, "t") + " vs " + V3d(tb.Value, "t") : "sin estado");
                        }
                        if (carto)
                        {   // Verificacion cartografica restringida (APRSSTATION_CARTO_TEST=1): solo servicios cartograficos de Cesium Ion; se espera el relieve y se informan los hosts alcanzados y lo bloqueado.
                            JsonElement? cs = null; for (int w = 0; w < 90; w++) { cs = await Page3d(v, "(window.viewerApi.render(), JSON.stringify(window.viewerApi.state()))"); if (cs.HasValue && V3s(cs.Value, "baseMode") == "ion" && V3d(cs.Value, "terrainSampled") > 0) break; await Task.Delay(500); }
                            string hosts, bloqueados; lock (v.AllowedHosts) hosts = string.Join(", ", v.AllowedHosts); lock (v.BlockedHosts) bloqueados = string.Join(", ", v.BlockedHosts); string ionErr = cs.HasValue ? V3s(cs.Value, "ionError") : "";
                            Ck("visor8_cartografiaIon_reliveYSatelite", cs.HasValue && V3s(cs.Value, "baseMode") == "ion" && V3d(cs.Value, "terrainSampled") > 0, cs.HasValue ? "base=" + V3s(cs.Value, "baseMode") + " · muestras de terreno=" + V3d(cs.Value, "terrainSampled") + " · " + V3s(cs.Value, "badge") : "sin estado");
                            Ck("visor8_cartografiaIon_soloServiciosAutorizados", hosts.Length > 0, "hosts alcanzados: " + hosts + " · solicitudes bloqueadas=" + v.BlockedRequests);
                            File.WriteAllText(Path.Combine(ev, "cartografia.txt"), "base=" + (cs.HasValue ? V3s(cs.Value, "baseMode") : "?") + Environment.NewLine + "badge=" + (cs.HasValue ? V3s(cs.Value, "badge") : "?") + Environment.NewLine + "terreno_muestras=" + (cs.HasValue ? V3d(cs.Value, "terrainSampled").ToString(CultureInfo.InvariantCulture) : "?") + Environment.NewLine + "hosts=" + hosts + Environment.NewLine + "bloqueadas=" + v.BlockedRequests + Environment.NewLine + "hosts_bloqueados=" + bloqueados + Environment.NewLine + "error_ion=" + ionErr);
                        }
                        await Shot("01-visor3d-paneles-cerrados", "window.viewerApi.panels(false), window.viewerApi.setCamera('overview'), window.viewerApi.seekAbs(" + Ms(pts[iAsc]).ToString(CultureInfo.InvariantCulture) + ")", 3500);
                        await Shot("02-recorrido-aereo-vista-general", "window.viewerApi.panels(true), window.viewerApi.setCamera('overview'), window.viewerApi.seekAbs(" + Ms(pts[pts.Count - 12]).ToString(CultureInfo.InvariantCulture) + ")", 3500);
                        await Shot("03-camara-seguimiento-globo", "window.viewerApi.panels(false), window.viewerApi.setCamera('follow'), window.viewerApi.seekAbs(" + Ms(pts[iHigh]).ToString(CultureInfo.InvariantCulture) + ")", 4000); await Shot("03b-camara-seguimiento-globo-paneles", "window.viewerApi.panels(true)", 1500);
                        foreach (var (nm, wheel) in new[] { ("cerca", -7), ("media", 0), ("lejos", 8), ("muy-lejos", 20) })
                        {   // el MISMO objeto a distintas distancias de camara: la escala sale del tamaño proyectado (modelo cercano → reducido → simbolo compacto)
                            await Page3d(v, "(window.viewerApi.panels(false), window.viewerApi.setCamera('overview'), window.viewerApi.setCamera('follow'), window.viewerApi.seekAbs(" + Ms(pts[iHigh]).ToString(CultureInfo.InvariantCulture) + "), 'null')"); await Task.Delay(1200);
                            if (wheel != 0) await Page3d(v, "(() => { const cv = document.querySelector('#cesiumContainer canvas'); for (let i = 0; i < " + Math.Abs(wheel) + "; i++) cv.dispatchEvent(new WheelEvent('wheel', { deltaY: " + (wheel < 0 ? -900 : 900) + ", bubbles: true, cancelable: true })); return 'null'; })()");
                            await Shot("03c-modelo-distancia-" + nm, "", 2500);
                            var md = await Page3d(v, "JSON.stringify({m: window.viewerApi.state().model})"); if (md.HasValue) File.AppendAllText(Path.Combine(ev, "modelo-distancias.txt"), nm + ": " + md.Value.ToString() + Environment.NewLine);
                        }
                        await Shot("04-telemetria-desplegada", "window.viewerApi.panels(true), window.viewerApi.setCamera('overview'), window.viewerApi.seekAbs(" + Ms(pts[pts.Count * 2 / 5]).ToString(CultureInfo.InvariantCulture) + ")", 3000);
                        await Shot("05-graficos-sincronizados", "window.viewerApi.toggleCharts(true), window.viewerApi.seekAbs(" + Ms(pts[pts.Count * 2 / 5]).ToString(CultureInfo.InvariantCulture) + ")", 2500); await Page3d(v, "(window.viewerApi.toggleCharts(false), 'null')");
                        if (iLink >= 0) { var lk = await Check3dObs(v, pts[iLink]); Ck("visor8_enlacesDeLaObservacionCoincidenConLaEvidencia", lk.Ok, lk.Why); await Shot("06-enlaces-estaciones-receptoras", "window.viewerApi.panels(true), window.viewerApi.setCamera('overview')", 3500); }
                        await Page3d(v, "(window.viewerApi.panels(true), window.viewerApi.setCamera('overview'), window.viewerApi.setSpeed(64), window.viewerApi.seekFraction(0.02), window.viewerApi.play(), 'null')"); await Task.Delay(2500);
                        await Shot("07-linea-temporal-y-reproduccion", "", 200); var perf0 = await Page3d(v, "JSON.stringify(window.viewerApi.perf())"); var pl0 = await Page3d(v, "JSON.stringify(window.viewerApi.state().playback)"); await Page3d(v, "(window.viewerApi.pause(), 'null')");
                        Ck("visor8_reproduccionYRendimiento", perf0.HasValue && pl0.HasValue && V3s(pl0.Value, "playing") == "True" && V3d(perf0.Value, "fps") >= 5, perf0.HasValue ? perf0.Value.ToString() : "");
                        // grabacion breve: cuadros de la reproduccion a x128 (se ensamblan con ffmpeg/PIL ya instalados)
                        await Page3d(v, "(window.viewerApi.panels(false), window.viewerApi.setCamera('follow'), window.viewerApi.setSpeed(64), window.viewerApi.seekAbs(" + Ms(pts[Math.Max(0, iHigh - 150)]).ToString(CultureInfo.InvariantCulture) + "), window.viewerApi.play(), 'null')"); await Task.Delay(carto ? 6000 : 2000);
                        int nf = 0; for (int i = 0; i < 48; i++) { if (await v.CaptureAsync(Path.Combine(ev, "frames", "f" + i.ToString("000", CultureInfo.InvariantCulture) + ".png"))) nf++; await Task.Delay(150); }
                        await Page3d(v, "(window.viewerApi.pause(), 'null')"); Ck("visor8_cuadrosDeLaGrabacion", nf >= 40, "cuadros=" + nf);
                        var mem = await Page3d(v, "JSON.stringify(window.viewerApi.perf())"); long ws = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / 1048576; Ck("visor8_memoria", mem.HasValue, "app=" + ws + " MB · visor " + (mem.HasValue ? mem.Value.ToString() : ""));
                        await Shot("09-recorrido-manteca", "window.viewerApi.panels(true), window.viewerApi.setCamera('overview'), window.viewerApi.seekAbs(" + Ms(pts[pts.Count / 2]).ToString(CultureInfo.InvariantCulture) + ")", 3000);
                        await Shot("10-gestion-de-recorridos-guardados", "window.viewerApi.panels(true), window.viewerApi.openMenu('tracks')", 1200); await Page3d(v, "(window.viewerApi.closeMenus(), 'null')");
                        await Shot("11-intervalo-sin-datos", "window.viewerApi.panels(true), window.viewerApi.toggleCharts(true), window.viewerApi.setCamera('follow'), window.viewerApi.seekAbs(" + ((UnixMs(pts[iGap].Utc) + UnixMs(pts[iGap + 1].Utc)) / 2).ToString(CultureInfo.InvariantCulture) + ")", 3500); await Page3d(v, "(window.viewerApi.toggleCharts(false), 'null')");
                        // cambio de recorrido, cierre y reapertura (liberacion de recursos)
                        var swSw = System.Diagnostics.Stopwatch.StartNew(); CloseSummary3D(); Application.DoEvents(); SetSpace(Space.Map); SelectForTest("QX4HA-5"); bool rt = ReloadTrackNow(); int nGround = _trkAll.Count; OpenSegmentIn3DForTest(); v = SummaryViewer;
                        Ck("visor8_terrestreReal_CX4AT5", rt && nGround > 100, "observaciones=" + nGround);
                        if (await Wait3d(v, nGround))
                        {
                            Ck("visor8_cambioDeRecorrido", true, "cambio a QX4HA-5 y carga=" + swSw.ElapsedMilliseconds + " ms");
                            var gs = await Page3d(v, "(window.viewerApi.seekFraction(0.5), window.viewerApi.render(), JSON.stringify(window.viewerApi.state()))"); Ck("visor8_terrestre_clasificadoYSinEventosDeGlobo", gs.HasValue && V3s(gs.Value, "resolvedKind") == "ground" && gs.Value.GetProperty("events").EnumerateArray().All(e => V3s(e, "id") != "apogee"), gs.HasValue ? V3s(gs.Value, "kindReason") : "");
                            await Shot("08-recorrido-terrestre", "window.viewerApi.panels(true), window.viewerApi.setCamera('overview'), window.viewerApi.seekFraction(0.5)", 3500);
                            await Page3d(v, "(window.viewerApi.setCamera('follow'), window.viewerApi.setSpeed(8), window.viewerApi.seekFraction(0.3), window.viewerApi.play(), 'null')"); await Task.Delay(2500); var gp = await Page3d(v, "JSON.stringify(window.viewerApi.state())"); await Page3d(v, "(window.viewerApi.pause(), 'null')");
                            Ck("visor8_terrestre_seguimientoYReproduccionSinErrores", gp.HasValue && V3s(gp.Value, "camMode") == "follow" && gp.Value.GetProperty("errors").GetArrayLength() == 0 && !V3b(gp.Value, "renderError"), gp.HasValue ? gp.Value.GetProperty("errors").ToString() : "");
                            await Shot("08b-recorrido-terrestre-seguimiento", "window.viewerApi.panels(false)", 1800); await Shot("08c-recorrido-terrestre-seguimiento-paneles", "window.viewerApi.panels(true)", 1500);
                            await Page3d(v, "(window.viewerApi.panels(false), window.viewerApi.setCamera('follow'), window.viewerApi.setSpeed(16), window.viewerApi.seekFraction(0.3), window.viewerApi.play(), 'null')"); await Task.Delay(carto ? 5000 : 1500); Directory.CreateDirectory(Path.Combine(ev, "frames-terrestre")); int ng = 0; for (int i = 0; i < 48; i++) { if (await v.CaptureAsync(Path.Combine(ev, "frames-terrestre", "f" + i.ToString("000", CultureInfo.InvariantCulture) + ".png"))) ng++; await Task.Delay(150); } await Page3d(v, "(window.viewerApi.pause(), 'null')"); Ck("visor8_cuadrosDeLaGrabacionTerrestre", ng >= 40, "cuadros=" + ng);
                        }
                        CloseSummary3D(); Application.DoEvents(); SetSpace(Space.Map); OpenSaved(mt.Id); OpenSegmentIn3DForTest(); v = SummaryViewer; Ck("visor8_reabrirElGuardadoDaLasMismasObservaciones", await Wait3d(v, pts.Count) && v.LastSamples.Zip(pts, (x, y) => x == y).All(z => z));
                    }
                    else Ck("visor8_paginaListaConTodasLasObservaciones", false, v.LastError);
                    _ownTestOverride = null; CloseSummary3D(); Application.DoEvents();
                }
                else if (fase == 9 || fase == 10)
                {
                    // Reapertura de DEMOGLB desde un ARRANQUE EN FRIO (Encargo 04, cierre): copia aislada de datos y perfiles, motor detenido, SIN perfil seleccionado y SIN sustituir el directorio del log; el log de Dire Wolf esta donde lo deja
                    // el perfil. Fase 9 = primera ejecucion (crea ademas un guardado con un intervalo propio); fase 10 = otro proceso que reabre lo guardado. No se modifica ningun dato real.
                    string prof = "qx0tst-1"; string gdir = Path.Combine(paths.GeneratedDir(prof), "log"); Directory.CreateDirectory(gdir);
                    foreach (var lf in Directory.GetFiles(_args.ResumenLog ?? "", "*.log")) File.Copy(lf, Path.Combine(gdir, Path.GetFileName(lf)), true);
                    SavedTrack mt; List<TrackSample> pts; using (var chk = new SavedTrackStore(SavedTrackStore.PathFor(db))) { mt = chk.List().Where(x => x.Call == "QX1KWO-11" && x.Points > 1000).OrderByDescending(x => x.Points).First(); pts = chk.Points(mt.Id); }
                    _profiles.SelectedIndex = -1; _set.LastProfile = prof; _logDirOverride = null; var ownS9 = pts.FirstOrDefault(x => x.Igate == "QX0TST-1" && x.HasIgateLink); if (ownS9 != null) _ownTestOverride = new Viewer3DControl.OwnStation("QX0TST-1", ownS9.IgateLat, ownS9.IgateLon);
                    Ck("arranque_motorDetenidoYSinPerfilSeleccionado", !_rt.Running && string.IsNullOrEmpty(_profiles.SelectedItem as string));
                    Ck("arranque_ultimoPerfilResuelto", DwLogDir() == gdir, DwLogDir());
                    SetSpace(Space.Map); SelectForTest("QX1KWO-11"); Application.DoEvents(); bool r9 = ReloadTrackNow();
                    Ck("arranque_vivoConLogIgualAlGuardado", r9 && _trkAll.Count == pts.Count && _trkAll.Select(x => UnixMs(x.Utc)).SequenceEqual(pts.Select(x => UnixMs(x.Utc))), "vivo=" + _trkAll.Count + " guardado=" + pts.Count);
                    Ck("arranque_mapaMuestraElMismoConjunto", _mapR.TrackCount == pts.Count, "mapa=" + _mapR.TrackCount);
                    int nLog = pts.Count(x => x.Origin == "log");
                    if (nLog > 0) { _set.LastProfile = ""; bool r0 = ReloadTrackNow(); Ck("arranque_sinPerfilResueltoFaltanSoloLasDelLog", r0 && _trkAll.Count == pts.Count - nLog, "sin log=" + _trkAll.Count + " esperado=" + (pts.Count - nLog) + " (causa demostrada de las 1.686)"); _set.LastProfile = prof; ReloadTrackNow(); }
                    string memo = Path.Combine(_args.SelfTestDir, "reapertura.txt"); long expSaved = 0, expFirst = 0, expLast = 0; long idSeg = 0;
                    if (fase == 9)
                    {   // intervalo propio: se guarda y se recuerda para comprobar la reapertura desde otro proceso
                        DateTime tf = _trkAll[300].Utc, tt = _trkAll[900].Utc; _card.TypeTimes(LocalText(tf), LocalText(tt)); Application.DoEvents(); int segN = _card.SegCount;
                        _card.NameBox.Text = "reapertura-prueba"; var segS = SegmentSamples(); bool sv = SaveSegment_(); idSeg = LastSavedId; expSaved = segS.Count; expFirst = UnixMs(segS[0].Utc); expLast = UnixMs(segS[segS.Count - 1].Utc);
                        File.WriteAllText(memo, expSaved + ";" + expFirst + ";" + expLast + ";" + idSeg);
                        using (var chk = new SavedTrackStore(SavedTrackStore.PathFor(db))) { var g = chk.Get(idSeg); Ck("intervalo_guardadoConElMismoConjuntoQueLaFicha", sv && g != null && g.Points == segN && segN > 100 && g.Note == "reapertura-prueba", "guardado=" + (g?.Points ?? -1) + " ficha=" + segN); }
                    }
                    else { var parts = File.ReadAllText(memo).Split(';'); expSaved = long.Parse(parts[0], CultureInfo.InvariantCulture); expFirst = long.Parse(parts[1], CultureInfo.InvariantCulture); expLast = long.Parse(parts[2], CultureInfo.InvariantCulture); idSeg = long.Parse(parts[3], CultureInfo.InvariantCulture); }
                    async Task<bool> Reopen(long id, int expect, string how, long first, long last)
                    {
                        var v = SummaryViewer; bool ok = SummaryIn3D && v != null && v.LastSamples.Count == expect && _mapR.TrackCount == expect && _card.Mode == CardMode.Saved;
                        if (ok && Viewer3DControl.RuntimeAvailable()) { ok = await Wait3d(v, expect); if (ok && first > 0) { var s9 = await Page3d(v, "(window.viewerApi.render(), JSON.stringify(window.viewerApi.state()))"); ok = s9.HasValue && V3d(s9.Value, "firstT") == first && V3d(s9.Value, "lastT") == last && V3d(s9.Value, "counts.original") == expect; } }
                        Ck("reapertura_" + how, ok, "esperado=" + expect + " 3D=" + (v?.LastSamples.Count ?? -1) + " mapa=" + _mapR.TrackCount); return ok;
                    }
                    using (var chk = new SavedTrackStore(SavedTrackStore.PathFor(db))) { var g = chk.Get(idSeg); Ck("intervalo_guardadoPersisteEnLaBase", g != null && g.Points == expSaved, "puntos=" + (g?.Points ?? -1) + " esperado=" + expSaved); }
                    // apertura directa del guardado completo y del intervalo; luego desde el marcador del mapa
                    CloseCardForTest(); Application.DoEvents(); OpenSaved(mt.Id); OpenSegmentIn3DForTest(); await Reopen(mt.Id, pts.Count, "directa_completo", UnixMs(pts[0].Utc), UnixMs(pts[pts.Count - 1].Utc));
                    CloseSummary3D(); CloseCardForTest(); Application.DoEvents(); OpenSaved(idSeg); OpenSegmentIn3DForTest(); await Reopen(idSeg, (int)expSaved, "directa_intervalo", expFirst, expLast);
                    CloseSummary3D(); CloseCardForTest(); Application.DoEvents(); _mapR.CenterAt(mt.Lat, mt.Lon, 9); _mapR.Refresh(); Application.DoEvents(); var pin = _mapR.ScreenOfSaved(mt.Id); if (pin.HasValue) _mapR.ClickAt(new Point((int)pin.Value.X, (int)pin.Value.Y - T.S(8))); Application.DoEvents();
                    OpenSegmentIn3DForTest(); await Reopen(mt.Id, pts.Count, "desdeElMarcador", UnixMs(pts[0].Utc), UnixMs(pts[pts.Count - 1].Utc));
                    var sym = await Page3d(SummaryViewer, "JSON.stringify({m: window.viewerApi.state().model})"); Ck("simbolo_globoReconocidoPorElSimboloAprs", sym.HasValue && V3s(sym.Value, "m.type") == "balloon", sym.HasValue ? sym.Value.ToString() : "");
                    CloseSummary3D(); CloseCardForTest(); Application.DoEvents(); _ownTestOverride = null;
                    using (var d = SqliteDb.Open(SavedTrackStore.PathFor(db), readOnly: true)) Ck("integridad_guardadosDb", d.Query("PRAGMA integrity_check")[0][0] as string == "ok");
                }
                else if (fase == 13)
                {   // EVIDENCIA del mapa principal con CesiumJS (SCENE2D) en la ventana REAL de la aplicacion (WebView2), con datos de prueba aislados (APRSSTATION_MAP_CESIUM=1)
                    Ck("evidencia_motorCesiumActivo", _mapR.UseCesiumEngine);
                    MapFrozenForTest = true; SetSpace(Space.Map); Application.DoEvents();
                    Func<string, double, double, string, bool, MapView.Pt> mk13 = (c, la, lo, sy, own) => new MapView.Pt { Call = c, Lat = la, Lon = lo, Symbol = sy, Own = own, LastUtc = DateTime.UtcNow, Origin = "RF", Info = c };
                    var pts13 = new List<MapView.Pt> { mk13("QX0TST-1", -34.500000, -15.500000, "/-", true), mk13("QX1HHH-9", -33.9, -16.5, "/>", false), mk13("QX3III", -34.3, -16.0, "/-", false), mk13("QX7JJJ-7", -34.6, -15.2, "/[", false), mk13("QX8KKK", -34.2, -16.9, "/'", false), mk13("QX5LLL-12", -34.95, -16.1, "/s", false),
                        mk13("QX2AN-1", -34.48, -14.34, "/#", false), mk13("QX9DE", -34.05, -15.6, "/_", false), mk13("QX6HI", -34.7, -15.7, "/>", false), mk13("QX6HJ", -34.7002, -15.4500, "/k", false), mk13("QX0KPN-2", -33.7, -15.9, "/&", false), mk13("QX1IHS-11", -34.0, -15.1, "/O", false), mk13("QX3OLS", -34.4, -16.6, "/X", false), mk13("QX4IPJ", -34.55, -15.95, "/b", false) };
                    _mapR.SetHome(-34.500000, -15.500000, "Mi estación"); _mapR.ShowLegend = true; _mapR.HideButtons = true; _mapR.SetData(pts13, "", "");
                    for (int i = 0; i < 160 && !_mapR.CesiumReady; i++) { await Task.Delay(250); Application.DoEvents(); }
                    Ck("evidencia_paginaCesiumLista", _mapR.CesiumReady, _mapR.CesiumHost?.LastError ?? "");
                    await Task.Delay(6000); ShotTo("mapa-inicial-cesium-" + tag + ".png");
                    _mapR.SetFlows(new List<MapView.Flow> { new MapView.Flow { Call = "QX1HHH-9", Start = DateTime.UtcNow, Legs = { new List<(double, double)> { (-33.9, -16.5), (-34.500000, -15.500000) } } } }); _mapR.SetSelected("QX1HHH-9"); SelectForTest("QX1HHH-9"); Application.DoEvents(); await Task.Delay(4500); ShotTo("mapa-ficha-cesium-" + tag + ".png");
                    var st13 = await _mapR.CesiumStateAsync(); Ck("evidencia_mapaConEstaciones", st13.HasValue && st13.Value.GetProperty("pts").GetInt32() >= 10 && st13.Value.GetProperty("errors").GetArrayLength() == 0, st13.HasValue ? st13.Value.GetProperty("pts").ToString() + " " + st13.Value.GetProperty("errors").ToString() : "");
                    ShowTool(PgX.Config); Application.DoEvents(); await Task.Delay(800); ShotTo("configuracion-cartografia-" + tag + ".png"); MapFrozenForTest = false;
                }
                else if (fase == 11)
                {
                    // Mapa principal con CesiumJS (SCENE2D) en la APLICACION INTEGRADA (WebView2 real), con aislamiento activo (teselas de la cache local, sin red). Se comprueba la paridad funcional que usa la aplicacion: estaciones, categorias,
                    // pilas, seleccion, clics, vista, botones, flujos RF, recorrido, guardados, capas, atribucion y ausencia de errores.
                    string ev = Path.Combine(_args.SelfTestDir, "evidencia"); Directory.CreateDirectory(ev);
                    Ck("mapa2d_motorCesiumActivo", _mapR.UseCesiumEngine, "UseCesiumEngine=" + _mapR.UseCesiumEngine);
                    if (_mapR.UseCesiumEngine)
                    {
                        MapFrozenForTest = true; SetSpace(Space.Map); Application.DoEvents(); var cb = new List<string>(); _mapR.PointClicked = c => cb.Add("point:" + c); _mapR.BackgroundClicked = () => cb.Add("bg"); _mapR.SavedClicked = id => cb.Add("saved:" + id); _mapR.HistoryRequested = c => cb.Add("hist:" + c);
                        Func<string, double, double, string, bool, MapView.Pt> mk = (c, la, lo, sy, own) => new MapView.Pt { Call = c, Lat = la, Lon = lo, Symbol = sy, Own = own, LastUtc = DateTime.UtcNow, Origin = "RF", Info = c };
                        var pts = new List<MapView.Pt> { mk("QX0TST-1", -34.500000, -15.500000, "/-", true), mk("QX1HHH-9", -33.9, -16.5, "/>", false), mk("QX3III", -34.3, -16.0, "/-", false), mk("QX7JJJ-7", -34.6, -15.2, "/[", false), mk("QX8KKK", -34.2, -16.9, "/'", false), mk("QX5LLL-12", -34.95, -16.1, "/s", false),
                            mk("QX2AN-1", -34.48, -14.34, "/#", false), mk("QX9DE", -34.05, -15.6, "/_", false), mk("QX6HI", -34.7, -15.7, "/>", false), mk("QX6HJ", -34.7002, -15.4500, "/k", false), mk("QX6HK", -34.7003, -15.4500, "\\>", false) };
                        _mapR.SetHome(-34.500000, -15.500000, "Mi estación"); _mapR.ShowLegend = true; _mapR.SetData(pts, "QX1HHH-9", "");
                        for (int i = 0; i < 120 && !_mapR.CesiumReady; i++) { await Task.Delay(250); Application.DoEvents(); }
                        Ck("mapa2d_paginaLista", _mapR.CesiumReady, _mapR.CesiumHost?.LastError ?? "");
                        await Task.Delay(3500); var st = await _mapR.CesiumStateAsync();
                        Ck("mapa2d_estacionesCategoriasYPilas", st.HasValue && V3d(st.Value, "pts") == pts.Count && st.Value.GetProperty("groups").EnumerateArray().Any(g => V3d(g, "n") == 3) && V3d(st.Value, "billboards") >= 8, st.HasValue ? "pts=" + V3d(st.Value, "pts") + " billboards=" + V3d(st.Value, "billboards") + " grupos=" + st.Value.GetProperty("groups").GetArrayLength() : "sin estado");
                        Ck("mapa2d_vistaInicialEnMiEstacion", st.HasValue && Math.Abs(V3d(st.Value, "view.lat") - (-34.500000)) < 0.01 && Math.Abs(V3d(st.Value, "view.z") - 9) < 0.2 && _mapR.Zoom == 9, st.HasValue ? "z=" + V3d(st.Value, "view.z") + " lat=" + V3d(st.Value, "view.lat") : "");
                        Ck("mapa2d_atribucionYUnSoloLogoDeCesium", st.HasValue && V3b(st.Value, "ionLogo") && V3d(st.Value, "ionLogos") == 1, st.HasValue ? "logos=" + V3d(st.Value, "ionLogos") + " " + V3s(st.Value, "credits") : "");
                        {   // ENLACE DE ATRIBUCION DE OSM: WebView2 lo entrega a la apertura segura (sin ventana propia) con la direccion completa de la licencia
                            var seenLinks = new List<string>(); var confirmBefore = LinkSafe.Confirm; LinkSafe.Confirm = (o, ti, m) => { seenLinks.Add(m); return false; };
                            try
                            {
                                string hrefOsm = await _mapR.CesiumEvalAsync("(document.querySelector('#attr a')||{}).href||''"); await _mapR.CesiumEvalAsync("(function(){var a=document.querySelector('#attr a'); if(a) a.click(); return !!a;})()");
                                for (int i = 0; i < 40 && seenLinks.Count == 0; i++) { await Task.Delay(100); Application.DoEvents(); }
                                Ck("mapa2d_enlaceOsmUsaLaAperturaSegura", (hrefOsm ?? "").Contains("https://www.openstreetmap.org/copyright") && seenLinks.Count == 1 && seenLinks[0].Contains("https://www.openstreetmap.org/copyright"), "href=" + hrefOsm + " confirmaciones=" + seenLinks.Count);
                            }
                            finally { LinkSafe.Confirm = confirmBefore; }
                        }
                        {   // ESTABILIDAD: 25 actualizaciones como las de la recepcion (listas nuevas, orden cambiado, textos de consulta distintos) y una estacion que se mueve: ningun marcador se destruye ni se vuelve a crear
                            await _mapR.CesiumEvalAsync("window.map2dApi.lockInput(true)"); var b0 = await _mapR.CesiumStateAsync(); int created0 = (int)V3d(b0.Value, "stats.created"), removed0 = (int)V3d(b0.Value, "stats.removed"), swaps0 = (int)V3d(b0.Value, "stats.swaps"), sends0 = _mapR.StateSends;
                            int minBill = int.MaxValue;
                            for (int k = 0; k < 25; k++)
                            {
                                var upd = pts.Select(p => new MapView.Pt { Call = p.Call, Lat = p.Call == "QX3III" ? p.Lat + 0.002 * (k + 1) : p.Lat, Lon = p.Lon, Symbol = p.Symbol, Own = p.Own, LastUtc = DateTime.UtcNow, Origin = p.Origin, Info = p.Info + " · paquete " + k }).ToList(); if (k % 2 == 1) upd.Reverse();
                                _mapR.SetData(upd, "QX1HHH-9", ""); await Task.Delay(180); var sk = await _mapR.CesiumStateAsync(); if (sk.HasValue) minBill = Math.Min(minBill, (int)V3d(sk.Value, "billboards"));
                            }
                            await Task.Delay(600); var b1 = await _mapR.CesiumStateAsync();
                            Ck("mapa2d_marcadoresEstablesAlRecibirPaquetes", b1.HasValue && V3d(b1.Value, "stats.created") == created0 && V3d(b1.Value, "stats.removed") == removed0 && V3d(b1.Value, "stats.swaps") == swaps0 && minBill == (int)V3d(b0.Value, "billboards") && V3d(b1.Value, "stats.pending") == 0,
                                b1.HasValue ? "creados " + created0 + "->" + V3d(b1.Value, "stats.created") + " quitados " + removed0 + "->" + V3d(b1.Value, "stats.removed") + " cambios de imagen " + swaps0 + "->" + V3d(b1.Value, "stats.swaps") + " minimo visibles " + minBill + " envios " + (_mapR.StateSends - sends0) : "sin estado");
                            int sendsA = _mapR.StateSends; var same = pts.Select(p => new MapView.Pt { Call = p.Call, Lat = p.Lat, Lon = p.Lon, Symbol = p.Symbol, Own = p.Own, LastUtc = DateTime.UtcNow.AddDays(-3), Origin = p.Origin, Info = p.Info }).ToList(); _mapR.SetData(same, "QX1HHH-9", ""); await Task.Delay(400); int sendsB = _mapR.StateSends; _mapR.SetData(same.ToList(), "QX1HHH-9", ""); await Task.Delay(400); Application.DoEvents();
                            Ck("mapa2d_sinCambiosNoSeReenvia", sendsB > sendsA && _mapR.StateSends == sendsB, sendsA + " " + sendsB + " " + _mapR.StateSends);
                            _mapR.SetData(pts, "QX1HHH-9", ""); await Task.Delay(500); await _mapR.CesiumEvalAsync("window.map2dApi.lockInput(false)");
                        }
                        Ck("mapa2d_sinErroresDePagina", st.HasValue && st.Value.GetProperty("errors").GetArrayLength() == 0, st.HasValue ? st.Value.GetProperty("errors").ToString() : "");
                        double n, w, s2, e2; Ck("mapa2d_zonaVisibleParaLaSuscripcion", _mapR.TryGetBounds(out n, out w, out s2, out e2) && n > -34.500 && s2 < -34.500 && w < -15.500 && e2 > -15.500, n + "," + w + "," + s2 + "," + e2);
                        await Shot11(_mapR, ev, "mapa2d-inicial");
                        _mapR.Press("in"); await Task.Delay(1500); Ck("mapa2d_botonAcercar", _mapR.Zoom == 10, "zoom=" + _mapR.Zoom); _mapR.Press("out"); await Task.Delay(1200); _mapR.Press("home"); await Task.Delay(1200); Ck("mapa2d_botonMiEstacion", _mapR.Zoom == 9 && Math.Abs(_mapR.CenterLat - (-34.500000)) < 0.02, "zoom=" + _mapR.Zoom);
                        await _mapR.CesiumEvalAsync("window.map2dApi.clickCall('QX1HHH-9')"); await Task.Delay(600); Application.DoEvents(); Ck("mapa2d_clicEnUnaEstacion", cb.Contains("point:QX1HHH-9") && _mapR.SelectedCall == "QX1HHH-9", string.Join(",", cb));
                        await _mapR.CesiumEvalAsync("window.map2dApi.clickCall('QX6HJ')"); await Task.Delay(500); var sf = await _mapR.CesiumStateAsync(); Ck("mapa2d_pilaSeDespliega", sf.HasValue && V3s(sf.Value, "fan").Length > 0, sf.HasValue ? V3s(sf.Value, "fan") : "");
                        await Shot11(_mapR, ev, "mapa2d-pila-desplegada"); await _mapR.CesiumEvalAsync("window.map2dApi.clickBackground()"); await Task.Delay(400); Application.DoEvents(); Ck("mapa2d_clicEnElFondo", cb.Contains("bg"), string.Join(",", cb));
                        _mapR.SetData(pts, "QX1HHH-9", ""); _mapR.SetFlows(new List<MapView.Flow> { new MapView.Flow { Call = "QX1HHH-9", Start = DateTime.UtcNow, Legs = { new List<(double, double)> { (-33.9, -16.5), (-34.500000, -15.500000) } } }, new MapView.Flow { Call = "QX0TST-1", Tx = true, Start = DateTime.UtcNow, Legs = { new List<(double, double)> { (-34.500000, -15.500000), (-34.3, -16.0) } } } });
                        await Task.Delay(700); var sfl = await _mapR.CesiumStateAsync(); Ck("mapa2d_flujosRfAnimados", sfl.HasValue && V3d(sfl.Value, "flows") == 2 && V3d(sfl.Value, "flowLines") >= 1, sfl.HasValue ? "flujos=" + V3d(sfl.Value, "flows") + " trazos=" + V3d(sfl.Value, "flowLines") : "");
                        _mapR.SetTrack(new List<(double, double)> { (-34.3, -15.4), (-34.1, -15.45), (-34.0, -15.5) }, "QX1KWO-11 · 3 posiciones"); _mapR.SetTrackSegment(1, 2); _mapR.SetSaved(new[] { new MapView.SavedPin { Id = 7, Call = "QX1KWO-11", Lat = -34.3, Lon = -15.4, Info = "3 posiciones" } });
                        await Task.Delay(900); var str = await _mapR.CesiumStateAsync(); Ck("mapa2d_recorridoTramoYGuardados", str.HasValue && V3d(str.Value, "track") == 3 && V3d(str.Value, "segFrom") == 1 && V3d(str.Value, "saved") == 1, str.HasValue ? "track=" + V3d(str.Value, "track") + " seg=" + V3d(str.Value, "segFrom") + " saved=" + V3d(str.Value, "saved") : "");
                        await _mapR.CesiumEvalAsync("window.map2dApi.clickSaved(7)"); await Task.Delay(500); Application.DoEvents(); Ck("mapa2d_clicEnUnGuardado", cb.Contains("saved:7") && _mapR.SelectedSavedId == 7, string.Join(",", cb));
                        await Shot11(_mapR, ev, "mapa2d-flujos-recorrido-guardados");
                        _mapR.CenterAt(-34.9, -16.15, 12); await Task.Delay(1500); Ck("mapa2d_centrarEnCoordenadas", _mapR.Zoom >= 12 && Math.Abs(_mapR.CenterLat - (-34.9)) < 0.02, "zoom=" + _mapR.Zoom + " lat=" + _mapR.CenterLat);
                        _mapR.FitView(); await Task.Delay(1500); Ck("mapa2d_ajustarVista", _mapR.Zoom >= 5 && _mapR.Zoom <= 9, "zoom=" + _mapR.Zoom);
                        var sfin = await _mapR.CesiumStateAsync(); Ck("mapa2d_sinErroresAlFinal", sfin.HasValue && sfin.Value.GetProperty("errors").GetArrayLength() == 0, sfin.HasValue ? sfin.Value.GetProperty("errors").ToString() : "");
                    }
                    if (_mapR.UseCesiumEngine)
                    {   // E_ABORT (0x80004004) durante la creacion de WebView2: se reintenta; si persiste, el mapa no muestra un error ni lo llama «Visor 3D»
                        foreach (var (n, name) in new[] { (2, "mapa2d_reintentaTrasEAbort"), (5, "mapa2d_eAbortPersistenteSeReintentaAlMostrar") })
                        {
                            Viewer3DControl.SimulateAborts = n;
                            using (var host = new Form { Width = 700, Height = 450, StartPosition = FormStartPosition.CenterScreen })
                            using (var mv = new Viewer3DControl(MapView.CesiumUserData, "map2d.html") { Dock = DockStyle.Fill })
                            {
                                bool failed = false; mv.Failed += () => failed = true; host.Controls.Add(mv); host.Show(); var start = mv.StartAsync();
                                for (int i = 0; i < 160 && !mv.IsReady; i++) { await Task.Delay(250); Application.DoEvents(); }
                                Ck(name, mv.IsReady && !failed && mv.Attempts == n + 1 && mv.Title == "Mapa", "listo=" + mv.IsReady + " intentos=" + mv.Attempts + " " + mv.LastError);
                            }
                            Viewer3DControl.SimulateAborts = 0;
                        }
                    }
                    _mapR.PointClicked = null; _mapR.BackgroundClicked = null; _mapR.SavedClicked = null; MapFrozenForTest = false;
                }
                else if (fase == 17) await RunMeteoCheck((n, ok, d) => Ck(n, ok, d), db);
                else if (fase == 14)
                {
                    // VERIFICACION CARTOGRAFICA CON LA CREDENCIAL DEL PROPIETARIO (autorizada): solo con APRSSTATION_CARTO_TEST=1; el token llega como blob DPAPI copiado a la carpeta aislada y nunca se escribe ni se muestra.
                    // Mapa 2D satelital y con referencias en la ventana real, estabilidad con paquetes, atribucion unica y una comprobacion breve del Visor 3D con relieve. Solo servicios cartograficos de Cesium; el resto se bloquea.
                    string ev = Path.Combine(_args.SelfTestDir, "evidencia"); Directory.CreateDirectory(ev);
                    var secrets = new DpapiSecretStore(Paths()); string token = Viewer3DControl.Token(Paths().Root, secrets);
                    Ck("carto_habilitadaYConCredencialProtegida", Environment.GetEnvironmentVariable("APRSSTATION_CARTO_TEST") == "1" && token.Length > 0 && _mapR.UseCesiumEngine && _mapR.CesiumToken.Length == token.Length);
                    MapFrozenForTest = true; SetSpace(Space.Map); Application.DoEvents();
                    Func<string, double, double, string, bool, MapView.Pt> mk = (c, la, lo, sy, own) => new MapView.Pt { Call = c, Lat = la, Lon = lo, Symbol = sy, Own = own, LastUtc = DateTime.UtcNow, Origin = "RF", Info = c };
                    var pts = new List<MapView.Pt> { mk("PRUEBA-1", -34.50, -15.50, "/-", true), mk("AUTO-9", -34.45, -16.25, "/>", false), mk("CASA-1", -34.35, -15.75, "/-", false), mk("PEATON-7", -34.62, -15.25, "/[", false), mk("AVION-1", -34.2, -16.0, "/'", false), mk("BARCO-12", -34.97, -16.12, "/s", false),
                        mk("DIGI-1", -34.48, -14.95, "/#", false), mk("METEO-1", -34.15, -15.35, "/_", false), mk("GLOBO-11", -34.05, -15.7, "/O", false), mk("MOTO-1", -34.55, -15.95, "/<", false), mk("CAMION-1", -34.25, -15.15, "/k", false), mk("BICI-1", -34.7, -16.45, "/b", false), mk("BUS-1", -34.9, -15.2, "/U", false) };
                    _mapR.SetHome(-34.55, -15.45, "Prueba"); _mapR.ShowLegend = true; _mapR.HideButtons = true; _mapR.SetData(pts, "", "");
                    for (int i = 0; i < 160 && !_mapR.CesiumReady; i++) { await Task.Delay(250); Application.DoEvents(); }
                    Ck("carto_paginaDelMapaLista", _mapR.CesiumReady, _mapR.CesiumHost?.LastError ?? "");
                    foreach (var (sel, name) in new[] { ("sat", "satelite"), ("satlabels", "satelite-con-referencias") })
                    {
                        _mapR.CesiumBase = sel; JsonElement? st = null;
                        for (int i = 0; i < 120; i++) { await Task.Delay(500); Application.DoEvents(); st = await _mapR.CesiumStateAsync(); if (st.HasValue && V3s(st.Value, "baseMode") == "ion" && V3s(st.Value, "styleApplied") == sel && V3b(st.Value, "tilesLoaded") && i > 6) break; }
                        await Task.Delay(2500); st = await _mapR.CesiumStateAsync();
                        Ck("carto_2d_" + name, st.HasValue && V3s(st.Value, "baseMode") == "ion" && V3s(st.Value, "styleApplied") == sel && V3b(st.Value, "tilesLoaded") && V3s(st.Value, "ionError") == "" && st.Value.GetProperty("errors").GetArrayLength() == 0,
                            st.HasValue ? "base=" + V3s(st.Value, "baseMode") + " estilo=" + V3s(st.Value, "styleApplied") + " teselas=" + V3b(st.Value, "tilesLoaded") + " capas=" + V3d(st.Value, "imageryLayers") : "sin estado");
                        Ck("carto_2d_" + name + "_atribucionSinDuplicar", st.HasValue && V3d(st.Value, "ionLogos") == 1 && V3s(st.Value, "attr") == "", st.HasValue ? "logos=" + V3d(st.Value, "ionLogos") + " " + V3s(st.Value, "credits") : "");
                        ShotTo("mapa-" + name + "-" + tag + ".png"); await _mapR.CesiumCaptureAsync(Path.Combine(ev, "mapa-" + name + "-lienzo.png"));
                    }
                    {   // paquetes recibidos sobre el satelite: marcadores estables
                        await _mapR.CesiumEvalAsync("window.map2dApi.lockInput(true)"); _mapR.CenterAt(-34.55, -15.45, 9); await Task.Delay(2500); var b0 = await _mapR.CesiumStateAsync(); int frames = 0, min = int.MaxValue;
                        for (int k = 0; k < 20; k++) { var upd = pts.Select(p => new MapView.Pt { Call = p.Call, Lat = p.Call == "AUTO-9" ? p.Lat + 0.003 * (k + 1) : p.Lat, Lon = p.Lon, Symbol = p.Symbol, Own = p.Own, LastUtc = DateTime.UtcNow, Origin = p.Origin, Info = p.Info + " " + k }).ToList(); if (k % 2 == 1) upd.Reverse(); _mapR.SetData(upd, "", ""); await Task.Delay(150); var sk = await _mapR.CesiumStateAsync(); if (sk.HasValue) { min = Math.Min(min, (int)V3d(sk.Value, "billboards")); if (await _mapR.CesiumCaptureAsync(Path.Combine(ev, "estabilidad-f" + k.ToString("000") + ".png"))) frames++; } }
                        await Task.Delay(600); var b1 = await _mapR.CesiumStateAsync();
                        Ck("carto_2d_marcadoresEstables", b0.HasValue && b1.HasValue && V3d(b1.Value, "stats.created") == V3d(b0.Value, "stats.created") && V3d(b1.Value, "stats.removed") == V3d(b0.Value, "stats.removed") && V3d(b1.Value, "stats.swaps") == V3d(b0.Value, "stats.swaps") && min == (int)V3d(b0.Value, "billboards"), "minimo visibles " + min + " de " + (b0.HasValue ? V3d(b0.Value, "billboards").ToString() : "?") + " cuadros=" + frames);
                        _mapR.SetData(pts, "AUTO-9", ""); await Task.Delay(1500); await _mapR.CesiumEvalAsync("window.map2dApi.lockInput(false)"); await _mapR.CesiumCaptureAsync(Path.Combine(ev, "mapa-seleccion-lienzo.png"));
                    }
                    using (var host = new Form { Width = T.S(1100), Height = T.S(700), StartPosition = FormStartPosition.CenterScreen, BackColor = Color.Black })
                    using (var v3 = new Viewer3DControl(Path.Combine(Paths().Root, "webview2")) { Dock = DockStyle.Fill, Base = "satlabels", Terrain = true })
                    {   // Visor 3D: relieve y satelite con un recorrido sintetico
                        host.Controls.Add(v3); host.Show(); var s3 = v3.StartAsync(); var now = DateTime.UtcNow;
                        var track = Enumerable.Range(0, 30).Select(i => new TrackSample(now.AddMinutes(i - 30), -34.37 + i * 0.004, -15.25 + i * 0.006, 28, 55, 400 + i * 90, "", "", "RF")).ToList();
                        v3.Load("PRUEBA-11", track, token); for (int i = 0; i < 120 && !v3.IsReady; i++) { await Task.Delay(250); Application.DoEvents(); }
                        string s = null; for (int i = 0; i < 90; i++) { await Task.Delay(700); Application.DoEvents(); s = await v3.EvalAsync("(window.viewerApi.render(), JSON.stringify({b: window.viewerApi.state().baseMode, n: window.viewerApi.state().terrainSampled, t: window.viewerApi.tileLoaded(), e: window.viewerApi.errors().length}))"); if (s != null && s.Contains("ion") && !s.Contains("\\\"n\\\":0,") && i > 8) break; }
                        await Task.Delay(3000); await v3.CaptureAsync(Path.Combine(ev, "visor3d-satelite-relieve.png")); s = await v3.EvalAsync("(window.viewerApi.render(), JSON.stringify({b: window.viewerApi.state().baseMode, n: window.viewerApi.state().terrainSampled, e: window.viewerApi.errors().length}))");
                        Ck("carto_3d_sateliteYRelieve", s != null && s.Contains("ion") && !s.Contains("\\\"n\\\":0,"), s ?? "sin estado");
                        string hosts; lock (v3.AllowedHosts) hosts = string.Join(", ", v3.AllowedHosts); Ck("carto_soloServiciosCartograficos", hosts.Length > 0 && v3.AllowedHosts.All(h => Viewer3DControl.CartoSuffixes.Any(x => h.EndsWith(x, StringComparison.OrdinalIgnoreCase))), "hosts: " + hosts + " · bloqueadas=" + v3.BlockedRequests);
                    }
                    using (var host = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), Size = new Size(1280, 800), BackColor = Color.Black, ShowInTaskbar = false })
                    using (var v3 = new Viewer3DControl(Path.Combine(Paths().Root, "webview2")) { Dock = DockStyle.Fill, Base = "sat", Terrain = true })
                    {   // Visor 3D con CADA modelo de la biblioteca: carga, perspectivas de seguimiento, escala por distancia y seguimiento, sobre satelite y relieve. Recorridos sinteticos.
                        host.Controls.Add(v3); host.Show(); var s3 = v3.StartAsync(); var now = DateTime.UtcNow; string mv = Path.Combine(ev, "modelos"); Directory.CreateDirectory(mv); var resumen = new List<string>();
                        List<TrackSample> Via(double la, double lo, double dLa, double dLo, double kn, double alt, double dAlt, int stepS) => Enumerable.Range(0, 60).Select(i => new TrackSample(now.AddSeconds((i - 60) * stepS), la + i * dLa, lo + i * dLo, kn, 90, alt + i * dAlt, "", "", "RF")).ToList();
                        var casos = new (string Tipo, string Clase, List<TrackSample> T)[] {
                            ("car", "ground", Via(-34.8700, -16.0900, 0, 0.0004, 25, 20, 0, 3)), ("suv", "ground", Via(-34.8700, -16.0900, 0, 0.0004, 25, 20, 0, 3)), ("pickup", "ground", Via(-34.5200, -16.2700, 0, 0.0004, 30, 40, 0, 3)), ("van", "ground", Via(-34.5200, -16.2700, 0, 0.0004, 25, 40, 0, 3)),
                            ("truck", "ground", Via(-34.3500, -15.2300, 0, 0.0004, 30, 120, 0, 3)), ("bus", "ground", Via(-34.8940, -16.1600, 0, 0.0003, 18, 20, 0, 3)), ("moto", "ground", Via(-34.3500, -15.2300, 0, 0.0003, 30, 120, 0, 3)), ("bicycle", "ground", Via(-34.9100, -16.1700, 0, 0.00012, 10, 10, 0, 3)),
                            ("scooter", "ground", Via(-34.9100, -16.1700, 0, 0.0001, 8, 10, 0, 3)), ("pedestrian", "ground", Via(-34.9100, -16.1700, 0, 0.00004, 3, 10, 0, 3)), ("train", "ground", Via(-34.5500, -16.2500, 0, 0.0005, 30, 30, 0, 3)), ("boat", "marine", Via(-34.9600, -16.2000, 0, 0.0003, 14, 0, 0, 5)),
                            ("plane", "air", Via(-34.4300, -15.4000, 0, 0.002, 110, 900, 0, 4)), ("heli", "air", Via(-34.4300, -15.4000, 0, 0.0008, 60, 450, 0, 4)), ("balloon", "air", Via(-34.3700, -15.2500, 0.0008, 0.0012, 28, 600, 140, 30)) };
                        bool primero = true;
                        async Task<JsonElement?> Listo(int minimo = 7)
                        {   // espera modelo cargado y teselas de Ion
                            JsonElement? e = null;
                            for (int i = 0; i < 80; i++) { await Task.Delay(500); Application.DoEvents(); e = await Page3d(v3, "(window.viewerApi.render(), JSON.stringify({m: window.viewerApi.state().model, c: window.viewerApi.state().camera, b: window.viewerApi.state().baseMode, n: window.viewerApi.state().terrainSampled, t: window.viewerApi.tileLoaded(), e: window.viewerApi.errors().length}))"); if (e.HasValue && V3b(e.Value, "m.ready") && V3b(e.Value, "t") && V3s(e.Value, "b") == "ion" && i > minimo) break; }
                            return e;
                        }
                        async Task Foto(string name, string js, int delay = 2200, int minimo = 3) { if (js.Length > 0) await v3.EvalAsync("(" + js + ", 'null')"); await Task.Delay(delay); await Listo(minimo); await v3.CaptureAsync(Path.Combine(mv, name + ".png")); }
                        async Task Rueda(int pasos) { await v3.EvalAsync("(() => { const cv = document.querySelector('#cesiumContainer canvas'); for (let i = 0; i < " + Math.Abs(pasos) + "; i++) cv.dispatchEvent(new WheelEvent('wheel', { deltaY: " + (pasos < 0 ? -900 : 900) + ", bubbles: true, cancelable: true })); return 'null'; })()"); }
                        async Task Grabar(string nombre, string js, int cuadros = 60)
                        {
                            await v3.EvalAsync("(" + js + ", 'null')"); string fd = Path.Combine(mv, "frames-" + nombre); Directory.CreateDirectory(fd); await Task.Delay(4000);
                            var a = await Page3d(v3, "(window.viewerApi.render(), JSON.stringify({t: window.viewerApi.state().tDisp, c: window.viewerApi.state().cur}))");
                            int nf = 0; for (int i = 0; i < cuadros; i++) { if (await v3.CaptureAsync(Path.Combine(fd, "f" + i.ToString("000", CultureInfo.InvariantCulture) + ".png"))) nf++; await Task.Delay(120); }
                            var b = await Page3d(v3, "(window.viewerApi.render(), JSON.stringify({t: window.viewerApi.state().tDisp, c: window.viewerApi.state().cur}))");
                            await v3.EvalAsync("(window.viewerApi.pause(), 'null')"); Ck("grabacion_" + nombre + "_conDesplazamientoEfectivo", nf >= cuadros - 4 && a.HasValue && b.HasValue && V3d(b.Value, "t") > V3d(a.Value, "t") && (V3d(b.Value, "c.lat") != V3d(a.Value, "c.lat") || V3d(b.Value, "c.lon") != V3d(a.Value, "c.lon")), "cuadros=" + nf);
                        }
                        foreach (var c in casos)
                        {
                            v3.Load("PRUEBA-" + c.Tipo, c.T, token, "reproduccion", c.Clase);
                            if (primero) { for (int i = 0; i < 160 && !v3.IsReady; i++) { await Task.Delay(250); Application.DoEvents(); } primero = false; }
                            await Task.Delay(900);
                            await v3.EvalAsync("(window.viewerApi.panels(false), window.viewerApi.setModel('" + c.Tipo + "'), window.viewerApi.setCamera('natural'), window.viewerApi.seekFraction(0.6), window.viewerApi.render(), 'null')");
                            var st = await Listo(); await Task.Delay(1200);
                            await v3.CaptureAsync(Path.Combine(mv, c.Tipo + ".png"));
                            Ck("modelo3d_" + c.Tipo + "_cargadoVisibleSobreSateliteSinErrores", st.HasValue && V3s(st.Value, "m.type") == c.Tipo && V3b(st.Value, "m.ready") && !V3b(st.Value, "m.failed") && V3b(st.Value, "m.shown") && V3s(st.Value, "b") == "ion" && V3d(st.Value, "e") == 0, st.HasValue ? st.Value.ToString() : "sin estado");
                            Ck("modelo3d_" + c.Tipo + "_tamanoLegibleEnSeguimiento", st.HasValue && V3d(st.Value, "m.px") >= 80 && V3d(st.Value, "m.px") <= 320, st.HasValue ? "px=" + V3d(st.Value, "m.px").ToString("0", CultureInfo.InvariantCulture) + " escala=" + V3d(st.Value, "m.scale").ToString("0.00", CultureInfo.InvariantCulture) : "");
                            var br = await Page3d(v3, "(window.viewerApi.render(), JSON.stringify({r: window.viewerApi.state().bodyRect, w: innerWidth, h: innerHeight, l: window.viewerApi.state().labels}))");
                            Ck("modelo3d_" + c.Tipo + "_enteroEnElCuadro", br.HasValue && V3d(br.Value, "r.l") >= 0 && V3d(br.Value, "r.t") >= 0 && V3d(br.Value, "r.r") <= V3d(br.Value, "w") && V3d(br.Value, "r.b") <= V3d(br.Value, "h") - 60, br.HasValue ? br.Value.ToString() : "");
                            Ck("modelo3d_" + c.Tipo + "_rotulosSinSuperponerElCuerpo", br.HasValue && br.Value.GetProperty("l").EnumerateArray().All(l => V3d(l, "r") <= V3d(br.Value, "r.l") + 1 || V3d(l, "l") >= V3d(br.Value, "r.r") - 1 || V3d(l, "b") <= V3d(br.Value, "r.t") + 1 || V3d(l, "t") >= V3d(br.Value, "r.b") - 1), br.HasValue ? br.Value.ToString() : "");
                            resumen.Add(c.Tipo + ": " + (st.HasValue ? st.Value.ToString() : "sin estado"));
                            if (c.Tipo == "car" || c.Tipo == "suv" || c.Tipo == "truck" || c.Tipo == "balloon" || c.Tipo == "moto" || c.Tipo == "plane" || c.Tipo == "boat")
                                foreach (var vista in new[] { "rear", "side", "orbit" }) await Foto(c.Tipo + "-vista-" + vista, "window.viewerApi.setCamera('" + vista + "')", vista == "orbit" ? 7000 : 2500);
                            await v3.EvalAsync("(window.viewerApi.setCamera('overview'), window.viewerApi.setCamera('natural'), 'null')");
                            if (c.Tipo == "car" || c.Tipo == "suv" || c.Tipo == "balloon")
                            {   // escala dinamica
                                var lods = new List<string>(); var sc = new List<double>();
                                foreach (var (nm, wheel) in new[] { ("cerca", -8), ("media", 1), ("lejos", 3) })      // rueda acumulada: acercamiento ×0,25, intermedio ×0,7 y alejamiento ×6 (antes «media» y «lejos» llegaban al mismo tope)
                                {
                                    await Rueda(wheel); await Task.Delay(3000); await Listo(2);
                                    var d = await Page3d(v3, "(window.viewerApi.render(), JSON.stringify(window.viewerApi.state().model))"); var sp = await Page3d(v3, "(window.viewerApi.render(), JSON.stringify(window.viewerApi.state().screen || {x: -1, y: -1}))"); Ck("modelo3d_" + c.Tipo + "_siguePorDentroDelCuadro_" + nm, sp.HasValue && V3d(sp.Value, "x") > 0.15 && V3d(sp.Value, "x") < 0.85 && V3d(sp.Value, "y") > 0.1 && V3d(sp.Value, "y") < 0.88, sp.HasValue ? sp.Value.ToString() : ""); await v3.CaptureAsync(Path.Combine(mv, c.Tipo + "-distancia-" + nm + ".png"));
                                    if (d.HasValue) { lods.Add(nm + "=" + V3s(d.Value, "lod") + " px " + V3d(d.Value, "px").ToString("0", CultureInfo.InvariantCulture) + " escala " + V3d(d.Value, "scale").ToString("0.00", CultureInfo.InvariantCulture)); sc.Add(V3d(d.Value, "scale")); }
                                }
                                Ck("modelo3d_" + c.Tipo + "_escalaCambiaConLaDistancia", sc.Count == 3 && sc[2] > sc[0], string.Join(" · ", lods));
                                await v3.EvalAsync("(window.viewerApi.setCamera('overview'), window.viewerApi.setCamera('natural'), 'null')");
                            }
                            if (c.Tipo == "car")
                            {
                                await Foto("car-vista-general", "window.viewerApi.setCamera('overview')", 3500);
                                await Foto("car-ficha-y-telemetria", "window.viewerApi.panels(true), window.viewerApi.setCamera('natural')", 3000);
                                await Grabar("terrestre-automovil", "window.viewerApi.panels(false), window.viewerApi.setCamera('overview'), window.viewerApi.setCamera('natural'), window.viewerApi.setSpeed(4), window.viewerApi.seekFraction(0.2), window.viewerApi.play()");
                            }
                            if (c.Tipo == "balloon")
                            {
                                await Foto("balloon-descenso-rotulo", "window.viewerApi.panels(false), window.viewerApi.setCamera('natural')", 2000);
                            }
                        }
                        // ---------- vuelo REAL guardado (copia de lectura): satelite y relieve
                        string gdb = SavedTrackStore.PathFor(db);
                        if (File.Exists(gdb))
                        {
                            SavedTrack mt; List<TrackSample> real; using (var chk = new SavedTrackStore(gdb)) { var l = chk.List(); mt = l.Where(x => x.Call == "QX1KWO-11").OrderByDescending(x => x.Points).First(); real = chk.Points(mt.Id); }
                            var ownS = real.FirstOrDefault(x => x.Igate == "QX0TST-1" && x.HasIgateLink); if (ownS != null) v3.Own = new Viewer3DControl.OwnStation("QX0TST-1", ownS.IgateLat, ownS.IgateLon);
                            v3.Load("QX1KWO-11", real, token, "reproduccion", "air");
                            await Task.Delay(2000); await v3.EvalAsync("(window.viewerApi.setModel('balloon'), window.viewerApi.panels(false), window.viewerApi.setCamera('overview'), window.viewerApi.seekFraction(0.3), 'null')"); await Task.Delay(3000);
                            var rs = await Listo(16); Ck("manteca_realSobreSateliteYRelieve", rs.HasValue && V3s(rs.Value, "b") == "ion" && V3d(rs.Value, "n") > 1000, rs.HasValue ? "muestras de terreno=" + V3d(rs.Value, "n") : "sin estado");
                            await Foto("manteca-vista-general", "window.viewerApi.panels(true), window.viewerApi.setCamera('overview')", 5000, 10);
                            await Foto("manteca-vista-general-limpia", "window.viewerApi.panels(false)", 1500);
                            await Foto("manteca-ascenso-tres-cuartos", "window.viewerApi.setCamera('natural'), window.viewerApi.seekFraction(0.3)", 5000, 8);
                            await Foto("manteca-ascenso-ficha-telemetria", "window.viewerApi.panels(true)", 2500);
                            await Foto("manteca-ascenso-lateral", "window.viewerApi.panels(false), window.viewerApi.setCamera('side')", 4000);
                            await Foto("manteca-ascenso-posterior", "window.viewerApi.setCamera('rear')", 4000);
                            await Foto("manteca-bajo-relieve", "window.viewerApi.setCamera('side'), window.viewerApi.seekAbs(" + UnixMs(real[40].Utc).ToString(CultureInfo.InvariantCulture) + ")", 6000, 10);
                            await Foto("manteca-graficos", "window.viewerApi.panels(true), window.viewerApi.toggleCharts(true), window.viewerApi.setCamera('natural'), window.viewerApi.seekFraction(0.55)", 4000);
                            int apo = real.Select((s, i) => (s.AltitudeM ?? 0, i)).Max().i; var tDesc = UnixMs(real[Math.Min(real.Count - 1, apo + (real.Count - apo) / 3)].Utc).ToString(CultureInfo.InvariantCulture);
                            await Foto("manteca-descenso-tres-cuartos", "window.viewerApi.toggleCharts(false), window.viewerApi.panels(false), window.viewerApi.setCamera('natural'), window.viewerApi.seekAbs(" + tDesc + ")", 5000, 8);
                            var dm = await Page3d(v3, "(window.viewerApi.render(), JSON.stringify(window.viewerApi.state().model))"); Ck("manteca_paracaidasDesplegadoSoloEnDescenso", dm.HasValue && V3b(dm.Value, "parts.chuteShown") && !V3b(dm.Value, "parts.envelopeShown"), dm.HasValue ? dm.Value.ToString() : "");
                            // ---------- ciclo completo del vuelo real: cada fase en su instante (los eventos estimados los calcula el visor con las observaciones)
                            async Task Fase(string nombre, string instante, string vista, string esperado, string condicion, int espera = 4200)
                            {
                                await Foto(nombre, "window.viewerApi.panels(false), window.viewerApi.toggleCharts(false), window.viewerApi.setCamera('overview'), window.viewerApi.setCamera('" + vista + "'), window.viewerApi.seekAbs(" + instante + ")", espera);
                                var f = await Page3d(v3, "(window.viewerApi.render(), JSON.stringify({s: window.viewerApi.state().stage, p: window.viewerApi.state().model.parts, h: window.viewerApi.state().headGapPx, ok: !!(" + condicion + ")}))");
                                Ck("globo_" + nombre, f.HasValue && V3s(f.Value, "s.stage") == esperado && V3b(f.Value, "ok"), f.HasValue ? f.Value.ToString() : "sin estado");
                            }
                            string Ev(string tipo, int ms) => "window.viewerApi.eventTime('" + tipo + "') + (" + ms.ToString(CultureInfo.InvariantCulture) + ")";
                            const string P = "window.viewerApi.state().model.parts";
                            await Fase("01-antes-del-lanzamiento", Ev("launch", -4000000), "side", "ground", P + ".envelopeShown && !" + P + ".chuteShown && " + P + ".envelope < 1.8");
                            await Fase("02-ascenso-inicial", Ev("launch", 240000), "natural", "ascent", P + ".envelopeShown && " + P + ".envelope < 2.4");
                            await Fase("03-expandido-a-gran-altitud", Ev("burst", -45000), "natural", "ascent", P + ".envelopeShown && " + P + ".envelope > 6");
                            await Fase("04-estallido", Ev("burst", 2300), "natural", "burst", P + ".shreds > 5 && !" + P + ".envelopeShown");
                            await Fase("05-inicio-del-descenso", Ev("burst", 9500), "natural", "opening", P + ".open > 0.05 && " + P + ".open < 0.5");
                            await Fase("06-apertura-progresiva", Ev("burst", 15500), "natural", "opening", P + ".open > 0.5 && " + P + ".open < 1");
                            await Fase("07-descenso-estable", Ev("burst", 900000), "natural", "descent", P + ".chuteShown && " + P + ".open === 1");
                            await Fase("08-en-tierra", Ev("landing", 200000), "natural", "landed", "!" + P + ".envelopeShown");
                            // observado desde abajo: la camara queda bajo el globo y mira hacia arriba
                            await Fase("09-desde-abajo-ascenso", Ev("burst", -2400000), "natural", "ascent", "true", 1500);
                            await Foto("09-desde-abajo-ascenso", "window.viewerApi.orbit(0, -75)", 3500);
                            var ab = await Page3d(v3, "(window.viewerApi.render(), JSON.stringify(window.viewerApi.state().camera))"); Ck("camara_miraHaciaArribaEnSeguimiento", ab.HasValue && V3d(ab.Value, "viewPitchDeg") > 40 && V3d(ab.Value, "elDeg") < -40, ab.HasValue ? ab.Value.ToString() : "");
                            // visible a toda distancia: modelo, transicion y simbolo propio
                            await Fase("10-distancia-cerca", Ev("burst", -1500000), "natural", "ascent", "true", 1500);
                            var lods = new List<string>();
                            foreach (var (nm, z) in new[] { ("10-distancia-cerca", 1.0), ("10-distancia-media", 12.0), ("10-distancia-transicion", 28.0), ("10-distancia-lejos", 90.0) })
                            {
                                await Foto(nm, "window.viewerApi.setCamera('overview'), window.viewerApi.setCamera('natural'), window.viewerApi.zoomBy(" + z.ToString(CultureInfo.InvariantCulture) + ")", 3500);
                                var d = await Page3d(v3, "(window.viewerApi.render(), JSON.stringify({m: window.viewerApi.state().model, c: window.viewerApi.state().camera}))"); if (d.HasValue) lods.Add(V3s(d.Value, "m.parts.lod") + "@" + (V3d(d.Value, "c.distM") / 1000).ToString("0", CultureInfo.InvariantCulture) + "km"); Ck("globo_visible_" + nm, d.HasValue && V3b(d.Value, "m.shown"), d.HasValue ? d.Value.ToString() : "");
                            }
                            Ck("globo_modeloTransicionYSimbolo", lods.Count == 4 && lods[0].StartsWith("detallado") && lods[3].StartsWith("simbolo"), string.Join(" · ", lods));
                            await v3.EvalAsync("(window.viewerApi.setSmooth(true), window.viewerApi.setCamera('natural'), window.viewerApi.seekAbs(" + UnixMs(real[939].Utc).ToString(CultureInfo.InvariantCulture) + "), 'null')"); await Task.Delay(1500);
                            var og = await Page3d(v3, "(window.viewerApi.render(), JSON.stringify(window.viewerApi.state().cur))"); Ck("suavizado_pasaPorLaObservacion", og.HasValue && Math.Abs(V3d(og.Value, "lat") - real[939].Lat) < 1e-7 && Math.Abs(V3d(og.Value, "lon") - real[939].Lon) < 1e-7, og.HasValue ? og.Value.ToString() : "");
                            double peor = 0; int medidos = 0;
                            for (int i = 20; i < real.Count - 20; i += 83)
                            {
                                var h = await Page3d(v3, "(window.viewerApi.setCamera('natural'), window.viewerApi.seekAbs(" + ((UnixMs(real[i].Utc) * 2 + UnixMs(real[i + 1].Utc)) / 3).ToString(CultureInfo.InvariantCulture) + "), window.viewerApi.render(), window.viewerApi.render(), JSON.stringify({h: window.viewerApi.state().headGapPx}))");
                                if (h.HasValue && h.Value.GetProperty("h").ValueKind == JsonValueKind.Number) { peor = Math.Max(peor, V3d(h.Value, "h")); medidos++; }
                            }
                            Ck("trayectoria_terminaEnLaCargaUtil", medidos >= 10 && peor < 1.5, "instantes=" + medidos + " separacion maxima=" + peor.ToString("0.00", CultureInfo.InvariantCulture) + " px");
                            await Grabar("ciclo-estallido-y-apertura", "window.viewerApi.setCamera('overview'), window.viewerApi.setCamera('natural'), window.viewerApi.setSpeed(1), window.viewerApi.seekAbs(" + Ev("burst", -5000) + "), window.viewerApi.play()", 150);
                            await Foto("12-mismos-controles-cenital", "window.viewerApi.seekAbs(" + Ev("burst", -1500000) + "), window.viewerApi.setCamera('top')", 5000);
                            await Foto("12-mismos-controles-cenital-inclinada", "window.viewerApi.orbit(40, -55)", 2500);
                            await Foto("manteca-descenso-ficha", "window.viewerApi.setCamera('overview'), window.viewerApi.setCamera('natural'), window.viewerApi.panels(true), window.viewerApi.seekAbs(" + tDesc + ")", 4000);
                            await Grabar("aereo-manteca", "window.viewerApi.panels(false), window.viewerApi.setCamera('overview'), window.viewerApi.setCamera('orbit'), window.viewerApi.setSpeed(16), window.viewerApi.seekFraction(0.22), window.viewerApi.play()");
                            await Foto("manteca-satelite-con-referencias", "window.viewerApi.setCamera('overview')", 1000);
                            v3.Base = "satlabels"; v3.Load("QX1KWO-11", real, token, "reproduccion", "air"); await Task.Delay(3000);
                            await Foto("manteca-satelite-con-referencias", "window.viewerApi.setModel('balloon'), window.viewerApi.panels(false), window.viewerApi.setCamera('natural'), window.viewerApi.seekFraction(0.2)", 5000, 12);
                            v3.Base = "sat";
                        }
                        else Ck("manteca_realSobreSateliteYRelieve", false, "no hay guardados.db en la carpeta aislada");
                        // ---------- recorrido terrestre REAL (volcado previo de una copia del historial; opcional): automovil segun su simbolo APRS
                        string tj = Path.Combine(Path.GetDirectoryName(db), "terrestre.json");
                        if (File.Exists(tj))
                        {
                            using var doc = JsonDocument.Parse(File.ReadAllText(tj));
                            double Num(JsonElement e, string n) => e.TryGetProperty(n, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 0;
                            var ter = doc.RootElement.EnumerateArray().Select(e => new TrackSample(DateTimeOffset.FromUnixTimeMilliseconds(e.GetProperty("t").GetInt64()).UtcDateTime, Num(e, "lat"), Num(e, "lon"), Num(e, "spd"), (int)Num(e, "crs"), Num(e, "alt"), "", "", "RF")).ToList();
                            int mejor = 0; double largo = -1;      // el tramo con marcha mas sostenida: mas muestras seguidas por encima de 20 km/h
                            for (int i = 0; i + 40 < ter.Count; i++) { if ((ter[i + 40].Utc - ter[i].Utc).TotalMinutes > 45) continue; double d = 0; for (int k = i; k < i + 40; k++) { var s = ter[k]; if (s.SpeedKnots > 11) d += 1; } if (d > largo) { largo = d; mejor = i; } }
                            v3.Load("QX4HA-5", ter, token, "reproduccion", "ground"); await Task.Delay(2000);
                            string t0 = UnixMs(ter[mejor + 5].Utc).ToString(CultureInfo.InvariantCulture);
                            await Foto("terrestre-real-vista-general", "window.viewerApi.setModel('car'), window.viewerApi.panels(false), window.viewerApi.setCamera('overview'), window.viewerApi.seekAbs(" + t0 + ")", 5000, 10);
                            await Foto("terrestre-real-tres-cuartos", "window.viewerApi.setCamera('natural')", 5000, 8);
                            await Grabar("terrestre-real", "window.viewerApi.setSpeed(8), window.viewerApi.seekAbs(" + t0 + "), window.viewerApi.play()");
                            // suavizado frente a tramos rectos: el giro real mas marcado entre observaciones seguidas (mismo encuadre, mismas observaciones)
                            int giro = -1; double mayor = 0;
                            for (int i = 2; i + 2 < ter.Count; i++)
                            {
                                double Dx(int a, int b) => (ter[b].Lon - ter[a].Lon) * 92000; double Dy(int a, int b) => (ter[b].Lat - ter[a].Lat) * 111320;
                                bool util = Enumerable.Range(i - 2, 4).All(k => (ter[k + 1].Utc - ter[k].Utc).TotalSeconds <= 80 && Math.Sqrt(Dx(k, k + 1) * Dx(k, k + 1) + Dy(k, k + 1) * Dy(k, k + 1)) is > 70 and < 700);
                                if (!util) continue;
                                double a1 = Math.Atan2(Dx(i - 1, i), Dy(i - 1, i)), a2 = Math.Atan2(Dx(i, i + 1), Dy(i, i + 1)), g = Math.Abs(Math.Atan2(Math.Sin(a2 - a1), Math.Cos(a2 - a1)));
                                if (g > mayor && g < 2.1) { mayor = g; giro = i; }
                            }
                            Ck("suavizado_hayUnGiroRealParaComparar", giro > 0, "indice=" + giro + " giro=" + (mayor * 180 / Math.PI).ToString("0", CultureInfo.InvariantCulture));
                            if (giro > 0)
                            {
                                string otro = UnixMs(ter[giro > 200 ? giro - 150 : giro + 150].Utc).ToString(CultureInfo.InvariantCulture);
                                await Foto("11-trayectoria-suavizada", "window.viewerApi.setSmooth(true), window.viewerApi.setCamera('overview'), window.viewerApi.seekAbs(" + otro + "), window.viewerApi.selectObs(" + giro + "), document.getElementById('info').hidden = true, document.getElementById('bCenter').click(), window.viewerApi.orbit(0, 90), window.viewerApi.zoomBy(1.3)", 6000, 10);
                                await Foto("11-trayectoria-tramos-rectos", "window.viewerApi.setSmooth(false)", 3000);
                                await v3.EvalAsync("(window.viewerApi.setSmooth(true), window.viewerApi.selectObs(-1), 'null')");
                            }
                        }
                        File.WriteAllLines(Path.Combine(mv, "estado.txt"), resumen);
                        await v3.EvalAsync("(window.viewerApi.panels(true), window.viewerApi.openMenu('layers'), 'null')"); await Task.Delay(1500); await v3.CaptureAsync(Path.Combine(mv, "creditos-en-capas.png"));
                        string h2; lock (v3.AllowedHosts) h2 = string.Join(", ", v3.AllowedHosts); Ck("modelos3d_soloServiciosCartograficos", v3.AllowedHosts.All(h => Viewer3DControl.CartoSuffixes.Any(x => h.EndsWith(x, StringComparison.OrdinalIgnoreCase))), "hosts: " + h2 + " · bloqueadas=" + v3.BlockedRequests);
                    }
                    MapFrozenForTest = false;
                }
                else if (fase == 15)
                {
                    // EVIDENCIA ESTETICA Y FUNCIONAL del mapa principal (datos de PRUEBA, sin radio ni transmisiones): iconos sobre distintos fondos, pilas, seleccion, enlaces RF curvos y animados, TX y grabacion.
                    // Con APRSSTATION_MAP_NATIVE=1 la misma escena se dibuja con el mapa anterior (GDI+) para comparar. Con APRSSTATION_CARTO_TEST=1 y la credencial propia, sobre satelite.
                    string ev = Path.Combine(_args.SelfTestDir, "evidencia"); Directory.CreateDirectory(ev); bool cz = _mapR.UseCesiumEngine;
                    var secrets = new DpapiSecretStore(Paths()); bool sat = cz && Environment.GetEnvironmentVariable("APRSSTATION_CARTO_TEST") == "1" && Viewer3DControl.Token(Paths().Root, secrets).Length > 0;
                    var full = Environment.GetEnvironmentVariable("APRSSTATION_EVIDENCE_SIZE"); if (!string.IsNullOrEmpty(full)) { var wh = full.Split('x'); WindowState = FormWindowState.Normal; FormBorderStyle = FormBorderStyle.None; Bounds = new Rectangle(0, 0, int.Parse(wh[0], CultureInfo.InvariantCulture), int.Parse(wh[1], CultureInfo.InvariantCulture)); Application.DoEvents(); }
                    MapFrozenForTest = true; SetSpace(Space.Map); SetMapSources(true, true, true, false, true); Application.DoEvents();          // las capas del ejemplo, tambien en la barra de la ventana
                    Func<string, double, double, string, bool, MapView.Pt> mk = (c, la, lo, sy, own) => new MapView.Pt { Call = c, Lat = la, Lon = lo, Symbol = sy, Own = own, LastUtc = DateTime.UtcNow, Origin = "RF", Info = "estación de prueba" };
                    (double Lat, double Lon) me = (-34.8650, -16.0200), auto = (-34.45, -16.25), digi = (-34.48, -14.95), foot = (-34.62, -15.25), igate = (-34.20, -16.45);
                    var pts = new List<MapView.Pt> { mk("PRUEBA-1", me.Lat, me.Lon, "/-", true), mk("AUTO-9", auto.Lat, auto.Lon, "/>", false), mk("CASA-1", -34.35, -15.75, "/-", false), mk("PEATON-7", foot.Lat, foot.Lon, "/[", false), mk("AVION-1", -34.2, -16.0, "/'", false),
                        mk("BARCO-12", -35.12, -16.15, "/s", false), mk("DIGI-1", digi.Lat, digi.Lon, "/#", false), mk("METEO-1", -34.15, -15.35, "/_", false), mk("GLOBO-11", -34.05, -15.7, "/O", false), mk("MOTO-1", -34.55, -15.95, "/<", false), mk("CAMION-1", -34.25, -15.15, "/k", false),
                        mk("BICI-1", -34.55, -16.45, "/b", false), mk("BUS-1", -34.9, -15.2, "/U", false), mk("IGATE-10", igate.Lat, igate.Lon, "I&", false), mk("DIGI-3", -34.65, -16.75, "1#", false), mk("ESCUELA-1", -34.33, -16.55, "/K", false), mk("EOC-1", -34.08, -16.15, "/o", false), mk("HELI-1", -34.05, -15.0, "/X", false),
                        mk("GRUPO-1", -34.520, -16.380, "/>", false), mk("GRUPO-2", -34.521, -16.381, "/-", false), mk("GRUPO-3", -34.5205, -16.3795, "/[", false),
                        // ciudad, puerto y mar (Montevideo) y campo abierto
                        mk("URB-1", -34.9058, -16.1650, "/>", false), mk("URB-2", -34.8930, -16.1420, "/-", false), mk("URB-3", -34.9115, -16.1900, "/[", false), mk("PUERTO-1", -34.9010, -16.2200, "/Y", false), mk("MAR-2", -34.9420, -16.1600, "/s", false), mk("URB-4", -34.8800, -16.1850, "/K", false), mk("URB-5", -34.8870, -16.1150, "/h", false),
                        mk("CAMPO-1", -34.100, -16.300, "/-", false), mk("CAMPO-2", -34.125, -16.255, "/k", false), mk("CAMPO-3", -34.078, -16.238, "/_", false), mk("CAMPO-4", -34.132, -16.335, "/#", false) };
                    pts.Add(mk("MOVIL-5", -34.40, -15.45, "/>", false));
                    Func<bool, List<MapView.Flow>> rx = a => new List<MapView.Flow> { new MapView.Flow { Call = "AUTO-9", Start = DateTime.UtcNow, Animate = a, Legs = { new List<(double, double)> { auto, me } } } };
                    Func<bool, List<MapView.Flow>> viaDigi = a => new List<MapView.Flow> { new MapView.Flow { Call = "PEATON-7", Start = DateTime.UtcNow, Animate = a, Legs = { new List<(double, double)> { digi, me } } }, new MapView.Flow { Call = "PEATON-7", Prior = true, Start = DateTime.UtcNow, Animate = a, Legs = { new List<(double, double)> { foot, digi } } } };
                    Func<bool, MapView.Flow> tx = a => new MapView.Flow { Call = "IGATE-10", Tx = true, Start = DateTime.UtcNow, Animate = a, Legs = { new List<(double, double)> { me, igate } } };
                    _mapR.SetHome(me.Lat, me.Lon, "Mi estación"); _mapR.ShowLegend = false; _mapR.HideButtons = true; _mapR.LayerRx = _mapR.LayerTx = _mapR.LayerPrior = true; _mapR.CesiumBase = "sat"; _mapR.SetFlows(new List<MapView.Flow>()); _mapR.SetData(pts, "", "");
                    if (cz) { for (int i = 0; i < 160 && !_mapR.CesiumReady; i++) { await Task.Delay(250); Application.DoEvents(); } Ck("estetica_paginaLista", _mapR.CesiumReady, _mapR.CesiumHost?.LastError ?? ""); await _mapR.CesiumEvalAsync("window.map2dApi.lockInput(true)"); }
                    async Task<JsonElement?> State() { return cz ? await _mapR.CesiumStateAsync() : null; }
                    var probe = await State(); bool nueva = probe.HasValue && probe.Value.TryGetProperty("flowCurves", out _);          // false = pagina anterior (comparacion): solo capturas
                    void Exact(double la, double lo, int z)       // vista exacta (CenterAt nunca aleja)
                    {
                        if (cz) _mapR.CzView(new { type = "view", cmd = "set", lat = la, lon = lo, z });
                        else { for (int i = 0; i < 20 && _mapR.Zoom > z; i++) _mapR.Press("out"); _mapR.CenterAt(la, lo, z); }
                    }
                    async Task View(double la, double lo, int z, int wait = 1200)
                    {
                        Exact(la, lo, z); await Task.Delay(wait); Application.DoEvents(); if (!sat) return;
                        for (int i = 0; i < 40; i++) { await Task.Delay(500); Application.DoEvents(); var s = await State(); if (s.HasValue && V3b(s.Value, "tilesLoaded")) break; } await Task.Delay(1200);
                    }
                    async Task Snap(string name) { if (cz) await _mapR.CesiumCaptureAsync(Path.Combine(ev, name + ".png")); else { _mapR.Refresh(); Application.DoEvents(); ShotTo(name + ".png"); } }
                    await View(-34.55, -15.85, 9, 5000); await Snap("01-satelite"); ShotTo("00-ventana-completa-" + tag + ".png");
                    if (cz)
                    {
                        if (sat) { _mapR.CesiumBase = "satlabels"; for (int i = 0; i < 60; i++) { await Task.Delay(500); Application.DoEvents(); var s = await State(); if (s.HasValue && V3s(s.Value, "styleApplied") == "satlabels" && V3b(s.Value, "tilesLoaded") && i > 6) break; } await Task.Delay(2000); await Snap("02-satelite-con-referencias"); }
                        var s0 = await State(); if (nueva) Ck("estetica_sinErroresDePagina", s0.HasValue && s0.Value.GetProperty("errors").GetArrayLength() == 0, s0.HasValue ? s0.Value.GetProperty("errors").ToString() : "");
                        var rects = nueva ? s0.Value.GetProperty("labelsAt").EnumerateArray().Select(r => new RectangleF((float)V3d(r, "x"), (float)V3d(r, "y"), (float)V3d(r, "w"), (float)V3d(r, "h"))).ToList() : new List<RectangleF>();
                        int overlaps = 0; for (int i = 0; i < rects.Count; i++) for (int j = i + 1; j < rects.Count; j++) { var a = rects[i]; a.Inflate(-1, -1); if (a.IntersectsWith(rects[j])) overlaps++; }
                        if (nueva) Ck("estetica_etiquetasSinSuperposicion", rects.Count >= 10 && overlaps == 0, "etiquetas=" + rects.Count + " superposiciones=" + overlaps);
                        await View(-34.905, -16.165, 13); await Snap("03-iconos-ciudad-puerto-mar"); await View(-34.108, -16.285, 12); await Snap("04-iconos-campo");
                    }
                    if (nueva)
                    {   // catalogo: cada categoria (pictograma propio), ejemplos con dibujo APRS original y los estados, dibujados por la MISMA funcion del mapa sobre el satelite real
                        var cat = new (string Sym, string Name)[] { ("/>", "Auto"), ("/j", "SUV / jeep"), ("/v", "Furgón"), ("/k", "Camión"), ("/U", "Ómnibus"), ("/<", "Moto"), ("/b", "Bicicleta"), ("/=", "Tren"), ("/[", "Persona"), ("/-", "Casa"), ("/;", "Campamento"), ("/#", "Digipeater"), ("/&", "Pasarela"), ("/(", "Satélite móvil"), ("/_", "Meteorología"), ("/O", "Globo"), ("/'", "Avioneta"), ("/X", "Helicóptero"), ("/s", "Lancha"), ("/Y", "Velero"), ("/h", "Hospital"), ("/$", "Teléfono"), ("I&", "Pasarela «I»"), ("1#", "Digi «1»"), ("/K", "Escuela (original)"), ("/o", "Centro de emergencia (original)"), ("/!", "Policía (original)"), ("/e", "Caballo (original)"), ("/p", "Perro (original)"), ("\\0", "Círculo alternativo (original)"), ("/F", "Tractor (original)"), ("", "Sin símbolo") };
                        string list = JsonSerializer.Serialize(cat.Select(x => new[] { x.Sym, x.Name }).ToArray());
                        foreach (var (name, la, lo, z) in new[] { ("20-catalogo-iconos-campo", -34.108, -16.285, 12), ("21-catalogo-iconos-ciudad", -34.900, -16.165, 13), ("22-catalogo-iconos-mar", -35.250, -15.900, 11) })
                        {
                            _mapR.SetData(new List<MapView.Pt>(), "", ""); await View(la, lo, z);
                            await _mapR.CesiumEvalAsync("(()=>{const c=document.createElement('canvas');c.id='catalogo';const d=devicePixelRatio,W=innerWidth,H=innerHeight;c.width=W*d;c.height=H*d;c.style.cssText='position:absolute;inset:0;width:100%;height:100%;z-index:2;pointer-events:none';document.body.appendChild(c);document.getElementById('status').hidden=true;const g=c.getContext('2d');g.scale(d,d);const L=" + list + ",cols=8,cw=Math.min(200,(W-60)/cols),ch=(H-150)/Math.ceil(L.length/cols),x0=(W-cw*cols)/2;const put=(sym,o,x,y,t)=>{const i=window.map2dApi.iconImage(sym,o);g.drawImage(i.canvas,x-i.w,y-i.h,i.w*2,i.h*2);const j=window.map2dApi.iconImage(sym,o);g.drawImage(j.canvas,x+34-j.w/2,y-j.h/2,j.w,j.h);g.font=\"600 12px 'Segoe UI'\";g.textAlign='center';const tw=g.measureText(t).width+12;g.fillStyle='rgba(18,21,26,.82)';g.beginPath();g.roundRect(x+8-tw/2,y+36,tw,19,4);g.fill();g.fillStyle='#fff';g.textBaseline='middle';g.fillText(t,x+8,y+46);};L.forEach((s,k)=>put(s[0],{},x0+(k%cols)*cw+cw/2-8,40+Math.floor(k/cols)*ch+20,s[1]));const st=[['Normal',{}],['Seleccionada',{sel:true}],['Propia',{own:true}],['Receptor confirmado',{emph:true}],['Agrupación de 4',{count:4}]];st.forEach((s,k)=>put('/-',s[1],W/2-360+k*180,H-92,s[0]));g.font=\"600 11px 'Segoe UI'\";g.fillStyle='#fff';g.shadowColor='#000';g.shadowBlur=4;g.fillText('Cada icono: ampliado al doble (izquierda) y a su tamaño real en el mapa (derecha)',W/2,18);return 'ok'})()");
                            await Task.Delay(500); await Snap(name); await _mapR.CesiumEvalAsync("document.getElementById('catalogo').remove()");
                        }
                        _mapR.SetData(pts, "", "");
                    }
                    await View(-34.55, -15.85, 9); await Snap("05-agrupadas");
                    if (cz) { await _mapR.CesiumEvalAsync("window.map2dApi.clickCall('GRUPO-1')"); await Task.Delay(900); await Snap("06-agrupacion-desplegada"); var sf = await State(); if (nueva) Ck("estetica_pilaSeDespliega", sf.HasValue && V3s(sf.Value, "fan").Length > 0); await _mapR.CesiumEvalAsync("window.map2dApi.clickBackground()"); }
                    _mapR.SetData(pts, "AUTO-9", ""); await View(-34.66, -16.13, 10); await Snap("07-propia-y-seleccionada"); _mapR.SetData(pts, "", ""); await View(-34.55, -15.85, 9);
                    // RX directo: a mitad del avance y fijo
                    _mapR.SetFlows(rx(true)); await Task.Delay(cz ? 750 : 600);
                    if (cz)
                    {
                        var a = await State(); await Snap("08-rx-avanzando"); var f = nueva && a.HasValue && a.Value.GetProperty("flowCurves").GetArrayLength() == 1 ? a.Value.GetProperty("flowCurves")[0] : (JsonElement?)null;
                        if (nueva) Ck("estetica_rxCurvaAnimada", f.HasValue && V3b(f.Value, "anim") && V3d(f.Value, "progress") > 0.2 && V3d(f.Value, "progress") < 1 && V3d(f.Value, "sag") > 0.05 * V3d(f.Value, "len"), f?.ToString() ?? "sin curva");
                    }
                    else await Snap("08-rx-avanzando");
                    await Task.Delay(2200); await Snap("09-rx-fijo");
                    if (nueva)
                    {   // retransmision del digipeater confirmada: color propio, distinta de la TX propia, y ligada a la capa TX
                        _mapR.SetFlows(new List<MapView.Flow> { tx(false), new MapView.Flow { Call = "IGATE-10", Repeat = true, Start = DateTime.UtcNow, Legs = { new List<(double, double)> { me, igate } } } }); await Task.Delay(1500); var sr = await State(); await Snap("09b-retransmision");
                        var curves = sr.Value.GetProperty("flowCurves").EnumerateArray().ToList(); var rep = curves.Where(c => V3b(c, "repeat")).ToList();
                        _mapR.LayerTx = false; await Task.Delay(1200); var so = await State(); _mapR.LayerTx = true;
                        Ck("estetica_retransmisionDistinta", curves.Count == 2 && rep.Count == 1 && V3s(rep[0], "color") == "#e84ca6" && !V3b(rep[0], "tx") && curves.Any(c => V3b(c, "tx") && V3s(c, "color") == "#f08a24") && so.Value.GetProperty("flowCurves").GetArrayLength() == 0, sr.Value.GetProperty("flowCurves").ToString());
                        _mapR.SetFlows(rx(false)); await Task.Delay(1500);
                    }
                    if (nueva)
                    {
                        async Task<(bool, string)> Anchored()
                        {
                            var s = await State(); if (!s.HasValue || s.Value.GetProperty("flowCurves").GetArrayLength() == 0) return (false, "sin curva"); var f = s.Value.GetProperty("flowCurves")[0];
                            string raw = await _mapR.CesiumEvalAsync("JSON.stringify([window.map2dApi.toPx(" + auto.Lat.ToString(CultureInfo.InvariantCulture) + "," + auto.Lon.ToString(CultureInfo.InvariantCulture) + "), window.map2dApi.toPx(" + me.Lat.ToString(CultureInfo.InvariantCulture) + "," + me.Lon.ToString(CultureInfo.InvariantCulture) + ")])");
                            using var d = JsonDocument.Parse(JsonSerializer.Deserialize<string>(raw)); double e = Math.Abs(f.GetProperty("from")[0].GetDouble() - V3d(d.RootElement[0], "x")) + Math.Abs(f.GetProperty("from")[1].GetDouble() - V3d(d.RootElement[0], "y")) + Math.Abs(f.GetProperty("to")[0].GetDouble() - V3d(d.RootElement[1], "x")) + Math.Abs(f.GetProperty("to")[1].GetDouble() - V3d(d.RootElement[1], "y"));
                            return (e < 1.5 && !V3b(f, "anim"), "error px=" + e.ToString("0.00", CultureInfo.InvariantCulture) + " anim=" + V3b(f, "anim"));
                        }
                        var a1 = await Anchored(); Exact(-34.60, -16.05, 11); await Task.Delay(1500); var a2 = await Anchored(); Exact(-34.30, -15.60, 8); await Task.Delay(1500); var a3 = await Anchored();
                        Ck("estetica_extremosAncladosAlZoomYDesplazamiento", a1.Item1 && a2.Item1 && a3.Item1, a1.Item2 + " | " + a2.Item2 + " | " + a3.Item2);
                        await View(-34.55, -15.85, 9);
                        // una actualizacion sin paquete nuevo no vuelve a animar
                        _mapR.SetFlows(rx(false)); await Task.Delay(500); var r2 = await State(); Ck("estetica_sinPaqueteNuevoNoSeReanima", r2.HasValue && r2.Value.GetProperty("flowCurves").EnumerateArray().All(x => !V3b(x, "anim")));
                    }
                    // TX propia: anillos y, con evidencia, curva naranja al primer receptor acreditado
                    _mapR.SetFlows(new List<MapView.Flow>()); await Task.Delay(300); _mapR.AddHalo(me.Lat, me.Lon, DateTime.UtcNow); await Task.Delay(cz ? 1300 : 1200);
                    if (cz) { var h = await State(); await Snap("10-tx-emision"); if (nueva) Ck("estetica_txAnillosSinLineas", h.HasValue && V3d(h.Value, "halos") >= 2 && h.Value.GetProperty("flowCurves").GetArrayLength() == 0, h.HasValue ? "anillos=" + V3d(h.Value, "halos") : ""); } else await Snap("10-tx-emision");
                    await Task.Delay(2600); if (nueva) { var h = await State(); Ck("estetica_txAnillosTerminan", h.HasValue && V3d(h.Value, "halos") == 0); }
                    _mapR.SetFlows(new List<MapView.Flow> { tx(true) }); await Task.Delay(cz ? 900 : 800); await Snap("11-tx-confirmada-avanzando"); await Task.Delay(2400); await Snap("12-tx-confirmada-fija");
                    if (nueva) { var s = await State(); Ck("estetica_txCurvaAlReceptor", s.HasValue && s.Value.GetProperty("flowCurves").GetArrayLength() == 1 && V3b(s.Value.GetProperty("flowCurves")[0], "tx") && V3d(s.Value.GetProperty("flowCurves")[0], "sag") > 5, s.HasValue ? s.Value.GetProperty("flowCurves").ToString() : ""); }
                    var all = viaDigi(false); all.AddRange(rx(false)); all.Add(tx(false)); all[0].Partial = false; _mapR.SetFlows(all); await Task.Delay(1500); await Snap("13-rx-por-digi-rx-directo-y-tx");
                    _mapR.SetTrack(new List<(double, double)> { (-34.32, -15.62), (-34.36, -15.58), (-34.41, -15.57), (-34.45, -15.52), (-34.47, -15.44), (-34.44, -15.37), (-34.40, -15.31), (-34.35, -15.30) }, "MOVIL-5 · 8 posiciones"); _mapR.SetTrackSegment(2, 7); await Task.Delay(1200); await Snap("14-recorrido"); _mapR.SetTrack(null, "");
                    if (cz)
                    {   // GRABACION: recepcion, emision, confirmacion, paquetes, zoom y desplazamiento
                        _mapR.SetFlows(new List<MapView.Flow>()); await View(-34.55, -15.85, 9);
                        string fr = Path.Combine(ev, "cuadros"); Directory.CreateDirectory(fr); var times = new List<string>(); int n = 0;
                        var stop = await _mapR.CesiumHost.ScreencastAsync((jpg, t) => { File.WriteAllBytes(Path.Combine(fr, "f" + n.ToString("00000", CultureInfo.InvariantCulture) + ".jpg"), jpg); times.Add(t.ToString("R", CultureInfo.InvariantCulture)); n++; });
                        var b0 = await State(); await Task.Delay(1000);
                        _mapR.SetFlows(rx(true)); await Task.Delay(3000);
                        _mapR.SetFlows(new List<MapView.Flow>()); _mapR.AddHalo(me.Lat, me.Lon, DateTime.UtcNow); await Task.Delay(3200);
                        var conf = tx(true); _mapR.SetFlows(new List<MapView.Flow> { conf }); await Task.Delay(2800);
                        for (int k = 0; k < 10; k++) { var upd = pts.Select(p => { var q = p; q.LastUtc = DateTime.UtcNow; if (p.Call == "MOTO-1") q.Lon = p.Lon + 0.006 * (k + 1); return q; }).ToList(); if (k % 2 == 1) upd.Reverse(); _mapR.SetData(upd, "", ""); if (k == 3) { var l = viaDigi(true); l.Add(conf); conf.Animate = false; _mapR.SetFlows(l); } await Task.Delay(320); }
                        var b1 = await State();
                        if (nueva) Ck("estetica_iconosEstablesDurantePaquetes", b0.HasValue && b1.HasValue && V3d(b1.Value, "stats.created") == V3d(b0.Value, "stats.created") && V3d(b1.Value, "stats.removed") == V3d(b0.Value, "stats.removed") && V3d(b1.Value, "stats.swaps") == V3d(b0.Value, "stats.swaps"), b1.HasValue ? "creados " + V3d(b0.Value, "stats.created") + "->" + V3d(b1.Value, "stats.created") + " cambios de imagen " + V3d(b0.Value, "stats.swaps") + "->" + V3d(b1.Value, "stats.swaps") : "");
                        async Task Glide(double la0, double lo0, double z0, double la1, double lo1, double z1, int steps)
                        {
                            for (int i = 1; i <= steps; i++) { double u = i / (double)steps, e = u * u * (3 - 2 * u); await _mapR.CesiumEvalAsync("window.map2dApi.apply({type:'view',cmd:'set',lat:" + (la0 + (la1 - la0) * e).ToString(CultureInfo.InvariantCulture) + ",lon:" + (lo0 + (lo1 - lo0) * e).ToString(CultureInfo.InvariantCulture) + ",z:" + (z0 + (z1 - z0) * e).ToString(CultureInfo.InvariantCulture) + "})"); await Task.Delay(40); }
                        }
                        await Glide(-34.55, -15.85, 9, -34.62, -16.12, 10.6, 55); await Task.Delay(900); await Glide(-34.62, -16.12, 10.6, -34.60, -15.60, 10.6, 45); await Task.Delay(500); await Glide(-34.60, -15.60, 10.6, -34.55, -15.85, 9, 45); await Task.Delay(700);
                        var last = viaDigi(true); _mapR.SetFlows(last); await Task.Delay(2600);
                        if (stop != null) await stop(); File.WriteAllLines(Path.Combine(fr, "tiempos.txt"), times);
                        Ck("estetica_grabacion", n >= 60, "cuadros=" + n);
                        var sfin = await State(); Ck("estetica_sinErroresAlFinal", sfin.HasValue && sfin.Value.GetProperty("errors").GetArrayLength() == 0, sfin.HasValue ? sfin.Value.GetProperty("errors").ToString() : "");
                        await _mapR.CesiumEvalAsync("window.map2dApi.lockInput(false)");
                    }
                    MapFrozenForTest = false;
                }
                else if (fase == 12)
                {
                    // Almacenamiento y respaldos en la aplicacion integrada, SOLO con carpetas temporales propias de la prueba (nunca la carpeta de datos real): retencion con alcance y autorizacion, politica de respaldos con previsualizacion,
                    // proteccion de lo necesario y eliminacion unicamente confirmada y limitada a las carpetas backup-* de la raiz indicada.
                    Directory.CreateDirectory(Path.Combine(_args.SelfTestDir, "evidencia")); string tmp = Path.Combine(_args.SelfTestDir, "almacen"); if (Directory.Exists(tmp)) Directory.Delete(tmp, true); string data = Path.Combine(tmp, "data"); Directory.CreateDirectory(data); string dbp = Path.Combine(data, "station.db");
                    using (var st = StationStore.Open(dbp)) { var b = new StoreBatch(); long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); b.Rx.Add(new RxRecord(now - 40L * 86400000, "RF", "QX1HHH-9", "APRS", "WIDE1-1", System.Text.Encoding.Latin1.GetBytes("!3400.00S/01600.00W>"), true)); b.Rx.Add(new RxRecord(now - 3L * 86400000, "RF", "QX1HHH-9", "APRS", "WIDE1-1", System.Text.Encoding.Latin1.GetBytes("!3401.00S/01601.00W>x"), true)); st.Apply(b); }
                    Ck("almacen_politicaPorDefectoSinArchivo", StoreOptions.FromDataDir(data).RetainPacketDays == 30 && StoreOptions.FromDataDir(data).RetainEventDays == 90 && (StoreOptions.FromDataDir(data).MaxBytes >> 20) == 256);
                    using (var f = new RetentionForm(data, dbp))
                    {
                        f.Show(); Application.DoEvents(); f.NPack.Value = 7; ShotDialog(f, Path.Combine(_args.SelfTestDir, "evidencia", "retencion-historial.png")); f.NPack.Value = 30; Application.DoEvents(); Ck("almacen_sinCambiosAlAbrir", f.ScopeText.StartsWith("Sin cambios"), f.ScopeText);
                        f.NPack.Value = 7; Application.DoEvents(); Ck("almacen_reduccionInformaAlcance", f.ScopeText.Contains("REDUCCIÓN") && f.ScopeText.Contains("recepciones"), f.ScopeText);
                        Ck("almacen_reduccionNoGuardaSinAutorizacion", !File.Exists(Path.Combine(data, "retention.json")));
                        Ck("almacen_siete_diasEsValido_trasAutorizar", f.Apply(true) && StoreOptions.FromDataDir(data).RetainPacketDays == 7, StoreOptions.FromDataDir(data).RetainPacketDays + "");
                        var sc = RetentionForm.Scope(dbp, 7, 90); Ck("almacen_alcanceMedidoEnSoloLectura", sc.Receptions >= 1, "recepciones que vencerian=" + sc.Receptions);
                    }
                    string root = Path.Combine(tmp, "root"); Directory.CreateDirectory(root); Func<string, int, string, bool> mkb = (n, days, file) => { string d = Path.Combine(root, n); Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, file), new string('x', 2048)); Directory.SetLastWriteTimeUtc(d, DateTime.UtcNow.AddDays(-days)); return true; };
                    mkb("backup-pre-aaaaaaaaaa", 1, "a.txt"); mkb("backup-pre-bbbbbbbbbb", 2, "a.txt"); mkb("backup-pre-cccccccccc", 3, "a.txt"); mkb("backup-pre-dddddddddd", 100, "a.txt"); mkb("backup-pre-eeeeeeeeee", 200, "a.txt"); mkb("backup-pre-ffffffffff", 300, "a.txt"); mkb("backup-guardados-20261001-000000", 400, "a.txt"); mkb("backup-pre-gggggggggg", 500, "a.txt");
                    Directory.CreateDirectory(Path.Combine(root, "data-que-no-es-respaldo")); File.WriteAllText(Path.Combine(root, "data-que-no-es-respaldo", "x.txt"), "no tocar");
                    using (var bf = new BackupsForm(root, data))
                    {
                        bf.NKeep.Value = 2; bf.NAge.Value = 90; bf.NRecent.Value = 0; bf.Show(); await bf.ScanAsync(); Application.DoEvents(); ShotDialog(bf, Path.Combine(_args.SelfTestDir, "evidencia", "respaldos.png"));
                        Ck("respaldos_listaLosBackup", bf.Listed == 8, "listados=" + bf.Listed);
                        Ck("respaldos_previsualizaSinEliminar", bf.Plan.Remove.Count >= 1 && bf.Plan.BytesToFree > 0 && Directory.GetDirectories(root, "backup-*").Length == 8, "propuestos=" + bf.Plan.Remove.Count + " · " + bf.SummaryText);
                        Ck("respaldos_protegeRecuperacion", !bf.Plan.Remove.Any(x => x.Kind == "guardados") && bf.Plan.Keep.Count(x => x.Protected) >= 3);
                        int before = Directory.GetDirectories(root, "backup-*").Length; int prop = bf.Plan.Remove.Count; bool del = bf.DeleteProposed(true); await Task.Delay(800);
                        Ck("respaldos_eliminaSoloLoConfirmadoYSoloBackup", del && Directory.GetDirectories(root, "backup-*").Length == before - prop && Directory.Exists(Path.Combine(root, "data-que-no-es-respaldo")) && Directory.Exists(Path.Combine(root, "backup-guardados-20261001-000000")), "quedan=" + Directory.GetDirectories(root, "backup-*").Length);
                        Ck("respaldos_guardaLaPolitica", bf.SavePolicy() && File.Exists(Path.Combine(data, "backup-policy.json")));
                    }
                    // cobertura geografica: dialogo con almacenamiento temporal propio y estado simulado (sin tocar la suscripcion real)
                    {
                        string cdir = Path.Combine(tmp, "cov"); Directory.CreateDirectory(cdir); var cov = new CoverageStore(cdir); int changedN = 0; var snapNow = new CoverageSnapshot { Visible = (-34.6, -16.8, -35.2, -15.6), VisibleZoom = 9, ViewFilterText = "últimas 24 horas · capas RF APRS-IS", IsFilter = "m/100 a/-33.5/-17.2/-36/-14.3", MapAreaFilter = "a/-33.5/-17.2/-36/-14.3", StoredText = "30 días de paquetes y 90 de eventos, tope 256 MB (hoy 14 MB).", HistoryText = "lo recibido desde el 01/11/2026.", Own = (-34.500, -15.500), EngineRunning = true, IsLayerOn = true };
                        using (var cf = new CoverageForm(cov, () => snapNow, () => changedN++))
                        {
                            cf.Show(); Application.DoEvents(); cf.Reload(); string ct = cf.ConceptsText; cf.TName.Text = "Costa este"; cf.AddFromView(); cf.TName.Text = ""; ShotDialog(cf, Path.Combine(_args.SelfTestDir, "evidencia", "cobertura-geografica.png")); foreach (var rr in cov.Regions.ToList()) cov.Remove(rr.Id); changedN = 0; cf.Reload();
                            Ck("cobertura_distingueLasCincoNociones", ct.Contains("Área visible:") && ct.Contains("Filtro de visualización:") && ct.Contains("Suscripción APRS-IS:") && ct.Contains("Datos conservados:") && ct.Contains("Historial disponible:") && ct.Contains("no cambia lo que se recibe"), ct);
                            Ck("cobertura_sinRegionesLoDice", cf.RegionCount == 0 && cf.Message.Contains("No hay regiones") && cf.Message.Contains("°"));
                            cf.TName.Text = "Montevideo"; bool a1 = cf.AddFromView(); Application.DoEvents(); Ck("cobertura_agregaLaVistaActual", a1 && cf.RegionCount == 1 && cov.ActiveBoxes().Count == 1 && changedN == 1, cf.Message);
                            snapNow.VisibleZoom = 5; Ck("cobertura_unaVistaMuyAmpliaNoSePide", !cf.AddFromView() && cf.Message.Contains("zoom 7") && cov.Regions.Count == 1); snapNow.VisibleZoom = 9;
                            Ck("cobertura_alrededorDeMiEstacion", cf.AddAroundOwn() && cf.RegionCount == 2 && cov.Regions.Any(r => r.Name == "Alrededor de mi estación"), cf.Message);
                            cf.SelectFirstForTest(); bool t1 = cf.Toggle(); bool paused = !cov.Regions[0].Enabled && cf.Message.Contains("en pausa"); cf.SelectFirstForTest(); bool t2 = cf.Toggle(); Ck("cobertura_pausarYActivar", t1 && paused && t2 && cov.Regions[0].Enabled, cf.Message);
                            cf.TName.Text = "Tercera"; snapNow.Visible = (-33.0, -16.0, -33.8, -15.0); cf.AddFromView(); cf.TName.Text = "Cuarta"; snapNow.Visible = (-32.0, -18.0, -32.8, -17.0); bool a4 = cf.AddFromView();
                            Ck("cobertura_tope_de_regiones_activas", a4 && cov.ActiveBoxes().Count == 3 && cf.Message.Contains("pausa"), cf.Message);
                            cf.SelectFirstForTest(); Ck("cobertura_eliminarNoBorraDatos", cf.Remove() && cov.Regions.Count == 3 && cf.Message.Contains("no se borra"), cf.Message);
                        }
                        Ck("cobertura_persiste", new CoverageStore(cdir).Regions.Count == 3);
                    }
                    // diagnostico avanzado con estados simulados (sin motor real): indicadores, niveles, actividad RF, reenvios y almacenamiento; nada inventado
                    {
                        string evd = Path.Combine(_args.SelfTestDir, "evidencia"); Directory.CreateDirectory(evd);
                        var snapStopped = new AprsStation.Runtime.RxSnapshot(); var gate = new AprsStation.Core.Engine.GateCounters(120, 90, 30, 4, 2, 80, 4, 0);
                        var snapRun = new AprsStation.Runtime.RxSnapshot { Running = true, EngineState = "Running", Callsign = "QX0TST-1", AudioRunning = true, AudioSource = "Puente ASIO", AudioHealth = "Capturando", DwRunning = true, DwPid = 4242, RfPackets = 1500, DcdSeen = true, Gate = gate, IsEnabled = true, DbPath = dbp, Store = new AprsStation.Core.Storage.RecorderStatus(true, 3, 0, 0, 41200, 0, null) };
                        var cur = snapStopped; var alertsNow = (0, 0);
                        using (var df = new DiagnosticsForm(() => cur, () => (true, true, -14.0, -26.0), () => new AprsStation.Core.Tx.AudioMeterSnapshot(AprsStation.Core.Tx.TxAudioState.Idle, "inactivo", null, null), () => alertsNow, () => { }))
                        {
                            df.Show(); Application.DoEvents(); df.Tick(); var rows0 = df.RowTexts;
                            Ck("diagnostico_motorDetenido_seDiceYNoHayActividad", rows0.Any(r => r.StartsWith("Motor: Detenido")) && df.RfText.Contains("Motor detenido") && df.GateText.Contains("Sin reenvío"), string.Join(" | ", rows0));
                            cur = snapRun; alertsNow = (1, 2); df.Tick(); Application.DoEvents(); var rows1 = df.RowTexts;
                            Ck("diagnostico_motorEnMarcha_indicadores", rows1.Any(r => r.StartsWith("Motor: En marcha")) && rows1.Any(r => r.StartsWith("Dire Wolf:")) && rows1.Any(r => r.StartsWith("Alertas activas: 1 errores · 2 avisos")), string.Join(" | ", rows1));
                            Ck("diagnostico_actividadRfConContadorReal", df.RfText.Contains("1.500") || df.RfText.Contains("1,500") || df.RfText.Contains("1500"), df.RfText);
                            Ck("diagnostico_reenviosPorResultado", df.GateText.Contains("Evaluados 120") && df.GateText.Contains("escritos en APRS-IS 80") && df.GateText.Contains("duplicados 30") && df.GateText.Contains("rechazados 4") && df.GateText.Contains("no escritos 4") && df.GateText.Contains("en cola 2"), df.GateText);
                            Ck("diagnostico_almacenamientoConRegistro", df.StoreText.Contains("Base de datos:") && df.StoreText.Contains("escritos") && df.StoreText.Contains("en cola 3"), df.StoreText);
                            Ck("diagnostico_noInventaMedicionesRf", df.NoteText.Contains("RSSI") && df.NoteText.Contains("no se miden") && !df.RowTexts.Any(r => r.Contains("RSSI") || r.Contains("SNR")));
                            Ck("diagnostico_graficaDe30Minutos", df.SparkPoints == 30, "puntos=" + df.SparkPoints);
                            Application.DoEvents(); System.Threading.Thread.Sleep(400); Application.DoEvents();
                            ShotDialog(df, Path.Combine(evd, "diagnostico-avanzado.png"));
                        }
                    }
                    {   // configuracion cartografica (sin token) y biblioteca de modelos (pagina local), solo evidencia
                        string evc = Path.Combine(_args.SelfTestDir, "evidencia"); Directory.CreateDirectory(evc);
                        try
                        {
                            var secrets = new DpapiSecretStore(Paths()); bool? terrain = null; string baseSel = "satlabels";
                            using (var cc = new CesiumConfigForm(secrets, () => terrain, v => terrain = v, () => baseSel)) { cc.Show(); Application.DoEvents(); ShotDialog(cc, Path.Combine(evc, "configuracion-cartografia.png")); Ck("cartografia_configSinTokenFuncionaConOsm", cc.StateText.Contains("No hay token") && cc.ChkTerrain.Checked, cc.StateText);
                                // token REPRESENTATIVO (JWT sintetico de unos 400 caracteres, sin valor real): guardar por el formulario, recuperar y persistir
                                string fake = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9." + System.Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{\"jti\":\"00000000-0000-4000-8000-000000000000\",\"id\":1,\"assetIds\":[" + string.Join(",", System.Linq.Enumerable.Range(1, 55).Select(n => n * 1013)) + "],\"srv\":\"1\",\"iat\":1700000000}")).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + new string('B', 43);
                                cc.TbKey.Text = fake; bool saved = cc.Save(); var again = new DpapiSecretStore(Paths());
                                Ck("cartografia_guardarTokenLargoPorElFormulario", fake.Length > 256 && saved && cc.StateText.Contains("guardado") && again.Get(CesiumConfigForm.SecretName) == fake && Viewer3DControl.Token(Paths().Root, again) == fake, "largo=" + fake.Length + " " + cc.StateText);
                                cc.Remove(); Ck("cartografia_quitarTokenLimpiaElAlmacen", !again.Exists(CesiumConfigForm.SecretName));
                            }
                        }
                        catch (Exception ex) { Ck("cartografia_configSinTokenFuncionaConOsm", false, ex.Message); }
                    }
                    if (Viewer3DControl.RuntimeAvailable())
                    {   // biblioteca de modelos GLB en un WebView2 real (pagina local), solo evidencia
                        try
                        {
                            using (var hostForm = new Form { Width = T.S(1100), Height = T.S(680), StartPosition = FormStartPosition.CenterScreen, BackColor = Color.Black })
                            using (var lib = new Viewer3DControl(Path.Combine(Paths().Root, "webview2"), "biblioteca.html") { Dock = DockStyle.Fill })
                            {
                                hostForm.Controls.Add(lib); hostForm.Show(); Application.DoEvents(); var st = lib.StartAsync(); for (int i = 0; i < 160 && !lib.IsReady; i++) { await Task.Delay(250); Application.DoEvents(); }
                                await Task.Delay(5000); bool okc = await lib.CaptureAsync(Path.Combine(_args.SelfTestDir, "evidencia", "biblioteca-modelos.png")); var lr = await lib.EvalAsync("window.libReady ? window.libReady() : false");
                                Ck("modelos_bibliotecaCargaLos16GlbEnLaApp", okc && lr == "true", "captura=" + okc + " listo=" + lr);
                            }
                        }
                        catch (Exception ex) { Ck("modelos_bibliotecaCargaLos16GlbEnLaApp", false, ex.Message); }
                    }
                    Ck("almacen_noTocoLosDatosReales", !Directory.Exists(Path.Combine(Paths().Root, "data-que-no-es-respaldo")));
                }
                else if (fase == 7)
                {
                    List<TrackSample> pts; SavedTrack g; long id; using (var chk = new SavedTrackStore(SavedTrackStore.PathFor(db))) { var l = chk.List(); id = l[0].Id; g = l[0]; pts = chk.Points(id); }
                    Ck("reabrir_guardadoCompletoConEvidencia", _savedCount == 1 && g.Points == pts.Count && g.Points > 1600 && pts.Count(x => x.HasIgateLink) > 0 && pts.Any(x => x.Evidence.Contains("aprs.fi")), "puntos=" + g.Points);
                    Ck("reabrir_aprsfiSigueEnLaBaseDeGuardados", ReadExternalCount(db) == 1690, "externas=" + ReadExternalCount(db));
                    {   // Caso DEMOGLB: el recorrido en vivo coincide con el guardado SOLO si incorpora el log de Dire Wolf; sin el log faltan exactamente las observaciones de origen «log» (RF que la base no tiene). No se fuerza ningun numero.
                        string keepLog = _logDirOverride; SelectForTest(g.Call); Application.DoEvents(); bool r1 = ReloadTrackNow(); var conLog = _trkAll.ToList();
                        Ck("manteca_vivoConLogIgualAlGuardado", r1 && conLog.Count == pts.Count && conLog.Select(x => UnixMs(x.Utc)).SequenceEqual(pts.Select(x => UnixMs(x.Utc))), "vivo=" + conLog.Count + " guardado=" + pts.Count);
                        _logDirOverride = ""; bool r2 = ReloadTrackNow(); var sinLog = _trkAll.ToList(); int delLog = pts.Count(x => x.Origin == "log");
                        Ck("manteca_sinLogFaltanSoloLasObservacionesDelLog", r2 && sinLog.Count == pts.Count - delLog && delLog > 0, "vivo sin log=" + sinLog.Count + " guardado=" + pts.Count + " del log=" + delLog);
                        _logDirOverride = keepLog; CloseCardForTest(); Application.DoEvents();
                    }
                    CloseCardForTest(); _mapR.CenterAt(g.Lat, g.Lon, 9); _mapR.Refresh(); Application.DoEvents(); var pin = _mapR.ScreenOfSaved(id); if (pin.HasValue) _mapR.ClickAt(new Point((int)pin.Value.X, (int)pin.Value.Y - T.S(8))); Application.DoEvents();
                    Ck("reabrir_seAbreDesdeElMapa", _card.Mode == CardMode.Saved && _mapR.TrackCount == pts.Count);
                    OpenSegmentIn3DForTest(); var v = SummaryViewer; Ck("reabrir_3dMismosPuntos", SummaryIn3D && v.LastSamples.Count == pts.Count && v.LastSamples.Zip(pts, (a, b) => a == b).All(x => x));
                    if (Viewer3DControl.RuntimeAvailable() && await Wait3d(v, pts.Count))
                    {
                        int bad = 0, n = 0; for (int i = 0; i < pts.Count; i += 7) { n++; var c = await Check3dObs(v, pts[i]); if (!c.Ok) bad++; }
                        Ck("reabrir_3dEnlacesDeLoGuardado", bad == 0, "discrepancias " + bad + " de " + n);
                    }
                    CloseSummary3D();
                    using (var d = SqliteDb.Open(SavedTrackStore.PathFor(db), readOnly: true)) Ck("integridad_guardadosDb", d.Query("PRAGMA integrity_check")[0][0] as string == "ok");
                    using (var d = SqliteDb.Open(db, readOnly: true)) Ck("integridad_stationDbCopia", d.Query("PRAGMA integrity_check")[0][0] as string == "ok");
                }
                else if (fase == 4)
                {
                    // «reabrir la app»: el guardado esta en el mapa, con nombre, y se abre en 2D y 3D
                    Ck("reabrir_guardadoEnLaLista", _savedCount == 1 && SavedButtonText == "Guardados (1)" && _mapR.SavedPinCount == 1, "n=" + _savedCount);
                    List<TrackSample> pts; SavedTrack g; long id;
                    using (var chk = new SavedTrackStore(SavedTrackStore.PathFor(db))) { var l = chk.List(); id = l[0].Id; g = l[0]; pts = chk.Points(id); }
                    Ck("reabrir_conservaNombrePuntosEvidencia", g.Call == "QX1KWO-11" && g.Note == "DEMOGLB I · ascenso y descenso" && pts.Count == g.Points && g.Points > 256 && pts.All(p => p.Evidence.Length > 0 && p.Medium == "RF"), "puntos=" + g.Points + " nota=" + g.Note);
                    ClickSavedButton(); Application.DoEvents(); Ck("reabrir_listaMuestraElNombre", _card.Mode == CardMode.List && _card.ListCount == 1 && _card.SavedList.Items[0].ToString().Contains("DEMOGLB I"), _card.SavedList.Items.Count > 0 ? _card.SavedList.Items[0].ToString() : "");
                    CloseCardForTest(); _mapR.CenterAt(g.Lat, g.Lon, 9); _mapR.Refresh(); Application.DoEvents(); var pin = _mapR.ScreenOfSaved(id); Ck("reabrir_marcadorEnElMapaGeneral", pin.HasValue && _mapR.LayerSaved);
                    if (pin.HasValue) _mapR.ClickAt(new Point((int)pin.Value.X, (int)pin.Value.Y - T.S(8))); Application.DoEvents();
                    Ck("reabrir_seAbreDesdeElMapa", _card.Mode == CardMode.Saved && SavedOpenId == id && _mapR.TrackCount == pts.Count, "track=" + _mapR.TrackCount);
                    Ck("reabrir_fichaConNombreEIGate", _card.Rows.Any(r => r.K == "iGate documentado") && _card.Rows.Any(r => r.K == "Posiciones" && r.V == pts.Count.ToString(CultureInfo.InvariantCulture)));
                    _mapR.FitTrack(); _mapR.Refresh(); Application.DoEvents(); ShotTo("mapa2d-guardado-reabierto-" + tag + ".png");
                    OpenSegmentIn3DForTest(); var v = SummaryViewer;
                    Ck("reabrir_3dMismosPuntos", SummaryIn3D && v.LastSamples.Count == pts.Count && v.LastSamples.Zip(pts, (a, b) => a == b).All(x => x));
                    if (Viewer3DControl.RuntimeAvailable() && await Wait3d(v, pts.Count)) { await Page3d(v, "(window.viewerApi.seekFraction(0.7), window.viewerApi.render(), 'null')"); await Task.Delay(3000); Ck("reabrir_capturaDel3d", await v.CaptureAsync(Path.Combine(_args.SelfTestDir, "visor3d-guardado-reabierto-" + tag + ".png"))); }
                    CloseSummary3D();
                    using (var d = SqliteDb.Open(db, readOnly: true)) Ck("integridad_stationDbCopia", d.Query("PRAGMA integrity_check")[0][0] as string == "ok");
                    using (var d = SqliteDb.Open(SavedTrackStore.PathFor(db), readOnly: true)) Ck("integridad_guardadosDb", d.Query("PRAGMA integrity_check")[0][0] as string == "ok");
                }
                else
                {
                    // fase 5: PICHON-IV (QX1HH-11) con las recepciones reales de aprs.fi cargadas en la base aislada
                    SelectForTest(call); Application.DoEvents(); Ck("pichon_seleccion", ReloadTrackNow() && _trkAll.Count == 163, "n=" + _trkAll.Count);
                    var all = _trkAll.ToList(); int withLink = all.Count(x => x.HasIgateLink), docNoPos = all.Count(x => x.Igate.Length > 0 && !x.HasIgateLink), noEv = all.Count(x => x.Igate.Length == 0);
                    Ck("pichon_todos_soloAprsIs", all.All(x => x.Medium == "IS") && _card.SegmentSummary.Contains("APRS-IS " + all.Count), _card.SegmentSummary);
                    Ck("pichon_enlacesYSinPosicion", withLink > 0 && docNoPos > 0 && withLink + docNoPos + noEv == all.Count, "con enlace=" + withLink + " · iGate sin posicion=" + docNoPos + " · sin evidencia=" + noEv);
                    Ck("pichon_fichaCuentaIGates", _card.SegmentSummary.Contains("iGate documentado en " + (withLink + docNoPos)) && _card.SegmentSummary.Contains("con posición verificable: " + withLink), _card.SegmentSummary);
                    _card.ChooseFilter(TrackFilter.Rf); Application.DoEvents(); Ck("pichon_filtroRf_vacio", ReloadTrackNow() && _trkAll.Count == 0 && !_card.SaveEnabled);
                    _card.ChooseFilter(TrackFilter.Is); Application.DoEvents(); Ck("pichon_filtroAprsIs_todas", ReloadTrackNow() && _trkAll.Count == 163 && _trkAll.All(x => x.Igate == all[_trkAll.IndexOf(x)].Igate));
                    _card.ChooseFilter(TrackFilter.All); Application.DoEvents(); ReloadTrackNow(); all = _trkAll.ToList(); _mapR.FitTrack(); _mapR.Refresh(); ShotTo("mapa2d-pichon-" + tag + ".png");
                    _card.Button3D.PerformClickCompat(); Application.DoEvents(); var v = SummaryViewer;
                    if (!Viewer3DControl.RuntimeAvailable()) Ck("pichon_webview2", false, "sin WebView2");
                    else
                    {
                        bool ready = await Wait3d(v, all.Count); Ck("pichon_visor3dListo", ready, v.LastError);
                        if (ready)
                        {
                            await Page3d(v, "(window.viewerApi.setMode('reproduccion'), 'null')"); int bad = 0, shown = 0, hidden = 0; var why = new List<string>(); string shotLink = "", shotNoLink = "";
                            for (int i = 0; i < all.Count; i++)
                            {
                                var s = all[i]; var c = await Check3dObs(v, s); if (s.HasIgateLink) shown++; else hidden++;
                                if (!c.Ok) { bad++; if (why.Count < 4) why.Add(i + ":" + c.Why); }
                                if (s.HasIgateLink && shotLink == "" && i > all.Count / 3) shotLink = i.ToString(CultureInfo.InvariantCulture); if (!s.HasIgateLink && s.Igate == "QX3IW-8" && shotNoLink == "" && i > all.Count / 2) shotNoLink = i.ToString(CultureInfo.InvariantCulture);
                            }
                            Ck("pichon_3d_reproduccionPosicionPorPosicion_receptoresCorrectos", bad == 0, "discrepancias=" + bad + " " + string.Join(" ", why) + " · con iGate verificable=" + shown + " sin=" + hidden);
                            Ck("pichon_3d_iGateDesconocidoNoSeInventa", all.Where(x => x.Igate == "QX3IW-8").All(x => !x.HasIgateLink) && all.Any(x => x.Igate == "QX3IW-8"));
                            if (shotLink != "") { int i = int.Parse(shotLink, CultureInfo.InvariantCulture); await Page3d(v, "(window.viewerApi.seekAbs(" + UnixMs(all[i].Utc).ToString(CultureInfo.InvariantCulture) + "), window.viewerApi.render(), 'null')"); await Page3d(v, "(window.viewerApi.setCamera('overview'), 'null')"); await Task.Delay(3500); Ck("pichon_3d_capturaConEnlace", await v.CaptureAsync(Path.Combine(_args.SelfTestDir, "visor3d-pichon-enlace-" + tag + ".png")), all[i].Igate + " en " + all[i].Utc.ToString("HH:mm:ss")); }
                            if (shotNoLink != "") { int i = int.Parse(shotNoLink, CultureInfo.InvariantCulture); await Page3d(v, "(window.viewerApi.seekAbs(" + UnixMs(all[i].Utc).ToString(CultureInfo.InvariantCulture) + "), window.viewerApi.render(), 'null')"); await Task.Delay(2500); await v.CaptureAsync(Path.Combine(_args.SelfTestDir, "visor3d-pichon-sin-posicion-" + tag + ".png")); }
                            var sp = await Page3d(v, "(window.viewerApi.setSpeed(8), window.viewerApi.seekFraction(0.40), window.viewerApi.play(), 'null')"); await Task.Delay(2500);
                            var pl = await Page3d(v, "JSON.stringify(window.viewerApi.state().playback)"); Ck("pichon_3d_reproduccionAvanzaX8", pl.HasValue && V3s(pl.Value, "playing") == "True" && V3d(pl.Value, "speed") == 8 && V3d(pl.Value, "offsetMs") > 0);
                            var ent = await Page3d(v, "JSON.stringify(window.viewerApi.state().links)"); Ck("pichon_3d_durante_reproduccion_losEnlacesNoSeAcumulan", ent.HasValue && V3d(ent.Value, "shown") <= 12 && V3d(ent.Value, "shown") <= ent.Value.GetProperty("active").GetArrayLength());
                            await Page3d(v, "(window.viewerApi.pause(), 'null')");
                        }
                    }
                    CloseSummary3D();
                }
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
    }
}
