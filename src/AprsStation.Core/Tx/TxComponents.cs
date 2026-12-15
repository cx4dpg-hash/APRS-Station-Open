using AprsStation.Core.Audio;
using AprsStation.Core.Model;

namespace AprsStation.Core.Tx;

/// <summary>Cuantas veces se abrio algo fisico. Con TX deshabilitado TODOS deben ser 0.</summary>
public sealed class TxOpenCounters
{
    private int _audio, _serial, _inventory;
    public int AudioOutputOpens => Volatile.Read(ref _audio);
    public int SerialPortOpens => Volatile.Read(ref _serial);
    public int InventoryCaptures => Volatile.Read(ref _inventory);
    internal void Audio() => Interlocked.Increment(ref _audio);
    internal void Serial() => Interlocked.Increment(ref _serial);
    internal void Inventory() => Interlocked.Increment(ref _inventory);
}

/// <summary>Piezas externas del transporte de TX. Todo es opcional: sin valor se usan las reales, que son PEREZOSAS (no abren nada al construirse).</summary>
public sealed record TxComponentOptions
{
    public IWaveOutFactory? WaveOut { get; init; }
    public ISerialControlPortFactory? Serial { get; init; }
    public Func<AudioInventory>? Inventory { get; init; }
    /// <summary>Ruta de gen_packets.exe. null o inexistente = modulador no disponible (rechaza toda modulacion).</summary>
    public string? GenPacketsExe { get; init; }
    public string GenPacketsSha256 { get; init; } = GenPacketsModulator.DireWolf181Sha256;
    /// <summary>Fuente de actividad AFSK del monitor de canal. null = detector sin audio (siempre Desconocido).</summary>
    public IAfskActivitySource? Activity { get; init; }
    public IClock? Clock { get; init; }
    /// <summary>Fuente comun del nivel de audio TX (vumetros): la escribe el sumidero WinMM durante la transmision real. null = sin vumetro.</summary>
    public TxLevelMonitor? LevelMonitor { get; init; }
    /// <summary>Monitor de actividad propio del motor (politica de silencio APRS). null = el CSMA historico.</summary>
    public IChannelMonitor? Monitor { get; init; }
}

/// <summary>Las cuatro piezas que <see cref="Engine.EngineParts"/> necesita para TX, mas el detalle de lo elegido y los contadores de aperturas.</summary>
public sealed record TxAssembly(IAfskModulator Modulator, IAudioSink Audio, IPttLine Ptt, IChannelMonitor Monitor, IReadOnlyList<string> Choices, TxOpenCounters Opens);

/// <summary>Elige los componentes de TX segun el perfil (salida de audio, metodo de PTT), reutilizando las implementaciones existentes: <see cref="GenPacketsModulator"/>, <see cref="WinMmAudioSink"/>,
/// <see cref="SerialPttLine"/> y <see cref="CsmaChannelMonitor"/>. Construir NO abre ningun dispositivo ni puerto (el audio se abre en <c>Begin</c>, el puerto en <c>Arm</c>, ambos solo con TX
/// preparado y autorizado), y el monitor real nunca esta validado con RF en vivo, de modo que el controlador rechaza preparar TX real. Lo que el perfil no permite se sustituye por piezas que rechazan.</summary>
public static class TxComponents
{
    public static TxAssembly ForProfile(Profile p, TxComponentOptions? options = null)
    {
        var o = options ?? new TxComponentOptions(); var c = new TxOpenCounters(); var notes = new List<string>();

        IAfskModulator mod;
        if (!string.IsNullOrEmpty(o.GenPacketsExe) && File.Exists(o.GenPacketsExe)) { mod = new GenPacketsModulator(o.GenPacketsExe, o.GenPacketsSha256); notes.Add("modulador: gen_packets (SHA-256 fijado, verificado al modular)"); }
        else { mod = new UnavailableModulator("no se encuentra gen_packets.exe"); notes.Add("modulador: no disponible (sin gen_packets.exe)"); }

        IAudioSink audio;
        if (p.Audio.Output.Api == AudioApi.WinMM)
        {
            audio = new WinMmAudioSink(new CountingWaveFactory(o.WaveOut ?? new WinMmWaveOutFactory(), c), () => { c.Inventory(); return (o.Inventory ?? WindowsAudio.Capture)(); }, o.LevelMonitor);
            notes.Add("audio TX: WinMM (se abre solo al transmitir)");
        }
        else { audio = new UnavailableAudioSink($"la salida de audio del perfil es {p.Audio.Output.Api}: TX solo admite WinMM"); notes.Add($"audio TX: no disponible ({p.Audio.Output.Api})"); }

        IPttLine ptt;
        if (p.Ptt.Method is PttMethod.SerialRts or PttMethod.SerialDtr)
        {
            ptt = new SerialPttLine(new CountingSerialFactory(o.Serial ?? new Win32SerialPortFactory(), c));
            notes.Add($"PTT: {p.Ptt.Method} (el puerto se abre solo al preparar TX)");
        }
        else { ptt = new UnavailablePttLine($"el metodo de PTT del perfil es {p.Ptt.Method}: TX solo admite RTS/DTR serie"); notes.Add($"PTT: no disponible ({p.Ptt.Method})"); }

        IChannelMonitor mon;
        if (o.Monitor != null) { mon = o.Monitor; notes.Add("monitor de canal: politica de silencio APRS (DCD de Dire Wolf + espera; decision del operador: la ocupacion del canal no es requisito)"); }
        else { mon = new CsmaChannelMonitor(o.Activity ?? new ChannelActivityDetector(o.Clock), new NoFreeChannelConfirmation()); notes.Add("monitor de canal: CSMA (detector AFSK sin confirmacion de canal libre; ValidatedForLiveRf = false)"); }
        return new TxAssembly(mod, audio, ptt, mon, notes, c);
    }

    private sealed class CountingWaveFactory : IWaveOutFactory
    {
        private readonly IWaveOutFactory _i; private readonly TxOpenCounters _c;
        public CountingWaveFactory(IWaveOutFactory i, TxOpenCounters c) { _i = i; _c = c; }
        public bool IsSimulated => _i.IsSimulated;
        public IWaveOut Open(int deviceIndex, int sampleRate, int channels) { _c.Audio(); return _i.Open(deviceIndex, sampleRate, channels); }
    }

    private sealed class CountingSerialFactory : ISerialControlPortFactory
    {
        private readonly ISerialControlPortFactory _i; private readonly TxOpenCounters _c;
        public CountingSerialFactory(ISerialControlPortFactory i, TxOpenCounters c) { _i = i; _c = c; }
        public bool IsSimulated => _i.IsSimulated;
        public ISerialControlPort OpenExclusive(string portName) { _c.Serial(); return _i.OpenExclusive(portName); }
    }
}

/// <summary>Sustitutos que RECHAZAN: se usan cuando el perfil no describe una salida/PTT/modulador utilizable. Nunca simulan exito.</summary>
public sealed class UnavailableModulator : IAfskModulator
{
    private readonly string _why; public UnavailableModulator(string why) { _why = why; }
    public AfskAudio Modulate(ValidatedFrame frame, int amplitudePercent) => throw new ModulationException("Modulador no disponible: " + _why + ".");
}

public sealed class UnavailableAudioSink : IAudioSink
{
    private readonly string _why; public UnavailableAudioSink(string why) { _why = why; }
    public bool IsSimulated => false;
    public void Begin(AfskAudio audio, AudioEndpoint output, DateTimeOffset now) => throw new InvalidOperationException("Salida de audio no disponible: " + _why + ".");
    public bool IsFinished(DateTimeOffset now) => true;
    public void Abort() { }
}

public sealed class UnavailablePttLine : IPttLine, IPttArmable
{
    private readonly string _why; public UnavailablePttLine(string why) { _why = why; }
    public bool IsSimulated => false;
    public PttConfirmation Confirmation => PttConfirmation.DriverReported;
    public void Assert() => throw new InvalidOperationException("PTT no disponible: " + _why + ".");
    public void Release() { }
    public PttReadback ReadBack() => PttReadback.Unsupported;
    bool IPttArmable.IsArmed => false;
    void IPttArmable.Bind(TxController controller) { }
    ArmResult IPttArmable.Arm(PttSettings settings) => new(false, "PTT no disponible: " + _why + ".");
    void IPttArmable.Disarm() { }
}
