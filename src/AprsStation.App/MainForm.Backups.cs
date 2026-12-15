// Respaldos y mantenimiento automaticos (en segundo plano, sin tocar el motor) y reinicio para aplicar una restauracion.
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core;
using AprsStation.Core.Storage;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        /// <summary>La restauracion pide cerrar y volver a abrir: Program lo hace despues de liberar la instancia unica.</summary>
        internal bool RestartRequested { get; private set; }
        private DateTime _careNext = DateTime.MaxValue, _careMaintenance = DateTime.MinValue; private bool _careBusy, _careStarted;

        private Form NewPersonalBackups() { return new PersonalBackupsForm(Paths().Root, () => BeginInvoke(new Action(() => { RestartRequested = true; ExitFromTray(); }))); }

        /// <summary>Se llama desde el sondeo periodico: informa el resultado de una restauracion y, pasados tres minutos y luego cada hora, crea el respaldo que toque y limpia lo prescindible.</summary>
        private void CareTick()
        {
            if (_args.SelfTestDir != null || IsDisposed) return;
            if (!_careStarted)
            {
                _careStarted = true; _careNext = DateTime.UtcNow.AddMinutes(3);
                try { var r = PersonalBackup.TakeResult(Paths().Root); if (r != null) AddAlert(r.Ok ? "info" : "error", "Restauración: " + r.Message); } catch (Exception ex) { AddAlert("warn", "Restauración: " + ex.Message); }
            }
            if (_careBusy || DateTime.UtcNow < _careNext) return;
            _careNext = DateTime.UtcNow.AddHours(1); _careBusy = true;
            bool maintain = (DateTime.UtcNow - _careMaintenance).TotalHours >= 24; if (maintain) _careMaintenance = DateTime.UtcNow;
            string root = Paths().Root;
            Task.Run(() =>
            {
                string note = null; bool bad = false;
                try
                {
                    var s = PersonalBackupSettings.Load(root);
                    if (PersonalBackup.Due(root, s, DateTime.UtcNow))
                    {
                        var e = PersonalBackup.Create(root, PersonalBackup.Automatic, AppVersion.Full); var v = PersonalBackup.Verify(e.Path);
                        if (!v.Ok) { bad = true; note = "El respaldo automático no supera la verificación: " + v.Detail; }
                        else PersonalBackup.Apply(root, PersonalBackup.Plan(PersonalBackup.List(root), s, DateTime.UtcNow));
                    }
                    var m = MaintenancePolicy.Load(root);
                    if (maintain && m.Auto)
                    {
                        var temp = AprsStation.Core.Safety.Isolation.Active ? Path.Combine(root, "temp") : Path.GetTempPath();
                        Maintenance.Execute(Maintenance.Plan(root, temp, m, DateTime.UtcNow, false), root, temp);
                    }
                }
                catch (Exception ex) { bad = true; note = "Respaldo o mantenimiento automático: " + ex.Message; }
                try { BeginInvoke(new Action(() => { _careBusy = false; if (note != null) AddAlert(bad ? "warn" : "info", note); })); } catch (Exception) { }
            });
        }
    }
}
