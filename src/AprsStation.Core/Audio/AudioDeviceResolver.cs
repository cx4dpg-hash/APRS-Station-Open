using AprsStation.Core.Model;

namespace AprsStation.Core.Audio;

public enum ResolveStatus
{
    /// <summary>El extremo no es un dispositivo (UDP, stdin, ninguno).</summary>
    NotApplicable,
    /// <summary>Coincide por id estable.</summary>
    Found,
    /// <summary>No hay id (o ya no coincide) pero el nombre identifica un unico dispositivo: usable, pero conviene volver a elegirlo.</summary>
    FoundByNameOnly,
    /// <summary>Varios dispositivos con ese nombre y sin id que los distinga: NO se elige ninguno.</summary>
    Ambiguous,
    Missing,
    /// <summary>Existe pero no se puede usar (desactivado, desconectado, canal fuera de rango...).</summary>
    Unusable,
}

public sealed record ResolveResult(ResolveStatus Status, AudioDeviceInfo? Device, string Message)
{
    public bool IsUsable => Status is ResolveStatus.Found or ResolveStatus.FoundByNameOnly or ResolveStatus.NotApplicable;
}

/// <summary>Convierte la referencia guardada en el perfil (AudioEndpoint) en un dispositivo real del inventario actual.
/// Prioriza el id; el nombre solo se acepta si es inequivoco, y se avisa. Nunca usa indices.</summary>
public static class AudioDeviceResolver
{
    public static ResolveResult Resolve(AudioEndpoint ep, AudioDirection direction, AudioInventory inv)
    {
        if (ep.Api is AudioApi.None or AudioApi.Udp or AudioApi.Stdin)
            return new ResolveResult(ResolveStatus.NotApplicable, null, "No es un dispositivo de audio.");

        var cands = inv.Devices.Where(d => d.Api == ep.Api && d.Has(direction)).ToList();

        AudioDeviceInfo? dev = null; ResolveStatus st = ResolveStatus.Missing;
        if (!string.IsNullOrWhiteSpace(ep.DeviceId))
        {
            var byId = cands.Where(d => string.Equals(d.Id, ep.DeviceId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byId.Count == 1) { dev = byId[0]; st = ResolveStatus.Found; }
            else if (byId.Count > 1) return new ResolveResult(ResolveStatus.Ambiguous, null, "El id coincide con varios dispositivos.");
        }
        if (dev == null && !string.IsNullOrWhiteSpace(ep.DeviceName))
        {
            var byName = cands.Where(d => NameEq(ep.Api, d.Name, ep.DeviceName)).ToList();
            if (byName.Count == 1) { dev = byName[0]; st = ResolveStatus.FoundByNameOnly; }
            else if (byName.Count > 1) return new ResolveResult(ResolveStatus.Ambiguous, null, $"Hay {byName.Count} dispositivos llamados '{ep.DeviceName}' y el perfil no tiene un id que los distinga: vuelva a elegir el dispositivo.");
        }
        if (dev == null) return new ResolveResult(ResolveStatus.Missing, null, "El dispositivo no esta presente en el sistema.");

        if (dev.State != AudioDeviceState.Active && dev.Api != AudioApi.Asio)
            return new ResolveResult(ResolveStatus.Unusable, dev, $"El dispositivo esta {dev.State}.");
        if (dev.Channels is int n && ep.Channels.Any(c => c >= n))
            return new ResolveResult(ResolveStatus.Unusable, dev, $"El canal elegido no existe: el dispositivo declara {n} canales.");

        return st == ResolveStatus.Found
            ? new ResolveResult(st, dev, "Dispositivo encontrado por id.")
            : new ResolveResult(st, dev, "Encontrado solo por nombre: guarde de nuevo la seleccion para fijar su id.");
    }

    // WinMM trunca a 31 caracteres: se compara con el nombre ya truncado.
    private static bool NameEq(AudioApi api, string deviceName, string wanted)
    {
        if (api == AudioApi.WinMM && wanted.Length > 31) wanted = wanted.Substring(0, 31);
        return string.Equals(deviceName, wanted, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Seleccion INDEPENDIENTE de entrada (RX) y salida (TX): cada metodo toca solo su extremo del perfil.
/// No abre nada ni valida TX (eso lo hace ProfileValidator al guardar).</summary>
public static class AudioSelection
{
    public static AudioEndpoint ToEndpoint(AudioDeviceInfo d, AudioDirection direction, IEnumerable<int>? channels = null, int bufferSize = 0)
    {
        if (direction != AudioDirection.Input && direction != AudioDirection.Output) throw new ArgumentException("Indique Input u Output.", nameof(direction));
        if (!d.Has(direction)) throw new InvalidOperationException($"El dispositivo '{d.Name}' no ofrece {direction}.");
        if (d.State != AudioDeviceState.Active && d.Api != AudioApi.Asio) throw new InvalidOperationException($"El dispositivo '{d.Name}' no esta activo ({d.State}).");
        return new AudioEndpoint
        {
            Api = d.Api,
            DeviceId = d.Id,
            DeviceName = d.Name,
            Channels = (channels ?? new[] { 0 }).ToList(),
            SampleRate = d.DefaultSampleRate is int r && r >= 8000 ? r : 48000,
            BufferSize = bufferSize,
        };
    }

    public static void SetInput(Profile p, AudioDeviceInfo d, IEnumerable<int>? channels = null) =>
        p.Audio.Input = ToEndpoint(d, AudioDirection.Input, channels);

    public static void SetOutput(Profile p, AudioDeviceInfo d, IEnumerable<int>? channels = null) =>
        p.Audio.Output = ToEndpoint(d, AudioDirection.Output, channels);
}
