using System.Globalization;
using System.Text.Json;

namespace AprsStation.Core.Weather;

/// <summary>Motor unico de meteorologia (historico y en vivo): pide un instante y una region; reutiliza la cache de mapas derivados y solo descarga lo que falta.
/// Los originales del satelite nunca se guardan. La cache tiene un limite configurable y descarta lo menos usado.</summary>
public sealed class WeatherService
{
    public const int FormatVersion = 6;
    public const int SlotMinutes = 20;
    public const long DefaultLimit = 200L << 20;
    /// <summary>Demora habitual entre el barrido y la publicacion del producto.</summary>
    public static readonly TimeSpan Latency = TimeSpan.FromMinutes(15);

    private readonly string _dir; private readonly IWeatherSource _source; private readonly Func<DateTime> _now;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, (DateTime Until, WeatherState State, string Reason)> _failed = new();
    public long LimitBytes { get; set; } = DefaultLimit;
    public long DownloadedBytes { get; private set; }
    public int Downloads { get; private set; }
    public string Directory => _dir;

    public WeatherService(string directory, IWeatherSource source, Func<DateTime>? now = null) { _dir = directory; _source = source; _now = now ?? (() => DateTime.UtcNow); }

    public static DateTime Floor(DateTime utc) => new(utc.Ticks - utc.Ticks % TimeSpan.FromMinutes(SlotMinutes).Ticks, DateTimeKind.Utc);

    /// <summary>Intervalos que rodean un instante (anterior y siguiente) y uno adelantado. En vivo, el ultimo publicado.</summary>
    public IReadOnlyList<DateTime> SlotsFor(DateTime utc)
    {
        var latest = Floor(_now() - Latency); var a = Floor(utc);
        if (a >= latest) return new[] { latest.AddMinutes(-SlotMinutes), latest };
        return new[] { a, a.AddMinutes(SlotMinutes), a.AddMinutes(2 * SlotMinutes) }.Where(t => t <= latest).ToArray();
    }

    private static string Name(DateTime slot, WeatherRegion r) => string.Format(CultureInfo.InvariantCulture, "v{0}_{1}_{2:yyyyMMddTHHmm}_{3}", FormatVersion, GoesCoverage.Satellite(slot), slot, r.Key);

    public WeatherMap? Cached(DateTime slot, WeatherRegion region)
    {
        string name = Name(slot, region), png = Path.Combine(_dir, name + ".png"), json = Path.Combine(_dir, name + ".json");
        if (!File.Exists(png) || !File.Exists(json)) return null;
        try
        {
            if (!Intact(png)) { Discard(name); return null; }      // archivo cortado o dañado: se vuelve a obtener
            var m = JsonSerializer.Deserialize<WeatherMap>(File.ReadAllText(json));
            if (m == null) return null;
            try { File.SetLastWriteTimeUtc(json, _now()); } catch (IOException) { }      // marca de uso para el descarte
            return m with { File = png };
        }
        catch (Exception e) when (e is JsonException or IOException) { return null; }
    }

    private static bool Intact(string png)
    {
        using var f = File.OpenRead(png); if (f.Length < 57) return false;
        var head = new byte[8]; var tail = new byte[12]; f.ReadExactly(head); f.Seek(-12, SeekOrigin.End); f.ReadExactly(tail);
        return head[0] == 137 && head[1] == 'P' && tail[4] == 'I' && tail[5] == 'E' && tail[6] == 'N' && tail[7] == 'D';
    }

    private void Discard(string name)
    {
        foreach (var ext in new[] { ".json", ".png" }) try { File.Delete(Path.Combine(_dir, name + ext)); } catch (IOException) { }
    }

    /// <summary>El visor no pudo leer un mapa: se descarta para obtenerlo de nuevo. Solo acepta nombres de esta cache.</summary>
    public bool Remove(string fileName)
    {
        string name = Path.GetFileNameWithoutExtension(Path.GetFileName(fileName));
        if (!name.StartsWith("v" + FormatVersion + "_", StringComparison.Ordinal) || !File.Exists(Path.Combine(_dir, name + ".png"))) return false;
        Discard(name); return true;
    }

    public async Task<WeatherResult> GetAsync(DateTime slot, WeatherRegion region, CancellationToken ct = default)
    {
        slot = Floor(slot);
        if (!GoesCoverage.Covers(region.LatMin + region.Span / 2, region.LonMin + region.Span / 2)) return new(slot, WeatherState.Unavailable, null, "Zona fuera de la cobertura del satélite GOES-East", false);
        if (slot < new DateTime(2018, 1, 1, 0, 0, 0, DateTimeKind.Utc)) return new(slot, WeatherState.Unavailable, null, "Sin datos satelitales de esa fecha", false);
        if (slot > _now()) return new(slot, WeatherState.Unavailable, null, "Todavía no hay datos de esa hora", false);
        if (Cached(slot, region) is { } hit) return new(slot, WeatherState.Ready, hit, "", true);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Cached(slot, region) is { } again) return new(slot, WeatherState.Ready, again, "", true);
            string name = Name(slot, region);
            if (_failed.TryGetValue(name, out var f) && f.Until > _now()) return new(slot, f.State, null, f.Reason, false);
            try
            {
                var built = await _source.BuildAsync(slot, region, ct).ConfigureAwait(false);
                if (built == null) return Fail(name, slot, WeatherState.Unavailable, "El satélite no publicó datos para esa hora", _now() - slot < TimeSpan.FromHours(2) ? 5 : 360);
                var (png, stats, bytes) = built.Value; DownloadedBytes += bytes; Downloads++;
                System.IO.Directory.CreateDirectory(_dir);
                string file = Path.Combine(_dir, name + ".png");
                File.WriteAllBytes(file + ".tmp", png); File.Move(file + ".tmp", file, true);
                var map = new WeatherMap(slot, GoesCoverage.Satellite(slot), region, file, stats, bytes, _now());
                File.WriteAllText(Path.Combine(_dir, name + ".json"), JsonSerializer.Serialize(map with { File = name + ".png" }));
                Trim(name);
                return new(slot, WeatherState.Ready, map, "", false);
            }
            catch (Safety.IsolationException) { return Fail(name, slot, WeatherState.Offline, "Sin conexión con el proveedor (instancia aislada) y sin datos guardados", 0.5); }
            catch (HttpRequestException e) { return Fail(name, slot, WeatherState.Offline, "No se pudo descargar: " + e.Message, 0.5); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return Fail(name, slot, WeatherState.Offline, "La descarga tardó demasiado", 0.5); }
            catch (Exception e) when (e is not OperationCanceledException) { return Fail(name, slot, WeatherState.Error, "Datos no legibles: " + e.GetType().Name, 10); }
        }
        finally { _gate.Release(); }
    }

    private WeatherResult Fail(string name, DateTime slot, WeatherState state, string reason, double minutes)
    {
        _failed[name] = (_now().AddMinutes(minutes), state, reason); return new(slot, state, null, reason, false);
    }

    public (int Maps, long Bytes) CacheSize()
    {
        if (!System.IO.Directory.Exists(_dir)) return (0, 0);
        var files = new DirectoryInfo(_dir).GetFiles("v*_*.*");
        return (files.Count(f => f.Extension == ".png"), files.Sum(f => f.Length));
    }

    /// <summary>Respeta el limite descartando los mapas usados hace mas tiempo (nunca el recien creado). Solo borra archivos de esta cache.</summary>
    public void Trim(string? keep = null)
    {
        if (!System.IO.Directory.Exists(_dir)) return;
        var d = new DirectoryInfo(_dir);
        foreach (var f in d.GetFiles("v*.png.tmp")) if (_now() - f.LastWriteTimeUtc > TimeSpan.FromHours(1)) try { f.Delete(); } catch (IOException) { }      // restos de una escritura interrumpida
        foreach (var f in d.GetFiles("v*_*.*")) if (!f.Name.StartsWith("v" + FormatVersion + "_", StringComparison.Ordinal)) try { f.Delete(); } catch (IOException) { }      // formatos anteriores
        long total = d.GetFiles("v*_*.*").Sum(f => f.Length);
        foreach (var j in d.GetFiles("v*_*.json").OrderBy(f => f.LastWriteTimeUtc))
        {
            if (total <= LimitBytes) break;
            string name = Path.GetFileNameWithoutExtension(j.Name); if (name == keep) continue;
            var png = new FileInfo(Path.Combine(_dir, name + ".png")); long freed = j.Length + (png.Exists ? png.Length : 0);
            try { j.Delete(); if (png.Exists) png.Delete(); total -= freed; } catch (IOException) { }
        }
    }
}
