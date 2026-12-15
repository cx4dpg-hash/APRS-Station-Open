using AprsStation.Core.Model;

namespace AprsStation.Runtime;

/// <summary>Detecta, SIN actuar, que el iGate de produccion este usando lo mismo que 1.0 abriria de verdad: el driver ASIO real o la sesion APRS-IS real con el mismo indicativo.
/// Solo mira si existe el cerrojo del motor de produccion; nunca lo detiene ni lo modifica. Con audio simulado (reproduccion, sustituto) y servidores locales no hay conflicto.</summary>
internal static class Conflict
{
    private const string ProductionEngineMutex = @"Local\AprsStationIgateEngine";     // nombre del cerrojo del motor del iGate (solo lectura)

    public static string? Check(Profile p, RxOptions o, bool kiss = false)
    {
        bool realAsio = !kiss && p.Audio.Input.Api == AudioApi.Asio && o.BridgeReplay == null && !(o.BridgeExe ?? "").EndsWith(".py", StringComparison.OrdinalIgnoreCase);
        bool realIs = p.AprsIs.Enabled && !IsLoopback(p.AprsIs.Host);
        if (!realAsio && !realIs) return null;
        bool running = false;
        try { if (Mutex.TryOpenExisting(ProductionEngineMutex, out var m)) { m.Dispose(); running = true; } } catch (Exception e) when (e is UnauthorizedAccessException or IOException) { running = true; }
        if (!running) return null;
        var what = realAsio && realIs ? "el driver ASIO y la sesión APRS-IS" : realAsio ? "el driver ASIO" : "la sesión APRS-IS del mismo indicativo";
        return $"El iGate de producción está en marcha y usa {what}. APRS Station 2.0 no lo detiene: deténgalo desde su propio programa y vuelva a iniciar, o cambie la configuración de este perfil.";
    }

    private static bool IsLoopback(string host) => host is "127.0.0.1" or "localhost" or "::1";
}
