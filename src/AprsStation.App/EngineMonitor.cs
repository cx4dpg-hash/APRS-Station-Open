using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using AprsStation.Core.AprsIs;
using AprsStation.Runtime;

namespace AprsStation.App
{
    /// <summary>Paginas de la aplicacion (identificadores estables; el orden visual de la barra lateral es otro).</summary>
    internal static class Pg { public const int Summary = 0, Activity = 1, Stations = 2, Alerts = 3, Messages = 4, TxLegacy = 5, Tx = 6, Monitor = 7, Logbook = 8; }

    /// <summary>Vocabulario unico de diagnostico (color + palabra, para no depender solo del color): un servicio en marcha NO es lo mismo que actividad reciente, una advertencia, un fallo, una prueba no realizada o una operacion
    /// bloqueada por proteccion. La ausencia de trafico NO es una averia: se muestra como neutral («sin actividad reciente»).</summary>
    internal enum DiagKind { Off, Running, Recent, Warning, Failure, NotTested, Blocked }

    internal static class Diag
    {
        public static Color Led(DiagKind k) { switch (k) { case DiagKind.Running: return T.Ok; case DiagKind.Recent: return T.Info; case DiagKind.Warning: return T.Warn; case DiagKind.Failure: return T.Bad; case DiagKind.Blocked: return T.Block; case DiagKind.NotTested: return T.Muted; default: return T.Off; } }
        public static string Word(DiagKind k) { switch (k) { case DiagKind.Running: return "En marcha"; case DiagKind.Recent: return "Actividad reciente"; case DiagKind.Warning: return "Advertencia"; case DiagKind.Failure: return "Fallo"; case DiagKind.Blocked: return "Operación bloqueada"; case DiagKind.NotTested: return "Prueba no realizada"; default: return "Inactivo"; } }
        /// <summary>Nivel RX segun el medidor: la saturacion (o pico cerca de 0 dBFS) es advertencia; un nivel normal o bajo NO lo es (la ausencia de señal no es avería).</summary>
        public static DiagKind RxLevel(bool ok, double peakDb, bool saturated) { return !ok ? DiagKind.NotTested : saturated ? DiagKind.Warning : peakDb >= -3.0 ? DiagKind.Warning : DiagKind.Running; }
        public static string RxLevelText(bool ok, double peakDb, bool saturated) { return !ok ? "sin datos" : saturated ? "saturación: el audio llega al límite (baje el nivel de entrada)" : peakDb >= -3.0 ? "pico muy cerca del límite (" + T.Db(peakDb) + " dBFS)" : "normal"; }
    }

    /// <summary>FUENTE UNICA de estado de los indicadores operativos: el Resumen, la barra inferior y el Monitor del Motor leen de aqui (a partir de la misma instantanea), de modo que nunca se contradicen.</summary>
    internal static class EngineStatus
    {
        public struct Ind { public Color Led; public string Short, Value; }

        public static Ind Motor(RxSnapshot s, bool busy = false)
        {
            string eng = !s.Running ? "Detenido" : s.EngineState == "Running" ? "En marcha" : s.EngineState;
            return new Ind { Led = !s.Running ? T.Off : s.EngineState == "Running" ? T.Ok : T.Warn, Short = eng, Value = eng + (s.Callsign.Length > 0 ? " · " + s.Callsign : "") };
        }

        public static Ind Audio(RxSnapshot s)
        {
            if (s.KissMode) return new Ind { Led = !s.Running ? T.Off : MainForm.KissLed(s), Short = !s.Running ? "Detenido" : s.Kiss != null && s.Kiss.State == AprsStation.Core.Kiss.KissState.Connected ? "TNC conectado" : "TNC sin enlace", Value = !s.Running ? "Detenido" : MainForm.KissText(s) };
            bool audioBad = s.Running && !s.AudioRunning && (s.AudioSource.StartsWith("Puente") || s.AudioSource.StartsWith("Dire Wolf"));
            bool recovering = s.Running && (s.AudioHealth.StartsWith("Recuperando") || s.AudioHealth.StartsWith("Iniciando"));
            return new Ind { Led = !s.Running ? T.Off : recovering ? T.Warn : audioBad ? T.Bad : T.Ok, Short = !s.Running ? "Detenido" : recovering ? "Recuperando" : audioBad ? "Sin captura" : "Captura", Value = MainForm.AudioText(s) };
        }

        public static Ind DireWolf(RxSnapshot s)
        {
            if (s.KissMode) return new Ind { Led = T.Off, Short = "No se usa", Value = s.Running ? "No se usa (fuente TNC KISS)" : "—" };
            return new Ind { Led = !s.Running ? T.Off : s.DwRunning ? T.Ok : T.Warn, Short = !s.Running ? "Detenido" : s.DwRunning ? "En marcha" : "Parado",
                Value = !s.Running ? "Detenido" : (s.DwRunning ? "En marcha (pid " + s.DwPid + ")" : "Parado") + " · " + s.DwFrames + " tramas" + (s.DwInvalid > 0 ? " · " + s.DwInvalid + " inválidas" : "") + (s.DwLaunches > 1 ? " · reinicios " + (s.DwLaunches - 1) : "") };
        }

        public static Ind AprsIs(RxSnapshot s)
        {
            if (!s.IsEnabled) return new Ind { Led = T.Off, Short = "Desactivado", Value = s.Running ? "Desactivado (solo recepción local)" : "—" };
            var i = s.Is; Color c = i == null ? T.Off : i.State == AprsIsState.Connected ? T.Ok : i.State == AprsIsState.Failed ? T.Bad : T.Warn;
            string v = i == null ? "—" : i.State == AprsIsState.Connected ? "Conectado · " + (i.Login == AprsIsLogin.Verified ? "verificado" : "sin verificar") + " · " + (i.ServerName ?? i.Server)
                : i.State == AprsIsState.Backoff ? "Reconectando (" + (i.LastError ?? "sesión perdida") + ")" : i.State == AprsIsState.Failed ? "Fallo: " + (i.LastError ?? "") : i.State.ToString();
            string sh = i == null ? "—" : i.State == AprsIsState.Connected ? "Conectado" : i.State == AprsIsState.Backoff ? "Reconectando" : i.State == AprsIsState.Failed ? "Fallo" : i.State.ToString();
            return new Ind { Led = c, Short = s.Running ? sh : "—", Value = v };
        }

        public static Ind Tx(RxSnapshot s)
        {
            bool on = s.TxState is "Enabled" or "Transmitting";
            string v = !on ? (s.TxState == "Blocked" ? "BLOQUEADA por protección tras un fallo (operación bloqueada; el fallo se informa aparte)" : "Deshabilitada") + " · " + s.AudioOpens + " salidas de audio y " + s.PttOpens + " PTT abiertos" : (s.TxState == "Transmitting" ? "TRANSMITIENDO" : "Habilitada") + (s.TxQueued > 0 ? " · " + s.TxQueued + " en cola: " + (s.TxWait ?? "esperando su turno") : "");
            string sh = !s.Running ? "Detenida" : s.TxState == "Transmitting" ? "▶ TRANSMITIENDO" : s.TxState == "Enabled" ? (s.TxQueued > 0 ? "Habilitada · cola " + s.TxQueued : "Habilitada · lista") : s.TxState == "Blocked" ? "BLOQUEADA" : "Apagada";
            return new Ind { Led = !s.Running ? T.Off : on ? (s.TxState == "Transmitting" ? T.Bad : s.TxQueued > 0 ? T.Warn : T.Ok) : s.TxState == "Blocked" ? T.Block : T.Warn, Short = sh, Value = v };
        }

        public static Ind Channel(RxSnapshot s)
        {
            string det = s.DetectorState == "Clear" ? "Libre" : s.DetectorState == "Busy" ? "Ocupado" : "Desconocido";
            return new Ind { Led = !s.Running ? T.Off : T.Muted, Short = det, Value = !s.Running ? "—" : det + " · canal no confirmado" };
        }
    }

    /// <summary>Indicadores operativos esenciales de la barra inferior. Cada uno es pulsable y lleva a la pantalla con su detalle.</summary>
    internal sealed class StatusChips : Control
    {
        public sealed class Chip { public Color Led; public string Label = "", Text = "", Tip = ""; public int Page; internal Rectangle Rect; }
        private List<Chip> _chips = new List<Chip>(); private readonly ToolTip _tip = new ToolTip(); private int _hot = -1;
        public Action<int> Navigate;
        public IReadOnlyList<Chip> Chips => _chips;
        public StatusChips() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = T.Head; Cursor = Cursors.Hand; }

        public void Set(List<Chip> chips)
        {
            bool same = chips.Count == _chips.Count; for (int i = 0; same && i < chips.Count; i++) same = chips[i].Led == _chips[i].Led && chips[i].Text == _chips[i].Text && chips[i].Label == _chips[i].Label;
            if (same) return; _chips = chips; Width = Measure(); Invalidate();
        }
        public int Measure() { int w = T.S(8); foreach (var c in _chips) w += TextRenderer.MeasureText(c.Label + " " + c.Text, T.Small).Width + T.S(34); return w; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Head); int x = T.S(8);
            for (int i = 0; i < _chips.Count; i++)
            {
                var c = _chips[i]; int tw = TextRenderer.MeasureText(c.Label + " " + c.Text, T.Small).Width, w = tw + T.S(26); c.Rect = new Rectangle(x, 0, w, Height);
                if (i == _hot) using (var b = new SolidBrush(T.Sel)) g.FillRectangle(b, c.Rect);
                using (var b = new SolidBrush(c.Led)) g.FillEllipse(b, x + T.S(6), (Height - T.S(8)) / 2, T.S(8), T.S(8));
                using (var b = new SolidBrush(T.Muted)) g.DrawString(c.Label, T.Small, b, new RectangleF(x + T.S(18), 0, w, Height), T.Fmt());
                int lw = TextRenderer.MeasureText(c.Label + " ", T.Small).Width;
                using (var b = new SolidBrush(T.Text)) g.DrawString(c.Text, T.Small, b, new RectangleF(x + T.S(18) + lw - T.S(4), 0, w, Height), T.Fmt());
                x += w + T.S(8);
            }
        }
        private int At(Point p) { for (int i = 0; i < _chips.Count; i++) if (_chips[i].Rect.Contains(p)) return i; return -1; }
        protected override void OnMouseMove(MouseEventArgs e) { int h = At(e.Location); if (h != _hot) { _hot = h; Invalidate(); _tip.SetToolTip(this, h >= 0 ? _chips[h].Tip : ""); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e) { int h = At(e.Location); if (h >= 0 && Navigate != null) Navigate(_chips[h].Page); base.OnMouseClick(e); }
    }

    /// <summary>Monitor del Motor: todos los diagnosticos del motor en una sola pantalla, agrupados por seccion (solo lectura; se alimenta de la misma instantanea que el resto de la interfaz).</summary>
    internal sealed class MonitorView : Control
    {
        public sealed class Section { public string Title = ""; public List<StatusGrid.Row> Rows = new List<StatusGrid.Row>(); public int Target = -1; }
        private List<Section> _secs = new List<Section>(); private int _scroll, _total;
        public Action<int> Navigate; private readonly List<(Rectangle R, int Page)> _links = new List<(Rectangle, int)>();
        public IReadOnlyList<Section> Sections => _secs;
        public MonitorView() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = T.Panel; }

        public void SetSections(List<Section> secs)
        {
            bool same = secs.Count == _secs.Count;
            for (int i = 0; same && i < secs.Count; i++) { same = secs[i].Title == _secs[i].Title && secs[i].Rows.Count == _secs[i].Rows.Count; for (int j = 0; same && j < secs[i].Rows.Count; j++) same = secs[i].Rows[j].Led == _secs[i].Rows[j].Led && secs[i].Rows[j].Label == _secs[i].Rows[j].Label && secs[i].Rows[j].Value == _secs[i].Rows[j].Value; }
            if (same) return; _secs = secs; Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e) { int max = Math.Max(0, _total - Height); int n = Math.Max(0, Math.Min(max, _scroll - Math.Sign(e.Delta) * T.S(40))); if (n != _scroll) { _scroll = n; Invalidate(); } base.OnMouseWheel(e); }
        protected override void OnMouseClick(MouseEventArgs e) { foreach (var l in _links) if (l.R.Contains(e.Location) && Navigate != null) { Navigate(l.Page); return; } base.OnMouseClick(e); }
        protected override void OnMouseMove(MouseEventArgs e) { Cursor = _links.Any(l => l.R.Contains(e.Location)) ? Cursors.Hand : Cursors.Default; base.OnMouseMove(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel); _links.Clear();
            int m = T.S(10), colGap = T.S(14), cols = Width >= T.S(980) ? 2 : 1, cw = (Width - 2 * m - (cols - 1) * colGap) / cols, rh = T.S(28), hh = T.S(30), labelW = Math.Min(T.S(190), cw * 2 / 5);
            var colY = new int[cols]; for (int i = 0; i < cols; i++) colY[i] = m - _scroll;
            foreach (var s in _secs)
            {
                int c = 0; for (int i = 1; i < cols; i++) if (colY[i] < colY[c]) c = i;      // la columna mas corta
                int x = m + c * (cw + colGap), y = colY[c];
                using (var b = new SolidBrush(T.Head)) g.FillRectangle(b, x, y, cw, hh);
                using (var b = new SolidBrush(T.Accent)) g.FillRectangle(b, x + T.S(8), y + (hh - T.S(8)) / 2, T.S(3), T.S(8));
                using (var b = new SolidBrush(T.Text)) g.DrawString(s.Title.ToUpperInvariant(), T.SmallB, b, new RectangleF(x + T.S(18), y, cw / 2f, hh), T.Fmt());
                if (s.Target >= 0) { using (var b = new SolidBrush(T.Accent)) g.DrawString("Ver detalle ›", T.Small, b, new RectangleF(x + cw / 2f, y, cw / 2f - T.S(10), hh), T.Fmt(StringAlignment.Far)); _links.Add((new Rectangle(x, y, cw, hh), s.Target)); }
                y += hh;
                int vw = cw - labelW - T.S(20); var fl = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.Left | TextFormatFlags.EndEllipsis;
                for (int i = 0; i < s.Rows.Count; i++)
                {
                    var r = s.Rows[i]; int th = TextRenderer.MeasureText(r.Value, T.Ui, new Size(vw, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height, lines0 = Math.Max(1, (th + T.Ui.Height - 1) / Math.Max(1, T.Ui.Height)), lines = Math.Min(5, lines0 >= 3 ? lines0 + 1 : lines0), rr = Math.Max(rh, lines * T.Ui.Height + T.S(10));      // margen de una linea en valores largos: DrawText puede partir distinto de MeasureText      // los valores largos pasan a 2 o 3 lineas: nada importante queda cortado
                    using (var p = new Pen(Color.FromArgb(0x3A, 0x3A, 0x3A))) g.DrawLine(p, x + T.S(8), y, x + cw - T.S(8), y);
                    using (var b = new SolidBrush(r.Led)) g.FillEllipse(b, x + T.S(12), y + (rh - T.S(9)) / 2, T.S(9), T.S(9));
                    TextRenderer.DrawText(g, r.Label, T.Small, new Rectangle(x + T.S(30), y, labelW - T.S(22), rh), T.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.Left);
                    TextRenderer.DrawText(g, r.Value, T.Ui, lines == 1 ? new Rectangle(x + labelW + T.S(8), y, vw, rr) : new Rectangle(x + labelW + T.S(8), y + T.S(5), vw, rr - T.S(6)), T.Text, lines == 1 ? fl | TextFormatFlags.VerticalCenter : fl);
                    y += rr;
                }
                colY[c] = y + T.S(12);
            }
            _total = colY.Max() + _scroll + m;
        }
    }
}

