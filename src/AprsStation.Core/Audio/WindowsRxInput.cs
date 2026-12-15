using AprsStation.Core.Generation;
using AprsStation.Core.Model;
using AprsStation.Core.Storage;

namespace AprsStation.Core.Audio;

/// <summary>Resultado de preparar la entrada de audio de Windows para el motor: el perfil efectivo (copia en memoria, NUNCA se guarda) o el motivo por el que no se puede usar.</summary>
public sealed record RxInputPlan(Profile Profile, string? Error, string Description, int? WinMmIndex = null, int DeviceChannels = 1, int Channel = 0);

/// <summary>Entrada de audio de Windows (WinMM / WASAPI) para RX. La aplicacion captura el dispositivo, toma el canal elegido y se lo entrega a Dire Wolf por UDP local (como el puente ASIO). El motor solo arranca si puede
/// garantizar que abre el dispositivo elegido; ante la menor duda se RECHAZA, nunca se adivina:
/// <list type="bullet">
/// <item>solo se acepta una selección resuelta por <b>id</b> (no «solo por nombre») y con id de endpoint estable; WinMM sin id (identidad por nombre/orden) se rechaza;</item>
/// <item>WASAPI → WinMM: mismo id de endpoint (Windows lo garantiza: <c>DRV_QUERYFUNCTIONINSTANCEID</c> devuelve el id del endpoint, el mismo de <c>IMMDevice::GetId</c>), con UNA sola coincidencia y nombres coherentes
/// (uno prefijo del otro; WinMM trunca a 31 caracteres);</item>
/// <item>canales: dispositivos de 1 o 2 canales, con elección del canal (en uno estereo se abren los dos y se usa el elegido); mas de 2 canales se rechaza (use ASIO).</item>
/// </list>
/// Solo consulta el inventario ya enumerado: no abre ningún dispositivo. ASIO, UDP y stdin quedan intactos (se devuelve el mismo perfil).</summary>
public static class WindowsRxInput
{
    public static RxInputPlan Plan(Profile p, AudioInventory inv)
    {
        var ep = p.Audio.Input;
        if (ep.Api is not (AudioApi.WinMM or AudioApi.Wasapi)) return new RxInputPlan(p, null, "");
        string what = $"Entrada {ep.Api} «{ep.DeviceName}»";
        var r = AudioDeviceResolver.Resolve(ep, AudioDirection.Input, inv);
        if (!r.IsUsable || r.Device == null) return Refuse(p, $"{what}: {r.Message} Elija el dispositivo con Configuración › Radio y audio.");
        if (r.Status != ResolveStatus.Found) return Refuse(p, $"{what}: el dispositivo solo se identificó por su nombre, no por su id. Para no abrir uno distinto del elegido, vuelva a seleccionarlo en Configuración › Radio y audio (se guarda su id).");
        var dev = r.Device;
        if (!dev.IdIsStable) return Refuse(p, $"{what}: Windows no da un id de endpoint para este dispositivo; solo se distingue por nombre u orden y eso puede cambiar. Use ASIO u otro dispositivo.");

        AudioDeviceInfo wm;
        if (dev.Api == AudioApi.WinMM) wm = dev;
        else
        {
            var cand = inv.WinMmFor(dev);
            if (cand == null) return Refuse(p, $"{what}: no tiene una única entrada WinMM con el mismo id de endpoint (Dire Wolf solo captura por WinMM). Elija su entrada WinMM o ASIO con Configuración › Radio y audio.");
            if (!NamesCoherent(dev.Name, cand.Name)) return Refuse(p, $"{what}: el id coincide con la entrada WinMM «{cand.Name}» pero los nombres no son coherentes; no se asume que sea el mismo dispositivo.");
            wm = cand;
        }
        if (!wm.IdIsStable) return Refuse(p, $"La entrada WinMM «{wm.Name}» no tiene id de endpoint: no se puede garantizar que sea la elegida.");
        if (wm.State != AudioDeviceState.Active) return Refuse(p, $"La entrada WinMM «{wm.Name}» está {wm.State}.");

        int n = dev.Channels ?? wm.Channels ?? 2; int ch = ep.Channels.Count == 0 ? 0 : ep.Channels[0];
        if (n > 2) return Refuse(p, $"{what} tiene {n} canales: con WinMM/WASAPI se admiten hasta 2. Use ASIO para elegir un canal.");
        if (ep.Channels.Count > 1 || ch < 0 || ch >= n) return Refuse(p, $"{what}: el canal {ch + 1} no existe en un dispositivo de {n} {(n == 1 ? "canal" : "canales")} (la recepción usa exactamente uno).");

        var copy = ProfileSerializer.Deserialize(ProfileSerializer.Serialize(p)).Profile!;
        copy.Audio.Input = new AudioEndpoint { Api = AudioApi.WinMM, DeviceId = wm.Id, DeviceName = wm.Name, Channels = new List<int> { ch }, SampleRate = 48000, BufferSize = ep.BufferSize };
        string d = (dev.Api == AudioApi.Wasapi ? $"Entrada «{wm.Name}» (WinMM, mismo id que «{dev.Name}» WASAPI)" : $"Entrada «{wm.Name}» (WinMM)") + (n == 2 ? $" · canal {ch + 1} de 2" : " · canal único");
        return new RxInputPlan(copy, null, d, wm.WinMmIndex, n, ch);
    }

    /// <summary>Los nombres de un mismo endpoint coinciden (WinMM trunca a 31 caracteres): uno es prefijo del otro, sin distinguir mayúsculas.</summary>
    internal static bool NamesCoherent(string a, string b) => a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase);

    private static RxInputPlan Refuse(Profile p, string why) => new(p, why, "");
}
