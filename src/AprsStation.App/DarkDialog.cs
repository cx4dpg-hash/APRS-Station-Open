// Sistema visual comun de los formularios de escritorio: barra de titulo oscura y controles del sistema (botones, listas, campos, casillas) con los colores de la clase T. Solo toca controles que
// conservan los colores claros del sistema; lo que ya fue tematizado a mano no se modifica. No es un segundo sistema de diseno: reutiliza T, DarkNative, FlatBtn y los controles de ThemedControls.
using System;
using System.Drawing;
using System.Windows.Forms;

namespace AprsStation.App
{
    internal static class DarkDialog
    {
        /// <summary>Aplica el tema oscuro al formulario y a todo control que se le agregue despues.</summary>
        public static void Apply(Form f)
        {
            if (f == null) return;
            T.Ensure(); DarkNative.TitleBar(f); if (UiKit.AppIcon != null) f.Icon = UiKit.AppIcon; if (f.BackColor == SystemColors.Control) f.BackColor = T.Panel; if (f.ForeColor == SystemColors.ControlText) f.ForeColor = T.Text;
            StyleTree(f); f.ControlAdded += (s, e) => StyleTree(e.Control);
        }

        private static void StyleTree(Control c)
        {
            if (c is ScrollableControl sc && sc.AutoScroll) DarkNative.Scrollbars(sc);
            Style(c); foreach (Control k in c.Controls) StyleTree(k);
            c.ControlAdded -= OnAdded; c.ControlAdded += OnAdded;
        }
        private static void OnAdded(object s, ControlEventArgs e) { StyleTree(e.Control); }

        private static void Repaint(object s, EventArgs e) { ((Control)s).Invalidate(); }
        private static void PaintButton(object s, PaintEventArgs e) { UiKit.PaintButton((Button)s, e.Graphics); }

        private static bool IsSystem(Color c) { return c == SystemColors.Control || c == SystemColors.Window || c == SystemColors.ButtonFace || c.IsEmpty || c == Color.White; }

        private static void Style(Control c)
        {
            if (c is Button b)
            {
                if (b.FlatStyle != FlatStyle.Flat) b.FlatStyle = FlatStyle.Flat;
                b.UseVisualStyleBackColor = false; if (IsSystem(b.BackColor)) b.BackColor = T.Head; if (b.ForeColor == SystemColors.ControlText) b.ForeColor = T.Text;
                b.FlatAppearance.BorderSize = 1; b.FlatAppearance.BorderColor = T.Line; b.FlatAppearance.MouseOverBackColor = T.Sel; b.FlatAppearance.MouseDownBackColor = T.Primary; b.Cursor = Cursors.Hand;
                b.Paint -= PaintButton; b.Paint += PaintButton; b.EnabledChanged -= Repaint; b.EnabledChanged += Repaint; b.GotFocus -= Repaint; b.GotFocus += Repaint; b.LostFocus -= Repaint; b.LostFocus += Repaint;
            }
            else if (c is ListView lv) DarkList(lv);
            else if (c is NumericUpDown n) { n.BackColor = T.Track; n.ForeColor = T.Text; DarkNative.Scrollbars(n); }
            else if (c is TextBox tb) { if (tb.Multiline && tb.ScrollBars != ScrollBars.None) DarkNative.Scrollbars(tb); if (IsSystem(tb.BackColor)) tb.BackColor = T.Track; if (tb.ForeColor == SystemColors.WindowText) tb.ForeColor = T.Text; }
            else if (c is ComboBox cb) { cb.FlatStyle = FlatStyle.Flat; if (IsSystem(cb.BackColor)) cb.BackColor = T.Track; if (cb.ForeColor == SystemColors.WindowText) cb.ForeColor = T.Text; }
            else if (c is CheckBox || c is RadioButton) { var b2 = (ButtonBase)c; if (b2.ForeColor == SystemColors.ControlText) b2.ForeColor = T.Text; b2.FlatStyle = FlatStyle.Flat; b2.FlatAppearance.BorderColor = T.Line; b2.FlatAppearance.CheckedBackColor = T.Primary; }
            else if (c is Label lb) { if (lb.ForeColor == SystemColors.ControlText) lb.ForeColor = T.Text; else if (lb.ForeColor == SystemColors.GrayText) lb.ForeColor = T.Muted; }
            else if (c is ListBox box) { if (IsSystem(box.BackColor)) { box.BackColor = T.Track; box.ForeColor = T.Text; box.BorderStyle = BorderStyle.FixedSingle; } DarkNative.Scrollbars(box); }
            else if (c is GroupBox gb) { if (gb.ForeColor == SystemColors.ControlText) gb.ForeColor = T.Muted; }
            else if (c is Panel || c is FlowLayoutPanel || c is TableLayoutPanel) { if (c.BackColor == SystemColors.Control) c.BackColor = T.Panel; }
        }

        /// <summary>Lista de detalle oscura: encabezado grafito con texto atenuado, filas con seleccion del tema y barras de desplazamiento oscuras.</summary>
        public static void DarkList(ListView lv)
        {
            if (lv.OwnerDraw || lv.View != View.Details) { DarkNative.Scrollbars(lv); return; }
            lv.OwnerDraw = true; lv.BorderStyle = BorderStyle.None; if (IsSystem(lv.BackColor)) lv.BackColor = T.Head; if (lv.ForeColor == SystemColors.WindowText) lv.ForeColor = T.Text;
            DarkNative.Scrollbars(lv); lv.GridLines = false;
            // el area del encabezado a la derecha de la ultima columna no la pinta el propietario: la ultima columna ocupa el resto del ancho
            Action fit = () => { if (lv.Columns.Count == 0 || lv.ClientSize.Width < 50) return; int others = 0; for (int i = 0; i < lv.Columns.Count - 1; i++) others += lv.Columns[i].Width; int w = Math.Max(T.S(60), lv.ClientSize.Width - others); if (Math.Abs(lv.Columns[lv.Columns.Count - 1].Width - w) > 1) lv.Columns[lv.Columns.Count - 1].Width = w; };
            lv.Resize += (s, e) => fit(); lv.HandleCreated += (s, e) => fit(); lv.ColumnWidthChanged += (s, e) => { if (e.ColumnIndex < lv.Columns.Count - 1) fit(); }; lv.ColumnWidthChanging += (s, e) => { };
            lv.DrawColumnHeader += (s, e) =>
            {
                using (var br = new SolidBrush(T.Track)) e.Graphics.FillRectangle(br, e.Bounds);
                using (var pen = new Pen(T.Line)) e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                var fl = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, T.SmallB ?? lv.Font, Rectangle.Inflate(e.Bounds, -T.S(6), 0), T.Muted, fl);
            };
            lv.DrawItem += (s, e) => { if (lv.View != View.Details) e.DrawDefault = true; };
            lv.DrawSubItem += (s, e) =>
            {
                bool sel = e.Item.Selected; var bg = sel ? T.Sel : lv.BackColor;
                using (var br = new SolidBrush(bg)) e.Graphics.FillRectangle(br, e.Bounds);
                var fg = e.Item.UseItemStyleForSubItems ? e.Item.ForeColor : e.SubItem.ForeColor; if (fg == SystemColors.WindowText || fg.IsEmpty) fg = T.Text;
                var fl = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, lv.Font, Rectangle.Inflate(e.Bounds, -T.S(6), 0), fg, fl);
            };
        }
    }
}
