using System.Net;

namespace AprsStation.Core.Safety;

/// <summary>Se lanza cuando un camino de prueba intenta usar un recurso real (red, serie, audio, proceso de radio, datos de produccion).</summary>
public sealed class IsolationException : InvalidOperationException
{
    public IsolationException(string what) : base("Aislamiento de pruebas: operacion bloqueada (" + what + ").") { }
}

/// <summary>Guardia tecnica de aislamiento (directiva permanente, docs/DESARROLLO.md).
/// Activa = el proceso es de prueba. Entonces SOLO se permite red de este mismo equipo (loopback) y datos fuera de la carpeta de produccion; puertos serie/PTT,
/// audio de salida y procesos de radio quedan bloqueados. Es ESTRICTA (fail-closed): cualquier indicio de prueba la activa y nada la desactiva dentro del
/// proceso; la variable se hereda por los procesos hijos.</summary>
public static class Isolation
{
    public const string EnvVar = "APRSSTATION_ISOLATED";
    private static volatile bool _active;

    public static bool Active => _active || Environment.GetEnvironmentVariable(EnvVar) == "1";

    /// <summary>Activa el aislamiento para este proceso y sus hijos. No existe la operacion inversa.</summary>
    public static void Enter() { _active = true; Environment.SetEnvironmentVariable(EnvVar, "1"); }

    /// <summary>Lo llama Main() antes de crear nada: autopruebas, instancia de prueba (APRSSTATION_INSTANCE) o carpeta propia (APRSSTATION_HOME / --home).</summary>
    public static void EnterIfTestContext(bool selfTest, string? instance, string? home)
    {
        if (selfTest || !string.IsNullOrEmpty(instance) || !string.IsNullOrWhiteSpace(home) || Environment.GetEnvironmentVariable(EnvVar) == "1") Enter();
    }

    public static string ProductionRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AprsStation1");

    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var h = host.Trim().TrimStart('[').TrimEnd(']');
        if (string.Equals(h, "localhost", StringComparison.OrdinalIgnoreCase) || h.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return IPAddress.TryParse(h, out var ip) && IPAddress.IsLoopback(ip);       // jamas se resuelve un nombre por DNS para decidir
    }

    /// <summary>Red: si esta activo, solo loopback. Se llama ANTES de crear el socket o resolver nombres.</summary>
    public static void RequireNetwork(string? host, string what)
    {
        if (Active && !IsLoopbackHost(host)) throw new IsolationException(what + " hacia '" + host + "'");
    }

    public static void RequireNetwork(Uri? uri, string what) => RequireNetwork(uri?.Host, what);

    /// <summary>Dispositivos reales (puerto serie / PTT / GPS, salida de audio, procesos de radio).</summary>
    public static void RequireNoDevice(string what) { if (Active) throw new IsolationException(what); }

    /// <summary>Dire Wolf solo se admite en aislamiento si su configuracion es de RECEPCION desde un origen que no es un dispositivo real (UDP o entrada estandar), con salida «null» y sin ninguna linea PTT
    /// (el generador de configuracion ya garantiza lo ultimo). Cualquier otra cosa (un dispositivo de captura con nombre, un PTT) se bloquea.</summary>
    public static bool IsReceiveOnlyDirewolfConf(string conf)
    {
        bool adev = false;
        foreach (var raw in conf.Split('\n'))
        {
            var l = raw.Trim(); if (l.Length == 0 || l[0] == '#') continue;
            var w = l.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries); if (w.Length == 0) continue;
            var k = w[0].ToUpperInvariant();
            if (k == "PTT" || k == "TTYC" || k == "DTMF") return false;
            if (k == "ADEVICE") { if (adev || w.Length < 3) return false; adev = true; var inp = w[1]; if (!(inp.StartsWith("UDP:", StringComparison.OrdinalIgnoreCase) || inp.Equals("stdin", StringComparison.OrdinalIgnoreCase)) || !w[2].Equals("null", StringComparison.OrdinalIgnoreCase)) return false; }
        }
        return adev;
    }

    /// <summary>Datos: en aislamiento, la carpeta de produccion no se abre ni para leer.</summary>
    public static void RequireNotProduction(string path)
    {
        if (!Active) return;
        var full = Path.GetFullPath(path).TrimEnd('\\', '/');
        var prod = ProductionRoot;
        if (string.Equals(full, prod, StringComparison.OrdinalIgnoreCase) || full.StartsWith(prod + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IsolationException("datos de produccion: " + full);
    }

    /// <summary>Capa HTTP: valida el destino de CADA solicitud antes de abrir una conexion.</summary>
    public sealed class Handler : DelegatingHandler
    {
        public Handler(HttpMessageHandler inner) : base(inner) { }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            try { RequireNetwork(request.RequestUri, "HTTP"); } catch (IsolationException e) { return Task.FromException<HttpResponseMessage>(e); }
            return base.SendAsync(request, ct);
        }
    }

    /// <summary>Envuelve un manejador HTTP: sin aislamiento lo devuelve tal cual.</summary>
    public static HttpMessageHandler Wrap(HttpMessageHandler inner) => Active ? new Handler(inner) : inner;
}
