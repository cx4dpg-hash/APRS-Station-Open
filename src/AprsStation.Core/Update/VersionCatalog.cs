using System.Text;
using System.Text.Json;

namespace AprsStation.Core.Update;

public enum VersionRelation { Installed, Update, Rollback, Incompatible }

public sealed record CatalogEntry(UpdateManifest Manifest, VersionRelation Relation, string Reason)
{
    public bool CanInstall => Relation is VersionRelation.Update or VersionRelation.Rollback;
}

public sealed record Catalog(bool Available, string Detail, IReadOnlyList<CatalogEntry> Entries);

/// <summary>Catalogo de versiones del canal (<c>versions.json</c>, junto a <c>latest.json</c>): una lista de manifiestos, CADA UNO firmado como <c>latest.json</c>. Una entrada con firma no valida,
/// de otra aplicacion o con direcciones fuera del canal se descarta. No cambia el formato firmado: las versiones anteriores de la aplicacion ignoran el archivo.</summary>
public static class VersionCatalog
{
    public const string FileName = "versions.json";
    /// <summary>Primera version a la que se puede volver: desde ella los perfiles, el historial del digipeater y las bases se comparten sin perdida.</summary>
    public const string OldestReversible = "2.0.0-rc13";
    public const int Keep = 5;

    public static (VersionRelation Relation, string Reason) Compare(string version, string installed)
    {
        var v = UpdateVersion.Parse(version); var i = UpdateVersion.Parse(installed);
        if (v == null || i == null) return (VersionRelation.Incompatible, "no se puede comparar la versión");
        int c = v.CompareTo(i);
        if (c == 0) return (VersionRelation.Installed, "es la versión instalada");
        if (c > 0) return (VersionRelation.Update, "posterior a la instalada");
        return v.CompareTo(UpdateVersion.Parse(OldestReversible)) < 0
            ? (VersionRelation.Incompatible, "anterior a " + OldestReversible + ": no garantiza leer los perfiles y datos actuales")
            : (VersionRelation.Rollback, "anterior a la instalada; conserva perfiles y datos");
    }

    /// <summary>Entradas validas, de la mas nueva a la mas antigua, sin repetir numero de version.</summary>
    public static IReadOnlyList<UpdateManifest> Parse(string json, IReadOnlyDictionary<string, byte[]> keys, out int rejected, out string error)
    {
        rejected = 0; error = ""; var l = new List<UpdateManifest>();
        try
        {
            using var d = JsonDocument.Parse(json); var r = d.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("schema", out var s) || s.GetInt32() != 1 || !r.TryGetProperty("versions", out var vs) || vs.ValueKind != JsonValueKind.Array) { error = "formato de catálogo no admitido"; return l; }
            foreach (var e in vs.EnumerateArray())
            {
                var m = UpdateManifest.Parse(e.GetRawText(), out _);
                if (m == null || m.App != "APRS Station" || !keys.TryGetValue(m.KeyId, out var spki) || !m.Verify(spki)) { rejected++; continue; }
                l.Add(m);
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { error = e.Message; return new List<UpdateManifest>(); }
        return Order(l);
    }

    private static List<UpdateManifest> Order(IEnumerable<UpdateManifest> l)
        => l.OrderByDescending(m => UpdateVersion.Parse(m.Version)!).GroupBy(m => UpdateVersion.Parse(m.Version)!.Text).Select(g => g.First()).ToList();

    /// <summary>Texto del catalogo tras añadir una version publicada: conserva las <paramref name="keep"/> mas nuevas. Lo usa la herramienta de publicacion.</summary>
    public static string Merge(string? existingJson, string latestJson, IReadOnlyDictionary<string, byte[]> keys, int keep, out IReadOnlyList<UpdateManifest> kept)
    {
        var latest = UpdateManifest.Parse(latestJson, out var err) ?? throw new InvalidOperationException("manifiesto no valido: " + err);
        if (!keys.TryGetValue(latest.KeyId, out var spki) || !latest.Verify(spki)) throw new InvalidOperationException("la firma del manifiesto nuevo no es valida");
        var list = new List<UpdateManifest> { latest };
        if (!string.IsNullOrWhiteSpace(existingJson)) list.AddRange(Parse(existingJson, keys, out _, out _).Where(m => UpdateVersion.Parse(m.Version)!.Text != UpdateVersion.Parse(latest.Version)!.Text));
        kept = Order(list).Take(Math.Max(1, keep)).ToList();
        var sb = new StringBuilder("{\n\"schema\": 1,\n\"versions\": [\n");
        sb.Append(string.Join(",\n", kept.Select(m => m.ToJson().TrimEnd())));
        return sb.Append("\n]\n}\n").ToString();
    }
}
