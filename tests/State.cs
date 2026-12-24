using System;
using System.IO;
using System.Linq;

namespace FocusGuard
{
    static partial class Tests
    {
        static partial void StateTests()
        {
            string folder = Path.Combine(Path.GetTempPath(), "focusguard-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                DateTime clock = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
                var d = new Disk(folder);
                long ticks = 0;
                var engine = new Engine(d, () => clock, () => ticks);
                var c = Json.Read<Config>(Json.Write(engine.Data.Config));
                var g = new Group
                {
                    RequireOpening = true,
                    Delay = 20,
                    Interval = 1,
                    Opens = 2
                };
                c.Groups.Add(g);
                c.Apps.Add(new Entry { Target = "focusprobe", Group = g.Id });
                engine.Apply(c, on =>
                {
                });
                var app = engine.App(@"C:\Test\focusprobe.exe");
                Check(!engine.Permit(app, true), "App initially denied");
                engine.Ticket(app.Key, "begin");
                Reject(() => engine.Ticket(app.Key, "finish"), "Countdown cannot be skipped");
                engine.Ticket(app.Key, "cancel");
                Reject(() => engine.Ticket(app.Key, "finish"), "Canceled launch stays denied");
                engine.Ticket(app.Key, "begin");
                clock = clock.AddSeconds(21);
                int revision = engine.Data.Config.Revision;
                engine.SetDesktopPreference(null, "dark-mode", true);
                engine.SetDesktopPreference(null, "hide-quit", true);
                Check(engine.Data.Config.Revision == revision, "Appearance and tray settings leave rules intact");
                var restored = new Engine(d, () => clock).Data.Desktop;
                Check(restored.DarkMode && restored.HideTrayQuit, "Desktop preferences survive service restart");
                engine.Ticket(app.Key, "finish");
                Check(engine.Permit(app, true), "Earned an intentional opening");
                engine.Enter(app);
                engine.Charge(app, 61);
                Check(!engine.Permit(app, true), "Session interval interrupts");
                engine.Leave(app.Key);
                Check(engine.View().Days[engine.Day][app.UsageKey].Opens == 1, "Opening counted once");
                long wait = TimeSpan.FromDays(5).Ticks;
                string first = engine.OpenWindow();
                ticks += wait;
                engine.SetLock(first, true, wait);
                Reject(() => engine.SetDesktopPreference(first, "hide-quit", false), "Settings lock protects Quit visibility");
                Reject(() => engine.SetDesktopPreference(first, "dark-mode", false), "Settings lock protects appearance");
                Check(engine.WaitFor(first).Remaining == wait, "Enabling the toggle starts a fresh wait");
                ticks += wait / 2;
                clock = clock.AddYears(1);
                Check(engine.WaitFor(first).Remaining == wait / 2, "Wall clock changes cannot advance the wait");
                Reject(() => engine.SetLock(first, false, wait), "Toggle locked during countdown");
                Reject(() => engine.SetLock(first, true, 1), "Duration locked during countdown");
                Reject(() => engine.Apply(c, on => {}, first), "Policy locked during countdown");
                engine.CloseWindow(first);
                ticks += wait;
                Check(engine.WaitFor(null).Remaining == wait, "Closed window accrues no time");
                string reopened = engine.OpenWindow();
                Check(engine.WaitFor(reopened).Remaining == wait, "Reopening starts from the full duration");
                ticks += wait - 1;
                Check(engine.WaitFor(reopened).Locked, "Final tick remains locked");
                ticks++;
                Check(!engine.WaitFor(reopened).Locked, "Full uninterrupted wait unlocks this window");
                Check(engine.WaitFor(first).Locked, "A previous window cannot edit");
                c = Json.Read<Config>(Json.Write(engine.Data.Config));
                engine.Apply(c, on => {}, reopened);
                Check(engine.Data.LockEnabled, "Toggle stays enabled after an edit");
                engine.CloseWindow(reopened);
                Check(engine.WaitFor(reopened).Locked, "Closing after expiry immediately relocks");
                var fourth = new Engine(d, () => clock, () => ticks);
                string afterRestart = fourth.OpenWindow();
                Check(fourth.WaitFor(afterRestart).Remaining == wait, "Restart retains toggle and duration only");
                ticks += wait;
                fourth.SetLock(afterRestart, false, wait);
                Check(!fourth.WaitFor(null).Locked, "Turning toggle off after expiry persists across close");
                Check(new Engine(d, () => clock).View().Days.Values.First().Values.First().Opens==1,"Usage persists");
                var old = Json.Read<Config>(Json.Write(fourth.Data.Config));
                var updated = Json.Read<Config>(Json.Write(old));
                updated.Groups[0].Mode = "Whitelist";
                fourth.Apply(updated, on =>
                {
                });
                Reject(() => fourth.Apply(old, on =>
                {
                }), "Stale policy revision rejected");
                var copy = Json.Read<Config>(Json.Write(fourth.Data.Config));
                copy.WebOn = true;
                Reject(() => fourth.Apply(copy, on =>
                {
                    if (on)
                        throw new InvalidOperationException("proxy conflict");
                }), "Refuse browser conflict");
                Check(!fourth.Data.Config.WebOn, "Failed changes leave policy unchanged");
                string file = Path.Combine(folder, "state.json");
                string bytes = File.ReadAllText(file);
                File.WriteAllText(file, bytes.Replace("Whitelist", "Blacklist"));
                Reject(() => d.Load(), "Damaged policy rejected instead of silently changing mode");
                Check(d.Previous().Config != null, "Previous atomic copy remains readable");
                Func<long, string, string> legacy = (end, hash) => Json.Write(new {
                    Format = 1, Config = new { Mode = "Whitelist", Groups = fourth.Data.Config.Groups, Apps = fourth.Data.Config.Apps, Blacklist = new Entry[0], Whitelist = new Entry[0] }, Days = fourth.Data.Days,
                    ClockFloor = 0L, LockEnd = end, PinHash = hash, Salt = hash
                });
                File.WriteAllText(file, legacy(DateTime.UtcNow.AddHours(6).Ticks, null));
                var migrated = d.Load();
                Check(migrated.LockEnabled && migrated.WaitTicks > TimeSpan.FromHours(5.99).Ticks &&
                    migrated.WaitTicks <= TimeSpan.FromHours(6).Ticks, "Active v1 lock migrates using remaining duration");
                Check(!d.Load().Migrated && d.Load().WaitTicks == migrated.WaitTicks, "Migration persisted on first load");
                File.WriteAllText(file, legacy(0L, "old-pin"));
                Check(d.Load().LockEnabled && d.Load().WaitTicks == TimeSpan.FromMinutes(5).Ticks, "Expired PIN lock migrates to a timed wait");
                File.WriteAllText(file, legacy(0L, null));
                Check(!d.Load().LockEnabled && d.Load().Config.Groups.Any(group => group.Mode == "Whitelist" && group.Enabled), "Unlocked v1 state retains settings");
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }
    }
}
