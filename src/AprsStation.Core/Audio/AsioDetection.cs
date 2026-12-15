namespace AprsStation.Core.Audio;

/// <summary>Capacidades de un driver ASIO leidas durante la deteccion (sin crear buffers ni iniciar flujo).</summary>
public sealed record AsioDriverCaps(
    int BufferMin, int BufferMax, int BufferGranularity, int LatencyInSamples, int LatencyOutSamples,
    IReadOnlyList<double> SupportedRates, string InputSampleType, string OutputSampleType);

/// <summary>Canales de un driver ASIO obtenidos con una consulta EXPLICITA (requiere inicializar el driver).
/// Se guarda en el perfil para no volver a inicializar el driver en cada apertura.</summary>
public sealed record AsioChannelDetection(
    string DriverId, int Inputs, int Outputs,
    IReadOnlyList<string> InputNames, IReadOnlyList<string> OutputNames,
    double SampleRate, int BufferSize, DateTime DetectedAtUtc,
    string DriverName = "", AsioDriverCaps? Caps = null);

/// <summary>Contrato de «Detectar canales». Una implementacion real tiene que inicializar el driver ASIO (<c>Init</c>), lo que puede
/// interferir con otro programa que lo este usando (p. ej. un iGate). Por eso nunca se invoca sola: solo desde una accion del usuario
/// con advertencia previa. Debe lanzar <see cref="InvalidOperationException"/> con un mensaje comprensible si el driver esta ocupado,
/// desconectado o no responde.</summary>
public interface IAsioChannelDetector
{
    bool IsAvailable { get; }
    string UnavailableReason { get; }
    AsioChannelDetection Detect(AudioDeviceInfo asioDriver);
}

/// <summary>Detector inerte (valor por defecto del nucleo y de las pruebas): la operacion esta deshabilitada.</summary>
public sealed class DisabledAsioChannelDetector : IAsioChannelDetector
{
    public bool IsAvailable => false;
    public string UnavailableReason =>
        "Deshabilitado: consultar los canales exige inicializar el driver ASIO y esa operacion aun no esta autorizada sobre el hardware de produccion.";
    public AsioChannelDetection Detect(AudioDeviceInfo asioDriver) => throw new InvalidOperationException(UnavailableReason);
}
