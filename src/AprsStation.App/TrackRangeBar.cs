using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using AprsStation.Core.Position;

namespace AprsStation.App
{
    /// <summary>Selector de TRAMO de un recorrido: un eje de tiempo con una marca por posicion (color segun la procedencia: RF, APRS-IS o ambas) y dos tiradores, «desde» y «hasta». Elegir un tramo no cambia el
    /// periodo de los marcadores del mapa. Teclado: izquierda/derecha mueven el tirador activo una posicion, arriba/abajo cambian de tirador, Inicio/Fin lo llevan a los extremos.</summary>
    internal sealed class TrackRangeBar : Control
    {
        private DateTime[] _t = new DateTime[0]; private string[] _m = new string[0]; private int _from, _to, _active = 1, _drag = -1;
        public event Action Changed;
        public static readonly Color RfColor = Color.FromArgb(0x2E, 0xC4, 0xB6), IsColor = Color.FromArgb(0x3B, 0x8E, 0xEA), BothColor = Color.FromArgb(0xC0, 0x84, 0xFC);

        public TrackRangeBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true; Cursor = Cursors.Hand; Font = T.Small; BackColor = T.Panel; Height = T.S(54); AccessibleName = "Tramo del recorrido"; AccessibleRole = AccessibleRole.Slider;
        }

        public int Count { get { return _t.Length; } }
        public int From { get { return _from; } }
        public int To { get { return _to; } }
        public DateTime TimeAt(int i) { return _t[i]; }

        /// <summary>Carga las posiciones (en orden cronologico) y deja elegido todo el recorrido.</summary>
        public void SetSamples(IList<TrackSample> s)
        {
            _t = new DateTime[s.Count]; _m = new string[s.Count]; for (int i = 0; i < s.Count; i++) { _t[i] = s[i].Utc; _m[i] = s[i].Medium ?? ""; }
            _from = 0; _to = Math.Max(0, s.Count - 1); _active = 1; Invalidate();
        }

        /// <summary>Elige el tramo [from, to]; por defecto no avisa (para los cambios hechos desde el codigo).</summary>
        public void Select(int from, int to, bool raise = false)
        {
            if (_t.Length == 0) return; from = Math.Max(0, Math.Min(from, _t.Length - 1)); to = Math.Max(from, Math.Min(to, _t.Length - 1));
            if (from == _from && to == _to) return; _from = from; _to = to; Invalidate(); if (raise) RaiseChanged();
        }

        private void RaiseChanged() { var h = Changed; if (h != null) h(); }

        private int Pad { get { return T.S(10); } }
        private float X(int i)
        {
            float w = Math.Max(1, Width - 2 * Pad); if (_t.Length <= 1) return Pad + w / 2f;
            double span = (_t[_t.Length - 1] - _t[0]).TotalSeconds; if (span <= 0) return Pad + w * (i / (float)(_t.Length - 1));
            return Pad + (float)((_t[i] - _t[0]).TotalSeconds / span) * w;
        }
        private int NearestIndex(float x) { int best = 0; float bd = float.MaxValue; for (int i = 0; i < _t.Length; i++) { float d = Math.Abs(X(i) - x); if (d < bd) { bd = d; best = i; } } return best; }
        /// <summary>Posicion horizontal del tirador (para las autopruebas).</summary>
        public float ThumbX(bool to) { return X(to ? _to : _from); }
        private float AxisY { get { return T.S(18); } }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); Focus(); if (_t.Length == 0) return;
            float df = Math.Abs(e.X - X(_from)), dt = Math.Abs(e.X - X(_to)); _drag = df < dt || (df == dt && e.X < X(_from)) ? 0 : 1; _active = _drag; Capture = true; DragTo(e.X);
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (_drag >= 0) DragTo(e.X); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _drag = -1; Capture = false; }
        private void DragTo(float x)
        {
            int i = NearestIndex(x), f = _from, t = _to; if (_drag == 0) f = Math.Min(i, _to); else t = Math.Max(i, _from);
            if (f != _from || t != _to) { _from = f; _to = t; Invalidate(); RaiseChanged(); }
        }

        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || k == Keys.Home || k == Keys.End || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e); if (_t.Length == 0) return; int f = _from, t = _to;
            switch (e.KeyCode)
            {
                case Keys.Left: if (_active == 0) f = Math.Max(0, f - 1); else t = Math.Max(f, t - 1); break;
                case Keys.Right: if (_active == 0) f = Math.Min(t, f + 1); else t = Math.Min(_t.Length - 1, t + 1); break;
                case Keys.Up: case Keys.Down: _active = 1 - _active; Invalidate(); e.Handled = true; return;
                case Keys.Home: if (_active == 0) f = 0; else t = f; break;
                case Keys.End: if (_active == 0) f = t; else t = _t.Length - 1; break;
                default: return;
            }
            e.Handled = true; if (f != _from || t != _to) { _from = f; _to = t; Invalidate(); RaiseChanged(); }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        private static string Fmt(DateTime utc, bool withDate) { var l = utc.ToLocalTime(); return l.ToString(withDate ? "dd/MM HH:mm:ss" : "HH:mm:ss", CultureInfo.InvariantCulture); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel); float ay = AxisY;
            using (var p = new Pen(T.Line, T.S(2f))) g.DrawLine(p, Pad, ay, Width - Pad, ay);
            if (_t.Length == 0) { using (var b = new SolidBrush(T.Muted)) g.DrawString("Sin posiciones para elegir un tramo.", T.Small, b, new RectangleF(Pad, 0, Width - 2 * Pad, Height), T.Fmt()); return; }
            using (var p = new Pen(T.Accent, T.S(4f))) g.DrawLine(p, X(_from), ay, X(_to), ay);
            for (int i = 0; i < _t.Length; i++)
            {
                Color c = _m[i] == "RF" ? RfColor : _m[i] == "IS" ? IsColor : _m[i] == "RF+IS" ? BothColor : T.Muted; bool inside = i >= _from && i <= _to; float r = T.S(inside ? 3.2f : 2.4f);
                using (var b = new SolidBrush(inside ? c : Color.FromArgb(0x90, c))) g.FillEllipse(b, X(i) - r, ay - r, 2 * r, 2 * r);
            }
            for (int k = 0; k < 2; k++)
            {
                float x = X(k == 0 ? _from : _to), h = T.S(8), w = T.S(6); bool act = Focused && _active == k;
                var tri = k == 0 ? new[] { new PointF(x, ay + T.S(2)), new PointF(x - w, ay + T.S(2) + h), new PointF(x + w, ay + T.S(2) + h) } : new[] { new PointF(x, ay + T.S(2)), new PointF(x - w, ay + T.S(2) + h), new PointF(x + w, ay + T.S(2) + h) };
                using (var b = new SolidBrush(act ? Color.White : T.Text)) g.FillPolygon(b, tri);
                using (var p = new Pen(act ? T.Warn : T.Bg, T.S(1.2f))) g.DrawPolygon(p, tri);
            }
            bool days = (_t[_t.Length - 1].ToLocalTime().Date != _t[0].ToLocalTime().Date);
            using (var b = new SolidBrush(T.Text))
            {
                g.DrawString("Desde " + Fmt(_t[_from], days), T.Small, b, new RectangleF(Pad, ay + T.S(14), (Width - 2 * Pad) / 2f, T.S(16)), T.Fmt(StringAlignment.Near));
                g.DrawString("Hasta " + Fmt(_t[_to], days), T.Small, b, new RectangleF(Width / 2f, ay + T.S(14), Width / 2f - Pad, T.S(16)), T.Fmt(StringAlignment.Far));
            }
            if (Focused) using (var p = new Pen(T.Accent) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot }) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }
}
