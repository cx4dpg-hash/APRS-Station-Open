// Datos de la interfaz. LevelReader, Pkt, Station y StationBook vienen de la version 0.2.2 (adaptados): aqui los paquetes salen del motor 1.0 (RfPacket) y no de los CSV de Dire Wolf.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Text.RegularExpressions;
using AprsStation.Core.Engine;
using AprsStation.Core.Position;

namespace AprsStation.App
{
    /// <summary>Niveles del canal ASIO en vivo: memoria compartida del puente propio de 1.0 (~50 ms). Solo lectura.</summary>
    internal sealed class LevelReader : IDisposable
    {
        public struct Snap { public bool Ok, Live; public double Peak, Rms; public int Fs, Callbacks, Dropped, Sent, SendErr; public DateTime At; }
        public const string MapName = "Local\\AprsStation10BridgeLevels";

        private MemoryMappedFile _mmf; private MemoryMappedViewAccessor _v; private DateTime _nextOpen = DateTime.MinValue;

        public Snap Read()
        {
            var s = new Snap();
            try
            {
                if (_v == null && DateTime.UtcNow >= _nextOpen)
                {
                    _nextOpen = DateTime.UtcNow.AddSeconds(1);
                    try { _mmf = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read); _v = _mmf.CreateViewAccessor(0, 128, MemoryMappedFileAccess.Read); }
                    catch (Exception) { Close(); }
                }
                if (_v == null || _v.ReadInt32(0) != 0x41505331) return s;
                s.At = new DateTime(_v.ReadInt64(16), DateTimeKind.Utc);
                s.Peak = _v.ReadDouble(24); s.Rms = _v.ReadDouble(32); s.Fs = _v.ReadInt32(40); s.Callbacks = _v.ReadInt32(44);
                s.Dropped = _v.ReadInt32(48); s.Sent = _v.ReadInt32(52); s.SendErr = _v.ReadInt32(56);
                s.Ok = s.Live = _v.ReadInt32(60) == 0 && (DateTime.UtcNow - s.At).TotalMilliseconds < 1500;
            }
            catch (Exception) { Close(); }
            return s;
        }

        private void Close() { try { if (_v != null) _v.Dispose(); } catch (Exception) { } try { if (_mmf != null) _mmf.Dispose(); } catch (Exception) { } _v = null; _mmf = null; }
        public void Dispose() { Close(); }
    }

    internal sealed class Pkt
    {
        public DateTime Time, Utc; public string Source = "", Dest = "", Heard = "", Level = "", Dti = "", Symbol = "", Detail = "", Type = "", Route = "", Info = "", Name = "", PosFormat = "";
        public bool Corrected, Killed; public int Ambiguity; public double? Lat, Lon;      // Name = objeto/item en ';' y ')'
        public string Via = "";         // fuente de la recepcion EN VIVO: «Audio (Dire Wolf)» o «TNC KISS»; vacio en el historial (la base no guarda la fuente)
        public string Origin = "";      // por donde se recibio: «RF», «IS» o «RF+IS» (vacio = desconocido)
        /// <summary>Observacion de la red CWOP: el camino trae «CWOP» (CWOP-n por FireNet, o AMBCWOP-n por APRS-IS).</summary>
        public bool IsCwop { get { return Route.IndexOf("CWOP", StringComparison.OrdinalIgnoreCase) >= 0; } }
        public bool HasValidPos
        {
            get
            {
                return Lat.HasValue && Lon.HasValue && !Corrected && Dti != "}" && !Killed && Math.Abs(Lat.Value) <= 90 && Math.Abs(Lon.Value) <= 180
                    && !(Math.Abs(Lat.Value) < 1e-9 && Math.Abs(Lon.Value) < 1e-9);
            }
        }

        /// <summary>Por que este paquete cuenta como «error de paquete» (vacio si no lo es): reparado por FEC (bits corregidos), vacio o con un DTI de posicion cuya posicion no se pudo leer. Nada se infiere: solo lo que el propio paquete muestra.</summary>
        public string ErrorReason
        {
            get
            {
                if (Corrected) return "Corregido por FEC (bits reparados)";
                if (Dti.Length == 0) return "Paquete vacío";
                if ((Dti == "!" || Dti == "=" || Dti == "/" || Dti == "@" || Dti == "`" || Dti == "'") && !Lat.HasValue) return "Posición ilegible";
                return "";
            }
        }

        public static Pkt From(RfPacket p)
        {
            string heard = p.Source; foreach (var d in p.Path) if (d.EndsWith("*")) heard = d.TrimEnd('*');
            if (p.Meta != null && !string.IsNullOrEmpty(p.Meta.Heard)) heard = p.Meta.Heard;
            bool fixd = p.Meta != null && !string.IsNullOrEmpty(p.Meta.FixBits) && p.Meta.FixBits != "0" && !p.Meta.FixBits.StartsWith("NONE", StringComparison.OrdinalIgnoreCase);
            var k = Make(p.Source, p.Destination, string.Join(",", p.Path), p.Info ?? "", p.At.UtcDateTime, p.Meta != null && p.Meta.AudioLevel != null ? p.Meta.AudioLevel : "", heard, fixd); k.Origin = "RF"; k.Via = p.Origin == "KISS" ? "TNC KISS" : "Audio (Dire Wolf)"; return k;
        }

        /// <summary>Paquete (de RF o del historial) → fila de la interfaz. Tipo por el DTI; la posicion la decodifica AprsPositionParser (sin comprimir, comprimida y Mic-E, objetos e items): si el paquete no tiene
        /// una posicion valida NO se inventa ninguna.</summary>
        public static Pkt Make(string source, string dest, string route, string info, DateTime utc, string level, string heard, bool corrected)
        {
            string dti = info.Length > 0 ? info.Substring(0, 1) : "";
            var k = new Pkt { Utc = utc, Time = utc.ToLocalTime(), Source = source, Dest = dest, Dti = dti, Route = route, Info = info, Level = level, Heard = heard.Length > 0 ? heard : source, Corrected = corrected };
            string body = info;
            switch (dti)
            {
                case "!": case "=": k.Type = "Posición"; body = info.Substring(1); break;
                case "/": case "@": k.Type = "Posición"; body = info.Length > 8 ? info.Substring(8) : ""; break;
                case "`": case "'": k.Type = "Mic-E"; body = info.Length > 9 ? info.Substring(9) : ""; break;
                case ":": k.Type = "Mensaje"; body = info.Length > 11 ? info.Substring(0, 11).Trim(':', ' ') + " ← " + info.Substring(11) : info.Substring(1); break;
                case ";": k.Type = "Objeto"; body = info.Length > 18 ? info.Substring(18) : ""; break;
                case ")": k.Type = "Ítem"; break;
                case ">": k.Type = "Estado"; body = info.Substring(1); break;
                case "T": k.Type = "Telemetría"; break;
                case "_": k.Type = "Clima"; break;
                case "}": k.Type = "Tercero"; break;
                case "<": k.Type = "Capacidades"; break;
                case "?": k.Type = "Consulta"; break;
                case "$": k.Type = "NMEA"; break;
                default: k.Type = dti.Length == 0 ? "Vacío" : (info[0] == (char)0x1c || info[0] == (char)0x1d) ? "Mic-E" : "Otro (" + dti + ")"; break;
            }
            var pos = AprsPositionParser.Parse(dest, info);
            if (pos != null)
            {
                k.Lat = pos.Latitude; k.Lon = pos.Longitude; k.Symbol = pos.SymbolTable.ToString() + pos.SymbolCode; k.Ambiguity = pos.Ambiguity; k.Killed = pos.Killed; if (pos.ObjectName != null) k.Name = pos.ObjectName;
                k.PosFormat = pos.Format == AprsPositionFormat.MicE ? "Mic-E" : pos.Format == AprsPositionFormat.Compressed ? "Comprimida" : "Sin comprimir";
                body = pos.Comment;
            }
            else if (dti == ";" && info.Length >= 10) k.Name = info.Substring(1, 9).Trim();
            var sb = new StringBuilder(); foreach (char c in body) sb.Append(c < 32 || c == 127 ? '·' : c);              // sin caracteres de control en la tabla
            k.Detail = sb.ToString().Trim();
            return k;
        }
    }

    internal sealed class Station
    {
        public string Call = "", Kind = "Estación", Symbol = "", Comment = "", PosFormat = ""; public DateTime LastUtc; public int Packets, Receptions;
        public double? Lat, Lon; public DateTime? PosUtc; public List<Pkt> Recent = new List<Pkt>();
        // Posicion por PROCEDENCIA (2.0): la de la ultima observacion recibida por RF y la de la ultima recibida por APRS-IS. Lo recibido por RF nunca se dibuja con una posicion posterior que solo llego por APRS-IS (y al reves).
        public double? RfLat, RfLon, IsLat, IsLon; public DateTime? RfPosUtc, IsPosUtc; public string PosOrigin = "";      // PosOrigin: procedencia de la observacion que dio Lat/Lon («RF», «IS», «RF+IS»)
        public bool HeardRf, HeardIs, HeardCwop;      // origen(es) por los que se ha recibido; HeardCwop = alguna observacion llego por la red CWOP (camino con «CWOP»)
        public string OriginText { get { return HeardRf && HeardIs ? "RF + APRS-IS" : HeardRf ? "RF" : HeardIs ? (HeardCwop ? "APRS-IS · CWOP" : "APRS-IS") : "n/d"; } }
        public bool IsCwop { get { return HeardCwop && HeardIs && !HeardRf; } }
        public string PosText { get { return Lat.HasValue ? Lat.Value.ToString("0.0000", CultureInfo.InvariantCulture) + ", " + Lon.Value.ToString("0.0000", CultureInfo.InvariantCulture) : "—"; } }
    }

    /// <summary>Estaciones agrupadas en memoria. Paq. = paquetes UNICOS; Rec. = recepciones (un mismo paquete oido por varios caminos cuenta una vez como paquete y varias como recepcion). Objetos (;) e items ())
    /// son entidades propias: su posicion es la del objeto, no la del emisor. Posiciones de paquetes corregidos o terceros (}) se descartan.</summary>
    internal sealed class StationBook
    {
        private readonly Dictionary<string, Station> _d = new Dictionary<string, Station>(StringComparer.OrdinalIgnoreCase);
        public int Version; private const int Max = 2500, KeepRx = 100;
        public int Count { get { return _d.Count; } }

        public Station Get(string call) { Station s; return call != null && _d.TryGetValue(call, out s) ? s : null; }

        public List<Station> Sorted() { var l = new List<Station>(_d.Values); l.Sort((a, b) => b.LastUtc.CompareTo(a.LastUtc)); return l; }

        /// <summary>newPacket = false cuando es otra recepcion de un paquete ya contado; receptions = cuantas recepciones representa (historial).</summary>
        public void Add(Pkt p, bool newPacket = true, int receptions = 1)
        {
            bool obj = p.Dti == ";" || p.Dti == ")";
            Touch(p.Source, p, !obj, "Estación", newPacket, receptions);
            if (obj && p.Name.Length > 0) Touch(p.Name, p, true, p.Dti == ";" ? "Objeto" : "Ítem", newPacket, receptions);
            Version++;
            if (_d.Count > Max) { var l = Sorted(); for (int i = Max - 500; i < l.Count; i++) _d.Remove(l[i].Call); }
        }

        /// <summary>Totales de la base para una estacion (el historial cargado puede ser solo una parte de sus paquetes).</summary>
        public void SetTotals(string call, int packets, int receptions, DateTime lastUtc, int rfReceptions = 0, int isReceptions = 0)
        {
            Station s; if (!_d.TryGetValue(call, out s)) { s = new Station { Call = call }; _d[call] = s; }
            if (rfReceptions > 0) s.HeardRf = true; if (isReceptions > 0) s.HeardIs = true;      // origen = medios por los que se ha recibido ALGUNA vez (totales de la base), no solo lo cargado en memoria
            s.Packets = Math.Max(s.Packets, packets); s.Receptions = Math.Max(s.Receptions, receptions); if (lastUtc > s.LastUtc) s.LastUtc = lastUtc; Version++;
        }

        private void Touch(string call, Pkt p, bool usePos, string kind, bool newPacket, int receptions)
        {
            Station s; if (!_d.TryGetValue(call, out s)) { s = new Station { Call = call, Kind = kind }; _d[call] = s; }
            if (newPacket) s.Packets++; s.Receptions += receptions; if (p.Utc > s.LastUtc) s.LastUtc = p.Utc;
            if (p.Origin.Contains("RF")) s.HeardRf = true; if (p.Origin.Contains("IS")) s.HeardIs = true; if (p.IsCwop) s.HeardCwop = true;
            s.Recent.Add(p); if (s.Recent.Count > KeepRx) s.Recent.RemoveAt(0);
            if (usePos && p.HasValidPos && (!s.PosUtc.HasValue || p.Utc >= s.PosUtc.Value))
            { s.Lat = p.Lat; s.Lon = p.Lon; s.PosUtc = p.Utc; s.PosFormat = p.PosFormat; s.PosOrigin = p.Origin ?? ""; if (p.Symbol.Length > 0) s.Symbol = p.Symbol; }
            if (usePos && p.HasValidPos)
            {
                if ((p.Origin ?? "").Contains("RF") && (!s.RfPosUtc.HasValue || p.Utc >= s.RfPosUtc.Value)) { s.RfLat = p.Lat; s.RfLon = p.Lon; s.RfPosUtc = p.Utc; }
                if ((p.Origin ?? "").Contains("IS") && (!s.IsPosUtc.HasValue || p.Utc >= s.IsPosUtc.Value)) { s.IsLat = p.Lat; s.IsLon = p.Lon; s.IsPosUtc = p.Utc; }
            }
            if (p.Detail.Length > 0) s.Comment = p.Detail;
        }
    }
}
