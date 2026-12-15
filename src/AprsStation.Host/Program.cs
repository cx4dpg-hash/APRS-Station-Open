using AprsStation.Runtime;

namespace AprsStation.Host;

/// <summary>Motor 1.0 de SOLO RECEPCION por consola: envoltorio fino de <see cref="RxRuntime"/> (el mismo componente que usa la interfaz grafica). TX, digipetidor, IS→RF y balizas quedan apagados en memoria.</summary>
internal static class Program
{
    private const string Usage = "Uso: AprsStation.Host --profile <id> [--home <carpeta>] [--direwolf-dir <carpeta>] [--wav <archivo.wav>] [--db <archivo>] [--run-seconds <n>] [--udp-port <n>] [--bridge-exe <ruta>] [--bridge-replay <wav> [--bridge-replay-start <s>]] [--keep-raw]\n"
        + "  --wav: reproduce ese WAV (16 bits, mono, a la tasa del perfil) por la entrada estandar de Dire Wolf; el perfil debe tener audio.input.api = stdin. Termina al acabar el audio.\n"
        + "  sin --wav: con audio.input.api = udp espera audio por UDP hasta Ctrl+C (o --run-seconds).\n"
        + "  audio.input.api = asio: inicia el puente ASIO (driver, canal, frecuencia y bufer del perfil; --bridge-exe lo sustituye) hacia el puerto UDP de Dire Wolf; se niega si ya hay otro puente o el puerto esta ocupado.";

    private static int Main(string[] args)
    {
        var a = ParseArgs(args);
        if (a == null || !a.ContainsKey("profile")) { Console.Error.WriteLine(Usage); return 2; }
        var o = new RxOptions
        {
            ProfileId = a["profile"], Home = a.GetValueOrDefault("home"), DirewolfDir = a.GetValueOrDefault("direwolf-dir"), Wav = a.GetValueOrDefault("wav"), Db = a.GetValueOrDefault("db"),
            UdpPort = int.TryParse(a.GetValueOrDefault("udp-port"), out var up) ? up : 17355, AprsIs = a.ContainsKey("aprs-is-test"), ImportPasscodeFile = a.GetValueOrDefault("import-passcode"),
            BridgeExe = a.GetValueOrDefault("bridge-exe"), BridgeReplay = a.GetValueOrDefault("bridge-replay"), BridgeReplayStart = int.TryParse(a.GetValueOrDefault("bridge-replay-start"), out var brs) ? brs : 0,
            KeepRaw = a.ContainsKey("keep-raw"), RunSeconds = int.TryParse(a.GetValueOrDefault("run-seconds"), out var rs) ? rs : 0,
        };
        using var rt = new RxRuntime();
        rt.Line += l => { if (l.Level == "info") Console.WriteLine(l.Text); else Console.Error.WriteLine(l.Text); };
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; rt.Stop(); };
        var err = rt.Start(o);
        if (err != null) { Console.Error.WriteLine(err); return rt.ExitCode != 0 ? rt.ExitCode : 3; }
        while (rt.Running) Thread.Sleep(200);
        rt.Stop();                                                                                           // espera el cierre completo y el resumen
        Console.WriteLine("---- resumen ----"); Console.WriteLine(rt.Summary);
        return rt.ExitCode;
    }

    private static Dictionary<string, string>? ParseArgs(string[] args)
    {
        var d = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) return null;
            var k = args[i][2..];
            if (k is "keep-raw" or "aprs-is-test") d[k] = "1";
            else if (i + 1 < args.Length) d[k] = args[++i]; else return null;
        }
        return d;
    }

}
