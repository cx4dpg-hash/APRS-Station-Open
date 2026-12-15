// Copia ligera y CONTINUA del audio hacia un puerto UDP local de OBSERVACION (detector de canal del motor). Se llama SOLO desde el hilo emisor, DESPUES de enviar el trozo a Dire Wolf.
// Nunca lanza, nunca espera, no asigna memoria por trozo (un unico bufer preasignado) y no guarda audio. Sin tope de tiempo: funciona mientras el puente corre.
// Datagrama: 'APO1' + secuencia uint32 LE + PCM s16le mono (el mismo que se envio a Dire Wolf). Cada trozo que el puente descarta por cola llena avanza la secuencia (Skip),
// de modo que el consumidor detecta la perdida como un salto de numeracion.
using System;
using System.Net;
using System.Net.Sockets;

namespace AprsStation.Bridge
{
    internal sealed class ObserverTap
    {
        private readonly UdpClient sock;
        private readonly IPEndPoint ep;
        private readonly byte[] buf = new byte[8 + 4096];
        private uint seq;
        private bool done;
        public long Sent;
        public long Errors;
        public long Skipped;

        public ObserverTap(int port)
        {
            ep = new IPEndPoint(IPAddress.Loopback, port);     // solo bucle local
            sock = new UdpClient();
            buf[0] = (byte)'A'; buf[1] = (byte)'P'; buf[2] = (byte)'O'; buf[3] = (byte)'1';
        }

        /// <summary>Marca como perdidos n trozos (descartados antes de llegar aqui).</summary>
        public void Skip(uint n) { if (n == 0 || done) return; seq += n; Skipped += n; }

        public void Offer(byte[] pcm, int len)
        {
            if (done) return;
            try
            {
                if (len <= 0 || len > 4096) { seq++; return; }
                uint s = seq++;
                buf[4] = (byte)s; buf[5] = (byte)(s >> 8); buf[6] = (byte)(s >> 16); buf[7] = (byte)(s >> 24);
                Buffer.BlockCopy(pcm, 0, buf, 8, len);
                sock.Send(buf, 8 + len, ep);
                Sent++;
            }
            catch (Exception)
            {
                Errors++;                                      // un fallo del observador no afecta al flujo principal; el consumidor lo ve como hueco
            }
        }

        public void Finish()
        {
            if (done) return;
            done = true;
            try { sock.Close(); } catch (Exception) { }
        }
    }
}
