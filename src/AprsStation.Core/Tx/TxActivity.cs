using AprsStation.Core.Model;

namespace AprsStation.Core.Tx;

/// <summary>Etapas de una operacion de TX, en el orden en que ocurren. «Transmitido» SIGNIFICA SOLO que esta aplicacion entrego el audio y libero el PTT: NO que otra estacion lo recibiera.
/// <list type="bullet"><item><b>Requested</b>: solicitud aceptada por el controlador.</item><item><b>PttOn</b>: inicio efectivo (PTT activado).</item><item><b>AudioDelivered</b>: audio entregado al dispositivo.</item>
/// <item><b>AudioDone</b>: el dispositivo confirmo el fin de la reproduccion.</item><item><b>Finished</b>: finalizada LOCALMENTE (audio terminado y PTT liberado).</item>
/// <item><b>Cancelled</b>: cancelada o abandonada sin completar (p. ej. canal ocupado). <b>Failed</b>: error. <b>Refused</b>: solicitud rechazada antes de empezar (nunca llego a emitir).</item></list></summary>
public enum TxActivityStage { Requested, Refused, PttOn, AudioDelivered, AudioDone, Finished, Cancelled, Failed }

/// <summary>Lo que se sabe de la operacion al solicitarla: trama y contexto de configuracion. Sin credenciales ni autorizaciones.</summary>
public sealed record TxActivityContext(string Frame, string Kind, string Description, string Source, string Dest, string Via, string PacketType, string Content,
    double FrequencyMhz, string AudioDevice, string AudioChannel, string PttMethod, string PttPort, bool PttInvert, int LevelPercent, double PlannedSeconds, bool Simulated)
{
    /// <summary>Tipo de paquete APRS segun el primer caracter de la informacion (los mismos nombres que «Actividad APRS»).</summary>
    public static string PacketTypeOf(string info)
    {
        if (string.IsNullOrEmpty(info)) return "Vacío";
        return info[0] switch
        {
            '!' or '=' or '/' or '@' => "Posición", '`' or '\'' => "Mic-E", ':' => "Mensaje", ';' => "Objeto", ')' => "Ítem", '>' => "Estado", 'T' => "Telemetría", '_' => "Clima",
            '}' => "Tercero", '<' => "Capacidades", '?' => "Consulta", '$' => "NMEA", var c => "Otro (" + c + ")"
        };
    }

    public static TxActivityContext From(ValidatedFrame f, TxKind kind, string description, Profile p, int levelPercent, double plannedSeconds, bool simulated)
    {
        int colon = f.Text.IndexOf(':'); string info = colon >= 0 ? f.Text.Substring(colon + 1) : "";
        var ch = p.Audio.Output.Channels; string chan = ch == null || ch.Count == 0 ? "" : string.Join("+", ch.Select(c => c == 0 ? "izquierdo" : c == 1 ? "derecho" : "canal " + (c + 1)));
        return new TxActivityContext(f.Text, kind.ToString(), description ?? "", f.Source, f.Destination, string.Join(",", f.Digipeaters), PacketTypeOf(info), info, p.Radio.FrequencyMhz,
            p.Audio.Output.DeviceName ?? "", chan, p.Ptt.Method.ToString(), p.Ptt.SerialPort ?? "", p.Ptt.Invert, levelPercent, plannedSeconds, simulated);
    }
}

/// <summary>Hecho de una operacion. <see cref="OpId"/> es el identificador unico (el de la solicitud del controlador). <see cref="Context"/> solo viaja en la solicitud.</summary>
public sealed record TxActivityEvent(Guid OpId, DateTimeOffset At, TxActivityStage Stage, string Detail, TxActivityContext? Context = null, string? PttResult = null, string? AudioResult = null);

/// <summary>Destino de los hechos de TX (el motor lo lleva al almacen). NUNCA debe lanzar ni bloquear: quien lo llama esta en el reloj del controlador.</summary>
public interface ITxActivitySink { void Record(TxActivityEvent e); }
