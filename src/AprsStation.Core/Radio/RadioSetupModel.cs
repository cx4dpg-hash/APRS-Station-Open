using AprsStation.Core.Audio;
using AprsStation.Core.Model;
using AprsStation.Core.Storage;
using AprsStation.Core.Tx;
using AprsStation.Core.Validation;

namespace AprsStation.Core.Radio;

public sealed record ModeOption(StationRole Role, string Label, string Needs, bool NeedsTx);

public sealed record ReadinessItem(string Label, bool Ok, string Detail);

/// <summary>Logica de la pantalla «Radio y PTT», sin interfaz y sin hardware: no abre puertos, no acciona PTT, no emite audio.
/// <b>Nunca modifica Tx.Enabled ni la confirmacion de licencia</b>: configurar un metodo PTT o una modalidad no habilita la transmision.
/// Habilitar TX es un paso posterior y explicito; desactivarlo es inmediato con <see cref="DisableTxNow"/>.</summary>
public sealed class RadioSetupModel
{
    private static readonly ModeOption[] Modes =
    {
        new(StationRole.Monitor,              "Monitor (solo recepción)",   "Solo recibe y muestra. No transmite.", false),
        new(StationRole.RxOnlyIgate,          "iGate (solo recepción)",     "Recibe por RF y envía a APRS-IS. No transmite. Requiere APRS-IS.", false),
        new(StationRole.Igate,                "iGate bidireccional",        "Además reenvía de APRS-IS a RF: requiere TX, PTT, salida de audio y APRS-IS.", true),
        new(StationRole.BidirectionalStation, "Estación bidireccional",     "Recibe y transmite balizas y mensajes: requiere TX, PTT y salida de audio.", true),
        new(StationRole.Digipeater,           "Digipetidor",                "Repite paquetes de otras estaciones: requiere TX, PTT y salida de audio.", true),
    };

    private readonly Profile _p;
    private readonly ProfileStore? _store;
    private readonly IComPortEnumerator _ports;
    private AudioInventory? _inv;

    public string RadioName { get; set; }
    public double FrequencyMhz { get; set; }
    public StationRole Mode { get; set; }
    public PttMethod Method { get; set; }
    public string SerialPort { get; set; }
    public bool InvertPtt { get; set; }
    /// <summary>Retardo entre activar el PTT y empezar el audio (TxDelay).</summary>
    public int TxDelayMs { get; set; }
    /// <summary>Tiempo que se mantiene el PTT tras terminar el audio (TxTail / liberacion).</summary>
    public int TxTailMs { get; set; }
    /// <summary>Nivel del audio AFSK de salida (% de la amplitud que pide el modulador).</summary>
    public int TxLevelPercent { get; set; }
    private AudioDeviceInfo? _outDev; private int _outCh; private bool _outTouched;
    /// <summary>Salida de audio TX (WinMM), INDEPENDIENTE de la entrada de recepcion: elegirla nunca toca el extremo RX del perfil.</summary>
    public AudioDeviceInfo? OutputDevice => _outDev;
    public int OutputChannel => _outCh;
    /// <summary>Banco de pruebas (generar, audio, PTT). null = sin pruebas (p. ej. pruebas unitarias del modelo).</summary>
    public TxBench? Bench { get; }
    /// <summary>Registro persistente de la verificacion del PTT (aparte del perfil). null = sin persistencia.</summary>
    public PttVerificationStore? Verification { get; }
    public int MaxTransmitSeconds { get; set; }
    public int MinSecondsBetween { get; set; }
    public int MaxTransmissionsPerHour { get; set; }
    // ---- operacion de TX (politica de silencio, baliza RF, iGate bidireccional). Ninguno toca Tx.Enabled ni la licencia.
    public int QuietSeconds { get; set; }
    public bool IgateToRfEnabled { get; set; }
    public int IgateToRfPerMinute { get; set; }
    /// <summary>Primera baliza del perfil con destino RF (null si no hay): esta pantalla solo la activa o cambia su intervalo; no crea balizas.</summary>
    public Beacon? RfBeacon => _p.Station.Beacons.FirstOrDefault(b => b.SendTo == BeaconDestination.Rf);
    public bool RfBeaconEnabled { get; set; }
    public int RfBeaconIntervalMinutes { get; set; }
    public IReadOnlyList<ComPortInfo> Ports { get; private set; } = Array.Empty<ComPortInfo>();
    public string ProfileId => _p.Id;
    public bool TxEnabled => _p.Tx.Enabled;
    public bool LicenseAcknowledged => _p.Tx.LicenseAcknowledged;
    public string Callsign => _p.Station.FullCallsign;
    /// <summary>Envia YA la posicion de la baliza RF del perfil por la cola unica de TX (la pone la aplicacion; null = no disponible).</summary>
    public Func<(bool Ok, string Message)>? SendPositionNow { get; set; }

    /// <summary>Activa tx.enabled en el perfil guardado con la declaracion de licencia y el indicativo tecleado. NO autoriza transmitir: eso lo hace el controlador (manual o al iniciar el motor con la opcion de la aplicacion).</summary>
    public SaveResult EnableTxInProfile(string? typedCallsign, bool licenseDeclared)
    {
        if (_store == null) return new SaveResult(false, new[] { new Issue(Severity.Error, "tx", "no-store", "Sin almacén de perfiles.") });
        if (HasUnsavedChanges) return new SaveResult(false, new[] { new Issue(Severity.Error, "tx", "unsaved", "Guarde los cambios antes de activar TX en el perfil.") });
        if (!licenseDeclared) return new SaveResult(false, new[] { new Issue(Severity.Error, "tx", "license", "Debe declarar que es titular del indicativo con licencia vigente.") });
        if (!string.Equals((typedCallsign ?? "").Trim(), _p.Station.FullCallsign, StringComparison.OrdinalIgnoreCase))
            return new SaveResult(false, new[] { new Issue(Severity.Error, "tx", "callsign", "Escriba exactamente el indicativo " + _p.Station.FullCallsign + ".") });
        var r = _store.EnableTx(_p.Id);
        if (r.Saved) { _p.Tx.Enabled = true; _p.Tx.LicenseAcknowledged = true; _p.Tx.LicenseAcknowledgedUtc = DateTime.UtcNow; }
        return r;
    }

    /// <summary>Crea (DESACTIVADA) la baliza de posicion por RF reutilizando la ubicacion de la estacion. No inventa coordenadas ni rutas: la ruta y el comentario los indica el operador.</summary>
    public SaveResult CreateRfBeacon(string comment, string via, int intervalMinutes)
    {
        if (_store == null) return new SaveResult(false, new[] { new Issue(Severity.Error, "beacon", "no-store", "Sin almacén de perfiles.") });
        if (RfBeacon != null) return new SaveResult(false, new[] { new Issue(Severity.Error, "beacon", "exists", "Ya hay una baliza por RF en el perfil.") });
        if (HasUnsavedChanges) return new SaveResult(false, new[] { new Issue(Severity.Error, "beacon", "unsaved", "Guarde los cambios antes de crear la baliza.") });
        var b = new Beacon { Id = "rf-pos", Enabled = false, Kind = BeaconKind.Position, SendTo = BeaconDestination.Rf, DelaySeconds = 60, IntervalSeconds = Math.Max(1, intervalMinutes) * 60, Via = (via ?? "").Trim().ToUpperInvariant(), Comment = (comment ?? "").Trim() };
        _p.Station.Beacons.Add(b);
        var r = _store.Save(_p);
        if (!r.Saved) _p.Station.Beacons.Remove(b);
        else { RfBeaconEnabled = false; RfBeaconIntervalMinutes = Math.Max(1, intervalMinutes); }
        return r;
    }

    private readonly TxController? _tx;
    private readonly Func<TxEnvironment>? _txEnv;
    public TxController? Controller => _tx;

    public RadioSetupModel(Profile profile, IComPortEnumerator ports, ProfileStore? store, AudioInventory? inventory = null, TxController? txController = null, Func<TxEnvironment>? txEnvironment = null, TxBench? bench = null, PttVerificationStore? verification = null)
    {
        _p = profile; _ports = ports; _store = store; _inv = inventory; _tx = txController; _txEnv = txEnvironment; Bench = bench; Verification = verification;
        TxLevelPercent = profile.Tx.AudioLevelPercent; LoadOutput();
        QuietSeconds = profile.Tx.QuietSeconds; IgateToRfEnabled = profile.Tx.IgateToRf.Enabled; IgateToRfPerMinute = profile.Tx.IgateToRf.MaxPerMinute;
        var rb = RfBeacon; RfBeaconEnabled = rb?.Enabled ?? false; RfBeaconIntervalMinutes = rb == null ? 30 : Math.Max(1, rb.IntervalSeconds / 60);
        RadioName = profile.Radio.Name; FrequencyMhz = profile.Radio.FrequencyMhz; Mode = profile.Role;
        Method = profile.Ptt.Method; SerialPort = profile.Ptt.SerialPort ?? ""; InvertPtt = profile.Ptt.Invert;
        TxDelayMs = profile.Tx.TxDelayMs; TxTailMs = profile.Tx.TxTailMs;
        MaxTransmitSeconds = profile.Tx.Safety.MaxTransmitSeconds; MinSecondsBetween = profile.Tx.Safety.MinSecondsBetweenTransmissions; MaxTransmissionsPerHour = profile.Tx.Safety.MaxTransmissionsPerHour;
        RefreshPorts();
    }

    public void RefreshPorts() => Ports = _ports.List();
    public void SetInventory(AudioInventory? inv) { _inv = inv; if (!_outTouched) LoadOutput(); }

    private void LoadOutput()
    {
        _outDev = null; _outCh = _p.Audio.Output.Channels.Count > 0 ? _p.Audio.Output.Channels[0] : 0;
        if (_inv != null && _p.Audio.Output.Api == AudioApi.WinMM) _outDev = AudioDeviceResolver.Resolve(_p.Audio.Output, AudioDirection.Output, _inv).Device;
    }

    /// <summary>Salidas WinMM activas (el TX solo admite WinMM). Se leen del inventario ya capturado: no se abre nada.</summary>
    public IReadOnlyList<AudioDeviceInfo> OutputCandidates() =>
        _inv == null ? Array.Empty<AudioDeviceInfo>() : _inv.Outputs.Where(d => d.Api == AudioApi.WinMM && d.State == AudioDeviceState.Active).ToList();

    /// <summary>Elige la salida de TX y su canal (0 = izquierdo, 1 = derecho). Solo cambia el extremo de salida; la entrada de recepcion no se toca.</summary>
    public void SelectOutput(AudioDeviceInfo? device, int channel) { _outDev = device; _outCh = Math.Clamp(channel, 0, 1); _outTouched = true; }

    private string SavedOutputId => _p.Audio.Output.Api == AudioApi.WinMM ? _p.Audio.Output.DeviceId : "";
    private int SavedOutputChannel => _p.Audio.Output.Channels.Count > 0 ? _p.Audio.Output.Channels[0] : 0;
    private bool OutputDirty => _outTouched && ((_outDev?.Id ?? "") != SavedOutputId || (_outDev != null && _outCh != SavedOutputChannel));

    public IReadOnlyList<ModeOption> ModeOptions() =>
        Modes.Concat(Modes.Any(m => m.Role == Mode) ? Array.Empty<ModeOption>() : new[] { new ModeOption(Mode, Mode + " (existente en el perfil)", "Modalidad no editable desde esta pantalla.", false) }).ToList();

    public ModeOption CurrentMode => ModeOptions().First(m => m.Role == Mode);

    /// <summary>true si el transporte NO es real (hoy siempre): nada se emite y ninguna parada libera un PTT fisico.</summary>
    public bool TransportSimulated => _tx?.Status().TransportSimulated ?? true;

    public TxState ControllerState => _tx?.State ?? TxState.Disabled;

    public static string StateName(TxState s) => s switch
    {
        TxState.Disabled => "DESHABILITADO", TxState.Ready => "PREPARADO", TxState.Enabled => "HABILITADO",
        TxState.Transmitting => "TRANSMITIENDO", TxState.Blocked => "BLOQUEADO POR ERROR", _ => s.ToString(),
    };

    /// <summary>Estado del CONTROLADOR (la autoridad), no del indicador del perfil.</summary>
    public string TxStateText => _tx == null
        ? "TX: DESHABILITADO (sin controlador conectado)"
        : $"TX: {StateName(_tx.State)} · {(TransportSimulated ? "SIMULADO (no hay transmisión real)" : "TRANSPORTE REAL")}";

    public string TxReasonText => _tx == null ? "" : _tx.Reason;

    /// <summary>El indicador tx.enabled del perfil es CONFIGURACION, no autorizacion.</summary>
    public string ProfileTxConfigText => _p.Tx.Enabled ? "Perfil: configuración de TX activada (no autoriza transmitir)" : "Perfil: configuración de TX desactivada";

    public bool HasUnsavedChanges =>
        (RadioName ?? "").Trim() != _p.Radio.Name || FrequencyMhz != _p.Radio.FrequencyMhz || Mode != _p.Role || Method != _p.Ptt.Method
        || (SerialSelected && (SerialPort != (_p.Ptt.SerialPort ?? "") || InvertPtt != _p.Ptt.Invert))
        || TxDelayMs != _p.Tx.TxDelayMs || TxTailMs != _p.Tx.TxTailMs || TxLevelPercent != _p.Tx.AudioLevelPercent || OutputDirty || MaxTransmitSeconds != _p.Tx.Safety.MaxTransmitSeconds
        || MinSecondsBetween != _p.Tx.Safety.MinSecondsBetweenTransmissions || MaxTransmissionsPerHour != _p.Tx.Safety.MaxTransmissionsPerHour
        || QuietSeconds != _p.Tx.QuietSeconds || IgateToRfEnabled != _p.Tx.IgateToRf.Enabled || IgateToRfPerMinute != _p.Tx.IgateToRf.MaxPerMinute
        || (RfBeacon != null && (RfBeaconEnabled != RfBeacon.Enabled || RfBeaconIntervalMinutes != Math.Max(1, RfBeacon.IntervalSeconds / 60)));

    private TxEnvironment Env() => _txEnv?.Invoke() ?? new TxEnvironment(_inv, Ports);

    /// <summary>Pide al CONTROLADOR que compruebe los requisitos del perfil guardado. No habilita nada.</summary>
    public PrepareResult PrepareTx()
    {
        if (_tx == null) return new PrepareResult(false, new[] { new Issue(Severity.Error, "tx", "no-controller", "No hay controlador de TX conectado.") });
        if (HasUnsavedChanges) return new PrepareResult(false, new[] { new Issue(Severity.Error, "tx", "unsaved", "Guarde los cambios antes de preparar TX: el controlador evalúa el perfil guardado.") });
        return _tx.Prepare(_p, Env());
    }

    /// <summary>Confirmacion explicita del operador (indicativo tecleado). La decide el controlador, no esta pantalla.</summary>
    public EnableResult EnableTx(string typedCallsign) =>
        _tx == null ? new EnableResult(false, "No hay controlador de TX conectado.") : _tx.Enable(typedCallsign, Env());

    /// <summary>ORDEN PRIORITARIA: bloquea de inmediato nuevas solicitudes y pide detener la actual. El informe dice si la parada es
    /// SIMULADA o si la liberacion fisica esta confirmada; una solicitud de parada no se presenta como liberacion confirmada.</summary>
    public StopReport DisableTxNow() =>
        _tx != null ? _tx.DisableTx("orden del operador (pantalla Radio y PTT)") : new StopReport(false, true, false, "No hay controlador de TX conectado: nada que detener.");

    public EnableResult ResetTxBlock(string note) => _tx == null ? new EnableResult(false, "No hay controlador de TX conectado.") : _tx.ResetBlock(note);

    /// <summary>Vigilancia periodica (la llama la interfaz con un temporizador de la propia ventana, sin hilos propios).</summary>
    public void TxTick(bool checkEnvironment)
    {
        if (_tx == null) return;
        _tx.Tick();
        if (checkEnvironment) _tx.CheckEnvironment(Env());
    }

    public bool SerialSelected => PttCapabilities.Get(Method).NeedsSerialPort;

    // ------------------------------------------------------------------ preparacion para TX (informativa)
    public IReadOnlyList<ReadinessItem> TxReadiness()
    {
        var list = new List<ReadinessItem>();
        var o = _p.Audio.Output;
        string audioDetail = o.Api == AudioApi.None ? "sin salida de audio elegida" : AudioCapabilities.Get(o.Api).Tx == SupportLevel.Supported ? $"{o.Api}: {o.DeviceName}" : $"{o.Api} no puede usarse para TX con el motor actual";
        bool audioOk = o.Api != AudioApi.None && AudioCapabilities.Get(o.Api).Tx == SupportLevel.Supported;
        if (audioOk && _inv != null)
        {
            var r = AudioDeviceResolver.Resolve(o, AudioDirection.Output, _inv);
            if (!r.IsUsable) { audioOk = false; audioDetail = r.Message; }
        }
        list.Add(new ReadinessItem("Salida de audio TX (WinMM)", audioOk, audioDetail));
        bool pttOk = Method == PttMethod.Vox || (SerialSelected && ComOk());
        list.Add(new ReadinessItem("Método de PTT", pttOk, Method == PttMethod.None ? "deshabilitado" : SerialSelected ? (SerialPort.Length == 0 ? "falta el puerto COM" : ComOk() ? $"{PttCapabilities.Get(Method).Label} en {SerialPort}" : $"{SerialPort} no está presente") : PttCapabilities.Get(Method).Label));
        list.Add(new ReadinessItem("Frecuencia de operación", FrequencyMhz > 0, FrequencyMhz > 0 ? $"{FrequencyMhz:0.####} MHz" : "sin indicar"));
        list.Add(new ReadinessItem("Indicativo real (no ficticio)", !ProfileValidator.IsPlaceholder(_p.Station.Callsign), ProfileValidator.IsPlaceholder(_p.Station.Callsign) ? "indicativo ficticio: no puede transmitir" : _p.Station.FullCallsign));
        list.Add(new ReadinessItem("Licencia confirmada", _p.Tx.LicenseAcknowledged, _p.Tx.LicenseAcknowledged ? "confirmada" : "se confirma al habilitar TX (paso posterior)"));
        return list;
    }

    private bool ComOk() => SerialPort.Length > 0 && Ports.Any(x => string.Equals(x.Name, SerialPort, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ validacion de la pantalla
    public IReadOnlyList<Issue> Check()
    {
        var list = new List<Issue>();
        var info = PttCapabilities.Get(Method);
        if (!info.Selectable) list.Add(new Issue(Severity.Error, "ptt.method", "ptt-unsupported", $"{info.Label}: {info.Support}"));
        if (info.NeedsSerialPort)
        {
            if (SerialPort.Length == 0) list.Add(new Issue(Severity.Error, "ptt.serialPort", "serial", "Elija el puerto COM del PTT."));
            else if (!ComOk()) list.Add(new Issue(Severity.Error, "ptt.serialPort", "port-unavailable", $"El puerto {SerialPort} no está presente en el sistema (¿adaptador desconectado?). Elija otro o conéctelo."));
            if (SerialPort.Length > 0 && _p.Gps.Enabled && string.Equals(_p.Gps.SerialPort, SerialPort, StringComparison.OrdinalIgnoreCase))
                list.Add(new Issue(Severity.Error, "ptt.serialPort", "com-shared", "Ese puerto ya lo usa el GPS."));
            if (SerialPort.Length > 0 && _p.ExternalTnc.Enabled && _p.ExternalTnc.Transport == TncTransport.Serial && string.Equals(_p.ExternalTnc.SerialPort, SerialPort, StringComparison.OrdinalIgnoreCase))
                list.Add(new Issue(Severity.Error, "ptt.serialPort", "com-shared", "Ese puerto ya lo usa el TNC externo."));
        }

        if (TxLevelPercent < 5 || TxLevelPercent > 100) list.Add(new Issue(Severity.Error, "tx.audioLevelPercent", "level-range", "El nivel del audio TX debe estar entre 5 y 100 %."));
        if (_inv != null && _outTouched && _outDev == null) list.Add(new Issue(Severity.Warning, "audio.output", "output-none", "No hay salida de audio TX elegida: no se podrá transmitir ni probar el audio."));
        if (_outDev != null && _outDev.Api != AudioApi.WinMM) list.Add(new Issue(Severity.Error, "audio.output", "output-api", "La salida de audio TX debe ser un dispositivo WinMM."));

        var mode = CurrentMode;
        if (mode.NeedsTx)
        {
            var missing = TxReadiness().Where(i => !i.Ok && i.Label != "Licencia confirmada").Select(i => i.Label.ToLowerInvariant()).ToList();
            if (missing.Count > 0) list.Add(new Issue(Severity.Warning, "role", "mode-incomplete", $"«{mode.Label}» necesita para operar: {string.Join(", ", missing)}."));
            if (!_p.Tx.Enabled) list.Add(new Issue(Severity.Warning, "role", "mode-needs-tx", $"«{mode.Label}» requiere TX habilitado; hoy está deshabilitado, así que el perfil solo recibirá."));
        }
        else if (Method != PttMethod.None)
            list.Add(new Issue(Severity.Warning, "ptt.method", "ptt-unused", $"«{mode.Label}» no transmite: el PTT configurado no se usará."));
        if (!_p.Tx.Enabled && Method != PttMethod.None)
            list.Add(new Issue(Severity.Warning, "ptt.method", "tx-off", "Configurar el PTT no habilita la transmisión: TX sigue deshabilitado."));
        return list;
    }

    // ------------------------------------------------------------------ guardado
    /// <summary>Escribe en <paramref name="target"/> lo editado en esta pantalla (sin balizas, sin tx.enabled ni licencia y sin guardar).</summary>
    private void Assign(Profile target)
    {
        target.Radio.Name = (RadioName ?? "").Trim(); target.Radio.FrequencyMhz = FrequencyMhz; target.Role = Mode;
        target.Ptt.Method = Method; target.Ptt.SerialPort = SerialSelected ? SerialPort : ""; target.Ptt.Invert = InvertPtt && SerialSelected; target.Ptt.HidDevice = "";
        target.Tx.TxDelayMs = TxDelayMs; target.Tx.TxTailMs = TxTailMs; target.Tx.AudioLevelPercent = TxLevelPercent;
        if (OutputDirty) target.Audio.Output = _outDev == null ? new AudioEndpoint() : AudioSelection.ToEndpoint(_outDev, AudioDirection.Output, new[] { _outCh });      // SOLO la salida: la entrada RX no se toca
        target.Tx.Safety.MaxTransmitSeconds = MaxTransmitSeconds; target.Tx.Safety.MinSecondsBetweenTransmissions = MinSecondsBetween; target.Tx.Safety.MaxTransmissionsPerHour = MaxTransmissionsPerHour;
        target.Tx.QuietSeconds = QuietSeconds; target.Tx.IgateToRf.Enabled = IgateToRfEnabled; target.Tx.IgateToRf.MaxPerMinute = IgateToRfPerMinute;
    }

    /// <summary>Para la ventana unica de configuracion, que guarda el perfil completo de una vez: aplica lo editado aqui conservando los valores que quedan ocultos (puerto y polaridad de un PTT que no es serie, dispositivo HID).</summary>
    public void ApplyTo(Profile target)
    {
        string port = target.Ptt.SerialPort, hid = target.Ptt.HidDevice; bool inv = target.Ptt.Invert; var method = target.Ptt.Method;
        Assign(target);
        if (!SerialSelected) { target.Ptt.SerialPort = port; target.Ptt.Invert = inv; }
        if (method == Method) target.Ptt.HidDevice = hid;
    }

    /// <summary>Tras guardar el perfil por esa via: borra la verificacion del PTT si cambio el metodo, el puerto o la polaridad.</summary>
    public void ProfileSavedExternally(Profile saved)
    {
        var rec = Verification?.Load(saved.Id); if (rec != null && !rec.Matches(saved.Ptt.Method, saved.Ptt.SerialPort, saved.Ptt.Invert)) Verification!.Clear(saved.Id);
    }

    public SaveResult Save()
    {
        if (_store == null) throw new InvalidOperationException("Sin almacén de perfiles.");
        var issues = Check().ToList();
        if (issues.Any(i => i.Severity == Severity.Error)) return new SaveResult(false, issues);

        var snap = ProfileSerializer.Deserialize(ProfileSerializer.Serialize(_p)).Profile!;
        bool txBefore = _p.Tx.Enabled, licBefore = _p.Tx.LicenseAcknowledged;
        Assign(_p);
        var rfb = RfBeacon; if (rfb != null) { rfb.Enabled = RfBeaconEnabled; if (RfBeaconIntervalMinutes != Math.Max(1, rfb.IntervalSeconds / 60)) rfb.IntervalSeconds = RfBeaconIntervalMinutes * 60; }
        if (_p.Tx.Enabled != txBefore || _p.Tx.LicenseAcknowledged != licBefore) throw new InvalidOperationException("Invariante violado: esta pantalla no puede cambiar TX.");

        var r = _store.Save(_p);
        if (!r.Saved)
        {
            _p.Radio = snap.Radio; _p.Role = snap.Role; _p.Ptt = snap.Ptt; _p.Tx.TxDelayMs = snap.Tx.TxDelayMs; _p.Tx.TxTailMs = snap.Tx.TxTailMs; _p.Tx.AudioLevelPercent = snap.Tx.AudioLevelPercent; _p.Tx.Safety = snap.Tx.Safety; _p.Tx.QuietSeconds = snap.Tx.QuietSeconds; _p.Tx.IgateToRf = snap.Tx.IgateToRf; _p.Station.Beacons = snap.Station.Beacons; _p.Audio.Output = snap.Audio.Output;
        }
        else { _outTouched = false; InvalidatePttCheckIfChanged(); }
        issues.AddRange(r.Issues.Where(x => !issues.Contains(x)));
        return new SaveResult(r.Saved, issues);
    }

    // ------------------------------------------------------------------ banco de pruebas (usa los valores ACTUALES de la pantalla, guardados o no)
    /// <summary>Copia del perfil con lo editado en la pantalla. Solo para las pruebas: no se guarda ni se entrega al controlador.</summary>
    public Profile WorkingProfile()
    {
        var w = TxReadiness_Clone(_p);
        w.Ptt.Method = Method; w.Ptt.SerialPort = SerialSelected ? SerialPort : ""; w.Ptt.Invert = InvertPtt && SerialSelected;
        w.Tx.TxDelayMs = TxDelayMs; w.Tx.TxTailMs = TxTailMs; w.Tx.AudioLevelPercent = TxLevelPercent;
        w.Tx.Safety.MaxTransmitSeconds = MaxTransmitSeconds; w.Tx.Safety.MinSecondsBetweenTransmissions = MinSecondsBetween; w.Tx.Safety.MaxTransmissionsPerHour = MaxTransmissionsPerHour;
        w.Tx.QuietSeconds = QuietSeconds; w.Tx.IgateToRf.Enabled = IgateToRfEnabled; w.Tx.IgateToRf.MaxPerMinute = IgateToRfPerMinute;
        if (_outDev != null) w.Audio.Output = AudioSelection.ToEndpoint(_outDev, AudioDirection.Output, new[] { _outCh });
        else if (_outTouched) w.Audio.Output = new AudioEndpoint();
        return w;
    }
    private static Profile TxReadiness_Clone(Profile p) => ProfileSerializer.Deserialize(ProfileSerializer.Serialize(p)).Profile!;

    private BenchFrame? _lastFrame;
    public BenchFrame? LastFrame => _lastFrame;
    private TxBench NeedBench() => Bench ?? throw new InvalidOperationException("Sin banco de pruebas.");

    /// <summary>Operacion 1: trama + audio AFSK, sin abrir dispositivos.</summary>
    public BenchResult GenerateTest() { var (f, r) = NeedBench().Generate(WorkingProfile()); _lastFrame = f ?? _lastFrame; return r; }
    /// <summary>Operacion 2: el audio de la ultima trama en la salida elegida, sin PTT. Bloquea hasta terminar: el llamador la lanza en su hilo.</summary>
    public BenchResult AudioTest()
    {
        var b = NeedBench(); if (_lastFrame == null || _lastFrame.LevelPercent != TxLevelPercent) { var g = GenerateTest(); if (!g.Ok) return g; }
        var r = b.PlayAudio(WorkingProfile(), _lastFrame!);
        if (r.Ok) _audioOkKey = AudioKey();
        return r;
    }
    // ------------------------------------------------------------------ primera transmision real, manual y supervisada (una autorizacion = una trama)
    /// <summary>Emision manual de UNA trama (null = no disponible en esta pantalla). La crea quien tiene el controlador, el motor y el monitor de canal del motor.</summary>
    public ManualTxTest? ManualTx { get; set; }
    private string? _audioOkKey;
    private string AudioKey() => $"{_outDev?.Id}|{_outCh}|{TxLevelPercent}";

    /// <summary>Condiciones previas de la emision manual que NO dependen del operador en el momento (vacio = todas cumplidas).</summary>
    public IReadOnlyList<string> ManualTxBlockers()
    {
        var l = new List<string>();
        if (ManualTx == null) { l.Add("La emisión manual no está disponible en esta pantalla."); return l; }
        if (HasUnsavedChanges) l.Add("Hay cambios sin guardar: guarde el perfil (y reinicie el motor si cambió el PTT o la salida de audio).");
        if (_outDev == null) l.Add("No hay salida de audio TX elegida.");
        if (!PttParamsUsable) l.Add("El PTT debe ser RTS o DTR con un puerto COM.");
        else
        {
            var pc = PttCheckState();
            if (pc.Kind == PttCheckKind.SerialOk) l.Add("Falta SU confirmación física del PTT: la operación serie ya se completó; marque «He comprobado en el equipo que entró en TX y volvió a RX» (en la pestaña Pruebas, junto a «Activar PTT (sin audio)»). El programa no puede medirlo.");
            else if (pc.Kind != PttCheckKind.UserConfirmed) l.Add("El PTT de esta combinación no está verificado: haga «Activar PTT (sin audio)» en la pestaña Pruebas (puede emitir portadora) y luego marque su confirmación física de que el equipo entra en TX y vuelve a RX.");
        }
        if (_audioOkKey != AudioKey()) l.Add("Falta una «Probar audio (sin PTT)» correcta con esta salida, canal y nivel (pestaña Pruebas).");
        return l;
    }

    /// <summary>Acciona la emision manual: comprueba las condiciones, registra la autorizacion del operador (confirmaciones + indicativo) y envia UNA trama. Cada llamada exige una autorizacion nueva.</summary>
    public ManualTxStatus ManualTransmit(string typedCallsign, bool channelChecked, bool licenseChecked)
    {
        var mt = ManualTx; if (mt == null) return new ManualTxStatus(ManualTxPhase.Refused, "La emisión manual no está disponible en esta pantalla.");
        var blockers = ManualTxBlockers();
        if (blockers.Count > 0) { Bench?.Log.Add(BenchOp.Transmit, false, "Emisión manual rechazada: " + blockers[0]); return new ManualTxStatus(ManualTxPhase.Refused, blockers[0]); }
        var w = WorkingProfile();
        if (!mt.Authorize(typedCallsign, w.Station.FullCallsign, channelChecked, licenseChecked, out var why)) { Bench?.Log.Add(BenchOp.Transmit, false, "Emisión manual rechazada: " + why); return new ManualTxStatus(ManualTxPhase.Refused, why); }
        return mt.Start(w, Env());
    }
    public ManualTxStatus ManualPoll() => ManualTx?.Poll() ?? new ManualTxStatus(ManualTxPhase.Idle, "");
    public ManualTxStatus ManualCancel() => ManualTx?.Cancel("cancelada por el operador") ?? new ManualTxStatus(ManualTxPhase.Idle, "");
    public string WorkingCallsign() => WorkingProfile().Station.FullCallsign;

    /// <summary>Lo que aun falta DEL OPERADOR en este momento para autorizar la emision (casillas e indicativo), en palabras. Vacio = nada. El indicativo debe coincidir EXACTAMENTE con el de la trama (con SSID).</summary>
    public IReadOnlyList<string> ManualOperatorMissing(string typedCallsign, bool channelChecked, bool licenseChecked)
    {
        var l = new List<string>(); string want = WorkingCallsign(), typed = (typedCallsign ?? "").Trim();
        if (!channelChecked) l.Add("Marque la verificación del canal por escucha y observación del receptor.");
        if (!licenseChecked) l.Add("Marque la declaración de licencia vigente.");
        if (typed.Length == 0) l.Add($"Escriba su indicativo completo con SSID: {want}.");
        else if (!string.Equals(typed, want, StringComparison.OrdinalIgnoreCase)) l.Add($"«{typed}» no coincide con el indicativo de la trama: escriba exactamente {want} (con SSID).");
        return l;
    }
    public string ManualChannelText() => ManualTx?.ChannelEvidenceText() ?? "no disponible";
    public string ManualFramePreview() => ManualTx?.BuildFrame(WorkingProfile()) ?? "";

    /// <summary>Operacion 3a: reposo de RTS/DTR.</summary>
    public BenchResult PttRestTest() => NeedBench().PttRest(WorkingProfile());
    /// <summary>Operacion 3b: PTT sin audio durante <paramref name="seconds"/> (acotado). Bloquea hasta terminar o cancelar.</summary>
    public BenchResult PttTest(double seconds) => RunPtt(() => NeedBench().PttPulse(WorkingProfile(), seconds));
    // ------------------------------------------------------------------ verificacion del PTT (por perfil y combinacion metodo + COM + polaridad)
    private bool PttParamsUsable => Method is PttMethod.SerialRts or PttMethod.SerialDtr && SerialPort.Length > 0;
    private string LineName => Method == PttMethod.SerialRts ? "RTS" : "DTR";
    private static string LineOf(string method) => method == nameof(PttMethod.SerialRts) ? "RTS" : method == nameof(PttMethod.SerialDtr) ? "DTR" : method;
    private static string PolText(bool inv) => inv ? "polaridad invertida (activo en nivel bajo)" : "polaridad normal (activo en nivel alto)";
    private static string Local(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    /// <summary>Estado de la verificacion para lo que HAY EN PANTALLA (guardado o no): vale solo para el mismo metodo, puerto y polaridad con que se probo; con otra combinacion es «sin verificar».
    /// «Operacion serie completada» y «confirmado por el usuario» son cosas distintas: el programa NO mide la transmision.</summary>
    public PttCheck PttCheckState(bool testing = false)
    {
        if (testing) return new PttCheck(PttCheckKind.Testing, "Probando…", $"Activando {LineName} en {SerialPort} (como máximo {QuickPttSeconds:0.#} s)…", false, false);
        if (!PttParamsUsable) return new PttCheck(PttCheckKind.Unverified, "Sin verificar", "Elija el método RTS o DTR y un puerto COM para poder probar el PTT.", false, false);
        bool inv = InvertPtt && SerialSelected; string combo = $"{LineName} en {SerialPort}, {PolText(inv)}";
        var rec = Verification?.Load(_p.Id);
        if (rec == null) return new PttCheck(PttCheckKind.Unverified, "Sin verificar", $"Esta combinación ({combo}) aún no se ha probado.", false, false);
        if (!rec.Matches(Method, SerialPort, inv))
            return new PttCheck(PttCheckKind.Unverified, "Sin verificar", $"La verificación anterior era para {LineOf(rec.Method)} en {rec.Port}, {PolText(rec.Invert)}: se invalidó al cambiar la configuración. Pruebe {combo}.", false, false);
        string when = Local(rec.AtUtc);
        switch (rec.Result)
        {
            case "ok":
                if (rec.UserConfirmedUtc is DateTime u)
                    return new PttCheck(PttCheckKind.UserConfirmed, "Funcionamiento físico confirmado por el usuario", $"{combo}. Operación serie completada el {when}; el usuario confirmó el {Local(u)} que el equipo entró en TX y volvió a RX. Lo confirmó el usuario: el programa no mide la transmisión RF.", true, true);
                return new PttCheck(PttCheckKind.SerialOk, "Operación serie completada", $"{combo}. El {when}: {LineName} activado y liberado según el controlador de Windows. Falta la confirmación física del usuario; el programa no mide la transmisión RF.", true, false);
            case "release-unconfirmed":
                return new PttCheck(PttCheckKind.Error, "Liberación NO confirmada", $"{combo}. El {when}: {rec.Detail}", false, false);
            case "interrupted":
                return new PttCheck(PttCheckKind.Warning, "Prueba interrumpida", $"{combo}. El {when}: {rec.Detail}", false, false);
            case "not-activated":
                return new PttCheck(PttCheckKind.Warning, "No se pudo probar", $"{combo}. El {when}: {rec.Detail}", false, false);
            default:
                return new PttCheck(PttCheckKind.Unverified, "Sin verificar", $"Esta combinación ({combo}) aún no se ha probado.", false, false);
        }
    }

    /// <summary>El usuario declara (o retira) que comprobo FISICAMENTE que el equipo entro en TX y volvio a RX con esta combinacion. Solo es posible tras una prueba serie correcta de la MISMA combinacion.
    /// Queda registrado como confirmacion del usuario, nunca como medida del programa.</summary>
    public bool SetPhysicalConfirmation(bool confirmed)
    {
        if (Verification == null || !PttParamsUsable) return false;
        bool inv = InvertPtt && SerialSelected; var rec = Verification.Load(_p.Id);
        if (rec == null || !rec.Matches(Method, SerialPort, inv) || rec.Result != "ok") return false;
        rec.UserConfirmedUtc = confirmed ? DateTime.UtcNow : null;
        bool ok = Verification.Save(_p.Id, rec);
        if (ok) Bench?.Log.Add(BenchOp.PttTest, true, confirmed ? $"El usuario confirma haber comprobado físicamente TX y vuelta a RX ({LineName} en {SerialPort}, {PolText(inv)}). No medido por el programa." : "El usuario retira su confirmación física del PTT.");
        return ok;
    }

    private void RecordPtt(PttOutcome? o)
    {
        if (o == null || Verification == null || o.Kind == PttOutcomeKind.Cancelled) return;            // una prueba cancelada no cambia lo ya verificado
        if (o.Method is not (PttMethod.SerialRts or PttMethod.SerialDtr) || o.Port.Length == 0) return;
        var prev = Verification.Load(_p.Id);
        var rec = new PttVerificationRecord
        {
            Method = o.Method.ToString(), Port = o.Port, Invert = o.Invert, AtUtc = o.At.UtcDateTime, Detail = o.Message,
            Result = o.Kind switch { PttOutcomeKind.Completed => "ok", PttOutcomeKind.NotActivated => "not-activated", PttOutcomeKind.ReleaseUnconfirmed => "release-unconfirmed", _ => "interrupted" },
        };
        if (o.Kind == PttOutcomeKind.Completed && prev != null && prev.Result == "ok" && prev.Matches(o.Method, o.Port, o.Invert)) rec.UserConfirmedUtc = prev.UserConfirmedUtc;   // repetir la misma prueba no borra la confirmacion
        Verification.Save(_p.Id, rec);
    }

    private BenchResult RunPtt(Func<BenchResult> run)
    {
        var before = Bench?.LastPtt; var r = run(); var after = Bench?.LastPtt;
        if (!ReferenceEquals(before, after)) RecordPtt(after);                  // solo si esta prueba se llego a ejecutar (no si se rechazo por otra en curso)
        return r;
    }

    /// <summary>Al guardar el perfil con otro metodo, puerto o polaridad, la verificacion anterior se BORRA.</summary>
    private void InvalidatePttCheckIfChanged()
    {
        if (Verification == null) return;
        var rec = Verification.Load(_p.Id); if (rec != null && !rec.Matches(_p.Ptt.Method, _p.Ptt.SerialPort, _p.Ptt.Invert)) Verification.Clear(_p.Id);
    }

    /// <summary>Duracion de la prueba de PTT breve (1 s) usada por las autopruebas y la verificacion; la pantalla usa la duracion elegida en «Activar PTT (sin audio)».</summary>
    public const double QuickPttSeconds = 1.0;
    /// <summary>Prueba de PTT breve: la MISMA operacion 3b (<see cref="PttTest"/>, con el COM, la linea y la polaridad ACTUALES de la pantalla) fija en 1 s. No es otro mecanismo de control serie.</summary>
    public BenchResult QuickPttTest() => PttTest(QuickPttSeconds);
    /// <summary>Operacion 4: transmitir por radio. SIEMPRE rechazada mientras el canal libre no este validado.</summary>
    public BenchResult TransmitByRadio() => NeedBench().Transmit();
    public void CancelTest() => Bench?.Cancel();

    /// <summary>Registro unificado: operaciones del banco y auditoria del controlador, en orden de tiempo.</summary>
    public IReadOnlyList<string> LogLines()
    {
        var l = new List<(DateTimeOffset At, string Text)>();
        if (Bench != null) foreach (var e in Bench.Log.Entries) l.Add((e.At, $"{e.At.ToLocalTime():HH:mm:ss}  {(e.Ok ? "OK    " : "ERROR ")}{OpName(e.Op)}: {e.Text}"));
        if (_tx != null) foreach (var a in _tx.AuditLog()) l.Add((a.At, $"{a.At.ToLocalTime():HH:mm:ss}  TX    {a.Event}: {a.Detail}"));
        return l.OrderBy(x => x.At).Select(x => x.Text).ToList();
    }

    public static string OpName(BenchOp op) => op switch
    {
        BenchOp.Generate => "Generar trama y audio", BenchOp.AudioTest => "Probar audio", BenchOp.PttRest => "Reposo del PTT", BenchOp.PttTest => "Probar PTT", BenchOp.Transmit => "Transmitir por radio", _ => op.ToString(),
    };

    /// <summary>Quita la CONFIGURACION de TX del perfil guardado y de memoria (tx.enabled, digipetidor, IS→RF y balizas por RF); no exige que el
    /// resto del perfil sea valido. Es distinto de <see cref="DisableTxNow"/>, que bloquea la AUTORIZACION en curso del controlador.
    /// Como cualquier cambio de perfil, invalida la autorizacion vigente (evento <c>ProfileStore.ProfileSaved</c>).</summary>
    public SaveResult RemoveTxFromProfile()
    {
        SaveResult r = _store != null ? _store.DisableTx(_p.Id) : new SaveResult(true, Array.Empty<Issue>());
        if (r.Saved)
        {
            _p.Tx.Enabled = false; _p.Tx.Digipeater.Enabled = false; _p.Tx.IgateToRf.Enabled = false;
            foreach (var b in _p.Station.Beacons.Where(b => b.SendTo != BeaconDestination.AprsIs)) b.Enabled = false;
        }
        return r;
    }
}
