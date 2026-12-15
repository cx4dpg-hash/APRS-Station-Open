using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using AprsStation.Core.Position;

namespace AprsStation.App
{
    /// <summary>Ficha compacta de una estacion (hoy: «Mi estación»). Una sola a la vez; se cierra con Esc o al perder el foco. Muestra solo los datos disponibles: las filas que empiezan por «§» son titulos de seccion.</summary>
    internal sealed class StationCard : Form
    {
        public static StationCard Current { get; private set; }
        private readonly string _title, _sub, _symbol; private readonly List<(string K, string V)> _rows; private readonly int _w = T.S(400); private readonly List<(int Y, int H)> _layout = new List<(int, int)>();

        public IReadOnlyList<(string K, string V)> Rows => _rows;
        public string Title => _title;

        private StationCard(string title, string sub, string symbol, List<(string K, string V)> rows)
        {
            _title = title; _sub = sub; _symbol = symbol; _rows = rows;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; BackColor = T.Panel; ForeColor = T.Text; Font = T.Ui; KeyPreview = true; DoubleBuffered = true;
            int y = T.S(56), kw = T.S(132), vw = _w - kw - T.S(26);
            foreach (var r in rows)
            {
                if (r.K.StartsWith("§")) { y += T.S(8); _layout.Add((y, T.S(20))); y += T.S(22); continue; }
                int h = Math.Max(T.S(18), TextRenderer.MeasureText(r.V, T.Small, new Size(vw, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height + T.S(4)); _layout.Add((y, h)); y += h + T.S(2);
            }
            ClientSize = new Size(_w, y + T.S(12));
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            Deactivate += (s, e) => { if (Visible) Close(); };
        }

        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; } }      // sombra ligera

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Panel);
            using (var b = new SolidBrush(T.Head)) g.FillRectangle(b, 0, 0, Width, T.S(48));
            using (var p = new Pen(T.Accent, 1.5f)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            if (!string.IsNullOrEmpty(_symbol)) SymbolArt.Draw(g, AprsSymbol.Parse(_symbol), T.S(26), T.S(24), T.S(26));
            using (var b = new SolidBrush(T.Text)) g.DrawString(_title, T.MonoB, b, new RectangleF(T.S(50), T.S(4), Width - T.S(60), T.S(24)), T.Fmt());
            using (var b = new SolidBrush(T.Muted)) g.DrawString(_sub, T.Small, b, new RectangleF(T.S(50), T.S(26), Width - T.S(60), T.S(18)), T.Fmt());
            int kw = T.S(132), vw = _w - kw - T.S(26);
            for (int i = 0; i < _rows.Count; i++)
            {
                var r = _rows[i]; var (y, h) = _layout[i];
                if (r.K.StartsWith("§"))
                {
                    using (var b = new SolidBrush(T.Accent)) g.DrawString(r.K.Substring(1).ToUpperInvariant(), T.SmallB, b, new RectangleF(T.S(14), y, _w - T.S(28), T.S(18)), T.Fmt());
                    using (var p = new Pen(T.Line)) g.DrawLine(p, T.S(14), y + T.S(19), Width - T.S(14), y + T.S(19)); continue;
                }
                TextRenderer.DrawText(g, r.K, T.Small, new Rectangle(T.S(14), y, kw - T.S(6), h), T.Muted, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, r.V, T.Small, new Rectangle(T.S(14) + kw, y, vw, h), r.V.StartsWith("Sin confirmación") ? T.Muted : T.Text, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e) { if (ReferenceEquals(Current, this)) Current = null; base.OnFormClosed(e); }

        /// <summary>Abre la ficha (cierra la anterior) junto al punto indicado (coordenadas de pantalla), dentro del area de trabajo.</summary>
        public static StationCard Open(Form owner, Point screenAt, string title, string sub, string symbol, List<(string K, string V)> rows)
        {
            if (Current != null && !Current.IsDisposed) Current.Close();
            var c = new StationCard(title, sub, symbol, rows); Current = c; var wa = Screen.FromPoint(screenAt).WorkingArea;
            c.Location = new Point(Math.Max(wa.Left, Math.Min(screenAt.X + T.S(14), wa.Right - c.Width)), Math.Max(wa.Top, Math.Min(screenAt.Y - c.Height / 2, wa.Bottom - c.Height)));
            if (owner != null) c.Show(owner); else c.Show(); c.Activate(); return c;
        }
    }
}
