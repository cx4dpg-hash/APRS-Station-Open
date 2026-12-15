using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Update;

namespace AprsStation.App
{
    /// <summary>Canal de actualizaciones de la aplicacion: consulta <c>latest.json</c> (Firebase Hosting), verifica la FIRMA y descarga el instalador MIENTRAS el iGate sigue funcionando. Instalar es un paso aparte que exige la
    /// confirmacion del operador y lo hace el actualizador local (<c>actualizar.ps1</c>: validar, respaldar, detener, instalar, arrancar, comprobar y RESTAURAR la version anterior si algo falla).
    /// Pruebas aisladas: <c>--update-url</c> (http://localhost permitido), <c>--update-package portable</c> y <c>--update-install-script</c>; <c>--no-update-check</c> desactiva la consulta automatica.</summary>
    internal sealed class UpdateController
    {
        private readonly AppArgs _args; private readonly string _root; private readonly UpdateClient _client; private CancellationTokenSource _cts;
        public readonly string ManifestUrl, Kind, InstallScript;
        public UpdateCheck Last { get; private set; }
        public UpdateDownload Downloaded { get; private set; }
        public DateTime LastAt { get; private set; } = DateTime.MinValue;
        public bool Busy { get; private set; }

        public UpdateController(AppArgs args, string dataRoot)
        {
            _args = args; _root = dataRoot; ManifestUrl = string.IsNullOrEmpty(args.UpdateUrl) ? UpdateClient.DefaultManifestUrl : args.UpdateUrl;
            Kind = string.Equals(args.UpdatePackage, "portable", StringComparison.OrdinalIgnoreCase) ? "portable" : "setup"; InstallScript = args.UpdateInstallScript ?? "";
            _client = new UpdateClient(ManifestUrl, AprsStation.Core.AppVersion.Full, null, !string.IsNullOrEmpty(args.UpdateUrl));
        }

        /// <summary>true si ya hay una descarga que sigue coincidiendo con el manifiesto firmado.</summary>
        public bool HasVerifiedDownload { get { var a = Last?.Manifest?.Find(Kind); return Downloaded != null && Downloaded.Ok && a != null && UpdateClient.VerifyFile(Downloaded.Path, a); } }

        public string UpdatesDir { get { return Path.Combine(_root, "updates"); } }

        public async Task<UpdateCheck> CheckAsync()
        {
            Busy = true;
            try { Last = await _client.CheckAsync().ConfigureAwait(false); LastAt = DateTime.UtcNow; if (!Last.IsAvailable) Downloaded = null; Record(Last); return Last; }
            finally { Busy = false; }
        }

        /// <summary>Deja constancia de la ultima consulta (hora, resultado, versiones) en <c>updates\ultima-consulta.json</c>: ayuda a soporte y a verificar la deteccion automatica. Nada secreto.</summary>
        private void Record(UpdateCheck r)
        {
            try
            {
                Directory.CreateDirectory(UpdatesDir);
                var o = new { atUtc = DateTime.UtcNow.ToString("o"), url = ManifestUrl, outcome = r.Outcome.ToString(), installed = r.Current, published = r.Manifest?.Version ?? "", detail = r.Detail };
                File.WriteAllText(Path.Combine(UpdatesDir, "ultima-consulta.json"), System.Text.Json.JsonSerializer.Serialize(o, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public async Task<UpdateDownload> DownloadAsync(IProgress<double> progress, UpdateCheck chosen = null)
        {
            var target = chosen ?? Last;
            if (target == null || !target.IsAvailable) return new UpdateDownload(false, "", "no hay una versión verificada para descargar");
            _cts = new CancellationTokenSource(); Busy = true;
            try { var d = await _client.DownloadAsync(target, Kind, Path.Combine(UpdatesDir, "descargas"), progress, _cts.Token).ConfigureAwait(false); if (chosen == null) Downloaded = d; return d; }
            finally { Busy = false; }
        }

        public Task<Catalog> CatalogAsync() { return _client.CatalogAsync(); }
        public UpdateCheck Select(CatalogEntry e) { return _client.Select(e); }
        public string DataRoot { get { return _root; } }

        public void CancelDownload() { try { _cts?.Cancel(); } catch (ObjectDisposedException) { } }

        private static readonly string[] Scripts = { "actualizar.ps1", "stop_app.ps1", "run_setup2.ps1" };

        /// <summary>Proceso del actualizador lanzado por <see cref="StartInstall"/> (0 = ninguno).</summary>
        public int UpdaterPid { get; private set; }

        /// <summary>Abre la ventana unica de progreso (proceso aparte, solo informativo). Si no se puede abrir devuelve null y la actualizacion sigue igual.</summary>
        public UpdateWindow OpenWindow(UpdateCheck target, bool download) { return UpdateWindow.Open(_root, AprsStation.Core.AppVersion.Full, target.Manifest.Version, download); }

        /// <summary>Lanza el actualizador local (proceso aparte que sobrevive al cierre de la aplicacion). Antes vuelve a comprobar el archivo contra el manifiesto firmado. Devuelve null si salio bien, o el motivo.</summary>
        public string StartInstall(UpdateCheck chosen = null, UpdateDownload file = null, bool rollback = false)
        {
            var target = chosen ?? Last; var got = file ?? Downloaded;
            if (target == null || !target.IsAvailable || got == null || !got.Ok) return "no hay una descarga verificada";
            var art = target.Manifest.Find(Kind); if (art == null || !UpdateClient.VerifyFile(got.Path, art)) return "el archivo descargado ya no coincide con el manifiesto firmado";
            string src = Path.Combine(AppContext.BaseDirectory, "updater"); if (!Scripts.All(f => File.Exists(Path.Combine(src, f)))) return "falta el actualizador local junto a la aplicación (carpeta updater)";
            string run = Path.Combine(UpdatesDir, "run");
            try { if (Directory.Exists(run)) Directory.Delete(run, true); Directory.CreateDirectory(run); foreach (var f in Scripts) File.Copy(Path.Combine(src, f), Path.Combine(run, f), true); }
            catch (IOException e) { return "no se pudo preparar el actualizador: " + e.Message; }
            catch (UnauthorizedAccessException e) { return "no se pudo preparar el actualizador: " + e.Message; }
            string commit = AprsStation.Core.AppVersion.Split(target.Manifest.Version).Build; if (commit.Length == 0) commit = target.Manifest.Version.Replace('+', '_'); if (commit.Length > 12) commit = commit.Substring(0, 12);
            var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = run };
            foreach (var x in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(run, "actualizar.ps1"), "-Setup", got.Path, "-Commit", commit, "-ExpectedVersion", target.Manifest.Version, "-ExpectedSha256", art.FinalSha256.ToUpperInvariant() }) psi.ArgumentList.Add(x);
            string def = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "APRS Station 1.0"), here = AppContext.BaseDirectory.TrimEnd('\\');
            if (!string.Equals(here, def, StringComparison.OrdinalIgnoreCase)) { psi.ArgumentList.Add("-InstallDir"); psi.ArgumentList.Add(here); }
            if (!string.Equals(_root.TrimEnd('\\'), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AprsStation1"), StringComparison.OrdinalIgnoreCase)) { psi.ArgumentList.Add("-DataDir"); psi.ArgumentList.Add(_root.TrimEnd('\\')); }
            string inst = Environment.GetEnvironmentVariable("APRSSTATION_INSTANCE"); if (!string.IsNullOrEmpty(inst)) { psi.ArgumentList.Add("-Instance"); psi.ArgumentList.Add(inst); }
            var relaunch = (_args.Raw ?? new string[0]).Where(a => a != "--minimized" && a != "--autostart" && a != "--open-update").ToList(); relaunch.Insert(0, "--autostart");      // el iGate vuelve a arrancar solo; la ventana visible se conserva
            psi.ArgumentList.Add("-AppArgs"); psi.ArgumentList.Add(string.Join(",", relaunch));
            if (rollback) psi.ArgumentList.Add("-AllowDowngrade");
            if (InstallScript.Length > 0) { psi.ArgumentList.Add("-InstallScript"); psi.ArgumentList.Add(InstallScript); psi.ArgumentList.Add("-NoRegistry"); }
            try { using (var p = Process.Start(psi)) UpdaterPid = p == null ? 0 : p.Id; return null; } catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is InvalidOperationException) { return "no se pudo lanzar el actualizador: " + e.Message; }
        }
    }

    /// <summary>Configuracion › Actualizaciones: version instalada, version disponible con sus novedades y los pasos Actualizar (descargar y verificar con el iGate en marcha) e instalar (solo si el operador confirma).</summary>
    internal sealed class UpdateForm : SettingsPanelForm
    {
        private readonly UpdateController _u;
        private readonly Label _installed = SettingsUi.Value(), _available = SettingsUi.Value(), _state = SettingsUi.Value(), _notesTitle = SettingsUi.Hint("", false), _notes = SettingsUi.Value();
        private readonly UsageBar _bar = new UsageBar { Size = new Size(SettingsUi.Width - SettingsUi.LabelW, T.S(8)), Visible = false };
        internal readonly FlatBtn BGo = SettingsUi.Button("Actualizar", 120), BAgain = SettingsUi.Button("Comprobar de nuevo", 160);
        private bool _installing;
        public string StateText { get { return _state.Text; } }
        public string NotesText { get { return _notes.Text; } }
        public string AvailableText { get { return _available.Text; } }

        public UpdateForm(UpdateController u) : base("Actualizaciones")
        {
            _u = u; BGo.Fill = T.Primary;
            Add(SettingsUi.Header("Versión"));
            _installed.Text = AprsStation.Core.AppVersion.Label(AprsStation.Core.AppVersion.Full);
            Add(new SettingRow("Instalada", _installed)); Add(new SettingRow("Disponible en el canal", _available)); Add(new SettingRow("Estado", _state)); Add(new SettingRow("", _bar));
            Add(SettingsUi.Actions(BGo, BAgain));
            Add(SettingsUi.Hint("La aplicación consulta el canal firmado al abrir y cada 12 horas. Nada se instala sin su confirmación."));
            var details = SettingsUi.Hint(HelpSupport.InstalledVersionText() + "\nCompilación: " + AprsStation.Core.AppVersion.Full + "\nCanal: " + _u.ManifestUrl, false);
            foreach (var c in SettingsUi.Disclosure("Detalles de la instalación", details)) Add(c);
            // versiones anteriores del canal
            Add(SettingsUi.Header("Versiones del canal"));
            _catalogState.MaximumSize = new Size(SettingsUi.Width, 0); Add(_catalogState);
            Versions.Columns.Add("Versión", T.S(170)); Versions.Columns.Add("Publicada", T.S(100)); Versions.Columns.Add("Disponibilidad", T.S(420)); Ui.DarkScroll(Versions); Add(Versions);
            _versionNotes.MaximumSize = new Size(SettingsUi.Width, 0); Add(_versionNotes);
            var va = SettingsUi.Actions(BVersion); va.Margin = new Padding(0, T.S(6), 0, T.S(10)); Add(va);
            Versions.SelectedIndexChanged += (s, e) => VersionSelected(); BVersion.Click += async (s, e) => await InstallSelected();
            VersionSelected();
            Add(SettingsUi.Header("Novedades"));
            _notes.MaximumSize = new Size(SettingsUi.Width, 0); _notes.Margin = new Padding(0, T.S(2), 0, T.S(10)); Add(_notesTitle); Add(_notes);
            ShowNotes(null);
            BGo.Click += async (s, e) => await DoUpdate(); BAgain.Click += async (s, e) => { await DoCheck(); if (!IsDisposed) await LoadCatalog(); };
            Shown += async (s, e) => { if (_u.Last != null && _u.Last.IsAvailable) Render(_u.Last); else await DoCheck(); if (!IsDisposed) await LoadCatalog(); };
            DarkDialog.Apply(this);
        }

        internal readonly ListView Versions = new ListView { View = View.Details, FullRowSelect = true, MultiSelect = false, BackColor = T.Head, ForeColor = T.Text, BorderStyle = BorderStyle.None, HideSelection = false, Size = new Size(SettingsUi.Width, T.S(120)), Visible = false };
        internal readonly FlatBtn BVersion = SettingsUi.Button("Volver a esta versión…", 190);
        private readonly Label _catalogState = SettingsUi.Hint("Consultando las versiones del canal…", false), _versionNotes = SettingsUi.Value();
        public string CatalogText { get { return _catalogState.Text; } }

        internal async Task LoadCatalog()
        {
            Catalog c;
            try { c = await _u.CatalogAsync(); } catch (Exception ex) { if (!IsDisposed) _catalogState.Text = "No se pudo consultar: " + ex.Message; return; }
            if (!IsDisposed) ShowCatalog(c);
        }

        internal void ShowCatalog(Catalog c)
        {
            Versions.Items.Clear();
            foreach (var e in c.Entries)
            {
                string date = DateTime.TryParse(e.Manifest.PubDate, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d.ToLocalTime().ToString("dd/MM/yyyy") : "";
                var it = new ListViewItem(new[] { AprsStation.Core.AppVersion.Label(e.Manifest.Version), date, e.Relation == VersionRelation.Installed ? "Instalada" : e.Relation == VersionRelation.Update ? "Disponible para actualizar" : e.Relation == VersionRelation.Rollback ? "Se puede volver (conserva sus datos)" : "No compatible: anterior a " + VersionCatalog.OldestReversible }) { Tag = e };
                if (e.Relation == VersionRelation.Incompatible) it.ForeColor = T.Muted; Versions.Items.Add(it);
            }
            Versions.Visible = c.Entries.Count > 0; BVersion.Visible = c.Entries.Count > 0; _catalogState.Text = c.Detail; VersionSelected();
        }

        private CatalogEntry Chosen() { return Versions.SelectedItems.Count == 1 ? (CatalogEntry)Versions.SelectedItems[0].Tag : null; }

        private void VersionSelected()
        {
            var e = Chosen(); BVersion.Visible = Versions.Items.Count > 0; BVersion.Enabled = e != null && e.CanInstall && !_installing;
            BVersion.Text = e != null && e.Relation == VersionRelation.Update ? "Actualizar a esta versión…" : "Volver a esta versión…"; BVersion.Invalidate();
            _versionNotes.Text = e == null ? "" : (e.CanInstall || e.Relation == VersionRelation.Installed ? "" : "No se puede instalar: " + e.Reason + ".\n") + e.Manifest.Notes;
        }

        private async Task InstallSelected()
        {
            var e = Chosen(); if (e == null || !e.CanInstall) return; bool back = e.Relation == VersionRelation.Rollback; var check = _u.Select(e); var name = AprsStation.Core.AppVersion.Label(e.Manifest.Version);
            if (!Ask.Yes(this, back ? "Volver a una versión anterior" : "Actualizar", "Se descargará e instalará la versión " + name + " (instalada: " + AprsStation.Core.AppVersion.Label(AprsStation.Core.AppVersion.Full) + ").\n\n" +
                "• Antes se crea un respaldo de sus datos; perfiles, historial y ajustes se conservan.\n• La estación se detiene menos de un minuto y vuelve a iniciarse sola.\n• Si la versión elegida no queda sana, se restaura la actual.\n" +
                (back ? "• Las funciones posteriores a esa versión dejan de estar disponibles mientras siga instalada.\n" : "") + "\n¿Continuar?")) { _state.ForeColor = T.Text; _state.Text = "Instalación cancelada. No se cambió nada."; return; }
            await Install(check, back, true);
        }

        /// <summary>Descarga (si hace falta), respalda cuando corresponde y entrega al actualizador local, informando todo en la ventana de progreso. El operador ya confirmo.</summary>
        private async Task Install(UpdateCheck check, bool back, bool chosen)
        {
            var name = AprsStation.Core.AppVersion.Label(check.Manifest.Version); bool have = !chosen && _u.HasVerifiedDownload;
            _installing = true; Buttons(false, false); VersionSelected();
            var win = _u.OpenWindow(check, !have);
            bool cancelled = false; var watch = new System.Windows.Forms.Timer { Interval = 300 };
            watch.Tick += (s, a) => { if (win != null && win.CancelRequested && !cancelled) { cancelled = true; _u.CancelDownload(); } }; watch.Start();
            Action<string, string, string> stop = (stage, failed, why) =>
            {
                _installing = false; _bar.Visible = false; win?.Set(stage, null, why, failed);
                _state.ForeColor = stage == "cancelado" ? T.Text : T.Bad; _state.Text = (stage == "cancelado" ? "Actualización cancelada." : why) + " No se detuvo ni se cambió nada.";
                Buttons(_u.Last != null && _u.Last.IsAvailable, true); VersionSelected();
            };
            try
            {
                UpdateDownload d = have ? _u.Downloaded : null;
                if (d == null)
                {
                    _bar.Set(0, T.Ok); _bar.Visible = true; _state.ForeColor = T.Muted; _state.Text = "Descargando " + name + " (el iGate sigue funcionando)…";
                    var pr = new Progress<double>(p => { if (IsDisposed || !_installing) return; _bar.Set(p, T.Ok); if (p < 1) win?.Set("descarga", p); else win?.Set("verificacion"); });
                    d = await _u.DownloadAsync(pr, chosen ? check : null); if (IsDisposed) return;
                    if (cancelled || (win != null && win.CancelRequested)) { stop("cancelado", "", ""); return; }
                    if (!d.Ok) { stop("error", "descarga", "La descarga no se aceptó: " + d.Detail + "."); return; }
                }
                win?.Set("verificacion");
                _bar.Visible = true; _bar.Set(1, T.Ok); _state.ForeColor = T.Ok; _state.Text = "Descarga verificada (" + d.Detail + ").";
                if (chosen)
                {
                    win?.Set("respaldo"); _state.Text = "Creando un respaldo de sus datos…"; var root = _u.DataRoot;
                    string problem = await Task.Run(() => { try { var b = AprsStation.Core.Storage.PersonalBackup.Create(root, AprsStation.Core.Storage.PersonalBackup.BeforeVersion, AprsStation.Core.AppVersion.Full); var v = AprsStation.Core.Storage.PersonalBackup.Verify(b.Path); return v.Ok ? null : v.Detail; } catch (Exception ex) { return ex.Message; } });
                    if (IsDisposed) return; if (problem != null) { stop("error", "respaldo", "No se pudo respaldar antes de instalar: " + problem + "."); return; }
                }
                if (win != null && win.CancelRequested) { stop("cancelado", "", ""); return; }
                var err = _u.StartInstall(chosen ? check : null, chosen ? d : null, back); if (err != null) { stop("error", "verificacion", "No se inició la instalación: " + err + "."); return; }
                win?.Set("lanzado", null, "", "", _u.UpdaterPid);
                _bar.Set(1, T.Warn); _state.ForeColor = T.Muted; _state.Text = "Instalando… la aplicación se cerrará y se volverá a abrir sola. El avance se ve en la ventana de actualización.";
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { if (!IsDisposed) stop("error", "verificacion", "No se pudo actualizar: " + ex.Message + "."); }
            finally { watch.Stop(); watch.Dispose(); }
        }

        /// <summary>true mientras se instala: la pantalla anfitriona no cierra el panel.</summary>
        public bool Installing { get { return _installing; } }

        private void Buttons(bool go, bool again) { BGo.Enabled = go; BAgain.Enabled = again; BGo.Invalidate(); BAgain.Invalidate(); }

        private void ShowNotes(UpdateCheck r)
        {
            bool next = r != null && r.IsAvailable;
            _notesTitle.Text = next ? "De la versión disponible:" : "De la versión instalada:";
            _notes.Text = next ? r.Manifest.Notes : AprsStation.Core.Release.Novedades.Text(AprsStation.Core.AppVersion.Full);
        }

        private async Task DoCheck()
        {
            Buttons(false, false); _available.Text = "Consultando…"; _state.ForeColor = T.Muted; _state.Text = "Consultando el canal de actualizaciones…"; _bar.Visible = false;
            UpdateCheck r;
            try { r = await _u.CheckAsync(); }
            catch (Exception ex) { if (IsDisposed) return; Buttons(false, true); _available.Text = "No se pudo saber"; _state.ForeColor = T.Bad; _state.Text = "No se pudo comprobar: " + ex.Message; return; }
            if (IsDisposed) return; Render(r);
        }

        private void Render(UpdateCheck r)
        {
            _available.Text = r.Manifest != null ? AprsStation.Core.AppVersion.Label(r.Manifest.Version) : "No se pudo saber";
            _state.ForeColor = r.IsAvailable ? T.Ok : r.IsFailure ? T.Bad : T.Text; _state.Text = r.Describe();
            ShowNotes(r); BGo.Text = "Actualizar"; Buttons(r.IsAvailable, true);
        }

        internal async Task DoUpdate(bool confirmed = false)
        {
            var target = _u.Last; if (target == null || !target.IsAvailable || _installing) return;
            if (!confirmed)
            {
                var ask = MessageBox.Show(this, "Se descargará e instalará la versión " + AprsStation.Core.AppVersion.Label(target.Manifest.Version) + ".\r\n\r\nAPRS Station sigue funcionando durante la descarga. Al instalar se cierra unos instantes, se conservan perfiles, historial y ajustes, el iGate se vuelve a abrir solo y, si la versión nueva no arranca bien, se restaura la anterior.\r\n\r\n¿Actualizar ahora?", "Actualizar APRS Station 2.0", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (ask != DialogResult.Yes) { _state.ForeColor = T.Text; _state.Text = "Actualización pospuesta: se puede continuar con «Actualizar» cuando quieras."; return; }
            }
            await Install(target, false, false);
        }
    }

    /// <summary>Enlace con la ventana unica de progreso (<c>progreso.ps1</c>): la aplicacion solo escribe en <c>updates\ventana\previo.json</c> las etapas anteriores al actualizador; despues la ventana sigue el registro de este.</summary>
    internal sealed class UpdateWindow
    {
        private readonly string _file, _from, _to, _data; private readonly bool _download; private string _last = "";
        private UpdateWindow(string file, string data, string from, string to, bool download) { _file = file; _data = data; _from = from; _to = to; _download = download; }

        public static UpdateWindow Open(string dataRoot, string from, string to, bool download)
        {
            try
            {
                string src = Path.Combine(AppContext.BaseDirectory, "updater"); if (!File.Exists(Path.Combine(src, "progreso.ps1"))) return null;
                string dir = Path.Combine(dataRoot, "updates", "ventana"); Directory.CreateDirectory(dir);
                foreach (var f in new[] { "progreso.ps1", "progreso.ico" }) if (File.Exists(Path.Combine(src, f))) File.Copy(Path.Combine(src, f), Path.Combine(dir, f), true);
                var w = new UpdateWindow(Path.Combine(dir, "previo.json"), dataRoot.TrimEnd('\\'), from, to, download);
                File.Delete(w._file + ".cancelar"); w.Set(download ? "descarga" : "verificacion");
                var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir };
                foreach (var x in new[] { "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(dir, "progreso.ps1"), "-Previo", w._file }) psi.ArgumentList.Add(x);
                using (Process.Start(psi)) { }
                return w;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception || e is InvalidOperationException) { return null; }
        }

        public bool CancelRequested { get { return File.Exists(_file + ".cancelar"); } }

        public void Set(string stage, double? percent = null, string detail = "", string failed = "", int updaterPid = 0)
        {
            var o = new { appPid = Environment.ProcessId, from = _from, to = _to, dataDir = _data, download = _download, stage, percent = percent.HasValue ? Math.Floor(percent.Value * 100) / 100 : (double?)null, detail, failed, updaterPid };
            string json = System.Text.Json.JsonSerializer.Serialize(o); if (json == _last) return;
            for (int i = 0; i < 5; i++)
            {
                try { File.WriteAllText(_file + ".tmp", json); File.Move(_file + ".tmp", _file, true); _last = json; return; }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Thread.Sleep(20); }
            }
        }
    }

    /// <summary>Prueba del panel «Actualizaciones» a 100, 125 y 150 % (escala y fuentes como las del DPI real), dentro de un marco del ancho de la Configuracion: los botones completos y visibles, sin solapes, y el estado informado sin red.
    /// Guarda una captura por escala y un resumen en la carpeta indicada. Salida 0 = todo correcto.</summary>
    internal static class UpdateUiSelfTest
    {
        public static int Run(string outDir)
        {
            Directory.CreateDirectory(outDir); var lines = new List<string>(); bool all = true;
            void R(string name, bool ok, string detail = "") { all &= ok; lines.Add((ok ? "OK    " : "FALLA ") + name + (detail.Length > 0 ? "  -> " + detail : "")); }
            var args = new AppArgs { UpdateUrl = "http://localhost:1/latest.json" };
            foreach (float sc in new[] { 1.0f, 1.25f, 1.5f })
            {
                T.Init(sc, sc); string tag = ((int)(sc * 100)) + "%";
                using (var f = new UpdateForm(new UpdateController(args, Path.Combine(outDir, "datos"))))
                {
                    f.StartPosition = FormStartPosition.Manual; f.Location = new Point(40, 40); f.Show(); Pump(500); for (int i = 0; i < 100 && f.StateText.StartsWith("Consultando"); i++) Pump(150);
                    var a = f.RectangleToClient(f.BGo.RectangleToScreen(f.BGo.ClientRectangle)); var b = f.RectangleToClient(f.BAgain.RectangleToScreen(f.BAgain.ClientRectangle));
                    R(tag + ": botones visibles, dentro del panel y sin solaparse", f.ClientRectangle.Contains(a) && f.ClientRectangle.Contains(b) && !a.IntersectsWith(b), a + " " + b);
                    R(tag + ": el texto de cada boton cabe completo", new[] { f.BGo, f.BAgain }.All(x => TextRenderer.MeasureText(x.Text, x.Font).Width + 8 <= x.Width));
                    R(tag + ": sin red informa que no pudo comprobar", f.StateText.Length > 0 && !f.StateText.StartsWith("Consultando"), f.StateText);
                    R(tag + ": muestra las novedades de la version instalada", f.NotesText.Contains("QUÉ INCLUYE") && f.NotesText.Contains("Versión instalada"), f.NotesText.Length.ToString());
                    using (var bmp = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height)); bmp.Save(Path.Combine(outDir, "panel-" + (int)(sc * 100) + ".png"), System.Drawing.Imaging.ImageFormat.Png); }
                }
            }
            File.WriteAllLines(Path.Combine(outDir, "resultado.txt"), lines); foreach (var l in lines) Console.WriteLine(l); return all ? 0 : 1;
        }

        private static void Pump(int ms) { var end = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < end) { Application.DoEvents(); Thread.Sleep(15); } }
    }
}
