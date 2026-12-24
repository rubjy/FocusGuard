using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace FocusGuard
{
    internal sealed class Host : IDisposable
    {
        readonly string owner;
        readonly Action<bool> setPolicy;
        readonly int proxyPort;
        readonly SignInStartup signInStartup;
        bool policyTouched, flushedForQuit;
        internal readonly Engine E;
        readonly Dictionary<int, string> pids = new Dictionary<int, string>();
        readonly Dictionary<string, int> hosts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> hostKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Stopwatch timer = Stopwatch.StartNew();
        double lastTick, lastScan, lastSave, lastPulse, lastPolicy;
        int foreground;
        string windowRuleKey;
        bool havePulse;
        HashSet<string> names;
        ManagementEventWatcher watcher;
        Thread worker;
        volatile bool stopped;
        SiteProxy proxy;
        PipeServer pipe;
        public Host(string sid, string folder, Func<long> monotonic = null, Action<bool> policy = null, int port = BrowserPolicy.Port, SignInStartup startup = null)
        {
            owner = sid;
            setPolicy = policy ?? BrowserPolicy.Set;
            proxyPort = port;
            signInStartup = startup ?? SignInStartup.ForInstallation(AppDomain.CurrentDomain.BaseDirectory);
            E = new Engine(new Disk(folder), monotonic: monotonic);
            UpdateNames();
        }

        void UpdateNames()
        {
            names = new HashSet<string>(E.Data.Config.Apps.Select(a => Path.GetFileName(a.Target)), StringComparer.OrdinalIgnoreCase);
        }

        public void Start(Action stopService)
        {
            lock (E.Sync)
            {
                try
                {
                    Web(E.Data.Config.WebOn);
                }
                catch (Exception ex)
                {
                    E.BrowserHealth = "Browser setup failed: " + ex.Message;
                }

                try
                {
                    watcher = new ManagementEventWatcher(new WqlEventQuery("SELECT ProcessID,ProcessName FROM Win32_ProcessStartTrace"));
                    watcher.EventArrived += (s, e) =>
                    {
                        try
                        {
                            string n = Convert.ToString(e.NewEvent["ProcessName"]);
                            lock (E.Sync)
                                if (!stopped && names.Contains(n))
                                    Inspect(Convert.ToInt32(e.NewEvent["ProcessID"]));
                        }
                        catch (Exception ex)
                        {
                            TraceLog.Error("Launch event", ex);
                        }
                    };
                    watcher.Start();
                    E.Health = "Launch events and process reconciliation active";
                }
                catch (Exception ex)
                {
                    E.Health = "Two-second process reconciliation active (launch events unavailable)";
                    TraceLog.Error("Process launch subscription", ex);
                }

                pipe = new PipeServer(owner, Handle, afterQuit: stopService);
                pipe.Start();
                worker = new Thread(Loop)
                {
                    IsBackground = true,
                    Name = "FocusGuard enforcement"
                };
                worker.Start();
            }
        }

        void Inspect(int pid)
        {
            string path;
            string key = null;
            ProcessGuard.Inspect(pid, owner, image =>
            {
                var b = E.App(image);
                if (b == null)
                    return false;
                if (!pids.ContainsKey(pid))
                    foreach (int older in pids.Where(x => x.Value == b.Key).Select(x => x.Key).ToArray())
                    {
                        try
                        {
                            using (var prior = Process.GetProcessById(older))
                                if (prior.HasExited)
                                    RemovePid(older);
                        }
                        catch (ArgumentException)
                        {
                            RemovePid(older);
                        }
                    }

                if (!E.Permit(b, true))
                    return true;
                key = b.Key;
                E.Enter(b);
                return false;
            }, out path);
            if (key != null)
            {
                string old;
                if (pids.TryGetValue(pid, out old) && old != key)
                    RemovePid(pid);
                pids[pid] = key;
            }
            else
                RemovePid(pid);
        }

        void RemovePid(int pid)
        {
            string key;
            if (pids.TryGetValue(pid, out key))
            {
                pids.Remove(pid);
                if (!pids.ContainsValue(key) && key != windowRuleKey)
                    E.Leave(key);
            }
        }

        internal bool WindowDenied(string image, bool folderWindow)
        {
            var rule = image == null || (ProcessGuard.ExplorerShell(image) && !folderWindow) ? null : E.App(image);
            if (rule != null && ProcessGuard.Protected(image)) rule = null;
            if (windowRuleKey != null && (rule == null || windowRuleKey != rule.Key))
                EndWindowRule();
            if (rule == null) return false;
            if (!E.Permit(rule, true))
            {
                EndWindowRule();
                return true;
            }
            E.Enter(rule);
            windowRuleKey = rule.Key;
            return false;
        }

        void EndWindowRule()
        {
            if (windowRuleKey != null && !pids.ContainsValue(windowRuleKey)) E.Leave(windowRuleKey);
            windowRuleKey = null;
        }

        internal void Reconcile()
        {
            lock (E.Sync)
            {
                lastScan = -2;
                Scan();
            }
        }

        void Scan()
        {
            foreach (var pid in pids.Keys.ToArray())
                Inspect(pid);
            if (timer.Elapsed.TotalSeconds - lastScan < 2)
                return;
            lastScan = timer.Elapsed.TotalSeconds;
            foreach (var n in names)
                foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(n)))
                    using (p)
                        Inspect(p.Id);
        }

        void Loop()
        {
            while (!stopped)
            {
                try
                {
                    lock (E.Sync)
                    {
                        if (stopped) break;
                        double now = timer.Elapsed.TotalSeconds, elapsed = Math.Min(3, now - lastTick);
                        lastTick = now;
                        Scan();
                        if (windowRuleKey != null)
                        {
                            if (now - lastPulse > 4) EndWindowRule();
                            else E.Charge(windowRuleKey, elapsed);
                        }
                        foreach (string key in pids.Values.Distinct().ToArray())
                        {
                            bool recent = havePulse && now - lastPulse <= 4;
                            if (recent && (!pids.ContainsKey(foreground) || pids[foreground] != key))
                                continue;
                            E.Charge(key, elapsed);
                        }

                        if (proxy != null)
                        {
                            var charged = new HashSet<string>();
                            foreach (string host in hosts.Keys.ToArray())
                            {
                                var b = E.Site(host);
                                string old;
                                if (hostKeys.TryGetValue(host, out old) && (b == null || old != b.Key))
                                {
                                    hostKeys.Remove(host);
                                    if (!hostKeys.ContainsValue(old))
                                        E.Leave(old);
                                }

                                if (b != null && E.Permit(b, true))
                                {
                                    E.Enter(b);
                                    hostKeys[host] = b.Key;
                                    if (charged.Add(b.Key))
                                        E.Charge(b, elapsed);
                                }
                            }

                            proxy.Recheck((h, port) => E.Permit(E.Site(h, port), true));
                        }

                        if (now - lastSave >= 15)
                        {
                            E.Checkpoint();
                            lastSave = now;
                        }

                        if (now - lastPolicy >= 60)
                        {
                            lastPolicy = now;
                            try
                            {
                                Web(E.Data.Config.WebOn);
                            }
                            catch (Exception ex)
                            {
                                E.BrowserHealth = "Browser policy conflict: " + ex.Message;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    TraceLog.Error("Enforcement", ex);
                }

                Thread.Sleep(700);
            }
        }

        void Web(bool on)
        {
            policyTouched = true;
            if (!on)
            {
                setPolicy(false);
                if (proxy != null)
                {
                    proxy.Dispose();
                    proxy = null;
                }

                E.BrowserHealth = "Browser management off";
                policyTouched = false;
                return;
            }

            try
            {
                if (proxy == null) proxy = CreateProxy();
                setPolicy(true);
                E.BrowserHealth = "Browser proxy listening on 127.0.0.1:" + proxy.Port;
            }
            catch (Exception activation)
            {
                // Undo partial writes or stale routing even when binding the listener failed.
                try { Web(false); }
                catch (Exception cleanup) { throw new AggregateException("Browser activation and cleanup failed.", activation, cleanup); }
                throw;
            }
        }

        internal SiteProxy CreateProxy(Func<string, int, TcpClient, Task> connector = null)
        {
            return new SiteProxy(proxyPort, (h, port) =>
            {
                lock (E.Sync) return !stopped && E.Permit(E.Site(h, port), true);
            }, TrackHost, connector, (h, port) =>
            {
                lock (E.Sync)
                {
                    if (stopped || !E.Permit(E.Site(h, port), true)) return false;
                    TrackHost(h, 1);
                    return true;
                }
            });
        }

        void TrackHost(string host, int delta)
        {
            lock (E.Sync)
            {
                int n;
                hosts.TryGetValue(host, out n);
                n += delta;
                if (n <= 0)
                {
                    hosts.Remove(host);
                    string key;
                    if (hostKeys.TryGetValue(host, out key))
                    {
                        hostKeys.Remove(host);
                        if (!hostKeys.ContainsValue(key))
                            E.Leave(key);
                    }

                    return;
                }

                hosts[host] = n;
                var b = E.Site(host);
                if (b != null && E.Permit(b, true))
                {
                    hostKeys[host] = b.Key;
                    E.Enter(b);
                }
            }
        }

        internal string Handle(Request r)
        {
            lock (E.Sync)
            {
                if (stopped && r.Op != "_windowClosed" && r.Op != "quit")
                    throw new InvalidOperationException("FocusGuard is stopping.");
                switch (r.Op)
                {
                    case "quit":
                        if (E.Data.Desktop.HideTrayQuit) throw new InvalidOperationException("Quit is hidden in Settings.");
                        if (!stopped)
                        {
                            E.Flush();
                            Web(false);
                            stopped = true;
                            flushedForQuit = true;
                        }
                        return "";
                    case "view":
                        return Json.Write(E.View(r.Window));
                    case "pulse":
                        foreground = r.Pid;
                        havePulse = true;
                        lastPulse = timer.Elapsed.TotalSeconds;
                        string windowImage = names.Count > 0 && r.Pid > 4 ? ProcessGuard.WindowRuleImage(r.Pid, owner) : null;
                        return Json.Write(new Pulse { BlockWindow = WindowDenied(windowImage, r.FolderWindow), Desktop = E.Data.Desktop, Now = E.Now.Ticks, Wait = E.WaitFor(r.Window), Web = E.Data.Config.WebOn, Notice = E.ViewNotice(), Revision = E.Data.Config.Revision });
                    case "apply":
                        E.Apply(r.Config, Web, r.Window);
                        UpdateNames();
                        if (proxy != null)
                            proxy.Recheck((h, port) => false);
                        pids.Clear();
                        windowRuleKey = null;
                        hostKeys.Clear();
                        lastScan = -10;
                        return "";
                    case "_windowOpened":
                        return E.OpenWindow();
                    case "_windowClosed":
                        E.CloseWindow(r.Window);
                        return "";
                    case "set-desktop":
                        E.SetDesktopPreference(r.Window, r.Key, r.Enabled);
                        return "";
                    case "get-startup":
                        return Json.Write(signInStartup.IsEnabled());
                    case "set-startup":
                        E.CheckEditable(r.Window);
                        signInStartup.Set(r.Enabled);
                        return "";
                    case "set-lock":
                        E.SetLock(r.Window, r.Enabled, r.Time);
                        return "";
                    case "ticket":
                        return E.Ticket(r.Key, r.Value).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    default:
                        throw new ArgumentException("Unknown request.");
                }
            }
        }

        public void Dispose()
        {
            lock (E.Sync)
            {
                stopped = true;
                if (policyTouched)
                {
                    try { Web(false); }
                    catch (Exception ex) { TraceLog.Error("Release browser routing at shutdown", ex); }
                }
            }
            if (watcher != null)
            {
                try
                {
                    watcher.Stop();
                }
                catch
                {
                }

                watcher.Dispose();
            }

            if (pipe != null)
                pipe.Dispose();
            if (worker != null)
                worker.Join(5000);
            lock (E.Sync)
            {
                if (proxy != null)
                    proxy.Dispose();
                if (!flushedForQuit) E.Flush();
            }
        }
    }
}
