// Sistema visual comun de APRS Station 2.0 en las ventanas de escritorio: las mismas formas (esquinas de 6 px), jerarquia y colores que las paginas del mapa y del visor (viewer3d/tokens.css).
// Aqui viven las piezas compartidas: contorno redondeado, boton, aviso destacado (Banner) y aviso emergente de mensaje (ToastCard).
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace AprsStation.App
{
    internal static class UiKit
    {
        public static int Radius { get { return T.S(6); } }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath(); float d = Math.Max(1f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
        }

        public static Color Mix(Color a, Color b, float k) { return Color.FromArgb((int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k)); }

        private static Icon _icon; private static bool _iconTried;
        /// <summary>Icono de la aplicacion para todas las ventanas (null si el binario no lo incluye).</summary>
        public static Icon AppIcon
        {
            get
            {
                if (!_iconTried) { _iconTried = true; try { using (var st = typeof(UiKit).Assembly.GetManifestResourceStream("app.ico")) if (st != null) _icon = new Icon(st); } catch (Exception) { } }
                return _icon;
            }
        }

        /// <summary>Dibuja un boton completo: principal = relleno claro; secundario = contorno; deshabilitado = atenuado y legible.</summary>
        public static void PaintButton(Button b, Graphics g)
        {
            T.Crisp(g); var r = new RectangleF(0.5f, 0.5f, b.Width - 1.5f, b.Height - 1.5f);
            bool primary = b.BackColor.ToArgb() == T.Accent.ToArgb() || b.BackColor.ToArgb() == T.Primary.ToArgb();
            bool hot = b.Enabled && b.ClientRectangle.Contains(b.PointToClient(Control.MousePosition)), down = hot && (Control.MouseButtons & MouseButtons.Left) != 0;
            Color fill = !b.Enabled ? T.Panel : primary ? (down ? Mix(T.Accent, Color.Black, 0.18f) : hot ? Color.White : T.Accent) : down ? T.Primary : hot ? T.Sel : T.Head;
            Color text = !b.Enabled ? T.Off : primary ? T.Bg : b.ForeColor.ToArgb() == T.Bg.ToArgb() ? T.Text : b.ForeColor;
            using (var br = new SolidBrush(Back.Of(b))) g.FillRectangle(br, b.ClientRectangle);
            using (var path = Round(r, Radius))
            {
                using (var br = new SolidBrush(fill)) g.FillPath(br, path);
                using (var pen = new Pen(b.Focused && b.Enabled ? T.Accent : !b.Enabled || !primary ? T.Line : fill)) g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, b.Text, b.Font, b.ClientRectangle, text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>Aviso destacado dentro de un formulario: fondo teñido y barra del color del estado (el <see cref="Control.ForeColor"/>). Sin texto no ocupa lugar.</summary>
    internal sealed class Banner : Label
    {
        public Banner() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); Padding = new Padding(T.S(14), T.S(7), T.S(10), T.S(7)); }

        public override Size GetPreferredSize(Size proposed)
        {
            if (string.IsNullOrEmpty(Text)) return new Size(0, 0);
            int max = MaximumSize.Width > 0 ? MaximumSize.Width : proposed.Width > 1 ? proposed.Width : T.S(600);
            var s = TextRenderer.MeasureText(Text, Font, new Size(Math.Max(50, max - Padding.Horizontal), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return new Size(max, s.Height + Padding.Vertical);
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnForeColorChanged(EventArgs e) { base.OnForeColorChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; using (var br = new SolidBrush(Back.Of(this))) g.FillRectangle(br, ClientRectangle);
            if (string.IsNullOrEmpty(Text)) return; T.Crisp(g);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f); var tone = ForeColor.ToArgb() == T.Muted.ToArgb() || ForeColor.ToArgb() == T.Text.ToArgb() ? T.Accent : ForeColor;
            using (var path = UiKit.Round(r, UiKit.Radius))
            {
                using (var br = new SolidBrush(UiKit.Mix(T.Panel, tone, 0.10f))) g.FillPath(br, path);
                var st = g.Save(); g.SetClip(path); using (var br = new SolidBrush(tone)) g.FillRectangle(br, 0, 0, T.S(4), Height); g.Restore(st);
                using (var pen = new Pen(UiKit.Mix(T.Line, tone, 0.25f))) g.DrawPath(pen, path);
            }
            var text = new Rectangle(Padding.Left, Padding.Top, Width - Padding.Horizontal, Height - Padding.Vertical);
            TextRenderer.DrawText(g, Text, Font, text, ForeColor, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>Aviso de mensaje nuevo: tarjeta con remitente y texto; clic abre la conversacion, la «×» lo descarta. No roba el foco.</summary>
    internal sealed class ToastCard : Control
    {
        public string Title = "", Body = "";
        public event EventHandler Open, Dismiss;
        private bool _hot, _hotClose;
        public static int CardHeight { get { return T.S(58); } }
        public ToastCard() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); Cursor = Cursors.Hand; AccessibleName = "Aviso de mensaje nuevo"; TabStop = false; }
        public void Set(string title, string body) { Title = title ?? ""; Body = body ?? ""; AccessibleDescription = Title + ": " + Body; Invalidate(); }
        private Rectangle CloseRect { get { return new Rectangle(Width - T.S(28), T.S(6), T.S(22), T.S(22)); } }
        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = false; _hotClose = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseMove(MouseEventArgs e) { bool c = CloseRect.Contains(e.Location); if (c != _hotClose) { _hotClose = c; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(e); if (e.Button != MouseButtons.Left) return; var h = CloseRect.Contains(e.Location) ? Dismiss : Open; if (h != null) h(this, EventArgs.Empty); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; using (var br = new SolidBrush(Back.Of(this))) g.FillRectangle(br, ClientRectangle); T.Crisp(g);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = UiKit.Round(r, T.S(8)))
            {
                using (var br = new SolidBrush(_hot ? T.Sel : T.Head)) g.FillPath(br, path);
                using (var pen = new Pen(UiKit.Mix(T.Line, T.Accent, 0.35f))) g.DrawPath(pen, path);
            }
            int d = T.S(32), x = T.S(12), y = (Height - d) / 2;
            using (var br = new SolidBrush(UiKit.Mix(T.Head, T.Ok, 0.28f))) g.FillEllipse(br, x, y, d, d);
            Icons.Draw(g, "mail", new RectangleF(x + T.S(8), y + T.S(8), T.S(16), T.S(16)), Color.White, 1.5f);
            int tx = x + d + T.S(12), tw = Width - tx - T.S(34);
            TextRenderer.DrawText(g, Title, T.UiB, new Rectangle(tx, T.S(9), tw, T.S(20)), T.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, Body, T.Ui, new Rectangle(tx, T.S(30), tw, T.S(20)), T.Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, "✕", T.Ui, CloseRect, _hotClose ? Color.White : T.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
