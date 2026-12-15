// La ventana principal no usa la barra de titulo del sistema: la barra superior propia hace de titulo. Windows decide que es cada punto (WM_NCHITTEST), pero pregunta primero al control hijo
// que esta bajo el puntero: por eso las zonas libres de la barra se declaran «transparentes» y la pregunta llega a la ventana, que responde «barra de titulo» o «borde». Con eso el arrastre,
// el doble clic para maximizar y restaurar, el ajuste (Snap) y el paso entre monitores son los propios de Windows. Aqui tambien se conserva la posicion y el tamano entre ejecuciones.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace AprsStation.App
{
    /// <summary>Posicion y tamano de la ventana principal (config\ventana.json, aparte de app-ui.json: no son ajustes que la actualizacion deba comparar).</summary>
    internal sealed class WindowPlacement
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool Maximized { get; set; }

        private static readonly JsonSerializerOptions J = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        public static WindowPlacement Load(string file)
        {
            try { return File.Exists(file) ? JsonSerializer.Deserialize<WindowPlacement>(File.ReadAllText(file), J) : null; }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException) { return null; }
        }

        public void Save(string file)
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(file)); var tmp = file + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(this, J)); File.Move(tmp, file, true); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        /// <summary>Rectangulo a usar con los monitores actuales, o null si el guardado ya no sirve (monitor desconectado): la barra superior debe quedar al alcance del puntero.
        /// El tamano se limita al area de trabajo del monitor elegido y respeta el minimo de la ventana.</summary>
        public Rectangle? Fit(IReadOnlyList<Rectangle> workingAreas, Size minimum)
        {
            if (Width <= 0 || Height <= 0 || workingAreas.Count == 0) return null;
            var title = new Rectangle(X, Y, Width, 30);
            var area = workingAreas.Select(a => (Area: a, Seen: Rectangle.Intersect(a, title))).OrderByDescending(p => (long)p.Seen.Width * p.Seen.Height).First();
            if (area.Seen.Width < 120 || area.Seen.Height < 10) return null;
            int w = Math.Max(minimum.Width, Math.Min(Width, area.Area.Width)), h = Math.Max(minimum.Height, Math.Min(Height, area.Area.Height));
            return new Rectangle(X, Math.Max(area.Area.Top, Y), w, h);
        }
    }

    internal sealed partial class MainForm
    {
        private const int WM_NCHITTEST_MSG = 0x84, HTTRANSPARENT = -1, SW_RESTORE = 9;
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        private readonly List<ChromeHit> _chromeHits = new List<ChromeHit>();
        private bool _placementReady;

        /// <summary>Escucha la pregunta de Windows en un control de la barra superior y la deja pasar a la ventana cuando el punto es zona libre o borde.</summary>
        private sealed class ChromeHit : NativeWindow
        {
            private readonly MainForm _form; private readonly Control _c;
            public ChromeHit(MainForm form, Control c)
            {
                _form = form; _c = c; c.HandleCreated += (s, e) => AssignHandle(c.Handle); c.HandleDestroyed += (s, e) => ReleaseHandle(); if (c.IsHandleCreated) AssignHandle(c.Handle);
            }
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_NCHITTEST_MSG && _form.PassesToWindow(_c, PointOf(m.LParam))) { m.Result = (IntPtr)HTTRANSPARENT; return; }
                base.WndProc(ref m);
            }
        }

        private static Point PointOf(IntPtr lParam) { int v = unchecked((int)lParam.ToInt64()); return new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF)); }

        private void InstallChrome() { foreach (var c in new Control[] { _top }.Concat(_top.Controls.Cast<Control>())) _chromeHits.Add(new ChromeHit(this, c)); }

        private int ResizeBand { get { return T.S(5); } }

        /// <summary>true si ese punto de la barra no pertenece al control: borde superior de redimensionado (tambien sobre los botones, como en cualquier ventana) o zona libre de arrastre.</summary>
        private bool PassesToWindow(Control c, Point screen)
        {
            if (!_chrome || FormBorderStyle != FormBorderStyle.Sizable) return false;
            var p = PointToClient(screen);
            if (WindowState == FormWindowState.Normal && p.Y >= 0 && p.Y < ResizeBand) return true;
            return IsDragArea(c, screen);
        }

        /// <summary>Zonas de arrastre: el fondo de la barra, el nombre, el reloj y el espacio sin pestana de la tira de pestanas. Botones, pestanas e indicadores conservan sus clics.</summary>
        private bool IsDragArea(Control c, Point screen) { return c == _top || c == _title || c == _clock || c == _tabs && !_tabs.IsTab(_tabs.PointToClient(screen)); }

        // ------------------------------------------------------------------ posicion y tamano
        private string PlacementFile() { return Path.Combine(Paths().Root, "config", "ventana.json"); }

        /// <summary>Restaura la posicion guardada antes de mostrar la ventana (no la recrea). Si estaba maximizada y arranca minimizada, Windows la devuelve maximizada al abrirla.</summary>
        private void RestorePlacement()
        {
            if (_args.SelfTestDir != null) return;
            var p = WindowPlacement.Load(PlacementFile()); _placementReady = true; if (p == null) return;
            var r = p.Fit(Screen.AllScreens.Select(s => s.WorkingArea).ToList(), MinimumSize);
            if (r.HasValue) { StartPosition = FormStartPosition.Manual; Bounds = r.Value; }
            if (p.Maximized) WindowState = FormWindowState.Maximized;
        }

        private void SavePlacement()
        {
            if (!_placementReady || _args.SelfTestDir != null) return;
            var state = _full ? _preState : WindowState;
            var r = _full ? _preFull : WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (r.Width <= 0 || r.Height <= 0 || r.X <= -30000) return;                       // ventana oculta o minimizada sin tamano real
            new WindowPlacement { X = r.X, Y = r.Y, Width = r.Width, Height = r.Height, Maximized = state == FormWindowState.Maximized }.Save(PlacementFile());
        }

        /// <summary>Restaura una ventana minimizada como lo hace Windows: vuelve maximizada si lo estaba.</summary>
        private void RestoreFromMinimized() { if (WindowState == FormWindowState.Minimized) ShowWindow(Handle, SW_RESTORE); }

        protected override void OnResizeEnd(EventArgs e) { base.OnResizeEnd(e); SavePlacement(); }
    }
}
