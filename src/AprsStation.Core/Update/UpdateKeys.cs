namespace AprsStation.Core.Update;

/// <summary>Claves PUBLICAS (SPKI DER, base64) con las que la aplicacion acepta manifiestos del canal de actualizaciones. La clave privada de cada una NO esta en el repositorio ni en Firebase: vive cifrada con DPAPI
/// en el equipo de publicacion (herramienta <c>AprsStation.UpdateTool</c>). Para rotar la clave se agrega un identificador nuevo y se publica una version firmada con la clave vigente que lo incorpore.</summary>
public static class UpdateKeys
{
    public const string K1 = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEB8ebIvBSsdZfBAm48Sx8EdjRwIhhHhI6VJmV36agq9qJnNdCCB8jyf1Jjd0Xe2WFrA7WbnHpPNpeWjDci5eARg==";

    public static IReadOnlyDictionary<string, byte[]> All { get; } = new Dictionary<string, byte[]> { ["k1"] = K1.Length > 0 ? Convert.FromBase64String(K1) : Array.Empty<byte>() };
}
