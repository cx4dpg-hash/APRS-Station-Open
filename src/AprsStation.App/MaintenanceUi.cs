// Configuracion › Datos y respaldos: «Respaldos» (personales) y «Almacenamiento» (uso y limpieza). Toda eliminacion se informa antes y se confirma; la opcion predeterminada es no hacerlo.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core;
using AprsStation.Core.Storage;

namespace AprsStation.App
{
    internal static class Ask
    {
        /// <summary>Confirmacion de una operacion con consecuencias: la respuesta predeterminada es No.</summary>
        public static bool Yes(IWin32Window owner, string title, string text) { return MessageBox.Show(owner, text, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes; }
    }

    internal sealed class PersonalBackupsForm : SettingsPanelForm
    {
        private readonly string _root; private readonly Action _restart;
        internal readonly ListView Lv = new ListView { View = View.Details, FullRowSelect = true, MultiSelect = true, BackColor = T.Head, ForeColor = T.Text, BorderStyle = BorderStyle.None, HideSelection = false, Size = new Size(SettingsUi.Width, T.S(180)) };
        internal readonly FlatBtn BNew = SettingsUi.Button("Crear respaldo", 120), BVerify = SettingsUi.Button("Verificar", 90), BRestore = SettingsUi.Button("Restaurar…", 100), BExport = SettingsUi.Button("Exportar…", 90),
            BProtect = SettingsUi.Button("Proteger", 90), BDelete = SettingsUi.Button("Eliminar…", 90), BSave = SettingsUi.Button("Guardar política", 130), BPrune = SettingsUi.Button("Aplicar ahora…", 120);
        internal readonly ThemedCheck CAuto = SettingsUi.Check("Crear respaldos automáticos mientras la aplicación está abierta");
        internal readonly ThemedNumber NEvery = SettingsUi.Number(1, 2160, 80), NKeep = SettingsUi.Number(1, 500, 80), NAge = SettingsUi.Number(0, 3650, 80), NMb = SettingsUi.Number(0, 1000000, 100);
        private readonly Label _sum = SettingsUi.Hint("", false), _detail = SettingsUi.Hint("", false);
        public string SummaryText { get { return _sum.Text; } }
        public int Listed { get { return Lv.Items.Count; } }
        private bool _busy;

        public PersonalBackupsForm(string root, Action restart) : base("Respaldos")
        {
            _root = root; _restart = restart;
            Add(SettingsUi.Header("Respaldos de sus datos"));
            Add(SettingsUi.Hint("Configuración, perfiles, preferencias, credenciales protegidas, historial, mensajes, recorridos, libro de guardia y registros de Dire Wolf. No incluyen el programa: ese se recupera desde Actualizaciones.", false));
            Add(_sum);
            Lv.Columns.Add("Fecha", T.S(130)); Lv.Columns.Add("Origen", T.S(120)); Lv.Columns.Add("Versión", T.S(130)); Lv.Columns.Add("Tamaño", T.S(80), HorizontalAlignment.Right); Lv.Columns.Add("Estado", T.S(200)); Ui.DarkScroll(Lv); Add(Lv);
            Add(_detail);
            var a = SettingsUi.Actions(BNew, BVerify, BRestore, BExport, BProtect, BDelete); a.Margin = new Padding(0, T.S(6), 0, T.S(2)); a.MaximumSize = new Size(SettingsUi.Width, 0); Add(a);
            Add(SettingsUi.Header("Automáticos y conservación"));
            Add(new SettingRow("", CAuto)); Add(new SettingRow("Cada (horas)", NEvery)); Add(new SettingRow("Conservar como máximo", NKeep)); Add(new SettingRow("Antigüedad máxima (días)", NAge)); Add(new SettingRow("Espacio máximo (MB)", NMb));
            Add(SettingsUi.Hint("0 = sin límite. La política solo retira respaldos automáticos; los manuales, los protegidos y el más reciente nunca se eliminan solos."));
            Add(SettingsUi.Actions(BSave, BPrune));
            Add(SettingsUi.Hint("Las credenciales se cifran para este usuario de Windows: en otro equipo o usuario hay que volver a introducirlas.", false));
            var p = PersonalBackupSettings.Load(root); CAuto.Checked = p.Auto; NEvery.Value = p.EveryHours; NKeep.Value = p.Keep; NAge.Value = p.MaxAgeDays; NMb.Value = p.MaxMb;
            BNew.Click += async (s, e) => await CreateNow(); BVerify.Click += async (s, e) => await VerifySelected(); BRestore.Click += (s, e) => RestoreSelected(); BExport.Click += (s, e) => ExportSelected();
            BProtect.Click += (s, e) => ToggleProtected(); BDelete.Click += (s, e) => DeleteSelected(); BSave.Click += (s, e) => SavePolicy(); BPrune.Click += (s, e) => ApplyPolicy();
            Lv.SelectedIndexChanged += (s, e) => Selection();
            Shown += (s, e) => Reload();
            DarkDialog.Apply(this);
        }

        private static string Origin(string reason) { return reason == PersonalBackup.Manual ? "Manual" : reason == PersonalBackup.Automatic ? "Automático" : reason == PersonalBackup.BeforeVersion ? "Antes de cambiar versión" : reason == PersonalBackup.BeforeRestore ? "Antes de restaurar" : "Ilegible"; }

        internal void Reload()
        {
            var all = PersonalBackup.List(_root); var plan = PersonalBackup.Plan(all, Policy(), DateTime.UtcNow).Select(x => x.Path).ToHashSet();
            Lv.BeginUpdate(); Lv.Items.Clear();
            foreach (var e in all)
            {
                string state = e.Manifest == null ? "no se puede leer" : e.Protected ? "protegido" : plan.Contains(e.Path) ? "la política lo retiraría" : "conservado";
                var it = new ListViewItem(new[] { e.Utc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), Origin(e.Reason), e.Manifest == null ? "" : AppVersion.Label(e.Manifest.Version), BackupCatalog.SizeText(e.Bytes), state }) { Tag = e };
                if (plan.Contains(e.Path) || e.Manifest == null) it.ForeColor = T.Warn; Lv.Items.Add(it);
            }
            Lv.EndUpdate();
            _sum.Text = all.Count == 0 ? "Todavía no hay respaldos." : all.Count + (all.Count == 1 ? " respaldo, " : " respaldos, ") + BackupCatalog.SizeText(all.Sum(x => x.Bytes)) + ".";
            Selection();
        }

        private List<PersonalBackupEntry> Selected() { return Lv.SelectedItems.Cast<ListViewItem>().Select(i => (PersonalBackupEntry)i.Tag).ToList(); }

        private void Selection()
        {
            var s = Selected(); bool one = s.Count == 1 && !_busy;
            BVerify.Enabled = BExport.Enabled = BProtect.Enabled = one; BProtect.Text = s.Count == 1 && s[0].Protected ? "Liberar" : "Proteger"; BRestore.Enabled = one && s[0].Manifest != null; BDelete.Enabled = !_busy && s.Count > 0; BNew.Enabled = !_busy;
            foreach (var b in new[] { BNew, BVerify, BRestore, BExport, BProtect, BDelete }) b.Invalidate();
            _detail.Text = s.Count == 1 && s[0].Manifest != null ? Contents(s[0].Manifest) : "";
        }

        internal static string Contents(BackupManifest m)
        {
            long V(string k) { return m.Summary != null && m.Summary.TryGetValue(k, out var v) ? v : 0; }
            return "Contiene: " + V("perfiles") + " perfiles, " + V("credenciales") + " credenciales, " + V("receptions").ToString("N0") + " recepciones, " + V("messages") + " mensajes, " + V("tx_log") + " transmisiones, " + V("saved_tracks") + " recorridos guardados, " + V("qso") + " QSO · " + m.Files.Count + " archivos.";
        }

        internal async Task CreateNow()
        {
            _busy = true; Selection(); _sum.Text = "Creando el respaldo (la estación sigue funcionando)…";
            string msg; var root = _root;
            try { var e = await Task.Run(() => { var x = PersonalBackup.Create(root, PersonalBackup.Manual, AppVersion.Full); return (Entry: x, Check: PersonalBackup.Verify(x.Path)); }); msg = e.Check.Ok ? "Respaldo creado y verificado: " + BackupCatalog.SizeText(e.Entry.Bytes) + "." : "El respaldo creado NO supera la verificación: " + e.Check.Detail; }
            catch (Exception ex) { msg = "No se pudo crear el respaldo: " + ex.Message; }
            if (IsDisposed) return; _busy = false; Reload(); _sum.Text = msg;
        }

        private async Task VerifySelected()
        {
            var s = Selected(); if (s.Count != 1) return; _busy = true; Selection(); _sum.Text = "Verificando…";
            var r = await Task.Run(() => PersonalBackup.Verify(s[0].Path)); if (IsDisposed) return; _busy = false; Selection(); _sum.Text = (r.Ok ? "Íntegro: " : "NO íntegro: ") + r.Detail + ".";
        }

        private void RestoreSelected()
        {
            var s = Selected(); if (s.Count != 1) return; var why = PersonalBackup.Incompatibility(s[0], AppVersion.Full);
            if (why != null) { _sum.Text = "No se puede restaurar: " + why + "."; return; }
            if (!Ask.Yes(this, "Restaurar respaldo", "Se reemplazarán la configuración, los perfiles y los datos por los del " + s[0].Utc.ToLocalTime().ToString("dd/MM/yyyy HH:mm") + ".\n\n" + Contents(s[0].Manifest) +
                "\n\n• Lo registrado después de esa fecha dejará de verse (antes se guarda un respaldo de seguridad).\n• APRS Station se cerrará y se volverá a abrir: el iGate y el digipeater se interrumpen unos instantes.\n\n¿Restaurar ahora?")) return;
            try { PersonalBackup.Schedule(_root, s[0]); }
            catch (Exception ex) { _sum.Text = "No se pudo preparar la restauración: " + ex.Message; return; }
            _sum.Text = "Restauración preparada: reiniciando…"; if (_restart != null) _restart();
        }

        private void ExportSelected()
        {
            var s = Selected(); if (s.Count != 1) return;
            using (var d = new SaveFileDialog { Title = "Exportar respaldo", FileName = s[0].Name, Filter = "Respaldo de APRS Station|*.zip" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { PersonalBackup.Export(s[0], d.FileName); _sum.Text = "Exportado y comprobado: " + d.FileName; }
                catch (Exception ex) { _sum.Text = "No se pudo exportar: " + ex.Message; }
            }
        }

        private void ToggleProtected()
        {
            var s = Selected(); if (s.Count != 1) return;
            try { PersonalBackup.SetProtected(s[0], !s[0].Protected); } catch (Exception ex) { _sum.Text = ex.Message; return; }
            Reload();
        }

        internal bool DeleteSelected(bool confirmed = false)
        {
            var s = Selected(); var free = s.Where(x => !x.Protected).ToList();
            if (free.Count == 0) { _sum.Text = s.Count > 0 ? "Los respaldos protegidos no se eliminan: libérelos antes." : "Elija respaldos de la lista."; return false; }
            if (!confirmed && !Ask.Yes(this, "Eliminar respaldos", "Se eliminarán de forma permanente " + free.Count + " respaldo(s), " + BackupCatalog.SizeText(free.Sum(x => x.Bytes)) + (s.Count > free.Count ? " (los protegidos se conservan)" : "") +
                (free.Count == PersonalBackup.List(_root).Count ? ".\n\nNo quedará NINGÚN respaldo." : ".") + "\n\nNo se puede deshacer. ¿Eliminar?")) return false;
            int n = PersonalBackup.Apply(_root, free); Reload(); _sum.Text = n + " respaldo(s) eliminado(s)."; return true;
        }

        private PersonalBackupSettings Policy() { return new PersonalBackupSettings(CAuto.Checked, (int)NEvery.Value, (int)NKeep.Value, (int)NAge.Value, (int)NMb.Value); }

        internal bool SavePolicy()
        {
            try { Policy().Save(_root); Reload(); _sum.Text = "Política guardada."; return true; }
            catch (Exception ex) { _sum.Text = "No se pudo guardar: " + ex.Message; return false; }
        }

        internal bool ApplyPolicy(bool confirmed = false)
        {
            var plan = PersonalBackup.Plan(PersonalBackup.List(_root), Policy(), DateTime.UtcNow);
            if (plan.Count == 0) { _sum.Text = "Con esta política no hay nada que retirar."; return false; }
            if (!confirmed && !Ask.Yes(this, "Aplicar la política", "Se eliminarán " + plan.Count + " respaldo(s) automático(s) y se recuperarán " + BackupCatalog.SizeText(plan.Sum(x => x.Bytes)) + ".\n\n¿Eliminar?")) return false;
            int n = PersonalBackup.Apply(_root, plan); Reload(); _sum.Text = n + " respaldo(s) eliminado(s)."; return true;
        }
    }

    internal sealed class MaintenanceForm : SettingsPanelForm
    {
        private readonly string _root, _install, _temp;
        private readonly Dictionary<StorageKind, Label> _rows = new Dictionary<StorageKind, Label>();
        private readonly Label _total = SettingsUi.Value(), _recover = SettingsUi.Value(), _result = SettingsUi.Hint("", false);
        internal readonly ThemedCheck CAuto = SettingsUi.Check("Limpiar automáticamente una vez al día");
        internal readonly ThemedNumber NLog = SettingsUi.Number(7, 3650, 80), NCache = SettingsUi.Number(50, 100000, 100), NKeep = SettingsUi.Number(0, 20, 80);
        internal readonly FlatBtn BScan = SettingsUi.Button("Volver a calcular", 140), BClean = SettingsUi.Button("Limpiar…", 110), BSave = SettingsUi.Button("Guardar política", 130);
        private List<CleanItem> _plan = new List<CleanItem>();
        public string ResultText { get { return _result.Text; } }
        public string RecoverText { get { return _recover.Text; } }
        public int PlanCount { get { return _plan.Count; } }

        private static readonly (StorageKind Kind, string Name, string Note)[] Kinds =
        {
            (StorageKind.Personal, "Sus datos", "protegidos"), (StorageKind.Backups, "Respaldos", "pestaña Respaldos"), (StorageKind.VersionCopies, "Copias de versiones", "pestaña Copias de versiones"),
            (StorageKind.Application, "Aplicación", "necesaria"), (StorageKind.Installers, "Instaladores descargados", "prescindibles"), (StorageKind.Logs, "Registros", "se limpian los antiguos"),
            (StorageKind.Cache, "Cachés", "se regeneran"), (StorageKind.Temporary, "Temporales", "prescindibles"), (StorageKind.Other, "Otros (navegador interno y demás)", "no se tocan")
        };

        public MaintenanceForm(string root, string installDir) : base("Almacenamiento")
        {
            _root = root; _install = installDir; _temp = AprsStation.Core.Safety.Isolation.Active ? Path.Combine(root, "temp") : Path.GetTempPath();
            Add(SettingsUi.Header("Espacio utilizado"));
            foreach (var k in Kinds) { var v = SettingsUi.Value("…"); _rows[k.Kind] = v; Add(new SettingRow(k.Name, v)); }
            Add(new SettingRow("Total", _total));
            Add(SettingsUi.Header("Limpieza"));
            Add(new SettingRow("Se puede recuperar", _recover));
            Add(SettingsUi.Actions(BClean, BScan));
            Add(_result);
            Add(SettingsUi.Header("Límites y limpieza automática"));
            Add(new SettingRow("", CAuto)); Add(new SettingRow("Conservar registros (días)", NLog)); Add(new SettingRow("Cachés, máximo (MB)", NCache)); Add(new SettingRow("Instaladores a conservar", NKeep));
            Add(SettingsUi.Actions(BSave));
            Add(SettingsUi.Hint("Nunca elimina configuración, perfiles, credenciales, historial, recorridos, libro de guardia, respaldos ni carpetas que no reconoce.", false));
            var p = MaintenancePolicy.Load(root); CAuto.Checked = p.Auto; NLog.Value = p.LogDays; NCache.Value = p.CacheMaxMb; NKeep.Value = p.KeepInstallers;
            BScan.Click += async (s, e) => await ScanAsync(); BClean.Click += async (s, e) => await CleanAsync(false); BSave.Click += async (s, e) => { SavePolicy(); await ScanAsync(); };
            Shown += async (s, e) => await ScanAsync();
            DarkDialog.Apply(this);
        }

        private MaintenancePolicy Policy() { return new MaintenancePolicy(CAuto.Checked, (int)NLog.Value, (int)NCache.Value, (int)NKeep.Value); }

        internal bool SavePolicy()
        {
            try { Policy().Save(_root); _result.Text = "Política guardada."; return true; }
            catch (Exception ex) { _result.Text = "No se pudo guardar: " + ex.Message; return false; }
        }

        private static string Describe(IEnumerable<CleanItem> l)
        {
            var names = Kinds.ToDictionary(k => k.Kind, k => k.Name);
            return string.Join("\n", l.GroupBy(x => x.Kind).Select(g => "• " + names[g.Key] + ": " + g.Count() + " archivos, " + BackupCatalog.SizeText(g.Sum(x => x.Bytes))));
        }

        internal async Task ScanAsync()
        {
            BClean.Enabled = BScan.Enabled = false; BClean.Invalidate(); BScan.Invalidate(); _recover.Text = "Calculando…";
            var root = _root; var inst = _install; var temp = _temp; var pol = Policy();
            var r = await Task.Run(() => (Use: Maintenance.Scan(root, inst, temp), Plan: Maintenance.Plan(root, temp, pol, DateTime.UtcNow, true)));
            if (IsDisposed) return; _plan = r.Plan;
            foreach (var k in Kinds) { var u = r.Use.First(x => x.Kind == k.Kind); _rows[k.Kind].Text = BackupCatalog.SizeText(u.Bytes) + " · " + k.Note; }
            _total.Text = BackupCatalog.SizeText(r.Use.Sum(x => x.Bytes));
            _recover.Text = _plan.Count == 0 ? "Nada que limpiar." : BackupCatalog.SizeText(_plan.Sum(x => x.Bytes)) + " en " + _plan.Count + " archivos prescindibles";
            BScan.Enabled = true; BClean.Enabled = _plan.Count > 0; BClean.Invalidate(); BScan.Invalidate();
        }

        internal async Task CleanAsync(bool confirmed)
        {
            if (_plan.Count == 0) return;
            if (!confirmed && !Ask.Yes(this, "Limpiar archivos prescindibles", "Se eliminarán de forma permanente:\n\n" + Describe(_plan) + "\n\nLas cachés y los instaladores se vuelven a descargar si hacen falta. Sus datos y respaldos no se tocan.\n\n¿Limpiar?")) return;
            BClean.Enabled = false; BClean.Invalidate(); var plan = _plan; var root = _root; var temp = _temp;
            var r = await Task.Run(() => Maintenance.Execute(plan, root, temp)); if (IsDisposed) return;
            _result.Text = "Eliminados " + r.Deleted + " archivos (" + BackupCatalog.SizeText(r.Bytes) + ")." + (r.Skipped > 0 ? " " + r.Skipped + " están en uso y se conservan." : "");
            await ScanAsync();
        }
    }
}
