using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace FocusGuard
{
    public struct DesktopPreferences
    {
        public bool HideTrayQuit { get; set; }
        public bool DarkMode { get; set; }
    }

    public class Saved
    {
        public int Format { get; set; }
        public Config Config { get; set; }
        public DesktopPreferences Desktop { get; set; }
        public bool LockEnabled { get; set; }
        public long WaitTicks { get; set; }
        internal bool Migrated;
        public long ClockFloor { get; set; }
        public Dictionary<string, Dictionary<string, Count>> Days { get; set; }

        public Saved()
        {
            Format = 4;
            WaitTicks = TimeSpan.FromMinutes(5).Ticks;
            Config = new Config();
            Days = new Dictionary<string, Dictionary<string, Count>>();
        }
    }

    internal sealed class Disk
    {
        readonly string path;
        public Disk(string folder)
        {
            path = Path.Combine(folder, "state.json");
        }

        public Saved Load()
        {
            if (!File.Exists(path))
            {
                if (File.Exists(path + ".previous"))
                    throw new InvalidDataException("The primary settings file is missing.");
                return new Saved();
            }

            var state = ReadState(path);
            if (state.Migrated) Save(state);
            return state;
        }

        public Saved Previous()
        {
            return ReadState(path + ".previous");
        }

        static string Checksum(string payload)
        {
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(payload)));
        }

        static Saved ReadState(string file)
        {
            string raw = File.ReadAllText(file);
            var outer = Json.Read<Dictionary<string, object>>(raw);
            if (outer == null)
                throw new InvalidDataException("Empty settings file.");
            if (outer.ContainsKey("Payload"))
            {
                string payload = outer["Payload"] as string;
                if (payload == null || !outer.ContainsKey("Checksum") || !Equals(outer["Checksum"], Checksum(payload)))
                    throw new InvalidDataException("Settings integrity check failed.");
                raw = payload;
            }
            var fields = Json.Read<Dictionary<string, object>>(raw);
            if (fields == null || !new[] { "Format", "Config", "Days", "ClockFloor" }.All(fields.ContainsKey))
                throw new InvalidDataException("Incomplete settings file.");
            var s = Json.Read<Saved>(raw);
            if (s.Config == null || s.Days == null || s.ClockFloor < 0 || s.ClockFloor > DateTime.MaxValue.Ticks)
                throw new InvalidDataException("Unrecognized settings file.");
            if (s.Format == 1 && fields.ContainsKey("LockEnd")) {
                long remaining = Convert.ToInt64(fields["LockEnd"]) - Math.Max(DateTime.UtcNow.Ticks, s.ClockFloor);
                s.LockEnabled = remaining > 0 || (fields.ContainsKey("PinHash") && fields["PinHash"] != null);
                if (remaining > 0)
                    s.WaitTicks = ((remaining - 1) / TimeSpan.TicksPerSecond + 1) * TimeSpan.TicksPerSecond;
                s.Format = 2;
                s.Migrated = true;
            } else if ((s.Format != 2 && s.Format != 3 && s.Format != 4) || !fields.ContainsKey("WaitTicks") || !fields.ContainsKey("LockEnabled") || s.WaitTicks <= 0)
                throw new InvalidDataException("Unrecognized settings lock configuration.");
            var configFields = fields["Config"] as Dictionary<string, object>;
            if (configFields == null || !configFields.ContainsKey("Groups") || !configFields.ContainsKey("Apps"))
                throw new InvalidDataException("Missing groups or application entries.");
            if (s.Format < 4)
            {
                var blacklist = Json.Read<List<Entry>>(Json.Write(configFields["Blacklist"]));
                var whitelist = Json.Read<List<Entry>>(Json.Write(configFields["Whitelist"]));
                if (s.Format == 2) UpgradeGroups(s.Config, configFields, blacklist.Concat(whitelist));
                UpgradeListModes(s.Config, (string)configFields["Mode"], blacklist, whitelist);
                s.Format = 4;
                s.Migrated = true;
            }
            else if (!configFields.ContainsKey("Websites") || configFields["Groups"] == null ||
                ((System.Collections.IEnumerable)configFields["Groups"]).Cast<Dictionary<string, object>>()
                    .Any(g => g == null || !g.ContainsKey("Mode") || !g.ContainsKey("Enabled")))
                throw new InvalidDataException("Missing website entries or group settings.");
            s.Config.Validate();
            return s;
        }

        static void UpgradeGroups(Config config, Dictionary<string, object> oldConfig, IEnumerable<Entry> oldSites)
        {
            // Old restriction types are read only when opening an earlier file.
            var oldGroups = ((System.Collections.IEnumerable)oldConfig["Groups"]).Cast<Dictionary<string, object>>()
                .ToDictionary(g => (string)g["Id"]);
            var entries = config.Apps.Concat(oldSites).ToList();
            foreach (var g in config.Groups.ToArray())
            {
                object savedKind;
                if (!oldGroups[g.Id].TryGetValue("Kind", out savedKind)) continue;
                string kind = (string)savedKind;
                g.RequireOpening = kind == "Delay" || kind == "Interval";
                // A former unrestricted app rule must not begin closing a user's app on upgrade.
                if (kind == "Allow" && !g.HasLimits)
                    foreach (var app in config.Apps.Where(e => e.Group == g.Id)) app.Enabled = false;
                bool formerDefault = g.Id == "allow" || g.Id == "block";
                if (!formerDefault) continue;
                bool allowed = g.Id == "allow";
                string oldName = allowed ? "Always allow" : "Always block";
                var stock = new Group { Id = g.Id, Name = oldName };
                if (kind == (allowed ? "Allow" : "Block") && Json.Write(g) == Json.Write(stock))
                {
                    foreach (var e in entries.Where(e => e.Group == g.Id)) e.Group = Config.DefaultGroupId;
                    config.Groups.Remove(g);
                }
                else if (g.Name == oldName)
                    g.Name = allowed ? "Previous whitelist default" : "Previous blacklist default";
            }
            if (!config.Groups.Any(g => g.Id == Config.DefaultGroupId))
                config.Groups.Insert(0, new Group { Id = Config.DefaultGroupId, Name = "Default" });
        }

        static Group CopyGroup(Config config, Group original, string mode, string suffix, bool enabled)
        {
            var copy = Json.Read<Group>(Json.Write(original));
            copy.Id = Guid.NewGuid().ToString("N");
            copy.Name = original.Name.Substring(0, Math.Min(original.Name.Length, 120 - suffix.Length)) + suffix;
            copy.Mode = mode;
            copy.Enabled = enabled;
            config.Groups.Add(copy);
            return copy;
        }

        static void UpgradeListModes(Config config, string mode, List<Entry> blacklist, List<Entry> whitelist)
        {
            if (mode != "Blacklist" && mode != "Whitelist") throw new InvalidDataException("Invalid previous website mode.");
            var active = (mode == "Whitelist" ? whitelist : blacklist).ToLookup(e => e.Group);
            var inactive = (mode == "Whitelist" ? blacklist : whitelist).ToLookup(e => e.Group);
            var apps = config.Apps.ToLookup(e => e.Group);
            string other = mode == "Whitelist" ? "Blacklist" : "Whitelist";
            foreach (var group in config.Groups.ToArray())
            {
                bool hadApps = apps.Contains(group.Id), hadActive = active.Contains(group.Id);
                group.Mode = hadApps && !hadActive ? "Blacklist" : mode;
                if (group.Mode == "Whitelist" && hadApps)
                {
                    var appGroup = CopyGroup(config, group, "Blacklist", " (applications)", true);
                    foreach (var e in apps[group.Id]) e.Group = appGroup.Id;
                }
                if (!inactive.Contains(group.Id)) continue;
                var destination = !hadApps && !hadActive ? group :
                    CopyGroup(config, group, other, " (" + other.ToLowerInvariant() + ")", false);
                destination.Mode = other;
                destination.Enabled = false;
                foreach (var e in inactive[group.Id]) e.Group = destination.Id;
            }
            // Earlier global whitelist mode also denied unmatched sites outside all target schedules.
            if (mode == "Whitelist" && !config.Groups.Any(g => g.Mode == "Whitelist" && g.Enabled &&
                String.IsNullOrWhiteSpace(g.Windows) && g.Until == 0))
                config.Groups.Add(new Group { Name = "Unlisted websites", Mode = "Whitelist" });
            config.Websites = blacklist.Concat(whitelist).ToList();
        }

        public void Save(Saved s)
        {
            string payload = Json.Write(s);
            byte[] bytes = Encoding.UTF8.GetBytes(Json.Write(new { Payload = payload, Checksum = Checksum(payload) }));
            string tmp = path + ".new";
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }

            if (File.Exists(path))
                File.Replace(tmp, path, path + ".previous", true);
            else
                File.Move(tmp, path);
        }
    }

    public class Notice
    {
        public long Serial { get; set; }
        public string Key { get; set; }
        public string Label { get; set; }
        public string Reason { get; set; }
        public string Prompt { get; set; }
        public string Path { get; set; }
        public bool CanOpen { get; set; }
    }

    public class Snapshot
    {
        public Config Config { get; set; }
        public DesktopPreferences Desktop { get; set; }
        public long Now { get; set; }
        public SettingsWait Wait { get; set; }
        public Dictionary<string, Dictionary<string, Count>> Days { get; set; }
        public List<Notice> Notices { get; set; }
        public string Health { get; set; }
        public string BrowserHealth { get; set; }
        public string Day { get; set; }
        public string[] Live { get; set; }
    }

    public class SettingsWait
    {
        public bool Enabled { get; set; }
        public bool WindowOpen { get; set; }
        public long Duration { get; set; }
        public long Remaining { get; set; }
        [System.Web.Script.Serialization.ScriptIgnore]
        public bool Locked { get { return Enabled && (!WindowOpen || Remaining > 0); } }
    }

    internal class Binding
    {
        public string UsageKey, Label, Path, Denial;
        public string Key { get { return Group == null ? UsageKey : Group.Id.Length + ":" + Group.Id + ":" + UsageKey; } }
        public bool StrictQuota;
        public Group Group;
        public Entry Website;
    }

    internal class Session
    {
        public Binding Rule;
        public double Used;
        public bool Interrupted, Overrun;
        public long ResourcesUntil;
    }

    internal sealed class Engine
    {
        readonly Disk disk;
        readonly Stopwatch mono = Stopwatch.StartNew();
        readonly Func<DateTime> wall;
        long baseTicks, lastElapsed, serial;
        readonly Func<long> elapsed;
        readonly Dictionary<string, long> openWindows = new Dictionary<string, long>();
        bool dirty;
        internal readonly object Sync = new object ();
        public Saved Data;
        internal Index Rules;
        readonly Dictionary<string, Session> live = new Dictionary<string, Session>();
        readonly Dictionary<string, Session> recentPages = new Dictionary<string, Session>();
        readonly Dictionary<string, long> pending = new Dictionary<string, long>(), grants = new Dictionary<string, long>();
        readonly Dictionary<string, Notice> inbox = new Dictionary<string, Notice>();
        readonly Dictionary<string, long> noted = new Dictionary<string, long>();
        public string Health = "Starting process monitor", BrowserHealth = "Browser management off";
        public Engine(Disk d, Func<DateTime> clock = null, Func<long> monotonic = null)
        {
            disk = d;
            wall = clock ?? (() => DateTime.UtcNow);
            elapsed = monotonic ?? (() => mono.Elapsed.Ticks);
            Data = d.Load();
            Rules = new Index(Data.Config);
            baseTicks = Math.Max(wall().Ticks, Data.ClockFloor);
        }

        public DateTime Now
        {
            get
            {
                long elapsed = mono.Elapsed.Ticks;
                long t = Math.Max(wall().Ticks, baseTicks + elapsed - lastElapsed);
                baseTicks = t;
                lastElapsed = elapsed;
                return new DateTime(t, DateTimeKind.Utc);
            }
        }

        public string OpenWindow()
        {
            string id = Guid.NewGuid().ToString("N");
            openWindows.Add(id, elapsed());
            return id;
        }

        public void CloseWindow(string id)
        {
            if (id != null) openWindows.Remove(id);
        }

        public SettingsWait WaitFor(string id)
        {
            long start = 0;
            bool open = id != null && openWindows.TryGetValue(id, out start);
            long progress = open ? Math.Max(0, elapsed() - start) : 0;
            return new SettingsWait {
                Enabled = Data.LockEnabled, WindowOpen = open, Duration = Data.WaitTicks,
                Remaining = Data.LockEnabled ? Math.Max(0, Data.WaitTicks - progress) : 0
            };
        }

        internal void CheckEditable(string id)
        {
            if (WaitFor(id).Locked)
                throw new InvalidOperationException("Settings are locked. Keep the main window open until the timer finishes.");
        }

        public void Flush()
        {
            Data.ClockFloor = Now.Ticks;
            disk.Save(Data);
            dirty = false;
        }

        public void Checkpoint()
        {
            if (dirty)
                Flush();
        }

        public void Apply(Config c, Action<bool> web, string window = null)
        {
            CheckEditable(window);
            if (c.Revision != Data.Config.Revision)
                throw new InvalidOperationException("Settings changed. Reopen this page and try again.");
            Index next = new Index(c);
            Config previous = Data.Config;
            c.Revision = checked(previous.Revision + 1);
            bool change = c.WebOn != previous.WebOn;
            try
            {
                if (change)
                    web(c.WebOn);
                Data.Config = c;
                Flush();
            }
            catch
            {
                Data.Config = previous;
                if (change)
                    web(previous.WebOn);
                throw;
            }

            Rules = next;
            live.Clear();
            recentPages.Clear();
            pending.Clear();
            grants.Clear();
            inbox.Clear();
            noted.Clear();
        }

        public void SetDesktopPreference(string window, string name, bool enabled)
        {
            CheckEditable(window);
            var previous = Data.Desktop;
            var next = previous;
            switch (name)
            {
                case "hide-quit": next.HideTrayQuit = enabled; break;
                case "dark-mode": next.DarkMode = enabled; break;
                default: throw new ArgumentException("Unknown desktop preference.");
            }
            if (next.Equals(previous)) return;
            Data.Desktop = next;
            try { Flush(); }
            catch { Data.Desktop = previous; throw; }
        }

        public void SetLock(string window, bool enabled, long duration)
        {
            CheckEditable(window);
            if (window == null || !openWindows.ContainsKey(window))
                throw new InvalidOperationException("Open the main window to configure the settings lock.");
            if (duration <= 0)
                throw new ArgumentException("Choose a positive duration.");
            bool wasEnabled = Data.LockEnabled;
            long oldDuration = Data.WaitTicks;
            if (enabled == wasEnabled && duration == oldDuration) return;
            Data.LockEnabled = enabled;
            Data.WaitTicks = duration;
            try { Flush(); }
            catch {
                Data.LockEnabled = wasEnabled;
                Data.WaitTicks = oldDuration;
                throw;
            }
            long start = elapsed();
            foreach (var id in openWindows.Keys.ToArray()) openWindows[id] = start;
        }

        public string Day
        {
            get
            {
                return Schedule.Day(Now.ToLocalTime(), Data.Config.ResetMinute);
            }
        }

        Count Usage(string key)
        {
            string day = Day;
            Dictionary<string, Count> row;
            Count c;
            if (!Data.Days.TryGetValue(day, out row))
            {
                Data.Days[day] = row = new Dictionary<string, Count>(StringComparer.OrdinalIgnoreCase);
                foreach (string stale in Data.Days.Keys.OrderByDescending(x => x).Skip(90).ToArray())
                    Data.Days.Remove(stale);
            }

            if (!row.TryGetValue(key, out c))
                row[key] = c = new Count();
            return c;
        }

        public Binding App(string path)
        {
            var e = Rules.App(path, Now);
            if (e == null) return null;
            var group = Rules.GroupOf(e);
            return new Binding
            {
                UsageKey = "App | " + e.Target,
                Label = System.IO.Path.GetFileName(e.Target),
                Path = path,
                Group = group,
                Denial = group.Mode == "Blacklist" && !group.HasLimits ? "Blocked by schedule" : null
            };
        }

        public Binding Site(string host, int port = 443)
        {
            if (!Data.Config.WebOn || Domain.Loopback(host))
                return null;
            var now = Now;
            var e = Rules.Site(host, now);
            if (e == null)
            {
                if (!Rules.WhitelistActive(now) || (port == 443 && AllowsResource(host, now))) return null;
                return new Binding
                {
                    UsageKey = "Unlisted websites",
                    Label = "Unlisted website",
                    Denial = "Outside the whitelist"
                };
            }
            var group = Rules.GroupOf(e);
            bool blacklist = group.Mode == "Blacklist";
            return new Binding
            {
                UsageKey = "Web | " + e.Target,
                Label = host,
                Website = e,
                Denial = blacklist && !group.HasDailyLimit ? "Blacklisted during this schedule" : null,
                StrictQuota = blacklist,
                Group = group
            };
        }

        bool AllowsResource(string host, DateTime now)
        {
            string owner = PageResources.Owner(host);
            if (owner == null || Rules.HasResourceRule(host, now)) return false;
            foreach (var session in live.Values)
            {
                var page = session.Rule;
                if (page.Website != null && page.Group.Mode == "Whitelist" && PageResources.Matches(page.Label, owner) &&
                    Rules.Site(page.Label, now) == page.Website && Permit(page, false)) return true;
            }

            // A short-lived HTML connection can close before the browser asks for CSS.
            // Only the page itself creates this grace period. Resource traffic cannot extend it.
            Session recent;
            if (!recentPages.TryGetValue(owner, out recent) || elapsed() >= recent.ResourcesUntil) return false;
            var rule = recent.Rule;
            return Rules.Site(rule.Label, now) == rule.Website && !recent.Interrupted &&
                Decision.Need(rule.Group, Usage(rule.UsageKey), true, false, recent.Overrun) == null;
        }

        public bool Permit(Binding b, bool announce)
        {
            if (b == null)
                return true;
            var usage = Usage(b.UsageKey);
            Session session;
            bool active = live.TryGetValue(b.Key, out session);
            long expires;
            bool granted = grants.TryGetValue(b.Key, out expires) && expires > Now.Ticks;
            string reason = b.Denial ?? Decision.Need(b.Group, usage, active, granted, active && session.Overrun, b.StrictQuota);
            if (reason == null && active && session.Interrupted)
                reason = "Session interval complete";
            if (reason == null)
                return true;
            if (announce)
            {
                long next;
                if (!noted.TryGetValue(b.Key, out next) || Now.Ticks >= next)
                {
                    noted[b.Key] = Now.AddSeconds(8).Ticks;
                    usage.Stops++;
                    dirty = true;
                    if (inbox.Count >= 100 && !inbox.ContainsKey(b.Key))
                    {
                        var oldest = inbox.OrderBy(x => x.Value.Serial).First().Key;
                        inbox.Remove(oldest);
                        noted.Remove(oldest);
                        pending.Remove(oldest);
                    }

                    inbox[b.Key] = new Notice
                    {
                        Serial = ++serial,
                        Key = b.Key,
                        Label = b.Label,
                        Reason = reason,
                        Prompt = b.Group == null ? null : b.Group.Prompt,
                        Path = b.Path,
                        CanOpen = b.Denial == null && reason != "Daily allowance used"
                    };
                }
            }

            return false;
        }

        public void Enter(Binding b)
        {
            if (b == null || b.Denial != null || live.ContainsKey(b.Key))
                return;
            long exp;
            bool grant = grants.TryGetValue(b.Key, out exp) && exp > Now.Ticks;
            var usage = Usage(b.UsageKey);
            bool over = grant && !b.StrictQuota && !b.Group.HardLimit && ((b.Group.Opens > 0 && usage.Opens >= b.Group.Opens) || (b.Group.Minutes > 0 && usage.Seconds >= 60.0 * b.Group.Minutes));
            live[b.Key] = new Session
            {
                Rule = b, Overrun = over
            };
            if (b.Website != null)
            {
                string owner = PageResources.Site(b.Label);
                if (owner != null) recentPages.Remove(owner);
            }
            usage.Opens++;
            dirty = true;
            if (b.Group.Opens > 0)
                Flush();
            grants.Remove(b.Key);
            inbox.Remove(b.Key);
            pending.Remove(b.Key);
        }

        public bool IsLive(string key)
        {
            return live.ContainsKey(key);
        }

        public void Leave(string key)
        {
            Session session;
            if (live.TryGetValue(key, out session) && session.Rule.Website != null && session.Rule.Group.Mode == "Whitelist")
            {
                string owner = PageResources.Site(session.Rule.Label);
                if (owner != null)
                {
                    session.ResourcesUntil = elapsed() + TimeSpan.FromMinutes(1).Ticks;
                    recentPages[owner] = session;
                }
            }
            live.Remove(key);
        }

        public void Charge(string key, double seconds)
        {
            Session session;
            if (live.TryGetValue(key, out session)) Charge(session.Rule, seconds);
        }

        public void Charge(Binding b, double seconds)
        {
            Session s;
            if (b == null || !live.TryGetValue(b.Key, out s))
                return;
            dirty = true;
            Usage(b.UsageKey).Seconds += seconds;
            s.Used += seconds;
            if (b.Group.Interval > 0 && s.Used >= b.Group.Interval * 60.0)
                s.Interrupted = true;
        }

        public long Ticket(string key, string action)
        {
            if (action == "cancel")
            {
                pending.Remove(key);
                grants.Remove(key);
                return 0;
            }

            Notice n;
            if (key == null || !inbox.TryGetValue(key, out n) || !n.CanOpen)
                throw new InvalidOperationException("This opening is no longer available.");
            var b = n.Path == null ? Site(n.Label) : App(n.Path);
            if (b == null || b.Key != key)
                throw new InvalidOperationException("The schedule has changed.");
            if (b.Denial != null) throw new InvalidOperationException(b.Denial);
            var c = Usage(b.UsageKey);
            if (Decision.Need(b.Group, c, false, true, false, b.StrictQuota) == "Daily allowance used")
                throw new InvalidOperationException("Daily allowance used.");
            long end;
            if (action == "begin")
            {
                if (!pending.TryGetValue(key, out end) || Now.Ticks - end > TimeSpan.FromMinutes(2).Ticks)
                    pending[key] = end = Now.AddSeconds(Decision.Wait(b.Group, c)).Ticks;
                return end;
            }

            if (action != "finish" || !pending.TryGetValue(key, out end) || Now.Ticks < end || Now.Ticks - end > TimeSpan.FromMinutes(2).Ticks)
                throw new InvalidOperationException("Finish the countdown before continuing.");
            pending.Remove(key);
            live.Remove(key);
            grants[key] = Now.AddSeconds(45).Ticks;
            inbox.Remove(key);
            noted.Remove(key);
            return 0;
        }

        public Notice ViewNotice()
        {
            return inbox.Values.Where(n => n.Path != null).OrderByDescending(n => n.Serial).FirstOrDefault();
        }

        public Snapshot View(string window = null)
        {
            return new Snapshot
            {
                Config = Data.Config,
                Desktop = Data.Desktop,
                Now = Now.Ticks,
                Wait = WaitFor(window),
                Days = Data.Days,
                Notices = inbox.Values.OrderByDescending(n => n.Serial).ToList(),
                Health = Health,
                BrowserHealth = BrowserHealth,
                Day = Day,
                Live = live.Keys.ToArray()
            };
        }
    }
}
