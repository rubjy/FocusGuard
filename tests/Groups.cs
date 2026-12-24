using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FocusGuard
{
    static partial class Tests
    {
        static void GroupPolicyTests()
        {
            string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fg-group-" + Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                var disk = new Disk(folder);
                var stamp = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Local).ToUniversalTime(); // Monday
                var engine = new Engine(disk, () => stamp, () => 0L);
                var config = new Config { WebOn = true };
                var first = new Group { Name = "Morning", Windows = "Mon 09:00-12:00", Minutes = 1, Opens = 2, HardLimit = false };
                var second = new Group { Name = "Afternoon", Windows = "Mon 14:00-15:00", Opens = 1 };
                config.Groups.Add(first);
                config.Groups.Add(second);
                config.Websites.Add(new Entry { Target = "video.test", Group = first.Id });
                config.Websites.Add(new Entry { Target = "play.test", Group = first.Id });
                config.Websites.Add(new Entry { Target = "later.test", Group = second.Id });
                config.Websites.Add(new Entry { Target = "always.test", Group = Config.DefaultGroupId });
                engine.Apply(config, on => {});
                CheckBlacklistProxy(engine);
                Check(engine.Site("later.test") == null && engine.Site("unlisted.test") == null, "Outside the blacklist schedule and unlisted hosts pass");
                var noBudget = engine.Site("always.test");
                Check(!engine.Permit(noBudget, true), "Blacklist immediately blocks an entry with no daily allowance");
                Reject(() => engine.Ticket(noBudget.Key, "begin"), "A strict block cannot obtain a ticket");
                var video = engine.Site("video.test");
                Check(engine.Permit(video, true), "Blacklisted site may use its allowance");
                engine.Enter(video);
                engine.Charge(video, 59);
                Check(engine.Permit(video, true), "Session lasts through the final allowed minute");
                engine.Charge(video, 1);
                Check(!engine.Permit(video, true) && !engine.View().Notices.Single(n => n.Key == video.Key).CanOpen,
                    "Blacklist enforces a hard stop at the time limit even with soft limits elsewhere");
                engine.Leave(video.Key);
                var play = engine.Site("play.test");
                Check(engine.Permit(play, true), "Another group member has its own usage counter");
                engine.Enter(play); engine.Leave(play.Key);
                Check(engine.Permit(play, true), "Second opening still available");
                engine.Enter(play);
                Check(engine.Permit(play, true), "Final admitted opening may continue");
                engine.Leave(play.Key);
                Check(!engine.Permit(play, true), "Blacklist stops the next opening");
                stamp = stamp.AddHours(4);
                Check(engine.Site("video.test") == null && engine.Permit(engine.Site("later.test"), true), "Wholly independent group schedules");
                var whitelist = Json.Read<Config>(Json.Write(engine.Data.Config));
                var white = Json.Read<Group>(Json.Write(first));
                white.Id = "study-white";
                white.Mode = "Whitelist";
                whitelist.Groups.Add(white);
                whitelist.Groups[0].Mode = "Whitelist";
                whitelist.Websites.Add(new Entry { Target = "plain.test", Group = Config.DefaultGroupId });
                whitelist.Websites.Add(new Entry { Target = "allowed.test", Group = white.Id });
                engine.Apply(whitelist, on => {});
                Check(engine.Permit(engine.Site("plain.test"), true) && !engine.Permit(engine.Site("unknown.test"), true), "Default group follows whitelist membership");
                Check(!engine.Permit(engine.Site("allowed.test"), true), "Whitelist entry outside its schedule is unavailable");
                stamp = stamp.AddDays(7).AddHours(-4);
                var allowed = engine.Site("allowed.test");
                Check(engine.Permit(allowed, true), "Whitelist allows an in-schedule member");
                engine.Enter(allowed); engine.Charge(allowed, 60);
                Check(!engine.Permit(allowed, true) && engine.View().Notices.Single(n => n.Key == allowed.Key).CanOpen, "Whitelist respects soft confirmation on the same group");
                Check(engine.Site("127.0.0.1") == null, "Loopback remains accessible");
                Check(new Engine(disk).Data.Config.Groups.Single(g => g.Id == second.Id).Opens == 1, "Separate group settings survive reload");

                var oldGroups = new[] {
                    LegacyGroup("block", "Always block", "Block"), LegacyGroup("allow", "Always allow", "Allow"),
                    LegacyGroup("study", "Study", "Delay") };
                oldGroups[2]["Opens"] = 4;
                oldGroups[2]["Windows"] = "Mon 08:00-15:00";
                File.WriteAllText(Path.Combine(folder, "state.json"), Json.Write(new {
                    Format = 2, ClockFloor = 0, WaitTicks = TimeSpan.FromHours(3).Ticks, LockEnabled = true,
                    Desktop = new DesktopPreferences { DarkMode = true }, Days = engine.Data.Days,
                    Config = new { Revision = 7, Mode = "Whitelist", WebOn = true, ResetMinute = 280, Groups = oldGroups,
                        Apps = new[] { new Entry { Target = "old.exe", Group = "allow" } },
                        Blacklist = new[] { new Entry { Target = "former.test", Group = "block" } },
                        Whitelist = new[] { new Entry { Target = "school.test", Group = "study" }, new Entry { Target = "other.test", Group = "allow" } } }
                }));
                var migrated = disk.Load();
                var inactive = migrated.Config.GroupFor(migrated.Config.Websites.Single(e => e.Target == "former.test"));
                Check(migrated.Format == 4 && inactive.Mode == "Blacklist" && !inactive.Enabled &&
                    migrated.Config.Websites.Single(e => e.Target == "other.test").Group == Config.DefaultGroupId,
                    "Migration preserves both lists and leaves previously inactive rules off");
                var study = migrated.Config.GroupFor(migrated.Config.Websites.Single(e => e.Target == "school.test"));
                Check(study.Id == "study" && study.Opens == 4 && study.Windows == "Mon 08:00-15:00" && study.RequireOpening,
                    "Custom groups keep schedule, limits and intentional opening");
                Check(!migrated.Config.Apps[0].Enabled && migrated.Config.ResetMinute == 280 && migrated.Days.Count > 0 &&
                    migrated.Desktop.DarkMode && migrated.LockEnabled, "Formerly unrestricted app remains usable; usage, theme and lock survive");
                Check(!disk.Load().Migrated && disk.Previous().Config.Groups.Count == migrated.Config.Groups.Count, "One-time group migration and readable previous copy");
            }
            finally { Directory.Delete(folder, true); }
        }

        static void CheckBlacklistProxy(Engine engine)
        {
            string host = "wire.test";
            var config = Json.Read<Config>(Json.Write(engine.Data.Config));
            var group = new Group { Name = "One visit", Opens = 1 };
            config.Groups.Add(group);
            config.Websites.Add(new Entry { Target = host, Group = group.Id });
            engine.Apply(config, on => {});
            Func<string, bool> permit = name => { lock (engine.Sync) return engine.Permit(engine.Site(name), true); };
            using (var origin = new Origin())
            using (var proxy = new SiteProxy(0, (name, port) => permit(name), (name, delta) => {
                lock (engine.Sync) {
                    var entry = engine.Site(name);
                    if (entry == null) return;
                    if (delta > 0) engine.Enter(entry);
                    else engine.Leave(entry.Key);
                }
            }, (name, port, socket) => socket.ConnectAsync(System.Net.IPAddress.Loopback, origin.Port)))
            {
                Check(ConnectThrough(proxy.Port, host, origin.Port, true), "A scheduled blacklisted site reaches an HTTP origin on its permitted opening");
                Check(System.Threading.SpinWait.SpinUntil(() => { lock (engine.Sync) return !engine.IsLive(engine.Site(host).Key); }, 3000),
                    "Closing the allowed connection ends its session");
                Check(!ConnectThrough(proxy.Port, host, origin.Port, true) && origin.Hits.Count(n => n == host) == 1,
                    "The proxy refuses the next blacklisted opening before reaching the site");
            }
        }

        static Dictionary<string, object> LegacyGroup(string id, string name, string kind)
        {
            var fields = Json.Read<Dictionary<string, object>>(Json.Write(new Group { Id = id, Name = name }));
            fields.Remove("RequireOpening"); fields.Remove("Mode"); fields.Remove("Enabled");
            fields["Kind"] = kind;
            return fields;
        }

        static Control Field(TableLayoutPanel grid, string label)
        {
            var text = grid.Controls.OfType<Label>().Single(x => x.Text == label);
            return grid.GetControlFromPosition(1, grid.GetRow(text));
        }

        static void GroupEditorTests(Desk desk, Host host)
        {
            desk.Go("Groups");
            Check(Desk.Pages.Contains("Groups") && !Desk.Pages.Contains("Schedules") && !Desk.Pages.Contains("Limits"), "Single Groups navigation item");
            Check(!Desk.Pages.Contains("Websites") && !Desk.Pages.Contains("Applications") &&
                !AllControls(desk).OfType<Button>().Any(b => b.Text == "Add website" || b.Text == "Add application" || b.Text == "Import .txt"),
                "Adding a member requires opening a group");
            Exception issue = null;
            desk.BeginInvoke((Action)(() => {
                var form = Application.OpenForms.Cast<Form>().Single(f => f.Text == "Group settings");
                try
                {
                    var grid = AllControls(form).OfType<TableLayoutPanel>().Single(g => g.Controls.OfType<Label>().Any(l => l.Text == "Group name"));
                    Check(Labels(form).Contains("Schedule") && Labels(form).Contains("Daily limits") && ((ComboBox)Field(grid, "List type")).Items.Count == 2,
                        "One editor has schedule, limits and group list type");
                    Field(grid, "Group name").Text = "Evening reading";
                    ((ComboBox)Field(grid, "List type")).SelectedItem = "Whitelist";
                    Field(grid, "Weekly periods").Text = "Fri 18:00-20:00";
                    ((NumericUpDown)Field(grid, "Openings per day")).Value = 3;
                    ((NumericUpDown)Field(grid, "Minutes per day")).Value = 20;
                    AllControls(form).OfType<Button>().Single(b => b.Text == "Save group").PerformClick();
                }
                catch (Exception ex) { issue = ex; form.Close(); }
            }));
            AllControls(desk).OfType<Button>().Single(b => b.Text == "New group").PerformClick();
            if (issue != null) throw issue;
            var saved = host.E.Data.Config.Groups.Single(g => g.Name == "Evening reading");
            Check(saved.Mode == "Whitelist" && saved.Enabled && saved.Windows == "Fri 18:00-20:00" && saved.Minutes == 20 && saved.Opens == 3,
                "Group editor saves the whitelist, schedule and both limits together");
            Check(Labels(desk).Contains(saved.Name) && MemberTable(desk).Items.Count == 0, "Saving a new group opens its empty member list");
            AddMemberDialog(desk, saved, "Add website", "Domain", "reading.test");
            AddMemberDialog(desk, saved, "Add application", "Executable name or path", "taskmgr.exe");
            AddMemberDialog(desk, saved, "Bulk add websites", "One domain per line", "reading.test\r\nsecond.test\r\nthird.test");
            var config = host.E.Data.Config;
            Check(config.Members(saved.Id).Count() == 4 && config.FindMember(saved.Id, MemberList.Application, "taskmgr.exe") != null,
                "A website, application and pasted domains belong to the group that was open");
            Check(MemberTable(desk).Items.Count == 4 && MemberTable(desk).Items.Cast<ListViewItem>().All(i => i.Text != "example.test"),
                "Group view omits other groups' members");
            ClickMemberAction(desk, "Turn group off");
            var disabled = host.E.Data.Config.Groups.Single(g => g.Id == saved.Id);
            Check(!disabled.Enabled && host.E.Data.Config.Groups.Single(g => g.Id == Config.DefaultGroupId).Enabled &&
                Labels(desk).Contains(saved.Name) && Labels(desk).Contains("Whitelist group (off)"), "Group toggle affects only the open group and keeps it open");
            Check(MemberTable(desk).Items.Cast<ListViewItem>().All(i => i.SubItems[2].Text == "Group disabled") &&
                host.E.Data.Config.Members(saved.Id).Count() == 4, "Group switch suspends both app and website entries in place");
            ClickMemberAction(desk, "Turn group on");
            Check(Json.Write(host.E.Data.Config.Groups.Single(g => g.Id == saved.Id)) == Json.Write(saved) &&
                Json.Write(host.E.Data.Config.Members(saved.Id)) == Json.Write(config.Members(saved.Id)) &&
                Labels(desk).Contains("Whitelist group (on)"), "Re-enabling restores the same group, schedule, quotas and members");
            string import = Path.Combine(Path.GetTempPath(), "fg-group-import-" + Guid.NewGuid().ToString("N") + ".txt");
            try {
                File.WriteAllLines(import, new[] { "# imported", "batch.test", "  ", "*.batch.test", "reading.test" });
                RunGroupDialog(desk, () => desk.ImportWebsiteFile(saved, MemberList.Website, import), dialog => {
                    Check(!AllControls(dialog).OfType<ComboBox>().Any() && dialog.Text.Contains(saved.Name), "Import has a fixed group destination");
                    AllControls(dialog).OfType<Button>().Single(b => b.Text == "Import").PerformClick();
                });
                Check(host.E.Data.Config.Members(saved.Id).Count() == 6 &&
                    host.E.Data.Config.FindMember(saved.Id, MemberList.Website, "*.batch.test").Subdomains,
                    "Text import respects the same group and skips same-group duplicates");
            }
            finally { File.Delete(import); }
            var snapshot = Json.Read<Config>(Json.Write(host.E.Data.Config));
            int revision = snapshot.Revision;
            AddMemberDialog(desk, saved, "Bulk add websites", "One domain per line", "batch.test\r\nreading.test");
            Check(host.E.Data.Config.Revision == revision, "Retrying additions already in the same group preserves the active policy revision");
            snapshot.SaveMembers(saved.Id, MemberList.Website, null, new List<Entry> { new Entry { Target = "example.test" } });
            Check(snapshot.FindMember(saved.Id, MemberList.Website, "example.test") != null &&
                snapshot.FindMember(Config.DefaultGroupId, MemberList.Website, "example.test") != null,
                "The same target can belong to multiple groups");
            Reject(() => snapshot.FindMember(saved.Id, MemberList.Website, "absent.test"), "Editing another group's entry is rejected");
            snapshot.Apps.Add(new Entry { Target = "orphan.exe" });
            Reject(snapshot.Validate, "A new target with no group cannot be saved");
            var table = MemberTable(desk);
            table.Items.Cast<ListViewItem>().Single(i => i.Text == "second.test").Selected = true;
            RunGroupDialog(desk, () => ClickMemberAction(desk, "Move to group"), dialog => {
                AllControls(dialog).OfType<Button>().Single(b => b.Text == "Move").PerformClick();
            });
            Check(host.E.Data.Config.FindMember(Config.DefaultGroupId, MemberList.Website, "second.test") != null &&
                MemberTable(desk).Items.Count == 5, "Move transfers only the selected member between groups");
            ClickMemberAction(desk, "All groups");
            var groups = AllControls(desk).OfType<ListView>().Single();
            groups.Items.Cast<ListViewItem>().Single(i => ((Group)i.Tag).Id == Config.DefaultGroupId).Selected = true;
            ClickMemberAction(desk, "Open group");
            Check(MemberTable(desk).Items.Cast<ListViewItem>().Any(i => i.Text == "example.test") &&
                MemberTable(desk).Items.Cast<ListViewItem>().Any(i => i.Text == "second.test") &&
                !MemberTable(desk).Items.Cast<ListViewItem>().Any(i => i.Text == "reading.test"), "Opening an existing group shows its original and transferred members");
            using (var fields = new Fields("Group selector", 440, 320))
            {
                var same = new Group { Name = saved.Name };
                var pick = fields.ChooseGroup(new List<Group> { saved, same }, same.Id);
                Check(pick.SelectedItem == same && pick.GetItemText(pick.SelectedItem) == saved.Name, "Group selector uses identity and displays only its name");
            }
            ClickMemberAction(desk, "All groups");
            groups = AllControls(desk).OfType<ListView>().Single();
            groups.Items.Cast<ListViewItem>().Single(i => ((Group)i.Tag).Id == saved.Id).Selected = true;
            AnswerRemoveGroup(desk, false);
            Check(host.E.Data.Config.Members(saved.Id).Count() == 5, "Cancelling group removal keeps every member");
            ClickMemberAction(desk, "Open group");
            AnswerRemoveGroup(desk, true);
            Check(!host.E.Data.Config.Groups.Any(g => g.Id == saved.Id) && !host.E.Data.Config.Members(saved.Id).Any() &&
                host.E.Data.Config.Members(Config.DefaultGroupId).Any(m => m.Entry.Target == "second.test"),
                "Confirming removal deletes the group with its members and keeps the member already moved to another group");
        }

        [DllImport("user32.dll")]
        static extern IntPtr GetWindow(IntPtr window, uint command);

        [DllImport("user32.dll")]
        static extern IntPtr GetDlgItem(IntPtr dialog, int id);

        delegate bool WindowCallback(IntPtr window, IntPtr state);
        [DllImport("user32.dll")]
        static extern bool EnumThreadWindows(uint thread, WindowCallback callback, IntPtr state);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        static void AnswerRemoveGroup(Desk desk, bool yes)
        {
            bool answered = false;
            IntPtr owner = desk.Handle;
            uint thread = GetWindowThreadProcessId(owner, IntPtr.Zero);
            using (var timer = new Timer { Interval = 40 })
            {
                timer.Tick += (o, e) => EnumThreadWindows(thread, (dialog, ignored) => {
                    if (GetWindow(dialog, 4) != owner || GetDlgItem(dialog, 6) == IntPtr.Zero) return true;
                    timer.Stop();
                    answered = PostMessage(dialog, 0x111, new IntPtr(yes ? 6 : 7), IntPtr.Zero);
                    return false;
                }, IntPtr.Zero);
                timer.Start();
                ClickMemberAction(desk, "Remove group");
            }
            Check(answered, "Group removal opens one confirmation");
        }

        static ListView MemberTable(Desk desk) { return AllControls(desk).OfType<ListView>().Single(); }

        static void ClickMemberAction(Desk desk, string name)
        {
            var button = AllControls(desk).OfType<Button>().Single(b => b.Text == name);
            Check(button.Enabled, "Action available inside group: " + name);
            button.PerformClick();
        }

        static void RunGroupDialog(Desk desk, Action launch, Action<Form> interact)
        {
            Exception problem = null;
            desk.BeginInvoke((Action)(() => {
                var dialog = Application.OpenForms.Cast<Form>().Single(f => f.Modal);
                try { interact(dialog); }
                catch (Exception ex) { problem = ex; dialog.Close(); }
            }));
            launch();
            if (problem != null) throw problem;
        }

        static void AddMemberDialog(Desk desk, Group group, string action, string field, string value)
        {
            RunGroupDialog(desk, () => ClickMemberAction(desk, action), dialog => {
                Check(dialog.Text.Contains(group.Name) && !AllControls(dialog).OfType<ComboBox>().Any(), "Member editor targets the current group: " + action);
                var grid = AllControls(dialog).OfType<TableLayoutPanel>().Single(g => g.Controls.OfType<Label>().Any(l => l.Text == field));
                Field(grid, field).Text = value;
                AllControls(dialog).OfType<Button>().Single(b => b.Text == "Add").PerformClick();
            });
        }
    }
}
