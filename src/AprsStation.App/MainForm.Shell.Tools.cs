// APRS Station 2.0: herramientas transversales. Alertas (activas, recuperadas e historicas; las resueltas no mantienen la alerta activa) y Configuracion centralizada
// (que se configura, que esta disponible, que funciona y que esta validado, por separado). Diagnostico avanzado es el monitor del motor (pagina existente) abierto bajo demanda.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using AprsStation.Runtime;

namespace AprsStation.App
{
    internal sealed class AlertItem
    {
        public DateTime At; public string Level = "info", Text = "", Key = ""; public int State; public DateTime? RecoveredAt; public int Count = 1;      // State: 0 activa, 1 recuperada, 2 historica, 3 informativa
        public string StateText { get { return State == 0 ? "Activa" : State == 1 ? "Recuperada" : State == 2 ? "Histórica" : "Informativa"; } }
    }

    internal sealed class AlertList : Control
    {
        private readonly List<AlertItem> _items = new List<AlertItem>(); private int _scroll;
        public AlertList() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = T.Panel; }
        public int Count { get { return _items.Count; } }
        public void SetItems(IEnumerable<AlertItem> items) { _items.Clear(); _items.AddRange(items); _scroll = 0; Invalidate(); }
        public static int RowHeight { get { return T.S(40); } }
        public string EmptyText = "Sin alertas en esta categoría.";
        private int RowH { get { return RowHeight; } }
        protected override void OnMouseWheel(MouseEventArgs e) { int max = Math.Max(0, _items.Count * RowH - Height); int n = Math.Max(0, Math.Min(max, _scroll - Math.Sign(e.Delta) * RowH)); if (n != _scroll) { _scroll = n; Invalidate(); } base.OnMouseWheel(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel);
            if (_items.Count == 0) { Icons.Draw(g, "check", new RectangleF(T.S(10), (Height - T.S(16)) / 2f, T.S(16), T.S(16)), T.Ok, 1.7f); using (var b = new SolidBrush(T.Muted)) g.DrawString(EmptyText, T.Ui, b, new RectangleF(T.S(34), 0, Width - T.S(44), Height), T.Fmt()); return; }
            for (int i = 0; i < _items.Count; i++)
            {
                int y = i * RowH - _scroll; if (y + RowH < 0 || y > Height) continue; var a = _items[i]; Color c = a.State != 0 ? T.Off : a.Level == "error" ? T.Bad : a.Level == "warn" ? T.Warn : T.Muted;
                using (var p = new Pen(Color.FromArgb(0x3A, 0x3A, 0x3A))) g.DrawLine(p, T.S(8), y + RowH - 1, Width - T.S(8), y + RowH - 1);
                using (var b = new SolidBrush(c)) g.FillEllipse(b, T.S(12), y + T.S(8), T.S(9), T.S(9));
                using (var b = new SolidBrush(T.Text)) g.DrawString(a.Text, T.Small, b, new RectangleF(T.S(30), y + T.S(2), Width - T.S(40), T.S(18)), T.Fmt());
                string meta = a.At.ToString("dd/MM HH:mm:ss", CultureInfo.InvariantCulture) + " · " + (a.Level == "error" ? "Error" : a.Level == "warn" ? "Aviso" : "Info") + " · " + a.StateText + (a.RecoveredAt.HasValue ? " " + a.RecoveredAt.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture) : "") + (a.Count > 1 ? " · ×" + a.Count : "");
                using (var b = new SolidBrush(T.Muted)) g.DrawString(meta, T.Small, b, new RectangleF(T.S(30), y + T.S(20), Width - T.S(40), T.S(16)), T.Fmt());
            }
        }
    }

    internal sealed partial class MainForm
    {
        private readonly List<AlertItem> _alerts = new List<AlertItem>(); private AlertList _alertList; private FlatBtn[] _alTabs; private int _alFilter; private FlatBtn _alOpen; private DateTime _alAge = DateTime.MinValue; private bool _wasRunning;

        private static string AlertKey(string text)
        {
            var t = (text ?? "").Trim(); int i = t.IndexOf(':'); string k = i > 2 && i < 30 ? t.Substring(0, i) : string.Join(" ", t.Split(' ').Take(2)); return k.Trim().ToLowerInvariant();
        }

        /// <summary>Modelo de alertas: un aviso o error queda ACTIVO hasta que llega un mensaje informativo de la misma categoria (entonces pasa a RECUPERADA) o pasan 24 h (HISTORICA). Lo resuelto no cuenta en los indicadores.</summary>
        private void TrackAlert(string level, string text, DateTime at)
        {
            string key = AlertKey(text);
            if (level == "info")
            {
                bool any = false; foreach (var a in _alerts) if (a.State == 0 && a.Key == key) { a.State = 1; a.RecoveredAt = at; any = true; }
                _alerts.Insert(0, new AlertItem { At = at, Level = "info", Text = text, Key = key, State = 3 }); if (any) { }
            }
            else
            {
                var same = _alerts.FirstOrDefault(a => a.State == 0 && a.Key == key && a.Text == text && a.Level == level);
                if (same != null) { same.Count++; same.At = at; _alerts.Remove(same); _alerts.Insert(0, same); }
                else _alerts.Insert(0, new AlertItem { At = at, Level = level, Text = text, Key = key, State = 0 });
            }
            while (_alerts.Count > 500) _alerts.RemoveAt(_alerts.Count - 1);
            RecountAlerts();
        }

        private void ResolveAlerts(params string[] keyStarts)
        {
            bool ch = false; foreach (var a in _alerts) if (a.State == 0 && keyStarts.Any(k => a.Key.StartsWith(k))) { a.State = 1; a.RecoveredAt = DateTime.Now; ch = true; } if (ch) RecountAlerts();
        }

        private void RecountAlerts()
        {
            _alertErr = _alerts.Count(a => a.State == 0 && a.Level == "error"); _alertWarn = _alerts.Count(a => a.State == 0 && a.Level == "warn");
            for (int i = 0; i < _gAl.Rows.Count; i++) if (_gAl.Rows[i].Tag is AlertItem it) { _gAl.Rows[i].Cells[3].Value = it.StateText; _gAl.Rows[i].Cells[3].Style.ForeColor = it.State == 0 ? (it.Level == "error" ? T.Bad : it.Level == "warn" ? T.Warn : T.Text) : T.Muted; }
            if (_btnBell != null) { int n = _alertErr > 0 ? _alertErr : _alertWarn; _btnBell.Count = n; _btnBell.DotColor = _alertErr > 0 ? T.Bad : T.Warn; _btnBell.Invalidate(); }
            _nav[3].SetBadge(_alertErr > 0 ? _alertErr : _alertWarn, _alertErr > 0 ? T.Bad : T.Warn);
            if (_alertList != null) RefreshAlertList();
        }

        private void AgeAlerts()
        {
            var now = DateTime.Now; if (now - _alAge < TimeSpan.FromSeconds(30)) return; _alAge = now; bool ch = false;
            foreach (var a in _alerts) if (a.State == 0 && now - a.At > TimeSpan.FromHours(24)) { a.State = 2; ch = true; } if (ch) RecountAlerts();
        }

        private void BuildAlertsPopover()
        {
            _popAlerts = new Popover { Width = T.S(440), Height = T.S(130) }; int m = T.S(8);
            string[] names = { "Activas", "Recuperadas", "Históricas" }; _alTabs = new FlatBtn[3];
            for (int i = 0; i < 3; i++) { int k = i; _alTabs[i] = new FlatBtn { Plain = true, Text = names[i], Font = T.Small, MinW = 90 }; _alTabs[i].Click += (s, e) => { _alFilter = k; RefreshAlertList(); }; _popAlerts.Controls.Add(_alTabs[i]); }
            _alertList = new AlertList(); _popAlerts.Controls.Add(_alertList);
            _alOpen = new FlatBtn { Plain = true, Text = "Centro de alertas completo…", Font = T.Small, MinW = 150 }; _alOpen.Click += (s, e) => ShowTool(Pg.Alerts); _popAlerts.Controls.Add(_alOpen);
            _popAlerts.Resize += (s, e) => LayoutAlertsPopover(); LayoutAlertsPopover();
        }

        private void LayoutAlertsPopover()
        {
            int m = T.S(8), x = m, w = (_popAlerts.Width - 2 * m - 2 * T.S(4)) / 3; for (int i = 0; i < 3; i++) { _alTabs[i].SetBounds(x, m, w, T.S(26)); x += w + T.S(4); }
            _alertList.SetBounds(m, m + T.S(32), _popAlerts.Width - 2 * m, _popAlerts.Height - 2 * m - T.S(32) - T.S(32)); _alOpen.SetBounds(m, _popAlerts.Height - m - T.S(26), _popAlerts.Width - 2 * m, T.S(26));
        }

        private void RefreshAlertList()
        {
            int st = _alFilter; var list = _alerts.Where(a => a.State == st).ToList(); _alertList.EmptyText = new[] { "Sin alertas activas.", "Sin alertas recuperadas.", "Sin alertas históricas." }[st]; _alertList.SetItems(list);
            int mm = T.S(8), listH = list.Count == 0 ? T.S(40) : Math.Min(list.Count, 6) * AlertList.RowHeight; int h = mm + T.S(26) + T.S(6) + listH + T.S(6) + T.S(26) + mm; if (_popAlerts.Height != h) _popAlerts.Height = h;      // el panel se adapta a la cantidad de alertas
            for (int i = 0; i < 3; i++) { int n = _alerts.Count(a => a.State == i); _alTabs[i].Text = new[] { "Activas", "Recuperadas", "Históricas" }[i] + " (" + n + ")"; _alTabs[i].Fill = i == _alFilter ? T.Sel : Color.Empty; _alTabs[i].Invalidate(); }
        }

        private void ToggleAlerts() { if (_popAlerts.IsOpen) { _popAlerts.Close(); return; } _alFilter = 0; RefreshAlertList(); _popAlerts.ShowBelow(_btnBell, this); }

        internal IReadOnlyList<AlertItem> AlertItems { get { return _alerts; } }
    }
}
