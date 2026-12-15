using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using AprsStation.Runtime;

namespace AprsStation.App
{
    /// <summary>Configuracion › Diagnostico: una lectura del funcionamiento de la estacion con indicadores que los datos EXISTENTES justifican: estado del motor, de Dire Wolf, de la entrada de audio y de APRS-IS; niveles de audio RX y TX
    /// (los vumetros de siempre); actividad RF en paquetes por minuto; reenvios RF→APRS-IS por resultado; almacenamiento y alertas. NO muestra RSSI, SNR, potencia RF ni ocupacion de canal: la aplicacion no los mide y no se inventan. El diagnostico tecnico completo sigue
    /// disponible bajo demanda (Diagnóstico avanzado).</summary>
    internal sealed class DiagnosticsForm : SettingsPanelForm
    {
        private readonly Func<RxSnapshot> _snap; private readonly Func<(bool Ok, bool Live, double Peak, double Rms)> _rx; private readonly Func<AprsStation.Core.Tx.AudioMeterSnapshot> _tx; private readonly Func<(int Err, int Warn)> _alerts;
        private readonly System.Windows.Forms.Timer _t = new System.Windows.Forms.Timer { Interval = 1000 };
        internal readonly LevelMeter RxMeter = new LevelMeter { Size = new Size(T.S(500), T.S(54)) }, TxMeter = new LevelMeter { Size = new Size(T.S(500), T.S(54)) };
        private readonly List<(string Name, StateDot Dot, Label Value)> _rows = new List<(string, StateDot, Label)>(); private readonly Spark _spark = new Spark { Size = new Size(SettingsUi.Width, T.S(100)) };
        private readonly UsageBar _store = new UsageBar { Size = new Size(SettingsUi.Width, T.S(10)) }; private readonly GateBar _gateBar = new GateBar { Size = new Size(SettingsUi.Width, T.S(12)) };
        private readonly Label _rf = SettingsUi.Hint("", false), _gateTxt = SettingsUi.Hint("", false), _storeTxt = SettingsUi.Hint("", false), _note;
        private readonly List<long> _rfHist = new List<long>(); private readonly List<DateTime> _rfAt = new List<DateTime>();
        public IReadOnlyList<string> RowTexts { get { return _rows.Select(r => r.Name + ": " + r.Value.Text).ToList(); } } public string RfText { get { return _rf.Text; } } public string GateText { get { return _gateTxt.Text; } } public string StoreText { get { return _storeTxt.Text; } } public string NoteText { get { return _note.Text; } }
        public int SparkPoints { get { return _spark.Values.Count; } }

        private static readonly string[] RowNames = { "Motor", "Dire Wolf", "Entrada de audio", "APRS-IS", "Transmisión", "Alertas activas" };

        public DiagnosticsForm(Func<RxSnapshot> snap, Func<(bool Ok, bool Live, double Peak, double Rms)> rx, Func<AprsStation.Core.Tx.AudioMeterSnapshot> tx, Func<(int Err, int Warn)> alerts, Action openMonitor) : base("Diagnóstico")
        {
            _snap = snap; _rx = rx; _tx = tx; _alerts = alerts;
            Add(SettingsUi.Header("Estado de la estación"));
            foreach (var name in RowNames) { var dot = new StateDot { Size = new Size(T.S(14), T.S(22)) }; var v = SettingsUi.Value(); v.MaximumSize = new Size(SettingsUi.Width - SettingsUi.LabelW - T.S(30), 0); Add(new SettingRow(name, dot, v)); _rows.Add((name, dot, v)); }
            var bMon = SettingsUi.Button("Diagnóstico avanzado…", 190); bMon.Click += (s, e) => openMonitor(); Add(SettingsUi.Actions(bMon));
            Add(SettingsUi.Header("Niveles de audio (dBFS)"));
            Add(new SettingRow("Recepción", RxMeter)); Add(new SettingRow("Transmisión", TxMeter));
            Add(SettingsUi.Header("Actividad RF · paquetes por minuto, últimos 30 minutos"));
            Add(_spark); Add(_rf);
            Add(SettingsUi.Header("Reenvío radio → APRS-IS"));
            Add(_gateBar); Add(_gateTxt);
            Add(SettingsUi.Header("Almacenamiento"));
            Add(_store); Add(_storeTxt);
            _note = SettingsUi.Hint("Solo se muestran valores medidos o recibidos. RSSI, SNR, potencia RF y ocupación de canal no se miden.", false); _note.Margin = new Padding(0, T.S(14), 0, 0); Add(_note);
            Shown += (s, e) => { Tick(); _t.Start(); }; _t.Tick += (s, e) => Tick();
            DarkDialog.Apply(this);
        }

        protected override void Dispose(bool disposing) { if (disposing) _t.Dispose(); base.Dispose(disposing); }

        private void Set(int i, Color led, string text) { _rows[i].Dot.Set(led); _rows[i].Value.Text = text; }

        internal void Tick()
        {
            RxSnapshot s; try { s = _snap(); } catch (Exception) { return; } var now = DateTime.UtcNow;
            Set(0, EngineStatus.Motor(s).Led, EngineStatus.Motor(s).Value); Set(1, EngineStatus.DireWolf(s).Led, EngineStatus.DireWolf(s).Value); Set(2, EngineStatus.Audio(s).Led, EngineStatus.Audio(s).Value); Set(3, EngineStatus.AprsIs(s).Led, EngineStatus.AprsIs(s).Value); Set(4, EngineStatus.Tx(s).Led, EngineStatus.Tx(s).Value);
            var al = _alerts(); Set(5, al.Err > 0 ? T.Bad : al.Warn > 0 ? T.Warn : T.Ok, al.Err + " errores · " + al.Warn + " avisos");
            try { var r = _rx(); if (!r.Ok) MeterFeed.Rx(RxMeter, null, "sin datos (sin puente de audio)", now); else MeterFeed.Rx(RxMeter, new RxLevelSample(r.Live, r.Peak, r.Rms, r.Peak >= -1.0), "", now); MeterFeed.Tx(TxMeter, _tx(), now); } catch (Exception) { }
            // actividad RF: paquetes decodificados por minuto, a partir del contador real (una muestra por segundo; se agrupan por minuto)
            if (_rfHist.Count == 0 || now - _rfAt[_rfAt.Count - 1] >= TimeSpan.FromSeconds(10)) { _rfHist.Add(s.RfPackets); _rfAt.Add(now); while (_rfAt.Count > 0 && now - _rfAt[0] > TimeSpan.FromMinutes(31)) { _rfAt.RemoveAt(0); _rfHist.RemoveAt(0); } }
            var per = new List<double>(); for (int m = 29; m >= 0; m--) { var t1 = now - TimeSpan.FromMinutes(m); var t0 = t1 - TimeSpan.FromMinutes(1); long a = Counter(t0), b = Counter(t1); per.Add(a < 0 || b < 0 ? 0 : Math.Max(0, b - a)); }
            _spark.Values = per; _spark.Invalidate(); long last5 = (long)per.Skip(25).Sum();
            _rf.Text = s.Running ? "RF decodificados en esta ejecución: " + s.RfPackets.ToString("N0", CultureInfo.CurrentCulture) + " · últimos 5 min: " + last5 + (s.DcdSeen ? " · DCD de Dire Wolf visto" : " · sin línea DCD de Dire Wolf") : "Motor detenido: sin actividad RF.";
            var g = s.Gate; _gateBar.Set(g); _gateTxt.Text = g == null ? "Sin reenvío en esta ejecución (motor detenido o iGate apagado)." : "Evaluados " + g.Evaluated + " · escritos en APRS-IS " + g.Written + " · duplicados " + g.Duplicates + " · rechazados " + g.Rejected + " · no escritos " + g.NotWritten + " · en cola " + g.Pending + (g.Undetermined > 0 ? " · sin determinar " + g.Undetermined : "") + "\nVerde: escrito · gris: duplicado · ámbar: rechazado · rojo: no escrito.";
            double mb = 0, cap = 256; try { if (!string.IsNullOrEmpty(s.DbPath) && System.IO.File.Exists(s.DbPath)) mb = new System.IO.FileInfo(s.DbPath).Length / 1048576.0; var o = AprsStation.Core.Storage.StoreOptions.FromDataDir(System.IO.Path.GetDirectoryName(s.DbPath) ?? ""); cap = o.MaxBytes / 1048576.0; } catch (Exception) { }
            var st = s.Store; _store.Set(cap > 0 ? mb / cap : 0, mb > cap * 0.9 ? T.Bad : mb > cap * 0.7 ? T.Warn : T.Ok);
            _storeTxt.Text = "Base de datos: " + mb.ToString("0.0", CultureInfo.CurrentCulture) + " MB de " + cap.ToString("0", CultureInfo.CurrentCulture) + " MB" + (s.Db != null ? " · " + s.Db.Packets.ToString("N0", CultureInfo.CurrentCulture) + " paquetes" : "") + (st != null ? "\nRegistro: " + (st.Available ? "disponible" : "no disponible") + " · en cola " + st.Queued + " · escritos " + st.Written.ToString("N0", CultureInfo.CurrentCulture) + " · descartados " + st.Dropped + " · errores " + st.Errors + (string.IsNullOrEmpty(st.LastError) ? "" : " · último: " + st.LastError) : "\nRegistro: motor detenido.");
        }

        private long Counter(DateTime at) { if (_rfAt.Count == 0) return -1; if (at < _rfAt[0]) return -1; int i = _rfAt.FindLastIndex(x => x <= at); return i < 0 ? -1 : _rfHist[i]; }

        /// <summary>Linea de actividad (paquetes por minuto) con escala propia; solo dibuja lo que se le da.</summary>
        private sealed class Spark : Control
        {
            public List<double> Values = new List<double>();
            public Spark() { DoubleBuffered = true; BackColor = T.Panel; Margin = new Padding(0, T.S(2), 0, T.S(2)); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel); int w = Width - 1, h = Height - T.S(16); if (Values.Count < 2 || w < 20 || h < 10) return; double max = Math.Max(1, Values.Max()); using (var gp = new Pen(Color.FromArgb(0x38, 0x38, 0x38))) for (int k = 1; k < 4; k++) g.DrawLine(gp, 0, h * k / 4, w, h * k / 4);
                var pts = Values.Select((v, i) => new PointF(i * (float)w / (Values.Count - 1), (float)(h - 2 - v / max * (h - 6)))).ToArray(); using (var br = new SolidBrush(Color.FromArgb(0x30, T.Ok))) { var poly = pts.Concat(new[] { new PointF(w, h), new PointF(0, h) }).ToArray(); g.FillPolygon(br, poly); }
                using (var p = new Pen(T.Ok, 1.6f)) g.DrawLines(p, pts); using (var b = new SolidBrush(T.Muted)) { g.DrawString("máx " + max.ToString("0", CultureInfo.CurrentCulture) + "/min", T.Small, b, 4, 0); g.DrawString("hace 30 min", T.Small, b, 0, h + 2); var s = "ahora"; var sz = g.MeasureString(s, T.Small); g.DrawString(s, T.Small, b, w - sz.Width, h + 2); }
            }
        }

        private sealed class GateBar : Control
        {
            private AprsStation.Core.Engine.GateCounters _g; public GateBar() { DoubleBuffered = true; BackColor = T.Panel; Margin = new Padding(0, T.S(4), 0, T.S(4)); }
            public void Set(AprsStation.Core.Engine.GateCounters g) { _g = g; Invalidate(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var gr = e.Graphics; gr.Clear(T.Panel); using (var b = new SolidBrush(T.Track)) gr.FillRectangle(b, 0, 0, Width, Height); if (_g == null || _g.Evaluated <= 0) return;
                double tot = Math.Max(1, _g.Written + _g.Duplicates + _g.Rejected + _g.NotWritten + _g.Pending + _g.Undetermined); float x = 0;
                foreach (var (v, c) in new[] { (_g.Written, T.Ok), (_g.Duplicates, T.Off), (_g.Rejected, T.Warn), (_g.NotWritten, T.Bad), (_g.Pending + _g.Undetermined, Color.FromArgb(0x90, 0x90, 0x90)) }) { float w = (float)(v / tot * (Width - 1)); if (w > 0.5f) using (var b = new SolidBrush(c)) gr.FillRectangle(b, x, 0, w, Height); x += w; }
            }
        }
    }
}
