using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace FocusGuard
{
    public static class Json
    {
        static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer
            {
                MaxJsonLength = 32 * 1024 * 1024,
                RecursionLimit = 40
            };
        }

        public static string Write(object item)
        {
            return Serializer().Serialize(item);
        }

        public static T Read<T>(string value)
        {
            return Serializer().Deserialize<T>(value);
        }
    }

    internal enum MemberList { Application, Website }

    internal sealed class GroupMember
    {
        internal readonly MemberList List;
        internal readonly Entry Entry;
        internal GroupMember(MemberList list, Entry entry) { List = list; Entry = entry; }
    }

    public class Config
    {
        public const string DefaultGroupId = "default";
        public int Revision { get; set; }
        public bool WebOn { get; set; }
        public int ResetMinute { get; set; }
        public List<Group> Groups { get; set; }
        public List<Entry> Apps { get; set; }
        public List<Entry> Websites { get; set; }

        public Config()
        {
            Groups = new List<Group> { new Group { Id = DefaultGroupId, Name = "Default" } };
            Apps = new List<Entry>();
            Websites = new List<Entry>();
        }

        internal void DeleteGroup(string id)
        {
            if (Groups.RemoveAll(g => g.Id == id) == 0) throw new ArgumentException("This group no longer exists.");
            Apps.RemoveAll(e => e.Group == id);
            Websites.RemoveAll(e => e.Group == id);
        }

        public Group GroupFor(Entry e)
        {
            return Groups.First(g => g.Id == e.Group);
        }

        internal List<Entry> Entries(MemberList list)
        {
            switch (list)
            {
                case MemberList.Application: return Apps;
                case MemberList.Website: return Websites;
                default: throw new ArgumentOutOfRangeException("list");
            }
        }

        internal IEnumerable<GroupMember> Members(string groupId)
        {
            foreach (MemberList list in Enum.GetValues(typeof(MemberList)))
                foreach (var entry in Entries(list))
                    if (entry.Group == groupId) yield return new GroupMember(list, entry);
        }

        internal Entry FindMember(string groupId, MemberList list, string target)
        {
            var found = Entries(list).FirstOrDefault(e => e.Group == groupId &&
                String.Equals(e.Target, target, StringComparison.OrdinalIgnoreCase));
            if (found == null) throw new ArgumentException("This member is no longer in the open group.");
            return found;
        }

        internal int SaveMembers(string groupId, MemberList list, string oldTarget, List<Entry> incoming)
        {
            if (!Groups.Any(g => g.Id == groupId)) throw new ArgumentException("Open an existing group.");
            if (incoming == null || incoming.Count == 0) throw new ArgumentException("Enter at least one target.");
            var items = Entries(list);
            var old = oldTarget == null ? null : FindMember(groupId, list, oldTarget);
            var used = items.Where(e => e != old && e.Group == groupId).ToDictionary(e => e.Target, StringComparer.OrdinalIgnoreCase);
            var additions = new List<Entry>();
            foreach (var entry in incoming)
            {
                entry.Target = list == MemberList.Application ? ProcessGuard.CleanTarget(entry.Target) : Domain.Normalize(entry.Target, true);
                entry.Group = groupId;
                Entry existing;
                if (used.TryGetValue(entry.Target, out existing))
                {
                    if (old != null) throw new ArgumentException("That target already exists in this group.");
                    continue;
                }
                additions.Add(entry);
                used.Add(entry.Target, entry);
            }
            if (old != null) items.Remove(old);
            items.AddRange(additions);
            return additions.Count;
        }

        public void Validate()
        {
            if (ResetMinute < 0 || ResetMinute >= 1440)
                throw new ArgumentException("Invalid daily reset time.");
            if (Groups == null || Apps == null || Websites == null || Groups.Any(g => g == null))
                throw new ArgumentException("Missing rule data.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var g in Groups)
            {
                g.Validate();
                if (!ids.Add(g.Id))
                    throw new ArgumentException("Duplicate group ID.");
            }

            foreach (var list in new[] { Apps, Websites })
            {
                var targets = ids.ToDictionary(id => id, id => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                foreach (var e in list)
                {
                    if (e != null && (e.SnoozeUntil < 0 || e.SnoozeUntil > DateTime.MaxValue.Ticks))
                        throw new ArgumentException("Invalid pause deadline.");
                    if (e == null || !ids.Contains(e.Group))
                        throw new ArgumentException("Choose an existing group.");
                    e.Target = list == Apps ? ProcessGuard.CleanTarget(e.Target, false) : Domain.Normalize(e.Target, true);
                    if (!targets[e.Group].Add(e.Target))
                        throw new ArgumentException("Duplicate target: " + e.Target);
                }

            }
            var appNames = Apps.GroupBy(e => e.Group).SelectMany(members =>
                members.GroupBy(e => Path.GetFileName(e.Target), StringComparer.OrdinalIgnoreCase));
            if (appNames.Any(matches => matches.Count() > 1 && matches.Any(e => !Path.IsPathRooted(e.Target))))
                throw new ArgumentException("A name-only rule overlaps a path rule in this group.");
        }
    }

    public class Group
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Mode { get; set; }
        public bool Enabled { get; set; }
        public bool RequireOpening { get; set; }
        public string Windows { get; set; }
        public long Until { get; set; }
        public int Delay { get; set; }
        public int Step { get; set; }
        public int MaxDelay { get; set; }
        public int Opens { get; set; }
        public int Minutes { get; set; }
        public int Interval { get; set; }
        public bool HardLimit { get; set; }
        public string Prompt { get; set; }

        public Group()
        {
            Id = Guid.NewGuid().ToString("N");
            Name = "New group";
            Mode = "Blacklist";
            Enabled = true;
            Windows = "";
            MaxDelay = 600;
            Delay = 10;
            HardLimit = true;
            Prompt = "What do you want to do here?";
        }

        [ScriptIgnore]
        public bool HasDailyLimit { get { return Opens > 0 || Minutes > 0; } }

        [ScriptIgnore]
        public bool HasLimits
        {
            get { return RequireOpening || Interval > 0 || HasDailyLimit; }
        }

        public void Validate()
        {
            if (Mode != "Blacklist" && Mode != "Whitelist") throw new ArgumentException("Choose a blacklist or whitelist group.");
            if (String.IsNullOrWhiteSpace(Name) || Name.Length > 120 || String.IsNullOrEmpty(Id) || Id.Length > 100)
                throw new ArgumentException("Invalid group name or ID.");
            if (new[]
            {
                Delay,
                Step,
                MaxDelay,
                Opens,
                Minutes,
                Interval
            }.Any(n => n < 0) || MaxDelay < Delay || Until < 0 || Until > DateTime.MaxValue.Ticks)
                throw new ArgumentException("Use nonnegative limits and a maximum delay at least as long as the initial delay.");
            if ((Prompt ?? "").Length > 500)
                throw new ArgumentException("Shorten the prompt to 500 characters.");
            Schedule.Parse(Windows);
        }
    }

    public class Entry
    {
        public string Target { get; set; }
        public string Group { get; set; }
        public bool Enabled { get; set; }
        public bool Subdomains { get; set; }
        public long SnoozeUntil { get; set; }

        public Entry()
        {
            Enabled = true;
            Subdomains = true;
        }

        public bool Active(long now)
        {
            return Enabled && SnoozeUntil <= now;
        }
    }

    public class Window
    {
        public int Days, Start, End;
        public bool Contains(DateTime local)
        {
            int day = (int)local.DayOfWeek, minute = local.Hour * 60 + local.Minute;
            if (Start < End)
                return (Days & (1 << day)) != 0 && minute >= Start && minute < End;
            return ((Days & (1 << day)) != 0 && minute >= Start) || ((Days & (1 << ((day + 6) % 7))) != 0 && minute < End);
        }
    }

    public static class Schedule
    {
        static readonly string[] Days =
        {
            "Sun",
            "Mon",
            "Tue",
            "Wed",
            "Thu",
            "Fri",
            "Sat"
        };
        public static int Clock(string s)
        {
            TimeSpan t;
            if (!TimeSpan.TryParseExact(s.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out t) || t.TotalHours >= 24)
                throw new ArgumentException("Use a 24-hour time such as 09:30.");
            return (int)t.TotalMinutes;
        }

        public static List<Window> Parse(string text)
        {
            var result = new List<Window>();
            foreach (string line in (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (String.IsNullOrWhiteSpace(line))
                    continue;
                var parts = Regex.Split(line.Trim(), @"\s+");
                if (parts.Length != 2)
                    throw new ArgumentException("Use one period per line, e.g. Mon,Tue 21:00-07:00.");
                var times = parts[1].Split('-');
                if (times.Length != 2)
                    throw new ArgumentException("Each period needs a start and end.");
                var w = new Window
                {
                    Start = Clock(times[0]),
                    End = Clock(times[1])
                };
                foreach (string d in parts[0].Split(','))
                {
                    int index = Array.FindIndex(Days, x => x.Equals(d, StringComparison.OrdinalIgnoreCase));
                    if (index < 0)
                        throw new ArgumentException("Use Mon,Tue,Wed,Thu,Fri,Sat,Sun.");
                    w.Days |= 1 << index;
                }

                result.Add(w);
            }

            return result;
        }

        public static string Day(DateTime local, int reset)
        {
            return local.AddMinutes(-reset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }

    public static class Domain
    {
        public static string Normalize(string value, bool pattern)
        {
            string s = (value ?? "").Trim().TrimEnd('.').ToLowerInvariant();
            bool wildcard = s.StartsWith("*.", StringComparison.Ordinal);
            if (wildcard)
            {
                if (!pattern)
                    throw new ArgumentException("Unexpected wildcard.");
                s = s.Substring(2);
            }

            IPAddress ip;
            if (IPAddress.TryParse(s.Trim('[', ']'), out ip))
            {
                if (wildcard)
                    throw new ArgumentException("IP addresses cannot have wildcards.");
                return ip.ToString();
            }

            if (s.Length == 0 || s.IndexOfAny(new[] { '/', '\\', ':', '@', '*', '?', '#', ' ', '\t', '[', ']' }) >= 0)
                throw new ArgumentException("Enter a hostname, without a scheme or path: " + value);
            s = new IdnMapping
            {
                UseStd3AsciiRules = true
            }.GetAscii(s).ToLowerInvariant();
            if (s.Length > 253 || s.Split('.').Any(x => x.Length == 0 || x.Length > 63 || x[0] == '-' || x[x.Length - 1] == '-' || x.Any(c => !(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '-'))))
                throw new ArgumentException("Invalid hostname: " + value);
            return (wildcard ? "*." : "") + s;
        }

        public static bool Loopback(string host)
        {
            IPAddress ip;
            return host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal) || IPAddress.TryParse(host, out ip) && (IPAddress.IsLoopback(ip) || (ip.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(ip.MapToIPv4())));
        }
    }

    // A suffix index bounds lookup by hostname depth, independently of list size.
    internal sealed class Index
    {
        readonly ILookup<string, Entry> allowedSites, restrictedSites, allowedApps, restrictedApps;
        readonly Group[] whitelists;
        readonly Dictionary<string, List<Window>> windows = new Dictionary<string, List<Window>>();
        readonly Dictionary<string, Group> groups;
        public readonly Config C;
        public Index(Config c)
        {
            c.Validate();
            C = c;
            groups = c.Groups.ToDictionary(g => g.Id);
            foreach (var g in c.Groups)
                windows[g.Id] = Schedule.Parse(g.Windows);
            whitelists = c.Groups.Where(g => g.Mode == "Whitelist" && g.Enabled).ToArray();
            var order = c.Groups.Select((group, i) => new { group.Id, Position = i }).ToDictionary(x => x.Id, x => x.Position);
            var sites = c.Websites.OrderBy(e => order[e.Group]).ToList();
            var apps = c.Apps.OrderBy(e => order[e.Group]).ToList();
            allowedSites = ByTarget(sites, "Whitelist");
            restrictedSites = ByTarget(sites, "Blacklist");
            allowedApps = ByTarget(apps, "Whitelist");
            restrictedApps = ByTarget(apps, "Blacklist");
        }

        ILookup<string, Entry> ByTarget(IEnumerable<Entry> entries, string mode)
        {
            return entries.Where(e => groups[e.Group].Mode == mode).ToLookup(e => e.Target, StringComparer.OrdinalIgnoreCase);
        }

        public bool WhitelistActive(DateTime now) { return whitelists.Any(g => On(g, now)); }

        public bool On(Group g, DateTime utc)
        {
            var list = windows[g.Id];
            return g.Enabled && (g.Until == 0 || utc.Ticks < g.Until) && (list.Count == 0 || list.Any(w => w.Contains(utc.ToLocalTime())));
        }

        public Group GroupOf(Entry e)
        {
            return groups[e.Group];
        }

        public Entry App(string path, DateTime now)
        {
            string name = Path.GetFileName(path);
            return Match(allowedApps, path, now) ?? Match(allowedApps, name, now)
                ?? Match(restrictedApps, path, now) ?? Match(restrictedApps, name, now);
        }

        Entry Match(ILookup<string, Entry> entries, string key, DateTime now, bool descendantsOnly = false, bool includePaused = false)
        {
            return entries[key].FirstOrDefault(e => (!descendantsOnly || e.Subdomains) &&
                (includePaused || e.Active(now.Ticks)) && On(GroupOf(e), now));
        }

        public bool HasAppName(string file)
        {
            return C.Apps.Any(e => String.Equals(Path.GetFileName(e.Target), file, StringComparison.OrdinalIgnoreCase));
        }

        public Entry Site(string host, DateTime now)
        {
            var rules = WhitelistActive(now) ? allowedSites : restrictedSites;
            return MatchSite(rules, host, now);
        }

        public bool HasResourceRule(string host, DateTime now)
        {
            // A paused or disabled whitelist member must not regain access as a page resource.
            return MatchSite(allowedSites, host, now, includePaused: true) != null ||
                MatchSite(restrictedSites, host, now) != null;
        }

        Entry MatchSite(ILookup<string, Entry> entries, string host, DateTime now, bool includePaused = false)
        {
            string part = host;
            bool exact = true;
            for (;;)
            {
                Entry e = exact ? null : Match(entries, "*." + part, now, includePaused: includePaused);
                e = e ?? Match(entries, part, now, !exact, includePaused);
                if (e != null) return e;
                int dot = part.IndexOf('.');
                if (dot < 0)
                    break;
                part = part.Substring(dot + 1);
                exact = false;
            }

            return null;
        }
    }

    public class Count
    {
        public int Opens { get; set; }
        public double Seconds { get; set; }
        public int Stops { get; set; }
    }

    public static class Decision
    {
        public static string Need(Group g, Count count, bool continuing, bool granted, bool acknowledgedLimit, bool strictQuota = false)
        {
            bool exhausted = (g.Minutes > 0 && count.Seconds >= g.Minutes * 60.0) || (g.Opens > 0 && !continuing && count.Opens >= g.Opens);
            if (exhausted && (g.HardLimit || strictQuota))
                return "Daily allowance used";
            if (exhausted && !acknowledgedLimit && !granted)
                return "Confirm daily overrun";
            if ((g.RequireOpening || g.Interval > 0) && !continuing && !granted)
                return "Intentional opening";
            return null;
        }

        public static int Wait(Group g, Count c)
        {
            return (int)Math.Min((long)g.MaxDelay, (long)g.Delay + (long)g.Step * c.Opens);
        }
    }
}
