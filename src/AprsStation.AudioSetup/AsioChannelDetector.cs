using System.Runtime.InteropServices;
using AprsStation.Core.Audio;
using AprsStation.Core.Model;
using NAudio.Wave.Asio;

namespace AprsStation.AudioSetup;

/// <summary>Detector REAL de canales ASIO. Reutiliza el acceso validado en el piloto P1 (<c>AsioDriver</c> directo, hilo STA).
/// Solo hace: instanciar el driver, <c>Init</c>, leer canales, nombres, frecuencia, búfer y latencias, consultar frecuencias soportadas
/// (<c>CanSampleRate</c>, que no cambia nada) y liberar. NO crea buffers, NO inicia flujo, NO cambia frecuencia ni ajustes del driver.
/// Solo debe invocarse desde una accion explicita del usuario tras la advertencia (ver AudioSetupModel.DetectChannels).</summary>
public sealed class AsioChannelDetector : IAsioChannelDetector
{
    private static readonly double[] CandidateRates = { 44100, 48000, 88200, 96000 };
    private readonly int _timeoutMs;

    public AsioChannelDetector(int timeoutMs = 15000) { _timeoutMs = timeoutMs; }
    public bool IsAvailable => true;
    public string UnavailableReason => "";

    public AsioChannelDetection Detect(AudioDeviceInfo asioDriver)
    {
        if (asioDriver.Api != AudioApi.Asio) throw new ArgumentException("No es un driver ASIO.", nameof(asioDriver));
        AsioChannelDetection? result = null; Exception? error = null;
        // COM de ASIO exige STA; en un hilo aparte con tiempo limite para no congelar la interfaz si el driver no responde.
        var t = new Thread(() => { try { result = Query(asioDriver); } catch (Exception e) { error = e; } }) { IsBackground = true, Name = "asio-detect" };
        t.SetApartmentState(ApartmentState.STA); t.Start();
        if (!t.Join(_timeoutMs)) throw new InvalidOperationException($"El driver ASIO no respondió en {_timeoutMs / 1000} s (¿está ocupado por otro programa?). No se reintentó.");
        if (error != null) throw Friendly(error, asioDriver.Name);
        return result!;
    }

    private static Exception Friendly(Exception e, string name) => e switch
    {
        InvalidOperationException => e,
        COMException or ArgumentException or InvalidCastException or NullReferenceException =>
            new InvalidOperationException($"No se pudo cargar el driver ASIO '{name}': ¿dispositivo desconectado o driver no instalado? ({e.Message})"),
        _ => new InvalidOperationException($"Error al consultar el driver ASIO '{name}': {e.GetType().Name}: {e.Message}"),
    };

    private static AsioChannelDetection Query(AudioDeviceInfo d)
    {
        AsioDriver? drv = null;
        try
        {
            drv = AsioDriver.GetAsioDriverByName(d.Name);
            if (!drv.Init(IntPtr.Zero))
                throw new InvalidOperationException($"El driver rechazó la inicialización ({drv.GetErrorMessage()}). Puede estar ocupado por otro programa o el dispositivo estar desconectado.");

            drv.GetChannels(out int ins, out int outs);
            double rate = drv.GetSampleRate();
            drv.GetBufferSize(out int mn, out int mx, out int pref, out int gran);
            drv.GetLatencies(out int li, out int lo);
            var inNames = new List<string>(); var outNames = new List<string>(); var inTypes = new SortedSet<string>(); var outTypes = new SortedSet<string>();
            for (int i = 0; i < ins; i++) { var ci = drv.GetChannelInfo(i, true); inNames.Add(Clean(ci.name, $"In {i + 1}")); inTypes.Add(ci.type.ToString()); }
            for (int i = 0; i < outs; i++) { var ci = drv.GetChannelInfo(i, false); outNames.Add(Clean(ci.name, $"Out {i + 1}")); outTypes.Add(ci.type.ToString()); }
            var rates = CandidateRates.Where(r => { try { return drv.CanSampleRate(r); } catch (Exception) { return false; } }).ToList();
            var caps = new AsioDriverCaps(mn, mx, gran, li, lo, rates, string.Join("/", inTypes), string.Join("/", outTypes));
            return new AsioChannelDetection(d.Id, ins, outs, inNames, outNames, rate, pref, DateTime.UtcNow, d.Name, caps);
        }
        finally { try { drv?.ReleaseComAsioDriver(); } catch (Exception) { } }
    }

    private static string Clean(string? n, string fallback)
    {
        n = new string((n ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return n.Length == 0 ? fallback : n.Length > 64 ? n.Substring(0, 64) : n;
    }
}
