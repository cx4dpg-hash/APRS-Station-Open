// Captura ASIO de UN canal de entrada -> PCM s16le mono por UDP local.
// El camino de audio (init, 1 buffer de entrada, callbacks, conversion Int32LSB>>16, cola y envio UDP)
// es el MISMO validado en el piloto (ver archive\pilot-2026-11-05\codigo-experimental\Capture.cs).
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.Wave.Asio;

namespace AprsStation.Bridge
{
    internal static class AsioCapture
    {
        private static StreamWriter logFile;
        private static volatile bool stop;
        private static string stopReason = "";
        private static int exitCode;

        // contadores (Interlocked)
        private static int cbTotal, dropped, sent, sendErr;
        private static readonly object lk = new object();
        private static long winPeak; private static double winSumSq; private static long winN;
        private static long allPeak; private static double allSumSq; private static long allN;

        private static readonly ConcurrentQueue<byte[]> q = new ConcurrentQueue<byte[]>();
        private static IntPtr bufInfo;
        private static int bufLen;
        private static int queueLimit;
        private static AsioCallbacks cb; // referencia viva: el GC no debe recoger los delegados

        private static FileStream wav; private static long wavBytes;

        private static void W(string s)
        {
            string line = string.Format("{0:HH:mm:ss.fff} {1}", DateTime.Now, s);
            Console.WriteLine(line);
            if (logFile != null) { try { logFile.WriteLine(line); } catch { } }
        }

        // ---- callbacks del driver ----------------------------------------------------------------
        private static void OnBufferSwitch(int index, bool direct)
        {
            if (stop) return;
            Interlocked.Increment(ref cbTotal);
            IntPtr b = Marshal.ReadIntPtr(bufInfo, 8 + index * IntPtr.Size);
            var s = new short[bufLen];
            for (int i = 0; i < bufLen; i++) s[i] = (short)(Marshal.ReadInt32(b, i * 4) >> 16);
            Ingest(s);
        }

        /// <summary>Camino comun (callback ASIO o reproduccion offline): niveles, cola con limite y descarte contado.</summary>
        private static void Ingest(short[] s)
        {
            long pk = 0; double ss = 0;
            for (int i = 0; i < s.Length; i++) { int a = Math.Abs((int)s[i]); if (a > pk) pk = a; ss += (double)s[i] * s[i]; }
            lock (lk) { if (pk > winPeak) winPeak = pk; winSumSq += ss; winN += s.Length; if (pk > allPeak) allPeak = pk; allSumSq += ss; allN += s.Length; }
            LiveAccumulate(pk, ss, s.Length);
            if (q.Count > queueLimit) { Interlocked.Increment(ref dropped); return; }
            var bytes = new byte[s.Length * 2]; Buffer.BlockCopy(s, 0, bytes, 0, bytes.Length); q.Enqueue(bytes);
        }

        // ---- niveles en vivo para la interfaz (memoria compartida, solo lectura para los clientes) ----------
        // Diseno: bloque de 128 bytes "Local\AprsStationBridgeLevels". Se actualiza cada ~50 ms de audio. Nunca puede afectar a la captura (todo en try/catch).
        // 0:int magic 'APS1' | 4:int version | 8:long seq | 16:long UtcNow.Ticks | 24:double picoDbFS | 32:double rmsDbFS | 40:int fs | 44:int callbacks
        // 48:int perdidos | 52:int enviados | 56:int errUDP | 60:int detenido | 64:int pid
        private static MemoryMappedFile liveMmf; private static MemoryMappedViewAccessor liveView;
        private static long livePk, liveN, liveSeq; private static double liveSs, liveFs;

        private static void LiveOpen(double fs)
        {
            try
            {
                liveFs = fs;
                liveMmf = MemoryMappedFile.CreateOrOpen("Local\\AprsStation10BridgeLevels", 128);
                liveView = liveMmf.CreateViewAccessor(0, 128);
                liveView.Write(0, 0x41505331); liveView.Write(4, 1); liveView.Write(40, (int)fs); liveView.Write(60, 0); liveView.Write(64, Environment.ProcessId);
            }
            catch { liveView = null; }
        }

        private static void LiveAccumulate(long pk, double ss, int n)
        {
            var v = liveView; if (v == null) return;
            if (pk > livePk) livePk = pk; liveSs += ss; liveN += n;
            if (liveN < 2400) return;                                  // ~50 ms a 48 kHz
            try
            {
                v.Write(24, Db(livePk)); v.Write(32, Db(Math.Sqrt(liveSs / liveN)));
                v.Write(44, Volatile.Read(ref cbTotal)); v.Write(48, Volatile.Read(ref dropped)); v.Write(52, Volatile.Read(ref sent)); v.Write(56, Volatile.Read(ref sendErr));
                v.Write(16, DateTime.UtcNow.Ticks); v.Write(8, ++liveSeq);
            }
            catch { }
            livePk = 0; liveSs = 0; liveN = 0;
        }

        private static void LiveClose()
        {
            try { if (liveView != null) { liveView.Write(60, 1); liveView.Write(16, DateTime.UtcNow.Ticks); } } catch { }
            var v = liveView; liveView = null;
            try { if (v != null) v.Dispose(); } catch { }
            try { if (liveMmf != null) liveMmf.Dispose(); } catch { }
        }

        private static void OnRate(double r) { W("EVENTO sampleRateDidChange(" + r + ")"); Fail("sampleRateDidChange " + r, 4); }
        private static IntPtr OnTimeInfo(IntPtr p, int index, bool direct) { return IntPtr.Zero; }

        private static int OnMessage(AsioMessageSelector sel, int value, IntPtr msg, IntPtr opt)
        {
            switch (sel)
            {
                case AsioMessageSelector.kAsioSelectorSupported:
                    var qs = (AsioMessageSelector)value;
                    return (qs == AsioMessageSelector.kAsioEngineVersion || qs == AsioMessageSelector.kAsioResetRequest ||
                            qs == AsioMessageSelector.kAsioResyncRequest || qs == AsioMessageSelector.kAsioLatenciesChanged) ? 1 : 0;
                case AsioMessageSelector.kAsioEngineVersion: return 2;
                case AsioMessageSelector.kAsioResetRequest: Fail("kAsioResetRequest REAL del driver (no se reinicializa)", 5); return 1;
                case AsioMessageSelector.kAsioBufferSizeChange: Fail("kAsioBufferSizeChange del driver", 4); return 0;
                case AsioMessageSelector.kAsioResyncRequest: W("EVENTO kAsioResyncRequest"); return 1;
                case AsioMessageSelector.kAsioLatenciesChanged: W("EVENTO kAsioLatenciesChanged"); return 1;
                default: return 0;
            }
        }

        private static void Fail(string reason, int code)
        {
            if (stop) return; // conserva el primer motivo
            stopReason = reason; exitCode = code; stop = true;
        }

        // ---- utilidades ---------------------------------------------------------------------------
        private static double Db(double v) { return v > 0 ? 20 * Math.Log10(v / 32768.0) : -999; }

        private static void WavHeader(FileStream f, long dataBytes, int fs)
        {
            var w = new BinaryWriter(f); f.Position = 0;
            w.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' }); w.Write((int)(36 + dataBytes));
            w.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E', (byte)'f', (byte)'m', (byte)'t', (byte)' ' });
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(fs); w.Write(fs * 2); w.Write((short)2); w.Write((short)16);
            w.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' }); w.Write((int)dataBytes); w.Flush();
        }

        // ---- reproduccion offline (pruebas sin hardware): mismo camino que el callback, a ritmo de tiempo real ----------
        private static byte[] LoadWav(string path, int rate)
        {
            var b = File.ReadAllBytes(path); int p = 12; bool fmt = false;
            if (b.Length < 12 || b[0] != 'R' || b[1] != 'I' || b[2] != 'F' || b[3] != 'F') throw new InvalidDataException("no es un WAV");
            while (p + 8 <= b.Length)
            {
                string id = System.Text.Encoding.ASCII.GetString(b, p, 4); int n = BitConverter.ToInt32(b, p + 4);
                if (id == "fmt ") { fmt = true; if (BitConverter.ToInt16(b, p + 8) != 1 || BitConverter.ToInt16(b, p + 10) != 1 || BitConverter.ToInt32(b, p + 12) != rate || BitConverter.ToInt16(b, p + 22) != 16) throw new InvalidDataException("se esperaba PCM mono de 16 bit a " + rate + " Hz"); }
                if (id == "data") { if (!fmt) throw new InvalidDataException("WAV sin fmt"); int len = Math.Min(n, b.Length - p - 8); var o = new byte[len]; Buffer.BlockCopy(b, p + 8, o, 0, len); return o; }
                p += 8 + n + (n & 1);
            }
            throw new InvalidDataException("WAV sin data");
        }

        private static Thread StartReplay(byte[] pcm, int rate, int chunk, int startSeconds)
        {
            var t = new Thread(() =>
            {
                long off = Math.Min((long)startSeconds * rate * 2, pcm.Length) & ~1L; long n = 0; var sw = Stopwatch.StartNew();
                while (!stop)
                {
                    var s = new short[chunk]; long avail = Math.Max(0, Math.Min(chunk * 2L, pcm.Length - off));   // tras el WAV: silencio, como un canal sin senal
                    if (avail > 0) Buffer.BlockCopy(pcm, (int)off, s, 0, (int)avail); off += chunk * 2L;
                    Interlocked.Increment(ref cbTotal); Ingest(s); n++;
                    double due = n * chunk / (double)rate - sw.Elapsed.TotalSeconds;
                    if (due > 0) Thread.Sleep(TimeSpan.FromSeconds(due));
                }
            }) { IsBackground = true, Name = "replay" };
            t.Start(); return t;
        }

        // ---- ejecucion ----------------------------------------------------------------------------
        public static int Run(BridgeConfig cfg)
        {
            if (cfg.ReplayWav != null) return RunInner(cfg);          // reproduccion offline: no toca ASIO, no necesita el cerrojo del driver
            bool createdNew;
            using (var runMutex = new Mutex(true, Program.RunMutexName, out createdNew))
            {
                if (!createdNew) { Console.WriteLine("ERROR: ya hay otro puente en ejecucion (mutex " + Program.RunMutexName + ")."); return 6; }
                try { return RunInner(cfg); }
                finally { runMutex.ReleaseMutex(); }
            }
        }

        private static int RunInner(BridgeConfig cfg)
        {
            string logDir = Path.IsPathRooted(cfg.LogDir) ? cfg.LogDir : Path.Combine(AppContext.BaseDirectory, cfg.LogDir);
            Directory.CreateDirectory(logDir);
            logFile = new StreamWriter(Path.Combine(logDir, "bridge-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log"), false) { AutoFlush = true };

            queueLimit = cfg.QueueLimit;
            AsioDriver drv = null; bool created = false, started = false; byte[] replayPcm = null; Thread replayThread = null;
            var proc = Process.GetCurrentProcess();
            using (var stopEvt = new EventWaitHandle(false, EventResetMode.ManualReset, Program.StopEventName))
            {
                stopEvt.Reset();
                try
                {
                    W("INICIO captura. max " + cfg.MaxSeconds + " s, canal idx " + cfg.InputChannelIndex + ", destino udp://" + cfg.UdpHost + ":" + cfg.UdpPort);
                    bool replay = cfg.ReplayWav != null; double rate; int pref;
                    if (replay)
                    {
                        rate = cfg.ExpectedSampleRate; pref = cfg.ExpectedBufferSize; bufLen = pref;
                        replayPcm = LoadWav(cfg.ReplayWav, (int)rate);
                        W("MODO REPRODUCCION OFFLINE: audio de " + cfg.ReplayWav + " (no se abre ningun driver ASIO)");
                    }
                    else
                    {
                        drv = AsioDriver.GetAsioDriverByName(cfg.DriverName);
                        if (!drv.Init(IntPtr.Zero)) { W("ABORTA: Init fallo: " + drv.GetErrorMessage()); return 3; }

                        rate = drv.GetSampleRate(); int mn, mx, gran; drv.GetBufferSize(out mn, out mx, out pref, out gran);
                        int ins, outs; drv.GetChannels(out ins, out outs);
                        if (cfg.InputChannelIndex >= ins) { W("ABORTA: indice " + cfg.InputChannelIndex + " fuera de rango (entradas=" + ins + ")"); return 3; }
                        var ci = drv.GetChannelInfo(cfg.InputChannelIndex, true);
                        W("Driver: in=" + ins + " out=" + outs + " fs=" + rate + " buffer(pref)=" + pref + " canal idx" + cfg.InputChannelIndex + "='" + ci.name + "' " + ci.type);
                        if (rate != cfg.ExpectedSampleRate) { W("ABORTA: frecuencia " + rate + " != " + cfg.ExpectedSampleRate); return 3; }
                        if (pref != cfg.ExpectedBufferSize) { W("ABORTA: buffer preferido " + pref + " != " + cfg.ExpectedBufferSize); return 3; }
                        if (ci.type != AsioSampleType.Int32LSB) { W("ABORTA: tipo de muestra " + ci.type + " no previsto"); return 3; }
                        bufLen = pref;

                    }

                    if (cfg.WavPath != null)
                    {
                        wav = new FileStream(cfg.WavPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
                        WavHeader(wav, 0, (int)cfg.ExpectedSampleRate); wav.Position = 44;
                        W("Grabando WAV de diagnostico: " + cfg.WavPath);
                    }

                    var sock = new UdpClient(); var ep = new IPEndPoint(IPAddress.Parse(cfg.UdpHost), cfg.UdpPort);
                    ObserverTap tap = null;
                    if (cfg.ObserverPort > 0)
                    {
                        try { tap = new ObserverTap(cfg.ObserverPort); W("OBSERVADOR activo: copia continua del audio a udp://127.0.0.1:" + cfg.ObserverPort + " (sin tope de tiempo, sin grabar); el flujo a Dire Wolf no cambia"); }
                        catch (Exception e) { W("OBSERVADOR no iniciado: " + e.Message); tap = null; }
                    }
                    ConsoleCancelEventHandler onCancel = (s, e) => { e.Cancel = true; Fail("Ctrl-C", 0); };
                    Console.CancelKeyPress += onCancel;

                    if (!replay)
                    {
                        bufInfo = Marshal.AllocHGlobal(24); // ASIOBufferInfo x64: isInput(4) channelNum(4) buffers[2](16)
                        Marshal.WriteInt32(bufInfo, 0, 1); Marshal.WriteInt32(bufInfo, 4, cfg.InputChannelIndex);
                        Marshal.WriteIntPtr(bufInfo, 8, IntPtr.Zero); Marshal.WriteIntPtr(bufInfo, 16, IntPtr.Zero);
                        cb = new AsioCallbacks();
                        cb.pbufferSwitch = OnBufferSwitch; cb.psampleRateDidChange = OnRate; cb.pasioMessage = OnMessage; cb.pbufferSwitchTimeInfo = OnTimeInfo;
                        drv.CreateBuffers(bufInfo, 1, pref, ref cb); created = true;
                        W("CreateBuffers OK (1 entrada idx" + cfg.InputChannelIndex + ", 0 salidas, " + pref + " muestras)");

                    }

                    int obsSeenDrops = 0;
                    var sender = new Thread(() =>
                    {
                        while (!stop || !q.IsEmpty)
                        {
                            byte[] b;
                            if (q.TryDequeue(out b))
                            {
                                try { sock.Send(b, b.Length, ep); Interlocked.Increment(ref sent); } catch { Interlocked.Increment(ref sendErr); }
                                if (tap != null) { tap.Skip((uint)(Volatile.Read(ref dropped) - obsSeenDrops)); obsSeenDrops = Volatile.Read(ref dropped); tap.Offer(b, b.Length); }   // los trozos que el puente descarto dejan un hueco en la secuencia: el consumidor ve la perdida
                                if (wav != null) { try { wav.Write(b, 0, b.Length); wavBytes += b.Length; } catch { } }
                            }
                            else Thread.Sleep(1);
                        }
                        if (tap != null) { tap.Finish(); W("OBSERVADOR finalizado: copias enviadas=" + tap.Sent + " errores=" + tap.Errors + " huecos senalados=" + tap.Skipped); }
                    }) { IsBackground = true };
                    sender.Start();

                    LiveOpen(rate);
                    var t0 = Stopwatch.StartNew();
                    double cpuStart = proc.TotalProcessorTime.TotalMilliseconds, cpuLast = cpuStart;
                    if (replay) { replayThread = StartReplay(replayPcm, (int)rate, pref, cfg.ReplayStartSeconds); }
                    else { drv.Start(); started = true; }
                    W("CAPTURA INICIADA -> s16le mono " + rate + " Hz, " + (pref * 2) + " bytes por datagrama UDP");

                    double lastWinAt = 0; int tick = 0, lastCb = 0, lastDrop = 0, lastSent = 0; double ramMax = 0, cpuMax = 0, cpuSumPct = 0; int cpuN = 0;
                    int win = cfg.StatsIntervalSeconds;
                    while (!stop && t0.Elapsed.TotalSeconds < cfg.MaxSeconds)
                    {
                        if (stopEvt.WaitOne(1000)) { Fail("parada solicitada (--stop)", 0); break; }
                        if (stop) break; // motivo ya fijado durante la espera (Ctrl-C, reset...): no evaluar ventana parcial
                        tick++;
                        double rnow = replay ? rate : drv.GetSampleRate();
                        if (rnow != rate) { Fail("CAMBIO DE FRECUENCIA " + rate + " -> " + rnow, 4); break; }
                        if (tick % win == 0)
                        {
                            long pk; double ss; long n; lock (lk) { pk = winPeak; ss = winSumSq; n = winN; winPeak = 0; winSumSq = 0; winN = 0; }
                            proc.Refresh(); double cpuNow = proc.TotalProcessorTime.TotalMilliseconds;
                            double cpuPct = (cpuNow - cpuLast) / (win * 1000.0 * Environment.ProcessorCount) * 100.0; cpuLast = cpuNow;
                            double ram = proc.WorkingSet64 / 1048576.0; if (ram > ramMax) ramMax = ram; if (cpuPct > cpuMax) cpuMax = cpuPct; cpuSumPct += cpuPct; cpuN++;
                            int cbNow = cbTotal, dNow = dropped, sNow = sent; int cbWin = cbNow - lastCb;
                            double nowAt = t0.Elapsed.TotalSeconds, winSecs = nowAt - lastWinAt; lastWinAt = nowAt;      // duracion REAL de la ventana: si este hilo se retrasa, los callbacks se acumulan con normalidad (no es una interrupcion de audio)
                            double expected = CallbackWindow.Expected(rate, pref, winSecs);
                            W(string.Format("t={0,3}s pico={1,7:F1} dBFS rms={2,7:F1} dBFS | callbacks({3}s)={4} (esp.{5:F0}) perd.={6} env.({3}s)={7} errUDP={8} | CPU={9:F2}% (equiv. todos los nucleos) RAM={10:F1} MB | fs={11}",
                                tick, Db(pk), Db(n > 0 ? Math.Sqrt(ss / n) : 0), win, cbWin, expected, dNow, sNow - lastSent, sendErr, cpuPct, ram, rnow));
                            if (Db(pk) > -1) W("  AVISO: pico > -1 dBFS");
                            if (CallbackWindow.OutOfRange(cbWin, expected, cfg.CallbackTolerance)) { Fail("callbacks fuera de rango (interrupcion de audio): " + cbWin + " vs " + expected.ToString("F0"), 4); }
                            if (dNow - lastDrop > cfg.DropLimit * Math.Max(cbWin, 1)) { Fail("perdidas > " + (cfg.DropLimit * 100) + "%", 4); }
                            lastCb = cbNow; lastDrop = dNow; lastSent = sNow;
                        }
                    }
                    if (!stop) { stopReason = "tiempo cumplido"; exitCode = 0; stop = true; }
                    double secs = t0.Elapsed.TotalSeconds;
                    W("DETENIENDO: " + stopReason);
                    sender.Join(2000);
                    proc.Refresh();
                    W(string.Format("RESUMEN: duracion={0:F1}s callbacks={1} (esp.~{2:F0}) perdidos={3} enviados={4} errUDP={5}", secs, cbTotal, secs * rate / pref, dropped, sent, sendErr));
                    W(string.Format("NIVELES (toda la captura): pico={0:F1} dBFS rms={1:F1} dBFS (pico16={2}/32768)", Db(allPeak), Db(allN > 0 ? Math.Sqrt(allSumSq / allN) : 0), allPeak));
                    W(string.Format("RECURSOS puente: CPU media={0:F2}% max={1:F2}% (de todos los nucleos, {2} nucleos), RAM max={3:F1} MB, CPU total={4:F2}s",
                        cpuN > 0 ? cpuSumPct / cpuN : 0, cpuMax, Environment.ProcessorCount, ramMax, (proc.TotalProcessorTime.TotalMilliseconds - cpuStart) / 1000.0));
                    Console.CancelKeyPress -= onCancel;
                    return exitCode;
                }
                catch (Exception e) { W("EXCEPCION: " + e.GetType().Name + ": " + e.Message); stop = true; return 1; }
                finally
                {
                    stop = true;
                    try { if (replayThread != null) replayThread.Join(2000); } catch (Exception) { }
                    try { if (started) W("Stop -> " + drv.Stop()); }
                    catch (Exception e) { W("Stop EXC " + e.Message); }
                    LiveClose();
                    try { if (created) W("DisposeBuffers -> " + drv.DisposeBuffers()); } catch (Exception e) { W("DisposeBuffers EXC " + e.Message); }
                    try { if (drv != null) { drv.ReleaseComAsioDriver(); W("ReleaseComAsioDriver OK"); } } catch (Exception e) { W("Release EXC " + e.Message); }
                    if (bufInfo != IntPtr.Zero) { Marshal.FreeHGlobal(bufInfo); bufInfo = IntPtr.Zero; }
                    if (wav != null) { try { WavHeader(wav, wavBytes, (int)cfg.ExpectedSampleRate); wav.Close(); W("WAV cerrado: " + wavBytes + " bytes de audio"); } catch (Exception e) { W("WAV EXC " + e.Message); } }
                    W("FIN");
                    try { logFile.Dispose(); } catch { }
                }
            }
        }
    }
}
