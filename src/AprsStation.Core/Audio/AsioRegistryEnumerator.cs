using Microsoft.Win32;
using AprsStation.Core.Model;

namespace AprsStation.Core.Audio;

/// <summary>Drivers ASIO registrados, leidos SOLO del Registro (HKLM\SOFTWARE\ASIO). No se instancia el objeto COM, no se carga la DLL
/// del driver y no se llama a Init: asi no puede interferir con un programa que ya este usando el driver (p. ej. el iGate).
/// Por eso los canales y la frecuencia quedan desconocidos (null) hasta que un paso posterior, explicito, los consulte.</summary>
public sealed class AsioRegistryEnumerator : IAudioDeviceEnumerator
{
    public AudioApi Api => AudioApi.Asio;
    public IReadOnlyList<AudioDeviceInfo> ListInputs() => List();
    public IReadOnlyList<AudioDeviceInfo> ListOutputs() => List();   // un driver ASIO es de entrada y salida

    private static IReadOnlyList<AudioDeviceInfo> List()
    {
        var result = new List<AudioDeviceInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Vista de 64 bits primero (cargable desde este proceso); la de 32 bits solo aporta lo que no este ya en la de 64.
        foreach (var (view, bits) in new[] { (RegistryView.Registry64, 64), (RegistryView.Registry32, 32) })
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var asio = hklm.OpenSubKey(@"SOFTWARE\ASIO");
            if (asio == null) continue;
            foreach (var name in asio.GetSubKeyNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                using var k = asio.OpenSubKey(name);
                var clsid = (k?.GetValue("CLSID") as string)?.Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(clsid)) continue;
                if (!seen.Add(clsid)) continue;
                bool registered;
                using (var ck = hklm.OpenSubKey($@"SOFTWARE\Classes\CLSID\{clsid}\InprocServer32")) registered = ck != null;
                var notes = new List<string> { "Canales y frecuencia sin consultar: requiere inicializar el driver (no se hace en la enumeracion)." };
                if (bits == 32) notes.Add("Solo registrado para 32 bits: no es cargable desde un proceso de 64 bits.");
                if (!registered) notes.Add("El CLSID del driver no esta registrado como COM en el sistema.");
                result.Add(new AudioDeviceInfo
                {
                    Api = AudioApi.Asio,
                    Direction = AudioDirection.Input | AudioDirection.Output,
                    Id = clsid,
                    IdIsStable = true,
                    Name = name,
                    State = registered && bits == 64 ? AudioDeviceState.Active : AudioDeviceState.Unknown,
                    Note = string.Join(" ", notes),
                });
            }
        }
        return result;
    }
}

public static class WindowsAudio
{
    /// <summary>Los tres enumeradores de solo lectura, en orden de interes para el usuario.</summary>
    public static IReadOnlyList<IAudioDeviceEnumerator> CreateEnumerators() =>
        new IAudioDeviceEnumerator[] { new WasapiEnumerator(), new WinMmEnumerator(), new AsioRegistryEnumerator() };

    public static AudioInventory Capture() => AudioInventory.Capture(CreateEnumerators());
}
