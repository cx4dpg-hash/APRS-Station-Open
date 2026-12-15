// APRS Station 2.0: componentes reutilizables del nuevo marco visual (grafito neutro, iconos monocromaticos, paneles flotantes compactos).
// Todo se mide con la fuente real y T.S(): se mantiene en 100, 125 y 150 % de escala.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace AprsStation.App
{
    /// <summary>Boton cuadrado de icono (barra de herramientas flotante y barra superior). Estado activo, punto de aviso e indicacion contextual.</summary>
    internal sealed class IconBtn : Control
    {
        public string Icon = ""; public bool Active, Dot; public Color DotColor = T.Warn; public int Count; public bool Chrome;      // Chrome: sin fondo propio (barra superior)
        public Color? Tint; private bool _hot, _down; private static readonly ToolTip Tips = new ToolTip();
        public IconBtn(string icon, string tip) { Icon = icon; SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true); Cursor = Cursors.Hand; TabStop = true; AccessibleName = tip; AccessibleRole = AccessibleRole.PushButton; Tips.SetToolTip(this, tip); Size = new Size(T.S(30), T.S(30)); }
        public void SetTip(string tip) { Tips.SetToolTip(this, tip); AccessibleName = tip; }
        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; } base.OnKeyDown(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Enter || base.IsInputKey(k); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); Color back = Chrome ? T.Bg : T.Panel; g.Clear(Active ? T.Sel : _down ? T.Sel : _hot ? T.Head : back);
            int ico = T.S(17); Color c = !Enabled ? Color.FromArgb(0x58, 0x58, 0x58) : Active || _hot ? Color.White : Tint ?? (Chrome ? T.Text : Color.FromArgb(0xF4, 0xF4, 0xF4));
            Icons.Draw(g, Icon, new RectangleF((Width - ico) / 2f, (Height - ico) / 2f, ico, ico), c, Chrome ? 1.5f : 1.75f);
            if (Count > 0) { string s = Count > 99 ? "99+" : Count.ToString(); var sz = TextRenderer.MeasureText(s, T.SmallB); int w = Math.Max(T.S(14), sz.Width + T.S(4)), h = T.S(13); var rc = new Rectangle(Width - w - T.S(1), T.S(1), w, h); using (var b = new SolidBrush(DotColor)) g.FillRectangle(b, rc); using (var b = new SolidBrush(Color.FromArgb(0x14, 0x14, 0x14))) g.DrawString(s, T.SmallB, b, rc, T.Fmt(StringAlignment.Center)); }
            else if (Dot) using (var b = new SolidBrush(DotColor)) g.FillEllipse(b, Width - T.S(10), T.S(4), T.S(7), T.S(7));
            if (Focused) using (var p = new Pen(T.Muted) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
        }
    }

    /// <summary>Panel flotante del mapa y menus desplegables: grafito opaco, borde fino.</summary>
    internal class FloatPanel : Panel
    {
        public FloatPanel() { DoubleBuffered = true; BackColor = T.Panel; ResizeRedraw = true; }
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); using (var p = new Pen(Color.FromArgb(0x5A, 0x5A, 0x5A))) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1); }
    }

    /// <summary>Panel desplegable anclado a un control de la barra superior o del mapa. Se cierra con Esc o al pulsar fuera. Uno solo abierto a la vez.</summary>
    internal sealed class Popover : FloatPanel, IMessageFilter
    {
        private static Popover _open; private Control _anchor; private bool _filtering;
        public Action Closed, Opened;
        public bool IsOpen { get { return Visible; } }
        public Popover() { Visible = false; TabStop = false; }
        public void ShowBelow(Control anchor, Form host, bool alignRight = true) { Place(anchor, host, alignRight, 0); }
        public void ShowBeside(Control anchor, Form host) { Place(anchor, host, false, 1); }
        public void ShowAbove(Control anchor, Form host) { Place(anchor, host, false, 2); }
        private void Place(Control anchor, Form host, bool alignRight, int mode)
        {
            bool below = mode == 0;
            if (_open != null && _open != this) _open.Close(); _anchor = anchor; if (Parent != host) host.Controls.Add(this);
            var a = host.PointToClient(anchor.Parent.PointToScreen(anchor.Location)); int x, y;
            if (below) { x = alignRight ? a.X + anchor.Width - Width : a.X; y = a.Y + anchor.Height + T.S(3); } else if (mode == 2) { x = a.X + anchor.Width / 2 - Width / 2; y = a.Y - Height - T.S(4); } else { x = a.X + anchor.Width + T.S(6); y = a.Y; }
            x = Math.Max(T.S(4), Math.Min(x, host.ClientSize.Width - Width - T.S(4))); y = Math.Max(0, Math.Min(y, host.ClientSize.Height - Height - T.S(4)));
            Location = new Point(x, y); Visible = true; BringToFront(); _open = this; if (!_filtering) { Application.AddMessageFilter(this); _filtering = true; }
            Opened?.Invoke();
        }
        public void Close()
        {
            if (!Visible) return; Visible = false; if (_open == this) _open = null; if (_filtering) { Application.RemoveMessageFilter(this); _filtering = false; } Closed?.Invoke();
        }
        public static void CloseAny() { if (_open != null) _open.Close(); }
        public static bool AnyOpen { get { return _open != null; } }
        public bool PreFilterMessage(ref Message m)
        {
            const int WM_KEYDOWN = 0x100, WM_LBUTTONDOWN = 0x201, WM_RBUTTONDOWN = 0x204, WM_MBUTTONDOWN = 0x207, WM_NCLBUTTONDOWN = 0xA1;
            if (!Visible) return false;
            if (m.Msg == WM_KEYDOWN && (Keys)m.WParam == Keys.Escape) { Close(); return true; }
            if (m.Msg == WM_LBUTTONDOWN || m.Msg == WM_RBUTTONDOWN || m.Msg == WM_MBUTTONDOWN || m.Msg == WM_NCLBUTTONDOWN)
            {
                var c = Control.FromHandle(m.HWnd); if (c == null) return false;                       // ventanas ajenas (listas desplegables propias): no cierran
                var top = c.TopLevelControl; if (top == null || top != TopLevelControl) return false;
                for (var p = c; p != null; p = p.Parent) if (p == this || p == _anchor) return false;
                Close();
            }
            return false;
        }
        protected override void Dispose(bool disposing) { if (disposing && _filtering) { Application.RemoveMessageFilter(this); _filtering = false; } base.Dispose(disposing); }
    }

    /// <summary>Pestanas principales de la barra superior: Mapa, Registro, Comunicaciones y Visor 3D.</summary>
    internal sealed class TabBar : Control
    {
        public sealed class Tab { public string Text = "", Icon = ""; public int Badge; public Color BadgeColor = T.Accent; internal Rectangle R; }
        public readonly List<Tab> Tabs = new List<Tab>(); private int _sel = -1, _hot = -1; public Action<int> Chosen;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public int Selected { get { return _sel; } set { if (value != _sel) { _sel = value; Invalidate(); } } }
        public TabBar() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); Cursor = Cursors.Hand; Font = T.Ui; AccessibleName = "Espacios principales"; }
        /// <summary>Holgura horizontal de cada pestana (100 % = 52 px de logica). En ventanas estrechas la barra la reduce para no solaparse con el indicador TX.</summary>
        public int Pad = 52;
        public int Measure(int pad = -1) { int w = 0; foreach (var t in Tabs) w += TabW(t, pad < 0 ? Pad : pad); return w; }
        private int TabW(Tab t, int pad = -1) { return TextRenderer.MeasureText(t.Text, T.Ui).Width + T.S(pad < 0 ? Pad : pad); }
        protected override void OnMouseMove(MouseEventArgs e) { int h = At(e.Location); if (h != _hot) { _hot = h; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e) { int h = At(e.Location); if (h >= 0 && Chosen != null) Chosen(h); base.OnMouseClick(e); }
        private int At(Point p) { for (int i = 0; i < Tabs.Count; i++) if (Tabs[i].R.Contains(p)) return i; return -1; }
        /// <summary>true si el punto (coordenadas del control) pertenece a una pestana; el resto de la tira sirve para arrastrar la ventana.</summary>
        public bool IsTab(Point p) { return At(p) >= 0; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Bg); int x = 0;
            for (int i = 0; i < Tabs.Count; i++)
            {
                var t = Tabs[i]; int w = TabW(t); t.R = new Rectangle(x, 0, w, Height); bool sel = i == _sel;
                if (sel || i == _hot) using (var b = new SolidBrush(sel ? T.Head : Color.FromArgb(0x2A, 0x2A, 0x2A))) g.FillRectangle(b, t.R);
                if (sel) using (var b = new SolidBrush(T.Accent)) g.FillRectangle(b, t.R.X, Height - T.S(2), t.R.Width, T.S(2));
                int ico = T.S(15); Icons.Draw(g, t.Icon, new RectangleF(x + T.S(12), (Height - ico) / 2f, ico, ico), sel ? Color.White : T.Muted);
                using (var b = new SolidBrush(sel ? Color.White : T.Text)) g.DrawString(t.Text, T.Ui, b, new RectangleF(x + T.S(32), 0, w - T.S(34), Height), T.Fmt());
                if (t.Badge > 0) { string bs = t.Badge > 99 ? "99+" : t.Badge.ToString(); int bw = Math.Max(T.S(16), TextRenderer.MeasureText(bs, T.SmallB).Width + T.S(8)), bh = T.S(15); var br = new Rectangle(x + w - bw - T.S(6), T.S(5), bw, bh); using (var b = new SolidBrush(t.BadgeColor)) g.FillRectangle(b, br); TextRenderer.DrawText(g, bs, T.SmallB, br, Color.FromArgb(0x1C, 0x1C, 0x1C), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding); }
                x += w;
            }
        }
    }

    /// <summary>Indicador de estado de la barra superior: punto de color + texto + chevron. Siempre visible; abre el panel de estado.</summary>
    internal sealed class StatusButton : Control
    {
        public Color Led = T.Off; public string Label = "Detenida"; public bool Open;
        public StatusButton() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true); Cursor = Cursors.Hand; TabStop = true; AccessibleName = "Estado operativo"; AccessibleRole = AccessibleRole.PushButton; }
        public void Set(Color c, string s) { if (c != Led || s != Label) { Led = c; Label = s; Width = Measure(); Invalidate(); } }
        public int Measure() { return TextRenderer.MeasureText(Label, T.Ui).Width + T.S(52); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; } base.OnKeyDown(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Enter || base.IsInputKey(k); }
        protected override void OnMouseEnter(EventArgs e) { Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); bool hot = ClientRectangle.Contains(PointToClient(Cursor.Position)); g.Clear(Open ? T.Head : hot ? Color.FromArgb(0x2A, 0x2A, 0x2A) : T.Bg);
            using (var b = new SolidBrush(Led)) g.FillEllipse(b, T.S(10), (Height - T.S(9)) / 2, T.S(9), T.S(9));
            using (var b = new SolidBrush(T.Text)) g.DrawString(Label, T.Ui, b, new RectangleF(T.S(26), 0, Width - T.S(44), Height), T.Fmt());
            Icons.Draw(g, "chevron", new RectangleF(Width - T.S(20), (Height - T.S(12)) / 2f, T.S(12), T.S(12)), T.Muted);
            if (Focused) using (var p = new Pen(T.Muted) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
        }
    }

    /// <summary>Indicador TX permanente de la barra superior: la habilitacion de transmision siempre identificable (texto + color).</summary>
    internal sealed class TxChip : Control
    {
        public Color Led = T.Off; public string Label = "TX —"; public string Tip = "";
        public TxChip() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); Cursor = Cursors.Hand; AccessibleName = "Estado de transmision"; }
        private static readonly ToolTip Tips = new ToolTip();
        public void Set(Color c, string s, string tip) { if (c != Led || s != Label || tip != Tip) { Led = c; Label = s; Tip = tip; Tips.SetToolTip(this, tip); AccessibleDescription = tip; Width = Measure(); Invalidate(); } }
        public int Measure() { return TextRenderer.MeasureText(Label, T.SmallB).Width + T.S(26); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Crisp(g); g.Clear(T.Bg); var rc = new Rectangle(0, (Height - T.S(20)) / 2, Width - 1, T.S(20));
            using (var p = new Pen(Led)) g.DrawRectangle(p, rc); using (var b = new SolidBrush(Led)) g.FillEllipse(b, rc.X + T.S(6), rc.Y + (rc.Height - T.S(7)) / 2, T.S(7), T.S(7));
            using (var b = new SolidBrush(T.Text)) g.DrawString(Label, T.SmallB, b, new RectangleF(rc.X + T.S(17), rc.Y, rc.Width - T.S(18), rc.Height), T.Fmt());
        }
    }
}
