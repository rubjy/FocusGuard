using System;
using System.IO;
using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyProduct("FocusGuard Desktop")]

namespace FocusGuard
{
    sealed class GuardService : ServiceBase
    {
        Host host;
        static readonly string Folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data");
        protected override void OnStart(string[] args)
        {
            if (args.Length == 1 && args[0] == BrowserPolicy.ReleaseOnStart)
            {
                BrowserPolicy.Set(false);
                System.Threading.ThreadPool.QueueUserWorkItem(_ => {
                    using (var service = new ServiceController(ServiceName))
                    {
                        // OnStart must return before reporting a normal service stop.
                        try { service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20)); }
                        catch (System.ServiceProcess.TimeoutException) { }
                    }
                    Stop();
                });
                return;
            }
            try { StartHost(); }
            catch
            {
                BrowserPolicy.Set(false);
                throw;
            }
        }

        void StartHost()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\FocusGuard Desktop"))
            {
                if (key == null)
                    throw new InvalidOperationException("Use the FocusGuard installer.");
                TraceLog.Sink = msg =>
                {
                    try
                    {
                        string path = Path.Combine(Folder, "service.log");
                        lock (Folder)
                        {
                            if (File.Exists(path) && new FileInfo(path).Length > 512000)
                                File.WriteAllText(path, "");
                            File.AppendAllText(path, DateTime.UtcNow.ToString("u") + " " + msg + Environment.NewLine);
                        }
                    }
                    catch (IOException)
                    {
                    }
                };
                host = new Host((string)key.GetValue("OwnerSID"), Folder);
                host.Start(Stop);
            }
        }

        protected override void OnStop()
        {
            var running = System.Threading.Interlocked.Exchange(ref host, null);
            if (running != null) running.Dispose();
        }

        protected override void OnShutdown()
        {
            OnStop();
        }

        static int Main(string[] args)
        {
            if (args.Length != 0) return 2;
            ServiceBase.Run(new GuardService { ServiceName = "FocusGuardDesktop", CanShutdown = true });
            return 0;
        }
    }
}
