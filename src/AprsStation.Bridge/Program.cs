// APRS Station 1.0 - puente ASIO propio del proyecto (derivado de asio8-bridge): un canal ASIO -> UDP local (PCM s16le mono) para Dire Wolf, con copia de OBSERVACION continua opcional.
// Camino de audio identico al validado en el piloto (AsioDriver directo, 1 entrada, 0 salidas).
//
// Uso:
//   AprsStation.Bridge --run [--seconds N] [--wav archivo.wav] [--udp host:puerto] [--channel N] [--expect-rate N]
//   AprsStation.Bridge --stop                      pide a un puente en ejecucion que termine de forma ordenada
//   Opciones comunes: --config ruta\bridge.json   --log-dir carpeta
//   (--capture se acepta como alias de --run por compatibilidad con el piloto)
//
// Codigos de salida: 0 ok | 1 excepcion | 2 uso | 3 precondicion no cumplida | 4 parada por guarda
//                    (perdidas, callbacks fuera de rango, cambio de frecuencia) | 5 reinicio real del driver
//                    | 6 ya hay otro puente en ejecucion
using System;
using System.IO;
using System.Threading;

namespace AprsStation.Bridge
{
    internal static class Program
    {
        // El evento de parada es PROPIO de 1.0: --stop de este programa nunca detiene al puente del iGate. El mutex de ejecucion es el MISMO que el de produccion a proposito: un driver ASIO, un unico captador.
        internal const string StopEventName = "Local\\AprsStation10BridgeStop";
        internal const string RunMutexName = "Local\\AprsStationAsio8BridgeRun";

        [STAThread] // requisito COM de los drivers ASIO
        private static int Main(string[] args)
        {
            var stdout = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
            Console.SetOut(stdout);

            string configPath = Path.Combine(AppContext.BaseDirectory, "bridge.json");
            bool run = false, stop = false, explicitConfig = false;
            string udp = null, wav = null, logDir = null;
            int? seconds = null, channel = null; double? rate = null;

            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    switch (args[i])
                    {
                        case "--run": case "--capture": run = true; break;
                        case "--stop": stop = true; break;
                        case "--config": configPath = args[++i]; explicitConfig = true; break;
                        case "--seconds": seconds = int.Parse(args[++i]); break;
                        case "--udp": udp = args[++i]; break;
                        case "--wav": wav = args[++i]; break;
                        case "--channel": channel = int.Parse(args[++i]); break;
                        case "--expect-rate": rate = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                        case "--log-dir": logDir = args[++i]; break;
                        default: return Usage("argumento desconocido: " + args[i]);
                    }
                }
            }
            catch (Exception e) when (e is IndexOutOfRangeException || e is FormatException)
            {
                return Usage("argumento incompleto o con formato invalido");
            }

            int modes = (run ? 1 : 0) + (stop ? 1 : 0);
            if (modes != 1) return Usage("indique exactamente uno de --run, --stop");

            if (stop) return RequestStop();

            // Una configuracion pedida de forma explicita que no existe es un error: nunca se sustituye en silencio por los valores por defecto (otro puerto UDP, tope de 15 min)
            if (explicitConfig && !File.Exists(configPath)) { Console.WriteLine("ERROR: no existe la configuracion '" + configPath + "'"); return 2; }

            BridgeConfig cfg;
            try { cfg = BridgeConfig.Load(configPath); }
            catch (Exception e) { Console.WriteLine("ERROR leyendo configuracion '" + configPath + "': " + e.Message); return 1; }

            if (seconds.HasValue) cfg.MaxSeconds = seconds.Value;
            if (channel.HasValue) cfg.InputChannelIndex = channel.Value;
            if (rate.HasValue) cfg.ExpectedSampleRate = rate.Value;
            if (wav != null) cfg.WavPath = wav;
            if (logDir != null) cfg.LogDir = logDir;
            if (udp != null)
            {
                var parts = udp.Split(':');
                if (parts.Length != 2 || !int.TryParse(parts[1], out int port)) return Usage("--udp requiere host:puerto");
                cfg.UdpHost = parts[0]; cfg.UdpPort = port;
            }
            string bad = cfg.Validate();
            if (bad != null) { Console.WriteLine("ERROR de configuracion: " + bad); return 2; }

            return AsioCapture.Run(cfg);
        }

        private static int RequestStop()
        {
            try
            {
                using (var ev = EventWaitHandle.OpenExisting(StopEventName))
                {
                    ev.Set();
                    Console.WriteLine("Parada solicitada al puente en ejecucion.");
                    return 0;
                }
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                Console.WriteLine("No hay ningun puente en ejecucion (en esta sesion de Windows).");
                return 0;
            }
        }

        private static int Usage(string msg)
        {
            Console.WriteLine("ERROR: " + msg);
            Console.WriteLine("Uso: AprsStation.Bridge --run [--seconds N] [--wav f.wav] [--udp host:puerto] [--channel N] [--expect-rate N] | --stop");
            Console.WriteLine("     opciones comunes: --config ruta\\bridge.json  --log-dir carpeta");
            return 2;
        }
    }
}
