using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AprsStation.Core.Position;

namespace AprsStation.App
{
    /// <summary>Cuadro de posicion y telemetria de la estacion seleccionada: una fila por lectura (identificada por su HORA DE RECEPCION, la mas reciente arriba) y, debajo, el detalle de la lectura elegida: campos de posicion,
    /// campos <c>Alt/Vs/Ti/Bat</c> del comentario, datos brutos <c>P/S/C</c> (significado sin verificar) y el comentario original. Sin logica de red ni de base: solo muestra lo que se le da.</summary>
    internal sealed class TelemetryView : Panel
    {
        private readonly DataGridView _g = Ui.Grid(); private readonly TextBox _d = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Bottom, ScrollBars = ScrollBars.Vertical, BackColor = T.Panel, ForeColor = T.Text, BorderStyle = BorderStyle.None, Font = T.Small, WordWrap = true };
        private readonly Label _empty = Ui.Message("Seleccione una estación."); private readonly List<TrackSample> _rows = new List<TrackSample>(); private string _call = ""; private bool _follow = true, _building;
        public const int MaxRows = 5000;

        public TelemetryView()
        {
            BackColor = T.Panel; DoubleBuffered = true;
            void C(string h, int w, string tip) { var c = new DataGridViewTextBoxColumn { HeaderText = h, Width = T.S(w), SortMode = DataGridViewColumnSortMode.NotSortable, ToolTipText = tip }; _g.Columns.Add(c); }
            C("Recepción UTC", 118, "Hora de recepción por RF (UTC): identifica la lectura"); C("Altitud", 70, "Alt: del comentario"); C("Vs", 58, "Velocidad vertical (Vs:) del comentario"); C("Ti", 56, "Temperatura (Ti:) del comentario"); C("Bat", 64, "Batería (Bat:) del comentario"); C("Posición", 130, "Latitud, longitud");
            _g.Columns[_g.Columns.Count - 1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            _g.SelectionChanged += (s, e) => { if (_building) return; var t = Selected(); _follow = _g.SelectedRows.Count > 0 && _g.SelectedRows[0].Index == 0; ShowDetail(t); };
            Controls.Add(_g); Controls.Add(_d); Controls.Add(_empty); _empty.BringToFront(); Resize += (s, e) => _d.Height = Math.Max(T.S(110), (int)(Height * 0.46));
            _d.Height = T.S(120); ShowDetail(null);
        }

        // ---- estado consultable (interfaz y autopruebas)
        public string Call { get { return _call; } }
        public int RowCount { get { return _g.Rows.Count; } }
        public IReadOnlyList<TrackSample> Readings { get { return _rows; } }
        public string DetailText { get { return _d.Text; } }
        public TrackSample Latest { get { return _rows.Count == 0 ? null : _rows[_rows.Count - 1]; } }
        public TrackSample SelectedSample { get { return Selected(); } }
        /// <summary>Resumen de la lectura mas reciente (lo que muestran las columnas de su fila): «Altitud · Vs · Ti · Bat».</summary>
        public string LatestSummary { get { var l = Latest; return l == null ? "" : Summary(l); } }
        public bool SelectRow(int index) { if (index < 0 || index >= _g.Rows.Count) return false; _g.ClearSelection(); _g.Rows[index].Selected = true; _g.CurrentCell = _g.Rows[index].Cells[0]; return true; }

        private TrackSample Selected() { return _g.SelectedRows.Count > 0 ? _g.SelectedRows[0].Tag as TrackSample : null; }

        /// <summary>Carga las lecturas (cronologicas) de una estacion; <paramref name="emptyNote"/> es el texto cuando no hay ninguna.</summary>
        public void Set(string call, IEnumerable<TrackSample> readings, string emptyNote)
        {
            _building = true;
            try
            {
                _call = call ?? ""; _rows.Clear(); _rows.AddRange(readings.OrderBy(x => x.Utc)); if (_rows.Count > MaxRows) _rows.RemoveRange(0, _rows.Count - MaxRows);
                _g.SuspendLayout(); _g.Rows.Clear();
                for (int i = _rows.Count - 1; i >= 0; i--) { int ix = _g.Rows.Add(RowOf(_rows[i])); _g.Rows[ix].Tag = _rows[i]; }
                _g.ResumeLayout(); _follow = true;
                _empty.Text = emptyNote ?? ""; _empty.Visible = _rows.Count == 0;
                if (_g.Rows.Count > 0) { _g.ClearSelection(); _g.Rows[0].Selected = true; _g.CurrentCell = _g.Rows[0].Cells[0]; }
            }
            finally { _building = false; }
            ShowDetail(Selected());
        }

        /// <summary>Anade una lectura nueva (en vivo). Si el usuario estaba mirando la mas reciente, la nueva pasa a mostrarse; si eligio otra, su seleccion se respeta.</summary>
        public void Append(TrackSample s)
        {
            int at = _rows.FindLastIndex(x => x.Utc <= s.Utc) + 1; _rows.Insert(at, s); _building = true;
            try
            {
                int row = _rows.Count - 1 - at; var ix = _g.Rows.Add(RowOf(s)); _g.Rows[ix].Tag = s; if (ix != row) { var r = _g.Rows[ix]; _g.Rows.RemoveAt(ix); _g.Rows.Insert(row, r); }
                if (_rows.Count > MaxRows) { _rows.RemoveAt(0); _g.Rows.RemoveAt(_g.Rows.Count - 1); }
                _empty.Visible = false;
                if (_follow || _g.SelectedRows.Count == 0) { _g.ClearSelection(); _g.Rows[0].Selected = true; _g.CurrentCell = _g.Rows[0].Cells[0]; _follow = true; }
            }
            finally { _building = false; }
            ShowDetail(Selected());
        }

        private static string Pos(TrackSample s) { return s.Lat.ToString("0.00000", CultureInfo.InvariantCulture) + ", " + s.Lon.ToString("0.00000", CultureInfo.InvariantCulture); }

        /// <summary>Altitud · Vs · Ti · Bat de la lectura (los campos que faltan no aparecen).</summary>
        internal static string Summary(TrackSample s)
        {
            var t = CommentTelemetry.Parse(s.Comment); if (t == null) return "";
            var l = new List<string>(); if (t.AltitudeM.HasValue) l.Add(CommentTelemetry.FormatAltitude(t.AltitudeM.Value)); if (t.VerticalSpeedMs.HasValue) l.Add(CommentTelemetry.FormatVerticalSpeed(t.VerticalSpeedMs.Value));
            if (t.TemperatureC.HasValue) l.Add(CommentTelemetry.FormatTemperature(t.TemperatureC.Value)); if (t.BatteryMv.HasValue) l.Add(CommentTelemetry.FormatBattery(t.BatteryMv.Value)); return string.Join(" · ", l);
        }

        private static object[] RowOf(TrackSample s)
        {
            var t = CommentTelemetry.Parse(s.Comment); const string N = "—";
            return new object[] { s.Utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), t?.AltitudeM.HasValue == true ? CommentTelemetry.FormatAltitude(t.AltitudeM.Value) : N, t?.VerticalSpeedMs.HasValue == true ? CommentTelemetry.FormatVerticalSpeed(t.VerticalSpeedMs.Value) : N,
                                  t?.TemperatureC.HasValue == true ? CommentTelemetry.FormatTemperature(t.TemperatureC.Value) : N, t?.BatteryMv.HasValue == true ? CommentTelemetry.FormatBattery(t.BatteryMv.Value) : N, Pos(s) };
        }

        private static string Plain(string c) { var sb = new StringBuilder(); foreach (char ch in c) sb.Append(ch < 32 || ch == 127 ? '·' : ch); return sb.ToString(); }

        /// <summary>Texto del detalle de una lectura (publico para las pruebas).</summary>
        internal static string DetailOf(TrackSample s)
        {
            string N = "—", nl = Environment.NewLine; var sb = new StringBuilder();
            sb.Append("Recepción: ").Append(s.Utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(" UTC · ").Append(s.Origin == "log" ? "log de Dire Wolf" : s.Origin == "live" ? "recibida en vivo" : "historial local").Append(nl);
            sb.Append("— Posición —").Append(nl).Append("Latitud, longitud: ").Append(Pos(s)).Append(nl);
            sb.Append("Altitud (campo de posición): ").Append(s.AltitudeM.HasValue ? CommentTelemetry.FormatAltitude(s.AltitudeM.Value) : N).Append(nl);
            sb.Append("Velocidad: ").Append(s.SpeedKnots.HasValue ? Math.Round(s.SpeedKnots.Value).ToString(CultureInfo.InvariantCulture) + " kt (" + Math.Round(s.SpeedKnots.Value * 1.852).ToString(CultureInfo.InvariantCulture) + " km/h)" : N).Append("   Rumbo: ").Append(s.CourseDeg.HasValue ? Math.Round(s.CourseDeg.Value).ToString(CultureInfo.InvariantCulture) + "°" : N).Append(nl);
            var t = CommentTelemetry.Parse(s.Comment);
            if (t == null) sb.Append("— Telemetría —").Append(nl).Append("El comentario no trae campos de telemetría (Alt, Vs, Ti, Bat).").Append(nl);
            else
            {
                sb.Append("— Telemetría del comentario —").Append(nl);
                sb.Append("Altitud: ").Append(t.AltitudeM.HasValue ? CommentTelemetry.FormatAltitude(t.AltitudeM.Value) : N).Append("   Vel. vertical: ").Append(t.VerticalSpeedMs.HasValue ? CommentTelemetry.FormatVerticalSpeed(t.VerticalSpeedMs.Value) : N).Append(nl);
                sb.Append("Temperatura: ").Append(t.TemperatureC.HasValue ? CommentTelemetry.FormatTemperature(t.TemperatureC.Value) : N).Append("   Batería: ").Append(t.BatteryMv.HasValue ? CommentTelemetry.FormatBattery(t.BatteryMv.Value) : N).Append(nl);
                if (t.DeviceTime != null) sb.Append("Hora escrita por el equipo: ").Append(t.DeviceTime).Append(nl);
                if (t.RawP != null) sb.Append("— Datos brutos (significado sin verificar) —").Append(nl).Append("P = ").Append(t.RawP).Append("   S = ").Append(t.RawS).Append("   C = ").Append(t.RawC).Append(nl);
            }
            sb.Append("Comentario original: ").Append(s.Comment.Length == 0 ? N : Plain(s.Comment));
            return sb.ToString();
        }

        private void ShowDetail(TrackSample s) { _d.Text = s == null ? (_rows.Count == 0 ? "" : "Seleccione una lectura.") : DetailOf(s); }
    }
}
