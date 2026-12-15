namespace AprsStation.Core.Position;

/// <summary>Trazado automatico de los recorridos del periodo: SOLO posiciones recibidas, unidas por rectas. No agrega puntos, no ajusta a calles y no une a traves de un hueco del historial.</summary>
public static class PeriodTrack
{
    /// <summary>Mas tiempo sin posiciones que esto corta la linea: lo ocurrido entre medio no se conoce.</summary>
    public const int GapMinutes = 30;
    /// <summary>Un tramo que nunca se aleja esto de su primera posicion no es desplazamiento (estacion quieta o ruido del GPS).</summary>
    public const double MoveM = 250;
    /// <summary>Posiciones a menos de esto del vertice anterior no agregan vertice.</summary>
    public const double VertexM = 25;
    /// <summary>Un salto de mas de 2 km a mas de esta velocidad no es un desplazamiento creible: corta la linea.</summary>
    public const double MaxKmh = 1100;

    /// <summary>Tramos dibujables (dos vertices o mas, con desplazamiento) de las posiciones de UNA estacion. Vacio = no se traza nada.</summary>
    public static List<List<(double Lat, double Lon)>> Segments(IEnumerable<TrackSample> samples)
    {
        var res = new List<List<(double, double)>>(); var cur = new List<(double Lat, double Lon)>(); double far = 0; TrackSample? prev = null;
        void Close() { if (cur.Count >= 2 && far >= MoveM) res.Add(cur); cur = new(); far = 0; }
        foreach (var s in samples.OrderBy(x => x.Utc))
        {
            if (prev != null)
            {
                double sec = (s.Utc - prev.Utc).TotalSeconds, m = StationTrack.DistanceM(prev.Lat, prev.Lon, s.Lat, s.Lon);
                if (sec > GapMinutes * 60 || (m > 2000 && m / Math.Max(1, sec) * 3.6 > MaxKmh)) Close();
            }
            prev = s;
            if (cur.Count == 0) { cur.Add((s.Lat, s.Lon)); continue; }
            far = Math.Max(far, StationTrack.DistanceM(cur[0].Lat, cur[0].Lon, s.Lat, s.Lon));
            var last = cur[cur.Count - 1]; if (StationTrack.DistanceM(last.Lat, last.Lon, s.Lat, s.Lon) >= VertexM) cur.Add((s.Lat, s.Lon));
        }
        Close(); return res;
    }
}
