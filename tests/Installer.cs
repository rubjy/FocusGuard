using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FocusGuardSetup;

namespace FocusGuard
{
    static partial class Tests
    {
        // Machine registrations are modeled. The files and the replacement
        // transaction are real and use the release installer's embedded payload.
        sealed class SetupFixture
        {
            internal readonly string Folder, Extracted;
            internal readonly string[] Names;
            internal bool HasService, Registered, Running;
            internal int Creates, Stops, Registrations;
            internal SetupFixture(string folder, string extracted)
            {
                Folder = Directory.CreateDirectory(folder).FullName;
                Extracted = extracted;
                Names = Directory.GetFiles(extracted).Select(Path.GetFileName).ToArray();
            }
            internal void Run(bool failActivation = false, string omit = null, string invoking = null)
            {
                string stage = Path.Combine(Folder, "Deploy-" + Guid.NewGuid().ToString("N"));
                string incoming = Directory.CreateDirectory(Path.Combine(stage, "Incoming")).FullName;
                string previous = Directory.CreateDirectory(Path.Combine(stage, "Previous")).FullName;
                foreach (string name in Names)
                    if (name != omit) File.Copy(Path.Combine(Extracted, name), Path.Combine(incoming, name));
                bool oldService = HasService, oldRegistration = Registered, oldRunning = Running;
                try
                {
                    new Reinstall(Folder, incoming, previous, Names).Run(invoking,
                        () => HasService,
                        () => { Stops++; Running = false; },
                        () => { Registrations++; Registered = true; },
                        () => { Creates++; HasService = true; },
                        () => {
                            if (!HasService || !Registered) throw new InvalidOperationException("Service registration is incomplete.");
                            Running = false;
                        },
                        () => {
                            if (failActivation) throw new IOException("Simulated activation failure.");
                            Check(MatchesBundle(), "All installed files match the actual setup payload");
                        },
                        () => { Running = false; HasService = oldService; },
                        () => { Registered = oldRegistration; Running = oldRunning; });
                }
                finally { Reinstall.CleanStage(stage, Names, new string[0]); }
            }
            internal bool MatchesBundle()
            {
                return Names.All(n => File.ReadAllBytes(Path.Combine(Folder, n))
                    .SequenceEqual(File.ReadAllBytes(Path.Combine(Extracted, n))));
            }
        }

        static void InstallerTests()
        {
            string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fg-setup-" + Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FocusGuard-Setup.exe");
                string extracted = Path.Combine(root, "Release payload");
                var extract = new ProcessStartInfo(exe, "--extract \"" + extracted + "\"")
                    { UseShellExecute = false, CreateNoWindow = true };
                using (var process = Process.Start(extract))
                {
                    Check(process.WaitForExit(20000) && process.ExitCode == 0, "Release installer extracts offline");
                }
                Check(Directory.GetFiles(extracted).Length == 6, "Complete embedded resources");
                UninstallerTests(root, extracted);
                File.Copy(exe, Path.Combine(extracted, "FocusGuard-Setup.exe"));

                var fresh = new SetupFixture(Path.Combine(root, "Empty"), extracted);
                fresh.Run();
                Check(fresh.Registered && !fresh.Running && fresh.Creates == 1 && fresh.Stops == 0, "Clean installation");

                var partial = new SetupFixture(Path.Combine(root, "Incomplete installation"), extracted);
                partial.Registered = true;
                File.WriteAllText(Path.Combine(partial.Folder, "FocusGuard.exe"), "previous version");
                File.WriteAllText(Path.Combine(partial.Folder, "FocusGuard.Core.dll"), "previous library");
                string data = Directory.CreateDirectory(Path.Combine(partial.Folder, "Data")).FullName;
                string state = Path.Combine(data, "state.json");
                File.WriteAllText(state, "saved settings and usage");
                partial.Run();
                Check(partial.Creates == 1 && partial.Stops == 0 && !partial.Running, "Repair existing registration with missing service and partial files");
                Check(File.ReadAllText(state) == "saved settings and usage", "Repair preserves saved user data");
                Check(!Directory.EnumerateDirectories(partial.Folder, "Deploy-*").Any(), "Previous program files and replacement staging removed");

                partial.Running = true;
                partial.Run();
                Check(partial.Creates == 1 && partial.Stops == 1 && partial.Registrations == 2 && !partial.Running, "Repeat full setup");
                Check(File.ReadAllText(state) == "saved settings and usage", "Repeated setup preserves data");
                partial.Registered = false;
                partial.Run(invoking: Path.Combine(partial.Folder, "FocusGuard-Setup.exe"));
                Check(partial.Registered && partial.Creates == 1 && !partial.Running, "Installed setup restores missing registration");

                var broken = new SetupFixture(Path.Combine(root, "Rollback"), extracted);
                string old = Path.Combine(broken.Folder, "FocusGuard.exe");
                File.WriteAllText(old, "original bytes");
                Reject(() => broken.Run(failActivation: true), "Installation reports activation failure");
                Check(File.ReadAllText(old) == "original bytes" && Directory.GetFiles(broken.Folder).Length == 1,
                    "Rollback restores previous files and removes new files");
                Check(!broken.Running && !broken.HasService && !broken.Registered, "Rollback removes newly created registration");
                broken.HasService = true;
                broken.Running = true;
                Reject(() => broken.Run(omit: "FocusGuard.Service.exe"), "Incomplete embedded payload rejected");
                Check(broken.Stops == 0 && broken.Running && File.ReadAllText(old) == "original bytes",
                    "Preflight failure leaves existing installation alone");
            }
            finally { Directory.Delete(root, true); }
        }

        static void UninstallerTests(string root, string extracted)
        {
            string tools = Directory.CreateDirectory(Path.Combine(root, "Standalone tool")).FullName;
            string exe = Path.Combine(tools, "FocusGuard-Uninstall.exe");
            File.Copy(Path.Combine(extracted, "FocusGuard-Uninstall.exe"), exe);
            Check(File.ReadAllBytes(exe).SequenceEqual(File.ReadAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "FocusGuard-Uninstall.exe"))), "Setup includes the standalone uninstaller byte for byte");
            using (var process = Process.Start(new ProcessStartInfo(exe, "--elevated-install")
                { UseShellExecute = false, WorkingDirectory = tools, CreateNoWindow = true }))
                Check(process.WaitForExit(5000) && process.ExitCode == 2, "Uninstaller rejects install commands");

            using (var process = Process.Start(new ProcessStartInfo(exe)
                { UseShellExecute = false, WorkingDirectory = tools, WindowStyle = ProcessWindowStyle.Hidden }))
            {
                try
                {
                    Check(System.Threading.SpinWait.SpinUntil(() => { process.Refresh(); return process.MainWindowHandle != IntPtr.Zero; }, 6000) &&
                        process.MainWindowTitle == "FocusGuard Desktop Uninstaller", "Double-clicking standalone EXE opens uninstall confirmation");
                    SendMessage(process.MainWindowHandle, 0x111, new IntPtr(7), IntPtr.Zero); // WM_COMMAND, IDNO
                    Check(process.WaitForExit(5000) && process.ExitCode == 0, "Cancel exits standalone uninstaller before elevation");
                }
                finally { if (!process.HasExited) process.Kill(); }
            }

            var program = System.Reflection.Assembly.Load(File.ReadAllBytes(exe)).GetType("FocusGuardSetup.Setup");
            var remove = program.GetMethod("RemoveOwnedFiles", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            string folder = Directory.CreateDirectory(Path.Combine(root, "Removal test")).FullName;
            string data = Directory.CreateDirectory(Path.Combine(folder, "Data")).FullName;
            foreach (string p in Directory.GetFiles(extracted)) File.Copy(p, Path.Combine(folder, Path.GetFileName(p)));
            File.WriteAllText(Path.Combine(folder, "FocusGuard-Setup.exe"), "old setup");
            foreach (var name in new[] { "state.json", "state.json.previous", "state.json.new", "state.json.damaged", "service.log" })
                File.WriteAllText(Path.Combine(data, name), "old state");
            string personal = Path.Combine(folder, "my-export.txt");
            File.WriteAllText(personal, "user file");
            remove.Invoke(null, new object[] { folder, false });
            Check(File.Exists(personal) && Directory.GetFiles(folder).Length == 1 && !Directory.Exists(data),
                "Production uninstaller removes program files, local state and log while preserving unrelated files");
            File.Delete(personal);
            remove.Invoke(null, new object[] { folder, false });
            remove.Invoke(null, new object[] { folder, false });
            Check(!Directory.Exists(folder), "Uninstall file cleanup can be safely repeated on partial installations");
        }
    }
}
