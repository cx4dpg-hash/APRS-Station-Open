// APRS Station 2.0: tema grafito neutro (sin dominante azul; el color solo es funcional), iconos lineales dibujados por codigo y controles propios. Sin animaciones: solo se repinta al cambiar un dato.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using System.Windows.Forms;

namespace AprsStation.App
{
    internal static class T
    {
        public static readonly Color Bg = Color.FromArgb(0x20, 0x20, 0x20), Panel = Color.FromArgb(0x28, 0x28, 0x28), Head = Color.FromArgb(0x30, 0x30, 0x30), Track = Color.FromArgb(0x1A, 0x1A, 0x1A),
            Line = Color.FromArgb(0x46, 0x46, 0x46), Text = Color.FromArgb(0xEA, 0xEA, 0xEA), Muted = Color.FromArgb(0xA4, 0xA4, 0xA4), Accent = Color.FromArgb(0xCF, 0xCF, 0xCF),
            Ok = Color.FromArgb(0x3D, 0xA8, 0x62), Warn = Color.FromArgb(0xE5, 0xA2, 0x0A), Bad = Color.FromArgb(0xE5, 0x48, 0x4D), Off = Color.FromArgb(0x6A, 0x6A, 0x6A), Sel = Color.FromArgb(0x44, 0x44, 0x44),
            Info = Color.FromArgb(0x4C, 0x9B, 0xE0), Block = Color.FromArgb(0xB0, 0x82, 0xE8), Primary = Color.FromArgb(0x5C, 0x5C, 0x5C), Float = Color.FromArgb(0xE6, 0x22, 0x22, 0x22);      // paneles flotantes sobre el mapa (grafito semitransparente)
        public static float Sc = 1f;
        public static int S(float v) { return (int)Math.Round(v * Sc); }
        public static Font Ui, UiB, Small, SmallB, Mono, MonoB, Big, Big2, Title;
        /// <summary>Para ventanas creadas sin pasar por Program (pruebas): inicializa fuentes y escala si aun no se hizo.</summary>
        public static void Ensure(float scale = 1f) { if (Ui == null) Init(scale); }
        /// <param name="fontScale">Solo las pruebas de escala (100/125/150 %): multiplica el tamano de las fuentes como lo haria el DPI real. En produccion es 1.</param>
        public static void Init(float scale, float fontScale = 1f)
        {
            float k = fontScale; Sc = scale; Ui = new Font("Segoe UI", 9f * k); UiB = new Font("Segoe UI", 9f * k, FontStyle.Bold); Small = new Font("Segoe UI", 8f * k); SmallB = new Font("Segoe UI", 8f * k, FontStyle.Bold);
            Mono = new Font("Consolas", 9.5f * k); MonoB = new Font("Consolas", 11f * k, FontStyle.Bold); Big = new Font("Consolas", 18f * k, FontStyle.Bold); Big2 = new Font("Consolas", 12.5f * k, FontStyle.Bold); Title = new Font("Segoe UI Semibold", 12.5f * k);
        }
        public static StringFormat Fmt(StringAlignment h = StringAlignment.Near, StringAlignment v = StringAlignment.Center)
        { return new StringFormat(StringFormatFlags.NoWrap) { Alignment = h, LineAlignment = v, Trimming = StringTrimming.EllipsisCharacter }; }
        public static void Crisp(Graphics g) { g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; }
        public static string Db(double v) { return v <= -99.9 ? "-inf" : v.ToString("0.0", CultureInfo.InvariantCulture); }
    }

    /// <summary>Iconos tecnicos lineales (rejilla de 16 unidades), sin recursos graficos externos.</summary>
    internal static class Icons
    {
        public static void Draw(Graphics g, string name, RectangleF r, Color c, float width = 1.4f)
        {
            var st = g.Save(); T.Crisp(g);
            g.TranslateTransform(r.X, r.Y); g.ScaleTransform(r.Width / 16f, r.Height / 16f);
            using (var p = new Pen(c, width) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                switch (name)
                {
                    case "play": g.DrawPolygon(p, new[] { new PointF(4.5f, 2.5f), new PointF(13, 8), new PointF(4.5f, 13.5f) }); break;
                    case "stop": g.DrawRectangle(p, 3.5f, 3.5f, 9, 9); break;
                    case "restart":
                        g.DrawArc(p, 2.5f, 2.5f, 11, 11, 40, 280);
                        g.DrawLines(p, new[] { new PointF(13.2f, 1.8f), new PointF(12.4f, 5.2f), new PointF(8.9f, 4.6f) }); break;
                    case "radio": g.DrawLine(p, 8, 14, 8, 7); g.DrawEllipse(p, 6.5f, 3.5f, 3, 3); g.DrawArc(p, 3.5f, 0.5f, 9, 9, 200, 140); g.DrawArc(p, 1, -2, 14, 14, 215, 110); break;
                    case "folder": g.DrawPolygon(p, new[] { new PointF(1.5f, 3.5f), new PointF(6.5f, 3.5f), new PointF(8, 5.5f), new PointF(14.5f, 5.5f), new PointF(14.5f, 13), new PointF(1.5f, 13) }); break;
                    case "grid": g.DrawRectangle(p, 2.5f, 2.5f, 4.5f, 4.5f); g.DrawRectangle(p, 9, 2.5f, 4.5f, 4.5f); g.DrawRectangle(p, 2.5f, 9, 4.5f, 4.5f); g.DrawRectangle(p, 9, 9, 4.5f, 4.5f); break;
                    case "wave": g.DrawLines(p, new[] { new PointF(1.5f, 8), new PointF(4, 8), new PointF(5.7f, 2.5f), new PointF(8, 13.5f), new PointF(10.3f, 2.5f), new PointF(12, 8), new PointF(14.5f, 8) }); break;
                    case "list":
                        for (int i = 0; i < 3; i++) { float y = 4 + i * 4; g.DrawLine(p, 6, y, 14.5f, y); g.DrawLine(p, 1.8f, y, 3.4f, y); }
                        break;
                    case "profiles": g.DrawRectangle(p, 2.5f, 5.5f, 9, 7); g.DrawLines(p, new[] { new PointF(4.5f, 3.5f), new PointF(13.5f, 3.5f), new PointF(13.5f, 10f) }); break;
                    case "user": g.DrawEllipse(p, 5.2f, 2.2f, 5.6f, 5.6f); g.DrawArc(p, 2.5f, 9f, 11f, 9f, 180, 180); break;
                    case "sliders": for (int i = 0; i < 3; i++) { float y = 4 + i * 4; g.DrawLine(p, 2, y, 14, y); float kx = 4.5f + ((i * 5) % 7); g.FillEllipse(new SolidBrush(p.Color), kx - 1.6f, y - 1.6f, 3.2f, 3.2f); } break;
                    case "gear": g.DrawEllipse(p, 5.2f, 5.2f, 5.6f, 5.6f); for (int k = 0; k < 8; k++) { double a = k * Math.PI / 4; g.DrawLine(p, 8 + (float)Math.Cos(a) * 4.4f, 8 + (float)Math.Sin(a) * 4.4f, 8 + (float)Math.Cos(a) * 6.4f, 8 + (float)Math.Sin(a) * 6.4f); } break;
                    case "help": g.DrawEllipse(p, 1.8f, 1.8f, 12.4f, 12.4f); g.DrawArc(p, 5.6f, 4.4f, 4.8f, 4.2f, 200, 250); g.DrawLine(p, 8, 8.4f, 8, 9.6f); g.DrawLine(p, 8, 11.4f, 8, 11.5f); break;
                    case "menu": for (int i = 0; i < 3; i++) g.DrawLine(p, 2.5f, 4 + i * 4, 13.5f, 4 + i * 4); break;
                    case "monitor": g.DrawRectangle(p, 1.8f, 2.5f, 12.4f, 8.5f); g.DrawLines(p, new[] { new PointF(3.5f, 7.5f), new PointF(6, 7.5f), new PointF(7.2f, 4.5f), new PointF(9, 9.5f), new PointF(10, 7.5f), new PointF(12.5f, 7.5f) }); g.DrawLine(p, 8, 11, 8, 13.5f); g.DrawLine(p, 5, 13.5f, 11, 13.5f); break;
                    case "pin": g.DrawEllipse(p, 4.5f, 2, 7, 7); g.DrawLine(p, 8, 9, 8, 14); g.DrawLine(p, 3, 14, 13, 14); break;
                    case "mail": g.DrawRectangle(p, 1.8f, 3.5f, 12.4f, 9f); g.DrawLines(p, new[] { new PointF(1.8f, 3.8f), new PointF(8, 9f), new PointF(14.2f, 3.8f) }); break;
                    case "book": g.DrawRectangle(p, 3f, 1.8f, 10f, 12.4f); g.DrawLine(p, 5.8f, 1.8f, 5.8f, 14.2f); g.DrawLine(p, 7.8f, 5f, 11f, 5f); g.DrawLine(p, 7.8f, 8f, 11f, 8f); break;
                    case "alert":
                        g.DrawPolygon(p, new[] { new PointF(8, 2), new PointF(14.7f, 13.7f), new PointF(1.3f, 13.7f) });
                        g.DrawLine(p, 8, 6.3f, 8, 9.6f); g.DrawLine(p, 8, 11.6f, 8, 11.7f); break;
                    case "search": g.DrawEllipse(p, 2.2f, 2.2f, 8f, 8f); g.DrawLine(p, 9f, 9f, 13.8f, 13.8f); break;
                    case "layers": g.DrawPolygon(p, new[] { new PointF(8, 2), new PointF(14.5f, 5.3f), new PointF(8, 8.6f), new PointF(1.5f, 5.3f) }); g.DrawLines(p, new[] { new PointF(1.5f, 8.2f), new PointF(8, 11.5f), new PointF(14.5f, 8.2f) }); g.DrawLines(p, new[] { new PointF(1.5f, 11f), new PointF(8, 14.3f), new PointF(14.5f, 11f) }); break;
                    case "filter": g.DrawPolygon(p, new[] { new PointF(2, 3), new PointF(14, 3), new PointF(9.3f, 8.5f), new PointF(9.3f, 13), new PointF(6.7f, 13), new PointF(6.7f, 8.5f) }); break;
                    case "target": g.DrawEllipse(p, 4f, 4f, 8f, 8f); g.DrawLine(p, 8, 1, 8, 4); g.DrawLine(p, 8, 12, 8, 15); g.DrawLine(p, 1, 8, 4, 8); g.DrawLine(p, 12, 8, 15, 8); g.FillEllipse(new SolidBrush(p.Color), 7f, 7f, 2f, 2f); break;
                    case "plus": g.DrawLine(p, 3, 8, 13, 8); g.DrawLine(p, 8, 3, 8, 13); break;
                    case "minus": g.DrawLine(p, 3, 8, 13, 8); break;
                    case "fit": g.DrawLines(p, new[] { new PointF(2, 6), new PointF(2, 2), new PointF(6, 2) }); g.DrawLines(p, new[] { new PointF(10, 2), new PointF(14, 2), new PointF(14, 6) }); g.DrawLines(p, new[] { new PointF(14, 10), new PointF(14, 14), new PointF(10, 14) }); g.DrawLines(p, new[] { new PointF(6, 14), new PointF(2, 14), new PointF(2, 10) }); break;
                    case "route": g.DrawEllipse(p, 1.8f, 9.8f, 3.4f, 3.4f); g.DrawEllipse(p, 10.8f, 2.8f, 3.4f, 3.4f); g.DrawLines(p, new[] { new PointF(5.2f, 11.5f), new PointF(9, 11.5f), new PointF(9, 4.5f), new PointF(10.8f, 4.5f) }); break;
                    case "more": { using (var fb = new SolidBrush(p.Color)) for (int i = 0; i < 3; i++) g.FillEllipse(fb, 2.2f + i * 4.4f, 6.6f, 2.8f, 2.8f); } break;
                    case "map": g.DrawPolygon(p, new[] { new PointF(1.5f, 3.5f), new PointF(5.5f, 2), new PointF(10.5f, 3.5f), new PointF(14.5f, 2), new PointF(14.5f, 12.5f), new PointF(10.5f, 14), new PointF(5.5f, 12.5f), new PointF(1.5f, 14) }); g.DrawLine(p, 5.5f, 2, 5.5f, 12.5f); g.DrawLine(p, 10.5f, 3.5f, 10.5f, 14); break;
                    case "chat": g.DrawRectangle(p, 1.8f, 2.5f, 12.4f, 8.5f); g.DrawLines(p, new[] { new PointF(5, 11), new PointF(5, 14), new PointF(8.2f, 11) }); break;
                    case "cube": g.DrawPolygon(p, new[] { new PointF(8, 1.5f), new PointF(14, 5), new PointF(14, 11), new PointF(8, 14.5f), new PointF(2, 11), new PointF(2, 5) }); g.DrawLines(p, new[] { new PointF(2, 5), new PointF(8, 8.5f), new PointF(14, 5) }); g.DrawLine(p, 8, 8.5f, 8, 14.5f); break;
                    case "chevron": g.DrawLines(p, new[] { new PointF(4, 6), new PointF(8, 10), new PointF(12, 6) }); break;
                    case "chevup": g.DrawLines(p, new[] { new PointF(4, 10), new PointF(8, 6), new PointF(12, 10) }); break;
                    case "close": g.DrawLine(p, 3.5f, 3.5f, 12.5f, 12.5f); g.DrawLine(p, 12.5f, 3.5f, 3.5f, 12.5f); break;
                    case "minimize": g.DrawLine(p, 3, 8, 13, 8); break;
                    case "maximize": g.DrawRectangle(p, 3.2f, 3.2f, 9.6f, 9.6f); break;
                    case "restore": g.DrawRectangle(p, 2.5f, 5.5f, 8f, 8f); g.DrawLines(p, new[] { new PointF(5.5f, 5.5f), new PointF(5.5f, 2.5f), new PointF(13.5f, 2.5f), new PointF(13.5f, 10.5f), new PointF(10.5f, 10.5f) }); break;
                    case "bell": g.DrawArc(p, 3.5f, 2f, 9f, 9f, 180, 180); g.DrawLines(p, new[] { new PointF(3.5f, 6.5f), new PointF(2.5f, 12f), new PointF(13.5f, 12f), new PointF(12.5f, 6.5f) }); g.DrawLine(p, 6.5f, 14f, 9.5f, 14f); break;
                    case "info": g.DrawEllipse(p, 1.8f, 1.8f, 12.4f, 12.4f); g.DrawLine(p, 8, 7, 8, 11.5f); g.DrawLine(p, 8, 4.6f, 8, 4.7f); break;
                    case "eye": g.DrawArc(p, 1.5f, 3f, 13f, 10f, 200, 140); g.DrawArc(p, 1.5f, 3f, 13f, 10f, 20, 140); g.DrawEllipse(p, 6f, 6f, 4f, 4f); break;
                    case "ruler": g.DrawRectangle(p, 1.5f, 5.5f, 13f, 5f); for (int i = 0; i < 4; i++) g.DrawLine(p, 4.2f + i * 2.8f, 5.5f, 4.2f + i * 2.8f, 8f); break;
                    case "expand": g.DrawLines(p, new[] { new PointF(9.5f, 2.5f), new PointF(13.5f, 2.5f), new PointF(13.5f, 6.5f) }); g.DrawLines(p, new[] { new PointF(6.5f, 13.5f), new PointF(2.5f, 13.5f), new PointF(2.5f, 9.5f) }); g.DrawLine(p, 13.5f, 2.5f, 9f, 7f); g.DrawLine(p, 2.5f, 13.5f, 7f, 9f); break;
                    case "legend": g.DrawLine(p, 2, 4, 5, 4); g.DrawLine(p, 7, 4, 14, 4); g.DrawLine(p, 2, 8, 5, 8); g.DrawLine(p, 7, 8, 14, 8); g.DrawLine(p, 2, 12, 5, 12); g.DrawLine(p, 7, 12, 14, 12); break;
                    case "send": g.DrawPolygon(p, new[] { new PointF(1.8f, 7.6f), new PointF(14.2f, 1.8f), new PointF(10.2f, 14.2f), new PointF(7.6f, 9.2f) }); g.DrawLine(p, 7.6f, 9.2f, 14.2f, 1.8f); break;
                    case "pause": g.DrawLine(p, 5.5f, 3, 5.5f, 13); g.DrawLine(p, 10.5f, 3, 10.5f, 13); break;
                    case "copy": g.DrawRectangle(p, 5.5f, 5.5f, 8f, 8f); g.DrawLines(p, new[] { new PointF(3.5f, 10.5f), new PointF(2.5f, 10.5f), new PointF(2.5f, 2.5f), new PointF(10.5f, 2.5f), new PointF(10.5f, 3.5f) }); break;
                    case "clock": g.DrawEllipse(p, 1.8f, 1.8f, 12.4f, 12.4f); g.DrawLine(p, 8, 4.6f, 8, 8); g.DrawLine(p, 8, 8, 10.6f, 9.6f); break;
                    case "speed": g.DrawArc(p, 1.6f, 2.6f, 12.8f, 12.8f, 180, 180); g.DrawLine(p, 8, 9, 11.2f, 5.6f); g.DrawLine(p, 1.8f, 9, 3.2f, 9); g.DrawLine(p, 12.8f, 9, 14.2f, 9); break;
                    case "compass": g.DrawEllipse(p, 1.8f, 1.8f, 12.4f, 12.4f); g.DrawPolygon(p, new[] { new PointF(10.8f, 5.2f), new PointF(9.2f, 9.2f), new PointF(5.2f, 10.8f), new PointF(6.8f, 6.8f) }); break;
                    case "mountain": g.DrawLines(p, new[] { new PointF(1.5f, 13), new PointF(6, 5), new PointF(8.6f, 9.4f), new PointF(10.6f, 6.6f), new PointF(14.5f, 13), new PointF(1.5f, 13) }); break;
                    case "save": g.DrawPolygon(p, new[] { new PointF(3.8f, 2), new PointF(12.2f, 2), new PointF(12.2f, 14), new PointF(8, 10.8f), new PointF(3.8f, 14) }); break;
                    case "download": g.DrawLine(p, 8, 2.5f, 8, 10); g.DrawLines(p, new[] { new PointF(4.8f, 7), new PointF(8, 10.2f), new PointF(11.2f, 7) }); g.DrawLine(p, 3, 13.5f, 13, 13.5f); break;
                    case "check": g.DrawLines(p, new[] { new PointF(3, 8.5f), new PointF(6.5f, 12), new PointF(13, 4.5f) }); break;
                }
            }
            g.Restore(st);
        }
    }

    internal sealed class FlatBtn : Control
    {
        public string Icon = ""; public bool Nav, Selected, IconOnly; public int Badge; public Color BadgeColor = T.Warn;
        /// <summary>Boton de texto centrado con borde fino (sin icono), para formularios de configuracion. <see cref="Fill"/> = color de relleno para acciones destacadas (peligro, principal).</summary>
        public bool Plain; public Color Fill = Color.Empty; public int MinW; private bool _hot, _down;
        /// <summary>Boton de icono (sin texto visible; el texto es el nombre accesible y la ayuda). Solo con <see cref="Plain"/>.</summary>
        public string Glyph = "";
        /// <summary>Control de seleccion dentro de un panel: 1 = interruptor, 2 = opcion exclusiva, 3 = casilla. El estado «activado» es <c>Fill == T.Sel</c> (el mismo que usan las pruebas y el resto de la ventana). <see cref="Dot"/>: color de leyenda a la izquierda.</summary>
        public int Check; public Color Dot = Color.Empty;
        public bool On { get { return Fill == T.Sel; } }
        private static GraphicsPath Round(RectangleF r, float rad) { var p = new GraphicsPath(); float d = rad * 2; p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p; }
        private void PaintCheck(Graphics g)
        {
            bool on = On; g.Clear(Enabled && _hot ? T.Head : T.Panel); int x = T.S(10);
            if (Check == 2 || Check == 3)
            {
                int d = T.S(14), y = (Height - d) / 2; var rc = new RectangleF(x, y, d, d);
                if (Check == 2) { using (var pn = new Pen(on ? T.Accent : T.Muted, 1.5f)) g.DrawEllipse(pn, rc); if (on) using (var b = new SolidBrush(T.Accent)) g.FillEllipse(b, x + T.S(3.5f), y + T.S(3.5f), d - T.S(7), d - T.S(7)); }
                else { if (on) using (var b = new SolidBrush(T.Accent)) g.FillRectangle(b, rc); using (var pn = new Pen(on ? T.Accent : T.Muted, 1.5f)) g.DrawRectangle(pn, rc.X, rc.Y, rc.Width, rc.Height); if (on) Icons.Draw(g, "check", new RectangleF(x + 1, y + 1, d - 2, d - 2), Color.FromArgb(0x1C, 0x1C, 0x1C), 1.8f); }
                x += d + T.S(10);
            }
            if (Dot == Color.Empty && Check == 1) x += T.S(17);
            if (Dot != Color.Empty) { int d = T.S(9); using (var b = new SolidBrush(on ? Dot : Color.FromArgb(0x5A, 0x5A, 0x5A))) g.FillEllipse(b, x, (Height - d) / 2, d, d); x += d + T.S(8); }
            using (var b = new SolidBrush(!Enabled ? T.Off : on ? Color.White : T.Muted)) g.DrawString(Text, on ? T.UiB : T.Ui, b, new RectangleF(x, 0, Width - x - (Check == 1 ? T.S(50) : T.S(8)), Height), T.Fmt());
            if (Check == 1)
            {
                int w = T.S(32), h = T.S(16); var tr = new RectangleF(Width - w - T.S(10), (Height - h) / 2f, w, h);
                using (var gp = Round(tr, h / 2f)) { using (var b = new SolidBrush(on ? Color.FromArgb(0xDC, 0xDC, 0xDC) : Color.FromArgb(0x1C, 0x1C, 0x1C))) g.FillPath(b, gp); using (var pn = new Pen(on ? Color.FromArgb(0xDC, 0xDC, 0xDC) : T.Muted, 1.3f)) g.DrawPath(pn, gp); }
                float k = h - T.S(6); using (var b = new SolidBrush(on ? Color.FromArgb(0x24, 0x24, 0x24) : T.Muted)) g.FillEllipse(b, on ? tr.Right - k - T.S(3) : tr.X + T.S(3), tr.Y + (h - k) / 2f, k, k);
            }
            if (Focused) using (var pn = new Pen(T.Muted) { DashStyle = DashStyle.Dot }) g.DrawRectangle(pn, 1, 1, Width - 3, Height - 3);
        }
        private void PaintGlyph(Graphics g)
        {
            bool filled = Fill != Color.Empty; Color bg = !Enabled ? T.Bg : filled ? (_down ? Shade(Fill, -20) : _hot ? Shade(Fill, 18) : Fill) : (_down ? T.Sel : _hot ? T.Head : T.Panel);
            g.Clear(bg); using (var pn = new Pen(!Enabled ? T.Line : Focused ? T.Accent : _hot ? T.Muted : T.Line)) g.DrawRectangle(pn, 0, 0, Width - 1, Height - 1);
            int ico = T.S(16); Icons.Draw(g, Glyph, new RectangleF((Width - ico) / 2f, (Height - ico) / 2f, ico, ico), !Enabled ? Color.FromArgb(0x58, 0x58, 0x58) : filled || _hot ? Color.White : T.Text, 1.6f);
            if (Badge > 0) { string s = Badge > 99 ? "99+" : Badge.ToString(); int w = Math.Max(T.S(13), TextRenderer.MeasureText(s, T.SmallB).Width + T.S(3)), h = T.S(13); var rc = new Rectangle(Width - w - 1, 1, w, h); using (var b = new SolidBrush(BadgeColor)) g.FillRectangle(b, rc); using (var b = new SolidBrush(Color.FromArgb(0x14, 0x14, 0x14))) g.DrawString(s, T.SmallB, b, rc, T.Fmt(StringAlignment.Center)); }
        }
        public void PerformClick() { if (Enabled) OnClick(EventArgs.Empty); }
        public void Fit() { var sz = TextRenderer.MeasureText(Text, Font); Width = Math.Max(T.S(MinW), sz.Width + T.S(28)); Height = T.S(26); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); if (Plain) Fit(); Invalidate(); }
        private static Color Shade(Color c, int d) { return Color.FromArgb(Math.Max(0, Math.Min(255, c.R + d)), Math.Max(0, Math.Min(255, c.G + d)), Math.Max(0, Math.Min(255, c.B + d))); }
        private void PaintPlain(Graphics g)
        {
            if (Check > 0) { PaintCheck(g); return; } if (Glyph.Length > 0) { PaintGlyph(g); return; }
            bool filled = Fill != Color.Empty;
            Color bg = !Enabled ? T.Bg : filled ? (_down ? Shade(Fill, -20) : _hot ? Shade(Fill, 18) : Fill) : (_down ? T.Sel : _hot ? T.Head : T.Panel);
            g.Clear(Back.Of(this));
            Color fg = !Enabled ? Color.FromArgb(0x57, 0x5D, 0x64) : filled ? Color.White : T.Text;
            using (var path = UiKit.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), UiKit.Radius))
            {
                using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                using (var pn = new Pen(!Enabled ? T.Line : Focused ? T.Accent : _hot && !filled ? T.Muted : T.Line)) g.DrawPath(pn, path);
            }
            using (var b = new SolidBrush(fg)) g.DrawString(Text, Font, b, new RectangleF(T.S(8), 0, Width - T.S(16), Height), T.Fmt(StringAlignment.Center));
        }
        public FlatBtn()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Cursor = Cursors.Hand; TabStop = true; Font = T.Ui;
        }
        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; } base.OnKeyDown(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Enter || base.IsInputKey(k); }
        public void InvokeOnClick() { OnClick(EventArgs.Empty); }
        public void SetBadge(int n, Color c) { if (n != Badge || c != BadgeColor) { Badge = n; BadgeColor = c; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g);
            if (Plain) { PaintPlain(g); return; }
            Color bg = Nav ? (Selected ? T.Head : _hot ? Color.FromArgb(0x2E, 0x2E, 0x2E) : T.Bg) : (_down ? T.Sel : _hot ? T.Head : T.Bg);
            if (!Enabled) bg = T.Bg;
            g.Clear(bg);
            Color fg = !Enabled ? Color.FromArgb(0x57, 0x5D, 0x64) : (Selected ? Color.White : T.Text);
            int pad = T.S(Nav ? 16 : 10), ico = T.S(16); if (Nav && IconOnly) pad = (Width - ico) / 2;
            if (Nav && Selected) using (var b = new SolidBrush(T.Accent)) g.FillRectangle(b, 0, 0, T.S(3), Height);
            if (!Nav && Enabled && _hot) using (var pn = new Pen(T.Line)) g.DrawRectangle(pn, 0, 0, Width - 1, Height - 1);
            Color ic = !Enabled ? fg : Nav ? (Selected ? T.Accent : T.Muted) : Icon == "play" ? T.Ok : Icon == "stop" ? T.Bad : Icon == "restart" ? T.Warn : T.Accent;
            Icons.Draw(g, Icon, new RectangleF(pad, (Height - ico) / 2f, ico, ico), ic);
            if (!(Nav && IconOnly)) using (var b = new SolidBrush(fg)) g.DrawString(Text, Font, b, new RectangleF(pad + ico + T.S(8), 0, Width - pad - ico - T.S(8) - (Badge > 0 ? T.S(34) : 4), Height), T.Fmt());
            if (Badge > 0 && Nav && IconOnly)
            {
                using (var b = new SolidBrush(BadgeColor)) g.FillEllipse(b, Width - T.S(15), T.S(4), T.S(9), T.S(9));
            }
            else if (Badge > 0)
            {
                string s = Badge > 99 ? "99+" : Badge.ToString(); int w = T.S(26), h = T.S(16); var rc = new Rectangle(Width - w - T.S(10), (Height - h) / 2, w, h);
                using (var b = new SolidBrush(BadgeColor)) g.FillRectangle(b, rc);
                using (var b = new SolidBrush(Color.FromArgb(0x14, 0x15, 0x17))) g.DrawString(s, T.SmallB, b, rc, T.Fmt(StringAlignment.Center));
            }
        }
    }

    /// <summary>Panel con cabecera tecnica y borde fino; los controles hijos ocupan el cuerpo.</summary>
    internal class PanelBox : Panel
    {
        public string Title = "", Info = ""; public static int HeadH { get { return T.S(26); } }
        private bool _flat;
        /// <summary>Sin cabecera ni borde: el contenido ocupa todo el panel (el mapa a sangre; el titulo lo da la barra superior).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool Flat { get { return _flat; } set { _flat = value; Padding = value ? Padding.Empty : new Padding(1, HeadH + 1, 1, 1); Invalidate(); } }
        public PanelBox() { DoubleBuffered = true; ResizeRedraw = true; Padding = new Padding(1, HeadH + 1, 1, 1); BackColor = T.Panel; }
        public void SetInfo(string s) { if (s != Info) { Info = s; Invalidate(new Rectangle(0, 0, Width, HeadH)); } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); if (_flat) return;
            using (var b = new SolidBrush(T.Head)) g.FillRectangle(b, 0, 0, Width, HeadH);
            using (var b = new SolidBrush(T.Accent)) g.FillRectangle(b, T.S(8), (HeadH - T.S(8)) / 2, T.S(3), T.S(8));
            using (var b = new SolidBrush(T.Text)) g.DrawString(Title.ToUpperInvariant(), T.SmallB, b, new RectangleF(T.S(18), 0, Width / 2f, HeadH), T.Fmt());
            using (var b = new SolidBrush(T.Muted)) g.DrawString(Info, T.Small, b, new RectangleF(Width / 2f, 0, Width / 2f - T.S(10), HeadH), T.Fmt(StringAlignment.Far));
            using (var p = new Pen(T.Line)) { g.DrawRectangle(p, 0, 0, Width - 1, Height - 1); g.DrawLine(p, 0, HeadH, Width, HeadH); }
        }
    }

    internal sealed class StateBadge : Control
    {
        public Color Led = T.Off; public string Label = "";
        public StateBadge() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); }
        public void Set(Color c, string s) { if (c != Led || s != Label) { Led = c; Label = s; Invalidate(); } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Bg);
            var rc = new Rectangle(0, T.S(8), Width - 1, Height - T.S(16));
            using (var p = new Pen(Led)) g.DrawRectangle(p, rc);
            using (var b = new SolidBrush(Led)) g.FillEllipse(b, T.S(10), (Height - T.S(10)) / 2, T.S(10), T.S(10));
            using (var b = new SolidBrush(T.Text)) g.DrawString(Label.ToUpperInvariant(), T.SmallB, b, new RectangleF(T.S(28), 0, Width - T.S(32), Height), T.Fmt());
        }
    }

    /// <summary>Lista de indicadores: LED + etiqueta + valor.</summary>
    internal sealed class StatusGrid : Control
    {
        public sealed class Row { public Color Led; public string Label = "", Value = ""; public int Target = -1; }
        public Action<int> Navigate;
        private int RowAt(Point p) { int i = p.Y / T.S(30); return i >= 0 && i < _rows.Count ? i : -1; }
        protected override void OnMouseMove(MouseEventArgs e) { int i = RowAt(e.Location); Cursor = i >= 0 && _rows[i].Target >= 0 ? Cursors.Hand : Cursors.Default; base.OnMouseMove(e); }
        protected override void OnMouseClick(MouseEventArgs e) { int i = RowAt(e.Location); if (i >= 0 && _rows[i].Target >= 0 && Navigate != null) Navigate(_rows[i].Target); base.OnMouseClick(e); }
        private List<Row> _rows = new List<Row>();
        public IReadOnlyList<Row> Rows() { return _rows; }      // solo lectura (autopruebas)
        public StatusGrid() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = T.Panel; }
        public void SetRows(List<Row> rows)
        {
            bool same = rows.Count == _rows.Count;
            for (int i = 0; same && i < rows.Count; i++) same = rows[i].Led == _rows[i].Led && rows[i].Label == _rows[i].Label && rows[i].Value == _rows[i].Value;
            if (same) return; _rows = rows; Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel);
            int rh = T.S(30), labelW = Math.Min(T.S(150), Width * 2 / 5);
            for (int i = 0; i < _rows.Count; i++)
            {
                var r = _rows[i]; int y = i * rh;
                if (i > 0) using (var p = new Pen(Color.FromArgb(0x3A, 0x3A, 0x3A))) g.DrawLine(p, T.S(10), y, Width - T.S(10), y);
                using (var b = new SolidBrush(r.Led)) g.FillEllipse(b, T.S(14), y + (rh - T.S(10)) / 2, T.S(10), T.S(10));
                using (var b = new SolidBrush(T.Muted)) g.DrawString(r.Label, T.Ui, b, new RectangleF(T.S(34), y, labelW - T.S(26), rh), T.Fmt());
                using (var b = new SolidBrush(T.Text)) g.DrawString(r.Value, T.Ui, b, new RectangleF(labelW + T.S(10), y, Width - labelW - T.S(20), rh), T.Fmt());
            }
        }
    }

    /// <summary>Monitor de audio del Resumen: dos vumetros del MISMO componente (<see cref="LevelMeter"/>) — RX (canal ASIO de la XR18, memoria compartida del puente) y TX (salida de audio, fuente comun del
    /// motor de TX) — mas las tarjetas de salud del audio RX. Los campos publicos conservan el contrato anterior (HasData, Sat, Dropped, SendErr, Callbacks, Sent, Mode, Channel).</summary>
    internal sealed class AudioView : Control
    {
        public string Channel = "", Mode = "", RxCaption = "RX · canal ASIO de la XR18", TxCaption = "TX · salida de audio del motor"; public bool HasData, Sat;
        public int Dropped = -1, SendErr = -1, Callbacks = -1, Sent = -1;
        public readonly LevelMeter Rx = new LevelMeter { Title = "RX" }, Tx = new LevelMeter { Title = "TX" };
        public AudioView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = T.Panel;
            Controls.Add(Rx); Controls.Add(Tx);
        }

        private bool _compact;
        /// <summary>Modo compacto del Resumen: los dos vumetros uno al lado del otro, sin tarjetas ni titulos (los detalles de audio estan en el Monitor del motor).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool Compact { get { return _compact; } set { _compact = value; Rx.Compact = value; Tx.Compact = value; Tx.HoldLast = value; PerformLayout(); Invalidate(); } }
        private int Pad { get { return T.S(14); } }
        private int RxTop { get { return T.S(46); } }
        private int TxTop { get { return RxTop + Rx.Height + T.S(24); } }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (_compact) { int gap = T.S(18), hw = Math.Max(T.S(180), (Width - 2 * T.S(8) - gap) / 2), y = Math.Max(0, (Height - Rx.Height) / 2); Rx.SetBounds(T.S(8), y, hw, Rx.Height); Tx.SetBounds(T.S(8) + hw + gap, y, hw, Tx.Height); return; }
            int w = Math.Max(T.S(200), Width - 2 * Pad);
            Rx.SetBounds(Pad, RxTop, w, Rx.Height); Tx.SetBounds(Pad, TxTop, w, Tx.Height);
        }

        private void Card(Graphics g, Rectangle rc, string title, string value, Color led)
        {
            using (var b = new SolidBrush(T.Head)) g.FillRectangle(b, rc);
            using (var p = new Pen(T.Line)) g.DrawRectangle(p, rc);
            using (var b = new SolidBrush(T.Muted)) g.DrawString(title, T.SmallB, b, new RectangleF(rc.X + T.S(10), rc.Y + T.S(4), rc.Width - T.S(14), T.S(16)), T.Fmt());
            using (var b = new SolidBrush(led)) g.FillEllipse(b, rc.X + T.S(10), rc.Y + T.S(31), T.S(9), T.S(9));
            using (var b = new SolidBrush(T.Text)) g.DrawString(value, T.MonoB, b, new RectangleF(rc.X + T.S(26), rc.Y + T.S(22), rc.Width - T.S(30), T.S(28)), T.Fmt());
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel); int pad = Pad; if (_compact) return;
            using (var b = new SolidBrush(T.Text)) g.DrawString(Channel, T.UiB, b, new RectangleF(pad, T.S(6), Width * 0.6f, T.S(20)), T.Fmt());
            using (var b = new SolidBrush(HasData ? T.Accent : T.Off)) g.DrawString(Mode, T.Small, b, new RectangleF(Width * 0.4f, T.S(6), Width * 0.6f - pad, T.S(20)), T.Fmt(StringAlignment.Far));
            using (var b = new SolidBrush(T.Muted)) { g.DrawString(RxCaption, T.SmallB, b, new RectangleF(pad, RxTop - T.S(18), Width - 2 * pad, T.S(16)), T.Fmt()); g.DrawString(TxCaption, T.SmallB, b, new RectangleF(pad, TxTop - T.S(18), Width - 2 * pad, T.S(16)), T.Fmt()); }
            int cy = Tx.Bottom + T.S(10), cg = T.S(8), cw = (Width - 2 * pad - 4 * cg) / 5, ch = T.S(52);
            Func<int, Rectangle> card = i => new Rectangle(pad + i * (cw + cg), cy, cw, ch);
            Card(g, card(0), "SATURACIÓN", !HasData ? "--" : Sat ? "SATURA" : "Sin sat.", !HasData ? T.Off : Sat ? T.Bad : T.Ok);
            Card(g, card(1), "PÉRDIDAS AUDIO", Dropped < 0 ? "--" : Dropped.ToString(CultureInfo.InvariantCulture), Dropped < 0 ? T.Off : Dropped > 0 ? T.Bad : T.Ok);
            Card(g, card(2), "ERRORES UDP", SendErr < 0 ? "--" : SendErr.ToString(CultureInfo.InvariantCulture), SendErr < 0 ? T.Off : SendErr > 0 ? T.Bad : T.Ok);
            Card(g, card(3), "CALLBACKS", Callbacks < 0 ? "--" : Callbacks.ToString("N0", CultureInfo.InvariantCulture), Callbacks < 0 ? T.Off : T.Accent);
            Card(g, card(4), "DATAGRAMAS UDP", Sent < 0 ? "--" : Sent.ToString("N0", CultureInfo.InvariantCulture), Sent < 0 ? T.Off : T.Accent);
        }
    }

    internal static class Ui
    {
        public static DataGridView Grid()
        {
            var g = new DataGridView
            {
                ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = T.Panel, BorderStyle = BorderStyle.None, GridColor = Color.FromArgb(0x3A, 0x3A, 0x3A),
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal, EnableHeadersVisualStyles = false, ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing, ColumnHeadersHeight = T.S(28), Dock = DockStyle.Fill, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
                ScrollBars = ScrollBars.Both, StandardTab = true, ShowCellToolTips = true
            };
            g.RowTemplate.Height = T.S(26);
            g.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = T.Head, ForeColor = T.Muted, Font = T.SmallB, SelectionBackColor = T.Head, SelectionForeColor = T.Muted, Alignment = DataGridViewContentAlignment.MiddleLeft, Padding = new Padding(4, 0, 0, 0) };
            g.DefaultCellStyle = new DataGridViewCellStyle { BackColor = T.Panel, ForeColor = T.Text, SelectionBackColor = T.Sel, SelectionForeColor = Color.White, Font = T.Ui, Padding = new Padding(4, 0, 0, 0) };
            typeof(DataGridView).GetProperty("DoubleBuffered", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(g, true); DarkScroll(g);
            return g;
        }

        /// <summary>Ventana de texto de solo lectura con el tema oscuro (politicas, definiciones).</summary>
        public static void Info(IWin32Window owner, string title, string text)
        {
            using (var f = new Form { Text = title, StartPosition = FormStartPosition.CenterParent, Size = new Size(T.S(720), T.S(520)), BackColor = T.Panel, ForeColor = T.Text, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false })
            {
                var tb = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = T.Panel, ForeColor = T.Text, BorderStyle = BorderStyle.None, Font = T.Ui, Text = text.Replace("\n", "\r\n"), Dock = DockStyle.Fill, TabStop = false };
                var ok = new FlatBtn { Plain = true, Text = "Cerrar", Font = T.Ui, MinW = 90, Dock = DockStyle.Bottom, Height = T.S(30) }; ok.Click += (s, e) => f.Close(); f.Controls.Add(tb); f.Controls.Add(ok); tb.Select(0, 0); f.ShowDialog(owner);
            }
        }

        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);
        /// <summary>Barras de desplazamiento del sistema con el tema oscuro (grafito) en el control y en sus barras hijas (tablas). Sin efecto en versiones sin tema oscuro.</summary>
        public static void DarkScroll(Control c)
        {
            Action<Control> apply = x => { try { if (x.IsHandleCreated) SetWindowTheme(x.Handle, "DarkMode_Explorer", null); } catch (Exception) { } };
            Action all = () => { apply(c); foreach (Control k in c.Controls) if (k is ScrollBar) apply(k); };
            c.HandleCreated += (s, e) => all(); c.ControlAdded += (s, e) => { if (e.Control is ScrollBar sb) { sb.HandleCreated += (s2, e2) => apply(sb); apply(sb); } };
            c.VisibleChanged += (s, e) => all(); all();
        }

        public static Label Message(string text, DockStyle dock = DockStyle.Fill)
        { return new Label { Dock = dock, BackColor = T.Panel, ForeColor = T.Muted, Font = T.Ui, TextAlign = ContentAlignment.MiddleCenter, Text = text }; }

        /// <summary>Pide un texto (devuelve null si se cancela).</summary>
        public static string Prompt(IWin32Window owner, string title, string label, string def)
        {
            using (var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, ClientSize = new Size(T.S(430), T.S(150)) })
            {
                var tb = new TextBox { Left = T.S(20), Top = T.S(60), Width = T.S(390), Text = def, BackColor = T.Head, ForeColor = T.Text, BorderStyle = BorderStyle.FixedSingle };
                f.Controls.Add(new Label { Text = label, Left = T.S(20), Top = T.S(20), Width = T.S(390), Height = T.S(34), ForeColor = T.Text }); f.Controls.Add(tb);
                var ok = new Button { Text = "Aceptar", DialogResult = DialogResult.OK, Left = T.S(210), Top = T.S(100), Width = T.S(100), Height = T.S(30), FlatStyle = FlatStyle.Flat, BackColor = T.Primary, ForeColor = Color.White };
                var no = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Left = T.S(320), Top = T.S(100), Width = T.S(90), Height = T.S(30), FlatStyle = FlatStyle.Flat, BackColor = T.Head, ForeColor = T.Text };
                ok.FlatAppearance.BorderColor = T.Accent; no.FlatAppearance.BorderColor = T.Line; f.Controls.Add(ok); f.Controls.Add(no); f.AcceptButton = ok; f.CancelButton = no;
                return f.ShowDialog(owner) == DialogResult.OK ? tb.Text : null;
            }
        }

        public static bool Confirm(IWin32Window owner, string title, string msg, string ok)
        {
            using (var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = T.Panel, ForeColor = T.Text, Font = T.Ui, ClientSize = new Size(T.S(430), T.S(150)) })
            {
                f.Controls.Add(new Label { Text = msg, Left = T.S(20), Top = T.S(20), Width = T.S(390), Height = T.S(70), ForeColor = T.Text });
                var yes = new Button { Text = ok, DialogResult = DialogResult.OK, Left = T.S(210), Top = T.S(100), Width = T.S(100), Height = T.S(30), FlatStyle = FlatStyle.Flat, BackColor = T.Primary, ForeColor = Color.White };
                var no = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Left = T.S(320), Top = T.S(100), Width = T.S(90), Height = T.S(30), FlatStyle = FlatStyle.Flat, BackColor = T.Head, ForeColor = T.Text };
                yes.FlatAppearance.BorderColor = T.Accent; no.FlatAppearance.BorderColor = T.Line;
                f.Controls.Add(yes); f.Controls.Add(no); f.AcceptButton = no; f.CancelButton = no;
                return f.ShowDialog(owner) == DialogResult.OK;
            }
        }
    }

    /// <summary>Desplegable de lista cerrada con los colores del tema oscuro (el ComboBox del sistema pinta el cuadro y la lista en blanco). Misma interfaz basica: SetItems, SelectedIndex, SelectedItem y
    /// SelectedIndexChanged. Teclado: flechas, Inicio/Fin, Intro/Espacio/F4/Alt+Abajo abren la lista. La lista es un menu contextual con el mismo tema.</summary>
    internal sealed class ThemedChoice : Control
    {
        private readonly List<string> _items = new List<string>(); private int _idx = -1; private bool _hot, _open; private ContextMenuStrip _menu;
        public event EventHandler SelectedIndexChanged;

        internal sealed class Colors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return T.Panel; } }
            public override Color ImageMarginGradientBegin { get { return T.Panel; } }
            public override Color ImageMarginGradientMiddle { get { return T.Panel; } }
            public override Color ImageMarginGradientEnd { get { return T.Panel; } }
            public override Color MenuBorder { get { return T.Line; } }
            public override Color MenuItemBorder { get { return T.Accent; } }
            public override Color MenuItemSelected { get { return T.Sel; } }
            public override Color MenuItemSelectedGradientBegin { get { return T.Sel; } }
            public override Color MenuItemSelectedGradientEnd { get { return T.Sel; } }
        }

        public ThemedChoice()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true; Cursor = Cursors.Hand; Font = T.Small; Height = T.S(22); AccessibleRole = AccessibleRole.DropList;
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden), System.ComponentModel.Browsable(false)]
        public IReadOnlyList<string> Items { get { return _items; } }
        public void SetItems(params string[] items) { _items.Clear(); _items.AddRange(items); _idx = items.Length > 0 ? 0 : -1; Invalidate(); }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden), System.ComponentModel.Browsable(false)]
        public int SelectedIndex
        {
            get { return _idx; }
            set { if (value < -1 || value >= _items.Count || value == _idx) return; _idx = value; Invalidate(); var h = SelectedIndexChanged; if (h != null) h(this, EventArgs.Empty); }
        }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden), System.ComponentModel.Browsable(false)]
        public object SelectedItem { get { return _idx >= 0 ? _items[_idx] : null; } set { int i = _items.IndexOf(value as string); if (i >= 0) SelectedIndex = i; } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden), System.ComponentModel.Browsable(false)]
        public bool IsOpen { get { return _open; } }

        public void ShowMenu()
        {
            if (_open || _items.Count == 0) return;
            _menu = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new Colors()) { RoundedEdges = false }, BackColor = T.Panel, ForeColor = T.Text, Font = T.Small, ShowImageMargin = false, ShowCheckMargin = false, MinimumSize = new Size(Width, 0) };
            for (int i = 0; i < _items.Count; i++)
            {
                int k = i; var it = new ToolStripMenuItem(_items[i]) { ForeColor = T.Text, BackColor = T.Panel, Font = i == _idx ? T.SmallB : T.Small, Padding = new Padding(2, 3, 2, 3) };
                it.Click += (s, e) => SelectedIndex = k; _menu.Items.Add(it);
            }
            _menu.Closed += (s, e) => { _open = false; Invalidate(); };
            _open = true; Invalidate(); _menu.Show(this, new Point(0, Height));
        }
        public void CloseMenu() { if (_menu != null && _open) _menu.Close(); }

        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Focus(); if (e.Button == MouseButtons.Left) { if (_open) CloseMenu(); else ShowMenu(); } base.OnMouseDown(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || k == Keys.Home || k == Keys.End || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Down && e.Alt || e.KeyCode == Keys.F4 || e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { ShowMenu(); e.Handled = true; }
            else if (e.KeyCode == Keys.Down) { SelectedIndex = Math.Min(_items.Count - 1, _idx + 1); e.Handled = true; }
            else if (e.KeyCode == Keys.Up) { SelectedIndex = Math.Max(0, _idx - 1); e.Handled = true; }
            else if (e.KeyCode == Keys.Home) { SelectedIndex = 0; e.Handled = true; }
            else if (e.KeyCode == Keys.End) { SelectedIndex = _items.Count - 1; e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(Enabled ? T.Panel : T.Bg);
            Color border = _open || Focused ? T.Accent : _hot ? T.Muted : T.Line;
            using (var p = new Pen(border)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            int aw = T.S(20); var tr = new RectangleF(T.S(6), 0, Width - aw - T.S(8), Height);
            using (var f = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center }) using (var b = new SolidBrush(Enabled ? T.Text : T.Muted))
                g.DrawString(_idx >= 0 ? _items[_idx] : "", Font, b, tr, f);
            float cx = Width - aw / 2f, cy = Height / 2f, w = T.S(4);
            using (var b = new SolidBrush(Enabled ? T.Muted : T.Line)) g.FillPolygon(b, new[] { new PointF(cx - w, cy - w / 2f), new PointF(cx + w, cy - w / 2f), new PointF(cx, cy + w / 2f + 1) });
        }
    }
}
