using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using AprsStation.Core.Storage;

namespace AprsStation.App
{
    /// <summary>Estado que muestra el panel de cobertura: lo que la aplicacion sabe AHORA de cada concepto (no se infiere nada).</summary>
    internal sealed class CoverageSnapshot
    {
        public (double N, double W, double S, double E)? Visible; public int VisibleZoom; public string ViewFilterText = "", IsFilter = "", MapAreaFilter = "", StoredText = "", HistoryText = "", Note = "";
        public (double Lat, double Lon)? Own; public bool EngineRunning, IsLayerOn;
    }

    /// <summary>Cobertura geografica (Configuracion › Datos y respaldos › Regiones de interés): administra las REGIONES DE INTERES que se suman a la suscripcion de APRS-IS. El detalle (area visible, filtro de visualizacion, suscripcion vigente, datos conservados e historial)
    /// queda plegado. No amplia nada por si sola (tope de regiones activas y de tamaño) y no descarga trafico: solo cambia el filtro de area de la conexion existente.</summary>
    internal sealed class CoverageForm : SettingsPanelForm
    {
        private readonly CoverageStore _cov; private readonly Func<CoverageSnapshot> _snap; private readonly Action _changed;
        internal readonly ListView Lv = new ListView { View = View.Details, FullRowSelect = true, BackColor = T.Head, ForeColor = T.Text, BorderStyle = BorderStyle.None, HideSelection = false, MultiSelect = false, Size = new Size(SettingsUi.Width, T.S(170)) };
        internal readonly FlatBtn BAddView = SettingsUi.Button("Agregar la vista del mapa"), BAddOwn = SettingsUi.Button("Agregar alrededor de mi estación"), BToggle = SettingsUi.Button("Pausar / activar", 130), BRemove = SettingsUi.Button("Eliminar", 100);
        internal readonly ThemedInput TName = SettingsUi.Input(220, 40);
        private readonly Label _msg = SettingsUi.Hint("", false), _now = SettingsUi.Value();
        private static readonly string[] Concepts = { "Área visible", "Filtro de visualización", "Suscripción APRS-IS", "Datos conservados", "Historial disponible" };
        private readonly Label[] _detail = Concepts.Select(x => SettingsUi.Value()).ToArray();
        public string ConceptsText { get { return string.Join("\n", Concepts.Select((c, i) => c + ": " + _detail[i].Text)); } }
        public string Message { get { return _msg.Text; } } public int RegionCount { get { return Lv.Items.Count; } }

        public CoverageForm(CoverageStore cov, Func<CoverageSnapshot> snap, Action changed) : base("Regiones de interés")
        {
            _cov = cov; _snap = snap; _changed = changed;
            Add(SettingsUi.Header("Regiones de interés"));
            Add(SettingsUi.Hint("Zonas cuyo tráfico se pide a APRS-IS además del de la estación y el de la vista del mapa. Hasta " + CoverageStore.MaxRegions + " regiones, " + CoverageStore.MaxEnabledRegions + " activas a la vez.", false));
            Lv.Columns.Add("Región", T.S(190)); Lv.Columns.Add("Zona (latitud · longitud)", T.S(240)); Lv.Columns.Add("Estado", T.S(80)); Lv.Columns.Add("Historial", T.S(190)); Ui.DarkScroll(Lv); Add(Lv);
            var sel = SettingsUi.Actions(BToggle, BRemove); sel.Margin = new Padding(0, T.S(8), 0, T.S(2)); Add(sel); Add(_msg);
            Add(SettingsUi.Header("Agregar una región"));
            Add(new SettingRow("Nombre", TName)); Add(SettingsUi.Actions(BAddView, BAddOwn));
            Add(SettingsUi.Header("Suscripción actual"));
            Add(new SettingRow("Ahora", _now));
            var box = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            for (int i = 0; i < Concepts.Length; i++) box.Controls.Add(new SettingRow(Concepts[i], _detail[i]));
            foreach (var c in SettingsUi.Disclosure("Detalle de la vista, la suscripción y el historial", box)) Add(c);
            BAddView.Click += (s, e) => AddFromView(); BAddOwn.Click += (s, e) => AddAroundOwn(); BToggle.Click += (s, e) => Toggle(); BRemove.Click += (s, e) => Remove();
            Lv.SelectedIndexChanged += (s, e) => Buttons(); Shown += (s, e) => Reload();
            DarkDialog.Apply(this); Buttons();
        }

        private void Buttons() { BToggle.Enabled = BRemove.Enabled = Lv.SelectedItems.Count > 0; BToggle.Invalidate(); BRemove.Invalidate(); }

        private static string Z(double n, double w, double s, double e) { return s.ToString("0.0#", CultureInfo.InvariantCulture) + " a " + n.ToString("0.0#", CultureInfo.InvariantCulture) + " · " + w.ToString("0.0#", CultureInfo.InvariantCulture) + " a " + e.ToString("0.0#", CultureInfo.InvariantCulture); }

        internal void Reload()
        {
            var c = _snap(); int pr = _cov.PruneExplored(DateTimeOffset.UtcNow); var ex = _cov.Explored; var act = _cov.ActiveBoxes();
            _now.Text = (!c.EngineRunning ? "Motor detenido: no se pide nada." : "Conectada: estación y vista del mapa") + (c.EngineRunning ? (act.Count == 0 ? ", sin regiones adicionales." : " más " + act.Count + " región(es).") + (c.IsLayerOn ? "" : " Capa APRS-IS oculta en el mapa: se sigue recibiendo.") : "") + (c.Note.Length > 0 ? " " + c.Note : "");
            _detail[0].Text = c.Visible.HasValue ? Z(c.Visible.Value.N, c.Visible.Value.W, c.Visible.Value.S, c.Visible.Value.E) + " (zoom " + c.VisibleZoom + ")" : "Sin encuadre todavía.";
            _detail[1].Text = c.ViewFilterText + ". Solo decide qué se dibuja; no cambia lo que se recibe.";
            _detail[2].Text = !c.EngineRunning ? "Motor detenido." : "Filtro efectivo del servidor «" + c.IsFilter + "»" + (c.MapAreaFilter.Length > 0 ? " · zonas del mapa «" + c.MapAreaFilter + "»" : "") + " · " + act.Count + " región(es) activa(s).";
            _detail[3].Text = c.StoredText;
            _detail[4].Text = c.HistoryText + " Cada región tiene historial desde su alta. Zonas exploradas: " + ex.Count + " celdas de 1° en " + _cov.ExploredDays + " días" + (pr > 0 ? " (" + pr + " vencidas purgadas)" : "") + ".";
            Lv.BeginUpdate(); Lv.Items.Clear();
            foreach (var r in _cov.Regions) Lv.Items.Add(new ListViewItem(new[] { r.Name, Z(r.North, r.West, r.South, r.East), r.Enabled ? "suscrita" : "en pausa", CoverageStore.HistoryNote(r) }) { Tag = r, ForeColor = r.Enabled ? T.Text : T.Muted, ToolTipText = CoverageStore.HistoryNote(r) });
            Lv.ShowItemToolTips = true; Lv.EndUpdate(); Lv.Visible = Lv.Items.Count > 0; BToggle.Visible = BRemove.Visible = Lv.Items.Count > 0; if (Lv.Items.Count == 0) _msg.Text = "No hay regiones de interés: la suscripción es solo la estación y la vista del mapa. Cada zona se recorta a " + AprsStation.Core.AprsIs.AprsIsFilter.MaxAreaLatSpan + "° × " + AprsStation.Core.AprsIs.AprsIsFilter.MaxAreaLonSpan + "°.";
            Buttons();
        }

        private CoverageRegion Sel() { return Lv.SelectedItems.Count == 0 ? null : (CoverageRegion)Lv.SelectedItems[0].Tag; }

        internal bool AddFromView()
        {
            var c = _snap(); if (!c.Visible.HasValue) { _msg.Text = "El mapa todavía no tiene encuadre: abra el mapa y vuelva."; return false; }
            if (c.VisibleZoom < 7) { _msg.Text = "Acerque el mapa (zoom 7 o más): una vista más amplia pediría demasiado tráfico."; return false; }
            var v = c.Visible.Value; var r = _cov.AddRegion(TName.Text, v.N, v.W, v.S, v.E, DateTimeOffset.UtcNow); _msg.Text = r.Message; if (r.Ok) { TName.Text = ""; _changed(); } Reload(); return r.Ok;
        }

        internal bool AddAroundOwn()
        {
            var c = _snap(); if (!c.Own.HasValue) { _msg.Text = "No hay posición propia válida: configure la posición de la estación."; return false; }
            var o = c.Own.Value; var r = _cov.AddRegion(string.IsNullOrWhiteSpace(TName.Text) ? "Alrededor de mi estación" : TName.Text, o.Lat + 1.2, o.Lon - 1.6, o.Lat - 1.2, o.Lon + 1.6, DateTimeOffset.UtcNow); _msg.Text = r.Message; if (r.Ok) { TName.Text = ""; _changed(); } Reload(); return r.Ok;
        }

        internal bool Toggle() { var r = Sel(); if (r == null) { _msg.Text = "Elija una región de la lista."; return false; } var x = _cov.SetEnabled(r.Id, !r.Enabled); _msg.Text = x.Message; if (x.Ok) _changed(); Reload(); return x.Ok; }

        internal bool Remove()
        {
            var r = Sel(); if (r == null) { _msg.Text = "Elija una región de la lista."; return false; }
            bool ok = _cov.Remove(r.Id); _msg.Text = ok ? "Región eliminada de la lista (lo ya recibido y conservado no se borra)." : "No se pudo eliminar."; if (ok) _changed(); Reload(); return ok;
        }
        internal void SelectFirstForTest() { if (Lv.Items.Count > 0) { Lv.Items[0].Selected = true; } }
    }
}
