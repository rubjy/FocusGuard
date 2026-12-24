using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;

namespace FocusGuard
{
    internal static class BrowserPolicy
    {
        public const int Port = 39746;
        internal const string ReleaseOnStart = "release-browser-routing";
        const string Stamp = @"SOFTWARE\FocusGuard Desktop\BrowserOwnership";
        internal static readonly string[] Chromium =
        {
            @"SOFTWARE\Policies\Google\Chrome",
            @"SOFTWARE\Policies\Microsoft\Edge",
            @"SOFTWARE\Policies\BraveSoftware\Brave"
        };
        const string Firefox = @"SOFTWARE\Policies\Mozilla\Firefox\Proxy";
        internal class Item
        {
            public string Path, Name;
            public object Value;
            public RegistryValueKind Type;
        }

        static IEnumerable<Item> Values()
        {
            foreach (string p in Chromium)
                yield return new Item
                {
                    Path = p,
                    Name = "ProxySettings",
                    Value = "{\"ProxyMode\":\"fixed_servers\",\"ProxyServer\":\"socks5://127.0.0.1:" + Port + "\",\"ProxyBypassList\":\"<-loopback>;localhost;*.localhost;127.0.0.0/8;[::1]\"}",
                    Type = RegistryValueKind.String
                };
            foreach (var p in new Dictionary<string, object>
            {
                {
                    "Mode",
                    "manual"
                },
                {
                    "Locked",
                    1
                },
                {
                    "SOCKSProxy",
                    "127.0.0.1:" + Port
                },
                {
                    "SOCKSVersion",
                    5
                },
                {
                    "UseProxyForDNS",
                    1
                },
                {
                    "Passthrough",
                    "localhost,127.0.0.1,::1"
                }
            }

            )
                yield return new Item
                {
                    Path = Firefox,
                    Name = p.Key,
                    Value = p.Value,
                    Type = p.Value is int ? RegistryValueKind.DWord : RegistryValueKind.String
                };
        }

        public static void Set(bool enable)
        {
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                Apply(new RegistryValues(root), enable);
        }

        internal static bool HasOwnershipMarker()
        {
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                return Equals(new RegistryValues(root).Get(Stamp, "Owned"), 1);
        }

        internal static void Apply(IRegistryValues root, bool enable)
        {
            // An ownership marker is written before values, allowing interrupted activation to be resumed or undone.
            bool owned = Equals(root.Get(Stamp, "Owned"), 1);
            if (!enable && !owned)
                return;
            if (enable)
            {
                foreach (string path in Chromium.Concat(new[] { Firefox }))
                {
                    foreach (string n in root.Names(path))
                    {
                        if (path != Firefox && !new[]
                        {
                            "ProxySettings",
                            "ProxyMode",
                            "ProxyServer",
                            "ProxyPacUrl",
                            "ProxyBypassList"
                        }.Contains(n, StringComparer.OrdinalIgnoreCase))
                            continue;
                        Item expected = Values().FirstOrDefault(i => i.Path == path && i.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
                        if (!owned || expected == null || !Equals(root.Get(path, n), expected.Value))
                            throw new InvalidOperationException("Existing browser proxy policy at " + path + "\\" + n + ". Resolve the policy conflict before enabling FocusGuard.");
                    }
                }

                if (!owned)
                    root.Put(Stamp, "Owned", 1);
                foreach (var i in Values())
                    if (!Equals(root.Get(i.Path, i.Name), i.Value))
                        root.Put(i.Path, i.Name, i.Value);
            }
            else
            {
                var failures = new List<Exception>();
                // Firefox stores one proxy configuration across several values. If the
                // endpoint was replaced, its remaining settings belong to that new proxy.
                bool replaced = true;
                try
                {
                    object endpoint = root.Get(Firefox, "SOCKSProxy");
                    replaced = endpoint != null && !Equals(endpoint, "127.0.0.1:" + Port);
                }
                catch (Exception ex) { failures.Add(ex); }
                foreach (var i in Values())
                {
                    if (i.Path == Firefox && replaced) continue;
                    try
                    {
                        if (Equals(root.Get(i.Path, i.Name), i.Value)) root.Remove(i.Path, i.Name);
                    }
                    catch (Exception ex) { failures.Add(ex); }
                }
                if (failures.Count > 0)
                    throw new AggregateException("Some browser proxy settings could not be released. Retry cleanup.", failures);
                root.Remove(Stamp, "Owned");
            }
        }
    }
}
