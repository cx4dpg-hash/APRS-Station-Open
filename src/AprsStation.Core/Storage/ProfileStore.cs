using AprsStation.Core.Model;
using AprsStation.Core.Validation;

namespace AprsStation.Core.Storage;

public sealed record LoadResult(Profile? Profile, IReadOnlyList<Issue> Issues)
{
    public bool IsUsable => Profile != null && !Issues.Any(i => i.Severity == Severity.Error);
}

public sealed record SaveResult(bool Saved, IReadOnlyList<Issue> Issues);

/// <summary>Carga y guardado de perfiles. No toca hardware, red ni procesos. Un perfil invalido NUNCA sobrescribe uno valido.</summary>
public sealed class ProfileStore
{
    private readonly AppPaths _paths;
    public ProfileStore(AppPaths paths) { _paths = paths; }

    /// <summary>Se dispara tras guardar o modificar un perfil (id del perfil). El anfitrion lo conecta con <c>TxController.NotifyProfileChanged</c>:
    /// cambiar un perfil invalida la autorizacion de TX vigente. Guardar NUNCA habilita TX.</summary>
    public event Action<string>? ProfileSaved;

    public IReadOnlyList<string> ListIds()
    {
        if (!Directory.Exists(_paths.ProfilesDir)) return Array.Empty<string>();
        return Directory.EnumerateFiles(_paths.ProfilesDir, "*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f)).Where(ProfileValidator.IsValidId).OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    public LoadResult Load(string id)
    {
        var path = _paths.ProfilePath(id);
        if (!File.Exists(path)) return new LoadResult(null, new[] { new Issue(Severity.Error, "", "notFound", "El perfil no existe: " + id) });
        string json;
        try { json = File.ReadAllText(path); }
        catch (IOException e) { return new LoadResult(null, new[] { new Issue(Severity.Error, "", "io", "No se pudo leer: " + e.Message) }); }

        var (p, issues) = Read(id, json);
        if (p != null)
        {
            if (p.Id != id) issues.Add(new Issue(Severity.Error, "id", "id", $"El id interno '{p.Id}' no coincide con el nombre del archivo '{id}'."));
            issues.AddRange(ProfileValidator.Validate(p).Issues);
        }
        return new LoadResult(p, issues);
    }

    /// <summary>Valida y, solo si no hay errores, escribe de forma atomica (temporal + reemplazo, con copia .bak del anterior).</summary>
    public SaveResult Save(Profile profile)
    {
        var v = ProfileValidator.Validate(profile);
        if (!v.IsValid) return new SaveResult(false, v.Issues);
        return WriteAtomic(profile, v.Issues);
    }

    /// <summary>Duplica un perfil con otro identificador. La copia se valida y se escribe de forma atomica; no toca el original. Los secretos NO se copian: la copia conserva la MISMA referencia
    /// (<c>aprsIs.secretRef</c>), es decir, comparte el passcode DPAPI del original (cambiarlo en uno lo cambia en ambos).</summary>
    public SaveResult Duplicate(string sourceId, string newId, string? newName = null)
    {
        if (!ProfileValidator.IsValidId(newId)) return Fail("id", "Identificador no valido: minusculas, digitos y guiones (hasta 40).");
        if (File.Exists(_paths.ProfilePath(newId))) return Fail("exists", "Ya existe un perfil con ese identificador.");
        var src = Load(sourceId); if (src.Profile == null) return new SaveResult(false, src.Issues);
        var copy = ProfileSerializer.Deserialize(ProfileSerializer.Serialize(src.Profile)).Profile!;
        copy.Id = newId; copy.Name = string.IsNullOrWhiteSpace(newName) ? (src.Profile.Name + " (copia)").Trim() : newName.Trim();
        return Save(copy);
    }

    /// <summary>Elimina un perfil SIN borrar nada irrecuperable: el archivo se mueve a <c>eliminados\</c> (con fecha) y deja de listarse. Se niega si es el perfil activo del motor. NO toca los
    /// secretos DPAPI (pueden estar compartidos con otros perfiles), ni la carpeta generada, ni la base de datos.</summary>
    public SaveResult Delete(string id, string? activeId = null)
    {
        if (!ProfileValidator.IsValidId(id)) return Fail("id", "Identificador no valido.");
        if (activeId != null && string.Equals(id, activeId, StringComparison.Ordinal)) return Fail("active", "El perfil esta en uso por el motor: detengalo antes de eliminarlo.");
        var path = _paths.ProfilePath(id); if (!File.Exists(path)) return Fail("notFound", "El perfil no existe: " + id);
        try
        {
            var dir = Path.Combine(_paths.ProfilesDir, "eliminados"); Directory.CreateDirectory(dir);
            var dest = Path.Combine(dir, id + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".json"); int n = 1; while (File.Exists(dest)) dest = Path.Combine(dir, id + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + n++ + ".json");
            File.Move(path, dest);                                                          // atomico en el mismo volumen: o esta el perfil o esta en eliminados
            var extra = ProfileCompat.PathFor(_paths, id); if (File.Exists(extra)) File.Move(extra, Path.ChangeExtension(dest, ".digipeater"));
            var psk = ProfileCompat.PskPathFor(_paths, id); if (File.Exists(psk)) File.Move(psk, Path.ChangeExtension(dest, ".psk-reporter"));
            var bak = path + ".bak"; if (File.Exists(bak)) File.Delete(bak);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Fail("io", "No se pudo eliminar: " + e.Message); }
        return new SaveResult(true, Array.Empty<Issue>());
    }

    /// <summary>Lee el texto del archivo y le aplica su complemento (<see cref="ProfileCompat"/>). TODA lectura de un perfil guardado pasa por aqui.</summary>
    private (Profile? Profile, List<Issue> Issues) Read(string id, string json)
    {
        var (p, issues) = ProfileSerializer.Deserialize(json);
        if (p != null) ProfileCompat.Apply(_paths, id, p);
        return (p, issues);
    }

    private static SaveResult Fail(string code, string msg) => new(false, new[] { new Issue(Severity.Error, "", code, msg) });

    /// <summary>INTERRUPTOR DE SEGURIDAD: desactiva TX, digipetidor e IS-&gt;RF del perfil guardado y las balizas por RF, SIN exigir que el resto del
    /// perfil sea valido (solo lo hace mas seguro: un perfil sin TX no queda invalido por ello). Escritura atomica.</summary>
    /// <summary>Activa en el perfil GUARDADO la configuracion de TX (tx.enabled) con la declaracion de licencia del titular. NO habilita la transmision (eso lo decide el controlador) ni enciende balizas, IS→RF ni digipetidor.
    /// Valida el perfil completo antes de escribir; si no es valido no se modifica nada.</summary>
    public SaveResult EnableTx(string id)
    {
        var path = _paths.ProfilePath(id);
        if (!File.Exists(path)) return new SaveResult(false, new[] { new Issue(Severity.Error, "", "notFound", "El perfil no existe: " + id) });
        string json;
        try { json = File.ReadAllText(path); }
        catch (IOException e) { return new SaveResult(false, new[] { new Issue(Severity.Error, "", "io", "No se pudo leer: " + e.Message) }); }
        var (p, issues) = Read(id, json);
        if (p == null || p.Tx == null || p.Station?.Beacons == null) return new SaveResult(false, issues.Append(new Issue(Severity.Error, "", "unreadable", "El perfil no se pudo interpretar; no se modificó.")).ToList());
        p.Tx.Enabled = true; p.Tx.LicenseAcknowledged = true; p.Tx.LicenseAcknowledgedUtc = DateTime.UtcNow;
        return Save(p);
    }

    /// <summary>Carga el perfil guardado, aplica el cambio y lo guarda VALIDADO (si no es valido no se escribe nada). Devuelve el perfil guardado.</summary>
    public (SaveResult Result, Profile? Saved) Update(string id, Action<Profile> change)
    {
        var path = _paths.ProfilePath(id);
        if (!File.Exists(path)) return (new SaveResult(false, new[] { new Issue(Severity.Error, "", "notFound", "El perfil no existe: " + id) }), null);
        string json;
        try { json = File.ReadAllText(path); }
        catch (IOException e) { return (new SaveResult(false, new[] { new Issue(Severity.Error, "", "io", "No se pudo leer: " + e.Message) }), null); }
        var (p, issues) = Read(id, json);
        if (p == null || p.Tx == null || p.Station?.Beacons == null) return (new SaveResult(false, issues.Append(new Issue(Severity.Error, "", "unreadable", "El perfil no se pudo interpretar; no se modificó.")).ToList()), null);
        change(p);
        var r = Save(p);
        return (r, r.Saved ? p : null);
    }

    /// <summary>LLAVE MAESTRA de la transmision en el perfil guardado: solo cambia tx.enabled. Encender exige la declaracion de licencia ya registrada (no la pide de nuevo); apagar conserva la declaracion y las preferencias de baliza/iGate.</summary>
    public (SaveResult Result, Profile? Saved) SetTxEnabled(string id, bool on)
    {
        if (!on) return Update(id, p => p.Tx.Enabled = false);
        Issue? missing = null;
        var res = Update(id, p => { if (!p.Tx.LicenseAcknowledged) { missing = new Issue(Severity.Error, "tx.licenseAcknowledged", "license", "Falta la declaración de licencia del titular."); return; } p.Tx.Enabled = true; });
        if (missing != null) return (new SaveResult(false, new[] { missing }), null);
        return res;
    }

    public SaveResult DisableTx(string id)
    {
        var path = _paths.ProfilePath(id);
        if (!File.Exists(path)) return new SaveResult(false, new[] { new Issue(Severity.Error, "", "notFound", "El perfil no existe: " + id) });
        string json;
        try { json = File.ReadAllText(path); }
        catch (IOException e) { return new SaveResult(false, new[] { new Issue(Severity.Error, "", "io", "No se pudo leer: " + e.Message) }); }
        var (p, issues) = Read(id, json);
        if (p == null || p.Tx == null || p.Station?.Beacons == null) return new SaveResult(false, issues.Append(new Issue(Severity.Error, "", "unreadable", "El perfil no se pudo interpretar; no se modificó.")).ToList());
        p.Tx.Enabled = false; p.Tx.Digipeater.Enabled = false; p.Tx.IgateToRf.Enabled = false;
        foreach (var b in p.Station.Beacons.Where(b => b.SendTo != BeaconDestination.AprsIs)) b.Enabled = false;
        return WriteAtomic(p, issues.Where(i => i.Severity == Severity.Warning).ToList());   // dispara ProfileSaved
    }

    private SaveResult WriteAtomic(Profile profile, List<Issue> baseIssues)
    {
        var v = new { Issues = baseIssues };
        var dest = _paths.ProfilePath(profile.Id);
        Directory.CreateDirectory(_paths.ProfilesDir);
        var tmp = dest + ".tmp-" + Guid.NewGuid().ToString("N");
        var restore = new List<(string Path, byte[]? Before)>();
        try
        {
            var file = ProfileCompat.ForFile(profile);                     // el archivo queda en la forma que admite una version anterior; el resto, en sus complementos
            // primero los complementos (si fallara el perfil se restauran): nunca queda un perfil nuevo con ajustes viejos
            SyncExtra(ProfileCompat.PathFor(_paths, profile.Id), ProfileCompat.ExtraFor(profile, file), restore);
            SyncExtra(ProfileCompat.PskPathFor(_paths, profile.Id), ProfileCompat.PskFor(profile), restore);
            WriteFile(tmp, ProfileSerializer.Serialize(file));
            if (File.Exists(dest)) File.Replace(tmp, dest, dest + ".bak");
            else File.Move(tmp, dest);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
            foreach (var (path, before) in restore)
                try { if (before != null) File.WriteAllBytes(path, before); else File.Delete(path); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            var issues = new List<Issue>(v.Issues) { new Issue(Severity.Error, "", "io", "No se pudo guardar: " + e.Message) };
            return new SaveResult(false, issues);
        }
        ProfileSaved?.Invoke(profile.Id);
        return new SaveResult(true, v.Issues);
    }

    /// <summary>Enciende o apaga el envio a PSK Reporter escribiendo SOLO su complemento: el archivo del perfil (y con el la transmision) no se toca.</summary>
    public SaveResult SetPskReporter(string id, bool on)
    {
        var load = Load(id);
        if (!load.IsUsable) return new SaveResult(false, load.Issues);
        var p = load.Profile!;
        var s = p.PskReporter ?? new PskReporterSettings(); s.Enabled = on; s.Service = on; p.PskReporter = s;
        var v = ProfileValidator.Validate(p);
        var issues = v.Issues.Where(i => i.Path.StartsWith("pskReporter", StringComparison.Ordinal)).ToList();
        if (on && issues.Count > 0) return new SaveResult(false, issues);
        try { SyncExtra(ProfileCompat.PskPathFor(_paths, id), ProfileCompat.PskFor(p), new List<(string Path, byte[]? Before)>()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new SaveResult(false, new[] { new Issue(Severity.Error, "pskReporter", "io", "No se pudo guardar: " + e.Message) }); }
        return new SaveResult(true, issues);
    }

    /// <summary>Escribe o retira un complemento del perfil y anota como deshacerlo.</summary>
    private static void SyncExtra(string path, string? content, List<(string Path, byte[]? Before)> restore)
    {
        byte[]? before = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (content != null) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); WriteFile(path + ".tmp", content); File.Move(path + ".tmp", path, true); restore.Add((path, before)); }
        else if (before != null) { File.Delete(path); restore.Add((path, before)); }
    }

    private static void WriteFile(string path, string text)
    {
        var bytes = new System.Text.UTF8Encoding(false).GetBytes(text);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(bytes, 0, bytes.Length);
        fs.Flush(true);   // a disco antes de reemplazar
    }
}
