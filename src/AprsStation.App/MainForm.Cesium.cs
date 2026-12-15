using System;
using System.Linq;
using System.Drawing;
using AprsStation.Core.Storage;

namespace AprsStation.App
{
    internal sealed partial class MainForm
    {
        /// <summary>Mapa principal con CesiumJS (SCENE2D) y la cartografia compartida con el Visor 3D. Con WebView2 ausente, con APRSSTATION_MAP_NATIVE=1 o en las autopruebas (salvo APRSSTATION_MAP_CESIUM=1) se usa el dibujo nativo.</summary>
        private void SetupMapEngine()
        {
            try { MapView.CesiumUserData = System.IO.Path.Combine(Paths().Root, "webview2"); } catch (Exception) { return; }
            bool selftest = !string.IsNullOrEmpty(_args.SelfTestDir);
            _mapR.UseCesiumEngine = Viewer3DControl.RuntimeAvailable() && Environment.GetEnvironmentVariable("APRSSTATION_MAP_NATIVE") != "1" && (!selftest || Environment.GetEnvironmentVariable("APRSSTATION_MAP_CESIUM") == "1");
            _mapR.EngineFailed += why => AddAlert("warn", "Mapa: no se pudo iniciar la cartografía de Cesium (" + why + "); se usa el mapa básico.");
            ApplyMapCartography();
        }

        internal void ApplyMapCartography() { _mapR.CesiumToken = Viewer3DControl.Token(ViewerDataDir(), IonSecrets()); _mapR.CesiumBase = _set.Viewer3DBase ?? "sat"; }

        private DpapiSecretStore IonSecrets() { try { return new DpapiSecretStore(Paths()); } catch (Exception) { return null; } }



        // ---- diagnostico avanzado (Configuracion › Diagnostico)
        internal DiagnosticsForm LastDiagnostics;
        private void OpenDiagnostics() { ShowConfig(Cfg.Diagnostics); }

        // ---- cobertura geografica (Configuracion › Datos)
        private AprsStation.Core.Storage.CoverageStore _cov;
        private AprsStation.Core.Storage.CoverageStore Cov() { if (_cov == null) { _cov = new AprsStation.Core.Storage.CoverageStore(Paths().DataDir); _cov.ExploredDays = StoreOptions.FromDataDir(Paths().DataDir).RetainPacketDays; } return _cov; }

        private CoverageSnapshot CoverageNow()
        {
            var c = new CoverageSnapshot(); double n, w, s, e; if (_mapR.TryGetBounds(out n, out w, out s, out e)) c.Visible = (n, w, s, e); c.VisibleZoom = _mapR.Zoom; c.EngineRunning = _rt.Running; c.IsLayerOn = _set.MapShowIs; c.MapAreaFilter = _rt.MapAreaFilter; c.IsFilter = _rt.IsFilter; if (_ownPt.HasValue) c.Own = (_ownPt.Value.Lat, _ownPt.Value.Lon);
            c.ViewFilterText = "últimas " + (_vwSel != null && _vwSel.SelectedItem != null ? _vwSel.SelectedItem.ToString() : "?") + " · capas " + (_set.MapShowRf ? "RF " : "") + (_set.MapShowIs ? "APRS-IS" : "").Trim();
            try
            {
                var o = StoreOptions.FromDataDir(Paths().DataDir); long bytes = System.IO.File.Exists(DbPath()) ? new System.IO.FileInfo(DbPath()).Length : 0; var b = AprsStation.Runtime.RegistryReader.Bounds(DbPath(), o);
                c.StoredText = o.RetainPacketDays + " días de paquetes y " + o.RetainEventDays + " de eventos, tope " + (o.MaxBytes >> 20) + " MB (hoy " + (bytes >> 20) + " MB). Los recorridos guardados y el libro de guardia no vencen.";
                c.HistoryText = b != null && b.OldestMs.HasValue ? "lo recibido desde el " + DateTimeOffset.FromUnixTimeMilliseconds(b.OldestMs.Value).ToLocalTime().ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture) + " (" + b.Packets.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " paquetes)." : "todavía no hay historial almacenado.";
            }
            catch (Exception) { c.StoredText = "no disponible"; c.HistoryText = "no disponible."; }
            c.Note = _subNote;
            return c;
        }

    }
}