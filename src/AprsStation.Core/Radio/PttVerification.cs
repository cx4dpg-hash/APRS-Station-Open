using System.Text.Json;
using AprsStation.Core.Model;
using AprsStation.Core.Storage;
using AprsStation.Core.Validation;

namespace AprsStation.Core.Radio;

/// <summary>Estado de la verificacion del PTT para la combinacion configurada (metodo + puerto + polaridad).
/// <see cref="SerialOk"/> = la operacion serie termino bien (RTS/DTR activado y liberado segun el controlador de Windows). <see cref="UserConfirmed"/> = ademas, el USUARIO confirmo que el equipo
/// entro en TX y volvio a RX. El programa NO mide la transmision: esa confirmacion es solo del usuario.</summary>
public enum PttCheckKind { Unverified, Testing, SerialOk, UserConfirmed, Warning, Error }

public sealed record PttCheck(PttCheckKind Kind, string Title, string Detail, bool CanConfirm, bool UserConfirmed);

/// <summary>Registro persistente de la ultima prueba de PTT de un perfil y de la confirmacion fisica del usuario. Vale SOLO para la combinacion con la que se hizo: si cambia el metodo (RTS/DTR),
/// el puerto COM o la polaridad, deja de aplicarse y se borra al guardar el perfil. Vive en <c>config\ptt-check\&lt;perfil&gt;.json</c>, APARTE del perfil (no lo modifica).</summary>
public sealed class PttVerificationRecord
{
    public string Method { get; set; } = "";
    public string Port { get; set; } = "";
    public bool Invert { get; set; }
    /// <summary>ok | not-activated | interrupted | release-unconfirmed (las pruebas canceladas no se guardan).</summary>
    public string Result { get; set; } = "";
    public DateTime AtUtc { get; set; }
    public string Detail { get; set; } = "";
    /// <summary>Cuando el usuario declaro haber comprobado fisicamente TX y vuelta a RX. null = sin confirmar.</summary>
    public DateTime? UserConfirmedUtc { get; set; }

    public bool Matches(PttMethod method, string? port, bool invert) =>
        string.Equals(Method, method.ToString(), StringComparison.Ordinal) && string.Equals((Port ?? "").Trim(), (port ?? "").Trim(), StringComparison.OrdinalIgnoreCase) && Invert == invert;
}

public sealed class PttVerificationStore
{
    private static readonly JsonSerializerOptions J = new() { WriteIndented = true };
    private readonly string _dir;
    public PttVerificationStore(AppPaths paths) { _dir = Path.Combine(paths.Root, "config", "ptt-check"); }

    public string FileFor(string profileId)
    {
        if (!ProfileValidator.IsValidId(profileId)) throw new ArgumentException("Id de perfil invalido.", nameof(profileId));
        return Path.Combine(_dir, profileId + ".json");
    }

    /// <summary>null si no hay registro o esta danado (un registro ilegible equivale a «sin verificar»).</summary>
    public PttVerificationRecord? Load(string profileId)
    {
        try { var f = FileFor(profileId); return File.Exists(f) ? JsonSerializer.Deserialize<PttVerificationRecord>(File.ReadAllText(f), J) : null; }
        catch (Exception) { return null; }
    }

    public bool Save(string profileId, PttVerificationRecord rec)
    {
        try { var f = FileFor(profileId); Directory.CreateDirectory(_dir); var tmp = f + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(rec, J)); File.Move(tmp, f, true); return true; }
        catch (Exception) { return false; }
    }

    public void Clear(string profileId) { try { var f = FileFor(profileId); if (File.Exists(f)) File.Delete(f); } catch (Exception) { } }
}
