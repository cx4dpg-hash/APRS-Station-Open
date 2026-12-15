using AprsStation.Core.Model;
using AprsStation.Core.Storage;
using AprsStation.Core.Validation;

namespace AprsStation.Core.Audio;

public sealed record ChannelOption(int Index, string Label, bool Verified);

public enum DetectOutcome { Detected, NotConfirmed, Unavailable, Failed }

public sealed record DetectResult(DetectOutcome Outcome, string Message, AsioChannelDetection? Detection = null);

/// <summary>Seleccion de un extremo (RX o TX). <see cref="Changed"/> indica que el usuario la modifico: solo lo modificado se escribe al guardar,
/// para no pisar, p. ej., una entrada UDP del perfil que la pantalla no gestiona.</summary>
public sealed class EndpointChoice
{
    public AudioDeviceInfo? Device { get; internal set; }
    public int Channel { get; internal set; }
    public bool Changed { get; internal set; }
    /// <summary>Referencia del perfil que no se pudo resolver (dispositivo ausente o ambiguo).</summary>
    public AudioEndpoint? Unresolved { get; internal set; }
    public string? UnresolvedReason { get; internal set; }
    /// <summary>Texto informativo cuando el perfil usa algo que no es un dispositivo (UDP, stdin) o nada.</summary>
    public string? Note { get; internal set; }
    public ResolveStatus? LoadStatus { get; internal set; }
}

/// <summary>Logica de la pantalla de audio, sin interfaz grafica y sin tocar hardware: trabaja sobre un inventario ya tomado (E4) y un perfil (E2).
/// Nada aqui abre dispositivos ni inicializa ASIO; la deteccion de canales ASIO solo ocurre en <see cref="DetectChannels"/>, con confirmacion.</summary>
public sealed class AudioSetupModel
{
    public const string AsioWarningText =
        "Detectar canales inicializa el driver ASIO.\n\n" +
        "• Si otro programa (por ejemplo el iGate) está usando ese driver, puede interrumpirlo o la consulta puede fallar.\n" +
        "• Se leen cantidad y nombres de canales, frecuencia y búfer; no se reproduce ni se graba audio.\n\n" +
        "Continúe solo si sabe que el driver no está en uso. ¿Detectar canales ahora?";

    private readonly Profile _profile;
    private readonly ProfileStore? _store;
    private readonly IAsioChannelDetector _detector;
    private readonly Dictionary<string, AsioChannelDetection> _detections = new(StringComparer.OrdinalIgnoreCase);

    public AudioInventory Inventory { get; private set; }
    public bool ShowHidden { get; set; }
    public EndpointChoice Input { get; } = new();
    public EndpointChoice Output { get; } = new();
    public IAsioChannelDetector Detector => _detector;
    public string ProfileId => _profile.Id;
    public Profile Profile => _profile;

    public AudioSetupModel(Profile profile, AudioInventory inventory, ProfileStore? store, IAsioChannelDetector? detector = null)
    {
        _profile = profile; Inventory = inventory; _store = store; _detector = detector ?? new DisabledAsioChannelDetector();
        foreach (var s in profile.Audio.AsioDrivers ?? new List<AsioDriverSnapshot>())    // resultados guardados: no hace falta inicializar ASIO al abrir
            if (!string.IsNullOrEmpty(s.DriverId)) _detections[s.DriverId] = FromSnapshot(s);
        Load(Input, profile.Audio.Input, AudioDirection.Input);
        Load(Output, profile.Audio.Output, AudioDirection.Output);
    }

    internal static AsioChannelDetection FromSnapshot(AsioDriverSnapshot s) => new(
        s.DriverId, s.Inputs, s.Outputs, s.InputNames.ToList(), s.OutputNames.ToList(), s.SampleRate, s.BufferSize, DateTime.SpecifyKind(s.DetectedAtUtc, DateTimeKind.Utc),
        s.DriverName, new AsioDriverCaps(s.BufferMin, s.BufferMax, s.BufferGranularity, s.LatencyInSamples, s.LatencyOutSamples, s.SupportedRates.ToList(), s.InputSampleType, s.OutputSampleType));

    internal static AsioDriverSnapshot ToSnapshot(AsioChannelDetection d) => new()
    {
        DriverId = d.DriverId, DriverName = d.DriverName, Inputs = d.Inputs, Outputs = d.Outputs, InputNames = d.InputNames.ToList(), OutputNames = d.OutputNames.ToList(),
        SampleRate = d.SampleRate, BufferSize = d.BufferSize, DetectedAtUtc = d.DetectedAtUtc,
        BufferMin = d.Caps?.BufferMin ?? 0, BufferMax = d.Caps?.BufferMax ?? 0, BufferGranularity = d.Caps?.BufferGranularity ?? 0,
        LatencyInSamples = d.Caps?.LatencyInSamples ?? 0, LatencyOutSamples = d.Caps?.LatencyOutSamples ?? 0,
        SupportedRates = d.Caps?.SupportedRates.ToList() ?? new List<double>(), InputSampleType = d.Caps?.InputSampleType ?? "", OutputSampleType = d.Caps?.OutputSampleType ?? "",
    };

    // ------------------------------------------------------------------ visibilidad y agrupacion
    /// <summary>Oculto por defecto: desconectado, desactivado o historico («no presente»).</summary>
    public static bool IsHidden(AudioDeviceInfo d) => d.State != AudioDeviceState.Active;

    public static string StateText(AudioDeviceInfo d) => d.State switch
    {
        AudioDeviceState.Active => "Activo",
        AudioDeviceState.Unplugged => "Desconectado",
        AudioDeviceState.Disabled => "Desactivado",
        AudioDeviceState.NotPresent => "Histórico (no presente)",
        _ => d.Api == AudioApi.Asio ? "Registrado (32 bits o sin COM)" : "Desconocido",
    };

    public IEnumerable<AudioDeviceInfo> VisibleDevices => Inventory.Devices.Where(d => ShowHidden || !IsHidden(d));

    /// <summary>Dispositivos visibles agrupados en el orden ASIO, WASAPI, WinMM.</summary>
    public IReadOnlyList<IGrouping<AudioApi, AudioDeviceInfo>> Groups() =>
        VisibleDevices.Where(d => d.Api is AudioApi.Asio or AudioApi.Wasapi or AudioApi.WinMM)
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .GroupBy(d => d.Api).OrderBy(g => g.Key == AudioApi.Asio ? 0 : g.Key == AudioApi.Wasapi ? 1 : 2).ToList();

    public IReadOnlyList<AudioDeviceInfo> DevicesFor(AudioDirection dir) =>
        Groups().SelectMany(g => g).Where(d => d.Has(dir)).ToList();

    // ------------------------------------------------------------------ capacidades: detectado frente a comprobado
    public static string SupportText(SupportLevel? s) => s switch
    {
        SupportLevel.Supported => "Soportado",
        SupportLevel.Planned => "Planificado",
        SupportLevel.Unsupported => "No soportado",
        _ => "—",
    };

    /// <summary>Ningun dispositivo se abre en esta etapa: todo es «detectado», nada «comprobado».</summary>
    public static string VerificationText(AudioDeviceInfo d) => d.Probe == AudioProbeStatus.NotProbed ? "Detectado, no verificado" : "Verificado";

    // ------------------------------------------------------------------ canales
    public AsioChannelDetection? DetectionFor(AudioDeviceInfo d) => d.Api == AudioApi.Asio && _detections.TryGetValue(d.Id, out var x) ? x : null;

    /// <summary>Cantidad de canales conocida (declarada por el sistema o detectada); null si no se sabe.</summary>
    public int? KnownChannelCount(AudioDeviceInfo d, AudioDirection dir)
    {
        if (d.Api == AudioApi.Asio) { var det = DetectionFor(d); return det == null ? null : (dir == AudioDirection.Input ? det.Inputs : det.Outputs); }
        return d.Channels;
    }

    public string ChannelsText(AudioDeviceInfo d)
    {
        if (d.Api == AudioApi.Asio)
        {
            var det = DetectionFor(d);
            return det == null ? "sin detectar" : $"{det.Inputs} / {det.Outputs} (detectado)";
        }
        return d.Channels?.ToString() ?? "?";
    }

    public IReadOnlyList<ChannelOption> ChannelsFor(AudioDeviceInfo d, AudioDirection dir)
    {
        if (d.Api == AudioApi.Asio)
        {
            var det = DetectionFor(d); if (det == null) return Array.Empty<ChannelOption>();
            var names = dir == AudioDirection.Input ? det.InputNames : det.OutputNames;
            return names.Select((n, i) => new ChannelOption(i, $"{i + 1}: {n}", true)).ToList();
        }
        int count = d.Channels ?? 0;
        return Enumerable.Range(0, count).Select(i => new ChannelOption(i, $"Canal {i + 1}", true)).ToList();
    }

    // ------------------------------------------------------------------ seleccion independiente de RX y TX
    public void SelectInput(AudioDeviceInfo? d, int channel = 0) => Select(Input, d, AudioDirection.Input, channel);
    public void SelectOutput(AudioDeviceInfo? d, int channel = 0) => Select(Output, d, AudioDirection.Output, channel);
    public void SetInputChannel(int channel) { if (Input.Device != null) { Input.Channel = channel; Input.Changed = true; } }
    public void SetOutputChannel(int channel) { if (Output.Device != null) { Output.Channel = channel; Output.Changed = true; } }

    private void Select(EndpointChoice c, AudioDeviceInfo? d, AudioDirection dir, int channel)
    {
        if (d != null)
        {
            if (!d.Has(dir)) throw new InvalidOperationException($"'{d.Name}' no ofrece {dir}.");
            if (d.State != AudioDeviceState.Active && d.Api != AudioApi.Asio) throw new InvalidOperationException($"'{d.Name}' no está activo ({d.State}).");
            if (channel < 0) throw new ArgumentOutOfRangeException(nameof(channel));
        }
        c.Device = d; c.Channel = d == null ? 0 : channel; c.Unresolved = null; c.UnresolvedReason = null; c.Note = null; c.LoadStatus = null; c.Changed = true;
    }

    /// <summary>Re-resuelve las selecciones contra un inventario nuevo (p. ej. tras «Actualizar»): lo que ya no esta pasa a «no disponible».</summary>
    public void SetInventory(AudioInventory inv)
    {
        Inventory = inv;
        Rebind(Input, AudioDirection.Input); Rebind(Output, AudioDirection.Output);
    }

    private void Rebind(EndpointChoice c, AudioDirection dir)
    {
        if (c.Device == null) return;
        var now = FindInInventory(c.Device, dir);
        if (now != null) { c.Device = now; return; }
        c.Unresolved = new AudioEndpoint { Api = c.Device.Api, DeviceId = c.Device.Id, DeviceName = c.Device.Name, Channels = new List<int> { c.Channel } };
        c.UnresolvedReason = "el dispositivo ya no está presente";
        c.Device = null; c.Changed = true;
    }

    private AudioDeviceInfo? FindInInventory(AudioDeviceInfo d, AudioDirection dir) =>
        Inventory.Devices.FirstOrDefault(x => x.Api == d.Api && x.Has(dir) && string.Equals(x.Id, d.Id, StringComparison.OrdinalIgnoreCase)
                                              && (x.State == AudioDeviceState.Active || x.Api == AudioApi.Asio));

    private void Load(EndpointChoice c, AudioEndpoint ep, AudioDirection dir)
    {
        var r = AudioDeviceResolver.Resolve(ep, dir, Inventory);
        c.LoadStatus = r.Status; c.Channel = ep.Channels.Count > 0 ? ep.Channels[0] : 0;
        switch (r.Status)
        {
            case ResolveStatus.NotApplicable:
                c.Note = ep.Api == AudioApi.None ? "Sin dispositivo configurado." : $"El perfil usa {ep.Api}, que no es un dispositivo de audio. Elegir uno lo reemplaza.";
                break;
            case ResolveStatus.Found:
            case ResolveStatus.FoundByNameOnly:
                c.Device = r.Device; break;
            case ResolveStatus.Unusable:
                c.Device = r.Device; c.Note = r.Message; break;   // se conserva para que Check() lo señale
            default:   // Missing, Ambiguous
                c.Unresolved = ep; c.UnresolvedReason = r.Message; break;
        }
    }

    // ------------------------------------------------------------------ validacion de la pantalla
    public IReadOnlyList<Issue> Check()
    {
        var list = new List<Issue>();
        CheckOne(Input, AudioDirection.Input, "audio.input", list);
        CheckOne(Output, AudioDirection.Output, "audio.output", list);
        if (Input.Device?.Api == AudioApi.Asio && Output.Device?.Api == AudioApi.Asio && !string.Equals(Input.Device.Id, Output.Device.Id, StringComparison.OrdinalIgnoreCase))
            list.Add(new Issue(Severity.Error, "audio", "asio-two-drivers", "Entrada y salida ASIO deben ser el mismo driver (una sesión, una frecuencia y un búfer)."));
        return list;
    }

    private void CheckOne(EndpointChoice c, AudioDirection dir, string path, List<Issue> list)
    {
        string who = dir == AudioDirection.Input ? "entrada RX" : "salida TX";
        if (c.Unresolved != null)
        {
            list.Add(new Issue(Severity.Error, path, "device-unavailable", $"El dispositivo de {who} guardado ('{c.Unresolved.DeviceName}') no está disponible: {c.UnresolvedReason}. Elija otro o quite la selección."));
            return;
        }
        var d = c.Device;
        if (d == null)
        {
            if (c.Changed && dir == AudioDirection.Input) list.Add(new Issue(Severity.Warning, path, "none", "Sin entrada RX: el perfil no podrá recibir."));
            return;
        }
        if (FindInInventory(d, dir) == null)
        {
            list.Add(new Issue(Severity.Error, path, "device-unavailable", $"'{d.Name}' ya no está disponible en el sistema (estado: {StateText(d)})."));
            return;
        }
        if (d.State != AudioDeviceState.Active && d.Api != AudioApi.Asio)
            list.Add(new Issue(Severity.Error, path, "device-state", $"'{d.Name}' está {StateText(d).ToLowerInvariant()}."));
        if (!d.IdIsStable) list.Add(new Issue(Severity.Warning, path, "weak-id", $"'{d.Name}' solo puede identificarse por nombre (puede cambiar o repetirse)."));
        if (c.LoadStatus == ResolveStatus.FoundByNameOnly && !c.Changed) list.Add(new Issue(Severity.Warning, path, "by-name", "Encontrado solo por nombre; al guardar se fijará su id actual."));

        int? known = KnownChannelCount(d, dir);
        if (known is int n) { if (c.Channel >= n) list.Add(new Issue(Severity.Error, path, "channel-range", $"El canal {c.Channel + 1} no existe: '{d.Name}' declara {n}.")); }
        else list.Add(new Issue(Severity.Warning, path, "channel-unverified", $"Canal {c.Channel + 1} sin verificar: la cantidad de canales de este ASIO no se ha detectado."));
        if (d.Api == AudioApi.WinMM && (d.Channels ?? 0) <= 2 && c.Channel >= 2) list.Add(new Issue(Severity.Error, path, "winmm-channels", "WinMM solo expone 2 canales por dispositivo."));

        if (dir == AudioDirection.Input && (d.Api == AudioApi.WinMM || d.Api == AudioApi.Wasapi) && ((d.Channels ?? 0) > 2 || c.Channel >= 2)) list.Add(new Issue(Severity.Warning, path, "winmm-rx-channel", "Con WinMM/WASAPI la recepción admite dispositivos de 1 o 2 canales: con éste el motor NO arrancará. Use ASIO para elegir el canal."));
        var sup = dir == AudioDirection.Input ? d.RxSupport : d.TxSupport;
        if (sup == SupportLevel.Planned) list.Add(new Issue(Severity.Warning, path, "planned", $"{d.Api} aún no está disponible para {who}."));
        else if (sup == SupportLevel.Unsupported)
        {
            var hint = dir == AudioDirection.Output && Inventory.WinMmFor(d) is { } wm && wm.Api == AudioApi.WinMM && d.Api != AudioApi.WinMM ? $" Equivalente WinMM disponible: '{wm.Name}'." : "";
            list.Add(new Issue(dir == AudioDirection.Input ? Severity.Error : Severity.Warning, path, "unsupported",
                $"{d.Api} no puede usarse para {who} con el motor actual.{hint}" + (dir == AudioDirection.Output ? " Se guarda la selección, pero el TX no podrá habilitarse con ella." : "")));
        }
    }

    // ------------------------------------------------------------------ detectar canales ASIO (solo bajo demanda y con confirmacion)
    public DetectResult DetectChannels(AudioDeviceInfo asio, bool userConfirmedWarning)
    {
        if (asio.Api != AudioApi.Asio) throw new ArgumentException("No es un driver ASIO.", nameof(asio));
        if (!_detector.IsAvailable) return new DetectResult(DetectOutcome.Unavailable, _detector.UnavailableReason);
        if (!userConfirmedWarning) return new DetectResult(DetectOutcome.NotConfirmed, "Cancelado: no se inicializó el driver.");
        try
        {
            var det = _detector.Detect(asio);
            if (string.IsNullOrEmpty(det.DriverName)) det = det with { DriverName = asio.Name };
            _detections[asio.Id] = det;
            return new DetectResult(DetectOutcome.Detected, $"{det.Inputs} entradas y {det.Outputs} salidas a {det.SampleRate:0} Hz, búfer {det.BufferSize}.", det);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new DetectResult(DetectOutcome.Failed, "No se pudieron detectar los canales: " + e.Message);
        }
    }

    // ------------------------------------------------------------------ guardado en el perfil
    public SaveResult Save()
    {
        if (_store == null) throw new InvalidOperationException("Sin almacén de perfiles.");
        var issues = Check().ToList();
        if (issues.Any(i => i.Severity == Severity.Error)) return new SaveResult(false, issues);

        var prevIn = _profile.Audio.Input; var prevOut = _profile.Audio.Output; var prevAsio = _profile.Audio.AsioDrivers;
        Apply(Input, AudioDirection.Input, e => _profile.Audio.Input = e);
        Apply(Output, AudioDirection.Output, e => _profile.Audio.Output = e);
        _profile.Audio.AsioDrivers = _detections.Values.OrderBy(d => d.DriverId, StringComparer.OrdinalIgnoreCase).Select(ToSnapshot).ToList();
        var r = _store.Save(_profile);
        if (!r.Saved) { _profile.Audio.Input = prevIn; _profile.Audio.Output = prevOut; _profile.Audio.AsioDrivers = prevAsio; }
        else { Input.Changed = false; Output.Changed = false; }
        issues.AddRange(r.Issues.Where(x => !issues.Contains(x)));
        return new SaveResult(r.Saved, issues);
    }

    /// <summary>Para la ventana unica de configuracion: aplica SOLO la entrada RX modificada (y los canales ASIO conocidos) sobre el perfil que se va a guardar.</summary>
    public void ApplyInputTo(Profile target)
    {
        if (!Input.Changed) return;
        Apply(Input, AudioDirection.Input, e => target.Audio.Input = e);
        if (_detections.Count > 0) target.Audio.AsioDrivers = _detections.Values.OrderBy(d => d.DriverId, StringComparer.OrdinalIgnoreCase).Select(ToSnapshot).ToList();
    }

    private void Apply(EndpointChoice c, AudioDirection dir, Action<AudioEndpoint> set)
    {
        if (!c.Changed) return;
        if (c.Device == null) { set(new AudioEndpoint()); return; }
        var ep = AudioSelection.ToEndpoint(c.Device, dir, new[] { c.Channel });
        if (c.Device.Api == AudioApi.Asio && DetectionFor(c.Device) is { } det && det.SampleRate >= 8000) ep.SampleRate = (int)det.SampleRate;
        set(ep);
    }
}
