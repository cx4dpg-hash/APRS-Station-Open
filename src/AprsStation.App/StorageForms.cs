using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Storage;

namespace AprsStation.App
{
    /// <summary>Retencion del historial (Configuracion › Datos y respaldos › Historial). Valores de siempre: 30 dias de paquetes, 90 de eventos y 256 MB; los recorridos guardados y el libro de guardia NO vencen. Antes de aplicar una REDUCCION se informa el alcance
    /// (recepciones y eventos que el motor purgaria en su siguiente limpieza, medido sobre la base actual con una consulta de solo lectura) y se pide autorizacion explicita. Este panel solo escribe <c>retention.json</c>; no borra nada.</summary>
    internal sealed class RetentionForm : SettingsPanelForm
    {
        private readonly string _dataDir, _db;
        internal readonly ThemedNumber NPack = SettingsUi.Number(1, 3650, 90), NEvt = SettingsUi.Number(1, 3650, 90), NMb = SettingsUi.Number(16, 65536, 90);
        internal readonly FlatBtn BApply = SettingsUi.Button("Aplicar…", 110), BUndo = SettingsUi.Button("Deshacer", 100);
        private readonly Label _size = SettingsUi.Value(), _since = SettingsUi.Value(), _scope = SettingsUi.Value();
        private readonly UsageBar _bar = new UsageBar { Size = new Size(T.S(420), T.S(10)) };
        public string ScopeText { get { return _scope.Text; } }
        private StoreOptions _now;

        public RetentionForm(string dataDir, string dbPath) : base("Retención del historial")
        {
            _dataDir = dataDir; _db = dbPath; _now = StoreOptions.FromDataDir(dataDir);
            Add(SettingsUi.Header("Uso actual"));
            Add(new SettingRow("Base de datos", _size)); Add(new SettingRow("", _bar)); Add(new SettingRow("Historial desde", _since));
            Add(SettingsUi.Header("Cuánto se conserva"));
            Add(new SettingRow("Paquetes (días)", NPack)); Add(new SettingRow("Eventos (días)", NEvt)); Add(new SettingRow("Tamaño máximo (MB)", NMb));
            Add(SettingsUi.Hint("Por defecto: 30 días, 90 días y 256 MB. Los recorridos guardados y el libro de guardia no vencen."));
            Add(new SettingRow("Efecto del cambio", _scope));
            Add(SettingsUi.Actions(BApply, BUndo));
            Reset();
            BUndo.Click += (s, e) => Reset(); BApply.Click += (s, e) => Apply();
            NPack.ValueChanged += (s, e) => Preview(); NEvt.ValueChanged += (s, e) => Preview(); NMb.ValueChanged += (s, e) => Preview(); Preview();
            DarkDialog.Apply(this);
        }

        private void Reset() { NPack.Value = _now.RetainPacketDays; NEvt.Value = _now.RetainEventDays; NMb.Value = Math.Max(16, Math.Min(65536, (int)(_now.MaxBytes >> 20))); }

        /// <summary>Alcance (solo lectura) de una politica sobre la base actual: recepciones y eventos que superan los plazos propuestos y no superan los vigentes.</summary>
        internal static (long Receptions, long Events, long OldestMs, long DbBytes) Scope(string dbPath, int packetDays, int eventDays)
        {
            try
            {
                if (!File.Exists(dbPath)) return (0, 0, 0, 0); using var d = SqliteDb.Open(dbPath, readOnly: true); long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), dayMs = 86400000L;
                long rc = d.ScalarLong("SELECT count(*) FROM receptions WHERE at_ms < " + (now - packetDays * dayMs).ToString(CultureInfo.InvariantCulture)) ?? 0, ev = d.ScalarLong("SELECT count(*) FROM events WHERE at_ms < " + (now - eventDays * dayMs).ToString(CultureInfo.InvariantCulture)) ?? 0, old = d.ScalarLong("SELECT COALESCE(min(at_ms),0) FROM receptions") ?? 0;
                return (rc, ev, old, new FileInfo(dbPath).Length);
            }
            catch (Exception) { return (0, 0, 0, 0); }
        }

        private bool Changed { get { return NPack.Value != _now.RetainPacketDays || NEvt.Value != _now.RetainEventDays || NMb.Value != (_now.MaxBytes >> 20); } }
        private bool Reduces { get { return NPack.Value < _now.RetainPacketDays || NEvt.Value < _now.RetainEventDays || NMb.Value < (_now.MaxBytes >> 20); } }

        private void Preview()
        {
            var cur = Scope(_db, _now.RetainPacketDays, _now.RetainEventDays); var s = Scope(_db, (int)NPack.Value, (int)NEvt.Value);
            long cap = _now.MaxBytes >> 20, mb = s.DbBytes >> 20;
            _size.Text = mb + " MB de " + cap + " MB"; _bar.Set(cap > 0 ? (double)mb / cap : 0, mb > cap * 0.9 ? T.Bad : mb > cap * 0.7 ? T.Warn : T.Ok);
            _since.Text = s.OldestMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(s.OldestMs).LocalDateTime.ToString("dd/MM/yyyy") : "Todavía no hay historial";
            long dr = Math.Max(0, s.Receptions - cur.Receptions), de = Math.Max(0, s.Events - cur.Events); bool reduce = Reduces;
            _scope.Text = !Changed ? "Sin cambios respecto de la política vigente."
                : reduce ? "REDUCCIÓN: el motor purgaría, en su siguiente limpieza, unas " + dr.ToString("N0", CultureInfo.CurrentCulture) + " recepciones y " + de.ToString("N0", CultureInfo.CurrentCulture) + " eventos que hoy se conservan. Pedirá su autorización." + (NMb.Value < cap ? " El tope de tamaño también puede purgar lo más antiguo." : "")
                : "Ampliación: no se purga nada; se conservará más historial.";
            _scope.ForeColor = reduce ? T.Warn : T.Text; BApply.Enabled = BUndo.Enabled = Changed; BApply.Invalidate(); BUndo.Invalidate();
        }

        internal bool Apply(bool confirmed = false)
        {
            if (Reduces && !confirmed && MessageBox.Show(this, _scope.Text + "\n\nLos datos purgados NO se pueden recuperar (los recorridos guardados y el libro de guardia no se tocan). ¿Guardar esta política?", "Autorización de reducción", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
            try { StoreOptions.Save(_dataDir, (int)NPack.Value, (int)NEvt.Value, (int)NMb.Value); _now = StoreOptions.FromDataDir(_dataDir); Preview(); _scope.Text = "Política guardada. El motor la aplica en su siguiente limpieza (cada 10 minutos) y al reiniciarse."; _scope.ForeColor = T.Ok; return true; }
            catch (Exception e) { _scope.Text = "No se pudo guardar: " + e.Message; _scope.ForeColor = T.Bad; return false; }
        }
    }

    /// <summary>Gestion de respaldos de las actualizaciones: lista con version, fecha y tamaño; politica configurable (cantidad, antigüedad, espacio); PREVISUALIZACION de lo que se eliminaria y el espacio que se recuperaria; verificacion de integridad;
    /// y eliminacion SOLO por accion explicita y confirmada. Nada se elimina solo ni durante una actualizacion; los respaldos necesarios para recuperar (recientes, uno por version reciente, los de recorridos guardados) quedan protegidos.</summary>
    internal sealed class BackupsForm : SettingsPanelForm
    {
        private readonly string _root, _policyFile; private List<BackupEntry> _all = new List<BackupEntry>(); private BackupPlan _plan; private bool _scanned;
        internal readonly ListView Lv = new ListView { View = View.Details, FullRowSelect = true, BackColor = T.Head, ForeColor = T.Text, BorderStyle = BorderStyle.None, HideSelection = false, Size = new Size(SettingsUi.Width, T.S(250)) };
        internal readonly ThemedNumber NKeep = SettingsUi.Number(1, 500, 80), NAge = SettingsUi.Number(0, 3650, 80), NMb = SettingsUi.Number(0, 1000000, 100), NRecent = SettingsUi.Number(0, 365, 80);
        internal readonly FlatBtn BVerify = SettingsUi.Button("Verificar el seleccionado", 170), BDelete = SettingsUi.Button("Eliminar los propuestos…", 180), BSave = SettingsUi.Button("Guardar política", 130);
        private readonly Label _sum = SettingsUi.Hint("", false);
        public string SummaryText { get { return _sum.Text; } } public int Listed { get { return Lv.Items.Count; } } public BackupPlan Plan { get { return _plan; } }

        public BackupsForm(string root, string dataDir) : base("Copias de versiones")
        {
            _root = root; _policyFile = Path.Combine(dataDir, "backup-policy.json"); NKeep.Value = 10; NAge.Value = 90; NRecent.Value = 7;
            Add(SettingsUi.Header("Política de conservación"));
            Add(new SettingRow("Conservar los últimos", NKeep)); Add(new SettingRow("Antigüedad máxima (días)", NAge, Note("0 = sin límite"))); Add(new SettingRow("Espacio máximo (MB)", NMb, Note("0 = sin límite"))); Add(new SettingRow("Proteger recientes (días)", NRecent));
            Add(SettingsUi.Actions(BSave));
            Add(SettingsUi.Header("Copias creadas por las actualizaciones"));
            Add(_sum);
            Lv.Columns.Add("Respaldo", T.S(200)); Lv.Columns.Add("Tipo", T.S(70)); Lv.Columns.Add("Versión", T.S(90)); Lv.Columns.Add("Fecha", T.S(110)); Lv.Columns.Add("Tamaño", T.S(70), HorizontalAlignment.Right); Lv.Columns.Add("Estado", T.S(160)); Ui.DarkScroll(Lv); Add(Lv);
            var acts = SettingsUi.Actions(BVerify, BDelete); acts.Margin = new Padding(0, T.S(8), 0, T.S(4)); Add(acts);
            Add(SettingsUi.Hint("Cada copia permite volver atrás si una actualización falla. El actualizador conserva los ejecutables solo de la más reciente (las copias anteriores a esta versión no se tocan). Eliminar una copia es siempre una acción suya y pide confirmación; sus datos de hoy no se ven afectados.", false));
            BDelete.Fill = Color.FromArgb(0x6E, 0x2F, 0x33);
            BSave.Click += (s, e) => SavePolicy(); BVerify.Click += async (s, e) => await VerifySelected(); BDelete.Click += (s, e) => DeleteProposed();
            LoadPolicy(); BDelete.Enabled = false; foreach (var n in new[] { NKeep, NAge, NMb, NRecent }) n.ValueChanged += (s, e) => { if (_scanned) Preview(); };
            Shown += async (s, e) => await ScanAsync();
            DarkDialog.Apply(this);
        }

        private static Label Note(string t) { return new Label { Text = t, AutoSize = true, ForeColor = T.Muted, Font = T.Small, Padding = new Padding(0, T.S(5), 0, 0) }; }

        private void LoadPolicy() { try { if (!File.Exists(_policyFile)) return; using var d = JsonDocument.Parse(File.ReadAllText(_policyFile)); var r = d.RootElement; Action<ThemedNumber, string> g = (n, k) => { if (r.TryGetProperty(k, out var v) && v.TryGetInt32(out int x) && x >= n.Minimum && x <= n.Maximum) n.Value = x; }; g(NKeep, "keep"); g(NAge, "ageDays"); g(NMb, "maxMb"); g(NRecent, "recentDays"); } catch (Exception) { } }
        internal bool SavePolicy() { try { Directory.CreateDirectory(Path.GetDirectoryName(_policyFile)); File.WriteAllText(_policyFile, JsonSerializer.Serialize(new { keep = (int)NKeep.Value, ageDays = (int)NAge.Value, maxMb = (int)NMb.Value, recentDays = (int)NRecent.Value })); _sum.Text = "Política guardada. No se aplica sola: eliminar siempre es una acción suya."; return true; } catch (Exception e) { _sum.Text = "No se pudo guardar la política: " + e.Message; return false; } }

        internal async Task ScanAsync() { _sum.Text = "Calculando el tamaño de los respaldos…"; var root = _root; var found = await Task.Run(() => BackupCatalog.Scan(root)); if (IsDisposed) return; _all = found; _scanned = true; Preview(); }

        internal void Preview()
        {
            var pol = new BackupPolicy((int)NKeep.Value, (int)NAge.Value, (long)NMb.Value * 1048576L, (int)NRecent.Value); _plan = BackupCatalog.Plan(_all, pol, DateTime.UtcNow); var rm = _plan.Remove.Select(x => x.Path).ToHashSet();
            Lv.BeginUpdate(); Lv.Items.Clear();
            foreach (var e in _all.OrderByDescending(x => x.Utc))
            {
                var k = _plan.Keep.FirstOrDefault(x => x.Path == e.Path); bool del = rm.Contains(e.Path); string st = del ? "se propone eliminar" : k != null && k.Protected ? "protegido: " + k.WhyProtected : "se conserva";
                var it = new ListViewItem(new[] { e.Name, e.Kind, e.Version, e.Utc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), BackupCatalog.SizeText(e.Bytes), st }) { Tag = e, ToolTipText = e.Name + " · " + st }; if (del) it.ForeColor = T.Warn; else if (k != null && k.Protected) it.ForeColor = T.Muted; Lv.Items.Add(it);
            }
            Lv.ShowItemToolTips = true; Lv.EndUpdate(); Lv.Visible = BVerify.Visible = BDelete.Visible = _all.Count > 0;
            _sum.Text = _all.Count == 0 ? "0 copias. Se crea una con cada actualización." : _all.Count + " respaldos (" + BackupCatalog.SizeText(_plan.TotalBytes) + "). " + (_plan.Remove.Count == 0 ? "Con esta política no se propone eliminar ninguno." : "Se proponen " + _plan.Remove.Count + " para eliminar, que recuperarían " + BackupCatalog.SizeText(_plan.BytesToFree) + ".");
            BDelete.Enabled = _plan.Remove.Count > 0; BDelete.Invalidate();
        }

        private async Task VerifySelected()
        {
            if (Lv.SelectedItems.Count == 0) { _sum.Text = "Elija un respaldo de la lista."; return; } var e = (BackupEntry)Lv.SelectedItems[0].Tag; _sum.Text = "Verificando " + e.Name + "…"; var r = await Task.Run(() => BackupCatalog.Verify(e)); if (IsDisposed) return; _sum.Text = e.Name + ": " + (r.Ok ? "íntegro · " : "PROBLEMA · ") + r.Detail;
        }

        internal bool DeleteProposed(bool confirmed = false)
        {
            if (_plan == null || _plan.Remove.Count == 0) return false;
            if (!confirmed && MessageBox.Show(this, "Se eliminarán de forma permanente " + _plan.Remove.Count + " respaldos (" + BackupCatalog.SizeText(_plan.BytesToFree) + "):\n\n" + string.Join("\n", _plan.Remove.Take(12).Select(x => "• " + x.Name)) + (_plan.Remove.Count > 12 ? "\n… y " + (_plan.Remove.Count - 12) + " más" : "") + "\n\nNo se pueden recuperar. ¿Continuar?", "Eliminar respaldos", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
            int n = 0; foreach (var e in _plan.Remove) { try { if (string.Equals(Path.GetDirectoryName(e.Path), _root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase) && Path.GetFileName(e.Path).StartsWith("backup-", StringComparison.OrdinalIgnoreCase)) { Directory.Delete(e.Path, true); n++; } } catch (Exception) { } }
            _sum.Text = n + " respaldos eliminados."; var t = ScanAsync(); return true;
        }
    }
}
