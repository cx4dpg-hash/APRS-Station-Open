using System.Globalization;
using System.Text;
using AprsStation.Core.Model;
using AprsStation.Core.Storage;
using AprsStation.Core.Validation;

namespace AprsStation.Core.Generation;

/// <summary>Puertos ya resueltos al arrancar (el perfil puede pedir 0 = automatico). <see cref="Kiss"/> se conserva por compatibilidad pero
/// el generador NO lo usa: Dire Wolf se lanza sin KISS ni AGW.</summary>
public sealed record ResolvedPorts(int AudioUdp, int Kiss);

/// <summary>Genera la configuracion de Dire Wolf A PARTIR del perfil. El resultado es un archivo desechable (carpeta generated\),
/// nunca se edita a mano y NUNCA contiene el passcode: usa el marcador @PASSCODE@ que el lanzador sustituye en memoria/archivo temporal.
///
/// <b>Dire Wolf se usa EXCLUSIVAMENTE para recepcion.</b> Decision de arquitectura (ver docs/ARQUITECTURA.md): la transmision la realiza la
/// aplicacion (gen_packets + audio + PTT propios) siempre bajo <c>TxController</c>. Por eso esta clase, con CUALQUIER perfil:
/// <list type="bullet">
/// <item>no escribe PTT, TXDELAY ni TXTAIL, ni nombra una salida de audio real;</item>
/// <item>no escribe KISSPORT ni AGWPORT (<c>AGWPORT 0</c>, <c>KISSPORT 0</c>): Dire Wolf no tiene ninguna via por la que recibir una trama que transmitir;</item>
/// <item>no escribe directivas que transmiten solas (PBEACON hacia RF, DIGIPEAT, CDIGIPEAT, IGTXVIA, TTxx...): solo balizas hacia APRS-IS.</item>
/// </list>
/// El «null» de ADEVICE NO desactiva la salida: en Windows Dire Wolf abre igualmente el dispositivo de salida predeterminado
/// (<c>audio_win.c</c>: <c>waveOutOpen</c> con WAVE_MAPPER). La garantia es la AUSENCIA de disparadores y de PTT, no la ausencia de dispositivo.</summary>
public static class DirewolfConfigGenerator
{
    public const string PasscodePlaceholder = "@PASSCODE@";

    /// <param name="appSendsAprsIsBeacons">true: las balizas hacia APRS-IS las envia la aplicacion por su propio cliente (<c>AprsIsClient</c>) y NO se escriben
    /// <c>PBEACON sendto=IG</c> en la configuracion de Dire Wolf: evita que la misma baliza salga dos veces (por Dire Wolf y por la aplicacion).</param>
    /// <param name="appOwnsAprsIsConnection">true: la aplicacion es la UNICA duena de la conexion con APRS-IS (<c>AprsIsClient</c>); Dire Wolf no abre la suya (sin <c>IGSERVER</c>/<c>IGLOGIN</c>)
    /// y por tanto no se generan balizas hacia APRS-IS. Evita dos conexiones/inicios de sesion con el mismo indicativo. Consecuencia: el reenvio RF→IS que haria Dire Wolf pasa a ser del futuro modulo de la aplicacion.</param>
    public static string Generate(Profile p, ResolvedPorts ports, bool appSendsAprsIsBeacons = false, bool appOwnsAprsIsConnection = false, bool appHandlesIsToRf = false, bool appHandlesDigipeater = false)
    {
        var v = ProfileValidator.Validate(p);
        if (!v.IsValid) throw new InvalidOperationException("Perfil invalido: " + string.Join("; ", v.Errors.Select(e => e.Path + ": " + e.Message)));
        if ((p.Tx.Digipeater.Enabled && !appHandlesDigipeater) || (p.Tx.IgateToRf.Enabled && !appHandlesIsToRf))
            throw new NotSupportedException("Digipetidor e IS->RF no se generan para Dire Wolf: sus directivas nativas transmiten solas y eluden al controlador de TX (se implementaran en la aplicacion).");

        var sb = new StringBuilder();
        void L(string s = "") => sb.Append(s).Append('\n');
        L($"# GENERADO por AprsStation a partir del perfil '{p.Id}'. NO EDITAR: se regenera en cada arranque.");
        L("# No contiene credenciales: el passcode se sustituye al lanzar Dire Wolf.");
        L("# MODO: SOLO RECEPCION. Dire Wolf no transmite: sin linea de transmision, sin KISS/AGW, sin balizas RF. La TX la hace la aplicacion bajo el controlador.");

        // --- audio
        string input = p.Audio.Input.Api switch
        {
            AudioApi.Udp or AudioApi.Asio or AudioApi.Wasapi or AudioApi.WinMM => RequirePort(ports.AudioUdp, "audio UDP"),      // la aplicacion captura y envia el canal elegido: Dire Wolf nunca abre un dispositivo
            AudioApi.Stdin => "stdin",
            _ => throw new NotSupportedException("Dire Wolf necesita una entrada de audio (RX solo con TNC externo no usa Dire Wolf).")
        };
        // OJO: «null» no es «sin salida»: Dire Wolf abre el dispositivo de salida predeterminado de Windows. Ver el resumen de la clase.
        L($"ADEVICE {input} null");
        L("ACHANNELS 1");
        L("CHANNEL 0");
        L($"MYCALL {p.Station.FullCallsign}");
        L($"MODEM {p.Rx.ModemBaud}");
        L($"FIX_BITS {p.Rx.FixBits}");

        // --- red local: nunca KISS ni AGW
        L("AGWPORT 0");
        L("KISSPORT 0");                       // 'KISSPORT 0' desactiva el 8001 por defecto de Dire Wolf
        if (p.Ports.KissEnabled) L("# ports.kissEnabled esta activado en el perfil pero NO se genera: Dire Wolf solo recibe y no ofrece KISS.");

        // --- APRS-IS
        if (p.AprsIs.Enabled && appOwnsAprsIsConnection) { L("# APRS-IS: la conexion es de la aplicacion (un unico responsable); Dire Wolf no abre la suya."); appSendsAprsIsBeacons = true; }
        else if (p.AprsIs.Enabled)
        {
            L($"IGSERVER {p.AprsIs.Host} {p.AprsIs.Port}");
            L($"IGLOGIN {p.Station.FullCallsign} {PasscodePlaceholder}");
            L("IGTXLIMIT 0 0");
        }

        // --- balizas: solo las dirigidas a APRS-IS (no transmiten por RF). Las de RF las programa la aplicacion via TxController.
        if (appSendsAprsIsBeacons) L("# Balizas hacia APRS-IS: las envia la aplicacion por su propia conexion; NO se generan balizas aqui (evita duplicados).");
        else foreach (var b in p.Station.Beacons.Where(b => b.Enabled && b.SendTo != BeaconDestination.Rf))
            L(Beacon(p, b, "IG"));
        if (p.Station.Beacons.Any(b => b.Enabled && b.SendTo != BeaconDestination.AprsIs))
            L("# Balizas por RF: NO se escriben aqui; las programa la aplicacion y cada una pasa por el controlador de TX.");
        return sb.ToString();
    }

    /// <summary>Linea de comandos FIJA de Dire Wolf (nunca -d i, que volcaria datos sensibles; nunca -x, tono de calibracion).</summary>
    /// <param name="hexDump">true: añade <c>-d p</c> (volcado hexadecimal de cada trama recibida, solo salida por consola: sin puertos ni TX). Es la entrada exacta que exige el reenvio RF→IS.</param>
    public static string CommandLine(Profile p, string confPath, string logDir, bool hexDump = false) =>
        $"-c \"{confPath}\" -l \"{logDir}\" -t 0 -a 0 -r {p.Audio.Input.SampleRate} -n 1 -b 16 -T %H:%M:%S" + (hexDump ? " -d p" : "") + " -d o";        // -d o: Dire Wolf imprime «DCD n = 0|1» (estado real de portadora AFSK) para la espera de silencio APRS antes de transmitir

    private static string Beacon(Profile p, Model.Beacon b, string sendTo)
    {
        var sb = new StringBuilder($"PBEACON sendto={sendTo} delay={b.DelaySeconds / 60}:{b.DelaySeconds % 60:00} every={b.IntervalSeconds / 60}");
        var sym = p.Station.Symbol;
        bool overlay = sym.Table.Length == 1 && char.IsLetterOrDigit(sym.Table[0]);
        sb.Append(overlay ? $" symbol=\"\\{sym.Code}\" overlay={sym.Table}" : $" symbol=\"{sym.Table}{sym.Code}\"");
        if (b.Kind == BeaconKind.Position)
        {
            var l = p.Station.Location;
            sb.Append($" lat={Dm(l.Latitude, 2, 'N', 'S')} long={Dm(l.Longitude, 3, 'E', 'W')}");
            if (l.AltitudeMeters is double alt) sb.Append(string.Create(CultureInfo.InvariantCulture, $" alt={alt:0}"));
            var c = !string.IsNullOrEmpty(b.Comment) ? b.Comment : p.Station.Comment;
            if (!string.IsNullOrEmpty(c)) sb.Append($" comment={Quote(c)}");
        }
        else
        {
            // Probado con Dire Wolf 1.8.1: 'PBEACON ... info=' sin lat/long se rechaza ("Latitude and longitude are required").
            throw new NotSupportedException("Las balizas de estado aun no se generan (sintaxis de Dire Wolf pendiente de verificar).");
        }
        return sb.ToString();
    }

    /// <summary>Grados decimales a formato de Dire Wolf: 10^30.00N / 020^15.00W.</summary>
    public static string Dm(double deg, int degDigits, char pos, char neg)
    {
        var a = Math.Abs(deg); var d = (int)Math.Floor(a); var m = Math.Round((a - d) * 60, 2);
        if (m >= 60) { d++; m = 0; }
        return string.Create(CultureInfo.InvariantCulture, $"{d.ToString().PadLeft(degDigits, '0')}^{m:00.00}{(deg < 0 ? neg : pos)}");
    }

    private static string Quote(string s)
    {
        if (s.Contains('"')) throw new InvalidOperationException("Texto con comillas dobles no admitido en la configuracion de Dire Wolf.");
        return s.IndexOfAny(new[] { ' ', '\t' }) >= 0 || s.Length == 0 ? "\"" + s + "\"" : s;
    }

    private static string RequirePort(int port, string what)
    {
        if (port < 1024) throw new InvalidOperationException($"Puerto {what} sin resolver (0 = automatico: resuelvalo antes de generar).");
        return "UDP:" + port;
    }
}

public static class GeneratedFiles
{
    /// <summary>Escribe dw.conf (SOLO RECEPCION) bajo generated\&lt;id&gt;\ (carpeta regenerable, separada de config\). Devuelve la ruta.</summary>
    public static string WriteDirewolfConf(AppPaths paths, Profile p, ResolvedPorts ports)
    {
        var text = DirewolfConfigGenerator.Generate(p, ports);
        var dir = paths.GeneratedDir(p.Id);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "dw.conf");
        File.WriteAllBytes(file, DirewolfConfEncoding.Bytes(text));              // ASCII/ANSI: Dire Wolf compara el nombre del dispositivo en la pagina ANSI del sistema
        return file;
    }
}
