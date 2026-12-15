using System.Security.AccessControl;
using System.Security.Principal;
using AprsStation.Core.Validation;

namespace AprsStation.Core.Storage;

public interface ISecretStore
{
    bool Exists(string name);
    string? Get(string name);
    void Set(string name, string value);
    void Delete(string name);
}

/// <summary>Carpeta de secretos: restringida al usuario actual, sin herencia de permisos.</summary>
internal static class SecretDir
{
    internal static void Ensure(string dir)
    {
        var d = new DirectoryInfo(dir);
        if (!d.Exists) d.Create();
        if (!OperatingSystem.IsWindows()) return;
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(true, false);   // sin herencia de permisos del padre
        sec.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        d.SetAccessControl(sec);
    }
}

/// <summary>Almacen de secretos en TEXTO PLANO dentro de AppPaths.SecretsDir (ACL restringida al usuario). Es el formato heredado: para credenciales reales usar
/// <see cref="DpapiSecretStore"/> y migrar con <see cref="DpapiSecretStore.MigrateFrom"/>.</summary>
public sealed class FileSecretStore : ISecretStore
{
    private readonly AppPaths _paths;
    public FileSecretStore(AppPaths paths) { _paths = paths; }
    internal string SecretsDir => _paths.SecretsDir;

    private string PathOf(string name)
    {
        if (!ProfileValidator.SecretRefRx.IsMatch(name ?? "")) throw new ArgumentException("Nombre de secreto invalido.", nameof(name));
        return Path.Combine(_paths.SecretsDir, name + ".secret");
    }

    public bool Exists(string name) => File.Exists(PathOf(name));

    public string? Get(string name) { var p = PathOf(name); return File.Exists(p) ? File.ReadAllText(p).Trim() : null; }

    public void Set(string name, string value)
    {
        var p = PathOf(name);
        if (string.IsNullOrEmpty(value) || value.Any(char.IsControl)) throw new ArgumentException("Valor de secreto invalido.", nameof(value));
        SecretDir.Ensure(_paths.SecretsDir);
        var tmp = p + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, value);
        if (File.Exists(p)) File.Replace(tmp, p, null); else File.Move(tmp, p);
    }

    public void Delete(string name) { var p = PathOf(name); if (File.Exists(p)) File.Delete(p); }

    public IReadOnlyList<string> Names()
    {
        if (!Directory.Exists(_paths.SecretsDir)) return Array.Empty<string>();
        return Directory.GetFiles(_paths.SecretsDir, "*.secret").Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    /// <summary>Sobrescribe con ceros y elimina (mejor esfuerzo: no garantiza borrado fisico en SSD).</summary>
    internal void Shred(string name)
    {
        var p = PathOf(name); if (!File.Exists(p)) return;
        try { File.WriteAllBytes(p, new byte[new FileInfo(p).Length]); } catch (IOException) { }
        File.Delete(p);
    }
}
