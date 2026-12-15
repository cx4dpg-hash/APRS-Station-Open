// Registro › Estadisticas y Cobertura: dos vistas de solo lectura sobre lo conservado. Las estadisticas salen de la base operativa (ActivityStats); los records, de records.db (RecordScanner), que la retencion no toca.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;
using AprsStation.Runtime;

namespace AprsStation.App
{
    internal sealed class RegistryInsights : Control
    {
        public Func<string> DbPath = () => ""; public Func<OwnStationRef> Own = () => new OwnStationRef("", null, null);
        /// <summary>Periodo vigente del Registro (para el resumen) y su nombre.</summary>
        public Func<(long? From, long? To, string Text)> Period = () => (null, null, "todo el historial");
        public Action<CoverageRecord> ShowOnMap; public Action Closed;

        private readonly Panel _bar = new Panel { Dock = DockStyle.Top, BackColor = T.Panel };
        private readonly FlatBtn _bBack = new FlatBtn { Plain = true, Text = "‹ Eventos", Font = T.Small, MinW = 80 }, _bStats = new FlatBtn { Plain = true, Text = "Estadísticas", Font = T.Small, MinW = 90 }, _bCover = new FlatBtn { Plain = true, Text = "Cobertura y récords", Font = T.Small, MinW = 130 },
            _bRefresh = new FlatBtn { Plain = true, Text = "Actualizar", Font = T.Small, MinW = 80 }, _bMap = new FlatBtn { Plain = true, Text = "Ver en el mapa", Font = T.Small, MinW = 110 };
        private readonly ThemedChoice _step = new ThemedChoice { Font = T.Ui, AccessibleName = "Evolución por" };
        private readonly Label _note = new Label { Dock = DockStyle.Bottom, ForeColor = T.Muted, BackColor = T.Panel, Font = T.Small, Padding = new Padding(8, 4, 8, 4) };
        private readonly TextBox _evidence = new TextBox { Dock = DockStyle.Bottom, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = T.Head, ForeColor = T.Text, Font = T.Small, ScrollBars = ScrollBars.Vertical, AccessibleName = "Evidencia completa del récord elegido" };
        public string EvidenceText { get { return _evidence.Text; } }
        internal readonly DataGridView Summary = Ui.Grid(), Evolution = Ui.Grid(), Records = Ui.Grid(), Receivers = Ui.Grid();
        private readonly SplitContainer _statsSplit = New(), _coverSplit = New();
        private int _tab; private bool _loading, _again;
        internal ActivityReport Report; internal List<CoverageRecord> Rows = new List<CoverageRecord>();
        public bool Busy { get { return _loading; } } public string NoteText { get { return _note.Text; } } public int Tab { get { return _tab; } }

        private static SplitContainer New() { return new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, BackColor = T.Bg, SplitterWidth = 6 }; }

        public RegistryInsights()
        {
            BackColor = T.Panel; _step.SetItems(new[] { "Evolución por día", "Evolución por semana", "Evolución por mes" }); _step.SelectedIndex = 0;
            _bar.Height = T.S(40); _bar.Controls.AddRange(new Control[] { _bBack, _bStats, _bCover, _step, _bRefresh, _bMap });
            Columns(Summary, ("Concepto", 330, false), ("Cantidad", 90, false), ("Cómo se cuenta", 200, true));
            Columns(Evolution, ("Período", 170, false), ("Paquetes RF", 100, false), ("Estaciones", 90, false), ("Directos", 80, false), ("Por digi", 80, false), ("Sin determinar", 115, false), ("A APRS-IS", 90, false), ("Retransmisiones", 120, false), ("Descartes iGate", 115, false), ("Descartes digi", 115, true));
            Columns(Records, ("Récord", 175, false), ("Estación", 100, false), ("Distancia", 80, false), ("Fecha (local)", 120, false), ("Posición de esa estación", 265, false), ("Mi posición", 295, false), ("Evidencia", 170, true));
            Columns(Receivers, ("Receptor confirmado", 150, false), ("Directo (km)", 100, false), ("Vía digipeater (km)", 140, false), ("Primera", 135, false), ("Última", 135, false), ("Posición: calidad · fecha · fuente", 250, true));
            _statsSplit.Panel1.Controls.Add(Summary); _statsSplit.Panel2.Controls.Add(Evolution); _coverSplit.Panel1.Controls.Add(Records); _coverSplit.Panel2.Controls.Add(Receivers);
            foreach (var g in new[] { Summary, Evolution, Records, Receivers }) { g.Dock = DockStyle.Fill; g.ShowCellToolTips = true; Ui.DarkScroll(g); }
            Controls.Add(_statsSplit); Controls.Add(_coverSplit); _evidence.Height = T.S(112);Controls.Add(_evidence); Controls.Add(_note); Controls.Add(_bar); _statsSplit.BringToFront(); _coverSplit.BringToFront();
            _note.Height = T.S(44);
            _bBack.Click += (s, e) => Closed?.Invoke(); _bStats.Click += (s, e) => Open(0); _bCover.Click += (s, e) => Open(1); _bRefresh.Click += async (s, e) => await Reload(); _step.SelectedIndexChanged += async (s, e) => await Reload();
            _bMap.Click += (s, e) => { var r = SelectedRecord(); if (r != null) ShowOnMap?.Invoke(r); }; Records.CellDoubleClick += (s, e) => { var r = SelectedRecord(); if (e.RowIndex >= 0 && r != null) ShowOnMap?.Invoke(r); };
            // el panel inferior sigue a la fila elegida en cualquiera de las dos tablas (elegir en una suelta la otra)
            Records.SelectionChanged += (s, e) => { var r = SelectedRecord(); _bMap.Enabled = r != null; if (r != null) { Receivers.ClearSelection(); ShowEvidence(r); } else if (Receivers.SelectedRows.Count == 0) ShowEvidence(); };
            Receivers.SelectionChanged += (s, e) => { var l = SelectedReceiver(); if (l != null) { Records.ClearSelection(); ShowEvidence(l); } else if (Records.SelectedRows.Count == 0) ShowEvidence(); };
            _bar.Resize += (s, e) => LayoutBar();
        }

        private static void Columns(DataGridView g, params (string Title, int W, bool Fill)[] cols)
        {
            foreach (var c in cols) { var col = new DataGridViewTextBoxColumn { HeaderText = c.Title, Width = T.S(c.W), SortMode = DataGridViewColumnSortMode.NotSortable }; if (c.Fill) { col.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; col.MinimumWidth = T.S(c.W); } g.Columns.Add(col); }
            g.RowTemplate.Height = T.S(24);
        }

        private void LayoutBar()
        {
            int x = T.S(10), h = T.S(28), y = (_bar.Height - h) / 2;
            void P(Control c, int w) { c.SetBounds(x, y, T.S(w), h); x += T.S(w + 6); }
            P(_bBack, 90); P(_bStats, 100); P(_bCover, 150); if (_tab == 0) P(_step, 180); P(_bRefresh, 90); if (_tab == 1) P(_bMap, 120);
        }

        public async void Open(int tab)
        {
            _tab = tab; _statsSplit.Visible = tab == 0; _coverSplit.Visible = tab == 1; _step.Visible = tab == 0; _bMap.Visible = tab == 1; _evidence.Visible = tab == 1; _bMap.Enabled = false;
            _bStats.Fill = tab == 0 ? T.Sel : Color.Empty; _bCover.Fill = tab == 1 ? T.Sel : Color.Empty; _bStats.Invalidate(); _bCover.Invalidate(); LayoutBar(); await Reload();
        }

        /// <summary>Calcula fuera del hilo de la ventana; si piden otra cosa mientras tanto, se repite al terminar.</summary>
        public async Task Reload()
        {
            if (_loading) { _again = true; return; } _loading = true;
            try
            {
                do
                {
                    _again = false; string db = DbPath(); var own = Own(); var p = Period(); var step = (StatsStep)Math.Max(0, _step.SelectedIndex); _note.Text = "Calculando…";
                    if (_tab == 0)
                    {
                        var r = await Task.Run(() => (ActivityStats.Compute(db, own.Call, p.From, p.To, step), ActivityStats.Compute(db, own.Call, null, null, step)));
                        if (IsDisposed) return; Report = r.Item1; FillStats(r.Item1, r.Item2, p.Text, step);
                    }
                    else
                    {
                        var r = await Task.Run(() => { var scan = RecordScanner.Scan(db, own); return (scan, RecordStore.Read(RecordStore.PathFor(db))); });
                        if (IsDisposed) return; Rows = r.Item2; FillCover(r.scan);
                    }
                } while (_again);
            }
            catch (Exception e) { _note.Text = "No se pudo calcular: " + e.Message; }
            finally { _loading = false; }
        }

        private static string Date(long ms) { return DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture); }
        private static void Fit(SplitContainer s, int percent) { int h = s.Height; if (h > 200) try { s.SplitterDistance = h * percent / 100; } catch (InvalidOperationException) { } }

        private void FillStats(ActivityReport r, ActivityReport all, string period, StatsStep step)
        {
            Summary.Rows.Clear(); Evolution.Rows.Clear();
            if (r == null || all == null) { _note.Text = "No hay historial legible todavía."; return; }
            void Head(string t) { int i = Summary.Rows.Add(t.ToUpperInvariant(), "", ""); Summary.Rows[i].DefaultCellStyle.ForeColor = T.Muted; Summary.Rows[i].DefaultCellStyle.Font = T.SmallB; }
            void Row(string k, long v, string how) { int i = Summary.Rows.Add(k, v.ToString("N0", CultureInfo.CurrentCulture), how); Summary.Rows[i].Cells[2].ToolTipText = how; Summary.Rows[i].Cells[0].ToolTipText = k; }
            Head("Recepción por radio · " + period);
            Row("Paquetes RF escuchados", r.RfPackets, "Contenido único; varias recepciones de la misma trama cuentan una vez");
            Row("Estaciones distintas escuchadas", r.RfStations, "Indicativo completo de origen, sin la propia");
            Row("Recibidos directos", r.Direct, "Alguna recepción sin saltos usados en la ruta");
            Row("Recibidos solo por digipeater", r.Digi, "La ruta marca saltos usados");
            Row("Sin determinar", r.Unknown, "Saltos descontados sin rastro o ruta no interpretable");
            Row("Recepciones RF (todas)", r.RfReceptions, "Cada vez que se decodificó una trama");
            Row("Mis paquetes oídos repetidos", r.OwnHeard, "No cuentan como estación escuchada");
            Row("Tramas inválidas de Dire Wolf", r.RfInvalid, "Impresas pero no verificables; contador diario");
            Head("Entrega a APRS-IS (reenvío RF → Internet)");
            Row("Entregados a APRS-IS", r.GateWritten, "Escritos en la conexión: no acredita que el servidor los difundiera");
            Row("…con copia observada que nombra mi iGate", r.GateConfirmed, "Confirmación externa; la propia conexión no suele devolverla");
            Row("…subidos también por otro iGate", r.GateAlsoOthers, "Evidencia de que otro iGate oyó el mismo paquete");
            Row("Descartados por el iGate", r.GateRejected, "Con motivo (abajo)"); Row("Duplicados", r.GateDuplicate, "Ya evaluados en la ventana"); Row("No escritos", r.GateNotWritten, "Estaban en cola y no salieron"); Row("Sin determinar", r.GateUndetermined, "En cola o sin resultado registrado");
            foreach (var m in r.GateReasons) Row("    motivo: " + m.Reason, m.N, "Reenvío a APRS-IS");
            Head("Transmisión propia y retransmisiones");
            Row("Emisiones propias por RF", r.TxRf, "Finalizadas en este equipo (no prueba que se oyeran)");
            Row("…con confirmación externa", r.TxRfExternal, "Un iGate ajeno o un digipeater dieron evidencia");
            Row("Envíos propios por APRS-IS", r.TxIs, "Líneas aceptadas por la conexión");
            Row("Retransmisiones emitidas", r.Repeats, "Digipeater: finalizadas en este equipo");
            Row("…con confirmación externa", r.RepeatsExternal, "Copia que declara el paso por esta estación u oída repetida");
            Row("Retransmisiones no emitidas", r.RepeatsNotEmitted, "Canceladas, fallidas o rechazadas");
            foreach (var m in r.RepeatReasons) Row("    motivo: " + m.Reason, m.N, "Retransmisión no emitida");
            Row("Descartes del digipeater", r.DigiDiscards, "Decisiones registradas sin retransmitir");
            foreach (var m in r.DigiReasons) Row("    " + m.Reason, m.N, "Digipeater");
            foreach (var b in all.Evolution.Reverse()) Evolution.Rows.Add(ActivityStats.BucketText(b.Start, step), b.RfPackets, b.Stations, b.Direct, b.Digi, b.Unknown, b.Gated, b.Repeats, b.GateDiscards, b.DigiDiscards);
            Fit(_statsSplit, 60); Summary.ClearSelection(); Evolution.ClearSelection();
            _note.Text = "Resumen: " + period + ". Evolución: todo el historial conservado" + (all.OldestRfMs.HasValue ? " (recepción RF desde el " + Date(all.OldestRfMs.Value) + ")" : "") + "; lo vencido por la retención ya no figura. Que no haya tráfico no indica una avería.";
        }

        /// <summary>Distancias que en VHF piden revisar la evidencia antes de tomarlas como record: se listan al final y sin estrella.</summary>
        internal static bool Unusual(CoverageRecord r) { return r.Km > (r.Kind == CoverageRecord.RxDirect || r.Kind == CoverageRecord.TxDirect ? 600 : 1500); }

        private static string Pos(double lat, double lon, string kind, long atMs, string source)
        {
            string label = kind == ReceiverFix.Own ? "propia" : ReceiverFix.Label(kind);
            return lat.ToString("0.0000", CultureInfo.InvariantCulture) + ", " + lon.ToString("0.0000", CultureInfo.InvariantCulture) + " · " + label + (atMs > 0 ? " · " + Date(atMs) : "") + (string.IsNullOrEmpty(source) ? "" : " · " + source);
        }

        // ---- resumenes de las columnas: calidad · fecha · fuente. Coordenadas, textos completos y trama van al panel inferior.
        private static string Short(string kind, long atMs, string source)
        {
            string q = kind == ReceiverFix.Own ? "propia" : ReceiverFix.Label(kind), when = atMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(atMs).LocalDateTime.ToString("dd/MM/yy HH:mm", CultureInfo.InvariantCulture) : "sin fecha", src = ShortSource(source);
            return q + " · " + when + (src.Length == 0 ? "" : " · " + src);
        }

        private static string ShortSource(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            foreach (var (start, text) in new[] { ("posición del propio paquete", "su paquete"), ("historial local", "historial"), ("monitor de seguimiento", "monitor"), ("posición que transmitió", "transmitida"), ("posiciones coherentes transmitidas", "transmitidas"), ("posición configurada", "perfil actual") })
                if (s.StartsWith(start, StringComparison.Ordinal)) return text;
            return s;
        }

        private static string ShortEvidence(CoverageRecord r)
        {
            if (!r.IsTx) return "recibido por RF aquí";
            string who = r.Evidence.StartsWith("retransmisión", StringComparison.Ordinal) ? "retransmisión" : "emisión";
            string how = r.Evidence.Contains("oí por radio") ? "repetición oída por RF" : r.Evidence.Contains("primer digipeater") ? "primer digi de la ruta" : r.Evidence.Contains("iGate") ? "iGate en APRS-IS" : "ver detalle";
            return who + " · " + how;
        }

        private void FillCover(RecordScanner.ScanResult scan)
        {
            Records.Rows.Clear(); Receivers.Rows.Clear();
            foreach (var kind in CoverageRecord.Kinds)
            {
                int n = 0;
                foreach (var r in Rows.Where(x => x.Kind == kind).OrderBy(x => Unusual(x)).ThenByDescending(x => x.Km).Take(10))
                {
                    bool odd = Unusual(r); string title = (odd ? "    revisar · " : n == 0 ? "★ " : "    " + (n + 1) + ". ") + CoverageRecord.KindText(kind); if (!odd) n++;
                    string other = Short(r.PosKind, r.PosAtMs, r.PosSource), mine = Short(r.OwnKind, r.OwnAtMs, r.OwnSource);
                    bool reference = ReceiverFix.Rank(r.PosKind) < ReceiverFix.Rank(ReceiverFix.Historical) || ReceiverFix.Rank(r.OwnKind) < ReceiverFix.Rank(ReceiverFix.Historical);
                    int i = Records.Rows.Add(title, r.Call, r.Km.ToString("0.0", CultureInfo.CurrentCulture) + " km" + (reference ? " *" : ""), Date(r.AtMs), other, mine, ShortEvidence(r));
                    Records.Rows[i].Tag = r; Records.Rows[i].Cells[4].ToolTipText = Pos(r.Lat, r.Lon, r.PosKind, r.PosAtMs, r.PosSource); Records.Rows[i].Cells[5].ToolTipText = Pos(r.OwnLat, r.OwnLon, r.OwnKind, r.OwnAtMs, r.OwnSource); Records.Rows[i].Cells[6].ToolTipText = r.Evidence + "\n" + r.Frame;
                    Records.Rows[i].Cells[2].ToolTipText = reference ? "* alguna de las dos posiciones es una referencia, no la registrada en ese momento" : "ambas posiciones corresponden al momento de la observación";
                    if (odd) { Records.Rows[i].DefaultCellStyle.ForeColor = T.Warn; Records.Rows[i].Cells[2].ToolTipText += "\ndistancia inusual para VHF: revisar la evidencia (posición mal codificada, objeto o enlace excepcional)"; }
                }
            }
            foreach (var g in Rows.Where(x => x.IsTx).GroupBy(x => x.Call).OrderByDescending(g => g.Max(x => x.Km)))
            {
                var d = g.FirstOrDefault(x => x.Kind == CoverageRecord.TxDirect); var v = g.FirstOrDefault(x => x.Kind == CoverageRecord.TxDigi); var best = d ?? v;
                int i = Receivers.Rows.Add(g.Key, d == null ? "—" : d.Km.ToString("0.0", CultureInfo.CurrentCulture), v == null ? "—" : v.Km.ToString("0.0", CultureInfo.CurrentCulture), Date(g.Min(x => x.FirstMs)), Date(g.Max(x => x.LastMs)), Short(best.PosKind, best.PosAtMs, best.PosSource));
                Receivers.Rows[i].Tag = new[] { d, v }.Where(x => x != null).ToArray(); Receivers.Rows[i].Cells[5].ToolTipText = Pos(best.Lat, best.Lon, best.PosKind, best.PosAtMs, best.PosSource);
            }
            Fit(_coverSplit, 62); Records.ClearSelection(); Receivers.ClearSelection(); _bMap.Enabled = false; ShowEvidence();
            _note.Text = Rows.Count == 0 ? "Todavía no hay récords: hacen falta posiciones fechadas de ambos extremos." + (scan.Ok ? "" : " (" + scan.Detail + ")")
                : "Cobertura OBSERVADA, no teórica, y solo con receptores conocidos. «revisar» = distancia inusual. * = alguna posición es de referencia. «Por digipeater» no indica el alcance directo de la radio. Los récords se conservan aunque venza el historial.";
        }

        private void ShowEvidence(params CoverageRecord[] records)
        {
            _evidence.Text = records.Length == 0 || records[0] == null ? "Elija un récord o un receptor para ver su evidencia completa (se puede seleccionar y copiar)." : string.Join("\r\n\r\n", records.Select(Full));
        }

        internal static string Full(CoverageRecord r)
        {
            return CoverageRecord.KindText(r.Kind) + " · " + r.Call + " · " + r.Km.ToString("0.0", CultureInfo.CurrentCulture) + " km · " + Date(r.AtMs)
                + "\r\nPosición de " + r.Call + ": " + Pos(r.Lat, r.Lon, r.PosKind, r.PosAtMs, r.PosSource)
                + "\r\nMi posición: " + Pos(r.OwnLat, r.OwnLon, r.OwnKind, r.OwnAtMs, r.OwnSource)
                + "\r\nEvidencia: " + r.Evidence
                + "\r\nTrama: " + r.Frame;
        }

        internal CoverageRecord SelectedRecord() { return Records.SelectedRows.Count == 1 ? Records.SelectedRows[0].Tag as CoverageRecord : null; }
        private CoverageRecord[] SelectedReceiver() { return Receivers.SelectedRows.Count == 1 ? Receivers.SelectedRows[0].Tag as CoverageRecord[] : null; }
    }
}
