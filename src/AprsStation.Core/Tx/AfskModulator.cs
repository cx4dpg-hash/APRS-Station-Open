using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace AprsStation.Core.Tx;

/// <summary>Audio AFSK ya generado (mono, 16 bit). Solo se obtiene de un <see cref="IAfskModulator"/> tras validar el resultado.</summary>
public sealed record AfskAudio(short[] Samples, int SampleRate, double DurationSeconds)
{
    public byte[] ToWav()
    {
        using var ms = new MemoryStream(); using var w = new BinaryWriter(ms);
        int data = Samples.Length * 2;
        byte[] A(string s) => Encoding.ASCII.GetBytes(s);
        w.Write(A("RIFF")); w.Write(36 + data); w.Write(A("WAVE")); w.Write(A("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(SampleRate); w.Write(SampleRate * 2); w.Write((short)2); w.Write((short)16); w.Write(A("data")); w.Write(data);
        foreach (var s in Samples) w.Write(s);
        return ms.ToArray();
    }
}

public sealed class ModulationException : Exception { public ModulationException(string message) : base(message) { } }

public interface IAfskModulator
{
    /// <summary>Genera el audio de una trama YA validada. Lanza <see cref="ModulationException"/> ante cualquier anomalia.</summary>
    AfskAudio Modulate(ValidatedFrame frame, int amplitudePercent);
}

/// <summary>Lector ESTRICTO de WAV: solo PCM mono de 16 bit; cualquier otra cosa se rechaza.</summary>
internal static class WavReader
{
    public static AfskAudio Parse(byte[] d)
    {
        if (d.Length < 44 || d.Length > 4_000_000) throw new ModulationException("WAV de tamaño inesperado.");
        if (Encoding.ASCII.GetString(d, 0, 4) != "RIFF" || Encoding.ASCII.GetString(d, 8, 4) != "WAVE") throw new ModulationException("No es un WAV RIFF/WAVE.");
        int pos = 12; int rate = 0; bool fmtOk = false;
        while (pos + 8 <= d.Length)
        {
            var id = Encoding.ASCII.GetString(d, pos, 4); int len = BitConverter.ToInt32(d, pos + 4); int body = pos + 8;
            if (len < 0 || body + len > d.Length) throw new ModulationException("Trozo WAV truncado.");
            if (id == "fmt ")
            {
                if (len < 16) throw new ModulationException("Trozo fmt inválido.");
                short tag = BitConverter.ToInt16(d, body), ch = BitConverter.ToInt16(d, body + 2), bits = BitConverter.ToInt16(d, body + 14);
                rate = BitConverter.ToInt32(d, body + 4);
                if (tag != 1 || ch != 1 || bits != 16) throw new ModulationException($"Formato WAV inesperado (tag {tag}, canales {ch}, bits {bits}): se espera PCM mono de 16 bit.");
                fmtOk = true;
            }
            else if (id == "data")
            {
                if (!fmtOk) throw new ModulationException("WAV sin fmt antes de data.");
                if (len % 2 != 0 || len == 0) throw new ModulationException("Datos WAV vacíos o impares.");
                var s = new short[len / 2]; Buffer.BlockCopy(d, body, s, 0, len);
                return new AfskAudio(s, rate, (double)s.Length / rate);
            }
            pos = body + len + (len & 1);
        }
        throw new ModulationException("WAV sin trozo data.");
    }
}

/// <summary>Modulador basado en <c>gen_packets.exe</c> de la distribucion de Dire Wolf (mismo modulador que su TX). Es un «programa de pruebas» sin
/// contrato estable, por eso se ejecuta con un envoltorio estricto: binario fijado por SHA-256, una trama por ejecucion sin salto de linea, salida y
/// WAV validados (formato, duracion esperada y nivel). No abre dispositivos, puertos ni red.</summary>
public sealed class GenPacketsModulator : IAfskModulator
{
    public const int SampleRate = 48000;
    /// <summary>SHA-256 del gen_packets.exe de Dire Wolf 1.8.1 (distribucion Windows x64 fijada en el piloto).</summary>
    public const string DireWolf181Sha256 = "743059cb22f5aa3c7142f1406aff99a09532be7c8afb48f027adfca7b5252119";
    private readonly string _exe; private readonly string _sha; private readonly TimeSpan _timeout; private string? _verifiedFor;

    public GenPacketsModulator(string exePath, string expectedSha256, TimeSpan? timeout = null)
    { _exe = exePath; _sha = expectedSha256.ToUpperInvariant(); _timeout = timeout ?? TimeSpan.FromSeconds(10); }

    public AfskAudio Modulate(ValidatedFrame frame, int amplitudePercent)
    {
        if (amplitudePercent < 1 || amplitudePercent > 100) throw new ModulationException("Amplitud fuera de 1-100 %.");
        VerifyBinary();
        var tmp = Path.Combine(Path.GetTempPath(), "aprs-tx-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            var psi = new ProcessStartInfo(_exe) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false), WorkingDirectory = Path.GetTempPath() };
            foreach (var a in new[] { "-r", SampleRate.ToString(), "-B", "1200", "-a", amplitudePercent.ToString(), "-o", tmp, "-" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi) ?? throw new ModulationException("No se pudo iniciar gen_packets.");
            var so = p.StandardOutput.ReadToEndAsync(); var se = p.StandardError.ReadToEndAsync();
            p.StandardInput.Write(frame.Text);            // SIN salto de linea: entraria en la informacion
            p.StandardInput.Close();
            if (!p.WaitForExit((int)_timeout.TotalMilliseconds)) { try { p.Kill(true); } catch (InvalidOperationException) { } throw new ModulationException("gen_packets no terminó a tiempo."); }
            p.WaitForExit();
            var output = so.Result + "\n" + se.Result;
            Interpret(p.ExitCode, output);
            if (!File.Exists(tmp)) throw new ModulationException("gen_packets no produjo el WAV.");
            var audio = WavReader.Parse(File.ReadAllBytes(tmp));
            CheckAudio(audio, frame, amplitudePercent);
            return audio;
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } }
    }

    private void VerifyBinary()
    {
        if (!File.Exists(_exe)) throw new ModulationException("No se encuentra gen_packets.exe.");
        var fi = new FileInfo(_exe); var key = $"{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        if (_verifiedFor == key) return;
        using var s = File.OpenRead(_exe);
        var h = Convert.ToHexString(SHA256.HashData(s));
        if (h != _sha) throw new ModulationException("gen_packets.exe no coincide con el binario fijado (SHA-256): no se ejecuta.");
        _verifiedFor = key;
    }

    /// <summary>gen_packets sale con codigo 0 aunque la trama sea invalida: hay que leer su salida.</summary>
    internal static void Interpret(int exitCode, string output)
    {
        if (exitCode != 0) throw new ModulationException($"gen_packets terminó con código {exitCode}.");
        foreach (var bad in new[] { "is not valid", "ERROR", "Can't", "Warning:", "too long", "invalid" })
            if (output.Contains(bad, StringComparison.OrdinalIgnoreCase)) throw new ModulationException("gen_packets informó un problema: «" + bad + "».");
    }

    internal static void CheckAudio(AfskAudio a, ValidatedFrame frame, int amplitudePercent)
    {
        if (a.SampleRate != SampleRate) throw new ModulationException($"Frecuencia de muestreo inesperada: {a.SampleRate}.");
        if (a.DurationSeconds < frame.ExpectedMinSeconds || a.DurationSeconds > frame.ExpectedMaxSeconds)
            throw new ModulationException($"Duración del audio ({a.DurationSeconds:0.000} s) fuera de lo esperado para la trama ({frame.ExpectedMinSeconds:0.000}-{frame.ExpectedMaxSeconds:0.000} s).");
        int peak = 0; foreach (var s in a.Samples) { int v = Math.Abs((int)s); if (v > peak) peak = v; }
        double expected = amplitudePercent / 100.0 * 32767;
        if (peak < 0.2 * expected || peak > 1.2 * expected) throw new ModulationException($"Nivel del audio inesperado (pico {peak}, esperado ≈ {expected:0}).");
    }
}
