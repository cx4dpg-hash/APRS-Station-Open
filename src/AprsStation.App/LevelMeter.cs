using System;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace AprsStation.App
{
    /// <summary>Como se alimentan los vumetros desde sus fuentes (una sola vez, para TODAS las pantallas).</summary>
    internal static class MeterFeed
    {
        /// <summary>TX: la fuente comun del motor (<c>TxLevelMonitor</c>). Activo mientras suena el audio y, al terminar o cancelar, con el nivel de lo entregado; sin transmision, «inactivo».</summary>
        public static void Tx(LevelMeter m, AprsStation.Core.Tx.AudioMeterSnapshot snap, DateTime now)
        {
            var st = snap.State; var playing = st == AprsStation.Core.Tx.TxAudioState.Playing;
            AprsStation.Core.Tx.PcmLevel? lv = playing ? snap.Live : (st == AprsStation.Core.Tx.TxAudioState.Finished || st == AprsStation.Core.Tx.TxAudioState.Cancelled) ? snap.Delivered : null;
            AprsStation.Core.Tx.PcmLevel? sat = playing ? snap.Delivered : lv;                    // la saturacion es del bloque ENTREGADO completo, no solo de la ventana
            Color col = playing ? T.Warn : st == AprsStation.Core.Tx.TxAudioState.Finished ? T.Ok : st == AprsStation.Core.Tx.TxAudioState.Error ? T.Bad : st == AprsStation.Core.Tx.TxAudioState.Cancelled ? T.Warn : T.Muted;
            string txt = playing ? "reproduciendo" : st == AprsStation.Core.Tx.TxAudioState.Finished ? "finalizado" : st == AprsStation.Core.Tx.TxAudioState.Cancelled ? "cancelado" : st == AprsStation.Core.Tx.TxAudioState.Error ? "error" : "inactivo";
            m.SetLevels(lv.HasValue, lv.HasValue ? lv.Value.PeakDb : -120, lv.HasValue ? lv.Value.RmsDb : -120, sat.HasValue && sat.Value.Clipped, sat.HasValue && sat.Value.NearClip, txt, col, now);
        }

        /// <summary>RX: lectura del puente ASIO (solo lectura). null = sin datos (motor detenido, sin puente o audio que no pasa por el puente).</summary>
        public static void Rx(LevelMeter m, RxLevelSample rx, string noDataText, DateTime now)
        {
            if (rx == null) m.SetLevels(false, -120, -120, false, false, noDataText, T.Muted, now);
            else m.SetLevels(rx.Live, rx.PeakDb, rx.RmsDb, rx.Saturated, rx.PeakDb >= -3.0, rx.Live ? "en vivo (XR18, canal ASIO)" : "sin actividad reciente", rx.Live ? T.Ok : T.Muted, now);
        }
    }

    /// <summary>Lectura de nivel RX que entrega la aplicacion (de la memoria compartida del puente ASIO, solo lectura). Pico y RMS en dBFS.</summary>
    public sealed record RxLevelSample(bool Live, double PeakDb, double RmsDb, bool Saturated);

    /// <summary>EL vumetro de la aplicacion (RX y TX, en la pantalla principal y en «Radio y PTT»): escala −60…0 dBFS, barra RMS con caida suave (verde / ambar desde −12 / roja desde −3), marca de pico
    /// instantaneo y marca de pico RETENIDO 2 s, lecturas numericas de pico y RMS, indicador de actividad (punto), aviso de saturacion digital y estado en texto. Solo dibuja lo que se le da: no mide nada.
    /// La fuente la pone cada pantalla (RX: memoria compartida del puente; TX: <c>TxLevelMonitor</c>, escrito por el sumidero de la transmision real y de las pruebas).</summary>
    internal sealed class LevelMeter : Control
    {
        private const double Min = -60, Tau = 0.4;
        private double _peak = -120, _rms = -120, _bar = -120, _pk = -120, _hold = -120, _rmsPow; private DateTime _holdUntil = DateTime.MinValue, _last = DateTime.UtcNow;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Title { get; set; } = "";
        private bool _compact, _holdLast; private double _burstPeak = -120, _lastPeakShown = -120; private bool _wasActive;
        /// <summary>Con <c>true</c>, al terminar la señal la barra se atenua y se conserva la lectura del pico de la ultima emision con el rotulo «Último pico» (la señal en vivo la reemplaza de inmediato).</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool HoldLast { get { return _holdLast; } set { _holdLast = value; Invalidate(); } }
        public bool ShowingLastPeak { get { return _holdLast && !Active && _lastPeakShown > -119; } }
        public double LastPeakDb { get { return _lastPeakShown; } }
        /// <summary>Modo compacto del Resumen: titulo, barra y lecturas en una sola fila corta (la misma escala, zonas y marcas de pico).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool Compact { get { return _compact; } set { _compact = value; MinimumSize = value ? new Size(T.S(180), T.S(32)) : new Size(T.S(260), T.S(78)); Height = value ? T.S(32) : T.S(78); Invalidate(); } }
        private bool _mini;
        /// <summary>Modo mini de la barra superior: rotulo, barra y una lectura corta (pico en dBFS) en una sola fila de poco alto. La misma escala y zonas; el detalle esta en el Monitor del motor.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool Mini { get { return _mini; } set { _mini = value; if (value) { MinimumSize = new Size(T.S(88), T.S(24)); Height = T.S(26); } Invalidate(); } }
        public bool Active { get; private set; }
        public bool Clipped { get; private set; }
        public bool NearClip { get; private set; }
        public string StateText { get; private set; } = "";
        public Color StateColor { get; private set; } = T.Muted;
        /// <summary>Ultimas lecturas recibidas (sin suavizar).</summary>
        public double PeakDb { get { return _peak; } }
        public double RmsDb { get { return _rms; } }
        /// <summary>Lo que se MUESTRA: pico retenido y RMS con integracion corta.</summary>
        public double HoldDb { get { return _hold; } }
        public double ShownRmsDb { get { return _rmsPow > 0 ? 10 * Math.Log10(_rmsPow) : -120; } }

        public LevelMeter()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Font = T.Small; Height = T.S(78); MinimumSize = new Size(T.S(260), T.S(78)); BackColor = T.Panel;
        }

        /// <summary>Actualiza las lecturas. <paramref name="active"/> = hay una señal que mostrar; sin ella la barra queda vacia y las lecturas en «--».</summary>
        public void SetLevels(bool active, double peakDb, double rmsDb, bool clipped, bool nearClip, string state, Color stateColor, DateTime now)
        {
            double dt = Math.Max(0, Math.Min(0.5, (now - _last).TotalSeconds)); _last = now;
            if (active) { if (!_wasActive) _burstPeak = -120; _burstPeak = Math.Max(_burstPeak, peakDb); }
            else if (_wasActive && _burstPeak > -119) _lastPeakShown = _burstPeak;
            _wasActive = active;
            Active = active; Clipped = active && clipped; NearClip = active && nearClip; StateText = state; StateColor = stateColor;
            if (!active) { _peak = _rms = _bar = _pk = _hold = -120; _holdUntil = DateTime.MinValue; _rmsPow = 0; }
            else
            {
                _peak = peakDb; _rms = rmsDb;
                _bar = rmsDb >= _bar ? rmsDb : Math.Max(rmsDb, _bar - 40 * dt);
                _pk = peakDb >= _pk ? peakDb : Math.Max(peakDb, _pk - 40 * dt);
                if (peakDb >= _hold) { _hold = peakDb; _holdUntil = now.AddSeconds(2); } else if (now > _holdUntil) _hold = Math.Max(peakDb, _hold - 15 * dt);
                double p = Math.Pow(10, rmsDb / 10.0); _rmsPow = _rmsPow <= 0 ? p : _rmsPow + (p - _rmsPow) * (1 - Math.Exp(-dt / Tau));
            }
            Invalidate();
        }

        /// <summary>Texto de las lecturas, tal como se dibuja (para pruebas y accesibilidad).</summary>
        public string Description()
        {
            return (Title.Length > 0 ? Title + ": " : "") + (Active ? "Pico " + Db(_hold) + " dBFS · RMS " + Db(ShownRmsDb) + " dBFS" : "Pico -- dBFS · RMS -- dBFS") + " · " + StateText + (Clipped ? " · SATURACIÓN DIGITAL" : NearClip ? " · cerca de saturación" : "");
        }

        private static string Db(double v) { return v <= -119 ? "−∞" : v.ToString("0.0", CultureInfo.CurrentCulture).Replace("-", "−"); }
        private float X(double db, int x0, int w) { return x0 + (float)((Math.Max(Min, Math.Min(0, db)) - Min) / -Min * w); }

        private void PaintCompact(Graphics g)
        {
            int tw = T.S(30), rw = Math.Min(T.S(190), Math.Max(T.S(110), Width / 3)), x0 = tw, w = Math.Max(T.S(40), Width - tw - rw - T.S(8)), h = T.S(16), y = (Height - h) / 2;
            using (var b = new SolidBrush(T.Muted)) g.DrawString(Title, T.UiB, b, new RectangleF(T.S(2), 0, tw, Height), T.Fmt());
            using (var b = new SolidBrush(T.Track)) g.FillRectangle(b, x0, y, w, h);
            if (Active && _bar > Min)
            {
                float xv = X(_bar, x0, w);
                foreach (var z in new[] { (A: Min, B: -12.0, C: T.Ok), (A: -12.0, B: -3.0, C: T.Warn), (A: -3.0, B: 0.0, C: T.Bad) })
                { float a = X(z.A, x0, w), bb = Math.Min(X(z.B, x0, w), xv); if (bb > a) using (var br = new SolidBrush(z.C)) g.FillRectangle(br, a, y, bb - a, h); }
                if (_hold > Min) using (var p = new Pen(Clipped ? T.Bad : T.Text, 2)) { float xh = X(_hold, x0, w); g.DrawLine(p, xh, y - 2, xh, y + h + 2); }
            }
            using (var p = new Pen(T.Line)) g.DrawRectangle(p, x0, y, w, h);
            if (ShowingLastPeak)
            {      // sin emision: barra atenuada hasta el pico de la ultima emision y lectura rotulada «Último pico»
                float xl = X(_lastPeakShown, x0, w), x00 = X(Min, x0, w);
                using (var br = new SolidBrush(Color.FromArgb(70, T.Muted))) g.FillRectangle(br, x00, y, Math.Max(0, xl - x00), h);
                using (var p = new Pen(Color.FromArgb(150, T.Muted), 2)) g.DrawLine(p, xl, y - 2, xl, y + h + 2);
                using (var p = new Pen(T.Line)) g.DrawRectangle(p, x0, y, w, h);
                int rx2 = x0 + w + T.S(8);
                using (var b = new SolidBrush(T.Muted)) g.DrawString("Último pico " + Db(_lastPeakShown) + " dBFS", T.Ui, b, new RectangleF(rx2, 0, rw, Height / 2f + T.S(1)), T.Fmt());
                using (var b = new SolidBrush(T.Muted)) g.DrawString("inactivo", T.Small, b, new RectangleF(rx2, Height / 2f - T.S(1), rw, Height / 2f), T.Fmt());
                return;
            }
            string val = Active ? Db(_hold) + " dBFS" : "-- dBFS"; int rx = x0 + w + T.S(8);
            using (var b = new SolidBrush(Active ? T.Text : T.Muted)) g.DrawString(val, T.Ui, b, new RectangleF(rx, 0, rw, Height / 2f + T.S(1)), T.Fmt());
            using (var b = new SolidBrush(Clipped ? T.Bad : StateColor)) g.DrawString(Clipped ? "SATURACIÓN" : NearClip ? "cerca de saturar" : StateText, T.Small, b, new RectangleF(rx, Height / 2f - T.S(1), rw, Height / 2f), T.Fmt());
        }

        private void PaintMini(Graphics g)
        {
            int tw = T.S(22), rw = T.S(42), x0 = tw, w = Math.Max(T.S(24), Width - tw - rw - T.S(4)), h = T.S(12), y = (Height - h) / 2;
            using (var b = new SolidBrush(T.Muted)) g.DrawString(Title, T.SmallB, b, new RectangleF(T.S(1), 0, tw, Height), T.Fmt());
            using (var b = new SolidBrush(T.Track)) g.FillRectangle(b, x0, y, w, h);
            if (Active && _bar > Min)
            {
                float xv = X(_bar, x0, w);
                foreach (var z in new[] { (A: Min, B: -12.0, C: T.Ok), (A: -12.0, B: -3.0, C: T.Warn), (A: -3.0, B: 0.0, C: T.Bad) })
                { float a = X(z.A, x0, w), bb = Math.Min(X(z.B, x0, w), xv); if (bb > a) using (var br = new SolidBrush(z.C)) g.FillRectangle(br, a, y, bb - a, h); }
                if (_hold > Min) using (var p = new Pen(Clipped ? T.Bad : T.Text, 2)) { float xh = X(_hold, x0, w); g.DrawLine(p, xh, y - 2, xh, y + h + 2); }
            }
            else if (ShowingLastPeak)
            {
                float xl = X(_lastPeakShown, x0, w), x00 = X(Min, x0, w);
                using (var br = new SolidBrush(Color.FromArgb(70, T.Muted))) g.FillRectangle(br, x00, y, Math.Max(0, xl - x00), h);
            }
            using (var p = new Pen(T.Line)) g.DrawRectangle(p, x0, y, w, h);
            string val = Active ? Db(_hold) : ShowingLastPeak ? Db(_lastPeakShown) : "--"; bool dim = !Active;
            using (var b = new SolidBrush(Clipped ? T.Bad : dim ? T.Muted : T.Text)) g.DrawString(val, T.Small, b, new RectangleF(x0 + w + T.S(4), 0, rw, Height), T.Fmt());
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(BackColor);
            if (_mini) { PaintMini(g); return; }
            if (_compact) { PaintCompact(g); return; }
            int pad = T.S(2), x0 = pad, w = Math.Max(T.S(40), Width - 2 * pad), y = T.S(4), h = T.S(18);
            using (var b = new SolidBrush(T.Track)) g.FillRectangle(b, x0, y, w, h);
            if (Active && _bar > Min)
            {
                float xv = X(_bar, x0, w);
                var zones = new[] { new { A = Min, B = -12.0, C = T.Ok }, new { A = -12.0, B = -3.0, C = T.Warn }, new { A = -3.0, B = 0.0, C = T.Bad } };
                foreach (var z in zones)
                {
                    float a = X(z.A, x0, w), bb = Math.Min(X(z.B, x0, w), xv); if (bb > a) using (var br = new SolidBrush(z.C)) g.FillRectangle(br, a, y, bb - a, h);
                }
                using (var p = new Pen(Color.White, 2)) { float xp = X(_pk, x0, w); g.DrawLine(p, xp, y, xp, y + h); }
                if (_hold > Min) using (var p = new Pen(Clipped ? T.Bad : T.Text, 2)) { float xh = X(_hold, x0, w); g.DrawLine(p, xh, y - 2, xh, y + h + 2); }
            }
            using (var p = new Pen(T.Line)) g.DrawRectangle(p, x0, y, w, h);
            for (int db = -60; db <= 0; db += 10)
            {
                float x = X(db, x0, w);
                using (var p = new Pen(T.Line)) g.DrawLine(p, x, y + h, x, y + h + T.S(3));
                using (var b = new SolidBrush(T.Muted)) g.DrawString(db == 0 ? "0" : db.ToString(CultureInfo.InvariantCulture).Replace("-", "−"), T.Small, b, new RectangleF(db == -60 ? x : db == 0 ? x - T.S(32) : x - T.S(16), y + h + T.S(3), T.S(32), T.S(14)), T.Fmt(db == -60 ? StringAlignment.Near : db == 0 ? StringAlignment.Far : StringAlignment.Center));
            }
            int ty = y + h + T.S(20), dot = T.S(8);
            using (var b = new SolidBrush(Active ? StateColor : T.Off)) g.FillEllipse(b, x0 + T.S(1), ty + (T.S(18) - dot) / 2f, dot, dot);               // indicador de actividad
            using (var b = new SolidBrush(Active ? T.Text : T.Muted)) g.DrawString(Active ? "Pico " + Db(_hold) + " dBFS  ·  RMS " + Db(ShownRmsDb) + " dBFS" : "Pico -- dBFS  ·  RMS -- dBFS", T.Small, b, new RectangleF(x0 + dot + T.S(6), ty, w * 0.62f, T.S(18)), T.Fmt());
            using (var b = new SolidBrush(StateColor)) g.DrawString(StateText, T.SmallB, b, new RectangleF(x0 + w * 0.55f, ty, w * 0.45f, T.S(18)), T.Fmt(StringAlignment.Far));
            string warn = Clipped ? "SATURACIÓN DIGITAL: muestras en escala completa" : NearClip ? "Aviso: pico muy cerca de la saturación" : "";
            if (warn.Length > 0) using (var b = new SolidBrush(Clipped ? T.Bad : T.Warn)) g.DrawString(warn, T.SmallB, b, new RectangleF(x0, ty + T.S(18), w, T.S(16)), T.Fmt());
        }
    }
}
