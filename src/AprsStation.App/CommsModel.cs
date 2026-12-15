// Comunicaciones (Encargo 03): modelo de conversaciones y estados de entrega. Funciones puras sobre las filas de mensajes que YA entrega el gestor de mensajeria (MessagesView/MessageManager + SQLite);
// no es otra fuente de eventos APRS: el trafico de terceros y las observaciones originales siguen en el Registro.
using System;
using System.Collections.Generic;
using System.Linq;

namespace AprsStation.App
{
    /// <summary>Una conversacion: UN corresponsal con su indicativo COMPLETO (con SSID; «QX1HH-1» y «QX1HH-9» nunca se fusionan). Solo contiene mensajes dirigidos a esta estacion y enviados por ella.</summary>
    internal sealed class Conv
    {
        public string Peer = ""; public List<MsgRow> Msgs = new List<MsgRow>(); public int Unread; public bool Empty => Msgs.Count == 0;
        public MsgRow Last { get { return Msgs.Count == 0 ? null : Msgs[Msgs.Count - 1]; } }
        public long LastMs { get { return Msgs.Count == 0 ? 0 : Msgs[Msgs.Count - 1].CreatedMs; } }
        /// <summary>Medios por los que se intercambio con este corresponsal: «RF», «APRS-IS» o «RF + APRS-IS».</summary>
        public string Media { get { bool rf = Msgs.Any(m => m.Transport == "RF"), ip = Msgs.Any(m => m.Transport != "RF"); return rf && ip ? "RF + APRS-IS" : rf ? "RF" : ip ? "APRS-IS" : ""; } }
    }

    internal static class ConvModel
    {
        /// <summary>Agrupa por corresponsal (indicativo completo, sin distinguir mayusculas) y ordena por la ultima actividad. «Sin leer» = recibidos mas recientes que la ultima lectura de ESA conversacion.</summary>
        public static List<Conv> Build(IEnumerable<MsgRow> rows, Func<string, long> lastRead, IEnumerable<string> extraPeers = null)
        {
            var d = new Dictionary<string, Conv>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows.OrderBy(x => x.CreatedMs).ThenBy(x => x.Id, StringComparer.Ordinal)) { if (r.Peer.Length == 0) continue; Conv c; if (!d.TryGetValue(r.Peer, out c)) { c = new Conv { Peer = r.Peer.ToUpperInvariant() }; d[r.Peer] = c; } c.Msgs.Add(r); }
            if (extraPeers != null) foreach (var p in extraPeers) if (!d.ContainsKey(p)) d[p] = new Conv { Peer = p.ToUpperInvariant() };
            foreach (var c in d.Values) { long lr = lastRead(c.Peer); c.Unread = c.Msgs.Count(m => m.Inbound && m.CreatedMs > lr); }
            return d.Values.OrderByDescending(c => c.LastMs).ThenBy(c => c.Peer, StringComparer.Ordinal).ToList();
        }

        /// <summary>Estado de entrega de un mensaje SALIENTE con palabras que no prometen mas de lo acreditado. level: 0 correcto, 1 aviso, 2 error, 3 neutro. Solo un ACK recibido prueba la entrega; «enviado» es solo que el medio acepto la linea.</summary>
        public static string Delivery(MsgRow r, out int level)
        {
            string med = MsgText.Medium(r);
            if (r.Inbound)
            {
                level = 3; string s = MsgText.State(r); return s.StartsWith("Recibido · ") ? s.Substring("Recibido · ".Length).Replace("ACK enviado por", "ACK enviado por") : "Recibido";
            }
            if (MsgText.Orphan(r)) { level = 1; return "Sin seguimiento (motor detenido)"; }
            switch (r.State)
            {
                case "Pending": if (r.Attempts > 0) { level = 1; return "Reintento programado"; } level = 3; return "En cola";
                case "SentToTransport": level = 3; return "Enviado por " + med + " · espera ACK" + (r.Attempts > 1 ? " · reintento " + (r.Attempts - 1) : "");
                case "Acked": level = 0; return "ACK recibido";
                case "Rejected": level = 2; return "REJ recibido";
                case "Expired": level = 1; return "Sin confirmación (caducó sin ACK)";
                case "Failed": level = 2; return "Error: no se envió";
                default: level = 3; return "Estado no determinado";
            }
        }

        /// <summary>Aclaracion del estado: que prueba y que NO prueba.</summary>
        public static string DeliveryNote(MsgRow r)
        {
            if (r.Inbound) return r.Transport == "RF" ? "Recibido por RF: se oyó en esta estación; no se puede saber por qué medio lo originó el corresponsal más allá de esta recepción." : "Recibido por APRS-IS: pudo originarse por RF en otra estación o por Internet; eso no se puede acreditar desde aquí.";
            switch (r.State)
            {
                case "SentToTransport": return r.Transport == "RF" ? "Se pidió la transmisión por RF y el motor la aceptó: no prueba que el destinatario la reciba. Solo un ACK lo confirma." : "APRS-IS aceptó la línea en la conexión: no prueba la entrega. Solo un ACK lo confirma.";
                case "Pending": return "Aún no se escribió en el medio elegido.";
                case "Acked": return "El destinatario respondió con ACK de este mensaje.";
                case "Rejected": return "El destinatario respondió con REJ: rechazó el mensaje.";
                case "Expired": return "Se agotaron los reintentos sin recibir ACK: no se sabe si llegó (muchas estaciones no envían ACK).";
                case "Failed": return "El medio no aceptó el envío.";
                default: return "";
            }
        }

        public static string MediaLabel(MsgRow r, int rf, int isn)
        {
            if (!r.Inbound) return "enviado por " + MsgText.Medium(r);
            if (rf > 0 && isn > 0) return "RF + APRS-IS";
            if (rf > 0) return "RF"; if (isn > 0) return "APRS-IS"; return MsgText.Medium(r);
        }
    }
}
