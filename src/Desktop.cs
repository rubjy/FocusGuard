using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FocusGuard
{
    internal sealed class Desk : Form
    {
        readonly Func<Request, string> call, transport;
        readonly Func<WindowConnection> connectWindow;
        readonly bool startInTray;
        WindowConnection window;
        readonly TableLayoutPanel layout = new TableLayoutPanel();
        readonly LockCountdown countdown = new LockCountdown();
        readonly TableLayoutPanel page = new TableLayoutPanel();
        readonly FlowLayoutPanel nav = new FlowLayoutPanel();
        readonly Label footer = new Label();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        readonly Timer timer = new Timer
        {
            Interval = 1000
        };
        readonly Dictionary<string, Button> tabs = new Dictionary<string, Button>();
        internal static readonly string[] Pages =
        {
            "Dashboard",
            "Groups",
            "Settings Lock",
            "Usage Statistics",
            "Settings"
        };
        Snapshot state;
        string current = "Dashboard", openGroupId;
        bool busy, shutdown, started, countdownOnly, quitting;
        long lastLockDuration;
        int ticks;
        long seen;
        Label liveLock;
        CheckBox signInToggle;
        Label signInError;
        Form alert;
        readonly ToolStripMenuItem quitItem;
        bool? appliedDark;
        int viewVersion;
        internal ContextMenuStrip TrayMenu { get { return trayMenu; } }
        public Desk(Func<Request, string> transport, bool startTray = false, Func<WindowConnection> windowFactory = null)
        {
            this.transport = transport;
            startInTray = startTray;
            Activated += (s, e) => { if (Visible && !countdownOnly && !quitting) RefreshSignInToggle(); };
            connectWindow = windowFactory ?? Client.OpenWindow;
            call = request => {
                request.Window = window == null ? null : window.Id;
                return transport(request);
            };
            Text = "FocusGuard";
            Font = new Font("Segoe UI", 10);
            MinimumSize = new Size(800, 570);
            Size = new Size(1050, 720);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Style.Paper;
            Icon = Brand.Icon();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 2;
            layout.RowCount = 2;
            layout.Margin = Padding.Empty;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 188));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            Controls.Add(layout);
            nav.Dock = DockStyle.Fill;
            nav.BackColor = Style.Navy;
            nav.FlowDirection = FlowDirection.TopDown;
            nav.WrapContents = false;
            nav.AutoScroll = true;
            nav.Padding = new Padding(9, 18, 7, 8);
            nav.Margin = Padding.Empty;
            layout.Controls.Add(nav, 0, 0);
            layout.SetRowSpan(nav, 2);
            nav.Controls.Add(new Label { Text = "FocusGuard", AutoSize = true, Font = new Font("Segoe UI Semibold", 19), ForeColor = Color.White, Margin = new Padding(8, 3, 0, 24) });
            foreach (string p in Pages)
            {
                string selected = p;
                var b = Style.Button(p, (s, e) => {
                    if (selected == "Groups") openGroupId = null;
                    Go(selected);
                });
                b.Width = 159;
                b.Height = 39;
                b.AutoSize = false;
                b.FlatAppearance.BorderSize = 0;
                b.TextAlign = ContentAlignment.MiddleLeft;
                b.ForeColor = Color.White;
                b.BackColor = Style.Navy;
                nav.Controls.Add(b);
                tabs.Add(p, b);
            }

            page.Dock = DockStyle.Fill;
            page.ColumnCount = 1;
            page.Padding = new Padding(22, 13, 20, 10);
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.Controls.Add(page, 1, 0);
            footer.AutoEllipsis = true;
            footer.TextAlign = ContentAlignment.MiddleLeft;
            footer.Dock = DockStyle.Fill;
            footer.Padding = new Padding(20, 0, 3, 0);
            footer.ForeColor = Style.AccentText;
            layout.Controls.Add(footer, 1, 1);
            tray.Icon = Icon;
            tray.Text = "FocusGuard";
            tray.ContextMenuStrip = trayMenu;
            trayMenu.Opening += (s, e) => { if (countdownOnly && Visible) e.Cancel = true; };
            trayMenu.ShowImageMargin = false;
            trayMenu.Items.Add("Open", null, (s, e) => OpenDashboard());
            tray.DoubleClick += (s, e) => OpenDashboard();
            quitItem = (ToolStripMenuItem)trayMenu.Items.Add("Quit", null, async (s, e) =>
            {
                if (!quitItem.Available || quitting) return;
                quitting = true;
                quitItem.Enabled = false;
                tray.Text = "FocusGuard is quitting";
                try { await Task.Run(() => transport(new Request { Op = "quit" })); }
                catch (Exception ex)
                {
                    if (IsDisposed) return;
                    quitting = false;
                    quitItem.Enabled = true;
                    MessageBox.Show(this, "FocusGuard could not finish quitting. " + ex.Message, "FocusGuard", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                if (IsDisposed) return;
                shutdown = true;
                Close();
            });
            quitItem.Available = false;
            timer.Tick += (s, e) => PulseTick();
            VisibleChanged += (s, e) => { if (!Visible) DropWindow(); };
            Disposed += (s, e) => {
                DropWindow();
                if (!layout.IsDisposed) layout.Dispose();
                if (!countdown.IsDisposed) countdown.Dispose();
            };
            FormClosing += (s, e) =>
            {
                if (!shutdown && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    Hide();
                }
            };
            FormClosed += (s, e) =>
            {
                timer.Dispose();
                tray.Dispose();
                trayMenu.Dispose();
            };
        }

        protected override void SetVisibleCore(bool value)
        {
            if (value && !Visible && connectWindow != null)
            {
                if (!started)
                {
                    started = true;
                    tray.Visible = true;
                    timer.Start();
                    if (startInTray) { Go(current); return; }
                }
                // Resolve the new window's lock before Windows can paint the dashboard.
                Go(current, true);
            }
            base.SetVisibleCore(value);
        }

        public void OpenDashboard()
        {
            if (!Visible) { current = "Dashboard"; Show(); }
            else if (!countdownOnly) Go("Dashboard");
            WindowState = FormWindowState.Normal;
            Activate();
        }

        protected override void WndProc(ref Message message)
        {
            const int systemCommand = 0x112, keyMenu = 0xf100, mouseMenu = 0xf090;
            const int systemKeyDown = 0x104, altHeld = 1 << 29;
            if (countdownOnly)
            {
                if (message.Msg == systemCommand)
                {
                    long command = message.WParam.ToInt64() & 0xfff0;
                    if (command == keyMenu || command == mouseMenu) return;
                }
                if (message.Msg == systemKeyDown && message.WParam.ToInt64() == (int)Keys.F4 &&
                    (message.LParam.ToInt64() & altHeld) != 0)
                {
                    Close();
                    return;
                }
            }
            base.WndProc(ref message);
        }

        static string Duration(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return (t.Days > 0 ? t.Days + "d " : "") + t.ToString(@"hh\:mm\:ss");
        }

        void DropWindow()
        {
            var old = window;
            window = null;
            if (old != null) old.Dispose();
        }

        static string LockText(SettingsWait wait)
        {
            if (!wait.Enabled) return "Off";
            if (!wait.WindowOpen) return "Locked · Open FocusGuard to start the wait";
            if (!wait.Locked) return "Editable until the window closes";
            long seconds = 1 + (wait.Remaining - 1) / TimeSpan.TicksPerSecond;
            return String.Format("Locked · {0}{1:00}:{2:00}:{3:00} remaining",
                seconds >= 86400 ? (seconds / 86400) + "d " : "", seconds / 3600 % 24, seconds / 60 % 60, seconds % 60);
        }

        bool Locked { get { return state == null || state.Wait.Locked; } }

        void PresentCountdown(long remaining)
        {
            if (alert != null) alert.Close();
            if (!countdownOnly)
            {
                countdownOnly = true;
                trayMenu.Close();
                foreach (var owned in OwnedForms) owned.Close();
                ActiveControl = null;
                Controls.Remove(layout);
                FormBorderStyle = FormBorderStyle.None;
                Controls.Add(countdown);
            }
            countdown.BackColor = Style.Paper;
            countdown.ForeColor = Style.Ink;
            countdown.SetRemaining(remaining);
        }

        void PresentPages()
        {
            if (!countdownOnly) return;
            countdownOnly = false;
            Controls.Remove(countdown);
            FormBorderStyle = FormBorderStyle.Sizable;
            Controls.Add(layout);
            Style.TitleBar(this);
        }

        internal void Go(string p, bool opening = false)
        {
            viewVersion++;
            if (!countdownOnly || opening) current = p;
            try
            {
                if ((Visible || opening) && window == null) window = connectWindow();
                state = Json.Read<Snapshot>(call(new Request { Op = "view" }));
                ApplyDesktop(state.Desktop);
                lastLockDuration = state.Wait.Enabled ? state.Wait.Duration : 0;
                if (state.Wait.Locked)
                {
                    PresentCountdown(state.Wait.Remaining);
                    return;
                }
                Draw();
                PresentPages();
            }
            catch (Exception ex)
            {
                state = null;
                if (lastLockDuration > 0)
                {
                    if (opening || !countdownOnly) PresentCountdown(lastLockDuration);
                    return;
                }
                PresentPages();
                Reset();
                Heading("Service unavailable");
                Line(ex.Message);
                Bar(ActionButton("Reconnect", () => Go(current)), ActionButton("Installation and usage", OpenGuide));
                footer.Text = "The desktop cannot verify enforcement status.";
            }
        }

        void ApplyDesktop(DesktopPreferences preferences)
        {
            quitItem.Available = !preferences.HideTrayQuit;
            if (appliedDark == preferences.DarkMode) return;
            appliedDark = preferences.DarkMode;
            Style.Dark = preferences.DarkMode;
            BackColor = Style.Paper;
            ForeColor = Style.Ink;
            footer.ForeColor = Style.AccentText;
            Style.TitleBar(this);
            Style.Menu(trayMenu);
            foreach (Form form in Application.OpenForms)
                if (form != this && form.Tag is Style.DialogMarker) Style.ApplyDialog(form);
        }

        void Reset()
        {
            signInToggle = null;
            signInError = null;
            page.SuspendLayout();
            foreach (Control c in page.Controls.Cast<Control>().ToArray())
            {
                page.Controls.Remove(c);
                c.Dispose();
            }

            page.RowStyles.Clear();
            page.RowCount = 0;
            page.ResumeLayout();
            liveLock = null;
            foreach (var b in tabs)
                b.Value.BackColor = b.Key == current ? Style.Teal : Style.Navy;
        }

        void Row(Control c, bool fill = false)
        {
            int n = page.RowCount++;
            page.RowStyles.Add(new RowStyle(fill ? SizeType.Percent : SizeType.AutoSize, fill ? 100 : 0));
            c.Dock = DockStyle.Fill;
            Style.Apply(c);
            page.Controls.Add(c, 0, n);
        }

        void Heading(string t)
        {
            Row(new Label { Text = t, AutoSize = true, Font = new Font("Segoe UI Semibold", 21), ForeColor = Style.Ink, Margin = new Padding(0, 0, 0, 5) });
        }

        Label Line(string t)
        {
            var l = new Label
            {
                Text = t,
                AutoSize = true,
                MaximumSize = new Size(Math.Max(480, ClientSize.Width - 255), 0),
                Margin = new Padding(1, 3, 0, 6),
                ForeColor = Style.Ink
            };
            Row(l);
            return l;
        }

        Button ActionButton(string t, Action act, bool edit = false)
        {
            var b = Style.Button(t, (s, e) =>
            {
                try
                {
                    act();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, "FocusGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            });
            b.Enabled = !edit || !Locked;
            return b;
        }

        void Bar(params Control[] controls)
        {
            var f = new FlowLayoutPanel
            {
                AutoSize = true,
                Margin = Padding.Empty
            };
            f.Controls.AddRange(controls);
            Row(f);
        }

        static ListView Table(params string[] columns)
        {
            var list = new ListView
            {
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = true,
                GridLines = false,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Style.Surface,
                Margin = new Padding(0, 7, 0, 3)
            };
            foreach (string s in columns)
            {
                var col = s.Split('|');
                list.Columns.Add(col[0], Int32.Parse(col[1]));
            }

            Style.PrepareTable(list);
            return list;
        }

        static void Item(ListView l, object tag, params string[] columns)
        {
            l.Items.Add(new ListViewItem(columns) { Tag = tag });
        }

        static T One<T>(ListView l)
            where T : class
        {
            if (l.SelectedItems.Count != 1)
                throw new ArgumentException("Select one row.");
            return (T)l.SelectedItems[0].Tag;
        }

        static bool Confirm(IWin32Window w, string text)
        {
            return MessageBox.Show(w, text, "FocusGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        void Change(Action<Config> mutation, Action afterSave = null)
        {
            var c = Json.Read<Config>(Json.Write(state.Config));
            mutation(c);
            Commit(c, afterSave);
        }

        void Commit(Config c, Action afterSave = null)
        {
            c.Validate();
            call(new Request { Op = "apply", Config = c });
            if (afterSave != null) afterSave();
            Go(current);
        }

        void Draw()
        {
            Reset();
            page.SuspendLayout();
            try
            {
                var group = current == "Groups" ? state.Config.Groups.FirstOrDefault(g => g.Id == openGroupId) : null;
                Heading(group == null ? current : group.Name);
                footer.Text = "Service connected   ·   " + (state.Config.WebOn ? "Browser protection on" : "Browser management off") + "   ·   Settings " + LockText(state.Wait).ToLowerInvariant();
                if (current == "Dashboard")
                    Dashboard();
                else if (group != null)
                    MembersPage(group);
                else if (current == "Groups")
                    Groups();
                else if (current == "Settings Lock")
                    LockPage();
                else if (current == "Usage Statistics")
                    Stats();
                else
                    Settings();
            }
            finally
            {
                page.ResumeLayout(true);
            }
        }

        void Dashboard()
        {
            var c = state.Config;
            var idx = new Index(c);
            var now = new DateTime(state.Now, DateTimeKind.Utc);
            int apps = c.Apps.Count(e => e.Active(now.Ticks) && idx.On(c.GroupFor(e), now)), sites = c.Websites.Count(e => e.Active(now.Ticks) && idx.On(c.GroupFor(e), now));
            Line(apps + " scheduled application targets    ·    " + sites + " scheduled website entries    ·    " + (c.WebOn ? "Browser protection on" : "Browser protection off"));
            liveLock = Line("Settings " + LockText(state.Wait));
            if (c.WebOn && idx.WhitelistActive(now) && !c.Websites.Any(e => e.Active(now.Ticks) &&
                idx.GroupOf(e).Mode == "Whitelist" && idx.On(idx.GroupOf(e), now)))
                Line("Your active whitelist groups currently allow no websites. Add a website to one of those groups to allow it.");
            Line(state.Health + "   ·   " + state.BrowserHealth);
            var list = Table("Target|200", "Group or reason|190", "Status|170", "Remaining today|175");
            Bar(ActionButton("Review selected opening", () => Review(One<object>(list) as Notice)), ActionButton("Website opening requests", Pending), ActionButton("Refresh", () => Go(current)));
            foreach (var n in state.Notices.Take(8))
                Item(list, n, n.Label, n.Reason, n.CanOpen ? "Opening available" : "Blocked", "");
            foreach (var e in c.Apps.Concat(c.WebOn ? c.Websites : Enumerable.Empty<Entry>()).Where(e => e.Active(now.Ticks) && idx.On(c.GroupFor(e), now)))
            {
                bool app = c.Apps.Contains(e);
                var g = c.GroupFor(e);
                var cnt = CountFor((app ? "App | " : "Web | ") + e.Target);
                Item(list, e, e.Target, g.Name, g.Mode, Budget(g, cnt));
            }

            Row(list, true);
        }

        Count CountFor(string k)
        {
            Dictionary<string, Count> day;
            Count count;
            return state.Days.TryGetValue(state.Day, out day) && day.TryGetValue(k, out count) ? count : new Count();
        }

        static string Budget(Group g, Count c)
        {
            var parts = new List<string>();
            if (g.Opens > 0)
                parts.Add(Math.Max(0, g.Opens - c.Opens) + " opens");
            if (g.Minutes > 0)
                parts.Add(Duration(g.Minutes * 60.0 - c.Seconds));
            return parts.Count == 0 ? "—" : String.Join(" / ", parts);
        }

        void WebToggle()
        {
            bool on = !state.Config.WebOn;
            if (!Confirm(this, on ? "Direct Chrome, Edge, Brave and Firefox on this computer through FocusGuard? This replaces their current proxy routing while enabled. Restart browsers after the change." : "Release FocusGuard browser routing and stop website enforcement?"))
                return;
            Change(c => c.WebOn = on);
        }

        void MembersPage(Group group)
        {
            var cfg = state.Config;
            const MemberList siteList = MemberList.Website;
            var members = cfg.Members(group.Id).ToList();
            var groupToggle = ActionButton(group.Enabled ? "Turn group off" : "Turn group on", () =>
                Change(c => c.Groups.Single(g => g.Id == group.Id).Enabled = !group.Enabled), true);
            if (!group.Enabled) Style.Primary(groupToggle);
            Bar(ActionButton("All groups", () => { openGroupId = null; Go("Groups"); }),
                groupToggle,
                ActionButton("Group settings", () => EditGroup(group), true),
                ActionButton("Remove group", () => RemoveGroup(group), true));
            var table = Table("Website or application|240", "Type|110", "Status|150", "Remaining today|150");
            var query = new TextBox { Width = 175 };
            var total = new Label { AutoSize = true, Padding = new Padding(6, 6, 0, 0) };
            var now = new DateTime(state.Now, DateTimeKind.Utc);
            bool scheduled = new Index(cfg).On(group, now);
            Action populate = () =>
            {
                table.BeginUpdate();
                table.Items.Clear();
                foreach (var member in members.Where(m => m.Entry.Target.IndexOf(query.Text, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    var entry = member.Entry;
                    bool app = member.List == MemberList.Application;
                    string status = !entry.Enabled ? "Disabled" : entry.SnoozeUntil > now.Ticks ? "Paused until " + new DateTime(entry.SnoozeUntil, DateTimeKind.Utc).ToLocalTime().ToString("t") :
                        !group.Enabled ? "Group disabled" : !scheduled ? "Outside schedule" : !app && !cfg.WebOn ? "Protection off" : "Active";
                    Item(table, member, entry.Target, member.List.ToString(), status, Budget(group, CountFor((app ? "App | " : "Web | ") + entry.Target)));
                }
                table.EndUpdate();
                total.Text = table.Items.Count + " of " + members.Count;
            };
            Action<MemberList, Entry, bool> edit = (list, original, bulk) =>
                Editors.EntryForm(this, group, list, original, bulk,
                    entries => SaveEntries(group, list, original == null ? null : original.Target, entries));
            Bar(ActionButton("Add website", () => edit(siteList, null, false), true),
                ActionButton("Add application", () => edit(MemberList.Application, null, false), true),
                ActionButton("Bulk add websites", () => edit(siteList, null, true), true));
            Bar(ActionButton("Import .txt", () => Import(group, siteList), true), ActionButton("Export .txt", () => Export(group, siteList)),
                new Label { AutoSize = true, Padding = new Padding(6, 6, 0, 0), Text = group.Mode + " group " + (group.Enabled ? "(on)" : "(off)") });
            Bar(new Label { Text = "Search", AutoSize = true, Padding = new Padding(0, 5, 0, 0) }, query, total);
            query.TextChanged += (s, e) => populate();
            populate();
            var editButton = ActionButton("Edit", () => {
                var selected = One<GroupMember>(table);
                edit(selected.List, selected.Entry, false);
            }, true);
            table.DoubleClick += (s, e) => editButton.PerformClick();
            var move = ActionButton("Move to group", () => {
                var selected = SelectedMembers(table);
                var others = cfg.Groups.Where(g => g.Id != group.Id).ToList();
                using (var f = new Fields("Move members", 490, 220)) {
                    var destination = f.ChooseGroup(others, others[0].Id);
                    f.Show(this, "Move", () => Change(c => {
                        string id = ((Group)destination.SelectedItem).Id;
                        foreach (var m in selected) c.FindMember(group.Id, m.List, m.Entry.Target).Group = id;
                    }));
                }
            }, true);
            var toggle = ActionButton("Enable / disable", () => {
                var selected = SelectedMembers(table);
                Change(c => {
                    foreach (var m in selected) {
                        var entry = c.FindMember(group.Id, m.List, m.Entry.Target);
                        entry.Enabled = !entry.Enabled;
                    }
                });
            }, true);
            var remove = ActionButton("Remove selected", () => {
                var selected = SelectedMembers(table);
                if (Confirm(this, "Remove " + selected.Length + " selected entries from " + group.Name + "?"))
                    Change(c => {
                        foreach (var m in selected) c.Entries(m.List).Remove(c.FindMember(group.Id, m.List, m.Entry.Target));
                    });
            }, true);
            Action selection = () => {
                int count = table.SelectedItems.Count;
                editButton.Enabled = !Locked && count == 1;
                toggle.Enabled = remove.Enabled = !Locked && count > 0;
                move.Enabled = !Locked && count > 0 && cfg.Groups.Count > 1;
            };
            table.SelectedIndexChanged += (s, e) => selection();
            selection();
            Bar(editButton, move, toggle, remove);
            Row(table, true);
        }

        static GroupMember[] SelectedMembers(ListView table)
        {
            return table.SelectedItems.Cast<ListViewItem>().Select(i => (GroupMember)i.Tag).ToArray();
        }

        void SaveEntries(Group group, MemberList list, string oldTarget, List<Entry> entries)
        {
            var config = Json.Read<Config>(Json.Write(state.Config));
            int added = config.SaveMembers(group.Id, list, oldTarget, entries);
            if (added > 0) Commit(config);
            footer.Text = added + " saved in " + group.Name + ". " + (entries.Count - added) + " duplicates skipped.";
        }

        void Import(Group group, MemberList list)
        {
            using (var d = new OpenFileDialog
            {
                Filter = "Text domain list (*.txt)|*.txt|All files (*.*)|*.*"
            }

            )
            {
                if (d.ShowDialog(this) != DialogResult.OK)
                    return;
                ImportWebsiteFile(group, list, d.FileName);
            }
        }

        internal void ImportWebsiteFile(Group group, MemberList list, string file)
        {
            var rows = new List<Entry>();
            int n = 0;
            foreach (string line in File.ReadLines(file))
            {
                n++;
                if (String.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith("#"))
                    continue;
                try
                {
                    rows.Add(new Entry { Target = Domain.Normalize(line, true), Group = group.Id });
                }
                catch (Exception ex)
                {
                    throw new ArgumentException("Line " + n + ": " + ex.Message);
                }
            }

            if (rows.Count == 0)
                throw new ArgumentException("No domains found.");
            using (var options = new Fields("Import websites into " + group.Name, 565, 310))
            {
                options.Hint(rows.Count + " domain lines from " + Path.GetFileName(file));
                options.Hint(group.Mode + " group");
                var include = options.Flag("Include subdomains", true);
                options.Show(this, "Import", () =>
                {
                    foreach (var e in rows)
                        e.Subdomains = include.Checked;
                    SaveEntries(group, list, null, rows);
                });
            }
        }

        void Export(Group group, MemberList list)
        {
            using (var d = new SaveFileDialog
            {
                Filter = "Text list (*.txt)|*.txt",
                Title = "Export " + group.Name + " websites (" + group.Mode + ")",
                FileName = "focusguard-" + group.Mode.ToLowerInvariant() + ".txt"
            }

            )
                if (d.ShowDialog(this) == DialogResult.OK)
                    File.WriteAllLines(d.FileName, state.Config.Entries(list).Where(e => e.Group == group.Id).Select(e => e.Target));
        }

        void EditGroup(Group group)
        {
            Editors.GroupForm(this, group, saved => Change(c => {
                int index = c.Groups.FindIndex(g => g.Id == saved.Id);
                if (index < 0) c.Groups.Add(saved);
                else c.Groups[index] = saved;
            }, () => openGroupId = saved.Id));
        }

        void RemoveGroup(Group group)
        {
            int count = state.Config.Members(group.Id).Count();
            string message = "Remove " + group.Name + " and its " + count + " member " + (count == 1 ? "rule" : "rules") + "?";
            if (Confirm(this, message)) Change(c => c.DeleteGroup(group.Id), () => openGroupId = null);
        }

        void Groups()
        {
            Line("Open a group to add its websites and applications or change its schedule and limits.");
            var list = Table("Group|138", "List type|115", "Members|65", "Schedule|150", "Daily limits|115", "Opening controls|140");
            var open = ActionButton("Open group", () => { openGroupId = One<Group>(list).Id; Go("Groups"); });
            var remove = ActionButton("Remove group", () => RemoveGroup(One<Group>(list)), true);
            Bar(ActionButton("New group", () => EditGroup(new Group()), true), open, remove);
            list.SelectedIndexChanged += (s, e) => {
                open.Enabled = list.SelectedItems.Count == 1;
                remove.Enabled = open.Enabled && !Locked;
            };
            open.Enabled = remove.Enabled = false;
            var counts = state.Config.Apps.Concat(state.Config.Websites).ToLookup(e => e.Group);
            foreach (var g in state.Config.Groups)
            {
                var requests = new List<string>();
                if (g.RequireOpening || g.Interval > 0) requests.Add(g.Delay > 0 ? g.Delay + "s wait" : "Confirm opening");
                if (g.Interval > 0) requests.Add("Interrupt at " + g.Interval + " min");
                var periods = String.IsNullOrWhiteSpace(g.Windows) ? "All day" : g.Windows.Replace("\r", "").Replace("\n", " / ");
                if (g.Until > 0) periods += " until " + new DateTime(g.Until, DateTimeKind.Utc).ToLocalTime().ToString("g");
                Item(list, g, g.Name, g.Mode + (g.Enabled ? "" : " (off)"), counts[g.Id].Count().ToString(), periods, g.Opens == 0 && g.Minutes == 0 ? "None" : Budget(g, new Count()),
                    requests.Count == 0 ? "None" : String.Join(" / ", requests));
            }
            list.DoubleClick += (s, e) =>
            {
                if (open.Enabled) open.PerformClick();
            };
            Row(list, true);
        }

        void LockPage()
        {
            var wait = state.Wait;
            liveLock = Line(LockText(wait));
            Line("Turning on the lock replaces this window with a countdown. Keep it open to unlock. Alt+F4 closes it to the tray and resets the wait.");
            long[] units = { TimeSpan.TicksPerSecond, TimeSpan.TicksPerMinute, TimeSpan.TicksPerHour, TimeSpan.TicksPerDay };
            var unit = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 95, Enabled = !Locked };
            unit.Items.AddRange(new[] { "seconds", "minutes", "hours", "days" });
            int index = Array.FindLastIndex(units, u => wait.Duration % u == 0);
            unit.SelectedIndex = Math.Max(0, index);
            var amount = new NumericUpDown { Minimum = 1, Maximum = long.MaxValue / units[unit.SelectedIndex],
                Value = Math.Max(1, wait.Duration / units[unit.SelectedIndex]), Width = 115, ThousandsSeparator = true, Enabled = !Locked };
            unit.SelectedIndexChanged += (s, e) => amount.Maximum = long.MaxValue / units[unit.SelectedIndex];
            Func<long> duration = () => checked((long)amount.Value * units[unit.SelectedIndex]);
            var toggle = new CheckBox { Text = "Settings lock", Checked = wait.Enabled, AutoCheck = false, AutoSize = true, Enabled = !Locked };
            Action<bool, long> changeLock = (enabled, ticks) => {
                call(new Request { Op = "set-lock", Window = window.Id, Enabled = enabled, Time = ticks });
                lastLockDuration = enabled ? ticks : 0;
                if (enabled) PresentCountdown(ticks);
                Go(current);
            };
            toggle.Click += (s, e) => {
                try { changeLock(!wait.Enabled, wait.Enabled ? wait.Duration : duration()); }
                catch (Exception error) { MessageBox.Show(this, error.Message, "FocusGuard"); Go(current); }
            };
            Bar(toggle);
            Bar(new Label { Text = "Required wait", AutoSize = true, Padding = new Padding(0, 6, 0, 0) },
                amount, unit, ActionButton("Save duration", () => changeLock(wait.Enabled, duration()), true));
        }

        void Stats()
        {
            Line("Application time measures foreground use. Website time measures how long a listed target has an open network connection.");
            var day = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 145
            };
            var list = Table("Target|310", "Openings|95", "Time|130", "Block notices|115");
            Bar(new Label { Text = "Usage day", AutoSize = true, Padding = new Padding(0, 5, 0, 0) }, day, ActionButton("Refresh", () => Go(current)));
            day.Items.AddRange(state.Days.Keys.Concat(new[] { state.Day }).Distinct().OrderByDescending(x => x).ToArray());
            day.SelectedIndexChanged += (s, e) =>
            {
                list.Items.Clear();
                Dictionary<string, Count> d;
                if (state.Days.TryGetValue((string)day.SelectedItem, out d))
                    foreach (var x in d.OrderByDescending(x => x.Value.Seconds))
                        Item(list, x, x.Key, x.Value.Opens.ToString(), Duration(x.Value.Seconds), x.Value.Stops.ToString());
            };
            day.SelectedIndex = 0;
            Row(list, true);
        }

        void SavePreference(string key, bool enabled)
        {
            call(new Request { Op = "set-desktop", Key = key, Enabled = enabled });
            Go(current);
        }

        void RefreshSignInToggle()
        {
            if (signInToggle == null || signInToggle.IsDisposed) return;
            try
            {
                bool enabled = Json.Read<bool>(call(new Request { Op = "get-startup" }));
                signInToggle.CheckState = enabled ? CheckState.Checked : CheckState.Unchecked;
                signInToggle.Enabled = !Locked;
                signInError.Visible = false;
            }
            catch (Exception ex)
            {
                signInToggle.CheckState = CheckState.Indeterminate;
                signInToggle.Enabled = false;
                signInError.Text = ex.Message;
                signInError.Visible = true;
            }
        }

        void Settings()
        {
            var preferences = state.Desktop;
            signInToggle = new CheckBox { Text = "Start FocusGuard when I sign in", AutoCheck = false, AutoSize = true };
            signInError = new Label { AutoSize = true, Visible = false };
            signInToggle.Click += (s, e) => {
                try { call(new Request { Op = "set-startup", Enabled = !signInToggle.Checked }); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "FocusGuard"); }
                RefreshSignInToggle();
            };
            Bar(signInToggle, signInError);
            RefreshSignInToggle();
            var hideQuit = new CheckBox {
                Text = "Hide Quit from the tray menu", Checked = preferences.HideTrayQuit,
                AutoCheck = false, AutoSize = true, Enabled = !Locked
            };
            hideQuit.Click += (s, e) => {
                try { SavePreference("hide-quit", !preferences.HideTrayQuit); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "FocusGuard"); Go(current); }
            };
            Bar(hideQuit);
            Bar(ActionButton(preferences.DarkMode ? "Switch to light mode" : "Switch to dark mode",
                () => SavePreference("dark-mode", !preferences.DarkMode), true));
            Line(state.Health);
            Line(state.BrowserHealth);
            Line("Daily reset uses local time. Usage history stays on this computer for up to 90 usage days.");
            var t = new DateTimePicker
            {
                Format = DateTimePickerFormat.Custom,
                CustomFormat = "HH:mm",
                ShowUpDown = true,
                Width = 95,
                Enabled = !Locked,
                Value = DateTime.Today.AddMinutes(state.Config.ResetMinute)
            };
            Bar(new Label { Text = "Daily reset", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, t, ActionButton("Save reset time", () => Change(c => c.ResetMinute = t.Value.Hour * 60 + t.Value.Minute), true));
            Bar(ActionButton(state.Config.WebOn ? "Turn browser protection off" : "Enable browser protection", WebToggle, true));
            if (state.Config.WebOn)
                Bar(ActionButton("Check browser routing", () => Process.Start(new ProcessStartInfo("http://check.focusguard.invalid/") { UseShellExecute = true })));
            Bar(ActionButton("Installation and usage guide", OpenGuide));
        }

        void OpenGuide()
        {
            string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "README.md");
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"), "\"" + file + "\"") { UseShellExecute = false });
        }

        void Pending()
        {
            state = Json.Read<Snapshot>(call(new Request { Op = "view" }));
            using (var f = Style.Dialog("Website opening requests", 680, 360))
            {
                var list = Table("Domain|230", "Status|220");
                list.Dock = DockStyle.Fill;
                foreach (var n in state.Notices.Where(n => n.Path == null))
                    Item(list, n, n.Label, n.Reason);
                var b = ActionButton("Review selected", () =>
                {
                    var n = One<Notice>(list);
                    f.Close();
                    Review(n);
                });
                b.Dock = DockStyle.Bottom;
                f.Controls.Add(list);
                f.Controls.Add(b);
                f.ShowDialog(this);
            }
        }

        void Review(Notice n)
        {
            if (countdownOnly && Visible) return;
            if (n == null)
                throw new ArgumentException("Select an opening request.");
            if (alert != null)
            {
                alert.Activate();
                return;
            }

            var f = Style.Dialog("FocusGuard  ·  " + n.Label, 455, 230);
            alert = f;
            f.TopMost = true;
            var panel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                Padding = new Padding(13),
                WrapContents = false
            };
            f.Controls.Add(panel);
            panel.Controls.Add(new Label { Text = n.Label, AutoSize = true, MaximumSize = new Size(415, 55), Font = new Font("Segoe UI Semibold", 15) });
            panel.Controls.Add(new Label { Text = n.Reason, AutoSize = true, ForeColor = Style.AccentText, Tag = Style.Role.Accent });
            panel.Controls.Add(new Label { Text = n.CanOpen ? n.Prompt : "This target is restricted during the current schedule or allowance.", AutoSize = true, MaximumSize = new Size(410, 70) });
            var row = new FlowLayoutPanel
            {
                AutoSize = true
            };
            panel.Controls.Add(row);
            long deadline = 0;
            bool finished = false;
            var tick = new Timer
            {
                Interval = 250
            };
            Button open = null;
            if (n.CanOpen)
            {
                open = ActionButton("Start countdown", () =>
                {
                    if (deadline == 0)
                    {
                        deadline = Int64.Parse(call(new Request { Op = "ticket", Key = n.Key, Value = "begin" }));
                        tick.Start();
                    }
                    else
                    {
                        call(new Request { Op = "ticket", Key = n.Key, Value = "finish" });
                        finished = true;
                        f.Close();
                        if (n.Path != null && File.Exists(n.Path))
                            Process.Start(new ProcessStartInfo(n.Path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(n.Path) });
                        else
                            MessageBox.Show(this, "Reload the website within 45 seconds.", "Opening approved");
                    }
                });
                row.Controls.Add(open);
            }

            row.Controls.Add(Style.Button(n.CanOpen ? "Cancel" : "Close", (s, e) => f.Close()));
            tick.Tick += (s, e) =>
            {
                long left = deadline - DateTime.UtcNow.Ticks;
                open.Enabled = left <= 0;
                open.Text = left <= 0 ? "Continue" : "Wait " + Math.Ceiling(Math.Max(0, TimeSpan.FromTicks(left).TotalSeconds)) + "s";
            };
            f.FormClosed += (s, e) =>
            {
                tick.Dispose();
                alert = null;
                if (deadline != 0 && !finished)
                    try
                    {
                        call(new Request { Op = "ticket", Key = n.Key, Value = "cancel" });
                    }
                    catch
                    {
                    }

                f.Dispose();
            };
            f.Show();
        }

        async void PulseTick()
        {
            if (busy || shutdown || quitting)
                return;
            busy = true;
            try
            {
                int pid;
                IntPtr observed = ProcessGuard.GetForegroundWindow();
                ProcessGuard.GetWindowThreadProcessId(observed, out pid);
                var activeWindow = window;
                int version = viewVersion;
                var request = new Request { Op = "pulse", Pid = pid, FolderWindow = ProcessGuard.FolderWindow(observed),
                    Window = activeWindow == null ? null : activeWindow.Id };
                var p = await Task.Run(() => Json.Read<Pulse>(transport(request)));
                if (!IsDisposed && p.BlockWindow) ProcessGuard.MinimizeIfForeground(observed, pid);
                if (IsDisposed || window != activeWindow || version != viewVersion) return;
                if (Visible && !p.Wait.WindowOpen) {
                    DropWindow();
                    Go(current);
                    return;
                }
                ApplyDesktop(p.Desktop);
                lastLockDuration = p.Wait.Enabled ? p.Wait.Duration : 0;
                if (Visible && p.Wait.Locked)
                {
                    PresentCountdown(p.Wait.Remaining);
                    tray.Text = countdown.Text;
                    return;
                }
                if (Visible && countdownOnly)
                {
                    Go(current);
                    return;
                }
                tray.Text = "FocusGuard · " + (p.Web ? "Web on" : "Web off") + " · " + (p.Wait.Locked ? "Locked" : "Editable");
                bool changed = state == null || !state.Desktop.Equals(p.Desktop) || state.Config.Revision != p.Revision || state.Wait.Enabled != p.Wait.Enabled
                    || state.Wait.Duration != p.Wait.Duration || state.Wait.Locked != p.Wait.Locked;
                if (state != null) { state.Now = p.Now; if (!changed) state.Wait = p.Wait; }
                if (liveLock != null) liveLock.Text = LockText(p.Wait);
                if (p.Notice != null && p.Notice.Serial != seen && alert == null && Enabled)
                {
                    seen = p.Notice.Serial;
                    Review(p.Notice);
                }

                if (Visible && Enabled && alert == null && (changed || current == "Dashboard" && ++ticks % 8 == 0))
                    Go(current);
            }
            catch (Exception)
            {
                if (!IsDisposed)
                {
                    footer.Text = "Service disconnected. Reconnecting…";
                    tray.Text = "FocusGuard · Service unavailable";
                }
            }
            finally
            {
                busy = false;
            }
        }
    }

    internal static class Brand
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);
        public static Icon Icon()
        {
            using (var b = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(b))
            {
                g.Clear(Style.Teal);
                using (var pen = new Pen(Color.White, 3))
                {
                    g.DrawLines(pen, new[] { new Point(8, 24), new Point(8, 8), new Point(23, 8) });
                    g.DrawLine(pen, 8, 16, 19, 16);
                }

                IntPtr h = b.GetHicon();
                try
                {
                    using (var i = System.Drawing.Icon.FromHandle(h))
                        return (Icon)i.Clone();
                }
                finally
                {
                    DestroyIcon(h);
                }
            }
        }
    }
}
