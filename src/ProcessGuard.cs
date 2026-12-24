using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace FocusGuard
{
    internal static class ProcessGuard
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern SafeProcess OpenProcess(uint access, bool inherit, int id);
        [DllImport("kernel32.dll")]
        internal static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageName(SafeProcess h, int flags, StringBuilder image, ref int size);
        [DllImport("kernel32.dll")]
        static extern bool IsProcessCritical(SafeProcess h, out bool critical);
        [DllImport("kernel32.dll")]
        static extern bool TerminateProcess(SafeProcess h, uint code);
        [DllImport("kernel32.dll")]
        static extern bool ProcessIdToSessionId(int pid, out int session);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(SafeProcess h, int access, out IntPtr token);
        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        public static extern int GetWindowThreadProcessId(IntPtr window, out int pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
        [DllImport("user32.dll")]
        static extern bool ShowWindowAsync(IntPtr window, int command);

        internal static bool FolderWindow(IntPtr window)
        {
            var name = new StringBuilder(128);
            if (GetClassName(window, name, name.Capacity) == 0) return false;
            string kind = name.ToString();
            return kind == "CabinetWClass" || kind == "ExploreWClass";
        }

        internal static bool MinimizeIfForeground(IntPtr observed, int pid)
        {
            if (observed == IntPtr.Zero || observed != GetForegroundWindow()) return false;
            int currentPid;
            GetWindowThreadProcessId(observed, out currentPid);
            return currentPid == pid && ShowWindowAsync(observed, 6);
        }
        internal sealed class SafeProcess : SafeHandleZeroOrMinusOneIsInvalid
        {
            private SafeProcess() : base(true)
            {
            }

            protected override bool ReleaseHandle()
            {
                return CloseHandle(handle);
            }
        }

        static readonly HashSet<string> productFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "FocusGuard.exe", "FocusGuard.Service.exe", "FocusGuard-Setup.exe", "FocusGuard-Uninstall.exe"
        };
        static readonly Regex releaseFile = new Regex(
            @"\AFocusGuard-[0-9]+\.[0-9]+\.[0-9]+-(Setup|Uninstall)-x64( \([0-9]+\))?\.exe\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        static readonly HashSet<string> sharedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "sihost.exe", "conhost.exe", "runtimebroker.exe", "svchost.exe", "smartscreen.exe",
            "startmenuexperiencehost.exe", "shellexperiencehost.exe", "credentialuibroker.exe",
            "userinit.exe", "consent.exe", "ctfmon.exe"
        };

        public static string CleanTarget(string input, bool inspectFile = true)
        {
            string value = (input ?? "").Trim().Trim('"');
            if (value.Length == 0)
                throw new ArgumentException("Enter an executable name or full path.");
            string name = Path.GetFileName(value);
            if (name != value && (!Path.IsPathRooted(value) || value.StartsWith(@"\\") || value.Length < 3 || value[1] != ':' || value[2] != '\\'))
                throw new ArgumentException("Use a local absolute executable path.");
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Length == 0)
                throw new ArgumentException("Invalid executable name.");
            if (!value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                value += ".exe";
            if (Path.IsPathRooted(value))
                value = Path.GetFullPath(value);
            if (Protected(value, inspectFile))
                throw new ArgumentException("FocusGuard cannot target its own application, service, installer or uninstaller.");
            return value;
        }

        public static bool Protected(string path, bool inspectFile = true)
        {
            string name = Path.GetFileName(path);
            if (!Path.IsPathRooted(path)) return productFiles.Contains(name) || releaseFile.IsMatch(name);
            if (productFiles.Contains(name) && String.Equals(path, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name),
                StringComparison.OrdinalIgnoreCase)) return true;
            // Downloads can be renamed. Setup and removal must remain usable during a lock.
            if (!inspectFile || path.StartsWith(@"\\") || !File.Exists(path)) return false;
            try
            {
                var version = FileVersionInfo.GetVersionInfo(path);
                return String.Equals(version.ProductName, "FocusGuard Desktop", StringComparison.Ordinal) &&
                    productFiles.Contains(version.OriginalFilename);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (Win32Exception) { return false; }
        }

        internal static bool ExplorerShell(string image)
        {
            return String.Equals(image, explorer, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool UsesWindowRule(string image)
        {
            // These programs host a user interface as well as ongoing operating-system work.
            // Apply the rule to their foreground window in the owner's desktop session.
            return ExplorerShell(image) ||
                image.IndexOf(@"\Windows Defender\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                image.IndexOf(@"\Windows Defender Advanced Threat Protection\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                image.IndexOf(@"\Microsoft.SecHealthUI_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                image.IndexOf(@"\Microsoft.Windows.SecHealthUI_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                image.IndexOf(@"\System32\SecurityHealth", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sharedHosts.Contains(Path.GetFileName(image));
        }

        internal static string WindowRuleImage(int pid, string owner)
        {
            using (var h = OpenProcess(0x1000, false, pid))
            {
                if (h.IsInvalid) return null;
                string path = Image(h);
                return path != null && UsesWindowRule(path) && OwnedInteractive(h, pid, owner) ? path : null;
            }
        }

        static string Image(SafeProcess h)
        {
            var buf = new StringBuilder(32768);
            int len = buf.Capacity;
            return QueryFullProcessImageName(h, 0, buf, ref len) ? buf.ToString() : null;
        }

        static bool OwnedInteractive(SafeProcess h, int pid, string owner)
        {
            int session;
            if (!ProcessIdToSessionId(pid, out session) || session == 0) return false;
            IntPtr token;
            if (!OpenProcessToken(h, 8, out token)) return false;
            try
            {
                using (var who = new WindowsIdentity(token))
                    return who.User.Value == owner && who.Groups != null && who.Groups.Contains(interactiveLogon);
            }
            finally { CloseHandle(token); }
        }

        static readonly SecurityIdentifier interactiveLogon = new SecurityIdentifier(WellKnownSidType.InteractiveSid, null);

        // Query and terminate using the same handle, even if a PID is recycled.
        public static bool Inspect(int pid, string owner, Func<string, bool> shouldClose, out string path)
        {
            path = null;
            if (pid <= 4) return false;
            using (var h = OpenProcess(0x1001, false, pid))
            {
                bool critical;
                if (h.IsInvalid || !IsProcessCritical(h, out critical) || critical || !OwnedInteractive(h, pid, owner))
                    return false;
                string image = Image(h);
                if (image == null || UsesWindowRule(image) || Protected(image)) return false;
                path = image;
                if (!shouldClose(image))
                    return false;
                if (TerminateProcess(h, 1))
                    return true;
                TraceLog.Error("Could not close restricted application", new Win32Exception(Marshal.GetLastWin32Error()));
                return false;
            }
        }
    }
}
