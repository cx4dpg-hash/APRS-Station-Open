// Autoprueba de la meteorologia del Visor 3D (--selftest-resumen --resumen-fase 17), en la aplicacion aislada. Con COPIAS de datos reales:
// evidencias y grabacion con DEMOGLB I y un segundo recorrido, rendimiento, y el funcionamiento completo (descarga desde la aplicacion, reutilizacion, cancelacion,
// cortes y recuperacion, mapa dañado, pausa por bajo rendimiento y seguimiento en vivo) contra un proveedor local (tools\meteo_proveedor_prueba.py).
// Con APRSSTATION_CARTO_TEST=1 y la credencial propia, satelite y relieve de Cesium Ion.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;
using AprsStation.Core.Weather;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        private static long Utc17(int day, int h, int m, int s) { return new DateTimeOffset(2026, 11, day, h, m, s, TimeSpan.Zero).ToUnixTimeMilliseconds(); }
        private static string I17(double x) { return x.ToString("0.###", CultureInfo.InvariantCulture); }

        private async Task<JsonElement?> State17(Viewer3DControl v)
        {
            return await Page3d(v, "(window.viewerApi.render(), (() => { const s = window.viewerApi.state(); return JSON.stringify({m: s.meteo, base: s.baseMode, terr: s.terrainSampled, tiles: window.viewerApi.tileLoaded(), e: window.viewerApi.errors(), re: s.renderError, fail: window.viewerApi.meteoFailure(), t: s.tDisp, mode: s.mode, badge: (document.getElementById('cloudBadge').hidden ? '' : document.getElementById('cloudBadge').textContent), size: [document.querySelector('#cesiumContainer canvas').width, document.querySelector('#cesiumContainer canvas').height]}); })())");
        }

        private async Task<JsonElement?> Until17(Viewer3DControl v, Func<JsonElement, bool> done, int seconds)
        {
            JsonElement? s = null; var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < seconds) { s = await State17(v); if (s.HasValue && done(s.Value)) break; await Task.Delay(500); }
            return s;
        }

        private static string Aim17(string camera, double el, double dist)
        {
            return camera == "side"
                ? "A.setCamera('side',{instant:true}); A.render(); A.orbit(0, " + I17(el) + " - A.state().camera.elDeg); A.render(); A.zoomBy(" + I17(dist) + " / A.state().camera.distM);"
                : "A.setCamera('overview',{instant:true}); A.render(); A.zoomBy(" + I17(dist) + ");" + (el != 0 ? " A.orbit(0, " + I17(el) + ");" : "");
        }

        /// <summary>Coloca la camara y el instante, espera datos y teselas, y captura SOLO el contenido del visor.</summary>
        private async Task<JsonElement?> View17(Viewer3DControl v, string dir, string name, long t, string camera, double el, double dist, bool meteo, List<string> log)
        {
            await Page3d(v, "(() => { const A = window.viewerApi; A.pause(); A.panels(false); A.setMeteo(" + (meteo ? "true" : "false") + "); A.seekAbs(" + t + "); " + Aim17(camera, el, dist) + " A.render(); return 'null'; })()");
            JsonElement? s = null; int stable = 0;
            for (int i = 0; i < 80; i++)
            {
                await Task.Delay(500); s = await State17(v);
                bool ready = s.HasValue && V3b(s.Value, "tiles") && (!meteo || V3b(s.Value, "m.visible") || V3s(s.Value, "m.reason").Length > 0);
                stable = ready ? stable + 1 : 0; if (stable >= 4) break;
            }
            await Task.Delay(1200); await v.CaptureAsync(Path.Combine(dir, name + ".png"));
            log.Add(name + " " + (s.HasValue ? s.Value.ToString() : ""));
            return s;
        }

        private static (double Cpu, long Ws) Usage17(IEnumerable<int> ids)
        {
            double cpu = 0; long ws = 0;
            foreach (int id in ids) { try { using var p = Process.GetProcessById(id); cpu += p.TotalProcessorTime.TotalSeconds; ws += p.WorkingSet64; } catch (Exception) { } }
            return (cpu, ws);
        }

        /// <summary>Calidad grafica: la misma escena, camara, resolucion e instante sin meteorologia, en automatica y en alta; y rendimiento reproduciendo.</summary>
        private async Task CompareQuality17(Action<string, bool, string> Ck, Viewer3DControl v, string ev)
        {
            var log = new List<string>(); var perf = new List<string>();
            var scenes = new (string Name, long T, double El, double Dist)[] { ("1-dentro", Utc17(15, 13, 21, 20), -6, 430), ("2-recorrido", Utc17(15, 13, 24, 30), 18, 900), ("3-sobre-la-capa", Utc17(15, 13, 31, 0), 14, 1200), ("4-horizonte", Utc17(15, 13, 24, 30), 3, 2500), ("5-estratosfera", Utc17(15, 15, 12, 0), 16, 9000) };
            foreach (var c in scenes)
                foreach (var q in new[] { "A-sin", "B-auto", "C-alta" })
                {
                    if (q != "A-sin") await Page3d(v, "(window.viewerApi.setMeteoQuality('" + (q == "C-alta" ? "alta" : "auto") + "'), 'null')");
                    var s = await View17(v, ev, c.Name + "-" + q, c.T, "side", c.El, c.Dist, q != "A-sin", log);
                    if (q != "A-sin") Ck("calidad_" + c.Name + "_" + q, s.HasValue && V3b(s.Value, "m.visible") && s.Value.GetProperty("e").GetArrayLength() == 0 && V3s(s.Value, "fail") == "", s.HasValue ? V3s(s.Value, "m.reason") + " " + V3s(s.Value, "fail") : "sin estado");
                }
            // ventana oculta (como en la bandeja): el visor deja de dibujar y al volver sigue
            async Task<double> Frames() { var f = await Page3d(v, "JSON.stringify({n: window.viewerApi.frames()})"); return f.HasValue ? V3d(f.Value, "n") : -1; }
            Hide(); await Task.Delay(2500); double h0 = await Frames(); await Task.Delay(3000); double h1 = await Frames();
            Show(); WindowState = FormWindowState.Maximized; await Task.Delay(2500); double s0 = await Frames(); await Task.Delay(2000); double s1 = await Frames();
            Ck("calidad_ocultoNoDibuja", h0 >= 0 && h1 == h0 && s1 > s0 + 10, "oculto " + h0 + " -> " + h1 + " · visible " + s0 + " -> " + s1);
            foreach (var c in new (string Name, long T, double El, double Dist)[] { ("transito", Utc17(15, 13, 21, 0), 3, 420), ("capa", Utc17(15, 13, 30, 0), 14, 1200) })
                foreach (var q in new[] { "sin", "auto", "alta", "sin", "auto" })
                {
                    bool on = q != "sin"; string name = c.Name + "-" + perf.Count + "-" + q;
                    if (on) await Page3d(v, "(window.viewerApi.setMeteoQuality('" + q + "'), 'null')");
                    await View17(v, ev, "p-" + name, c.T, "side", c.El, c.Dist, on, new List<string>());
                    await Page3d(v, "(() => { const A = window.viewerApi; A.setSpeed(2); A.play(); window.__d = []; let last = performance.now(); window.__run = true; const f = (n) => { window.__d.push(n - last); last = n; if (window.__run) requestAnimationFrame(f); }; requestAnimationFrame(f); return 'null'; })()");
                    await Task.Delay(5000); await Page3d(v, "(window.__d = [], 'null')");
                    var ids = v.ProcessIds().Append(Environment.ProcessId).Distinct().ToList(); File.WriteAllText(Path.Combine(ev, "gpu-" + name + ".ids"), string.Join(",", ids));
                    var u0 = Usage17(ids); var sw = Stopwatch.StartNew(); await Task.Delay(22000);
                    var r = await Page3d(v, "(() => { window.__run = false; const d = window.__d.slice().sort((a, b) => a - b), sum = d.reduce((a, b) => a + b, 0); const m = window.viewerApi.state().meteo; return JSON.stringify({fps: 1000 * d.length / sum, p95: d[Math.floor(d.length * 0.95)], max: d[d.length - 1], n: d.length, level: m.level, paused: m.paused, vis: m.visible}); })()");
                    var u1 = Usage17(ids); double secs = sw.Elapsed.TotalSeconds; await Page3d(v, "(window.viewerApi.pause(), 'null')");
                    perf.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1}; fps={2:0.0}; p95={3:0.0} ms; max={4:0} ms; cpu={5:0.0} %; memoria={6:0} MB; {7}", c.Name, q, r.HasValue ? V3d(r.Value, "fps") : 0, r.HasValue ? V3d(r.Value, "p95") : 0, r.HasValue ? V3d(r.Value, "max") : 0, 100 * (u1.Cpu - u0.Cpu) / secs / Environment.ProcessorCount, u1.Ws / 1048576.0, r.HasValue ? r.Value.ToString() : ""));
                    File.WriteAllLines(Path.Combine(ev, "rendimiento.txt"), perf);
                    if (q == "auto") Ck("calidad_automaticaSostiene20_" + perf.Count, r.HasValue && V3d(r.Value, "fps") >= 20 && !V3b(r.Value, "paused"), perf[perf.Count - 1]);
                }
            var end = await State17(v); log.Add("lienzo " + (end.HasValue ? end.Value.GetProperty("size").ToString() : ""));
            File.WriteAllLines(Path.Combine(ev, "estados.txt"), log);
            CloseSummary3D(); Application.DoEvents();
        }

        private async Task RunMeteoCheck(Action<string, bool, string> Ck, string db)
        {
            string ev = Path.Combine(_args.SelfTestDir, "evidencia"); Directory.CreateDirectory(ev); var log = new List<string>(); var perf = new List<string>();
            string frames = Path.Combine(_args.SelfTestDir, "cuadros"); Directory.CreateDirectory(frames); string mode = Path.Combine(_args.SelfTestDir, "proveedor-modo.txt");
            void Provider(string m) { File.WriteAllText(mode, m); }
            Provider("ok");
            SavedTrack mt; List<TrackSample> pts; using (var chk = new SavedTrackStore(SavedTrackStore.PathFor(db))) { var l = chk.List(); mt = l.OrderByDescending(x => x.Points).First(); pts = chk.Points(mt.Id); }
            Ck("meteo_mantecaCompleta", mt.Call == "QX1KWO-11" && pts.Count == 1705, "puntos=" + pts.Count);
            bool carto = Environment.GetEnvironmentVariable("APRSSTATION_CARTO_TEST") == "1";
            WindowState = FormWindowState.Maximized; SetSpace(Space.Map); OpenSaved(mt.Id); OpenSegmentIn3DForTest(); var v = SummaryViewer;
            if (!await Wait3d(v, pts.Count)) { Ck("meteo_visorListo", false, v.LastError); return; }
            JsonElement? s = null;
            for (int i = 0; i < 100; i++) { s = await Page3d(v, "(window.viewerApi.render(), JSON.stringify(window.viewerApi.state()))"); if (!carto || (s.HasValue && V3s(s.Value, "baseMode") == "ion" && V3d(s.Value, "terrainSampled") > 0)) break; await Task.Delay(600); }
            Ck("meteo_sateliteYRelieve", s.HasValue && (!carto || (V3s(s.Value, "baseMode") == "ion" && V3d(s.Value, "terrainSampled") > 0)), s.HasValue ? V3s(s.Value, "badge") + " · muestras de terreno " + V3d(s.Value, "terrainSampled") : "sin estado");
            Ck("meteo_apagadaPorDefectoYCalidadAutomatica", s.HasValue && !V3b(s.Value, "meteo.enabled") && V3s(s.Value, "meteo.quality") == "auto", "");

            if (Environment.GetEnvironmentVariable("APRSSTATION_METEO_SOLO") == "calidad") { await CompareQuality17(Ck, v, ev); return; }
            bool only = Environment.GetEnvironmentVariable("APRSSTATION_METEO_SOLO") == "red";      // repetir solo la red (cortes) y el seguimiento en vivo
            if (!only)
            {
            // ------------------------------------------------ evidencias (calidad automatica)
            await View17(v, ev, "01-encima-sin-meteo", Utc17(15, 13, 31, 0), "side", 14, 1200, false, log);
            var a = await View17(v, ev, "02-encima", Utc17(15, 13, 31, 0), "side", 14, 1200, true, log);
            Ck("meteo_visibleDesdeLaCacheLocal", a.HasValue && V3b(a.Value, "m.visible") && V3d(a.Value, "m.errors") == 0, a.HasValue ? V3s(a.Value, "m.reason") : "");
            await View17(v, ev, "03-debajo", Utc17(15, 12, 25, 0), "side", -12, 60, true, log);
            await View17(v, ev, "04-dentro", Utc17(15, 13, 21, 20), "side", -6, 430, true, log);
            await View17(v, ev, "05-saliendo", Utc17(15, 13, 21, 45), "side", 2, 420, true, log);
            await View17(v, ev, "06-estratosfera", Utc17(15, 15, 12, 0), "side", 16, 9000, true, log);
            await View17(v, ev, "07-region-1320", Utc17(15, 13, 21, 0), "overview", 0, 3.2, true, log);
            await View17(v, ev, "08-region-1535", Utc17(15, 15, 35, 0), "overview", 0, 3.2, true, log);
            await View17(v, ev, "09-zonas-sin-datos", Utc17(15, 14, 21, 0), "overview", 0, 8, true, log);
            await View17(v, ev, "10-descenso", Utc17(15, 15, 35, 0), "side", 12, 2500, true, log);
            await Page3d(v, "(window.viewerApi.panels(true), window.viewerApi.openMenu('layers'), 'null')"); await Task.Delay(1500); await v.CaptureAsync(Path.Combine(ev, "11-controles.png")); await Page3d(v, "(window.viewerApi.closeMenus(), window.viewerApi.panels(false), 'null')");

            // ------------------------------------------------ rendimiento durante la reproduccion atravesando la capa
            foreach (var q in new[] { "sin", "auto", "sin", "auto" })
            {
                bool on = q != "sin"; string name = "p" + perf.Count + "-" + q;
                if (on) await Page3d(v, "(window.viewerApi.setMeteoQuality('auto'), 'null')");
                await View17(v, ev, name, Utc17(15, 13, 21, 0), "side", 3, 420, on, new List<string>());
                await Page3d(v, "(() => { const A = window.viewerApi; A.setSpeed(2); A.play(); window.__d = []; let last = performance.now(); window.__run = true; const f = (n) => { window.__d.push(n - last); last = n; if (window.__run) requestAnimationFrame(f); }; requestAnimationFrame(f); return 'null'; })()");
                await Task.Delay(4000); await Page3d(v, "(window.__d = [], 'null')");
                var ids = v.ProcessIds().Append(Environment.ProcessId).Distinct().ToList();
                var u0 = Usage17(ids); var sw = Stopwatch.StartNew(); File.WriteAllText(Path.Combine(ev, "gpu-" + name + ".ids"), string.Join(",", ids));
                await Task.Delay(24000);
                var r = await Page3d(v, "(() => { window.__run = false; const d = window.__d.slice().sort((a, b) => a - b), sum = d.reduce((a, b) => a + b, 0); const m = window.viewerApi.state().meteo; return JSON.stringify({fps: 1000 * d.length / sum, p95: d[Math.floor(d.length * 0.95)], max: d[d.length - 1], n: d.length, level: m.level, paused: m.paused, vis: m.visible}); })()");
                var u1 = Usage17(ids); double secs = sw.Elapsed.TotalSeconds;
                await Page3d(v, "(window.viewerApi.pause(), 'null')");
                perf.Add(string.Format(CultureInfo.InvariantCulture, "{0}; fps={1:0.0}; p95={2:0.0} ms; max={3:0} ms; cuadros={4}; cpu={5:0.0} % del equipo; memoria={6:0} MB; {7}",
                    q, r.HasValue ? V3d(r.Value, "fps") : 0, r.HasValue ? V3d(r.Value, "p95") : 0, r.HasValue ? V3d(r.Value, "max") : 0, r.HasValue ? V3d(r.Value, "n") : 0, 100 * (u1.Cpu - u0.Cpu) / secs / Environment.ProcessorCount, u1.Ws / 1048576.0, r.HasValue ? r.Value.ToString() : ""));
                if (on) Ck("meteo_automaticaSostiene20_" + perf.Count, r.HasValue && V3d(r.Value, "fps") >= 20 && !V3b(r.Value, "paused"), perf[perf.Count - 1]);
            }
            File.WriteAllLines(Path.Combine(ev, "rendimiento.txt"), perf);

            // ------------------------------------------------ grabacion: transito por la capa y evolucion de la region
            int n = 0;
            await View17(v, ev, "g-inicio-transito", Utc17(15, 13, 21, 0), "side", 3, 420, true, new List<string>());
            for (int i = 0; i <= 75; i++)
            {
                await Page3d(v, "(window.viewerApi.seekAbs(" + (Utc17(15, 13, 21, 0) + i * 2000) + "), window.viewerApi.render(), 'null')"); await Task.Delay(90);
                await v.CaptureAsync(Path.Combine(frames, "f" + (n++).ToString("000") + ".png"));
            }
            int transit = n;
            await View17(v, ev, "g-inicio-evolucion", Utc17(15, 12, 24, 0), "overview", 0, 3.2, true, new List<string>());
            for (long t = Utc17(15, 12, 24, 0); t <= Utc17(15, 15, 56, 0); t += 240000)
            {
                await Page3d(v, "(window.viewerApi.seekAbs(" + t + "), window.viewerApi.render(), 'null')"); await Task.Delay(450);
                await v.CaptureAsync(Path.Combine(frames, "f" + (n++).ToString("000") + ".png"));
            }
            File.WriteAllText(Path.Combine(_args.SelfTestDir, "cuadros.txt"), transit + " " + n);
            var rec = await State17(v); Ck("meteo_grabacion", n > 120 && rec.HasValue && rec.Value.GetProperty("e").GetArrayLength() == 0, "cuadros " + n + " (transito " + transit + ") · fundidos " + (rec.HasValue ? V3d(rec.Value, "m.transitions") : -1));
            Ck("meteo_sinDescargasConTodoEnCache", Meteo.Downloads == 0, "descargas " + Meteo.Downloads);

            }
            // ------------------------------------------------ descarga desde la aplicacion, reutilizacion, cancelacion, cortes y recuperacion
            bool provider = GoesSource.TestOrigin(Environment.GetEnvironmentVariable(GoesSource.TestOriginVar)) != null;
            if (provider && only)
            {
                Provider("cortes"); await Page3d(v, "(window.viewerApi.setMeteo(true), window.viewerApi.seekAbs(" + Utc17(15, 18, 25, 0) + "), window.viewerApi.render(), 'null')");
                var cut = await Until17(v, x => V3b(x, "m.visible"), 150);
                Ck("meteo_respuestasCortadasSeReintentan", cut.HasValue && V3b(cut.Value, "m.visible") && Meteo.Downloads >= 1, "descargas " + Meteo.Downloads + " · " + (cut.HasValue ? V3s(cut.Value, "m.reason") : ""));
                Provider("ok");
            }
            else if (provider)
            {
                await View17(v, ev, "12-descargada-en-la-aplicacion", Utc17(15, 16, 45, 0), "overview", 0, 3.2, true, log);
                var d1 = await Until17(v, x => V3b(x, "m.visible"), 60); await Task.Delay(1500); await v.CaptureAsync(Path.Combine(ev, "12-descargada-en-la-aplicacion.png"));
                Ck("meteo_descargaDesdeLaAplicacion", d1.HasValue && V3b(d1.Value, "m.visible") && Meteo.Downloads >= 1, "descargas " + Meteo.Downloads + " · " + (Meteo.DownloadedBytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB");
                await Task.Delay(25000); int had = Meteo.Downloads;
                await Page3d(v, "(window.viewerApi.seekAbs(" + Utc17(15, 13, 31, 0) + "), window.viewerApi.render(), 'null')"); await Task.Delay(4000);
                await Page3d(v, "(window.viewerApi.seekAbs(" + Utc17(15, 16, 45, 0) + "), window.viewerApi.render(), 'null')"); await Task.Delay(5000);
                Ck("meteo_reutilizaSinDescargar", Meteo.Downloads == had, had + " → " + Meteo.Downloads);

                Provider("lento"); int cancelled = MeteoCancelled; int before = Meteo.Downloads;
                await Page3d(v, "(window.viewerApi.seekAbs(" + Utc17(15, 17, 25, 0) + "), window.viewerApi.render(), 'null')"); await Task.Delay(6000);
                await Page3d(v, "(window.viewerApi.setMeteo(false), window.viewerApi.render(), 'null')"); await Task.Delay(15000);
                Ck("meteo_cancelaLaDescargaQueYaNoSirve", MeteoCancelled > cancelled && Meteo.Downloads == before, "cancelados " + MeteoCancelled + " · descargas " + before + " → " + Meteo.Downloads);

                Provider("caido");
                await Page3d(v, "(window.viewerApi.setMeteo(true), window.viewerApi.seekAbs(" + Utc17(15, 17, 45, 0) + "), window.viewerApi.render(), 'null')");
                var off = await Until17(v, x => V3s(x, "m.reason").Length > 0, 90);
                Ck("meteo_corteInformadoSinParecerDespejado", off.HasValue && !V3b(off.Value, "m.visible") && V3b(off.Value, "m.hatched") && V3s(off.Value, "m.reason").Contains("descargar"), off.HasValue ? V3s(off.Value, "m.reason") : "");
                await Task.Delay(800); await v.CaptureAsync(Path.Combine(ev, "13-sin-conexion.png"));
                Provider("ok"); var sw2 = Stopwatch.StartNew(); var back = await Until17(v, x => V3b(x, "m.visible"), 150);
                Ck("meteo_recuperaSolaTrasElCorte", back.HasValue && V3b(back.Value, "m.visible"), "en " + sw2.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s sin tocar nada");

                Provider("cortes");
                await Page3d(v, "(window.viewerApi.seekAbs(" + Utc17(15, 18, 25, 0) + "), window.viewerApi.render(), 'null')");
                var cut = await Until17(v, x => V3b(x, "m.visible"), 150);
                Ck("meteo_respuestasCortadasSeReintentan", cut.HasValue && V3b(cut.Value, "m.visible"), cut.HasValue ? V3s(cut.Value, "m.reason") : "");
                Provider("ok"); await Task.Delay(20000);

                var region = WeatherRegion.For(pts.Select(p => (p.Lat, p.Lon)).ToList(), pts[0].Lat, pts[0].Lon); var slot = WeatherService.Floor(new DateTime(2026, 11, 15, 16, 45, 0, DateTimeKind.Utc));
                var cached = Meteo.Cached(slot, region); bool repaired = false;
                if (cached != null) { using (var f = new FileStream(cached.File, FileMode.Open)) f.SetLength(100); var again = await Task.Run(() => Meteo.GetAsync(slot, region)); repaired = again.State == WeatherState.Ready && !again.FromCache && new FileInfo(again.Map.File).Length > 1000; }
                Ck("meteo_mapaDañadoSeVuelveAObtener", repaired, cached == null ? "sin mapa" : Path.GetFileName(cached.File));
            }
            else Ck("meteo_proveedorDePrueba", false, "sin " + GoesSource.TestOriginVar);

            if (!only)
            {
            // ------------------------------------------------ pausa por bajo rendimiento (cuadros lentos simulados) y reanudacion sola
            await Page3d(v, "(window.viewerApi.setMeteo(true), window.viewerApi.setMeteoQuality('auto'), window.viewerApi.seekAbs(" + Utc17(15, 13, 31, 0) + "), window.viewerApi.render(), 'null')"); await Until17(v, x => V3b(x, "m.visible"), 20);
            await Page3d(v, "(window.viewerApi.meteoTestFrame(80), 'null')");
            var paused = await Until17(v, x => V3b(x, "m.paused"), 120);
            Ck("meteo_reduceYPausaConBajoRendimiento", paused.HasValue && V3b(paused.Value, "m.paused") && !V3b(paused.Value, "m.visible") && V3b(paused.Value, "m.hatched") && V3d(paused.Value, "m.changes") >= 1, paused.HasValue ? V3s(paused.Value, "badge") + " · cambios de nivel " + V3d(paused.Value, "m.changes") : "");
            await Task.Delay(800); await v.CaptureAsync(Path.Combine(ev, "14-en-pausa.png"));
            await Page3d(v, "(window.viewerApi.meteoTestFrame(0), 'null')"); var sw3 = Stopwatch.StartNew(); var resumed = await Until17(v, x => !V3b(x, "m.paused") && V3b(x, "m.visible"), 100);
            Ck("meteo_seReanudaSola", resumed.HasValue && V3b(resumed.Value, "m.visible"), "a los " + sw3.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s");
            var errs = await State17(v);
            Ck("meteo_sinErroresDePagina", errs.HasValue && errs.Value.GetProperty("e").GetArrayLength() == 0 && V3s(errs.Value, "fail") == "", errs.HasValue ? errs.Value.GetProperty("e").ToString() + V3s(errs.Value, "fail") : "");

            // ------------------------------------------------ segundo recorrido real: otra fecha, otro movil y otra situacion
            CloseSummary3D(); Application.DoEvents(); SetSpace(Space.Map); SelectForTest("QX4HA-5"); bool rt = ReloadTrackNow(); int count = _trkAll.Count; OpenSegmentIn3DForTest(); v = SummaryViewer;
            if (rt && count > 50 && await Wait3d(v, count))
            {
                await Task.Delay(4000);
                await View17(v, ev, "15-segundo-recorrido-cielo", Utc17(24, 12, 12, 0), "side", 3, 900, true, log);
                var b = await Until17(v, x => V3b(x, "m.visible"), 90); await Task.Delay(1500); await v.CaptureAsync(Path.Combine(ev, "15-segundo-recorrido-cielo.png"));
                Ck("meteo_segundoRecorrido", b.HasValue && V3b(b.Value, "m.visible"), "observaciones=" + count + " · " + (b.HasValue ? V3s(b.Value, "badge") : ""));
                await View17(v, ev, "16-segundo-recorrido-desde-arriba", Utc17(24, 12, 12, 0), "side", 55, 60000, true, log);
            }
            else Ck("meteo_segundoRecorrido", false, "QX4HA-5 no disponible: observaciones=" + count);

            }
            // ------------------------------------------------ seguimiento en vivo: estacion con posiciones recientes (copia de hoy) y datos satelitales actuales
            string live = Environment.GetEnvironmentVariable("APRSSTATION_METEO_VIVO") ?? "";
            if (provider && live.Length > 0)
            {
                CloseSummary3D(); Application.DoEvents(); SetSpace(Space.Map); SelectForTest(live); bool ok = ReloadTrackNow(); int cl = _trkAll.Count; OpenSegmentIn3DForTest(); v = SummaryViewer;
                if (ok && cl > 0 && await Wait3d(v, cl))
                {
                    await Task.Delay(4000); int before = Meteo.Downloads;
                    await Page3d(v, "(window.viewerApi.setMode('inmediato'), window.viewerApi.setMeteo(true), window.viewerApi.panels(false), 'null')"); await Task.Delay(1000);
                    await Page3d(v, "(() => { const A = window.viewerApi; " + Aim17("side", 20, 12000) + " A.render(); return 'null'; })()");
                    await Until17(v, x => V3b(x, "m.visible") && V3b(x, "tiles"), 150); await Task.Delay(15000); var lv = await State17(v);
                    double ageMin = lv.HasValue ? (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - V3d(lv.Value, "t")) / 60000.0 : -1;
                    Ck("meteo_enVivoConDatosActuales", lv.HasValue && V3b(lv.Value, "m.visible") && V3s(lv.Value, "m.date") == DateTime.UtcNow.AddMinutes(-ageMin).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) && Meteo.Downloads > before,
                        live + " · posición de hace " + ageMin.ToString("0", CultureInfo.InvariantCulture) + " min · descargas " + (Meteo.Downloads - before) + " · " + (lv.HasValue ? V3s(lv.Value, "badge") + " · " + V3s(lv.Value, "m.reason") : ""));
                    log.Add("vivo " + (lv.HasValue ? lv.Value.ToString() : "")); await v.CaptureAsync(Path.Combine(ev, "17-en-vivo.png"));
                }
                else Ck("meteo_enVivoConDatosActuales", false, live + ": sin recorrido (" + cl + ")");
            }
            else Ck("meteo_enVivoConDatosActuales", false, "sin estacion con posiciones recientes");
            await Page3d(v, "(window.viewerApi.setMeteo(false), window.viewerApi.setMeteoQuality('auto'), window.viewerApi.setMode('reproduccion'), 'null')");
            using (var d = new SavedTrackStore(SavedTrackStore.PathFor(db))) { var now = d.Points(mt.Id); Ck("meteo_mantecaSinModificar", now.Count == 1705 && now.Zip(pts, (x, y) => x == y).All(z => z), now.Count + " observaciones"); }
            var size = Meteo.CacheSize(); log.Add("cache " + size.Maps + " mapas " + size.Bytes + " bytes · descargas " + Meteo.Downloads + " · " + Meteo.DownloadedBytes + " bytes · cancelados " + MeteoCancelled);
            File.WriteAllLines(Path.Combine(ev, "estados.txt"), log);
            string hosts, blocked; lock (v.AllowedHosts) hosts = string.Join(", ", v.AllowedHosts); lock (v.BlockedHosts) blocked = string.Join(", ", v.BlockedHosts);
            File.WriteAllText(Path.Combine(ev, "red.txt"), "visor permitidos: " + hosts + Environment.NewLine + "visor bloqueados: " + blocked + " (" + v.BlockedRequests + ")" + Environment.NewLine);
            CloseSummary3D(); Application.DoEvents();
        }
    }
}
