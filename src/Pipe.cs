using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace FocusGuard
{
    public class Request
    {
        public string Op { get; set; }
        public Config Config { get; set; }
        public string Value { get; set; }
        public string Key { get; set; }
        public long Time { get; set; }
        public int Pid { get; set; }
        public bool FolderWindow { get; set; }
        public string Window { get; set; }
        public bool Enabled { get; set; }
    }

    public class Answer
    {
        public bool Ok { get; set; }
        public string Value { get; set; }
    }

    public class Pulse
    {
        public bool BlockWindow { get; set; }
        public DesktopPreferences Desktop { get; set; }
        public long Now { get; set; }
        public SettingsWait Wait { get; set; }
        public bool Web { get; set; }
        public Notice Notice { get; set; }
        public int Revision { get; set; }
    }

    internal static class Frame
    {
        public const string Name = "FocusGuard.Desktop.v1";
        static byte[] Read(Stream s, int count)
        {
            var data = new byte[count];
            for (int i = 0; i < count;)
            {
                int n = s.Read(data, i, count - i);
                if (n == 0)
                    throw new EndOfStreamException();
                i += n;
            }

            return data;
        }

        public static string Get(Stream s)
        {
            int length = BitConverter.ToInt32(Read(s, 4), 0);
            if (length < 0 || length > 32 * 1024 * 1024)
                throw new InvalidDataException("Invalid message length.");
            return Encoding.UTF8.GetString(Read(s, length));
        }

        public static void Put(Stream s, string value)
        {
            byte[] b = Encoding.UTF8.GetBytes(value);
            var size = BitConverter.GetBytes(b.Length);
            s.Write(size, 0, 4);
            s.Write(b, 0, b.Length);
            s.Flush();
        }
    }

    internal sealed class PipeServer : IDisposable
    {
        readonly SecurityIdentifier owner;
        readonly string name, desktopImage;
        readonly Func<Request, string> handle;
        Action afterQuit;
        readonly PipeSecurity acl = new PipeSecurity();
        readonly object gate = new object ();
        readonly HashSet<NamedPipeServerStream> active = new HashSet<NamedPipeServerStream>();
        bool stopped;
        public PipeServer(string sid, Func<Request, string> handler, string pipeName = Frame.Name, string desktopPath = null, Action afterQuit = null)
        {
            name = pipeName;
            this.afterQuit = afterQuit;
            desktopImage = desktopPath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FocusGuard.exe");
            owner = new SecurityIdentifier(sid);
            handle = handler;
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            // A second pipe instance needs create-instance access while a window holds the first.
            using (var identity = WindowsIdentity.GetCurrent())
                acl.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            acl.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        }

        public void Start()
        {
            new Thread(Listen)
            {
                IsBackground = true,
                Name = "FocusGuard local control"
            }.Start();
        }

        void Listen()
        {
            for (;;)
            {
                NamedPipeServerStream p = null;
                try
                {
                    lock (gate)
                    {
                        if (stopped)
                            return;
                        p = new NamedPipeServerStream(name, PipeDirection.InOut, 8, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 8192, 8192, acl);
                        active.Add(p);
                    }

                    p.WaitForConnection();
                    var accepted = p;
                    ThreadPool.QueueUserWorkItem(o => Serve(accepted));
                    p = null;
                }
                catch (Exception)
                {
                    lock (gate)
                    {
                        if (stopped)
                            return;
                    }

                    Thread.Sleep(150);
                }
                finally
                {
                    if (p != null)
                        Close(p);
                }
            }
        }

        void Close(NamedPipeServerStream p)
        {
            lock (gate)
            {
                active.Remove(p);
                p.Dispose();
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int id);
        bool IsDesktop(NamedPipeServerStream pipe)
        {
            int id;
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out id))
                return false;
            try
            {
                using (var process = Process.GetProcessById(id))
                    return String.Equals(process.MainModule.FileName, desktopImage, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        void Serve(NamedPipeServerStream p)
        {
            string window = null;
            bool quitAccepted = false;
            try
            {
                using (var timeout = new Timer(o => Close(p), null, 20000, Timeout.Infinite))
                {
                    string sid = null;
                    p.RunAsClient(() =>
                    {
                        using (var id = WindowsIdentity.GetCurrent(true))
                            if (id != null)
                                sid = id.User.Value;
                    });
                    if (sid != owner.Value)
                        return;
                    var request = Json.Read<Request>(Frame.Get(p));
                    var reply = new Answer();
                    try
                    {
                        if (request.Op == null || request.Op.StartsWith("_", StringComparison.Ordinal))
                            throw new ArgumentException("Unknown request.");
                        if ((request.Op == "pulse" || request.Op == "window" || request.Op == "quit") && !IsDesktop(p))
                            throw new UnauthorizedAccessException("This request must come from the installed FocusGuard desktop.");
                        if (request.Op == "window") {
                            window = handle(new Request { Op = "_windowOpened" });
                            reply.Value = window;
                        } else reply.Value = handle(request);
                        reply.Ok = true;
                        quitAccepted = request.Op == "quit";
                    }
                    catch (Exception ex)
                    {
                        reply.Value = ex.Message;
                    }

                    Frame.Put(p, Json.Write(reply));
                    if (window != null) {
                        timeout.Change(Timeout.Infinite, Timeout.Infinite);
                        p.ReadByte(); // EOF also covers crashes and sign-out.
                    }
                }
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is ObjectDisposedException))
                    TraceLog.Error("Local control", ex);
            }
            finally
            {
                if (window != null) handle(new Request { Op = "_windowClosed", Window = window });
                Close(p);
                if (quitAccepted)
                {
                    var stop = Interlocked.Exchange(ref afterQuit, null);
                    if (stop != null) stop();
                }
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                stopped = true;
                foreach (var p in active)
                    p.Dispose();
                active.Clear();
            }
        }
    }

    internal sealed class WindowConnection : IDisposable
    {
        public readonly string Id;
        Action close;
        public WindowConnection(string id, Action release) { Id = id; close = release; }
        public void Dispose() { var release = Interlocked.Exchange(ref close, null); if (release != null) release(); }
    }

    internal static class Client
    {
        internal const string ServiceName = "FocusGuardDesktop";
        static readonly TimeSpan serviceWait = TimeSpan.FromSeconds(25);

        internal static void StartEnforcement()
        {
            using (var service = new ServiceController(ServiceName))
            {
                if (service.Status == ServiceControllerStatus.StopPending)
                    service.WaitForStatus(ServiceControllerStatus.Stopped, serviceWait);
                service.Refresh();
                if (service.Status == ServiceControllerStatus.Stopped)
                {
                    try { service.Start(); }
                    catch (InvalidOperationException)
                    {
                        service.Refresh();
                        if (service.Status != ServiceControllerStatus.Running && service.Status != ServiceControllerStatus.StartPending) throw;
                    }
                }
                service.WaitForStatus(ServiceControllerStatus.Running, serviceWait);
            }
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr OpenSCManager(string machine, string db, int access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr OpenService(IntPtr scm, string service, int access);
        [DllImport("advapi32.dll")]
        static extern bool QueryServiceStatusEx(IntPtr service, int level, out ServiceStatus data, int size, out int needed);
        [DllImport("advapi32.dll")]
        static extern bool CloseServiceHandle(IntPtr h);
        [StructLayout(LayoutKind.Sequential)]
        struct ServiceStatus
        {
            public int Type, State, Controls, Exit, Specific, Checkpoint, Wait, Pid, Flags;
        }

        static bool Genuine(NamedPipeClientStream pipe)
        {
            int pid, needed;
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out pid))
                return false;
            var manager = OpenSCManager(null, null, 1);
            if (manager == IntPtr.Zero)
                return false;
            try
            {
                var svc = OpenService(manager, ServiceName, 4);
                if (svc == IntPtr.Zero)
                    return false;
                try
                {
                    ServiceStatus status;
                    return QueryServiceStatusEx(svc, 0, out status, Marshal.SizeOf(typeof(ServiceStatus)), out needed) && status.Pid == pid && pid != 0;
                }
                finally
                {
                    CloseServiceHandle(svc);
                }
            }
            finally
            {
                CloseServiceHandle(manager);
            }
        }

        public static WindowConnection OpenWindow()
        {
            var p = new NamedPipeClientStream(".", Frame.Name, PipeAccessRights.ReadWrite, PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification, HandleInheritability.None);
            try {
                p.Connect(1200);
                if (!Genuine(p)) throw new InvalidOperationException("Cannot verify the installed FocusGuard service.");
                using (var timer = new Timer(o => p.Dispose(), null, 20000, Timeout.Infinite)) {
                    Frame.Put(p, Json.Write(new Request { Op = "window" }));
                    var answer = Json.Read<Answer>(Frame.Get(p));
                    if (!answer.Ok) throw new InvalidOperationException(answer.Value);
                    return new WindowConnection(answer.Value, p.Dispose);
                }
            } catch { p.Dispose(); throw; }
        }

        public static string Call(Request r)
        {
            if (r.Op == "quit")
            {
                using (var service = new ServiceController(ServiceName))
                {
                    if (service.Status != ServiceControllerStatus.Stopped)
                    {
                        if (service.Status != ServiceControllerStatus.StopPending) Send(r);
                        service.WaitForStatus(ServiceControllerStatus.Stopped, serviceWait);
                    }
                    // A killed service can leave its machine policy behind. Start it only
                    // to release those values, without applying the saved blocking rules.
                    if (BrowserPolicy.HasOwnershipMarker())
                    {
                        service.Start(new[] { BrowserPolicy.ReleaseOnStart });
                        service.WaitForStatus(ServiceControllerStatus.Stopped, serviceWait);
                        if (BrowserPolicy.HasOwnershipMarker())
                            throw new IOException("Browser routing cleanup is still pending. Run the full installer to repair it.");
                    }
                    return "";
                }
            }
            return Send(r);
        }

        static string Send(Request r)
        {
            using (var p = new NamedPipeClientStream(".", Frame.Name, PipeAccessRights.ReadWrite, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None))
            {
                p.Connect(1200);
                if (!Genuine(p))
                    throw new InvalidOperationException("Cannot verify the installed FocusGuard service.");
                using (var timer = new Timer(o => p.Dispose(), null, 20000, Timeout.Infinite))
                {
                    Frame.Put(p, Json.Write(r));
                    var response = Json.Read<Answer>(Frame.Get(p));
                    if (!response.Ok)
                        throw new InvalidOperationException(response.Value);
                    return response.Value;
                }
            }
        }
    }
}
