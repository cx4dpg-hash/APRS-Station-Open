// Mapa: filtro por origen (la misma clasificacion que el Registro) y capas de cobertura OBSERVADA (records y receptores confirmados). Todo apagado o sin filtrar por defecto: la vista habitual no cambia.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using AprsStation.Core.Model;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;
using AprsStation.Runtime;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        private const int CoverPerKind = 8;
        private static readonly string[] MapOrigins = { ActivityOrigin.RfDirectText, ActivityOrigin.RfDigiText, ActivityOrigin.ExternalText, ActivityOrigin.IsDirectText, ActivityOrigin.UnknownText };
        private static readonly string[] MapOriginShort = { "RF propia directa", "RF propia por digipeater", "RF externa (vía APRS-IS)", "APRS-IS directo", "Origen desconocido" };
        private Label _lbOrigin, _lbCover; private readonly FlatBtn[] _bOrigin = new FlatBtn[5]; private FlatBtn _bCoverRx, _bCoverTx;
        private Dictionary<string, HashSet<(string Medium, OriginClass Class)>> _originCache; private DateTime _originAt = DateTime.MinValue; private string _originKey = "";
        private List<CoverageRecord> _coverRows = new List<CoverageRecord>(); private DateTime _coverAt = DateTime.MinValue, _scanAt = DateTime.MinValue; private bool _scanning;
        internal string CoverageNote = "";

        private HashSet<string> OriginsOff() { return new HashSet<string>((_set?.MapOriginOff ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)); }
        private bool CoverOn(string k) { return (_set?.MapCoverage ?? "").Split(',').Contains(k); }

        private void BuildCoverageLayers()
        {
            _lbOrigin = new Label { Text = "ORIGEN (según la evidencia)", ForeColor = T.Muted, Font = T.SmallB, AutoSize = false, BackColor = T.Panel }; _lbCover = new Label { Text = "COBERTURA OBSERVADA", ForeColor = T.Muted, Font = T.SmallB, AutoSize = false, BackColor = T.Panel };
            _popFilters.Controls.Add(_lbOrigin); _popFilters.Controls.Add(_lbCover);
            for (int i = 0; i < _bOrigin.Length; i++) { int k = i; _bOrigin[i] = new FlatBtn { Plain = true, Check = 1, Text = MapOriginShort[i], Font = T.Small, MinW = 90 }; _bOrigin[i].Click += (s, e) => SetMapOrigin(MapOrigins[k], OriginsOff().Contains(MapOrigins[k])); _popFilters.Controls.Add(_bOrigin[i]); }
            _bCoverRx = new FlatBtn { Plain = true, Check = 1, Dot = MapView.RxColor, Text = "Récords de recepción (RX)", Font = T.Small, MinW = 90 }; _bCoverRx.Click += (s, e) => SetCoverage("rx", !CoverOn("rx"));
            _bCoverTx = new FlatBtn { Plain = true, Check = 1, Dot = MapView.TxColor, Text = "Receptores de mi TX", Font = T.Small, MinW = 90 }; _bCoverTx.Click += (s, e) => SetCoverage("tx", !CoverOn("tx"));
            _popFilters.Controls.Add(_bCoverRx); _popFilters.Controls.Add(_bCoverTx);
            _popFilters.Height = LayoutCoverageLayers(T.S(6), _popFilters.Width - T.S(12), T.S(26), _popFilters.Height + T.S(4));
        }

        private int LayoutCoverageLayers(int m, int w, int rh, int y)
        {
            if (_lbOrigin == null) return y; _lbOrigin.SetBounds(m + T.S(4), y, w, T.S(16)); y += T.S(18);
            foreach (var b in _bOrigin) { b.SetBounds(m, y, w, rh); y += rh; } y += T.S(6);
            _lbCover.SetBounds(m + T.S(4), y, w, T.S(16)); y += T.S(18); _bCoverRx.SetBounds(m, y, w, rh); y += rh; _bCoverTx.SetBounds(m, y, w, rh); return y + rh + T.S(6);
        }

        private void UpdateCoverageUi()
        {
            if (_bCoverRx == null || _set == null) return; var off = OriginsOff();
            for (int i = 0; i < _bOrigin.Length; i++) { var f = off.Contains(MapOrigins[i]) ? Color.Empty : T.Sel; if (_bOrigin[i].Fill != f) { _bOrigin[i].Fill = f; _bOrigin[i].Invalidate(); } }
            foreach (var (b, k) in new[] { (_bCoverRx, "rx"), (_bCoverTx, "tx") }) { var f = CoverOn(k) ? T.Sel : Color.Empty; if (b.Fill != f) { b.Fill = f; b.Invalidate(); } }
        }

        internal void SetMapOrigin(string cls, bool visible)
        {
            var off = OriginsOff(); if (visible) off.Remove(cls); else off.Add(cls);
            _set.MapOriginOff = off.Count == 0 ? null : string.Join("|", MapOrigins.Where(off.Contains)); SaveMapView();
        }
        internal void SetCoverage(string key, bool on)
        {
            var l = new[] { "rx", "tx" }.Where(k => k == key ? on : CoverOn(k)).ToArray(); _set.MapCoverage = l.Length == 0 ? null : string.Join(",", l); _coverAt = DateTime.MinValue; if (on) ScanRecords(true); SaveMapView();
        }
        private void SaveMapView() { try { _set.Save(UiFile()); } catch (Exception) { } UpdateCoverageUi(); _sumDirty = true; RefreshSummaryMap(); }

        /// <summary>null = sin filtro. Una estacion se muestra en una capa si ALGUNA de sus recepciones por ese medio, dentro de la antiguedad visible, tiene un origen activado.</summary>
        private Func<string, string, bool> MapOriginFilter(DateTime cutoff)
        {
            var off = OriginsOff(); if (off.Count == 0) { _originCache = null; return null; }
            string own = OwnRef().Call, key = DbPath() + "|" + own + "|" + MapExpiry.TotalMinutes;
            if (_originCache == null || key != _originKey || DateTime.UtcNow - _originAt > TimeSpan.FromSeconds(5)) { _originCache = ActivityStats.StationOrigins(DbPath(), own, new DateTimeOffset(cutoff).ToUnixTimeMilliseconds()); _originKey = key; _originAt = DateTime.UtcNow; }
            var cache = _originCache;
            return (call, medium) =>
            {
                if (cache == null || !cache.TryGetValue(call, out var set) || !set.Any(x => x.Medium == medium)) return !off.Contains(ActivityOrigin.UnknownText);          // sin evidencia guardada: desconocido
                return set.Where(x => x.Medium == medium).Any(x => !off.Contains(x.Class == OriginClass.OwnGateCopy ? ActivityOrigin.UnknownText : ActivityOrigin.Text(x.Class)));
            };
        }

        /// <summary>Indicativo completo del perfil activo y su posicion configurada (solo si es fija).</summary>
        internal OwnStationRef OwnRef()
        {
            var p = _ownProf; if (p == null) return new OwnStationRef(_ownPt.HasValue ? _ownPt.Value.Call : "", null, null);
            var loc = p.Station.Location; bool fixedPos = loc.Mode == LocationMode.Fixed && ReceiverFix.Valid(loc.Latitude, loc.Longitude);
            return new OwnStationRef(p.Station.FullCallsign, fixedPos ? loc.Latitude : (double?)null, fixedPos ? loc.Longitude : (double?)null);
        }

        /// <summary>Actualiza records.db en segundo plano: al abrir y cada 10 minutos, para que la evidencia quede antes de que venza el historial.</summary>
        private void ScanRecords(bool force = false)
        {
            if (_scanning || !force && DateTime.UtcNow - _scanAt < TimeSpan.FromMinutes(10)) return;
            var own = OwnRef(); string db = DbPath(); if (own.Call.Length == 0 || !System.IO.File.Exists(db)) return;
            _scanning = true; _scanAt = DateTime.UtcNow;
            Task.Run(() => RecordScanner.Scan(db, own)).ContinueWith(t => { _scanning = false; _coverAt = DateTime.MinValue; if (CoverOn("rx") || CoverOn("tx")) _sumDirty = true; }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void AddCoverage(List<MapView.Flow> flows, List<MapView.Pt> pts, HashSet<string> seen)
        {
            CoverageNote = ""; bool rx = CoverOn("rx"), tx = CoverOn("tx"); if (!rx && !tx) return;
            if (DateTime.UtcNow - _coverAt > TimeSpan.FromSeconds(30)) { _coverRows = RecordStore.Read(RecordStore.PathFor(DbPath())); _coverAt = DateTime.UtcNow; }
            int n = 0, cut = 0; string own = OwnRef().Call; var drawn = new HashSet<(bool, string, string)>();
            foreach (var kind in CoverageRecord.Kinds)
            {
                bool isTx = kind == CoverageRecord.TxDirect || kind == CoverageRecord.TxDigi; if (isTx ? !tx : !rx) continue;
                foreach (var r in _coverRows.Where(x => x.Kind == kind && !RegistryInsights.Unusual(x)).Take(CoverPerKind))          // solo los mas lejanos de cada clase: el mapa no se satura (la lista completa esta en Registro)
                {
                    n++; var when = DateTimeOffset.FromUnixTimeMilliseconds(r.AtMs).UtcDateTime; var chain = CoverageRoute.Chain(r, own);
                    Func<string, (double, double)?> at = c => c.Length == 0 ? (r.OwnLat, r.OwnLon) : TxObservation.SameStation(c, r.Call) ? (r.Lat, r.Lon) : PosOf(c);
                    // solo los tramos que la evidencia sustenta: un salto desconocido o sin posicion no se puentea, y nunca se une esta estacion con el otro extremo del record por encima de los digipeaters
                    bool partial = chain.Any(c => c == null || !at(c).HasValue); if (partial) cut++;
                    bool label = partial;
                    foreach (var s in CoverageRoute.Segments(r, own))
                    {
                        var a = at(s.From); var b = at(s.To); if (!a.HasValue || !b.HasValue || !drawn.Add((isTx, s.From, s.To))) continue;
                        flows.Add(new MapView.Flow { Call = r.Call, Tx = isTx, Cover = true, ViaDigi = !s.TouchesOwn, Later = isTx && !s.TouchesOwn, Igate = isTx && !s.TouchesOwn && s.ToIgate, Partial = label, Start = when, Legs = { new List<(double, double)> { a.Value, b.Value } } }); label = false;
                    }
                    var info = "récord " + CoverageRecord.KindText(r.Kind) + " · " + r.Km.ToString("0.0", CultureInfo.CurrentCulture) + " km entre extremos · " + ReceiverFix.DateText(r.AtMs) + " · recorrido: " + CoverageRoute.Describe(r, own) + (partial ? " (parcial: solo se dibujan los tramos sustentados)" : "") + " · posición " + ReceiverFix.Label(r.PosKind) + ": " + r.PosSource;
                    // el extremo del record va donde estaba entonces: si la estacion ya se dibuja en otro sitio, se agrega una marca de referencia
                    if (seen.Add(r.Call)) pts.Add(new MapView.Pt { Call = r.Call, Lat = r.Lat, Lon = r.Lon, LastUtc = when, Origin = "cobertura observada", Symbol = "", Ref = true, Emph = true, Info = info });
                    else if (pts.Any(p => p.Call == r.Call && ReceiverFix.DistanceM(p.Lat, p.Lon, r.Lat, r.Lon) > 300) && seen.Add(r.Call + " (récord)")) pts.Add(new MapView.Pt { Call = r.Call + " (récord)", Lat = r.Lat, Lon = r.Lon, LastUtc = when, Origin = "cobertura observada", Symbol = "", Ref = true, Info = info });
                    foreach (var c in chain)
                    {
                        if (string.IsNullOrEmpty(c) || TxObservation.SameStation(c, r.Call) || seen.Contains(c)) continue; var q = at(c); if (!q.HasValue) continue; var bk = _book.Get(c); seen.Add(c);
                        pts.Add(new MapView.Pt { Call = c, Lat = q.Value.Item1, Lon = q.Value.Item2, LastUtc = when, Origin = "cobertura observada", Symbol = bk != null ? bk.Symbol : "", Ref = true, Info = "salto intermedio del récord con " + r.Call + " · " + CoverageRoute.Describe(r, own) });
                    }
                }
            }
            CoverageNote = n == 0 ? "Cobertura observada: todavía sin récords para las capas elegidas" : "Cobertura observada (no teórica): " + n + " récords por saltos · continua = tramo que toca mi estación, discontinua = entre otras estaciones" + (cut > 0 ? " · " + cut + " con ruta parcial" : "");
        }

        /// <summary>Registro → Mapa: activa la capa que corresponde y encuadra el enlace del record, con las posiciones guardadas como evidencia.</summary>
        internal void ShowRecordOnMap(CoverageRecord r)
        {
            SetSpace(Space.Map); CloseCard(); _followMap = ""; SetCoverage(r.IsTx ? "tx" : "rx", true);
            double d = Math.Max(1, r.Km); int zoom = d > 600 ? 5 : d > 250 ? 6 : d > 120 ? 7 : d > 60 ? 8 : d > 25 ? 9 : 10;
            _mapR.ViewAt((r.Lat + r.OwnLat) / 2, (r.Lon + r.OwnLon) / 2, zoom);
            SetVwMsg(CoverageRecord.KindText(r.Kind) + " con " + r.Call + ": " + r.Km.ToString("0.0", CultureInfo.CurrentCulture) + " km el " + ReceiverFix.DateText(r.AtMs));
        }
    }
}
