// Digipeater en la ventana principal: estado operativo, interruptor rapido y su actividad en la ficha «Mi estacion». Solo muestra y pide.
using System;
using System.Collections.Generic;
using System.Linq;
using AprsStation.Core.Engine;
using AprsStation.Core.Model;
using AprsStation.Core.Position;
using AprsStation.Core.Storage;
using AprsStation.Runtime;
using TxRow = AprsStation.Core.Storage.TxRow;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        /// <summary>Estado operativo del digipeater de un perfil, en una linea.</summary>
        internal string DigiStateText(Profile p)
        {
            if (p == null) return "";
            var d = p.Tx.Digipeater;
            if (p.ExternalTnc.Enabled) return "No disponible con TNC KISS externo";
            if (Array.IndexOf(AprsStation.Core.Tx.TxReadiness.TxRoles, p.Role) < 0) return "No disponible: la función del perfil no transmite";
            if (!d.Enabled) return "Desactivado";
            string mode = d.EffectiveMode() == DigipeaterMode.FillIn ? "Fill-in WIDE1-1" : "Regional " + string.Join(", ", d.EffectiveAliases());
            if (!p.Tx.Enabled) return mode + " · en espera: la transmisión general está apagada";
            var s = _rt.Snapshot();
            if (!s.Running || s.ProfileId != p.Id) return mode + " · operará al iniciar el motor";
            var st = _rt.DigipeaterStatus;
            if (st == null) return mode + " · no disponible en el motor en marcha";
            if (s.TxState != "Enabled" && s.TxState != "Transmitting") return mode + " · en espera: TX no está habilitada";
            if (_rt.ChannelSense == "Unknown") return mode + " · en espera, no transmite: " + _rt.ChannelReason;
            var v = st.Value; Func<DigiOutcome, long> n = o => v.Stats.Outcomes.TryGetValue(o, out var c) ? c : 0;
            return mode + " · operativo · desde que se encendió: " + n(DigiOutcome.Accepted) + " entregadas a TX, " + n(DigiOutcome.Duplicate) + " duplicadas, " + n(DigiOutcome.Excluded) + " excluidas, " + n(DigiOutcome.RouteRejected) + " rutas rechazadas · " + v.LastHour + "/" + p.Tx.Digipeater.EffectivePerHour() + " en la última hora";
        }

        private List<TxRow> _digiRows = new List<TxRow>(); private string _digiConfirm = "";

        /// <summary>Retransmision de esta estacion que un receptor externo declaro haber oido: <see cref="Source"/> es la estacion que origino el paquete; <see cref="Hops"/>, los digipeaters usados DESPUES de nosotros.</summary>
        private sealed class RepeatSeen { public string OpId, Own, Source, Receiver; public DateTime At; public double? Lat, Lon; public List<string> Hops; public bool Partial, ByRadio; }
        private readonly Dictionary<string, RepeatSeen> _repeats = new Dictionary<string, RepeatSeen>();

        /// <summary>Retransmisiones de las ultimas 24 h (tx_log, solo lectura) y, si la hay, la ultima confirmacion externa: una copia en APRS-IS que declare haber pasado por esta estacion.</summary>
        private bool PollDigipeats(string db, string ownCall)
        {
            bool changed = false;
            var rows = HistoryReader.Tx(db, new TxQuery(FromMs: DateTimeOffset.UtcNow.AddHours(-24).ToUnixTimeMilliseconds(), Limit: 1000, Digipeat: true)); if (rows == null) return false;
            _digiRows = rows.Where(r => !r.Simulated && string.Equals(TxTracking.RepeaterOf(r.Frame), ownCall, StringComparison.OrdinalIgnoreCase)).ToList();
            _digiConfirm = "";
            foreach (var x in _repeats.Values.Where(x => !x.Lat.HasValue)) { var late = ResolvePos(x.Receiver, true); if (late.HasValue) { x.Lat = late.Value.Lat; x.Lon = late.Value.Lon; changed = true; } }          // el reporte llego antes que la posicion
            var fin = _digiRows.Where(r => r.Stage == "finished").Take(50).ToList(); if (fin.Count == 0) return changed;
            var obs = HistoryReader.TxObservations(db, fin); if (obs == null) return changed;
            foreach (var r in fin)
            {
                if (_repeats.ContainsKey(r.OpId) || !obs.TryGetValue(r.OpId, out var l)) continue;
                var first = l.Where(o => o.External).OrderBy(o => o.AtMs).FirstOrDefault(); if (first == null) continue;
                var x = first.ByRadio ? new RepeatSeen { OpId = r.OpId, Own = ownCall, Source = r.Source, Receiver = first.Igate, At = first.AtUtc.UtcDateTime, Hops = new List<string>(), ByRadio = true }          // quien la repitio la oyo directamente
                    : RepeatOf(r.OpId, ownCall, r.Source, first.Igate, first.AtUtc.UtcDateTime, first.KnownPath);
                if (x == null) continue;
                var pos = ResolvePos(x.Receiver, true); if (pos.HasValue) { x.Lat = pos.Value.Lat; x.Lon = pos.Value.Lon; }
                _repeats[r.OpId] = x; changed = true;
            }
            var seen = fin.Where(r => obs.TryGetValue(r.OpId, out var l) && l.Any(o => o.External)).ToList();
            _digiConfirm = seen.Count == 0 ? "Sin confirmación externa registrada" : seen.Count + " de las últimas " + fin.Count + " confirmadas por otra estación (la más reciente: " + seen[0].Source + ")";
            return changed;
        }

        /// <summary>null si la ruta declarada por la copia no permite situar a esta estacion en ella.</summary>
        private static RepeatSeen RepeatOf(string opId, string ownCall, string source, string receiver, DateTime at, string knownPath)
        {
            if (!TxTracking.UsedIn(knownPath, ownCall)) return null;
            var route = RfRoute.Parse(knownPath);
            int i = route.Hops.ToList().FindIndex(h => string.Equals(h.Call, ownCall, StringComparison.OrdinalIgnoreCase)); if (i < 0) return null;
            var hops = route.Hops.Skip(i + 1).Select(h => h.Call).ToList();
            return new RepeatSeen { OpId = opId, Own = ownCall, Source = source, Receiver = receiver, At = at, Hops = hops, Partial = hops.Any(h => h == null) };
        }

        /// <summary>Lineas desde esta estacion hasta el receptor externo de una retransmision (una por receptor, la mas reciente), en su propio color. Sin posicion del receptor o sin evidencia no se dibuja nada.
        /// El tramo origen → esta estacion es la recepcion RF habitual.</summary>
        private void AddRepeatFlows(List<MapView.Flow> flows, List<MapView.Pt> pts, HashSet<string> seen, (double, double)? ownPos, DateTime cutoff, Action<string, string> addNode)
        {
            if (!ownPos.HasValue) return;
            string own = _ownPt.Value.Call;
            foreach (var x in _repeats.Values.Where(x => x.Lat.HasValue && x.At >= cutoff && string.Equals(x.Own, own, StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.At))
            {
                if (flows.Any(f => f.Repeat && string.Equals(f.Call, x.Receiver, StringComparison.OrdinalIgnoreCase))) continue;
                bool fresh = !_confAnimated.Contains(x.OpId) && (DateTime.UtcNow - x.At).TotalSeconds < 25; if (fresh) _confAnimated.Add(x.OpId);
                var chain = new List<(double, double)?> { ownPos }; foreach (var h in x.Hops) chain.Add(h != null ? PosOf(h) : null); chain.Add((x.Lat.Value, x.Lon.Value));
                bool label = x.Partial || chain.Any(n => !n.HasValue), added = false;
                for (int i = 0; i + 1 < chain.Count; i++)          // por saltos: continuo el tramo que sale de esta estacion, discontinuos los posteriores; un salto desconocido no se puentea
                {
                    var fl = BuildFlow(x.Receiver, new List<(double, double)?> { chain[i], chain[i + 1] }, false, false, fresh ? DateTime.UtcNow : x.At, fresh); if (fl == null) continue;
                    fl.Repeat = true; fl.Later = i > 0; fl.Partial = label; label = false; added = true; flows.Add(fl);
                }
                if (!added) continue;
                foreach (var h in x.Hops) if (h != null) addNode(h, "digipetidor posterior en una retransmisión de " + x.Source);
                if (seen.Add(x.Receiver)) { var s = _book.Get(x.Receiver); pts.Add(new MapView.Pt { Call = x.Receiver, Lat = x.Lat.Value, Lon = x.Lon.Value, LastUtc = x.At, Origin = s != null ? s.OriginText : "", Symbol = s != null ? s.Symbol : "", Info = "recibió un paquete de " + x.Source + " retransmitido por esta estación (" + (x.ByRadio ? "oída su repetición por radio" : "evidencia APRS-IS") + ")" }); }
            }
        }

        private void DigipeaterCardRows(List<(string, string)> r)
        {
            if (_digiRows.Count == 0 && !(_ownProf?.Tx.Digipeater.Enabled ?? false)) return;
            r.Add(("§Digipeater (últimas 24 h)", ""));
            var fin = _digiRows.Where(x => x.Stage == "finished").ToList();
            r.Add(("Retransmisiones", fin.Count + " completadas en este equipo" + (_digiRows.Count > fin.Count ? " · " + (_digiRows.Count - fin.Count) + " sin completar" : "")));
            if (fin.Count == 0) return;
            r.Add(("Estaciones atendidas", fin.Select(x => x.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString()));
            r.Add(("Tiempo en transmisión", fin.Sum(x => x.KeyedSeconds ?? 0).ToString("0.0") + " s"));
            var last = fin[0]; r.Add(("Última", DateTimeOffset.FromUnixTimeMilliseconds(last.PttOnMs ?? last.RequestedMs ?? last.UpdatedMs).LocalDateTime.ToString("dd/MM HH:mm:ss") + " · " + last.Source));
            if (_digiConfirm.Length > 0) r.Add(("Recepción externa", _digiConfirm));
        }
    }
}
