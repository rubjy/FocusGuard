using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace FocusGuard
{
    static partial class Tests
    {
        static void QuitTests()
        {
            var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fg-quit-" + Guid.NewGuid().ToString("N")));
            string sid = WindowsIdentity.GetCurrent().User.Value;
            var store = new MemoryStore();
            string chrome = BrowserPolicy.Chromium[0], edge = BrowserPolicy.Chromium[1], brave = BrowserPolicy.Chromium[2];
            const string firefox = @"SOFTWARE\Policies\Mozilla\Firefox\Proxy";
            Action<bool> policy = on => BrowserPolicy.Apply(store, on);
            try
            {
                using (var host = new Host(sid, folder.FullName, policy: policy, port: 0))
                {
                    var cfg = Json.Read<Config>(Json.Write(host.E.Data.Config));
                    cfg.WebOn = true;
                    cfg.Websites.Add(new Entry { Group = Config.DefaultGroupId, Target = "blocked.test" });
                    host.Handle(new Request { Op = "apply", Config = cfg });
                    int port = Int32.Parse(host.E.BrowserHealth.Split(':').Last());
                    using (var origin = new Origin())
                    {
                        Check(ConnectThrough(port, "127.0.0.1", origin.Port, true), "The production proxy connector reaches a real IPv4 HTTP origin");
                        Check(ConnectThrough(port, "localhost", origin.Port, true), "The production proxy resolves a hostname and reaches its origin");
                        Check(!ConnectThrough(port, "blocked.test", origin.Port, false), "An explicitly blocked destination is denied");
                        host.Handle(new Request { Op = "set-desktop", Key = "hide-quit", Enabled = true });
                        Reject(() => host.Handle(new Request { Op = "quit" }), "Hidden Quit is rejected by the service");
                        host.Handle(new Request { Op = "set-desktop", Key = "hide-quit", Enabled = false });
                        store.FailRemovalPath = brave;
                        Reject(() => host.Handle(new Request { Op = "quit" }), "A partial cleanup failure is reported");
                        Check(store.Get(chrome, "ProxySettings") == null && store.Get(edge, "ProxySettings") == null &&
                            store.Get(firefox, "SOCKSProxy") == null && store.Get(brave, "ProxySettings") != null &&
                            ConnectThrough(port, "127.0.0.1", origin.Port, true), "Unaffected policies are released and the remaining proxy still answers during cleanup retry");
                        store.FailRemovalPath = null;
                        store.Put(chrome, "HomepageLocation", "unrelated.test");
                        store.Put(edge, "ProxySettings", "another proxy");
                        string pipeName = "FocusGuard.Quit." + Guid.NewGuid().ToString("N");
                        using (var ended = new ManualResetEvent(false))
                        using (var server = new PipeServer(sid, host.Handle, pipeName, Process.GetCurrentProcess().MainModule.FileName, () => ended.Set()))
                        {
                            server.Start();
                            using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
                            {
                                pipe.Connect(4000);
                                Frame.Put(pipe, Json.Write(new Request { Op = "quit" }));
                                Check(Json.Read<Answer>(Frame.Get(pipe)).Ok, "The verified desktop receives its Quit acknowledgment");
                            }
                            Check(ended.WaitOne(3000) && store.Get(brave, "ProxySettings") == null, "Service stop is requested after release of its last proxy setting");
                        }
                        Check(Equals(store.Get(chrome, "HomepageLocation"), "unrelated.test") && Equals(store.Get(edge, "ProxySettings"), "another proxy"),
                            "Quit preserves unrelated settings and a replacement proxy");
                        using (var probe = new TcpClient())
                            Reject(() => probe.Connect(IPAddress.Loopback, port), "Quit closes the proxy listener");
                        Reject(() => host.Handle(new Request { Op = "apply", Config = cfg }), "A late config request cannot reactivate browser routing");
                        var saved = new Disk(folder.FullName).Load();
                        Check(saved.Config.WebOn && saved.Config.Websites.Any(e => e.Target == "blocked.test"), "Quit preserves browser preferences and rules for the next launch");
                    }
                }
                store = new MemoryStore();
                using (var host = new Host(sid, folder.FullName, policy: policy, port: 0))
                {
                    var cfg = Json.Read<Config>(Json.Write(host.E.Data.Config));
                    cfg.WebOn = false;
                    host.Handle(new Request { Op = "apply", Config = cfg });
                    cfg = Json.Read<Config>(Json.Write(host.E.Data.Config));
                    cfg.WebOn = true;
                    store.FailWritePath = brave;
                    Reject(() => host.Handle(new Request { Op = "apply", Config = cfg }), "Failed activation is reported to the editor");
                    Check(store.Get(chrome, "ProxySettings") == null && store.Get(edge, "ProxySettings") == null,
                        "Partially installed proxy policies are released when publishing routing fails");
                    store.FailWritePath = null;
                    cfg = Json.Read<Config>(Json.Write(host.E.Data.Config));
                    cfg.WebOn = true;
                    host.Handle(new Request { Op = "apply", Config = cfg });
                    store.Put(firefox, "SOCKSProxy", "proxy.example:1080");
                }
                Check(store.Get(chrome, "ProxySettings") == null && Equals(store.Get(firefox, "Mode"), "manual") &&
                    Equals(store.Get(firefox, "SOCKSProxy"), "proxy.example:1080"), "External service shutdown cleans up routing and leaves a replaced Firefox proxy intact");

                store = new MemoryStore();
                var occupied = new TcpListener(IPAddress.Loopback, 0);
                occupied.ExclusiveAddressUse = true;
                occupied.Start();
                try
                {
                    using (var host = new Host(sid, folder.FullName, policy: policy, port: ((IPEndPoint)occupied.LocalEndpoint).Port))
                    {
                        var cfg = Json.Read<Config>(Json.Write(host.E.Data.Config));
                        cfg.WebOn = false;
                        host.Handle(new Request { Op = "apply", Config = cfg });
                        policy(true); // Simulate old policies left by an interrupted service.
                        cfg = Json.Read<Config>(Json.Write(host.E.Data.Config));
                        cfg.WebOn = true;
                        Reject(() => host.Handle(new Request { Op = "apply", Config = cfg }), "Port conflict blocks activation");
                        Check(BrowserPolicy.Chromium.All(p => store.Get(p, "ProxySettings") == null) &&
                            store.Get(firefox, "SOCKSProxy") == null, "Binding failure releases stale routing for every browser");
                    }
                }
                finally { occupied.Stop(); }

                var acl = new RawSecurityDescriptor("D:(A;;GA;;;SY)(A;;GA;;;BA)");
                var bytes = new byte[acl.BinaryLength];
                acl.GetBinaryForm(bytes, 0);
                var setup = Assembly.LoadFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FocusGuard-Setup.exe"));
                var grant = setup.GetType("FocusGuardSetup.Setup").GetMethod("WithOwnerStart", BindingFlags.Static | BindingFlags.NonPublic);
                byte[] next = (byte[])grant.Invoke(null, new object[] { bytes, sid });
                var changed = new RawSecurityDescriptor(next, 0);
                Check(changed.DiscretionaryAcl.Count == 3 && ((CommonAce)changed.DiscretionaryAcl[2]).AccessMask == 0x14 &&
                    ((CommonAce)changed.DiscretionaryAcl[2]).SecurityIdentifier.Value == sid, "Setup grants only the owner start and status rights alongside existing service permissions");
                Check(next.SequenceEqual((byte[])grant.Invoke(null, new object[] { next, sid })), "Reinstalling does not duplicate the service permission");
            }
            finally { folder.Delete(true); }
        }
    }
}
