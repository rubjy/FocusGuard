using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle(FocusGuardSetup.Setup.Title)]
[assembly: AssemblyProduct("FocusGuard Desktop")]
[assembly: AssemblyVersion(FocusGuardSetup.Setup.Version + ".0")]
[assembly: AssemblyFileVersion(FocusGuardSetup.Setup.Version + ".0")]
[assembly: AssemblyInformationalVersion(FocusGuardSetup.Setup.Version)]

namespace FocusGuardSetup
{
    static class Setup
    {
        internal const string Version = "1.11.0";
#if UNINSTALLER
        internal const string Title = "FocusGuard Desktop Uninstaller";
#else
        internal const string Title = "FocusGuard Desktop Setup";
#endif
        const string Service = "FocusGuardDesktop", Product = @"SOFTWARE\FocusGuard Desktop", Arp = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\FocusGuardDesktop";
        static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FocusGuard Desktop");
        static readonly string Data = Path.Combine(Folder, "Data"), Self = Assembly.GetExecutingAssembly().Location, InstalledSetup = Path.Combine(Folder, "FocusGuard-Setup.exe");
        static readonly string Link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "FocusGuard Desktop.lnk");
        static readonly string[] Payload =
        {
            "FocusGuard.exe",
            "FocusGuard.Service.exe",
            "FocusGuard.Core.dll",
            "FocusGuard-Uninstall.exe",
            "README.md",
            "domains-example.txt"
        };
        static SecurityIdentifier Sid(WellKnownSidType type)
        {
            return new SecurityIdentifier(type, null);
        }

        static bool Admin()
        {
            return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        }

        static bool Registered()
        {
            using (var k = Registry.LocalMachine.OpenSubKey(Product))
                return k != null && Equals(k.GetValue("Location"), Folder);
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr OpenService(IntPtr scm, string name, int access);

        static bool HasService()
        {
            IntPtr scm = OpenSCManager(null, null, 1);
            if (scm == IntPtr.Zero) throw new Win32Exception();
            try
            {
                IntPtr svc = OpenService(scm, Service, 4);
                if (svc != IntPtr.Zero) { CloseServiceHandle(svc); return true; }
                int error = Marshal.GetLastWin32Error();
                if (error == 1060) return false;
                throw new Win32Exception(error, "Cannot inspect the FocusGuard Windows service. " + new Win32Exception(error).Message);
            }
            finally { CloseServiceHandle(scm); }
        }

        static string Quote(string s)
        {
            return "\"" + s + "\"";
        }

        static void KnownDirectory(string path)
        {
            Reinstall.RejectRedirect(path);
        }

        static void SecureDirectory(string path, bool readable)
        {
            KnownDirectory(path);
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            foreach (var sid in new[]
            {
                WellKnownSidType.LocalSystemSid,
                WellKnownSidType.BuiltinAdministratorsSid
            }

            )
                acl.AddAccessRule(new FileSystemAccessRule(Sid(sid), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            if (readable)
                acl.AddAccessRule(new FileSystemAccessRule(Sid(WellKnownSidType.BuiltinUsersSid), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.CreateDirectory(path, acl);
            Directory.SetAccessControl(path, acl);
        }

        static void Extract(string dest)
        {
            foreach (string name in Payload)
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                {
                    if (s == null || s.Length == 0)
                        throw new InvalidDataException("Missing embedded file: " + name);
                    string target = Path.Combine(dest, name);
                    using (var f = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        s.CopyTo(f);
                        f.Flush(true);
                    }
                }
        }

        static void Command(string exe, string args)
        {
            var info = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };
            using (var p = Process.Start(info))
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0)
                    throw new InvalidOperationException(Path.GetFileName(exe) + " returned " + p.ExitCode + ". " + output);
            }
        }

        static void SC(string args)
        {
            Command(Path.Combine(Environment.SystemDirectory, "sc.exe"), args);
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr OpenSCManager(string machine, string db, int access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateService(IntPtr scm, string name, string display, int access, int type, int start, int error, string path, string group, IntPtr tag, string dependencies, string account, string password);
        [DllImport("advapi32.dll")]
        static extern bool CloseServiceHandle(IntPtr h);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool QueryServiceObjectSecurity(IntPtr service, uint info, [Out] byte[] descriptor, int length, out int needed);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool SetServiceObjectSecurity(IntPtr service, uint info, byte[] descriptor);

        internal static byte[] WithOwnerStart(byte[] descriptor, string sid)
        {
            var sd = new RawSecurityDescriptor(descriptor, 0);
            var acl = sd.DiscretionaryAcl;
            if (acl == null) return descriptor;
            var owner = new SecurityIdentifier(sid);
            const int required = 0x14; // SERVICE_START and SERVICE_QUERY_STATUS
            int insert = 0;
            foreach (GenericAce ace in acl)
            {
                if (ace.IsInherited) break;
                var entry = ace as CommonAce;
                if (entry != null && entry.AceQualifier == AceQualifier.AccessAllowed && entry.SecurityIdentifier == owner &&
                    (entry.AccessMask & required) == required) return descriptor;
                insert++;
            }
            acl.InsertAce(insert, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, required, owner, false, null));
            var result = new byte[sd.BinaryLength];
            sd.GetBinaryForm(result, 0);
            return result;
        }

        static byte[] SetStartPermission(string sid, byte[] restore = null)
        {
            IntPtr manager = OpenSCManager(null, null, 1);
            if (manager == IntPtr.Zero) throw new Win32Exception();
            try
            {
                IntPtr service = OpenService(manager, Service, 0x60000); // READ_CONTROL and WRITE_DAC
                if (service == IntPtr.Zero) throw new Win32Exception();
                try
                {
                    int needed;
                    QueryServiceObjectSecurity(service, 4, null, 0, out needed);
                    if (needed <= 0) throw new Win32Exception();
                    var original = new byte[needed];
                    if (!QueryServiceObjectSecurity(service, 4, original, original.Length, out needed)) throw new Win32Exception();
                    var desired = restore ?? WithOwnerStart(original, sid);
                    if (!desired.SequenceEqual(original) && !SetServiceObjectSecurity(service, 4, desired)) throw new Win32Exception();
                    return original;
                }
                finally { CloseServiceHandle(service); }
            }
            finally { CloseServiceHandle(manager); }
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string filename, string dest, int flags);
        static void Create()
        {
            IntPtr mgr = OpenSCManager(null, null, 2);
            if (mgr == IntPtr.Zero)
                throw new Win32Exception();
            try
            {
                var service = CreateService(mgr, Service, "FocusGuard Desktop Enforcement", 0xF01FF, 16, 3, 1, Quote(Path.Combine(Folder, "FocusGuard.Service.exe")), null, IntPtr.Zero, null, null, null);
                if (service == IntPtr.Zero)
                    throw new Win32Exception();
                CloseServiceHandle(service);
            }
            finally
            {
                CloseServiceHandle(mgr);
            }
        }

        static void Stop()
        {
            if (!HasService())
                return;
            using (var service = new ServiceController(Service))
            {
                if (service.Status != ServiceControllerStatus.Stopped)
                {
                    if (service.Status != ServiceControllerStatus.StopPending)
                        service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(35));
                }
            }
        }

        static void Start()
        {
            using (var service = new ServiceController(Service))
            {
                if (service.Status == ServiceControllerStatus.Running) return;
                if (service.Status != ServiceControllerStatus.StartPending) service.Start();
                service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(35));
            }
        }

        static void RemoveRegistration()
        {
            FocusGuard.SignInStartup.ForInstallation(Folder).Uninstall();
            Registry.LocalMachine.DeleteSubKeyTree(Arp, false);
            Registry.LocalMachine.DeleteSubKeyTree(Product, false);
            if (File.Exists(Link))
                File.Delete(Link);
        }

        static void Register(string sid)
        {
            bool previouslyInstalled = Registered();
            using (var k = Registry.LocalMachine.CreateSubKey(Product))
            {
                k.SetValue("Location", Folder);
                k.SetValue("OwnerSID", sid);
            }

            FocusGuard.SignInStartup.ForInstallation(Folder).Install(previouslyInstalled);
            using (var k = Registry.LocalMachine.CreateSubKey(Arp))
            {
                k.SetValue("DisplayName", "FocusGuard Desktop");
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", "FocusGuard");
                k.SetValue("InstallLocation", Folder);
                k.SetValue("DisplayIcon", Path.Combine(Folder, "FocusGuard.exe"));
                k.SetValue("UninstallString", Quote(Path.Combine(Folder, "FocusGuard-Uninstall.exe")));
                k.SetValue("NoModify", 1);
                k.SetValue("NoRepair", 1);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Link));
            File.Delete(Link);
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic link = shell.CreateShortcut(Link);
            link.TargetPath = Path.Combine(Folder, "FocusGuard.exe");
            link.WorkingDirectory = Folder;
            link.Description = "FocusGuard distraction controls";
            link.Save();
            Marshal.ReleaseComObject(link);
            Marshal.ReleaseComObject(shell);
        }

        static readonly string[] StateFiles = { "state.json", "state.json.previous" };
        static string[] ProgramFiles() { return Payload.Concat(new[] { "FocusGuard-Setup.exe" }).ToArray(); }

        static void ValidateDestination(bool installing = true)
        {
            KnownDirectory(Folder);
            KnownDirectory(Data);
            foreach (string name in StateFiles.Concat(new[] { "state.json.new", "state.json.damaged", "service.log" }))
                Reinstall.RejectRedirect(Path.Combine(Data, name));
            foreach (string name in ProgramFiles()) Reinstall.RejectRedirect(Path.Combine(Folder, name));
            Reinstall.RejectRedirect(Link);
            if (HasService())
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + Service))
                {
                    string image = k == null ? "" : Convert.ToString(k.GetValue("ImagePath")).Trim().Trim('"');
                    if (!String.Equals(image, Path.Combine(Folder, "FocusGuard.Service.exe"), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("A different executable owns the service name " + Service + ": " + image);
                }
            }
            if (!installing) return;
            using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager"))
            {
                var moves = k == null ? null : k.GetValue("PendingFileRenameOperations") as string[];
                var owned = new HashSet<string>(ProgramFiles().Select(n => Path.Combine(Folder, n)), StringComparer.OrdinalIgnoreCase);
                owned.Add(Folder); owned.Add(Data);
                foreach (string n in StateFiles) owned.Add(Path.Combine(Data, n));
                if (moves != null && moves.Any(p => owned.Contains(p.TrimStart('!').Replace(@"\??\", "").TrimEnd('\\'))))
                    throw new InvalidOperationException("Windows has queued removal of this installation at reboot. Restart Windows once, then run this setup.");
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder path, ref int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool TerminateProcess(SafeProcessHandle process, uint code);

        static void CloseInstalledDesktop()
        {
            string expected = Path.Combine(Folder, "FocusGuard.exe");
            foreach (var process in Process.GetProcessesByName("FocusGuard"))
            using (process)
            {
                try
                {
                    var handle = process.SafeHandle;
                    var path = new StringBuilder(32768);
                    int size = path.Capacity;
                    if (!QueryFullProcessImageName(handle, 0, path, ref size) ||
                        !String.Equals(path.ToString(), expected, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!TerminateProcess(handle, 0) && !process.HasExited) throw new Win32Exception();
                    if (!process.WaitForExit(10000)) throw new IOException("The installed FocusGuard desktop could not be closed.");
                }
                catch (InvalidOperationException) { if (!process.HasExited) throw; }
            }
        }

        // Only the values setup writes are snapshotted. Browser policy ownership
        // and other values under the same keys keep their original contents.
        sealed class RegistrationBackup
        {
            readonly List<Action> restore = new List<Action>();
            internal RegistrationBackup(string backup)
            {
                Capture(Product, "Location", "OwnerSID");
                Capture(FocusGuard.SignInStartup.Run, FocusGuard.SignInStartup.Name);
                Capture(FocusGuard.SignInStartup.Approved, FocusGuard.SignInStartup.Name);
                Capture(Arp, "DisplayName", "DisplayVersion", "Publisher", "InstallLocation",
                    "DisplayIcon", "UninstallString", "NoModify", "NoRepair");
                string copy = Path.Combine(backup, "shortcut.bak");
                if (File.Exists(Link)) File.Copy(Link, copy);
                restore.Add(() => { if (File.Exists(copy)) File.Copy(copy, Link, true); else File.Delete(Link); });
            }
            void Capture(string path, params string[] names)
            {
                using (var key = Registry.LocalMachine.OpenSubKey(path))
                {
                    bool keyExisted = key != null;
                    var entries = new Dictionary<string, KeyValuePair<RegistryValueKind, object>>();
                    foreach (string name in names)
                    {
                        object value = key == null ? null : key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if (value != null) entries.Add(name, new KeyValuePair<RegistryValueKind, object>(key.GetValueKind(name), value));
                    }
                    restore.Add(() => {
                        bool empty;
                        using (var current = Registry.LocalMachine.CreateSubKey(path))
                        {
                            foreach (string name in names)
                                if (entries.ContainsKey(name)) current.SetValue(name, entries[name].Value, entries[name].Key);
                                else current.DeleteValue(name, false);
                            empty = current.ValueCount == 0 && current.SubKeyCount == 0;
                        }
                        if (!keyExisted && empty) Registry.LocalMachine.DeleteSubKey(path, false);
                    });
                }
            }
            internal void Restore() { foreach (var action in restore) action(); }
        }

        static string OwnerSid(string requested)
        {
            using (var k = Registry.LocalMachine.OpenSubKey(Product))
            {
                string prior = k == null ? null : k.GetValue("OwnerSID") as string;
                if (!String.IsNullOrEmpty(prior))
                    try { return new SecurityIdentifier(prior).Value; } catch (ArgumentException) { }
            }
            return new SecurityIdentifier(requested).Value;
        }

        static void VerifyInstalled()
        {
            foreach (string name in Payload)
                using (var expected = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                using (var actual = File.OpenRead(Path.Combine(Folder, name)))
                using (var sha = SHA256.Create())
                    if (!sha.ComputeHash(expected).SequenceEqual(sha.ComputeHash(actual)))
                        throw new IOException("Installed file verification failed: " + name);
            using (var reference = File.OpenRead(Self))
            using (var actual = File.OpenRead(InstalledSetup))
            using (var sha = SHA256.Create())
                if (!sha.ComputeHash(reference).SequenceEqual(sha.ComputeHash(actual)))
                    throw new IOException("Installed setup verification failed.");
            if (!Registered() || !File.Exists(Link)) throw new IOException("FocusGuard registration is incomplete.");
            using (var svc = new ServiceController(Service))
                if (svc.Status != ServiceControllerStatus.Stopped) throw new IOException("FocusGuard installed, but its service is already running.");
        }

        static void Install(string requestedSid)
        {
            if (!Environment.Is64BitOperatingSystem) throw new InvalidOperationException("64-bit Windows is required.");
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                if (k == null || Convert.ToInt32(k.GetValue("Release")) < 528040)
                    throw new InvalidOperationException(".NET Framework 4.8 is required.");
            ValidateDestination();
            string sid = OwnerSid(requestedSid);
            SecureDirectory(Folder, true);
            SecureDirectory(Data, false);
            string stage = Path.Combine(Folder, "Deploy-" + Guid.NewGuid().ToString("N"));
            string incoming = Path.Combine(stage, "Incoming"), backup = Path.Combine(stage, "Previous");
            SecureDirectory(stage, false);
            // Files moved into Program Files retain the Incoming directory's read/execute ACL.
            SecureDirectory(incoming, true); SecureDirectory(backup, false);
            bool retainBackup = false, touchedRegistration = false, createdService = false;
            bool wasRunning = false;
            byte[] previousAcl = null;
            string previousStart = null;
            try
            {
                Extract(incoming);
                File.Copy(Self, Path.Combine(incoming, "FocusGuard-Setup.exe"));
                var registration = new RegistrationBackup(backup);
                var deployment = new Reinstall(Folder, incoming, backup, ProgramFiles());
                deployment.Validate();
                CloseInstalledDesktop();
                deployment.Run(Self, HasService, () => {
                    using (var service = new ServiceController(Service))
                        wasRunning = service.Status != ServiceControllerStatus.Stopped;
                    using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + Service))
                    {
                        int setting = Convert.ToInt32(key.GetValue("Start"));
                        previousStart = setting == 2 ? (Equals(key.GetValue("DelayedAutoStart"), 1) ? "delayed-auto" : "auto") :
                            setting == 4 ? "disabled" : "demand";
                    }
                    Stop();
                }, () => {
                    FocusGuard.BrowserPolicy.Set(false);
                    touchedRegistration = true;
                    Register(sid);
                }, () => { Create(); createdService = true; }, () => {
                    previousAcl = SetStartPermission(sid);
                    SC("config " + Service + " start= demand");
                    SC("description " + Service + " \"Enforces local FocusGuard application and browser rules.\"");
                    SC("failure " + Service + " reset= 86400 actions= restart/5000/restart/15000/restart/60000");
                    SC("failureflag " + Service + " 1");
                }, VerifyInstalled, () => {
                    if (createdService) SC("delete " + Service);
                }, () => {
                    if (!createdService && previousAcl != null) SetStartPermission(sid, previousAcl);
                    if (previousStart != null) SC("config " + Service + " start= " + previousStart);
                    if (touchedRegistration) registration.Restore();
                    if (wasRunning) Start();
                });
            }
            catch (IOException error)
            {
                retainBackup = error.InnerException is AggregateException;
                throw;
            }
            finally { if (!retainBackup) Reinstall.CleanStage(stage, ProgramFiles(), StateFiles.Concat(new[] { "shortcut.bak" })); }
        }

        internal static void RemoveOwnedFiles(string folder, bool defer)
        {
            string data = Path.Combine(folder, "Data");
            KnownDirectory(folder);
            KnownDirectory(data);
            foreach (string name in new[]
            {
                "state.json",
                "state.json.previous",
                "state.json.new",
                "state.json.damaged",
                "service.log"
            }

            )
                Delete(Path.Combine(data, name), defer);
            foreach (string name in ProgramFiles()) Delete(Path.Combine(folder, name), defer);
            foreach (string dir in new[]
            {
                data,
                folder
            }

            )
                if (Directory.Exists(dir))
                {
                    if (!Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir);
                    else if (defer && dir == folder && Directory.EnumerateFileSystemEntries(dir).All(f => ProgramFiles().Contains(Path.GetFileName(f))))
                        if (!MoveFileEx(dir, null, 4)) throw new Win32Exception();
                }
        }

        static void Delete(string p, bool defer)
        {
            if (!File.Exists(p))
                return;
            for (int n = 0;; n++)
                try
                {
                    File.Delete(p);
                    return;
                }
                catch (IOException)
                {
                    if (n < 12)
                    {
                        Thread.Sleep(250);
                        continue;
                    }

                    if (defer && MoveFileEx(p, null, 4))
                        return;
                    throw;
                }
                catch (UnauthorizedAccessException)
                {
                    if (defer && MoveFileEx(p, null, 4)) return;
                    throw;
                }
        }

        static void Uninstall()
        {
            ValidateDestination(false);
            CloseInstalledDesktop();
            Stop();
            try
            {
                FocusGuard.BrowserPolicy.Set(false);
            }
            catch
            {
                if (HasService())
                    Start();
                throw;
            }

            if (HasService())
                SC("delete " + Service);
            RemoveOwnedFiles(Folder, true);
            RemoveRegistration();
        }

        static bool Confirm(string text)
        {
            return MessageBox.Show(text, Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        static int Elevate(string verb)
        {
            string args = "--elevated-" + verb + (verb == "install" ? " " + WindowsIdentity.GetCurrent().User.Value : "");
            using (var p = Process.Start(new ProcessStartInfo(Self, args) { UseShellExecute = true, Verb = "runas" }))
            {
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        [STAThread]
        internal static int Main(string[] args)
        {
            try
            {
                if (args.Length == 2 && args[0] == "--extract")
                {
                    if (Directory.Exists(args[1]) && Directory.EnumerateFileSystemEntries(args[1]).Any())
                        throw new IOException("Extraction needs an empty directory.");
                    Directory.CreateDirectory(args[1]);
                    Extract(args[1]);
                    return 0;
                }

                Application.EnableVisualStyles();
                string cmd = args.Length == 0 ? "" : args[0];
                if (cmd.StartsWith("--elevated-", StringComparison.Ordinal))
                {
                    if (cmd != "--elevated-install" && cmd != "--elevated-uninstall") return 2;
                    if (!Admin())
                        throw new UnauthorizedAccessException("Administrator approval is required.");
                    using (var m = new Mutex(false, @"Global\FocusGuardDesktop.Setup"))
                    {
                        bool owns;
                        try
                        {
                            owns = m.WaitOne(0);
                        }
                        catch (AbandonedMutexException)
                        {
                            owns = true;
                        }

                        if (!owns)
                            throw new InvalidOperationException("Another maintenance operation is active.");
                        try
                        {
                            if (cmd == "--elevated-install" && args.Length == 2)
                                Install(args[1]);
                            else if (cmd == "--elevated-uninstall" && args.Length == 1)
                                Uninstall();
                            else
                                return 2;
                        }
                        finally
                        {
                            m.ReleaseMutex();
                        }
                    }

                    return 0;
                }

                if (args.Length > 1 || (cmd != "" && cmd != "--uninstall")) return 2;
                string verb = cmd == "--uninstall" ? "uninstall" : "install";
                string msg = verb == "install"
                    ? "Install FocusGuard Desktop " + Version + "? Setup will close the installed FocusGuard interface, replace any previous program files and keep your settings and usage history."
                    : "Uninstall FocusGuard Desktop? This closes its tray interface, removes its service and browser policies, and permanently deletes its local rules, settings and usage history.";
                if (!Confirm(msg))
                    return 0;
                int result = Elevate(verb);
                if (result != 0)
                    return result;
                if (verb != "uninstall")
                {
                    if (Confirm("Installation complete. Open FocusGuard now to start your saved rules? Choose No to leave FocusGuard off."))
                        Process.Start(new ProcessStartInfo(Path.Combine(Folder, "FocusGuard.exe")) { WorkingDirectory = Folder, UseShellExecute = false });
                }
                else
                    MessageBox.Show("Removal complete. Restart open browsers. Windows will remove any in-use files at reboot.", Title);
                return 0;
            }
            catch (Exception ex)
            {
                if (args.Length > 0 && args[0] == "--extract")
                    return 1;
                var messages = new List<string>();
                for (Exception cause = ex; cause != null; cause = cause.InnerException)
                {
                    var systemError = cause as Win32Exception;
                    string detail = cause.Message;
                    if (systemError != null) detail += " (Windows error " + systemError.NativeErrorCode + ")";
                    if (!messages.Contains(detail)) messages.Add(detail);
                }
                MessageBox.Show(String.Join(Environment.NewLine, messages), Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }
    }
}
