using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AprsStation.Core.Update;

namespace AprsStation.Core.Storage;

public sealed record BackupFile(string Path, long Size, string Sha256);

/// <summary>Descripcion que viaja dentro de cada respaldo personal (<c>manifest.json</c>).</summary>
public sealed record BackupManifest(int Schema, string Version, DateTime CreatedUtc, string Reason, string Identity, List<BackupFile> Files, Dictionary<string, long> Summary);

public sealed record PersonalBackupEntry(string Path, string Name, long Bytes, BackupManifest? Manifest, bool Protected)
{
    public DateTime Utc => Manifest?.CreatedUtc ?? File.GetLastWriteTimeUtc(Path);
    public string Reason => Manifest?.Reason ?? "ilegible";
}

/// <summary>Configuracion de los respaldos automaticos y de su conservacion (<c>config\backup.json</c>).</summary>
public sealed record PersonalBackupSettings(bool Auto = true, int EveryHours = 24, int Keep = 7, int MaxAgeDays = 60, int MaxMb = 1024)
{
    public static string FileOf(string root) => System.IO.Path.Combine(root, "config", "backup.json");
    private static readonly JsonSerializerOptions J = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true };

    public static PersonalBackupSettings Load(string root)
    {
        try { var f = FileOf(root); if (File.Exists(f)) return (JsonSerializer.Deserialize<PersonalBackupSettings>(File.ReadAllText(f), J) ?? new()).Clamp(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    public PersonalBackupSettings Clamp() => this with { EveryHours = Math.Clamp(EveryHours, 1, 24 * 90), Keep = Math.Clamp(Keep, 1, 500), MaxAgeDays = Math.Clamp(MaxAgeDays, 0, 3650), MaxMb = Math.Clamp(MaxMb, 0, 1_000_000) };

    public void Save(string root) { var f = FileOf(root); Directory.CreateDirectory(System.IO.Path.GetDirectoryName(f)!); File.WriteAllText(f, JsonSerializer.Serialize(Clamp(), J)); }
}

public sealed record BackupCheck(bool Ok, string Detail);
public sealed record RestoreResult(bool Ok, string Message, int Files = 0, bool SecretsSkipped = false, string SafetyBackup = "");

/// <summary>Respaldos PERSONALES: solo lo irremplazable (configuracion, perfiles, preferencias, credenciales protegidas, bases y registros de Dire Wolf), en un unico ZIP verificable. Nunca ejecutables,
/// instaladores, caches ni temporales. Las bases SQLite se copian con <c>VACUUM INTO</c>, que da una copia consistente aunque la estacion este escribiendo. La restauracion se aplica con la aplicacion
/// cerrada (peticion pendiente que se ejecuta al volver a abrir), tras un respaldo de seguridad, y se deshace si algo falla.</summary>
public static class PersonalBackup
{
    public const int Schema = 1;
    public const string Prefix = "AprsStation-respaldo-";
    public const string Manual = "manual", Automatic = "auto", BeforeVersion = "pre-version", BeforeRestore = "pre-restauracion";
    private static readonly JsonSerializerOptions J = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true };

    public static string DirOf(string root) => Path.Combine(root, "respaldos");
    private static string PendingFile(string root) => Path.Combine(root, "restore-pending.json");
    public static string ResultFile(string root) => Path.Combine(root, "restore-result.json");

    /// <summary>Huella del usuario y equipo: los secretos DPAPI solo sirven donde se cifraron.</summary>
    public static string CurrentIdentity() => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((Environment.UserDomainName + "\\" + Environment.UserName + "@" + Environment.MachineName).ToUpperInvariant()))).Substring(0, 16);

    /// <summary>Archivos que componen un respaldo, con su ruta relativa (separador «/»).</summary>
    public static List<string> Sources(string root)
    {
        var l = new List<string>();
        void Add(string sub, Func<string, bool> take)
        {
            var d = Path.Combine(root, sub); if (!Directory.Exists(d)) return;
            foreach (var f in Directory.EnumerateFiles(d, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
                if (take(Path.GetFileName(f).ToLowerInvariant())) l.Add(Path.GetRelativePath(root, f).Replace('\\', '/'));
        }
        Add("config", n => !n.EndsWith(".tmp"));
        Add("secrets", n => !n.EndsWith(".tmp"));
        // Se excluye porque PskReporterSession mantiene el cerrojo abierto con FileShare.None; el archivo de estado .json sí se respalda.
        Add("data", n => !n.EndsWith(".tmp") && !n.EndsWith("-wal") && !n.EndsWith("-shm") && !n.EndsWith("-journal") && n != "psk-reporter-state.json.lock");
        Add("generated", n => n.EndsWith(".log"));
        l.Sort(StringComparer.Ordinal);
        return l;
    }

    public static PersonalBackupEntry Create(string root, string reason, string version, DateTime? nowUtc = null, string? identity = null)
    {
        var now = nowUtc ?? DateTime.UtcNow; var dir = DirOf(root); Directory.CreateDirectory(dir);
        string stem = Prefix + now.ToLocalTime().ToString("yyyyMMdd-HHmmss"), final = Path.Combine(dir, stem + ".zip");
        for (int i = 2; File.Exists(final); i++) final = Path.Combine(dir, stem + "-" + i + ".zip");
        var part = final + ".part"; var work = Path.Combine(dir, ".trabajo-" + Guid.NewGuid().ToString("N"));
        var sources = Sources(root);
        if (sources.Count == 0) throw new InvalidOperationException("No hay datos que respaldar en " + root);
        try
        {
            Directory.CreateDirectory(work);
            var files = new List<BackupFile>(); var summary = new Dictionary<string, long>();
            using (var zip = ZipFile.Open(part, ZipArchiveMode.Create))
            {
                int k = 0;
                foreach (var rel in sources)
                {
                    var src = Path.Combine(root, rel); string use = src;
                    if (rel.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                    {
                        use = Path.Combine(work, (k++) + ".db");
                        using (var db = SqliteDb.Open(src)) db.Execute("VACUUM INTO ?", use);
                        Count(use, Path.GetFileName(src), summary);
                    }
                    var entry = zip.CreateEntry(rel, CompressionLevel.Fastest);
                    using var sha = SHA256.Create(); long size = 0;
                    using (var s = new FileStream(use, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var o = entry.Open()) { var b = new byte[81920]; int n; while ((n = s.Read(b, 0, b.Length)) > 0) { sha.TransformBlock(b, 0, n, null, 0); o.Write(b, 0, n); size += n; } }
                    sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    files.Add(new BackupFile(rel, size, Convert.ToHexString(sha.Hash!).ToLowerInvariant()));
                }
                summary["perfiles"] = sources.Count(x => x.StartsWith("config/profiles/", StringComparison.Ordinal) && x.EndsWith(".json", StringComparison.Ordinal));
                summary["credenciales"] = sources.Count(x => x.StartsWith("secrets/", StringComparison.Ordinal));
                var m = new BackupManifest(Schema, version, now, reason, identity ?? CurrentIdentity(), files, summary);
                using var w = new StreamWriter(zip.CreateEntry("manifest.json").Open(), new UTF8Encoding(false)); w.Write(JsonSerializer.Serialize(m, J));
            }
            File.Move(part, final);
            return Read(final);
        }
        finally { TryDelete(part); TryDeleteDir(work); }
    }

    private static void Count(string db, string name, Dictionary<string, long> into)
    {
        string[] tables = name.ToLowerInvariant() switch { "station.db" => new[] { "receptions", "messages", "tx_log" }, "guardados.db" => new[] { "saved_tracks", "saved_points" }, "libro.db" => new[] { "qso" }, _ => Array.Empty<string>() };
        if (tables.Length == 0) return;
        using var d = SqliteDb.Open(db, readOnly: true);
        foreach (var t in tables) try { into[t] = d.ScalarLong("SELECT count(*) FROM " + t) ?? 0; } catch (SqliteException) { }
    }

    public static PersonalBackupEntry Read(string zipPath)
    {
        BackupManifest? m = null;
        try
        {
            using var z = ZipFile.OpenRead(zipPath); var e = z.GetEntry("manifest.json");
            if (e != null && e.Length < 20_000_000) { using var r = new StreamReader(e.Open(), Encoding.UTF8); m = JsonSerializer.Deserialize<BackupManifest>(r.ReadToEnd(), J); }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException) { }
        return new PersonalBackupEntry(zipPath, Path.GetFileName(zipPath), new FileInfo(zipPath).Length, m, File.Exists(zipPath + ".protegido"));
    }

    public static List<PersonalBackupEntry> List(string root)
    {
        var dir = DirOf(root); if (!Directory.Exists(dir)) return new();
        return Directory.GetFiles(dir, Prefix + "*.zip").Select(Read).OrderByDescending(x => x.Utc).ToList();
    }

    public static void SetProtected(PersonalBackupEntry e, bool on) { if (on) File.WriteAllText(e.Path + ".protegido", ""); else TryDelete(e.Path + ".protegido"); }

    private static bool SafeRelative(string p) => p.Length > 0 && !Path.IsPathRooted(p) && !p.Contains('\\') && !p.Split('/').Any(x => x is "" or "." or "..") && !p.Contains(':')
        && (p.StartsWith("config/", StringComparison.Ordinal) || p.StartsWith("secrets/", StringComparison.Ordinal) || p.StartsWith("data/", StringComparison.Ordinal) || p.StartsWith("generated/", StringComparison.Ordinal));

    /// <summary>Comprueba cada archivo contra el manifiesto (tamano y SHA-256) y cada base con <c>PRAGMA quick_check</c>.</summary>
    public static BackupCheck Verify(string zipPath)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "aprs-verificar-" + Guid.NewGuid().ToString("N"));
        try { Directory.CreateDirectory(tmp); return Extract(zipPath, tmp, out _); }
        finally { TryDeleteDir(tmp); }
    }

    private static BackupCheck Extract(string zipPath, string into, out BackupManifest? manifest)
    {
        manifest = null;
        try
        {
            var entry = Read(zipPath); var m = entry.Manifest;
            if (m == null || m.Files == null || m.Files.Count == 0) return new(false, "no es un respaldo legible de APRS Station");
            if (m.Schema != Schema) return new(false, "formato de respaldo no admitido por esta versión");
            using var z = ZipFile.OpenRead(zipPath); int dbs = 0;
            foreach (var f in m.Files)
            {
                if (!SafeRelative(f.Path)) return new(false, "ruta no admitida: " + f.Path);
                var e = z.GetEntry(f.Path); if (e == null) return new(false, "falta " + f.Path);
                if (e.Length != f.Size) return new(false, f.Path + ": tamaño distinto");
                var dst = Path.Combine(into, f.Path); Directory.CreateDirectory(Path.GetDirectoryName(dst)!); e.ExtractToFile(dst, true);
                using (var s = File.OpenRead(dst)) if (Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant() != f.Sha256) return new(false, f.Path + ": contenido alterado");
                if (f.Path.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                {
                    using var d = SqliteDb.Open(dst, readOnly: true); var r = d.Query("PRAGMA quick_check");
                    if (r.Count == 0 || (r[0][0] as string) != "ok") return new(false, f.Path + ": la base no supera la comprobación de integridad");
                    dbs++;
                }
            }
            manifest = m;
            return new(true, m.Files.Count + " archivos comprobados, " + dbs + " base(s) íntegra(s)");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or SqliteException) { return new(false, e.Message); }
    }

    /// <summary>null si se puede restaurar; si no, el motivo.</summary>
    public static string? Incompatibility(PersonalBackupEntry e, string appVersion)
    {
        if (e.Manifest == null) return "el archivo no es un respaldo legible";
        if (e.Manifest.Schema != Schema) return "formato de respaldo no admitido por esta versión";
        if (UpdateVersion.IsNewer(e.Manifest.Version, appVersion)) return "el respaldo se creó con una versión posterior (" + e.Manifest.Version + "): actualice antes de restaurarlo";
        return null;
    }

    /// <summary>Copia el respaldo elegido a una ubicacion del usuario y comprueba que la copia sea identica.</summary>
    public static void Export(PersonalBackupEntry e, string destination)
    {
        File.Copy(e.Path, destination, true);
        using var a = File.OpenRead(e.Path); using var b = File.OpenRead(destination);
        if (!SHA256.HashData(a).SequenceEqual(SHA256.HashData(b))) throw new IOException("la copia exportada no coincide con el original");
    }

    public static void Delete(string root, PersonalBackupEntry e)
    {
        if (e.Protected) throw new InvalidOperationException("el respaldo está protegido");
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(e.Path)), Path.GetFullPath(DirOf(root)).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || !e.Name.StartsWith(Prefix, StringComparison.Ordinal)) throw new InvalidOperationException("no es un respaldo de esta estación");
        File.Delete(e.Path);
    }

    /// <summary>Propuesta de la politica. Solo propone respaldos AUTOMATICOS (y los previos a un cambio de version o restauracion), nunca los manuales, los protegidos ni el mas reciente legible.</summary>
    public static List<PersonalBackupEntry> Plan(IReadOnlyList<PersonalBackupEntry> all, PersonalBackupSettings s, DateTime nowUtc)
    {
        var ordered = all.OrderByDescending(x => x.Utc).ToList(); var newest = ordered.FirstOrDefault(x => x.Manifest != null);
        var cand = ordered.Where(x => !x.Protected && x != newest && x.Reason is Automatic or BeforeVersion or BeforeRestore).ToList();
        var remove = new HashSet<PersonalBackupEntry>();
        int kept = newest != null && cand.Count >= 0 && newest.Reason != Manual ? 1 : 0;
        foreach (var e in cand)
        {
            if (kept >= s.Keep || (s.MaxAgeDays > 0 && (nowUtc - e.Utc).TotalDays > s.MaxAgeDays)) remove.Add(e); else kept++;
        }
        if (s.MaxMb > 0)
        {
            long total = ordered.Where(x => x.Reason != Manual && !remove.Contains(x)).Sum(x => x.Bytes);
            foreach (var e in cand.AsEnumerable().Reverse()) { if (total <= s.MaxMb * 1048576L) break; if (remove.Add(e)) total -= e.Bytes; }
        }
        return ordered.Where(remove.Contains).ToList();
    }

    public static int Apply(string root, IEnumerable<PersonalBackupEntry> remove)
    {
        int n = 0; foreach (var e in remove) { try { Delete(root, e); n++; } catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidOperationException) { } }
        return n;
    }

    public static bool Due(string root, PersonalBackupSettings s, DateTime nowUtc)
    {
        if (!s.Auto) return false; var last = List(root).FirstOrDefault(x => x.Manifest != null && x.Reason != BeforeRestore);
        return last == null || (nowUtc - last.Utc).TotalHours >= s.EveryHours;
    }

    // ------------------------------------------------------------------ restauracion
    public static void Schedule(string root, PersonalBackupEntry e) => File.WriteAllText(PendingFile(root), JsonSerializer.Serialize(new { path = e.Path, atUtc = DateTime.UtcNow.ToString("o") }));
    public static bool HasPending(string root) => File.Exists(PendingFile(root));

    /// <summary>Se llama al abrir la aplicacion, antes de abrir ninguna base. La peticion se consume siempre (no hay reintentos en bucle).</summary>
    public static RestoreResult? ApplyPending(string root, string appVersion)
    {
        var f = PendingFile(root); if (!File.Exists(f)) return null;
        RestoreResult r;
        try
        {
            string path; using (var d = JsonDocument.Parse(File.ReadAllText(f))) path = d.RootElement.GetProperty("path").GetString()!;
            File.Delete(f);
            r = Restore(root, path, appVersion);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException) { TryDelete(f); r = new(false, "No se pudo leer la petición de restauración: " + e.Message); }
        try { File.WriteAllText(ResultFile(root), JsonSerializer.Serialize(r, J)); } catch (IOException) { }
        return r;
    }

    public static RestoreResult? TakeResult(string root)
    {
        var f = ResultFile(root); if (!File.Exists(f)) return null;
        try { var r = JsonSerializer.Deserialize<RestoreResult>(File.ReadAllText(f), J); File.Delete(f); return r; }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    /// <summary>Restaura con la aplicacion cerrada. Repone los archivos que contiene el respaldo (lo creado despues se conserva). Los secretos de otro usuario o equipo se omiten.</summary>
    public static RestoreResult Restore(string root, string zipPath, string appVersion, string? identity = null, Action<string>? beforeReplace = null)
    {
        var entry = File.Exists(zipPath) ? Read(zipPath) : null; if (entry == null) return new(false, "No se encuentra el respaldo elegido. No se cambió nada.");
        var why = Incompatibility(entry, appVersion); if (why != null) return new(false, "No se restauró: " + why + ". No se cambió nada.");
        var stage = Path.Combine(root, ".restauracion-" + Guid.NewGuid().ToString("N")); var neu = Path.Combine(stage, "nuevo"); var old = Path.Combine(stage, "anterior");
        bool keepStage = false;
        try
        {
            Directory.CreateDirectory(neu);
            var check = Extract(zipPath, neu, out var m); if (!check.Ok || m == null) return new(false, "No se restauró: " + check.Detail + ". No se cambió nada.");
            var safety = Sources(root).Count > 0 ? Create(root, BeforeRestore, appVersion).Path : "";
            bool skip = !string.Equals(m.Identity, identity ?? CurrentIdentity(), StringComparison.Ordinal);
            var moved = new List<string>(); var added = new List<string>(); int n = 0;
            void SetAside(string rel) { var cur = Path.Combine(root, rel); if (!File.Exists(cur)) return; var to = Path.Combine(old, rel); Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Move(cur, to); moved.Add(rel); }
            try
            {
                foreach (var f in m.Files)
                {
                    if (skip && f.Path.StartsWith("secrets/", StringComparison.Ordinal)) continue;
                    beforeReplace?.Invoke(f.Path);
                    SetAside(f.Path);
                    if (f.Path.EndsWith(".db", StringComparison.OrdinalIgnoreCase)) foreach (var s in new[] { "-wal", "-shm", "-journal" }) SetAside(f.Path + s);
                    var dst = Path.Combine(root, f.Path); Directory.CreateDirectory(Path.GetDirectoryName(dst)!); File.Move(Path.Combine(neu, f.Path), dst); added.Add(f.Path); n++;
                }
            }
            catch (Exception e)
            {
                int failed = 0;
                foreach (var rel in added) { try { File.Delete(Path.Combine(root, rel)); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { failed++; } }
                foreach (var rel in moved) { try { File.Move(Path.Combine(old, rel), Path.Combine(root, rel), true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { failed++; } }
                keepStage = failed > 0;
                return new(false, "La restauración falló (" + e.Message + (failed == 0 ? "). Los datos anteriores se repusieron." : "). Revise " + old + " y use el respaldo de seguridad."), 0, skip, safety);
            }
            return new(true, "Restaurados " + n + " archivos del respaldo del " + m.CreatedUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm") + "." + (skip ? " Las credenciales no se restauraron: pertenecen a otro usuario o equipo de Windows y hay que volver a introducirlas." : ""), n, skip, safety);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException or InvalidOperationException) { return new(false, "No se restauró: " + e.Message + ". No se cambió nada."); }
        finally { if (!keepStage) TryDeleteDir(stage); }
    }

    private static void TryDelete(string p) { try { File.Delete(p); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    private static void TryDeleteDir(string p) { try { if (Directory.Exists(p)) Directory.Delete(p, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
}
