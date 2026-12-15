// Vista «Estacion» de la ventana Detalles: resumen de UN indicativo (SSID exacto) sobre el historial local conservado. Cada dato lleva fecha y fuente, y su valor subrayado abre la observacion original en el
// inspector. No repite ruta, trama ni eventos relacionados, ni los botones de la ficha del mapa. Solo lectura.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;
using AprsStation.Runtime;

namespace AprsStation.App
{
    internal sealed class StationView : Panel
    {
        private const int DigisShown = 6;
        private readonly Panel _title = new Panel { BackColor = T.Panel }, _host = new Panel { BackColor = T.Panel, AutoScroll = true, Dock = DockStyle.Fill };
        private readonly KvView _a = new KvView(), _b = new KvView();
        private string _head = "", _sub = "", _own = ""; private bool _utc; private AprsSymbol _symbol = AprsSymbol.None;

        /// <summary>El operador eligio un dato: se pide mostrar su observacion original.</summary>
        public event Action<RegRow> ObservationRequested;

        public StationView()
        {
            BackColor = T.Panel; _host.Controls.AddRange(new Control[] { _a, _b }); Ui.DarkScroll(_host); _title.Paint += PaintTitle;
            Controls.Add(_host); Controls.Add(_title); _title.Dock = DockStyle.Top; _title.Height = T.S(46);
            _host.Resize += (s, e) => LayoutColumns(); _title.Resize += (s, e) => _title.Invalidate();
        }

        public StationOverview Overview { get; private set; }
        public KvView Activity { get { return _a; } }
        public KvView Data { get { return _b; } }
        public string Text_ { get { return _head + Environment.NewLine + _sub + Environment.NewLine + _a.AsText() + _b.AsText(); } }
        public bool Scrolls { get { return Need(_host.Width) > _host.Height; } }
        public int RequiredHeight(int width) { return _title.Height + Need(width) + T.S(4); }

        private static int Half(int width) { return Math.Max(T.S(320), width / 2); }
        private int Need(int width) { int h = Half(width); return Math.Max(_a.NeededHeight(h), _b.NeededHeight(Math.Max(T.S(200), width - h))); }
        private void LayoutColumns()
        {
            if (_host.Width < 10) return;
            int width = _host.Width, need = Need(width);
            if (need > _host.Height) { width -= SystemInformation.VerticalScrollBarWidth; need = Need(width); }
            int half = Half(width), h = Math.Max(_host.Height, need), y = _host.AutoScrollPosition.Y;
            _a.SetBounds(0, y, half, h); _b.SetBounds(half, y, width - half, h);
        }

        private void PaintTitle(object s, PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); int x = T.S(10), w = _title.Width, h = _title.Height;
            if (_symbol.Valid) { SymbolArt.Draw(g, _symbol, x + T.S(12), h / 2f, T.S(24)); x += T.S(32); }
            TextRenderer.DrawText(g, _head, T.UiB, new Rectangle(x, T.S(3), Math.Max(10, w - x - T.S(8)), h / 2 - T.S(2)), Color.White, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, _sub, T.Small, new Rectangle(x, h / 2, Math.Max(10, w - x - T.S(8)), h / 2 - T.S(3)), T.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        private string When(long ms) { var d = DateTimeOffset.FromUnixTimeMilliseconds(ms); return (_utc ? d.UtcDateTime : d.LocalDateTime).ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture) + (_utc ? " UTC" : ""); }
        private static string Medium(string m) { return m == "RF" ? "RF" : "APRS-IS"; }
        private string Source(RegRow r)
        {
            if (r.Src == "rx") { var c = ActivityOrigin.Classify(r.Kind == RegKind.RxRf ? "RF" : "IS", r.Route, _own); return r.Kind == RegKind.RxRf && c == OriginClass.Unknown ? "RF · llegada sin determinar" : ActivityOrigin.Text(c); }
            return r.Src == "tx" ? "transmisión RF propia" : "envío propio por APRS-IS";
        }
        private Action Go(RegRow r) { return r == null ? null : () => ObservationRequested?.Invoke(r); }
        private static string N(long n, string one, string many) { return n.ToString("N0", CultureInfo.GetCultureInfo("es")) + " " + (n == 1 ? one : many); }

        public void Load(StationOverview o, string ownCall, bool utc)
        {
            Overview = o; _own = ownCall ?? ""; _utc = utc; _a.Clear(); _b.Clear(); _host.AutoScrollPosition = Point.Empty;
            _symbol = o.Symbol; _head = o.Call + " · estación";
            _sub = (o.HistoryFromMs.HasValue ? "Historial local conservado desde " + When(o.HistoryFromMs.Value).Substring(0, 10) + " (recepciones: " + o.RetainPacketDays + " días)" : "Sin recepciones conservadas") + " · solo este SSID · los valores subrayados abren su observación";

            _a.Section("Actividad conservada");
            Medium_("Por RF", o.Rf); Medium_("Por APRS-IS", o.Is);
            if (o.Is.Count > 0) { Part("· RF externa", o.IsExternal); Part("· APRS-IS directo", o.IsDirect); Part("· copia de mi iGate", o.IsOwnCopy); Part("· origen desconocido", o.IsUnknown); }
            if (o.Rf.Count > 0)
            {
                _a.Section("Llegada por radio");
                Part("Directas", o.RfDirect, true); Part("Por digipeater", o.RfDigi, true); Part("Sin determinar", o.RfUnknown);
                if (o.Digipeaters.Count == 0) _a.Add("Digipeaters", "ninguno identificado en las rutas", 2);
                foreach (var h in o.Digipeaters.Take(DigisShown)) _a.Add("Vía " + h.Call, N(h.Count, "recepción", "recepciones") + " · última " + When(h.Last.TimeMs), 0, Go(h.Last));
                if (o.Digipeaters.Count > DigisShown) _a.Add("Otros digipeaters", (o.Digipeaters.Count - DigisShown).ToString(CultureInfo.InvariantCulture) + " más", 2);
            }
            _a.Section("Comunicaciones");
            if (o.Messages is { } m)
            {
                _a.Add("Mensajes", N(m.Received + m.Sent, "mensaje", "mensajes") + " (recibidos " + m.Received + " · enviados " + m.Sent + ")");
                _a.Add("Último mensaje", When(m.LastMs) + " · " + (m.LastIsIncoming ? "recibido" : "enviado") + " por " + Medium(m.LastTransport) + " · mensajería local" + (m.LastRow == null ? " · observación no conservada" : ""), m.LastRow == null ? 2 : 0, Go(m.LastRow));
            }
            else _a.Add("Mensajes", "ninguno con esta estación", 2);
            if (o.Qso is { } q)
            {
                _a.Add("QSO", N(q.Count, "registrado", "registrados"));
                _a.Add("Último QSO", When(q.LastMs) + (q.Medium.Length > 0 ? " · " + Medium(q.Medium) : "") + " · libro de guardia" + (q.LastRow == null ? " · observación no conservada" : ""), q.LastRow == null ? 2 : 0, Go(q.LastRow));
            }
            else _a.Add("QSO", "ninguno en el libro de guardia", 2);

            Datum("Última posición", o.Position, "sin posición propia en el historial conservado");
            Datum("Último estado", o.Status, "sin informe de estado");
            Datum("Última telemetría", o.Telemetry, "sin telemetría");
            foreach (var d in o.Definitions) _b.Add("Definición " + d.Kind, When(d.Row.TimeMs) + " · " + Medium(d.Row.Kind == RegKind.RxRf ? "RF" : "IS") + (d.Later ? " · posterior al informe" : ""), d.Later ? 3 : 0, Go(d.Row));
            Datum("Última meteorología", o.Weather, "sin informes meteorológicos en el historial conservado");
            Datum("Equipo", o.Equipment, "sin identificador de equipo reconocido (solo Mic-E)");
            _title.Invalidate(); LayoutColumns(); _a.Invalidate(); _b.Invalidate();
        }

        private void Medium_(string label, OvSpan s)
        {
            if (s.Count == 0) { _a.Add(label, "sin recepciones", 2); return; }
            _a.Add(label, N(s.Count, "recepción", "recepciones"));
            _a.Add("Primera", When(s.First.TimeMs) + " · " + Source(s.First), 0, Go(s.First));
            _a.Add("Última", When(s.Last.TimeMs) + " · " + Source(s.Last), 0, Go(s.Last));
        }
        private void Part(string label, OvSpan s, bool always = false)
        {
            if (s.Count == 0) { if (always) _a.Add(label, "ninguna", 2); return; }
            _a.Add(label, N(s.Count, "recepción", "recepciones") + " · última " + When(s.Last.TimeMs), 0, Go(s.Last));
        }
        private void Datum(string title, OvDatum d, string none)
        {
            _b.Section(title);
            if (d == null) { _b.Add("Dato", none, 2); return; }
            _b.Add("Recibido", When(d.Row.TimeMs) + " · " + Source(d.Row), 0, Go(d.Row));
            foreach (var x in d.Rows) if (x.Key != "Equipo" || title == "Equipo") _b.Add(x.Key, x.Value, x.Key == "Aviso" ? 3 : x.Muted ? 2 : 0);
        }
    }
}
