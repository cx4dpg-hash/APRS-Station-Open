using System.Buffers.Binary;
using System.IO.Compression;

namespace AprsStation.Core.Weather;

/// <summary>Ventana de un producto GOES en su grilla fija: valores fisicos (NaN = sin dato) y la relacion entre angulos de barrido e indices.</summary>
public sealed record GoesWindow(float[] Values, int Width, int Height, double XScale, double XOffset, double YScale, double YOffset, int Col0, int Row0)
{
    public float At(double x, double y)
    {
        int c = (int)Math.Round((x - XOffset) / XScale) - Col0, r = (int)Math.Round((y - YOffset) / YScale) - Row0;
        return c < 0 || r < 0 || c >= Width || r >= Height ? float.NaN : Values[r * Width + c];
    }
}

/// <summary>Convierte los productos satelitales en el mapa regional que dibuja el visor. Reglas de fidelidad:
/// la ALTURA DE CIMA es la del satelite, sin modificar (solo se redondea a 64 m); el ESPESOR es estimado a partir del espesor optico y, por lo tanto, tambien la base;
/// una nube detectada sin altura se marca con presencia parcial usando una altura vecina (a no mas de 15 km); lo que no se puede determinar se marca SIN INFORMACION, nunca como cielo despejado.
/// PNG de ancho n y alto 3n: arriba la capa baja (cima bajo 3 km), en el medio la media y alta, abajo la fraccion sin informacion. R = cima / 64 m, G = presencia, B = espesor / 32 m.</summary>
public static class MapBuilder
{
    public const double Req = 6378137.0, Rpol = 6356752.31414, SatHeight = 35786023.0;
    public const double TopStep = 64, ThicknessStep = 32;
    /// <summary>Cimas desde esta altura forman la capa alta.</summary>
    public const double HighFrom = 3000;

    /// <summary>Angulos de barrido con que el satelite ve un punto situado a una altura (incluye la correccion de paralaje).</summary>
    public static (double X, double Y) Scan(double latDeg, double lonDeg, double height)
    {
        double lat = latDeg * Math.PI / 180, dlon = (lonDeg - GoesCoverage.Longitude) * Math.PI / 180, e2 = 1 - (Rpol / Req) * (Rpol / Req);
        double s = Math.Sin(lat), n = Req / Math.Sqrt(1 - e2 * s * s);
        double px = (n + height) * Math.Cos(lat) * Math.Cos(dlon), py = (n + height) * Math.Cos(lat) * Math.Sin(dlon), pz = (n * (1 - e2) + height) * s;
        double sx = SatHeight + Req - px, sy = -py, sz = pz;
        return (Math.Asin(-sy / Math.Sqrt(sx * sx + sy * sy + sz * sz)), Math.Atan(sz / sx));
    }

    private static readonly double[] Levels = Enumerable.Range(1, 12).Select(i => 250.0 * i).Concat(Enumerable.Range(0, 22).Select(i => 3600.0 + 600 * i)).ToArray();

    /// <summary>Espesor ESTIMADO (m): estratocumulo adiabatico para nube baja y media (radio efectivo 10 um); relacion amplia para nube alta. Nunca mayor que la cima menos 50 m.</summary>
    public static double Thickness(double top, double tau)
    {
        bool known = double.IsFinite(tau) && tau > 0;
        double t = top < 4000 ? (known ? Math.Clamp(Math.Sqrt(5555.6 * tau), 150, 1200) : 300) : (known ? Math.Clamp(500 + 300 * Math.Sqrt(tau), 400, 4000) : 1000);
        return Math.Max(50, Math.Min(t, top - 50));
    }

    public static (byte[] Png, WeatherStats Stats) Build(WeatherRegion region, GoesWindow height, GoesWindow quality, GoesWindow depth, GoesWindow phase)
    {
        int n = region.Cells; int size = n * n;
        var top = new float[size]; var thick = new float[size]; var weight = new float[size];
        int cloudy = 0, noHeight = 0, lowQuality = 0, low = 0, mid = 0, high = 0;
        var pending = new List<int>(); var unknown = new float[size];
        for (int r = 0; r < n; r++)
        {
            double lat = region.LatMax - (r + 0.5) * region.Span / n;      // fila 0 = norte
            for (int c = 0; c < n; c++)
            {
                double lon = region.LonMin + (c + 0.5) * region.Span / n; int i = r * n + c;
                for (int l = Levels.Length - 1; l >= 0; l--)          // de arriba hacia abajo: lo alto oculta lo bajo
                {
                    double h = Levels[l]; var (x, y) = Scan(lat, lon, h); float v = height.At(x, y);
                    if (!(Math.Abs(v - h) <= (h <= 3000 ? 200 : 400))) continue;
                    top[i] = v; thick[i] = (float)Thickness(v, depth.At(x, y)); weight[i] = 1; cloudy++;
                    if (quality.At(x, y) > 0) lowQuality++;
                    if (v < 3000) low++; else if (v < 6000) mid++; else high++;
                    break;
                }
                if (weight[i] == 0)
                {
                    var (x, y) = Scan(lat, lon, 1200); float p = phase.At(x, y);
                    if (float.IsNaN(p) || p > 4) unknown[i] = 1;                            // sin observacion valida
                    else if (p >= 1) { if (float.IsNaN(height.At(x, y))) pending.Add(i); }
                }
            }
        }
        var (_, _, dist, source) = Nearest(top, thick, weight, n);
        double cellKm = region.Span * 111.0 / n;
        foreach (int i in pending)
            if (dist[i] * cellKm <= 15 && source[i] >= 0) { weight[i] = 0.45f; top[i] = top[source[i]]; thick[i] = thick[source[i]]; noHeight++; }
            else unknown[i] = 1;                                                            // hay nube pero no se sabe a que altura: no se dibuja ni se afirma cielo despejado
        // Dos capas separadas: al interpolar no aparecen alturas intermedias entre la nube baja y la alta que el satelite no midio.
        var rgba = new byte[size * 12];
        for (int layer = 0; layer < 2; layer++)
        {
            var w = new float[size]; var exact = new float[size];
            for (int i = 0; i < size; i++) if (weight[i] > 0 && (top[i] >= HighFrom) == (layer == 1)) { w[i] = weight[i]; exact[i] = 1; }
            var (nearTop, nearThick, _, _) = Nearest(top, thick, exact, n);
            var smooth = Blur(w, n);
            for (int i = 0; i < size; i++)
            {
                int o = (layer * size + i) * 4;
                rgba[o] = (byte)Math.Clamp(Math.Round(nearTop[i] / TopStep), 0, 255);
                rgba[o + 1] = (byte)Math.Clamp(Math.Round(smooth[i] * 255), 0, 255);
                rgba[o + 2] = (byte)Math.Clamp(Math.Round(nearThick[i] / ThicknessStep), 0, 255);
                rgba[o + 3] = 255;
            }
        }
        var blurred = Blur(unknown, n);
        for (int i = 0; i < size; i++) { int o = (2 * size + i) * 4; rgba[o] = (byte)Math.Clamp(Math.Round(blurred[i] * 255), 0, 255); rgba[o + 3] = 255; }
        var tops = top.Where((_, i) => weight[i] == 1).OrderBy(v => v).ToArray(); var ths = thick.Where((_, i) => weight[i] == 1).OrderBy(v => v).ToArray();
        int Q(float[] a, double q) => a.Length == 0 ? 0 : (int)a[(int)Math.Min(a.Length - 1, q * a.Length)];
        var stats = new WeatherStats(F(cloudy + noHeight), F(low), F(mid), F(high), F(noHeight), cloudy == 0 ? 0 : Math.Round((double)lowQuality / cloudy, 3), Q(tops, 0.1), Q(tops, 0.5), Q(tops, 0.9), Q(ths, 0.5), F(unknown.Count(u => u > 0)));
        return (Png(rgba, n, 3 * n), stats);
        double F(int k) => Math.Round((double)k / size, 3);
    }

    /// <summary>Valores del vecino nublado mas cercano (dos pasadas): sirve para interpolar sin arrastrar alturas a cero en los bordes.</summary>
    private static (float[] Top, float[] Thick, float[] Dist, int[] Source) Nearest(float[] top, float[] thick, float[] weight, int n)
    {
        var src = new int[n * n]; var dist = new float[n * n];
        for (int i = 0; i < n * n; i++) { bool own = weight[i] == 1; src[i] = own ? i : -1; dist[i] = own ? 0 : float.MaxValue; }
        void Try(int i, int r, int c)
        {
            if (r < 0 || c < 0 || r >= n || c >= n) return;
            int s = src[r * n + c]; if (s < 0) return;
            float dr = i / n - s / n, dc = i % n - s % n, d = MathF.Sqrt(dr * dr + dc * dc);
            if (d < dist[i]) { dist[i] = d; src[i] = s; }
        }
        for (int r = 0; r < n; r++) for (int c = 0; c < n; c++) { int i = r * n + c; Try(i, r - 1, c - 1); Try(i, r - 1, c); Try(i, r - 1, c + 1); Try(i, r, c - 1); }
        for (int r = n - 1; r >= 0; r--) for (int c = n - 1; c >= 0; c--) { int i = r * n + c; Try(i, r + 1, c + 1); Try(i, r + 1, c); Try(i, r + 1, c - 1); Try(i, r, c + 1); }
        return (src.Select(s => s < 0 ? 0 : top[s]).ToArray(), src.Select(s => s < 0 ? 0 : thick[s]).ToArray(), dist, src);
    }

    private static float[] Blur(float[] v, int n)
    {
        float[] k = { 0.016f, 0.221f, 0.526f, 0.221f, 0.016f };      // gaussiana de 0,7 celdas
        var a = new float[v.Length]; var b = new float[v.Length];
        for (int r = 0; r < n; r++) for (int c = 0; c < n; c++) { float s = 0; for (int j = -2; j <= 2; j++) s += k[j + 2] * v[r * n + Math.Clamp(c + j, 0, n - 1)]; a[r * n + c] = s; }
        for (int r = 0; r < n; r++) for (int c = 0; c < n; c++) { float s = 0; for (int j = -2; j <= 2; j++) s += k[j + 2] * a[Math.Clamp(r + j, 0, n - 1) * n + c]; b[r * n + c] = s; }
        return b;
    }

    /// <summary>PNG RGBA de 8 bits (sin dependencias graficas).</summary>
    public static byte[] Png(byte[] rgba, int width, int height)
    {
        var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.SmallestSize, true))
        {
            var line = new byte[width * 4];
            for (int r = 0; r < height; r++)
            {
                z.WriteByte(2);                                                  // filtro «arriba»
                for (int i = 0; i < width * 4; i++) line[i] = (byte)(rgba[r * width * 4 + i] - (r == 0 ? 0 : rgba[(r - 1) * width * 4 + i]));
                z.Write(line);
            }
        }
        var png = new MemoryStream(); png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var head = new byte[13]; BinaryPrimitives.WriteInt32BigEndian(head, width); BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), height); head[8] = 8; head[9] = 6;
        Chunk("IHDR", head); Chunk("IDAT", raw.ToArray()); Chunk("IEND", Array.Empty<byte>());
        return png.ToArray();
        void Chunk(string type, byte[] data)
        {
            var body = new byte[4 + data.Length]; for (int i = 0; i < 4; i++) body[i] = (byte)type[i]; data.CopyTo(body, 4);
            Span<byte> u = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(u, data.Length); png.Write(u); png.Write(body);
            uint crc = 0xFFFFFFFF; foreach (byte x in body) { crc ^= x; for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1; }
            BinaryPrimitives.WriteUInt32BigEndian(u, ~crc); png.Write(u);
        }
    }
}
