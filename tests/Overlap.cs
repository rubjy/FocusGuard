using System;
using System.IO;
using System.Linq;

namespace FocusGuard
{
    static partial class Tests
    {
        static void OverlapTests()
        {
            string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fg-overlap-" + Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                var disk = new Disk(folder);
                var now = new DateTime(2026, 12, 7, 9, 59, 30, DateTimeKind.Local).ToUniversalTime();
                var engine = new Engine(disk, () => now);
                var cfg = new Config { WebOn = true };
                var blocked = cfg.Groups[0];
                var quota = new Group { Name = "Ten minutes", Minutes = 10 };
                var delayed = new Group { Name = "Opening prompt", Opens = 10, RequireOpening = true, Delay = 0 };
                var white = new Group { Name = "Study", Mode = "Whitelist", Windows = "Mon 10:00-11:00" };
                var reference = new Group { Name = "Reference", Mode = "Whitelist", Windows = white.Windows, Minutes = 1 };
                cfg.Groups.AddRange(new[] { quota, delayed, white, reference });
                Func<Group, string, Entry> member = (group, target) => new Entry { Target = target, Group = group.Id };
                cfg.Websites.AddRange(new[] {
                    member(blocked, "video.example.test"), member(blocked, "*.reference.test"), member(blocked, "shared.test"),
                    member(quota, "quota-only.test"), member(delayed, "request.test"),
                    member(white, "example.test"), member(white, "shared.test"), member(reference, "one.reference.test"),
                    member(reference, "shared.test")
                });
                var paused = member(white, "paused.test");
                paused.SnoozeUntil = now.AddDays(1).Ticks;
                var disabled = member(white, "disabled.test");
                disabled.Enabled = false;
                cfg.Websites.AddRange(new[] { paused, disabled });
                string path = Path.Combine(folder, "SharedProbe.exe");
                cfg.Apps.AddRange(new[] { member(blocked, path), member(white, "SharedProbe.exe"),
                    member(blocked, "BlockedProbe.exe"), member(reference, "CappedProbe.exe") });
                engine.Apply(cfg, on => {});
                Func<string, bool> web = host => engine.Permit(engine.Site(host), true);
                Func<string, bool> app = exe => engine.Permit(engine.App(exe), true);
                var oldRule = engine.Site("shared.test");
                Check(web("quota-only.test") && web("unlisted.test") && !web("video.example.test"), "Before the whitelist starts, blacklist allowances and strict blocks apply");
                Check(!app(path) && app("FreeProbe.exe"), "A scheduled-off app whitelist has no effect");
                var request = engine.Site("request.test");
                Check(!engine.Permit(request, true), "Blacklisted site with an intentional opening queues a request");
                engine.Ticket(request.Key, "begin");

                now = now.AddSeconds(30);
                Check(!web("quota-only.test") && !web("unlisted.test") && !web("paused.test") && !web("disabled.test"),
                    "An active whitelist admits no unmatched, paused, disabled or blacklist-only website, including a site with ten minutes left");
                Check(!engine.View().Notices.Single(n => n.Key == engine.Site("quota-only.test").Key).CanOpen,
                    "An unlisted site has no override prompt");
                Reject(() => engine.Ticket(request.Key, "finish"), "A pending blacklist grant cannot bypass a newly active whitelist");
                Check(web("video.example.test") && web("one.reference.test") && !web("two.reference.test"),
                    "Active whitelists combine and override more specific blacklists");
                Check(engine.Site("shared.test").Group.Id == white.Id && engine.Site("shared.test").Key != oldRule.Key,
                    "A matching whitelist wins; equal matches use group order and separate session keys");
                Check(app(path) && app("FreeProbe.exe") && !app("BlockedProbe.exe"),
                    "Whitelist app names override blacklist paths; unlisted apps and blacklisted-only apps retain their own behavior");
                var capped = engine.App("CappedProbe.exe");
                Check(engine.Permit(capped, true), "An explicitly whitelisted app can use its group allowance");
                engine.Enter(capped);
                engine.Charge(capped.Key, 60);
                Check(!app("CappedProbe.exe"), "The winning app whitelist enforces its own daily limit");
                var shared = engine.Site("shared.test");
                engine.Enter(shared);
                engine.Charge(shared, 12);
                engine.Leave(shared.Key);
                using (var origin = new Origin())
                using (var proxy = new SiteProxy(0, (h, p) => { lock (engine.Sync) return engine.Permit(engine.Site(h, p), false); },
                    (h, delta) => {}, (h, port, socket) => socket.ConnectAsync(System.Net.IPAddress.Loopback, origin.Port)))
                {
                    Check(!ConnectThrough(proxy.Port, "quota-only.test", origin.Port, true) &&
                        ConnectThrough(proxy.Port, "video.example.test", origin.Port, true) &&
                        !origin.Hits.Contains("quota-only.test"), "The proxy refuses the blacklist allowance and forwards the whitelisted website");
                }
                now = now.AddHours(1);
                Check(web("quota-only.test") && web("unlisted.test") && !web("shared.test") && !app(path),
                    "The blacklist resumes exactly at the end of the final whitelist schedule");

                var edit = Json.Read<Config>(Json.Write(engine.Data.Config));
                edit.DeleteGroup(white.Id);
                edit.DeleteGroup(reference.Id);
                var empty = new Group { Name = "Empty whitelist", Mode = "Whitelist" };
                edit.Groups.Add(empty);
                engine.Apply(edit, on => {});
                Check(!web("quota-only.test") && web("127.0.0.1") && app("FreeProbe.exe"),
                    "An active empty whitelist restricts web access, with loopback available and unrelated applications unaffected");
                Check(engine.Data.Config.Websites.Count(e => e.Target == "shared.test") == 1 && !app(path) &&
                    !engine.Data.Config.Apps.Any(e => e.Target == "SharedProbe.exe"), "Removing a populated group removes only its memberships");
                edit = Json.Read<Config>(Json.Write(engine.Data.Config));
                edit.Groups.Single(g => g.Id == empty.Id).Enabled = false;
                engine.Apply(edit, on => {});
                Check(web("quota-only.test") && !web("shared.test"), "Disabling the last active whitelist restores blacklist enforcement");
                edit = Json.Read<Config>(Json.Write(engine.Data.Config));
                foreach (var g in edit.Groups.ToArray()) edit.DeleteGroup(g.Id);
                engine.Apply(edit, on => {});
                var reloaded = new Engine(disk, () => now);
                var saved = reloaded.Data.Config;
                Check(saved.Groups.Count == 0 && saved.Apps.Count == 0 && saved.Websites.Count == 0 &&
                    reloaded.Site("shared.test") == null && reloaded.App(path) == null, "Removing the populated Default group and final group survives a restart");
                Check(reloaded.Data.Days[reloaded.Day][shared.UsageKey].Seconds == 12, "Deleting a group preserves recorded usage");
                var fresh = new Group { Name = "New start" };
                edit = Json.Read<Config>(Json.Write(saved));
                edit.Groups.Add(fresh);
                edit.Websites.Add(member(fresh, "fresh.test"));
                reloaded.Apply(edit, on => {});
                Check(!reloaded.Permit(reloaded.Site("fresh.test"), true), "New groups can be created after deleting all groups");
            }
            finally { Directory.Delete(folder, true); }
        }
    }
}
