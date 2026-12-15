using System.Globalization;
using System.Text.RegularExpressions;

namespace AprsStation.Core.Storage;

/// <summary>Un respaldo de datos o de la aplicacion generado por las actualizaciones (<c>backup-*</c> en la carpeta de datos). <see cref="Version"/> sale del nombre (hash del commit o etiqueta); <see cref="Protected"/> + <see cref="WhyProtected"/>
/// dicen por que la politica nunca lo propone para eliminar.</summary>
public sealed record BackupEntry(string Path, string Name, string Kind, string Version, DateTime Utc, long Bytes, bool Protected, string WhyProtected);

/// <summary>Politica de conservacion de respaldos. Es SOLO una propuesta: aplicarla (eliminar) exige una accion explicita y confirmada del operador; nunca se ejecuta sola ni durante una actualizacion.</summary>
public sealed record BackupPolicy(int KeepLatest = 10, int MaxAgeDays = 90, long MaxTotalBytes = 0, int ProtectRecentDays = 7, int KeepPerVersion = 1, int KeepVersions = 5);

public sealed record BackupPlan(IReadOnlyList<BackupEntry> Keep, IReadOnlyList<BackupEntry> Remove, long BytesToFree, long TotalBytes);

public static class BackupCatalog
{
    private static readonly Regex NameRx = new(@"^backup-(?<kind>pre|datos-pre|guardados)(-(?<rest>.+))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Lista los respaldos de <paramref name="root"/> (carpetas <c>backup-*</c>), mas recientes primero. Solo lectura. El tamaño se calcula recorriendo cada carpeta (puede tardar).</summary>
    public static List<BackupEntry> Scan(string root, bool withSize = true)
    {
        var list = new List<BackupEntry>(); if (!Directory.Exists(root)) return list;
        foreach (var d in new DirectoryInfo(root).GetDirectories("backup-*"))
        {
            var m = NameRx.Match(d.Name); string kind = m.Success ? m.Groups["kind"].Value.ToLowerInvariant() : "otro"; string rest = m.Success ? m.Groups["rest"].Value : d.Name.Substring(7);
            string version = VersionOf(rest); long bytes = 0; if (withSize) { try { foreach (var f in d.EnumerateFiles("*", SearchOption.AllDirectories)) bytes += f.Length; } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            list.Add(new BackupEntry(d.FullName, d.Name, kind, version, d.LastWriteTimeUtc, bytes, false, ""));
        }
        return list.OrderByDescending(x => x.Utc).ToList();
    }

    /// <summary>Version tal como figura en el nombre: el hash del commit (sin la hora ni «-dirty») o la etiqueta.</summary>
    public static string VersionOf(string rest)
    {
        var parts = (rest ?? "").Split('-', StringSplitOptions.RemoveEmptyEntries); if (parts.Length == 0) return "";
        return parts[0];
    }

    /// <summary>Plan de conservacion (funcion pura). Se proponen para eliminar los respaldos que superan <see cref="BackupPolicy.KeepLatest"/>, la antigüedad o el espacio, EXCEPTO los protegidos: los mas recientes (KeepLatest), los de los ultimos
    /// <see cref="BackupPolicy.ProtectRecentDays"/> dias, el mas reciente de cada una de las ultimas KeepVersions versiones (KeepPerVersion) y todo respaldo de guardados (<c>backup-guardados-*</c>: recorridos sin vencimiento). Los protegidos no cuentan para la propuesta de eliminacion.</summary>
    public static BackupPlan Plan(IReadOnlyList<BackupEntry> all, BackupPolicy p, DateTime nowUtc)
    {
        var ordered = all.OrderByDescending(x => x.Utc).ToList(); var prot = new Dictionary<string, string>();
        for (int i = 0; i < ordered.Count && i < Math.Max(1, p.KeepLatest); i++) prot[ordered[i].Path] = "entre los " + Math.Max(1, p.KeepLatest) + " más recientes";
        foreach (var e in ordered) if ((nowUtc - e.Utc).TotalDays < p.ProtectRecentDays) prot.TryAdd(e.Path, "de los últimos " + p.ProtectRecentDays + " días");
        foreach (var g in ordered.Where(x => x.Version.Length > 0).GroupBy(x => x.Version).OrderByDescending(g => g.Max(x => x.Utc)).Take(Math.Max(0, p.KeepVersions))) foreach (var e in g.Take(Math.Max(0, p.KeepPerVersion))) prot.TryAdd(e.Path, "el más reciente de la versión " + g.Key + " (una de las " + p.KeepVersions + " últimas versiones)");
        foreach (var e in ordered) if (e.Kind == "guardados") prot.TryAdd(e.Path, "respaldo de recorridos guardados");
        var keep = new List<BackupEntry>(); var remove = new List<BackupEntry>(); long total = ordered.Sum(x => x.Bytes), remaining = total;
        foreach (var e in ordered)
        {
            if (prot.TryGetValue(e.Path, out var why)) { keep.Add(e with { Protected = true, WhyProtected = why }); continue; }
            keep.Add(e);
        }
        // candidatos (no protegidos), de mas antiguo a mas nuevo: por antigüedad y luego por espacio
        var cand = keep.Where(x => !x.Protected).OrderBy(x => x.Utc).ToList();
        foreach (var e in cand) if (p.MaxAgeDays > 0 && (nowUtc - e.Utc).TotalDays > p.MaxAgeDays) { remove.Add(e); remaining -= e.Bytes; }
        if (p.MaxTotalBytes > 0) foreach (var e in cand) { if (remaining <= p.MaxTotalBytes) break; if (remove.Contains(e)) continue; remove.Add(e); remaining -= e.Bytes; }
        var rs = remove.Select(x => x.Path).ToHashSet(); keep = keep.Where(x => !rs.Contains(x.Path)).ToList();
        return new BackupPlan(keep, remove.OrderBy(x => x.Utc).ToList(), remove.Sum(x => x.Bytes), total);
    }

    /// <summary>Comprueba la integridad de un respaldo (solo lectura): cada <c>*.db</c> debe abrir y pasar <c>PRAGMA quick_check</c>; una carpeta sin bases se considera de archivos (se cuenta, no se verifica).</summary>
    public static (bool Ok, string Detail) Verify(BackupEntry e)
    {
        try
        {
            var dbs = new DirectoryInfo(e.Path).EnumerateFiles("*.db", SearchOption.AllDirectories).ToList(); if (dbs.Count == 0) return (true, "sin bases de datos (solo archivos)");
            int ok = 0; foreach (var f in dbs) { using var db = SqliteDb.Open(f.FullName, readOnly: true); var r = db.Query("PRAGMA quick_check"); if (r.Count > 0 && (r[0][0] as string) == "ok") ok++; else return (false, f.Name + ": la comprobación de integridad falló"); }
            return (true, ok + " base(s) íntegra(s)");
        }
        catch (Exception ex) { return (false, ex.GetType().Name + ": " + ex.Message); }
    }

    public static string SizeText(long b) => b >= 1L << 30 ? (b / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB" : (b / (double)(1L << 20)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
}
