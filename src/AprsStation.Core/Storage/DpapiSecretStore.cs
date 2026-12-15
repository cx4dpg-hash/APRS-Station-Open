using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AprsStation.Core.AprsIs;
using AprsStation.Core.Validation;

namespace AprsStation.Core.Storage;

public enum SecretStatus { Ok, Missing, Corrupt, Inaccessible, UnsupportedVersion, InvalidName }

/// <summary>Fallo al leer o escribir un secreto. Lleva solo el NOMBRE y el estado: nunca el valor, ni parte del contenido del archivo.</summary>
public sealed class SecretException : Exception
{
    public string SecretName { get; }
    public SecretStatus Status { get; }
    public SecretException(string name, SecretStatus status) : base($"secreto «{name}»: {Describe(status)}") { SecretName = name; Status = status; }
    internal static string Describe(SecretStatus s) => s switch
    {
        SecretStatus.Missing => "no existe",
        SecretStatus.Corrupt => "corrupto o alterado; se rechaza (volver a guardarlo)",
        SecretStatus.Inaccessible => "no se puede descifrar con este usuario o equipo (volver a guardarlo)",
        SecretStatus.UnsupportedVersion => "formato de una version mas nueva; actualizar la aplicacion",
        SecretStatus.InvalidName => "nombre invalido",
        _ => "ok",
    };
}

/// <summary>Resultado de leer un secreto. Su <c>ToString</c> nunca muestra el valor.</summary>
public sealed class SecretResult
{
    private readonly string? _value;
    public SecretStatus Status { get; }
    internal SecretResult(SecretStatus status, string? value = null) { Status = status; _value = value; }
    public bool Ok => Status == SecretStatus.Ok;
    public string? Value => _value;
    public override string ToString() => "SecretResult(" + Status + ")";
}

/// <summary>Cifrado de datos ligado al usuario. Existe para poder simular un equipo/usuario distinto en las pruebas.</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plain, byte[] entropy);
    /// <summary>Lanza <see cref="CryptographicException"/> si el bloque esta alterado o no pertenece a este usuario.</summary>
    byte[] Unprotect(byte[] blob, byte[] entropy);
}

/// <summary>DPAPI de Windows (crypt32: CryptProtectData/CryptUnprotectData) en ambito de USUARIO ACTUAL, sin interfaz (UI_FORBIDDEN). No hay criptografia propia: cifrado, clave y verificacion de integridad son del sistema operativo.
/// Se llama directamente a la API del sistema para no agregar el paquete System.Security.Cryptography.ProtectedData.</summary>
public sealed class DpapiProtector : ISecretProtector
{
    private const int UiForbidden = 0x1;
    [StructLayout(LayoutKind.Sequential)] private struct DataBlob { public int cbData; public IntPtr pbData; }
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool CryptProtectData(ref DataBlob pIn, string? desc, ref DataBlob entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob pOut);
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool CryptUnprotectData(ref DataBlob pIn, IntPtr desc, ref DataBlob entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob pOut);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr h);

    public static bool IsAvailable => OperatingSystem.IsWindows();

    public byte[] Protect(byte[] plain, byte[] entropy) => Call(plain, entropy, true);
    public byte[] Unprotect(byte[] blob, byte[] entropy) => Call(blob, entropy, false);

    private static byte[] Call(byte[] input, byte[] entropy, bool protect)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("DPAPI solo existe en Windows.");
        IntPtr pi = IntPtr.Zero, pe = IntPtr.Zero; var outBlob = new DataBlob();
        try
        {
            pi = Marshal.AllocHGlobal(Math.Max(1, input.Length)); Marshal.Copy(input, 0, pi, input.Length);
            pe = Marshal.AllocHGlobal(Math.Max(1, entropy.Length)); Marshal.Copy(entropy, 0, pe, entropy.Length);
            var bi = new DataBlob { cbData = input.Length, pbData = pi }; var be = new DataBlob { cbData = entropy.Length, pbData = pe };
            bool ok = protect ? CryptProtectData(ref bi, null, ref be, IntPtr.Zero, IntPtr.Zero, UiForbidden, out outBlob)
                              : CryptUnprotectData(ref bi, IntPtr.Zero, ref be, IntPtr.Zero, IntPtr.Zero, UiForbidden, out outBlob);
            if (!ok) throw new CryptographicException(Marshal.GetLastWin32Error());           // solo el codigo del sistema, nunca datos
            var res = new byte[outBlob.cbData]; Marshal.Copy(outBlob.pbData, res, 0, res.Length);
            return res;
        }
        finally
        {
            if (pi != IntPtr.Zero) { Marshal.Copy(new byte[input.Length], 0, pi, input.Length); Marshal.FreeHGlobal(pi); }   // el texto claro no queda en memoria no administrada
            if (pe != IntPtr.Zero) Marshal.FreeHGlobal(pe);
            if (outBlob.pbData != IntPtr.Zero) { if (!protect && outBlob.cbData > 0) Marshal.Copy(new byte[outBlob.cbData], 0, outBlob.pbData, outBlob.cbData); LocalFree(outBlob.pbData); }
        }
    }
}

/// <summary>Almacen de secretos CIFRADOS con DPAPI (usuario de Windows) en <c>&lt;secrets&gt;\NOMBRE.dpapi</c>. Es a la vez <see cref="ISecretStore"/> (guardar, recuperar, reemplazar, eliminar) y <see cref="ISecretProvider"/> (lo que usa el cliente APRS-IS).
/// <list type="bullet">
/// <item>El perfil solo guarda el NOMBRE (<c>SecretRef</c>). El archivo es: «APSEC» + version + bloque DPAPI; el nombre del secreto va como entropia adicional, de modo que un archivo copiado/renombrado a otro nombre se rechaza.</item>
/// <item>Alterado, truncado, de otro usuario/equipo o de una version desconocida: se rechaza con un estado (<see cref="SecretStatus"/>) sin revelar contenido. Como <see cref="ISecretProvider"/> devuelve <c>null</c> (el cliente APRS-IS no se conecta).</item>
/// <item>No acepta nombres de autorizaciones de TX: la autorizacion de transmision nunca se persiste como secreto.</item>
/// <item>Los bytes en claro se borran tras usarse; las cadenas de .NET no pueden borrarse, por eso el valor solo viaja a quien lo pide.</item>
/// </list></summary>
public sealed class DpapiSecretStore : ISecretStore, ISecretProvider
{
    internal static readonly byte[] Magic = Encoding.ASCII.GetBytes("APSEC");
    internal const byte Version = 1;
    internal const string Extension = ".dpapi";
    /// <summary>Tope de cordura (4096) para JWT y claves de API: los tokens de Cesium Ion superan los 256 caracteres. No admite vacios ni caracteres de control; el tope sigue acotando el archivo y la memoria.</summary>
    private const int MaxLen = 4096;
    // nombres de autorizaciones de TX: jamas como secreto persistente
    private static readonly Regex TxAuthRx = new(@"(^|[._-])(tx|auth|authorization|authorisation|autorizacion|lease|arm|armed|enable-tx)($|[._-])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly AppPaths _paths; private readonly ISecretProtector _p; private readonly object _lk = new();
    private string? _lastProblem;

    public DpapiSecretStore(AppPaths paths, ISecretProtector? protector = null)
    {
        _paths = paths; _p = protector ?? (DpapiProtector.IsAvailable ? new DpapiProtector() : throw new PlatformNotSupportedException("DPAPI solo existe en Windows."));
    }

    /// <summary>Ultimo problema al servir un secreto como proveedor («nombre: estado»), sin valores.</summary>
    public string? LastProblem { get { lock (_lk) return _lastProblem; } }

    public static bool NameAllowed(string? name) => ProfileValidator.SecretRefRx.IsMatch(name ?? "") && !TxAuthRx.IsMatch(name!);

    private string PathOf(string name)
    {
        if (!NameAllowed(name)) throw new SecretException(name ?? "", SecretStatus.InvalidName);
        return Path.Combine(_paths.SecretsDir, name + Extension);
    }

    private static byte[] Entropy(string name) => Encoding.UTF8.GetBytes("APRSStation1.0|secret|v1|" + name);

    public bool Exists(string name) => NameAllowed(name) && File.Exists(PathOf(name));

    /// <summary>Estado de un secreto sin devolver su valor (para diagnostico y copias de seguridad).</summary>
    public SecretStatus Verify(string name) { var r = Read(name); return r.Status; }

    /// <summary>null si no existe; lanza <see cref="SecretException"/> si esta corrupto o es inaccesible.</summary>
    public string? Get(string name)
    {
        var r = Read(name);
        if (r.Status == SecretStatus.Missing) return null;
        if (!r.Ok) throw new SecretException(name, r.Status);
        return r.Value;
    }

    string? ISecretProvider.Get(string name)
    {
        var r = Read(name);
        if (r.Ok) return r.Value;
        if (r.Status != SecretStatus.Missing) lock (_lk) _lastProblem = $"{name}: {r.Status}";
        return null;                                                                          // el cliente APRS-IS no se conecta sin passcode
    }

    public SecretResult Read(string name)
    {
        string path;
        try { path = PathOf(name); } catch (SecretException) { return new SecretResult(SecretStatus.InvalidName); }
        byte[] file;
        try { if (!File.Exists(path)) return new SecretResult(SecretStatus.Missing); file = File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new SecretResult(SecretStatus.Inaccessible); }
        if (file.Length <= Magic.Length + 1 || !file.AsSpan(0, Magic.Length).SequenceEqual(Magic)) return new SecretResult(SecretStatus.Corrupt);
        if (file[Magic.Length] != Version) return new SecretResult(file[Magic.Length] > Version ? SecretStatus.UnsupportedVersion : SecretStatus.Corrupt);
        byte[]? plain = null;
        try
        {
            plain = _p.Unprotect(file.AsSpan(Magic.Length + 1).ToArray(), Entropy(name));
            if (plain.Length == 0 || plain.Length > MaxLen) return new SecretResult(SecretStatus.Corrupt);
            var s = Encoding.UTF8.GetString(plain);
            return s.Any(char.IsControl) ? new SecretResult(SecretStatus.Corrupt) : new SecretResult(SecretStatus.Ok, s);
        }
        catch (CryptographicException) { return new SecretResult(SecretStatus.Inaccessible); }      // alterado, de otro usuario/equipo o clave perdida: no se distingue ni se detalla
        catch (Exception e) when (e is ArgumentException or PlatformNotSupportedException) { return new SecretResult(SecretStatus.Inaccessible); }
        finally { if (plain != null) Array.Clear(plain); }
    }

    /// <summary>Guarda o REEMPLAZA el secreto (escritura atomica). Rechaza valores vacios, con control o demasiado largos y nombres de autorizaciones de TX.</summary>
    public void Set(string name, string value)
    {
        var path = PathOf(name);
        if (string.IsNullOrEmpty(value) || value.Length > MaxLen || value.Any(char.IsControl)) throw new ArgumentException("Valor de secreto invalido.", nameof(value));
        var plain = Encoding.UTF8.GetBytes(value); byte[] blob;
        try { blob = _p.Protect(plain, Entropy(name)); }
        catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException) { throw new SecretException(name, SecretStatus.Inaccessible); }
        finally { Array.Clear(plain); }
        var data = new byte[Magic.Length + 1 + blob.Length]; Magic.CopyTo(data, 0); data[Magic.Length] = Version; blob.CopyTo(data, Magic.Length + 1);
        SecretDir.Ensure(_paths.SecretsDir);
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try { File.WriteAllBytes(tmp, data); if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path); }
        catch { try { File.Delete(tmp); } catch (IOException) { } throw; }
    }

    public void Delete(string name) { var p = PathOf(name); if (File.Exists(p)) File.Delete(p); }

    /// <summary>Nombres guardados (sin valores).</summary>
    public IReadOnlyList<string> Names()
    {
        if (!Directory.Exists(_paths.SecretsDir)) return Array.Empty<string>();
        return Directory.GetFiles(_paths.SecretsDir, "*" + Extension).Select(f => Path.GetFileNameWithoutExtension(f)).Where(NameAllowed).OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    /// <summary>Copia de seguridad / diagnostico: nombre y estado de cada secreto, SIN valores. Los archivos .dpapi son utiles solo para el mismo usuario de Windows en el mismo equipo (o perfil de usuario con las mismas claves): copiarlos a otro equipo no sirve y no se intenta.</summary>
    public IReadOnlyList<(string Name, SecretStatus Status)> Manifest() => Names().Select(n => (n, Verify(n))).ToList();

    /// <summary>Migra secretos en texto plano (<see cref="FileSecretStore"/>) a DPAPI. Cada uno se verifica releyendolo antes de tocar el original; con <paramref name="removePlain"/> el original se sobrescribe con ceros y se elimina (en SSD o con copias de sombra no hay garantia de borrado fisico). Devuelve el estado por nombre.</summary>
    public IReadOnlyList<(string Name, SecretStatus Status)> MigrateFrom(FileSecretStore legacy, bool removePlain)
    {
        if (!string.Equals(Path.GetFullPath(legacy.SecretsDir), Path.GetFullPath(_paths.SecretsDir), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Solo se migra el formato heredado de la MISMA carpeta de datos de este almacen; nunca los secretos de otra instalacion.");
        var res = new List<(string, SecretStatus)>();
        foreach (var n in legacy.Names())
        {
            if (!NameAllowed(n)) { res.Add((n, SecretStatus.InvalidName)); continue; }       // incluye nombres de autorizacion de TX: no se migran
            string? v; try { v = legacy.Get(n); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { res.Add((n, SecretStatus.Inaccessible)); continue; }
            if (v == null) { res.Add((n, SecretStatus.Missing)); continue; }
            try { Set(n, v); } catch (ArgumentException) { res.Add((n, SecretStatus.Corrupt)); continue; } catch (SecretException e) { res.Add((n, e.Status)); continue; }
            var back = Read(n);
            if (!back.Ok || back.Value != v) { res.Add((n, back.Ok ? SecretStatus.Corrupt : back.Status)); continue; }
            if (removePlain) legacy.Shred(n);
            res.Add((n, SecretStatus.Ok));
        }
        return res;
    }

    public override string ToString() => "DpapiSecretStore(" + Names().Count + " secretos)";
}
