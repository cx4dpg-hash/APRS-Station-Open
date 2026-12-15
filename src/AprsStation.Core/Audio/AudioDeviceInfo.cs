using System.Text.Json;
using System.Text.Json.Serialization;
using AprsStation.Core.Model;

namespace AprsStation.Core.Audio;

[Flags]
public enum AudioDirection { None = 0, Input = 1, Output = 2 }

public enum AudioDeviceState { Active, Disabled, NotPresent, Unplugged, Unknown }

/// <summary>Detectado != comprobado. En esta etapa NINGUN dispositivo se abre, asi que todos quedan en NotProbed: lo que se sabe
/// (nombre, id, canales declarados) viene de metadatos del sistema; lo que el dispositivo realmente permite se comprobara
/// mas adelante, bajo demanda y con confirmacion.</summary>
public enum AudioProbeStatus { NotProbed }

public sealed record AudioDeviceInfo
{
    public AudioApi Api { get; init; }
    /// <summary>Input, Output, o ambos (drivers ASIO).</summary>
    public AudioDirection Direction { get; init; }
    /// <summary>Identificador para guardar en el perfil (AudioEndpoint.DeviceId). WASAPI/WinMM: id del endpoint de Windows
    /// (persistente aunque se renombre o cambie el orden). ASIO: CLSID del driver. Nunca el indice ni solo el nombre si hay alternativa.</summary>
    public string Id { get; init; } = "";
    /// <summary>false si solo se pudo derivar del nombre (puede repetirse o cambiar): hay que avisar al usuario.</summary>
    public bool IdIsStable { get; init; } = true;
    public string Name { get; init; } = "";
    /// <summary>Canales declarados por el sistema (WASAPI: formato de mezcla). null = desconocido sin abrir el dispositivo.</summary>
    public int? Channels { get; init; }
    public int? DefaultSampleRate { get; init; }
    public AudioDeviceState State { get; init; } = AudioDeviceState.Active;
    public bool IsDefault { get; init; }
    /// <summary>Nombre WinMM equivalente (truncado a 31 caracteres): es el que Dire Wolf necesita para TX/RX por WinMM.</summary>
    public string? WinMmName { get; init; }
    /// <summary>Indice WinMM en este momento. VOLATIL: solo informativo, nunca se guarda.</summary>
    public int? WinMmIndex { get; init; }
    /// <summary>Soporte del MOTOR para esta API segun AudioCapabilities (no de este dispositivo). null = direccion no aplicable.</summary>
    public SupportLevel? RxSupport { get; init; }
    public SupportLevel? TxSupport { get; init; }
    public AudioProbeStatus Probe { get; init; } = AudioProbeStatus.NotProbed;
    public string? Note { get; init; }

    public bool Has(AudioDirection d) => (Direction & d) == d;
}

/// <summary>Fotografia del sistema en un instante. Se puede serializar para soporte tecnico.</summary>
public sealed class AudioInventory
{
    public DateTime TakenAtUtc { get; init; } = DateTime.UtcNow;
    public List<AudioDeviceInfo> Devices { get; init; } = new();
    public List<string> Warnings { get; init; } = new();

    public IEnumerable<AudioDeviceInfo> Inputs => Devices.Where(d => d.Has(AudioDirection.Input));
    public IEnumerable<AudioDeviceInfo> Outputs => Devices.Where(d => d.Has(AudioDirection.Output));

    /// <summary>Une los resultados de varios enumeradores: un fallo de uno se registra como aviso y no impide los demas;
    /// quita duplicados; anota capacidades del motor y vincula cada endpoint WASAPI con su equivalente WinMM.</summary>
    public static AudioInventory Capture(IEnumerable<IAudioDeviceEnumerator> enumerators)
    {
        var inv = new AudioInventory();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in enumerators)
        {
            try
            {
                foreach (var d in e.ListInputs().Concat(e.ListOutputs()))
                    if (seen.Add($"{d.Api}|{(int)d.Direction}|{d.Id}")) inv.Devices.Add(Annotate(d));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                inv.Warnings.Add($"{e.Api}: no se pudo enumerar ({ex.GetType().Name}: {ex.Message})");
            }
        }
        // Vinculo WASAPI <-> WinMM por id de endpoint (los WinMM sin vinculo conservan su nombre, con IdIsStable = false).
        for (int i = 0; i < inv.Devices.Count; i++)
        {
            var d = inv.Devices[i];
            if (d.Api != AudioApi.Wasapi) continue;
            var wm = inv.Devices.FirstOrDefault(x => x.Api == AudioApi.WinMM && x.Direction == d.Direction && string.Equals(x.Id, d.Id, StringComparison.OrdinalIgnoreCase));
            if (wm != null) inv.Devices[i] = d with { WinMmName = wm.Name, WinMmIndex = wm.WinMmIndex };
        }
        return inv;
    }

    private static AudioDeviceInfo Annotate(AudioDeviceInfo d)
    {
        var cap = AudioCapabilities.Get(d.Api);
        return d with
        {
            RxSupport = d.Has(AudioDirection.Input) ? cap.Rx : null,
            TxSupport = d.Has(AudioDirection.Output) ? cap.Tx : null,
            WinMmName = d.Api == AudioApi.WinMM ? d.Name : d.WinMmName,
        };
    }

    /// <summary>Equivalente WinMM de un dispositivo (para TX con Dire Wolf), o null si no hay vinculo seguro.</summary>
    public AudioDeviceInfo? WinMmFor(AudioDeviceInfo d)
    {
        if (d.Api == AudioApi.WinMM) return d;
        if (d.Api != AudioApi.Wasapi) return null;
        if (!d.IdIsStable) return null;
        // UNA sola coincidencia con id de endpoint estable: si hay varias (o ninguna) no hay vinculo seguro y no se elige «la primera»
        var m = Devices.Where(x => x.Api == AudioApi.WinMM && x.Direction == d.Direction && x.IdIsStable && string.Equals(x.Id, d.Id, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return m.Count == 1 ? m[0] : null;
    }

    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Opts) + "\n";
}
