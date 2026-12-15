using AprsStation.Core.Audio;
using AprsStation.Core.Model;
using AprsStation.Core.Radio;
using AprsStation.Core.Storage;
using AprsStation.Core.Validation;

namespace AprsStation.Core.Tx;

/// <summary>Estado del equipo que hace falta para decidir si se puede transmitir. Si un dato falta (null) NO se verifica y por tanto se rechaza:
/// ante la duda, TX no se prepara.</summary>
public sealed record TxEnvironment(AudioInventory? Audio, IReadOnlyList<ComPortInfo>? Ports);

/// <summary>Requisitos para PREPARAR TX. Reutiliza ProfileValidator evaluando el perfil como si TX estuviera habilitado, y añade lo que solo se
/// conoce en tiempo de ejecucion (dispositivo de audio y puerto COM presentes).</summary>
public static class TxReadiness
{
    /// <summary>Modalidades que pueden transmitir.</summary>
    public static readonly StationRole[] TxRoles = { StationRole.BidirectionalStation, StationRole.Igate, StationRole.Digipeater, StationRole.Tracker };

    public static IReadOnlyList<Issue> Evaluate(Profile p, TxEnvironment env)
    {
        var issues = new List<Issue>();
        if (!p.Tx.Enabled) issues.Add(new Issue(Severity.Error, "tx.enabled", "tx-config", "La configuración de TX no está activada en el perfil (tx.enabled)."));
        var copy = Clone(p); copy.Tx.Enabled = true;
        issues.AddRange(ProfileValidator.Validate(copy).Errors);
        if (!TxRoles.Contains(p.Role)) issues.Add(new Issue(Severity.Error, "role", "tx-mode", $"La modalidad «{p.Role}» no es compatible con TX."));
        issues.AddRange(CheckDevices(p, env));
        return issues.DistinctBy(i => (i.Path, i.Code)).ToList();
    }

    /// <summary>Presencia de la salida de audio y del puerto del PTT. Se vuelve a llamar durante la operacion para detectar su perdida.</summary>
    public static IReadOnlyList<Issue> CheckDevices(Profile p, TxEnvironment env)
    {
        var issues = new List<Issue>();
        if (env.Audio == null) issues.Add(new Issue(Severity.Error, "audio.output", "audio-unverified", "No se pudo verificar la salida de audio (sin inventario)."));
        else
        {
            var r = AudioDeviceResolver.Resolve(p.Audio.Output, AudioDirection.Output, env.Audio);
            if (r.Status == ResolveStatus.NotApplicable) issues.Add(new Issue(Severity.Error, "audio.output", "audio-device", "La salida de audio TX debe ser un dispositivo (WinMM)."));
            else if (!r.IsUsable) issues.Add(new Issue(Severity.Error, "audio.output", "audio-unavailable", "Salida de audio no disponible: " + r.Message));
            else if (r.Status == ResolveStatus.FoundByNameOnly) issues.Add(new Issue(Severity.Error, "audio.output", "audio-by-name", "La salida de audio solo se identifica por nombre: vuelva a elegirla para fijar su id."));
        }
        var info = PttCapabilities.Get(p.Ptt.Method);
        if (!info.Selectable || p.Ptt.Method == PttMethod.None) issues.Add(new Issue(Severity.Error, "ptt.method", "ptt", $"Método de PTT no válido para transmitir: {info.Label}."));
        else if (info.NeedsSerialPort)
        {
            if (env.Ports == null) issues.Add(new Issue(Severity.Error, "ptt.serialPort", "ports-unverified", "No se pudo verificar el puerto del PTT (sin lista de puertos)."));
            else if (!env.Ports.Any(x => string.Equals(x.Name, p.Ptt.SerialPort, StringComparison.OrdinalIgnoreCase)))
                issues.Add(new Issue(Severity.Error, "ptt.serialPort", "port-unavailable", $"El puerto {p.Ptt.SerialPort} del PTT no está presente."));
        }
        return issues;
    }

    internal static Profile Clone(Profile p) => ProfileSerializer.Deserialize(ProfileSerializer.Serialize(p)).Profile!;
}
