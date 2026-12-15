// Mapa de estaciones portado de APRS Station 0.2.2 (teselas de OpenStreetMap, Web Mercator, GDI+). Logica de la 0.2.2 conservada (rueda, arrastre, clic, agrupacion, cache); en 1.0 se anaden botones
// visibles (+, -, ajustar, centrar, historial), informacion ampliada del marcador (posicion, ultima recepcion, origen) y estado de las teselas. Los errores de descarga se contienen
// (reintento a los 60 s, aviso en el mapa) y no afectan al motor: este control no conoce al motor.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Position;

namespace AprsStation.App
{
    /// <summary>Mapa de estaciones (V0.2.1) sobre teselas de OpenStreetMap (Web Mercator, GDI+). Cumple la politica de teselas de OSM:
    /// User-Agent propio, atribucion visible, cache en disco segun Cache-Control/Expires (7 dias si no hay cabeceras), solo las teselas visibles,
    /// como maximo 2 descargas simultaneas y sin repetir solicitudes. Sin conexion solo se muestran las teselas aun vigentes de la cache (las vencidas no se usan: OSMF no admite el uso sin conexion) y los marcadores siguen operativos.</summary>
    internal sealed partial class MapView : Control
    {
        public struct Pt { public string Call; public double Lat, Lon; public DateTime LastUtc; public string Info; public string Origin; public string Symbol; public bool Own; public bool Emph; public bool Ref; }
        private sealed class Grp { public List<Pt> M = new List<Pt>(); public PointF C; public List<(Pt P, PointF At, RectangleF Row)> Fan; public RectangleF Panel; }
        private string _fanKey = "";      // pila desplegada: indicativo menor de la pila + cantidad ("" = ninguna); se cierra al mover o hacer zoom
        private string[] _tip; private PointF _tipAt; private Grp _hover;
        public string CacheDir = ""; public Action<string> PointClicked, HistoryRequested;
        public Action BackgroundClicked;
        internal static Func<HttpMessageHandler> HandlerFactory; internal static string TileUrl = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";      // solo las pruebas los cambian
        private int _tileOk, _tileFail, _hotBtn = -1, _btnDown = -1; private string _tileErr = ""; private DateTime _lastOk = DateTime.MinValue;
        private List<Pt> _pts = new List<Pt>(); private string _sel = "", _note = "";
        // vista inicial: la de la estacion propia si hay posicion valida; si no, las estaciones recibidas; si tampoco, una vista general del mundo (NUNCA unas coordenadas inventadas)
        private double _cLat = 0, _cLon = 0; private int _z = MinZ; private bool _fitted, _userMoved, _drag, _moved, _fitRequest; private Point _down, _last;
        private (double Lat, double Lon)? _home; private string _homeLabel = ""; private bool _homeApplied; public const int HomeZoom = 9;      // zoom regional (unos 150 km de ancho)

        private sealed class Tile { public Bitmap Img; public long Stamp; public DateTime Expires; }
        private readonly Dictionary<long, Tile> _mem = new Dictionary<long, Tile>(); private readonly HashSet<long> _pending = new HashSet<long>(); private readonly Dictionary<long, DateTime> _retry = new Dictionary<long, DateTime>();
        private readonly object _lk = new object(); private volatile HashSet<long> _wanted = new HashSet<long>(); private long _tick; private DateTime _lastFail = DateTime.MinValue;
        private static readonly SemaphoreSlim Net = new SemaphoreSlim(2);
        private static HttpClient _http;
        private const int MinZ = 3, MaxZ = 17, LabelZ = 9;

        public MapView() { DoubleBuffered = true; ResizeRedraw = true; BackColor = T.Track; AccessibleName = "Mapa"; _anim.Tick += (s, e) => AnimTick(); }

        // ---- capa de actividad RF (solo la usa el Resumen): conexiones RX / confirmacion externa y halos de TX. Todo con evidencia real; nada se anima de forma permanente.
        /// <summary>Recorrido RF: tramos consecutivos comprobables (cada uno con 2 o mas puntos). Tx = false: RX hacia nuestra estacion (turquesa); Tx = true: TX confirmada por un receptor externo (naranja; Later = tramo posterior discontinuo, Igate = termina en el iGate).
        /// Partial: la ruta tiene saltos sin indicativo o sin posicion; solo se dibujan los tramos comprobables.</summary>
        public sealed class Flow { public string Call = ""; public List<List<(double Lat, double Lon)>> Legs = new List<List<(double, double)>>(); public bool Tx, Partial, Prior, Repeat, Cover, ViaDigi, Later, Igate; public DateTime Start; public bool Animate; }
        public static readonly Color RxColor = Color.FromArgb(0x2E, 0xC4, 0xB6), TxColor = Color.FromArgb(0xF0, 0x8A, 0x24), PriorColor = Color.FromArgb(0x34, 0x4E, 0x6B), RepeatColor = Color.FromArgb(0xE8, 0x4C, 0xA6);          // retransmision del digipeater (paquete de otra estacion): nunca el naranja de las emisiones propias
        public const double HaloSeconds = 3.0, RxAnimSeconds = 1.6, ConfirmAnimSeconds = 2.2;
        public bool ShowLegend;
        /// <summary>2.0: los controles (zoom, centrar...) viven en la barra flotante de la ventana: el mapa no dibuja los suyos y centra su aviso de estado.</summary>
        public bool HideButtons;
        private bool _dark; private System.Drawing.Imaging.ImageAttributes _darkAttr;
        /// <summary>Mapa base oscuro: filtro de color sobre las teselas (inversion + giro de matiz de 180 grados + brillo), sin descargar nada distinto.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool DarkTiles { get { return _dark; } set { if (_dark == value) return; _dark = value; Invalidate(); } }
        private System.Drawing.Imaging.ImageAttributes DarkAttr()
        {
            if (_darkAttr != null) return _darkAttr; const float b = 0.82f; float[][] m = {
                new float[] { 0.574f * b, -0.426f * b, -0.426f * b, 0, 0 }, new float[] { -1.430f * b, -0.430f * b, -1.430f * b, 0, 0 }, new float[] { -0.144f * b, -0.144f * b, 0.856f * b, 0, 0 }, new float[] { 0, 0, 0, 1, 0 }, new float[] { b, b, b, 0, 1 } };
            _darkAttr = new System.Drawing.Imaging.ImageAttributes(); _darkAttr.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix(m)); return _darkAttr;
        }
        // ---- medicion de distancias (herramienta flotante): clics sucesivos, distancia por tramo y total (formula de haversine sobre esfera WGS84 media)
        private readonly List<(double Lat, double Lon)> _meas = new List<(double, double)>(); private bool _measure;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool MeasureMode { get { return _measure; } set { if (_measure == value) return; _measure = value; if (!value) _meas.Clear(); Cursor = value ? Cursors.Cross : Cursors.Default; Invalidate(); } }
        public int MeasurePoints { get { return _meas.Count; } }
        public double MeasureMeters { get { double t = 0; for (int i = 1; i < _meas.Count; i++) t += Haversine(_meas[i - 1], _meas[i]); return t; } }
        public void ClearMeasure() { _meas.Clear(); Invalidate(); }
        public static double Haversine((double Lat, double Lon) a, (double Lat, double Lon) b)
        {
            const double R = 6371008.8; double p1 = a.Lat * Math.PI / 180, p2 = b.Lat * Math.PI / 180, dp = p2 - p1, dl = (b.Lon - a.Lon) * Math.PI / 180;
            double h = Math.Sin(dp / 2) * Math.Sin(dp / 2) + Math.Cos(p1) * Math.Cos(p2) * Math.Sin(dl / 2) * Math.Sin(dl / 2); return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(h)));
        }
        public static string DistText(double m) { return m < 1000 ? Math.Round(m).ToString("0", CultureInfo.InvariantCulture) + " m" : (m / 1000).ToString(m < 10000 ? "0.00" : "0.0", CultureInfo.InvariantCulture) + " km"; }
        /// <summary>Metros por pixel en el centro de la vista (proyeccion Web Mercator).</summary>
        public double MetersPerPixel { get { return 156543.03392 * Math.Cos(_cLat * Math.PI / 180) / (double)(1 << _z); } }
        private void DrawMeasure(Graphics g, Func<double, double, PointF> PL)
        {
            if (_meas.Count == 0) return; var pts = _meas.Select(m => PL(m.Lat, m.Lon)).ToList();
            using (var pn = new Pen(Color.White, T.S(1.6f)) { DashStyle = DashStyle.Dash }) if (pts.Count > 1) g.DrawLines(pn, pts.ToArray());
            using (var fb = new SolidBrush(Color.White)) using (var ob = new Pen(Color.FromArgb(0x20, 0x20, 0x20), 1.2f)) foreach (var q in pts) { g.FillEllipse(fb, q.X - T.S(3.5f), q.Y - T.S(3.5f), T.S(7), T.S(7)); g.DrawEllipse(ob, q.X - T.S(3.5f), q.Y - T.S(3.5f), T.S(7), T.S(7)); }
            double acc = 0;
            for (int i = 1; i < pts.Count; i++)
            {
                double d = Haversine(_meas[i - 1], _meas[i]); acc += d; string tx = DistText(d) + (_meas.Count > 2 && i == pts.Count - 1 ? " · total " + DistText(acc) : ""); var sz = g.MeasureString(tx, T.Small);
                var mid = new PointF((pts[i - 1].X + pts[i].X) / 2, (pts[i - 1].Y + pts[i].Y) / 2); var rc = new RectangleF(mid.X - sz.Width / 2 - 4, mid.Y - sz.Height - 6, sz.Width + 8, sz.Height + 2);
                using (var bb = new SolidBrush(Color.FromArgb(0xE6, 0x20, 0x20, 0x20))) using (var tb = new SolidBrush(T.Text)) { g.FillRectangle(bb, rc); g.DrawString(tx, T.Small, tb, rc.X + 4, rc.Y + 1); }
            }
        }
        private void DrawScale(Graphics g)
        {
            double mpp = MetersPerPixel; if (mpp <= 0) return; double target = T.S(110) * mpp, pow = Math.Pow(10, Math.Floor(Math.Log10(target))), best = pow;
            foreach (var k in new[] { 1.0, 2.0, 5.0, 10.0 }) if (pow * k <= target) best = pow * k; float w = (float)(best / mpp), x = T.S(14), y = Height - T.S(22); string tx = best >= 1000 ? (best / 1000).ToString("0", CultureInfo.InvariantCulture) + " km" : best.ToString("0", CultureInfo.InvariantCulture) + " m";
            using (var sh = new Pen(Color.FromArgb(0xB0, 0, 0, 0), T.S(3.5f))) using (var pn = new Pen(Color.White, T.S(1.6f))) using (var tb = new SolidBrush(Color.White)) using (var sb = new SolidBrush(Color.FromArgb(0xB0, 0, 0, 0)))
            {
                foreach (var p in new[] { sh, pn }) g.DrawLines(p, new[] { new PointF(x, y - T.S(6)), new PointF(x, y), new PointF(x + w, y), new PointF(x + w, y - T.S(6)) });
                g.DrawString(tx, T.Small, sb, x + 1, y - T.S(21) + 1); g.DrawString(tx, T.Small, tb, x, y - T.S(21));
            }
        }
        /// <summary>Capas visibles (solo el Resumen las cambia): RX = tramo final turquesa, RxPrior = tramos anteriores en gris discontinuo, Tx = halo, marcador de ultima TX y rutas TX confirmadas. La leyenda sigue a las capas.</summary>
        public bool LayerRx = true, LayerPrior, LayerTx = true;

        private List<Flow> _flows = new List<Flow>(); private readonly List<(double Lat, double Lon, DateTime Start, bool Repeat)> _halos = new List<(double, double, DateTime, bool)>();
        private readonly System.Windows.Forms.Timer _anim = new System.Windows.Forms.Timer { Interval = 40 };
        public int FlowCount { get { return _flows.Count; } }
        public IReadOnlyList<Flow> Flows { get { return _flows; } }
        public int HaloCount { get { return _halos.Count; } }
        public bool Animating { get { return _anim.Enabled; } }
        public int RxFlows { get { return _flows.Count(f => !f.Tx && !f.Repeat); } }
        public int RepeatFlows { get { return _flows.Count(f => f.Repeat); } }
        public int ConfirmFlows { get { return _flows.Count(f => f.Tx && !f.Later); } }
        public int LaterFlows { get { return _flows.Count(f => f.Later); } }
        public int LegCount { get { return _flows.Sum(f => f.Legs.Sum(l => Math.Max(0, l.Count - 1))); } }
        public bool AnyPartial { get { return _flows.Any(f => f.Partial); } }
        public void SetFlows(List<Flow> flows) { _flows = flows ?? new List<Flow>(); UpdateAnim(); Invalidate(); }
        public void AddHalo(double lat, double lon, DateTime utc, bool repeat = false) { _halos.Add((lat, lon, utc, repeat)); UpdateAnim(); Invalidate(); }
        private bool NeedAnim() { var now = DateTime.UtcNow; foreach (var h in _halos) if ((now - h.Start).TotalSeconds < HaloSeconds) return true; foreach (var f in _flows) if (f.Animate && (now - f.Start).TotalSeconds < (f.Tx || f.Repeat ? ConfirmAnimSeconds : RxAnimSeconds)) return true; return false; }
        private void UpdateAnim() { bool need = NeedAnim(); if (need != _anim.Enabled && !IsDisposed) _anim.Enabled = need; }
        private void AnimTick() { var now = DateTime.UtcNow; _halos.RemoveAll(h => (now - h.Start).TotalSeconds >= HaloSeconds); if (!NeedAnim()) _anim.Enabled = false; if (Visible) Invalidate(); }
        protected override void Dispose(bool disposing) { if (disposing) _anim.Dispose(); base.Dispose(disposing); }

        // ---- trayectoria de la estacion seleccionada: trazo RECTO violeta con un punto por posicion; no se parece a los enlaces curvos RX/TX ni a los saltos previos discontinuos
        public static readonly Color TrackColor = Color.FromArgb(0xC0, 0x84, 0xFC);
        private List<(double Lat, double Lon)> _track = new List<(double, double)>(); private string _trackLabel = ""; private List<DateTime> _trackT = new List<DateTime>();
        /// <summary>Horas (UTC) de cada posicion del recorrido: permiten no unir los intervalos sin datos y dibujar discontinuos los tramos sin observaciones intermedias. Sin horas se dibuja como siempre.</summary>
        public void SetTrackTimes(IEnumerable<DateTime> utc) { _trackT = utc == null ? new List<DateTime>() : utc.ToList(); Invalidate(); }
        /// <summary>Grosor del recorrido: 0 fino, 1 normal, 2 grueso, 3 muy grueso.</summary>
        public int TrackWidthIndex = 1; private static readonly float[] TrackWidths = { 1.8f, 3.0f, 4.6f, 6.6f };
        public const double TrackDashSeconds = 90;
        /// <summary>Tramos del recorrido: 0 continuo, 1 interpolacion directa (mas de 90 s entre observaciones: discontinuo), 2 intervalo sin datos (no se une): mismo criterio que el Visor 3D.</summary>
        public static int[] SegmentKinds(IList<DateTime> t)
        {
            int n = t == null ? 0 : t.Count; if (n < 2) return new int[0]; var d = new List<double>(); for (int i = 1; i < n; i++) d.Add((t[i] - t[i - 1]).TotalSeconds);
            var sorted = d.OrderBy(x => x).ToList(); double med = sorted[sorted.Count / 2], gap = Math.Max(300, 8 * med); var k = new int[n - 1];
            for (int i = 0; i < n - 1; i++) k[i] = d[i] > gap ? 2 : d[i] > TrackDashSeconds ? 1 : 0; return k;
        }
        /// <summary>Recorrido del periodo de una estacion: tramos de posiciones recibidas (un hueco del historial separa tramos).</summary>
        public sealed class PeriodLine { public readonly string Call; public readonly List<List<(double Lat, double Lon)>> Segments; public PeriodLine(string call, List<List<(double Lat, double Lon)>> segments) { Call = call; Segments = segments; } }
        public int TrackCount { get { return _track.Count; } }
        public IReadOnlyList<(double Lat, double Lon)> Track { get { return _track; } }
        /// <summary>Define (o quita, con una lista vacia) la trayectoria. No mueve la vista: para eso esta <see cref="FitTrack"/>.</summary>
        public void SetTrack(IEnumerable<(double Lat, double Lon)> pts, string label) { _track = pts == null ? new List<(double, double)>() : pts.ToList(); _trackLabel = label ?? ""; _segFrom = _segTo = -1; Invalidate(); }
        // ---- tramo elegido del recorrido: el resto del recorrido se ve atenuado y el tramo, con su inicio y su final marcados. Sin tramo (-1) se ve todo el recorrido por igual.
        private int _segFrom = -1, _segTo = -1;
        public int TrackSegmentFrom { get { return _segFrom; } }
        public int TrackSegmentTo { get { return _segTo; } }
        /// <summary>Elige el tramo [from, to] (indices del recorrido). Un tramo que cubre todo el recorrido equivale a no elegir ninguno.</summary>
        public void SetTrackSegment(int from, int to)
        {
            if (_track.Count == 0 || from < 0 || to < from || to >= _track.Count || (from == 0 && to == _track.Count - 1)) { _segFrom = _segTo = -1; } else { _segFrom = from; _segTo = to; }
            Invalidate();
        }
        public void SetTrackLabel(string label) { _trackLabel = label ?? ""; Invalidate(); }
        /// <summary>Las posiciones del tramo elegido (todo el recorrido si no hay tramo).</summary>
        public IReadOnlyList<(double Lat, double Lon)> TrackSegmentPoints { get { return _segFrom < 0 ? _track : _track.GetRange(_segFrom, _segTo - _segFrom + 1); } }
        /// <summary>Ajusta la vista para ver toda la trayectoria. false si no hay posiciones.</summary>
        public bool FitTrack()
        {
            if (_track.Count == 0 || Width < 60 || Height < 60) return false;
            double a = 90, b = -90, c = 180, d = -180; foreach (var p in _track) { a = Math.Min(a, p.Lat); b = Math.Max(b, p.Lat); c = Math.Min(c, p.Lon); d = Math.Max(d, p.Lon); }
            int z = MaxZ - 1; for (; z > MinZ; z--) if (WX(d, z) - WX(c, z) <= Width * 0.8 && WY(a, z) - WY(b, z) <= Height * 0.8) break;
            _z = z; _cLon = LonOf((WX(c, z) + WX(d, z)) / 2, z); _cLat = LatOf((WY(a, z) + WY(b, z)) / 2, z); _fitted = true; _userMoved = true; _tip = null; _hover = null; Invalidate(); return true;
        }

        private void DrawTrack(Graphics g, Func<double, double, PointF> P)
        {
            if (_track.Count == 0) return; var pts = new List<PointF>(_track.Count); foreach (var t in _track) pts.Add(P(t.Lat, t.Lon));
            int a = _segFrom < 0 ? 0 : _segFrom, b = _segFrom < 0 ? pts.Count - 1 : _segTo; bool partial = _segFrom >= 0;
            if (partial)      // el recorrido completo, atenuado y fino: el tramo elegido se destaca encima
                using (var pf = new Pen(Color.FromArgb(0x70, TrackColor), T.S(1.4f)) { LineJoin = LineJoin.Round, DashStyle = DashStyle.Dot })
                    if (pts.Count >= 2) { try { g.DrawLines(pf, pts.ToArray()); } catch (Exception) { } }
            var seg = pts.GetRange(a, b - a + 1);
            float tw = T.S(TrackWidths[Math.Max(0, Math.Min(3, TrackWidthIndex))]); int[] kinds = _trackT.Count == pts.Count ? SegmentKinds(_trackT) : null;
            if (kinds == null)
            {
                using (var hp = new Pen(Color.FromArgb(0xA0, 6, 10, 18), tw + T.S(2.4f)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round }) if (seg.Count >= 2) { try { g.DrawLines(hp, seg.ToArray()); } catch (Exception) { } }
                using (var p = new Pen(Color.FromArgb(0xF0, TrackColor), tw) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round }) if (seg.Count >= 2) { try { g.DrawLines(p, seg.ToArray()); } catch (Exception) { } }
            }
            else
            {      // por tramos: continuo (con contorno de contraste), discontinuo (sin observaciones intermedias) o sin linea (intervalo sin datos)
                for (int pass = 0; pass < 2; pass++)
                    for (int i = a; i < b;)
                    {
                        int kd = kinds[i]; int j = i; while (j < b && kinds[j] == kd) j++; var run = pts.GetRange(i, j - i + 1);
                        if (kd != 2 && run.Count >= 2)
                        {
                            if (pass == 0 && kd == 0) using (var hp = new Pen(Color.FromArgb(0xA0, 6, 10, 18), tw + T.S(2.4f)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round }) { try { g.DrawLines(hp, run.ToArray()); } catch (Exception) { } }
                            if (pass == 1) using (var p = new Pen(Color.FromArgb(0xF0, TrackColor), kd == 1 ? Math.Max(T.S(1.6f), tw * 0.8f) : tw) { LineJoin = LineJoin.Round, StartCap = kd == 1 ? LineCap.Flat : LineCap.Round, EndCap = kd == 1 ? LineCap.Flat : LineCap.Round })
                            { if (kd == 1) { p.DashStyle = DashStyle.Custom; p.DashPattern = new[] { T.S(7) / p.Width, T.S(5) / p.Width }; } try { g.DrawLines(p, run.ToArray()); } catch (Exception) { } }
                        }
                        i = j;
                    }
            }
            using (var db = new SolidBrush(TrackColor)) using (var dp = new Pen(Color.FromArgb(0xFF, 0x20, 0x20, 0x20), 1f))
            {
                float r = T.S(2.8f), step = T.S(9); PointF? lastDot = null;
                foreach (var q in seg)
                {
                    if (q.X < -20 || q.Y < -20 || q.X > Width + 20 || q.Y > Height + 20) continue;
                    if (lastDot.HasValue && Dist(lastDot.Value, q) < step) continue; lastDot = q; g.FillEllipse(db, q.X - r, q.Y - r, 2 * r, 2 * r); g.DrawEllipse(dp, q.X - r, q.Y - r, 2 * r, 2 * r);
                }
                if (partial) { var s0 = seg[0]; float Rs = T.S(5); using (var gp = new SolidBrush(T.Ok)) { g.FillEllipse(gp, s0.X - Rs, s0.Y - Rs, 2 * Rs, 2 * Rs); using (var wp = new Pen(Color.White, T.S(1.5f))) g.DrawEllipse(wp, s0.X - Rs, s0.Y - Rs, 2 * Rs, 2 * Rs); } }      // inicio del tramo
                var e = seg[seg.Count - 1]; float R = T.S(6); g.FillEllipse(db, e.X - R, e.Y - R, 2 * R, 2 * R); using (var wp = new Pen(Color.White, T.S(1.8f))) g.DrawEllipse(wp, e.X - R, e.Y - R, 2 * R, 2 * R);      // final del tramo (o ultima posicion recibida)
            }
        }

        // ---- recorridos guardados sin vencimiento: un marcador propio (banderin dorado) en la ULTIMA posicion del tramo guardado. Capa propia, visible por defecto; no depende del periodo de los marcadores.
        public struct SavedPin { public long Id; public string Call, Name; public double Lat, Lon; public string Info; }
        /// <summary>Recorrido aislado: solo se dibuja el recorrido abierto (y el guardado seleccionado); sin las demas estaciones, enlaces ni guardados. Lo activa la ficha.</summary>
        public bool Isolate; private bool Isolated { get { return Isolate && (_track.Count > 0 || _savedSel >= 0); } }
        public static readonly Color SavedColor = Color.FromArgb(0xF2, 0xC9, 0x4C);
        public bool LayerSaved = true; public Action<long> SavedClicked; private List<SavedPin> _saved = new List<SavedPin>(); private long _savedSel = -1;
        public int SavedPinCount { get { return _saved.Count; } }
        public long SelectedSavedId { get { return _savedSel; } }
        public void SetSaved(IEnumerable<SavedPin> pins) { _saved = pins == null ? new List<SavedPin>() : pins.ToList(); Invalidate(); }
        public void SelectSaved(long id) { if (id == _savedSel) return; _savedSel = id; Invalidate(); }
        private PointF PinAt(SavedPin p, int z) { double x0 = WX(_cLon, z) - Width / 2.0, y0 = WY(_cLat, z) - Height / 2.0; return new PointF((float)(WX(p.Lon, z) - x0), (float)(WY(p.Lat, z) - y0)); }
        /// <summary>Posicion en pantalla de la punta del marcador guardado (null si esta fuera de la vista o la capa esta apagada). Publico para las autopruebas.</summary>
        public PointF? ScreenOfSaved(long id) { if (!LayerSaved) return null; foreach (var p in _saved) if (p.Id == id) { var q = PinAt(p, _z); return q.X >= 0 && q.Y >= 0 && q.X <= Width && q.Y <= Height ? q : (PointF?)null; } return null; }
        private long HitSaved(Point at)
        {
            if (!LayerSaved) return -1; float R = T.S(13), best = float.MaxValue; long id = -1;
            foreach (var p in _saved) { var q = PinAt(p, _z); float dx = at.X - q.X, dy = at.Y - (q.Y - T.S(8)); float d = dx * dx + dy * dy; if (d <= R * R && d < best) { best = d; id = p.Id; } }
            return id;
        }
        private void DrawSaved(Graphics g, Func<double, double, PointF> P)
        {
            if (!LayerSaved || _saved.Count == 0) return; bool only = Isolated && _savedSel >= 0;
            using (var fb = new SolidBrush(SavedColor)) using (var op = new Pen(Color.FromArgb(0x20, 0x20, 0x20), 1.4f)) using (var lb = new SolidBrush(Color.FromArgb(0xE0, 0x20, 0x20, 0x20))) using (var tb = new SolidBrush(T.Text))
                foreach (var p in _saved)
                {
                    if (only && p.Id != _savedSel) continue;
                    var q = P(p.Lat, p.Lon); if (q.X < -30 || q.Y < -40 || q.X > Width + 30 || q.Y > Height + 30) continue; float w = T.S(8), h = T.S(20);
                    var poly = new[] { new PointF(q.X, q.Y), new PointF(q.X - w, q.Y - h * 0.55f), new PointF(q.X - w, q.Y - h), new PointF(q.X + w, q.Y - h), new PointF(q.X + w, q.Y - h * 0.55f) };      // marcador de guardado: banderin con la punta hacia la posicion
                    g.FillPolygon(fb, poly); g.DrawPolygon(op, poly);
                    if (p.Id == _savedSel) using (var pw = new Pen(Color.White, T.S(2f))) g.DrawPolygon(pw, poly);
                    string lab = string.IsNullOrEmpty(p.Name) ? p.Call : p.Name + " · " + p.Call; bool left = Width - (q.X + w) < T.S(560) && q.X > T.S(260);          // cerca del borde derecho (donde esta la ficha) el rotulo va a la izquierda del marcador, con su nombre completo
                    float lw = left ? Math.Min(T.S(240), q.X - w - T.S(14)) : Math.Min(T.S(240), Math.Max(T.S(80), Width - (q.X + w + T.S(12)))); var sz = g.MeasureString(lab, T.Small, (int)lw); float lx = left ? q.X - w - T.S(3) - Math.Min(lw, sz.Width) : q.X + w + T.S(3), ly = q.Y - h; g.FillRectangle(lb, lx - 2, ly, Math.Min(lw, sz.Width) + 4, sz.Height); g.DrawString(lab, T.Small, tb, new RectangleF(lx, ly, lw, sz.Height));
                }
        }

        private void DrawTrackChip(Graphics g)
        {
            if (_track.Count == 0) return; string tx = _trackLabel.Length > 0 ? _trackLabel : "Trayectoria · " + _track.Count + " posiciones"; int maxW = Math.Max(T.S(140), Math.Min(Width - T.S(80), T.S(440))); var sz = g.MeasureString(tx, T.Small, maxW); bool multi = sz.Height > T.S(24); float x = T.S(8) + (multi ? T.S(72) : 0), y = Height - T.S(24) - (ShowLegend ? T.S(24) : 0) - Math.Max(0, sz.Height - T.S(18));          // varias lineas: se corre a la derecha de la escala para no taparla
            using (var bb = new SolidBrush(Color.FromArgb(0xD8, 0x20, 0x20, 0x20))) g.FillRectangle(bb, x - 4, y - 2, sz.Width + T.S(34), Math.Max(T.S(20), sz.Height + T.S(3)));
            using (var p = new Pen(TrackColor, T.S(2.4f))) { g.DrawLine(p, x, y + T.S(9), x + T.S(18), y + T.S(9)); using (var b = new SolidBrush(TrackColor)) g.FillEllipse(b, x + T.S(9) - T.S(3), y + T.S(9) - T.S(3), T.S(6), T.S(6)); }
            using (var tb = new SolidBrush(T.Text)) g.DrawString(tx, T.Small, tb, new RectangleF(x + T.S(22), y, maxW, sz.Height));
        }

        private static PointF Bez(PointF a, PointF c, PointF b, float t) { float u = 1 - t; return new PointF(u * u * a.X + 2 * u * t * c.X + t * t * b.X, u * u * a.Y + 2 * u * t * c.Y + t * t * b.Y); }

        private static float Dist(PointF a, PointF b) { float dx = b.X - a.X, dy = b.Y - a.Y; return (float)Math.Sqrt(dx * dx + dy * dy); }

        private void DrawFlow(Graphics g, Flow f, Func<double, double, PointF> P)
        {
            Color col = f.Repeat ? RepeatColor : f.Tx ? TxColor : f.Prior ? PriorColor : RxColor; double age = (DateTime.UtcNow - f.Start).TotalSeconds, dur = f.Tx || f.Repeat ? ConfirmAnimSeconds : RxAnimSeconds; bool anim = f.Animate && age >= 0 && age < dur;
            // cada tramo (a → b) de cada recorrido: curva semicurva; la animacion recorre TODOS los tramos en orden, una sola vez
            var curves = new List<(PointF A, PointF C, PointF B, float Len)>();
            foreach (var leg in f.Legs) for (int i = 0; i + 1 < leg.Count; i++)
                {
                    PointF a = P(leg[i].Lat, leg[i].Lon), b = P(leg[i + 1].Lat, leg[i + 1].Lon); float len = Dist(a, b); if (len < T.S(6)) continue;
                    float k = (f.Repeat ? 0.4f : 0.2f) * len; float dx = b.X - a.X, dy = b.Y - a.Y;          // curva mas abierta: no tapa la recepcion ni una TX propia del mismo tramo
                    curves.Add((a, new PointF((a.X + b.X) / 2 - dy / len * k, (a.Y + b.Y) / 2 + dx / len * k), b, len));
                }
            if (curves.Count == 0) return;
            float total = curves.Sum(c => c.Len), shown = anim ? total * (float)(1 - Math.Pow(1 - age / dur, 2)) : total; PointF head = curves[0].A; float done = 0;
            foreach (var c in curves)
            {
                if (done >= shown) break; float frac = Math.Min(1f, (shown - done) / c.Len); done += c.Len; int n = Math.Max(8, Math.Min(40, (int)(c.Len / 12))); var pts = new List<PointF>();
                for (int i = 0; i <= n; i++) pts.Add(Bez(c.A, c.C, c.B, frac * i / n)); if (pts.Count < 2) continue; head = pts[pts.Count - 1];
                if (anim) using (var pg = new Pen(Color.FromArgb(70, col), T.S(7))) { pg.StartCap = pg.EndCap = LineCap.Round; g.DrawLines(pg, pts.ToArray()); }
                using (var p = new Pen(Color.FromArgb(anim ? 235 : f.Prior ? 170 : f.Tx || f.Repeat ? 200 : 140, col), anim ? T.S(2.6f) : T.S(1.6f))) { p.StartCap = p.EndCap = LineCap.Round; if (f.Prior || f.Later || f.Cover && f.ViaDigi) { p.StartCap = p.EndCap = LineCap.Flat; p.DashStyle = DashStyle.Custom; p.DashPattern = f.Later && f.Igate ? new[] { T.S(12) / p.Width, T.S(5) / p.Width, T.S(2.5f) / p.Width, T.S(5) / p.Width } : new[] { T.S(12) / p.Width, T.S(7) / p.Width }; } if (f.Cover) p.Width = T.S(2.2f); g.DrawLines(p, pts.ToArray()); }
                if (frac >= 1f && !anim)
                {      // punta discreta en cada tramo: sentido del recorrido
                    var q = Bez(c.A, c.C, c.B, 0.62f); var q2 = Bez(c.A, c.C, c.B, 0.66f); float ang = (float)Math.Atan2(q2.Y - q.Y, q2.X - q.X), s = T.S(5);
                    using (var br = new SolidBrush(Color.FromArgb(160, col))) g.FillPolygon(br, new[] { new PointF(q.X + (float)Math.Cos(ang) * s, q.Y + (float)Math.Sin(ang) * s), new PointF(q.X + (float)Math.Cos(ang + 2.5) * s, q.Y + (float)Math.Sin(ang + 2.5) * s), new PointF(q.X + (float)Math.Cos(ang - 2.5) * s, q.Y + (float)Math.Sin(ang - 2.5) * s) });
                }
            }
            if (anim) using (var hb = new SolidBrush(Color.White)) { float r = T.S(4); g.FillEllipse(hb, head.X - r, head.Y - r, 2 * r, 2 * r); }
            if (f.Partial && !anim)
            {      // «Ruta parcial»: solo se dibujan los tramos comprobables; los saltos desconocidos no se unen
                var m = Bez(curves[0].A, curves[0].C, curves[0].B, 0.5f); var tx = "Ruta parcial"; var sz = g.MeasureString(tx, T.Small);
                using (var bb = new SolidBrush(Color.FromArgb(0xD8, 0x20, 0x20, 0x20))) g.FillRectangle(bb, m.X - 2, m.Y - sz.Height - 2, sz.Width + 4, sz.Height);
                using (var tb = new SolidBrush(col)) g.DrawString(tx, T.Small, tb, m.X, m.Y - sz.Height - 2);
            }
        }

        private void DrawHalos(Graphics g, Func<double, double, PointF> P)
        {
            var now = DateTime.UtcNow; float maxR = T.S(110);
            foreach (var h in _halos)
            {
                double age = (now - h.Start).TotalSeconds; if (age < 0 || age >= HaloSeconds) continue; var q = P(h.Lat, h.Lon);
                for (int k = 0; k < 3; k++)
                {
                    double ph = (age - k * 0.55) / (HaloSeconds - 1.1); if (ph <= 0 || ph >= 1) continue; float r = (float)ph * maxR + T.S(10);
                    using (var p = new Pen(Color.FromArgb((int)(210 * (1 - ph)), h.Repeat ? RepeatColor : TxColor), T.S(2.6f))) g.DrawEllipse(p, q.X - r, q.Y - r, 2 * r, 2 * r);
                    using (var b = new SolidBrush(Color.FromArgb((int)(34 * (1 - ph)), h.Repeat ? RepeatColor : TxColor))) g.FillEllipse(b, q.X - r, q.Y - r, 2 * r, 2 * r);
                }
            }
        }

        private void DrawLegend(Graphics g)
        {
            var items = new List<(string Text, int Kind)>(); if (LayerRx) items.Add(("RX por RF (tramo final)", 0)); if (LayerRx && LayerPrior) items.Add(("Saltos previos por digi", 3)); if (LayerTx) { items.Add(("Emisión TX", 1)); items.Add(("TX recibida", 2)); if (_flows.Any(f => f.Later && !f.Igate && !f.Repeat)) items.Add(("Posterior: digi", 5)); if (_flows.Any(f => f.Later && f.Igate && !f.Repeat)) items.Add(("Posterior: iGate", 6)); if (_flows.Any(f => f.Repeat)) items.Add(("Retransmisión recibida", 4)); }
            if (items.Count == 0) return; float x = T.S(8), y = Height - T.S(24);
            using (var bb = new SolidBrush(Color.FromArgb(0xD8, 0x20, 0x20, 0x20))) { float w = T.S(16); foreach (var it in items) w += g.MeasureString(it.Text, T.Small).Width + T.S(34) + (it.Kind == 3 || it.Kind >= 5 ? T.S(13) : 0); g.FillRectangle(bb, x - 4, y - 2, w, T.S(20)); }
            foreach (var it in items)
            {
                float ix = x, iy = y + T.S(9);
                if (it.Kind == 0) using (var p = new Pen(RxColor, T.S(2.4f))) g.DrawLine(p, ix, iy, ix + T.S(18), iy);
                else if (it.Kind == 3 || it.Kind >= 5) using (var p = new Pen(it.Kind == 3 ? PriorColor : TxColor, T.S(1.6f)) { StartCap = LineCap.Flat, EndCap = LineCap.Flat, DashStyle = DashStyle.Custom, DashPattern = it.Kind == 6 ? new[] { (float)T.S(12) / T.S(1.6f), (float)T.S(5) / T.S(1.6f), (float)T.S(2.5f) / T.S(1.6f), (float)T.S(5) / T.S(1.6f) } : new[] { (float)T.S(12) / T.S(1.6f), (float)T.S(7) / T.S(1.6f) } }) g.DrawLine(p, ix, iy, ix + T.S(31), iy);          // dos guiones completos
                else if (it.Kind == 1) { using (var p = new Pen(TxColor, T.S(1.8f))) { g.DrawEllipse(p, ix + T.S(3), iy - T.S(6), T.S(12), T.S(12)); g.DrawEllipse(p, ix + T.S(7), iy - T.S(2), T.S(4), T.S(4)); } }
                else using (var p = new Pen(it.Kind == 4 ? RepeatColor : TxColor, T.S(2.4f))) g.DrawLine(p, ix, iy, ix + T.S(18), iy);
                using (var tb = new SolidBrush(T.Text)) g.DrawString(it.Text, T.Small, tb, x + T.S(22) + (it.Kind == 3 || it.Kind >= 5 ? T.S(13) : 0), y); x += g.MeasureString(it.Text, T.Small).Width + T.S(34) + (it.Kind == 3 || it.Kind >= 5 ? T.S(13) : 0);
            }
        }

        /// <summary>Resalta una estacion (como al elegirla en una lista) sin mover la vista.</summary>
        public void SetSelected(string call) { call = call ?? ""; if (call == _sel) return; _sel = call; _tip = null; _hover = null; Invalidate(); }

        // ---- zona visible: el Resumen la usa para suscribir APRS-IS a lo que se ve en el mapa
        /// <summary>La vista (centro, zoom o tamaño) cambio desde la ultima notificacion.</summary>
        public event Action ViewChanged;
        private double _vLat = double.NaN, _vLon = double.NaN; private int _vZ = -1, _vW, _vH;
        /// <summary>Limites de la zona visible (norte, oeste, sur, este) en grados. false si el mapa aun no tiene tamaño.</summary>
        public bool TryGetBounds(out double north, out double west, out double south, out double east)
        {
            if (CzActive && _czBounds.HasValue) { north = _czBounds.Value.N; west = _czBounds.Value.W; south = _czBounds.Value.S; east = _czBounds.Value.E; return true; }
            north = west = south = east = 0; if (Width < 60 || Height < 60 || !(_fitted || _userMoved)) return false;      // antes de la primera vista (centro 0,0 y zoom mundial) no hay zona real
            double x0 = WX(_cLon, _z) - Width / 2.0, y0 = WY(_cLat, _z) - Height / 2.0;
            north = LatOf(y0, _z); south = LatOf(y0 + Height, _z); west = LonOf(x0, _z); east = LonOf(x0 + Width, _z);
            return !(double.IsNaN(north + south + west + east));
        }

        // ---- estado consultable (interfaz y autopruebas)
        public int Zoom { get { return _z; } }
        public double CenterLat { get { return _cLat; } }
        public double CenterLon { get { return _cLon; } }
        public string SelectedCall { get { return _sel; } }
        public int PointCount { get { return _pts.Count; } }
        public bool IsEmph(string call) { foreach (var p in _pts) if (string.Equals(p.Call, call, StringComparison.OrdinalIgnoreCase)) return p.Emph; return false; }
        public int TilesLoaded { get { return _tileOk; } }
        public int TilesFailed { get { return _tileFail; } }
        public string TileError { get { return _tileErr; } }
        /// <summary>Estado de las teselas para el usuario: vacio si todo bien; «Cargando teselas…» mientras se descargan; aviso de falta de conexion con la causa si fallaron hace poco.</summary>
        public string TileState
        {
            get
            {
                if ((DateTime.UtcNow - _lastFail).TotalSeconds < 70 && _lastFail > _lastOk) return "Sin conexión a las teselas (" + _tileFail + " fallo" + (_tileFail == 1 ? "" : "s") + (_tileErr.Length > 0 ? "; último: " + _tileErr : "") + "): solo se muestran las teselas vigentes de la caché";
                int n; lock (_lk) n = _pending.Count; return n > 0 ? "Cargando teselas… (" + n + ")" : "";
            }
        }

        /// <summary>Posicion en pantalla del marcador de una estacion (null si no esta en el mapa o fuera de la vista).</summary>
        public PointF? ScreenOf(string call)
        {
            double x0 = WX(_cLon, _z) - Width / 2.0, y0 = WY(_cLat, _z) - Height / 2.0;
            foreach (var p in _pts) if (p.Call == call) { var q = new PointF((float)(WX(p.Lon, _z) - x0), (float)(WY(p.Lat, _z) - y0)); return q.X < 0 || q.Y < 0 || q.X > Width || q.Y > Height ? (PointF?)null : q; }
            return null;
        }

        // ---- acciones de los botones (tambien publicas para las autopruebas)
        public void ZoomStep(int delta) { if (CzActive) { CzView(new { type = "view", cmd = "press", id = delta > 0 ? "in" : "out" }); return; } ZoomAt(new Point(Width / 2, Height / 2), delta); }
        /// <summary>Ajusta la vista para que se vean todas las estaciones con posicion.</summary>
        public void FitView() { if (CzActive) { _userMoved = false; CzView(new { type = "view", cmd = "fit" }); return; } _userMoved = false; _fitted = false; _fitRequest = true; _tip = null; _hover = null; Invalidate(); }      // «Ajustar vista» ve TODAS las estaciones (con o sin posicion propia)
        /// <summary>Centra el mapa en la estacion seleccionada (si tiene posicion). false si no hay seleccion o no tiene posicion.</summary>
        public bool CenterOnSelected()
        {
            if (CzActive) { if (!HasSelPos()) return false; CzView(new { type = "view", cmd = "press", id = "center" }); return true; }
            foreach (var p in _pts) if (p.Call == _sel) { _cLat = p.Lat; _cLon = p.Lon; if (_z < LabelZ) _z = 12; _userMoved = true; _tip = null; _hover = null; Invalidate(); return true; }
            return false;
        }
        private string _statusText = "";
        /// <summary>Texto de estado que muestra el mapa arriba a la izquierda (avisos, teselas, estacion sin posicion).</summary>
        public string StatusText { get { return _statusText; } }
        /// <summary>Lineas de la informacion flotante de una estacion (null si no esta en el mapa).</summary>
        public string[] TipLines(string call) { foreach (var p in _pts) if (p.Call == call) { var gr = new Grp(); gr.M.Add(p); return TipOf(gr); } return null; }
        private bool HasSelPos() { foreach (var p in _pts) if (p.Call == _sel) return true; return false; }

        private struct MBtn { public Rectangle R; public string Id, Tip; public bool On; }
        private List<MBtn> Btns()
        {
            var l = new List<MBtn>(); int sz = T.S(28), g = T.S(4), x = Width - sz - T.S(8), y = T.S(8);
            Action<string, string, bool> add = (id, tip, on) => { l.Add(new MBtn { R = new Rectangle(x, y, sz, sz), Id = id, Tip = tip, On = on }); y += sz + g; };
            add("in", "Acercar (también: rueda del ratón o doble clic)", _z < MaxZ); add("out", "Alejar", _z > MinZ);
            add("fit", "Ajustar la vista para ver todas las estaciones", _pts.Count > 0); add("center", "Centrar en la estación seleccionada", HasSelPos());
            add("home", _home.HasValue ? "Volver a la vista de mi estación" + (_homeLabel.Length > 0 ? " (" + _homeLabel + ")" : "") : "Volver a mi estación (sin posición propia válida)", _home.HasValue);
            add("hist", "Historial de la estación seleccionada", _sel.Length > 0);
            return l;
        }
        private int BtnAt(Point m) { if (HideButtons) return -1; var b = Btns(); for (int i = 0; i < b.Count; i++) if (b[i].R.Contains(m)) return i; return -1; }
        /// <summary>Descripcion (tooltip) de un boton por su id: in, out, fit, center, home, hist.</summary>
        public string ButtonTip(string id) { foreach (var b in Btns()) if (b.Id == id) return b.Tip; return null; }
        public int ButtonCount { get { return Btns().Count; } }
        public Size ButtonSize { get { var b = Btns(); return b.Count > 0 ? b[0].R.Size : Size.Empty; } }
        /// <summary>Texto del tooltip que se muestra ahora (boton bajo el cursor), o vacio.</summary>
        public string HoverTip { get { var b = Btns(); return _hotBtn >= 0 && _hotBtn < b.Count ? b[_hotBtn].Tip : ""; } }
        /// <summary>Pulsa un boton por su id: lo mismo que el clic del raton. false si esta desactivado.</summary>
        public bool Press(string id)
        {
            foreach (var b in Btns()) if (b.Id == id)
            {
                if (!b.On) return false;
                if (CzActive && id != "hist") { CzView(new { type = "view", cmd = "press", id }); return true; }
                switch (id) { case "in": ZoomStep(1); break; case "out": ZoomStep(-1); break; case "fit": FitView(); break; case "center": CenterOnSelected(); break; case "home": GoHome(); break; case "hist": HistoryRequested?.Invoke(_sel); break; }
                return true;
            }
            return false;
        }

        // ---- estacion propia como referencia de la vista
        /// <summary>Define (o quita, con null) la posicion de la estacion propia. Si el usuario aun no ha navegado y la vista no se habia centrado en ella, el mapa se centra con zoom regional; despues nunca se recentra solo.
        /// <paramref name="label"/>: con posicion, descripcion para el boton; sin posicion, el motivo que se muestra en el mapa.</summary>
        public void SetHome(double? lat, double? lon, string label)
        {
            var nh = lat.HasValue && lon.HasValue ? ((double, double)?)(lat.Value, lon.Value) : null; _homeLabel = label ?? "";
            if (nh == null) { _home = null; _homeApplied = false; }
            else { _home = nh; if (!_homeApplied && !_userMoved) _fitted = false; }
            Invalidate();
        }
        public bool HasHome { get { return _home.HasValue; } }
        /// <summary>Vuelve a la vista de la estacion propia (centrada, zoom regional). false si no hay posicion propia valida.</summary>
        public bool GoHome()
        {
            if (!_home.HasValue) return false;
            if (CzActive) { CzView(new { type = "view", cmd = "press", id = "home" }); return true; }
            _cLat = _home.Value.Lat; _cLon = _home.Value.Lon; _z = HomeZoom; _homeApplied = true; _fitted = true; _userMoved = true; _tip = null; _hover = null; Invalidate(); return true;
        }
        /// <summary>Acción explícita del usuario sobre una estacion de la lista: la muestra (centrada) sin cambiar el zoom si ya es razonable.</summary>
        public bool CenterOn(string call)
        {
            if (CzActive) { foreach (var p in _pts) if (p.Call == call) { CzView(new { type = "view", cmd = "set", lat = p.Lat, lon = p.Lon, z = Math.Max(_czZ, LabelZ + 3) }); return true; } return false; }
            foreach (var p in _pts) if (p.Call == call) { _cLat = p.Lat; _cLon = p.Lon; if (_z < LabelZ) _z = 12; _userMoved = true; _tip = null; _hover = null; Invalidate(); return true; }
            return false;
        }
        /// <summary>Centra el mapa en unas coordenadas (accion explicita del usuario, p. ej. «Buscar indicativo»); el zoom solo sube si esta por debajo de <paramref name="minZoom"/>.</summary>
        /// <summary>Encuadre exacto (puede alejar): lo usa «Ver en el mapa» de un record.</summary>
        public void ViewAt(double lat, double lon, int zoom)
        {
            zoom = Math.Max(MinZ, Math.Min(MaxZ, zoom));
            if (CzActive) { CzView(new { type = "view", cmd = "set", lat, lon, z = zoom }); return; }
            _cLat = lat; _cLon = lon; _z = zoom; _fitted = true; _userMoved = true; _tip = null; _hover = null; _fanKey = ""; Invalidate();
        }
        public void CenterAt(double lat, double lon, int minZoom)
        {
            if (CzActive) { CzView(new { type = "view", cmd = "set", lat, lon, z = Math.Max(_czZ, minZoom) }); return; }
            _cLat = lat; _cLon = lon; if (_z < minZoom) _z = minZoom; _fitted = true; _userMoved = true; _tip = null; _hover = null; _fanKey = ""; Invalidate();
        }
        /// <summary>Coordenadas con las que se dibuja el marcador de una estacion (null si no esta en el mapa). Para las autopruebas de procedencia.</summary>
        public (double Lat, double Lon)? PositionOf(string call) { foreach (var p in _pts) if (string.Equals(p.Call, call, StringComparison.OrdinalIgnoreCase)) return (p.Lat, p.Lon); return null; }
        internal Pt? PtOf(string call) { foreach (var p in _pts) if (string.Equals(p.Call, call, StringComparison.OrdinalIgnoreCase)) return p; return null; }
        public int CountOf(string call) { int n = 0; foreach (var p in _pts) if (string.Equals(p.Call, call, StringComparison.OrdinalIgnoreCase)) n++; return n; }

        /// <summary>Puntos validos; sel = estacion destacada (NO mueve la vista: para eso estan «Centrar» y la seleccion explicita en la lista); note = aviso.</summary>
        public void SetData(List<Pt> pts, string sel, string note)
        {
            bool changed = !string.Equals(sel ?? "", _sel, StringComparison.Ordinal); _pts = pts; _sel = sel ?? ""; _note = note ?? "";
            if (changed) { _tip = null; _hover = null; }
            Invalidate();
        }

        // ---- proyeccion Web Mercator (teselas de 256 px)
        private static double WX(double lon, int z) { return (lon + 180) / 360 * (256.0 * (1 << z)); }
        private static double WY(double lat, int z) { double s = Math.Sin(Math.Max(-85.0511, Math.Min(85.0511, lat)) * Math.PI / 180); return (0.5 - Math.Log((1 + s) / (1 - s)) / (4 * Math.PI)) * (256.0 * (1 << z)); }
        private static double LonOf(double x, int z) { return x / (256.0 * (1 << z)) * 360 - 180; }
        private static double LatOf(double y, int z) { double n = Math.PI - 2 * Math.PI * y / (256.0 * (1 << z)); return 180 / Math.PI * Math.Atan(0.5 * (Math.Exp(n) - Math.Exp(-n))); }

        private void FitAll()
        {
            if (_pts.Count == 0 || Width < 60 || Height < 60) return;
            double a = 90, b = -90, c = 180, d = -180;
            foreach (var p in _pts) { a = Math.Min(a, p.Lat); b = Math.Max(b, p.Lat); c = Math.Min(c, p.Lon); d = Math.Max(d, p.Lon); }
            int z = MaxZ - 1; for (; z > MinZ; z--) if (WX(d, z) - WX(c, z) <= Width * 0.8 && WY(a, z) - WY(b, z) <= Height * 0.8) break;
            _z = z; _cLon = LonOf((WX(c, z) + WX(d, z)) / 2, z); _cLat = LatOf((WY(a, z) + WY(b, z)) / 2, z); _fitted = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (CzActive) { e.Graphics.Clear(T.Track); return; }      // el dibujo lo hace Cesium (SCENE2D)
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Track);
            if (_fitRequest) { _fitRequest = false; FitAll(); }
            else if (!_fitted && !_userMoved)
            {
                if (_home.HasValue) { _cLat = _home.Value.Lat; _cLon = _home.Value.Lon; _z = HomeZoom; _homeApplied = true; _fitted = true; }      // vista inicial: mi estacion, zoom regional
                else FitAll();                                                                                                                        // sin posicion propia: las estaciones recibidas (o vista general si no hay ninguna)
            }
            int W = Width, H = Height, z = _z, n = 1 << z; double cx = WX(_cLon, z), cy = WY(_cLat, z), x0 = cx - W / 2.0, y0 = cy - H / 2.0;
            if (W > 60 && H > 60 && (_vZ != z || _vW != W || _vH != H || Math.Abs(_vLat - _cLat) > 1e-9 || Math.Abs(_vLon - _cLon) > 1e-9))      // la vista cambio (mover, zoom, redimensionar, ajustar): lo sabe quien se suscribe a la zona visible
            { _vZ = z; _vW = W; _vH = H; _vLat = _cLat; _vLon = _cLon; try { ViewChanged?.Invoke(); } catch (Exception) { } }
            var want = new HashSet<long>(); long now = ++_tick;
            g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half;      // evita costuras entre teselas
            using (var gp = new Pen(Color.FromArgb(0x2A, 0x2E, 0x33)))
                for (int ty = (int)Math.Floor(y0 / 256); ty <= (int)Math.Floor((y0 + H) / 256); ty++)
                    for (int tx = (int)Math.Floor(x0 / 256); tx <= (int)Math.Floor((x0 + W) / 256); tx++)
                    {
                        if (ty < 0 || ty >= n) continue; int wx = ((tx % n) + n) % n; long key = ((long)z << 56) | ((long)wx << 28) | (uint)ty; want.Add(key);
                        var dst = new Rectangle((int)Math.Round(tx * 256 - x0), (int)Math.Round(ty * 256 - y0), 256, 256); Tile t; bool need;
                        lock (_lk) { need = !_mem.TryGetValue(key, out t) || t.Expires < DateTime.UtcNow; if (t != null) t.Stamp = now; }
                        if (need) StartLoad(z, wx, ty, key);
                        bool show; lock (_lk) show = t != null && t.Img != null && (t.Expires >= DateTime.UtcNow || _pending.Contains(key));      // vencida: solo mientras se revalida
                        if (show) { if (_dark) g.DrawImage(t.Img, Rectangle.Round(dst), 0, 0, t.Img.Width, t.Img.Height, GraphicsUnit.Pixel, DarkAttr()); else g.DrawImage(t.Img, dst); } else g.DrawRectangle(gp, dst);
                    }
            _wanted = want;
            // marcadores: simbolo APRS de cada estacion (generico si falta o es invalido); la estacion propia siempre aparte y encima
            Func<Pt, PointF> P = p => new PointF((float)(WX(p.Lon, z) - x0), (float)(WY(p.Lat, z) - y0)); Pt? sel = null; float ds = T.S(24), r = ds / 2f;
            Func<double, double, PointF> PL = (la, lo) => new PointF((float)(WX(lo, z) - x0), (float)(WY(la, z) - y0));
            DrawTrack(g, PL);
            DrawMeasure(g, PL);
            bool iso = Isolated;
            if (!iso) foreach (var f in _flows) DrawFlow(g, f, PL);
            DrawSaved(g, PL);
            if (LayerTx && !iso) DrawHalos(g, PL);
            if (!iso) foreach (var p in _pts) if (p.Call == _sel && !p.Own) { sel = p; break; }
            if (!iso) using (var pb = new SolidBrush(T.Accent)) using (var po = new Pen(Color.White, 1.2f)) using (var lb = new SolidBrush(Color.FromArgb(0xD8, 0x20, 0x20, 0x20))) using (var tb = new SolidBrush(T.Text)) using (var wb = new SolidBrush(Color.White))
                {
                    var labelRects = new List<RectangleF>(); var groups = Group(z, x0, y0); Grp fanned = null;
                    foreach (var gr in groups) if (gr.M.Count > 1 && FanKeyOf(gr) == _fanKey) { fanned = gr; break; }
                    foreach (var gr in groups)
                    {
                        var q = gr.C;
                        if (gr.M.Count > 1)
                        {      // pila de estaciones que se pisan: se dibuja la mas reciente (o la seleccionada) con su cantidad; clic = desplegar cada una
                            if (ReferenceEquals(gr, fanned)) { using (var fp = new Pen(Color.FromArgb(0xAA, T.Accent), 1.4f)) g.DrawEllipse(fp, q.X - T.S(4), q.Y - T.S(4), T.S(8), T.S(8)); continue; }
                            var top = gr.M[0]; foreach (var m in gr.M) if (m.Call == _sel) { top = m; break; }
                            SymbolArt.Draw(g, AprsSymbol.Parse(top.Symbol), q.X, q.Y, ds);
                            if (top.Call == _sel) using (var pw = new Pen(T.Warn, 2.2f)) g.DrawEllipse(pw, q.X - r - T.S(3), q.Y - r - T.S(3), 2 * (r + T.S(3)), 2 * (r + T.S(3)));
                            string nt = gr.M.Count > 99 ? "99+" : gr.M.Count.ToString(); var ns = g.MeasureString(nt, T.SmallB); float bw0 = Math.Max(T.S(13), ns.Width + 4), bh0 = T.S(13); var br0 = new RectangleF(q.X + r - bw0 * 0.55f, q.Y - r - bh0 * 0.45f, bw0, bh0);
                            g.FillRectangle(pb, br0); g.DrawRectangle(po, br0.X, br0.Y, br0.Width, br0.Height); g.DrawString(nt, T.SmallB, wb, br0.X + (br0.Width - ns.Width) / 2, br0.Y + (br0.Height - ns.Height) / 2);
                            continue;
                        }
                        if (gr.M[0].Call == _sel) continue;
                        if (gr.M[0].Emph) using (var pe = new Pen(TxColor, T.S(2.6f))) g.DrawEllipse(pe, q.X - r - T.S(4), q.Y - r - T.S(4), 2 * (r + T.S(4)), 2 * (r + T.S(4)));          // receptor confirmado de nuestra TX
                        else if (gr.M[0].Ref) using (var pe = new Pen(Color.FromArgb(0xE0, RxColor), T.S(1.8f)) { DashStyle = DashStyle.Dash }) g.DrawEllipse(pe, q.X - r - T.S(3), q.Y - r - T.S(3), 2 * (r + T.S(3)), 2 * (r + T.S(3)));      // posicion de REFERENCIA (no la del paquete): anillo discontinuo
                        SymbolArt.Draw(g, AprsSymbol.Parse(gr.M[0].Symbol), q.X, q.Y, ds);
                        if (z >= LabelZ || gr.M[0].Emph) LabelFree(g, gr.M[0].Call, q, r, lb, tb, labelRects);
                    }
                    _selInFan = fanned != null && fanned.M.Exists(m => m.Call == _sel);
                    if (fanned != null)
                    {      // pila desplegada: panel en lista junto al punto real; clic sobre una fila la selecciona
                        RectangleF pn; fanned.Fan = FanLayout(fanned, ds, out pn); fanned.Panel = pn;
                        using (var lp = new Pen(Color.FromArgb(0xC0, T.Accent), 1.4f)) { g.DrawLine(lp, fanned.C, new PointF(fanned.C.X < pn.X ? pn.X : pn.Right, Math.Max(pn.Y, Math.Min(pn.Bottom, fanned.C.Y)))); g.DrawEllipse(lp, fanned.C.X - T.S(5), fanned.C.Y - T.S(5), T.S(10), T.S(10)); }
                        using (var bb = new SolidBrush(Color.FromArgb(0xF4, 0x20, 0x20, 0x20))) using (var bp = new Pen(T.Accent)) { g.FillRectangle(bb, pn); g.DrawRectangle(bp, pn.X, pn.Y, pn.Width, pn.Height); }
                        foreach (var f in fanned.Fan)
                        {
                            bool isSel = f.P.Call == _sel; if (isSel) using (var sb = new SolidBrush(Color.FromArgb(0x55, T.Warn))) g.FillRectangle(sb, f.Row.X + 1, f.Row.Y + 1, f.Row.Width - 2, f.Row.Height - 2);
                            SymbolArt.Draw(g, AprsSymbol.Parse(f.P.Symbol), f.At.X, f.At.Y, ds * 0.9f);
                            g.DrawString(f.P.Call, isSel ? T.SmallB : T.Small, isSel ? wb : tb, f.Row.X + ds + T.S(6), f.Row.Y + (f.Row.Height - g.MeasureString(f.P.Call, T.Small).Height) / 2);
                        }
                    }
                }
            if (sel.HasValue && !_selInFan)
            {
                var q = P(sel.Value); float R = r + T.S(4);
                using (var pw = new Pen(T.Warn, 2.2f)) using (var bw = new SolidBrush(T.Warn)) using (var lb = new SolidBrush(Color.FromArgb(0xE8, 0x20, 0x20, 0x20)))
                { g.DrawEllipse(pw, q.X - R, q.Y - R, 2 * R, 2 * R); SymbolArt.Draw(g, AprsSymbol.Parse(sel.Value.Symbol), q.X, q.Y, ds); Label(g, sel.Value.Call, q, R, lb, bw, true); }
            }
            if (!iso) foreach (var p in _pts) if (p.Own)
            {
                var q = P(p); if (q.X < -40 || q.Y < -40 || q.X > W + 40 || q.Y > H + 40) continue; float R = r + T.S(5);
                using (var pg = new Pen(T.Ok, 2.6f)) using (var lb = new SolidBrush(Color.FromArgb(0xEE, 0x20, 0x20, 0x20))) using (var gb = new SolidBrush(T.Ok))
                {
                    if (p.Call == _sel) using (var pw = new Pen(T.Warn, 2.2f)) g.DrawEllipse(pw, q.X - R - T.S(3), q.Y - R - T.S(3), 2 * (R + T.S(3)), 2 * (R + T.S(3)));
                    g.DrawEllipse(pg, q.X - R, q.Y - R, 2 * R, 2 * R); SymbolArt.Draw(g, AprsSymbol.Parse(p.Symbol), q.X, q.Y, ds); Label(g, "Mi estación · " + p.Call, q, R, lb, gb, true);
                }
            }
            if (_tip != null && !_drag)
            {      // informacion contextual del marcador bajo el cursor
                float tw = 0, th = 0; var sizes = new SizeF[_tip.Length];
                for (int k = 0; k < _tip.Length; k++) { sizes[k] = g.MeasureString(_tip[k], k == 0 ? T.SmallB : T.Small); tw = Math.Max(tw, sizes[k].Width); th += sizes[k].Height; }
                tw += 12; th += 8; float tx = Math.Min(Math.Max(2, _tipAt.X + T.S(12)), Math.Max(2, W - tw - 2)), ty = _tipAt.Y - th - T.S(10); if (ty < 2) ty = Math.Min(H - th - 2, _tipAt.Y + T.S(14));
                using (var bb = new SolidBrush(Color.FromArgb(0xF2, 0x20, 0x20, 0x20))) using (var bp = new Pen(T.Accent)) using (var tb = new SolidBrush(T.Text))
                {
                    g.FillRectangle(bb, tx, ty, tw, th); g.DrawRectangle(bp, tx, ty, tw, th); float yy = ty + 4;
                    for (int k = 0; k < _tip.Length; k++) { g.DrawString(_tip[k], k == 0 ? T.SmallB : T.Small, tb, tx + 6, yy); yy += sizes[k].Height; }
                }
            }
            // atribucion obligatoria de OSM, estado y avisos
            string at = "© OpenStreetMap contributors"; var sz = g.MeasureString(at, T.Small);
            using (var bb = new SolidBrush(Color.FromArgb(0xD0, 255, 255, 255))) using (var tb = new SolidBrush(Color.FromArgb(0x33, 0x33, 0x33)))
            { g.FillRectangle(bb, W - sz.Width - 6, H - sz.Height - 2, sz.Width + 6, sz.Height + 2); g.DrawString(at, T.Small, tb, W - sz.Width - 3, H - sz.Height - 1); }
            if (ShowLegend) DrawLegend(g);
            if (HideButtons) DrawScale(g);
            DrawTrackChip(g);
            string st = _pts.Count == 0 ? "Sin posición propia ni estaciones con posición válida: vista general del mapa" : TileState;
            if (!_home.HasValue && _homeLabel.Length > 0) st = _homeLabel + (_pts.Count > 0 ? " · vista ajustada a las estaciones recibidas" : "") + (st.Length > 0 && _pts.Count > 0 && st != TileState ? " · " + st : TileState.Length > 0 ? " · " + TileState : "");
            if (_sel.Length > 0 && !HasSelPos()) st = _sel + ": sin posición conocida (no aparece en el mapa)" + (st.Length > 0 ? " · " + st : "");
            else if (_pts.Count == 0 && TileState.Length > 0) st += " · " + TileState;
            if (_note.Length > 0) st = _note + (st.Length > 0 ? " · " + st : "");
            _statusText = st;
            if (st.Length > 0) using (var bb = new SolidBrush(Color.FromArgb(0xE0, T.Head))) using (var tb = new SolidBrush(T.Text))
            { float sw = Math.Min(W - T.S(100) - 12, g.MeasureString(st, T.Small).Width + 14); var rc = new RectangleF(HideButtons ? (W - sw) / 2 : 6, HideButtons ? T.S(10) : 6, sw, T.S(22)); g.FillRectangle(bb, rc); g.DrawString(st, T.Small, tb, rc, T.Fmt(StringAlignment.Near)); }
            var bl = HideButtons ? new List<MBtn>() : Btns();      // botones cuadrados con iconos: acercar, alejar, ajustar vista, centrar, mi estacion, historial
            for (int i = 0; i < bl.Count; i++)
            {
                var b = bl[i]; Color fill = !b.On ? Color.FromArgb(0xC0, T.Head) : i == _hotBtn ? T.Sel : Color.FromArgb(0xE8, T.Head);
                using (var bb = new SolidBrush(fill)) using (var bp = new Pen(i == _hotBtn && b.On ? T.Accent : T.Line)) { g.FillRectangle(bb, b.R); g.DrawRectangle(bp, b.R); }
                SymbolArt.Icon(g, b.Id, b.R, b.On ? (i == _hotBtn ? Color.White : T.Text) : Color.FromArgb(0x70, T.Muted));
            }
            if (_hotBtn >= 0 && _hotBtn < bl.Count)
            {      // descripcion del boton bajo el cursor, a su izquierda
                var b = bl[_hotBtn]; var ts = g.MeasureString(b.Tip, T.Small); var tr = new RectangleF(Math.Max(4, b.R.X - ts.Width - T.S(16)), b.R.Y + (b.R.Height - ts.Height) / 2 - 2, ts.Width + 10, ts.Height + 4);
                using (var tb = new SolidBrush(Color.FromArgb(0xF4, 0x20, 0x20, 0x20))) using (var tp = new Pen(T.Accent)) using (var tt = new SolidBrush(T.Text)) { g.FillRectangle(tb, tr); g.DrawRectangle(tp, tr.X, tr.Y, tr.Width, tr.Height); g.DrawString(b.Tip, T.Small, tt, tr.X + 5, tr.Y + 2); }
            }
        }

        private static long Key(int a, int b) { return ((long)(a + 100000) << 32) | (uint)(b + 100000); }

        private bool _selInFan;

        private static string FanKeyOf(Grp gr) { string mn = null; foreach (var m in gr.M) if (mn == null || string.CompareOrdinal(m.Call, mn) < 0) mn = m.Call; return mn + "|" + gr.M.Count; }

        /// <summary>Panel de una pila desplegada: una fila por estacion (orden alfabetico), en columnas si no caben en alto, junto al punto real (a la derecha si cabe, si no a la izquierda). Cada fila es seleccionable;
        /// nunca se solapan entre si, a ninguna escala. Devuelve las filas y el rectangulo del panel.</summary>
        private List<(Pt P, PointF At, RectangleF Row)> FanLayout(Grp gr, float ds, out RectangleF panel)
        {
            var ms = new List<Pt>(gr.M); ms.Sort((a, b) => string.CompareOrdinal(a.Call, b.Call));
            float rowH = T.S(24), colW = T.S(118), pad = T.S(4); int perCol = Math.Max(4, (int)((Height - 2 * pad) / rowH)); int cols = (ms.Count + perCol - 1) / perCol, rows = Math.Min(ms.Count, perCol);
            float w = cols * colW + 2 * pad, h = rows * rowH + 2 * pad, gap = T.S(18);
            float x = gr.C.X + gap + w <= Width - 2 ? gr.C.X + gap : Math.Max(2, gr.C.X - gap - w); float y = Math.Max(2, Math.Min(Height - h - 2, gr.C.Y - h / 2));
            panel = new RectangleF(x, y, w, h); var l = new List<(Pt, PointF, RectangleF)>();
            for (int i = 0; i < ms.Count; i++) { int c = i / perCol, r = i % perCol; var row = new RectangleF(x + pad + c * colW, y + pad + r * rowH, colW, rowH); l.Add((ms[i], new PointF(row.X + ds * 0.5f + T.S(2), row.Y + rowH / 2), row)); }
            return l;
        }

        /// <summary>Etiqueta que no se dibuja si pisaria otra ya puesta (las mas recientes ganan): a escala regional solo se rotulan las que caben, el resto se identifica al pasar el cursor o al desplegar.</summary>
        private static void LabelFree(Graphics g, string text, PointF q, float r, Brush bg, Brush fg, List<RectangleF> used)
        {
            var s = g.MeasureString(text, T.Small); var rc = new RectangleF(q.X + r + 2, q.Y - s.Height / 2, s.Width, s.Height); foreach (var u in used) if (u.IntersectsWith(rc)) return; used.Add(rc);
            g.FillRectangle(bg, rc); g.DrawString(text, T.Small, fg, rc.X, rc.Y);
        }

        /// <summary>Estaciones (sin la propia) dentro de la vista actual: el contador del Resumen sale de aqui, no del total cargado.</summary>
        public int VisibleCount
        {
            get { double n, w, s, e; if (!TryGetBounds(out n, out w, out s, out e)) return 0; int c = 0; foreach (var p in _pts) if (!p.Own && p.Lat <= n && p.Lat >= s && p.Lon >= w && p.Lon <= e) c++; return c; }
        }

        /// <summary>Agrupa por cercania en pantalla (la mitad de un simbolo): solo se agrupan los que se pisan; el resto queda cada uno en su sitio. Una pila se despliega con un clic.</summary>
        private List<Grp> Group(int z, double x0, double y0)
        {
            float d = T.S(14); var cells = new Dictionary<long, List<Grp>>(); var res = new List<Grp>();
            foreach (var p in _pts)
            {
                if (p.Own) continue;      // la estacion propia se dibuja siempre aparte (nunca dentro de un grupo)
                var q = new PointF((float)(WX(p.Lon, z) - x0), (float)(WY(p.Lat, z) - y0)); if (q.X < -30 || q.Y < -30 || q.X > Width + 30 || q.Y > Height + 30) continue;
                int cx = (int)Math.Floor(q.X / d), cy = (int)Math.Floor(q.Y / d); Grp hit = null;
                for (int a = cx - 1; a <= cx + 1 && hit == null; a++)
                    for (int b = cy - 1; b <= cy + 1 && hit == null; b++)
                    { List<Grp> l; if (cells.TryGetValue(Key(a, b), out l)) foreach (var gr in l) { float dx = gr.C.X - q.X, dy = gr.C.Y - q.Y; if (dx * dx + dy * dy <= d * d) { hit = gr; break; } } }
                if (hit == null) { hit = new Grp { C = q }; res.Add(hit); List<Grp> l2; long k = Key(cx, cy); if (!cells.TryGetValue(k, out l2)) cells[k] = l2 = new List<Grp>(); l2.Add(hit); }
                hit.M.Add(p);
            }
            return res;
        }

        private Grp HitTest(Point m)
        {
            if (Isolated) return null;          // con el recorrido aislado las estaciones no se ven ni se pueden elegir
            double x0 = WX(_cLon, _z) - Width / 2.0, y0 = WY(_cLat, _z) - Height / 2.0, best = T.S(11) * T.S(11); Grp hit = null;
            var all = Group(_z, x0, y0);
            if (_fanKey.Length > 0) foreach (var gr in all) if (gr.M.Count > 1 && FanKeyOf(gr) == _fanKey)
                    {      // pila desplegada: sus miembros (y no el punto comun) son lo que se puede elegir
                        RectangleF pn; var fan = FanLayout(gr, T.S(24), out pn);
                        foreach (var f in fan) if (f.Row.Contains(m.X, m.Y)) { var fh = new Grp { C = f.At }; fh.M.Add(f.P); return fh; }
                        if (pn.Contains(m.X, m.Y)) return new Grp { C = new PointF(pn.X, pn.Y) };      // borde del panel: no cierra ni selecciona
                    }
            foreach (var gr in all) { double dx = gr.C.X - m.X, dy = gr.C.Y - m.Y, dd = dx * dx + dy * dy; if (dd <= best) { best = dd; hit = gr; } }
            foreach (var p in _pts) if (p.Own) { double dx = WX(p.Lon, _z) - x0 - m.X, dy = WY(p.Lat, _z) - y0 - m.Y, dd = dx * dx + dy * dy; if (dd <= T.S(14) * T.S(14)) { var og = new Grp(); og.M.Add(p); og.C = new PointF((float)(WX(p.Lon, _z) - x0), (float)(WY(p.Lat, _z) - y0)); return og; } }
            return hit;
        }

        private static string[] TipOf(Grp gr)
        {
            if (gr.M.Count == 1 && gr.M[0].Own)
            {
                var o = gr.M[0]; var sy = AprsSymbol.Parse(o.Symbol);
                return new[] { "Mi estación · " + o.Call, "Posición: " + o.Lat.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) + ", " + o.Lon.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture), "Fuente: " + (o.Info ?? "perfil activo"),
                               "Símbolo: " + sy.Describe(), "Se muestra siempre; no depende de recibir mi baliza por APRS-IS" };
            }
            if (gr.M.Count == 1)
            {
                var p = gr.M[0];
                return new[] { p.Call, "Posición: " + p.Lat.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) + ", " + p.Lon.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                               "Últ. posición: " + p.LastUtc.ToString("yyyy-MM-dd HH:mm:ss") + " UTC (" + Ago(p.LastUtc) + ")", "Origen: " + (string.IsNullOrEmpty(p.Origin) ? "n/d" : p.Origin), "Símbolo: " + AprsSymbol.Parse(p.Symbol).Describe(), "Tipo: " + (p.Info ?? "n/d"), "Clic: seleccionar · Historial: ver sus paquetes" };
            }
            var l = new List<string> { gr.M.Count + " estaciones superpuestas" }; var names = new List<string>(); foreach (var m in gr.M) names.Add(m.Call); names.Sort(StringComparer.Ordinal); for (int k = 0; k < names.Count && k < 8; k++) l.Add(names[k]);
            if (names.Count > 8) l.Add("… y " + (names.Count - 8) + " más"); l.Add("Clic: desplegarlas y elegir una"); return l.ToArray();
        }

        private static string Ago(DateTime utc)
        {
            var d = DateTime.UtcNow - utc; if (d.TotalSeconds < 0) return "ahora"; if (d.TotalMinutes < 1) return "hace " + (int)d.TotalSeconds + " s"; if (d.TotalHours < 1) return "hace " + (int)d.TotalMinutes + " min";
            if (d.TotalDays < 1) return "hace " + (int)d.TotalHours + " h"; return "hace " + (int)d.TotalDays + " d";
        }

        private static void Label(Graphics g, string text, PointF q, float r, Brush bg, Brush fg, bool bold = false)
        {
            var f = bold ? T.SmallB : T.Small; var s = g.MeasureString(text, f); var rc = new RectangleF(q.X + r + 2, q.Y - s.Height / 2, s.Width, s.Height);
            g.FillRectangle(bg, rc); g.DrawString(text, f, fg, rc.X, rc.Y);
        }

        // ---- interaccion: rueda = zoom sobre el cursor, arrastre = desplazamiento, clic = seleccionar marcador
        protected override void OnMouseWheel(MouseEventArgs e) { ZoomAt(e.Location, e.Delta > 0 ? 1 : -1); }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); if (e.Button == MouseButtons.Left && BtnAt(e.Location) < 0 && HitTest(e.Location) == null) ZoomAt(e.Location, 1); }
        /// <summary>Cambia el zoom manteniendo fijo el punto de la pantalla <paramref name="at"/> (rueda, doble clic y botones +/-).</summary>
        private void ZoomAt(Point at, int delta)
        {
            _tip = null; _hover = null; _fanKey = "";
            int nz = Math.Max(MinZ, Math.Min(MaxZ, _z + delta)); if (nz == _z) return;
            double gx = WX(_cLon, _z) + at.X - Width / 2.0, gy = WY(_cLat, _z) + at.Y - Height / 2.0; double lon = LonOf(gx, _z), lat = LatOf(gy, _z);
            _z = nz; _cLon = LonOf(WX(lon, nz) - (at.X - Width / 2.0), nz); _cLat = LatOf(WY(lat, nz) - (at.Y - Height / 2.0), nz); _userMoved = true; Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            int bi = BtnAt(e.Location); if (bi >= 0) { _btnDown = bi; return; }                     // sobre un boton: no se arrastra el mapa
            _drag = true; _moved = false; _down = _last = e.Location; Capture = true; Cursor = Cursors.SizeAll;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!_drag)
            {
                int hb = BtnAt(e.Location); if (hb != _hotBtn) { _hotBtn = hb; Invalidate(); }
                if (hb >= 0) { Cursor = Btns()[hb].On ? Cursors.Hand : Cursors.Default; if (_tip != null) { _tip = null; _hover = null; Invalidate(); } return; }
                var h = HitTest(e.Location); if (h != null && h.M.Count == 0) h = null; Cursor = h != null ? Cursors.Hand : Cursors.Default;
                if (h != null && h.M.Count > 1 && FanKeyOf(h) == _fanKey) { if (_tip != null) { _tip = null; _hover = null; Invalidate(); } return; }      // la pila ya esta desplegada: sin la ventana de aviso
                if (h == null) { if (_tip != null) { _tip = null; _hover = null; Invalidate(); } }
                else if (_hover == null || _hover.C != h.C || _hover.M.Count != h.M.Count) { _hover = h; _tip = h.M.Count == 1 && !h.M[0].Own && h.M[0].Call == _sel ? null : TipOf(h); _tipAt = h.C; Invalidate(); }
                return;
            }
            if (Math.Abs(e.X - _down.X) + Math.Abs(e.Y - _down.Y) > 4) _moved = true;
            if (!_moved) return; _fanKey = "";
            double cx = WX(_cLon, _z) - (e.X - _last.X), cy = WY(_cLat, _z) - (e.Y - _last.Y); _last = e.Location; _userMoved = true;
            _cLon = LonOf(cx, _z); _cLat = Math.Max(-85, Math.Min(85, LatOf(cy, _z))); Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_btnDown >= 0) { int bi = _btnDown; _btnDown = -1; var bl = Btns(); if (bi < bl.Count && bl[bi].R.Contains(e.Location)) Press(bl[bi].Id); return; }
            if (!_drag) return; _drag = false; Capture = false; Cursor = Cursors.Default; if (_moved) return; ClickAt(e.Location);
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_hotBtn != -1) { _hotBtn = -1; Invalidate(); } if (_tip != null) { _tip = null; _hover = null; Invalidate(); } }
        /// <summary>Clic sobre el mapa (sin arrastre): selecciona la estacion, acerca un grupo o recorre las apiladas. Publico para las autopruebas.</summary>
        public void ClickAt(Point at)
        {
            if (_measure) { _meas.Add((LatOf(WY(_cLat, _z) + at.Y - Height / 2.0, _z), LonOf(WX(_cLon, _z) + at.X - Width / 2.0, _z))); Invalidate(); return; }
            long sid = HitSaved(at); if (sid >= 0) { _savedSel = sid; Invalidate(); if (SavedClicked != null) { try { SavedClicked(sid); } catch (Exception) { } } return; }
            var gr = HitTest(at);
            if (gr == null)
            {
                if (_fanKey.Length > 0) { _fanKey = ""; _tip = null; _hover = null; Invalidate(); }
                BackgroundClicked?.Invoke();
                return;
            }
            if (gr.M.Count == 0) return;      // borde del panel desplegado
            if (gr.M.Count == 1) { string call = gr.M[0].Call; SetSelected(call); if (PointClicked != null) { try { PointClicked(call); } catch (Exception) { } } Invalidate(); return; }            // una estacion (suelta o de una pila ya desplegada): seleccionarla; la pila sigue abierta para elegir otra
            _fanKey = FanKeyOf(gr); _tip = null; _hover = null; Invalidate();                                              // pila: desplegar cada estacion sin tocar el zoom
        }

        // ---- teselas: cache en memoria (acotada), cache en disco y descarga con limite de 2 simultaneas
        internal static void ResetHttp() { _http = null; }
        private static HttpClient Http
        {
            get
            {
                if (_http == null) { var h = HandlerFactory != null ? new HttpClient(HandlerFactory()) { Timeout = TimeSpan.FromSeconds(12) } : new HttpClient(AprsStation.Core.Safety.Isolation.Wrap(new System.Net.Http.SocketsHttpHandler { UseProxy = !AprsStation.Core.Safety.Isolation.Active })) { Timeout = TimeSpan.FromSeconds(12) }; h.DefaultRequestHeaders.UserAgent.ParseAdd("AprsStation/1.0 (aficionado de radio, monitor APRS personal)"); _http = h; }
                return _http;
            }
        }

        private void StartLoad(int z, int x, int y, long key)
        {
            lock (_lk) { DateTime t; if (_pending.Contains(key) || (_retry.TryGetValue(key, out t) && t > DateTime.UtcNow) || CacheDir.Length == 0) return; _pending.Add(key); }
            Task.Run(() => LoadAsync(z, x, y, key));
        }

        private async Task LoadAsync(int z, int x, int y, long key)
        {
            try
            {
                string url = TileUrl.Replace("{z}", z.ToString()).Replace("{x}", x.ToString()).Replace("{y}", y.ToString());
                var r = await TileCache.GetAsync(Http, url, CacheDir, z, x, y, () => _wanted.Contains(key), Net);
                if (r == null) return;
                Put(key, r.Data, r.Expires);
                if (r.Downloaded) { lock (_lk) _tileOk++; _lastOk = DateTime.UtcNow; }      // una descarga correcta posterior al ultimo fallo borra el aviso de «sin conexion»
            }
            catch (Exception ex)
            {
                lock (_lk)
                {
                    _retry[key] = DateTime.UtcNow.AddSeconds(60); _tileFail++; _tileErr = (ex is TaskCanceledException ? "tiempo de espera agotado" : ex is HttpRequestException ? ex.Message : ex.GetType().Name + ": " + ex.Message);
                    Tile old; if (_mem.TryGetValue(key, out old) && old.Expires < DateTime.UtcNow) _mem.Remove(key);      // vencida y sin revalidar: no se sigue mostrando (OSMF no admite el uso sin conexion)
                }
                _lastFail = DateTime.UtcNow; try { BeginInvoke(new Action(Invalidate)); } catch (Exception) { }
            }
            finally { lock (_lk) _pending.Remove(key); }
        }

        private void Put(long key, byte[] data, DateTime exp)
        {
            Bitmap bmp; using (var ms = new MemoryStream(data)) using (var im = Image.FromStream(ms)) bmp = new Bitmap(im);
            lock (_lk)
            {
                _mem[key] = new Tile { Img = bmp, Stamp = _tick, Expires = exp };
                if (_mem.Count > 90) { var old = new List<KeyValuePair<long, Tile>>(_mem); old.Sort((a, b) => a.Value.Stamp.CompareTo(b.Value.Stamp)); for (int i = 0; i < 20; i++) _mem.Remove(old[i].Key); }   // sin Dispose: el hilo de dibujo puede estar usando la imagen
            }
            try { BeginInvoke(new Action(Invalidate)); } catch (Exception) { }
        }
    }
}
