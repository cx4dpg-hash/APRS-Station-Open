using AprsStation.Core.Model;

namespace AprsStation.Core.Audio;

public enum SupportLevel { Supported, Planned, Unsupported }

/// <summary>Que puede hacer cada API de audio con el motor actual (Dire Wolf 1.8.1). Fuente unica para validacion y UI.</summary>
public sealed record AudioApiInfo(AudioApi Api, SupportLevel Rx, SupportLevel Tx, string Note);

public static class AudioCapabilities
{
    private static readonly AudioApiInfo[] Table =
    {
        new(AudioApi.None,   SupportLevel.Unsupported, SupportLevel.Unsupported, "Sin dispositivo."),
        new(AudioApi.WinMM,  SupportLevel.Supported,   SupportLevel.Supported,
            "Dire Wolf lo usa directamente. Es la primera via de TX (la unica de salida de audio que tiene Dire Wolf 1.8.1 en Windows)."),
        new(AudioApi.Wasapi, SupportLevel.Supported,   SupportLevel.Unsupported,
            "RX: Dire Wolf no tiene WASAPI; al iniciar el motor se traduce al dispositivo WinMM equivalente (mismo id) y Dire Wolf lo captura. TX: no soportado."),
        new(AudioApi.Asio,   SupportLevel.Supported,   SupportLevel.Unsupported,
            "RX mediante el puente asio8-bridge -> UDP. TX por ASIO: requisito sin resolver (Dire Wolf no emite por ASIO; ver plan, 8.3)."),
        new(AudioApi.Udp,    SupportLevel.Supported,   SupportLevel.Unsupported, "Entrada de audio por UDP loopback (la alimenta el puente)."),
        new(AudioApi.Stdin,  SupportLevel.Supported,   SupportLevel.Unsupported, "Entrada por stdin (diagnostico y regresion)."),
    };

    public static IReadOnlyList<AudioApiInfo> All => Table;

    public static AudioApiInfo Get(AudioApi api) => Table.First(t => t.Api == api);
}

/// <summary>Contrato de enumeracion de dispositivos. Una implementacion NO abre dispositivos ni inicializa drivers:
/// solo consulta metadatos. Los drivers ASIO se leen del Registro (aparecen en ambas listas, porque un driver ASIO es de E/S).</summary>
public interface IAudioDeviceEnumerator
{
    AudioApi Api { get; }
    IReadOnlyList<AudioDeviceInfo> ListInputs();
    IReadOnlyList<AudioDeviceInfo> ListOutputs();
}
