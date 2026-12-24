using System;
using System.IO;
using System.Linq;

namespace FocusGuard
{
    static partial class Tests
    {
        static void PageResourceTests()
        {
            var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fg-resources-" + Guid.NewGuid().ToString("N")));
            try
            {
                var disk = new Disk(folder.FullName);
                var now = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Local).ToUniversalTime();
                long ticks = 0;
                var engine = new Engine(disk, () => now, () => ticks);
                var cfg = new Config { WebOn = true };
                var allow = cfg.Groups[0];
                allow.Mode = "Whitelist";
                allow.Opens = 1;
                allow.Minutes = 1;
                allow.Windows = "Mon 10:00-11:00";
                var other = new Group { Mode = "Whitelist", Name = "Always" };
                var deny = new Group { Name = "Explicit block" };
                cfg.Groups.AddRange(new[] { other, deny });
                cfg.Websites.AddRange(new[] {
                    new Entry { Target = "example.substack.com", Group = allow.Id, Subdomains = false },
                    new Entry { Target = "walmart.com", Group = allow.Id },
                    new Entry { Target = "*.khanacademy.org", Group = allow.Id },
                    new Entry { Target = "notsubstack.com", Group = other.Id },
                    new Entry { Target = "www.substackcdn.com", Group = allow.Id, Enabled = false },
                    new Entry { Target = "fastly.kastatic.org", Group = allow.Id, SnoozeUntil = now.AddDays(1).Ticks },
                    new Entry { Target = "substack-post-media.s3.amazonaws.com", Group = deny.Id }
                });
                engine.Apply(cfg, on => {});
                Func<string, bool> permitted = host => engine.Permit(engine.Site(host), false);
                const string blog = "example.substack.com", css = "substackcdn.com";
                const string shop = "www.walmart.com", images = "i5.walmartimages.com";
                const string quiz = "www.khanacademy.org", scripts = "cdn.kastatic.org";
                Check(!permitted(css) && !permitted(images) && !permitted(scripts), "Resource hosts alone cannot start a whitelisted session");
                engine.Enter(engine.Site("notsubstack.com"));
                Check(!permitted(css), "Lookalike suffix cannot authorize Substack resources");
                var article = engine.Site(blog);
                Check(engine.Permit(article, true) && !permitted(css), "Checking a page without admitting its connection does not unlock resources");
                engine.Enter(article);
                Check(permitted(css) && !permitted(images) && !permitted(scripts), "Only the admitted publication's resources become available");
                Check(!permitted("substackcdn.com.example.org") && !permitted("foreign.substackcdn.com") &&
                    !permitted("other.substack.com") && !permitted("other.s3.amazonaws.com"), "Resource matching is exact and leaves unrelated sites blocked");
                Check(!permitted("www.substackcdn.com") && !permitted("substack-post-media.s3.amazonaws.com"),
                    "Disabled whitelist members and explicit resource blacklists take precedence");
                Check(!engine.Permit(engine.Site(css, 80), false) && !engine.Permit(engine.Site(css, 8443), false),
                    "Automatic resource access only covers the standard HTTPS port");
                engine.Enter(engine.Site(css));
                Check(engine.Data.Days[engine.Day][article.UsageKey].Opens == 1 &&
                    !engine.Data.Days[engine.Day].ContainsKey("Web | " + css), "Loading CSS consumes no extra opening or budget");
                engine.Leave(article.Key);
                ticks += TimeSpan.FromSeconds(59).Ticks;
                Check(!permitted(blog) && permitted(css), "Late stylesheet requests finish without admitting another visit");
                engine.Enter(engine.Site(css));
                ticks += TimeSpan.FromSeconds(1).Ticks;
                Check(!permitted(css), "Resource traffic cannot extend the one-minute allowance");
                var product = engine.Site(shop);
                engine.Enter(product);
                Check(permitted(images), "A subdomain admitted through its parent can fetch its image and CSS host");
                engine.Charge(product, 60);
                Check(!permitted(images) && !permitted(shop), "An exhausted time budget also closes resource access");
                engine.Leave(product.Key);
                Check(!permitted(images), "A closed exhausted page gets no additional access");
                var exercise = engine.Site(quiz);
                engine.Enter(exercise);
                Check(permitted(scripts) && permitted("ka-perseus-graphie.s3.amazonaws.com") && !permitted("fastly.kastatic.org"),
                    "Wildcard admission supports Khan Academy scripts and diagrams while respecting a paused entry");
                now = now.AddHours(1);
                Check(!permitted(scripts), "Resource permissions end with the page schedule, even with an open connection");
                engine.Leave(exercise.Key);
                Check(!permitted(scripts), "Recent pages also respect schedule changes");
                now = now.AddDays(7).AddHours(-1);
                var edit = Json.Read<Config>(Json.Write(cfg));
                edit.Groups.Single(g => g.Id == allow.Id).Enabled = false;
                engine.Apply(edit, on => {});
                Check(!disk.Load().Config.Groups[0].Enabled, "Restart preserves an off group");
                Check(!permitted(quiz) && !permitted(scripts), "Switching the group off revokes its site and resources under another active whitelist");
                edit = Json.Read<Config>(Json.Write(engine.Data.Config));
                edit.Groups.Single(g => g.Id == allow.Id).Enabled = true;
                edit.Websites.Add(new Entry { Target = "substack-post-media.s3.amazonaws.com", Group = other.Id });
                engine.Apply(edit, on => {});
                Check(permitted(quiz) && !permitted(scripts), "Re-enabling starts with no stale page permissions");
                Check(permitted("substack-post-media.s3.amazonaws.com"), "A directly whitelisted resource still overrides its blacklist");
                Check(new Disk(folder.FullName).Load().Config.Groups[0].Enabled, "The group state persists across restart");
                edit = Json.Read<Config>(Json.Write(engine.Data.Config));
                var gated = edit.Groups[0];
                gated.RequireOpening = true;
                gated.Delay = 0;
                gated.Minutes = 0;
                gated.Interval = 1;
                engine.Apply(edit, on => {});
                var request = engine.Site(quiz);
                Check(!engine.Permit(request, true) && !permitted(scripts), "A pending opening prompt cannot authorize the quiz scripts");
                engine.Ticket(request.Key, "begin");
                engine.Ticket(request.Key, "finish");
                Check(engine.Permit(request, false) && !permitted(scripts), "Completing an opening prompt still requires the page to connect");
                engine.Enter(request);
                Check(permitted(scripts), "The admitted quiz can fetch scripts without a second prompt");
                engine.Charge(request, 60);
                Check(!permitted(scripts), "A session interruption also suspends the quiz scripts");
                engine.Leave(request.Key);
                Check(!permitted(scripts), "Late loads respect a session interruption");
            }
            finally { folder.Delete(true); }
        }
    }
}
