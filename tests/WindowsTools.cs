using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;

namespace FocusGuard
{
    static partial class Tests
    {
        static void WindowsToolTests()
        {
            foreach (string name in new[] { "taskmgr", "mmc", "regedit", "powershell", "cmd", "SystemSettings", "explorer" })
                Check(ProcessGuard.CleanTarget(name) == name + ".exe", "Windows tool accepted by name: " + name);
            foreach (string name in new[] { "FocusGuard.exe", "FOCUSGUARD.SERVICE.EXE", "FocusGuard-Setup",
                "FocusGuard-Uninstall.exe", "FocusGuard-1.8.0-Setup-x64.exe", "FocusGuard-1.7.0-Uninstall-x64 (1).exe" })
                Reject(() => ProcessGuard.CleanTarget(name), "FocusGuard component protected: " + name);
            Check(ProcessGuard.CleanTarget("FocusGuardNotes") == "FocusGuardNotes.exe" &&
                !ProcessGuard.Protected(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "unrelated.exe")),
                "Unrelated executables can share the product prefix or directory");
            string sys = Environment.SystemDirectory;
            string cmd = Path.Combine(sys, "cmd.exe"), ping = Path.Combine(sys, "ping.exe");
            string owner = WindowsIdentity.GetCurrent().User.Value;
            var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fg-wintools-" + Guid.NewGuid().ToString("N")));
            try
            {
                var disk = new Disk(folder.FullName);
                string lookalike = Path.Combine(folder.FullName, "FocusGuard.exe");
                File.Copy(ping, lookalike);
                Check(ProcessGuard.CleanTarget(lookalike) == lookalike, "An unrelated executable with a product filename can be selected by its own full path");
                var cfg = new Config();
                cfg.Apps.Add(new Entry { Group = Config.DefaultGroupId, Target = ProcessGuard.CleanTarget(cmd) });
                cfg.Apps.Add(new Entry { Group = Config.DefaultGroupId, Target = "ping.exe" });
                string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                cfg.Apps.Add(new Entry { Group = Config.DefaultGroupId, Target = ProcessGuard.CleanTarget(explorer) });
                var shared = Path.Combine(folder.FullName, "conhost.exe");
                File.Copy(ping, shared);
                cfg.Apps.Add(new Entry { Group = Config.DefaultGroupId, Target = shared });
                string renamed = Path.Combine(folder.FullName, "download.exe");
                var oldRule = new Entry { Group = Config.DefaultGroupId, Target = renamed };
                cfg.Apps.Add(oldRule);
                disk.Save(new Saved { Config = cfg });
                foreach (string file in new[] { "FocusGuard-Setup.exe", "FocusGuard-Uninstall.exe", "FocusGuard.exe", "FocusGuard.Service.exe" })
                {
                    File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, file), renamed, true);
                    Reject(() => ProcessGuard.CleanTarget(renamed), "Renamed product executable protected: " + file);
                }
                using (var host = new Host(owner, folder.FullName))
                {
                    Check(host.E.Data.Config.Apps.Any(e => e.Target == renamed),
                        "An existing name acquiring a new binary cannot invalidate saved settings");
                    Check(ProcessGuard.UsesWindowRule(explorer) && host.WindowDenied(explorer, true) && !host.WindowDenied(explorer, false),
                        "An Explorer rule denies a folder window and allows the desktop and taskbar");
                    foreach (string binary in new[] { cmd, ping })
                    {
                        // Inspect only the child created here. Other instances belong to the real desktop.
                        var start = new ProcessStartInfo(binary, binary == cmd ? "/d /q" : "-n 30 127.0.0.1") {
                            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                            RedirectStandardOutput = true
                        };
                        using (var child = Process.Start(start))
                        {
                            try
                            {
                                string image;
                                Check(ProcessGuard.Inspect(child.Id, owner, path => !host.E.Permit(host.E.App(path), false), out image)
                                    && String.Equals(image, binary, StringComparison.OrdinalIgnoreCase) && child.WaitForExit(3500),
                                    "Explicit group rule blocks the real Windows executable: " + Path.GetFileName(binary));
                            }
                            finally { if (!child.HasExited) child.Kill(); }
                        }
                    }
                    using (var child = Process.Start(new ProcessStartInfo(shared, "-n 30 127.0.0.1") {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
                    {
                        try
                        {
                            string image;
                            Check(!ProcessGuard.Inspect(child.Id, owner, path => true, out image),
                                "A shared host stays running while its window is restricted");
                            var pulse = new Request { Op = "pulse", Pid = child.Id };
                            Check(Json.Read<Pulse>(host.Handle(pulse)).BlockWindow && !child.HasExited,
                                "The group denies foreground use of an owned shared host");
                            var edit = Json.Read<Config>(Json.Write(host.E.Data.Config));
                            var white = new Group { Name = "Allowed tools", Mode = "Whitelist" };
                            edit.Groups.Add(white);
                            edit.Apps.Add(new Entry { Group = white.Id, Target = shared });
                            host.Handle(new Request { Op = "apply", Config = edit });
                            Check(!Json.Read<Pulse>(host.Handle(pulse)).BlockWindow && !child.HasExited,
                                "A matching whitelist permits the shared window");
                            Check(!ProcessGuard.MinimizeIfForeground(IntPtr.Zero, child.Id), "Stale window requests cannot minimize another app");
                        }
                        finally { if (!child.HasExited) child.Kill(); }
                    }
                    Check(Json.Read<Pulse>(host.Handle(new Request { Op = "pulse" })).BlockWindow == false,
                        "No foreground window leaves the desktop alone");
                }
            }
            finally { folder.Delete(true); }
        }
    }
}
