// Cache de teselas de OpenStreetMap del mapa nativo. Una tesela solo se entrega si esta vigente segun las cabeceras del servidor
// (o, sin cabeceras, 7 dias) o si el servidor acaba de confirmarla (304) o de enviarla (200). Una tesela vencida que no se puede
// revalidar NO se entrega: la politica de uso de teselas de OSMF no admite el uso sin conexion.
using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace AprsStation.App
{
    internal static class TileCache
    {
        internal sealed class Result { public byte[] Data; public DateTime Expires; public bool Downloaded; }

        private static string PathOf(string dir, int z, int x, int y) { return Path.Combine(dir, z.ToString(), x.ToString(), y + ".png"); }

        /// <summary>Devuelve la tesela vigente del disco, la revalidada o la descargada; null si la vista ya no la necesita.
        /// Si esta vencida y la red falla, lanza la excepcion de la red y no entrega nada.</summary>
        internal static async Task<Result> GetAsync(HttpClient http, string url, string dir, int z, int x, int y, Func<bool> stillWanted, SemaphoreSlim gate)
        {
            string f = PathOf(dir, z, x, y), m = f + ".exp"; string etag = null; byte[] disk = null; DateTime diskExp = DateTime.MinValue;
            if (File.Exists(f))
            {
                try { var l = File.ReadAllLines(m); diskExp = new DateTime(long.Parse(l[0]), DateTimeKind.Utc); if (l.Length > 1 && l[1].Length > 0) etag = l[1]; } catch (Exception) { }
                try { disk = File.ReadAllBytes(f); } catch (Exception) { disk = null; etag = null; }
                if (disk != null && diskExp > DateTime.UtcNow) return new Result { Data = disk, Expires = diskExp };      // vigente: sin red
            }
            if (!stillWanted()) return null;
            await gate.WaitAsync();
            try
            {
                if (!stillWanted()) return null;                                              // la vista ya cambio: no se descarga
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    if (disk != null && etag != null) req.Headers.TryAddWithoutValidation("If-None-Match", etag);
                    using (var resp = await http.SendAsync(req))
                    {
                        DateTime exp = DateTime.UtcNow.AddDays(7);                            // sin cabeceras: minimo 7 dias
                        if (resp.Headers.CacheControl != null && resp.Headers.CacheControl.MaxAge.HasValue) exp = DateTime.UtcNow + resp.Headers.CacheControl.MaxAge.Value;
                        else if (resp.Content.Headers.Expires.HasValue) exp = resp.Content.Headers.Expires.Value.UtcDateTime;
                        string et = resp.Headers.ETag != null ? resp.Headers.ETag.ToString() : etag ?? "";
                        if (resp.StatusCode == System.Net.HttpStatusCode.NotModified && disk != null)
                        { File.WriteAllLines(m, new[] { exp.Ticks.ToString(), et }); return new Result { Data = disk, Expires = exp }; }
                        resp.EnsureSuccessStatusCode();
                        byte[] data = await resp.Content.ReadAsByteArrayAsync(); Directory.CreateDirectory(Path.GetDirectoryName(f));
                        string tmp = f + ".tmp"; File.WriteAllBytes(tmp, data); if (File.Exists(f)) File.Delete(f); File.Move(tmp, f); File.WriteAllLines(m, new[] { exp.Ticks.ToString(), et });
                        return new Result { Data = data, Expires = exp, Downloaded = true };
                    }
                }
            }
            finally { gate.Release(); }
        }
    }
}
