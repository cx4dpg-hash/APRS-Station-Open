// Autopruebas de filtros por origen, estadisticas, records y capas de cobertura, con datos conocidos en la base AISLADA de la prueba del Resumen. Las reglas de calculo estan en ActivityTests (nucleo).
using System;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AprsStation.Core.Storage;
using AprsStation.Runtime;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        private void ActividadChecks(string tag)
        {
            var rg = _reg; string db = DbPath(); var own = OwnRef(); if (own.Call.Length == 0 || !own.Lat.HasValue) { Ck("actividad_estacionPropiaConPosicion", false, "call=" + own.Call); return; }
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); double la = own.Lat.Value, lo = own.Lon.Value;
            string Pos(double lat, double lon, char sym) { string D(double v, int w) { v = Math.Abs(v); int d = (int)v; return d.ToString(new string('0', w)) + ((v - d) * 60).ToString("00.00", System.Globalization.CultureInfo.InvariantCulture); } return "!" + D(lat, 2) + (lat < 0 ? "S" : "N") + "/" + D(lon, 3) + (lon < 0 ? "W" : "E") + sym; }
            using (var s = StationStore.Open(db))
            {
                var b = new StoreBatch(); void Rx(long at, string med, string src, string path, string info) => b.Rx.Add(new RxRecord(at, med, src, "APRS", path, Encoding.Latin1.GetBytes(info), true));
                Rx(now - 90000, "RF", "QX9MHY-9", "WIDE1-1", Pos(la + 0.62, lo + 0.35, '>'));
                Rx(now - 80000, "RF", "QX9CPH-7", "QX9KNW-1*,WIDE2-1", Pos(la + 1.05, lo - 0.55, '>'));
                Rx(now - 70000, "IS", "QX9LEA-9", "qAR,QX9PNA-10", Pos(la - 0.30, lo + 0.90, '>'));
                Rx(now - 60000, "IS", "QX9ULA", "TCPIP*,qAC,T2TEST", Pos(la + 0.20, lo - 0.90, '-'));
                Rx(now - 50000, "IS", "QX9PNA-10", "TCPIP*,qAC,T2TEST", Pos(la - 0.15, lo + 0.75, '&'));
                Rx(now - 20000, "IS", own.Call, "qAR,QX9PNA-10", Pos(la, lo, '-'));
                b.Gate[(7, 1)] = new AprsStation.Core.Engine.GateEntry(7, 1, now - 90000, "QX9MHY-9", "APRS", "", Encoding.Latin1.GetBytes(Pos(la + 0.62, lo + 0.35, '>')), AprsStation.Core.Engine.GateStage.Written, "reenviado", null, now - 89000, now - 89000);
                b.Gate[(7, 2)] = new AprsStation.Core.Engine.GateEntry(7, 2, now - 80000, "QX9CPH-7", "APRS", "", Encoding.Latin1.GetBytes("?APRS?"), AprsStation.Core.Engine.GateStage.Rejected, "consulta general (tipo de dato «?»)", null, null, now - 80000);
                b.Events.Add(new EventRecord(now - 40000, "Digi", "DUPLICADO · recibida QX9MHY-9>APRS · motivo: ya repetido hace poco"));
                s.Apply(b);
            }
            using (var raw = SqliteDb.Open(db))
                raw.Execute("INSERT INTO tx_log(op_id,origin,kind,description,frame,src,dest,via,ptype,content,requested_ms,ptt_on_ms,ended_ms,stage,stage_rank,detail,simulated,unknown,updated_ms) VALUES('act-1','live','Beacon','prueba',?,?,'APRS','','Posición',?,?,?,?,'finished',9,'',0,'',?)",
                    own.Call + ">APRS:" + Pos(la, lo, '-'), own.Call, Pos(la, lo, '-'), now - 25000, now - 25000, now - 24000, now - 24000);

            void Wait(Func<bool> done) { for (int i = 0; i < 100 && !done(); i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); } Application.DoEvents(); }
            SetSpace(Space.Log); rg.OnShown(); rg.SetOwn(true); rg.SetPeriod(3); rg.SetCall("CX9"); rg.SetClassForTest(ActivityOrigin.ExternalText); Application.DoEvents();
            Ck("actividad_filtroRfExternaEnElRegistro", rg.Total == 1 && rg.RowAtIndex(0).Call == "QX9LEA-9", "total=" + rg.Total);
            Ck("actividad_filtrosSinSolapes", rg.LayoutIssues().Length == 0, rg.LayoutIssues());
            ShotTo("actividad-filtro-origen-" + tag + ".png");
            rg.SetCall("QX9MHY"); rg.SetClassForTest(ActivityOrigin.RfDirectText); Application.DoEvents();
            Ck("actividad_filtroRfDirecta", rg.Total == 1 && rg.RowAtIndex(0).Call == "QX9MHY-9", "total=" + rg.Total);
            rg.SetCall("QX9CPH"); Application.DoEvents(); Ck("actividad_loDigipeadoNoEsDirecto", rg.Total == 0, "total=" + rg.Total);
            rg.SetClassForTest(""); rg.SetCall(""); Application.DoEvents();

            rg.ShowInsights(true, 0); var iv = rg.Insights; Wait(() => !iv.Busy && iv.Report != null);
            Ck("actividad_estadisticasIntegradas", iv.Visible && iv.Report != null && iv.Report.RfPackets >= 2 && iv.Report.GateWritten >= 1 && iv.Report.GateRejected >= 1 && iv.Report.DigiDiscards >= 1 && iv.Summary.Rows.Count > 20 && iv.Evolution.Rows.Count >= 1, iv.NoteText);
            ShotTo("actividad-estadisticas-" + tag + ".png");
            rg.ShowInsights(true, 1); Wait(() => !iv.Busy && iv.Rows.Count > 0);
            string got = string.Join(", ", iv.Rows.Select(r => r.Kind + " " + r.Call));
            Ck("actividad_recordsRxYTxSeparados", iv.Rows.Any(r => r.Kind == CoverageRecord.RxDirect && r.Call == "QX9MHY-9") && iv.Rows.Any(r => r.Kind == CoverageRecord.RxDigi && r.Call == "QX9CPH-7") && iv.Rows.Any(r => r.Kind == CoverageRecord.TxDirect && r.Call == "QX9PNA-10") && iv.Rows.All(r => r.Call != "QX9ULA"), got);
            Ck("actividad_noSePresentaComoTeorica", iv.NoteText.Contains("OBSERVADA") && iv.NoteText.Contains("no teórica") && iv.Receivers.Rows.Count >= 1, iv.NoteText);
            iv.Records.Rows[0].Selected = true; Application.DoEvents(); Ck("actividad_evidenciaCompletaCopiable", iv.SelectedRecord() != null && iv.EvidenceText.Contains(iv.SelectedRecord().Frame), iv.EvidenceText);
            { var s0 = iv.SelectedRecord(); var cells = iv.Records.Rows[0].Cells;
              Ck("actividad_columnasResumidasYDetalleCompleto", iv.EvidenceText.Contains(s0.Evidence) && iv.EvidenceText.Contains("Mi posición: ") && iv.EvidenceText.Contains(s0.Lat.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)) && !((string)cells[4].Value).Contains(s0.Lat.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)) && !((string)cells[6].Value).Contains(s0.Frame) && ((string)cells[4].Value).Split('·').Length == 3, cells[4].Value + " | " + cells[6].Value); }
            ShotTo("actividad-records-" + tag + ".png");
            iv.Receivers.Rows[0].Selected = true; Application.DoEvents();
            Ck("actividad_evidenciaDelReceptorEnElMismoPanel", iv.SelectedRecord() == null && iv.EvidenceText.Contains((string)iv.Receivers.Rows[0].Cells[0].Value) && iv.EvidenceText.Contains("Trama: "), iv.EvidenceText);

            var rec = iv.Rows.First(r => r.Kind == CoverageRecord.RxDirect && r.Call == "QX9MHY-9");
            rg.ShowInsights(false); ShowRecordOnMap(rec); SetCoverage("tx", true); for (int i = 0; i < 20; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); } _sumDirty = true; RefreshSummaryMap(); Application.DoEvents();
            Ck("actividad_capasDeCoberturaEnElMapa", _mapR.Flows.Any(f => f.Cover && !f.Tx && !f.ViaDigi) && !_mapR.Flows.Any(f => f.Cover && f.Call == "QX9CPH-7") && _mapR.CountOf("QX9CPH-7") == 1 && CoverageNote.Contains("con ruta parcial") /* digipeater sin posicion: no se puentea */ && _mapR.Flows.Any(f => f.Cover && f.Tx) && CoverageNote.Contains("no teórica"), "flujos=" + _mapR.Flows.Count(f => f.Cover) + " " + CoverageNote);
            for (int i = 0; i < 25; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }
            ShotTo("actividad-mapa-cobertura-" + tag + ".png");
            UpdateCoverageUi(); _popFilters.ShowBeside(_mt[2], this); Application.DoEvents();
            Ck("actividad_panelDeFiltrosCabeEnLaVentana", _popFilters.Visible && _popFilters.Bottom <= ClientSize.Height && _popFilters.Right <= ClientSize.Width, "alto=" + _popFilters.Height + " ventana=" + ClientSize.Height);
            ShotTo("actividad-capas-" + tag + ".png"); _popFilters.Close();
            SetCoverage("rx", false); SetCoverage("tx", false); _sumDirty = true; RefreshSummaryMap();
            Ck("actividad_capasApagadasNoDibujan", !_mapR.Flows.Any(f => f.Cover) && _set.MapCoverage == null);
            SetMapOrigin(ActivityOrigin.IsDirectText, false); var flt = MapOriginFilter(DateTime.UtcNow.AddHours(-1));
            Ck("actividad_filtroDeOrigenDelMapaCoherente", flt != null && !flt("QX9ULA", "IS") && flt("QX9LEA-9", "IS") && flt("QX9MHY-9", "RF"), _set.MapOriginOff ?? "");
            SetMapOrigin(ActivityOrigin.IsDirectText, true);
            Ck("actividad_sinFiltroNoCambiaElMapa", _set.MapOriginOff == null && MapOriginFilter(DateTime.UtcNow) == null);
            SetSpace(Space.Log); rg.SetOwn(true); rg.SetPeriod(0); Application.DoEvents();
        }
    }
}
