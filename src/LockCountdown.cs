using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace FocusGuard
{
    internal sealed class LockCountdown : Control
    {
        Font digits;
        int fittedLength;
        Size fittedSize;

        internal LockCountdown()
        {
            Dock = DockStyle.Fill;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            AccessibleRole = AccessibleRole.StaticText;
            AccessibleName = "Settings lock countdown";
            TabStop = false;
        }

        internal void SetRemaining(long ticks)
        {
            long seconds = ticks <= 0 ? 0 : 1 + (ticks - 1) / TimeSpan.TicksPerSecond;
            string display = String.Format(CultureInfo.InvariantCulture, "{0}{1:00}:{2:00}:{3:00}",
                seconds >= 86400 ? (seconds / 86400).ToString(CultureInfo.InvariantCulture) + "d " : "",
                seconds / 3600 % 24, seconds / 60 % 60, seconds % 60);
            if (Text == display) return;
            Text = display;
            Fit();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPrefix);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Fit();
        }

        void Fit()
        {
            if (Text.Length == 0 || Width < 2 || Height < 2 ||
                (Text.Length == fittedLength && ClientSize == fittedSize)) return;
            fittedLength = Text.Length;
            fittedSize = ClientSize;
            using (var reference = new Font("Consolas", 100, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                Size measure = TextRenderer.MeasureText(Text, reference);
                float pixels = (float)(100 * Math.Min(Width * .88 / measure.Width, Height * .76 / measure.Height));
                var previous = digits;
                digits = new Font(reference.FontFamily, Math.Max(1, pixels), reference.Style, GraphicsUnit.Pixel);
                Font = digits;
                if (previous != null) previous.Dispose();
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && digits != null) { digits.Dispose(); digits = null; }
        }
    }
}
