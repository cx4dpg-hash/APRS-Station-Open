namespace AprsStation.Core.Tx;

/// <summary>Nivel de un bloque de muestras PCM de 16 bit, en dBFS (0 dBFS = ±32768; un seno de escala completa da RMS −3 dBFS, como en las lecturas del puente ASIO).</summary>
public readonly record struct PcmLevel(double PeakDb, double RmsDb, int PeakSample, int ClippedSamples, int Frames)
{
    public const double FloorDb = -120;
    /// <summary>true si alguna muestra llego a la escala completa digital (±32767): recorte o a punto de recortar.</summary>
    public bool Clipped => ClippedSamples > 0;
    /// <summary>Pico a menos de 1 dBFS de la escala completa: sin margen.</summary>
    public bool NearClip => PeakDb >= -1.0;
    public double PeakPercent => PeakSample / 32768.0 * 100;
    public static PcmLevel Silent => new(FloorDb, FloorDb, 0, 0, 0);
}

/// <summary>Calculos de pico y RMS sobre las muestras que REALMENTE se entregan al dispositivo (no sobre el porcentaje configurado).</summary>
public static class AudioMeter
{
    public static double ToDb(double amplitude) => amplitude <= 0 ? PcmLevel.FloorDb : Math.Max(PcmLevel.FloorDb, 20 * Math.Log10(amplitude / 32768.0));

    /// <summary>Nivel de <paramref name="frames"/> tramas a partir de <paramref name="startFrame"/> de un flujo entrelazado, mirando SOLO los canales indicados.</summary>
    public static PcmLevel MeasureInterleaved(short[] pcm, int startFrame, int frames, int channels, IReadOnlyList<int> activeChannels)
    {
        if (pcm == null || channels < 1 || frames <= 0 || startFrame < 0) return PcmLevel.Silent;
        int total = pcm.Length / channels; if (startFrame >= total) return PcmLevel.Silent;
        frames = Math.Min(frames, total - startFrame);
        int peak = 0, clipped = 0; double sumSq = 0; long n = 0;
        foreach (int ch in activeChannels.Distinct())
        {
            if (ch < 0 || ch >= channels) continue;
            for (int i = 0; i < frames; i++)
            {
                int v = Math.Abs((int)pcm[(startFrame + i) * channels + ch]);
                if (v > peak) peak = v; if (v >= 32767) clipped++; sumSq += (double)v * v; n++;
            }
        }
        if (n == 0) return PcmLevel.Silent;
        return new PcmLevel(ToDb(peak), ToDb(Math.Sqrt(sumSq / n)), peak, clipped, frames);
    }

    /// <summary>Nivel de un flujo mono (p. ej. el audio del modulador antes de repartirlo por canales).</summary>
    public static PcmLevel MeasureMono(short[] samples) => MeasureInterleaved(samples, 0, samples.Length, 1, new[] { 0 });

    /// <summary>Pico digital que debe producir el modulador para un nivel configurado. Medido con gen_packets de Dire Wolf 1.8.1 (-a N, 48 kHz): N = 5, 25, 50 y 100 dan 2, 12, 25 y 50 % de
    /// la escala completa, es decir ≈ N/2 (division entera): el modulador usa la MITAD de la amplitud pedida (margen contra recortes) y nunca pasa de −6 dBFS. La causa no se pudo releer en el codigo fuente (solo hay binarios): es una relacion medida. Es una guia: lo que vale es la medicion del PCM entregado.</summary>
    public static double ExpectedPeakPercent(int levelPercent) => Math.Floor(Math.Clamp(levelPercent, 0, 100) / 2.0);
}
