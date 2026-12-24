using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FocusGuard
{
    internal sealed class SiteProxy : IDisposable
    {
        readonly TcpListener listener;
        readonly Func<string, int, bool> permit, admit;
        readonly Action<string, int> activity;
        readonly Func<string, int, TcpClient, Task> connect;
        readonly SemaphoreSlim slots = new SemaphoreSlim(512);
        readonly ConcurrentDictionary<TcpClient, DnsEndPoint> clients = new ConcurrentDictionary<TcpClient, DnsEndPoint>();
        volatile bool stopped;
        public int Port
        {
            get
            {
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
        }

        public SiteProxy(int port, Func<string, int, bool> evaluate, Action<string, int> usage, Func<string, int, TcpClient, Task> connector = null, Func<string, int, bool> admission = null)
        {
            permit = evaluate;
            activity = usage;
            admit = admission ?? ((h, destinationPort) =>
            {
                if (!permit(h, destinationPort))
                    return false;
                activity(h, 1);
                return true;
            });
            connect = connector ?? ((host, p, c) => c.ConnectAsync(host, p));
            listener = new TcpListener(IPAddress.Loopback, port);
            listener.ExclusiveAddressUse = true;
            listener.Start(128);
            Accept();
        }

        async void Accept()
        {
            while (!stopped)
            {
                try
                {
                    var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    if (stopped || !slots.Wait(0))
                    {
                        client.Close();
                        continue;
                    }

                    clients[client] = null;
                    Serve(client);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException)
                {
                    if (stopped)
                        return;
                    System.Threading.Thread.Sleep(250);
                }
            }
        }

        static async Task<byte[]> Read(Stream s, int n)
        {
            var b = new byte[n];
            int i = 0;
            while (i < n)
            {
                int read = await s.ReadAsync(b, i, n - i).ConfigureAwait(false);
                if (read == 0)
                    throw new EndOfStreamException();
                i += read;
            }

            return b;
        }

        static Task Send(Stream s, params byte[] b)
        {
            return s.WriteAsync(b, 0, b.Length);
        }

        static Task Reply(Stream s, byte code)
        {
            return Send(s, 5, code, 0, 1, 0, 0, 0, 0, 0, 0);
        }

        static TcpClient Outbound()
        {
            if (!Socket.OSSupportsIPv6)
                return new TcpClient(AddressFamily.InterNetwork);
            var client = new TcpClient(AddressFamily.InterNetworkV6);
            client.Client.DualMode = true;
            return client;
        }

        async void Serve(TcpClient client)
        {
            string host = null;
            bool tracked = false;
            try
            {
                using (client)
                using (var upstream = Outbound())
                using (var timeout = new Timer(o =>
                {
                    client.Close();
                    upstream.Close();
                }, null, 15000, Timeout.Infinite))
                {
                    Stream s = client.GetStream();
                    var greeting = await Read(s, 2);
                    if (greeting[0] != 5 || greeting[1] == 0)
                        return;
                    if (!(await Read(s, greeting[1])).Contains((byte)0))
                    {
                        await Send(s, 5, 255);
                        return;
                    }

                    await Send(s, 5, 0);
                    var head = await Read(s, 4);
                    if (head[0] != 5 || head[1] != 1 || head[2] != 0)
                    {
                        await Reply(s, 7);
                        return;
                    }

                    if (head[3] == 3)
                    {
                        int len = (await Read(s, 1))[0];
                        host = Domain.Normalize(Encoding.ASCII.GetString(await Read(s, len)), false);
                    }
                    else if (head[3] == 1 || head[3] == 4)
                        host = new IPAddress(await Read(s, head[3] == 1 ? 4 : 16)).ToString();
                    else
                    {
                        await Reply(s, 8);
                        return;
                    }

                    var pn = await Read(s, 2);
                    int port = pn[0] * 256 + pn[1];
                    if (host == "check.focusguard.invalid" && port == 80)
                    {
                        await Reply(s, 0);
                        byte[] method = await Read(s, 4);
                        if (Encoding.ASCII.GetString(method) == "GET ")
                        {
                            byte[] end =
                            {
                                13,
                                10,
                                13,
                                10
                            };
                            int matched = 0;
                            byte[] buffer = new byte[1024];
                            int received = 0;
                            while (matched < end.Length && received < 16384)
                            {
                                int n = await s.ReadAsync(buffer, 0, buffer.Length);
                                if (n == 0)
                                    return;
                                received += n;
                                for (int i = 0; i < n && matched < end.Length; i++)
                                    matched = buffer[i] == end[matched] ? matched + 1 : (buffer[i] == 13 ? 1 : 0);
                            }

                            if (matched != end.Length)
                                return;
                            byte[] body = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>FocusGuard connection check</title><h1>This browser reached FocusGuard.</h1><p>This page was served locally. Try one permitted and one restricted website to check your current rules.</p>");
                            byte[] headers = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Security-Policy: default-src 'none'\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: " + body.Length + "\r\n\r\n");
                            await s.WriteAsync(headers, 0, headers.Length);
                            await s.WriteAsync(body, 0, body.Length);
                        }

                        return;
                    }

                    if (port == 0 || !permit(host, port))
                    {
                        await Reply(s, 2);
                        return;
                    }

                    bool failed = false;
                    try
                    {
                        await connect(host, port, upstream);
                    }
                    catch (SocketException)
                    {
                        failed = true;
                    }

                    if (failed)
                    {
                        await Reply(s, 4);
                        return;
                    }

                    if (!admit(host, port))
                    {
                        await Reply(s, 2);
                        return;
                    }

                    tracked = true;
                    clients[client] = new DnsEndPoint(host, port);
                    await Reply(s, 0);
                    timeout.Change(Timeout.Infinite, Timeout.Infinite);
                    using (var remote = upstream.GetStream())
                    {
                        Task toRemote = s.CopyToAsync(remote, 32768), toClient = remote.CopyToAsync(s, 32768);
                        await Task.WhenAny(toRemote, toClient);
                        client.Close();
                        upstream.Close();
                        try
                        {
                            await Task.WhenAll(toRemote, toClient);
                        }
                        catch (IOException)
                        {
                        }
                        catch (ObjectDisposedException)
                        {
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is SocketException || ex is ObjectDisposedException || ex is ArgumentException || ex is InvalidOperationException))
                    TraceLog.Error("Browser connection", ex);
            }
            finally
            {
                DnsEndPoint ignored;
                clients.TryRemove(client, out ignored);
                if (tracked)
                    activity(host, -1);
                slots.Release();
            }
        }

        public void Recheck(Func<string, int, bool> stillAllowed)
        {
            foreach (var p in clients)
                if (p.Value != null && !stillAllowed(p.Value.Host, p.Value.Port))
                    p.Key.Close();
        }

        public void Dispose()
        {
            stopped = true;
            listener.Stop();
            foreach (var client in clients.Keys)
                client.Close();
        }
    }

    internal static class TraceLog
    {
        public static Action<string> Sink;
        public static void Error(string part, Exception e)
        {
            if (Sink != null)
                Sink(part + " • " + e.GetType().Name + ": " + e.Message);
        }
    }
}
