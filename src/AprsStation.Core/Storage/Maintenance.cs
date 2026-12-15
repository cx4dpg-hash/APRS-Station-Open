using System.Text.Json;

namespace AprsStation.Core.Storage;

public enum StorageKind { Application, Personal, Backups, VersionCopies, Installers, Logs, Cache, Temporary, Other }

public sealed record StorageUsage(StorageKind Kind, long Bytes, int Files);

/// <summary>Un archivo prescindible que el mantenimiento puede eliminar, con la raiz de la que no puede salirse.</summary>
public sealed record CleanItem(StorageKind Kind, string Path, long Bytes, string Root);

public sealed record CleanResult(int Deleted, long Bytes, int Skipped);

/// <summary>Politica del mantenimiento (<c>config\maintenance.json</c>). El mantenimiento automatico solo toca temporales, registros antiguos, instaladores sobrantes y caches por encima del limite.</summary>
public sealed record MaintenancePolicy(bool Auto = true, int LogDays = 30, int CacheMaxMb = 400, int KeepInstallers = 1)
{
    private static readonly JsonSerializerOptions J = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true };
    public static string FileOf(string root) => System.IO.Path.Combine(root, "config", "maintenance.json");
    public static MaintenancePolicy Load(string root)
    {
        try { var f = FileOf(root); if (File.Exists(f)) return (JsonSerializer.Deserialize<MaintenancePolicy>(File.ReadAllText(f), J) ?? new()).Clamp(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }
    public MaintenancePolicy Clamp() => this with { LogDays = Math.Clamp(LogDays, 7, 3650), CacheMaxMb = Math.Clamp(CacheMaxMb, 50, 100_000), KeepInstallers = Math.Clamp(KeepInstallers, 0, 20) };
    public void Save(string root) { var f = FileOf(root); Directory.CreateDirectory(System.IO.Path.GetDirectoryName(f)!); File.WriteAllText(f, JsonSerializer.Serialize(Clamp(), J)); }
}

/// <summary>Inventario y limpieza del almacenamiento de la aplicacion. Lista BLANCA: solo se puede eliminar lo que reconoce como regenerable o prescindible; todo lo demas (configuracion, perfiles, credenciales,
/// bases, registros de Dire Wolf, respaldos, copias de versiones, datos originales y cualquier carpeta desconocida) queda fuera de su alcance.</summary>
public static class Maintenance
{
    private static readonly string[] BrowserCaches =
    {
        "webview2/EBWebView/Default/Cache", "webview2/EBWebView/Default/Code Cache", "webview2/EBWebView/Default/GPUCache", "webview2/EBWebView/Default/DawnGraphiteCache", "webview2/EBWebView/Default/DawnWebGPUCache",
        "webview2/EBWebView/Default/Service Worker/CacheStorage", "webview2/EBWebView/ShaderCache", "webview2/EBWebView/GrShaderCache", "webview2/EBWebView/GPUPersistentCache", "webview2/EBWebView/component_crx_cache", "webview2/EBWebView/extensions_crx_cache"
    };
    private static readonly string[] TempPatterns = { "aprs-tx-*.wav", "aprs-ver-*", "aprs-verify-*", "aprs-verificar-*", "aprs1ix*", "aprs10-*", "AprsStation-Manual.html" };

    private static readonly EnumerationOptions Deep = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };

    private static IEnumerable<FileInfo> Files(string dir) => Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", Deep) : Enumerable.Empty<FileInfo>();

    public static StorageKind Classify(string relative)
    {
        var p = relative.Replace('\\', '/'); var top = p.Split('/')[0].ToLowerInvariant();
        if (top is "config" or "secrets" or "data" or "generated") return StorageKind.Personal;
        if (top == "respaldos") return p.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || p.Contains("/.trabajo-", StringComparison.Ordinal) ? StorageKind.Temporary : StorageKind.Backups;
        if (top.StartsWith("backup-", StringComparison.Ordinal)) return StorageKind.VersionCopies;
        if (top is "logs" or "logs-actualizacion") return StorageKind.Logs;
        if (top is "meteo" or "tilecache") return StorageKind.Cache;
        if (top == "webview2") return BrowserCaches.Any(c => p.StartsWith(c + "/", StringComparison.OrdinalIgnoreCase)) ? StorageKind.Cache : StorageKind.Other;
        if (top == "updates")
        {
            if (p.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || p.StartsWith("updates/run", StringComparison.OrdinalIgnoreCase)) return StorageKind.Temporary;
            return p.StartsWith("updates/descargas/", StringComparison.OrdinalIgnoreCase) ? StorageKind.Installers : StorageKind.Other;
        }
        return StorageKind.Other;
    }

    /// <summary>Uso por categoria. <paramref name="installDir"/> es la aplicacion instalada; los temporales del sistema solo cuentan los que la aplicacion reconoce como suyos.</summary>
    public static List<StorageUsage> Scan(string root, string installDir, string tempDir)
    {
        var sum = Enum.GetValues<StorageKind>().ToDictionary(k => k, _ => (b: 0L, n: 0));
        void Add(StorageKind k, long b) { var v = sum[k]; sum[k] = (v.b + b, v.n + 1); }
        foreach (var f in Files(installDir)) Add(StorageKind.Application, f.Length);
        foreach (var f in Files(root)) Add(Classify(Path.GetRelativePath(root, f.FullName)), f.Length);
        foreach (var f in SystemTemp(tempDir)) Add(StorageKind.Temporary, f.Length);
        return sum.Select(kv => new StorageUsage(kv.Key, kv.Value.b, kv.Value.n)).ToList();
    }

    private static IEnumerable<FileInfo> SystemTemp(string tempDir)
    {
        if (!Directory.Exists(tempDir)) yield break;
        var top = new DirectoryInfo(tempDir);
        foreach (var pattern in TempPatterns)
            foreach (var e in top.EnumerateFileSystemInfos(pattern, new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
                if (e is FileInfo f) yield return f; else foreach (var x in Files(e.FullName)) yield return x;
    }

    /// <summary>Lo que se puede eliminar. <paramref name="manual"/> = false aplica la politica automatica (caches solo por encima del limite); true incluye todas las caches.
    /// Los temporales deben tener mas de un dia, para no tocar una operacion en curso.</summary>
    public static List<CleanItem> Plan(string root, string tempDir, MaintenancePolicy p, DateTime nowUtc, bool manual)
    {
        var l = new List<CleanItem>(); var all = Files(root).Select(f => (f, rel: Path.GetRelativePath(root, f.FullName).Replace('\\', '/'))).ToList();
        void Take(StorageKind k, FileInfo f, string r) => l.Add(new CleanItem(k, f.FullName, f.Length, r));
        bool Old(FileInfo f, double days) => (nowUtc - f.LastWriteTimeUtc).TotalDays > days;
        var kinds = all.Select(x => (x.f, x.rel, kind: Classify(x.rel))).ToList();

        foreach (var x in kinds.Where(x => x.kind == StorageKind.Temporary && Old(x.f, 1))) Take(StorageKind.Temporary, x.f, root);
        foreach (var f in SystemTemp(tempDir).Where(f => Old(f, 1))) Take(StorageKind.Temporary, f, tempDir);
        foreach (var x in kinds.Where(x => x.kind == StorageKind.Logs))
        {
            int days = x.rel.StartsWith("logs-actualizacion/", StringComparison.OrdinalIgnoreCase) ? Math.Max(90, p.LogDays) : p.LogDays;
            if (Old(x.f, days) && !x.f.Name.Equals("arranque.log", StringComparison.OrdinalIgnoreCase)) Take(StorageKind.Logs, x.f, root);
        }
        foreach (var x in kinds.Where(x => x.kind == StorageKind.Installers).OrderByDescending(x => x.f.LastWriteTimeUtc).Skip(p.KeepInstallers)) Take(StorageKind.Installers, x.f, root);
        var cache = kinds.Where(x => x.kind == StorageKind.Cache).OrderBy(x => x.f.LastWriteTimeUtc).ToList();
        if (manual) foreach (var x in cache) Take(StorageKind.Cache, x.f, root);
        else
        {
            long total = cache.Sum(x => x.f.Length), max = p.CacheMaxMb * 1048576L;
            foreach (var x in cache) { if (total <= max) break; Take(StorageKind.Cache, x.f, root); total -= x.f.Length; }
        }
        return l;
    }

    /// <summary>Elimina lo planificado. Comprueba de nuevo que cada archivo esta dentro de su raiz y que su categoria sigue siendo prescindible; lo que esta en uso se omite.</summary>
    public static CleanResult Execute(IEnumerable<CleanItem> items, string root, string tempDir)
    {
        int n = 0, skipped = 0; long b = 0;
        var okRoots = new[] { Full(root), Full(tempDir) };
        foreach (var i in items)
        {
            var full = Path.GetFullPath(i.Path); var r = Full(i.Root);
            bool inside = okRoots.Contains(r, StringComparer.OrdinalIgnoreCase) && full.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            bool allowed = inside && !Path.GetFileName(full).Equals("arranque.log", StringComparison.OrdinalIgnoreCase) && (string.Equals(r, Full(root), StringComparison.OrdinalIgnoreCase)
                ? Classify(Path.GetRelativePath(r, full)) is StorageKind.Temporary or StorageKind.Logs or StorageKind.Installers or StorageKind.Cache
                : IsOwnTemp(Path.GetRelativePath(r, full)));
            if (!allowed) { skipped++; continue; }
            try { var f = new FileInfo(full); if (!f.Exists) continue; long len = f.Length; f.Delete(); n++; b += len; PruneEmpty(f.Directory, r); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped++; }
        }
        return new CleanResult(n, b, skipped);
    }

    private static bool IsOwnTemp(string relative)
    {
        var top = relative.Replace('\\', '/').Split('/')[0];
        return TempPatterns.Any(p => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(p, top, true));
    }

    private static string Full(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');

    private static void PruneEmpty(DirectoryInfo? d, string root)
    {
        // solo se retiran carpetas vacias por debajo del primer nivel (las carpetas propias de la aplicacion se conservan)
        while (d != null && d.FullName.Length > root.Length && !string.Equals(d.Parent?.FullName.TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase))
        {
            try { if (d.EnumerateFileSystemInfos().Any()) return; d.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            d = d.Parent;
        }
    }
}
