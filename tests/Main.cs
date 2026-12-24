using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;

namespace FocusGuard
{
    static partial class Tests
    {
        static int checks;
        internal static void Check(bool result, string name)
        {
            if (!result)
                throw new Exception(name);
            checks++;
        }

        internal static void Reject(Action action, string name)
        {
            try
            {
                action();
            }
            catch (Exception)
            {
                checks++;
                return;
            }

            throw new Exception(name);
        }

        static partial void RulesTests();
        static partial void WebTests();
        static partial void StateTests();
        static partial void DesktopTests();
        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                if (args.Length > 0)
                    return External(args);
                WindowsToolTests();
                Check(ProcessGuard.CleanTarget("example") == "example.exe", "Name normalization");
                string testDir = Path.Combine(Path.GetTempPath(), "fg-app-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(testDir);
                string dummy = Path.Combine(testDir, "FocusProbe.exe");
                try
                {
                    File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), dummy);
                    using (var p = Process.Start(new ProcessStartInfo(dummy, "-n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false }))
                    {
                        try
                        {
                            string path;
                            Check(!ProcessGuard.Inspect(p.Id, "S-1-5-18", x => true, out path), "Different owner protected");
                            Check(ProcessGuard.Inspect(p.Id, WindowsIdentity.GetCurrent().User.Value, x => String.Equals(x, dummy, StringComparison.OrdinalIgnoreCase), out path), "Matched harmless process terminated");
                            Check(p.WaitForExit(3000), "Termination observed");
                        }
                        finally
                        {
                            if (!p.HasExited)
                                p.Kill();
                        }
                    }
                }
                finally
                {
                    if (File.Exists(dummy))
                        File.Delete(dummy);
                    Directory.Delete(testDir);
                }

                RulesTests();
                WebTests();
                QuitTests();
                SignInTests();
                StateTests();
                GroupPolicyTests();
                OverlapTests();
                PageResourceTests();
                DesktopTests();
                InstallerTests();
                Console.WriteLine("PASS " + checks + " checks.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        static int External(string[] args)
        {
            int result = 2;
            RunExternal(args, ref result);
            return result;
        }

        static partial void RunExternal(string[] args, ref int result);
    }
}
