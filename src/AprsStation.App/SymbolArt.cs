using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using AprsStation.Core.Position;

namespace AprsStation.App
{
    /// <summary>Simbolos APRS del mapa: hojas del «aprs.fi high-resolution symbol set» de Heikki Hannikainen, OH7LZB (https://github.com/hessu/aprs-symbols; licencias y creditos en assets\aprs-symbols).
    /// Tres hojas de 16 × 6 celdas de 64 px incrustadas como recursos: 0 = tabla primaria, 1 = tabla alternativa, 2 = caracteres de overlay; el simbolo con codigo ASCII c ocupa la celda c - 33.
    /// Un simbolo con tabla y codigo validos se dibuja con su imagen (alternativa + overlay encima cuando la tabla es una letra o un digito). El circulo GENERICO se reserva para los paquetes cuyo simbolo falta o no es valido:
    /// no se deduce ni se muestra ningun tipo de estacion.</summary>
    internal static class SymbolArt
    {
        private static readonly Bitmap[] Sheets = new Bitmap[3]; private static readonly object Lk = new object(); private static bool _failed;

        private static Bitmap Sheet(int i)
        {
            lock (Lk)
            {
                if (Sheets[i] == null && !_failed)
                    try { using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("sym" + i + ".png")) { if (s == null) { _failed = true; return null; } var tmp = new Bitmap(s); Sheets[i] = new Bitmap(tmp); tmp.Dispose(); } }
                    catch (Exception) { _failed = true; }
                return Sheets[i];
            }
        }

        /// <summary>true si las tres hojas se cargaron (las pruebas lo comprueban).</summary>
        public static bool SheetsOk { get { return Sheet(0) != null && Sheet(1) != null && Sheet(2) != null && Sheet(0).Width == 1024 && Sheet(0).Height == 384; } }

        /// <summary>Celda (columna, fila) de la hoja para un caracter ASCII imprimible; false si no es 33-126.</summary>
        internal static bool CellOk(char c, out int col, out int row) { col = row = 0; if (c < '!' || c > '~') return false; int i = c - '!'; col = i % 16; row = i / 16; return true; }

        internal static bool CellOk(char c) { int a, b; return CellOk(c, out a, out b); }

        private static void Blit(Graphics g, int sheet, char c, float cx, float cy, float d)
        {
            var bm = Sheet(sheet); int col, row; if (bm == null || !CellOk(c, out col, out row)) return;
            g.DrawImage(bm, new RectangleF(cx - d / 2f, cy - d / 2f, d, d), new RectangleF(col * 64, row * 64, 64, 64), GraphicsUnit.Pixel);
        }

        /// <summary>Dibuja el simbolo centrado en (cx, cy) con lado d.</summary>
        public static void Draw(Graphics g, AprsSymbol s, float cx, float cy, float d)
        {
            var oldS = g.SmoothingMode; var oldI = g.InterpolationMode; var oldP = g.PixelOffsetMode; g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            if (!s.Valid || Sheet(s.Alternate ? 1 : 0) == null) Generic(g, cx, cy, d);
            else { Blit(g, s.Alternate ? 1 : 0, s.Code, cx, cy, d); if (s.HasOverlay) Blit(g, 2, s.Overlay, cx, cy, d); }
            g.SmoothingMode = oldS; g.InterpolationMode = oldI; g.PixelOffsetMode = oldP;
        }

        private static void Generic(Graphics g, float cx, float cy, float d)
        {
            float R = d * 0.42f;
            using (var fb = new SolidBrush(T.Accent)) using (var po = new Pen(Color.White, Math.Max(1.2f, d / 14f))) { g.FillEllipse(fb, cx - R, cy - R, 2 * R, 2 * R); g.DrawEllipse(po, cx - R, cy - R, 2 * R, 2 * R); }
        }

        // ---- iconos de los botones del mapa (cuadrados, solo iconos): coordenadas de -1 a 1 dentro del rectangulo
        public static void Icon(Graphics g, string id, Rectangle r, Color c)
        {
            var old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, u = Math.Min(r.Width, r.Height) * 0.30f, w = Math.Max(1.6f, u / 4f);
            Func<float, float, PointF> P = (a, b) => new PointF(cx + a * u, cy + b * u);
            using (var pen = new Pen(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) using (var br = new SolidBrush(c))
            {
                switch (id)
                {
                    case "in": g.DrawLine(pen, P(-.9f, 0), P(.9f, 0)); g.DrawLine(pen, P(0, -.9f), P(0, .9f)); break;
                    case "out": g.DrawLine(pen, P(-.9f, 0), P(.9f, 0)); break;
                    case "fit":      // encuadre: cuatro esquinas
                        foreach (var sx in new[] { -1f, 1f }) foreach (var sy in new[] { -1f, 1f }) g.DrawLines(pen, new[] { P(sx * .95f, sy * .3f), P(sx * .95f, sy * .95f), P(sx * .3f, sy * .95f) });
                        break;
                    case "center":   // ubicacion: gota con punto
                        { var gp = new GraphicsPath(); gp.AddArc(cx - .75f * u, cy - 1f * u, 1.5f * u, 1.5f * u, 150, 240); gp.AddLine(P(.65f, .35f), P(0, 1.05f)); gp.AddLine(P(0, 1.05f), P(-.65f, .35f)); gp.CloseFigure(); g.DrawPath(pen, gp); g.FillEllipse(br, cx - .28f * u, cy - .52f * u, .56f * u, .56f * u); gp.Dispose(); }
                        break;
                    case "home":     // mi estacion: casa
                        g.DrawLines(pen, new[] { P(-1, -.05f), P(0, -.95f), P(1, -.05f) }); g.DrawLines(pen, new[] { P(-.7f, -.05f), P(-.7f, .9f), P(.7f, .9f), P(.7f, -.05f) }); g.DrawLine(pen, P(-.2f, .9f), P(-.2f, .35f)); g.DrawLine(pen, P(.2f, .9f), P(.2f, .35f)); g.DrawLine(pen, P(-.2f, .35f), P(.2f, .35f));
                        break;
                    case "hist":     // reloj
                        g.DrawEllipse(pen, cx - u, cy - u, 2 * u, 2 * u); g.DrawLine(pen, P(0, 0), P(0, -.6f)); g.DrawLine(pen, P(0, 0), P(.45f, .3f));
                        break;
                }
            }
            g.SmoothingMode = old;
        }
    }
}
