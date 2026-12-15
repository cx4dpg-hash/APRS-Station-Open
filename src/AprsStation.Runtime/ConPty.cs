using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AprsStation.Runtime;

/// <summary>Proceso hijo con ConPTY (seudoconsola de Windows): con la salida estandar redirigida a una tuberia Dire Wolf almacena su salida en bloques; con una consola real escribe cada linea al momento.
/// Solo se lee la salida; la entrada de la consola no se usa (el audio de reproduccion entra por redireccion del shell, igual que en el piloto).</summary>
internal sealed class ConPtyProcess : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct Coord { public short X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfo { public int cb; public IntPtr lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfoEx { public StartupInfo StartupInfo; public IntPtr lpAttributeList; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CreatePipe(out SafeFileHandle r, out SafeFileHandle w, IntPtr attrs, int size);
    [DllImport("kernel32.dll")] private static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr hPc);
    [DllImport("kernel32.dll")] private static extern void ClosePseudoConsole(IntPtr hPc);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attr, IntPtr value, IntPtr cb, IntPtr prev, IntPtr ret);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool CreateProcessW(string? app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string? cwd, ref StartupInfoEx si, out ProcessInformation pi);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    private const uint ExtendedStartupInfoPresent = 0x00080000; private static readonly IntPtr PseudoConsoleAttr = (IntPtr)0x00020016;
    private IntPtr _pc, _hProc, _hThread, _attrs; private FileStream? _out, _inS; private SafeFileHandle? _inW; private bool _disposed;
    public int ProcessId { get; private set; }
    public Stream Output => _out ?? throw new ObjectDisposedException(nameof(ConPtyProcess));

    public static ConPtyProcess Start(string commandLine, string workingDir, short columns = 1000, short rows = 40, bool receiveOnlyVerified = false)
    {
        if (!receiveOnlyVerified) AprsStation.Core.Safety.Isolation.RequireNoDevice("proceso de radio/audio");
        var p = new ConPtyProcess();
        try { p.Launch(commandLine, workingDir, columns, rows); return p; } catch { p.Dispose(); throw; }
    }

    private void Launch(string commandLine, string cwd, short cols, short rows)
    {
        if (!CreatePipe(out var inR, out var inW, IntPtr.Zero, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!CreatePipe(out var outR, out var outW, IntPtr.Zero, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        _inW = inW;
        int hr = CreatePseudoConsole(new Coord { X = cols, Y = rows }, inR, outW, 0, out _pc);
        inR.Dispose(); outW.Dispose();                                                                           // la seudoconsola conserva sus copias
        if (hr != 0) throw new Win32Exception(hr, "CreatePseudoConsole");
        _out = new FileStream(outR, FileAccess.Read, 4096, false);
        IntPtr size = IntPtr.Zero; InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        _attrs = Marshal.AllocHGlobal(size);
        if (!InitializeProcThreadAttributeList(_attrs, 1, 0, ref size) || !UpdateProcThreadAttribute(_attrs, 0, PseudoConsoleAttr, _pc, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var si = new StartupInfoEx { lpAttributeList = _attrs }; si.StartupInfo.cb = Marshal.SizeOf<StartupInfoEx>();
        si.StartupInfo.dwFlags = 0x100;                                                                          // STARTF_USESTDHANDLES con manejadores nulos: el hijo usa la seudoconsola, no los manejadores redirigidos del padre
        if (!CreateProcessW(null, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false, ExtendedStartupInfoPresent, IntPtr.Zero, cwd, ref si, out var pi)) throw new Win32Exception(Marshal.GetLastWin32Error());
        _hProc = pi.hProcess; _hThread = pi.hThread; ProcessId = pi.dwProcessId;
    }

    public bool WaitForExit(int ms) => _hProc != IntPtr.Zero && WaitForSingleObject(_hProc, (uint)ms) == 0;
    public bool HasExited => WaitForExit(0);
    public int ExitCode => _hProc != IntPtr.Zero && GetExitCodeProcess(_hProc, out var c) ? unchecked((int)c) : -1;

    /// <summary>Termina SOLO el proceso lanzado (por su manejador, nunca por nombre).</summary>
    public void Kill() { if (_hProc != IntPtr.Zero && !HasExited) TerminateProcess(_hProc, 1); }

    /// <summary>Envia Ctrl+C a la consola del hijo (caracter 0x03 por la entrada de la seudoconsola): parada ordenada de un proceso que atiende CancelKeyPress.</summary>
    public void SendCtrlC()
    {
        if (_inW == null || _inW.IsClosed || _disposed) return;
        try { _inS ??= new FileStream(_inW, FileAccess.Write, 1, false); _inS.WriteByte(3); _inS.Flush(); } catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        try { Kill(); } catch (Exception) { }
        // ClosePseudoConsole puede bloquear si nadie drena la salida: se cierra en un hilo mientras el lector sigue leyendo
        if (_pc != IntPtr.Zero) { var pc = _pc; var t = new Thread(() => ClosePseudoConsole(pc)) { IsBackground = true }; t.Start(); t.Join(3000); _pc = IntPtr.Zero; }
        try { _inS?.Dispose(); _inW?.Dispose(); } catch (Exception) { }
        if (_attrs != IntPtr.Zero) { DeleteProcThreadAttributeList(_attrs); Marshal.FreeHGlobal(_attrs); _attrs = IntPtr.Zero; }
        if (_hThread != IntPtr.Zero) CloseHandle(_hThread);
        if (_hProc != IntPtr.Zero) CloseHandle(_hProc);
        try { _out?.Dispose(); } catch (Exception) { }
    }
}

/// <summary>Convierte la salida de ConPTY (UTF-8 con secuencias VT) en lineas de texto. ConPTY no envia texto "corrido": repinta la fila inferior y la actualiza por partes con CSI fila;columna H,
/// por lo que se mantiene la fila actual como un buffer con cursor: el texto se escribe en la columna indicada (sobrescribe), un cambio de fila o un salto de linea cierra la fila y el resto de secuencias se descarta.
/// Opcionalmente guarda los bytes crudos.</summary>
internal sealed class VtLineReader : TextReader
{
    private readonly Stream _s; private readonly Stream? _raw; private readonly Decoder _dec = new UTF8Encoding(false).GetDecoder();
    private readonly Queue<string> _lines = new(); private readonly List<char> _row = new(); private int _col; private int _state; private readonly StringBuilder _csi = new(); private int _rowNo = -1;
    public long RawBytes { get; private set; }
    public VtLineReader(Stream s, Stream? raw = null) { _s = s; _raw = raw; }

    public override string? ReadLine()
    {
        var buf = new byte[4096]; var chars = new char[4096];
        while (_lines.Count == 0)
        {
            int n; try { n = _s.Read(buf, 0, buf.Length); } catch (IOException) { n = 0; } catch (ObjectDisposedException) { n = 0; }
            if (n <= 0) { if (_row.Count > 0) { EndLine(); continue; } return null; }
            RawBytes += n; _raw?.Write(buf, 0, n); _raw?.Flush();
            int c = _dec.GetChars(buf, 0, n, chars, 0);
            for (int i = 0; i < c; i++) Push(chars[i]);
        }
        return _lines.Dequeue();
    }

    private void EndLine() { var t = new string(_row.ToArray()).TrimEnd(); if (t.Length > 0) _lines.Enqueue(t); _row.Clear(); _col = 0; }

    private void Put(char ch) { while (_row.Count < _col) _row.Add(' '); if (_col < _row.Count) _row[_col] = ch; else _row.Add(ch); _col++; }

    private void Push(char ch)
    {
        switch (_state)
        {
            case 0:
                if (ch == (char)27) _state = 1;
                else if (ch == (char)10) EndLine();
                else if (ch == (char)13) _col = 0;
                else if (ch == (char)7) { }
                else Put(ch);
                break;
            case 1: _csi.Clear(); if (ch == '[') _state = 2; else if (ch == ']') _state = 3; else _state = 0; break;      // ESC [ = CSI, ESC ] = OSC, otro = secuencia de 2 caracteres
            case 2:
                if (ch >= '@' && ch <= '~')
                {
                    _state = 0;
                    if (ch == 'H' || ch == 'f')                                                                           // posicion del cursor
                    {
                        var parts = _csi.ToString().Split(';'); int row = int.TryParse(parts[0], out var r) ? r : 1; int col = parts.Length > 1 && int.TryParse(parts[1], out var c) ? c : 1;
                        if (row != _rowNo) EndLine();                                                                    // fila distinta = fila nueva
                        _rowNo = row; _col = Math.Max(0, col - 1);
                    }
                }
                else _csi.Append(ch);
                break;
            case 3: if (ch == (char)7) _state = 0; else if (ch == (char)27) _state = 4; break;
            case 4: _state = 0; break;                                                                                    // ESC \ termina el OSC
        }
    }
}
