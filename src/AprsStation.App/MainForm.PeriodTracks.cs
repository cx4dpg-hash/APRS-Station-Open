using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AprsStation.Core.Position;
using AprsStation.Runtime;

namespace AprsStation.App
{
    /// <summary>Recorridos del periodo elegido: se dibujan solos para las estaciones que tienen marcador, sin seleccionarlas. Son posiciones recibidas (no enlaces RF) y respetan capas y filtros de origen.</summary>
    internal sealed partial class MainForm
    {
        private Dictionary<string, List<TrackSample>> _perRaw = new Dictionary<string, List<TrackSample>>(StringComparer.OrdinalIgnoreCase);
        private string _perKey = ""; private DateTime _perDue = DateTime.MaxValue, _perAt = DateTime.MinValue; private bool _perLoading;
        private static readonly TimeSpan PerEvery = TimeSpan.FromSeconds(60), PerMinGap = TimeSpan.FromSeconds(5);

        private string PeriodKey() { return DbPath() + "|" + (int)MapExpiry.TotalMinutes; }

        private void ReloadPeriodTracks() { _perDue = DateTime.UtcNow; }

        /// <summary>Llego una posicion: se relee cuando SQLite ya guardo el lote, sin leer mas de una vez cada pocos segundos.</summary>
        private void QueuePeriodTracks()
        {
            var due = DateTime.UtcNow.AddSeconds(2); if (due < _perAt + PerMinGap) due = _perAt + PerMinGap;
            if (due < _perDue) _perDue = due;
        }

        private void PeriodTick()
        {
            if (_perLoading) return;
            var now = DateTime.UtcNow; if (now >= _perDue || _perKey != PeriodKey() || now - _perAt >= PerEvery) _ = LoadPeriodTracksAsync();
        }

        internal async Task LoadPeriodTracksAsync()
        {
            if (_perLoading) return;
            string key = PeriodKey(), db = DbPath(); var since = DateTime.UtcNow - MapExpiry;
            _perLoading = true; _perAt = DateTime.UtcNow; _perDue = DateTime.MaxValue;
            try
            {
                var res = await Task.Run(() => HistoryReader.PeriodReadings(db, since));
                if (IsDisposed || key != PeriodKey() || res == null) return;          // cambio el periodo o la base mientras se leia: la vuelta siguiente lo carga
                _perRaw = res; _perKey = key; _sumDirty = true; RefreshSummaryMap();
            }
            finally { _perLoading = false; }
        }

        /// <summary>Tramos a dibujar para los marcadores presentes: cada posicion entra solo si su medio tiene la capa visible y su origen activado.</summary>
        private List<MapView.PeriodLine> BuildPeriodLines(List<MapView.Pt> pts, DateTime cutoff, bool showRx, Func<string, string, bool> originOk)
        {
            var lines = new List<MapView.PeriodLine>(); bool showIs = _set.MapShowIs;
            foreach (var q in pts)
            {
                List<TrackSample> all; if (q.Own || !_perRaw.TryGetValue(q.Call, out all)) continue;
                bool rf = showRx && (originOk == null || originOk(q.Call, "RF")), ip = showIs && (originOk == null || originOk(q.Call, "IS"));
                var use = all.Where(s => s.Utc >= cutoff && (rf && s.Medium.Contains("RF") || ip && s.Medium.Contains("IS"))).ToList(); if (use.Count < 2) continue;
                var segs = PeriodTrack.Segments(use); if (segs.Count > 0) lines.Add(new MapView.PeriodLine(q.Call, segs));
            }
            return lines;
        }
    }
}
