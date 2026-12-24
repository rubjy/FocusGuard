using System;
using System.IO;
using Microsoft.Win32;

namespace FocusGuard
{
    internal sealed class SignInStartup
    {
        internal const string Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        internal const string Approved = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        internal const string Name = "FocusGuardDesktop";
        readonly IRegistryValues values;
        readonly string command;

        internal SignInStartup(IRegistryValues values, string folder)
        {
            this.values = values;
            command = "\"" + Path.Combine(folder, "FocusGuard.exe") + "\" --tray";
        }

        internal static SignInStartup ForInstallation(string folder)
        {
            // All installed components are x64 and use the same native machine Run entry.
            return new SignInStartup(new RegistryValues(Registry.LocalMachine), folder);
        }

        bool Registered()
        {
            object existing = values.Get(Run, Name);
            if (existing == null) return false;
            if (!String.Equals(existing as string, command, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The FocusGuard sign-in entry points to a different command.");
            return true;
        }

        byte[] Approval()
        {
            object raw = values.Get(Approved, Name);
            if (raw == null) return null;
            var bytes = raw as byte[];
            if (bytes != null && bytes.Length >= 12)
            {
                int state = BitConverter.ToInt32(bytes, 0);
                if (state == 2 || state == 3 || state == 6 || state == 7) return bytes;
            }
            throw new InvalidOperationException("Windows returned an unrecognized startup setting. Check FocusGuard in Windows Settings > Apps > Startup.");
        }

        static bool Enabled(byte[] approval)
        {
            return approval == null || (approval[0] & 1) == 0;
        }

        public bool IsEnabled()
        {
            return Registered() && Enabled(Approval());
        }

        void WriteApproval(byte[] previous, bool enabled)
        {
            // Explorer uses the low bit for Disabled and a FILETIME at offset 4.
            var bytes = previous == null ? new byte[12] : (byte[])previous.Clone();
            int family = previous == null ? 2 : previous[0] & ~1;
            bytes[0] = (byte)(family | (enabled ? 0 : 1));
            BitConverter.GetBytes(enabled ? 0L : DateTime.UtcNow.ToFileTimeUtc()).CopyTo(bytes, 4);
            values.Put(Approved, Name, bytes);
        }

        public void Set(bool enabled)
        {
            bool registered = Registered();
            if (!registered && !enabled) return;
            var previous = Approval();
            if (!registered) values.Put(Run, Name, command);
            if (Enabled(previous) != enabled) WriteApproval(previous, enabled);
        }

        public void Install(bool previouslyInstalled)
        {
            if (Registered()) return;
            // A missing launch entry on a reinstall was effectively off. Restore its
            // registration in that state so the owner can turn it on in either UI.
            if (previouslyInstalled)
            {
                var previous = Approval();
                if (Enabled(previous)) WriteApproval(previous, false);
            }
            values.Put(Run, Name, command);
        }

        public void Uninstall()
        {
            object existing = values.Get(Run, Name);
            if (existing != null && !String.Equals(existing as string, command, StringComparison.OrdinalIgnoreCase)) return;
            values.Remove(Run, Name);
            values.Remove(Approved, Name);
        }
    }
}
