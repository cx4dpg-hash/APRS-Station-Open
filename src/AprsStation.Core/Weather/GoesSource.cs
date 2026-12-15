using System.Globalization;
using System.Text.RegularExpressions;
using PureHDF;
using PureHDF.Selections;

namespace AprsStation.Core.Weather;

/// <summary>Origen de los datos de un instante (separado para poder probar el motor sin red).</summary>
public interface IWeatherSource
{
    /// <summary>Mapa derivado del instante, o null si el proveedor no publico datos para el.</summary>
    Task<(byte[] Png, WeatherStats Stats, long Bytes)?> BuildAsync(DateTime slotUtc, WeatherRegion region, CancellationToken ct);
}

/// <summary>Repositorio publico de NOAA (programa NODD, uso libre): productos GOES-East de nivel 2, leidos por tramos (solo las filas de la region).</summary>
public sealed class GoesSource : IWeatherSource
{
    private readonly HttpClient _http; private readonly Uri? _testOrigin;
    /// <summary>Variable con el servidor local que hace de proveedor en las pruebas aisladas (permite validar descargas y errores sin relajar el aislamiento).</summary>
    public const string TestOriginVar = "APRSSTATION_METEO_ORIGIN";
    public GoesSource(HttpMessageHandler? handler = null, Uri? testOrigin = null)
    {
        _testOrigin = testOrigin ?? TestOrigin(Environment.GetEnvironmentVariable(TestOriginVar));
        _http = new HttpClient(Safety.Isolation.Wrap(handler ?? new HttpClientHandler())) { Timeout = TimeSpan.FromSeconds(60) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("APRS-Station-weather");
    }

    /// <summary>El origen de prueba solo se admite con el aislamiento activo y apuntando a este mismo equipo; en cualquier otro caso se usa NOAA.</summary>
    public static Uri? TestOrigin(string? value) => Safety.Isolation.Active && Uri.TryCreate(value, UriKind.Absolute, out var u) && Safety.Isolation.IsLoopbackHost(u.Host) ? u : null;

    public string Host(string satellite) => _testOrigin != null ? _testOrigin.ToString().TrimEnd('/') + "/" + satellite + "/" : "https://noaa-" + satellite + ".s3.amazonaws.com/";

    /// <summary>Archivo de un producto para el instante (los nombres incluyen la hora de inicio del barrido).</summary>
    private async Task<(Uri Url, long Size)?> FindAsync(string satellite, string product, DateTime t, CancellationToken ct)
    {
        string prefix = string.Format(CultureInfo.InvariantCulture, "{0}/{1:yyyy}/{2:000}/{1:HH}/", product, t, t.DayOfYear);
        string stamp = string.Format(CultureInfo.InvariantCulture, "_s{0:yyyy}{1:000}{0:HHmm}", t, t.DayOfYear);
        var xml = await ListAsync(Host(satellite) + "?list-type=2&prefix=" + prefix, ct).ConfigureAwait(false);
        foreach (Match m in Regex.Matches(xml, "<Key>([^<]+)</Key>.*?<Size>(\\d+)</Size>"))
            if (m.Groups[1].Value.Contains(stamp, StringComparison.Ordinal)) return (new Uri(Host(satellite) + m.Groups[1].Value), long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        return null;
    }

    /// <summary>Listado con hasta tres intentos: una respuesta cortada no deja el instante sin meteorologia.</summary>
    private async Task<string> ListAsync(string url, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return await _http.GetStringAsync(url, ct).ConfigureAwait(false); }
            catch (Exception e) when (attempt < 3 && e is HttpRequestException or IOException) { await Task.Delay(500 * attempt, ct).ConfigureAwait(false); }
        }
    }

    public async Task<(byte[] Png, WeatherStats Stats, long Bytes)?> BuildAsync(DateTime slotUtc, WeatherRegion region, CancellationToken ct)
    {
        string sat = GoesCoverage.Satellite(slotUtc);
        var acha = await FindAsync(sat, "ABI-L2-ACHA2KMF", slotUtc, ct).ConfigureAwait(false);
        var cod = await FindAsync(sat, "ABI-L2-CODF", slotUtc, ct).ConfigureAwait(false);
        var phase = await FindAsync(sat, "ABI-L2-ACTPF", slotUtc, ct).ConfigureAwait(false);
        if (acha == null || cod == null || phase == null) return null;
        return await Task.Run<(byte[], WeatherStats, long)?>(() =>
        {
            long bytes = 0;
            var h = Open(acha.Value, region, ct, ref bytes, "HT", "DQF");
            var d = Open(cod.Value, region, ct, ref bytes, "COD")[0];
            var p = Open(phase.Value, region, ct, ref bytes, "Phase")[0];
            var (png, stats) = MapBuilder.Build(region, h[0], h[1], d, p);
            return (png, stats, bytes);
        }, ct).ConfigureAwait(false);
    }

    private GoesWindow[] Open((Uri Url, long Size) f, WeatherRegion region, CancellationToken ct, ref long bytes, params string[] variables)
    {
        using var stream = new RangeStream(_http, f.Url, f.Size, ct);
        using var file = H5File.Open(stream, leaveOpen: true);
        var result = Read(file, region, variables);
        bytes += stream.Downloaded;
        return result;
    }

    /// <summary>Lee de un archivo abierto las ventanas que cubren la region (con margen para el paralaje).</summary>
    public static GoesWindow[] Read(PureHDF.VOL.Native.NativeFile file, WeatherRegion region, params string[] variables)
    {
        double Number(string variable, string name, double fallback)
        {
            var v = file.Dataset(variable); if (!v.AttributeExists(name)) return fallback;
            var a = v.Attribute(name); var t = a.Type;
            if (t.Class == H5DataTypeClass.FloatingPoint) return t.Size == 4 ? a.Read<float[]>()[0] : a.Read<double[]>()[0];
            return t.Size switch { 1 => a.Read<byte[]>()[0], 2 => a.Read<short[]>()[0], 4 => a.Read<int[]>()[0], _ => a.Read<long[]>()[0] };
        }
        double xs = Number("x", "scale_factor", 1), xo = Number("x", "add_offset", 0), ys = Number("y", "scale_factor", 1), yo = Number("y", "add_offset", 0);
        double cMin = double.MaxValue, cMax = double.MinValue, rMin = double.MaxValue, rMax = double.MinValue;
        for (int i = 0; i <= 20; i++)
            for (int j = 0; j <= 20; j++)
                foreach (double height in new[] { 0.0, 16000.0 })
                {
                    var (x, y) = MapBuilder.Scan(region.LatMin + region.Span * i / 20, region.LonMin + region.Span * j / 20, height);
                    if (!double.IsFinite(x) || !double.IsFinite(y)) continue;
                    cMin = Math.Min(cMin, (x - xo) / xs); cMax = Math.Max(cMax, (x - xo) / xs); rMin = Math.Min(rMin, (y - yo) / ys); rMax = Math.Max(rMax, (y - yo) / ys);
                }
        return variables.Select(name =>
        {
            var ds = file.Dataset(name); var dims = ds.Space.Dimensions;
            int c0 = (int)Math.Max(0, cMin - 3), r0 = (int)Math.Max(0, rMin - 3), c1 = (int)Math.Min((double)dims[1] - 1, cMax + 3), r1 = (int)Math.Min((double)dims[0] - 1, rMax + 3);
            int w = c1 - c0 + 1, h = r1 - r0 + 1;
            var sel = new HyperslabSelection(2, new[] { (ulong)r0, (ulong)c0 }, new[] { (ulong)h, (ulong)w });
            var memory = new HyperslabSelection(1, new ulong[] { 0 }, new[] { (ulong)(w * h) });
            var dimsOut = new[] { (ulong)(w * h) };
            double scale = Number(name, "scale_factor", 1), offset = Number(name, "add_offset", 0), fill = Number(name, "_FillValue", double.NaN);
            var values = new float[w * h];
            if (ds.Type.Size == 2)
            {
                var raw = ds.Read<short[]>(sel, memory, dimsOut);      // NetCDF de GOES guarda valores sin signo en enteros de 16 bits
                double f16 = fill < 0 ? fill + 65536 : fill;
                for (int k = 0; k < raw.Length; k++) { ushort u = unchecked((ushort)raw[k]); values[k] = u == f16 ? float.NaN : (float)(u * scale + offset); }
            }
            else
            {
                var raw = ds.Read<byte[]>(sel, memory, dimsOut);
                double f8 = fill < 0 ? fill + 256 : fill;
                for (int k = 0; k < raw.Length; k++) values[k] = raw[k] == f8 ? float.NaN : (float)(raw[k] * scale + offset);
            }
            return new GoesWindow(values, w, h, xs, xo, ys, yo, c0, r0);
        }).ToArray();
    }
}
