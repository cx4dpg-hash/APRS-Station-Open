using System.Text.RegularExpressions;
using AprsStation.Core.Audio;
using AprsStation.Core.Model;

namespace AprsStation.Core.Validation;

public enum Severity { Warning, Error }

public sealed record Issue(Severity Severity, string Path, string Code, string Message)
{
    public override string ToString() => $"{Severity} {Path} [{Code}] {Message}";
}

public sealed class ValidationResult
{
    public List<Issue> Issues { get; } = new();
    public bool IsValid => !Issues.Any(i => i.Severity == Severity.Error);
    public IEnumerable<Issue> Errors => Issues.Where(i => i.Severity == Severity.Error);
    internal void Add(Severity s, string path, string code, string msg) => Issues.Add(new Issue(s, path, code, msg));
}

/// <summary>Validacion pura (sin E/S, sin hardware). Un perfil con errores no se guarda.</summary>
public static class ProfileValidator
{
    private static readonly Regex IdRx = new("^[a-z0-9][a-z0-9-]{0,39}$", RegexOptions.Compiled);
    private static readonly Regex CallRx = new("^[A-Z0-9]{3,6}$", RegexOptions.Compiled);
    private static readonly Regex ComRx = new("^COM[1-9][0-9]{0,2}$", RegexOptions.Compiled);
    private static readonly Regex HostRx = new("^[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?$", RegexOptions.Compiled);
    private static readonly Regex ViaRx = new("^[A-Z0-9]{1,6}(-[0-9]{1,2})?(,[A-Z0-9]{1,6}(-[0-9]{1,2})?){0,7}$", RegexOptions.Compiled);
    private static readonly Regex AliasRx = new("^[A-Z0-9]{1,6}(-[0-9])?$", RegexOptions.Compiled);
    public static readonly Regex SecretRefRx = new("^[a-z][a-z0-9._-]{0,63}$", RegexOptions.Compiled);
    private static readonly Regex FilterRx = new("^[\\x20-\\x7E]{0,200}$", RegexOptions.Compiled);

    /// <summary>Indicativos de relleno: nunca pueden transmitir ni conectarse a APRS-IS.</summary>
    public static readonly string[] PlaceholderCallsigns = { "N0CALL", "NOCALL", "MYCALL", "XXXXXX" };

    public static bool IsPlaceholder(string callsign) =>
        PlaceholderCallsigns.Contains((callsign ?? "").ToUpperInvariant());

    public static bool IsValidId(string id) => id != null && IdRx.IsMatch(id);

    public static ValidationResult Validate(Profile p)
    {
        var r = new ValidationResult();
        if (p == null) { r.Add(Severity.Error, "", "null", "Perfil nulo."); return r; }

        if (p.SchemaVersion != Profile.CurrentSchemaVersion)
            r.Add(Severity.Error, "schemaVersion", "schema", $"Version de esquema {p.SchemaVersion} no soportada (actual {Profile.CurrentSchemaVersion}).");
        if (!IsValidId(p.Id)) r.Add(Severity.Error, "id", "id", "Id invalido: minusculas, digitos y guiones, 1-40 caracteres, empieza por letra o digito.");
        if (string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 64) r.Add(Severity.Error, "name", "name", "Nombre vacio o de mas de 64 caracteres.");
        else if (p.Name.Any(char.IsControl)) r.Add(Severity.Error, "name", "name", "El nombre contiene caracteres de control.");
        if ((p.Notes ?? "").Length > 500) r.Add(Severity.Error, "notes", "notes", "Notas de mas de 500 caracteres.");
        if (!Enum.IsDefined(typeof(StationRole), p.Role)) r.Add(Severity.Error, "role", "enum", "Rol desconocido.");

        if (p.Station == null || p.Rx == null || p.Tx == null || p.Audio == null || p.Audio.Input == null || p.Audio.Output == null ||
            p.Ptt == null || p.AprsIs == null || p.Ports == null || p.Gps == null || p.ExternalTnc == null ||
            p.Tx.Safety == null || p.Tx.Digipeater == null || p.Tx.IgateToRf == null || p.Station.Location == null ||
            p.Station.Symbol == null || p.Station.Beacons == null || p.Radio == null)
        { r.Add(Severity.Error, "", "null", "Faltan secciones obligatorias del perfil."); return r; }

        Station(p, r); Rx(p, r); Audio(p, r); AsioSnapshots(p, r); Radio(p, r); Ptt(p, r); Tx(p, r); AprsIs(p, r); Ports(p, r); Peripherals(p, r); Role(p, r); PskReporter(p, r);
        return r;
    }

    private static void Station(Profile p, ValidationResult r)
    {
        var s = p.Station;
        var call = s.Callsign ?? "";
        if (!CallRx.IsMatch(call) || !call.Any(char.IsDigit) || !call.Any(char.IsLetter))
            r.Add(Severity.Error, "station.callsign", "callsign", "Indicativo inválido: 3-6 caracteres A-Z/0-9 con al menos una letra y un dígito, sin SSID.");
        else if (IsPlaceholder(call))
            r.Add(Severity.Warning, "station.callsign", "placeholder", "Indicativo ficticio: no podrá transmitir ni conectarse a APRS-IS.");
        if (s.Ssid < 0 || s.Ssid > 15) r.Add(Severity.Error, "station.ssid", "ssid", "SSID fuera de 0-15.");
        if ((s.Comment ?? "").Length > 43 || (s.Comment ?? "").Any(c => c < 0x20 || c > 0x7E))
            r.Add(Severity.Error, "station.comment", "comment", "Comentario: maximo 43 caracteres ASCII imprimibles.");

        var t = s.Symbol.Table ?? ""; var c = s.Symbol.Code ?? "";
        if (!(t.Length == 1 && (t == "/" || t == "\\" || Regex.IsMatch(t, "^[0-9A-Z]$")))) r.Add(Severity.Error, "station.symbol.table", "symbol", "Tabla de simbolos: '/', '\\' o un overlay A-Z/0-9.");
        if (!(c.Length == 1 && c[0] >= 33 && c[0] <= 126)) r.Add(Severity.Error, "station.symbol.code", "symbol", "Codigo de simbolo: un caracter ASCII 33-126.");

        var l = s.Location;
        if (!Enum.IsDefined(typeof(LocationMode), l.Mode)) r.Add(Severity.Error, "station.location.mode", "enum", "Modo de ubicacion desconocido.");
        if (l.Mode == LocationMode.Fixed)
        {
            if (double.IsNaN(l.Latitude) || l.Latitude < -90 || l.Latitude > 90) r.Add(Severity.Error, "station.location.latitude", "lat", "Latitud fuera de -90..90.");
            if (double.IsNaN(l.Longitude) || l.Longitude < -180 || l.Longitude > 180) r.Add(Severity.Error, "station.location.longitude", "lon", "Longitud fuera de -180..180.");
        }
        if (l.Ambiguity < 0 || l.Ambiguity > 4) r.Add(Severity.Error, "station.location.ambiguity", "ambiguity", "Ambiguedad fuera de 0-4.");
        if (l.AltitudeMeters is double a && (a < -500 || a > 100000)) r.Add(Severity.Error, "station.location.altitudeMeters", "altitude", "Altitud fuera de rango.");
        if (l.Mode == LocationMode.Gps && !p.Gps.Enabled) r.Add(Severity.Error, "station.location.mode", "gps", "Ubicacion por GPS pero el GPS esta desactivado.");

        var ids = new HashSet<string>();
        for (int i = 0; i < s.Beacons.Count; i++)
        {
            var b = s.Beacons[i]; var path = $"station.beacons[{i}]";
            if (!Regex.IsMatch(b.Id ?? "", "^[a-z0-9][a-z0-9-]{0,19}$")) r.Add(Severity.Error, path + ".id", "id", "Id de baliza invalido.");
            else if (!ids.Add(b.Id!)) r.Add(Severity.Error, path + ".id", "dup", "Id de baliza repetido.");
            if (!Enum.IsDefined(typeof(BeaconKind), b.Kind) || !Enum.IsDefined(typeof(BeaconDestination), b.SendTo)) r.Add(Severity.Error, path, "enum", "Tipo o destino de baliza desconocido.");
            if (b.DelaySeconds < 0 || b.DelaySeconds > 3600) r.Add(Severity.Error, path + ".delaySeconds", "range", "Retardo fuera de 0-3600 s.");
            if (b.IntervalSeconds < 60 || b.IntervalSeconds > 86400) r.Add(Severity.Error, path + ".intervalSeconds", "range", "Intervalo fuera de 60-86400 s.");
            else if (b.IntervalSeconds % 60 != 0) r.Add(Severity.Error, path + ".intervalSeconds", "range", "El intervalo debe ser multiplo de 60 s.");
            else if (b.Enabled && b.SendTo != BeaconDestination.AprsIs && b.IntervalSeconds < 600)
                r.Add(Severity.Warning, path + ".intervalSeconds", "etiquette", "Balizas por RF cada menos de 10 minutos saturan el canal.");
            if (!string.IsNullOrEmpty(b.Via) && !ViaRx.IsMatch(b.Via)) r.Add(Severity.Error, path + ".via", "via", "Ruta invalida (hasta 8 digipetidores separados por coma).");
            int maxComment = b.Kind == BeaconKind.Status ? 62 : 43;
            if ((b.Comment ?? "").Length > maxComment || (b.Comment ?? "").Any(ch => ch < 0x20 || ch > 0x7E)) r.Add(Severity.Error, path + ".comment", "comment", $"Comentario de baliza: maximo {maxComment} caracteres ASCII.");
            if ((b.Comment ?? "").Contains("<0x")) r.Add(Severity.Error, path + ".comment", "comment", "El comentario no puede contener «<0x» (secuencia de escape de la trama).");
            if (b.Kind == BeaconKind.Status && ((b.Comment ?? "").Contains('|') || (b.Comment ?? "").Contains('~'))) r.Add(Severity.Error, path + ".comment", "comment", "Una baliza de estado no puede contener «|» ni «~».");
            if (b.Symbol != null)
            {
                var bt = b.Symbol.Table ?? ""; var bc = b.Symbol.Code ?? "";
                if (!(bt.Length == 1 && (bt == "/" || bt == "\\" || Regex.IsMatch(bt, "^[0-9A-Z]$")))) r.Add(Severity.Error, path + ".symbol.table", "symbol", "Tabla de simbolos de la baliza: '/', '\\' o un overlay A-Z/0-9.");
                if (!(bc.Length == 1 && bc[0] >= 33 && bc[0] <= 126)) r.Add(Severity.Error, path + ".symbol.code", "symbol", "Codigo de simbolo de la baliza: un caracter ASCII 33-126.");
            }
            if (b.Kind == BeaconKind.Object)
            {
                if (!Regex.IsMatch(b.ObjectName ?? "", "^[A-Za-z0-9][A-Za-z0-9 -]{0,8}$")) r.Add(Severity.Error, path + ".objectName", "object", "Nombre de objeto: 1-9 caracteres A-Z, a-z, 0-9, espacio o guion (sin empezar por espacio).");
                var ol = b.ObjectLocation;
                if (ol == null || ol.Mode != LocationMode.Fixed || double.IsNaN(ol.Latitude) || ol.Latitude < -90 || ol.Latitude > 90 || double.IsNaN(ol.Longitude) || ol.Longitude < -180 || ol.Longitude > 180)
                    r.Add(Severity.Error, path + ".objectLocation", "object", "Baliza de objeto: se requiere una posicion fija valida del objeto.");
                else if (ol.Ambiguity < 0 || ol.Ambiguity > 4) r.Add(Severity.Error, path + ".objectLocation", "object", "Ambiguedad del objeto fuera de 0-4.");
            }
            if (b.Kind == BeaconKind.Status && string.IsNullOrWhiteSpace(string.IsNullOrEmpty(b.Comment) ? s.Comment : b.Comment)) r.Add(Severity.Error, path + ".comment", "status", "Baliza de estado sin texto (ni propio ni comentario de la estacion).");
            if (!b.Enabled) continue;
            if (b.Kind == BeaconKind.Position && l.Mode == LocationMode.None) r.Add(Severity.Error, path, "location", "Baliza de posicion activa sin ubicacion.");
            if (b.SendTo != BeaconDestination.AprsIs && !p.Tx.Enabled) r.Add(Severity.Warning, path + ".sendTo", "tx", "Baliza por RF activa con la transmisión apagada: no emitirá hasta encenderla.");
            if (b.SendTo != BeaconDestination.Rf && !p.AprsIs.Enabled) r.Add(Severity.Error, path + ".sendTo", "aprsis", "Baliza a APRS-IS activa con APRS-IS desactivado.");
        }
    }

    /// <summary>Lo que falte para informar es un AVISO: el motor arranca igual y dice por que no informa.</summary>
    private static void PskReporter(Profile p, ValidationResult r)
    {
        if (p.PskReporter is not { } s) return;
        int port = s.Service ? Reporting.PskService.Production.Port : s.EffectiveLocalPort();
        if (port < 1 || port > 65535) r.Add(Severity.Error, "pskReporter.localTestPort", "range", "PSK Reporter: puerto local de prueba fuera de 1-65535.");
        else if (!s.Service && (port == p.Ports.AudioUdp || (p.Ports.KissEnabled && port == p.Ports.Kiss))) r.Add(Severity.Error, "pskReporter.localTestPort", "conflict", "PSK Reporter: el puerto local de prueba coincide con un puerto del motor.");
        if (s.Enabled && Reporting.PskReceiver.From(p, "0", out var why) == null) r.Add(Severity.Warning, "pskReporter", "incomplete", "PSK Reporter no informará: " + why + ".");
    }

    private static void Rx(Profile p, ValidationResult r)
    {
        var rx = p.Rx;
        if (rx.ModemBaud != 300 && rx.ModemBaud != 1200 && rx.ModemBaud != 9600) r.Add(Severity.Error, "rx.modemBaud", "baud", "Velocidad de modem: 300, 1200 o 9600.");
        if (rx.FixBits < 0 || rx.FixBits > 2) r.Add(Severity.Error, "rx.fixBits", "fixbits", "FIX_BITS fuera de 0-2.");
        else if (rx.FixBits > 0) r.Add(Severity.Warning, "rx.fixBits", "fixbits", "FIX_BITS > 0 puede producir paquetes validos pero incorrectos; no subirlos a APRS-IS sin verificarlos.");
        if (rx.Enabled && p.Audio.Input.Api == AudioApi.None && !p.ExternalTnc.Enabled)
            r.Add(Severity.Error, "audio.input.api", "rx", "RX activo sin entrada de audio ni TNC externo.");
    }

    private static void Audio(Profile p, ValidationResult r)
    {
        Endpoint(p.Audio.Input, "audio.input", r);
        Endpoint(p.Audio.Output, "audio.output", r);
        var rxApi = AudioCapabilities.Get(p.Audio.Input.Api);
        if (p.Rx.Enabled && p.Audio.Input.Api != AudioApi.None)
        {
            if (rxApi.Rx == SupportLevel.Unsupported) r.Add(Severity.Error, "audio.input.api", "rx-api", $"{p.Audio.Input.Api} no soporta RX. {rxApi.Note}");
            else if (rxApi.Rx == SupportLevel.Planned) r.Add(Severity.Warning, "audio.input.api", "rx-api", $"{p.Audio.Input.Api}: RX aun no disponible. {rxApi.Note}");
        }
    }

    private static void Endpoint(AudioEndpoint e, string path, ValidationResult r)
    {
        if (!Enum.IsDefined(typeof(AudioApi), e.Api)) { r.Add(Severity.Error, path + ".api", "enum", "API de audio desconocida."); return; }
        if (e.SampleRate < 8000 || e.SampleRate > 192000) r.Add(Severity.Error, path + ".sampleRate", "range", "Frecuencia de muestreo fuera de 8000-192000.");
        if (e.BufferSize < 0 || e.BufferSize > 16384) r.Add(Severity.Error, path + ".bufferSize", "range", "Buffer fuera de 0-16384.");
        if (e.Channels == null || e.Channels.Count > 8 || e.Channels.Any(c => c < 0 || c > 127) || e.Channels.Distinct().Count() != e.Channels.Count)
            r.Add(Severity.Error, path + ".channels", "channels", "Canales: hasta 8 indices distintos entre 0 y 127.");
        if ((e.DeviceName ?? "").Length > 128 || (e.DeviceId ?? "").Length > 256 || (e.DeviceName ?? "").Any(char.IsControl) || (e.DeviceId ?? "").Any(char.IsControl))
            r.Add(Severity.Error, path, "device", "Nombre o id de dispositivo demasiado largo o con caracteres de control.");
        if (e.Api is AudioApi.WinMM or AudioApi.Wasapi or AudioApi.Asio && string.IsNullOrWhiteSpace(e.DeviceName) && string.IsNullOrWhiteSpace(e.DeviceId))
            r.Add(Severity.Error, path, "device", $"{e.Api} requiere elegir un dispositivo.");
        if (e.Api == AudioApi.WinMM && (e.DeviceName ?? "").Length > 31)
            r.Add(Severity.Warning, path + ".deviceName", "winmm31", "WinMM trunca los nombres a 31 caracteres; Dire Wolf busca por subcadena.");
    }

    private static void AsioSnapshots(Profile p, ValidationResult r)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = p.Audio.AsioDrivers ?? new List<AsioDriverSnapshot>();
        for (int i = 0; i < list.Count; i++)
        {
            var s = list[i]; var path = $"audio.asioDrivers[{i}]";
            if (s == null || string.IsNullOrWhiteSpace(s.DriverId) || s.DriverId.Length > 64) { r.Add(Severity.Error, path, "asio-snapshot", "Id de driver ASIO vacío o demasiado largo."); continue; }
            if (!ids.Add(s.DriverId)) r.Add(Severity.Error, path, "asio-snapshot", "Driver ASIO repetido.");
            if (s.Inputs < 0 || s.Inputs > 128 || s.Outputs < 0 || s.Outputs > 128) r.Add(Severity.Error, path, "asio-snapshot", "Cantidad de canales fuera de 0-128.");
            if ((s.InputNames?.Count ?? -1) != s.Inputs || (s.OutputNames?.Count ?? -1) != s.Outputs) r.Add(Severity.Error, path, "asio-snapshot", "Los nombres de canal no coinciden con la cantidad.");
            else if (s.InputNames!.Concat(s.OutputNames!).Any(n => n == null || n.Length > 64 || n.Any(char.IsControl))) r.Add(Severity.Error, path, "asio-snapshot", "Nombre de canal inválido.");
            if (s.SampleRate < 8000 || s.SampleRate > 192000) r.Add(Severity.Error, path, "asio-snapshot", "Frecuencia fuera de rango.");
            if ((s.DriverName ?? "").Length > 128 || (s.DriverName ?? "").Any(char.IsControl)) r.Add(Severity.Error, path, "asio-snapshot", "Nombre de driver inválido.");
        }
    }

    private static void Ptt(Profile p, ValidationResult r)
    {
        var t = p.Ptt;
        if (!Enum.IsDefined(typeof(PttMethod), t.Method)) { r.Add(Severity.Error, "ptt.method", "enum", "Metodo de PTT desconocido."); return; }
        if ((t.Method == PttMethod.SerialRts || t.Method == PttMethod.SerialDtr) && !ComRx.IsMatch(t.SerialPort ?? ""))
            r.Add(Severity.Error, "ptt.serialPort", "serial", "PTT serie: puerto 'COMn' obligatorio.");
        if ((t.HidDevice ?? "").Length > 256 || (t.HidDevice ?? "").Any(char.IsControl)) r.Add(Severity.Error, "ptt.hidDevice", "hid", "Dispositivo HID invalido.");
        if (t.Method == PttMethod.Hamlib && p.Tx.Enabled) r.Add(Severity.Error, "ptt.method", "hamlib", "PTT por CAT/Hamlib aun no esta soportado.");
        if (t.Method == PttMethod.Cm108 && p.Tx.Enabled) r.Add(Severity.Error, "ptt.method", "cm108", "PTT CM108 aun no esta soportado (Dire Wolf en Windows exige la ruta HID explicita).");
        if ((t.Method == PttMethod.SerialRts || t.Method == PttMethod.SerialDtr) && ComRx.IsMatch(t.SerialPort ?? ""))
        {
            // Un mismo puerto COM no puede servir a dos funciones: un PTT compartido con GPS o TNC podria activarse por error.
            if (p.Gps.Enabled && string.Equals(p.Gps.SerialPort, t.SerialPort, StringComparison.OrdinalIgnoreCase)) r.Add(Severity.Error, "ptt.serialPort", "com-shared", "El puerto del PTT es el mismo que el del GPS.");
            if (p.ExternalTnc.Enabled && p.ExternalTnc.Transport == TncTransport.Serial && string.Equals(p.ExternalTnc.SerialPort, t.SerialPort, StringComparison.OrdinalIgnoreCase))
                r.Add(Severity.Error, "ptt.serialPort", "com-shared", "El puerto del PTT es el mismo que el del TNC externo.");
        }
    }

    private static void Radio(Profile p, ValidationResult r)
    {
        var rd = p.Radio;
        if ((rd.Name ?? "").Length > 64 || (rd.Name ?? "").Any(char.IsControl)) r.Add(Severity.Error, "radio.name", "radio-name", "Nombre del transceptor: máximo 64 caracteres, sin caracteres de control.");
        if (double.IsNaN(rd.FrequencyMhz) || rd.FrequencyMhz < 0 || rd.FrequencyMhz > 1300 || (rd.FrequencyMhz > 0 && rd.FrequencyMhz < 0.1))
            r.Add(Severity.Error, "radio.frequencyMhz", "frequency", "Frecuencia: 0 (sin indicar) o entre 0,1 y 1300 MHz.");
        else if (p.Tx.Enabled && rd.FrequencyMhz == 0)
            r.Add(Severity.Error, "radio.frequencyMhz", "freq-required", "Indique la frecuencia de operación antes de habilitar TX.");
    }

    private static void Tx(Profile p, ValidationResult r)
    {
        var tx = p.Tx; var sf = tx.Safety;
        if (tx.TxDelayMs < 0 || tx.TxDelayMs > 2000 || tx.TxTailMs < 0 || tx.TxTailMs > 1000) r.Add(Severity.Error, "tx", "range", "TxDelay 0-2000 ms y TxTail 0-1000 ms.");
        if (tx.AudioLevelPercent < 5 || tx.AudioLevelPercent > 100) r.Add(Severity.Error, "tx.audioLevelPercent", "level-range", "El nivel del audio TX debe estar entre 5 y 100 %.");
        if (tx.QuietSeconds < 1 || tx.QuietSeconds > 60) r.Add(Severity.Error, "tx.quietSeconds", "quiet-range", "La espera de silencio APRS debe estar entre 1 y 60 s.");
        if (sf.MaxTransmitSeconds < 1 || sf.MaxTransmitSeconds > 30) r.Add(Severity.Error, "tx.safety.maxTransmitSeconds", "range", "Tope de una transmision: 1-30 s.");
        if (sf.MinSecondsBetweenTransmissions < 0 || sf.MinSecondsBetweenTransmissions > 3600) r.Add(Severity.Error, "tx.safety.minSecondsBetweenTransmissions", "range", "Separacion minima: 0-3600 s.");
        if (sf.MaxTransmissionsPerHour < 1 || sf.MaxTransmissionsPerHour > 360) r.Add(Severity.Error, "tx.safety.maxTransmissionsPerHour", "range", "Transmisiones por hora: 1-360.");
        if (tx.IgateToRf.MaxPerMinute < 1 || tx.IgateToRf.MaxPerMinute > 10) r.Add(Severity.Error, "tx.igateToRf.maxPerMinute", "range", "IS->RF: 1-10 por minuto.");
        if (sf.MinSecondsBetweenTransmissions >= 0 && sf.MinSecondsBetweenTransmissions < 10) r.Add(Severity.Warning, "tx.safety.minSecondsBetweenTransmissions", "aggressive", "Separación mínima menor de 10 s: riesgo de saturar el canal.");
        if (sf.MaxTransmissionsPerHour > 60 && sf.MaxTransmissionsPerHour <= 360) r.Add(Severity.Warning, "tx.safety.maxTransmissionsPerHour", "aggressive", "Más de 60 transmisiones por hora: riesgo de saturar el canal.");
        foreach (var a in tx.Digipeater.Aliases ?? new List<string>())
            if (!AliasRx.IsMatch(a ?? "")) r.Add(Severity.Error, "tx.digipeater.aliases", "alias", $"Alias invalido: '{a}'.");

        var dg = tx.Digipeater;
        if (dg.MaxPerMinute < 1 || dg.MaxPerMinute > 20) r.Add(Severity.Error, "tx.digipeater.maxPerMinute", "range", "Digipeater: 1-20 retransmisiones por minuto.");
        if (dg.EffectivePerHour() < 1 || dg.EffectivePerHour() > 360) r.Add(Severity.Error, "tx.digipeater.maxPerHour", "range", "Digipeater: 1-360 retransmisiones por hora.");
        if (dg.EffectiveExpirySeconds() < 2 || dg.EffectiveExpirySeconds() > 30) r.Add(Severity.Error, "tx.digipeater.expirySeconds", "range", "Digipeater: caducidad de 2 a 30 s.");
        if (dg.EffectiveMaxHops() < 1 || dg.EffectiveMaxHops() > 7) r.Add(Severity.Error, "tx.digipeater.maxHops", "range", "Digipeater: 1-7 saltos pedidos por ruta.");
        foreach (var x in dg.EffectiveExcluded())
            if (!Engine.Digipeater.IsExclusion(x)) r.Add(Severity.Error, "tx.digipeater.excluded", "callsign", $"Indicativo excluido no válido: '{x}' (p. ej. QX1HH o QX1HH-2).");
        foreach (var a in dg.EffectiveAliases())
            if (System.Text.RegularExpressions.Regex.Match(a ?? "", "^WIDE([1-7])-([1-7])$") is { Success: true } wm)
            {
                if (wm.Groups[2].Value[0] > wm.Groups[1].Value[0]) r.Add(Severity.Error, "tx.digipeater.aliases", "alias", $"Ruta no válida: '{a}' pide más saltos que su nivel.");
                else if (wm.Groups[1].Value[0] > '2') r.Add(Severity.Warning, "tx.digipeater.aliases", "wide", $"'{a}' es una ruta muy amplia: puede saturar el canal.");
            }
        if (dg.Enabled && !tx.Enabled) r.Add(Severity.Warning, "tx.digipeater.enabled", "tx-off", "Digipeater activo con la transmisión apagada: no retransmitirá hasta encenderla.");
        if (dg.Enabled && p.ExternalTnc.Enabled) r.Add(Severity.Warning, "tx.digipeater.enabled", "tnc", "El digipeater no está disponible con TNC KISS externo: no hay detección de canal ocupado.");
        if (dg.Enabled && !p.Rx.Enabled) r.Add(Severity.Warning, "tx.digipeater.enabled", "rx", "Digipeater sin recepción activa: no tiene qué retransmitir.");
        if (tx.IgateToRf.Enabled && !p.AprsIs.Enabled) r.Add(Severity.Error, "tx.igateToRf.enabled", "tx", "IS->RF exige APRS-IS activo.");
        else if (tx.IgateToRf.Enabled && !tx.Enabled) r.Add(Severity.Warning, "tx.igateToRf.enabled", "tx-off", "IS->RF activo con la transmisión apagada: no reenviará hasta encenderla.");

        if (!tx.Enabled) return;
        if (!tx.LicenseAcknowledged) r.Add(Severity.Error, "tx.licenseAcknowledged", "license", "Debe confirmarse que el titular posee licencia vigente para este indicativo.");
        if (IsPlaceholder(p.Station.Callsign)) r.Add(Severity.Error, "station.callsign", "placeholder", "Un indicativo ficticio no puede transmitir.");
        var o = p.Audio.Output; var info = AudioCapabilities.Get(o.Api);
        if (o.Api == AudioApi.None) r.Add(Severity.Error, "audio.output.api", "tx-api", "TX activo sin salida de audio.");
        else if (info.Tx != SupportLevel.Supported) r.Add(Severity.Error, "audio.output.api", "tx-api", $"{o.Api} no puede usarse para TX todavia. {info.Note}");
        if (p.Ptt.Method == PttMethod.None) r.Add(Severity.Error, "ptt.method", "ptt", "TX activo sin metodo de PTT (use Vox de forma explicita si corresponde).");
        if (!p.Rx.Enabled) r.Add(Severity.Warning, "rx.enabled", "rx", "TX sin RX: no se podra escuchar el canal antes de transmitir.");
    }

    private static void AprsIs(Profile p, ValidationResult r)
    {
        var a = p.AprsIs;
        if (a.Port < 1 || a.Port > 65535) r.Add(Severity.Error, "aprsIs.port", "port", "Puerto fuera de 1-65535.");
        if (!HostRx.IsMatch(a.Host ?? "")) r.Add(Severity.Error, "aprsIs.host", "host", "Servidor invalido.");
        if (!FilterRx.IsMatch(a.Filter ?? "")) r.Add(Severity.Error, "aprsIs.filter", "filter", "Filtro invalido.");
        if (!string.IsNullOrEmpty(a.SecretRef) && !SecretRefRx.IsMatch(a.SecretRef))
            r.Add(Severity.Error, "aprsIs.secretRef", "secretref", "SecretRef debe ser un nombre (letra inicial, minusculas/digitos/._-), no un passcode.");
        if (!a.Enabled) return;
        if (string.IsNullOrEmpty(a.SecretRef)) r.Add(Severity.Error, "aprsIs.secretRef", "secretref", "APRS-IS activo sin referencia al passcode.");
        if (IsPlaceholder(p.Station.Callsign)) r.Add(Severity.Error, "station.callsign", "placeholder", "Un indicativo ficticio no puede conectarse a APRS-IS.");
    }

    private static void Ports(Profile p, ValidationResult r)
    {
        var n = p.Ports;
        foreach (var (v, name) in new[] { (n.AudioUdp, "ports.audioUdp"), (n.Kiss, "ports.kiss") })
        {
            if (v != 0 && (v < 1024 || v > 65535)) r.Add(Severity.Error, name, "port", "Puerto 0 (automatico) o 1024-65535.");
        }
        if (n.AudioUdp != 0 && n.AudioUdp == n.Kiss && n.KissEnabled) r.Add(Severity.Error, "ports.kiss", "port", "El puerto KISS coincide con el de audio.");
        if (n.KissEnabled) r.Add(Severity.Warning, "ports.kissEnabled", "kiss-not-generated", "El puerto KISS no se genera: Dire Wolf se usa solo para recepción y no ofrece interfaces capaces de solicitar TX.");
    }

    private static void Peripherals(Profile p, ValidationResult r)
    {
        var g = p.Gps;
        if (g.BaudRate < 1200 || g.BaudRate > 115200) r.Add(Severity.Error, "gps.baudRate", "baud", "Baudios GPS: 1200-115200.");
        if (g.Enabled && !ComRx.IsMatch(g.SerialPort ?? "")) r.Add(Severity.Error, "gps.serialPort", "serial", "GPS activo sin puerto 'COMn'.");
        if (g.Enabled && p.ExternalTnc.Enabled && p.ExternalTnc.Transport == TncTransport.Serial && string.Equals(g.SerialPort, p.ExternalTnc.SerialPort, StringComparison.OrdinalIgnoreCase)) r.Add(Severity.Error, "gps.serialPort", "com-shared", "El puerto del GPS es el mismo que el del TNC externo.");
        var t = p.ExternalTnc;
        if (t.Port < 1 || t.Port > 65535) r.Add(Severity.Error, "externalTnc.port", "port", "Puerto fuera de 1-65535.");
        if (t.BaudRate < 1200 || t.BaudRate > 115200) r.Add(Severity.Error, "externalTnc.baudRate", "baud", "Baudios TNC: 1200-115200.");
        if (t.KissPort < 0 || t.KissPort > 15) r.Add(Severity.Error, "externalTnc.kissPort", "range", "Puerto KISS: 0-15.");
        if (t.Enabled && t.Transport == TncTransport.Tcp && !(string.Equals(t.Host, "localhost", StringComparison.OrdinalIgnoreCase) || (System.Net.IPAddress.TryParse(t.Host ?? "", out var tip) && System.Net.IPAddress.IsLoopback(tip)))) r.Add(Severity.Warning, "externalTnc.host", "tnc-remote", "TNC en otro equipo (" + t.Host + "): la conexión TCP es de solo lectura (cliente) y sin cifrar; asegúrese de que la red es de confianza.");
        if (t.Enabled && p.Audio.Input.Api != AudioApi.None) r.Add(Severity.Warning, "externalTnc.enabled", "tnc-audio-unused", "Con TNC KISS la recepción NO usa el audio ni Dire Wolf: la entrada de audio del perfil se conserva pero no se abre. Las dos fuentes son alternativas.");
        if (t.Enabled) r.Add(Severity.Warning, "externalTnc.enabled", "tnc-autonomous", "TNC externo: solo se recibe por el. Un TNC puede transmitir por su cuenta (balizas, digipetidor, PTT propio) y APRS Station no lo controla ni puede impedirlo; la recepcion por Dire Wolf queda desactivada mientras este activo.");
        if (t.Enabled && t.Transport == TncTransport.Tcp && !HostRx.IsMatch(t.Host ?? "")) r.Add(Severity.Error, "externalTnc.host", "host", "Host invalido.");
        if (t.Enabled && t.Transport == TncTransport.Serial && !ComRx.IsMatch(t.SerialPort ?? "")) r.Add(Severity.Error, "externalTnc.serialPort", "serial", "TNC serie sin puerto 'COMn'.");
    }

    private static void Role(Profile p, ValidationResult r)
    {
        // Contradicciones = error. Requisitos que se completan en otros pasos del asistente (APRS-IS, habilitar TX) = aviso:
        // un perfil a medias puede guardarse, pero no operar en ese modo hasta completarlo.
        bool tx = p.Tx.Enabled;
        const string needTx = "requiere TX habilitado; mientras esté deshabilitado el perfil solo recibe.";
        switch (p.Role)
        {
            case StationRole.Monitor:
                if (tx || p.Tx.IgateToRf.Enabled || p.Tx.Digipeater.Enabled) r.Add(Severity.Error, "role", "role", "Modo monitor: TX, IS->RF y digipetidor deben estar desactivados.");
                break;
            case StationRole.RxOnlyIgate:
                if (tx || p.Tx.IgateToRf.Enabled || p.Tx.Digipeater.Enabled) r.Add(Severity.Error, "role", "role", "iGate de solo recepcion: TX, IS->RF y digipetidor deben estar desactivados.");
                if (!p.AprsIs.Enabled) r.Add(Severity.Warning, "role", "role-incomplete", "iGate: APRS-IS aún no está activo; no reenviará paquetes hasta configurarlo.");
                break;
            case StationRole.Igate:
                if (!p.AprsIs.Enabled) r.Add(Severity.Warning, "role", "role-incomplete", "iGate bidireccional: APRS-IS aún no está activo.");
                if (!tx) r.Add(Severity.Warning, "role", "role-needs-tx", "iGate bidireccional " + needTx);
                else if (!p.Tx.IgateToRf.Enabled) r.Add(Severity.Warning, "role", "role-incomplete", "iGate bidireccional sin IS->RF activo: funciona como iGate de solo recepción.");
                break;
            case StationRole.Digipeater:
                if (!tx) r.Add(Severity.Warning, "role", "role-needs-tx", "Digipetidor " + needTx);
                else if (!p.Tx.Digipeater.Enabled) r.Add(Severity.Warning, "role", "role-incomplete", "Perfil digipeater con el digipeater apagado: no retransmite.");
                break;
            case StationRole.BidirectionalStation:
                if (!tx) r.Add(Severity.Warning, "role", "role-needs-tx", "Estación bidireccional " + needTx);
                break;
            case StationRole.Tracker:
                if (p.Station.Location.Mode == LocationMode.None) r.Add(Severity.Error, "role", "role", "Tracker: requiere ubicacion fija o GPS.");
                break;
        }
    }
}
