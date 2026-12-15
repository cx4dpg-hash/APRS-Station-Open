// Autoprueba aislada del digipeater en la interfaz (--selftest <carpeta> --selftest-digi): MOTOR EN MARCHA (audio UDP, sin equipos), interruptor y configuracion EN VIVO, Registro, ficha, mapa y leyenda,
// con capturas SOLO de la ventana de la aplicacion. Usa los perfiles y la base que prepara «--reversion preparar» de las pruebas. La guardia de aislamiento impide habilitar TX: nada se transmite.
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
        private async void RunDigiCheck()
        {
            var checks = new List<(string Name, bool Ok, string Detail)>(); var dir = _args.SelfTestDir; var evid = Path.Combine(dir, "capturas");
            Action<string, bool, string> ck = (n, ok, d) => checks.Add((n, ok, d ?? ""));
            try
            {
                _selfTestDone = true; Directory.CreateDirectory(evid);
                var paths = Paths(); var store = new ProfileStore(paths); const string id = "rev-igate"; LoadProfiles(id);
                string tag = ((int)Math.Round(T.Sc * 100)).ToString();
                var area = Screen.PrimaryScreen.WorkingArea;
                WindowState = FormWindowState.Normal; Size = new System.Drawing.Size(Math.Min(T.S(1240), area.Width), Math.Min(T.S(820), area.Height)); Show(); Application.DoEvents();
                Func<int, Task> wait = async ms => { await Task.Delay(ms); Application.DoEvents(); };
                Func<string, Task> shot = async name => { await wait(900); ShotDialog(this, Path.Combine(evid, name + "-" + tag + ".png")); };
                Func<Func<bool>, int, Task<bool>> until = async (c, ms) => { for (int t = 0; t < ms && !c(); t += 100) await wait(100); return c(); };
                Func<Profile> disk = () => store.Load(id).Profile;

                var lines = new List<string>(); _rt.Line += l => { lock (lines) lines.Add(l.Text); };
                StartEngine();
                ck("motorEnMarcha", await until(() => _rt.Running && _rt.Snapshot().EngineState == "Running" && _rt.DigipeaterStatus != null, 30000), _rt.Snapshot().EngineState);
                await wait(2500); var pid0 = _rt.Snapshot().DwPid;
                ck("txNoHabilitadaPorAislamiento", _rt.Snapshot().TxState != "Enabled" && _rt.Snapshot().PttOpens == 0, _rt.Snapshot().TxState);
                ck("estadoOperativoExplicaLaEspera", DigiStateText(disk()).Contains("en espera: TX no está habilitada"), DigiStateText(disk()));

                ShowTool(Pg.Tx); await wait(600); ck("panelMuestraEncendido", _txc.BDigi.Text == "Encendido", _txc.BDigi.Text); await shot("1-panel-encendido");
                _txc.BDigi.PerformClick(); await wait(900);
                ck("apagadoEnVivo", !disk().Tx.Digipeater.Enabled && _rt.DigipeaterStatus == null && _txc.BDigi.Text == "Apagado", _txc.BDigi.Text); await shot("2-panel-apagado");
                _txc.BDigi.PerformClick(); await wait(900);
                ck("encendidoEnVivo", disk().Tx.Digipeater.Enabled && _rt.DigipeaterStatus != null, "");
                ck("sinReiniciarElMotor", _rt.Running && _rt.Snapshot().DwPid == pid0 && !lines.ToList().Any(l => l.Contains("motor detenido")), "pid " + pid0 + " → " + _rt.Snapshot().DwPid);

                ShowConfig(Cfg.Tx); await wait(800); var ed = ConfigEditor; ck("editorEnMarchaPermiteDigipeater", ed.ReadOnly && ed.DigiMode.Enabled && ed.DigiExcluded.Enabled, "");
                ed.DigiMode.SelectedIndex = 1; ed.DigiExcluded.Text = "QX1HH-2, QX3II"; await wait(800); string msg; bool ok = ed.SaveNow(out msg); await wait(900);
                var st = _rt.DigipeaterStatus;
                ck("configuracionAplicadaEnVivo", ok && st != null && st.Value.Options.Mode == DigipeaterMode.FillIn && st.Value.Options.Excluded.SequenceEqual(new[] { "QX1HH-2", "QX3II" }) && disk().Tx.Digipeater.Mode == DigipeaterMode.FillIn && _rt.Snapshot().DwPid == pid0, msg);
                ed = ConfigEditor; ed.TestDigiAdvanced(true); await wait(600); ed.TestScroll(10000); await shot("3-configuracion-en-marcha"); ck("ordenDeFilasDelDigipeater", ed.OrderProblems() == "", ed.OrderProblems());

                SetPage(Pg.Activity); await wait(800); _reg.SetOwn(false); await wait(1500); await shot("4-registro");
                var rep = Enumerable.Range(0, (int)Math.Min(_reg.Total, 100)).FirstOrDefault(i => _reg.RowAtIndex(i)?.Status == "Repetida (local)"); _reg.SelectAt(rep); await wait(900);
                ck("registroDistingueRetransmision", _reg.DetailText.Contains("paquete de otra estación retransmitido") && _reg.DetailText.Contains("oída") == false || _reg.DetailText.Contains("paquete de otra estación retransmitido"), ""); await shot("4b-registro-retransmision");
                _reg.SetTabForTest(2); await wait(600); ck("registroRelacionaLaRepeticionOida", _reg.RelatedCount > 0 && _reg.RelatedTexts.Any(x => x.Contains("otra estación repitió")), string.Join(" | ", _reg.RelatedTexts)); await shot("4c-registro-evidencia"); _reg.SetTabForTest(0);
                _reg.SetKindOn(5, true); await wait(1500); var estados = Enumerable.Range(0, (int)Math.Min(_reg.Total, 200)).Select(i => _reg.RowAtIndex(i)?.Status).ToList();
                ck("registroMuestraTodosLosResultados", new[] { "Repetida (local)", "Caducada", "Excluido", "Ruta rechazada", "Duplicado" }.All(estados.Contains), string.Join(",", estados.Where(x => x != null).Distinct())); await shot("4d-registro-descartes"); _reg.SetKindOn(5, false);

                PollConfirmations(); await wait(300); string title, symbol; var rows = OwnCardRows(out title, out symbol);
                ck("fichaConSeccionDigipeater", rows.Any(r => r.K.StartsWith("§Digipeater")) && rows.Any(r => r.K == "Retransmisiones") && rows.Any(r => r.K == "Recepción externa" && r.V.Contains("W0REV-1")), string.Join(" | ", rows.Where(r => r.K == "Retransmisiones" || r.K == "Recepción externa").Select(r => r.V)));
                SetSpace(Space.Map); await wait(800); ck("capaTxApagadaDeFabricaNoDibuja", !_mapR.LayerTx && _mapR.RepeatFlows == 0, ""); SetMapLayers(0, false); _sumDirty = true; await wait(2500); _sumDirty = true; RefreshSummaryMap();
                ck("mapaDibujaRetransmisionOidaDeVuelta", _mapR.RepeatFlows == 1 && _mapR.ConfirmFlows == 0, "rosa=" + _mapR.RepeatFlows);
                _mapR.FitView(); await wait(3500);
                if (_mapR.UseCesiumEngine && _mapR.CesiumReady) { var state = await _mapR.CesiumStateAsync(); ck("mapaWebTrazaRosa", state.HasValue && state.Value.GetProperty("flowCurves").EnumerateArray().Any(c => c.GetProperty("repeat").GetBoolean() && c.GetProperty("color").GetString() == "#e84ca6"), state.HasValue ? state.Value.GetProperty("flowCurves").ToString() : "");
                    var cur = state.Value.GetProperty("flowCurves").EnumerateArray().ToList(); var pink = cur.First(c => c.GetProperty("repeat").GetBoolean()); var teal = cur.First(c => !c.GetProperty("repeat").GetBoolean());
                    ck("mapaRetransmisionNoTapaLaRecepcion", pink.GetProperty("sag").GetDouble() > teal.GetProperty("sag").GetDouble() * 1.5, pink.GetProperty("sag").GetDouble().ToString("0") + " px frente a " + teal.GetProperty("sag").GetDouble().ToString("0") + " px"); await _mapR.CesiumCaptureAsync(Path.Combine(evid, "5-mapa-" + tag + ".png")); }
                else { ck("mapaWebTrazaRosa", false, "pagina del mapa no disponible"); }
                ShowOwnCard(); await wait(900); if (StationCard.Current != null) { ShotDialog(StationCard.Current, Path.Combine(evid, "6-ficha-" + tag + ".png")); StationCard.Current.Close(); }
                ToggleLegend(); await wait(900); ShotDialog(this, Path.Combine(evid, "7-leyenda-" + tag + ".png"));
                { var f = Application.OpenForms.Cast<Form>().FirstOrDefault(x => x != this && x.Visible && x.Controls.OfType<LegendView>().Any()); if (f != null) ShotDialog(f, Path.Combine(evid, "7-leyenda-ventana-" + tag + ".png")); ck("leyendaConRetransmision", _legend.Height >= LegendView.RowH * _legend.Rows, _legend.Height + "/" + LegendView.RowH * _legend.Rows); }
                ToggleLegend();

                // ventana minima: el panel de transmision completo
                WindowState = FormWindowState.Normal; await wait(500); Size = MinimumSize; ShowTool(Pg.Tx); await wait(800); await shot("8-panel-ventana-minima");
                var hidden = _txc.Panel.Controls.Cast<Control>().Where(c => c.Visible && c.Height > 0 && (c.Bottom > _txc.Panel.ClientSize.Height || c.Right > _txc.Panel.ClientSize.Width)).Select(c => (c.AccessibleName ?? c.Text) + " " + c.Bounds).ToList();
                ck("ventanaMinimaSinControlesRecortados", WindowState == FormWindowState.Normal && Width >= MinimumSize.Width && _txc.BDigi.Visible && hidden.Count == 0, Size.Width + "x" + Size.Height + " panel " + _txc.Panel.ClientSize.Height + ": " + string.Join(" · ", hidden));

                StopEngine(); await until(() => !_rt.Running, 20000); ck("motorDetenidoAlTerminar", !_rt.Running, "");
            }
            catch (Exception ex) { ck("excepcion", false, ex.ToString()); }
            var sb = new StringBuilder(); foreach (var c in checks) sb.AppendLine((c.Ok ? "OK    " : "FALLA ") + c.Name + (c.Detail.Length == 0 ? "" : "  -> " + c.Detail));
            sb.AppendLine(checks.Count(c => c.Ok) + "/" + checks.Count + " correctas");
            try { File.WriteAllText(Path.Combine(dir, "digipeater.txt"), sb.ToString(), new UTF8Encoding(false)); } catch (Exception) { }
            SelfTestExit = checks.All(c => c.Ok) ? 0 : 9; BeginInvoke(new Action(() => { _exiting = true; Close(); }));
        }
    }
}
