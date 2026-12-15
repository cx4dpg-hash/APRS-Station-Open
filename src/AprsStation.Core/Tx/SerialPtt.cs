using System.Text.RegularExpressions;
using AprsStation.Core.Model;

namespace AprsStation.Core.Tx;

/// <summary>Linea de control serie usada como PTT.</summary>
public enum PttLineKind { Rts, Dtr }

/// <summary>Que prueba hay de que la linea esta en un estado dado. <see cref="DriverReported"/> es lo que dice el CONTROLADOR de Windows: NO prueba que el
/// transmisor haya dejado de emitir (cable, adaptador, interfaz y equipo quedan fuera). <see cref="Electrical"/> exigiria una medicion real (p. ej. lazo de
/// retorno o instrumento) que hoy no existe, asi que ninguna linea real lo declara.</summary>
public enum PttConfirmation { Simulated, DriverReported, Electrical }

/// <summary>Puerto serie abierto en exclusiva, SOLO para gobernar RTS/DTR. Dispose cierra el puerto.</summary>
public interface ISerialControlPort : IDisposable
{
    void SetLine(PttLineKind line, bool high);
    /// <summary>Nivel que el CONTROLADOR dice tener en la linea (no es una medicion electrica). null = el controlador no permite leerlo.</summary>
    bool? DriverLevel(PttLineKind line);
    /// <summary>false si el puerto dejo de responder (adaptador retirado, controlador caido).</summary>
    bool IsAlive();
}

public interface ISerialControlPortFactory
{
    bool IsSimulated { get; }
    /// <summary>Abre el puerto con acceso exclusivo. Lanza excepcion si esta ocupado, no existe o no se puede abrir.</summary>
    ISerialControlPort OpenExclusive(string portName);
}

internal readonly record struct ArmResult(bool Ok, string Message);

/// <summary>Gancho interno del transporte: preparar el PTT ANTES de autorizar y soltarlo al desautorizar o bloquear.</summary>
internal interface IPttArmable
{
    bool IsArmed { get; }
    void Bind(TxController controller);
    ArmResult Arm(PttSettings settings);
    /// <summary>Deja las lineas inactivas y cierra el puerto. Lanza si no pudo dejarlas inactivas con lectura del controlador.</summary>
    void Disarm();
}

/// <summary>PTT por RTS o DTR de un puerto serie. Reglas:
/// <list type="bullet">
/// <item>Antes de autorizar (<c>Arm</c>, desde <c>TxController.Prepare</c>): abre en exclusiva, fuerza INMEDIATAMENTE ambas lineas a inactivo, espera a que se
/// asiente, lee el nivel del controlador y repite si cambio (muchos controladores suben DTR/RTS al abrir). Si no puede verificar el estado inactivo, NO se
/// arma y no hay TX. Un pulso durante la propia apertura no se puede evitar por software: se documenta.</item>
/// <item><c>Assert</c> solo funciona con el transporte armado, con una transmision del controlador en curso y con un perfil autorizado cuyo PTT coincide
/// con la configuracion armada (metodo, puerto, polaridad); si no, lanza excepcion y no toca la linea.</item>
/// <item><c>Release</c> esta siempre permitido. Si falla o el puerto se perdio, se cierra el puerto (el controlador suelta las lineas al cerrar) y se lanza
/// excepcion: la secuencia falla y el controlador queda Bloqueado.</item>
/// <item><c>ReadBack</c> es la lectura del CONTROLADOR: nunca se presenta como confirmacion electrica (<see cref="Confirmation"/>).</item>
/// </list></summary>
public sealed class SerialPttLine : IPttLine, IPttArmable
{
    private static readonly Regex ComRx = new("^COM[1-9][0-9]{0,2}$", RegexOptions.Compiled);

    private readonly ISerialControlPortFactory _factory; private readonly Action<int> _delay; private readonly int _settleMs;
    private readonly object _lk = new();
    private ISerialControlPort? _port; private TxController? _controller;
    private PttLineKind _line; private bool _invert; private string _portName = "";
    private bool _armed; private bool _faulted;

    public SerialPttLine(ISerialControlPortFactory factory, int settleMs = 100, Action<int>? delay = null)
    { _factory = factory; _settleMs = settleMs; _delay = delay ?? (ms => Thread.Sleep(ms)); }

    public bool IsSimulated => _factory.IsSimulated;
    public PttConfirmation Confirmation => _factory.IsSimulated ? PttConfirmation.Simulated : PttConfirmation.DriverReported;
    public bool Faulted { get { lock (_lk) return _faulted; } }

    void IPttArmable.Bind(TxController controller)
    { lock (_lk) { if (_controller != null) throw new InvalidOperationException("La línea PTT ya está unida a un controlador."); _controller = controller; } }

    /// <summary>true solo si esta armada, el puerto responde y AMBAS lineas siguen inactivas segun el controlador (comprobacion en vivo).</summary>
    public bool IsArmed
    {
        get
        {
            lock (_lk)
            {
                if (!_armed || _port == null) return false;
                try { return _port.IsAlive() && IdleVerified(_port); }
                catch (Exception) { return false; }
            }
        }
    }

    ArmResult IPttArmable.Arm(PttSettings s)
    {
        lock (_lk)
        {
            if (s.Method is not (PttMethod.SerialRts or PttMethod.SerialDtr)) return new ArmResult(false, "el método de PTT del perfil no es RTS ni DTR");
            var port = (s.SerialPort ?? "").Trim().ToUpperInvariant();
            if (!ComRx.IsMatch(port)) return new ArmResult(false, "puerto serie inválido");
            var line = s.Method == PttMethod.SerialRts ? PttLineKind.Rts : PttLineKind.Dtr;
            if (_armed && _port != null && port == _portName && line == _line && s.Invert == _invert && IsArmed) return new ArmResult(true, "PTT ya armado con lineas inactivas");
            CloseNoThrow();
            _line = line; _invert = s.Invert; _portName = port; _faulted = false;
            ISerialControlPort p;
            try { p = _factory.OpenExclusive(port); }
            catch (Exception e) { return new ArmResult(false, $"no se pudo abrir {port} en exclusiva: {e.Message}"); }
            _port = p;
            try
            {
                SetIdle(p);                                         // inmediatamente: el controlador pudo subir las lineas al abrir
                if (_settleMs > 0) _delay(_settleMs);
                if (!IdleVerified(p))
                {
                    SetIdle(p); if (_settleMs > 0) _delay(_settleMs);   // segundo intento: cambio de estado tras abrir
                    if (!IdleVerified(p)) { CloseNoThrow(); return new ArmResult(false, "no se pudo comprobar con el controlador que RTS y DTR estén inactivos: no se autoriza TX"); }
                }
            }
            catch (Exception e) { CloseNoThrow(); return new ArmResult(false, "error al dejar las líneas inactivas: " + e.Message); }
            _armed = true;
            return new ArmResult(true, $"{port} abierto en exclusiva; líneas inactivas según el controlador (no es una medición eléctrica)");
        }
    }

    public void Assert()
    {
        lock (_lk)
        {
            if (!_armed || _port == null) throw new InvalidOperationException("PTT no armado: no se activa.");
            var prof = _controller?.TransmittingProfile;
            if (prof == null) throw new InvalidOperationException("No hay una transmisión autorizada y en curso: el PTT no se activa.");
            var want = _line == PttLineKind.Rts ? PttMethod.SerialRts : PttMethod.SerialDtr;
            if (prof.Ptt.Method != want || !string.Equals((prof.Ptt.SerialPort ?? "").Trim(), _portName, StringComparison.OrdinalIgnoreCase) || prof.Ptt.Invert != _invert)
                throw new InvalidOperationException("El PTT del perfil autorizado no coincide con la línea armada: no se activa.");
            try
            {
                if (!_port.IsAlive()) throw new InvalidOperationException("el puerto serie dejó de responder");
                _port.SetLine(_line, !_invert);
                if (_port.DriverLevel(_line) != !_invert) throw new InvalidOperationException("el controlador no confirma la línea activa");
            }
            catch (Exception e)
            {
                _faulted = true; ReleaseOrClose();
                throw new InvalidOperationException("fallo al activar el PTT: " + e.Message, e);
            }
        }
    }

    public void Release()
    {
        lock (_lk)
        {
            if (_port == null) return;
            ReleaseOrClose(rethrow: true);
        }
    }

    public PttReadback ReadBack()
    {
        lock (_lk)
        {
            if (_port == null) return PttReadback.Unsupported;           // sin puerto abierto no hay nada que leer: la liberacion no es comprobable
            try
            {
                if (!_port.IsAlive()) { _faulted = true; CloseNoThrow(); return PttReadback.Unsupported; }
                var lvl = _port.DriverLevel(_line);
                return lvl == null ? PttReadback.Unsupported : lvl.Value == !_invert ? PttReadback.Asserted : PttReadback.Released;
            }
            catch (Exception) { _faulted = true; CloseNoThrow(); return PttReadback.Unsupported; }
        }
    }

    void IPttArmable.Disarm()
    {
        lock (_lk)
        {
            if (_port == null) { _armed = false; return; }
            Exception? err = null;
            try { SetIdle(_port); if (!IdleVerified(_port)) err = new InvalidOperationException("el controlador no confirma las líneas inactivas al cerrar"); }
            catch (Exception e) { err = e; }
            CloseNoThrow();                                                // cerrar siempre: es la ultima via de soltar las lineas
            if (err != null) throw new InvalidOperationException("no se pudo dejar el PTT inactivo con lectura del controlador: " + err.Message, err);
        }
    }

    // ------------------------------------------------------------------ internos (dentro del cerrojo)
    private bool IdleLevel(PttLineKind l) => l == _line ? _invert : false;          // la linea PTT: inactivo segun polaridad; la otra: siempre baja

    private void SetIdle(ISerialControlPort p)
    {
        p.SetLine(_line, IdleLevel(_line));
        var other = _line == PttLineKind.Rts ? PttLineKind.Dtr : PttLineKind.Rts;
        p.SetLine(other, IdleLevel(other));
    }

    private bool IdleVerified(ISerialControlPort p)
    {
        var a = p.DriverLevel(PttLineKind.Rts); var b = p.DriverLevel(PttLineKind.Dtr);
        return a == IdleLevel(PttLineKind.Rts) && b == IdleLevel(PttLineKind.Dtr);       // null (no legible) tampoco vale
    }

    private void ReleaseOrClose(bool rethrow = false)
    {
        var p = _port; if (p == null) return;
        try { p.SetLine(_line, _invert); return; }
        catch (Exception e)
        {
            _faulted = true; CloseNoThrow();
            if (rethrow) throw new InvalidOperationException("no se pudo soltar el PTT; el puerto se cerró para soltar las líneas: " + e.Message, e);
        }
    }

    private void CloseNoThrow()
    {
        var p = _port; _port = null; _armed = false;
        if (p == null) return;
        try { p.Dispose(); } catch (Exception) { }
    }
}

/// <summary>Fabrica simulada: ningun puerto real. Permite reproducir los cambios de estado al abrir, lineas pegadas, lectura no disponible y perdida del puerto.</summary>
public sealed class SimulatedSerialPortFactory : ISerialControlPortFactory
{
    private readonly TxEventLog? _log;
    public SimulatedSerialPortFactory(TxEventLog? log = null) { _log = log; }
    public bool IsSimulated => true;
    public bool RaiseLinesOnOpen { get; set; }            // el «controlador» sube RTS y DTR al abrir (comportamiento habitual)
    public bool ReadbackSupported { get; set; } = true;
    public bool StuckHigh { get; set; }                   // ignora las ordenes de bajar
    public bool FailOnOpen { get; set; }
    public bool FailOnSet { get; set; }
    public int Opens { get; private set; }
    public SimulatedSerialPort? Current { get; private set; }

    public ISerialControlPort OpenExclusive(string portName)
    {
        if (FailOnOpen) throw new IOException("puerto ocupado (simulado)");
        if (Current is { Closed: false }) throw new IOException("acceso exclusivo: el puerto ya está abierto");
        Opens++; _log?.Add("serial:abrir " + portName);
        return Current = new SimulatedSerialPort(this, _log);
    }
}

public sealed class SimulatedSerialPort : ISerialControlPort
{
    private readonly SimulatedSerialPortFactory _f; private readonly TxEventLog? _log;
    internal SimulatedSerialPort(SimulatedSerialPortFactory f, TxEventLog? log) { _f = f; _log = log; if (f.RaiseLinesOnOpen) { Rts = true; Dtr = true; } }
    public bool Rts { get; set; }
    public bool Dtr { get; set; }
    public bool Closed { get; private set; }
    public bool Lost { get; set; }
    public void SetLine(PttLineKind line, bool high)
    {
        if (Closed || Lost) throw new IOException("puerto no disponible (simulado)");
        if (_f.FailOnSet) throw new IOException("fallo simulado al cambiar la línea");
        _log?.Add($"serial:{(line == PttLineKind.Rts ? "rts" : "dtr")}={(high ? 1 : 0)}");
        if (!high && _f.StuckHigh) return;
        if (line == PttLineKind.Rts) Rts = high; else Dtr = high;
    }
    public bool? DriverLevel(PttLineKind line)
    {
        if (Closed || Lost) throw new IOException("puerto no disponible (simulado)");
        if (!_f.ReadbackSupported) return null;
        return line == PttLineKind.Rts ? Rts : Dtr;
    }
    public bool IsAlive() => !Closed && !Lost;
    public void Dispose() { if (Closed) return; Closed = true; _log?.Add("serial:cerrar"); }
}
