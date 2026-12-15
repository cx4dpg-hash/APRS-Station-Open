// Autoprueba aislada de PSK Reporter en la aplicacion (--selftest <carpeta> --selftest-psk): perfil ficticio en carpeta propia, TNC KISS falso y receptor UDP en 127.0.0.1, motor en marcha con el reloj real
// (el primer datagrama tarda entre 5 y 6 minutos; con --psk-solo-pantalla no se espera: solo se comprueba la presentacion y el estado posterior al envio es SINTETICO). Capturas SOLO de la ventana. Sin radio, sin transmision y sin trafico fuera de esta PC.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Engine;
using AprsStation.Core.Model;
using AprsStation.Core.Storage;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        private async void RunPskCheck()
        {
            var checks = new List<(string Name, bool Ok, string Detail)>(); var dir = _args.SelfTestDir; var evid = Path.Combine(dir, "capturas");
            Action<string, bool, string> ck = (n, ok, d) => checks.Add((n, ok, d ?? ""));
            TcpListener tnc = null; TcpClient link = null; UdpClient udp = null;
            try
            {
                _selfTestDone = true; Directory.CreateDirectory(evid);
                if (!AprsStation.Core.Safety.Isolation.Active) throw new InvalidOperationException("la prueba exige el aislamiento");
                tnc = new TcpListener(IPAddress.Loopback, 0); tnc.Start(); udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                int udpPort = ((IPEndPoint)udp.Client.LocalEndPoint).Port;
                var paths = Paths(); var store = new ProfileStore(paths); const string id = "psk-prueba";
                var p = SampleProfiles.FictitiousRxOnly(); p.Id = id; p.Name = "PSK prueba"; p.Role = StationRole.Monitor; p.Station.Callsign = "Q1TEST"; p.Station.Ssid = 7; p.Radio.FrequencyMhz = 144.39;
                p.Station.Location = new LocationInfo { Mode = LocationMode.Fixed, Latitude = -34.9, Longitude = -16.2 }; p.AprsIs.Enabled = false;
                p.ExternalTnc = new ExternalTncSettings { Enabled = true, Transport = TncTransport.Tcp, Host = "127.0.0.1", Port = ((IPEndPoint)tnc.LocalEndpoint).Port, KissPort = 0 };
                p.PskReporter = new PskReporterSettings { Enabled = false, LocalTestPort = udpPort };
                var saved = store.Save(p); if (!saved.Saved) throw new InvalidOperationException(string.Join(" ", saved.Issues.Select(i => i.Message)));
                LoadProfiles(id);
                Func<int, Task> wait = async ms => { await Task.Delay(ms); Application.DoEvents(); };
                Func<Func<bool>, int, Task<bool>> until = async (c, ms) => { for (int t = 0; t < ms && !c(); t += 100) await wait(100); return c(); };
                var area = Screen.PrimaryScreen.WorkingArea;
                Func<string, Task> shot = async name => { Show(); WindowState = FormWindowState.Normal;Size = new System.Drawing.Size(Math.Min(T.S(1240), area.Width), Math.Min(T.S(820), area.Height)); await wait(600); ShowConfig(Cfg.AprsIs); await wait(500); ConfigEditor.TestScroll(10000); await wait(900); ShotDialog(this, Path.Combine(evid, name + ".png")); };
                Show(); await shot("1-apagado");
                var ed = ConfigEditor;
                ck("apagadoDeOrigen", !ed.PskOn.Checked && ed.PskShown.Contains("Desactivado"), ed.PskShown);
                ed.PskOn.Checked = true; await wait(700); string msg; bool ok = ed.SaveNow(out msg); await wait(700);
                var disk = store.Load(id).Profile;
                ck("laCasillaActivaElEnvioReal", ok && disk.PskReporter != null && disk.PskReporter.Enabled && disk.PskReporter.Service && !disk.Tx.Enabled, msg);
                ck("elArchivoDelPerfilNoLlevaLaOpcion", !File.ReadAllText(paths.ProfilePath(id)).Contains("pskReporter"), "");
                {
                    var accept0 = tnc.AcceptTcpClientAsync(); StartEngine(); await Task.WhenAny(accept0, Task.Delay(30000)); await until(() => _rt.Running && _rt.PskStatus != null, 30000); await wait(800);
                    ck("elAislamientoBloqueaElServicioReal", _rt.PskStatus != null && !_rt.PskStatus.Active && _rt.PskStatus.Reason.Contains("Aislamiento"), _rt.PskStatus == null ? "" : _rt.PskStatus.Reason);
                    StopEngine(); await until(() => !_rt.Running, 20000); if (accept0.IsCompleted) accept0.Result.Close(); await wait(1500);
                }
                p = store.Load(id).Profile; p.PskReporter = new PskReporterSettings { Enabled = true, LocalTestPort = udpPort };
                if (!store.Save(p).Saved) throw new InvalidOperationException("no se guardo la prueba local");
                LoadProfiles(id); await wait(500);

                Func<Task<bool>> start = async () => { var accept = tnc.AcceptTcpClientAsync(); StartEngine(); bool up = await Task.WhenAny(accept, Task.Delay(30000)) == accept; if (up) link = accept.Result; return up && await until(() => _rt.Running && _rt.PskStatus != null && _rt.PskStatus.Active, 30000); };
                Action<string, string, bool> send = (src, via, used) =>
                {
                    var digis = via.Length == 0 ? new List<(string, bool)>() : new List<(string, bool)> { (via, used) };
                    var frame = Ax25Frame.Encode(src, "APRS", digis, Encoding.ASCII.GetBytes(">prueba"));
                    var k = new List<byte> { 0xC0, 0x00 }; foreach (var b in frame) { if (b == 0xC0) k.AddRange(new byte[] { 0xDB, 0xDC }); else if (b == 0xDB) k.AddRange(new byte[] { 0xDB, 0xDD }); else k.Add(b); } k.Add(0xC0);
                    link.GetStream().Write(k.ToArray(), 0, k.Count); link.GetStream().Flush();
                };
                bool started = await start(); ck("motorEnMarchaConPruebaLocal", started && _rt.PskStatus.LocalTarget.Address.Equals(IPAddress.Loopback) && _rt.PskStatus.LocalTarget.Port == udpPort, started ? _rt.PskStatus.LocalTarget.ToString() : "sin motor");
                ck("txNoHabilitada", _rt.Snapshot().TxState != "Enabled" && _rt.Snapshot().PttOpens == 0, _rt.Snapshot().TxState);
                var began = DateTimeOffset.UtcNow; await wait(1000);
                send("Q1TEST-9", "", false); send("Q1TEST-2", "Q1TEST-15", true); send("Q1TEST", "", false); send("Q1TEST-9", "", false); send("Q1TEST-7", "", false); send("Q1TEST-3", "NOGATE", false);
                await until(() => { var c = _rt.PskStatus.Counters; return c.Queued + c.Repeated + c.Discarded >= 6; }, 15000);
                var st = _rt.PskStatus;
                ck("reglasSobreRecepcionKiss", st.Counters.Queued == 3 && st.Counters.Repeated == 1 && st.Counters.Discarded == 2 && st.Pending == 3 && st.Counters.Datagrams == 0, st.Counters.ToString());
                ck("primerDatagramaNoAntesDe300s", st.NextDatagram >= began.AddSeconds(295), st.NextDatagram + " " + began);
                await shot("2-en-marcha-en-espera");
                ck("enPantalla", ConfigEditor.PskShown.Contains("PRUEBA LOCAL") && ConfigEditor.PskShown.Contains("En espera: 3") && ConfigEditor.PskShown.Contains("no consta"), ConfigEditor.PskShown);
                ck("interruptorIdentificadoYDisponibleEnMarcha", ConfigEditor.ReadOnly && ConfigEditor.PskOn.Enabled && ConfigEditor.PskOn.Text == "Enviar recepciones RF a PSK Reporter", ConfigEditor.PskOn.Text);
                {
                    var before = File.ReadAllText(paths.ProfilePath(id)); var side = Path.Combine(paths.Root, "config", "psk-reporter", id + ".json"); var sideBefore = File.ReadAllText(side);
                    Func<string, Task<int>> order = async v => { var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false }; foreach (var x in new[] { "--home", paths.Root, "--psk-reporter", v, "--profile", id }) psi.ArgumentList.Add(x); using (var c = System.Diagnostics.Process.Start(psi)) { await c.WaitForExitAsync(); return c.ExitCode; } };
                    int code = await order("off"); bool off = await until(() => _rt.PskStatus != null && !_rt.PskStatus.Active, 15000);
                    ck("ordenExternaApagaSinReiniciar", code == 0 && off && _rt.Running, code + " " + (_rt.PskStatus == null ? "" : _rt.PskStatus.Reason));
                    code = await order("on"); bool blocked = await until(() => _rt.PskStatus != null && _rt.PskStatus.Reason.Contains("Aislamiento"), 15000);
                    ck("ordenExternaPideElServicio_bloqueadoPorAislamiento", code == 0 && blocked && store.Load(id).Profile.PskReporter.Service, code + " " + (_rt.PskStatus == null ? "" : _rt.PskStatus.Reason));
                    ck("laOrdenNoTocaElPerfilNiLaTx", File.ReadAllText(paths.ProfilePath(id)) == before && _rt.Snapshot().TxState != "Enabled" && _rt.Snapshot().PttOpens == 0, "");
                    File.WriteAllText(side, sideBefore); ReloadPskOption(); bool back = await until(() => _rt.PskStatus != null && _rt.PskStatus.Active, 15000);
                    ck("vuelveLaPruebaLocal", back && _rt.PskStatus.LocalTarget != null, "");

                    // el interruptor de la pantalla, con el motor en marcha: se guarda y se aplica en el acto
                    send("Q1TEST-8", "", false); bool waiting = await until(() => _rt.PskStatus.Pending >= 1, 15000);
                    ConfigEditor.PskOn.Checked = true; await wait(900);
                    ck("interruptorEnciendeEnMarcha_servicioBloqueadoPorAislamiento", store.Load(id).Profile.PskReporter is { Enabled: true, Service: true } && _rt.Running && _rt.PskStatus.Reason.Contains("Aislamiento") && !ConfigEditor.Dirty, ConfigEditor.PskShown);
                    await shot("2b-interruptor-encendido-en-marcha");
                    ConfigEditor.PskOn.Checked = false; await wait(900);
                    ck("interruptorApagaEnMarchaYDescartaPendientes", waiting && store.Load(id).Profile.PskReporter is { Enabled: false } && _rt.Running && !_rt.PskStatus.Active && _rt.PskStatus.Pending == 0 && !ConfigEditor.Dirty && ConfigEditor.PskShown.Contains("Desactivado") && ConfigEditor.PskShown.Contains("lo que esperaba se descartó"), ConfigEditor.PskShown);
                    ck("elInterruptorNoTocaElPerfilNiLaTx", File.ReadAllText(paths.ProfilePath(id)) == before && _rt.Snapshot().TxState != "Enabled" && _rt.Snapshot().PttOpens == 0, _rt.Snapshot().TxState);
                    await shot("2c-interruptor-apagado-en-marcha");
                    StopEngine(); await until(() => !_rt.Running, 20000); link?.Close(); await wait(1500);
                    bool again = await start();
                    ck("apagadoPersisteTrasReiniciarElMotor", !again && _rt.Running && store.Load(id).Profile.PskReporter is { Enabled: false }, _rt.PskStatus == null ? "" : _rt.PskStatus.Reason);
                    StopEngine(); await until(() => !_rt.Running, 20000); link?.Close(); await wait(1500);
                    File.WriteAllText(side, sideBefore); LoadProfiles(id); await wait(500);
                    ck("vuelveLaPruebaLocalAlIniciar", await start() && _rt.PskStatus.LocalTarget != null && _rt.PskStatus.Pending == 0, "");
                    SetSpace(Space.Map); ShowConfig(Cfg.AprsIs); await wait(500);
                }
                Func<Task> registry = async () =>
                {
                    SetSpace(Space.Log); await wait(800); _reg.SetOwn(false); _reg.SetPeriod(3); for (int i = 0; i < 6; i++) _reg.SetKindOn(i, false); _reg.SetKindOn(6, true); await wait(900);
                };
                await registry();
                ck("registroFiltroPskMuestraElError", _reg.Total >= 1 && _reg.RowAtIndex(_reg.GridRowCount - 1) is { Status: "Error" } err && err.Content.Contains("Aislamiento") && err.EventText == "PSK Reporter", "total=" + _reg.Total);
                _reg.SelectAt(0); await wait(500); ShotTo("5-registro-errores.png");
                SetSpace(Space.Map); ShowConfig(Cfg.AprsIs); await wait(500);
                began = DateTimeOffset.UtcNow; await wait(500);
                if (_args.PskScreenOnly)
                {
                    ck("textoFinalEnEspera", ConfigEditor.PskShown.Contains("enviadas por UDP: 0 estaciones · datagramas: 0") && ConfigEditor.PskShown.Contains("Aún sin envíos · próximo datagrama no antes de "), ConfigEditor.PskShown);
                    var now = DateTimeOffset.Now; var real = _rt.PskStatus;
                    var synthetic = real with { Counters = new AprsStation.Core.Reporting.PskCounters(3, 1, 2, 1, 3, 0), Pending = 0, LastSent = now, NextDatagram = now.AddSeconds(300) };
                    ConfigEditor.PskStateText = _ => PskRunningText(synthetic);
                    await wait(2600); await shot("3-presentacion-tras-envio-SINTETICA");
                    ConfigEditor.PskStateText = _ => PskRunningText(synthetic with { Service = "report.pskreporter.info:4739", LocalTarget = null });
                    await wait(2600); await shot("4-servicio-tras-envio-SINTETICA");
                    ck("textoDelServicio_estadoSintetico", ConfigEditor.PskShown.Contains("ACTIVO · informa a report.pskreporter.info:4739") && ConfigEditor.PskShown.Contains("Compruébelo en pskreporter.info") && !ConfigEditor.PskShown.Contains("PRUEBA"), ConfigEditor.PskShown);
                    ConfigEditor.PskStateText = _ => PskRunningText(synthetic);
                    await wait(2600);
                    ck("textoFinalTrasEnvio_estadoSintetico", ConfigEditor.PskShown.Contains("enviadas por UDP: 3 estaciones · datagramas: 1") && ConfigEditor.PskShown.Contains("Último envío por UDP: ") && ConfigEditor.PskShown.Contains("Aceptado o publicado: no consta"), ConfigEditor.PskShown);
                    ck("nadaLlegoPorUdp", udp.Available == 0, "");
                    StopEngine(); await until(() => !_rt.Running, 20000); ck("motorDetenidoAlTerminar", !_rt.Running, "");
                    goto done;
                }
                // lo oido antes de la prueba del interruptor se descarto: se vuelve a oir (el KISS falso es el del ultimo arranque)
                began = DateTimeOffset.UtcNow;
                send("Q1TEST-9", "", false); send("Q1TEST-2", "Q1TEST-15", true); send("Q1TEST", "", false);
                await until(() => _rt.PskStatus.Pending == 3, 15000);
                WindowState = FormWindowState.Minimized;

                var receive = udp.ReceiveAsync(); bool arrived = await Task.WhenAny(receive, Task.Delay(390000)) == receive;
                var at = DateTimeOffset.UtcNow; var data = arrived ? receive.Result.Buffer : new byte[0];
                var senders = PskSenders(data); var text = Encoding.Latin1.GetString(data);
                ck("datagramaLocalTrasElIntervalo", arrived && (at - began).TotalSeconds >= 300 && IPAddress.IsLoopback(receive.Result.RemoteEndPoint.Address), arrived ? (at - began).TotalSeconds.ToString("0") + " s" : "no llegó");
                ck("estacionesInformadas", senders.Select(x => x.Call).OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(new[] { "Q1TEST", "Q1TEST-15", "Q1TEST-9" }), string.Join(" ", senders.Select(x => x.Call)));
                ck("receptorFrecuenciaModoYMarca", text.Contains("Q1TEST-7") && text.Contains("IF15vc") && senders.Count == 3 && senders.All(x => x.Hz == 144390000 && x.Mode == "PKT" && x.Source == 0x81), "");
                await until(() => _rt.PskStatus.Counters.Datagrams == 1, 5000);
                await shot("3-enviado-por-udp");
                ck("pantallaDiceEnviadoPorUdp", ConfigEditor.PskShown.Contains("enviadas por UDP: 3 estaciones · datagramas: 1") && ConfigEditor.PskShown.Contains("Aceptado o publicado: no consta"), ConfigEditor.PskShown);
                var sentAt = _rt.PskStatus.LastSent.Value;
                WindowState = FormWindowState.Normal; await wait(3000); await registry();
                var row = _reg.RowAtIndex(0);
                ck("registroMuestraElEnvio", row is { Status: "Enviado por UDP", Origin: "PSK Reporter", Dest: "Q1TEST-7" } && row.Route == "144.390 MHz · PKT" && row.Call.Contains("Q1TEST-15") && row.EventText == "PSK Reporter", row == null ? "sin fila" : row.ToString());
                _reg.SelectAt(0); await wait(500);
                ck("fichaDelEnvio", _reg.DetailText.Contains("Enviado por UDP") && _reg.DetailText.Contains("no consta") && _reg.DetailText.Contains("PSK Reporter") && !_reg.DetailText.Contains("TX RF"), _reg.DetailText);
                ShotTo("6-registro-envio.png");
                _reg.SetTabForTest(2); await wait(500);
                ck("eventosRelacionadosDelEnvio", _reg.RelatedCount == 3 && _reg.RelatedTexts.All(x => x.StartsWith("Confirmada")), _reg.RelatedCount + " " + string.Join(" ; ", _reg.RelatedTexts));
                ShotTo("7-registro-relacionados.png");
                _reg.SetTabForTest(0); SetSpace(Space.Map); ShowConfig(Cfg.AprsIs); await wait(500);

                StopEngine(); await until(() => !_rt.Running, 20000); link?.Close(); await wait(1500);
                started = await start(); await wait(1000);
                send("Q1TEST-9", "", false); send("Q1TEST-4", "", false); await until(() => { var c = _rt.PskStatus.Counters; return c.Queued + c.Repeated >= 2; }, 15000);
                st = _rt.PskStatus;
                ck("limitesTrasReiniciar", started && st.Counters.Repeated == 1 && st.Counters.Queued == 1 && st.NextDatagram >= sentAt.AddSeconds(300), st.Counters + " · próximo " + st.NextDatagram + " · anterior " + sentAt);
                StopEngine(); await until(() => !_rt.Running, 20000); ck("motorDetenidoAlTerminar", !_rt.Running && _rt.PskStatus == null, "");
                await registry(); ck("elHistorialSeConservaTrasReiniciar", _reg.Total >= 2 && Enumerable.Range(0, _reg.GridRowCount).Any(i => _reg.RowAtIndex(i)?.Status == "Enviado por UDP"), "total=" + _reg.Total);
            done:;
            }
            catch (Exception ex) { ck("excepcion", false, ex.ToString()); }
            finally { try { link?.Close(); tnc?.Stop(); udp?.Dispose(); } catch (Exception) { } }
            var sb = new StringBuilder(); foreach (var c in checks) sb.AppendLine((c.Ok ? "OK    " : "FALLA ") + c.Name + (c.Detail.Length == 0 ? "" : "  -> " + c.Detail.Replace("\n", " | ")));
            sb.AppendLine(checks.Count(c => c.Ok) + "/" + checks.Count + " correctas");
            try { File.WriteAllText(Path.Combine(dir, "psk.txt"), sb.ToString(), new UTF8Encoding(false)); } catch (Exception) { }
            SelfTestExit = checks.All(c => c.Ok) ? 0 : 9; BeginInvoke(new Action(() => { _exiting = true; Close(); }));
        }

        /// <summary>Estaciones del bloque 0x9993 de un datagrama de prueba.</summary>
        private static List<(string Call, uint Hz, string Mode, byte Source)> PskSenders(byte[] d)
        {
            var list = new List<(string, uint, string, byte)>(); int i = 16;
            while (i + 4 <= d.Length)
            {
                int id = d[i] << 8 | d[i + 1], len = d[i + 2] << 8 | d[i + 3]; if (len < 4 || i + len > d.Length) break;
                if (id == 0x9993)
                {
                    int j = i + 4, end = i + len;
                    while (j < end && d[j] != 0)
                    {
                        var call = Encoding.UTF8.GetString(d, j + 1, d[j]); j += 1 + d[j];
                        uint hz = (uint)(d[j] << 24 | d[j + 1] << 16 | d[j + 2] << 8 | d[j + 3]); j += 4;
                        var mode = Encoding.UTF8.GetString(d, j + 1, d[j]); j += 1 + d[j];
                        list.Add((call, hz, mode, d[j])); j += 1; j += 1 + d[j] + 4;          // tipo de dato, locator y hora
                    }
                }
                i += len;
            }
            return list;
        }
    }
}
