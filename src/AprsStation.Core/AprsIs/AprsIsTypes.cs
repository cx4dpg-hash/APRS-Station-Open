using System.Text.RegularExpressions;
using AprsStation.Core.Storage;

namespace AprsStation.Core.AprsIs;

/// <summary>Estado de la conexion. «Connected» = sesion iniciada y VERIFICADA (se puede enviar). «ReadOnly» = el servidor acepto la sesion sin verificar (passcode -1 o
/// incorrecto): se recibe, no se envia. «Backoff» = esperando para reintentar. «Failed» = no se reintenta (p. ej. host remoto no permitido).</summary>
public enum AprsIsState { Stopped, Connecting, LoggingIn, Connected, ReadOnly, Backoff, Failed, Stopping }

public enum AprsIsLogin { None, Verified, Unverified }

/// <summary>Destino y filtro: NADA secreto. El passcode se obtiene aparte, en cada intento de conexion, de un <see cref="ISecretProvider"/>.</summary>
public sealed record AprsIsEndpoint(string Host, int Port, string LoginCallsign, string StationCallsign, string Filter);

public sealed record AprsIsOptions
{
    public string Version { get; init; } = "APRSStation 2.0";
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan LoginTimeout { get; init; } = TimeSpan.FromSeconds(15);
    /// <summary>Sin ningun dato del servidor (los servidores envian un comentario cada ~20 s) durante este tiempo, se reconecta.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(90);
    /// <summary>Si no se ha escrito nada en este tiempo se envia un comentario «#» para mantener la sesion.</summary>
    public TimeSpan KeepAlive { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>Espera antes del primer reintento; se multiplica por <see cref="BackoffFactor"/> hasta <see cref="BackoffMax"/>.</summary>
    public TimeSpan BackoffInitial { get; init; } = TimeSpan.FromSeconds(5);
    public double BackoffFactor { get; init; } = 2;
    public TimeSpan BackoffMax { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>Fraccion de aleatoriedad (±) de la espera, para que muchos clientes no reconecten a la vez. 0 = determinista.</summary>
    public double JitterFraction { get; init; } = 0.2;
    /// <summary>La cuenta de reintentos solo se reinicia si la conexion duro al menos esto (evita reconexiones en bucle).</summary>
    public TimeSpan StableAfter { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>Lineas pendientes de escribir (se aceptan tambien durante una reconexion corta). Si se llena, se rechazan nuevas.</summary>
    public int QueueLimit { get; init; } = 20;
    /// <summary>Una linea que lleva en cola mas que esto se descarta: tras reconectar no se envia informacion vieja.</summary>
    public TimeSpan QueueTtl { get; init; } = TimeSpan.FromSeconds(30);
    public int MaxLinesPerWindow { get; init; } = 20;
    /// <summary>Reenvio RF→IS (canal propio, separado del de lineas propias): cola, caducidad y limite por ventana.</summary>
    public int GateQueueLimit { get; init; } = 50;
    public TimeSpan GateQueueTtl { get; init; } = TimeSpan.FromSeconds(15);
    public int GateMaxLinesPerWindow { get; init; } = 120;
    public TimeSpan RateWindow { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>Una linea identica a otra enviada hace menos de esto se descarta (doble envio accidental).</summary>
    public TimeSpan DuplicateSuppress { get; init; } = TimeSpan.FromSeconds(55);
    /// <summary>false: solo bucle local. La conexion a Internet exige activarlo expresamente (etapa posterior).</summary>
    public bool AllowRemoteHosts { get; init; } = false;

    public string? Validate()
    {
        if (ConnectTimeout <= TimeSpan.Zero || LoginTimeout <= TimeSpan.Zero || IdleTimeout <= TimeSpan.Zero || KeepAlive <= TimeSpan.Zero) return "Tiempos invalidos.";
        if (BackoffInitial <= TimeSpan.Zero || BackoffMax < BackoffInitial || BackoffFactor < 1) return "Parametros de espera progresiva invalidos.";
        if (JitterFraction < 0 || JitterFraction > 0.5) return "JitterFraction fuera de 0-0,5.";
        if (QueueLimit < 1 || MaxLinesPerWindow < 1) return "Limites invalidos.";
        return null;
    }

    /// <summary>Espera antes del reintento numero <paramref name="attempt"/> (1 = primero): inicial × factor^(n−1), con tope y variacion ±jitter (<paramref name="random01"/> en 0..1).</summary>
    public TimeSpan Backoff(int attempt, double random01 = 0.5)
    {
        double s = BackoffInitial.TotalSeconds * Math.Pow(BackoffFactor, Math.Max(0, attempt - 1));
        s = Math.Min(s, BackoffMax.TotalSeconds);
        s *= 1 + JitterFraction * (random01 * 2 - 1);
        return TimeSpan.FromSeconds(Math.Max(0.001, s));
    }
}

public sealed record AprsIsStatus(AprsIsState State, string Server, AprsIsLogin Login, string? ServerName, DateTimeOffset? ConnectedSince, int Attempt, DateTimeOffset? NextAttemptAt,
                                  int Queued, long Sent, long Received, long Expired, long Refused, long Duplicates, long Connections, string? LastError,
                                  long GatedSent = 0, long GateRefused = 0, int GateQueued = 0, string Filter = "");

public sealed record AprsIsEvent(DateTimeOffset At, string Level, string Text);

/// <summary>Un paquete recibido del servidor, interpretado: «ORIGEN&gt;DESTINO,RUTA:informacion».</summary>
public sealed record AprsIsPacket(string Raw, string Source, string Destination, IReadOnlyList<string> Path, string Info, DateTimeOffset At)
{
    public static AprsIsPacket? TryParse(string? raw, DateTimeOffset at)
    {
        if (string.IsNullOrEmpty(raw) || raw[0] == '#') return null;
        int gt = raw.IndexOf('>'), colon = raw.IndexOf(':');
        if (gt <= 0 || colon < gt || colon == raw.Length - 1) return null;
        var path = raw.Substring(gt + 1, colon - gt - 1).Split(',');
        return new AprsIsPacket(raw, raw.Substring(0, gt), path[0], path.Skip(1).ToList(), raw.Substring(colon + 1), at);
    }
}

/// <summary>Origen de secretos por NOMBRE (el perfil solo guarda <c>SecretRef</c>). Nunca devuelve ni registra el valor fuera de quien lo pide.</summary>
public interface ISecretProvider { string? Get(string name); }

public sealed class InMemorySecretProvider : ISecretProvider
{
    private readonly Dictionary<string, string> _d = new(StringComparer.Ordinal);
    public InMemorySecretProvider Set(string name, string value) { _d[name] = value; return this; }
    public string? Get(string name) => _d.TryGetValue(name, out var v) ? v : null;
    public override string ToString() => "InMemorySecretProvider(" + _d.Count + " secretos)";
}

/// <summary>Lee <c>&lt;secrets&gt;\NOMBRE.txt</c> de la carpeta de secretos de la aplicacion (fuera del repositorio y de los perfiles). El cifrado (DPAPI) y las ACL siguen pendientes.</summary>
public sealed class FileSecretProvider : ISecretProvider
{
    private static readonly Regex NameRx = new("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.Compiled);
    private readonly AppPaths _paths;
    public FileSecretProvider(AppPaths paths) { _paths = paths; }
    public string? Get(string name)
    {
        if (!NameRx.IsMatch(name ?? "") || name!.Contains("..")) return null;                 // sin rutas ni recorridos de carpeta
        var f = Path.Combine(_paths.SecretsDir, name + ".txt");
        try { return File.Exists(f) ? File.ReadAllText(f).Trim() : null; } catch (IOException) { return null; } catch (UnauthorizedAccessException) { return null; }
    }
    public override string ToString() => "FileSecretProvider";
}
