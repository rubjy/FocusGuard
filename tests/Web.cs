using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace FocusGuard
{
    static partial class Tests
    {
        internal static byte[] ReadBytes(Stream s, int count)
        {
            var b = new byte[count];
            int i = 0;
            while (i < count)
            {
                int n = s.Read(b, i, count - i);
                if (n == 0)
                    throw new EndOfStreamException();
                i += n;
            }

            return b;
        }

        static bool ConnectThrough(int proxy, string host, int port, bool readOrigin)
        {
            using (var c = new TcpClient("127.0.0.1", proxy))
            {
                var s = c.GetStream();
                s.ReadTimeout = 4000;
                s.Write(new byte[] { 5, 1, 0 }, 0, 3);
                ReadBytes(s, 2);
                var name = Encoding.ASCII.GetBytes(host);
                var cmd = new List<byte>
                {
                    5,
                    1,
                    0,
                    3,
                    (byte)name.Length
                };
                cmd.AddRange(name);
                cmd.Add((byte)(port / 256));
                cmd.Add((byte)port);
                s.Write(cmd.ToArray(), 0, cmd.Count);
                var reply = ReadBytes(s, 10);
                if (reply[1] != 0)
                    return false;
                if (readOrigin)
                {
                    var bytes = Encoding.ASCII.GetBytes("GET / HTTP/1.0\r\nHost: " + host + "\r\n\r\n");
                    s.Write(bytes, 0, bytes.Length);
                    using (var reader = new StreamReader(s))
                        return reader.ReadToEnd().Contains("FOCUSGUARD_ORIGIN_OK");
                }

                return true;
            }
        }

        internal sealed class Origin : IDisposable
        {
            TcpListener l = new TcpListener(IPAddress.Loopback, 0);
            public readonly System.Collections.Concurrent.ConcurrentBag<string> Hits = new System.Collections.Concurrent.ConcurrentBag<string>();
            public Origin()
            {
                l.Start();
                Listen();
            }

            public int Port
            {
                get
                {
                    return ((IPEndPoint)l.LocalEndpoint).Port;
                }
            }

            async void Listen()
            {
                for (;;)
                {
                    try
                    {
                        var c = await l.AcceptTcpClientAsync();
                        Handle(c);
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                    catch (SocketException)
                    {
                        return;
                    }
                }
            }

            async void Handle(TcpClient c)
            {
                try
                {
                    using (c)
                    using (var s = c.GetStream())
                    using (var r = new StreamReader(s))
                    {
                        string request = await r.ReadLineAsync();
                        if (request == null)
                            return;
                        string line;
                        while (!String.IsNullOrEmpty(line = await r.ReadLineAsync()))
                            if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
                                Hits.Add(line.Substring(5).Trim().Split(':')[0]);
                        var b = Encoding.ASCII.GetBytes("HTTP/1.0 200 OK\r\nContent-Length: 20\r\nConnection: close\r\nContent-Type: text/html\r\n\r\nFOCUSGUARD_ORIGIN_OK");
                        await s.WriteAsync(b, 0, b.Length);
                    }
                }
                catch (IOException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
            }

            public void Dispose()
            {
                l.Stop();
            }
        }

        static partial void WebTests()
        {
            var cfg = new Config
            {
                WebOn = true
            };
            cfg.Websites.Add(new Entry { Target = "*.example.test", Group = Config.DefaultGroupId });
            Index idx = new Index(cfg);
            Func<string, bool> allowed = h => Domain.Loopback(h) || (idx.Site(h, DateTime.UtcNow) != null ? idx.C.Groups[0].Mode == "Whitelist" : !idx.WhitelistActive(DateTime.UtcNow));
            Check(allowed("example.test") && !allowed("a.example.test"), "Wildcard descendants only");
            Check(Domain.Normalize(" BÜCHER.Example. ", false) == "xn--bcher-kva.example", "IDN normalization");
            Reject(() => Domain.Normalize("https://example.com", true), "Reject malformed import");
            using (var origin = new Origin())
            using (var proxy = new SiteProxy(0, (h, port) => allowed(h), (h, n) =>
            {
            }, (h, p, c) => c.ConnectAsync(IPAddress.Loopback, origin.Port)))
            {
                Func<string, bool> visit = h => ConnectThrough(proxy.Port, h, origin.Port, true);
                Check(!visit("a.example.test"), "Blacklist refused on wire");
                Check(visit("unlisted.test"), "Unlisted reaches HTTP origin");
                cfg.Websites.Clear();
                idx = new Index(cfg);
                Check(visit("a.example.test"), "Removal restores access");
                cfg.Websites.Add(new Entry { Target = "alpha.test", Group = Config.DefaultGroupId, Subdomains = false });
                cfg.Groups[0].Mode = "Whitelist";
                idx = new Index(cfg);
                Check(visit("alpha.test") && !visit("sub.alpha.test"), "Whitelist exact host");
                Check(!visit("unlisted.test"), "Whitelist denies unlisted");
                cfg.Websites[0].Subdomains = true;
                idx = new Index(cfg);
                Check(visit("sub.alpha.test"), "Whitelist descendants enabled");
                cfg.Groups[0].Mode = "Blacklist";
                idx = new Index(cfg);
                Check(visit("unlisted.test"), "Mode change restores access");
                Check(allowed("127.0.0.8") && Domain.Loopback("::1"), "Loopback recovery");
            }

            var large = new Config();
            large.Groups[0].Mode = "Whitelist";
            for (int i = 0; i < 5000; i++)
                large.Websites.Add(new Entry { Target = "site" + i + ".test", Group = Config.DefaultGroupId });
            var bigIndex = new Index(Json.Read<Config>(Json.Write(large)));
            Check(bigIndex.Site("site4999.test", DateTime.UtcNow) != null && bigIndex.Site("unlisted.test", DateTime.UtcNow) == null, "5,000 entries round-trip and match");
            var root = new MemoryStore();
            BrowserPolicy.Apply(root, true);
            BrowserPolicy.Apply(root, true);
            Check(root.Get(BrowserPolicy.Chromium[0], "ProxySettings") != null, "Browser policy generated");
            root.Put(BrowserPolicy.Chromium[0], "ProxySettings", "foreign");
            Reject(() => BrowserPolicy.Apply(root, true), "Detect foreign policy");
            BrowserPolicy.Apply(root, false);
            Check(Equals(root.Get(BrowserPolicy.Chromium[0], "ProxySettings"), "foreign"), "Cleanup preserves foreign value");
            Check(root.Get(BrowserPolicy.Chromium[1], "ProxySettings") == null, "Owned policy removed");
        }

        class MemoryStore : IRegistryValues
        {
            internal string FailWritePath, FailRemovalPath;
            Dictionary<string, Dictionary<string, object>> keys = new Dictionary<string, Dictionary<string, object>>();
            public object Get(string p, string n)
            {
                return Names(p).Contains(n) ? keys[p][n] : null;
            }

            public string[] Names(string p)
            {
                return keys.ContainsKey(p) ? keys[p].Keys.ToArray() : new string[0];
            }

            public void Put(string p, string n, object v)
            {
                if (p == FailWritePath) throw new IOException("Simulated policy write failure");
                if (!keys.ContainsKey(p))
                    keys[p] = new Dictionary<string, object>();
                keys[p][n] = v;
            }

            public void Remove(string p, string n)
            {
                if (p == FailRemovalPath) throw new IOException("Simulated policy cleanup failure");
                if (keys.ContainsKey(p))
                    keys[p].Remove(n);
            }
        }
    }
}
