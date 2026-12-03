using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AlertasMP
{
    public static class DrawHelpers
    {
        public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            if (radius <= 0)
            {
                path.AddRectangle(bounds);
                return path;
            }
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    public class RoundedButton : Control
    {
        private bool _hover;
        private bool _pressed;

        public Color FillColor { get; set; }
        public Color HoverColor { get; set; }
        public Color BorderColor { get; set; }
        public int BorderRadius { get; set; }

        public RoundedButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            FillColor = Color.FromArgb(0, 158, 227);
            HoverColor = Color.FromArgb(0, 134, 196);
            BorderColor = Color.Transparent;
            BackColor = Color.Transparent;
            ForeColor = Color.White;
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            BorderRadius = 8;
            Cursor = Cursors.Hand;
            Size = new Size(140, 36);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            _pressed = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _pressed = true;
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _pressed = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Color bg = !Enabled
                ? Color.FromArgb(203, 213, 225)
                : _pressed
                    ? ControlPaint.Dark(HoverColor, 0.05f)
                    : _hover
                        ? HoverColor
                        : FillColor;

            Color fg = !Enabled ? Color.FromArgb(148, 163, 184) : ForeColor;

            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = DrawHelpers.RoundedRect(rect, BorderRadius))
            using (var brush = new SolidBrush(bg))
            {
                g.FillPath(brush, path);
                if (BorderColor != Color.Transparent)
                {
                    using (var pen = new Pen(BorderColor, 1f))
                    {
                        g.DrawPath(pen, path);
                    }
                }
            }

            TextRenderer.DrawText(
                g,
                Text,
                Font,
                rect,
                fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
            );
        }
    }

    public class RoundedCard : Panel
    {
        public int BorderRadius { get; set; }
        public Color BorderColor { get; set; }
        public Color CardBackColor { get; set; }

        public RoundedCard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BorderRadius = 12;
            BorderColor = Color.FromArgb(226, 232, 240);
            CardBackColor = Color.White;
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = DrawHelpers.RoundedRect(rect, BorderRadius))
            using (var brush = new SolidBrush(CardBackColor))
            using (var pen = new Pen(BorderColor, 1f))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
        }
    }

    public class StatusPill : Control
    {
        private string _label = "Iniciando...";
        private Color _dotColor = Color.FromArgb(148, 163, 184);
        private Color _bgColor = Color.FromArgb(30, 41, 59);
        private Color _fgColor = Color.FromArgb(203, 213, 225);

        public StatusPill()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            Size = new Size(165, 28);
            BackColor = Color.Transparent;
        }

        public void SetState(string label, Color dotColor, Color bgColor, Color fgColor)
        {
            _label = label ?? "";
            _dotColor = dotColor;
            _bgColor = bgColor;
            _fgColor = fgColor;

            using (var g = CreateGraphics())
            {
                var textSize = TextRenderer.MeasureText(g, _label, Font);
                Width = Math.Max(110, Math.Min(230, textSize.Width + 34));
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = DrawHelpers.RoundedRect(rect, Height / 2))
            using (var bgBrush = new SolidBrush(_bgColor))
            {
                g.FillPath(bgBrush, path);
            }

            // Halo suave + punto central
            int dotY = (Height - 8) / 2;
            using (var halo = new SolidBrush(Color.FromArgb(65, _dotColor)))
            using (var dot = new SolidBrush(_dotColor))
            {
                g.FillEllipse(halo, 9, dotY - 3, 14, 14);
                g.FillEllipse(dot, 12, dotY, 8, 8);
            }

            var textRect = new Rectangle(26, 0, Width - 32, Height);
            TextRenderer.DrawText(
                g,
                _label,
                Font,
                textRect,
                _fgColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
            );
        }
    }

    public class ModernPaymentList : Panel
    {
        private readonly ListBox _list;
        private readonly Label _emptyLabel;
        private readonly List<PaymentEvent> _items = new List<PaymentEvent>();

        private readonly Font _fontTitle = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        private readonly Font _fontSub = new Font("Segoe UI", 8.5f, FontStyle.Regular);
        private readonly Font _fontAmount = new Font("Segoe UI", 11.5f, FontStyle.Bold);
        private readonly Font _fontIcon = new Font("Segoe UI", 11f, FontStyle.Bold);

        public ModernPaymentList()
        {
            BackColor = Color.FromArgb(241, 245, 249);
            Padding = new Padding(0);

            _list = new ListBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(241, 245, 249),
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 64,
                IntegralHeight = false
            };
            _list.DrawItem += OnDrawItem;

            _emptyLabel = new Label
            {
                Text = "Esperando transferencias...\n\nCuando recibas un pago aparecerá aquí y sonará en tu computadora.",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.FromArgb(100, 116, 139),
                Font = new Font("Segoe UI", 9.5f),
                BackColor = Color.White
            };

            Controls.Add(_list);
            Controls.Add(_emptyLabel);
            _emptyLabel.BringToFront();
        }

        public int Count { get { return _items.Count; } }

        public decimal TotalAmount
        {
            get
            {
                decimal sum = 0m;
                foreach (var p in _items) sum += p.Amount;
                return sum;
            }
        }

        public void AddPayment(PaymentEvent ev)
        {
            _items.Insert(0, ev);
            _list.Items.Insert(0, ev);
            if (_items.Count > 100)
            {
                _items.RemoveAt(_items.Count - 1);
                _list.Items.RemoveAt(_list.Items.Count - 1);
            }
            _emptyLabel.Visible = false;
            _list.Invalidate();
        }

        public void ClearPayments()
        {
            _items.Clear();
            _list.Items.Clear();
            _emptyLabel.Visible = true;
            _list.Invalidate();
        }

        private void OnDrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _list.Items.Count) return;
            var ev = _list.Items[e.Index] as PaymentEvent;
            if (ev == null) return;

            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // Fondo exterior
            using (var bg = new SolidBrush(Color.FromArgb(241, 245, 249)))
            {
                g.FillRectangle(bg, e.Bounds);
            }

            // Tarjeta blanca con borde redondeado
            var cardRect = new Rectangle(e.Bounds.X + 2, e.Bounds.Y + 4, e.Bounds.Width - 6, e.Bounds.Height - 8);
            bool isLatest = e.Index == 0;

            using (var path = DrawHelpers.RoundedRect(cardRect, 10))
            using (var cardBrush = new SolidBrush(Color.White))
            using (var borderPen = new Pen(isLatest ? Color.FromArgb(167, 243, 208) : Color.FromArgb(226, 232, 240), isLatest ? 1.5f : 1f))
            {
                g.FillPath(cardBrush, path);
                g.DrawPath(borderPen, path);
            }

            // Circulo verde con icono $
            var iconRect = new Rectangle(cardRect.X + 12, cardRect.Y + (cardRect.Height - 34) / 2, 34, 34);
            using (var iconBg = new SolidBrush(Color.FromArgb(236, 253, 245)))
            using (var iconFg = new SolidBrush(Color.FromArgb(16, 185, 129)))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.FillEllipse(iconBg, iconRect);
                g.DrawString("$", _fontIcon, iconFg, iconRect, sf);
            }

            // Monto a la derecha
            string amountStr = "+ " + SpeechNotifier.FormatAmountDisplay(ev.Amount);
            var amountRect = new Rectangle(cardRect.Right - 170, cardRect.Y, 156, cardRect.Height);
            TextRenderer.DrawText(
                g,
                amountStr,
                _fontAmount,
                amountRect,
                Color.FromArgb(5, 150, 105),
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
            );

            // Titulo (tipo) y subtitulo (hora + pagador)
            int textX = iconRect.Right + 12;
            int textW = Math.Max(80, amountRect.X - textX - 8);
            string typeText = string.IsNullOrWhiteSpace(ev.PaymentType) ? "Transferencia" : ev.PaymentType;
            string payerText = string.IsNullOrWhiteSpace(ev.PayerName) ? "Cliente" : ev.PayerName;
            string subText = ev.Timestamp.ToString("HH:mm:ss") + "  ·  " + payerText;

            TextRenderer.DrawText(
                g,
                typeText,
                _fontTitle,
                new Rectangle(textX, cardRect.Y + 9, textW, 20),
                Color.FromArgb(15, 23, 42),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
            );

            TextRenderer.DrawText(
                g,
                subText,
                _fontSub,
                new Rectangle(textX, cardRect.Y + 30, textW, 18),
                Color.FromArgb(100, 116, 139),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
            );
        }
    }
}
