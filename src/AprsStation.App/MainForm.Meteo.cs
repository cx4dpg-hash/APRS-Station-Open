// Meteorologia del Visor 3D: la pagina pide un instante y una posicion; la aplicacion obtiene (o reutiliza) los mapas regionales con el motor unico de Core.Weather y los entrega.
// Solo actua cuando el usuario activa la capa en el visor (apagada por defecto). No usa el motor de radio ni sus datos; la descarga y el calculo van fuera del hilo de la ventana.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AprsStation.Core.Weather;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        private WeatherService _meteo; private CancellationTokenSource _meteoBatch; private string _meteoKey = "";
        internal WeatherService Meteo { get { return _meteo ??= new WeatherService(MeteoDir(), new GoesSource()); } }
        private string MeteoDir() { return Path.Combine(Paths().Root, "meteo"); }
        /// <summary>Pedidos cancelados por quedar sin utilidad (otro instante u otra zona, capa apagada, visor cerrado); para diagnostico y pruebas.</summary>
        internal int MeteoCancelled { get; private set; }

        /// <summary>Corta la descarga en curso: ya no hace falta.</summary>
        private void CancelMeteo()
        {
            if (_meteoBatch != null) { _meteoBatch.Cancel(); _meteoBatch = null; MeteoCancelled++; }
            _meteoKey = "";
        }

        private async void OnMeteoNeed(Viewer3DControl viewer, JsonElement e)
        {
            CancellationTokenSource mine = null;
            try
            {
                long ms = e.GetProperty("t").GetInt64(); double lat = e.GetProperty("lat").GetDouble(), lon = e.GetProperty("lon").GetDouble();
                int limit = e.TryGetProperty("limitMb", out var l) && l.TryGetInt32(out int mb) ? Math.Clamp(mb, 20, 2000) : 200;
                var service = Meteo; service.LimitBytes = (long)limit << 20;
                var track = viewer.LastSamples.Select(s => (s.Lat, s.Lon)).ToList();
                var region = WeatherRegion.For(track, lat, lon);
                var slots = service.SlotsFor(DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime);
                string key = region.Key + "|" + string.Join(",", slots.Select(t => t.Ticks));
                if (_meteoBatch != null && key == _meteoKey) return;      // ya se esta obteniendo exactamente esto
                CancelMeteo(); mine = _meteoBatch = new CancellationTokenSource(); _meteoKey = key;
                var token = mine.Token;
                foreach (var slot in slots)
                {
                    var r = await Task.Run(() => service.GetAsync(slot, region, token), token);
                    if (token.IsCancellationRequested || IsDisposed || viewer.IsDisposed) return;
                    viewer.SendWeather(new[] { r });
                }
                viewer.Send("{\"type\":\"meteo-done\"}");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { StartupTrace.Write("meteo", ex.GetType().Name + " " + ex.Message); }
            finally { if (mine != null && ReferenceEquals(_meteoBatch, mine)) { _meteoBatch = null; _meteoKey = ""; } }
        }

        private void OnMeteoBad(JsonElement e)
        {
            if (e.TryGetProperty("url", out var u) && u.GetString() is string url && Meteo.Remove(url)) StartupTrace.Write("meteo", "mapa dañado descartado");
        }
    }
}
