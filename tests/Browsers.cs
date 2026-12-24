using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;

namespace FocusGuard
{
    static partial class Tests
    {
        static partial void RunExternal(string[] args, ref int result)
        {
            if (args[0] == "--proxy-fixture")
            {
                int origin = Int32.Parse(args[1]);
                var config = new Config { WebOn = true };
                config.Groups[0].Mode = "Whitelist";
                foreach (string site in new[] { "permitted.test", "substack.com", "walmart.com", "khanacademy.org" })
                    config.Websites.Add(new Entry { Target = site, Group = Config.DefaultGroupId });
                var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fg-tls-" + Guid.NewGuid().ToString("N")));
                try
                {
                    new Disk(folder.FullName).Save(new Saved { Config = config });
                    using (var host = new Host(System.Security.Principal.WindowsIdentity.GetCurrent().User.Value,
                        folder.FullName, policy: on => {}, port: 0))
                    using (var proxy = host.CreateProxy((h, p, c) => c.ConnectAsync(IPAddress.Loopback, origin)))
                    {
                        Console.WriteLine(proxy.Port);
                        Console.Out.Flush();
                        Console.ReadLine();
                    }
                }
                finally { folder.Delete(true); }

                result = 0;
                return;
            }

            if (args[0] != "--browser")
                return;
            string exe = args[1];
            bool firefox = Path.GetFileName(exe).Equals("firefox.exe", StringComparison.OrdinalIgnoreCase);
            var cfg = new Config
            {
                WebOn = true
            };
            cfg.Groups[0].Mode = "Whitelist";
            cfg.Websites.Add(new Entry { Target = "permitted.test", Group = Config.DefaultGroupId });
            var indexForBrowser = new Index(cfg);
            var denied = new ConcurrentBag<string>();
            int allowedCount = 0;
            using (var origin = new Origin())
            using (var proxy = new SiteProxy(0, (h, port) =>
            {
                bool yes = indexForBrowser.Site(h, DateTime.UtcNow) != null;
                if (!yes)
                    denied.Add(h);
                return yes;
            }, (h, n) =>
            {
            }, (h, p, c) =>
            {
                Interlocked.Increment(ref allowedCount);
                return c.ConnectAsync(IPAddress.Loopback, origin.Port);
            }))
            {
                foreach (string name in new[]
                {
                    "permitted.test",
                    "excluded.test"
                }

                )
                {
                    string profile = Path.Combine(Path.GetTempPath(), "fg-browser-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(profile);
                    string url = "http://" + name + ":" + origin.Port + "/check";
                    string flags;
                    if (firefox)
                    {
                        File.WriteAllText(Path.Combine(profile, "user.js"), "user_pref(\"network.proxy.type\",1);\nuser_pref(\"network.proxy.socks\",\"127.0.0.1\");\nuser_pref(\"network.proxy.socks_port\"," + proxy.Port + ");\nuser_pref(\"network.proxy.socks_version\",5);\nuser_pref(\"network.proxy.socks_remote_dns\",true);\nuser_pref(\"browser.shell.checkDefaultBrowser\",false);\n");
                        flags = "-headless -no-remote -profile \"" + profile + "\" --screenshot \"" + Path.Combine(profile, "page.png") + "\" " + url;
                    }
                    else
                        flags = "--headless --in-process-gpu --disable-gpu --no-first-run --disable-background-networking --disable-extensions --no-default-browser-check --user-data-dir=\"" + profile + "\" --proxy-server=socks5://127.0.0.1:" + proxy.Port + " --dump-dom " + url;
                    bool observed = false;
                    string pageError = "";
                    using (var p = Process.Start(new ProcessStartInfo(exe, flags) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }))
                    {
                        p.OutputDataReceived += (sender, line) =>
                        {
                            if (line.Data != null && line.Data.Contains("ERR_"))
                                pageError = System.Text.RegularExpressions.Regex.Match(line.Data, @"ERR_[A-Z_]+").Value;
                        };
                        p.ErrorDataReceived += (sender, line) =>
                        {
                            if (line.Data != null)
                                Console.Error.WriteLine(line.Data);
                        };
                        p.BeginOutputReadLine();
                        p.BeginErrorReadLine();
                        for (int i = 0; i < 200; i++)
                        {
                            observed = (name == "permitted.test" ? origin.Hits.Contains(name) : denied.Contains(name) && !origin.Hits.Contains(name));
                            if (observed || p.HasExited)
                                break;
                            Thread.Sleep(100);
                        }

                        if (!p.WaitForExit(1000))
                        {
                            try
                            {
                                p.Kill();
                                p.WaitForExit(3000);
                            }
                            catch (InvalidOperationException)
                            {
                            }
                        }
                    }

                    try
                    {
                        Directory.Delete(profile, true);
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }

                    Console.WriteLine(Path.GetFileName(exe) + " " + name + " " + (observed ? "PASS" : "UNVERIFIED"));
                    if (!observed)
                    {
                        Console.WriteLine("Denied test host observed: " + denied.Contains(name) + "; admitted tunnels: " + allowedCount + "; requests refused: " + denied.Count + "; origin hits: " + origin.Hits.Count + "; browser error: " + pageError);
                        result = 1;
                        return;
                    }
                }
            }

            result = 0;
        }
    }
}
