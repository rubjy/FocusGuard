using System;

namespace FocusGuard
{
    static partial class Tests
    {
        static partial void RulesTests()
        {
            var w = Schedule.Parse("Mon 21:00-07:00\nFri 12:30-14:00");
            Check(w[0].Contains(new DateTime(2026, 12, 8, 6, 59, 0)), "Previous day's overnight schedule");
            Check(!w[0].Contains(new DateTime(2026, 12, 8, 7, 0, 0)), "Exclusive end");
            Check(!w[0].Contains(new DateTime(2026, 12, 7, 6, 0, 0)), "Morning before overnight start");
            Check(Schedule.Day(new DateTime(2026, 12, 8, 3, 0, 0), 240) == "2026-12-07", "Custom reset");
            var g = new Group
            {
                RequireOpening = true,
                Delay = 10,
                Step = 8,
                MaxDelay = 22
            };
            var c = new Count
            {
                Opens = 2
            };
            Check(Decision.Wait(g, c) == 22, "Capped increasing delay");
            Check(Decision.Need(g, c, false, false, false) == "Intentional opening", "Ungrant delayed opening");
            Check(Decision.Need(g, c, false, true, false) == null, "Grant accepted");
            g.Opens = 2;
            Check(Decision.Need(g, c, false, true, false) == "Daily allowance used", "Grant cannot override hard cap");
            Check(Decision.Need(g, c, true, false, false) == null, "Last permitted opening continues");
            g.Minutes = 1;
            c.Seconds = 60;
            Check(Decision.Need(g, c, true, false, false) == "Daily allowance used", "Foreground cap interrupts current session");
            g.HardLimit = false;
            Check(Decision.Need(g, c, true, false, false) == "Confirm daily overrun", "Soft cap prompts");
            var cfg = new Config();
            cfg.Apps.Add(new Entry { Target = "dummy", Group = Config.DefaultGroupId });
            var idx = new Index(cfg);
            Check(idx.App(@"C:\Examples\dummy.exe", DateTime.UtcNow) != null, "Executable name matching");
            cfg.Apps.Add(new Entry { Target = @"C:\Examples\dummy.exe", Group = Config.DefaultGroupId });
            Reject(() => cfg.Validate(), "Ambiguous application names");
        }
    }
}
