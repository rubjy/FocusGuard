using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace FocusGuard
{
    internal sealed class Fields : IDisposable
    {
        public readonly Form Form;
        public readonly TableLayoutPanel Grid;
        public readonly FlowLayoutPanel Buttons;
        public Fields(string title, int width, int height)
        {
            Form = Style.Dialog(title, width, height);
            Form.MinimumSize = new Size(420, 300);
            Form.FormBorderStyle = FormBorderStyle.Sizable;
            var outer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                RowCount = 2,
                ColumnCount = 1,
                Padding = new Padding(12)
            };
            outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Form.Controls.Add(outer);
            var scroll = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true
            };
            outer.Controls.Add(scroll, 0, 0);
            Grid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 2,
                AutoSize = true,
                Padding = new Padding(0, 0, 8, 8)
            };
            Grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            Grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
            scroll.Controls.Add(Grid);
            Buttons = new FlowLayoutPanel
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft
            };
            outer.Controls.Add(Buttons, 0, 1);
            var cancel = Style.Button("Cancel", (s, e) => Form.DialogResult = DialogResult.Cancel);
            Buttons.Controls.Add(cancel);
            Form.CancelButton = cancel;
        }

        public void Add(string label, Control control)
        {
            int row = Grid.RowCount++;
            Grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var l = new Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                MaximumSize = new Size(200, 0),
                Margin = new Padding(2, 7, 8, 7)
            };
            Grid.Controls.Add(l, 0, row);
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            control.Margin = new Padding(3, 5, 3, 5);
            Grid.Controls.Add(control, 1, row);
        }

        public TextBox Text(string label, string initial, bool multi = false)
        {
            var c = new TextBox
            {
                Text = initial ?? "",
                Multiline = multi,
                Height = multi ? 90 : 28,
                ScrollBars = multi ? ScrollBars.Vertical : ScrollBars.None,
                MaxLength = multi ? 8000000 : 2048
            };
            Add(label, c);
            return c;
        }

        public NumericUpDown Number(string label, int value, int max = int.MaxValue)
        {
            var c = new NumericUpDown
            {
                Maximum = max,
                Value = value,
                ThousandsSeparator = true
            };
            Add(label, c);
            return c;
        }

        public ComboBox ChooseGroup(List<Group> groups, string id)
        {
            var choice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = "Name" };
            choice.Items.AddRange(groups.Cast<object>().ToArray());
            choice.SelectedIndex = groups.FindIndex(g => g.Id == id);
            Add("Group", choice);
            return choice;
        }

        public void Section(string title)
        {
            int row = Grid.RowCount++;
            Grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var heading = new Label { Text = title, AutoSize = true, Font = new Font(Form.Font, FontStyle.Bold),
                Margin = new Padding(2, 14, 2, 2) };
            Grid.Controls.Add(heading, 0, row);
            Grid.SetColumnSpan(heading, 2);
        }

        public CheckBox Flag(string label, bool initial)
        {
            var c = new CheckBox
            {
                Checked = initial,
                Text = label,
                AutoSize = true
            };
            Add("", c);
            return c;
        }

        public void Hint(string text)
        {
            var c = new Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(430, 0),
                ForeColor = Style.Muted, Tag = Style.Role.Hint
            };
            Add("", c);
        }

        public bool Show(IWin32Window owner, string action, Action accept)
        {
            var ok = Style.Button(action, (s, e) =>
            {
                try
                {
                    accept();
                    Form.DialogResult = DialogResult.OK;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(Form, ex.Message, "FocusGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            });
            Style.Primary(ok);
            Buttons.Controls.Add(ok);
            Form.AcceptButton = ok;
            return Form.ShowDialog(owner) == DialogResult.OK;
        }

        public void Dispose()
        {
            Form.Dispose();
        }
    }

    internal static class Editors
    {
        public static string SelectApp(IWin32Window owner, bool installed)
        {
            using (var f = Style.Dialog(installed ? "Installed applications" : "Running applications", 720, 440))
            {
                var list = new ListBox
                {
                    Dock = DockStyle.Fill,
                    HorizontalScrollbar = true
                };
                var search = new TextBox
                {
                    Dock = DockStyle.Top
                };
                string[] items = (installed ? Style.Installed() : Style.Running()).ToArray();
                Action filter = () =>
                {
                    list.BeginUpdate();
                    list.Items.Clear();
                    foreach (string p in items.Where(p => p.IndexOf(search.Text, StringComparison.OrdinalIgnoreCase) >= 0))
                        list.Items.Add(p);
                    list.EndUpdate();
                };
                filter();
                search.TextChanged += (s, e) => filter();
                var choose = Style.Button("Use selected executable", (s, e) =>
                {
                    if (list.SelectedItem != null)
                        f.DialogResult = DialogResult.OK;
                });
                choose.Dock = DockStyle.Bottom;
                list.DoubleClick += (s, e) => choose.PerformClick();
                f.Controls.Add(list);
                f.Controls.Add(search);
                f.Controls.Add(choose);
                f.AcceptButton = choose;
                return f.ShowDialog(owner) == DialogResult.OK ? list.SelectedItem as string : null;
            }
        }

        public static bool EntryForm(IWin32Window owner, Group group, MemberList list, Entry original, bool bulk, Action<List<Entry>> save)
        {
            bool app = list == MemberList.Application, editing = original != null;
            var target = original ?? new Entry { Group = group.Id };
            string action = editing ? "Edit member" : app ? "Add application" : bulk ? "Bulk add websites" : "Add website";
            using (var f = new Fields(action + " — " + group.Name, 660, app ? 435 : 510))
            {
                f.Hint(group.Mode + " group");
                var text = f.Text(app ? "Executable name or path" : bulk ? "One domain per line" : "Domain", target.Target, bulk);
                if (app)
                {
                    var row = new FlowLayoutPanel
                    {
                        AutoSize = true
                    };
                    foreach (string kind in new[]
                    {
                        "Running",
                        "Installed",
                        "Browse"
                    }

                    )
                    {
                        string k = kind;
                        row.Controls.Add(Style.Button(k, (s, e) =>
                        {
                            if (k == "Browse")
                            {
                                using (var dlg = new OpenFileDialog
                                {
                                    Filter = "Applications (*.exe)|*.exe",
                                    CheckFileExists = true
                                }

                                )
                                    if (dlg.ShowDialog(f.Form) == DialogResult.OK)
                                        text.Text = dlg.FileName;
                            }
                            else
                            {
                                string path = SelectApp(f.Form, k == "Installed");
                                if (path != null)
                                    text.Text = path;
                            }
                        }));
                    }

                    f.Add("", row);
                }
                else
                    f.Hint("Examples: example.com, music.example.com, *.example.com");
                var sub = app ? null : f.Flag("Include subdomains", target.Subdomains);
                var enabled = f.Flag("Enabled", target.Enabled);
                var pause = f.Number("Pause entry for minutes", target.SnoozeUntil > DateTime.UtcNow.Ticks ? (int)Math.Min(int.MaxValue, Math.Ceiling(TimeSpan.FromTicks(target.SnoozeUntil - DateTime.UtcNow.Ticks).TotalMinutes)) : 0);
                if (!app)
                    f.Hint(group.Mode == "Whitelist" ? "Pausing an allowance removes its permission while paused." : "Pausing an entry skips its restriction while paused.");
                return f.Show(owner, editing ? "Save changes" : "Add", () =>
                {
                    var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var entries = new List<Entry>();
                    foreach (string line in text.Text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (String.IsNullOrWhiteSpace(line) || (!app && line.TrimStart().StartsWith("#")))
                            continue;
                        string key = app ? ProcessGuard.CleanTarget(line) : Domain.Normalize(line, true);
                        if (!unique.Add(key))
                            continue;
                        entries.Add(new Entry { Target = key, Group = group.Id, Subdomains = sub != null && sub.Checked, Enabled = enabled.Checked, SnoozeUntil = pause.Value == 0 ? 0 : DateTime.UtcNow.AddMinutes((double)pause.Value).Ticks });
                    }

                    if (entries.Count == 0)
                        throw new ArgumentException("Enter at least one target.");
                    save(entries);
                });
            }
        }

        public static bool GroupForm(IWin32Window owner, Group g, Action<Group> save)
        {
            using (var f = new Fields("Group settings", 690, 660))
            {
                var name = f.Text("Group name", g.Name);
                var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                mode.Items.AddRange(new[] { "Blacklist", "Whitelist" });
                mode.SelectedItem = g.Mode;
                f.Add("List type", mode);
                var enabled = f.Flag("Group enabled", g.Enabled);
                f.Hint("While any whitelist is active, only websites on active whitelists can open. A whitelisted app overrides matching blacklists. Unlisted apps stay available.");
                f.Section("Schedule");
                var windows = f.Text("Weekly periods", g.Windows, true);
                f.Hint("Use Mon,Tue 09:00-12:00 on one line per period. Blank means every day, all day. Overnight periods belong to the start day.");
                var scheduleOptions = f.Flag("Show period builder and end date", g.Until > 0);
                int firstOption = f.Grid.RowCount;
                var days = new CheckedListBox
                {
                    CheckOnClick = true,
                    Height = 68,
                    MultiColumn = true,
                    ColumnWidth = 58
                };
                days.Items.AddRange(new[] { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" });
                f.Add("Build a period", days);
                var row = new FlowLayoutPanel
                {
                    AutoSize = true
                };
                var start = new DateTimePicker
                {
                    Format = DateTimePickerFormat.Custom,
                    CustomFormat = "HH:mm",
                    ShowUpDown = true,
                    Width = 70,
                    Value = DateTime.Today.AddHours(9)
                };
                var stop = new DateTimePicker
                {
                    Format = DateTimePickerFormat.Custom,
                    CustomFormat = "HH:mm",
                    ShowUpDown = true,
                    Width = 70,
                    Value = DateTime.Today.AddHours(17)
                };
                row.Controls.Add(start);
                row.Controls.Add(stop);
                row.Controls.Add(Style.Button("Append", (s, e) =>
                {
                    if (days.CheckedItems.Count > 0)
                        windows.AppendText((windows.TextLength > 0 ? Environment.NewLine : "") + String.Join(",", days.CheckedItems.Cast<string>()) + " " + start.Value.ToString("HH:mm") + "-" + stop.Value.ToString("HH:mm"));
                }));
                f.Add("", row);
                var temp = new DateTimePicker
                {
                    Format = DateTimePickerFormat.Custom,
                    CustomFormat = "yyyy-MM-dd HH:mm",
                    ShowCheckBox = true,
                    Value = g.Until > 0 ? new DateTime(g.Until, DateTimeKind.Utc).ToLocalTime() : DateTime.Now.AddHours(1),
                    Checked = g.Until > 0
                };
                f.Add("End permanently at", temp);
                var span = f.Number("Temporary duration (minutes)", 0);
                f.Hint("A positive duration sets the group end relative to the time you save.");
                var optionalRows = f.Grid.Controls.Cast<Control>().Where(control => f.Grid.GetRow(control) >= firstOption).ToArray();
                Action showOptions = () => {
                    f.Grid.SuspendLayout();
                    foreach (var control in optionalRows) control.Visible = scheduleOptions.Checked;
                    f.Grid.ResumeLayout(true);
                };
                scheduleOptions.CheckedChanged += (s, e) => showOptions();
                showOptions();
                f.Section("Daily limits");
                var opens = f.Number("Openings per day", g.Opens);
                var minutes = f.Number("Minutes per day", g.Minutes);
                var hard = f.Flag("Stop apps and whitelisted sites at the daily limit", g.HardLimit);
                f.Hint("Zero leaves that limit off. Blacklisted sites stop at their daily limit, or immediately if neither limit is set.");
                f.Section("Opening controls");
                var require = f.Flag("Require an intentional opening", g.RequireOpening);
                var interval = f.Number("Interrupt after minutes", g.Interval);
                f.Hint("An interruption interval also requires an intentional opening at the start of each session.");
                var prompt = f.Text("Opening prompt", g.Prompt);
                var delay = f.Number("Initial wait (seconds)", g.Delay);
                var step = f.Number("Increase per opening (seconds)", g.Step);
                var max = f.Number("Maximum wait (seconds)", g.MaxDelay);
                Action update = () => {
                    hard.Enabled = opens.Value > 0 || minutes.Value > 0;
                    bool usesPrompt = require.Checked || interval.Value > 0 || (hard.Enabled && !hard.Checked);
                    prompt.Enabled = delay.Enabled = step.Enabled = max.Enabled = usesPrompt;
                };
                require.CheckedChanged += (s, e) => update();
                interval.ValueChanged += (s, e) => update();
                opens.ValueChanged += (s, e) => update();
                minutes.ValueChanged += (s, e) => update();
                hard.CheckedChanged += (s, e) => update();
                update();
                return f.Show(owner, "Save group", () =>
                {
                    var v = new Group
                    {
                        Id = g.Id,
                        Name = name.Text.Trim(),
                        Mode = (string)mode.SelectedItem, Enabled = enabled.Checked,
                        RequireOpening = require.Checked,
                        Prompt = prompt.Text,
                        Delay = (int)delay.Value,
                        Step = (int)step.Value,
                        MaxDelay = (int)max.Value,
                        Opens = (int)opens.Value,
                        Minutes = (int)minutes.Value,
                        Interval = (int)interval.Value,
                        HardLimit = hard.Checked,
                        Windows = windows.Text,
                        Until = span.Value > 0 ? DateTime.UtcNow.AddMinutes((double)span.Value).Ticks : temp.Checked ? temp.Value.ToUniversalTime().Ticks : 0
                    };
                    v.Validate();
                    save(v);
                });
            }
        }

    }
}
