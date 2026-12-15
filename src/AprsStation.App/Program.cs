using System;
using System.Threading;
using System.Windows.Forms;

namespace AprsStation.App
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var a = AppArgs.Parse(args);
            AprsStation.Core.Safety.Isolation.EnterIfTestContext(a.SelfTestDir != null || a.SelfTestUpdateUi != null, Environment.GetEnvironmentVariable("APRSSTATION_INSTANCE"), a.Options.Home ?? Environment.GetEnvironmentVariable(AprsStation.Core.Storage.AppPaths.HomeEnvVar));      // ANTES de crear nada: una instancia de prueba jamas toca red real, radio ni datos de produccion
            bool trace = a.SelfTestDir == null && a.SetAutostart == null && a.PskSwitch == null;           // las autopruebas, --set-autostart y --psk-reporter no dejan el rastro de arranque
            if (trace)
            {
                StartupTrace.Home = a.Options.Home; StartupTrace.Write("inicio", StartupTrace.Context(args));
                AppDomain.CurrentDomain.UnhandledException += (s, e) => StartupTrace.Write("EXCEPCION-NO-CONTROLADA", Convert.ToString(e.ExceptionObject));
                Application.ThreadException += (s, e) => StartupTrace.Write("EXCEPCION-UI", e.Exception.ToString());
            }
            if (a.SetAutostart != null) return WindowsAutostart.Set(a.SetAutostart == "on") ? 0 : 1;           // --set-autostart on|off: aplica el arranque con Windows y sale
            if (a.PskSwitch != null) return PskCommand(a);                                            // --psk-reporter on|off --profile <id>: guarda la opcion, avisa a la instancia en marcha y sale
            ApplicationConfiguration.Initialize();
            if (a.SelfTestUpdateUi != null) return UpdateUiSelfTest.Run(a.SelfTestUpdateUi);          // prueba de la ventana de actualizaciones a 100/125/150 % (no abre la aplicacion)
            string inst = Environment.GetEnvironmentVariable("APRSSTATION_INSTANCE") ?? "";                    // solo para pruebas: permite una instancia de prueba junto a la real
            bool restart = false; int exit = 0;
            using (var showEvt = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\AprsStation10Show" + inst))
            using (var single = new Mutex(true, "Local\\AprsStation10App" + inst, out bool first))
            {
                if (!first) { if (a.SelfTestDir == null) showEvt.Set(); if (trace) StartupTrace.Write("fin", "ya habia otra instancia: se le pidio que se muestre; esta sale"); return 1; }                       // ya hay una instancia (quiza en la bandeja): se le pide que se muestre
                float scale; using (var f = new Form()) scale = f.DeviceDpi / 96f;
                if (a.SelfTestDir != null && a.UiScale > 0) { scale = a.UiScale; T.Init(scale, scale); }      // solo las pruebas: emula 100/125/150 % de escala con fuentes proporcionales
                else T.Init(scale);
                // Restauracion pedida desde Configuracion: se aplica antes de que nada abra las bases.
                if (a.SelfTestDir == null)
                    try
                    {
                        var home = (string.IsNullOrWhiteSpace(a.Options.Home) ? AprsStation.Core.Storage.AppPaths.Default() : new AprsStation.Core.Storage.AppPaths(a.Options.Home)).Root;
                        var restored = AprsStation.Core.Storage.PersonalBackup.ApplyPending(home, AprsStation.Core.AppVersion.Full);
                        if (restored != null) StartupTrace.Write("restauracion", restored.Message);
                    }
                    catch (Exception ex) { StartupTrace.Write("restauracion-error", ex.Message); }
                var form = new MainForm(a);
                using var pskEvt = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\AprsStation10Psk" + inst);
                var pskReg = ThreadPool.RegisterWaitForSingleObject(pskEvt, (o, t) => { try { if (!form.IsDisposed && form.IsHandleCreated) form.BeginInvoke(new Action(form.ReloadPskOption)); } catch (Exception) { } }, null, -1, false);
                var reg = ThreadPool.RegisterWaitForSingleObject(showEvt, (o, t) => { try { if (!form.IsDisposed && form.IsHandleCreated) form.BeginInvoke(new Action(form.ShowFromTray)); } catch (Exception) { } }, null, -1, false);
                if (trace) StartupTrace.Write("ventana-creada", "minimizada=" + a.Minimized + " autostart=" + a.AutoStart);
                Application.Run(form);
                reg.Unregister(null); pskReg.Unregister(null);
                if (trace) StartupTrace.Write("fin", "salida normal");
                restart = form.RestartRequested; exit = form.SelfTestExit;
            }
            if (restart)
            {
                // la instancia unica ya se libero: la nueva aplica la restauracion y vuelve a iniciar el motor
                var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false };
                foreach (var x in args) if (x != "--minimized" && x != "--autostart") psi.ArgumentList.Add(x);
                psi.ArgumentList.Add("--autostart");
                try { System.Diagnostics.Process.Start(psi); } catch (Exception ex) { StartupTrace.Write("reinicio-error", ex.Message); }
            }
            return exit;
        }

        private static int PskCommand(AppArgs a)
        {
            var home = a.Options.Home;
            StartupTrace.Home = home;
            if (a.PskSwitch != "on" && a.PskSwitch != "off" || string.IsNullOrEmpty(a.Options.ProfileId)) return 2;
            var paths = string.IsNullOrWhiteSpace(home) ? AprsStation.Core.Storage.AppPaths.Default() : new AprsStation.Core.Storage.AppPaths(home);
            var r = new AprsStation.Core.Storage.ProfileStore(paths).SetPskReporter(a.Options.ProfileId, a.PskSwitch == "on");
            StartupTrace.Write("psk-reporter", a.PskSwitch + " perfil=" + a.Options.ProfileId + (r.Saved ? " guardado" : " NO guardado: " + string.Join(" ", System.Linq.Enumerable.Select(r.Issues, i => i.Message))));
            if (!r.Saved) return 1;
            EventWaitHandle running;
            if (EventWaitHandle.TryOpenExisting("Local\\AprsStation10Psk" + (Environment.GetEnvironmentVariable("APRSSTATION_INSTANCE") ?? ""), out running)) using (running) running.Set();
            return 0;
        }
    }
}
