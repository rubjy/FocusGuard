using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FocusGuard
{
    internal static partial class Style
    {
        public enum Role { PrimaryButton, Hint, Accent }
        public sealed class DialogMarker { }
        public static bool Dark { get; set; }
        public static Color Paper { get { return Dark ? Color.FromArgb(26, 32, 39) : Color.FromArgb(249, 250, 248); } }
        public static Color Surface { get { return Dark ? Color.FromArgb(39, 48, 57) : Color.White; } }
        public static Color Ink { get { return Dark ? Color.FromArgb(235, 241, 244) : Navy; } }
        public static Color Muted { get { return Dark ? Color.FromArgb(188, 201, 209) : Color.DimGray; } }
        public static Color AccentText { get { return Dark ? Color.FromArgb(135, 221, 209) : Teal; } }
        public static Color Border { get { return Dark ? Color.FromArgb(81, 97, 109) : Color.FromArgb(195, 207, 209); } }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public static void TitleBar(Form form)
        {
            if (!form.IsHandleCreated) return;
            int enabled = Dark ? 1 : 0;
            // Windows versions without this caption attribute keep their system caption.
            DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int));
        }

        sealed class ThemedButton : Button
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                if (!Dark || Enabled) { base.OnPaint(e); return; }
                var background = Equals(Tag, Role.PrimaryButton) ? Color.FromArgb(39, 75, 77) : Surface;
                using (var fill = new SolidBrush(background)) e.Graphics.FillRectangle(fill, ClientRectangle);
                ControlPaint.DrawBorder(e.Graphics, ClientRectangle, Border, ButtonBorderStyle.Solid);
                var bounds = Rectangle.Inflate(ClientRectangle, -3, -1);
                TextRenderer.DrawText(e.Graphics, Text, Font, bounds, Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }

        public static void Primary(Button button)
        {
            button.Tag = Role.PrimaryButton;
            button.BackColor = Teal;
            button.ForeColor = Color.White;
        }

        public static void ApplyDialog(Form form)
        {
            form.BackColor = Paper;
            form.ForeColor = Ink;
            TitleBar(form);
            foreach (Control child in form.Controls) Apply(child);
        }

        public static void Apply(Control c)
        {
            var button = c as Button;
            if (button != null) {
                bool primary = Equals(button.Tag, Role.PrimaryButton);
                button.BackColor = primary ? Teal : Surface;
                button.ForeColor = primary ? Color.White : Ink;
                button.FlatAppearance.BorderColor = Border;
            } else if (c is Label) {
                c.ForeColor = Equals(c.Tag, Role.Hint) ? Muted : Equals(c.Tag, Role.Accent) ? AccentText : Ink;
            } else if (c is TextBoxBase || c is ListBox || c is ListView || c is ComboBox || c is UpDownBase) {
                c.BackColor = Surface;
                c.ForeColor = Ink;
                var list = c as ListView;
                if (list != null) list.OwnerDraw = Dark;
                var combo = c as ComboBox;
                if (combo != null) combo.FlatStyle = Dark ? FlatStyle.Flat : FlatStyle.Standard;
            } else if (c is CheckBox || c is RadioButton) {
                c.ForeColor = Ink;
            } else if (c is DateTimePicker) {
                var picker = (DateTimePicker)c;
                picker.CalendarMonthBackground = Surface;
                picker.CalendarForeColor = Ink;
                picker.CalendarTitleBackColor = Teal;
                picker.CalendarTitleForeColor = Color.White;
                picker.CalendarTrailingForeColor = Muted;
            }
            foreach (Control child in c.Controls) Apply(child);
        }

        public static void PrepareTable(ListView list)
        {
            if (list.Columns.Count > 0) {
                var last = list.Columns[list.Columns.Count - 1];
                int minimum = last.Width;
                list.SizeChanged += (s, e) => {
                    int preceding = 0;
                    for (int i = 0; i < list.Columns.Count - 1; i++) preceding += list.Columns[i].Width;
                    int width = Math.Max(minimum, list.ClientSize.Width - preceding);
                    if (last.Width != width) last.Width = width;
                };
            }
            list.DrawColumnHeader += (sender, e) => {
                using (var background = new SolidBrush(Paper))
                    e.Graphics.FillRectangle(background, e.Bounds);
                using (var separator = new Pen(Border))
                    e.Graphics.DrawLine(separator, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                var bounds = Rectangle.Inflate(e.Bounds, -5, 0);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, list.Font, bounds, Ink,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            list.DrawItem += (sender, e) => e.DrawDefault = true;
            list.DrawSubItem += (sender, e) => e.DrawDefault = true;
        }

        sealed class MenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Surface; } }
            public override Color MenuBorder { get { return Border; } }
            public override Color MenuItemSelected { get { return Dark ? Color.FromArgb(54, 78, 84) : Color.FromArgb(217, 239, 236); } }
            public override Color MenuItemBorder { get { return Border; } }
        }

        public static void Menu(ContextMenuStrip menu)
        {
            menu.BackColor = Surface;
            menu.ForeColor = Ink;
            menu.Renderer = new ToolStripProfessionalRenderer(new MenuColors()) { RoundedEdges = false };
            foreach (ToolStripItem item in menu.Items) item.ForeColor = Ink;
        }
    }
}
