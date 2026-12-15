using System;
using System.IO;
using System.Text.Json;

namespace AprsStation.Bridge
{
    /// <summary>Configuracion del puente. Valores por defecto = los validados en el piloto.</summary>
    public sealed class BridgeConfig
    {
        public string DriverName { get; set; } = "X-AIR ASIO Driver";
        public int InputChannelIndex { get; set; } = 7;
        public double ExpectedSampleRate { get; set; } = 48000;
        public int ExpectedBufferSize { get; set; } = 256;
        public string UdpHost { get; set; } = "127.0.0.1";
        public int UdpPort { get; set; } = 7355;
        public int MaxSeconds { get; set; } = 900;
        public int StatsIntervalSeconds { get; set; } = 5;
        public int QueueLimit { get; set; } = 200;
        public double CallbackTolerance { get; set; } = 0.10;
        public double DropLimit { get; set; } = 0.01;
        public string LogDir { get; set; } = "logs";
        public string WavPath { get; set; }
        /// <summary>Puerto UDP local (127.0.0.1) al que se envia una COPIA continua del audio, sin tope de tiempo. 0 = desactivado (valor por defecto).</summary>
        public int ObserverPort { get; set; } = 0;

        /// <summary>PRUEBAS SIN HARDWARE: si se indica un WAV (mono, 16 bit, a la frecuencia esperada) el audio sale de el en tiempo real en lugar del driver ASIO; NO se abre ningun driver. Todo lo demas (cola, envio UDP, copia de observacion, parada) es el mismo codigo.</summary>
        public string ReplayWav { get; set; }
        public int ReplayStartSeconds { get; set; } = 0;

        public const int MaxAllowedSeconds = 86400;

        public static BridgeConfig Load(string path)
        {
            var cfg = new BridgeConfig();
            if (path != null && File.Exists(path))
            {
                var opt = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                };
                cfg = JsonSerializer.Deserialize<BridgeConfig>(File.ReadAllText(path), opt) ?? new BridgeConfig();
            }
            return cfg;
        }

        /// <summary>Devuelve null si es valida, o el motivo.</summary>
        public string Validate()
        {
            if (InputChannelIndex < 0) return "inputChannelIndex < 0";
            if (ExpectedSampleRate <= 0) return "expectedSampleRate invalida";
            if (ExpectedBufferSize <= 0) return "expectedBufferSize invalido";
            if (UdpPort < 1 || UdpPort > 65535) return "udpPort fuera de rango";
            if (MaxSeconds < 1 || MaxSeconds > MaxAllowedSeconds) return "maxSeconds debe estar entre 1 y " + MaxAllowedSeconds;
            if (StatsIntervalSeconds < 1) return "statsIntervalSeconds < 1";
            if (QueueLimit < 1) return "queueLimit < 1";
            if (ObserverPort != 0 && (ObserverPort < 1024 || ObserverPort > 65535 || ObserverPort == UdpPort)) return "observerPort invalido";
            if (ReplayWav != null && !File.Exists(ReplayWav)) return "replayWav no existe";
            if (ReplayStartSeconds < 0) return "replayStartSeconds < 0";
            return null;
        }
    }
}
