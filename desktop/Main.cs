using System;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyProduct("FocusGuard Desktop")]

namespace FocusGuard
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool tray = args.Length == 1 && args[0] == "--tray";
            using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\FocusGuard Desktop"))
                if (tray && (key == null || Convert.ToString(key.GetValue("OwnerSID")) != WindowsIdentity.GetCurrent().User.Value))
                    return;
            bool first;
            using (var mutex = new Mutex(true, @"Local\FocusGuardDesktop.UI", out first))
            using (var wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\FocusGuardDesktop.Show"))
            {
                if (!first)
                {
                    if (!tray)
                        wake.Set();
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                try { Client.StartEnforcement(); }
                catch (Exception ex)
                {
                    MessageBox.Show("FocusGuard could not start its service. Run the full setup to repair the installation.\n\n" +
                        ex.GetBaseException().Message, "FocusGuard", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                using (var form = new Desk(Client.Call, tray))
                {
                    var handle = form.Handle;
                    var wait = ThreadPool.RegisterWaitForSingleObject(wake, (s, t) =>
                    {
                        if (!form.IsDisposed)
                            try
                            {
                                form.BeginInvoke((Action)form.OpenDashboard);
                            }
                            catch (InvalidOperationException)
                            {
                            }
                    }, null, -1, false);
                    try
                    {
                        Application.Run(form);
                    }
                    finally
                    {
                        wait.Unregister(null);
                    }
                }
            }
        }
    }
}
