// PSK Reporter en la ventana principal: una descripcion del estado. «Enviadas por UDP» es lo unico que se sabe: UDP no confirma recepcion, aceptacion ni publicacion.
using System;
using System.Globalization;
using AprsStation.Core.Model;
using AprsStation.Core.Reporting;
using AprsStation.Core.Storage;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        internal string PskText(Profile p)
        {
            if (p == null) return "";
            if (p.PskReporter == null || !p.PskReporter.Enabled) return "Desactivado";
            var s = _rt.Snapshot();
            if (!s.Running || s.ProfileId != p.Id)
            {
                string why; var r = PskReceiver.From(p, "", out why);
                var mode = p.PskReporter.Service ? "Activado" : "Prueba local (no publica; para informar, active la opción)";
                return r == null ? mode + ", pero no informará: " + why : mode + " · operará al iniciar el motor · receptor " + Receiver(r);
            }
            var st = _rt.PskStatus;
            if (st == null) return "No disponible en el motor en marcha";
            return PskRunningText(st);
        }

        /// <summary>Texto del estado con el motor en marcha.</summary>
        private static string PskRunningText(PskStatus st)
        {
            if (!st.Active) return "No informa: " + st.Reason;
            var c = st.Counters;
            return (st.Service != null ? "ACTIVO · informa a " + st.Service : "PRUEBA LOCAL activa → " + st.LocalTarget) + " · receptor " + Receiver(st.Receiver)
                + "\nEn espera: " + st.Pending + " · enviadas por UDP: " + c.Records + " estaciones · datagramas: " + c.Datagrams + " · repetidas: " + c.Repeated + " · no informables: " + c.Discarded + " · errores de envío: " + c.SendErrors
                + "\n" + (st.LastSent.HasValue ? "Último envío por UDP: " + Clock(st.LastSent.Value) + " · " : "Aún sin envíos · ") + (st.NextDatagram.HasValue ? "próximo datagrama no antes de " + Clock(st.NextDatagram.Value) : "")
                + (st.Problem.Length > 0 ? "\nProblema: " + st.Problem : "")
                + "\nAceptado o publicado: no consta (UDP no confirma la entrega)." + (st.Service != null ? " Compruébelo en pskreporter.info." : "");
        }

        /// <summary>El interruptor de Configuracion con el motor en marcha: guarda solo esta opcion y la aplica sin reiniciar el motor ni tocar la transmision.</summary>
        private (bool Saved, string Message) SwitchPskReporter(string id, bool on)
        {
            var store = new ProfileStore(Paths()); var r = store.SetPskReporter(id, on);
            if (!r.Saved) return (false, "No se guardó: " + string.Join(" ", System.Linq.Enumerable.Select(r.Issues, i => i.Message)));
            var load = store.Load(id);
            var applied = load.IsUsable ? _rt.ApplyPskReporter(load.Profile) : (Ok: false, Message: "no se pudo releer el perfil");
            var text = !applied.Ok ? "Guardado. " + applied.Message : on ? "Guardado y aplicado: envío activado." : "Guardado y aplicado: envío desactivado; lo que esperaba se descartó.";
            AddAlert(applied.Ok ? "info" : "warn", "PSK Reporter: " + text);
            return (true, text);
        }

        /// <summary>La opcion cambio en el complemento del perfil (orden --psk-reporter): se aplica al motor en marcha sin reiniciarlo ni tocar la transmision.</summary>
        internal void ReloadPskOption()
        {
            if (!_rt.Running) return;
            var id = _rt.Snapshot().ProfileId; var load = new ProfileStore(Paths()).Load(id);
            if (!load.IsUsable) return;
            var r = _rt.ApplyPskReporter(load.Profile);
            if (ConfigEditor != null && !ConfigEditor.IsDisposed) ConfigEditor.PskChangedOutside(id, load.Profile.PskReporter);
            AddAlert(r.Ok ? "info" : "warn", "PSK Reporter: " + (!r.Ok ? r.Message : load.Profile.PskReporter != null && load.Profile.PskReporter.Enabled ? "opción activada" : "opción desactivada"));
        }

        private static string Receiver(PskReceiver r) { return r.Callsign + " · " + r.Locator + " · " + (r.FrequencyHz / 1e6).ToString("0.000", CultureInfo.CurrentCulture) + " MHz (configurada)"; }
        private static string Clock(DateTimeOffset t) { return t.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture); }
    }
}
